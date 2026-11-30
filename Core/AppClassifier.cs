using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GoveeScreenV2.Core;

/// <summary>Application qui possède une fenêtre : exe, nom affiché et type détecté.</summary>
public sealed record AppIdentity(string ExePath, string DisplayName)
{
    /// <summary>Nom de l'exe en minuscules ("chrome.exe"), clé des types forcés dans la config.</summary>
    public string ExeName => Path.GetFileName(ExePath).ToLowerInvariant();
}

/// <summary>
/// Type d'une application (Jeu, Vidéo, Autre) pour départager plusieurs plein écran.
/// Un type forcé par l'utilisateur l'emporte ; sinon :
/// <list type="bullet">
/// <item>Jeu : reconnu par la Game Bar de Windows (registre GameConfigStore), ou installé par une
/// boutique de jeux (dossiers Steam, Epic, GOG, Xbox, Ubisoft, EA, Riot, Battle.net…).</item>
/// <item>Vidéo : navigateurs et lecteurs vidéo connus.</item>
/// <item>Autre : tout le reste.</item>
/// </list>
/// </summary>
public sealed class AppClassifier
{
    private static readonly string[] GameFolderMarkers =
    {
        @"\steamapps\common\", @"\epic games\", @"\gog galaxy\games\", @"\gog games\", @"\xboxgames\",
        @"\ubisoft game launcher\games\", @"\ea games\", @"\electronic arts\", @"\riot games\",
        @"\battle.net\", @"\rockstar games\", @"\amazon games\library\", @"\itch\apps\"
    };

    private static readonly HashSet<string> VideoApps = new(StringComparer.OrdinalIgnoreCase)
    {
        // Navigateurs (YouTube, Netflix, Twitch… en plein écran)
        "chrome.exe", "msedge.exe", "firefox.exe", "brave.exe", "opera.exe", "opera_gx.exe", "vivaldi.exe",
        "arc.exe", "zen.exe", "librewolf.exe", "waterfox.exe", "floorp.exe", "chromium.exe", "thorium.exe", "yandex.exe",
        // Lecteurs
        "vlc.exe", "mpc-hc.exe", "mpc-hc64.exe", "mpc-be.exe", "mpc-be64.exe", "mpv.exe", "potplayer.exe",
        "potplayermini.exe", "potplayermini64.exe", "kmplayer.exe", "kmplayer64x.exe", "wmplayer.exe", "smplayer.exe",
        "gom.exe", "kodi.exe", "plex.exe", "plex htpc.exe", "jellyfinmediaplayer.exe", "stremio.exe",
        "video.ui.exe", "microsoft.media.player.exe", "netflix.exe", "disneyplus.exe", "primevideo.exe",
        "appletv.exe", "crunchyroll.exe", "molotov.exe", "obs64.exe"
    };

    private static readonly TimeSpan GameListLifetime = TimeSpan.FromMinutes(5);

    private HashSet<string> _gamePaths = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _gamePathsRead = DateTime.MinValue;
    private readonly Dictionary<int, AppIdentity?> _byProcess = new();

    /// <summary>
    /// Type d'une application d'après son exe. Pur (liste des jeux de la Game Bar fournie) : testable.
    /// </summary>
    public static AppCategory Classify(string exePath, IReadOnlyDictionary<string, AppCategory> overrides,
        IReadOnlySet<string> knownGames)
    {
        string exeName = Path.GetFileName(exePath).ToLowerInvariant();
        if (overrides.TryGetValue(exeName, out var forced))
            return forced;
        if (knownGames.Contains(exePath))
            return AppCategory.Game;
        if (VideoApps.Contains(exeName))
            return AppCategory.Video;
        string lower = exePath.ToLowerInvariant();
        foreach (var marker in GameFolderMarkers)
            if (lower.Contains(marker, StringComparison.Ordinal))
                return AppCategory.Game;
        return AppCategory.Other;
    }

    /// <summary>Type détecté automatiquement (sans les types forcés), pour l'afficher à l'utilisateur.</summary>
    public AppCategory ClassifyAuto(string exePath) =>
        Classify(exePath, EmptyOverrides, KnownGames());

