using Algosafe.Core.Files;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

internal enum OpenFilesChoice { Cancel, Retry, Skip }

/// <summary>
/// Fichiers ouverts par un programme, découverts avant de chiffrer (demande de Roddy, 29/12) : fermer le document s'il est
/// ouvert sur ce poste, réessayer une fois qu'il est fermé, le laisser en clair, ou tout annuler.
/// </summary>
internal sealed class OpenFilesDialog : Form
{
    public OpenFilesChoice Choice { get; private set; } = OpenFilesChoice.Cancel;

    /// <param name="close">Demande aux documents ouverts sur ce poste de se fermer.</param>
    public OpenFilesDialog(string name, IReadOnlyList<OpenDocument> files, Action<IEnumerable<OpenDocument>> close)
    {
        var closable = files.Where(f => f.Windows.Count > 0).ToList();
        Text = T("Fichiers ouverts — Algosafe", "Open files — Algosafe");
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
        layout.Controls.Add(Theme.Label(T($"{files.Count} fichier(s) ouvert(s) dans « {name} »", $"{files.Count} open file(s) in \"{name}\""), font: Theme.Section, maxWidth: width));
        layout.Controls.Add(Theme.Label(T("Aucun de ces fichiers n'a encore été touché. Tant qu'un programme les utilise, Algosafe ne peut pas les remplacer par leur version chiffrée :",
                                          "None of these files has been touched yet. While a program is using them, Algosafe cannot replace them with their encrypted version:"), maxWidth: width));

        var list = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, Size = new Size(width, 190), Margin = new Padding(0, 6, 0, 8), ShowItemToolTips = true };
        list.Columns.Add(T("Fichier", "File"), 300);
        list.Columns.Add(T("Ouvert par", "Open in"), width - 300 - SystemInformation.VerticalScrollBarWidth - 4);
        list.Items.AddRange(files.Select(f => new ListViewItem([f.Item.Name, Holder(f)]) { ToolTipText = f.Item.PhysicalPath }).ToArray());
        layout.Controls.Add(list);

        var lines = new List<string>();
        if (closable.Count > 0)
            lines.Add(T("• Fermer sur ce poste : chaque document se ferme normalement ; son programme vous propose d'enregistrer. Rien n'est fermé de force.",
                        "• Close on this PC: each document closes normally; its program offers to save. Nothing is forced to close."));
        if (closable.Count < files.Count)
            lines.Add(T("• Ouvert sur un autre poste : Algosafe ne peut pas le fermer. Demandez à la personne d'enregistrer et de fermer le fichier.",
                        "• Open on another PC: Algosafe cannot close it. Ask the person to save and close the file."));
        lines.Add(T("• Réessayer : vérifie de nouveau, une fois les fichiers fermés.", "• Try again: checks again, once the files are closed."));
        lines.Add(T("• Ignorer ces fichiers : ils restent en clair sur le partage. Le reste est chiffré.", "• Skip these files: they stay unencrypted on the share. The rest is encrypted."));
        layout.Controls.Add(Theme.Label(string.Join("\n", lines), maxWidth: width));
        var status = Theme.Label("", Theme.Warning, maxWidth: width);
        status.Visible = false;
        layout.Controls.Add(status);

        Button closeHere = null!;
        closeHere = Theme.Button(closable.Count == files.Count || closable.Count == 0 ? T("Fermer sur ce poste", "Close on this PC") : T($"Fermer sur ce poste ({closable.Count} sur {files.Count})", $"Close on this PC ({closable.Count} of {files.Count})"), () =>
        {
            close(closable);
            closeHere.Enabled = false;
            status.Text = T("Fermeture demandée. Si un programme vous demande d'enregistrer, répondez-lui, puis cliquez sur « Réessayer ».",
                            "Closing requested. If a program asks you to save, answer it, then click \"Try again\".");
            status.Visible = true;
        });
        closeHere.Enabled = closable.Count > 0;
        var retry = Theme.Button(T("Réessayer", "Try again"), () => Close(OpenFilesChoice.Retry), primary: true);
        var skip = Theme.Button(T("Ignorer ces fichiers", "Skip these files"), () => Close(OpenFilesChoice.Skip));
        var cancel = Theme.Button(T("Annuler", "Cancel"), () => Close(OpenFilesChoice.Cancel));
        var buttons = Theme.Row(closeHere, retry, skip, cancel);
        buttons.Margin = new Padding(0, 12, 0, 0);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        CancelButton = cancel;
    }

    private static string Holder(OpenDocument f) => (f.Program, f.Owner) switch
    {
        _ when DocumentOwner.IsMarker(f.Item.PhysicalPath) => T("Fichier temporaire d'un document ouvert", "Temporary file of an open document"),
        ({ Length: > 0 } program, { } owner) => T($"{program}, sur ce poste (au nom de {owner})", $"{program}, on this PC (as {owner})"),
        ({ Length: > 0 } program, null) => T($"{program}, sur ce poste", $"{program}, on this PC"),
        (_, { } owner) => owner,
        _ => T("Inconnu (un autre poste, sans doute)", "Unknown (probably another PC)"),
    };

    private void Close(OpenFilesChoice choice)
    {
        Choice = choice;
        DialogResult = choice == OpenFilesChoice.Cancel ? DialogResult.Cancel : DialogResult.OK;
        Close();
    }
}
