using Algosafe.Core.Recovery;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Création d'une clé de récupération sur le poste de son détenteur (comme <c>algosafe recuperation creer</c>) : deux fichiers
/// dans le dossier choisi, de préférence une clé USB, et le code papier de 48 chiffres affiché une seule fois.
/// </summary>
internal sealed class RecoveryKeyDialog : SimpleDialog
{
    private readonly TextBox _name = new() { Width = 360 };
    private readonly TextBox _folder = new() { Width = 360 };

    private RecoveryKeyDialog(string defaultName, bool lastResort)
        : base(lastResort ? T("Créer la clé de dernier recours", "Create the last-resort key") : T("Créer ma clé de récupération", "Create my recovery key"), T("Créer", "Create"))
    {
        _name.Text = defaultName.Contains('\\') ? defaultName[(defaultName.LastIndexOf('\\') + 1)..] : defaultName;
        _folder.Text = DriveInfo.GetDrives().FirstOrDefault(d => d.DriveType == DriveType.Removable && d.IsReady)?.RootDirectory.FullName is { } usb
            ? Path.Combine(usb, "Algosafe-cles") : "";
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = lastResort
                ? T("La clé de dernier recours est détenue par la direction et ouvre aussi les dossiers personnels. Créez-la en présence de la personne qui la détiendra : " +
                    "enregistrez-la sur sa clé USB et laissez-la seule recopier le code papier. Ne gardez aucune copie sur ce poste.",
                    "The last-resort key is held by management and also opens personal folders. Create it with the person who will hold it: " +
                    "save it on their USB drive and let them alone write down the paper code. Keep no copy on this PC.")
                : T("Votre clé de récupération permet d'ouvrir les dossiers dont vous êtes responsable si leurs membres ne le peuvent plus. " +
                     "Deux fichiers sont créés : .pub.json (à donner au responsable des services) et .prive.json (à garder, inutilisable sans le code). " +
                     "Enregistrez-les sur une clé USB que vous rangez sous clé.",
                     "Your recovery key lets you open the folders you are responsible for if their members no longer can. " +
                     "Two files are created: .pub.json (to give to the departments manager) and .prive.json (to keep, useless without the code). " +
                     "Save them on a USB drive that you keep locked away."),
        });
        AddRow(T("Nom de la clé :", "Key name:"), _name);
        AddRow(T("Enregistrer dans :", "Save in:"), _folder, Browse(_folder, T("Dossier de la clé de récupération (clé USB de préférence)", "Recovery key folder (USB drive preferably)")));
    }

    public string? PublicPath { get; private set; }
    private string? _code;

    protected override bool Accept()
    {
        if (_folder.Text.Trim().Length == 0) throw new ArgumentException(T("Choisissez où enregistrer la clé (clé USB de préférence).", "Choose where to save the key (USB drive preferably)."));
        UseWaitCursor = true;
        try
        {
            var (pub, _, code) = RecoveryKeyFiles.Create(_name.Text, _folder.Text.Trim());
            PublicPath = pub;
            _code = code;
            Program.Log($"[Récupération] Clé « {_name.Text.Trim()} » créée dans {_folder.Text.Trim()}.");
        }
        finally { UseWaitCursor = false; }
        return true;
    }

    /// <summary>Crée la clé, affiche son code papier ; renvoie le chemin du .pub.json, ou null si annulé.</summary>
    public static string? Run(IWin32Window owner, string defaultName, bool lastResort = false)
    {
        using var dlg = new RecoveryKeyDialog(defaultName, lastResort);
        if (dlg.ShowDialog(owner) != DialogResult.OK || dlg._code is null) return null;
        using (var show = new PaperCodeDialog(dlg._code, dlg.PublicPath!)) show.ShowDialog(owner);
        return dlg.PublicPath;
    }
}

/// <summary>Code papier affiché une seule fois : la fenêtre ne se ferme qu'une fois la case cochée.</summary>
internal sealed class PaperCodeDialog : Form
{
    public PaperCodeDialog(string code, string publicPath)
    {
        Text = T("Code papier de votre clé de récupération", "Paper code of your recovery key");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        Icon = AppIcons.Main;
        MaximizeBox = MinimizeBox = false;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Font = new Font(Font, FontStyle.Bold),
            Text = T("Recopiez ce code sur papier et rangez-le sous clé. Il ne sera plus jamais affiché.", "Write this code down on paper and keep it locked away. It will never be shown again.") });
        layout.Controls.Add(new TextBox { ReadOnly = true, Multiline = true, Width = 560, Height = 64, Font = new Font(FontFamily.GenericMonospace, 13f), Text = code, BorderStyle = BorderStyle.FixedSingle, BackColor = Theme.Background, TabStop = false });
        layout.Controls.Add(new Label { AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T($"Fichier à donner au responsable des services : {publicPath}", $"File to give to the departments manager: {publicPath}") });
        layout.Controls.Add(PersonalCodeDialog.CopyRow(code));
        var done = new CheckBox { AutoSize = true, Text = T("J'ai recopié le code sur papier", "I have written the code down on paper") };
        var close = new Button { Text = T("Fermer", "Close"), AutoSize = true, Enabled = false, DialogResult = DialogResult.OK };
        done.CheckedChanged += (_, _) => close.Enabled = done.Checked;
        layout.Controls.Add(done);
        layout.Controls.Add(close);
        Controls.Add(layout);
        AcceptButton = close;
    }
}
