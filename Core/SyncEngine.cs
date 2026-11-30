namespace GoveeScreenV2.Core;

public enum EngineStatus { Starting, Active, Paused, CaptureError, NoMonitor, Idle }

public record EngineUpdate(EngineStatus Status, byte R, byte G, byte B, double Brightness);

/// <summary>Application en plein écran que la lampe suit seule (option « un seul écran »).</summary>
public sealed record FullscreenFocusInfo(MonitorInfo Monitor, string AppName);

/// <summary>
/// Boucle de synchronisation : capture GPU → analyse → envoi UDP Govee.
/// Plusieurs écrans : une session de capture par écran, attendues ensemble ; chaque écran garde
/// la mesure de sa dernière image, et la couleur est recalculée (même poids par écran) dès que
/// l'un d'eux change. Un écran figé ne produit aucune image et ne coûte rien.
/// En mode Auto, le traitement suit les frames du compositeur au rythme maximal des
/// envois (30 par seconde et par écran, uniquement quand l'image change) ; en mode manuel il est
/// plafonné à TargetFps. Le plafonnement se fait à la source (compositeur) et par saut
/// de frames, sans sleep : pas de jitter, et la frame traitée est toujours la plus récente.
/// Hors frames, le thread dort sur des événements : écran statique = 2 réveils par seconde,
/// pause = aucun (les sessions de capture sont alors libérées).
/// Si la capture d'un écran ne voit pas un jeu en plein écran exclusif (frames noires
/// ou plus aucune frame alors qu'une fenêtre plein écran l'occupe), cet écran
/// bascule automatiquement en capture de cette fenêtre, puis revient
/// à la capture d'écran quand le plein écran se termine.
/// Option plein écran : quand une application est en plein écran, seul son écran est capturé
/// (règle de priorité s'il y en a plusieurs), puis on revient aux écrans choisis.
/// Option : écran figé (couleur constante, aucune saisie) pendant <see cref="StaticScreenTimeout"/>
/// → lampe éteinte, rallumée au premier changement d'image ou à la première saisie.
/// </summary>
public sealed class SyncEngine : IDisposable
{
    private const int FullscreenCheckIntervalMs = 500;
    private const int FrameTimeoutMs = FullscreenCheckIntervalMs;  // écran statique : juste de quoi surveiller le plein écran
    private const int MinSendIntervalMs = 33;
    private const int AutoIntervalMs = MinSendIntervalMs;  // mode Auto : traiter plus vite qu'on n'envoie ne sert à rien
    private const int ColorDeadband = 2;               // écart par canal en dessous duquel on n'envoie pas (invisible sur la lampe)
    private const double SmoothingAlpha = 0.35;        // par tranche de 33 ms (corrigé du temps réel)
    private const int FallbackAfterMs = 2000;          // bascule en capture fenêtre après 2 s sans image exploitable
    private const int RetryAfterErrorMs = 1000;        // nouvel essai de capture d'un écran en erreur
    private const int FlushAfterMs = 40;               // image figée depuis 40 ms : on lit sa dernière miniature

    /// <summary>Un écran capturé : session, miniature et mesure de sa dernière image.</summary>
    private sealed class CapturedScreen
    {
        public required MonitorInfo Monitor;
        public ScreenCapturer? Capturer;
        public byte[]? Buffer;
        public IntPtr FallbackWindow;                  // fenêtre plein écran capturée en secours
        public bool Recreate = true;
        public long RetryAt;                           // pas de nouvel essai avant (après une erreur)
        public bool Failed;                            // dernière création de session en échec
        public long LastFrame = Pacing.Now;            // dernière frame reçue (traitée ou sautée)
        public long BlackSince = -1;                   // début de la période "image entièrement noire"
        public readonly FrameStats Stats = new();
        public bool HasStats;

        public void Close()
        {
            Capturer?.Dispose();
            Capturer = null;
            Recreate = true;
            HasStats = false;   // plus d'image : cet écran ne compte plus dans la couleur
        }
    }

    private readonly GoveeClient _govee;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _paused;
    private readonly AutoResetEvent _wake = new(false);  // réveille la boucle : pause, écran, arrêt

    private IReadOnlyList<MonitorInfo> _allMonitors = Array.Empty<MonitorInfo>();
    private IReadOnlyList<MonitorInfo> _selectedMonitors = Array.Empty<MonitorInfo>();
    private readonly object _monitorLock = new();
    private bool _monitorsChanged;

