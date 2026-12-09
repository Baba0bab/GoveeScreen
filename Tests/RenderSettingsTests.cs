// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class RenderSettingsTests
{
    private static RenderSettings FromLevel(int level) => RenderSettings.FromConfig(new AppConfig { BrightnessLevel = level });

    // ===== Valeurs par défaut : le rendu d'avant ces réglages =====

    [Theory]
    [InlineData(1, 0.5)]
    [InlineData(2, 1.0)]
    [InlineData(3, 2.0)]
    public void FormerIntensityLevelsKeepTheirBrightness(int level, double factor)
    {
        var render = FromLevel(level);
        foreach (double image in new[] { 0, 1.5, 20, 49.9, 50, 73.2, 100 })
            Assert.Equal(Math.Clamp(image * factor, 0, 100), render.Brightness(image), 9);
    }

    [Fact]
    public void FormerMaxLevelIsAFixedFullBrightness()
    {
        var render = FromLevel(4);

        Assert.True(render.FixedBrightness);
        Assert.Equal(100, render.Multiplier);
        Assert.Equal(100, render.Brightness(0));
        Assert.Equal(100, render.Brightness(37));
    }

    [Fact]
    public void DefaultSmoothingIsTheFormerOne()
    {
        // Avant : 35 % du chemin par tranche de 33 ms, corrigé du temps réellement écoulé
        var render = RenderSettings.Default;
        Assert.Equal(0.35, render.SmoothingAlpha(33), 2);
        double perStep = render.SmoothingAlpha(33);
        Assert.Equal(1 - Math.Pow(1 - perStep, 2), render.SmoothingAlpha(66), 9);
        Assert.Equal(0.95, render.SmoothingAlpha(RenderSettings.DefaultSmoothingMs), 9);
    }

    [Fact]
    public void DefaultSendThresholdsAreTheFormerOnes()
    {
        Assert.Equal(2, RenderSettings.Default.ColorThreshold);
        Assert.Equal(1, RenderSettings.Default.BrightnessThreshold);
    }

    [Fact]
    public void DefaultDominantThresholdsAreTheFormerOnes()
    {
        Assert.Equal(new DominantThresholds(32, 40, 0.02, 0.15), RenderSettings.Default.Dominant);
        Assert.Equal(DominantThresholds.Default, DominantThresholds.FromSensitivity(50));
    }

    [Fact]
    public void DefaultColorIsSentUnchanged()
    {
        Assert.True(RenderSettings.Default.IsNeutralColor);
        Assert.Equal((12.0, 200.0, 99.0), RenderSettings.Default.CorrectColor(12, 200, 99));
    }

    [Fact]
    public void DefaultConfigGivesTheDefaultRender() =>
        Assert.Equal(RenderSettings.Default, RenderSettings.FromConfig(new AppConfig()));

    // ===== Luminosité =====

    [Fact]
    public void MinimumAndMaximumBoundTheBrightness()
    {
        var render = RenderSettings.Default with { Multiplier = 200, MinBrightness = 10, MaxBrightness = 80 };

        Assert.Equal(10, render.Brightness(0));
        Assert.Equal(60, render.Brightness(30));
        Assert.Equal(80, render.Brightness(55));
        Assert.Equal(80, (render with { FixedBrightness = true }).Brightness(0));
    }

    [Fact]
    public void NormalizedClampsAndKeepsTheMinimumUnderTheMaximum()
    {
        var render = new RenderSettings
        {
            Multiplier = 1000, MinBrightness = 90, MaxBrightness = 40, Saturation = -5, Gamma = double.NaN,
            WhiteBlue = 300, SmoothingMs = 1, SendThreshold = 99, DominantSensitivity = 150
        }.Normalized();

        Assert.Equal(RenderSettings.MaxMultiplier, render.Multiplier);
        Assert.Equal(40, render.MaxBrightness);
        Assert.Equal(40, render.MinBrightness);
        Assert.Equal(0, render.Saturation);
        Assert.Equal(1.0, render.Gamma);
        Assert.Equal(100, render.WhiteBlue);
        Assert.Equal(RenderSettings.MinSmoothingMs, render.SmoothingMs);
        Assert.Equal(RenderSettings.MaxSendThreshold, render.SendThreshold);
        Assert.Equal(100, render.DominantSensitivity);
    }

    // ===== Correction des couleurs =====

    [Fact]
    public void SaturationKeepsTheHueAndTheStrongestComponent()
    {
        var vivid = (RenderSettings.Default with { Saturation = 200 }).CorrectColor(200, 100, 150);
        Assert.Equal((200.0, 0.0, 100.0), vivid);

        var grey = (RenderSettings.Default with { Saturation = 0 }).CorrectColor(200, 100, 150);
        Assert.Equal((200.0, 200.0, 200.0), grey);

        // Gris et noir n'ont pas de teinte : rien à saturer
        Assert.Equal((90.0, 90.0, 90.0), (RenderSettings.Default with { Saturation = 200 }).CorrectColor(90, 90, 90));
        Assert.Equal((0.0, 0.0, 0.0), (RenderSettings.Default with { Saturation = 200 }).CorrectColor(0, 0, 0));
    }

    [Fact]
    public void GammaShapesTheMidTones()
    {
        var (r, g, b) = (RenderSettings.Default with { Gamma = 2 }).CorrectColor(255, 128, 0);

        Assert.Equal(255, r, 9);
        Assert.Equal(255 * Math.Pow(128 / 255.0, 2), g, 9);
        Assert.Equal(0, b, 9);
    }

    [Fact]
    public void FullColorRaisesTheStrongestComponentTo255()
    {
        var full = RenderSettings.Default with { FullColor = true };

        var (r, g, b) = full.CorrectColor(100, 50, 0);
        Assert.Equal(255, r, 9);
        Assert.Equal(127.5, g, 9);
        Assert.Equal(0, b, 9);
        // Une couleur sombre mais bien colorée passe aussi à pleine intensité
        Assert.Equal(255, full.CorrectColor(60, 10, 10).R, 9);
    }

    [Theory]
    [InlineData(0, 0, 0)]        // noir
    [InlineData(16, 16, 16)]     // image très sombre : devenait du blanc
    [InlineData(12, 12, 15)]     // noir bleuté d'une vidéo
    [InlineData(2, 1, 0)]        // bruit d'une image presque noire
    [InlineData(128, 128, 128)]  // gris
    [InlineData(250, 250, 250)]  // blanc
    public void FullColorLeavesBlackGreyAndWhiteAlone(byte r, byte g, byte b)
    {
        var full = RenderSettings.Default with { FullColor = true };

        Assert.Equal(((double)r, (double)g, (double)b), full.CorrectColor(r, g, b));
    }

    [Fact]
    public void FullColorStrengthGoesPartOfTheWay()
    {
        var half = RenderSettings.Default with { FullColor = true, FullColorStrength = 50 };

        // Gain à mi-chemin entre 1 et 255 / 100
        var (r, g, b) = half.CorrectColor(100, 50, 0);
        Assert.Equal(177.5, r, 9);
        Assert.Equal(88.75, g, 9);
        Assert.Equal(0, b, 9);
    }

    [Fact]
    public void AFaintTintIsOnlyPartlyFilled()
    {
        var full = RenderSettings.Default with { FullColor = true };

        // Écart de 18 entre composantes, entre neutre (8) et colorée (48) : poussée au quart du chemin
        var (r, _, _) = full.CorrectColor(100, 82, 82);
        Assert.Equal(100 * (1 + (2.55 - 1) * 0.25), r, 9);
    }

    [Fact]
    public void WhiteBalanceScalesEachComponent()
    {
        var render = RenderSettings.Default with { WhiteRed = 90, WhiteBlue = 50 };

        Assert.Equal((180.0, 200.0, 100.0), render.CorrectColor(200, 200, 200));
    }

    [Fact]
    public void CorrectionsApplyInOrder()
    {
        // Saturation (plus de vert ni de bleu), couleur pleine (rouge à 255), balance des blancs (80 %)
        var render = RenderSettings.Default with { Saturation = 200, FullColor = true, WhiteRed = 80 };

        var (r, g, b) = render.CorrectColor(100, 50, 50);

        Assert.Equal(204, r, 9);
        Assert.Equal(0, g, 9);
        Assert.Equal(0, b, 9);
    }

    // ===== Raccourcis d'intensité et config.json =====

    [Theory]
    [InlineData(1, 50, false)]
    [InlineData(2, 100, false)]
    [InlineData(3, 200, false)]
    [InlineData(4, 100, true)]
    public void PresetsMatchTheFormerLevels(int level, int multiplier, bool fixedBrightness)
    {
        var render = RenderSettings.Default.WithPreset(level);

        Assert.Equal(multiplier, render.Multiplier);
        Assert.Equal(fixedBrightness, render.FixedBrightness);
        Assert.Equal(level, render.Preset);
        Assert.Equal(level, render.LegacyLevel);
    }

    [Fact]
    public void ACustomIntensityHasNoPresetButTheClosestLevel()
    {
        Assert.Null((RenderSettings.Default with { Multiplier = 135 }).Preset);
        Assert.Equal(2, (RenderSettings.Default with { Multiplier = 135 }).LegacyLevel);
        Assert.Equal(1, (RenderSettings.Default with { Multiplier = 25 }).LegacyLevel);
        Assert.Equal(3, (RenderSettings.Default with { Multiplier = 300 }).LegacyLevel);
    }

    [Fact]
    public void ConfigRoundTrip()
    {
        var render = new RenderSettings
        {
            Multiplier = 135, MinBrightness = 5, MaxBrightness = 85, ColorMode = ColorMode.Dominant,
            DominantSensitivity = 70, Saturation = 140, Gamma = 1.6, FullColor = true, FullColorStrength = 60, WhiteRed = 95,
            WhiteGreen = 90, WhiteBlue = 80, Smooth = false, SmoothingMs = 600, SendThreshold = 4
        };
        var config = new AppConfig();

        render.WriteTo(config);

        Assert.Equal(render, RenderSettings.FromConfig(config));
        Assert.Equal(2, config.BrightnessLevel);   // lu par les versions d'avant
        Assert.Equal("dominant", config.ColorMode);
    }

    [Fact]
    public void NewKeysWinOverTheFormerLevel()
    {
        var config = new AppConfig { BrightnessLevel = 4, BrightnessMultiplier = 150, BrightnessFixed = false };

        var render = RenderSettings.FromConfig(config);

        Assert.Equal(150, render.Multiplier);
        Assert.False(render.FixedBrightness);
    }
}

