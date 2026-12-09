namespace GoveeScreenV2.Core;

public readonly record struct FrameColor(byte R, byte G, byte B, double BrightnessPercent);

/// <summary>Couleur envoyée à la lampe : moyenne de l'image ou teinte dominante.</summary>
public enum ColorMode
{
    Average,
    Dominant
}

/// <summary>
/// Seuils de la couleur dominante. Un pixel a une teinte si l'écart entre ses composantes atteint
/// <paramref name="MinChroma"/> et sa composante la plus forte <paramref name="MinValue"/> (sur 255).
/// Entre <paramref name="MinColorShare"/> et <paramref name="FullColorShare"/> de pixels colorés, la
/// couleur glisse de la moyenne vers la teinte dominante.
/// </summary>
public readonly record struct DominantThresholds(int MinChroma, int MinValue, double MinColorShare, double FullColorShare)
{
    public static readonly DominantThresholds Default = new(32, 40, 0.02, 0.15);

    /// <summary>
    /// Seuils d'une sensibilité de 0 à 100 : 50 donne <see cref="Default"/>. Chaque tranche de 25 en
    /// plus divise par deux les parts de pixels colorés nécessaires (la teinte dominante l'emporte
    /// plus tôt) et abaisse les seuils d'un pixel d'un facteur √2 (des pixels plus pâles ou plus
    /// sombres comptent) ; en moins, l'inverse.
    /// </summary>
    public static DominantThresholds FromSensitivity(int sensitivity)
    {
        double factor = Math.Pow(2, (50 - Math.Clamp(sensitivity, 0, 100)) / 25.0);
        double pixel = Math.Sqrt(factor);
        return new DominantThresholds(
            (int)Math.Round(Default.MinChroma * pixel),
            (int)Math.Round(Default.MinValue * pixel),
            Default.MinColorShare * factor,
            Math.Min(Default.FullColorShare * factor, 1));
    }
}

/// <summary>
/// Mesures d'une miniature (un écran), combinables entre écrans par <see cref="FrameAnalyzer.Combine"/>.
/// Réutilisable d'une frame à l'autre : aucune allocation par frame.
/// </summary>
public sealed class FrameStats
{
    internal const int HueBins = 36;              // Teintes regroupées par tranches de 10°

    /// <summary>Moyenne exacte de la zone utile (hors bandes noires), 0 pour une image noire.</summary>
    public double R { get; internal set; }
    public double G { get; internal set; }
    public double B { get; internal set; }

    internal long Pixels;                         // pixels de la zone utile, 0 = image entièrement noire
    internal long Colorful;                       // pixels assez vifs pour avoir une teinte
    internal bool HasHues;                        // histogramme rempli (mode dominante)
    internal DominantThresholds Thresholds;       // seuils d'un pixel coloré utilisés pour l'histogramme
    internal readonly double[] Weight = new double[HueBins];
    internal readonly double[] SumR = new double[HueBins];
    internal readonly double[] SumG = new double[HueBins];
    internal readonly double[] SumB = new double[HueBins];

    /// <summary>Couleur moyenne de cet écran seul (écran noir, écran figé).</summary>
    public FrameColor Average => FrameAnalyzer.ToColor(R, G, B);

    /// <summary>Histogramme des teintes mesuré avec ces seuils (sinon il faut remesurer la miniature).</summary>
    internal bool HasHuesFor(DominantThresholds thresholds) =>
        HasHues && Thresholds.MinChroma == thresholds.MinChroma && Thresholds.MinValue == thresholds.MinValue;
}

/// <summary>
/// Analyse la miniature BGRA : détection des bandes noires (letterbox) haut/bas,
/// puis couleur (moyenne ou dominante) et luminance (Rec. 709) sur la zone utile.
/// Plusieurs écrans : chacun est mesuré à part (ses bandes noires, sa zone utile), puis les
/// mesures sont combinées avec le même poids par écran, quelle que soit sa résolution.
/// </summary>
public static class FrameAnalyzer
{
    private const int DarkThreshold = 22;      // Canal < 22/255 = pixel sombre
    private const double DarkRowTolerance = 0.97; // Une ligne est "bande noire" si ≥97% de pixels sombres

    // Couleur dominante : seuils dans DominantThresholds (par défaut : pixel gris sous 32/255 d'écart
    // entre composantes, trop sombre sous 40/255 ; moyenne sous 2 % de pixels colorés, dominante seule
    // à partir de 15 %)
    private const int HueBins = FrameStats.HueBins;

