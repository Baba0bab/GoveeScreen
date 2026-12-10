using System.Text;

namespace GoveeScreenV2.Core;

/// <summary>
/// Identifiant matériel d'un écran, stable quand Windows le renumérote (\\.\DISPLAY1, 2…) :
/// modèle + numéro de série de l'EDID, le même sur n'importe quel port ; sans numéro de série,
/// modèle + port (comme Windows pour ses propres réglages d'affichage). Pur, donc testable.
/// </summary>
public static class MonitorIdentity
{
    /// <summary>
    /// Modèle et instance d'un chemin d'écran DisplayConfig
    /// ("\\?\DISPLAY#GSM5B7F#5&amp;2a7e3c1f&amp;0&amp;UID4352#{e6f07b5f-…}" → "GSM5B7F", "5&amp;2a7e3c1f&amp;0&amp;UID4352").
    /// </summary>
    public static (string Model, string Instance)? ParseDevicePath(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
            return null;
        var parts = devicePath.Split('#');
        if (parts.Length < 3 || parts[1].Length == 0 || parts[2].Length == 0)
            return null;
        return (parts[1].ToUpperInvariant(), parts[2].ToUpperInvariant());
    }

    /// <summary>
    /// "GSM5B7F-205NTAB12345" avec un numéro de série, "GSM5B7F@5&amp;2A7E3C1F&amp;0&amp;UID4352" sans ;
    /// null si le chemin est illisible (l'écran garde alors son nom Windows).
    /// </summary>
    public static string? FromDevicePath(string? devicePath, string? serial)
    {
        if (ParseDevicePath(devicePath) is not { } parsed)
            return null;
        var (model, instance) = parsed;
        return string.IsNullOrWhiteSpace(serial) ? $"{model}@{instance}" : $"{model}-{serial.Trim()}";
    }

    /// <summary>
    /// Numéro de série d'un EDID : le descripteur texte (0xFF) s'il existe, sinon le numéro sur
    /// 32 bits s'il n'est pas nul ; null pour un EDID invalide ou sans numéro.
    /// </summary>
    public static string? EdidSerial(byte[]? edid)
    {
        if (edid is null || edid.Length < 128 || edid[0] != 0x00 || edid[7] != 0x00)
            return null;
        for (int i = 1; i < 7; i++)
            if (edid[i] != 0xFF)
                return null;

        // Quatre descripteurs de 18 octets : 00 00 00 FF 00 puis 13 caractères terminés par 0x0A
        for (int d = 54; d <= 108; d += 18)
        {
            if (edid[d] != 0 || edid[d + 1] != 0 || edid[d + 3] != 0xFF)
                continue;
            var text = new StringBuilder();
            for (int i = d + 5; i < d + 18 && edid[i] != 0x0A && edid[i] != 0x00; i++)
                if (edid[i] is >= 0x21 and <= 0x7E)   // ASCII visible : ni espaces, ni séparateurs exotiques
                    text.Append((char)edid[i]);
            if (text.Length > 0)
                return text.ToString();
        }

        uint number = BitConverter.ToUInt32(edid, 12);
        return number != 0 ? number.ToString() : null;
    }
}

/// <summary>
/// Écran désigné dans la config (écrans choisis, poids, ordre du plein écran) : son identifiant
/// (<see cref="MonitorInfo.Id"/>) ou, pour une config d'avant les identifiants, son nom Windows.
/// </summary>
public static class MonitorRefs
{
    /// <summary>Nom Windows ("\\.\DISPLAY2") : référence d'avant les identifiants, ou écran sans identifiant.</summary>
    public static bool IsDeviceName(string entry) => entry.StartsWith(@"\\.\", StringComparison.Ordinal);

    /// <summary>L'entrée désigne cet écran : son identifiant, ou son nom Windows pour une entrée d'avant.</summary>
    public static bool Matches(string entry, MonitorInfo monitor) =>
        string.Equals(entry, monitor.Id, StringComparison.OrdinalIgnoreCase) ||
        IsDeviceName(entry) && string.Equals(entry, monitor.DeviceName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Écran branché que désigne l'entrée (par identifiant d'abord), null s'il est absent.</summary>
    public static MonitorInfo? Find(string entry, IReadOnlyList<MonitorInfo> monitors) =>
        monitors.FirstOrDefault(m => string.Equals(entry, m.Id, StringComparison.OrdinalIgnoreCase))
        ?? monitors.FirstOrDefault(m => Matches(entry, m));

    /// <summary>
    /// Entrées d'avant les identifiants remplacées par l'identifiant de l'écran branché qu'elles
    /// désignent ; les autres (écrans débranchés) sont gardées telles quelles, sans doublon ni vide.
    /// </summary>
    public static List<string> Upgrade(IEnumerable<string?> entries, IReadOnlyList<MonitorInfo> monitors)
    {
        var result = new List<string>();
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;
            string value = IsDeviceName(entry) && Find(entry, monitors) is { } monitor ? monitor.Id : entry;
            if (!result.Contains(value, StringComparer.OrdinalIgnoreCase))
                result.Add(value);
        }
        return result;
    }

    /// <summary>Même chose pour une valeur par écran : celle déjà rangée sous l'identifiant l'emporte.</summary>
    public static Dictionary<string, int> Upgrade(IReadOnlyDictionary<string, int> entries, IReadOnlyList<MonitorInfo> monitors)
    {
        var result = new Dictionary<string, int>();
        foreach (var (key, value) in entries)
            if (!string.IsNullOrWhiteSpace(key) && !IsDeviceName(key))
                result.TryAdd(key, value);
        foreach (var (key, value) in entries)
            if (!string.IsNullOrWhiteSpace(key) && IsDeviceName(key))
                result.TryAdd(Find(key, monitors)?.Id ?? key, value);
        return result;
    }
}
