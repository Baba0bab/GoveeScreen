using System.IO;
using System.Text.Json;

namespace GoveeScreenV2.Core;

public class AppConfig
{
    private static readonly JsonSerializerOptions SaveOptions = new() { WriteIndented = true };

    public string DeviceIp { get; set; } = "";   // vide au premier lancement : à choisir via la détection automatique
    public string? MonitorDeviceName { get; set; }   // premier écran choisi (versions sans multi-écran)
    /// <summary>Écrans dont la couleur est combinée ; null = config d'avant le multi-écran (MonitorDeviceName).</summary>
    public List<string>? MonitorDeviceNames { get; set; }
    /// <summary>
    /// Écrans choisis par identifiant matériel (MonitorInfo.Id), débranchés compris : ils reviennent
    /// avec leur écran. null = config d'avant les identifiants (MonitorDeviceNames, toujours écrit
    /// pour les versions précédentes, avec les seuls écrans branchés).
    /// </summary>
    public List<string>? MonitorIds { get; set; }
    /// <summary>
    /// Couleur fixe à la place des écrans (exclusifs). MonitorDeviceNames garde alors les écrans
    /// choisis avant elle : on y revient en la décochant, et les versions sans couleur fixe les reprennent.
    /// </summary>
    public bool FixedColorSelected { get; set; }
    /// <summary>Couleur fixe : "off" (lampe éteinte), "color" (FixedColor) ou "white" (FixedColorKelvin).</summary>
    public string FixedColorMode { get; set; } = "off";
    /// <summary>Couleur fixe en "#RRGGBB".</summary>
    public string FixedColor { get; set; } = Core.FixedColor.DefaultHex;
    public int FixedColorKelvin { get; set; } = Core.FixedColor.DefaultKelvin;
    /// <summary>Luminosité de la couleur fixe (1–100 %).</summary>
    public int FixedColorBrightness { get; set; } = Core.FixedColor.DefaultBrightness;
    /// <summary>Couleurs personnelles ("#RRGGBB"), après les couleurs prêtes ; null = aucune.</summary>
    public List<string>? FixedColorCustom { get; set; }
    /// <summary>Plein écran : la lampe ne suit que l'écran de l'application en plein écran.</summary>
    public bool FullscreenSingleScreen { get; set; }
    /// <summary>Plein écran sur un écran non choisi pris en compte aussi.</summary>
    public bool FullscreenAnyScreen { get; set; }
    /// <summary>Plusieurs plein écran : "active" (application active), "type" (type d'application) ou "screen" (ordre des écrans).</summary>
    public string FullscreenPriority { get; set; } = "active";
    /// <summary>Ordre des types pour la priorité "type" : "game", "video", "other".</summary>
    public List<string>? FullscreenTypeOrder { get; set; }
    /// <summary>
    /// Ordre des écrans pour la priorité "screen" (MonitorInfo.Id, ou nom Windows "\\.\DISPLAY2" dans
    /// une config d'avant les identifiants) ; écrans absents à la suite.
    /// </summary>
    public List<string>? FullscreenScreenOrder { get; set; }
    /// <summary>Type forcé par application : nom de l'exe en minuscules ("discord.exe") → "game", "video" ou "other".</summary>
    public Dictionary<string, string>? AppCategories { get; set; }
    /// <summary>
    /// Palier d'intensité des versions d'avant la page Rendu (1=50%, 2=100%, 3=200%, 4=Max) : toujours
    /// écrit (palier le plus proche), et lu tant que BrightnessMultiplier et BrightnessFixed sont absents.
    /// </summary>
    public int BrightnessLevel { get; set; } = 2;
    public bool StartMinimized { get; set; }
    public bool SmoothTransitions { get; set; } = true;
    public string ColorMode { get; set; } = "average"; // "average" (moyenne) ou "dominant" ; valeur inconnue = moyenne

    // ===== Rendu (page Rendu, voir RenderSettings) : valeurs par défaut = rendu d'avant ces réglages =====
    /// <summary>Intensité en % de la luminosité de l'image (10–400) ; null = déduite de BrightnessLevel.</summary>
    public int? BrightnessMultiplier { get; set; }
    /// <summary>Luminosité fixe (à BrightnessMax) ; null = BrightnessLevel 4 (Max).</summary>
    public bool? BrightnessFixed { get; set; }
    public int BrightnessMin { get; set; }
    public int BrightnessMax { get; set; } = 100;
    /// <summary>Sensibilité de la couleur dominante (0–100, 50 = seuils d'origine).</summary>
    public int DominantSensitivity { get; set; } = RenderSettings.DefaultDominantSensitivity;
    public int ColorSaturation { get; set; } = 100;
    public double ColorGamma { get; set; } = 1.0;
    public bool ColorFull { get; set; }
    /// <summary>Intensité de la couleur pleine en % (10–100).</summary>
    public int ColorFullStrength { get; set; } = 100;
    public int WhiteBalanceRed { get; set; } = 100;
    public int WhiteBalanceGreen { get; set; } = 100;
    public int WhiteBalanceBlue { get; set; } = 100;
    /// <summary>Durée du lissage : 95 % de la transition en ce nombre de millisecondes.</summary>
    public int SmoothingMs { get; set; } = RenderSettings.DefaultSmoothingMs;
    /// <summary>Précision des envois (1–10) : écart minimal avant d'envoyer une couleur.</summary>
    public int SendThreshold { get; set; } = RenderSettings.DefaultSendThreshold;

