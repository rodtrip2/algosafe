using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Remettre le dossier à une date… » (0.50.0) : choix de la date, aperçu de ce qui changera, confirmation. L'application
/// se fait ensuite en arrière-plan (<see cref="FolderRollback"/>).
/// </summary>
internal sealed class RollbackDialog : SimpleDialog
{
    private readonly FolderAgent _agent;
    private readonly DateTimePicker _at = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy HH:mm", Width = 200 };

    public RollbackDialog(FolderAgent agent) : base(T($"Remettre « {agent.Name} » à une date", $"Put \"{agent.Name}\" back to a date"), T("Voir ce qui changera…", "See what will change…"))
    {
        _agent = agent;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Après un rançongiciel ou une grosse erreur : chaque fichier modifié depuis cette date reprend la version qu'il avait alors, "
                     + "et les éléments supprimés depuis sortent de la corbeille, pour tout le monde. Rien n'est détruit : les versions remplacées "
                     + "restent dans « Versions précédentes », et les fichiers créés depuis restent en place.",
                     "After ransomware or a big mistake: every file changed since that date goes back to the version it had then, "
                     + "and the items deleted since come out of the recycle bin, for everyone. Nothing is destroyed: the replaced versions "
                     + "stay in \"Previous versions\", and the files created since stay in place."),
        });
        _at.Value = DateTime.Now.AddHours(-1);
        _at.MaxDate = DateTime.Now;
        AddRow(T("Date et heure :", "Date and time:"), _at);
    }

    public RollbackPlan? Plan { get; private set; }

    protected override bool Accept()
    {
        var at = new DateTimeOffset(_at.Value);
        var plan = WorkProgressForm.Run(this, T("Recherche des versions de cette date", "Looking for the versions of that date"),
            T("Rien n'est modifié.", "Nothing is changed."), _ => _agent.PlanRollback(at), quick: true);
        if (plan is null) throw new IOException(T("Partage injoignable : réessayez quand le dossier est relié.", "Share unreachable: try again when the folder is connected."));
        if (plan.Versions.Count == 0 && plan.FromTrash.Count == 0)
            throw new InvalidOperationException(T("Rien n'a changé depuis cette date (ou les versions de cette époque ne sont plus gardées).", "Nothing changed since that date (or the versions from that time are no longer kept)."));
        if (MessageBox.Show(this, FolderRollback.Describe(plan) + T("\n\nContinuer ?", "\n\nContinue?"), Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return false;
        Plan = plan;
        return true;
    }
}
