using Algosafe.Core.Fleet;
using Algosafe.Core.Licensing;
using Algosafe.Core.Sync;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Licence de ce poste et place dans son nombre de postes. Sans licence (ou licence expirée), Algosafe pour Windows reste
/// complet : rien n'est bloqué, sauf si le parc suivi exige une licence (0.30.0) : sans elle, lecture seule. Avec une licence valide qui prévoit un nombre de postes, un nouveau poste au-delà de ce
/// nombre passe en lecture seule dans tous les dossiers (<see cref="SecureFolder.WriteBlocked"/>).
/// </summary>
internal static class LicenceService
{
    public static (LicenceStatus Licence, SeatStatus Seats) Last { get; private set; } = (LicenceStatus.None, SeatStatus.Unlimited);

    /// <summary>Dernier blocage, gardé sur le poste : il s'applique dès le démarrage, même partage injoignable.</summary>
    private static string BlockFile => Path.Combine(Licences.LocalFolder, "lecture-seule.txt");

    /// <summary>Remet le dernier blocage connu (au démarrage de l'agent, avant toute synchronisation).</summary>
    public static void Restore()
    {
        if (SecureFolder.WriteBlocked is not null) return;
        try { if (File.Exists(BlockFile)) SecureFolder.WriteBlocked = File.ReadAllText(BlockFile).Trim() is { Length: > 0 } why ? why : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Où chercher : dossier local, dossiers de la liste des services et du parc, dossiers parents des partages.</summary>
    public static List<string?> Places(AgentConfig c, FleetDirectory? fleet)
    {
        static string? Dir(string? file) => string.IsNullOrEmpty(file) ? null : Path.GetDirectoryName(file);
        var places = new List<string?> { Dir(c.Services), Dir(c.LastServices), Dir(c.Fleet), Dir(c.LastFleet) };
        places.AddRange(FleetService.Parents(c, fleet));
        return places;
    }

    /// <summary>
    /// Dossier partagé où déposer la licence de l'établissement pour que tous les postes la trouvent : celui des réglages
    /// du parc, sinon celui de la liste des services, sinon le dossier parent du premier partage relié. Null : aucun.
    /// </summary>
    public static string? SharedFolder(AgentConfig c)
    {
        foreach (var file in new[] { c.Fleet, c.LastFleet, c.Services, c.LastServices })
            if (!string.IsNullOrEmpty(file) && Path.GetDirectoryName(file) is { Length: > 0 } dir && Directory.Exists(dir)) return dir;
        FleetDirectory? fleet = null;
        try { fleet = FleetService.Load(c); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
        return FleetService.Parents(c, fleet).FirstOrDefault(Directory.Exists);
    }

    /// <summary>Un parc est suivi, mais le dossier de ses réglages ne répond pas (différent d'un parc supprimé ou jamais suivi).</summary>
    private static bool FleetUnreachable(AgentConfig c) =>
        FleetService.PathFor(c) is { } path && Path.GetDirectoryName(path) is { Length: > 0 } dir && !Directory.Exists(dir);

    public static (LicenceStatus Licence, SeatStatus Seats) Check(AgentConfig c, FleetDirectory? fleet, Action<string>? log = null)
    {
        LicenceStatus licence;
        var required = fleet?.Current.RequiredLicence;
        SeatStatus seats = SeatStatus.Unlimited;
        try
        {
            licence = Licences.Find(EditorKeys.Pinned, LicenceTerms.Windows, DateOnly.FromDateTime(DateTime.Today), Places(c, fleet), required);
            Licences.KeepLocalCopy(licence); // licence de l'établissement trouvée sur le partage : reconnue aussi hors réseau
            if (licence.Valid)
                seats = Seats.Check(licence.Terms, Presence.IdFor(FleetService.CurrentSid(c), Environment.MachineName),
                    FleetService.Parents(c, fleet), DateTimeOffset.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return Last; // partage injoignable : on garde le dernier état connu (et le blocage éventuel)
        }
        // Parc suivi mais illisible pour l'instant (partage injoignable), ou postes impossibles à compter : un blocage déjà
        // décidé reste, couper le réseau ne le lève pas.
        if (SecureFolder.WriteBlocked is not null && (!seats.Known || (fleet is null && FleetUnreachable(c)))) return Last = (licence, seats);
        var blocked = required is not null && !(licence.Valid && licence.Terms!.IsFor(required))
            ? T($"Votre parc exige une licence « {required} » valide, introuvable sur ce poste ({licence.Problem ?? T("autre titulaire", "other licensee")}) : ce poste est en lecture seule. Prévenez votre installateur.",
                $"Your fleet requires a valid \"{required}\" licence, not found on this device ({licence.Problem ?? "other licensee"}): this device is read-only. Tell your installer.")
            : seats.Blocked
            ? T($"Le nombre de postes de la licence ({seats.Allowed}) est atteint : ce poste est en lecture seule. Demandez à votre installateur de libérer une place ou d'étendre la licence.",
                $"The licence's number of seats ({seats.Allowed}) has been reached: this device is read-only. Ask your installer to free a seat or extend the licence.")
            : null;
        if (blocked != SecureFolder.WriteBlocked)
            log?.Invoke(blocked is null ? "[Licence] Écriture permise sur ce poste." : "[Licence] " + blocked);
        SecureFolder.WriteBlocked = blocked;
        try
        {
            if (blocked is null) File.Delete(BlockFile);
            else { Directory.CreateDirectory(Licences.LocalFolder); File.WriteAllText(BlockFile, blocked); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Last = (licence, seats);
    }
}
