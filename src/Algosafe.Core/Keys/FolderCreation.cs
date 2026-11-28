using Algosafe.Core.Recovery;
using Algosafe.Core.Services;

namespace Algosafe.Core.Keys;

/// <summary>Résultat de la création d'un dossier : son identifiant, ses clés de récupération et, pour un dossier personnel, le code à recopier.</summary>
public sealed record CreatedFolder(Guid FolderId, string? Service, IReadOnlyList<RecoveryPublicKey> Recovery, string? PersonalCode);

/// <summary>
/// Création d'un dossier racine, commune à l'outil et à l'agent : dossier de service (clés de récupération prises dans la
/// liste des services), dossier personnel (code papier personnel + clé de dernier recours) ou clés données explicitement.
/// </summary>
public static class FolderCreation
{
    /// <summary>Service par défaut : celui dont le compte est membre ou cadre, s'il est unique.</summary>
    public static string? DefaultService(ServiceListRecord list, string sid)
    {
        var mine = list.ServicesOf(sid).ToList();
        return mine.Count == 1 ? mine[0].Name : null;
    }

    public static CreatedFolder Create(string folder, IMemberKeyProtector protector, IdentityStore identities, PinStore pins,
        ServiceDirectory? services, string? service, bool personal, IReadOnlyList<RecoveryPublicKey>? explicitRecovery = null,
        string? ownerName = null, Argon2Parameters? argon2 = null)
    {
        if (FolderJournal.Exists(folder)) throw new InvalidOperationException("Ce dossier est déjà un dossier Algosafe.");
        IReadOnlyList<RecoveryPublicKey> recovery;
        long? listSequence = null;
        string? code = null;
        RecoveryPrivateFile? personalPrivate = null;
        if (personal)
        {
            if (service is not null || explicitRecovery is { Count: > 0 }) throw new ArgumentException("Un dossier personnel n'a ni service ni clé de récupération de cadre.");
            var (pub, priv, c) = PersonalFolder.NewKey(ownerName ?? Environment.UserName, argon2);
            recovery = PersonalFolder.Recovery(pub, services?.Current.LastResort);
            code = c;
            personalPrivate = priv;
        }
        else if (explicitRecovery is { Count: > 0 })
            recovery = explicitRecovery;
        else
        {
            var list = (services ?? throw new ArgumentException("Aucune liste des services : impossible de choisir les clés de récupération.")).Current;
            service ??= DefaultService(list, protector.CurrentUserSid)
                ?? throw new ArgumentException(list.ServicesOf(protector.CurrentUserSid).Any()
                    ? "Vous êtes dans plusieurs services : choisissez le service du dossier."
                    : "Vous n'êtes membre d'aucun service : choisissez le service du dossier.");
            recovery = list.RecoveryFor(service) ?? throw new ArgumentException($"Service inconnu : {service}.");
            service = list.Service(service)!.Name;
            listSequence = list.Sequence;
        }

        using var key = identities.OpenOwn(protector);
        Directory.CreateDirectory(folder);
        var (record, ring) = FolderKeys.Create(protector, key, recovery, service);
        ring.Dispose();
        if (listSequence is not null) record = FolderKeys.WithServiceList(record, listSequence.Value, key);
        var journal = FolderJournal.Create(folder, record);
        pins.Set(record.FolderId, journal.Entries[0].Hash());
        if (personalPrivate is not null) PersonalFolder.SavePrivate(folder, personalPrivate);
        return new CreatedFolder(record.FolderId, service, recovery, code);
    }
}
