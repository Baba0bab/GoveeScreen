using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Windows;
using System.Windows.Threading;
using GoveeScreenV2.Core;
using GoveeScreenV2.UI;

namespace GoveeScreenV2;

/// <summary>
/// Cœur de l'application, indépendant de la fenêtre : configuration, lampe, moteur de
/// synchronisation et icône de la zone de notification. La fenêtre n'existe que lorsqu'elle
/// est affichée : en zone de notification elle est détruite (arbre visuel, cible de rendu)
/// puis recréée à la demande, ce qui rend sa mémoire pendant que l'application tourne seule.
/// </summary>
public sealed class AppController : IDisposable
{
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly TrayIcon _tray;
    private readonly SessionWatcher _session;
    private MainWindow? _window;
    private bool _closingToTray;
    private bool _exiting;

    private volatile bool _windowVisible;             // fenêtre affichée et non réduite
    private volatile EngineUpdate? _pendingColor;     // dernière couleur reçue, affichée au retour de la fenêtre
    private DateTime _lastUiUpdate = DateTime.MinValue;
    private bool _lockPaused;                         // pause posée par le verrouillage, levée au déverrouillage
    private readonly DispatcherTimer _appUpdateTimer;
    private bool _installScheduled;                   // installation confiée au programme de mise à jour
    private bool _appUpdateNotified;
    private GoveeStatus? _lampBefore;                 // état de la lampe avant que GoveeScreen la pilote (restauration)
    private bool _lampControlled;                     // GoveeScreen a piloté la lampe (pas resté en pause depuis le démarrage)
    private bool _pauseKeptLamp;                      // pause manuelle avec la lampe laissée allumée

    public AppConfig Config { get; }
    public GoveeClient Govee { get; }
    public SyncEngine Engine { get; }
    public AppUpdater Updater { get; }
    public List<MonitorInfo> Monitors { get; private set; } = new();
    /// <summary>
    /// Écrans dont la couleur est combinée, dans l'ordre de <see cref="Monitors"/> ; vide avec la
    /// couleur fixe (exclusifs), jamais vide sinon s'il y a un écran.
    /// </summary>
    public IReadOnlyList<MonitorInfo> SelectedMonitors { get; private set; } = Array.Empty<MonitorInfo>();

    /// <summary>La couleur fixe remplace les écrans.</summary>
    public bool UsesFixedColor => Config.FixedColorSelected;

    public FixedColor FixedColor => FixedColor.FromConfig(Config);

    /// <summary>Application en plein écran que la lampe suit seule, null si elle suit les écrans choisis.</summary>
    public FullscreenFocusInfo? Focus { get; private set; }
    public EngineStatus Status { get; private set; } = EngineStatus.Starting;

    /// <summary>Dernière couleur affichée, null tant qu'aucune n'a été envoyée.</summary>
    public EngineUpdate? LastColor { get; private set; }

    public AppController()
    {
        Config = AppConfig.Load();
        Config.ResolveFixedColorIdle();
        Govee = new GoveeClient(Config.DeviceIp);
        Engine = new SyncEngine(Govee)
        {
            Render = RenderSettings.FromConfig(Config),
            Analysis = AnalysisSettings.FromConfig(Config),
            TargetFps = Config.CaptureFps,
            AutoFps = Config.CaptureFpsAuto,
            StaticScreenTimeout = StaticScreenTimeout(Config),
            FixedIdleTimeout = FixedIdleTimeout(Config),
            Fullscreen = BuildFullscreenPolicy(Config)
        };
        Engine.Updated += OnEngineUpdated;
        Engine.FocusChanged += focus => _dispatcher.BeginInvoke(() =>
        {
            Focus = focus;
            SetStatus(Status);   // l'écran suivi fait partie de l'état affiché
        });

        _tray = new TrayIcon(GetTrayState);
        _tray.OpenRequested += ShowWindow;
        _tray.PauseToggled += TogglePause;
        _tray.BrightnessSelected += SetBrightnessLevel;
        _tray.MonitorToggled += ToggleMonitor;
        _tray.FixedColorToggled += () => SetFixedColorSelected(!UsesFixedColor);
        _tray.ExitRequested += Exit;
        _tray.UpdateRequested += RestartToUpdate;
        _tray.NotificationClicked += ShowWindow;

        Updater = new AppUpdater(Config.AppUpdatePrerelease);
        Updater.StateChanged += () => _dispatcher.BeginInvoke(OnAppUpdateChanged);

        // Mises à jour : première recherche peu après le démarrage, puis toutes les 12 h
        _appUpdateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _appUpdateTimer.Tick += (_, _) =>
        {
            _appUpdateTimer.Interval = TimeSpan.FromHours(12);
            if (Config.AppUpdateCheck)
                _ = Updater.CheckAndDownloadAsync();
        };

        _deferredSave.Tick += (_, _) =>
        {
            _deferredSave.Stop();
            Config.Save();
        };

        _session = new SessionWatcher();
        _session.Locked += OnSessionLocked;
        _session.Unlocked += OnSessionUnlocked;
        _session.DisplayPowerChanged += OnDisplayPowerChanged;

        // Fermeture de session Windows : les fenêtres se ferment sans que ce soit un retour en zone de notification
        Application.Current.SessionEnding += (_, _) => _exiting = true;

        LoadMonitors();
        SetStatus(EngineStatus.Starting);
    }

