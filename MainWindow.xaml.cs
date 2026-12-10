using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GoveeScreenV2.Core;
using GoveeScreenV2.UI;

namespace GoveeScreenV2;

public partial class MainWindow : Window
{
    private const double NavExpandedWidth = 240;
    private const double NavCompactWidth = 56;

    /// <summary>Version complète, suffixe de pré-version compris (2.1.0-beta.1).</summary>
    private static string AppVersion =>
        typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
        ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?";
    private const double NavAutoCompactBelow = 760;   // largeur de fenêtre sous laquelle le menu se replie

    // Halo de l'orbe : profil d'opacité mesuré d'un disque de 100 px flouté (rayon 36), en
    // distance au centre (px) → opacité. Le dégradé radial le reproduit à 3/255 près, sans la
    // passe d'effet (surface intermédiaire + shader) qu'imposait un BlurEffect à chaque couleur.
    private static readonly (double Distance, byte Alpha)[] GlowProfile =
    {
        (0, 255), (20, 252), (25, 248), (30, 237), (35, 219), (40, 190), (45, 153), (50, 111),
        (55, 72), (60, 42), (65, 21), (70, 9), (75, 3), (80, 1), (86, 0)
    };
    private const double GlowRadius = 86;   // demi-largeur de OrbGlow

    private const string PauseGlyph = "";
    private const string PlayGlyph = "";

    private readonly AppController _app;
    private readonly RadioButton[] _navItems;
    private readonly FrameworkElement[] _pages;
    private readonly SolidColorBrush _liveBrush;
    private readonly RadialGradientBrush _glowBrush = new();
    private readonly Color _idleColor;

    private bool _updatingUi = true;   // vrai pendant les mises à jour programmatiques des contrôles
    private bool _navCompact;
    private bool _wasNarrow;

    /// <summary>
    /// Vue de l'application : l'état (config, moteur, écrans) vit dans <see cref="AppController"/>,
    /// qui crée la fenêtre à l'ouverture et la détruit quand elle part en zone de notification.
    /// </summary>
    public MainWindow(AppController app)
    {
        _app = app;
        InitializeComponent();

        _navItems = new[] { NavHome, NavDevice, NavDisplay, NavRender, NavSettings };
        _pages = new FrameworkElement[] { HomePage, DevicePage, DisplayPage, RenderPage, SettingsPage };
        for (int i = 0; i < _navItems.Length; i++)
            _navItems[i].ToolTip = Loc.T("Common.Shortcut", _navItems[i].Content, i + 1);
        SetHighlightedText(LanHintText, Loc.T("Device.LanHint"));
        FillLanguages();
        foreach (var page in _pages)
            page.RenderTransform = new TranslateTransform();

        // Un seul pinceau partagé par l'orbe, son halo et la pastille du menu
        _idleColor = (Color)FindResource("IdleColor");
        _liveBrush = new SolidColorBrush(_idleColor);
        Orb.Fill = _liveBrush;
        SidebarSwatch.Fill = _liveBrush;
        foreach (var (distance, _) in GlowProfile)
            _glowBrush.GradientStops.Add(new GradientStop(Colors.Transparent, distance / GlowRadius));
        OrbGlow.Fill = _glowBrush;

        IpTextBox.Text = _app.Config.DeviceIp;
        StartupSwitch.IsChecked = StartupManager.IsEnabled();
        MinimizedSwitch.IsChecked = _app.Config.StartMinimized;
        CloseToTraySwitch.IsChecked = _app.Config.CloseToTray;
        PauseOnLockSwitch.IsChecked = _app.Config.PauseOnLock;
        LampOnLockScreenSwitch.IsChecked = _app.Config.LampOnLockScreen;
        StaticScreenOffSwitch.IsChecked = _app.Config.StaticScreenOff;
        foreach (var segment in StaticScreenDelaySegments.Children.OfType<RadioButton>())
            segment.Content = Loc.T("Settings.Minutes", segment.Tag);
        CheckSegment(StaticScreenDelaySegments, _app.Config.StaticScreenOffMinutes.ToString(CultureInfo.InvariantCulture));
        FixedIdleOffSwitch.IsChecked = _app.Config.FixedColorIdleOff == true;
        foreach (var segment in FixedIdleDelaySegments.Children.OfType<RadioButton>())
            segment.Content = Loc.T("Settings.Minutes", segment.Tag);
        CheckSegment(FixedIdleDelaySegments, (_app.Config.FixedColorIdleMinutes ?? 10).ToString(CultureInfo.InvariantCulture));
        SelectComboTag(LampOnStartCombo, LampPower.FormatStart(LampPower.ParseStart(_app.Config.LampOnStart)));
        SelectComboTag(LampOnPauseCombo, LampPower.FormatPause(LampPower.ParsePause(_app.Config.LampOnPause)));
        SelectComboTag(LampOnExitCombo, LampPower.FormatExit(LampPower.ParseExit(_app.Config.LampOnExit)));
        SelectComboTag(ScreensAwayCombo, ScreenSources.FormatAway(_app.ScreensAway));
        DetectScreensOffSwitch.IsChecked = _app.Config.DetectScreensOff;
        AppUpdateCheckSwitch.IsChecked = _app.Config.AppUpdateCheck;
        AppUpdateAutoInstallSwitch.IsChecked = _app.Config.AppUpdateAutoInstall;
        AppUpdatePrereleaseSwitch.IsChecked = _app.Config.AppUpdatePrerelease;
        SyncAppUpdate();
        AboutCard.Description = Loc.T("Settings.AboutDesc", AppVersion);
        ResetIpHint();
        ResetConnectionHint();
        SyncRender();
        SyncFpsSegments();
        SyncAnalysis();
        SyncPauseState();
        BuildFixedColorControls();
        SyncMonitors();
        SyncFixedColor();
        SyncFullscreen();

        NavHome.IsChecked = true;
        ShowPage(0, animate: false);
        ApplyStatus();

        _updatingUi = false;

        SourceInitialized += (_, _) => ApplyFrameTheme();
        SizeChanged += OnSizeChanged;
        IsVisibleChanged += (_, _) => NotifyVisibility();
        StateChanged += (_, _) => NotifyVisibility();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void NotifyVisibility() =>
        _app.SetWindowVisible(IsVisible && WindowState != WindowState.Minimized);

    // ===== Cadre de fenêtre =====

    private void ApplyFrameTheme()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var baseColor = (Color)FindResource("BaseColor");
        var textColor = (Color)FindResource("TextColor");
        Dwm.SetAttribute(hwnd, Dwm.UseImmersiveDarkMode, 1);
        // Windows 11 : barre de titre de la couleur du fond, la fenêtre paraît d'un seul tenant
        Dwm.SetAttribute(hwnd, Dwm.CaptionColor, Dwm.ToColorRef(baseColor.R, baseColor.G, baseColor.B));
        Dwm.SetAttribute(hwnd, Dwm.TextColor, Dwm.ToColorRef(textColor.R, textColor.G, textColor.B));
    }

