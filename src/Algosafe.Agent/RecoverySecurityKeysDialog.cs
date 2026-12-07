using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « YubiKey de récupération… » (0.36.0) : ajoute ou retire les clés de sécurité FIDO2 qui ouvrent une clé de récupération
/// (responsable de service, responsable des services, dernier recours) ou le code personnel d'un dossier personnel, sans le
/// code papier. Le code est demandé une fois pour ajouter une YubiKey ; il reste valable ensuite (secours ultime).
/// </summary>
internal sealed class RecoverySecurityKeysDialog : SimpleDialog
{
    private readonly RadioButton _fileMode = new() { AutoSize = true, Checked = true, Text = T("Une clé de récupération (fichier .prive.json, sur votre clé USB)", "A recovery key (.prive.json file, on your USB drive)") };
    private readonly RadioButton _personalMode = new() { AutoSize = true, Text = T("Le code personnel d'un de mes dossiers personnels (sur le partage)", "The personal code of one of my personal folders (on the share)") };
    private readonly TextBox _path = new() { Width = 380 };
    private readonly Button _browse = new() { Text = T("Parcourir…", "Browse…"), AutoSize = true };
    private readonly ListBox _keys = new() { Width = 380, Height = 70 };
    private readonly Button _remove = new() { Text = T("Retirer", "Remove"), AutoSize = true };
    private readonly TextBox _name = new() { Width = 380 };
    private readonly TextBox _code = new() { Width = 380, Font = new Font(FontFamily.GenericMonospace, 10f) };

