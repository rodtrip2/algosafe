using System.Text;
using System.Text.Json;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Licensing;

/// <summary>
/// Demande de licence (0.34.0) : remplie dans Algosafe (Réglages, Licence) ou sur la page « Licence » du site, envoyée à
/// l'éditeur par un e-mail préparé dans la messagerie de la personne (rien ne passe par un serveur). L'e-mail contient
/// un résumé lisible et un bloc entre deux lignes de repère (<see cref="Begin"/>, <see cref="End"/>) : JSON en base64url,
/// que l'éditeur colle dans la section « Demandes » de sa page de signature. Accepter préremplit la licence à signer.
/// <para>
/// Rien n'est signé ici : une demande n'accorde aucun droit, l'éditeur la relit avant d'émettre la licence. Le même bloc
/// est produit par site/site.js et lu par outils/page-signature/app.js : garder les trois alignés.
/// </para>
/// </summary>
public sealed record LicenceRequest(
    string Id,
    DateOnly Date,
    string Licensee,
    string Contact,
    string Email,
    string Status,
    int Seats,
    bool Windows,
    bool Android,
    string Kind,
    string Message,
    string Source)
{
    public const int Format = 1;
    public const string Type = "algosafe-demande-licence";
    public const string Begin = "-----DEBUT DEMANDE DE LICENCE ALGOSAFE-----";
    public const string End = "-----FIN DEMANDE DE LICENCE ALGOSAFE-----";
    public const string Address = "support@algosafe.fr";

    /// <summary>Statuts proposés (valeur enregistrée, libellé français, libellé anglais).</summary>
    public static readonly IReadOnlyList<(string Value, string Fr, string En)> Statuses =
    [
        ("particulier", "Particulier", "Individual"),
        ("entreprise", "Entreprise", "Company"),
        ("organisme-public", "Organisme public", "Public body"),
        ("association", "Association ou ONG", "Non-profit or NGO"),
        ("autre", "Autre", "Other"),
    ];

    public const int MaxName = 120, MaxEmail = 120, MaxMessage = 2000, MaxSeats = 100_000;

    /// <summary>Nouvelle demande, champs nettoyés et vérifiés.</summary>
    public static LicenceRequest Create(string licensee, string contact, string email, string status, int seats,
        bool windows, bool android, string kind, string message, string source, DateOnly today)
    {
        var r = new LicenceRequest(Guid.NewGuid().ToString(), today, licensee.Trim(), contact.Trim(), email.Trim(), status,
            seats, windows, android, kind, message.Trim(), source.Trim());
        r.Validate();
        return r;
    }

    /// <summary>Lève <see cref="ArgumentException"/> (message pour l'utilisateur) si un champ ne convient pas.</summary>
    public void Validate()
    {
        if (Licensee.Length == 0) throw new ArgumentException(T("Indiquez le titulaire de la licence (vous, ou votre organisation).", "Enter the licensee (you, or your organisation)."));
        if (Licensee.Length > MaxName || Contact.Length > MaxName) throw new ArgumentException(T($"Nom trop long ({MaxName} caractères au plus).", $"Name too long ({MaxName} characters at most)."));
        if (Email.Length == 0 || Email.Length > MaxEmail || !Email.Contains('@') || Email.Any(char.IsWhiteSpace))
            throw new ArgumentException(T("Indiquez une adresse e-mail valide pour recevoir la licence.", "Enter a valid email address to receive the licence."));
        if (Statuses.All(x => x.Value != Status)) throw new ArgumentException(T("Choisissez un statut.", "Choose a status."));
        if (Seats < 1 || Seats > MaxSeats) throw new ArgumentException(T("Nombre de postes invalide.", "Invalid number of devices."));
        if (!Windows && !Android) throw new ArgumentException(T("Cochez au moins une application.", "Tick at least one application."));
        if (Kind is not (LicenceTerms.Free or LicenceTerms.Paid)) throw new ArgumentException(T("Type de licence inconnu.", "Unknown licence type."));
        if (Message.Length > MaxMessage) throw new ArgumentException(T($"Message trop long ({MaxMessage} caractères au plus).", $"Message too long ({MaxMessage} characters at most)."));
    }

    public static string StatusLabel(string status) =>
        Statuses.FirstOrDefault(x => x.Value == status) is { Value: not null } s ? T(s.Fr, s.En) : status;

    public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
    {
        ["format"] = Format,
        ["type"] = Type,
        ["id"] = Id,
        ["date"] = Date.ToString("yyyy-MM-dd"),
        ["licensee"] = Licensee,
        ["contact"] = Contact,
        ["email"] = Email,
        ["status"] = Status,
        ["seats"] = Seats,
        ["windows"] = Windows,
        ["android"] = Android,
        ["kind"] = Kind,
        ["message"] = Message,
        ["source"] = Source,
    });

    /// <summary>Bloc à coller dans la page de signature : repères + base64url coupé en lignes de 64 caractères.</summary>
    public string ToBlock()
    {
        var b64 = Updates.Base64Url.Encode(ToJson());
        var sb = new StringBuilder().AppendLine(Begin);
        for (var i = 0; i < b64.Length; i += 64) sb.AppendLine(b64.Substring(i, Math.Min(64, b64.Length - i)));
        return sb.Append(End).ToString();
    }

    /// <summary>Texte de l'e-mail : résumé lisible (en français, l'éditeur le lit) puis le bloc.</summary>
    public string EmailBody() => string.Join("\n",
        "Titulaire : " + Licensee,
        "Contact : " + Contact,
        "E-mail : " + Email,
        "Statut : " + (Statuses.FirstOrDefault(x => x.Value == Status) is { Value: not null } s ? s.Fr : Status),
        "Postes et téléphones : " + Seats,
        "Applications : " + string.Join(", ", new[] { Windows ? "Windows" : null, Android ? "Android" : null }.Where(a => a is not null)),
        "Type : " + Kind,
        "Envoyée depuis : " + Source,
        "",
        Message,
        "",
        "(Bloc à coller dans la page de signature, section « Demandes ». Merci de ne pas le modifier.)",
        ToBlock());

    public string EmailSubject() => "Demande de licence Algosafe — " + Licensee;

    /// <summary>Lien mailto: vers l'éditeur, prêt à ouvrir la messagerie.</summary>
    public string MailtoUri(string to = Address) =>
        $"mailto:{to}?subject={Uri.EscapeDataString(EmailSubject())}&body={Uri.EscapeDataString(EmailBody().Replace("\n", "\r\n"))}";

    /// <summary>Retrouve la demande dans un texte collé (e-mail entier, coupures de lignes et chevrons de citation tolérés).</summary>
    public static LicenceRequest FromText(string text)
    {
        var start = text.IndexOf(Begin, StringComparison.Ordinal);
        var stop = start < 0 ? -1 : text.IndexOf(End, start + Begin.Length, StringComparison.Ordinal);
        if (start < 0 || stop < 0) throw new InvalidDataException(T("Aucune demande de licence Algosafe dans ce texte.", "No Algosafe licence request in this text."));
        var b64 = new string(text[(start + Begin.Length)..stop].Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        try { return Parse(Updates.Base64Url.Decode(b64)); }
        catch (FormatException ex) { throw new InvalidDataException(T("Demande de licence illisible.", "Unreadable licence request."), ex); }
    }

    public static LicenceRequest Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json.ToArray());
            var r = doc.RootElement;
            if (r.GetProperty("type").GetString() != Type) throw new InvalidDataException(T("Ce n'est pas une demande de licence Algosafe.", "This is not an Algosafe licence request."));
            if (r.GetProperty("format").GetInt32() != Format) throw new InvalidDataException(T("Demande de licence : format inconnu.", "Licence request: unknown format."));
            string S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var request = new LicenceRequest(S("id"), DateOnly.ParseExact(S("date"), "yyyy-MM-dd"), S("licensee"), S("contact"), S("email"),
                S("status"), r.GetProperty("seats").GetInt32(), r.GetProperty("windows").GetBoolean(), r.GetProperty("android").GetBoolean(),
                S("kind"), S("message"), S("source"));
            request.Validate();
            return request;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException(T("Demande de licence illisible : ", "Unreadable licence request: ") + ex.Message, ex);
        }
    }
}
