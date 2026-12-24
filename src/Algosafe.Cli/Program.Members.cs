using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Backup;
using Algosafe.Core.Files;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Cli;

// Membres et invitations : ajout, invitation, réponse, fin d'accès, retrait, transfert de propriété.
public static partial class Program
{
    private static int AddMember(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var sid = a.Require("sid");
        var role = ParseRole(a.Require("role"));
        var protector = Protector(a, folder);
        var identities = Identities(a, folder);
        var member = identities.Find(sid) ?? throw new InvalidOperationException(T($"{sid} n'a pas encore de clé de signature dans l'annuaire.", $"{sid} has no signing key in the directory yet."));
        if (a.Option("empreinte") is { } spoken && !FolderAccess.FingerprintMatches(member.PublicKey, spoken))
            throw new UnauthorizedAccessException(T($"L'empreinte de {sid} dans l'annuaire est {Fingerprint(member.PublicKey)} : elle ne correspond pas. Ne l'ajoutez pas.", $"The fingerprint of {sid} in the directory is {Fingerprint(member.PublicKey)}: it does not match. Do not add this person."));
        var journal = LoadJournal(folder);
        if (journal.Current.Service is not null && DomainRuleOf(a, folder) is { } rule && !rule.Allows(sid))
            throw new UnauthorizedAccessException(T($"La liste des services n'autorise que les comptes du domaine {rule.DomainSid} : {sid} n'en fait pas partie.",
                $"The department list only allows accounts of the {rule.DomainSid} domain: {sid} is not one of them."));
        using var key = identities.OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var until = a.Option("jusqu-au") is { } d ? EndOfDay(d) : (DateTimeOffset?)null;
        if (journal.Current.Member(sid) is not null)
        {
            // Déjà membre : changement de rôle, avec une nouvelle version de clé s'il perd le droit d'écrire (revue du 12/12, E1).
            var (changed, newRing) = FolderKeys.ChangeRole(journal.Current, ring, sid, role, protector, key);
            newRing?.Dispose();
            journal.Append(changed);
        }
        else journal.Append(FolderKeys.AddMember(journal.Current, ring, sid, role, member.PublicKey, protector, key, until));
        Console.WriteLine(T($"{sid} : {role.ToDisplay()}{(until is { } u ? $" jusqu'au {u.LocalDateTime:dd/MM/yyyy}" : "")}. Empreinte de sa clé : {Fingerprint(member.PublicKey)}",
            $"{sid}: {role.ToDisplay()}{(until is { } u2 ? $" until {u2.LocalDateTime:yyyy-MM-dd}" : "")}. Fingerprint of their key: {Fingerprint(member.PublicKey)}"));
        return 0;
    }

