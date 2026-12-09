// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using System.Globalization;

namespace GoveeScreenV2.Core;

/// <summary>Ce que montre la lampe avec la couleur fixe.</summary>
public enum FixedColorMode
{
    /// <summary>Lampe éteinte (rallumée seulement pour une application en plein écran).</summary>
    Off,
    /// <summary>Couleur RVB.</summary>
    Color,
    /// <summary>Blanc à une température donnée (LED blanches de la lampe).</summary>
    White
}

/// <summary>
/// Couleur fixe : source de la lampe à la place des écrans. Lampe éteinte, couleur RVB ou blanc
/// (température en kelvins), avec sa propre luminosité. Pure, donc testable.
/// </summary>
public sealed record FixedColor(FixedColorMode Mode, byte R, byte G, byte B, int Kelvin, int Brightness)
{
    public const int MinKelvin = 2200;
    public const int MaxKelvin = 6500;
    public const int DefaultKelvin = 2700;
    public const int DefaultBrightness = 80;
    public const string DefaultHex = "#FF7A1A";

    /// <summary>Couleur fixe décrite par la configuration (valeurs invalides ramenées aux valeurs par défaut).</summary>
    public static FixedColor FromConfig(AppConfig config)
    {
        if (!TryParseHex(config.FixedColor, out byte r, out byte g, out byte b))
            TryParseHex(DefaultHex, out r, out g, out b);
        return new FixedColor(ParseMode(config.FixedColorMode), r, g, b,
            Math.Clamp(config.FixedColorKelvin, MinKelvin, MaxKelvin),
            Math.Clamp(config.FixedColorBrightness, 1, 100));
    }

    // ===== Valeurs de config.json =====

    public static FixedColorMode ParseMode(string? value) => value switch
    {
        "color" => FixedColorMode.Color,
        "white" => FixedColorMode.White,
        _ => FixedColorMode.Off
    };

    public static string FormatMode(FixedColorMode mode) => mode switch
    {
        FixedColorMode.Color => "color",
        FixedColorMode.White => "white",
        _ => "off"
    };

    /// <summary>« #RRGGBB » ou « RRGGBB » (espaces tolérés autour).</summary>
    public static bool TryParseHex(string? text, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        var hex = (text ?? "").Trim().TrimStart('#');
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value))
            return false;
        r = (byte)(value >> 16);
        g = (byte)(value >> 8);
        b = (byte)value;
        return true;
    }

    public static string ToHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    public string Hex => ToHex(R, G, B);

    /// <summary>Couleur à afficher dans l'interface : la couleur RVB, ou l'approximation du blanc.</summary>
    public (byte R, byte G, byte B) DisplayColor => Mode == FixedColorMode.White ? KelvinToRgb(Kelvin) : (R, G, B);

    /// <summary>
    /// Couleur approchée d'un blanc de température donnée (rayonnement du corps noir, d'après
    /// l'approximation de Tanner Helland) : pour l'aperçu, et pour les lampes sans LED blanches.
    /// </summary>
    public static (byte R, byte G, byte B) KelvinToRgb(int kelvin)
    {
        double t = Math.Clamp(kelvin, 1000, 40000) / 100.0;
        double r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        double g = t <= 66
            ? 99.4708025861 * Math.Log(t) - 161.1195681661
            : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        double b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        return (ToByte(r), ToByte(g), ToByte(b));
    }

    /// <summary>Teinte (0–360) et saturation (0–1) à pleine valeur : ce que règlent les curseurs.</summary>
    public static (byte R, byte G, byte B) FromHueSaturation(double hue, double saturation)
    {
        hue = ((hue % 360) + 360) % 360;
        saturation = Math.Clamp(saturation, 0, 1);
        double c = saturation;
        double x = c * (1 - Math.Abs(hue / 60 % 2 - 1));
        double m = 1 - c;
        var (r, g, b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return (ToByte((r + m) * 255), ToByte((g + m) * 255), ToByte((b + m) * 255));
    }

    /// <summary>Teinte (0–360) et saturation (0–1) d'une couleur ; la valeur (luminosité) est ignorée.</summary>
    public static (double Hue, double Saturation) ToHueSaturation(byte r, byte g, byte b)
    {
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double delta = max - min;
        if (max <= 0 || delta <= 0)
            return (0, 0);
        double hue = max == r ? 60 * (((g - b) / delta) % 6)
                   : max == g ? 60 * ((b - r) / delta + 2)
                   : 60 * ((r - g) / delta + 4);
        if (hue < 0)
            hue += 360;
        return (hue, delta / max);
    }

    private static byte ToByte(double value) => (byte)Math.Round(Math.Clamp(value, 0, 255));
}

