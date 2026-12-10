// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using GoveeScreenV2.Core;
using Xunit;

namespace GoveeScreenV2.Tests;

public class ScreenPowerTests
{
    private static readonly MonitorInfo A = Monitor(1);
    private static readonly MonitorInfo B = Monitor(2);
    private static readonly MonitorInfo C = Monitor(3);
    private static readonly MonitorInfo[] All = [A, B, C];

    private static MonitorInfo Monitor(int n) =>
        new($@"\\.\DISPLAY{n}", $"Screen {n}", 0, n - 1, 1920, 1080, n == 1) { Id = $"MON{n}-SERIAL" };

    private static Func<MonitorInfo, bool> Off(params MonitorInfo[] off) => m => off.Contains(m);

    // ----- Réglage -----

    [Theory]
    [InlineData("off", ScreensAwayAction.TurnOff)]
    [InlineData("others", ScreensAwayAction.FollowOthers)]
    [InlineData("fixed", ScreensAwayAction.FixedColor)]
    [InlineData("keep", ScreensAwayAction.Keep)]
    [InlineData(null, ScreensAwayAction.TurnOff)]
    [InlineData("unknown", ScreensAwayAction.TurnOff)]
    public void Away_setting_round_trips_and_defaults_to_turning_the_lamp_off(string? value, ScreensAwayAction expected)
    {
        Assert.Equal(expected, ScreenSources.ParseAway(value));
        Assert.Equal(expected, ScreenSources.ParseAway(ScreenSources.FormatAway(expected)));
    }

    // ----- Écrans suivis -----

    [Fact]
    public void Chosen_displays_that_are_on_are_followed()
    {
        var sources = ScreenSources.Choose(All, [A, B], false, ScreensAwayAction.TurnOff, Off());

        Assert.Equal([A, B], sources.Selected);
        Assert.Equal(All, sources.All);
        Assert.False(sources.Away);
        Assert.False(sources.UseFixedColor);
        Assert.False(sources.KeepLamp);
    }

    [Fact]
    public void A_display_turned_off_among_several_chosen_ones_no_longer_counts()
    {
        var sources = ScreenSources.Choose(All, [A, B], false, ScreensAwayAction.TurnOff, Off(B));

        Assert.Equal([A], sources.Selected);
        Assert.Equal([A, C], sources.All);   // un plein écran sur un écran éteint n'est pas suivi
        Assert.False(sources.Away);
    }

    [Fact]
    public void All_chosen_displays_off_turns_the_lamp_off_by_default()
    {
        var sources = ScreenSources.Choose(All, [A], false, ScreensAwayAction.TurnOff, Off(A));

        Assert.Empty(sources.Selected);
        Assert.True(sources.Away);
        Assert.False(sources.UseFixedColor);
        Assert.False(sources.KeepLamp);
    }

    [Fact]
    public void Unplugged_chosen_displays_count_as_away()
    {
        var sources = ScreenSources.Choose([B, C], [], false, ScreensAwayAction.TurnOff, Off());

        Assert.Empty(sources.Selected);
        Assert.True(sources.Away);
    }

    [Fact]
    public void Following_the_other_displays_takes_those_still_on()
    {
        var sources = ScreenSources.Choose(All, [A], false, ScreensAwayAction.FollowOthers, Off(A, C));

        Assert.Equal([B], sources.Selected);
        Assert.True(sources.Away);
    }

    [Fact]
    public void Following_the_other_displays_with_none_on_turns_the_lamp_off()
    {
        var sources = ScreenSources.Choose(All, [A], false, ScreensAwayAction.FollowOthers, Off(A, B, C));

        Assert.Empty(sources.Selected);
        Assert.False(sources.UseFixedColor);
        Assert.False(sources.KeepLamp);
    }

    [Fact]
    public void The_fixed_color_can_take_over()
    {
        var sources = ScreenSources.Choose(All, [A], false, ScreensAwayAction.FixedColor, Off(A));

        Assert.Empty(sources.Selected);
        Assert.True(sources.UseFixedColor);
        Assert.True(sources.Away);
    }

    [Fact]
    public void The_lamp_can_be_left_as_it_is()
    {
        var sources = ScreenSources.Choose(All, [A], false, ScreensAwayAction.Keep, Off(A));

        Assert.Empty(sources.Selected);
        Assert.True(sources.KeepLamp);
        Assert.False(sources.UseFixedColor);
    }

    [Fact]
    public void The_chosen_fixed_color_is_not_away()
    {
        var sources = ScreenSources.Choose(All, [], true, ScreensAwayAction.Keep, Off(A));

        Assert.True(sources.UseFixedColor);
        Assert.False(sources.Away);
        Assert.False(sources.KeepLamp);
        Assert.Equal([B, C], sources.All);
    }

    // ----- État DDC/CI -----

    [Fact]
    public void A_display_is_off_after_two_standby_replies()
    {
        var tracker = new ScreenPowerTracker();
        Assert.False(tracker.Update(0, 1));
        Assert.False(tracker.Update(1500, 4));
        Assert.False(tracker.IsOff);
        Assert.True(tracker.Update(3000, 5));
        Assert.True(tracker.IsOff);

        Assert.True(tracker.Update(4500, 1));
        Assert.False(tracker.IsOff);
    }

    [Fact]
    public void A_single_standby_reply_is_not_trusted()
    {
        var tracker = new ScreenPowerTracker();
        tracker.Update(0, 1);
        tracker.Update(1500, 4);
        tracker.Update(3000, 1);
        tracker.Update(4500, 4);

        Assert.False(tracker.IsOff);
    }

    [Fact]
    public void A_display_that_never_answered_on_stays_on()
    {
        var tracker = new ScreenPowerTracker();
        for (long t = 0; t < 30_000; t += 1500)
            tracker.Update(t, t % 3000 == 0 ? 4 : null);

        Assert.False(tracker.IsOff);
    }

    [Fact]
    public void Odd_power_values_are_ignored()
    {
        var tracker = new ScreenPowerTracker();
        tracker.Update(0, 1);
        tracker.Update(1500, 0);
        tracker.Update(3000, 255);
        tracker.Update(4500, 0);

        Assert.False(tracker.IsOff);
    }

    [Fact]
    public void Silence_longer_than_bus_hiccups_means_off()
    {
        var tracker = new ScreenPowerTracker();
        tracker.Update(0, 1);
        tracker.Update(4000, null);   // ratés passagers : jusqu'à 4 s observées
        Assert.False(tracker.IsOff);
        tracker.Update(ScreenPowerTracker.SilenceMs - 1, null);
        Assert.False(tracker.IsOff);
        Assert.True(tracker.Update(ScreenPowerTracker.SilenceMs, null));
        Assert.True(tracker.IsOff);
    }

    [Fact]
    public void Restarting_counts_the_display_as_on_and_restarts_the_silence_delay()
    {
        var tracker = new ScreenPowerTracker();
        tracker.Update(0, 1);
        tracker.Update(20_000, null);
        Assert.True(tracker.IsOff);

        Assert.True(tracker.Restart(60_000));
        Assert.False(tracker.IsOff);
        tracker.Update(61_500, null);
        Assert.False(tracker.IsOff);

        // Avoir répondu « allumé » reste acquis : la veille est crue sans nouvelle réponse « allumé »
        tracker.Update(63_000, 4);
        tracker.Update(64_500, 4);
        Assert.True(tracker.IsOff);
    }
}
