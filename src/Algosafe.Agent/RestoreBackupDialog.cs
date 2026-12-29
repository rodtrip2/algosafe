using System.Diagnostics;
using System.Security.Cryptography;
using Algosafe.Core.Backup;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Restaurer depuis une sauvegarde… » : combine un ou plusieurs disques de sauvegarde (de personnes différentes, faits à des
/// dates différentes) et prend, pour chaque dossier coché, l'instantané le plus récent, comme <c>algosafe sauvegarde restaurer</c>.
/// Les dossiers restaurés restent chiffrés : ils sont à replacer sur le partage.
/// </summary>
internal sealed class RestoreBackupDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly Func<IMemberKeyProtector?> _protector;
    private readonly CheckedListBox _disks = new() { Width = 600, Height = 80, CheckOnClick = true, IntegralHeight = false };
    private readonly ListView _folders = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, Width = 600, Height = 170 };
    private readonly CheckBox _limit = new() { AutoSize = true, Text = T("État au plus tard le :", "State no later than:") };
    private readonly DateTimePicker _until = new() { Format = DateTimePickerFormat.Short, Width = 140, Enabled = false };
    private readonly TextBox _code = new() { Width = 380, Font = new Font(FontFamily.GenericMonospace, 10f) };
    private readonly CheckBox _securityKey = new() { AutoSize = true, Text = T("Ouvrir avec ma YubiKey au lieu du code personnel", "Open with my YubiKey instead of the personal code") };
    private readonly TextBox _dest = new() { Width = 420 };

    public RestoreBackupDialog(AgentConfig config, Func<IMemberKeyProtector?> protector)
        : base(T("Restaurer depuis une sauvegarde", "Restore from a backup"), T("Restaurer", "Restore"))
    {
        _config = config;
        _protector = protector;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(600, 0),
            Text = T("Branchez vos disques de sauvegarde (les vôtres, ou ceux de collègues membres des mêmes dossiers) : pour chaque dossier, " +
                     "l'instantané le plus récent de l'ensemble des disques est repris.",
                     "Plug in your backup disks (yours, or those of colleagues who are members of the same folders): for each folder, " +
                     "the most recent snapshot across all the disks is used."),
        });
        AddFull(Caption(T("1. Disques de sauvegarde", "1. Backup disks")));
        AddFull(_disks);
        var add = new LinkLabel { Text = T("Ajouter un disque ou un dossier…", "Add a disk or a folder…"), AutoSize = true };
        add.LinkClicked += (_, _) => AddDisk();
        var rescan = new LinkLabel { Text = T("Rechercher de nouveau", "Search again"), AutoSize = true };
        rescan.LinkClicked += (_, _) => FindDisks();
        AddFull(Flow(add, rescan));
        AddFull(Caption(T("2. Dossiers à restaurer", "2. Folders to restore")));
        _folders.Columns.Add(T("Dossier", "Folder"), 230);
        _folders.Columns.Add(T("Instantané", "Snapshot"), 130);
        _folders.Columns.Add(T("Disque", "Disk"), 130);
        _folders.Columns.Add(T("Fichiers", "Files"), 80, HorizontalAlignment.Right);
        AddFull(_folders);
        AddFull(Flow(_limit, _until));
        AddRow(T("Code personnel :", "Personal code:"), _code);
        AddRow("", _securityKey);
        _securityKey.CheckedChanged += (_, _) => _code.Enabled = !_securityKey.Checked;
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Muted,
            Text = T("Seulement pour un dossier personnel restauré depuis un autre compte Windows ; sinon, laissez vide.", "Only for a personal folder restored from another Windows account; otherwise, leave empty.") });
        AddFull(Caption(T("3. Où mettre les dossiers restaurés", "3. Where to put the restored folders")));
        _dest.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), T($"Algosafe - restauration {DateTime.Now:yyyy-MM-dd}", $"Algosafe - restore {DateTime.Now:yyyy-MM-dd}"));
        var browse = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = T("Dossier où mettre les dossiers restaurés", "Folder for the restored folders"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) _dest.Text = dlg.SelectedPath;
        };
        AddRow(T("Dossier :", "Folder:"), _dest, browse);

        _limit.CheckedChanged += (_, _) => { _until.Enabled = _limit.Checked; ListFolders(); };
        _until.ValueChanged += (_, _) => ListFolders();
        FindDisks();
        // L'état coché change après l'événement : liste refaite juste après.
        _disks.ItemCheck += (_, _) => { if (IsHandleCreated) BeginInvoke((Action)ListFolders); };
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Font = Theme.Bold, Margin = new Padding(0, 10, 0, 2) };

    private static FlowLayoutPanel Flow(params Control[] content)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        row.Controls.AddRange(content);
        return row;
    }

    /// <summary>Disque réglé dans les réglages et disques branchés qui contiennent des sauvegardes Algosafe.</summary>
    private void FindDisks()
    {
        var found = new List<string>();
        if (_config.Backup is { } mine && Directory.Exists(Path.Combine(mine, BackupStore.RootName))) found.Add(mine);
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.IsReady && d.DriveType is DriveType.Removable or DriveType.Fixed or DriveType.Network && Directory.Exists(Path.Combine(d.RootDirectory.FullName, BackupStore.RootName)))
                    found.Add(d.RootDirectory.FullName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        foreach (var disk in found)
            if (!_disks.Items.Cast<string>().Any(x => SamePath(x, disk))) _disks.Items.Add(disk, true);
        if (_disks.Items.Count == 0) Status.Text = T("Aucun disque de sauvegarde Algosafe trouvé : branchez-en un, puis « Rechercher de nouveau ».", "No Algosafe backup disk found: plug one in, then \"Search again\".");
        else Status.Text = "";
        ListFolders();
    }

    private void AddDisk()
    {
        using var dlg = new FolderBrowserDialog { Description = T("Disque ou dossier qui contient « Algosafe-sauvegardes »", "Disk or folder containing \"Algosafe-sauvegardes\""), UseDescriptionForTitle = true, ShowNewFolderButton = false };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var chosen = dlg.SelectedPath;
        // Le dossier « Algosafe-sauvegardes » lui-même choisi : on prend le disque qui le contient.
        if (string.Equals(Path.GetFileName(chosen.TrimEnd('\\')), BackupStore.RootName, StringComparison.OrdinalIgnoreCase)) chosen = Path.GetDirectoryName(chosen.TrimEnd('\\'))!;
        if (!Directory.Exists(Path.Combine(chosen, BackupStore.RootName)))
        {
            Status.Text = T("Aucune sauvegarde Algosafe à cet emplacement.", "No Algosafe backup at this location.");
            return;
        }
        Status.Text = "";
        if (!_disks.Items.Cast<string>().Any(x => SamePath(x, chosen))) _disks.Items.Add(chosen, true);
        ListFolders();
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private List<string> CheckedDisks => _disks.CheckedItems.Cast<string>().ToList();

    private DateTimeOffset? Until => _limit.Checked ? new DateTimeOffset(_until.Value.Date.AddDays(1)) : null;

    /// <summary>Dossiers présents sur les disques cochés, avec l'instantané qui serait repris.</summary>
    private void ListFolders()
    {
        if (IsDisposed) return;
        var keep = _folders.Items.Cast<ListViewItem>().Where(i => !i.Checked).Select(i => (Guid)i.Tag!).ToHashSet();
        var disks = CheckedDisks;
        var until = Until;
        _folders.BeginUpdate();
        _folders.Items.Clear();
        try
        {
            // Un disque externe en veille ou de nombreux instantanés demandent plusieurs secondes.
            var found = WorkProgressForm.Run(IsHandleCreated ? this : null, T("Lecture des sauvegardes", "Reading the backups"), null,
                _ => disks.SelectMany(SafeFolders).Distinct().Select(id => (Id: id, Latest: BackupStore.Latest(disks, id, until))).ToList(), quick: true);
            foreach (var (id, latest) in found)
            {
                if (latest is null) continue;
                var (disk, snap) = latest.Value;
                _folders.Items.Add(new ListViewItem([NameOf(id, snap.Personal), snap.Taken.ToLocalTime().ToString("dd/MM/yyyy HH:mm"), disk, snap.Entries.Count.ToString("N0")])
                    { Tag = id, Checked = !keep.Contains(id) });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Status.Text = T("Sauvegarde illisible : ", "Unreadable backup: ") + ex.Message;
        }
        finally { _folders.EndUpdate(); }
    }

    private static IReadOnlyList<Guid> SafeFolders(string disk)
    {
        try { return BackupStore.Folders(disk); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Nom du dossier sur ce poste s'il y est relié ; sinon le début de son identifiant (les noms restent chiffrés).</summary>
    private string NameOf(Guid id, bool personal)
    {
        var name = _config.Folders.FirstOrDefault(f => f.FolderId == id)?.LocalName ?? T($"Dossier {id.ToString()[..8]}", $"Folder {id.ToString()[..8]}");
        return personal ? name + T(" (personnel)", " (personal)") : name;
    }

    public List<string> Restored { get; } = [];
    public List<string> Failed { get; } = [];
    public string? Destination { get; private set; }

    protected override bool Accept()
    {
        var disks = CheckedDisks;
        var chosen = _folders.CheckedItems.Cast<ListViewItem>().Select(i => (Guid)i.Tag!).ToList();
        if (disks.Count == 0) throw new ArgumentException(T("Cochez au moins un disque de sauvegarde.", "Tick at least one backup disk."));
        if (chosen.Count == 0) throw new ArgumentException(T("Cochez au moins un dossier à restaurer.", "Tick at least one folder to restore."));
        var dest = _dest.Text.Trim();
        if (dest.Length == 0 || !Path.IsPathFullyQualified(dest)) throw new ArgumentException(T("Choisissez où mettre les dossiers restaurés.", "Choose where to put the restored folders."));
        Restored.Clear(); Failed.Clear();
        var code = _code.Text;
        IPrfSecurityKey? securityKey = _securityKey.Checked ? new WindowsSecurityKey(Handle) : null;
        var until = Until;
        // Sur un fil à part, avec une barre de progression : la fenêtre restait figée pendant toute la restauration.
        WorkProgressForm.Run(this, T("Restauration depuis une sauvegarde", "Restoring from a backup"), null, f =>
        {
            for (int index = 0; index < chosen.Count; index++)
            {
                var id = chosen[index];
                var latest = BackupStore.Latest(disks, id, until);
                if (latest is null) continue;
                var (disk, snap) = latest.Value;
                var name = NameOf(id, false);
                f.Display.Step(T($"Restauration de « {name} » ({index + 1} sur {chosen.Count})…", $"Restoring \"{name}\" ({index + 1} of {chosen.Count})…"));
                var target = Path.Combine(dest, Safe(name));
                for (int i = 2; Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any(); i++) target = Path.Combine(dest, Safe($"{name} ({i})"));
                RecoveryKey? personal = null;
                try
                {
                    if (snap.Personal && securityKey is not null)
                        personal = RecoveryKeys.OpenWithSecurityKey(RecoveryKeyFiles.ReadPrivate(BackupStore.PersonalPrivateCopy(disk, id)), securityKey);
                    else if (snap.Personal && code.Trim().Length > 0)
                        personal = RecoveryKeys.Open(RecoveryKeyFiles.ReadPrivate(BackupStore.PersonalPrivateCopy(disk, id)), code);
                    int n = BackupStore.Restore(disk, snap, target, snap.Personal && personal is null ? _protector() : null, personal, f.Display);
                    Restored.Add(T($"{name} : {n} fichier(s), instantané du {snap.Taken.ToLocalTime():dd/MM/yyyy HH:mm}", $"{name}: {n} file(s), snapshot of {snap.Taken.ToLocalTime():yyyy-MM-dd HH:mm}"));
                    Program.Log($"[Restauration] {id} : {n} fichier(s) depuis {disk} (instantané du {snap.Taken:u}) dans {target}.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or CryptographicException)
                {
                    Failed.Add($"{name} : {ex.Message}");
                    Program.Log($"[Restauration] {id} : {ex}");
                }
                finally { personal?.Dispose(); }
            }
            return true;
        });
        if (Restored.Count == 0) throw new InvalidOperationException(string.Join("\n", Failed.DefaultIfEmpty(T("Rien n'a été restauré.", "Nothing was restored."))));
        Destination = dest;
        return true;
    }

    private static string Safe(string name)
    {
        var clean = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
        return clean is "" or "." or ".." ? "Dossier" : clean;
    }

    /// <summary>Ouvre la fenêtre, puis explique quoi faire des dossiers restaurés.</summary>
    public static void Run(IWin32Window? owner, AgentConfig config, Func<IMemberKeyProtector?> protector)
    {
        using var dlg = new RestoreBackupDialog(config, protector);
        if (dlg.ShowDialog(owner) != DialogResult.OK) return;
        var text = T("Restauré :\n", "Restored:\n") + string.Join("\n", dlg.Restored.Select(r => "• " + r))
                   + (dlg.Failed.Count > 0 ? T("\n\nNon restauré :\n", "\n\nNot restored:\n") + string.Join("\n", dlg.Failed.Select(r => "• " + r)) : "")
                   + T($"\n\nLes dossiers restaurés, dans {dlg.Destination}, sont toujours chiffrés. Pour vous en servir, copiez-les sur le partage " +
                       "(à la place du dossier abîmé ou perdu, ou demandez-le au service informatique), puis reliez-les avec « Ajouter un dossier… ».",
                       $"\n\nThe restored folders, in {dlg.Destination}, are still encrypted. To use them, copy them to the share " +
                       "(in place of the damaged or lost folder, or ask IT to do it), then link them with \"Add a folder…\".");
        MessageBox.Show(owner, text, T("Restauration terminée", "Restore finished"), MessageBoxButtons.OK, dlg.Failed.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        try { Process.Start(new ProcessStartInfo(dlg.Destination!) { UseShellExecute = true }); } catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
    }
}