    // ===== Analyse (page Écran, voir AnalysisSettings) : valeurs par défaut = analyse d'avant ces réglages =====
    /// <summary>Bandes noires : "off", "topbottom" (haut et bas) ou "all" (tous les côtés) ; valeur inconnue = haut et bas.</summary>
    public string Letterbox { get; set; } = "topbottom";
    /// <summary>Pixel noir sous cette valeur (sur 255) pour toutes ses composantes.</summary>
    public int LetterboxDarkThreshold { get; set; } = LetterboxSettings.Default.DarkThreshold;
    /// <summary>% de pixels noirs pour qu'une ligne ou une colonne soit une bande.</summary>
    public int LetterboxLineShare { get; set; } = LetterboxSettings.Default.LineSharePercent;
    /// <summary>Taille maximale d'une bande, en % de la hauteur ou de la largeur.</summary>
    public int LetterboxMaxSize { get; set; } = LetterboxSettings.Default.MaxBarPercent;
    /// <summary>Plus grande dimension de la miniature analysée : 80, 160, 320 ou 640.</summary>
    public int AnalysisSize { get; set; } = AnalysisSettings.DefaultThumbnailSize;
    /// <summary>Poids des écrans (MonitorInfo.Id, ou nom Windows d'avant les identifiants → %, 10–100) ; absent = 100.</summary>
    public Dictionary<string, int>? MonitorWeights { get; set; }
    public int CaptureFps { get; set; } = 30;
    public bool CaptureFpsAuto { get; set; } = true;
    public string? DeviceModel { get; set; }   // SKU renvoyé par la découverte (ex. "H6008"), affichage seulement
    public bool CloseToTray { get; set; }      // ✕ masque la fenêtre au lieu de quitter
    public bool PauseOnLock { get; set; }      // pause au verrouillage de la session, reprise au déverrouillage
    public bool LampOnLockScreen { get; set; } // avec PauseOnLock : lampe rallumée quand l'écran de verrouillage s'allume
    public bool StaticScreenOff { get; set; }          // lampe éteinte quand l'écran ne change plus, rallumée au prochain changement
    public int StaticScreenOffMinutes { get; set; } = 10;
    /// <summary>
    /// Couleur fixe : lampe éteinte sans clavier ni souris pendant <see cref="FixedColorIdleMinutes"/>.
    /// Absents (config d'avant ce réglage) : mêmes valeurs que l'écran figé, voir <see cref="ResolveFixedColorIdle"/>.
    /// </summary>
    public bool? FixedColorIdleOff { get; set; }
    public int? FixedColorIdleMinutes { get; set; }

    // ===== Allumage de la lampe (voir LampPower) : valeurs par défaut = comportement d'origine =====
    /// <summary>Au démarrage : "on" (allumer), "ifon" (seulement si elle est allumée) ou "paused".</summary>
    public string LampOnStart { get; set; } = "on";
    /// <summary>Pause manuelle : "off" (éteindre) ou "keep" (garder la couleur).</summary>
    public string LampOnPause { get; set; } = "off";
    /// <summary>À la fermeture : "off" (éteindre), "keep" (laisser telle quelle) ou "restore" (état d'avant).</summary>
    public string LampOnExit { get; set; } = "off";
    /// <summary>
    /// Aucun écran choisi allumé et branché (voir ScreenSources) : "off" (éteindre), "others" (suivre
    /// les autres écrans), "fixed" (couleur fixe) ou "keep" (garder la couleur).
    /// </summary>
    public string ScreensAway { get; set; } = "off";
    /// <summary>Écrans éteints que Windows garde dans le bureau, détectés par DDC/CI (ScreenPowerMonitor).</summary>
    public bool DetectScreensOff { get; set; } = true;

    /// <summary>
    /// L'extinction de la couleur fixe se réglait avec celle de l'écran figé : sans réglage propre,
    /// elle en reprend les valeurs, puis elles sont indépendantes.
    /// </summary>
    public void ResolveFixedColorIdle()
    {
        FixedColorIdleOff ??= StaticScreenOff;
        FixedColorIdleMinutes ??= StaticScreenOffMinutes;
    }
    public bool AppUpdateCheck { get; set; } = true;         // recherche au démarrage puis toutes les 12 h
    public bool AppUpdateAutoInstall { get; set; } = true;   // installation à la fermeture (ou au démarrage suivant)
    public bool AppUpdatePrerelease { get; set; }            // inclure les préversions (bêta)
    /// <summary>Langue de l'interface : "system" (langue d'affichage de Windows) ou un code de <see cref="Loc.Languages"/>.</summary>
    public string Language { get; set; } = Loc.SystemLanguage;

    /// <summary>
    /// Dossier de données distinct (développement, captures d'écran) : la config réelle
    /// n'est pas touchée et une seconde instance peut tourner à côté de la copie installée.
    /// </summary>
    public static string? HomeOverride { get; } =
        Environment.GetEnvironmentVariable("GOVEESCREEN_HOME") is { Length: > 0 } home ? Path.GetFullPath(home) : null;

    public static string ConfigDirectory => HomeOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GoveeScreen");

    private static string ConfigPath => Path.Combine(ConfigDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(ConfigPath)) ?? new AppConfig();

            // Migration depuis la config V1 (~/govee_config.json)
            if (HomeOverride is not null)
                return new AppConfig();
            string v1Path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "govee_config.json");
            if (File.Exists(v1Path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(v1Path));
                var config = new AppConfig();
                if (doc.RootElement.TryGetProperty("brightness_level", out var bl))
                    config.BrightnessLevel = bl.GetInt32();
                if (doc.RootElement.TryGetProperty("start_minimized", out var sm))
                    config.StartMinimized = sm.GetBoolean();
                return config;
            }
        }
        catch
        {
            // Config corrompue → valeurs par défaut
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, SaveOptions));
        }
        catch
        {
            // Sauvegarde non critique
        }
    }
}
