// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

namespace GoveeScreenV2.Core;

/// <summary>
/// Rendu de l'écran sur la lampe : luminosité (intensité, bornes, luminosité fixe), couleur
/// (moyenne ou dominante, corrections), lissage et seuils d'envoi. Les valeurs par défaut
/// redonnent le rendu d'avant ces réglages. Pur, donc testable.
/// La luminosité et les corrections de couleur ne s'appliquent qu'à la couleur de l'écran ;
/// le lissage et les seuils d'envoi valent aussi pour la couleur fixe.
/// </summary>
public sealed record RenderSettings
{
    public const int MinMultiplier = 10, MaxMultiplier = 400, DefaultMultiplier = 100;
    public const int MaxSaturation = 200;
    public const double MinGamma = 0.5, MaxGamma = 3.0;
    public const int MinSmoothingMs = 50, MaxSmoothingMs = 2000;

    /// <summary>95 % du chemin en 230 ms : le lissage d'avant (35 % par tranche de 33 ms).</summary>
    public const int DefaultSmoothingMs = 230;

    public const int MinSendThreshold = 1, MaxSendThreshold = 10, DefaultSendThreshold = 2;
    public const int DefaultDominantSensitivity = 50;

    public const int MinFullColorStrength = 10;

    /// <summary>
    /// Couleur pleine : seules les couleurs qui ont une teinte sont poussées. Sous cet écart entre
    /// composantes (sur 255), la couleur est neutre et reste telle quelle : le noir et le gris
    /// foncé d'une image sombre ne deviennent pas du blanc, le bruit d'une image presque noire
    /// (1/255 de rouge) pas un rouge vif.
    /// </summary>
    private const double FullColorNeutralChroma = 8;

    /// <summary>À partir de cet écart entre composantes (sur 255), la couleur est poussée entièrement.</summary>
    private const double FullColorChroma = 48;

    public static readonly RenderSettings Default = new();

    // ===== Luminosité =====

    /// <summary>Intensité : pourcentage appliqué à la luminosité de l'image (10–400).</summary>
    public int Multiplier { get; init; } = DefaultMultiplier;

    /// <summary>La lampe reste à <see cref="MaxBrightness"/>, quelle que soit l'image (l'ancien « Max »).</summary>
    public bool FixedBrightness { get; init; }

    /// <summary>Luminosité minimale de la lampe en pourcentage (0–100).</summary>
    public int MinBrightness { get; init; }

    /// <summary>Luminosité maximale de la lampe en pourcentage (1–100).</summary>
    public int MaxBrightness { get; init; } = 100;

    // ===== Couleur =====

    public ColorMode ColorMode { get; init; } = ColorMode.Average;

    /// <summary>Sensibilité de la couleur dominante (0–100, 50 = seuils d'origine).</summary>
    public int DominantSensitivity { get; init; } = DefaultDominantSensitivity;

    /// <summary>Saturation en pourcentage (0–200, 100 = inchangée).</summary>
    public int Saturation { get; init; } = 100;

    /// <summary>Gamma des composantes (0,5–3, 1 = inchangé ; au-dessus, couleurs plus franches et plus sombres).</summary>
    public double Gamma { get; init; } = 1.0;

    /// <summary>Couleur portée à pleine intensité : la luminosité seule rend l'obscurité de l'image.</summary>
    public bool FullColor { get; init; }

    /// <summary>Intensité de la couleur pleine en pourcentage (10–100) : part du chemin vers la pleine intensité.</summary>
    public int FullColorStrength { get; init; } = 100;

    /// <summary>Balance des blancs : gain de chaque composante en pourcentage (0–100).</summary>
    public int WhiteRed { get; init; } = 100;
    public int WhiteGreen { get; init; } = 100;
    public int WhiteBlue { get; init; } = 100;

    // ===== Transitions et envoi =====

    public bool Smooth { get; init; } = true;

    /// <summary>Durée du lissage : temps pour faire 95 % du chemin vers la couleur visée (50–2000 ms).</summary>
    public int SmoothingMs { get; init; } = DefaultSmoothingMs;

    /// <summary>Précision des envois (1–10) : écart minimal avant d'envoyer une couleur à la lampe.</summary>
    public int SendThreshold { get; init; } = DefaultSendThreshold;

