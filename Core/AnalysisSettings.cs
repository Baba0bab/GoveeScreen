// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

namespace GoveeScreenV2.Core;

/// <summary>Bandes noires détectées et ignorées : aucune, en haut et en bas, ou de tous les côtés.</summary>
public enum LetterboxMode
{
    Off,
    TopBottom,
    All
}

/// <summary>
/// Détection des bandes noires. Un pixel est noir si ses trois composantes sont sous
/// <paramref name="DarkThreshold"/> (sur 255) ; une ligne (ou une colonne) est une bande si au moins
/// <paramref name="LineSharePercent"/> % de ses pixels sont noirs ; une bande occupe au plus
/// <paramref name="MaxBarPercent"/> % de la hauteur (ou de la largeur), de chaque côté.
/// </summary>
public readonly record struct LetterboxSettings(LetterboxMode Mode, int DarkThreshold, int LineSharePercent, int MaxBarPercent)
{
    public const int MinDarkThreshold = 1, MaxDarkThreshold = 64;
    public const int MinLineShare = 50, MaxLineShare = 100;
    public const int MinMaxBar = 5, MaxMaxBar = 45;

    /// <summary>Détection d'avant ces réglages : en haut et en bas, sous 22/255, 97 % de la ligne, un tiers.</summary>
    public static readonly LetterboxSettings Default = new(LetterboxMode.TopBottom, 22, 97, 33);

    /// <summary>
    /// Lignes (ou colonnes) au plus qu'une bande peut occuper sur <paramref name="size"/>. 33 % est
    /// un tiers exact (arrondi par défaut), pour retrouver la détection d'avant ce réglage.
    /// </summary>
    public int MaxBar(int size) => MaxBarPercent == 33 ? size / 3 : size * MaxBarPercent / 100;

    public LetterboxSettings Normalized() => new(
        Enum.IsDefined(Mode) ? Mode : LetterboxMode.TopBottom,
        Math.Clamp(DarkThreshold, MinDarkThreshold, MaxDarkThreshold),
        Math.Clamp(LineSharePercent, MinLineShare, MaxLineShare),
        Math.Clamp(MaxBarPercent, MinMaxBar, MaxMaxBar));
}

/// <summary>
/// Ce qui est analysé dans l'image : bandes noires, taille de la miniature et poids des écrans.
/// Les valeurs par défaut redonnent l'analyse d'avant ces réglages. Pur, donc testable.
/// </summary>
public sealed record AnalysisSettings
{
    /// <summary>Tailles de miniature proposées (plus grande dimension au plus) : basse, normale, haute, très haute.</summary>
    public static readonly IReadOnlyList<int> ThumbnailSizes = new[] { 80, 160, 320, 640 };
    public const int DefaultThumbnailSize = 160;

    public static readonly AnalysisSettings Default = new();

    public LetterboxSettings Letterbox { get; init; } = LetterboxSettings.Default;

    /// <summary>
    /// Plus grande dimension de la miniature analysée : l'écran est divisé par deux jusqu'à passer
    /// dessous (environ 120 × 67 pour un écran 16:9 à 160).
    /// </summary>
    public int ThumbnailSize { get; init; } = DefaultThumbnailSize;

    /// <summary>
    /// Poids des écrans dans la couleur de plusieurs écrans (<see cref="MonitorInfo.Id"/> → %, de
    /// <see cref="MinWeight"/> à <see cref="MaxWeight"/>) ; un écran absent pèse <see cref="MaxWeight"/>.
    /// </summary>
    public IReadOnlyDictionary<string, int> MonitorWeights { get; init; } = new Dictionary<string, int>();

    public const int MinWeight = 10, MaxWeight = 100;

    /// <summary>Poids (en %) d'un écran : <see cref="MaxWeight"/> sans réglage.</summary>
    public int WeightOf(string monitorId) =>
        MonitorWeights.TryGetValue(monitorId, out int weight) ? Math.Clamp(weight, MinWeight, MaxWeight) : MaxWeight;

