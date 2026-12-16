using System.Text.Json;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Recovery;

/// <summary>
/// Essais des codes de récupération (0.50.0) : un code papier faux ou une clé USB perdue ne se découvre sinon que le
/// jour où l'on en a besoin. Retient, sur ce poste, quand chaque code a été essayé avec succès, et quand rappeler de le faire.
/// Aucun secret n'est enregistré : seulement des identifiants de clé et des dates.
/// </summary>
public sealed class CodeChecks
{
    /// <summary>Un essai réussi est considéré comme valable un an.</summary>
    public static readonly TimeSpan ValidFor = TimeSpan.FromDays(365);
    /// <summary>Premier rappel un mois après la première utilisation, puis au plus une fois par semaine.</summary>
    public static readonly TimeSpan FirstReminderAfter = TimeSpan.FromDays(30), ReminderEvery = TimeSpan.FromDays(7);

    public DateTimeOffset? FirstSeen { get; set; }
    public DateTimeOffset? LastReminder { get; set; }
    /// <summary>Identifiant du code (empreinte de la clé, dossier personnel, identité) → dernier essai réussi.</summary>
    public Dictionary<string, DateTimeOffset> Tested { get; set; } = [];

    public static string DefaultPath(string appData) => Path.Combine(appData, "essais-codes.json");

    public static CodeChecks Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<CodeChecks>(File.ReadAllText(path), Json.Options) ?? new() : new(); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json.Options));
        File.Move(tmp, path, overwrite: true);
    }

    public void Succeeded(string id, DateTimeOffset now) => Tested[id] = now;

    /// <summary>Codes (parmi <paramref name="ids"/>) jamais essayés ou essayés il y a plus d'un an.</summary>
    public IReadOnlyList<string> Due(IEnumerable<string> ids, DateTimeOffset now) =>
        ids.Where(id => !Tested.TryGetValue(id, out var at) || now - at >= ValidFor).ToList();

    /// <summary>
    /// Faut-il rappeler maintenant ? Oui si un des codes est à essayer, un mois au moins après la première utilisation,
    /// et pas plus d'une fois par semaine. Note le rappel s'il a lieu.
    /// </summary>
    public bool RemindNow(IEnumerable<string> ids, DateTimeOffset now)
    {
        FirstSeen ??= now;
        if (now - FirstSeen.Value < FirstReminderAfter) return false;
        if (LastReminder is { } last && now - last < ReminderEvery) return false;
        if (Due(ids, now).Count == 0) return false;
        LastReminder = now;
        return true;
    }

    /// <summary>Essaie le code d'une clé de récupération (ou d'un dossier personnel). Lève une exception si le code est faux.</summary>
    public static void TestRecoveryKey(RecoveryPrivateFile file, string code)
    {
        if (string.IsNullOrWhiteSpace(code)) throw new ArgumentException(T("Saisissez le code papier.", "Enter the paper code."));
        using var key = RecoveryKeys.Open(file, code);
    }

    /// <summary>Identifiant stable d'une clé de récupération pour les essais (empreinte de sa clé publique).</summary>
    public static string IdOf(RecoveryPrivateFile file) =>
        "recuperation:" + Convert.ToHexString(new RecoveryPublicKey(file.Label, file.PublicKey).Fingerprint)[..32];
}