    /// <summary>Valeurs ramenées dans leurs plages ; la luminosité minimale ne dépasse pas la maximale.</summary>
    public RenderSettings Normalized()
    {
        int max = Math.Clamp(MaxBrightness, 1, 100);
        return this with
        {
            Multiplier = Math.Clamp(Multiplier, MinMultiplier, MaxMultiplier),
            MaxBrightness = max,
            MinBrightness = Math.Clamp(MinBrightness, 0, max),
            ColorMode = ColorMode == ColorMode.Dominant ? ColorMode.Dominant : ColorMode.Average,
            DominantSensitivity = Math.Clamp(DominantSensitivity, 0, 100),
            Saturation = Math.Clamp(Saturation, 0, MaxSaturation),
            Gamma = double.IsFinite(Gamma) ? Math.Round(Math.Clamp(Gamma, MinGamma, MaxGamma), 2) : 1.0,
            FullColorStrength = Math.Clamp(FullColorStrength, MinFullColorStrength, 100),
            WhiteRed = Math.Clamp(WhiteRed, 0, 100),
            WhiteGreen = Math.Clamp(WhiteGreen, 0, 100),
            WhiteBlue = Math.Clamp(WhiteBlue, 0, 100),
            SmoothingMs = Math.Clamp(SmoothingMs, MinSmoothingMs, MaxSmoothingMs),
            SendThreshold = Math.Clamp(SendThreshold, MinSendThreshold, MaxSendThreshold)
        };
    }

    // ===== Calculs =====

    /// <summary>
    /// Luminosité de la lampe (en %) pour une image de luminosité <paramref name="imagePercent"/> :
    /// multipliée par l'intensité puis bornée, ou la luminosité maximale si elle est fixe.
    /// </summary>
    public double Brightness(double imagePercent) =>
        FixedBrightness
            ? MaxBrightness
            : Math.Max(MinBrightness, Math.Min(MaxBrightness, imagePercent * Multiplier / 100.0));

    /// <summary>Aucune correction de couleur : la couleur de l'image est envoyée telle quelle.</summary>
    public bool IsNeutralColor =>
        Saturation == 100 && Gamma == 1.0 && !FullColor && WhiteRed == 100 && WhiteGreen == 100 && WhiteBlue == 100;

    /// <summary>
    /// Couleur corrigée, dans l'ordre : saturation, gamma, couleur pleine, balance des blancs
    /// (réglage propre à la lampe, en dernier). Valeurs entre 0 et 255, non arrondies (lissage).
    /// </summary>
    public (double R, double G, double B) CorrectColor(byte red, byte green, byte blue)
    {
        double r = red, g = green, b = blue;
        if (IsNeutralColor)
            return (r, g, b);

        if (Saturation != 100)
            (r, g, b) = Saturate(r, g, b, Saturation / 100.0);
        if (Gamma != 1.0)
        {
            r = 255 * Math.Pow(r / 255, Gamma);
            g = 255 * Math.Pow(g / 255, Gamma);
            b = 255 * Math.Pow(b / 255, Gamma);
        }
        if (FullColor)
            (r, g, b) = Fill(r, g, b, FullColorStrength / 100.0);
        r *= WhiteRed / 100.0;
        g *= WhiteGreen / 100.0;
        b *= WhiteBlue / 100.0;
        return (Math.Clamp(r, 0, 255), Math.Clamp(g, 0, 255), Math.Clamp(b, 0, 255));
    }

