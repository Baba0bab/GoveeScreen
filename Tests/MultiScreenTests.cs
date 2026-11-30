// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class MultiScreenAnalysisTests
{
    private static byte[] Fill(int width, int height, byte r, byte g, byte b)
    {
        var bgra = new byte[width * height * 4];
        for (int i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = b;
            bgra[i + 1] = g;
            bgra[i + 2] = r;
            bgra[i + 3] = 255;
        }
        return bgra;
    }

    private static void PaintRows(byte[] bgra, int width, int fromRow, int toRow, byte r, byte g, byte b)
    {
        for (int y = fromRow; y < toRow; y++)
            for (int x = 0; x < width; x++)
            {
                int i = (y * width + x) * 4;
                bgra[i] = b;
                bgra[i + 1] = g;
                bgra[i + 2] = r;
            }
    }

    private static FrameStats Measure(byte[] bgra, int width, int height, ColorMode mode)
    {
        var stats = new FrameStats();
        FrameAnalyzer.Measure(bgra, width, height, mode == ColorMode.Dominant, stats);
        return stats;
    }

    public static IEnumerable<object[]> Frames()
    {
        var mixed = Fill(160, 90, 128, 128, 128);
        PaintRows(mixed, 160, 63, 90, 220, 30, 30);
        var letterbox = Fill(160, 90, 0, 0, 0);
        PaintRows(letterbox, 160, 12, 78, 40, 160, 220);
        var odd = Fill(160, 90, 17, 201, 99);
        PaintRows(odd, 160, 0, 7, 250, 250, 3);
        foreach (var frame in new[] { mixed, letterbox, odd, Fill(160, 90, 0, 0, 0), Fill(160, 90, 200, 100, 50) })
            foreach (var mode in new[] { ColorMode.Average, ColorMode.Dominant })
                yield return new object[] { frame, mode };
    }

    [Theory]
    [MemberData(nameof(Frames))]
    public void OneScreenGivesTheSingleFrameAnalysis(byte[] frame, ColorMode mode)
    {
        var expected = FrameAnalyzer.Analyze(frame, 160, 90, mode, out var expectedAverage);

        var combined = FrameAnalyzer.Combine(new[] { Measure(frame, 160, 90, mode) }, mode, out var average);

        Assert.Equal(expected, combined);
        Assert.Equal(expectedAverage, average);
    }

    [Fact]
    public void EachScreenWeighsTheSameWhateverItsResolution()
    {
        // A 4K-sized red thumbnail and a small blue one: half red, half blue
        var red = Measure(Fill(160, 90, 200, 0, 0), 160, 90, ColorMode.Average);
        var blue = Measure(Fill(40, 30, 0, 0, 200), 40, 30, ColorMode.Average);

        var color = FrameAnalyzer.Combine(new[] { red, blue }, ColorMode.Average, out _);

        Assert.Equal((byte)100, color.R);
        Assert.Equal((byte)0, color.G);
        Assert.Equal((byte)100, color.B);
    }

    [Fact]
    public void ABlackScreenDarkensTheCombinedColor()
    {
        var white = Measure(Fill(160, 90, 240, 240, 240), 160, 90, ColorMode.Average);
        var black = Measure(Fill(160, 90, 0, 0, 0), 160, 90, ColorMode.Average);

        var color = FrameAnalyzer.Combine(new[] { white, black }, ColorMode.Average, out _);

        Assert.Equal(((byte)120, (byte)120, (byte)120), (color.R, color.G, color.B));
        Assert.Equal(120 / 255.0 * 100, color.BrightnessPercent, 6);
    }

    [Fact]
    public void LetterboxBarsAreRemovedPerScreen()
    {
        // A film with black bars on one screen, a uniform image on the other
        var film = Fill(160, 90, 0, 0, 0);
        PaintRows(film, 160, 20, 70, 100, 100, 100);
        var desktop = Fill(160, 90, 50, 50, 50);

        var color = FrameAnalyzer.Combine(
            new[] { Measure(film, 160, 90, ColorMode.Average), Measure(desktop, 160, 90, ColorMode.Average) },
            ColorMode.Average, out _);

        Assert.Equal((byte)75, color.R);
    }

    [Fact]
    public void DominantHueOfASmallScreenIsNotDrownedByALargerOne()
    {
        // Large screen: 30 % orange ; small screen: 60 % green. Same weight per screen,
        // so green (twice the share) wins even though the large screen has more orange pixels.
        var large = Fill(160, 90, 90, 90, 90);
        PaintRows(large, 160, 0, 27, 230, 120, 20);
        var small = Fill(40, 30, 90, 90, 90);
        PaintRows(small, 40, 0, 18, 30, 200, 40);

        var color = FrameAnalyzer.Combine(
            new[] { Measure(large, 160, 90, ColorMode.Dominant), Measure(small, 40, 30, ColorMode.Dominant) },
            ColorMode.Dominant, out _);

        Assert.True(color.G > color.R, $"expected green, got {color}");
    }

    [Fact]
    public void NoScreenIsBlack()
    {
        var color = FrameAnalyzer.Combine(Array.Empty<FrameStats>(), ColorMode.Dominant, out var average);

        Assert.Equal(new FrameColor(0, 0, 0, 0), color);
        Assert.Equal(color, average);
    }

    [Fact]
    public void StatsAreReusableBetweenModes()
    {
        var stats = new FrameStats();
        var colorful = Fill(160, 90, 220, 30, 30);
        FrameAnalyzer.Measure(colorful, 160, 90, true, stats);
        // Same stats object, next frame measured without hues: no stale histogram
        FrameAnalyzer.Measure(Fill(160, 90, 90, 90, 90), 160, 90, false, stats);

        var color = FrameAnalyzer.Combine(new[] { stats }, ColorMode.Dominant, out var average);

        Assert.Equal(average, color);
    }
}