/// <summary>
/// Source de la lampe : des écrans (au moins un) ou la couleur fixe, jamais les deux. Une
/// sélection d'écrans vide veut dire « couleur fixe ». Pure, donc testable.
/// </summary>
public static class SourceSelection
{
    /// <summary>Coche ou décoche un écran : décocher le dernier passe à la couleur fixe (liste vide).</summary>
    /// <param name="all">Écrans branchés, dans l'ordre d'affichage.</param>
    /// <param name="selected">Écrans choisis (vide = couleur fixe).</param>
    public static IReadOnlyList<T> SetScreen<T>(IReadOnlyList<T> all, IReadOnlyList<T> selected, T screen, bool select)
    {
        var current = selected.ToList();
        if (select == current.Contains(screen))
            return selected;
        if (select)
            current.Add(screen);
        else
            current.Remove(screen);
        return all.Where(current.Contains).ToList();
    }

    /// <summary>
    /// Coche ou décoche la couleur fixe. La décocher revient aux écrans choisis avant elle
    /// (<paramref name="remembered"/>), à défaut au premier écran ; null s'il n'y a aucun écran
    /// (la couleur fixe reste).
    /// </summary>
    public static IReadOnlyList<T>? SetFixed<T>(IReadOnlyList<T> all, IReadOnlyList<T> selected, IReadOnlyList<T> remembered, bool select)
    {
        if (select)
            return Array.Empty<T>();
        if (selected.Count > 0)
            return selected;
        var back = all.Where(remembered.Contains).ToList();
        if (back.Count == 0 && all.Count > 0)
            back.Add(all[0]);
        return back.Count > 0 ? back : null;
    }
}

/// <summary>Couleurs personnelles de la couleur fixe, après les couleurs prêtes.</summary>
public static class CustomColors
{
    public const int Max = 20;

    /// <summary>Codes valides, en majuscules, sans doublon, au plus <see cref="Max"/>.</summary>
    public static List<string> Normalize(IEnumerable<string>? colors)
    {
        var result = new List<string>();
        foreach (var text in colors ?? Enumerable.Empty<string>())
        {
            if (!FixedColor.TryParseHex(text, out byte r, out byte g, out byte b))
                continue;
            string hex = FixedColor.ToHex(r, g, b);
            if (!result.Contains(hex))
                result.Add(hex);
            if (result.Count == Max)
                break;
        }
        return result;
    }

    /// <summary>La couleur peut être ajoutée : ni déjà là, ni couleur prête, et de la place.</summary>
    public static bool CanAdd(IReadOnlyList<string> colors, IEnumerable<string> presets, string hex) =>
        FixedColor.TryParseHex(hex, out _, out _, out _) && colors.Count < Max &&
        !colors.Contains(hex, StringComparer.OrdinalIgnoreCase) &&
        !presets.Contains(hex, StringComparer.OrdinalIgnoreCase);

    public static List<string> Add(IEnumerable<string>? colors, string hex) =>
        Normalize((colors ?? Enumerable.Empty<string>()).Append(hex));

    public static List<string> Remove(IEnumerable<string>? colors, string hex) =>
        Normalize((colors ?? Enumerable.Empty<string>()).Where(c => !string.Equals(c, hex, StringComparison.OrdinalIgnoreCase)));
}