    /// <summary>
    /// Saturation (au sens TSV) multipliée par <paramref name="factor"/>, plafonnée à 100 % : la
    /// teinte et la composante la plus forte ne changent pas. Noir et gris restent tels quels.
    /// </summary>
    private static (double R, double G, double B) Saturate(double r, double g, double b, double factor)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        if (max <= 0 || max - min <= 0)
            return (r, g, b);
        double saturation = (max - min) / max;
        double scale = Math.Min(saturation * factor, 1) / saturation;
        return (max - (max - r) * scale, max - (max - g) * scale, max - (max - b) * scale);
    }

    /// <summary>
    /// Composante la plus forte portée vers 255 (jusqu'au bout à <paramref name="strength"/> = 1),
    /// teinte et saturation gardées. Noir, gris et blanc n'ont pas de teinte : ils restent tels quels,
    /// et une couleur peu marquée n'est poussée qu'en partie.
    /// </summary>
    private static (double R, double G, double B) Fill(double r, double g, double b, double strength)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double colored = Math.Clamp((max - min - FullColorNeutralChroma) / (FullColorChroma - FullColorNeutralChroma), 0, 1);
        if (max <= 0 || colored <= 0)
            return (r, g, b);
        double gain = 1 + (255 / max - 1) * colored * strength;
        return (r * gain, g * gain, b * gain);
    }

    /// <summary>Part du chemin vers la couleur visée parcourue en <paramref name="elapsedMs"/> (95 % en <see cref="SmoothingMs"/>).</summary>
    public double SmoothingAlpha(double elapsedMs) => 1 - Math.Pow(0.05, elapsedMs / SmoothingMs);

    /// <summary>Écart par composante (sur 255) à partir duquel une couleur est envoyée.</summary>
    public int ColorThreshold => SendThreshold;

    /// <summary>Écart de luminosité (en %) au-delà duquel elle est envoyée.</summary>
    public double BrightnessThreshold => SendThreshold / 2.0;

    /// <summary>Seuils de la couleur dominante tirés de la sensibilité.</summary>
    public DominantThresholds Dominant => DominantThresholds.FromSensitivity(DominantSensitivity);

    // ===== Raccourcis d'intensité (accueil d'avant, menu de l'icône) =====

    /// <summary>Raccourci correspondant : 1 = 50 %, 2 = 100 %, 3 = 200 %, 4 = Max (luminosité fixe), null sinon.</summary>
    public int? Preset => FixedBrightness ? 4 : Multiplier switch { 50 => 1, 100 => 2, 200 => 3, _ => null };

    /// <summary>Applique un raccourci d'intensité (1 à 4) ; Max fixe la luminosité à la luminosité maximale.</summary>
    public RenderSettings WithPreset(int level) => level switch
    {
        1 => this with { Multiplier = 50, FixedBrightness = false },
        3 => this with { Multiplier = 200, FixedBrightness = false },
        4 => this with { FixedBrightness = true },
        _ => this with { Multiplier = 100, FixedBrightness = false }
    };

    /// <summary>Palier le plus proche, pour la clé BrightnessLevel que lisent les versions d'avant ces réglages.</summary>
    public int LegacyLevel => FixedBrightness ? 4 : Multiplier <= 70 ? 1 : Multiplier < 150 ? 2 : 3;

    // ===== config.json =====

    public static ColorMode ParseColorMode(string? value) =>
        value == "dominant" ? ColorMode.Dominant : ColorMode.Average;

    public static string FormatColorMode(ColorMode mode) => mode == ColorMode.Dominant ? "dominant" : "average";

    /// <summary>
    /// Rendu décrit par la configuration. Clés de l'intensité absentes (config d'une version
    /// d'avant) : déduites de BrightnessLevel (1 = 50 %, 2 = 100 %, 3 = 200 %, 4 = Max).
    /// </summary>
    public static RenderSettings FromConfig(AppConfig config) => new RenderSettings
    {
        Multiplier = config.BrightnessMultiplier ?? config.BrightnessLevel switch { 1 => 50, 3 => 200, _ => 100 },
        FixedBrightness = config.BrightnessFixed ?? config.BrightnessLevel == 4,
        MinBrightness = config.BrightnessMin,
        MaxBrightness = config.BrightnessMax,
        ColorMode = ParseColorMode(config.ColorMode),
        DominantSensitivity = config.DominantSensitivity,
        Saturation = config.ColorSaturation,
        Gamma = config.ColorGamma,
        FullColor = config.ColorFull,
        FullColorStrength = config.ColorFullStrength,
        WhiteRed = config.WhiteBalanceRed,
        WhiteGreen = config.WhiteBalanceGreen,
        WhiteBlue = config.WhiteBalanceBlue,
        Smooth = config.SmoothTransitions,
        SmoothingMs = config.SmoothingMs,
        SendThreshold = config.SendThreshold
    }.Normalized();

    /// <summary>Écrit le rendu dans la configuration (BrightnessLevel au palier le plus proche).</summary>
    public void WriteTo(AppConfig config)
    {
        config.BrightnessMultiplier = Multiplier;
        config.BrightnessFixed = FixedBrightness;
        config.BrightnessLevel = LegacyLevel;
        config.BrightnessMin = MinBrightness;
        config.BrightnessMax = MaxBrightness;
        config.ColorMode = FormatColorMode(ColorMode);
        config.DominantSensitivity = DominantSensitivity;
        config.ColorSaturation = Saturation;
        config.ColorGamma = Gamma;
        config.ColorFull = FullColor;
        config.ColorFullStrength = FullColorStrength;
        config.WhiteBalanceRed = WhiteRed;
        config.WhiteBalanceGreen = WhiteGreen;
        config.WhiteBalanceBlue = WhiteBlue;
        config.SmoothTransitions = Smooth;
        config.SmoothingMs = SmoothingMs;
        config.SendThreshold = SendThreshold;
    }
}
