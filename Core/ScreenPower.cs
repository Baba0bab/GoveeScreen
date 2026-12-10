// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using System.Runtime.InteropServices;

namespace GoveeScreenV2.Core;

/// <summary>Quand aucun écran choisi n'est allumé et branché.</summary>
public enum ScreensAwayAction
{
    /// <summary>Lampe éteinte jusqu'au retour d'un écran choisi.</summary>
    TurnOff,
    /// <summary>La lampe suit en attendant les écrans encore allumés.</summary>
    FollowOthers,
    /// <summary>La lampe prend en attendant la couleur fixe.</summary>
    FixedColor,
    /// <summary>Rien n'est envoyé : la lampe garde sa dernière couleur.</summary>
    Keep
}

/// <summary>Ce que le moteur suit, d'après les écrans choisis et ceux qui sont éteints.</summary>
/// <param name="All">Écrans allumés (un plein écran peut y compter).</param>
/// <param name="Selected">Écrans dont la couleur est combinée.</param>
/// <param name="UseFixedColor">La couleur fixe remplace les écrans.</param>
/// <param name="KeepLamp">Aucun écran suivi, et la lampe garde sa couleur au lieu de s'éteindre.</param>
/// <param name="Away">Aucun écran choisi n'est allumé et branché.</param>
public sealed record EngineSources(
    IReadOnlyList<MonitorInfo> All, IReadOnlyList<MonitorInfo> Selected, bool UseFixedColor, bool KeepLamp, bool Away);

public static class ScreenSources
{
    public static ScreensAwayAction ParseAway(string? value) => value switch
    {
        "others" => ScreensAwayAction.FollowOthers,
        "fixed" => ScreensAwayAction.FixedColor,
        "keep" => ScreensAwayAction.Keep,
        _ => ScreensAwayAction.TurnOff
    };

    public static string FormatAway(ScreensAwayAction action) => action switch
    {
        ScreensAwayAction.FollowOthers => "others",
        ScreensAwayAction.FixedColor => "fixed",
        ScreensAwayAction.Keep => "keep",
        _ => "off"
    };

    /// <summary>
    /// Écrans suivis : les écrans choisis encore allumés (un écran éteint parmi plusieurs ne compte
    /// plus) ; s'il n'en reste aucun, ce que demande <paramref name="away"/>. Pur, donc testable.
    /// </summary>
    /// <param name="monitors">Écrans branchés.</param>
    /// <param name="chosen">Écrans choisis parmi eux (vide : débranchés, ou couleur fixe).</param>
    public static EngineSources Choose(IReadOnlyList<MonitorInfo> monitors, IReadOnlyList<MonitorInfo> chosen,
        bool fixedColorSelected, ScreensAwayAction away, Func<MonitorInfo, bool> isOff)
    {
        var on = monitors.Where(m => !isOff(m)).ToList();
        var none = Array.Empty<MonitorInfo>();
        if (fixedColorSelected)
            return new EngineSources(on, none, UseFixedColor: true, KeepLamp: false, Away: false);
        var chosenOn = chosen.Where(m => !isOff(m)).ToList();
        if (chosenOn.Count > 0)
            return new EngineSources(on, chosenOn, UseFixedColor: false, KeepLamp: false, Away: false);
        return away switch
        {
            ScreensAwayAction.FollowOthers => new EngineSources(on, on, false, false, Away: true),
            ScreensAwayAction.FixedColor => new EngineSources(on, none, UseFixedColor: true, false, Away: true),
            ScreensAwayAction.Keep => new EngineSources(on, none, false, KeepLamp: true, Away: true),
            _ => new EngineSources(on, none, false, false, Away: true)
        };
    }
}

/// <summary>
/// Écran éteint d'après ses réponses DDC/CI (code VCP 0xD6, mode d'alimentation : 1 allumé,
/// 2 à 5 veille ou éteint). Seul un écran qui a déjà répondu « allumé » est cru : un écran qui
/// répond n'importe quoi, ou pas du tout, reste allumé. Pur, donc testable.
/// </summary>
public sealed class ScreenPowerTracker
{
    /// <summary>Réponses « éteint » d'affilée avant de le croire (une réponse isolée peut être fausse).</summary>
    public const int OffRepliesNeeded = 2;

    /// <summary>
    /// Silence après lequel un écran qui répondait est éteint : certains écrans ne répondent plus
    /// une fois éteints. Plus long que les ratés passagers du bus (jusqu'à 4 s observées).
    /// </summary>
    public const long SilenceMs = 10_000;

    private bool _answeredOn;
    private int _offReplies;
    private long _lastReply;

    public bool IsOff { get; private set; }