    private volatile FullscreenPolicy _fullscreen = FullscreenPolicy.Disabled;
    private readonly AppClassifier _classifier = new();
    private readonly Dictionary<IntPtr, long> _lastActive = new();   // fenêtres plein écran → dernier passage au premier plan
    private long _activityClock;
    private volatile FullscreenFocusInfo? _focus;
    private IntPtr _focusWindow;
    private DesktopState? _desktop;                    // dernier état des écrans (zone de travail, plein écran)
    private readonly Dictionary<int, CaptureDevice> _devices = new();   // device D3D partagé par adaptateur

    private volatile bool _autoFps = true;
    private volatile int _targetFps = 30;

    private (byte r, byte g, byte b) _lastSentColor = (0, 0, 0);
    private double _lastSentBrightness = -1;
    private double _emaR, _emaG, _emaB, _emaBrightness;
    private long _lastEmaTimestamp;
    private bool _emaInitialized;
    private bool _forceSend;                           // réveil après écran figé : renvoyer couleur et luminosité

    private readonly StaticScreenDetector _staticScreen = new();
    private volatile int _staticTimeoutMs;             // 0 = option désactivée
    private volatile bool _idle;
    private uint _lastInputTick;

    public int BrightnessLevel { get; set; } = 2;
    public bool SmoothTransitions { get; set; } = true;
    public ColorMode ColorMode { get; set; } = ColorMode.Average;

    /// <summary>Cadence automatique (jusqu'à 30 FPS, le rythme d'envoi, quand l'image change).</summary>
    public bool AutoFps
    {
        get => _autoFps;
        set => _autoFps = value;
    }

    /// <summary>Cadence de capture en mode manuel (prise en compte immédiatement).</summary>
    public int TargetFps
    {
        get => _targetFps;
        set => _targetFps = Math.Clamp(value, 5, 120);
    }

    public bool IsPaused => _paused;

    /// <summary>Lampe éteinte parce que l'écran ne change plus.</summary>
    public bool IsIdle => _idle;

    /// <summary>Application en plein écran suivie seule, null si la lampe suit les écrans choisis.</summary>
    public FullscreenFocusInfo? Focus => _focus;

    /// <summary>Délai d'écran figé avant d'éteindre la lampe, null = jamais.</summary>
    public TimeSpan? StaticScreenTimeout
    {
        get => _staticTimeoutMs > 0 ? TimeSpan.FromMilliseconds(_staticTimeoutMs) : null;
        set
        {
            _staticTimeoutMs = value is { } t ? (int)Math.Clamp(t.TotalMilliseconds, 1000, int.MaxValue) : 0;
            _wake.Set();   // désactivation pendant l'extinction : rallumer tout de suite
        }
    }

    /// <summary>Réglages du plein écran (pris en compte au prochain contrôle, au plus 0,5 s).</summary>
    public FullscreenPolicy Fullscreen
    {
        get => _fullscreen;
        set
        {
            _fullscreen = value;
            lock (_monitorLock) { _monitorsChanged = true; }
            _wake.Set();
        }
    }

    public event Action<EngineUpdate>? Updated;

    /// <summary>L'application en plein écran suivie seule a changé (null : retour aux écrans choisis).</summary>
    public event Action<FullscreenFocusInfo?>? FocusChanged;

    public SyncEngine(GoveeClient govee)
    {
        _govee = govee;
    }

    /// <param name="all">Tous les écrans (un plein écran sur un écran non choisi peut compter).</param>
    /// <param name="selected">Écrans dont la couleur est combinée.</param>
    public void SetMonitors(IReadOnlyList<MonitorInfo> all, IReadOnlyList<MonitorInfo> selected)
    {
        lock (_monitorLock)
        {
            _allMonitors = all.ToArray();
            _selectedMonitors = selected.ToArray();
            _monitorsChanged = true;
        }
        _wake.Set();
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _wake.Set();
        if (paused)
            Updated?.Invoke(new EngineUpdate(EngineStatus.Paused, 0, 0, 0, 0));
    }

    public void Start()
    {
        if (_running)
            return;
        _running = true;
        _thread = new Thread(RunLoop) { IsBackground = true, Name = "GoveeSync" };
        _thread.Start();
    }

