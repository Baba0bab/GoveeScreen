// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class FixedColorTests
{
    [Theory]
    [InlineData("#FF7A1A", 0xFF, 0x7A, 0x1A)]
    [InlineData("ff7a1a", 0xFF, 0x7A, 0x1A)]
    [InlineData("  #00a0FF ", 0x00, 0xA0, 0xFF)]
    public void TryParseHex_AcceptsValidCodes(string text, int r, int g, int b)
    {
        Assert.True(FixedColor.TryParseHex(text, out byte pr, out byte pg, out byte pb));
        Assert.Equal((r, g, b), (pr, pg, pb));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#FFF")]
    [InlineData("#GG0000")]
    [InlineData("#FF00001")]
    [InlineData("-FFFFF")]
    public void TryParseHex_RejectsInvalidCodes(string? text) =>
        Assert.False(FixedColor.TryParseHex(text, out _, out _, out _));

    [Fact]
    public void ToHex_RoundTrips() => Assert.Equal("#0AFF7B", FixedColor.ToHex(0x0A, 0xFF, 0x7B));

    [Theory]
    [InlineData("off", FixedColorMode.Off)]
    [InlineData("color", FixedColorMode.Color)]
    [InlineData("white", FixedColorMode.White)]
    [InlineData("rainbow", FixedColorMode.Off)]
    [InlineData(null, FixedColorMode.Off)]
    public void ParseMode_FallsBackToOff(string? value, FixedColorMode expected) =>
        Assert.Equal(expected, FixedColor.ParseMode(value));

    [Theory]
    [InlineData(FixedColorMode.Off)]
    [InlineData(FixedColorMode.Color)]
    [InlineData(FixedColorMode.White)]
    public void FormatMode_RoundTrips(FixedColorMode mode) =>
        Assert.Equal(mode, FixedColor.ParseMode(FixedColor.FormatMode(mode)));

    [Fact]
    public void FromConfig_ClampsInvalidValues()
    {
        var config = new AppConfig
        {
            FixedColorMode = "white",
            FixedColor = "not a color",
            FixedColorKelvin = 99999,
            FixedColorBrightness = 0
        };
        var color = FixedColor.FromConfig(config);
        Assert.Equal(FixedColorMode.White, color.Mode);
        Assert.Equal(FixedColor.DefaultHex, color.Hex);
        Assert.Equal(FixedColor.MaxKelvin, color.Kelvin);
        Assert.Equal(1, color.Brightness);

        config.FixedColorKelvin = 100;
        config.FixedColorBrightness = 250;
        color = FixedColor.FromConfig(config);
        Assert.Equal(FixedColor.MinKelvin, color.Kelvin);
        Assert.Equal(100, color.Brightness);
    }

    [Fact]
    public void Defaults_LampOff()
    {
        var color = FixedColor.FromConfig(new AppConfig());
        Assert.Equal(FixedColorMode.Off, color.Mode);
        Assert.Equal(FixedColor.DefaultHex, color.Hex);
        Assert.Equal(FixedColor.DefaultKelvin, color.Kelvin);
        Assert.Equal(FixedColor.DefaultBrightness, color.Brightness);
    }

    [Fact]
    public void KelvinToRgb_WarmIsOrangeCoolIsBluish()
    {
        var warm = FixedColor.KelvinToRgb(FixedColor.MinKelvin);
        var cool = FixedColor.KelvinToRgb(FixedColor.MaxKelvin);
        Assert.Equal(255, warm.R);
        Assert.True(warm.B < warm.G && warm.G < warm.R, $"warm {warm}");
        Assert.True(cool.B > warm.B && cool.G > warm.G, $"cool {cool}");
        Assert.True(cool.R >= 250 && cool.G >= 240 && cool.B >= 240, $"cool {cool}");
    }

    [Fact]
    public void DisplayColor_UsesKelvinForWhite()
    {
        var white = new FixedColor(FixedColorMode.White, 1, 2, 3, 4000, 50);
        var color = white with { Mode = FixedColorMode.Color };
        Assert.Equal(FixedColor.KelvinToRgb(4000), white.DisplayColor);
        Assert.Equal(((byte)1, (byte)2, (byte)3), color.DisplayColor);
    }

    [Theory]
    [InlineData(0, 1, 255, 0, 0)]
    [InlineData(120, 1, 0, 255, 0)]
    [InlineData(240, 1, 0, 0, 255)]
    [InlineData(60, 0.5, 255, 255, 128)]
    [InlineData(360, 1, 255, 0, 0)]
    [InlineData(-120, 1, 0, 0, 255)]
    [InlineData(200, 0, 255, 255, 255)]
    public void FromHueSaturation_FullValue(double hue, double saturation, int r, int g, int b) =>
        Assert.Equal(((byte)r, (byte)g, (byte)b), FixedColor.FromHueSaturation(hue, saturation));

    [Theory]
    [InlineData("#FF7A1A")]
    [InlineData("#1A4DFF")]
    [InlineData("#FF3D8C")]
    [InlineData("#1AD9FF")]
    public void HueSaturation_RoundTripsFullValueColors(string hex)
    {
        FixedColor.TryParseHex(hex, out byte r, out byte g, out byte b);
        var (hue, saturation) = FixedColor.ToHueSaturation(r, g, b);
        var back = FixedColor.FromHueSaturation(hue, saturation);
        Assert.InRange(Math.Abs(back.R - r), 0, 1);
        Assert.InRange(Math.Abs(back.G - g), 0, 1);
        Assert.InRange(Math.Abs(back.B - b), 0, 1);
    }

    [Fact]
    public void ToHueSaturation_IgnoresValue()
    {
        var (hue, saturation) = FixedColor.ToHueSaturation(0xE6, 0x1A, 0xE6);   // magenta à 90 %
        Assert.Equal(300, hue, 3);
        Assert.Equal(((byte)255, (byte)29, (byte)255), FixedColor.FromHueSaturation(hue, saturation));
    }

    [Fact]
    public void ToHueSaturation_GreyHasNoSaturation()
    {
        Assert.Equal((0.0, 0.0), FixedColor.ToHueSaturation(0, 0, 0));
        Assert.Equal((0.0, 0.0), FixedColor.ToHueSaturation(128, 128, 128));
    }
}

public class SourceSelectionTests
{
    private static readonly string[] All = ["A", "B", "C"];

    [Fact]
    public void SetScreen_AddsInDisplayOrder() =>
        Assert.Equal(["A", "C"], SourceSelection.SetScreen(All, ["C"], "A", true));

    [Fact]
    public void SetScreen_UnchangedReturnsSameList()
    {
        IReadOnlyList<string> selected = ["B"];
        Assert.Same(selected, SourceSelection.SetScreen(All, selected, "B", true));
        Assert.Same(selected, SourceSelection.SetScreen(All, selected, "A", false));
    }

    [Fact]
    public void SetScreen_UncheckingLastGoesToFixedColor() =>
        Assert.Empty(SourceSelection.SetScreen(All, ["B"], "B", false));

    [Fact]
    public void SetScreen_FromFixedColorSelectsOnlyThatScreen() =>
        Assert.Equal(["B"], SourceSelection.SetScreen(All, [], "B", true));

    [Fact]
    public void SetFixed_SelectEmptiesScreens() =>
        Assert.Empty(SourceSelection.SetFixed(All, ["A", "B"], [], true)!);

    [Fact]
    public void SetFixed_UnselectRestoresRememberedScreens() =>
        Assert.Equal(["A", "C"], SourceSelection.SetFixed(All, [], ["C", "Gone", "A"], false));

    [Fact]
    public void SetFixed_UnselectWithoutMemoryTakesFirstScreen() =>
        Assert.Equal(["A"], SourceSelection.SetFixed(All, [], ["Gone"], false));

    [Fact]
    public void SetFixed_UnselectWhileScreensChosenKeepsThem()
    {
        IReadOnlyList<string> selected = ["B"];
        Assert.Same(selected, SourceSelection.SetFixed(All, selected, ["A"], false));
    }

    [Fact]
    public void SetFixed_UnselectWithoutScreensIsRefused() =>
        Assert.Null(SourceSelection.SetFixed([], [], ["A"], false));
}