    /// <summary>
    /// Démarre la synchronisation selon le réglage « Au démarrage ». Si l'état de la lampe compte
    /// (démarrage seulement si elle est allumée, ou restauration à la fermeture), il est lu avant
    /// que GoveeScreen lui envoie quoi que ce soit.
    /// </summary>
    public void Start()
    {
        if (Updater.IsInstalled)
            _appUpdateTimer.Start();
        var start = LampPower.ParseStart(Config.LampOnStart);
        if (LampPower.NeedsStatus(start, LampPower.ParseExit(Config.LampOnExit)) && !string.IsNullOrWhiteSpace(Config.DeviceIp))
            _ = StartAfterLampStatusAsync(start);
        else
            StartEngine(start, null);
    }

    private async Task StartAfterLampStatusAsync(LampStartAction start)
    {
        _lampBefore = await QueryLampAsync(Config.DeviceIp);
        StartEngine(start, _lampBefore);
    }

    private void StartEngine(LampStartAction start, GoveeStatus? status)
    {
        if (_exiting)
            return;
        if (LampPower.StartsPaused(start, status))
        {
            // La lampe n'est pas touchée : la reprise l'allumera
            Engine.SetPaused(true);
            _window?.SyncPauseState();
            SetStatus(EngineStatus.Paused);
        }
        else
        {
            _lampControlled = true;
        }
        Engine.Start();   // allume la lampe, ou l'éteint (couleur fixe « éteinte »), sauf en pause
    }

    /// <summary>État de la lampe, null si elle ne répond pas (ou si le port de réponse est pris).</summary>
    private static async Task<GoveeStatus?> QueryLampAsync(string ip)
    {
        try
        {
            return await GoveeClient.QueryStatusAsync(ip, LampPower.StatusTimeout);
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or ObjectDisposedException)
        {
            return null;
        }
    }

    // ===== Fenêtre =====

    public void ShowWindow()
    {
        if (_window is null)
        {
            _window = new MainWindow(this);
            _window.Closed += OnWindowClosed;
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Ferme la fenêtre sans quitter : l'application continue dans la zone de notification.</summary>
    public void HideToTray()
    {
        if (_window is null)
            return;
        _closingToTray = true;
        _window.Close();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (Application.Current.MainWindow == _window)
            Application.Current.MainWindow = null;
        _window = null;
        _windowVisible = false;
        if (_deferredSave.IsEnabled)
        {
            _deferredSave.Stop();
            Config.Save();
        }
        bool toTray = _closingToTray || Config.CloseToTray;
        _closingToTray = false;
        if (_exiting)
            return;
        if (!toTray)
        {
            Exit();
            return;
        }

        // L'arbre visuel a vécu assez longtemps pour être promu en génération 2, que le GC
        // ne repasserait pas avant longtemps vu le peu d'allocations : on le collecte maintenant
        _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        });
    }

    /// <summary>La fenêtre signale qu'elle est (ou n'est plus) visible à l'écran.</summary>
    public void SetWindowVisible(bool visible)
    {
        _windowVisible = visible;
        if (visible && Status is EngineStatus.Active or EngineStatus.Fixed && !Engine.IsPaused && _pendingColor is { } update)
        {
            LastColor = update;
            SetStatus(Status);
        }
    }