    /// <summary>Poids d'un écran, rangé sous son identifiant ou (config d'avant) sous son nom Windows.</summary>
    public int WeightOf(MonitorInfo monitor) =>
        MonitorWeights.ContainsKey(monitor.Id) ? WeightOf(monitor.Id) : WeightOf(monitor.DeviceName);

    /// <summary>Copie avec le poids d'un écran changé, rangé sous son identifiant.</summary>
    public AnalysisSettings WithWeight(MonitorInfo monitor, int weight)
    {
        var settings = WithWeight(monitor.Id, weight);
        if (monitor.Id == monitor.DeviceName || !settings.MonitorWeights.ContainsKey(monitor.DeviceName))
            return settings;
        var weights = new Dictionary<string, int>(settings.MonitorWeights);
        weights.Remove(monitor.DeviceName);   // ancienne entrée, remplacée
        return settings with { MonitorWeights = weights };
    }

    /// <summary>Copie avec le poids d'un écran changé (le poids maximal n'est pas gardé : c'est la valeur par défaut).</summary>
    public AnalysisSettings WithWeight(string monitorId, int weight)
    {
        var weights = new Dictionary<string, int>(MonitorWeights);
        weight = Math.Clamp(weight, MinWeight, MaxWeight);
        if (weight == MaxWeight)
            weights.Remove(monitorId);
        else
            weights[monitorId] = weight;
        return this with { MonitorWeights = weights };
    }

    /// <summary>Valeurs ramenées dans leurs plages ; une taille de miniature inconnue prend la plus proche.</summary>
    public AnalysisSettings Normalized() => this with
    {
        Letterbox = Letterbox.Normalized(),
        ThumbnailSize = ThumbnailSizes.MinBy(size => Math.Abs(size - ThumbnailSize)),
        MonitorWeights = MonitorWeights
            .Where(pair => !string.IsNullOrEmpty(pair.Key))
            .Select(pair => KeyValuePair.Create(pair.Key, Math.Clamp(pair.Value, MinWeight, MaxWeight)))
            .Where(pair => pair.Value != MaxWeight)
            .ToDictionary()
    };

    /// <summary>Mêmes réglages (les poids comparés par contenu, pas par référence).</summary>
    public bool SameAs(AnalysisSettings other) =>
        Letterbox == other.Letterbox && ThumbnailSize == other.ThumbnailSize &&
        MonitorWeights.Count == other.MonitorWeights.Count &&
        MonitorWeights.All(pair => other.MonitorWeights.TryGetValue(pair.Key, out int w) && w == pair.Value);

    // ===== config.json =====

    public static LetterboxMode ParseLetterbox(string? value) => value switch
    {
        "off" => LetterboxMode.Off,
        "all" => LetterboxMode.All,
        _ => LetterboxMode.TopBottom
    };

    public static string FormatLetterbox(LetterboxMode mode) => mode switch
    {
        LetterboxMode.Off => "off",
        LetterboxMode.All => "all",
        _ => "topbottom"
    };

    public static AnalysisSettings FromConfig(AppConfig config) => new AnalysisSettings
    {
        Letterbox = new LetterboxSettings(ParseLetterbox(config.Letterbox), config.LetterboxDarkThreshold,
            config.LetterboxLineShare, config.LetterboxMaxSize),
        ThumbnailSize = config.AnalysisSize,
        MonitorWeights = config.MonitorWeights ?? new Dictionary<string, int>()
    }.Normalized();

    public void WriteTo(AppConfig config)
    {
        config.Letterbox = FormatLetterbox(Letterbox.Mode);
        config.LetterboxDarkThreshold = Letterbox.DarkThreshold;
        config.LetterboxLineShare = Letterbox.LineSharePercent;
        config.LetterboxMaxSize = Letterbox.MaxBarPercent;
        config.AnalysisSize = ThumbnailSize;
        config.MonitorWeights = MonitorWeights.Count > 0 ? new Dictionary<string, int>(MonitorWeights) : null;
    }
}
