using Algosafe.Core.Keys;
using Algosafe.Core.Services;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Mes clés… » (0.22.0) : les clés que la personne possède (clé de signature, identité hors domaine, clés de récupération de
/// ses rôles ou trouvées sur ses clés USB), avec leur protection et leur usage ; export d'une sélection ou de toutes, et
/// remise de sa clé de signature exportée. Rien n'est déchiffré : chaque fichier reste protégé comme il l'est déjà.
/// </summary>
internal sealed class KeysForm : SectionForm
{
    private readonly Func<IReadOnlyList<string>, IReadOnlyList<OwnedKey>> _gather;
    private readonly IdentityStore? _store;
    private readonly List<string> _extraFolders = [];
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, HideSelection = false,
        BorderStyle = BorderStyle.None, Font = Theme.Body, HeaderStyle = ColumnHeaderStyle.Nonclickable,
    };
    private readonly TextBox _details = new() { Dock = DockStyle.Bottom, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Theme.Background, Font = Theme.Body };
    private IReadOnlyList<OwnedKey> _keys = [];

    /// <param name="gather">Relit les clés ; reçoit les dossiers ajoutés par « Chercher dans un dossier… ».</param>
    /// <param name="store">Annuaire où remettre la clé de signature (null : aucun).</param>
    public KeysForm(Func<IReadOnlyList<string>, IReadOnlyList<OwnedKey>> gather, IdentityStore? store)
        : base(T("Algosafe — mes clés", "Algosafe — my keys"), new Size(860, 560))
    {
        _gather = gather;
        _store = store;
        _list.Columns.Add(T("Clé", "Key"), S(300));
        _list.Columns.Add(T("Empreinte", "Fingerprint"), S(170));
        _list.Columns.Add(T("État", "State"), S(220));
        _details.Height = S(150);
        _list.SelectedIndexChanged += (_, _) => ShowDetails();
        var panel = new Panel { Dock = DockStyle.Fill };
        panel.Controls.Add(_list);
        panel.Controls.Add(_details);
        AddSection(new Section("keys", Theme.Icon.Key, T("Mes clés", "My keys"), T("Mes clés", "My keys"), () => panel)
        {
            Fill = true,
            Subtitle = T("Les clés que vous possédez. L'export copie leurs fichiers tels quels, toujours protégés : rangez-le hors du partage, sur une clé USB sous clé.",
                         "The keys you own. Exporting copies their files as they are, still protected: keep the export away from the share, on a locked-away USB drive."),
            Actions = () =>
            [
                Theme.Button(T("Exporter la sélection…", "Export the selection…"), () => Export(all: false), primary: true),
                Theme.Button(T("Tout exporter…", "Export all…"), () => Export(all: true)),
                Theme.Button(T("YubiKey de récupération…", "Recovery YubiKey…"), SecurityKeys),
                Theme.Button(T("Chercher dans un dossier…", "Search a folder…"), AddFolder),
                Theme.Button(T("Importer ma clé de signature…", "Import my signing key…"), Import),
            ],
        });
        Reload();
        Select(0);
    }

    private void Reload()
    {
        _keys = _gather(_extraFolders);
        _list.Items.Clear();
        foreach (var k in _keys)
        {
            var state = k.Missing is not null ? T("partie privée introuvable", "private part not found")
                : k.Kind == OwnedKeyKind.Recovery ? T("fichiers .pub et .prive trouvés", ".pub and .prive files found")
                : T("présente", "present");
            var item = new ListViewItem([k.Label, k.Fingerprint, state]) { Tag = k, Checked = true };
            if (k.Missing is not null) item.ForeColor = Theme.Warning;
            _list.Items.Add(item);
        }
        if (_list.Items.Count > 0) _list.Items[0].Selected = true;
        _details.Text = _keys.Count == 0
            ? T("Aucune clé trouvée : votre clé de signature est créée avec votre premier dossier ; vos clés de récupération sont sur la clé USB où vous les avez enregistrées (branchez-la, ou « Chercher dans un dossier… »).",
                "No key found: your signing key is created with your first folder; your recovery keys are on the USB drive where you saved them (plug it in, or \"Search a folder…\").")
            : "";
        NavFooter = T($"{_keys.Count} clé(s)", $"{_keys.Count} key(s)");
    }

    private void ShowDetails()
    {
        if (_list.SelectedItems.Count == 0 || _list.SelectedItems[0].Tag is not OwnedKey k) return;
        var lines = new List<string>
        {
            k.Label,
            T("Empreinte : ", "Fingerprint: ") + k.Fingerprint,
            T("Protection : ", "Protection: ") + k.Protection,
            T("Sert à : ", "Used for: ") + string.Join(", ", k.Uses),
            T("Fichiers exportés : ", "Exported files: ") + string.Join(", ", k.Files.Select(f => f.FileName)),
        };
        if (k.Missing is not null) lines.Add(T("Manque : ", "Missing: ") + k.Missing);
        _details.Text = string.Join(Environment.NewLine, lines);
    }

    private void Export(bool all)
    {
        var chosen = _list.Items.Cast<ListViewItem>().Where(i => all || i.Checked).Select(i => (OwnedKey)i.Tag!).ToList();
        if (chosen.Count == 0) { SetStatus(T("Cochez au moins une clé.", "Tick at least one key."), error: true); return; }
        using var f = new FolderBrowserDialog { Description = T("Où exporter les clés (clé USB de préférence)", "Where to export the keys (USB drive preferably)"), UseDescriptionForTitle = true };
        if (DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady) is { } usb) f.InitialDirectory = usb.RootDirectory.FullName;
        if (f.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var dir = KeyInventory.Export(chosen, f.SelectedPath, DateTime.Now);
            Program.Log($"[Clés] {chosen.Count} clé(s) exportée(s) dans {dir}.");
            var partial = chosen.Count(k => !k.HasPrivatePart);
            SetStatus(T($"{chosen.Count} clé(s) exportée(s) dans {dir}.", $"{chosen.Count} key(s) exported to {dir}.")
                      + (partial > 0 ? T($" {partial} sans partie privée (introuvable).", $" {partial} without private part (not found).") : ""), error: partial > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Program.Log("[Clés] Export : " + ex);
            SetStatus(ex.Message, error: true);
        }
    }

    /// <summary>YubiKeys qui ouvrent la clé de récupération sélectionnée (ou une autre, ou le code d'un dossier personnel).</summary>
    private void SecurityKeys()
    {
        var selected = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as OwnedKey : null;
        var path = selected is { Kind: OwnedKeyKind.Recovery }
            ? selected.Files.FirstOrDefault(f => f.FileName.EndsWith(".prive.json", StringComparison.OrdinalIgnoreCase))?.Source
            : null;
        using var dlg = new RecoverySecurityKeysDialog(path);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        Reload();
        SetStatus(T("YubiKey ajoutée.", "YubiKey added."));
    }

    private void AddFolder()
    {
        using var f = new FolderBrowserDialog { Description = T("Dossier où chercher vos clés de récupération (.prive.json)", "Folder where to look for your recovery keys (.prive.json)"), UseDescriptionForTitle = true };
        if (f.ShowDialog(this) != DialogResult.OK) return;
        _extraFolders.Add(f.SelectedPath);
        Reload();
        SetStatus(T("Dossier ajouté à la recherche.", "Folder added to the search."));
    }

    private void Import()
    {
        if (_store is null) { SetStatus(T("Aucun annuaire connu : ajoutez d'abord un dossier.", "No known directory: add a folder first."), error: true); return; }
        using var f = new OpenFileDialog { Filter = T("Clé de signature Algosafe (*.json)|*.json", "Algosafe signing key (*.json)|*.json"), Title = T("Importer ma clé de signature", "Import my signing key") };
        if (f.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            bool added = _store.ImportOwn(PcIdentity.For(_store), File.ReadAllText(f.FileName));
            Program.Log($"[Clés] Clé de signature {(added ? "remise" : "déjà présente")} dans {_store.Directory}.");
            Reload();
            SetStatus(added ? T("Clé de signature remise dans l'annuaire : vos rôles sont de nouveau signables.", "Signing key put back in the directory: your roles can be signed again.")
                            : T("Cette clé est déjà dans l'annuaire.", "This key is already in the directory."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            Program.Log("[Clés] Import : " + ex);
            SetStatus(ex.Message, error: true);
        }
    }
}