    /// <summary>Invitations envoyées depuis ce poste : même dossier que l'agent, qui accepte aussi les réponses déposées.</summary>
    private static Algosafe.Core.Invitations.PendingInvitations PendingStore()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(T("Invitations : Windows seulement.", "Invitations: Windows only."));
        var protection = new WindowsAccountKeyProtection();
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "invitations"), b => OperatingSystem.IsWindows() ? protection.Protect(b) : throw new PlatformNotSupportedException(), protection.Unprotect);
    }

    private static FolderAccess FolderAccessFor(Args a, string folder)
    {
        var journal = LoadJournal(folder);
        return new FolderAccess(() => LoadJournal(folder), Protector(a, folder), Identities(a, folder))
        {
            DomainRule = journal.Current.Service is null ? null : DomainRuleOf(a, folder),
        };
    }

    private static int Invite(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var person = a.Require("personne");
        var role = ParseRole(a.Require("role"));
        var output = a.Require("fichier");
        var access = FolderAccessFor(a, folder);
        var me = (OperatingSystem.IsWindows() ? PcIdentity.OwnPublic?.Name : null) ?? $"{Environment.UserDomainName}\\{Environment.UserName}";
        var (invitation, code) = access.Invite(me, role, Path.GetFileName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)), a.Option("lieu"), DateTimeOffset.UtcNow);
        PendingStore().Save(invitation, person, code);
        File.WriteAllBytes(output, invitation.ToJson());
        Console.WriteLine(T($"Invitation enregistrée dans {output}, valable jusqu'au {invitation.Expires.LocalDateTime:dd/MM/yyyy HH:mm}.", $"Invitation saved to {output}, valid until {invitation.Expires.LocalDateTime:yyyy-MM-dd HH:mm}."));
        Console.WriteLine(T($"Code à donner par un autre canal (SMS, appel) : {code}", $"Code to give through another channel (text message, call): {code}"));
        return 0;
    }

    private static int AcceptAnswer(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var response = Algosafe.Core.Invitations.InvitationResponse.FromJson(Algosafe.Core.Files.ShareLimits.ReadAllBytes(a.Require("fichier"), Algosafe.Core.Files.ShareLimits.IdentityRecord + 16 * 1024));
        var store = PendingStore();
        var pending = store.Find(response.InvitationId, DateTimeOffset.UtcNow)
            ?? throw new InvalidOperationException(T("Aucune invitation en attente sur ce poste ne correspond à cette réponse.", "No invitation waiting on this PC matches this answer."));
        FolderAccessFor(a, folder).AcceptInvitation(pending.Invitation, pending.Code, response, DateTimeOffset.UtcNow);
        store.Remove(pending.Invitation.Id);
        Console.WriteLine(T($"{response.Identity.Name} ({response.Identity.Sid}) ajouté(e) : {pending.Invitation.Role.ToDisplay()}.", $"{response.Identity.Name} ({response.Identity.Sid}) added: {pending.Invitation.Role.ToDisplay()}."));
        return 0;
    }

    private static int OpenInvitation(Args a)
    {
        var invitation = Algosafe.Core.Invitations.Invitation.FromJson(Algosafe.Core.Files.ShareLimits.ReadAllBytes(a.Require("fichier"), 64 * 1024));
        var code = a.Require("code");
        var opened = Algosafe.Core.Invitations.InvitationRules.Open(invitation, code, DateTimeOffset.UtcNow);
        var own = (OperatingSystem.IsWindows() ? PcIdentity.OwnPublic : null) ?? throw new InvalidOperationException(T("Ce poste n'a pas d'identité sans domaine : « algosafe identite sans-domaine creer --nom <nom> » d'abord.", "This PC has no no-domain identity: run \"algosafe identite sans-domaine creer --nom <name>\" first."));
        var pins = PinStore.Default();
        if (pins.Get(invitation.FolderId) is { } pinned && !pinned.AsSpan().SequenceEqual(invitation.GenesisHash))
            throw new UnauthorizedAccessException(T("Ce poste connaît déjà ce dossier avec une autre empreinte : invitation refusée.", "This PC already knows this folder with another fingerprint: invitation refused."));
        pins.Set(invitation.FolderId, invitation.GenesisHash);
        Console.WriteLine(T($"{invitation.InviterName} (empreinte {Fingerprint(invitation.InviterSigningKey)}) vous invite au dossier « {opened.FolderName} » : {invitation.Role.ToDisplay()}.",
            $"{invitation.InviterName} (fingerprint {Fingerprint(invitation.InviterSigningKey)}) invites you to the \"{opened.FolderName}\" folder: {invitation.Role.ToDisplay()}."));
        if (opened.Location is { } l) Console.WriteLine(T($"Stockage : {l}", $"Storage: {l}"));
        var answer = Algosafe.Core.Invitations.InvitationRules.Respond(invitation, code, own, DateTimeOffset.UtcNow).ToJson();
        if (a.Option("deposer") is { } shared)
        {
            if (!FolderJournal.Exists(shared) || !FolderJournal.Load(shared).Entries[0].Hash().AsSpan().SequenceEqual(invitation.GenesisHash))
                throw new UnauthorizedAccessException(T("Ce dossier n'est pas celui de l'invitation.", "This folder is not the one of the invitation."));
            var target = Algosafe.Core.Invitations.InvitationRules.ResponsePath(shared, invitation.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Algosafe.Core.Files.AtomicFile.Write(target, answer);
            Console.WriteLine(T($"Réponse déposée : {target}", $"Answer dropped: {target}"));
        }
        else
        {
            var output = a.Require("reponse");
            File.WriteAllBytes(output, answer);
            Console.WriteLine(T($"Réponse enregistrée : {output} (à renvoyer à la personne qui vous invite).", $"Answer saved: {output} (send it back to the person who invites you)."));
        }
        return 0;
    }

    /// <summary>Règle « comptes du domaine seulement » de la liste des services du dossier (épinglée sur ce poste), sinon null.</summary>
    private static DomainRule? DomainRuleOf(Args a, string folder)
    {
        var path = a.Option("services") ?? FolderServicesPath(folder);
        return ServiceDirectory.Exists(path) && ServiceDirectory.IsPinned(path, PinStore.Default())
            ? ServiceDirectory.LoadPinned(path, PinStore.Default()).Current.DomainOnly : null;
    }

    /// <summary>Fin d'accès : la date donnée, à 23:59 heure locale.</summary>
    private static DateTimeOffset EndOfDay(string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
            throw new ArgumentException(T("Date attendue au format AAAA-MM-JJ.", "Date expected in YYYY-MM-DD format."));
        var end = DateTime.SpecifyKind(day.Date.AddDays(1).AddMinutes(-1), DateTimeKind.Local);
        return new DateTimeOffset(end);
    }

    private static int SetExpiry(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var sid = a.Require("sid");
        var date = a.Require("date");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        DateTimeOffset? until = date is "aucune" or "non" ? null : EndOfDay(date);
        journal.Append(FolderKeys.SetExpiry(journal.Current, sid, until, protector, key));
        Console.WriteLine(until is { } u ? T($"{sid} : accès jusqu'au {u.LocalDateTime:dd/MM/yyyy} (retiré ensuite par l'agent d'un administrateur).", $"{sid}: access until {u.LocalDateTime:yyyy-MM-dd} (then removed by an administrator's agent).") : T($"{sid} : accès sans date de fin.", $"{sid}: access with no end date."));
        return 0;
    }

    private static int RemoveMember(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var sid = a.Require("sid");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, sid, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine(T($"{sid} retiré. Nouvelle version de clé : {record.KeyVersion}. L'agent d'un administrateur rechiffre ensuite les fichiers existants (ou : algosafe dossier rechiffrer).", $"{sid} removed. New key version: {record.KeyVersion}. An administrator's agent then re-encrypts the existing files (or: algosafe dossier rechiffrer)."));
        return 0;
    }

    private static int Transfer(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        journal.Append(FolderKeys.TransferOwnership(journal.Current, a.Require("sid"), protector, key));
        Console.WriteLine(T("Propriété transmise. Vous êtes maintenant co-administrateur.", "Ownership transferred. You are now a co-administrator."));
        return 0;
    }
}