    public static FrameColor Analyze(byte[] bgra, int width, int height, ColorMode mode = ColorMode.Average,
        DominantThresholds? thresholds = null) =>
        Analyze(bgra, width, height, mode, out _, thresholds);

    /// <param name="average">
    /// Couleur moyenne de l'image, quel que soit le mode : c'est elle qui dit si l'image a changé
    /// (écran figé, écran noir). La teinte dominante, plus stable, resterait identique pendant
    /// un film à la teinte constante.
    /// </param>
    public static FrameColor Analyze(byte[] bgra, int width, int height, ColorMode mode, out FrameColor average,
        DominantThresholds? thresholds = null)
    {
        var stats = new FrameStats();
        Measure(bgra, width, height, mode == ColorMode.Dominant, stats, thresholds);
        return Combine(new[] { stats }, mode, out average, thresholds);
    }

    /// <summary>
    /// Mesure une miniature dans <paramref name="stats"/> : moyenne de la zone utile et, si
    /// <paramref name="hues"/>, histogramme des teintes pour la couleur dominante.
    /// </summary>
    public static void Measure(byte[] bgra, int width, int height, bool hues, FrameStats stats,
        DominantThresholds? thresholds = null)
    {
        // Détection des lignes sombres contiguës en haut et en bas (au plus 1/3 de l'image chacune)
        int maxBar = height / 3;
        int skipTop = CountDarkRows(bgra, width, 0, 1, maxBar);
        int skipBottom = CountDarkRows(bgra, width, height - 1, -1, maxBar);

        int startY = skipTop;
        int endY = height - skipBottom;
        stats.HasHues = false;
        stats.Colorful = 0;
        if (endY <= startY)
        {
            // Image entièrement noire
            stats.R = stats.G = stats.B = 0;
            stats.Pixels = 0;
            return;
        }

        long sumR = 0, sumG = 0, sumB = 0;
        for (int y = startY; y < endY; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                sumB += bgra[i];
                sumG += bgra[i + 1];
                sumR += bgra[i + 2];
            }
        }

