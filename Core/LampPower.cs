// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

namespace GoveeScreenV2.Core;

/// <summary>Au démarrage de GoveeScreen.</summary>
public enum LampStartAction
{
    /// <summary>Allumer la lampe et synchroniser (comportement d'origine).</summary>
    TurnOn,
    /// <summary>Synchroniser seulement si la lampe est déjà allumée ; sinon démarrer en pause.</summary>
    IfOn,
    /// <summary>Démarrer en pause, sans toucher à la lampe.</summary>
    Paused
}

/// <summary>Pendant une pause demandée par l'utilisateur (le verrouillage éteint toujours la lampe).</summary>
public enum LampPauseAction
{
    TurnOff,
    /// <summary>La lampe garde la dernière couleur envoyée.</summary>
    Keep
}

/// <summary>À la fermeture de GoveeScreen.</summary>
public enum LampExitAction
{
    TurnOff,
    Keep,
    /// <summary>État lu auprès de la lampe avant que GoveeScreen la pilote.</summary>
    Restore
}

/// <summary>Ce qui est envoyé à la lampe à la fermeture.</summary>
public enum LampExitStep
{
    None,
    TurnOff,
    Restore
}

/// <summary>
/// Allumage et extinction de la lampe au démarrage, en pause et à la fermeture. Les valeurs par
/// défaut redonnent le comportement d'origine : allumée au démarrage, éteinte en pause et à la fermeture.
/// </summary>
public static class LampPower
{
    /// <summary>Délai de réponse de la lampe quand son état est lu (démarrage, autre lampe).</summary>
    public static readonly TimeSpan StatusTimeout = TimeSpan.FromSeconds(1.5);

    public static LampStartAction ParseStart(string? value) => value switch
    {
        "ifon" => LampStartAction.IfOn,
        "paused" => LampStartAction.Paused,
        _ => LampStartAction.TurnOn
    };

    public static string FormatStart(LampStartAction action) => action switch
    {
        LampStartAction.IfOn => "ifon",
        LampStartAction.Paused => "paused",
        _ => "on"
    };

    public static LampPauseAction ParsePause(string? value) =>
        value == "keep" ? LampPauseAction.Keep : LampPauseAction.TurnOff;

    public static string FormatPause(LampPauseAction action) =>
        action == LampPauseAction.Keep ? "keep" : "off";

    public static LampExitAction ParseExit(string? value) => value switch
    {
        "keep" => LampExitAction.Keep,
        "restore" => LampExitAction.Restore,
        _ => LampExitAction.TurnOff
    };

    public static string FormatExit(LampExitAction action) => action switch
    {
        LampExitAction.Keep => "keep",
        LampExitAction.Restore => "restore",
        _ => "off"
    };

    /// <summary>L'état de la lampe doit être lu avant de la piloter (démarrage conditionnel, restauration).</summary>
    public static bool NeedsStatus(LampStartAction start, LampExitAction exit) =>
        start == LampStartAction.IfOn || exit == LampExitAction.Restore;

    /// <summary>
    /// GoveeScreen démarre en pause : à la demande, ou si la lampe a répondu qu'elle était éteinte.
    /// Une lampe qui ne répond pas (<paramref name="status"/> null) est synchronisée comme avant.
    /// </summary>
    public static bool StartsPaused(LampStartAction start, GoveeStatus? status) => start switch
    {
        LampStartAction.Paused => true,
        LampStartAction.IfOn => status is { IsOn: false },
        _ => false
    };

    /// <summary>
    /// Commande de fermeture. Rien si GoveeScreen n'a jamais piloté la lampe (resté en pause depuis
    /// le démarrage). État d'avant inconnu (la lampe n'a pas répondu) : éteinte, comme à l'origine.
    /// </summary>
    public static LampExitStep ExitStep(LampExitAction exit, bool lampControlled, GoveeStatus? before)
    {
        if (!lampControlled)
            return LampExitStep.None;
        return exit switch
        {
            LampExitAction.Keep => LampExitStep.None,
            LampExitAction.Restore => before is null ? LampExitStep.TurnOff : LampExitStep.Restore,
            _ => LampExitStep.TurnOff
        };
    }
}