public class DominantSensitivityTests
{
    private static byte[] Fill(int width, int height, byte r, byte g, byte b)
    {
        var bgra = new byte[width * height * 4];
        for (int i = 0; i < bgra.Length; i += 4)
            (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]) = (b, g, r, 255);
        return bgra;
    }

    private static void PaintRows(byte[] bgra, int width, int fromRow, int toRow, byte r, byte g, byte b)
    {
        for (int y = fromRow; y < toRow; y++)
            for (int x = 0; x < width; x++)
                (bgra[(y * width + x) * 4], bgra[(y * width + x) * 4 + 1], bgra[(y * width + x) * 4 + 2]) = (b, g, r);
    }

    [Fact]
    public void HigherSensitivityLowersEveryThreshold()
    {
        var low = DominantThresholds.FromSensitivity(0);
        var high = DominantThresholds.FromSensitivity(100);

        Assert.True(low.MinChroma > DominantThresholds.Default.MinChroma && high.MinChroma < DominantThresholds.Default.MinChroma);
        Assert.True(low.MinValue > DominantThresholds.Default.MinValue && high.MinValue < DominantThresholds.Default.MinValue);
        Assert.True(low.MinColorShare > high.MinColorShare && low.FullColorShare > high.FullColorShare);
        Assert.True(high.MinColorShare < high.FullColorShare && low.FullColorShare <= 1);
    }

    [Fact]
    public void AHighSensitivityTakesASmallColoredDetail()
    {
        // Page blanche avec un petit logo bleu (1 % de l'image) : ignoré par défaut, compté en sensibilité haute
        var bgra = Fill(100, 100, 240, 240, 240);
        PaintRows(bgra, 100, 50, 51, 20, 60, 230);

        var average = FrameAnalyzer.Analyze(bgra, 100, 100);
        var normal = FrameAnalyzer.Analyze(bgra, 100, 100, ColorMode.Dominant, DominantThresholds.FromSensitivity(50));
        var sensitive = FrameAnalyzer.Analyze(bgra, 100, 100, ColorMode.Dominant, DominantThresholds.FromSensitivity(100));

        Assert.Equal(average, normal);
        // Glisse vers le bleu du logo : le rouge et le vert baissent nettement
        Assert.True(sensitive.R < average.R - 20 && sensitive.G < average.G - 10);
    }

    [Fact]
    public void ALowSensitivityMixesAMostlyGreyFrame()
    {
        // 30 % de rouge sur du gris : rouge pur par défaut, mélangé au gris en sensibilité basse
        var bgra = Fill(160, 90, 128, 128, 128);
        PaintRows(bgra, 160, 63, 90, 220, 30, 30);

        var normal = FrameAnalyzer.Analyze(bgra, 160, 90, ColorMode.Dominant);
        var strict = FrameAnalyzer.Analyze(bgra, 160, 90, ColorMode.Dominant, DominantThresholds.FromSensitivity(0));

        Assert.Equal((220, 30, 30), (normal.R, normal.G, normal.B));
        Assert.True(strict.G > 30 && strict.R < 220);
    }
}