    public void Stop()
    {
        _running = false;
        _wake.Set();
        _thread?.Join(1000);
        _govee.TurnOff();
    }

    private void RunLoop()
    {
        var screens = new List<CapturedScreen>();      // écrans capturés en ce moment
        var measured = new List<FrameStats>();
        WaitHandle[]? handles = null;                  // frames de chaque écran + réveil
        long lastCheck = 0;
        bool errorReported = false;
        bool recombine = false;                        // écrans suivis changés : couleur à recalculer sans attendre une image
        ResetStaticScreen();

        while (_running)
        {
            if (_paused)
            {
                // Libère les sessions de capture et leur VRAM, puis dort jusqu'à la reprise
                CloseAll(screens);
                _settling = false;
                handles = null;
                SetFocus(null, null);
                _wake.WaitOne();
                ResetStaticScreen();   // la reprise rallume la lampe (AppController)
                continue;
            }

            IReadOnlyList<MonitorInfo> all, selected;
            bool changed;
            lock (_monitorLock)
            {
                all = _allMonitors;
                selected = _selectedMonitors;
                changed = _monitorsChanged;
                _monitorsChanged = false;
            }

            if (selected.Count == 0)
            {
                CloseAll(screens);
                handles = null;
                SetFocus(null, null);
                Updated?.Invoke(new EngineUpdate(EngineStatus.NoMonitor, 0, 0, 0, 0));
                _wake.WaitOne(); // SetMonitors réveille la boucle
                continue;
            }

            // Écrans à capturer, plein écran, bascule capture écran ↔ capture fenêtre
            bool structureChanged = false;
            if (changed || screens.Count == 0 || Pacing.IsDue(lastCheck, FullscreenCheckIntervalMs))
            {
                lastCheck = Pacing.Now;
                var desktop = MonitorService.GetDesktopState();
                _desktop = desktop;
                var targets = ChooseScreens(desktop, all, selected);
                structureChanged = Reconcile(screens, targets);
                recombine |= structureChanged;
                foreach (var screen in screens)
                    UpdateFallback(screen, desktop);
            }

            // (Re)création des sessions : écran choisi, bascule plein écran, après une erreur
            foreach (var screen in screens)
            {
                if (!screen.Recreate && screen.Capturer is not null)
                    continue;
                if (screen.Failed && Pacing.Now < screen.RetryAt)
                    continue;
                OpenCapture(screen);
                structureChanged = true;   // ancienne session fermée dans tous les cas
            }

            if (!screens.Any(s => s.Capturer is not null))
            {
                // Aucun écran capturable pour l'instant : on réessaie
                if (!errorReported)
                    Updated?.Invoke(new EngineUpdate(EngineStatus.CaptureError, 0, 0, 0, 0));
                errorReported = true;
                handles = null;
                _wake.WaitOne(RetryAfterErrorMs);
                foreach (var screen in screens)
                    screen.RetryAt = 0;
                continue;
            }
            errorReported = false;

            if (structureChanged || handles is null)
            {
                handles = screens.Where(s => s.Capturer is not null).Select(s => s.Capturer!.FrameReady)
                    .Append(_wake).ToArray();
            }

            // Attente d'une frame sur n'importe quel écran (ou d'un réveil)
            int timeout = (int)Math.Clamp(FullscreenCheckIntervalMs - Pacing.ElapsedMs(lastCheck), 1, FrameTimeoutMs);
            if (_settling)
                timeout = Math.Min(timeout, MinSendIntervalMs);   // lissage à terminer sans nouvelle image
            if (screens.Any(s => s.Capturer?.HasUnreadFrame == true))
                timeout = Math.Min(timeout, FlushAfterMs);
            WaitHandle.WaitAny(handles, timeout);

            int minInterval = _autoFps ? AutoIntervalMs : 1000 / _targetFps;
            bool newFrame = false;
            foreach (var screen in screens)
            {
                if (screen.Capturer is not { } capturer)
                    continue;
                try
                {
                    var result = capturer.TryReadFrame(minInterval, screen.Buffer!);
                    if (result == CaptureResult.Skipped)
                        screen.LastFrame = Pacing.Now;
                    if (result == CaptureResult.Frame)
                    {
                        screen.LastFrame = Pacing.Now;
                        Analyze(screen, capturer);
                        newFrame = true;
                    }
                    else if (result == CaptureResult.Timeout && capturer.HasUnreadFrame &&
                             Pacing.ElapsedMs(screen.LastFrame) >= FlushAfterMs && capturer.TryReadLatest(screen.Buffer!))
                    {
                        // L'image s'est figée : sans cette lecture, la lampe resterait sur l'avant-dernière
                        Analyze(screen, capturer);
                        newFrame = true;
                    }
                }
                catch
                {
                    // Session perdue : fenêtre fermée, résolution modifiée, sortie de veille...
                    bool wasWindowCapture = screen.FallbackWindow != IntPtr.Zero;
                    screen.FallbackWindow = IntPtr.Zero;
                    screen.Close();
                    handles = null;
                    if (_devices.TryGetValue(screen.Monitor.AdapterIndex, out var device) && !device.IsUsable)
                        ForgetDevice(screen.Monitor.AdapterIndex);
                    if (!wasWindowCapture)
                    {
                        screen.Failed = true;
                        screen.RetryAt = Pacing.Now + (long)(System.Diagnostics.Stopwatch.Frequency * 0.5);
                    }
                }
            }

            // Passage au seul écran d'un plein écran (ou retour) : les écrans restants n'envoient
            // pas forcément d'image, la couleur est recalculée avec leurs dernières mesures
            if (!newFrame && !(recombine && screens.Any(s => s.HasStats)))
            {
                // Écran statique, réveil (pause, écran) ou frame ignorée pour respecter la cadence
                if (CheckStaticScreen(null) && _settling && _target is { } target)
                    ProcessColor(target);   // le lissage continue jusqu'à la couleur de l'image figée
                continue;
            }
            recombine = false;

            measured.Clear();
            bool dominant = ColorMode == ColorMode.Dominant;
            foreach (var screen in screens)
            {
                if (!screen.HasStats)
                    continue;
                // Passage en mode dominante : un écran figé n'envoie plus d'image, on remesure sa
                // dernière miniature pour avoir ses teintes
                if (dominant && !screen.Stats.HasHues && screen.Capturer is { } capturer)
                    FrameAnalyzer.Measure(screen.Buffer!, capturer.SmallWidth, capturer.SmallHeight, true, screen.Stats);
                measured.Add(screen.Stats);
            }
            var color = FrameAnalyzer.Combine(measured, ColorMode, out var combinedAverage);

            // Écran figé jugé sur la moyenne, quel que soit le mode de couleur
            if (CheckStaticScreen(combinedAverage))
                ProcessColor(color);
        }

        CloseAll(screens);
    }

