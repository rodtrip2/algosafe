using System.Diagnostics;
using System.Security.Cryptography;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Récupérer des fichiers… » : ouvrir un dossier sans en être membre, avec une clé de récupération (responsable de service,
/// responsable des services, direction) ou avec le code personnel d'un dossier personnel. Deux étapes : ouvrir le dossier,
/// puis choisir les fichiers à déchiffrer. Un avis signé est déposé pour les administrateurs du dossier AVANT chaque
/// déchiffrement, comme avec <c>algosafe dechiffrer --recuperation</c>.
/// </summary>
internal static class RecoveryFiles
{
    public static void Run(IWin32Window? owner, AgentConfig config, string? share = null)
    {
        using var open = new RecoveryOpenDialog(config, share);
        if (open.ShowDialog(owner) != DialogResult.OK || open.Opened is not { } opened) return;
        using (opened)
        {
            using var pick = new RecoveryFilesDialog(opened);
            if (pick.ShowDialog(owner) != DialogResult.OK) return;
            var lines = new List<string> { T($"{pick.Done} fichier(s) déchiffré(s) dans {pick.Destination}.", $"{pick.Done} file(s) decrypted to {pick.Destination}.") };
            lines.Add(pick.Delivered ? T("Un avis signé a été déposé pour les administrateurs du dossier.", "A signed notice was left for the folder's administrators.")
                                     : T("Dossier injoignable : l'avis aux administrateurs partira dès que le partage sera de nouveau accessible.", "Folder unreachable: the notice to the administrators will be sent as soon as the share is reachable again."));
            lines.Add(T("Ces fichiers sont en clair : ne les laissez pas sur un poste partagé, supprimez-les une fois rendus.", "These files are not encrypted: do not leave them on a shared PC, delete them once handed back."));
            if (pick.Failed.Count > 0) lines.Add(T($"\nNon déchiffrés ({pick.Failed.Count}) :\n", $"\nNot decrypted ({pick.Failed.Count}):\n") + string.Join("\n", pick.Failed.Take(8)));
            MessageBox.Show(owner, string.Join("\n", lines), T("Fichiers récupérés", "Files recovered"), MessageBoxButtons.OK,
                pick.Failed.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            if (pick.Done > 0) try { Process.Start(new ProcessStartInfo(pick.Destination!) { UseShellExecute = true }); } catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { }
        }
    }
}

/// <summary>Dossier ouvert par une clé de récupération (ou un code personnel) : à libérer après usage.</summary>
internal sealed class OpenedForRecovery(string share, SecureFolder folder, RecoveryKey key, string label, string? reason) : IDisposable
{
    public string Share { get; } = share;
    public SecureFolder Folder { get; } = folder;
    public RecoveryKey Key { get; } = key;
    public string Label { get; } = label;
    public string? Reason { get; } = reason;
    public void Dispose() { Folder.Dispose(); Key.Dispose(); }
}

/// <summary>Étape 1 : quel dossier, avec quelle clé, et pourquoi.</summary>
internal sealed class RecoveryOpenDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly TextBox _share = new() { Width = 380 };
    private readonly RadioButton _withKey = new() { AutoSize = true, Checked = true, Text = T("Ma clé de récupération (responsable de service, responsable des services ou direction)", "My recovery key (department manager, departments manager or management)") };
    private readonly RadioButton _withPersonal = new() { AutoSize = true, Text = T("Le code personnel de ce dossier (dossier personnel dont j'ai perdu l'accès)", "This folder's personal code (personal folder I lost access to)") };
    private readonly TextBox _keyFile = new() { Width = 380 };
    private readonly Button _keyBrowse = new() { Text = T("Parcourir…", "Browse…"), AutoSize = true };
    private readonly TextBox _code = new() { Width = 380, Font = new Font(FontFamily.GenericMonospace, 10f) };
    private readonly CheckBox _securityKey = new() { AutoSize = true, Text = T("Utiliser ma YubiKey au lieu du code papier (code PIN puis toucher)", "Use my YubiKey instead of the paper code (PIN then touch)") };
    private readonly TextBox _reason = new() { Width = 380 };

    public RecoveryOpenDialog(AgentConfig config, string? share) : base(T("Récupérer des fichiers", "Recover files"), T("Ouvrir le dossier", "Open the folder"))
    {
        _config = config;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(600, 0),
            Text = T("Pour rendre ses fichiers à quelqu'un qui a perdu son compte, ou ouvrir un dossier dont plus aucun membre n'est là. " +
                     "Les administrateurs du dossier reçoivent un avis signé pour chaque fichier ouvert, avec le motif indiqué ci-dessous.",
                     "To give files back to someone who lost their account, or to open a folder none of whose members is still there. " +
                     "The folder's administrators receive a signed notice for each file opened, with the reason given below."),
        });
        _share.Text = share ?? "";
        AddRow(T("Dossier du partage :", "Share folder:"), _share, Browse(_share, T("Dossier Algosafe à récupérer, sur le partage", "Algosafe folder to recover, on the share")));
        AddFull(_withKey);
        AddFull(_withPersonal);
        AddRow(T("Fichier de la clé :", "Key file:"), _keyFile, _keyBrowse);
        AddRow(T("Code papier :", "Paper code:"), _code);
        AddRow("", _securityKey);
        AddRow(T("Motif :", "Reason:"), _reason);
        _keyBrowse.Click += (_, _) =>
        {
            using var f = new OpenFileDialog { Filter = T("Clé privée de récupération (*.prive.json)|*.prive.json|Tous les fichiers|*.*", "Recovery private key (*.prive.json)|*.prive.json|All files|*.*"), CheckFileExists = true };
            if (f.ShowDialog(this) == DialogResult.OK) _keyFile.Text = f.FileName;
        };
        void Mode() { _keyFile.Enabled = _keyBrowse.Enabled = _withKey.Checked; _code.Enabled = !_securityKey.Checked; }
        _withKey.CheckedChanged += (_, _) => Mode();
        _securityKey.CheckedChanged += (_, _) => Mode();
        Mode();
    }

    public OpenedForRecovery? Opened { get; private set; }

    protected override bool Accept()
    {
        var share = _share.Text.Trim();
        if (share.Length == 0 || !FolderJournal.Exists(share)) throw new InvalidOperationException(T("Choisissez un dossier Algosafe du partage.", "Choose an Algosafe folder on the share."));
        bool personal = _withPersonal.Checked;
        var reason = _reason.Text.Trim();
        if (!personal && reason.Length == 0) throw new ArgumentException(T("Indiquez le motif : il figure dans l'avis envoyé aux administrateurs du dossier.", "Give the reason: it appears in the notice sent to the folder's administrators."));
        if (!personal && _keyFile.Text.Trim().Length == 0) throw new ArgumentException(T("Choisissez le fichier de votre clé de récupération (.prive.json, sur votre clé USB).", "Choose your recovery key file (.prive.json, on your USB drive)."));
        bool useSecurityKey = _securityKey.Checked;
        if (!useSecurityKey && _code.Text.Trim().Length == 0) throw new ArgumentException(T("Saisissez le code papier.", "Enter the paper code."));
        UseWaitCursor = true;
        try
        {
            var services = ShareLayout.Services(_config, share);
            var journal = SecureFolder.LoadJournal(share, PinStore.Default(), services is null ? null : services.At);
            var priv = personal ? PersonalFolder.LoadPrivate(share) : RecoveryKeyFiles.ReadPrivate(_keyFile.Text.Trim());
            RecoveryKey key;
            if (useSecurityKey)
            {
                if (!RecoveryKeys.HasSecurityKeys(priv))
                    throw new ArgumentException(T("Aucune YubiKey n'est enregistrée pour cette clé : utilisez le code papier (ou ajoutez une YubiKey dans « Mes clés… »).",
                                                  "No YubiKey is registered for this key: use the paper code (or add a YubiKey in \"My keys…\")."));
                key = RecoveryKeys.OpenWithSecurityKey(priv, new WindowsSecurityKey(Handle));
            }
            else
            {
                try { key = RecoveryKeys.Open(priv, _code.Text); }
                catch (CryptographicException) { throw new ArgumentException(T("Code papier incorrect pour cette clé.", "Wrong paper code for this key.")); }
            }
            try
            {
                var ring = FolderKeys.UnlockWithRecovery(journal.Current, key);
                Opened = new OpenedForRecovery(share, new SecureFolder(share, journal, ring, null, ""), key, priv.Label, reason.Length == 0 ? null : reason);
            }
            catch
            {
                key.Dispose();
                throw;
            }
            Program.Log($"[Récupération] Dossier {share} ouvert avec « {priv.Label} »{(useSecurityKey ? " (YubiKey)" : "")}.");
        }
        finally { UseWaitCursor = false; }
        return true;
    }
}