    // ===== Navigation =====

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        int index = Array.IndexOf(_navItems, sender);
        if (index >= 0)
            ShowPage(index);
    }

    private void NavigateTo(int index) => _navItems[index].IsChecked = true;

    private void ShowPage(int index, bool animate = true)
    {
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        PageScroller.ScrollToTop();

        if (!animate)
            return;
        var page = _pages[index];
        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        page.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(14, 0, duration) { EasingFunction = ease });
    }

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && int.TryParse(tag, out int index))
            NavigateTo(index);
    }

    private void NavToggleButton_Click(object sender, RoutedEventArgs e) => SetNavCompact(!_navCompact);

    private void SetNavCompact(bool compact)
    {
        _navCompact = compact;
        double width = compact ? NavCompactWidth : NavExpandedWidth;
        var animation = new DoubleAnimation(width, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        animation.Completed += (_, _) =>
        {
            // Fige la valeur finale, sauf si un autre basculement a eu lieu entre-temps
            if (_navCompact != compact)
                return;
            Sidebar.BeginAnimation(WidthProperty, null);
            Sidebar.Width = width;
        };
        Sidebar.BeginAnimation(WidthProperty, animation);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = ActualWidth < NavAutoCompactBelow;
        if (narrow == _wasNarrow)
            return;
        _wasNarrow = narrow;
        SetNavCompact(narrow);
        PageHost.Margin = narrow ? new Thickness(20, 20, 20, 24) : new Thickness(36, 28, 36, 36);
        SummaryTiles.Columns = narrow ? 1 : 3;   // évite de tronquer l'IP et le nom d'écran
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
            return;

        int page = e.Key switch
        {
            Key.D1 or Key.NumPad1 => 0,
            Key.D2 or Key.NumPad2 => 1,
            Key.D3 or Key.NumPad3 => 2,
            Key.D4 or Key.NumPad4 => 3,
            Key.D5 or Key.NumPad5 => 4,
            _ => -1
        };
        if (page >= 0)
        {
            NavigateTo(page);
            e.Handled = true;
        }
        else if (e.Key == Key.P)
        {
            _app.TogglePause();
            e.Handled = true;
        }
    }

    // ===== Pause =====

    private void PauseButton_Click(object sender, RoutedEventArgs e) => _app.TogglePause();

    internal void SyncPauseState()
    {
        bool paused = _app.Engine.IsPaused;
        PauseButton.Tag = paused ? PlayGlyph : PauseGlyph;
        PauseButton.Content = Loc.T(paused ? "Pause.Resume" : "Pause.Pause");
        SidebarPauseButton.Content = paused ? PlayGlyph : PauseGlyph;
        SidebarPauseButton.ToolTip = Loc.T("Common.Shortcut", PauseButton.Content, "P");
        // Ce que devient la lampe en pause (réglage Paramètres → Allumage de la lampe)
        PauseButton.ToolTip = Loc.T(LampPower.ParsePause(_app.Config.LampOnPause) == LampPauseAction.Keep
            ? "Pause.TooltipKeep" : "Pause.Tooltip");
    }

    // ===== Rendu (page Rendu et intensité de l'accueil) =====

    /// <summary>Un curseur du rendu : appliqué tout de suite à la lampe, enregistré un peu plus tard.</summary>
    private void RenderSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
            return;
        var render = _app.Render;
        int value = (int)Math.Round(e.NewValue);
        if (sender == IntensitySlider || sender == HomeIntensitySlider)
            render = render with { Multiplier = value };
        else if (sender == MinBrightnessSlider)   // le maximum suit s'il passe dessous
            render = render with { MinBrightness = value, MaxBrightness = Math.Max(render.MaxBrightness, value) };
        else if (sender == MaxBrightnessSlider)   // le minimum suit s'il passe dessus
            render = render with { MaxBrightness = value, MinBrightness = Math.Min(render.MinBrightness, value) };
        else if (sender == DominantSensitivitySlider)
            render = render with { DominantSensitivity = value };
        else if (sender == ColorSaturationSlider)
            render = render with { Saturation = value };
        else if (sender == GammaSlider)
            render = render with { Gamma = Math.Round(e.NewValue, 2) };
        else if (sender == FullColorStrengthSlider)
            render = render with { FullColorStrength = value };
        else if (sender == WhiteRedSlider)
            render = render with { WhiteRed = value };
        else if (sender == WhiteGreenSlider)
            render = render with { WhiteGreen = value };
        else if (sender == WhiteBlueSlider)
            render = render with { WhiteBlue = value };
        else if (sender == SmoothingSlider)
            render = render with { SmoothingMs = value };
        else if (sender == SendThresholdSlider)
            render = render with { SendThreshold = value };
        else
            return;
        _app.SetRender(render);
    }

    private void RenderSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not CheckBox box)
            return;
        bool on = box.IsChecked == true;
        var render = _app.Render;
        if (box == FixedBrightnessSwitch)
            render = render with { FixedBrightness = on };
        else if (box == FullColorSwitch)
            render = render with { FullColor = on };
        else if (box == SmoothSwitch)
            render = render with { Smooth = on };
        else
            return;
        _app.SetRender(render, saveNow: true);
    }

    private void ColorModeSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetRender(_app.Render with { ColorMode = AppController.ParseColorMode(tag) }, saveNow: true);
    }

    private void ResetRender_Click(object sender, RoutedEventArgs e) => _app.ResetRender();

    /// <summary>Contrôles du rendu (page Rendu, intensité de l'accueil) depuis le rendu en cours.</summary>
    internal void SyncRender()
    {
        var render = _app.Render;
        var wasUpdating = _updatingUi;
        _updatingUi = true;

        string intensity = Loc.T("Display.PercentValue", render.Multiplier);
        HomeIntensitySlider.Value = IntensitySlider.Value = render.Multiplier;
        HomeIntensityText.Text = IntensityText.Text = intensity;
        // Luminosité fixe : l'intensité ne sert plus (à l'accueil, le curseur seul est grisé et le texte dit pourquoi)
        IntensityCard.IsEnabled = HomeIntensitySlider.IsEnabled = HomeIntensityText.IsEnabled = !render.FixedBrightness;
        HomeIntensityCard.Description = render.FixedBrightness
            ? Loc.T("Home.IntensityFixed", render.MaxBrightness)
            : Loc.T("Home.IntensityDesc");
        FixedBrightnessSwitch.IsChecked = render.FixedBrightness;
        MinBrightnessSlider.Value = render.MinBrightness;
        MinBrightnessText.Text = Loc.T("Display.PercentValue", render.MinBrightness);
        MinBrightnessCard.IsEnabled = !render.FixedBrightness;
        MaxBrightnessSlider.Value = render.MaxBrightness;
        MaxBrightnessText.Text = Loc.T("Display.PercentValue", render.MaxBrightness);

        CheckSegment(ColorModeSegments, RenderSettings.FormatColorMode(render.ColorMode));
        DominantSensitivitySlider.Value = render.DominantSensitivity;
        DominantSensitivityText.Text = render.DominantSensitivity.ToString(Loc.Culture);
        DominantSensitivityCard.IsEnabled = render.ColorMode == ColorMode.Dominant;
        ColorSaturationSlider.Value = render.Saturation;
        ColorSaturationText.Text = Loc.T("Display.PercentValue", render.Saturation);
        GammaSlider.Value = render.Gamma;
        GammaText.Text = Loc.T("Render.GammaValue", render.Gamma);
        FullColorSwitch.IsChecked = render.FullColor;
        FullColorStrengthSlider.Value = render.FullColorStrength;
        FullColorStrengthText.Text = Loc.T("Display.PercentValue", render.FullColorStrength);
        FullColorStrengthCard.IsEnabled = render.FullColor;
        WhiteRedSlider.Value = render.WhiteRed;
        WhiteRedText.Text = Loc.T("Display.PercentValue", render.WhiteRed);
        WhiteGreenSlider.Value = render.WhiteGreen;
        WhiteGreenText.Text = Loc.T("Display.PercentValue", render.WhiteGreen);
        WhiteBlueSlider.Value = render.WhiteBlue;
        WhiteBlueText.Text = Loc.T("Display.PercentValue", render.WhiteBlue);

        SmoothSwitch.IsChecked = render.Smooth;
        SmoothingSlider.Value = render.SmoothingMs;
        SmoothingText.Text = Loc.T("Render.SecondsValue", render.SmoothingMs / 1000.0);
        SmoothingCard.IsEnabled = render.Smooth;
        SendThresholdSlider.Value = render.SendThreshold;
        SendThresholdText.Text = render.SendThreshold.ToString(Loc.Culture);
        ResetRenderButton.IsEnabled = render != RenderSettings.Default;

        _updatingUi = wasUpdating;
    }

    private void CheckSegment(Panel segments, string tag)
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        var match = segments.Children.OfType<RadioButton>().FirstOrDefault(r => (string)r.Tag == tag)
                    ?? segments.Children.OfType<RadioButton>().First();
        match.IsChecked = true;
        _updatingUi = wasUpdating;
    }

    // ===== Écrans =====

    /// <summary>Entrée « Couleur fixe », en tête de la liste des écrans.</summary>
    private readonly FixedColorItem _fixedItem = new();

    /// <summary>Liste d'écrans d'où viennent les éléments de la liste de la page Écran.</summary>
    private List<MonitorInfo>? _listMonitors;

    /// <summary>Sélection en cours dans la liste : elle reprend l'état de l'application après coup.</summary>
    private bool _listSelecting;

    /// <summary>Liste des écrans et sélection, depuis l'état de l'application.</summary>
    internal void SyncMonitors()
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        if (!ReferenceEquals(_listMonitors, _app.Monitors))
        {
            _listMonitors = _app.Monitors;
            MonitorsList.ItemsSource = new List<object> { _fixedItem }.Concat(_app.Monitors).ToList();
        }
        if (!_listSelecting)
            SyncListSelection();
        _updatingUi = wasUpdating;

        bool any = _app.Monitors.Count > 0;
        bool several = _app.Monitors.Count > 1;
        NoMonitorPlaceholder.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        MonitorsHint.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        // Couleur fixe et plein écran toujours affichés : réglables avant de s'en servir, et la page
        // ne bouge pas quand on coche ou décoche la couleur fixe. L'écran surveillé et la priorité
        // ne se choisissent qu'à partir de deux écrans.
        FixedColorSection.Visibility = Visibility.Visible;
        FullscreenSection.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        FullscreenMultiOptions.Visibility = several ? Visibility.Visible : Visibility.Collapsed;
        SyncFullscreenScope();
        SyncHomeMonitors();
        SyncScreenOrder();
        SyncMonitorWeights();
        UpdateSummaryTiles();
    }

    /// <summary>Éléments sélectionnés de la liste : la couleur fixe ou les écrans choisis.</summary>
    private void SyncListSelection()
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        foreach (var item in MonitorsList.Items)
        {
            bool selected = item is FixedColorItem ? _app.UsesFixedColor : item is MonitorInfo m && _app.SelectedMonitors.Contains(m);
            if (MonitorsList.SelectedItems.Contains(item) == selected)
                continue;
            if (selected)
                MonitorsList.SelectedItems.Add(item);
            else
                MonitorsList.SelectedItems.Remove(item);
        }
        _updatingUi = wasUpdating;
    }

    /// <summary>Au-delà (couleur fixe comprise), les segments de l'accueil laissent place à un lien vers la page Écran.</summary>
    private const int MaxMonitorSegments = 4;

    /// <summary>Liste d'écrans d'où viennent les segments de l'accueil.</summary>
    private List<MonitorInfo>? _homeMonitors;

    private ToggleButton? _homeFixedSegment;
    private System.Windows.Shapes.Ellipse? _homeFixedSwatch;

    /// <summary>
    /// Choix des écrans sur l'accueil : la couleur fixe puis un segment à bascule par écran,
    /// reconstruits quand la liste change (branchement d'un écran, « Actualiser »). Masqué sans écran.
    /// </summary>
    private void SyncHomeMonitors()
    {
        var monitors = _app.Monitors;
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        MonitorMoreButton.Content = _app.MonitorsLabel(followFocus: false);

        // Même liste (simple changement de sélection) : on ne reconstruit pas les segments en plein clic
        if (ReferenceEquals(_homeMonitors, monitors))
        {
            foreach (var segment in MonitorSegments.Children.OfType<ToggleButton>())
                segment.IsChecked = segment.Tag is FixedColorItem
                    ? _app.UsesFixedColor
                    : segment.Tag is MonitorInfo m && _app.SelectedMonitors.Contains(m);
            _updatingUi = wasUpdating;
            return;
        }
        _homeMonitors = monitors;

        HomeMonitorCard.Visibility = monitors.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool useLink = monitors.Count + 1 > MaxMonitorSegments;
        MonitorSegmentsHost.Visibility = useLink ? Visibility.Collapsed : Visibility.Visible;
        MonitorMoreButton.Visibility = useLink ? Visibility.Visible : Visibility.Collapsed;
        MonitorSegments.Children.Clear();
        _homeFixedSegment = null;
        _homeFixedSwatch = null;

        if (!useLink)
            MonitorSegments.Children.Add(FixedColorSegment());
        var labels = MonitorLabels(monitors);
        for (int i = 0; i < monitors.Count && !useLink; i++)
        {
            var monitor = monitors[i];
            string tooltip = monitor.IsPrimary ? $"{monitor.Resolution} · {Loc.T("Display.Primary")}" : monitor.Resolution;
            var segment = new ToggleButton
            {
                Style = (Style)FindResource("ToggleSegment"),
                Margin = new Thickness(2, 0, 0, 0),   // deux segments cochés côte à côte restent distincts
                Tag = monitor,
                ToolTip = tooltip,
                Content = new TextBlock { Text = labels[i], MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis },
                IsChecked = _app.SelectedMonitors.Contains(monitor)
            };
            segment.Checked += MonitorSegment_Changed;
            segment.Unchecked += MonitorSegment_Changed;
            MonitorSegments.Children.Add(segment);
        }
        _updatingUi = wasUpdating;
    }

    /// <summary>Segment « Couleur fixe » de l'accueil : pastille de la couleur et nom.</summary>
    private ToggleButton FixedColorSegment()
    {
        var color = _app.FixedColor;
        _homeFixedSwatch = new System.Windows.Shapes.Ellipse
        {
            Width = 10,
            Height = 10,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Stroke = new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1,
            Fill = SwatchBrush(color)
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(_homeFixedSwatch);
        content.Children.Add(new TextBlock { Text = Loc.T("Display.FixedColor"), MaxWidth = 160, TextTrimming = TextTrimming.CharacterEllipsis });
        _homeFixedSegment = new ToggleButton
        {
            Style = (Style)FindResource("ToggleSegment"),
            Tag = _fixedItem,
            ToolTip = AppController.FixedColorDetail(color),
            Content = content,
            IsChecked = _app.UsesFixedColor
        };
        System.Windows.Automation.AutomationProperties.SetName(_homeFixedSegment, Loc.T("Display.FixedColor"));
        _homeFixedSegment.Checked += MonitorSegment_Changed;
        _homeFixedSegment.Unchecked += MonitorSegment_Changed;
        return _homeFixedSegment;
    }

    /// <summary>Pastille de la couleur fixe : sa couleur (blanc approché), gris éteint si la lampe reste éteinte.</summary>
    private Brush SwatchBrush(FixedColor color)
    {
        var (r, g, b) = color.DisplayColor;
        var brush = new SolidColorBrush(color.Mode == FixedColorMode.Off ? _idleColor : Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>Nom commercial de chaque écran, numéroté quand plusieurs écrans portent le même.</summary>
    private static string[] MonitorLabels(IReadOnlyList<MonitorInfo> monitors)
    {
        var labels = new string[monitors.Count];
        var seen = new Dictionary<string, int>();
        for (int i = 0; i < monitors.Count; i++)
        {
            string name = monitors[i].Name;
            bool duplicate = monitors.Count(m => m.Name == name) > 1;
            seen[name] = seen.GetValueOrDefault(name) + 1;
            labels[i] = duplicate ? $"{name} {seen[name]}" : name;
        }
        return labels;
    }

    private void MonitorSegment_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not ToggleButton segment)
            return;
        if (segment.Tag is FixedColorItem)
            _app.SetFixedColorSelected(segment.IsChecked == true);
        else if (segment.Tag is MonitorInfo monitor)
            _app.SetMonitorSelected(monitor, segment.IsChecked == true);
        // Couleur fixe et écrans s'excluent ; sans écran, la couleur fixe ne se décoche pas
        SyncHomeMonitors();
    }

    private void MonitorMore_Click(object sender, RoutedEventArgs e) => NavigateTo(2);

    private void RefreshMonitors_Click(object sender, RoutedEventArgs e) => _app.LoadMonitors();

    private void MonitorsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi)
            return;
        _listSelecting = true;
        try
        {
            // Sélection remplacée d'un coup (UI Automation) : l'élément ajouté l'emporte
            if (e.AddedItems.OfType<FixedColorItem>().Any())
                _app.SetFixedColorSelected(true);
            else if (e.RemovedItems.OfType<FixedColorItem>().Any() && !e.AddedItems.OfType<MonitorInfo>().Any())
                _app.SetFixedColorSelected(false);
            foreach (var monitor in e.AddedItems.OfType<MonitorInfo>())
                _app.SetMonitorSelected(monitor, true);
            foreach (var monitor in e.RemovedItems.OfType<MonitorInfo>())
                _app.SetMonitorSelected(monitor, false);
        }
        finally
        {
            _listSelecting = false;
        }
        // Couleur fixe et écrans s'excluent : la liste reprend l'état de l'application, après la
        // fin de la sélection en cours
        Dispatcher.BeginInvoke(SyncListSelection);
    }

    // ===== Plein écran =====

    /// <summary>Ordres possibles des trois types d'application, proposés dans une liste.</summary>
    private static readonly AppCategory[][] TypeOrders =
    {
        new[] { AppCategory.Game, AppCategory.Video, AppCategory.Other },
        new[] { AppCategory.Game, AppCategory.Other, AppCategory.Video },
        new[] { AppCategory.Video, AppCategory.Game, AppCategory.Other },
        new[] { AppCategory.Video, AppCategory.Other, AppCategory.Game },
        new[] { AppCategory.Other, AppCategory.Game, AppCategory.Video },
        new[] { AppCategory.Other, AppCategory.Video, AppCategory.Game }
    };

    private static string CategoryLabel(AppCategory category) => Loc.T(category switch
    {
        AppCategory.Game => "Display.TypeGame",
        AppCategory.Video => "Display.TypeVideo",
        _ => "Display.TypeOther"
    });

    private void SyncFullscreen()
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        var config = _app.Config;
        FullscreenSwitch.IsChecked = config.FullscreenSingleScreen;
        SyncFullscreenScope();
        var priority = FullscreenPolicy.ParsePriority(config.FullscreenPriority);
        FullscreenPriorityCombo.SelectedItem = FullscreenPriorityCombo.Items.OfType<ComboBoxItem>()
            .First(item => (string)item.Tag == FullscreenPolicy.FormatPriority(priority));
        TypePriorityPanel.Visibility = priority == FullscreenPriority.AppType ? Visibility.Visible : Visibility.Collapsed;
        ScreenOrderCard.Visibility = priority == FullscreenPriority.ScreenOrder ? Visibility.Visible : Visibility.Collapsed;

        if (RunningAppsCombo.Items.Count == 0)
        {
            RunningAppsCombo.Items.Add(AppPickPlaceholder());
            RunningAppsCombo.SelectedIndex = 0;
        }
        if (TypeOrderCombo.Items.Count == 0)
        {
            foreach (var order in TypeOrders)
                TypeOrderCombo.Items.Add(new ComboBoxItem { Content = string.Join("  ›  ", order.Select(CategoryLabel)), Tag = order });
        }
        var current = FullscreenPolicy.ParseTypeOrder(config.FullscreenTypeOrder);
        TypeOrderCombo.SelectedItem = TypeOrderCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => ((AppCategory[])item.Tag).SequenceEqual(current)) ?? TypeOrderCombo.Items[0];
        _updatingUi = wasUpdating;

        SyncAppCategories();
        SyncScreenOrder();
        SyncFullscreenEnabled();
    }

    /// <summary>Les cartes simples ne s'estompent pas d'elles-mêmes quand l'option est coupée.</summary>
    private void SyncFullscreenEnabled()
    {
        bool on = FullscreenSwitch.IsChecked == true;
        double opacity = on ? 1 : 0.45;
        AppCategoriesCard.Opacity = opacity;
        ScreenOrderCard.Opacity = opacity;
        FullscreenScopeCard.IsEnabled = on && !_app.UsesFixedColor;
    }

    /// <summary>Écrans surveillés : avec la couleur fixe, aucun écran n'est choisi, tous le sont.</summary>
    private void SyncFullscreenScope()
    {
        bool fixedColor = _app.UsesFixedColor;
        CheckSegment(FullscreenScopeSegments, fixedColor || _app.Config.FullscreenAnyScreen ? "any" : "selected");
        FullscreenScopeCard.Description = Loc.T(fixedColor ? "Display.FullscreenScopeFixedDesc" : "Display.FullscreenScopeDesc");
        SyncFullscreenEnabled();
    }

    // ===== Couleur fixe =====

    /// <summary>Couleurs prêtes : clé du nom, code.</summary>
    private static readonly (string Key, string Hex)[] FixedPresets =
    {
        ("Color.Red", "#FF1A1A"), ("Color.Orange", "#FF7A1A"), ("Color.Amber", "#FFB21A"), ("Color.Yellow", "#FFE81A"),
        ("Color.Green", "#2EE65C"), ("Color.Cyan", "#1AD9FF"), ("Color.Blue", "#1A4DFF"), ("Color.Violet", "#7A2EFF"),
        ("Color.Magenta", "#E61AE6"), ("Color.Pink", "#FF3D8C")
    };

    /// <summary>Changement venu des curseurs teinte / saturation : ils ne sont pas repositionnés.</summary>
    private bool _hueSlidersDriving;

    private int _presetSwatchCount;                    // pastilles des couleurs prêtes, en tête de FixedSwatches
    private Button? _addCustomColorButton;             // « + » : ajoute la couleur actuelle, en fin de FixedSwatches
    private string? _shownCustomColors;                // couleurs personnelles affichées (reconstruites si elles changent)

    /// <summary>Pastilles des couleurs personnelles, entre les couleurs prêtes et le bouton « + ».</summary>
    private void SyncCustomSwatches()
    {
        var colors = _app.CustomFixedColors;
        string key = string.Join(",", colors);
        if (key != _shownCustomColors && _addCustomColorButton is not null)
        {
            _shownCustomColors = key;
            int end = FixedSwatches.Children.IndexOf(_addCustomColorButton);
            FixedSwatches.Children.RemoveRange(_presetSwatchCount, end - _presetSwatchCount);
            int index = _presetSwatchCount;
            foreach (string hex in colors)
            {
                FixedColor.TryParseHex(hex, out byte r, out byte g, out byte b);
                var remove = new MenuItem { Header = Loc.T("Display.CustomColorRemove"), Tag = hex };
                remove.Click += RemoveCustomColor_Click;
                var swatch = new RadioButton
                {
                    Style = (Style)FindResource("ColorSwatch"),
                    GroupName = "FixedSwatch",
                    Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                    Tag = hex,
                    ToolTip = Loc.T("Display.CustomColorTooltip", hex),
                    ContextMenu = new ContextMenu { Items = { remove } }
                };
                System.Windows.Automation.AutomationProperties.SetName(swatch, Loc.T("Display.CustomColorName", hex));
                swatch.Checked += FixedSwatch_Checked;
                FixedSwatches.Children.Insert(index++, swatch);
            }
        }
        if (_addCustomColorButton is not null)
        {
            var color = _app.FixedColor;
            _addCustomColorButton.IsEnabled = CustomColors.CanAdd(colors, FixedPresets.Select(p => p.Hex), color.Hex);
        }
    }

    private void AddCustomColor_Click(object sender, RoutedEventArgs e) => _app.AddCustomFixedColor(_app.FixedColor.Hex);

    private void RemoveCustomColor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string hex })
            _app.RemoveCustomFixedColor(hex);
    }

    /// <summary>Pastilles des couleurs prêtes et dégradés des curseurs (teinte, température).</summary>
    private void BuildFixedColorControls()
    {
        foreach (var (key, hex) in FixedPresets)
        {
            FixedColor.TryParseHex(hex, out byte r, out byte g, out byte b);
            var swatch = new RadioButton
            {
                Style = (Style)FindResource("ColorSwatch"),
                GroupName = "FixedSwatch",
                Background = new SolidColorBrush(Color.FromRgb(r, g, b)),
                Tag = hex,
                ToolTip = $"{Loc.T(key)} · {hex}"
            };
            System.Windows.Automation.AutomationProperties.SetName(swatch, Loc.T(key));
            swatch.Checked += FixedSwatch_Checked;
            FixedSwatches.Children.Add(swatch);
        }
        _presetSwatchCount = FixedSwatches.Children.Count;

        // Couleurs personnelles (ajoutées par SyncCustomSwatches), puis « + » pour ajouter la couleur actuelle
        _addCustomColorButton = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Width = 32,
            Height = 32,
            Margin = new Thickness(0, 0, 4, 4),
            FontSize = 14,
            Content = "\uE710",
            ToolTip = Loc.T("Display.CustomColorAdd")
        };
        System.Windows.Automation.AutomationProperties.SetName(_addCustomColorButton, Loc.T("Display.CustomColorAdd"));
        _addCustomColorButton.Click += AddCustomColor_Click;
        FixedSwatches.Children.Add(_addCustomColorButton);

        var hue = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        for (int degrees = 0; degrees <= 360; degrees += 30)
        {
            var (r, g, b) = FixedColor.FromHueSaturation(degrees, 1);
            hue.GradientStops.Add(new GradientStop(Color.FromRgb(r, g, b), degrees / 360.0));
        }
        hue.Freeze();
        HueSlider.Background = hue;

        var kelvin = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        const int steps = 8;
        for (int i = 0; i <= steps; i++)
        {
            int k = FixedColor.MinKelvin + (FixedColor.MaxKelvin - FixedColor.MinKelvin) * i / steps;
            var (r, g, b) = FixedColor.KelvinToRgb(k);
            kelvin.GradientStops.Add(new GradientStop(Color.FromRgb(r, g, b), (double)i / steps));
        }
        kelvin.Freeze();
        KelvinSlider.Background = kelvin;
    }

    /// <summary>Réglages de la couleur fixe (page Écran, liste, accueil), depuis la configuration.</summary>
    internal void SyncFixedColor()
    {
        var color = _app.FixedColor;
        string detail = AppController.FixedColorDetail(color);
        _fixedItem.Update(color, detail);
        if (_homeFixedSwatch is not null)
            _homeFixedSwatch.Fill = SwatchBrush(color);
        if (_homeFixedSegment is not null)
            _homeFixedSegment.ToolTip = detail;

        var wasUpdating = _updatingUi;
        _updatingUi = true;
        CheckSegment(FixedModeSegments, FixedColor.FormatMode(color.Mode));
        FixedColorCard.Visibility = color.Mode == FixedColorMode.Color ? Visibility.Visible : Visibility.Collapsed;
        FixedWhiteCard.Visibility = color.Mode == FixedColorMode.White ? Visibility.Visible : Visibility.Collapsed;
        FixedBrightnessCard.Visibility = color.Mode == FixedColorMode.Off ? Visibility.Collapsed : Visibility.Visible;

        if (!FixedHexBox.IsKeyboardFocused)
        {
            FixedHexBox.Text = color.Hex;
            FixedHexBox.Tag = null;
        }
        SyncCustomSwatches();
        foreach (var swatch in FixedSwatches.Children.OfType<RadioButton>())
            swatch.IsChecked = string.Equals((string)swatch.Tag, color.Hex, StringComparison.OrdinalIgnoreCase);
        if (!_hueSlidersDriving)
        {
            var (hue, saturation) = FixedColor.ToHueSaturation(color.R, color.G, color.B);
            if (saturation > 0)
                HueSlider.Value = hue;   // gris ou blanc : la teinte reste où elle était
            SaturationSlider.Value = saturation * 100;
        }
        var (pr, pg, pb) = FixedColor.FromHueSaturation(HueSlider.Value, 1);
        var saturationTrack = new LinearGradientBrush(Colors.White, Color.FromRgb(pr, pg, pb), new Point(0, 0.5), new Point(1, 0.5));
        saturationTrack.Freeze();
        SaturationSlider.Background = saturationTrack;

        KelvinSlider.Value = color.Kelvin;
        KelvinText.Text = Loc.T("Display.KelvinValue", color.Kelvin);
        FixedBrightnessSlider.Value = color.Brightness;
        FixedBrightnessText.Text = Loc.T("Display.PercentValue", color.Brightness);
        _updatingUi = wasUpdating;
    }

    private void FixedModeSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetFixedColorMode(FixedColor.ParseMode(tag));
    }

    private void FixedSwatch_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string hex } || !FixedColor.TryParseHex(hex, out byte r, out byte g, out byte b))
            return;
        _app.SetFixedColorRgb(r, g, b);
    }

    private void HueSaturationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
            return;
        var (r, g, b) = FixedColor.FromHueSaturation(HueSlider.Value, SaturationSlider.Value / 100);
        _hueSlidersDriving = true;
        try
        {
            _app.SetFixedColorRgb(r, g, b);
        }
        finally
        {
            _hueSlidersDriving = false;
        }
    }

    private void KelvinSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
            return;
        _app.SetFixedColorKelvin((int)Math.Round(e.NewValue));
    }

    private void FixedBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
            return;
        _app.SetFixedColorBrightness((int)Math.Round(e.NewValue));
    }

    private void FixedHexBox_LostFocus(object sender, RoutedEventArgs e) => ApplyFixedHex();

    private void FixedHexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyFixedHex();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            FixedHexBox.Text = _app.FixedColor.Hex;
            FixedHexBox.Tag = null;
            e.Handled = true;
        }
    }

    /// <summary>Code saisi : appliqué s'il est valide (« #FF7A1A » ou « FF7A1A »), sinon le champ passe en erreur.</summary>
    private void ApplyFixedHex()
    {
        if (!FixedColor.TryParseHex(FixedHexBox.Text, out byte r, out byte g, out byte b))
        {
            FixedHexBox.Tag = "error";
            return;
        }
        FixedHexBox.Tag = null;
        FixedHexBox.Text = FixedColor.ToHex(r, g, b);
        if (FixedHexBox.Text != _app.FixedColor.Hex)
            _app.SetFixedColorRgb(r, g, b);
    }

    private void FullscreenSwitch_Changed(object sender, RoutedEventArgs e)
    {
        SyncFullscreenEnabled();
        if (_updatingUi)
            return;
        _app.SetFullscreenSingleScreen(FullscreenSwitch.IsChecked == true);
    }

    private void FullscreenScope_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetFullscreenAnyScreen(tag == "any");
    }

    private void FullscreenPriorityCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || FullscreenPriorityCombo.SelectedItem is not ComboBoxItem { Tag: string tag })
            return;
        _app.SetFullscreenPriority(FullscreenPolicy.ParsePriority(tag));
        SyncFullscreen();
    }

    private void TypeOrderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || TypeOrderCombo.SelectedItem is not ComboBoxItem { Tag: AppCategory[] order })
            return;
        _app.SetFullscreenTypeOrder(order);
    }

    // ----- Types forcés par application -----

    /// <summary>Une ligne par application au type forcé : nom de l'exe, type, retrait.</summary>
    private void SyncAppCategories()
    {
        AppCategoryRows.Children.Clear();
        var categories = _app.Config.AppCategories ?? new Dictionary<string, string>();
        foreach (var (exe, value) in categories.OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (FullscreenPolicy.ParseCategory(value) is not { } category)
                continue;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = new TextBlock
            {
                Text = _appNames.GetValueOrDefault(exe) is { } friendly ? $"{friendly} ({exe})" : exe,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 12, 0),
                ToolTip = exe
            };
            row.Children.Add(name);

            var segments = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var choice in FullscreenPolicy.DefaultTypeOrder)
            {
                var segment = new RadioButton
                {
                    Style = (Style)FindResource("Segment"),
                    GroupName = "AppCategory:" + exe,
                    Content = CategoryLabel(choice),
                    Tag = (exe, choice),
                    IsChecked = choice == category
                };
                segment.Checked += AppCategorySegment_Checked;
                segments.Children.Add(segment);
            }
            var host = new Border { Style = (Style)FindResource("SegmentedHost"), Child = segments };
            Grid.SetColumn(host, 1);
            row.Children.Add(host);

            var remove = new Button
            {
                Style = (Style)FindResource("IconButton"),
                Content = "",
                FontSize = 12,
                Tag = exe,
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = Loc.T("Display.AppRemove")
            };
            System.Windows.Automation.AutomationProperties.SetName(remove, Loc.T("Display.AppRemove") + " " + exe);
            remove.Click += RemoveApp_Click;
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);

            AppCategoryRows.Children.Add(row);
        }
        AppCategoryRows.Visibility = AppCategoryRows.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Noms affichés des applications vues dans la liste des applications ouvertes (cette session).</summary>
    private readonly Dictionary<string, string> _appNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly AppClassifier _classifier = new();

    private void AppCategorySegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: ValueTuple<string, AppCategory> tag })
            return;
        _app.SetAppCategory(tag.Item1, tag.Item2);
    }

    private void RemoveApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string exe })
            return;
        _app.SetAppCategory(exe, null);
        SyncAppCategories();
    }

    /// <summary>Applications ouvertes (fenêtre visible), avec le type détecté automatiquement.</summary>
    private void RunningAppsCombo_DropDownOpened(object? sender, EventArgs e)
    {
        var forced = _app.Config.AppCategories ?? new Dictionary<string, string>();
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        RunningAppsCombo.Items.Clear();
        RunningAppsCombo.Items.Add(AppPickPlaceholder());
        foreach (var app in _classifier.RunningApps())
        {
            if (forced.ContainsKey(app.ExeName))
                continue;
            _appNames[app.ExeName] = app.DisplayName;
            RunningAppsCombo.Items.Add(new ComboBoxItem
            {
                Content = Loc.T("Display.AppRunning", app.DisplayName, CategoryLabel(_classifier.ClassifyAuto(app.ExePath))),
                ToolTip = app.ExePath,
                Tag = app
            });
        }
        if (RunningAppsCombo.Items.Count == 1)
            RunningAppsCombo.Items.Add(new ComboBoxItem { Content = Loc.T("Display.AppNoneRunning"), IsEnabled = false });
        RunningAppsCombo.SelectedIndex = 0;
        _updatingUi = wasUpdating;
        AddAppButton.IsEnabled = false;
    }

    /// <summary>Invite affichée tant qu'aucune application n'est choisie.</summary>
    private static ComboBoxItem AppPickPlaceholder() => new()
    {
        Content = Loc.T("Display.AppPick"),
        IsEnabled = false,
        Visibility = Visibility.Collapsed   // pas dans la liste ouverte, seulement dans le champ
    };

    private void RunningAppsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        AddAppButton.IsEnabled = RunningAppsCombo.SelectedItem is ComboBoxItem { Tag: AppIdentity };

    private void AddApp_Click(object sender, RoutedEventArgs e)
    {
        if (RunningAppsCombo.SelectedItem is not ComboBoxItem { Tag: AppIdentity app })
            return;
        AddApp(app.ExePath);
        RunningAppsCombo.Items.Remove(RunningAppsCombo.SelectedItem);
        RunningAppsCombo.SelectedIndex = 0;
    }

    private void BrowseApp_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = Loc.T("Display.AppBrowseFilter") + " (*.exe)|*.exe",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;
        _appNames[Path.GetFileName(dialog.FileName).ToLowerInvariant()] = AppClassifier.DisplayNameOf(dialog.FileName);
        AddApp(dialog.FileName);
    }

    /// <summary>Ajoute une application avec le type détecté : il ne reste qu'à le corriger.</summary>
    private void AddApp(string exePath)
    {
        _app.SetAppCategory(Path.GetFileName(exePath), _classifier.ClassifyAuto(exePath));
        SyncAppCategories();
    }

    // ----- Ordre des écrans -----

    private void SyncScreenOrder()
    {
        ScreenOrderRows.Children.Clear();
        var order = _app.ScreenOrder();
        var labels = MonitorLabels(order);
        for (int i = 0; i < order.Count; i++)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, i == order.Count - 1 ? 0 : 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var rank = new Border
            {
                Style = (Style)FindResource("Badge"),
                Margin = new Thickness(0, 0, 12, 0),
                MinWidth = 24,   // noms alignés quelle que soit la largeur du chiffre
                Child = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Text = (i + 1).ToString(CultureInfo.CurrentCulture),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("AccentLightBrush")
                }
            };
            row.Children.Add(rank);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = labels[i], TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = order[i].IsPrimary ? $"{order[i].Resolution} · {Loc.T("Display.Primary")}" : order[i].Resolution,
                Style = (Style)FindResource("Caption")
            });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);

            row.Children.Add(OrderButton("", "Display.MoveUp", labels[i], order[i], -1, i > 0, 2));
            row.Children.Add(OrderButton("", "Display.MoveDown", labels[i], order[i], +1, i < order.Count - 1, 3));
            ScreenOrderRows.Children.Add(row);
        }
    }

    private Button OrderButton(string glyph, string tooltipKey, string label, MonitorInfo monitor, int delta, bool enabled, int column)
    {
        var button = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Content = glyph,
            FontSize = 12,
            Tag = (monitor, delta),
            IsEnabled = enabled,
            ToolTip = Loc.T(tooltipKey)
        };
        System.Windows.Automation.AutomationProperties.SetName(button, $"{Loc.T(tooltipKey)} {label}");
        button.Click += MoveScreen_Click;
        Grid.SetColumn(button, column);
        return button;
    }

    private void MoveScreen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: ValueTuple<MonitorInfo, int> tag })
            return;
        var order = _app.ScreenOrder().ToList();
        int from = order.IndexOf(tag.Item1);
        int to = from + tag.Item2;
        if (from < 0 || to < 0 || to >= order.Count)
            return;
        (order[from], order[to]) = (order[to], order[from]);
        _app.SetFullscreenScreenOrder(order);
        SyncScreenOrder();
    }

    // ===== Capture =====

    private void FpsSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetCaptureFps(int.Parse(tag, CultureInfo.InvariantCulture)); // 0 = Auto
        UpdateSummaryTiles();
    }

    private void SyncFpsSegments() =>
        CheckSegment(FpsSegments, _app.Config.CaptureFpsAuto ? "0" : _app.Config.CaptureFps.ToString(CultureInfo.InvariantCulture));

    // ===== Analyse : précision, bandes noires, poids des écrans =====

    private void PrecisionSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetAnalysis(_app.Analysis with { ThumbnailSize = int.Parse(tag, CultureInfo.InvariantCulture) }, saveNow: true);
    }

    private void LetterboxSegment_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        var analysis = _app.Analysis;
        _app.SetAnalysis(analysis with { Letterbox = analysis.Letterbox with { Mode = AnalysisSettings.ParseLetterbox(tag) } },
            saveNow: true);
    }

    /// <summary>Un curseur des bandes noires : appliqué tout de suite, enregistré un peu plus tard.</summary>
    private void AnalysisSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi)
            return;
        var analysis = _app.Analysis;
        var letterbox = analysis.Letterbox;
        int value = (int)Math.Round(e.NewValue);
        if (sender == DarkThresholdSlider)
            letterbox = letterbox with { DarkThreshold = value };
        else if (sender == LineShareSlider)
            letterbox = letterbox with { LineSharePercent = value };
        else if (sender == MaxBarSlider)
            letterbox = letterbox with { MaxBarPercent = value };
        else
            return;
        _app.SetAnalysis(analysis with { Letterbox = letterbox });
    }

    private void MonitorWeightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingUi || sender is not Slider { Tag: MonitorInfo monitor })
            return;
        _app.SetAnalysis(_app.Analysis.WithWeight(monitor, (int)Math.Round(e.NewValue)));
    }

    /// <summary>Contrôles de l'analyse (page Écran) depuis l'analyse en cours.</summary>
    internal void SyncAnalysis()
    {
        var analysis = _app.Analysis;
        var letterbox = analysis.Letterbox;
        var wasUpdating = _updatingUi;
        _updatingUi = true;

        CheckSegment(PrecisionSegments, analysis.ThumbnailSize.ToString(CultureInfo.InvariantCulture));
        CheckSegment(LetterboxSegments, AnalysisSettings.FormatLetterbox(letterbox.Mode));
        LetterboxOptions.IsEnabled = letterbox.Mode != LetterboxMode.Off;
        DarkThresholdSlider.Value = letterbox.DarkThreshold;
        DarkThresholdText.Text = Loc.T("Display.DarkThresholdValue", letterbox.DarkThreshold);
        LineShareSlider.Value = letterbox.LineSharePercent;
        LineShareText.Text = Loc.T("Display.PercentValue", letterbox.LineSharePercent);
        MaxBarSlider.Value = letterbox.MaxBarPercent;
        MaxBarText.Text = Loc.T("Display.PercentValue", letterbox.MaxBarPercent);

        _updatingUi = wasUpdating;
        SyncMonitorWeights();
    }

    /// <summary>Écrans des lignes de poids (reconstruites seulement quand la liste des écrans change).</summary>
    private IReadOnlyList<MonitorInfo>? _weightMonitors;

    /// <summary>
    /// Une ligne de poids par écran, à partir de deux écrans. Seuls les écrans choisis se règlent,
    /// et seulement quand plusieurs le sont : un écran seul donne sa couleur quel que soit son poids.
    /// </summary>
    private void SyncMonitorWeights()
    {
        var monitors = _app.Monitors;
        MonitorWeightsSection.Visibility = monitors.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        var wasUpdating = _updatingUi;
        _updatingUi = true;

        if (!ReferenceEquals(_weightMonitors, monitors))
        {
            _weightMonitors = monitors;
            MonitorWeightRows.Children.Clear();
            var labels = MonitorLabels(monitors);
            for (int i = 0; i < monitors.Count; i++)
            {
                var slider = new Slider
                {
                    Style = (Style)FindResource("ValueSlider"),
                    Width = 200,
                    Minimum = AnalysisSettings.MinWeight,
                    Maximum = AnalysisSettings.MaxWeight,
                    SmallChange = 5,
                    LargeChange = 10,
                    TickFrequency = 5,
                    IsSnapToTickEnabled = true,
                    Tag = monitors[i]
                };
                AutomationProperties.SetName(slider, Loc.T("Display.WeightOf", labels[i]));
                slider.ValueChanged += MonitorWeightSlider_ValueChanged;
                var value = new TextBlock
                {
                    Style = (Style)FindResource("SliderValue"),
                    MinWidth = 72,
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(slider);
                content.Children.Add(value);
                MonitorWeightRows.Children.Add(new SettingCard
                {
                    Header = labels[i],
                    Description = monitors[i].IsPrimary
                        ? $"{monitors[i].Resolution} · {Loc.T("Display.Primary")}"
                        : monitors[i].Resolution,
                    Margin = new Thickness(38, 0, 0, 4),
                    Content = content
                });
            }
        }

        var analysis = _app.Analysis;
        bool several = _app.SelectedMonitors.Count > 1;
        foreach (var card in MonitorWeightRows.Children.OfType<SettingCard>())
        {
            if (card.Content is not StackPanel { Children: [Slider { Tag: MonitorInfo monitor } slider, TextBlock text] })
                continue;
            int weight = analysis.WeightOf(monitor);
            slider.Value = weight;
            text.Text = Loc.T("Display.PercentValue", weight);
            card.IsEnabled = several && _app.SelectedMonitors.Contains(monitor);
        }
        _updatingUi = wasUpdating;
    }

    // ===== Lampe =====

    private static bool IsValidIPv4(string ip) =>
        ip.Count(c => c == '.') == 3 &&
        IPAddress.TryParse(ip, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork;

    /// <summary>Applique l'adresse saisie ; false si elle est invalide (le champ passe en erreur).</summary>
    private bool ApplyIp(string ip, string? model = null)
    {
        ip = ip.Trim();
        if (!IsValidIPv4(ip))
        {
            IpTextBox.Tag = "error";
            IpCard.Description = Loc.T("Device.IpInvalid");
            return false;
        }
        IpTextBox.Tag = null;
        ResetIpHint();

        if (_app.SetDevice(ip, model))
        {
            ResetConnectionHint();

            // Garde la liste des lampes détectées cohérente avec une IP saisie à la main
            _updatingUi = true;
            DevicesList.SelectedItem = DevicesList.Items.OfType<GoveeDevice>().FirstOrDefault(d => d.Ip == ip);
            _updatingUi = false;
        }
        UpdateSummaryTiles();
        return true;
    }

    private void ResetIpHint() =>
        IpCard.Description = Loc.T("Device.IpHint");

    private void ResetConnectionHint()
    {
        ConnectionCard.Description = Loc.T("Device.ConnectionHint");
        TestResultIcon.Visibility = Visibility.Collapsed;
    }

    private void IpTextBox_LostFocus(object sender, RoutedEventArgs e) => ApplyIp(IpTextBox.Text);

    private void IpTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (ApplyIp(IpTextBox.Text))
                Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Escape)
        {
            // Annule la saisie
            IpTextBox.Text = _app.Config.DeviceIp;
            IpTextBox.Tag = null;
            ResetIpHint();
            Keyboard.ClearFocus();
        }
    }

    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        if (!ApplyIp(IpTextBox.Text))
            return;

        SetNetworkBusy(true, TestSpinner);
        TestResultIcon.Visibility = Visibility.Collapsed;
        ConnectionCard.Description = Loc.T("Device.Testing");
        try
        {
            var status = await GoveeClient.QueryStatusAsync(_app.Config.DeviceIp, TimeSpan.FromSeconds(2));
            bool ok = status is not null;
            ConnectionCard.Description = ok
                ? Loc.T("Device.TestOk", Loc.T(status!.IsOn ? "Device.On" : "Device.Off"), status.Brightness)
                : Loc.T("Device.TestNoReply");
            TestResultIcon.Text = ok ? "" : "";
            TestResultIcon.Foreground = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
            TestResultIcon.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            ConnectionCard.Description = Loc.T("Device.TestError", ex.Message);
        }
        finally
        {
            SetNetworkBusy(false, TestSpinner);
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        SetNetworkBusy(true, ScanSpinner);
        ScanStatus.Text = Loc.T("Device.Scanning");
        ScanPlaceholder.Visibility = Visibility.Visible;
        DevicesList.Visibility = Visibility.Collapsed;

        try
        {
            var devices = await GoveeClient.DiscoverAsync(TimeSpan.FromSeconds(3));
            if (devices.Count == 0)
            {
                ScanStatus.Text = Loc.T("Device.ScanNone");
                return;
            }

            ScanPlaceholder.Visibility = Visibility.Collapsed;
            DevicesList.Visibility = Visibility.Visible;
            var current = devices.FirstOrDefault(d => d.Ip == _app.Config.DeviceIp);

            _updatingUi = true;
            DevicesList.ItemsSource = devices;
            DevicesList.SelectedItem = current;
            _updatingUi = false;

            if (current is not null)
                ApplyIp(current.Ip, current.Model);   // mémorise le modèle pour l'affichage
            else if (devices.Count == 1)
                DevicesList.SelectedIndex = 0;         // une seule lampe : sélection directe
        }
        catch (Exception ex)
        {
            ScanStatus.Text = Loc.T("Device.ScanError", ex.Message);
        }
        finally
        {
            SetNetworkBusy(false, ScanSpinner);
        }
    }

    /// <summary>Découverte et test écoutent le même port : une seule opération réseau à la fois.</summary>
    private void SetNetworkBusy(bool busy, Control spinner)
    {
        ScanButton.IsEnabled = !busy;
        TestButton.IsEnabled = !busy;
        spinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DevicesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || DevicesList.SelectedItem is not GoveeDevice device)
            return;
        IpTextBox.Text = device.Ip;
        ApplyIp(device.Ip, device.Model);
    }

    // ===== Paramètres =====

    private void StartupSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        StartupManager.SetEnabled(StartupSwitch.IsChecked == true, _app.Config.StartMinimized);
    }

    private void MinimizedSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.Config.StartMinimized = MinimizedSwitch.IsChecked == true;
        _app.Config.Save();
        if (StartupSwitch.IsChecked == true)
            StartupManager.SetEnabled(true, _app.Config.StartMinimized);
    }

    private void CloseToTraySwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.Config.CloseToTray = CloseToTraySwitch.IsChecked == true;
        _app.Config.Save();
    }

    private void PauseOnLockSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.Config.PauseOnLock = PauseOnLockSwitch.IsChecked == true;
        _app.Config.Save();
    }

    private void LampOnLockScreenSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.Config.LampOnLockScreen = LampOnLockScreenSwitch.IsChecked == true;
        _app.Config.Save();
    }

    private void StaticScreenOffSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.SetStaticScreenOff(StaticScreenOffSwitch.IsChecked == true, _app.Config.StaticScreenOffMinutes);
    }

    private void StaticScreenDelay_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetStaticScreenOff(_app.Config.StaticScreenOff, int.Parse(tag, CultureInfo.InvariantCulture));
    }

    private void FixedIdleOffSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.SetFixedIdleOff(FixedIdleOffSwitch.IsChecked == true, _app.Config.FixedColorIdleMinutes ?? 10);
    }

    private void FixedIdleDelay_Checked(object sender, RoutedEventArgs e)
    {
        if (_updatingUi || sender is not RadioButton { Tag: string tag })
            return;
        _app.SetFixedIdleOff(_app.Config.FixedColorIdleOff == true, int.Parse(tag, CultureInfo.InvariantCulture));
    }

    // ----- Allumage de la lampe -----

    private void LampPowerCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string tag } } combo)
            return;
        if (combo == LampOnStartCombo)
            _app.SetLampOnStart(LampPower.ParseStart(tag));
        else if (combo == LampOnPauseCombo)
            _app.SetLampOnPause(LampPower.ParsePause(tag));
        else if (combo == LampOnExitCombo)
            _app.SetLampOnExit(LampPower.ParseExit(tag));
        else if (combo == ScreensAwayCombo)
            _app.SetScreensAway(ScreenSources.ParseAway(tag));
    }

    private void DetectScreensOffSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (!_updatingUi)
            _app.SetDetectScreensOff(DetectScreensOffSwitch.IsChecked == true);
    }

    /// <summary>Choisit l'élément d'une liste par son Tag (le premier si aucun ne correspond).</summary>
    private void SelectComboTag(ComboBox combo, string tag)
    {
        var wasUpdating = _updatingUi;
        _updatingUi = true;
        combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag)
                             ?? combo.Items.OfType<ComboBoxItem>().First();
        _updatingUi = wasUpdating;
    }

    /// <summary>
    /// Choix de la langue : « Système » d'abord (avec le drapeau de la langue de Windows), puis
    /// chaque langue dans sa propre langue. Le changement s'applique au redémarrage.
    /// </summary>
    private void FillLanguages()
    {
        var system = Loc.Languages.First(l => l.Code == Loc.Resolve(Loc.SystemLanguage));
        LanguageCombo.Items.Add(new LanguageChoice(Loc.SystemLanguage,
            Loc.T("Settings.LanguageSystem", system.NativeName), Flags.For(system.Code)));
        foreach (var (code, name) in Loc.Languages)
            LanguageCombo.Items.Add(new LanguageChoice(code, name, Flags.For(code)));
        LanguageCombo.SelectedItem = LanguageCombo.Items.OfType<LanguageChoice>()
            .FirstOrDefault(c => c.Code == _app.Config.Language) ?? LanguageCombo.Items[0];
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || LanguageCombo.SelectedItem is not LanguageChoice { Code: var code })
            return;
        _app.Config.Language = code;
        _app.Config.Save();
        // Redémarrer n'a d'intérêt que si les textes affichés changent vraiment
        LanguageRestartButton.Visibility = Loc.Resolve(code) != Loc.Language ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LanguageRestart_Click(object sender, RoutedEventArgs e) => _app.Restart();

    /// <summary>Texte dont les parties entre | (« Le |contrôle LAN| doit… ») sont mises en avant.</summary>
    private void SetHighlightedText(TextBlock block, string text)
    {
        block.Inlines.Clear();
        var parts = text.Split('|');
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0)
                continue;
            var run = new System.Windows.Documents.Run(parts[i]);
            if (i % 2 == 1)
                run.Foreground = (Brush)FindResource("TextBrush");
            block.Inlines.Add(run);
        }
    }

    private void OpenConfigFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(AppConfig.ConfigDirectory);
        Process.Start(new ProcessStartInfo(AppConfig.ConfigDirectory) { UseShellExecute = true });
    }

    // ===== Mises à jour de l'application =====

    internal void SyncAppUpdate()
    {
        var updater = _app.Updater;
        string? version = updater.AvailableVersion;
        AppUpdateCard.Description = updater.State switch
        {
            AppUpdateState.Unavailable => Loc.T("AppUpdate.Unavailable"),
            AppUpdateState.Checking => Loc.T("AppUpdate.Checking"),
            AppUpdateState.Downloading => Loc.T("AppUpdate.Downloading", version, updater.Progress),
            AppUpdateState.Ready => Loc.T(_app.Config.AppUpdateAutoInstall ? "AppUpdate.ReadyAuto" : "AppUpdate.Ready", version),
            AppUpdateState.UpToDate => Loc.T("AppUpdate.UpToDate", updater.CurrentVersion, Ago(updater.LastCheckUtc ?? DateTime.UtcNow)),
            AppUpdateState.Error => Loc.T("AppUpdate.Error", updater.Error),
            _ => Loc.T(updater.IsPortable ? "AppUpdate.IdlePortable" : "AppUpdate.Idle", updater.CurrentVersion)
        };

        bool installed = updater.IsInstalled;
        bool busy = updater.State is AppUpdateState.Checking or AppUpdateState.Downloading;
        bool ready = updater.State == AppUpdateState.Ready;
        AppUpdateAutoCheckCard.IsEnabled = installed;
        AppUpdateAutoInstallCard.IsEnabled = installed;
        AppUpdatePrereleaseCard.IsEnabled = installed;
        AppUpdateSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AppUpdateCheckButton.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        AppUpdateCheckButton.IsEnabled = installed && !busy;
        AppUpdateInstallButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;

        SidebarUpdateButton.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        SidebarUpdateButton.Content = Loc.T("AppUpdate.Sidebar", version);
        SidebarUpdateButton.ToolTip = Loc.T("AppUpdate.SidebarTooltip", version);

        string notes = PlainNotes(updater.ReleaseNotes);
        AppUpdateNotesCard.Visibility = ready && notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        AppUpdateNotesTitle.Text = Loc.T("AppUpdate.NotesTitle", version);
        AppUpdateNotesText.Text = notes;
    }

    /// <summary>« à l'instant », « il y a 5 min », « il y a 3 h », « le 21 novembre » (selon la langue).</summary>
    private static string Ago(DateTime utc)
    {
        var elapsed = DateTime.UtcNow - utc;
        if (elapsed < TimeSpan.FromMinutes(1))
            return Loc.T("Ago.Now");
        if (elapsed < TimeSpan.FromHours(1))
            return Loc.T("Ago.Minutes", (int)elapsed.TotalMinutes);
        if (elapsed < TimeSpan.FromDays(1))
            return Loc.T("Ago.Hours", (int)elapsed.TotalHours);
        return Loc.T("Ago.Date", utc.ToLocalTime().ToString(Loc.Culture.DateTimeFormat.MonthDayPattern, Loc.Culture));
    }

    /// <summary>Notes de version (Markdown, en anglais) en texte brut, pour l'aperçu dans les paramètres.</summary>
    private static string PlainNotes(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return "";
        var lines = markdown.Replace("\r", "").Split('\n')
            .Select(l => l.TrimEnd().TrimStart('#', ' ').Replace("**", "").Replace("`", ""))
            // Titre « [2.1.0] - date » (déjà affiché) et liens de référence « [2.1.0]: https://… »
            .Where(l => !l.StartsWith('[') && !l.StartsWith('|') && !l.StartsWith("---", StringComparison.Ordinal))
            .Select(l => l.StartsWith("- ", StringComparison.Ordinal) ? "•  " + l[2..] : l);
        return string.Join("\n", lines).Trim();
    }

    private void AppUpdateCheck_Click(object sender, RoutedEventArgs e) => _ = _app.Updater.CheckAndDownloadAsync();

    private void AppUpdateInstall_Click(object sender, RoutedEventArgs e) => _app.RestartToUpdate();

    private void AppUpdateCheckSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.Config.AppUpdateCheck = AppUpdateCheckSwitch.IsChecked == true;
        _app.Config.Save();
    }

    private void AppUpdateAutoInstallSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.Config.AppUpdateAutoInstall = AppUpdateAutoInstallSwitch.IsChecked == true;
        _app.Config.Save();
        SyncAppUpdate();
    }

    private void AppUpdatePrereleaseSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;
        _app.SetAppUpdatePrerelease(AppUpdatePrereleaseSwitch.IsChecked == true);
    }

    // ===== Zone de notification =====

    /// <summary>La fenêtre est détruite (et sa mémoire rendue) ; l'icône la recrée à la demande.</summary>
    private void HideButton_Click(object sender, RoutedEventArgs e) => _app.HideToTray();

    // ===== État de la synchronisation =====

    /// <summary>Reflète l'état de l'application : statut, écran, couleur en direct.</summary>
    internal void ApplyStatus()
    {
        var status = _app.Status;
        var color = _app.LastColor;
        string monitorName = _app.MonitorsLabel();

        var (brushKey, heroStatus, detail) = status switch
        {
            EngineStatus.Active => ("SuccessBrush", Loc.T("Status.SyncActive"),
                color is not null ? Loc.T("Status.Color", $"#{color.R:X2}{color.G:X2}{color.B:X2}", Math.Round(color.Brightness))
                                  : Loc.T("Status.Waiting")),
            EngineStatus.Fixed => ("SuccessBrush", Loc.T("Status.FixedOn"), FixedStatusDetail()),
            EngineStatus.FixedOff => ("NeutralBrush", Loc.T("Status.FixedOff"),
                Loc.T(_app.Config.FullscreenSingleScreen ? "Status.FixedOffDetail" : "Status.FixedOffDetailAlways")),
            EngineStatus.Paused => ("NeutralBrush", Loc.T("Status.Paused"), Loc.T("Status.PausedDetail")),
            // Couleur fixe : rien n'est capturé, seuls le clavier et la souris comptent
            EngineStatus.Idle => ("NeutralBrush", Loc.T("Status.Idle"),
                Loc.T(_app.UsesFixedColor && _app.Focus is null ? "Status.IdleFixedDetail" : "Status.IdleDetail")),
            EngineStatus.CaptureError => ("DangerBrush", Loc.T("Status.CaptureError"), Loc.T("Status.Retrying")),
            EngineStatus.NoMonitor when _app.ChosenScreensAway =>
                ("WarningBrush", Loc.T("Status.ScreensAway"),
                    Loc.T(_app.KeepsLampWhileAway ? "Status.ScreensAwayKeepDetail" : "Status.ScreensAwayDetail")),
            EngineStatus.NoMonitor => ("WarningBrush", Loc.T("Status.NoMonitor"), Loc.T("Status.NoMonitorDetail")),
            _ => ("WarningBrush", Loc.T("Status.Starting"), " ")
        };

        var statusBrush = (Brush)FindResource(brushKey);
        HeroStatusDot.Fill = statusBrush;
        SidebarStatusDot.Fill = statusBrush;
        HeroStatusText.Text = heroStatus;
        HeroMonitorText.Text = monitorName;
        // Plein écran : la lampe ne suit que l'écran de cette application
        if (_app.Focus is { } focus && status == EngineStatus.Active)
            detail = Loc.T("Status.FullscreenDetail", focus.AppName.Length > 0 ? focus.AppName : Loc.T("Status.FullscreenApp"), detail);
        HeroDetailText.Text = detail;
        string title = _app.StatusTitle(status);
        SidebarStatusText.Text = title;
        SidebarStatusDetail.Text = monitorName;
        SidebarSwatchHost.ToolTip = $"{title} — {monitorName}";

        // Orbe : couleur en direct quand actif, éteint sinon
        bool live = status is EngineStatus.Active or EngineStatus.Fixed && color is not null;
        var display = live ? Color.FromRgb(color!.R, color.G, color.B) : _idleColor;
        _liveBrush.Color = display;
        if (live && _glowBrush.GradientStops[0].Color != display)
        {
            for (int i = 0; i < GlowProfile.Length; i++)
                _glowBrush.GradientStops[i].Color = Color.FromArgb(GlowProfile[i].Alpha, display.R, display.G, display.B);
        }
        OrbGlow.Opacity = live ? 0.65 : 0;
        HeroTintStop.Color = live ? Color.FromArgb(0x38, display.R, display.G, display.B) : Colors.Transparent;
    }

    /// <summary>Couleur fixe affichée : « #FF7A1A · luminosité 80 % » ou « Blanc 2700 K · luminosité 80 % ».</summary>
    private string FixedStatusDetail()
    {
        var fixedColor = _app.FixedColor;
        return fixedColor.Mode == FixedColorMode.White
            ? Loc.T("Status.White", fixedColor.Kelvin, fixedColor.Brightness)
            : Loc.T("Status.Color", fixedColor.Hex, fixedColor.Brightness);
    }

    private void UpdateSummaryTiles()
    {
        TileDeviceText.Text = string.IsNullOrEmpty(_app.Config.DeviceIp)
            ? Loc.T("Home.NoDevice")
            : string.IsNullOrEmpty(_app.Config.DeviceModel)
            ? _app.Config.DeviceIp
            : $"{_app.Config.DeviceModel} · {_app.Config.DeviceIp}";
        TileDisplayText.Text = _app.Monitors.Count == 0 && !_app.UsesFixedColor
            ? Loc.T("Status.NoMonitor")
            : _app.MonitorsLabel(followFocus: false);
        TileCaptureText.Text = _app.Config.CaptureFpsAuto ? Loc.T("Display.Auto") : Loc.T("Home.Fps", _app.Config.CaptureFps);
    }
}