public class FullscreenFocusTests
{
    private static FullscreenPolicy Policy(FullscreenPriority priority, IReadOnlyList<AppCategory>? types = null,
        params string[] screens) =>
        new(true, false, priority, types ?? FullscreenPolicy.DefaultTypeOrder, screens, new Dictionary<string, AppCategory>());

    private static FullscreenCandidate Candidate(string device, int screen, long lastActive, int zOrder,
        AppCategory category = AppCategory.Other) =>
        new(device, (IntPtr)(screen + 100), screen, lastActive, zOrder, category);

    [Fact]
    public void NoCandidateMeansNoFocus() =>
        Assert.Null(FullscreenFocus.Choose(Array.Empty<FullscreenCandidate>(), Policy(FullscreenPriority.ActiveApp)));

    [Fact]
    public void ActiveApp_TheAppUsedLastWins()
    {
        var game = Candidate("A", 0, lastActive: 5, zOrder: 1);
        var video = Candidate("B", 1, lastActive: 9, zOrder: 2);

        Assert.Equal("B", FullscreenFocus.Choose(new[] { game, video }, Policy(FullscreenPriority.ActiveApp))?.DeviceName);
    }

    [Fact]
    public void ActiveApp_NeverActiveAppsFallBackToTheTopmostWindow()
    {
        var below = Candidate("A", 0, lastActive: 0, zOrder: 7);
        var above = Candidate("B", 1, lastActive: 0, zOrder: 3);

        Assert.Equal("B", FullscreenFocus.Choose(new[] { below, above }, Policy(FullscreenPriority.ActiveApp))?.DeviceName);
    }

    [Fact]
    public void AppType_FollowsTheTypeOrder()
    {
        var video = Candidate("A", 0, lastActive: 9, zOrder: 1, AppCategory.Video);
        var game = Candidate("B", 1, lastActive: 1, zOrder: 2, AppCategory.Game);
        var candidates = new[] { video, game };

        Assert.Equal("B", FullscreenFocus.Choose(candidates, Policy(FullscreenPriority.AppType))?.DeviceName);
        var videoFirst = new[] { AppCategory.Video, AppCategory.Game, AppCategory.Other };
        Assert.Equal("A", FullscreenFocus.Choose(candidates, Policy(FullscreenPriority.AppType, videoFirst))?.DeviceName);
    }

    [Fact]
    public void AppType_SameTypeGoesToTheActiveApp()
    {
        var first = Candidate("A", 0, lastActive: 2, zOrder: 1, AppCategory.Video);
        var second = Candidate("B", 1, lastActive: 8, zOrder: 2, AppCategory.Video);

        Assert.Equal("B", FullscreenFocus.Choose(new[] { first, second }, Policy(FullscreenPriority.AppType))?.DeviceName);
    }

    [Fact]
    public void ScreenOrder_FollowsTheChosenOrder()
    {
        var a = Candidate(@"\\.\DISPLAY1", 0, lastActive: 9, zOrder: 1);
        var b = Candidate(@"\\.\DISPLAY3", 2, lastActive: 1, zOrder: 2);

        var chosen = FullscreenFocus.Choose(new[] { a, b }, Policy(FullscreenPriority.ScreenOrder, null, @"\\.\DISPLAY3", @"\\.\DISPLAY1"));

        Assert.Equal(@"\\.\DISPLAY3", chosen?.DeviceName);
    }

