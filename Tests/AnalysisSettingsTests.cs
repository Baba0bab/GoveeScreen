// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class LetterboxTests
{
    private const int W = 160, H = 90;

    private static byte[] Fill(byte r, byte g, byte b)
    {
        var bgra = new byte[W * H * 4];
        Paint(bgra, 0, W, 0, H, r, g, b);
        for (int i = 3; i < bgra.Length; i += 4)
            bgra[i] = 255;
        return bgra;
    }

    /// <summary>Paints the rectangle [fromX, toX) × [fromY, toY).</summary>
    private static void Paint(byte[] bgra, int fromX, int toX, int fromY, int toY, byte r, byte g, byte b)
    {
        for (int y = fromY; y < toY; y++)
            for (int x = fromX; x < toX; x++)
            {
                int i = (y * W + x) * 4;
                bgra[i] = b;
                bgra[i + 1] = g;
                bgra[i + 2] = r;
            }
    }

    private static FrameColor Analyze(byte[] bgra, LetterboxSettings letterbox, ColorMode mode = ColorMode.Average) =>
        FrameAnalyzer.Analyze(bgra, W, H, mode, letterbox: letterbox);

    private static LetterboxSettings With(LetterboxMode mode) => LetterboxSettings.Default with { Mode = mode };

    /// <summary>A 4:3 picture (blue) with black side bars inside a 16:9 frame.</summary>
    private static byte[] Pillarbox()
    {
        var bgra = Fill(0, 0, 0);
        Paint(bgra, 20, 140, 0, H, 0, 120, 240);
        return bgra;
    }

    [Fact]
    public void DefaultSettingsMatchTheOriginalDetection()
    {
        var film = Fill(0, 0, 0);
        Paint(film, 0, W, 12, 78, 0, 120, 240);

        Assert.Equal(FrameAnalyzer.Analyze(film, W, H), Analyze(film, LetterboxSettings.Default));
        Assert.Equal(LetterboxMode.TopBottom, LetterboxSettings.Default.Mode);
        Assert.Equal(30, LetterboxSettings.Default.MaxBar(90));   // a third, as before
    }

    [Fact]
    public void OffKeepsTheBarsInTheAverage()
    {
        var film = Fill(0, 0, 0);
        Paint(film, 0, W, 12, 78, 0, 120, 240);

        var color = Analyze(film, With(LetterboxMode.Off));

        Assert.Equal((byte)Math.Round(240 * 66 / 90.0), color.B);
    }

    [Fact]
    public void TopAndBottomIgnoresSideBars()
    {
        var color = Analyze(Pillarbox(), With(LetterboxMode.TopBottom));

        Assert.Equal((byte)Math.Round(240 * 120 / 160.0), color.B);
    }

    [Fact]
    public void AllSidesRemovesSideBars()
    {
        var color = Analyze(Pillarbox(), With(LetterboxMode.All));

        Assert.Equal(new FrameColor(0, 120, 240, color.BrightnessPercent), color);
    }

    [Fact]
    public void AllSidesRemovesBarsOnEveryEdge()
    {
        // Windowboxed picture: bars on top, bottom, left and right
        var bgra = Fill(0, 0, 0);
        Paint(bgra, 16, 144, 10, 80, 200, 60, 30);

        var color = Analyze(bgra, With(LetterboxMode.All), ColorMode.Dominant);

        Assert.Equal((byte)200, color.R);
        Assert.Equal((byte)60, color.G);
        Assert.Equal((byte)30, color.B);
    }

    [Fact]
    public void SideBarsAreLimitedLikeTheOthers()
    {
        // Dark left half: at most a third of the width is taken as a bar
        var bgra = Fill(0, 0, 0);
        Paint(bgra, 80, W, 0, H, 0, 0, 240);

        var color = Analyze(bgra, With(LetterboxMode.All));

        int bar = LetterboxSettings.Default.MaxBar(W);
        Assert.Equal((byte)Math.Round(240 * 80.0 / (W - bar)), color.B);
    }

    [Fact]
    public void ABlackFrameStaysBlackInEveryMode()
    {
        foreach (var mode in Enum.GetValues<LetterboxMode>())
            Assert.Equal(new FrameColor(0, 0, 0, 0), Analyze(Fill(0, 0, 0), With(mode)));
    }

    [Fact]
    public void DarkThresholdDecidesWhatIsBlack()
    {
        // Dark gray bars (30/255): not black by default (22), black with a threshold of 40
        var film = Fill(30, 30, 30);
        Paint(film, 0, W, 12, 78, 0, 120, 240);

        var byDefault = Analyze(film, LetterboxSettings.Default);
        var raised = Analyze(film, LetterboxSettings.Default with { DarkThreshold = 40 });

        Assert.True(byDefault.B < 240, $"bars should count by default: {byDefault}");
        Assert.Equal((byte)240, raised.B);
    }

    [Fact]
    public void LineShareLetsALogoStayInABar()
    {
        // A small bright logo (10 % of the row) in each bar stops the detection at 97 %
        var film = Fill(0, 0, 0);
        Paint(film, 0, W, 12, 78, 0, 120, 240);
        Paint(film, 0, 16, 0, 12, 255, 255, 255);
        Paint(film, 0, 16, 78, H, 255, 255, 255);

        var strict = Analyze(film, LetterboxSettings.Default);
        var lenient = Analyze(film, LetterboxSettings.Default with { LineSharePercent = 85 });

        Assert.NotEqual((byte)0, strict.R);   // the logo rows are averaged in
        Assert.Equal(new FrameColor(0, 120, 240, lenient.BrightnessPercent), lenient);
    }

    [Fact]
    public void MaxBarLimitsHowMuchIsCut()
    {
        // Bars of 40 % of the height each: cut down to a third by default, entirely with 45 %
        var film = Fill(0, 0, 0);
        Paint(film, 0, W, 36, 54, 0, 120, 240);

        var limited = Analyze(film, LetterboxSettings.Default);
        var wide = Analyze(film, LetterboxSettings.Default with { MaxBarPercent = 45 });

        Assert.True(limited.B < 240);
        Assert.Equal((byte)240, wide.B);
    }

    [Fact]
    public void NormalizedClampsEveryValue()
    {
        var settings = new LetterboxSettings((LetterboxMode)42, 0, 200, 90).Normalized();

        Assert.Equal(new LetterboxSettings(LetterboxMode.TopBottom, LetterboxSettings.MinDarkThreshold,
            LetterboxSettings.MaxLineShare, LetterboxSettings.MaxMaxBar), settings);
    }
}