    public RecoverySecurityKeysDialog(string? privatePath)
        : base(T("YubiKey de récupération", "Recovery YubiKey"), T("Ajouter la YubiKey", "Add the YubiKey"))
    {
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(600, 0),
            Text = T("Une YubiKey enregistrée ici ouvre la clé de récupération sans le code papier : branchez-la, saisissez son code PIN et touchez-la. " +
                     "Le code papier reste valable : gardez-le à l'abri, c'est le secours si les YubiKeys sont perdues. Enregistrez de préférence deux YubiKeys (principale et secours).",
                     "A YubiKey registered here opens the recovery key without the paper code: plug it in, enter its PIN and touch it. " +
                     "The paper code stays valid: keep it safe, it is the fallback if the YubiKeys are lost. Preferably register two YubiKeys (main and spare)."),
        });
        if (!WindowsSecurityKey.IsAvailable())
            AddFull(new Label { AutoSize = true, MaximumSize = new Size(600, 0), ForeColor = Theme.Warning,
                Text = T("Windows ne permet pas d'utiliser une clé de sécurité ici (Windows 11 ou Windows 10 à jour nécessaire).", "Windows does not allow using a security key here (Windows 11 or an up-to-date Windows 10 needed).") });
        AddFull(_fileMode);
        AddFull(_personalMode);
        _path.Text = privatePath ?? "";
        AddRow(T("Clé :", "Key:"), _path, _browse);
        AddRow(T("YubiKeys enregistrées :", "Registered YubiKeys:"), _keys, _remove);
        AddRow(T("Nom de la YubiKey :", "YubiKey name:"), _name);
        AddRow(T("Code papier :", "Paper code:"), _code);
        _name.PlaceholderText = T("par exemple « YubiKey principale »", "for example \"Main YubiKey\"");
        _browse.Click += (_, _) => Browse();
        _remove.Click += (_, _) => Remove();
        _path.Leave += (_, _) => Reload();
        _personalMode.CheckedChanged += (_, _) => Reload();
        Reload();
    }

    /// <summary>Le fichier choisi : la clé de récupération elle-même, ou le code personnel rangé dans le dossier personnel.</summary>
    private string? PrivatePath()
    {
        var p = _path.Text.Trim();
        if (p.Length == 0) return null;
        return _personalMode.Checked ? PersonalFolder.PrivatePath(p) : p;
    }

    private void Browse()
    {
        if (_personalMode.Checked)
        {
            using var f = new FolderBrowserDialog { Description = T("Dossier personnel Algosafe, sur le partage", "Algosafe personal folder, on the share"), UseDescriptionForTitle = true };
            if (f.ShowDialog(this) == DialogResult.OK) _path.Text = f.SelectedPath;
        }
        else
        {
            using var f = new OpenFileDialog { Filter = T("Clé privée de récupération (*.prive.json)|*.prive.json|Tous les fichiers|*.*", "Recovery private key (*.prive.json)|*.prive.json|All files|*.*"), CheckFileExists = true };
            if (f.ShowDialog(this) == DialogResult.OK) _path.Text = f.FileName;
        }
        Reload();
    }

    private void Reload()
    {
        _keys.Items.Clear();
        var path = PrivatePath();
        if (path is null || !File.Exists(path)) { _remove.Enabled = false; return; }
        try
        {
            var file = RecoveryKeyFiles.ReadPrivate(path);
            foreach (var k in file.SecurityKeys ?? []) _keys.Items.Add(k.Label);
            if (_keys.Items.Count == 0) _keys.Items.Add(T("(aucune : seul le code papier ouvre cette clé)", "(none: only the paper code opens this key)"));
            _remove.Enabled = file.SecurityKeys is { Count: > 0 };
            Status.Text = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _remove.Enabled = false;
            Status.Text = ex.Message;
        }
    }

    private void Remove()
    {
        var path = PrivatePath();
        if (path is null || _keys.SelectedItem is not string label) { Status.Text = T("Choisissez la YubiKey à retirer.", "Choose the YubiKey to remove."); return; }
        if (MessageBox.Show(this, T($"Retirer la YubiKey « {label} » ? Elle n'ouvrira plus ce fichier (les anciennes copies du fichier l'acceptent encore : remplacez-les aussi).",
                                    $"Remove the YubiKey \"{label}\"? It will no longer open this file (old copies of the file still accept it: replace them too)."),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        try
        {
            RecoveryKeyFiles.RemoveSecurityKey(path, label);
            Program.Log($"[Clés] YubiKey « {label} » retirée de {path}.");
            Reload();
            Status.Text = T($"YubiKey « {label} » retirée.", $"YubiKey \"{label}\" removed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Status.Text = ex.Message;
        }
    }

    protected override bool Accept()
    {
        var path = PrivatePath() ?? throw new ArgumentException(_personalMode.Checked
            ? T("Choisissez le dossier personnel sur le partage.", "Choose the personal folder on the share.")
            : T("Choisissez le fichier de la clé de récupération (.prive.json).", "Choose the recovery key file (.prive.json)."));
        if (!File.Exists(path)) throw new FileNotFoundException(_personalMode.Checked
            ? T("Ce dossier n'a pas de code personnel (ce n'est pas un dossier personnel Algosafe).", "This folder has no personal code (it is not an Algosafe personal folder).")
            : T("Fichier introuvable : ", "File not found: ") + path);
        if (_name.Text.Trim().Length == 0) throw new ArgumentException(T("Donnez un nom à la YubiKey (par exemple « YubiKey principale »).", "Name the YubiKey (for example \"Main YubiKey\")."));
        if (_code.Text.Trim().Length == 0) throw new ArgumentException(T("Saisissez le code papier de cette clé : il prouve que vous la détenez.", "Enter this key's paper code: it proves you hold it."));
        UseWaitCursor = true;
        try
        {
            var file = RecoveryKeyFiles.AddSecurityKey(path, _code.Text, new WindowsSecurityKey(Handle), _name.Text);
            Program.Log($"[Clés] YubiKey « {_name.Text.Trim()} » ajoutée à {path} ({file.SecurityKeys!.Count} au total).");
        }
        finally { UseWaitCursor = false; }
        var personal = _personalMode.Checked;
        MessageBox.Show(this,
            T($"YubiKey « {_name.Text.Trim()} » ajoutée : elle ouvre maintenant cette clé sans le code papier. Le code papier reste valable : gardez-le.",
              $"YubiKey \"{_name.Text.Trim()}\" added: it now opens this key without the paper code. The paper code stays valid: keep it.")
            + "\n\n" + (personal
                ? T("Vos disques de sauvegarde recevront la nouvelle version à la prochaine sauvegarde.", "Your backup disks will receive the new version at the next backup.")
                : T("Recopiez ce fichier .prive.json partout où vous gardiez l'ancien (clé USB de secours, copie de secours).", "Copy this .prive.json file wherever you kept the old one (spare USB drive, safe copy).")),
            Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }
}