        long count = (long)(endY - startY) * width;
        stats.Pixels = count;
        stats.R = sumR / (double)count;
        stats.G = sumG / (double)count;
        stats.B = sumB / (double)count;
        if (hues)
            MeasureHues(bgra, width, startY, endY, stats, thresholds ?? DominantThresholds.Default);
    }

    /// <summary>
    /// Couleur de plusieurs écrans, chacun avec le même poids : moyenne des moyennes et, en
    /// mode dominante, histogrammes de teintes ramenés à la surface de chaque écran puis additionnés.
    /// Un seul écran donne le résultat de l'analyse d'une seule image.
    /// </summary>
    public static FrameColor Combine(IReadOnlyList<FrameStats> screens, ColorMode mode, out FrameColor average,
        DominantThresholds? thresholds = null)
    {
        if (screens.Count == 0)
        {
            average = new FrameColor(0, 0, 0, 0);
            return average;
        }

        double r = 0, g = 0, b = 0;
        bool anyContent = false;
        foreach (var screen in screens)
        {
            r += screen.R;
            g += screen.G;
            b += screen.B;
            anyContent |= screen.Pixels > 0;
        }
        average = ToColor(r / screens.Count, g / screens.Count, b / screens.Count);
        if (mode != ColorMode.Dominant || !anyContent)
            return average;

        var (dr, dg, db) = Dominant(screens, (average.R, average.G, average.B), thresholds ?? DominantThresholds.Default);
        // La luminosité suit toujours l'image entière : seule la teinte change d'un mode à l'autre
        return new FrameColor(dr, dg, db, average.BrightnessPercent);
    }

    internal static FrameColor ToColor(double r, double g, double b)
    {
        byte br = (byte)Math.Floor(r), bg = (byte)Math.Floor(g), bb = (byte)Math.Floor(b);
        double brightness = (0.2126 * br + 0.7152 * bg + 0.0722 * bb) / 255.0 * 100.0;
        return new FrameColor(br, bg, bb, brightness);
    }

    /// <summary>
    /// Histogramme des teintes des pixels colorés de la zone utile, pondéré par leur saturation (chroma).
    /// </summary>
    private static void MeasureHues(byte[] bgra, int width, int startY, int endY, FrameStats stats, DominantThresholds thresholds)
    {
        int minChroma = thresholds.MinChroma, minValue = thresholds.MinValue;
        Span<double> weight = stats.Weight;
        Span<double> sumR = stats.SumR;
        Span<double> sumG = stats.SumG;
        Span<double> sumB = stats.SumB;
        weight.Clear();
        sumR.Clear();
        sumG.Clear();
        sumB.Clear();
        long colorful = 0;

        for (int y = startY; y < endY; y++)
        {
            int row = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
                int max = Math.Max(r, Math.Max(g, b));
                int chroma = max - Math.Min(r, Math.Min(g, b));
                if (chroma < minChroma || max < minValue)
                    continue;

                // Teinte dans [0, 6) (secteurs de 60°)
                double hue = max == r ? (g - b) / (double)chroma
                           : max == g ? (b - r) / (double)chroma + 2
                           : (r - g) / (double)chroma + 4;
                if (hue < 0)
                    hue += 6;
                int bin = (int)(hue * HueBins / 6) % HueBins;

                weight[bin] += chroma;
                sumR[bin] += r * chroma;
                sumG[bin] += g * chroma;
                sumB[bin] += b * chroma;
                colorful++;
            }
        }
        stats.Colorful = colorful;
        stats.HasHues = true;
        stats.Thresholds = thresholds;
    }

    /// <summary>
    /// Teinte vive la plus présente : histogramme des teintes des pixels colorés, pondéré par
    /// leur saturation (chroma), lu par fenêtres de trois tranches voisines pour ne pas couper
    /// une teinte en deux. Peu de pixels colorés (document, image grise) : on glisse
    /// progressivement vers la moyenne, sans saut d'une image à l'autre.
    /// Plusieurs écrans : chaque histogramme est ramené à la surface utile de son écran
    /// (un écran 4K ne pèse pas plus qu'un écran 1080p).
    /// </summary>
    private static (byte R, byte G, byte B) Dominant(IReadOnlyList<FrameStats> screens, (byte R, byte G, byte B) average,
        DominantThresholds thresholds)
    {
        Span<double> weight = stackalloc double[HueBins];
        Span<double> sumR = stackalloc double[HueBins];
        Span<double> sumG = stackalloc double[HueBins];
        Span<double> sumB = stackalloc double[HueBins];
        double share = 0;
        bool anyColorful = false;

        foreach (var screen in screens)
        {
            if (!screen.HasHues || screen.Pixels == 0 || screen.Colorful == 0)
                continue;
            anyColorful = true;
            // Un seul écran : sommes brutes, à l'identique de l'analyse d'une seule image
            double scale = screens.Count == 1 ? 1 : 1.0 / screen.Pixels;
            for (int bin = 0; bin < HueBins; bin++)
            {
                weight[bin] += screen.Weight[bin] * scale;
                sumR[bin] += screen.SumR[bin] * scale;
                sumG[bin] += screen.SumG[bin] * scale;
                sumB[bin] += screen.SumB[bin] * scale;
            }
            share += screen.Colorful / (double)screen.Pixels;
        }
        if (!anyColorful)
            return average;
        share /= screens.Count;

        int best = 0;
        double bestScore = -1;
        for (int bin = 0; bin < HueBins; bin++)
        {
            double score = weight[(bin + HueBins - 1) % HueBins] + weight[bin] + weight[(bin + 1) % HueBins];
            if (score > bestScore)
                (best, bestScore) = (bin, score);
        }

        double w = 0, dr = 0, dg = 0, db = 0;
        for (int k = -1; k <= 1; k++)
        {
            int bin = (best + k + HueBins) % HueBins;
            w += weight[bin];
            dr += sumR[bin];
            dg += sumG[bin];
            db += sumB[bin];
        }

        double span = Math.Max(thresholds.FullColorShare - thresholds.MinColorShare, 1e-9);
        double t = Math.Clamp((share - thresholds.MinColorShare) / span, 0, 1);
        return (Mix(average.R, dr / w, t), Mix(average.G, dg / w, t), Mix(average.B, db / w, t));
    }

    private static byte Mix(byte from, double to, double t) =>
        (byte)Math.Clamp(Math.Round(from + (to - from) * t), 0, 255);

    private static int CountDarkRows(byte[] bgra, int width, int startRow, int step, int maxRows)
    {
        int dark = 0;
        for (int n = 0; n < maxRows; n++)
        {
            int y = startRow + n * step;
            int row = y * width * 4;
            int darkPixels = 0;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                if (bgra[i] < DarkThreshold && bgra[i + 1] < DarkThreshold && bgra[i + 2] < DarkThreshold)
                    darkPixels++;
            }
            if (darkPixels / (double)width < DarkRowTolerance)
                break;
            dark++;
        }
        return dark;
    }
}