public class ScreenWeightTests
{
    private static FrameStats Uniform(byte r, byte g, byte b, ColorMode mode = ColorMode.Average)
    {
        var bgra = new byte[160 * 90 * 4];
        for (int i = 0; i < bgra.Length; i += 4)
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (b, g, r, 255);
        var stats = new FrameStats();
        FrameAnalyzer.Measure(bgra, 160, 90, mode == ColorMode.Dominant, stats);
        return stats;
    }

    [Fact]
    public void EqualWeightsGiveTheUnweightedResult()
    {
        var screens = new[] { Uniform(240, 0, 0), Uniform(0, 0, 240) };

        var unweighted = FrameAnalyzer.Combine(screens, ColorMode.Average, out _);
        var weighted = FrameAnalyzer.Combine(screens, ColorMode.Average, out _, weights: new double[] { 40, 40 });

        Assert.Equal(unweighted, weighted);
    }

    [Fact]
    public void AHeavierScreenCountsMore()
    {
        var screens = new[] { Uniform(240, 0, 0), Uniform(0, 0, 240) };

        var color = FrameAnalyzer.Combine(screens, ColorMode.Average, out _, weights: new double[] { 100, 50 });

        Assert.Equal((byte)160, color.R);   // 240 × 2/3
        Assert.Equal((byte)80, color.B);    // 240 × 1/3
    }

    [Fact]
    public void ASingleScreenIgnoresItsWeight()
    {
        var screen = new[] { Uniform(200, 100, 50, ColorMode.Dominant) };

        var alone = FrameAnalyzer.Combine(screen, ColorMode.Dominant, out _);
        var weighted = FrameAnalyzer.Combine(screen, ColorMode.Dominant, out _, weights: new double[] { 10 });

        Assert.Equal(alone, weighted);
    }

    [Fact]
    public void WeightsTipTheDominantHue()
    {
        // Same share of color on both screens: the heavier one gives its hue
        var red = Uniform(230, 30, 30, ColorMode.Dominant);
        var green = Uniform(30, 200, 40, ColorMode.Dominant);

        var redFirst = FrameAnalyzer.Combine(new[] { red, green }, ColorMode.Dominant, out _, weights: new double[] { 100, 30 });
        var greenFirst = FrameAnalyzer.Combine(new[] { red, green }, ColorMode.Dominant, out _, weights: new double[] { 30, 100 });

        Assert.True(redFirst.R > redFirst.G, $"expected red, got {redFirst}");
        Assert.True(greenFirst.G > greenFirst.R, $"expected green, got {greenFirst}");
    }
}

