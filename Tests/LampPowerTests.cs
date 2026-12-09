// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using System.Text;
using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class LampPowerTests
{
    private static readonly GoveeStatus On = new(true, 80, 255, 120, 0);
    private static readonly GoveeStatus Off = new(false, 80, 255, 120, 0);

    [Fact]
    public void DefaultsKeepTheOriginalBehavior()
    {
        var config = new AppConfig();

        Assert.Equal(LampStartAction.TurnOn, LampPower.ParseStart(config.LampOnStart));
        Assert.Equal(LampPauseAction.TurnOff, LampPower.ParsePause(config.LampOnPause));
        Assert.Equal(LampExitAction.TurnOff, LampPower.ParseExit(config.LampOnExit));
        Assert.False(LampPower.NeedsStatus(LampStartAction.TurnOn, LampExitAction.TurnOff));
    }

    [Fact]
    public void SettingsRoundTripAndUnknownValuesFallBack()
    {
        foreach (var action in Enum.GetValues<LampStartAction>())
            Assert.Equal(action, LampPower.ParseStart(LampPower.FormatStart(action)));
        foreach (var action in Enum.GetValues<LampPauseAction>())
            Assert.Equal(action, LampPower.ParsePause(LampPower.FormatPause(action)));
        foreach (var action in Enum.GetValues<LampExitAction>())
            Assert.Equal(action, LampPower.ParseExit(LampPower.FormatExit(action)));

        Assert.Equal(LampStartAction.TurnOn, LampPower.ParseStart("sometimes"));
        Assert.Equal(LampPauseAction.TurnOff, LampPower.ParsePause(null));
        Assert.Equal(LampExitAction.TurnOff, LampPower.ParseExit(""));
    }

    [Theory]
    [InlineData(LampStartAction.IfOn, LampExitAction.TurnOff, true)]
    [InlineData(LampStartAction.TurnOn, LampExitAction.Restore, true)]
    [InlineData(LampStartAction.Paused, LampExitAction.Keep, false)]
    public void TheLampIsAskedOnlyWhenItsStateMatters(LampStartAction start, LampExitAction exit, bool expected)
    {
        Assert.Equal(expected, LampPower.NeedsStatus(start, exit));
    }

    [Fact]
    public void StartingPausedDependsOnTheChoiceAndTheLamp()
    {
        Assert.False(LampPower.StartsPaused(LampStartAction.TurnOn, Off));
        Assert.True(LampPower.StartsPaused(LampStartAction.Paused, On));
        Assert.False(LampPower.StartsPaused(LampStartAction.IfOn, On));
        Assert.True(LampPower.StartsPaused(LampStartAction.IfOn, Off));
        Assert.False(LampPower.StartsPaused(LampStartAction.IfOn, null));   // no answer: synced as before
    }

    [Fact]
    public void ExitStepFollowsTheSetting()
    {
        Assert.Equal(LampExitStep.TurnOff, LampPower.ExitStep(LampExitAction.TurnOff, true, On));
        Assert.Equal(LampExitStep.None, LampPower.ExitStep(LampExitAction.Keep, true, On));
        Assert.Equal(LampExitStep.Restore, LampPower.ExitStep(LampExitAction.Restore, true, Off));
        Assert.Equal(LampExitStep.TurnOff, LampPower.ExitStep(LampExitAction.Restore, true, null));
    }

    [Fact]
    public void ALampNeverControlledIsLeftAlone()
    {
        foreach (var action in Enum.GetValues<LampExitAction>())
            Assert.Equal(LampExitStep.None, LampPower.ExitStep(action, lampControlled: false, On));
    }

    [Fact]
    public void StatusReplyIsRead()
    {
        var status = GoveeClient.ParseStatus(Encoding.UTF8.GetBytes(
            """{"msg":{"cmd":"devStatus","data":{"onOff":1,"brightness":64,"color":{"r":255,"g":180,"b":90},"colorTemInKelvin":2700}}}"""));

        Assert.Equal(new GoveeStatus(true, 64, 255, 180, 90, 2700), status);
    }

    [Fact]
    public void StatusReplyWithoutWhiteHasNoTemperature()
    {
        var status = GoveeClient.ParseStatus(Encoding.UTF8.GetBytes(
            """{"msg":{"cmd":"devStatus","data":{"onOff":0,"brightness":100,"color":{"r":0,"g":0,"b":255}}}}"""));

        Assert.Equal(new GoveeStatus(false, 100, 0, 0, 255, 0), status);
    }

    [Theory]
    [InlineData("""{"msg":{"cmd":"scan","data":{}}}""")]
    [InlineData("""not json""")]
    [InlineData("""{"other":1}""")]
    public void OtherMessagesAreNotAStatus(string message)
    {
        Assert.Null(GoveeClient.ParseStatus(Encoding.UTF8.GetBytes(message)));
    }
}

public class FixedColorIdleTests
{
    [Fact]
    public void AConfigFromBeforeTakesTheStaticScreenValues()
    {
        var config = new AppConfig { StaticScreenOff = true, StaticScreenOffMinutes = 30 };

        config.ResolveFixedColorIdle();

        Assert.True(config.FixedColorIdleOff);
        Assert.Equal(30, config.FixedColorIdleMinutes);
    }

    [Fact]
    public void OwnValuesAreKept()
    {
        var config = new AppConfig { StaticScreenOff = true, StaticScreenOffMinutes = 30, FixedColorIdleOff = false, FixedColorIdleMinutes = 5 };

        config.ResolveFixedColorIdle();

        Assert.False(config.FixedColorIdleOff);
        Assert.Equal(5, config.FixedColorIdleMinutes);
    }
}

public class CustomColorsTests
{
    private static readonly string[] Presets = { "#FF1A1A", "#1A4DFF" };

    [Fact]
    public void NormalizeCleansTheStoredList()
    {
        var colors = CustomColors.Normalize(new[] { "#12ab34", "nope", "#12AB34", "#ABCDEF", "" });

        Assert.Equal(new[] { "#12AB34", "#ABCDEF" }, colors);
        Assert.Empty(CustomColors.Normalize(null));
    }

    [Fact]
    public void NormalizeKeepsAtMostTheMaximum()
    {
        var many = Enumerable.Range(0, 30).Select(i => FixedColor.ToHex((byte)i, 0, 0));

        Assert.Equal(CustomColors.Max, CustomColors.Normalize(many).Count);
    }

    [Fact]
    public void AddAppendsAndRemoveDeletes()
    {
        var colors = CustomColors.Add(null, "#123456");
        colors = CustomColors.Add(colors, "#abcdef");

        Assert.Equal(new[] { "#123456", "#ABCDEF" }, colors);
        Assert.Equal(new[] { "#ABCDEF" }, CustomColors.Remove(colors, "#123456"));
        Assert.Equal(new[] { "#123456" }, CustomColors.Remove(colors, "#abcdef"));
    }

    [Fact]
    public void CanAddOnlyANewColorWithRoomLeft()
    {
        var colors = new List<string> { "#123456" };

        Assert.True(CustomColors.CanAdd(colors, Presets, "#654321"));
        Assert.False(CustomColors.CanAdd(colors, Presets, "#123456"));    // already there
        Assert.False(CustomColors.CanAdd(colors, Presets, "#ff1a1a"));    // a preset
        Assert.False(CustomColors.CanAdd(colors, Presets, "red"));        // not a color

        var full = Enumerable.Range(0, CustomColors.Max).Select(i => FixedColor.ToHex((byte)i, 1, 1)).ToList();
        Assert.False(CustomColors.CanAdd(full, Presets, "#654321"));
    }
}