    public void Exit()
    {
        if (_exiting)
            return;
        _exiting = true;
        _appUpdateTimer.Stop();
        if (_deferredSave.IsEnabled)
        {
            _deferredSave.Stop();
            Config.Save();
        }
        // Mise à jour téléchargée : installée en silence une fois l'application fermée
        if (!_installScheduled && Config.AppUpdateAutoInstall && Updater.State == AppUpdateState.Ready)
            _installScheduled = Updater.ScheduleInstall(restart: false);
        _window?.Close();
        Application.Current.Shutdown();
    }

    /// <summary>
    /// Redémarre l'application (pour appliquer un changement de langue). La nouvelle instance
    /// attend la fin de celle-ci avant de prendre le relais.
    /// </summary>
    public void Restart()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null)
            return;
        Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            ArgumentList = { App.WaitForArgument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) }
        })?.Dispose();
        Exit();
    }

    // ===== Mises à jour de l'application =====

    /// <summary>Installe la mise à jour téléchargée, puis relance l'application.</summary>
    public void RestartToUpdate()
    {
        if (Updater.State != AppUpdateState.Ready)
            return;
        if (!Updater.ScheduleInstall(restart: true))
        {
            ShowWindow();
            return;   // l'erreur s'affiche dans les paramètres
        }
        _installScheduled = true;
        Exit();
    }

    public void SetAppUpdatePrerelease(bool include)
    {
        Config.AppUpdatePrerelease = include;
        Config.Save();
        Updater.SetIncludePrerelease(include);
    }

    private void OnAppUpdateChanged()
    {
        _window?.SyncAppUpdate();
        if (Updater.State != AppUpdateState.Ready || _appUpdateNotified)
            return;
        _appUpdateNotified = true;
        _tray.ShowNotification(Loc.T("AppUpdate.NotifyTitle", Updater.AvailableVersion),
            Loc.T(Config.AppUpdateAutoInstall ? "AppUpdate.NotifyAuto" : "AppUpdate.NotifyManual"));
    }

    /// <summary>Quitter applique le réglage « À la fermeture » (par défaut la lampe s'éteint, comme la V1).</summary>
    public void Dispose()
    {
        Config.Save();
        Engine.Stop();
        switch (LampPower.ExitStep(LampPower.ParseExit(Config.LampOnExit), _lampControlled, _lampBefore))
        {
            case LampExitStep.TurnOff:
                Govee.TurnOff();
                break;
            case LampExitStep.Restore:
                Govee.Restore(_lampBefore!);
                break;
        }
        Govee.Dispose();
        _tray.Dispose();
        _session.Dispose();
    }

    // ===== Pause, intensité =====

    public void TogglePause() => SetPaused(!Engine.IsPaused);

    /// <summary>Pause ou reprise demandée par l'utilisateur : le déverrouillage n'y touchera pas.</summary>
    public void SetPaused(bool paused)
    {
        _lockPaused = false;
        ApplyPause(paused, keepLamp: paused && LampPower.ParsePause(Config.LampOnPause) == LampPauseAction.Keep);
    }

    /// <param name="keepLamp">Pause manuelle avec « Garder la couleur » : la lampe reste sur sa dernière couleur.</param>
    private void ApplyPause(bool paused, bool keepLamp = false)
    {
        // La reprise rallume la lampe depuis le moteur : la couleur fixe « éteinte » la laisse éteinte
        Engine.SetPaused(paused);
        if (paused && !keepLamp)
            Govee.TurnOff();
        _pauseKeptLamp = paused && keepLamp;
        if (!paused)
            _lampControlled = true;
        _window?.SyncPauseState();

        // Écran statique : le moteur n'enverra rien tant que l'image ne change pas,
        // on repasse donc directement en "actif" avec la dernière couleur connue
        // (couleur fixe : le moteur annonce aussitôt son état)
        SetStatus(paused ? EngineStatus.Paused : EngineStatus.Active);
    }

    /// <summary>Raccourci d'intensité du menu de l'icône : 1 = 50 %, 2 = 100 %, 3 = 200 %, 4 = Max (luminosité fixe).</summary>
    public void SetBrightnessLevel(int level) => SetRender(Render.WithPreset(Math.Clamp(level, 1, 4)), saveNow: true);

    // ===== Rendu =====

    /// <summary>Rendu en cours (luminosité, couleur, lissage, seuils d'envoi).</summary>
    public RenderSettings Render => Engine.Render;

    /// <summary>
    /// Applique un rendu tout de suite à la lampe ; enregistré un peu plus tard (une seule fois
    /// pour tout un glissement de curseur), ou aussitôt avec <paramref name="saveNow"/>.
    /// </summary>
    public void SetRender(RenderSettings render, bool saveNow = false)
    {
        render = render.Normalized();
        if (render != Engine.Render)
        {
            Engine.Render = render;
            render.WriteTo(Config);
        }
        if (saveNow)
        {
            _deferredSave.Stop();
            Config.Save();
        }
        else
        {
            _deferredSave.Stop();
            _deferredSave.Start();
        }
        _window?.SyncRender();
    }

    /// <summary>Rendu d'origine (les valeurs par défaut), enregistré aussitôt.</summary>
    public void ResetRender() => SetRender(RenderSettings.Default, saveNow: true);

    // ===== Analyse =====

    /// <summary>Analyse en cours (bandes noires, taille de la miniature, poids des écrans).</summary>
    public AnalysisSettings Analysis => Engine.Analysis;

    /// <summary>Comme <see cref="SetRender"/> : appliquée tout de suite, enregistrée un peu plus tard ou aussitôt.</summary>
    public void SetAnalysis(AnalysisSettings analysis, bool saveNow = false)
    {
        analysis = analysis.Normalized();
        if (!analysis.SameAs(Engine.Analysis))
        {
            Engine.Analysis = analysis;
            analysis.WriteTo(Config);
        }
        _deferredSave.Stop();
        if (saveNow)
            Config.Save();
        else
            _deferredSave.Start();
        _window?.SyncAnalysis();
    }

    // ===== Verrouillage de la session =====

    private void OnSessionLocked()
    {
        if (!Config.PauseOnLock)
            return;
        // Déjà en pause (pause manuelle) : le déverrouillage ne la lèvera pas ; une lampe laissée
        // allumée par la pause s'éteint quand même, le verrouillage éteint toujours la lampe
        if (Engine.IsPaused)
        {
            if (_pauseKeptLamp)
            {
                Govee.TurnOff();
                _pauseKeptLamp = false;
            }
            return;
        }
        _lockPaused = true;
        ApplyPause(true);
    }

    private void OnSessionUnlocked()
    {
        if (!_lockPaused)
            return;
        _lockPaused = false;
        ApplyPause(false);
    }

    /// <summary>
    /// Écran de verrouillage : la lampe se rallume (sur sa dernière couleur) dès que l'écran se
    /// rallume pour demander le mot de passe, et s'éteint s'il se remet en veille. La capture ne
    /// reprend qu'au déverrouillage : d'ici là, le bureau n'est pas affiché.
    /// </summary>
    private void OnDisplayPowerChanged(bool on)
    {
        if (!_lockPaused || !Config.LampOnLockScreen)
            return;
        // Couleur fixe « éteinte » : la lampe ne s'allume que pour un plein écran
        if (on && UsesFixedColor && FixedColor.Mode == FixedColorMode.Off)
            return;
        if (on)
            Govee.TurnOn();
        else
            Govee.TurnOff();
    }

    // ===== Écrans, capture =====

    public void LoadMonitors()
    {
        Monitors = MonitorService.GetMonitors();
        if (Config.FixedColorSelected)
        {
            ApplySource(Array.Empty<MonitorInfo>(), fixedColor: true, save: false);
            return;
        }
        var selected = RememberedMonitors().ToList();
        if (selected.Count == 0 && Monitors.Count > 0)
            selected.Add(Monitors[0]);
        ApplySource(selected, fixedColor: false, save: false);
    }

    /// <summary>Écrans choisis enregistrés (gardés pendant la couleur fixe), parmi ceux branchés.</summary>
    private IReadOnlyList<MonitorInfo> RememberedMonitors()
    {
        var wanted = Config.MonitorDeviceNames
                     ?? (Config.MonitorDeviceName is { } single ? new List<string> { single } : new List<string>());
        return Monitors.Where(m => wanted.Contains(m.DeviceName, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Ajoute ou retire un écran ; retirer le dernier passe à la couleur fixe.</summary>
    public void SetMonitorSelected(MonitorInfo monitor, bool selected)
    {
        var result = SourceSelection.SetScreen(Monitors, SelectedMonitors, monitor, selected);
        if (ReferenceEquals(result, SelectedMonitors))
            return;
        ApplySource(result, fixedColor: result.Count == 0, save: true);
    }

    public void ToggleMonitor(MonitorInfo monitor) => SetMonitorSelected(monitor, !SelectedMonitors.Contains(monitor));

    /// <summary>
    /// Coche la couleur fixe (les écrans sont décochés) ou la décoche (retour aux écrans choisis
    /// avant elle) ; false si aucun écran n'est branché pour la remplacer.
    /// </summary>
    public bool SetFixedColorSelected(bool selected)
    {
        if (selected == UsesFixedColor)
            return true;
        var result = SourceSelection.SetFixed(Monitors, SelectedMonitors, RememberedMonitors(), selected);
        if (result is null)
        {
            _window?.SyncMonitors();
            return false;
        }
        ApplySource(result, fixedColor: selected, save: true);
        return true;
    }

    private void ApplySource(IReadOnlyList<MonitorInfo> selected, bool fixedColor, bool save)
    {
        var previous = SelectedMonitors;
        SelectedMonitors = selected;
        Config.FixedColorSelected = fixedColor;
        Engine.SetMonitors(Monitors, selected, fixedColor ? FixedColor : null);
        if (save)
        {
            // Couleur fixe : les écrans d'avant restent enregistrés (on y revient en la décochant),
            // même s'ils n'avaient jamais été enregistrés (choix par défaut)
            var remembered = selected.Count > 0 ? selected : previous;
            if (remembered.Count > 0)
            {
                Config.MonitorDeviceNames = remembered.Select(m => m.DeviceName).ToList();
                Config.MonitorDeviceName = remembered[0].DeviceName;   // lu par les versions sans multi-écran
            }
            Config.Save();
        }
        _window?.SyncMonitors();
        SetStatus(Status);   // le nom des écrans fait partie de l'état affiché
    }

    // ===== Couleur fixe =====

    public void SetFixedColorMode(FixedColorMode mode)
    {
        Config.FixedColorMode = FixedColor.FormatMode(mode);
        ApplyFixedColor();
    }

    public void SetFixedColorRgb(byte r, byte g, byte b)
    {
        Config.FixedColor = FixedColor.ToHex(r, g, b);
        ApplyFixedColor();
    }

    public void SetFixedColorKelvin(int kelvin)
    {
        Config.FixedColorKelvin = Math.Clamp(kelvin, FixedColor.MinKelvin, FixedColor.MaxKelvin);
        ApplyFixedColor();
    }

    public void SetFixedColorBrightness(int percent)
    {
        Config.FixedColorBrightness = Math.Clamp(percent, 1, 100);
        ApplyFixedColor();
    }

    /// <summary>Couleurs personnelles, dans l'ordre d'ajout.</summary>
    public IReadOnlyList<string> CustomFixedColors => CustomColors.Normalize(Config.FixedColorCustom);

    public void AddCustomFixedColor(string hex)
    {
        var colors = CustomColors.Add(Config.FixedColorCustom, hex);
        Config.FixedColorCustom = colors.Count > 0 ? colors : null;
        Config.Save();
        _window?.SyncFixedColor();
    }

    public void RemoveCustomFixedColor(string hex)
    {
        var colors = CustomColors.Remove(Config.FixedColorCustom, hex);
        Config.FixedColorCustom = colors.Count > 0 ? colors : null;
        Config.Save();
        _window?.SyncFixedColor();
    }

    /// <summary>
    /// Réglage appliqué tout de suite à la lampe ; enregistré un peu plus tard, une seule fois
    /// pour tout un glissement de curseur.
    /// </summary>
    private void ApplyFixedColor()
    {
        if (UsesFixedColor)
            Engine.SetFixedColor(FixedColor);
        _deferredSave.Stop();
        _deferredSave.Start();
        _window?.SyncFixedColor();
        SetStatus(Status);
    }

    /// <summary>Enregistrement différé des réglages à curseur (couleur fixe, rendu, analyse).</summary>
    private readonly DispatcherTimer _deferredSave = new() { Interval = TimeSpan.FromMilliseconds(600) };

    /// <summary>Description courte de la couleur fixe : « Éteinte », « #FF7A1A · 80 % », « Blanc 2700 K · 80 % ».</summary>
    public static string FixedColorDetail(FixedColor color) => color.Mode switch
    {
        FixedColorMode.Color => Loc.T("Display.FixedDetailColor", color.Hex, color.Brightness),
        FixedColorMode.White => Loc.T("Display.FixedDetailWhite", color.Kelvin, color.Brightness),
        _ => Loc.T("Display.FixedOff")
    };

    /// <summary>Noms des écrans suivis : celui de l'application en plein écran, sinon les écrans choisis.</summary>
    public string MonitorsLabel(bool followFocus = true)
    {
        if (followFocus && Focus is { } focus)
            return focus.Monitor.Name;
        if (UsesFixedColor)
            return Loc.T("Display.FixedColor");
        if (SelectedMonitors.Count == 0)
            return Loc.T("Status.NoMonitorSelected");
        if (SelectedMonitors.Count == 1)
            return SelectedMonitors[0].Name;
        if (SelectedMonitors.Count == Monitors.Count)
            return Loc.T("Display.AllScreens", SelectedMonitors.Count);
        return string.Join(" + ", SelectedMonitors.Select(m => m.Name));
    }

    // ===== Plein écran =====

    public static FullscreenPolicy BuildFullscreenPolicy(AppConfig config)
    {
        var categories = new Dictionary<string, AppCategory>(StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, value) in config.AppCategories ?? new Dictionary<string, string>())
            if (FullscreenPolicy.ParseCategory(value) is { } category)
                categories[exe.ToLowerInvariant()] = category;
        return new FullscreenPolicy(
            config.FullscreenSingleScreen,
            config.FullscreenAnyScreen,
            FullscreenPolicy.ParsePriority(config.FullscreenPriority),
            FullscreenPolicy.ParseTypeOrder(config.FullscreenTypeOrder),
            config.FullscreenScreenOrder?.ToArray() ?? Array.Empty<string>(),
            categories);
    }

    private void ApplyFullscreenPolicy()
    {
        Config.Save();
        Engine.Fullscreen = BuildFullscreenPolicy(Config);
        SetStatus(Status);   // couleur fixe éteinte : le détail dépend de l'option
    }

    public void SetFullscreenSingleScreen(bool enabled)
    {
        Config.FullscreenSingleScreen = enabled;
        ApplyFullscreenPolicy();
    }

    public void SetFullscreenAnyScreen(bool any)
    {
        Config.FullscreenAnyScreen = any;
        ApplyFullscreenPolicy();
    }

    public void SetFullscreenPriority(FullscreenPriority priority)
    {
        Config.FullscreenPriority = FullscreenPolicy.FormatPriority(priority);
        ApplyFullscreenPolicy();
    }

    public void SetFullscreenTypeOrder(IReadOnlyList<AppCategory> order)
    {
        Config.FullscreenTypeOrder = order.Select(FullscreenPolicy.FormatCategory).ToList();
        ApplyFullscreenPolicy();
    }

    /// <summary>Ordre des écrans pour la priorité « ordre des écrans » : tous les écrans branchés, réordonnés.</summary>
    public IReadOnlyList<MonitorInfo> ScreenOrder()
    {
        var order = Config.FullscreenScreenOrder ?? new List<string>();
        return Monitors
            .OrderBy(m =>
            {
                int i = order.FindIndex(d => string.Equals(d, m.DeviceName, StringComparison.OrdinalIgnoreCase));
                return i < 0 ? order.Count + Monitors.IndexOf(m) : i;
            })
            .ToList();
    }

    public void SetFullscreenScreenOrder(IEnumerable<MonitorInfo> order)
    {
        // Écrans débranchés gardés à la suite : ils retrouvent leur place quand ils reviennent
        var devices = order.Select(m => m.DeviceName).ToList();
        foreach (var device in Config.FullscreenScreenOrder ?? new List<string>())
            if (!devices.Contains(device, StringComparer.OrdinalIgnoreCase))
                devices.Add(device);
        Config.FullscreenScreenOrder = devices;
        ApplyFullscreenPolicy();
    }

    /// <summary>Type forcé pour une application (nom de l'exe), null = détection automatique.</summary>
    public void SetAppCategory(string exeName, AppCategory? category)
    {
        var categories = Config.AppCategories ?? new Dictionary<string, string>();
        if (category is { } c)
            categories[exeName.ToLowerInvariant()] = FullscreenPolicy.FormatCategory(c);
        else
            categories.Remove(exeName.ToLowerInvariant());
        Config.AppCategories = categories;
        ApplyFullscreenPolicy();
    }

    /// <summary>Fréquence de capture, 0 = Auto.</summary>
    public void SetCaptureFps(int fps)
    {
        bool auto = fps == 0;
        Engine.AutoFps = auto;
        Config.CaptureFpsAuto = auto;
        if (!auto)
        {
            Engine.TargetFps = fps;
            Config.CaptureFps = fps;
        }
        Config.Save();
    }

    /// <summary>Extinction de la lampe quand l'écran reste figé pendant <paramref name="minutes"/>.</summary>
    public void SetStaticScreenOff(bool enabled, int minutes)
    {
        Config.StaticScreenOff = enabled;
        Config.StaticScreenOffMinutes = minutes;
        Config.Save();
        Engine.StaticScreenTimeout = StaticScreenTimeout(Config);
    }

    private static TimeSpan? StaticScreenTimeout(AppConfig config) =>
        config.StaticScreenOff ? TimeSpan.FromMinutes(Math.Clamp(config.StaticScreenOffMinutes, 1, 24 * 60)) : null;

    /// <summary>Couleur fixe : extinction quand ni le clavier ni la souris ne servent pendant <paramref name="minutes"/>.</summary>
    public void SetFixedIdleOff(bool enabled, int minutes)
    {
        Config.FixedColorIdleOff = enabled;
        Config.FixedColorIdleMinutes = minutes;
        Config.Save();
        Engine.FixedIdleTimeout = FixedIdleTimeout(Config);
    }

    private static TimeSpan? FixedIdleTimeout(AppConfig config) =>
        config.FixedColorIdleOff == true
            ? TimeSpan.FromMinutes(Math.Clamp(config.FixedColorIdleMinutes ?? 10, 1, 24 * 60))
            : null;

    // ===== Allumage de la lampe =====

    public void SetLampOnStart(LampStartAction action)
    {
        Config.LampOnStart = LampPower.FormatStart(action);
        Config.Save();
    }

    public void SetLampOnPause(LampPauseAction action)
    {
        Config.LampOnPause = LampPower.FormatPause(action);
        Config.Save();
        _window?.SyncPauseState();   // l'info-bulle du bouton Pause dit ce que devient la lampe
    }

    /// <summary>
    /// « Remettre son état d'avant » choisi en cours de route : l'état de la lampe n'est lu que si
    /// GoveeScreen ne l'a pas encore pilotée (resté en pause depuis le démarrage). Sinon il serait
    /// celui que GoveeScreen lui a donné : il reste inconnu, et la lampe s'éteindra à la fermeture.
    /// </summary>
    public void SetLampOnExit(LampExitAction action)
    {
        Config.LampOnExit = LampPower.FormatExit(action);
        Config.Save();
        if (action == LampExitAction.Restore && _lampBefore is null && !_lampControlled &&
            !string.IsNullOrWhiteSpace(Config.DeviceIp))
            _ = RememberLampAsync(Config.DeviceIp);
    }

    /// <summary>Lit l'état d'une lampe pour la restauration, s'il s'agit toujours de la lampe pilotée.</summary>
    private async Task RememberLampAsync(string ip)
    {
        var status = await QueryLampAsync(ip);
        if (ip == Config.DeviceIp && _lampBefore is null)
            _lampBefore = status;
    }

    public static ColorMode ParseColorMode(string? value) => RenderSettings.ParseColorMode(value);

    // ===== Lampe =====

    /// <summary>Change la lampe pilotée (adresse déjà validée) ; true si l'adresse a changé.</summary>
    public bool SetDevice(string ip, string? model)
    {
        bool changed = ip != Config.DeviceIp;
        if (!changed && (model is null || model == Config.DeviceModel))
            return false;

        Config.DeviceIp = ip;
        Config.DeviceModel = model ?? (changed ? null : Config.DeviceModel);
        Config.Save();
        if (changed)
        {
            _lampBefore = null;   // état d'une autre lampe
            if (LampPower.ParseExit(Config.LampOnExit) == LampExitAction.Restore && !string.IsNullOrWhiteSpace(ip))
            {
                _ = SwitchLampAfterStatusAsync(ip);
            }
            else
            {
                Govee.DeviceIp = ip;
                Engine.RefreshLamp();   // la nouvelle lampe reçoit l'état actuel (allumée ou non, couleur)
            }
        }
        return changed;
    }

    /// <summary>
    /// Autre lampe avec restauration à la fermeture : son état est lu avant que GoveeScreen lui
    /// envoie quoi que ce soit (l'ancienne lampe reçoit les couleurs d'ici là).
    /// </summary>
    private async Task SwitchLampAfterStatusAsync(string ip)
    {
        await RememberLampAsync(ip);
        if (ip != Config.DeviceIp || _exiting)
            return;   // une autre lampe choisie entre-temps, ou fermeture
        Govee.DeviceIp = ip;
        Engine.RefreshLamp();
    }

    // ===== Retour du moteur =====

    private void OnEngineUpdated(EngineUpdate update)
    {
        bool lit = update.Status is EngineStatus.Active or EngineStatus.Fixed;
        if (lit)
        {
            _pendingColor = update;
            // Pas de fenêtre visible : rien à redessiner. Seul un changement d'état passe
            // (info-bulle et menu de l'icône) ; la couleur sera affichée au retour.
            if (!_windowVisible && Status == update.Status)
                return;

            // Limite le rafraîchissement UI à ~15 Hz pour ne pas charger le Dispatcher. Un
            // changement d'état passe toujours ; une couleur écartée est affichée un peu plus
            // tard (fin d'un lissage, couleur fixe qui ne bougera plus)
            var now = DateTime.UtcNow;
            if (Status == update.Status && (now - _lastUiUpdate).TotalMilliseconds < 66)
            {
                if (Interlocked.Exchange(ref _flushScheduled, 1) == 0)
                    _dispatcher.BeginInvoke(FlushPendingColor);
                return;
            }
            _lastUiUpdate = now;
        }

        _dispatcher.BeginInvoke(() =>
        {
            if (lit)
            {
                if (Engine.IsPaused)
                    return; // frame traitée juste avant la pause
                LastColor = update;
            }
            SetStatus(update.Status);
        });
    }

    private int _flushScheduled;

    /// <summary>Dernière couleur écartée par la limite de rafraîchissement, affichée après elle.</summary>
    private async void FlushPendingColor()
    {
        await Task.Delay(70);
        _flushScheduled = 0;
        if (_pendingColor is { } latest && latest.Status == Status && !Engine.IsPaused && latest != LastColor)
        {
            _lastUiUpdate = DateTime.UtcNow;
            LastColor = latest;
            SetStatus(Status);
        }
    }

    private void SetStatus(EngineStatus status)
    {
        Status = status;
        _tray.SetStatus(StatusTitle(status));
        _window?.ApplyStatus();
    }

    public static string StatusTitle(EngineStatus status) => Loc.T(status switch
    {
        EngineStatus.Active => "Status.Active",
        EngineStatus.Paused => "Status.Paused",
        EngineStatus.Idle => "Status.Idle",
        EngineStatus.CaptureError => "Status.CaptureError",
        EngineStatus.NoMonitor => "Status.NoMonitor",
        EngineStatus.Fixed => "Status.FixedOn",
        EngineStatus.FixedOff => "Status.FixedOff",
        _ => "Status.Starting"
    });

    private TrayState GetTrayState() =>
        new(StatusTitle(Status), Engine.IsPaused, Render.Preset ?? 0, Monitors, SelectedMonitors,
            UsesFixedColor, Updater.State == AppUpdateState.Ready ? Updater.AvailableVersion : null);
}