public class AnalysisSettingsTests
{
    [Fact]
    public void DefaultsMatchTheOriginalAnalysis()
    {
        var settings = AnalysisSettings.FromConfig(new AppConfig());

        Assert.True(settings.SameAs(AnalysisSettings.Default));
        Assert.Equal(LetterboxSettings.Default, settings.Letterbox);
        Assert.Equal(ScreenCapturer.DefaultMaxSmallDimension, settings.ThumbnailSize);
        Assert.Empty(settings.MonitorWeights);
    }

    [Theory]
    [InlineData(80, 60, 33)]
    [InlineData(160, 120, 67)]
    [InlineData(320, 240, 135)]
    [InlineData(640, 480, 270)]
    public void ThumbnailSizesOfA1080pScreen(int size, int width, int height)
    {
        Assert.Equal((width, height), ScreenCapturer.ThumbnailSize(1920, 1080, size));
        Assert.Contains(size, AnalysisSettings.ThumbnailSizes);
    }

    [Fact]
    public void A4kScreenHasTheSameThumbnailAsA1080pOne()
    {
        Assert.Equal(ScreenCapturer.ThumbnailSize(1920, 1080, 160), ScreenCapturer.ThumbnailSize(3840, 2160, 160));
    }

    [Theory]
    [InlineData(0, 80)]
    [InlineData(100, 80)]
    [InlineData(200, 160)]
    [InlineData(500, 640)]
    [InlineData(10_000, 640)]
    public void UnknownThumbnailSizesTakeTheClosest(int stored, int expected)
    {
        Assert.Equal(expected, (AnalysisSettings.Default with { ThumbnailSize = stored }).Normalized().ThumbnailSize);
    }

    [Fact]
    public void WeightsAreClampedAndDefaultToTheMaximum()
    {
        var settings = AnalysisSettings.Default
            .WithWeight(@"\\.\DISPLAY1", 50)
            .WithWeight(@"\\.\DISPLAY2", 3)
            .WithWeight(@"\\.\DISPLAY3", 100);

        Assert.Equal(50, settings.WeightOf(@"\\.\DISPLAY1"));
        Assert.Equal(AnalysisSettings.MinWeight, settings.WeightOf(@"\\.\DISPLAY2"));
        Assert.Equal(AnalysisSettings.MaxWeight, settings.WeightOf(@"\\.\DISPLAY3"));
        Assert.Equal(AnalysisSettings.MaxWeight, settings.WeightOf(@"\\.\DISPLAY9"));
        Assert.False(settings.MonitorWeights.ContainsKey(@"\\.\DISPLAY3"));   // the default is not stored
    }

    [Fact]
    public void NormalizedCleansStoredWeights()
    {
        var settings = (AnalysisSettings.Default with
        {
            MonitorWeights = new Dictionary<string, int> { ["A"] = 500, ["B"] = 0, [""] = 50 }
        }).Normalized();

        Assert.Single(settings.MonitorWeights);   // A at the maximum = default; the empty name goes
        Assert.Equal(AnalysisSettings.MinWeight, settings.WeightOf("B"));
    }

    [Theory]
    [InlineData("off", LetterboxMode.Off)]
    [InlineData("topbottom", LetterboxMode.TopBottom)]
    [InlineData("all", LetterboxMode.All)]
    [InlineData("sideways", LetterboxMode.TopBottom)]
    [InlineData(null, LetterboxMode.TopBottom)]
    public void LetterboxModesFromConfig(string? stored, LetterboxMode expected)
    {
        Assert.Equal(expected, AnalysisSettings.ParseLetterbox(stored));
    }

    [Fact]
    public void ConfigRoundTrip()
    {
        var settings = new AnalysisSettings
        {
            Letterbox = new LetterboxSettings(LetterboxMode.All, 35, 90, 40),
            ThumbnailSize = 320
        }.WithWeight(@"\\.\DISPLAY2", 40);
        var config = new AppConfig();

        settings.WriteTo(config);
        var read = AnalysisSettings.FromConfig(config);

        Assert.Equal("all", config.Letterbox);
        Assert.Equal(320, config.AnalysisSize);
        Assert.True(read.SameAs(settings));
    }

    [Fact]
    public void NoWeightsWriteNoKey()
    {
        var config = new AppConfig { MonitorWeights = new Dictionary<string, int> { ["A"] = 50 } };

        AnalysisSettings.Default.WriteTo(config);

        Assert.Null(config.MonitorWeights);
    }
}