    /// <param name="powerMode">Mode d'alimentation lu, null sans réponse.</param>
    /// <returns>L'état allumé / éteint a changé.</returns>
    public bool Update(long nowMs, int? powerMode)
    {
        bool wasOff = IsOff;
        if (powerMode is { } mode)
        {
            _lastReply = nowMs;
            if (mode == 1)
            {
                _answeredOn = true;
                _offReplies = 0;
                IsOff = false;
            }
            else if (_answeredOn && mode is >= 2 and <= 5 && ++_offReplies >= OffRepliesNeeded)
            {
                IsOff = true;
            }
        }
        else if (_answeredOn && nowMs - _lastReply >= SilenceMs)
        {
            IsOff = true;
        }
        return IsOff != wasOff;
    }

    /// <summary>
    /// L'écran recommence à être interrogé : il compte comme allumé et le délai de silence repart.
    /// Qu'il ait déjà répondu « allumé » reste acquis.
    /// </summary>
    /// <returns>Il comptait comme éteint.</returns>
    public bool Restart(long nowMs)
    {
        bool wasOff = IsOff;
        IsOff = false;
        _offReplies = 0;
        _lastReply = nowMs;
        return wasOff;
    }
}

/// <summary>
/// Demande régulièrement aux écrans indiqués s'ils sont allumés (DDC/CI), sur un thread à part :
/// une lecture prend environ 60 ms par écran. Utile pour les écrans que Windows garde dans le
/// bureau quand on les éteint ; ceux qui en disparaissent sont vus comme débranchés.
/// </summary>
public sealed class ScreenPowerMonitor : IDisposable
{
    public const int PollIntervalMs = 1500;
    private const byte VcpPowerMode = 0xD6;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, uint count, [Out] PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint count, PHYSICAL_MONITOR[] monitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out int type, out uint current, out uint maximum);

    private readonly object _lock = new();
    private readonly Dictionary<string, ScreenPowerTracker> _trackers = new(StringComparer.OrdinalIgnoreCase);
    private MonitorInfo[] _polled = Array.Empty<MonitorInfo>();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private volatile bool _running = true;

    /// <summary>Un écran s'est éteint ou rallumé (appelé depuis n'importe quel thread).</summary>
    public event Action? Changed;

    public ScreenPowerMonitor()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "GoveeScreen DDC/CI", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <param name="plugged">Écrans branchés : les autres sont oubliés (rebranchés, ils repartent de zéro).</param>
    /// <param name="polled">Écrans à interroger ; les autres comptent comme allumés (aucun : lectures arrêtées).</param>
    public void SetScreens(IReadOnlyList<MonitorInfo> plugged, IReadOnlyList<MonitorInfo> polled)
    {
        var pluggedIds = plugged.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var polledIds = polled.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        long now = Environment.TickCount64;
        bool changed = false;
        lock (_lock)
        {
            var wasPolled = _polled.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, tracker) in _trackers.ToList())
            {
                if (!pluggedIds.Contains(id))
                {
                    changed |= tracker.IsOff;
                    _trackers.Remove(id);
                }
                else if (!polledIds.Contains(id) || !wasPolled.Contains(id))
                {
                    changed |= tracker.Restart(now);
                }
            }
            _polled = polled.ToArray();
        }
        _wake.Set();
        if (changed)
            Changed?.Invoke();
    }

    public bool IsOff(MonitorInfo monitor)
    {
        lock (_lock)
            return _trackers.TryGetValue(monitor.Id, out var tracker) && tracker.IsOff;
    }

    private void Run()
    {
        while (_running)
        {
            MonitorInfo[] polled;
            lock (_lock)
                polled = _polled;
            if (polled.Length == 0)
            {
                _wake.WaitOne();
                continue;
            }

            bool changed = false;
            foreach (var screen in polled)
            {
                int? mode = ReadPowerMode(screen.DeviceName);
                lock (_lock)
                {
                    // Plus interrogé (choix changé, débranché) pendant la lecture : réponse ignorée
                    if (!_polled.Any(m => string.Equals(m.Id, screen.Id, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if (!_trackers.TryGetValue(screen.Id, out var tracker))
                        _trackers[screen.Id] = tracker = new ScreenPowerTracker();
                    changed |= tracker.Update(Environment.TickCount64, mode);
                }
            }
            if (changed)
                Changed?.Invoke();
            _wake.WaitOne(PollIntervalMs);
        }
    }

    /// <summary>Mode d'alimentation DDC/CI d'un écran, null s'il ne répond pas (ou n'a pas DDC/CI).</summary>
    private static int? ReadPowerMode(string deviceName)
    {
        try
        {
            IntPtr hMonitor = MonitorService.GetMonitorHandle(deviceName);
            if (hMonitor == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) || count == 0)
                return null;
            var physical = new PHYSICAL_MONITOR[count];
            if (!GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
                return null;
            try
            {
                // Écrans en miroir : le premier représente la source
                return GetVCPFeatureAndVCPFeatureReply(physical[0].hPhysicalMonitor, VcpPowerMode, out _, out uint current, out _)
                    ? (int)current
                    : null;
            }
            finally
            {
                DestroyPhysicalMonitors(count, physical);
            }
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _running = false;
        _wake.Set();
        _thread.Join(500);
    }
}
