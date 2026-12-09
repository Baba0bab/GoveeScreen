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
/// Analyse la miniature BGRA : détection des bandes noires (en haut et en bas, et sur les côtés
/// selon <see cref="LetterboxSettings"/>), puis couleur (moyenne ou dominante) et luminance
/// (Rec. 709) sur la zone utile.
/// Plusieurs écrans : chacun est mesuré à part (ses bandes noires, sa zone utile), puis les
/// mesures sont combinées avec le poids de chaque écran (le même par défaut), quelle que soit
/// sa résolution.
/// </summary>
public static class FrameAnalyzer
{
    // Couleur dominante : seuils dans DominantThresholds (par défaut : pixel gris sous 32/255 d'écart
    // entre composantes, trop sombre sous 40/255 ; moyenne sous 2 % de pixels colorés, dominante seule
    // à partir de 15 %)
    private const int HueBins = FrameStats.HueBins;

    public static FrameColor Analyze(byte[] bgra, int width, int height, ColorMode mode = ColorMode.Average,
        DominantThresholds? thresholds = null, LetterboxSettings? letterbox = null) =>
        Analyze(bgra, width, height, mode, out _, thresholds, letterbox);

    /// <param name="average">
    /// Couleur moyenne de l'image, quel que soit le mode : c'est elle qui dit si l'image a changé
    /// (écran figé, écran noir). La teinte dominante, plus stable, resterait identique pendant
    /// un film à la teinte constante.
    /// </param>
    public static FrameColor Analyze(byte[] bgra, int width, int height, ColorMode mode, out FrameColor average,
        DominantThresholds? thresholds = null, LetterboxSettings? letterbox = null)
    {
        var stats = new FrameStats();
        Measure(bgra, width, height, mode == ColorMode.Dominant, stats, thresholds, letterbox);
        return Combine(new[] { stats }, mode, out average, thresholds);
    }

    /// <summary>
    /// Mesure une miniature dans <paramref name="stats"/> : moyenne de la zone utile et, si
    /// <paramref name="hues"/>, histogramme des teintes pour la couleur dominante.
    /// </summary>
    public static void Measure(byte[] bgra, int width, int height, bool hues, FrameStats stats,
        DominantThresholds? thresholds = null, LetterboxSettings? letterbox = null)
    {
        // Lignes sombres contiguës en haut et en bas, puis colonnes sombres à gauche et à droite
        // de la zone restante (au plus MaxBarPercent de l'image de chaque côté)
        var bars = letterbox ?? LetterboxSettings.Default;
        int startY = 0, endY = height, startX = 0, endX = width;
        if (bars.Mode != LetterboxMode.Off)
        {
            int maxBar = bars.MaxBar(height);
            startY = CountDarkLines(bgra, width, 0, height, 0, 1, maxBar, vertical: false, bars);
            endY = height - CountDarkLines(bgra, width, 0, height, height - 1, -1, maxBar, vertical: false, bars);
            if (bars.Mode == LetterboxMode.All && endY > startY)
            {
                int maxSide = bars.MaxBar(width);
                startX = CountDarkLines(bgra, width, startY, endY, 0, 1, maxSide, vertical: true, bars);
                endX = width - CountDarkLines(bgra, width, startY, endY, width - 1, -1, maxSide, vertical: true, bars);
            }
        }

        stats.HasHues = false;
        stats.Colorful = 0;
        if (endY <= startY || endX <= startX)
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
            for (int x = startX; x < endX; x++)
            {
                int i = row + x * 4;
                sumB += bgra[i];
                sumG += bgra[i + 1];
                sumR += bgra[i + 2];
            }
        }