    /// <summary>Mesure la miniature d'un écran (et surveille l'image noire d'un plein écran exclusif).</summary>
    private void Analyze(CapturedScreen screen, ScreenCapturer capturer)
    {
        FrameAnalyzer.Measure(screen.Buffer!, capturer.SmallWidth, capturer.SmallHeight,
            ColorMode == ColorMode.Dominant, screen.Stats);
        screen.HasStats = true;

        // Image entièrement noire : possible jeu plein écran que la capture ne voit pas
        var average = screen.Stats.Average;
        if (!capturer.IsWindowCapture && average.R + average.G + average.B <= 3)
        {
            if (screen.BlackSince < 0)
                screen.BlackSince = Pacing.Now;
        }
        else
        {
            screen.BlackSince = -1;
        }
    }

    /// <summary>
    /// Écrans à capturer : les écrans choisis, ou seulement celui de l'application en plein
    /// écran retenue (option plein écran).
    /// </summary>
    private List<MonitorInfo> ChooseScreens(DesktopState desktop, IReadOnlyList<MonitorInfo> all, IReadOnlyList<MonitorInfo> selected)
    {
        var policy = _fullscreen;
        if (!policy.Enabled)
        {
            _lastActive.Clear();
            SetFocus(null, null);
            return selected.ToList();
        }

        // Application active : on note quand chaque fenêtre plein écran passe au premier plan
        long now = ++_activityClock;
        var candidates = new List<FullscreenCandidate>();
        var watched = policy.AnyScreen ? all : selected;
        var stillFullscreen = new HashSet<IntPtr>();
        foreach (var monitor in watched)
        {
            if (!desktop.Screens.TryGetValue(monitor.DeviceName, out var state) || state.FullscreenWindow == IntPtr.Zero)
                continue;
            IntPtr window = state.FullscreenWindow;
            stillFullscreen.Add(window);
            if (window == desktop.ForegroundWindow)
                _lastActive[window] = now;
            var category = AppCategory.Other;
            if (policy.Priority == FullscreenPriority.AppType && _classifier.FromWindow(window) is { } app)
                category = _classifier.Classify(app, policy.AppCategories);
            candidates.Add(new FullscreenCandidate(monitor.DeviceName, window, IndexOf(all, monitor),
                _lastActive.GetValueOrDefault(window), state.FullscreenZOrder, category));
        }
        foreach (var window in _lastActive.Keys.Where(w => !stillFullscreen.Contains(w)).ToList())
            _lastActive.Remove(window);

        if (FullscreenFocus.Choose(candidates, policy) is not { } chosen)
        {
            SetFocus(null, null);
            return selected.ToList();
        }
        var focused = all.FirstOrDefault(m => m.DeviceName == chosen.DeviceName) ?? selected[0];
        SetFocus(focused, chosen.Window);
        return new List<MonitorInfo> { focused };
    }

