using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Réglage du parc « protection post-quantique » pour un compte du domaine : crée sa clé post-quantique (code papier
/// affiché une fois), la retrouve sur un nouveau poste avec ce code, et la publie dans l'annuaire de chaque partage où le
/// compte a une fiche. Les dossiers l'utilisent ensuite d'eux-mêmes (enveloppes imbriquées, voir <see cref="DomainPostQuantum"/>).
/// </summary>
internal static class PostQuantumService
{
    private static bool _declined; // refus de la saisie du code pendant cette session : pas de nouvelle question

    /// <summary>À appeler sur le fil des fenêtres, après la lecture des réglages du parc.</summary>
    public static void Ensure(AgentConfig c, Action<string> log)
    {
        if (FleetCache.Read().PostQuantum != true || _declined) return;
        if (!OperatingSystem.IsWindows() || PcIdentity.Own() is not null || !PcIdentity.IsDomainJoined()) return; // sans domaine : clés hybrides à la création
        var stores = c.Folders.Select(f => f.SharePath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(share => ShareLayout.Identities(c, share)).ToList();
        if (stores.Count == 0 && FleetService.Identities(c) is { } only) stores.Add(only);
        foreach (var store in stores.DistinctBy(s => Path.GetFullPath(s.Directory), StringComparer.OrdinalIgnoreCase))
        {
            try { EnsureIn(store, log); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                           or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
            {
                log($"[Post-quantique] {store.Directory} : {ex.Message}");
            }
            if (_declined) return;
        }
    }

    private static void EnsureIn(IdentityStore store, Action<string> log)
    {
        var protector = PcIdentity.For(store);
        var sid = protector.CurrentUserSid;
        if (store.Find(sid) is not { } record) return; // pas encore d'identité dans cet annuaire : elle sera créée au premier dossier
        var local = PcIdentity.LoadPostQuantum(sid);
        if (DomainPostQuantum.VerifiedPublicKey(record) is { } published)
        {
            if (local is not null && local.PublicKey.AsSpan().SequenceEqual(published)) return;
            if (local is not null)
            {
                log($"[Post-quantique] La fiche de {store.Directory} porte une autre clé post-quantique que celle de ce poste : la clé de ce poste est gardée.");
                return;
            }
            using var restore = new PostQuantumRestoreDialog(record);
            if (restore.ShowDialog() != DialogResult.OK) { _declined = true; return; }
            log($"[Post-quantique] Clé post-quantique retrouvée avec le code papier (annuaire {store.Directory}).");
            return;
        }
        using var signing = store.OpenOwn(protector);
        if (local?.Backup is not null)
        {
            store.PublishPostQuantum(DomainPostQuantum.Attach(record, signing, local));
            log($"[Post-quantique] Clé post-quantique de ce poste publiée dans {store.Directory}.");
            return;
        }
        if (MessageBox.Show(T(
                "Votre organisation a activé la protection post-quantique d'Algosafe.\n\n" +
                "Une clé supplémentaire va être créée pour votre compte. Un code papier vous sera remis : il servira à retrouver cette clé " +
                "sur un autre poste. Sans lui, vous ne pourriez plus ouvrir vos dossiers depuis un nouveau poste.",
                "Your organization has turned on Algosafe's post-quantum protection.\n\n" +
                "An additional key will be created for your account. You will be given a paper code: it will let you recover this key " +
                "on another PC. Without it, you could no longer open your folders from a new PC."),
                T("Algosafe — protection post-quantique", "Algosafe — post-quantum protection"), MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
        {
            _declined = true;
            return;
        }
        var (updated, created, code) = DomainPostQuantum.Create(record, signing, new WindowsAccountKeyProtection());
        using (var show = new PersonalCodeDialog(code, T("Votre code papier post-quantique — Algosafe", "Your post-quantum paper code — Algosafe"),
                   T("Recopiez ce code sur papier et gardez-le en lieu sûr. Il vous permettra de retrouver votre clé post-quantique sur un autre poste " +
                     "(ou après réinstallation de Windows). Il ne sera plus jamais affiché.",
                     "Copy this code on paper and keep it in a safe place. It will let you recover your post-quantum key on another PC " +
                     "(or after reinstalling Windows). It will never be shown again.")))
            show.ShowDialog();
        PcIdentity.SavePostQuantum(created); // d'abord sur le poste : si la publication échoue, elle sera refaite au prochain passage
        store.PublishPostQuantum(updated);
        log($"[Post-quantique] Clé post-quantique créée pour {sid} et publiée dans {store.Directory}.");
    }
}

/// <summary>Nouveau poste : retrouver la clé post-quantique du compte avec son code papier.</summary>
internal sealed class PostQuantumRestoreDialog : SimpleDialog
{
    private readonly IdentityRecord _record;
    private readonly TextBox _code = new() { Width = 420 };

    public PostQuantumRestoreDialog(IdentityRecord record) : base(T("Algosafe — clé post-quantique", "Algosafe — post-quantum key"), T("Retrouver", "Recover"))
    {
        _record = record;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Votre compte a une clé post-quantique, mais pas encore sur ce poste. Saisissez le code papier qui vous a été remis " +
                     "à sa création : sans elle, les dossiers protégés ne s'ouvrent pas ici.",
                     "Your account has a post-quantum key, but not yet on this PC. Enter the paper code you were given when it was created: " +
                     "without it, protected folders do not open here."),
        });
        AddRow(T("Code papier :", "Paper code:"), _code);
    }

    protected override bool Accept()
    {
        PcIdentity.SavePostQuantum(DomainPostQuantum.Restore(_record, _code.Text, new WindowsAccountKeyProtection()));
        return true;
    }
}
