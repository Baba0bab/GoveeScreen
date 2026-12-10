namespace GoveeScreenV2.Core;

/// <summary>Type d'application, pour départager plusieurs applications en plein écran.</summary>
public enum AppCategory
{
    Game,
    Video,
    Other
}

/// <summary>Règle qui choisit l'écran suivi quand plusieurs applications sont en plein écran.</summary>
public enum FullscreenPriority
{
    /// <summary>L'application utilisée en dernier (premier plan).</summary>
    ActiveApp,
    /// <summary>Selon le type d'application (ex. Jeu, puis Vidéo, puis Autre), puis l'application active.</summary>
    AppType,
    /// <summary>Selon un ordre fixe des écrans.</summary>
    ScreenOrder
}

/// <summary>
/// Réglages du plein écran. Enabled : la lampe ne suit que l'écran de l'application en plein
/// écran ; AnyScreen : un plein écran sur un écran non choisi compte aussi. ScreenOrder : identifiants
/// des écrans (<see cref="MonitorInfo.Id"/>) pour la priorité « ordre des écrans ».
/// </summary>
public sealed record FullscreenPolicy(
    bool Enabled,
    bool AnyScreen,
    FullscreenPriority Priority,
    IReadOnlyList<AppCategory> TypeOrder,
    IReadOnlyList<string> ScreenOrder,
    IReadOnlyDictionary<string, AppCategory> AppCategories)
{
    public static readonly IReadOnlyList<AppCategory> DefaultTypeOrder = new[] { AppCategory.Game, AppCategory.Video, AppCategory.Other };

    public static readonly FullscreenPolicy Disabled = new(false, false, FullscreenPriority.ActiveApp, DefaultTypeOrder,
        Array.Empty<string>(), new Dictionary<string, AppCategory>());

    // ===== Valeurs de config.json =====

    public static FullscreenPriority ParsePriority(string? value) => value switch
    {
        "type" => FullscreenPriority.AppType,
        "screen" => FullscreenPriority.ScreenOrder,
        _ => FullscreenPriority.ActiveApp
    };

    public static string FormatPriority(FullscreenPriority priority) => priority switch
    {
        FullscreenPriority.AppType => "type",
        FullscreenPriority.ScreenOrder => "screen",
        _ => "active"
    };

    public static AppCategory? ParseCategory(string? value) => value switch
    {
        "game" => AppCategory.Game,
        "video" => AppCategory.Video,
        "other" => AppCategory.Other,
        _ => null
    };

    public static string FormatCategory(AppCategory category) => category switch
    {
        AppCategory.Game => "game",
        AppCategory.Video => "video",
        _ => "other"
    };

    /// <summary>Ordre des types lu depuis la config : types inconnus ignorés, types manquants ajoutés à la fin.</summary>
    public static IReadOnlyList<AppCategory> ParseTypeOrder(IEnumerable<string>? values)
    {
        var order = new List<AppCategory>();
        foreach (var value in values ?? Array.Empty<string>())
            if (ParseCategory(value) is { } category && !order.Contains(category))
                order.Add(category);
        foreach (var category in DefaultTypeOrder)
            if (!order.Contains(category))
                order.Add(category);
        return order;
    }
}

/// <summary>Application en plein écran sur un écran, candidate pour la lampe.</summary>
/// <param name="Screen">Identifiant de l'écran (<see cref="MonitorInfo.Id"/>).</param>
/// <param name="ScreenIndex">Rang de l'écran dans la liste des écrans (départage final).</param>
/// <param name="LastActive">Dernier passage au premier plan (horloge croissante), 0 = jamais vu au premier plan.</param>
/// <param name="ZOrder">Rang d'affichage de la fenêtre, 1 = la plus haute.</param>
public readonly record struct FullscreenCandidate(
    string Screen, IntPtr Window, int ScreenIndex, long LastActive, int ZOrder, AppCategory Category);

/// <summary>Choix de l'application en plein écran que suit la lampe. Pur, donc testable.</summary>
public static class FullscreenFocus
{
    /// <summary>Candidat retenu selon la règle de priorité, null s'il n'y en a aucun.</summary>
    public static FullscreenCandidate? Choose(IReadOnlyList<FullscreenCandidate> candidates, FullscreenPolicy policy)
    {
        if (candidates.Count == 0)
            return null;
        var best = candidates[0];
        for (int i = 1; i < candidates.Count; i++)
            if (Compare(candidates[i], best, policy) < 0)
                best = candidates[i];
        return best;
    }

    /// <summary>Négatif si <paramref name="a"/> passe avant <paramref name="b"/>.</summary>
    private static int Compare(FullscreenCandidate a, FullscreenCandidate b, FullscreenPolicy policy)
    {
        int byRule = policy.Priority switch
        {
            FullscreenPriority.AppType => TypeRank(a, policy).CompareTo(TypeRank(b, policy)),
            FullscreenPriority.ScreenOrder => ScreenRank(a, policy).CompareTo(ScreenRank(b, policy)),
            _ => 0
        };
        if (byRule != 0)
            return byRule;

        // Application active : la plus récemment utilisée, puis la plus haute à l'écran
        int byActivity = b.LastActive.CompareTo(a.LastActive);
        if (byActivity != 0)
            return byActivity;
        int byZOrder = a.ZOrder.CompareTo(b.ZOrder);
        return byZOrder != 0 ? byZOrder : a.ScreenIndex.CompareTo(b.ScreenIndex);
    }

    private static int TypeRank(FullscreenCandidate candidate, FullscreenPolicy policy)
    {
        int rank = IndexOf(policy.TypeOrder, candidate.Category);
        return rank < 0 ? policy.TypeOrder.Count : rank;
    }

    /// <summary>Écrans absents de l'ordre choisi : après les autres, dans l'ordre de la liste des écrans.</summary>
    private static int ScreenRank(FullscreenCandidate candidate, FullscreenPolicy policy)
    {
        for (int i = 0; i < policy.ScreenOrder.Count; i++)
            if (string.Equals(policy.ScreenOrder[i], candidate.Screen, StringComparison.OrdinalIgnoreCase))
                return i;
        return policy.ScreenOrder.Count + candidate.ScreenIndex;
    }

    private static int IndexOf<T>(IReadOnlyList<T> list, T value)
    {
        for (int i = 0; i < list.Count; i++)
            if (EqualityComparer<T>.Default.Equals(list[i], value))
                return i;
        return -1;
    }
}