/// <summary>Étape 2 : les fichiers à déchiffrer et où les mettre.</summary>
internal sealed class RecoveryFilesDialog : SimpleDialog
{
    private readonly OpenedForRecovery _opened;
    private readonly ListView _files = new() { View = View.Details, CheckBoxes = true, FullRowSelect = true, Width = 600, Height = 260 };
    private readonly TextBox _dest = new() { Width = 420 };

    public RecoveryFilesDialog(OpenedForRecovery opened)
        : base(T($"Récupérer des fichiers — {Path.GetFileName(opened.Share.TrimEnd('\\', '/'))}", $"Recover files — {Path.GetFileName(opened.Share.TrimEnd('\\', '/'))}"), T("Déchiffrer", "Decrypt"))
    {
        _opened = opened;
        _files.Columns.Add(T("Fichier", "File"), 360);
        _files.Columns.Add(T("Taille", "Size"), 90, HorizontalAlignment.Right);
        _files.Columns.Add(T("Modifié le", "Modified"), 130);
        var errors = new List<string>();
        var entries = WorkProgressForm.Run(null, T("Lecture du dossier", "Reading the folder"), null, _ => opened.Folder.List(errors), quick: true);
        foreach (var e in entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
            _files.Items.Add(new ListViewItem([e.Name, T($"{Math.Max(1, e.Length / 1024):N0} Ko", $"{Math.Max(1, e.Length / 1024):N0} KB"), e.Modified.ToLocalTime().ToString("dd/MM/yyyy HH:mm")]) { Tag = e });
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(600, 0),
            Text = T($"Ouvert avec « {opened.Label} ». Cochez seulement les fichiers nécessaires : chacun fait l'objet d'un avis aux administrateurs.",
                     $"Opened with \"{opened.Label}\". Tick only the files you need: each one is reported to the administrators."),
        });
        AddFull(_files);
        var all = new LinkLabel { Text = T("Tout cocher", "Tick all"), AutoSize = true };
        all.LinkClicked += (_, _) => { foreach (ListViewItem i in _files.Items) i.Checked = true; };
        AddFull(all);
        if (errors.Count > 0) AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Warning, Text = T($"{errors.Count} élément(s) illisible(s), non proposé(s).", $"{errors.Count} unreadable item(s), not offered.") });
        _dest.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), T("Fichiers récupérés", "Recovered files"));
        var browse = new Button { Text = T("Parcourir…", "Browse…"), AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dlg = new FolderBrowserDialog { Description = T("Où mettre les fichiers déchiffrés ?", "Where to put the decrypted files?"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
            if (dlg.ShowDialog(this) == DialogResult.OK) _dest.Text = dlg.SelectedPath;
        };
        AddRow(T("Enregistrer dans :", "Save in:"), _dest, browse);
    }

    public int Done { get; private set; }
    public bool Delivered { get; private set; } = true;
    public string? Destination { get; private set; }
    public List<string> Failed { get; } = [];

    protected override bool Accept()
    {
        var chosen = _files.CheckedItems.Cast<ListViewItem>().Select(i => (RemoteEntry)i.Tag!).ToList();
        if (chosen.Count == 0) throw new ArgumentException(T("Cochez au moins un fichier.", "Tick at least one file."));
        var dest = _dest.Text.Trim();
        if (dest.Length == 0 || !Path.IsPathFullyQualified(dest)) throw new ArgumentException(T("Choisissez où enregistrer les fichiers.", "Choose where to save the files."));
        Directory.CreateDirectory(dest);
        Destination = dest;
        WorkProgressForm.Run(this, T("Récupération des fichiers", "Recovering the files"), null, f =>
        {
            var folderId = _opened.Folder.Journal.Current.FolderId;
            var counter = new Core.Text.ProgressCounter(f.Display, chosen.Sum(e => e.Length + 1), chosen.Count);
            for (int i = 0; i < chosen.Count && !f.Stopped; i++)
            {
                var entry = chosen[i];
                counter.Begin(i, entry.Name, entry.Length, entry.Length + 1);
                try
                {
                    // L'avis part (ou attend sur le poste) AVANT tout déchiffrement de contenu.
                    var notice = RecoveryNotices.Create(folderId, _opened.Key, _opened.Label, entry.Name, _opened.Reason);
                    if (!RecoveryNotices.Deliver(_opened.Share, notice)) Delivered = false;
                    var target = Path.Combine(dest, Path.Combine(entry.Name.Split('/').Select(Safe).ToArray()));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    var tmp = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.tmp");
                    try
                    {
                        using (var output = File.Create(tmp)) _opened.Folder.DecryptTo(entry.FileId, new Core.Text.ProgressWriteStream(output, counter.Add));
                        File.Move(tmp, target, overwrite: true);
                    }
                    finally { if (File.Exists(tmp)) File.Delete(tmp); }
                    File.SetLastWriteTimeUtc(target, entry.Modified.UtcDateTime);
                    Core.Files.FileMarking.Apply(target, entry.Marks);
                    Done++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException)
                {
                    Failed.Add($"{entry.Name} : {ex.Message}");
                    Program.Log($"[Récupération] {entry.Name} : {ex}");
                }
                counter.End();
            }
            int left = chosen.Count - Done - Failed.Count;
            if (left > 0) Failed.Add(T($"{left} fichier(s) non traité(s) : arrêt demandé", $"{left} file(s) not processed: stopped"));
            Program.Log($"[Récupération] {Done} fichier(s) déchiffré(s) avec « {_opened.Label} » ({Failed.Count} échec(s)).");
            return true;
        }, canStop: true);
        return true;
    }

    /// <summary>Un morceau de chemin sûr sous Windows (le nom vient du dossier, déjà vérifié, mais on ne sort jamais de la destination).</summary>
    private static string Safe(string part)
    {
        var clean = new string(part.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
        return clean is "" or "." or ".." ? "_" : clean;
    }
}
