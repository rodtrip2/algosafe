using Algosafe.Core.Diagnostics;
using System.Security.AccessControl;
using System.Text.Json;
using Algosafe.Agent.CloudFiles;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

// Entretien de la liste d'accès : accès expirés, passage post-quantique, invitations, comptes hors domaine, rechiffrement après retrait.
internal sealed partial class FolderAgent
{
    /// <summary>Agent d'un administrateur : les accès temporaires terminés sont retirés (puis les fichiers rechiffrés).</summary>
    private void RemoveExpiredMembers()
    {
        if (_folder is null || !IsAdmin) return;
        var now = DateTimeOffset.UtcNow;
        var expired = FolderKeys.Expired(_folder.Journal.Current, now);
        if (expired.Count == 0) return;
        try
        {
            if (Access().RemoveExpired(now) is null) return;
            var who = string.Join(", ", expired.Select(m => Who(m.Sid)));
            _log($"Accès temporaire terminé, retiré : {who}");
            Notify?.Invoke(NoticeTarget.Members, T("Accès temporaire terminé", "Temporary access ended"), T($"{Name} : accès retiré à {who} (date de fin passée). Les fichiers vont être rechiffrés.", $"{Name}: access removed for {who} (end date passed). The files will be re-encrypted."));
            RefreshIfJournalChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Retrait des accès temporaires différé : " + ex.Message);
        }
    }

    private DateTimeOffset _lastPostQuantumCheck = DateTimeOffset.MinValue;

    private int _postQuantumCheckedFor = -1;

    /// <summary>
    /// Agent d'un administrateur : dès qu'un membre a une clé post-quantique (réglage du parc, identité sans domaine
    /// hybride), nouvelle version de clé pour que son enveloppe le soit aussi ; les fichiers existants sont ensuite
    /// rechiffrés (<see cref="ReencryptAfterRemoval"/>). Vérifié à chaque changement du journal, et au plus une fois
    /// par heure sinon (lecture des fiches de l'annuaire).
    /// </summary>
    private void UpgradeToPostQuantum()
    {
        if (_folder is null || !IsAdmin || !_folder.CanWrite) return;
        int count = _folder.Journal.Entries.Count;
        var now = DateTimeOffset.UtcNow;
        if (count == _postQuantumCheckedFor && now - _lastPostQuantumCheck < TimeSpan.FromHours(1)) return;
        _postQuantumCheckedFor = count;
        _lastPostQuantumCheck = now;
        try
        {
            var who = FolderKeys.PostQuantumUpgradable(_folder.Journal.Current, _protector).Select(m => Who(m.Sid)).ToList();
            if (who.Count == 0 || Access().UpgradeToPostQuantum() is not { } record) return;
            _log($"Protection post-quantique : nouvelle version de clé {record.KeyVersion} pour {string.Join(", ", who)} ; les fichiers vont être rechiffrés.");
            RefreshIfJournalChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Passage en post-quantique différé : " + ex.Message);
        }
    }

    /// <summary>
    /// Agent d'un administrateur (0.25.0) : réponses aux invitations envoyées depuis ce poste, déposées par les invités dans
    /// <c>.algosafe/invitations</c> du dossier partagé. Chaque réponse est vérifiée avec le code gardé ici, puis la personne
    /// est ajoutée ; une réponse refusée est effacée (le code n'est jamais réutilisable).
    /// </summary>
    private void AcceptInvitationAnswers()
    {
        if (_folder is null || !IsAdmin) return;
        var now = DateTimeOffset.UtcNow;
        IReadOnlyList<Algosafe.Core.Invitations.PendingInvitations.Pending> pending;
        try { pending = AgentInvitations.Store.All(now, _folder.Journal.Current.FolderId); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var p in pending)
        {
            var path = Algosafe.Core.Invitations.InvitationRules.ResponsePath(_link.SharePath, p.Invitation.Id);
            if (!File.Exists(path)) continue;
            try
            {
                var (response, refusal) = Algosafe.Core.Invitations.InvitationRules.ReadDropped(path, p.Invitation, p.Code, now);
                if (refusal is not null)
                {
                    _log("Réponse d'invitation refusée : " + refusal);
                    DiscardAnswer(path);
                    Notify?.Invoke(NoticeTarget.Members, T("Réponse d'invitation refusée", "Invitation answer refused"), $"{Name} ({p.Person}) : {refusal}");
                    continue;
                }
                if (response is null) continue; // en cours de copie : au passage suivant
                var access = Access();
                bool already = access.Current.Member(response.Identity.Sid) is not null; // ajouté juste avant une coupure
                if (!already) access.AcceptInvitation(p.Invitation, p.Code, response, now);
                AgentInvitations.Store.Remove(p.Invitation.Id);
                DiscardAnswer(path);
                if (already) continue;
                _log($"Invitation acceptée : {response.Identity.Sid} ({p.Person}), {p.Invitation.Role}");
                Notify?.Invoke(NoticeTarget.Members, T("Invitation acceptée", "Invitation accepted"),
                    T($"{Name} : {response.Identity.Name} ({p.Person}) a rejoint le dossier comme {p.Invitation.Role.ToDisplay()}.",
                      $"{Name}: {response.Identity.Name} ({p.Person}) joined the folder as {p.Invitation.Role.ToDisplay()}."));
                RefreshIfJournalChanged();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                           or IOException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
            {
                // La réponse est bonne, c'est l'ajout qui n'a pas pu se faire (droits, partage) : elle reste pour le passage suivant.
                if (_answerDelayed != ex.Message) _log("Réponse d'invitation différée : " + ex.Message);
                _answerDelayed = ex.Message;
            }
        }
    }

    private string? _answerDelayed; // dernier échec noté, pour ne pas le répéter à chaque passage

    private void DiscardAnswer(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log("Réponse d'invitation non effacée : " + ex.Message); }
    }