    private static int IndexOf(IReadOnlyList<MonitorInfo> list, MonitorInfo monitor)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i] == monitor)
                return i;
        return list.Count;
    }

    private void SetFocus(MonitorInfo? monitor, IntPtr? window)
    {
        IntPtr hwnd = window ?? IntPtr.Zero;
        if (hwnd == _focusWindow && monitor == _focus?.Monitor)
            return;
        _focusWindow = hwnd;
        FullscreenFocusInfo? focus = null;
        if (monitor is not null && hwnd != IntPtr.Zero)
            focus = new FullscreenFocusInfo(monitor, _classifier.FromWindow(hwnd)?.DisplayName ?? "");
        _focus = focus;
        FocusChanged?.Invoke(focus);
    }

    /// <summary>Ajoute et retire les écrans capturés ; true si la liste a changé.</summary>
    private bool Reconcile(List<CapturedScreen> screens, List<MonitorInfo> targets)
    {
        bool changed = false;
        for (int i = screens.Count - 1; i >= 0; i--)
        {
            if (targets.Contains(screens[i].Monitor))
                continue;
            screens[i].Close();
            screens.RemoveAt(i);
            changed = true;
        }

        // Démarrage, reprise ou nouvel écran après qu'aucun ne donnait d'image : la lampe part
        // directement de l'image actuelle ; sinon (écran ajouté, plein écran) la transition est lissée
        if (!screens.Any(s => s.HasStats))
            _emaInitialized = false;

        foreach (var monitor in targets)
        {
            if (screens.Any(s => s.Monitor == monitor))
                continue;
            screens.Add(new CapturedScreen { Monitor = monitor });
            changed = true;
        }
        return changed;
    }

    /// <summary>
    /// Plein écran exclusif : si la capture de l'écran ne donne rien d'exploitable depuis 2 s alors
    /// qu'une fenêtre l'occupe en entier, on capture cette fenêtre ; retour à l'écran quand elle s'en va.
    /// Hors plein écran, la barre des tâches n'entre pas dans la moyenne.
    /// </summary>
    private static void UpdateFallback(CapturedScreen screen, DesktopState desktop)
    {
        desktop.Screens.TryGetValue(screen.Monitor.DeviceName, out var state);
        IntPtr fullscreen = state.FullscreenWindow;
        if (screen.FallbackWindow != IntPtr.Zero)
        {
            // La fenêtre plein écran a disparu ou changé
            if (fullscreen != screen.FallbackWindow)
            {
                screen.FallbackWindow = fullscreen;
                screen.Recreate = true;
            }
        }
        else if (fullscreen != IntPtr.Zero && screen.Capturer is not null)
        {
            bool starved = Pacing.ElapsedMs(screen.LastFrame) >= FallbackAfterMs;
            bool allBlack = screen.BlackSince >= 0 && Pacing.ElapsedMs(screen.BlackSince) >= FallbackAfterMs;
            if (starved || allBlack)
            {
                screen.FallbackWindow = fullscreen;
                screen.Recreate = true;
            }
        }

        if (!screen.Recreate && screen.Capturer is not null)
            ApplyCaptureRegion(screen.Capturer, state, desktop.Screens.ContainsKey(screen.Monitor.DeviceName));
    }

    /// <summary>
    /// Hors plein écran, la barre des tâches n'entre pas dans la moyenne : seule la zone de
    /// travail est échantillonnée. Un jeu ou une vidéo en plein écran est pris en entier.
    /// </summary>
    private static void ApplyCaptureRegion(ScreenCapturer capturer, ScreenState state, bool known) =>
        capturer.SetRegion(known && state.FullscreenWindow == IntPtr.Zero ? state.WorkArea : null);

    /// <summary>Ouvre la session de capture d'un écran (ou de sa fenêtre de secours) ; true si réussi.</summary>
    private bool OpenCapture(CapturedScreen screen)
    {
        screen.Capturer?.Dispose();
        screen.Capturer = null;
        try
        {
            var capturer = new ScreenCapturer(screen.Monitor, screen.FallbackWindow, device: DeviceFor(screen.Monitor));
            if (_desktop is { } desktop)
            {
                desktop.Screens.TryGetValue(screen.Monitor.DeviceName, out var state);
                ApplyCaptureRegion(capturer, state, desktop.Screens.ContainsKey(screen.Monitor.DeviceName));
            }
            if (screen.Buffer is null || screen.Buffer.Length != capturer.SmallWidth * capturer.SmallHeight * 4)
                screen.Buffer = new byte[capturer.SmallWidth * capturer.SmallHeight * 4];
            screen.Capturer = capturer;
            screen.Recreate = false;
            screen.Failed = false;
            screen.LastFrame = Pacing.Now;
            screen.BlackSince = -1;
            return true;
        }
        catch
        {
            ForgetDevice(screen.Monitor.AdapterIndex);   // device peut-être perdu : le prochain essai en crée un neuf
            if (screen.FallbackWindow != IntPtr.Zero)
            {
                // La capture de la fenêtre a échoué → revenir à la capture d'écran
                screen.FallbackWindow = IntPtr.Zero;
                screen.Recreate = true;
                return false;
            }
            screen.Failed = true;
            screen.Recreate = true;
            screen.RetryAt = Pacing.Now + (long)(System.Diagnostics.Stopwatch.Frequency * (RetryAfterErrorMs / 1000.0));
            return false;
        }
    }

    private void CloseAll(List<CapturedScreen> screens)
    {
        foreach (var screen in screens)
            screen.Close();
        screens.Clear();
        // Les captures fermées ont rendu leurs références : on oublie les devices (VRAM libérée)
        foreach (var adapter in _devices.Keys.ToList())
            ForgetDevice(adapter);
    }

    /// <summary>Device partagé de l'adaptateur de l'écran, recréé s'il a été perdu.</summary>
    private CaptureDevice DeviceFor(MonitorInfo monitor)
    {
        if (_devices.TryGetValue(monitor.AdapterIndex, out var device) && device.IsUsable)
            return device;
        ForgetDevice(monitor.AdapterIndex);
        device = new CaptureDevice(monitor.AdapterIndex);
        device.AddRef();   // référence du moteur, rendue par ForgetDevice
        _devices[monitor.AdapterIndex] = device;
        return device;
    }

    /// <summary>Le moteur rend sa référence : le device est libéré dès que plus aucune capture ne l'utilise.</summary>
    private void ForgetDevice(int adapter)
    {
        if (_devices.Remove(adapter, out var device))
            device.Release();
    }

    private void ResetStaticScreen()
    {
        _staticScreen.Reset(Pacing.NowMs);
        _idle = false;
        _lastInputTick = UserInput.LastInputTick;
    }

    /// <summary>
    /// Écran figé : éteint la lampe une fois le délai écoulé, la rallume au premier changement.
    /// Faux tant que la lampe est éteinte (la couleur n'est alors pas envoyée).
    /// </summary>
    private bool CheckStaticScreen(FrameColor? color)
    {
        uint inputTick = UserInput.LastInputTick;
        bool input = inputTick != _lastInputTick;
        _lastInputTick = inputTick;

        switch (_staticScreen.Update(Pacing.NowMs, color, input, _staticTimeoutMs))
        {
            case StaticScreenTransition.WentIdle:
                _idle = true;
                _govee.TurnOff();
                Updated?.Invoke(new EngineUpdate(EngineStatus.Idle, 0, 0, 0, 0));
                break;
            case StaticScreenTransition.WokeUp:
                _idle = false;
                _govee.TurnOn();
                _emaInitialized = false;   // repartir directement de l'image actuelle
                _forceSend = true;
                // Réveil par une saisie sans changement d'image (curseur non capturé) : aucune frame
                // n'arrivera, on repasse donc en "actif" avec la dernière couleur envoyée
                if (color is null && _lastSentBrightness >= 0)
                    Updated?.Invoke(new EngineUpdate(EngineStatus.Active, _lastSentColor.r, _lastSentColor.g,
                        _lastSentColor.b, _lastSentBrightness));
                break;
        }
        return !_staticScreen.IsIdle;
    }

    /// <summary>
    /// Envoie la couleur (lissée) à la lampe. Le lissage n'avance qu'à chaque appel : tant que la
    /// lampe n'a pas rejoint la couleur de l'image (<see cref="_settling"/>), la boucle rappelle
    /// cette méthode avec la dernière couleur même si l'image ne change plus.
    /// </summary>
    private void ProcessColor(FrameColor color)
    {
        _target = color;
        double brightness = color.BrightnessPercent * BrightnessLevel switch
        {
            1 => 0.5,
            3 => 2.0,
            _ => 1.0
        };
        if (BrightnessLevel == 4)
            brightness = 100;
        brightness = Math.Clamp(brightness, 0, 100);
        double targetBrightness = brightness;

        double r = color.R, g = color.G, b = color.B;
        if (SmoothTransitions)
        {
            if (!_emaInitialized)
            {
                (_emaR, _emaG, _emaB, _emaBrightness) = (r, g, b, brightness);
                _emaInitialized = true;
            }
            else
            {
                // Alpha corrigé du temps réellement écoulé : lissage identique quelle que soit la cadence
                double dt = Math.Clamp(Pacing.ElapsedMs(_lastEmaTimestamp), 1, 500);
                double alpha = 1 - Math.Pow(1 - SmoothingAlpha, dt / 33.0);
                _emaR += alpha * (r - _emaR);
                _emaG += alpha * (g - _emaG);
                _emaB += alpha * (b - _emaB);
                _emaBrightness += alpha * (brightness - _emaBrightness);
            }
            _lastEmaTimestamp = Pacing.Now;
            (r, g, b, brightness) = (_emaR, _emaG, _emaB, _emaBrightness);
        }

        var final = ((byte)Math.Round(r), (byte)Math.Round(g), (byte)Math.Round(b));

        // Limitation de débit + envoi uniquement sur changement perceptible : les écarts
        // de 1/255 (fin de lissage, bruit d'encodage vidéo) ne valent pas un paquet
        bool colorChanged =
            Math.Abs(final.Item1 - _lastSentColor.r) >= ColorDeadband ||
            Math.Abs(final.Item2 - _lastSentColor.g) >= ColorDeadband ||
            Math.Abs(final.Item3 - _lastSentColor.b) >= ColorDeadband;
        bool brightnessChanged = Math.Abs(brightness - _lastSentBrightness) > 1;
        if (_forceSend)
            colorChanged = brightnessChanged = true;
        bool wanted = colorChanged || brightnessChanged;
        bool sent = wanted && Pacing.IsDue(_lastSend, MinSendIntervalMs);
        // Fini quand le lissage a rejoint la cible et que rien ne reste à envoyer (envoi limité à 30/s)
        bool smoothed = !SmoothTransitions ||
            (Math.Abs(_emaR - color.R) < 0.5 && Math.Abs(_emaG - color.G) < 0.5 && Math.Abs(_emaB - color.B) < 0.5 &&
             Math.Abs(_emaBrightness - targetBrightness) < 0.5);
        _settling = !smoothed || (wanted && !sent);
        if (sent)
        {
            _forceSend = false;
            if (colorChanged)
            {
                _govee.SetColor(final.Item1, final.Item2, final.Item3);
                _lastSentColor = final;   // référence = ce que la lampe affiche réellement
            }
            if (brightnessChanged)
            {
                _govee.SetBrightness((int)Math.Round(brightness));
                _lastSentBrightness = brightness;
            }
            _lastSend = Pacing.Now;

            Updated?.Invoke(new EngineUpdate(EngineStatus.Active, final.Item1, final.Item2, final.Item3, brightness));
        }
    }

    private long _lastSend;
    private FrameColor? _target;                       // couleur de la dernière image analysée
    private volatile bool _settling;                   // lampe pas encore sur cette couleur (lissage, débit)

    public void Dispose() => Stop();
}