        long count = (long)(endY - startY) * (endX - startX);
        stats.Pixels = count;
        stats.R = sumR / (double)count;
        stats.G = sumG / (double)count;
        stats.B = sumB / (double)count;
        if (hues)
            MeasureHues(bgra, width, startY, endY, startX, endX, stats, thresholds ?? DominantThresholds.Default);
    }

    /// <summary>
    /// Couleur de plusieurs écrans : moyenne des moyennes pondérée par <paramref name="weights"/>
    /// (le même poids pour tous sans) et, en mode dominante, histogrammes de teintes ramenés à la
    /// surface de chaque écran, pondérés de même, puis additionnés.
    /// Un seul écran donne le résultat de l'analyse d'une seule image, quel que soit son poids.
    /// </summary>
    /// <param name="weights">Poids de chaque écran (même ordre que <paramref name="screens"/>), positifs.</param>
    public static FrameColor Combine(IReadOnlyList<FrameStats> screens, ColorMode mode, out FrameColor average,
        DominantThresholds? thresholds = null, IReadOnlyList<double>? weights = null)
    {
        if (screens.Count == 0)
        {
            average = new FrameColor(0, 0, 0, 0);
            return average;
        }
        if (screens.Count == 1 || weights is null || weights.Count != screens.Count)
            weights = null;   // poids égaux : calcul à l'identique d'avant les poids

        double r = 0, g = 0, b = 0, total = 0;
        bool anyContent = false;
        for (int i = 0; i < screens.Count; i++)
        {
            var screen = screens[i];
            double weight = weights?[i] ?? 1;
            r += screen.R * weight;
            g += screen.G * weight;
            b += screen.B * weight;
            total += weight;
            anyContent |= screen.Pixels > 0;
        }
        average = ToColor(r / total, g / total, b / total);
        if (mode != ColorMode.Dominant || !anyContent)
            return average;

        var (dr, dg, db) = Dominant(screens, (average.R, average.G, average.B), thresholds ?? DominantThresholds.Default, weights);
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
    private static void MeasureHues(byte[] bgra, int width, int startY, int endY, int startX, int endX,
        FrameStats stats, DominantThresholds thresholds)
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
            for (int x = startX; x < endX; x++)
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
    /// (un écran 4K ne pèse pas plus qu'un écran 1080p), puis multiplié par le poids de l'écran.
    /// </summary>
    private static (byte R, byte G, byte B) Dominant(IReadOnlyList<FrameStats> screens, (byte R, byte G, byte B) average,
        DominantThresholds thresholds, IReadOnlyList<double>? weights)
    {
        Span<double> weight = stackalloc double[HueBins];
        Span<double> sumR = stackalloc double[HueBins];
        Span<double> sumG = stackalloc double[HueBins];
        Span<double> sumB = stackalloc double[HueBins];
        double share = 0, total = 0;
        bool anyColorful = false;

        for (int i = 0; i < screens.Count; i++)
        {
            var screen = screens[i];
            double screenWeight = weights?[i] ?? 1;
            total += screenWeight;
            if (!screen.HasHues || screen.Pixels == 0 || screen.Colorful == 0)
                continue;
            anyColorful = true;
            // Un seul écran : sommes brutes, à l'identique de l'analyse d'une seule image
            double scale = screens.Count == 1 ? 1 : screenWeight / screen.Pixels;
            for (int bin = 0; bin < HueBins; bin++)
            {
                weight[bin] += screen.Weight[bin] * scale;
                sumR[bin] += screen.SumR[bin] * scale;
                sumG[bin] += screen.SumG[bin] * scale;
                sumB[bin] += screen.SumB[bin] * scale;
            }
            share += screenWeight * screen.Colorful / screen.Pixels;
        }
        if (!anyColorful)
            return average;
        share /= total;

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

    /// <summary>
    /// Lignes (ou colonnes si <paramref name="vertical"/>) sombres contiguës à partir de
    /// <paramref name="start"/>, dans le sens <paramref name="step"/>, au plus <paramref name="maxLines"/>.
    /// Une colonne n'est lue qu'entre les lignes <paramref name="fromRow"/> et <paramref name="toRow"/>
    /// (sous les bandes du haut, au-dessus de celles du bas).
    /// </summary>
    private static int CountDarkLines(byte[] bgra, int width, int fromRow, int toRow, int start, int step,
        int maxLines, bool vertical, LetterboxSettings bars)
    {
        int threshold = bars.DarkThreshold;
        double share = bars.LineSharePercent / 100.0;
        int length = vertical ? toRow - fromRow : width;
        int dark = 0;
        for (int n = 0; n < maxLines; n++)
        {
            int line = start + n * step;
            int darkPixels = 0;
            for (int k = 0; k < length; k++)
            {
                int i = vertical ? ((fromRow + k) * width + line) * 4 : (line * width + k) * 4;
                if (bgra[i] < threshold && bgra[i + 1] < threshold && bgra[i + 2] < threshold)
                    darkPixels++;
            }
            if (darkPixels / (double)length < share)
                break;
            dark++;
        }
        return dark;
    }
}
