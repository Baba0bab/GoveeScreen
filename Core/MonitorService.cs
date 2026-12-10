using System.Runtime.InteropServices;
using Microsoft.Win32;
using Vortice.DXGI;

namespace GoveeScreenV2.Core;

public record MonitorInfo(string DeviceName, string Name, int AdapterIndex, int OutputIndex, int Width, int Height, bool IsPrimary)
{
    private readonly string? _id;

    /// <summary>
    /// Identifiant matériel stable (<see cref="MonitorIdentity"/>), sous lequel la config range
    /// l'écran ; son nom Windows (<see cref="DeviceName"/>) s'il n'a pas pu être lu.
    /// </summary>
    public string Id { get => _id ?? DeviceName; init => _id = value; }

    public string FriendlyName => $"{Name} ({Width}×{Height})";
    public string Resolution => $"{Width} × {Height}";

    public override string ToString() => FriendlyName;
}

/// <summary>Rectangle en pixels physiques, relatif au coin haut-gauche de l'écran.</summary>
public readonly record struct ScreenRegion(int X, int Y, int Width, int Height);

/// <summary>
/// État d'un écran pour la capture. FullscreenWindow : application en plein écran sur cet écran
/// (IntPtr.Zero sinon) ; FullscreenZOrder : son rang d'affichage (1 = la plus haute).
/// </summary>
public readonly record struct ScreenState(ScreenRegion WorkArea, IntPtr FullscreenWindow, int FullscreenZOrder);

/// <summary>État de tous les écrans (par device GDI) et fenêtre au premier plan.</summary>
public sealed record DesktopState(IReadOnlyDictionary<string, ScreenState> Screens, IntPtr ForegroundWindow);

/// <summary>
/// Énumère les écrans via DXGI et les associe à leur nom commercial.
/// Le nom vient de l'EDID via QueryDisplayConfig (ex. "LG ULTRAGEAR") — EnumDisplayDevices
/// ne renvoie souvent que le nom du pilote ("Generic PnP Monitor").
/// La résolution vient d'EnumDisplaySettings (pixels physiques, insensible à la virtualisation DPI).
/// L'association DXGI ↔ noms se fait par device path GDI ("\\.\DISPLAY1"), commun aux deux APIs.
/// </summary>
public static class MonitorService
{
    // ===== EnumDisplayDevices (fallback nom + liste des devices GDI) =====

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    // ===== EnumDisplaySettings (résolution physique) =====