    [Fact]
    public void ScreenOrder_UnlistedScreensComeAfterTheListedOnes()
    {
        var unlisted = Candidate(@"\\.\DISPLAY1", 0, lastActive: 9, zOrder: 1);
        var listed = Candidate(@"\\.\DISPLAY2", 1, lastActive: 1, zOrder: 2);

        var chosen = FullscreenFocus.Choose(new[] { unlisted, listed }, Policy(FullscreenPriority.ScreenOrder, null, @"\\.\display2"));

        Assert.Equal(@"\\.\DISPLAY2", chosen?.DeviceName);
    }

    [Theory]
    [InlineData(new[] { "video" }, new[] { AppCategory.Video, AppCategory.Game, AppCategory.Other })]
    [InlineData(new[] { "other", "rainbow", "other", "game" }, new[] { AppCategory.Other, AppCategory.Game, AppCategory.Video })]
    [InlineData(new string[0], new[] { AppCategory.Game, AppCategory.Video, AppCategory.Other })]
    public void TypeOrderSettingIsCompleted(string[] setting, AppCategory[] expected) =>
        Assert.Equal(expected, FullscreenPolicy.ParseTypeOrder(setting));

    [Theory]
    [InlineData("type", FullscreenPriority.AppType)]
    [InlineData("screen", FullscreenPriority.ScreenOrder)]
    [InlineData("active", FullscreenPriority.ActiveApp)]
    [InlineData(null, FullscreenPriority.ActiveApp)]
    [InlineData("rainbow", FullscreenPriority.ActiveApp)]
    public void PrioritySettingIsParsed(string? value, FullscreenPriority expected)
    {
        Assert.Equal(expected, FullscreenPolicy.ParsePriority(value));
        if (value is "type" or "screen" or "active")
            Assert.Equal(value, FullscreenPolicy.FormatPriority(expected));
    }

    [Fact]
    public void ConfigWithoutTheNewSettingsDisablesTheOption()
    {
        var policy = AppController.BuildFullscreenPolicy(new AppConfig());

        Assert.False(policy.Enabled);
        Assert.False(policy.AnyScreen);
        Assert.Equal(FullscreenPriority.ActiveApp, policy.Priority);
        Assert.Equal(FullscreenPolicy.DefaultTypeOrder, policy.TypeOrder);
        Assert.Empty(policy.AppCategories);
    }

    [Fact]
    public void ForcedCategoriesAreReadFromTheConfig()
    {
        var config = new AppConfig
        {
            FullscreenSingleScreen = true,
            AppCategories = new Dictionary<string, string> { ["Discord.exe"] = "game", ["broken.exe"] = "rainbow" }
        };

        var policy = AppController.BuildFullscreenPolicy(config);

        Assert.True(policy.Enabled);
        Assert.Equal(AppCategory.Game, policy.AppCategories["discord.exe"]);
        Assert.False(policy.AppCategories.ContainsKey("broken.exe"));
    }
}

public class AppClassifierTests
{
    private static readonly Dictionary<string, AppCategory> NoOverride = new();
    private static readonly HashSet<string> NoGame = new(StringComparer.OrdinalIgnoreCase);

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", AppCategory.Video)]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", AppCategory.Video)]
    [InlineData(@"E:\SteamLibrary\steamapps\common\Phasmophobia\Phasmophobia.exe", AppCategory.Game)]
    [InlineData(@"D:\Program Files\Epic Games\Fortnite\FortniteClient-Win64-Shipping.exe", AppCategory.Game)]
    [InlineData(@"C:\XboxGames\Forza Horizon 5\Content\ForzaHorizon5.exe", AppCategory.Game)]
    [InlineData(@"C:\Windows\System32\notepad.exe", AppCategory.Other)]
    [InlineData(@"C:\Users\me\AppData\Local\Discord\app-1.0\Discord.exe", AppCategory.Other)]
    public void AppsAreDetected(string path, AppCategory expected) =>
        Assert.Equal(expected, AppClassifier.Classify(path, NoOverride, NoGame));

    [Fact]
    public void GamesKnownByTheGameBarAreGames()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Games\Hytale\HytaleClient.exe" };

        Assert.Equal(AppCategory.Game, AppClassifier.Classify(@"c:\games\hytale\hytaleclient.exe", NoOverride, known));
    }

    [Fact]
    public void AForcedCategoryWins()
    {
        var overrides = new Dictionary<string, AppCategory> { ["chrome.exe"] = AppCategory.Game };

        Assert.Equal(AppCategory.Game,
            AppClassifier.Classify(@"C:\Program Files\Google\Chrome\Application\Chrome.exe", overrides, NoGame));
    }
}
