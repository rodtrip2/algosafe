using Algosafe.Core.Keys;
using Algosafe.Core.Settings;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Retrouver mes dossiers et réglages… » (0.32.0) : dossiers reliés sur les autres postes de la personne, à relier ici
/// en un clic, et préférences du dernier poste utilisé. Sur un poste qui ne connaît encore aucun annuaire, on choisit
/// d'abord le dossier du partage.
/// </summary>
internal sealed class RoamingDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly TextBox _share = new() { Width = 360 };
    private readonly CheckedListBox _folders = new() { Width = 560, Height = 160, CheckOnClick = true, IntegralHeight = false };
    private readonly CheckBox _prefs = new() { AutoSize = true, Checked = true };
    private List<PcSettings> _pcs;
    private List<(RoamingFolder Folder, PcSettings From)> _missing = [];

    /// <summary>Dossiers à relier (liens prêts, identifiant vérifié).</summary>
    public List<FolderLink> Links { get; } = [];
    /// <summary>Préférences à reprendre (null : non).</summary>
    public PcSettings? Preferences { get; private set; }
    /// <summary>Dossiers qui n'ont pas pu être reliés (accès retiré, partage injoignable…).</summary>
    public List<string> Failed { get; } = [];

    public RoamingDialog(AgentConfig config, List<PcSettings> pcs) : base(T("Algosafe — retrouver mes dossiers et réglages", "Algosafe — recover my folders and settings"), T("Relier", "Link"))
    {
        _config = config;
        _pcs = pcs;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Vos autres postes enregistrent, chiffrés pour vous seul dans l'annuaire du partage, la liste de leurs dossiers et vos préférences. " +
                     "Cochez les dossiers à relier aussi sur ce poste.",
                     "Your other PCs save, encrypted for you alone in the share's directory, the list of their folders and your preferences. " +
                     "Tick the folders to link on this PC too."),
        });
        AddRow(T("Dossier du partage :", "Share folder:"), _share, Browse(_share, T("Dossier du partage qui contient vos dossiers Algosafe", "Share folder that contains your Algosafe folders")));
        _share.Leave += (_, _) => Search();
        AddFull(_folders);
        AddFull(_prefs);
        Load += (_, _) => Show(null);
    }

    private void Search()
    {
        var chosen = _share.Text.Trim();
        if (chosen.Length == 0) return;
        try
        {
            var full = Path.GetFullPath(chosen.TrimEnd('\\', '/'));
            var dir = Core.Files.ShareLocator.Directory(full, null, [])
                ?? new[] { full, Path.Combine(full, Core.Files.TechnicalFolders.Directory) }.FirstOrDefault(d => Path.GetFileName(d) == Core.Files.TechnicalFolders.Directory && Directory.Exists(d));
            if (dir is null) { Status.Text = T("Pas d'annuaire Algosafe à cet emplacement : choisissez le dossier du partage qui contient vos dossiers.", "No Algosafe directory at this location: choose the share folder that contains your folders."); return; }
            _pcs = RoamingSettings.ReadAll(_config, Program.Log, [dir]);
            _config.LastDirectory ??= dir;
            Show(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { Status.Text = ex.Message; }
    }

    private void Show(string? searched)
    {
        _missing = RoamingSettings.Missing(_config, _pcs);
        _folders.Items.Clear();
        foreach (var (f, from) in _missing)
            _folders.Items.Add(T($"{f.LocalName} — {f.SharePath} (sur {from.PcName}, {from.Saved.ToLocalTime():dd/MM/yyyy})",
                                 $"{f.LocalName} — {f.SharePath} (on {from.PcName}, {from.Saved.ToLocalTime():yyyy-MM-dd})"), isChecked: true);
        var latest = PersonalSettings.LatestOther(_pcs, Core.Sync.WorkstationTag.Current);
        _prefs.Visible = latest is not null;
        if (latest is not null)
            _prefs.Text = T($"Reprendre aussi mes préférences de {latest.PcName} (icônes, langue, démarrage, durée des copies en clair…)",
                            $"Also take my preferences from {latest.PcName} (icons, language, startup, plain copy lifetime…)");
        Status.Text = _pcs.Count == 0
            ? (searched is null ? T("Aucun réglage d'un autre poste trouvé pour l'instant. Choisissez le dossier du partage pour chercher.", "No settings from another PC found yet. Choose the share folder to search.")
                                : T("Aucun réglage d'un autre poste dans cet annuaire.", "No settings from another PC in this directory."))
            : _missing.Count == 0 ? T("Tous les dossiers de vos autres postes sont déjà reliés ici.", "All the folders of your other PCs are already linked here.") : "";
    }

    protected override bool Accept()
    {
        Preferences = _prefs.Visible && _prefs.Checked ? PersonalSettings.LatestOther(_pcs, Core.Sync.WorkstationTag.Current) : null;
        if (_folders.CheckedIndices.Count == 0 && Preferences is null) throw new InvalidOperationException(T("Cochez au moins un dossier.", "Tick at least one folder."));
        var names = new List<string>(_config.Folders.Select(f => f.LocalName));
        foreach (int i in _folders.CheckedIndices)
        {
            var f = _missing[i].Folder;
            try
            {
                if (!Directory.Exists(f.SharePath)) throw new DirectoryNotFoundException(T("partage injoignable", "share unreachable"));
                var (folderId, _) = ShareLayout.Check(_config, f.SharePath);
                var name = ShareLayout.UniqueLocalName(new AgentConfig { Folders = names.Select(n => new FolderLink("", n)).ToList() }, f.LocalName);
                names.Add(name);
                Links.Add(new FolderLink(f.SharePath, name) { FolderId = folderId, Offline = f.Offline, OfflineDays = f.OfflineDays, Paranoid = f.Paranoid, Services = f.Services, Directory = f.Directory });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                Program.Log($"[Retrouver] {f.SharePath} : {ex}");
                Failed.Add($"{f.LocalName} : {ex.Message}");
            }
        }
        return true;
    }
}
