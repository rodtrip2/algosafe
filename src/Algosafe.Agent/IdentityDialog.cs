using Algosafe.Core.Keys;

namespace Algosafe.Agent;

/// <summary>
/// Premier lancement sur un poste hors domaine : créer son identité Algosafe, ou la retrouver sur un nouveau poste
/// avec son code papier. Les clés privées restent sur le poste, protégées par le compte Windows.
/// </summary>
internal sealed class IdentityDialog : SimpleDialog
{
    private readonly AgentConfig _config;
    private readonly RadioButton _create = new() { Text = "Créer mon identité Algosafe (première utilisation)", AutoSize = true, Checked = true };
    private readonly TextBox _name = new() { Width = 340, Text = Environment.UserName };
    private readonly RadioButton _restore = new() { Text = "Retrouver mon identité (nouveau poste, avec mon code papier)", AutoSize = true };
    private readonly TextBox _share = new() { Width = 340 };
    private readonly ComboBox _who = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly TextBox _code = new() { Width = 340 };
    private List<IdentityRecord> _records = [];
    private IdentityStore? _store;

    public IdentityDialog(AgentConfig config) : base("Algosafe — votre identité", "Continuer")
    {
        _config = config;
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = "Ce poste n'est pas dans un domaine Active Directory. Algosafe vous identifie alors par une clé créée sur ce poste. " +
                   "Les autres membres vous ajoutent à leurs dossiers après avoir vérifié votre empreinte de vive voix.",
        });
        AddFull(_create);
        AddRow("Votre nom :", _name);
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(560, 0), Text = "Un code papier vous sera remis : il permet de retrouver votre identité sur un autre poste." });
        AddFull(_restore);
        AddRow("Dossier du partage :", _share, Browse(_share, "Dossier du partage qui contient vos dossiers Algosafe"));
        AddRow("Vous êtes :", _who);
        AddRow("Code papier :", _code);
        _share.Leave += (_, _) => LoadDirectory();
        _create.CheckedChanged += (_, _) => Toggle();
        Load += (_, _) => Toggle();
    }

    /// <summary>Code papier à afficher (création seulement).</summary>
    public string? NewCode { get; private set; }
    private PcIdentityFile? _pending;

    private void Toggle()
    {
        _name.Enabled = _create.Checked;
        _share.Enabled = _who.Enabled = _code.Enabled = !_create.Checked;
    }

    /// <summary>Annuaire du partage : réglage de l'agent, ou « .algosafe-annuaire » dans le dossier choisi ou à côté.</summary>
    private IdentityStore? FindDirectory(string chosen)
    {
        if (_config.Directory is { } d) return new IdentityStore(d);
        chosen = Path.GetFullPath(chosen.TrimEnd('\\', '/'));
        foreach (var candidate in new[] { chosen, Path.Combine(chosen, ".algosafe-annuaire"), Path.Combine(Path.GetDirectoryName(chosen) ?? chosen, ".algosafe-annuaire") })
            if (Path.GetFileName(candidate) == ".algosafe-annuaire" && Directory.Exists(candidate)) return new IdentityStore(candidate);
        return null;
    }

    private void LoadDirectory()
    {
        _who.Items.Clear();
        Status.Text = "";
        if (_share.Text.Trim().Length == 0) return;
        try
        {
            _store = FindDirectory(_share.Text.Trim());
            if (_store is null) { Status.Text = "Pas d'annuaire Algosafe à cet emplacement : choisissez le dossier du partage qui contient vos dossiers."; return; }
            _records = _store.ListOffDomain().ToList();
            foreach (var r in _records) _who.Items.Add($"{r.Name} ({r.Sid[..10]}…)");
            if (_records.Count == 0) Status.Text = "Aucune identité sans domaine dans cet annuaire.";
            else _who.SelectedIndex = 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = "Annuaire illisible : " + ex.Message; }
    }

    protected override bool Accept()
    {
        var protection = new WindowsAccountKeyProtection();
        if (_create.Checked)
        {
            var (record, local, code) = OffDomainIdentity.Create(_name.Text, protection);
            _pending = new PcIdentityFile(local, record);
            NewCode = code;
            Program.Log($"Identité sans domaine créée : {record.Sid}.");
            return true;
        }
        if (_store is null || _who.SelectedIndex < 0) throw new InvalidOperationException("Choisissez le dossier du partage puis votre nom.");
        var chosen = _records[_who.SelectedIndex];
        var restored = OffDomainIdentity.Restore(chosen, _code.Text, protection);
        _pending = new PcIdentityFile(restored, chosen);
        Program.Log($"Identité sans domaine retrouvée avec le code papier : {chosen.Sid}.");
        return true;
    }

    /// <summary>
    /// Affiche le code papier (création) puis enregistre l'identité sur ce poste. Le fichier n'est écrit qu'après
    /// confirmation que le code a été recopié : sans code, l'identité ne pourrait pas être retrouvée ailleurs.
    /// </summary>
    public void Finish()
    {
        if (_pending is null) return;
        if (NewCode is { } code)
        {
            using var c = new PersonalCodeDialog(code, "Votre code papier — Algosafe",
                "Recopiez ce code sur papier et gardez-le en lieu sûr. Il vous permettra de retrouver votre identité Algosafe sur un autre poste " +
                "(ou après réinstallation de Windows). Il ne sera plus jamais affiché.");
            c.ShowDialog();
        }
        PcIdentity.Save(_pending);
        _pending = null;
    }
}