    public AppCategory Classify(AppIdentity app, IReadOnlyDictionary<string, AppCategory> overrides) =>
        Classify(app.ExePath, overrides, KnownGames());

    private static readonly IReadOnlyDictionary<string, AppCategory> EmptyOverrides = new Dictionary<string, AppCategory>();

    /// <summary>Exe des jeux reconnus par la Game Bar, relus toutes les 5 minutes.</summary>
    private HashSet<string> KnownGames()
    {
        if (DateTime.UtcNow - _gamePathsRead < GameListLifetime)
            return _gamePaths;
        _gamePathsRead = DateTime.UtcNow;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            if (children is not null)
            {
                foreach (var name in children.GetSubKeyNames())
                {
                    using var child = children.OpenSubKey(name);
                    if (child?.GetValue("MatchedExeFullPath") is string path && path.Length > 0)
                        paths.Add(path);
                }
            }
        }
        catch
        {
            // Registre illisible : détection par dossiers seulement
        }
        _gamePaths = paths;
        return paths;
    }

    // ===== Application d'une fenêtre =====

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int processId);

    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, char[] exeName, ref int size);

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    /// <summary>
    /// Application d'une fenêtre (null si inaccessible). Les applis du Store sont hébergées par
    /// ApplicationFrameHost.exe : on cherche alors le processus de leur fenêtre enfant.
    /// </summary>
    public AppIdentity? FromWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out int pid);
        var app = FromProcess(pid);
        if (app is null || !app.ExeName.Equals("applicationframehost.exe", StringComparison.Ordinal))
            return app;

        int hosted = 0;
        EnumChildWindows(hwnd, (child, _) =>
        {
            GetWindowThreadProcessId(child, out int childPid);
            if (childPid != pid)
            {
                hosted = childPid;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return hosted != 0 ? FromProcess(hosted) ?? app : app;
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);

    private const uint GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    private const long WS_EX_TOOLWINDOW = 0x80;

    /// <summary>
    /// Applications ouvertes avec une fenêtre principale visible (celles de la barre des tâches),
    /// une seule fois chacune, triées par nom. GoveeScreen lui-même n'y figure pas.
    /// </summary>
    public List<AppIdentity> RunningApps()
    {
        var windows = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindowTextLength(hwnd) > 0 && GetWindow(hwnd, GW_OWNER) == IntPtr.Zero &&
                (GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) == 0 &&
                !(DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
                windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);

        string? self = Environment.ProcessPath;
        var apps = new Dictionary<string, AppIdentity>(StringComparer.OrdinalIgnoreCase);
        foreach (var hwnd in windows)
        {
            if (FromWindow(hwnd) is not { } app || string.Equals(app.ExePath, self, StringComparison.OrdinalIgnoreCase))
                continue;
            if (app.ExeName is "explorer.exe" or "applicationframehost.exe" or "textinputhost.exe")
                continue;
            apps.TryAdd(app.ExeName, app);
        }
        return apps.Values.OrderBy(a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private AppIdentity? FromProcess(int pid)
    {
        if (pid == 0)
            return null;
        if (_byProcess.TryGetValue(pid, out var cached))
            return cached;
        if (_byProcess.Count >= 64)
            _byProcess.Clear();   // identifiants de processus réutilisés : cache court

        AppIdentity? app = null;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process != IntPtr.Zero)
        {
            try
            {
                var buffer = new char[1024];
                int size = buffer.Length;
                if (QueryFullProcessImageName(process, 0, buffer, ref size))
                {
                    string path = new(buffer, 0, size);
                    app = new AppIdentity(path, DisplayNameOf(path));
                }
            }
            finally
            {
                CloseHandle(process);
            }
        }
        _byProcess[pid] = app;
        return app;
    }

    /// <summary>Description du fichier (« Google Chrome »), à défaut le nom de l'exe sans extension.</summary>
    public static string DisplayNameOf(string exePath)
    {
        try
        {
            string? description = FileVersionInfo.GetVersionInfo(exePath).FileDescription?.Trim();
            if (!string.IsNullOrEmpty(description))
                return description;
        }
        catch
        {
            // Fichier inaccessible
        }
        return Path.GetFileNameWithoutExtension(exePath);
    }
}