    private DateOnly _domainWarned;

    /// <summary>
    /// Agent d'un administrateur du domaine, quand la liste des services n'autorise que les comptes du domaine (0.24.0) : les
    /// membres hors domaine ajoutés après la règle sont retirés tout de suite, les autres à la fin du préavis (prévenu chaque jour).
    /// </summary>
    private void RemoveOutOfDomainMembers()
    {
        if (_folder is null || !IsAdmin || DomainRule is not { } rule || !rule.Allows(_folder.MySid)) return;
        var now = DateTimeOffset.UtcNow;
        var current = _folder.Journal.Current;
        var outside = FolderKeys.OutOfDomain(current, rule);
        if (outside.Count == 0) return;
        var due = FolderKeys.OutOfDomainDue(_folder.Journal.Entries, rule, now);
        var owner = outside.FirstOrDefault(m => m.Role == Role.Owner);
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (owner is not null && _domainWarned != today)
            Warn(T($"Le propriétaire de « {Name} » ({Who(owner.Sid)}) n'est pas un compte du domaine : il doit transmettre la propriété à un compte du domaine.",
                   $"The owner of \"{Name}\" ({Who(owner.Sid)}) is not a domain account: they must hand ownership over to a domain account."));
        if (due.Count == 0)
        {
            var waiting = outside.Where(m => m.Role != Role.Owner).ToList();
            if (waiting.Count == 0 || _domainWarned == today) { _domainWarned = today; return; }
            _domainWarned = today;
            Notify?.Invoke(NoticeTarget.Members, T("Comptes hors domaine", "Accounts outside the domain"),
                T($"{Name} : votre organisation n'autorise que les comptes de son domaine. Accès retiré le {rule.RemovalDate.LocalDateTime:dd/MM/yyyy} à : {string.Join(", ", waiting.Select(m => Who(m.Sid)))}.",
                  $"{Name}: your organisation only allows accounts of its domain. Access removed on {rule.RemovalDate.LocalDateTime:yyyy-MM-dd} for: {string.Join(", ", waiting.Select(m => Who(m.Sid)))}."));
            return;
        }
        _domainWarned = today;
        try
        {
            if (Access().RemoveOutOfDomain(now) is null) return;
            var who = string.Join(", ", due.Select(m => Who(m.Sid)));
            _log($"Comptes hors domaine retirés (règle de la liste des services) : {who}");
            Notify?.Invoke(NoticeTarget.Members, T("Comptes hors domaine retirés", "Accounts outside the domain removed"),
                T($"{Name} : accès retiré à {who} (votre organisation n'autorise que les comptes de son domaine). Les fichiers vont être rechiffrés.",
                  $"{Name}: access removed for {who} (your organisation only allows accounts of its domain). The files will be re-encrypted."));
            RefreshIfJournalChanged();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _log("Retrait des comptes hors domaine différé : " + ex.Message);
        }
    }

    private DateOnly _expiryWarned;

    /// <summary>Mon accès est temporaire et se termine dans moins de 3 jours : prévenir une fois par jour.</summary>
    private void WarnOwnExpiry()
    {
        if (_folder?.Journal.Current.Member(_folder.MySid)?.Expires is not { } end) return;
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (end - DateTimeOffset.UtcNow > TimeSpan.FromDays(3) || _expiryWarned == today) return;
        _expiryWarned = today;
        Notify?.Invoke(NoticeTarget.Folder, T("Accès temporaire", "Temporary access"), T($"Votre accès à « {Name} » se termine le {end.LocalDateTime:dd/MM à HH:mm}. "
            + "Ses copies sur ce poste seront alors effacées : enregistrez votre travail ; un administrateur du dossier peut prolonger l'accès.",
            $"Your access to \"{Name}\" ends on {end.LocalDateTime:dd/MM} at {end.LocalDateTime:HH:mm}. "
            + "Its copies on this PC will then be erased: save your work; an administrator of the folder can extend the access."));
    }

    private int _reencryptedFor = -1;

    private readonly HashSet<string> _reencryptErrors = [];

    /// <summary>Éléments encore chiffrés avec une clé qu'un ancien membre (ou un ancien cadre) connaît.</summary>
    public int ReencryptPending { get; private set; }

    /// <summary>
    /// Agent d'un administrateur : après le retrait d'un membre, le remplacement d'une clé de récupération ou le passage
    /// en post-quantique, les
    /// fichiers existants sont rechiffrés avec la nouvelle clé, 256 Mo au plus par passage, pour qu'une personne qui n'a
    /// plus accès ne puisse pas les lire avec les anciennes clés (si elle garde des droits NTFS sur le partage).
    /// </summary>
    private void ReencryptAfterRemoval()
    {
        if (_folder is null || !IsAdmin || !_folder.CanWrite) return;
        int count = _folder.Journal.Entries.Count;
        if (count == _reencryptedFor) return;
        var below = _folder.Journal.RevokedBelow();
        if (below == 0) { _reencryptedFor = count; ReencryptPending = 0; return; }
        var r = _folder.ReencryptOldFiles(below, 256L * 1024 * 1024);
        if (r.Done > 0) _log($"Rechiffrement (retrait ou passage en post-quantique) : {r.Done} élément(s) rechiffré(s), {r.Remaining} restant(s).");
        foreach (var e in r.Errors.Where(_reencryptErrors.Add)) _log("Rechiffrement impossible : " + e);
        ReencryptPending = r.Remaining;
        if (r.Remaining == 0) _reencryptedFor = count;
        else if (r.Done == 0) _reencryptedFor = count; // seulement des éléments illisibles : pas de nouvel essai avant le prochain changement
    }
}
