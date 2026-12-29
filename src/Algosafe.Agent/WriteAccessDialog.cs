using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

internal enum WriteAccessChoice { Cancel, Fix, Skip }

/// <summary>
/// Droits insuffisants découverts avant de chiffrer (demande de Roddy, 29/12) : liste des éléments, puis trois choix, modifier
/// les droits si la personne le peut, laisser ces fichiers en clair, ou tout annuler.
/// </summary>
internal sealed class WriteAccessDialog : Form
{
    public WriteAccessChoice Choice { get; private set; } = WriteAccessChoice.Cancel;

    public WriteAccessDialog(string name, IReadOnlyList<AccessIssue> issues)
    {
        int fixable = issues.Count(i => i.CanFix), others = issues.Count - fixable;
        bool root = issues.Any(i => i.Item.Kind == AccessItemKind.Root);
        Text = T("Droits insuffisants — Algosafe", "Insufficient rights — Algosafe");
        Icon = AppIcons.Main;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        BackColor = Theme.Surface;
        const int width = 640;
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false };
        layout.Controls.Add(Theme.Label(T($"Droits insuffisants sur {issues.Count} élément(s) de « {name} »", $"Insufficient rights on {issues.Count} item(s) of \"{name}\""), font: Theme.Section, maxWidth: width));
        layout.Controls.Add(Theme.Label(T("Aucun de ces fichiers n'a encore été touché. Pour remplacer un fichier par sa version chiffrée, Algosafe doit pouvoir le lire, le modifier et le supprimer. Votre compte n'a pas ces droits ici :",
                                          "None of these files has been touched yet. To replace a file with its encrypted version, Algosafe must be able to read, modify and delete it. Your account does not have these rights here:"), maxWidth: width));

        var list = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, Size = new Size(width, 190), Margin = new Padding(0, 6, 0, 8), ShowItemToolTips = true };
        list.Columns.Add(T("Élément", "Item"), 330);
        list.Columns.Add(T("Droits", "Rights"), width - 330 - SystemInformation.VerticalScrollBarWidth - 4);
        list.Items.AddRange(issues.Select(i => new ListViewItem([
            i.Item.Kind switch
            {
                AccessItemKind.Root => T("(le dossier lui-même)", "(the folder itself)"),
                AccessItemKind.Directory => i.Item.Name + T("/ (sous-dossier illisible)", "/ (unreadable subfolder)"),
                _ => i.Item.Name,
            },
            i.CanFix ? T("Vous pouvez les modifier", "You can change them") : T("Vous ne pouvez pas les modifier", "You cannot change them")]) { ToolTipText = i.Item.PhysicalPath }).ToArray());
        layout.Controls.Add(list);

        var lines = new List<string>();
        if (fixable > 0)
            lines.Add(T("• Modifier les droits : votre compte, et lui seul, reçoit le droit « Modification » sur ces éléments. Les droits des autres personnes ne changent pas.",
                        "• Change the rights: your account, and only yours, gets the \"Modify\" right on these items. Other people's rights do not change."));
        if (others > 0)
            lines.Add(T($"• {others} élément(s) : seul leur propriétaire ou l'administrateur du serveur peut en changer les droits.",
                        $"• {others} item(s): only their owner or the server administrator can change their rights."));
        lines.Add(root
            ? T("• Algosafe doit pouvoir créer des fichiers dans le dossier lui-même : sans ce droit, le chiffrement est impossible.",
                "• Algosafe must be able to create files in the folder itself: without this right, encryption is impossible.")
            : T("• Ne pas chiffrer : ces fichiers restent en clair sur le partage, lisibles par ceux qui y ont accès. Le reste est chiffré.",
                "• Do not encrypt: these files stay unencrypted on the share, readable by those who have access. The rest is encrypted."));
        layout.Controls.Add(Theme.Label(string.Join("\n", lines), maxWidth: width));

        var fix = Theme.Button(others == 0 || fixable == 0 ? T("Modifier les droits", "Change the rights") : T($"Modifier les droits ({fixable} sur {issues.Count})", $"Change the rights ({fixable} of {issues.Count})"),
            () => Close(WriteAccessChoice.Fix), primary: fixable > 0);
        fix.Enabled = fixable > 0;
        var skip = Theme.Button(T("Ne pas chiffrer ces fichiers", "Do not encrypt these files"), () => Close(WriteAccessChoice.Skip));
        skip.Enabled = !root;
        var cancel = Theme.Button(T("Annuler", "Cancel"), () => Close(WriteAccessChoice.Cancel));
        var buttons = Theme.Row(fix, skip, cancel);
        buttons.Margin = new Padding(0, 12, 0, 0);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = cancel; // pas de bouton par défaut : Entrée ne change aucun droit
    }

    private void Close(WriteAccessChoice choice)
    {
        Choice = choice;
        DialogResult = choice == WriteAccessChoice.Cancel ? DialogResult.Cancel : DialogResult.OK;
        Close();
    }
}