    private const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    // ===== QueryDisplayConfig (nom commercial EDID) =====

    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_RATIONAL
    {
        public uint Numerator;
        public uint Denominator;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public DISPLAYCONFIG_RATIONAL refreshRate;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo;
        public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        public uint infoType;
        public uint id;
        public LUID adapterId;
        // union (targetMode / sourceMode / desktopImageInfo) couverte par Size = 64
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME requestPacket);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);

    /// <summary>
    /// Écran branché sur chaque device GDI ("\\.\DISPLAY1") : nom EDID ("LG ULTRAGEAR", null s'il
    /// manque) et chemin du périphérique, d'où vient son identifiant matériel.
    /// </summary>
    private static Dictionary<string, (string? Name, string Path)> GetTargets()
    {
        var map = new Dictionary<string, (string? Name, string Path)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0)
                return map;

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                return map;

            for (int i = 0; i < pathCount; i++)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                        adapterId = paths[i].sourceInfo.adapterId,
                        id = paths[i].sourceInfo.id
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0)
                    continue;

                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
                    {
                        type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                        size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                        adapterId = paths[i].targetInfo.adapterId,
                        id = paths[i].targetInfo.id
                    }
                };
                if (DisplayConfigGetDeviceInfo(ref target) != 0)
                    continue;

                // Écrans en miroir : le premier garde la source
                string? name = string.IsNullOrWhiteSpace(target.monitorFriendlyDeviceName) ? null : target.monitorFriendlyDeviceName;
                map.TryAdd(source.viewGdiDeviceName, (name, target.monitorDevicePath ?? ""));
            }
        }
        catch
        {
            // On retombe sur EnumDisplayDevices
        }
        return map;
    }

    /// <summary>Identifiant matériel d'un écran : modèle et numéro de série de son EDID (registre), sinon modèle et port.</summary>
    private static string? GetMonitorId(string devicePath)
    {
        if (MonitorIdentity.ParseDevicePath(devicePath) is not { } parsed)
            return null;
        string? serial = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parsed.Model}\{parsed.Instance}\Device Parameters");
            serial = MonitorIdentity.EdidSerial(key?.GetValue("EDID") as byte[]);
        }
        catch
        {
            // EDID illisible : l'écran est reconnu par son port
        }
        return MonitorIdentity.FromDevicePath(devicePath, serial);
    }

    /// <summary>Fallback : nom du pilote par device GDI (souvent "Generic PnP Monitor").</summary>
    private static Dictionary<string, string> GetDriverNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var adapter = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };

        for (uint i = 0; EnumDisplayDevices(null, i, ref adapter, 0); i++)
        {
            var monitor = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (EnumDisplayDevices(adapter.DeviceName, 0, ref monitor, 0) && !string.IsNullOrWhiteSpace(monitor.DeviceString))
                map[adapter.DeviceName] = monitor.DeviceString;
        }

        return map;
    }

    /// <summary>Résolution physique de l'écran (indépendante du scaling DPI).</summary>
    private static (int Width, int Height)? GetPhysicalResolution(string deviceName)
    {
        var devMode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        if (EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref devMode) && devMode.dmPelsWidth > 0)
            return ((int)devMode.dmPelsWidth, (int)devMode.dmPelsHeight);
        return null;
    }

    // ===== HMONITOR & détection de fenêtre plein écran =====

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hwnd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const long WS_CAPTION = 0x00C00000;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const int DWMWA_CLOAKED = 14;

    /// <summary>
    /// Une fenêtre qui couvre moins de cette part d'un écran ne décide pas de son état : une
    /// notification, une fenêtre de discussion ou une vidéo incrustée par-dessus un jeu en plein
    /// écran ne l'interrompent pas.
    /// </summary>
    private const double MinDecidingCoverage = 0.25;

    /// <summary>
    /// Écrans du bureau et leur position, en une chaîne courte et rapide à lire : elle change quand
    /// un écran est branché, débranché ou déplacé.
    /// </summary>
    public static string DesktopSignature()
    {
        var parts = new List<string>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMonitor, ref info))
            {
                var r = info.rcMonitor;
                parts.Add($"{info.szDevice}:{r.Left},{r.Top},{r.Right},{r.Bottom}");
            }
            return true;
        }, IntPtr.Zero);
        return string.Join("|", parts);
    }

    /// <summary>HMONITOR de l'écran dont le device GDI est <paramref name="deviceName"/> ("\\.\DISPLAY1").</summary>
    public static IntPtr GetMonitorHandle(string deviceName)
    {
        IntPtr found = IntPtr.Zero;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMonitor, ref info) &&
                string.Equals(info.szDevice, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                found = hMonitor;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private sealed class MonitorScan
    {
        public required string DeviceName;
        public required IntPtr Handle;
        public required RECT Bounds;
        public required ScreenRegion WorkArea;
        public bool Decided;
        public IntPtr FullscreenWindow;
        public int FullscreenZOrder;
    }

    /// <summary>
    /// État de tous les écrans pour la capture, en un passage (un EnumDisplayMonitors et un
    /// parcours des fenêtres du premier plan vers l'arrière-plan) :
    /// <list type="bullet">
    /// <item>FullscreenWindow : fenêtre qui couvre entièrement l'écran et que rien de notable ne
    /// recouvre (jeu, vidéo en plein écran), qu'elle soit au premier plan ou non. Sert à suivre
    /// l'écran d'une application en plein écran, et de cible de secours quand la capture d'écran
    /// ne voit pas le contenu (plein écran exclusif, ex. Minecraft 1.8.8).</item>
    /// <item>WorkArea : zone de travail (sans la barre des tâches ni les barres ancrées),
    /// relative à l'écran.</item>
    /// </list>
    /// Les écrans introuvables sont absents du résultat.
    /// </summary>
    public static DesktopState GetDesktopState()
    {
        var scans = new List<MonitorScan>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (hMonitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMonitor, ref info))
            {
                scans.Add(new MonitorScan
                {
                    DeviceName = info.szDevice,
                    Handle = hMonitor,
                    Bounds = info.rcMonitor,
                    WorkArea = new ScreenRegion(
                        info.rcWork.Left - info.rcMonitor.Left,
                        info.rcWork.Top - info.rcMonitor.Top,
                        info.rcWork.Right - info.rcWork.Left,
                        info.rcWork.Bottom - info.rcWork.Top)
                });
            }
            return true;
        }, IntPtr.Zero);

        FindFullscreenWindows(scans);

        var screens = new Dictionary<string, ScreenState>(StringComparer.OrdinalIgnoreCase);
        foreach (var scan in scans)
            screens[scan.DeviceName] = new ScreenState(scan.WorkArea, scan.FullscreenWindow, scan.FullscreenZOrder);
        return new DesktopState(screens, GetForegroundWindow());
    }

    /// <summary>
    /// Parcourt les fenêtres visibles dans l'ordre d'affichage (la plus haute d'abord) : pour
    /// chaque écran, la première fenêtre notable qui le recouvre décide. Si elle le couvre en
    /// entier, c'est une application en plein écran ; sinon l'écran est en usage normal.
    /// Sont ignorés : barres des tâches, bureau, fenêtres masquées (autre bureau virtuel, appli
    /// suspendue), réduites, fenêtres outils et surcouches transparentes (Discord, Steam, GeForce).
    /// </summary>
    private static void FindFullscreenWindows(List<MonitorScan> scans)
    {
        if (scans.Count == 0)
            return;
        int undecided = scans.Count;
        int zOrder = 0;
        var className = new char[64];

        EnumWindows((hwnd, _) =>
        {
            zOrder++;
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd))
                return true;
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_NOACTIVATE)) != 0)
                return true;
            if (!GetWindowRect(hwnd, out RECT rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top)
                return true;
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            int length = GetClassName(hwnd, className, className.Length);
            if (className.AsSpan(0, Math.Max(length, 0)) is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                return true;

            // Fenêtre agrandie classique (barre de titre) : couvre tout l'écran quand la barre des
            // tâches se masque automatiquement, mais ce n'est pas du plein écran. Les navigateurs
            // retirent la barre de titre en plein écran.
            bool maximizedWindow = IsZoomed(hwnd) && (GetWindowLongPtr(hwnd, GWL_STYLE).ToInt64() & WS_CAPTION) == WS_CAPTION;
            IntPtr home = IntPtr.Zero;

            foreach (var scan in scans)
            {
                if (scan.Decided)
                    continue;
                var m = scan.Bounds;
                long overlapW = Math.Min(rect.Right, m.Right) - Math.Max(rect.Left, m.Left);
                long overlapH = Math.Min(rect.Bottom, m.Bottom) - Math.Max(rect.Top, m.Top);
                if (overlapW <= 0 || overlapH <= 0)
                    continue;
                bool covers = rect.Left <= m.Left && rect.Top <= m.Top && rect.Right >= m.Right && rect.Bottom >= m.Bottom;
                long area = (long)(m.Right - m.Left) * (m.Bottom - m.Top);
                if (!covers && overlapW * overlapH < area * MinDecidingCoverage)
                    continue;

                scan.Decided = true;
                undecided--;
                if (covers && !maximizedWindow)
                {
                    // Une fenêtre étirée sur plusieurs écrans n'est en plein écran que sur le sien
                    if (home == IntPtr.Zero)
                        home = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
                    if (home == scan.Handle)
                    {
                        scan.FullscreenWindow = hwnd;
                        scan.FullscreenZOrder = zOrder;
                    }
                }
            }
            return undecided > 0;
        }, IntPtr.Zero);
    }

    public static List<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();
        var targets = GetTargets();
        var driverNames = GetDriverNames();
        var usedNames = new Dictionary<string, int>();
        var usedIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using IDXGIFactory1 factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

        for (uint a = 0; factory.EnumAdapters1(a, out IDXGIAdapter1 adapter).Success; a++)
        {
            using (adapter)
            {
                for (uint o = 0; adapter.EnumOutputs(o, out IDXGIOutput output).Success; o++)
                {
                    using (output)
                    {
                        var desc = output.Description;
                        if (!desc.AttachedToDesktop)
                            continue;

                        string deviceName = desc.DeviceName;

                        var resolution = GetPhysicalResolution(deviceName)
                            ?? (desc.DesktopCoordinates.Right - desc.DesktopCoordinates.Left,
                                desc.DesktopCoordinates.Bottom - desc.DesktopCoordinates.Top);

                        targets.TryGetValue(deviceName, out var target);
                        string friendly = target.Name is { } edid ? edid
                            : driverNames.TryGetValue(deviceName, out var driver) ? driver
                            : deviceName.Replace(@"\\.\", "");

                        // Distingue deux moniteurs identiques ("LG TV", "LG TV (2)")
                        if (usedNames.TryGetValue(friendly, out int count))
                        {
                            usedNames[friendly] = count + 1;
                            friendly = $"{friendly} ({count + 1})";
                        }
                        else
                        {
                            usedNames[friendly] = 1;
                        }

                        // L'écran principal est toujours à l'origine du bureau virtuel
                        bool isPrimary = desc.DesktopCoordinates.Left == 0 && desc.DesktopCoordinates.Top == 0;

                        // Deux écrans au même numéro de série (numéro factice du fabricant) : le second devient « …#2 »
                        string? id = target.Path is { Length: > 0 } path ? GetMonitorId(path) : null;
                        if (id is not null)
                        {
                            int same = usedIds.GetValueOrDefault(id) + 1;
                            usedIds[id] = same;
                            if (same > 1)
                                id = $"{id}#{same}";
                        }

                        monitors.Add(new MonitorInfo(
                            deviceName,
                            friendly,
                            (int)a, (int)o,
                            resolution.Item1, resolution.Item2,
                            isPrimary) { Id = id ?? deviceName });
                    }
                }
            }
        }

        return monitors;
    }
}
