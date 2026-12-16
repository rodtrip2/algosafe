using System.Security.Cryptography;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>Un code que la personne peut essayer : clé de récupération, dossier personnel, identité sans domaine.</summary>
internal sealed record CodeTarget(string Id, string Label, Action<string> Check)
{
    public override string ToString() => Label;
}

/// <summary>
/// « Tester mes codes de récupération… » (0.50.0) : essaie un code papier sans rien ouvrir ni changer, pour découvrir un code
/// faux ou une clé USB perdue avant le jour où l'on en a besoin. Un essai réussi est retenu un an (rappel ensuite).
/// </summary>
internal sealed class TestCodesDialog : SimpleDialog
{
    private readonly ComboBox _target = new() { Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly Button _browse = new() { Text = T("Autre fichier…", "Other file…"), AutoSize = true };
    private readonly TextBox _code = new() { Width = 420, Font = new Font(FontFamily.GenericMonospace, 10f) };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(560, 0) };

    public TestCodesDialog(IReadOnlyList<CodeTarget> targets, CodeChecks checks, string checksPath)
        : base(T("Tester mes codes de récupération", "Test my recovery codes"), T("Tester", "Test"))
    {
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Essayez votre code papier maintenant, plutôt que de découvrir qu'il est faux le jour où vous en aurez besoin. "
                     + "Rien n'est ouvert ni modifié : Algosafe vérifie seulement que le code est le bon.",
                     "Try your paper code now, rather than discovering it is wrong on the day you need it. "
                     + "Nothing is opened or changed: Algosafe only checks that the code is right."),
        });
        foreach (var t in targets) _target.Items.Add(t);
        AddRow(T("Code à tester :", "Code to test:"), _target, _browse);
        AddRow(T("Code papier :", "Paper code:"), _code);
        AddFull(_result);
        _target.SelectedIndexChanged += (_, _) => Describe();
        if (_target.Items.Count > 0) _target.SelectedIndex = 0;
        _browse.Click += (_, _) =>
        {
            using var f = new OpenFileDialog { Filter = T("Clé privée de récupération (*.prive.json)|*.prive.json|Tous les fichiers|*.*", "Recovery private key (*.prive.json)|*.prive.json|All files|*.*"), CheckFileExists = true };
            if (f.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                var file = RecoveryKeyFiles.ReadPrivate(f.FileName);
                var t = new CodeTarget(CodeChecks.IdOf(file), T($"Clé de récupération « {file.Label} » ({Path.GetFileName(f.FileName)})", $"Recovery key \"{file.Label}\" ({Path.GetFileName(f.FileName)})"),
                    code => CodeChecks.TestRecoveryKey(file, code));
                _target.Items.Add(t);
                _target.SelectedItem = t;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                Status.Text = ex.Message;
            }
        };
        _checks = checks;
        _checksPath = checksPath;
    }

    private readonly CodeChecks _checks;
    private readonly string _checksPath;

    private void Describe()
    {
        _result.ForeColor = SystemColors.ControlText;
        _result.Text = _target.SelectedItem is CodeTarget t && _checks.Tested.TryGetValue(t.Id, out var at)
            ? T($"Dernier essai réussi : {at.ToLocalTime():dd/MM/yyyy}.", $"Last successful test: {at.ToLocalTime():dd/MM/yyyy}.")
            : T("Jamais essayé sur ce poste.", "Never tested on this PC.");
    }

    protected override bool Accept()
    {
        if (_target.SelectedItem is not CodeTarget t) throw new ArgumentException(T("Choisissez le code à tester (ou « Autre fichier… »).", "Choose the code to test (or \"Other file…\")."));
        if (_code.Text.Trim().Length == 0) throw new ArgumentException(T("Saisissez le code papier.", "Enter the paper code."));
        UseWaitCursor = true;
        try
        {
            t.Check(_code.Text);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or CryptographicException)
        {
            Program.Log($"[Codes] Essai manqué : {t.Label}.");
            _result.ForeColor = Theme.Warning;
            _result.Text = T("Ce code n'est pas le bon. Vérifiez la saisie ; si vous ne retrouvez pas le bon code, faites-en refaire un "
                             + "(nouvelle clé de récupération ou nouveau code) tant que vous avez encore accès à vos dossiers.",
                             "This code is not the right one. Check what you typed; if you cannot find the right code, have a new one made "
                             + "(new recovery key or new code) while you still have access to your folders.");
            return false;
        }
        finally { UseWaitCursor = false; }
        _checks.Succeeded(t.Id, DateTimeOffset.UtcNow);
        try { _checks.Save(_checksPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Program.Log("[Codes] " + ex.Message); }
        Program.Log($"[Codes] Essai réussi : {t.Label}.");
        _code.Text = "";
        _result.ForeColor = Theme.Ok;
        _result.Text = T("Code correct. Gardez-le toujours au même endroit, à l'abri. Algosafe vous proposera de le réessayer dans un an.",
                         "Correct code. Keep it in the same safe place. Algosafe will suggest testing it again in a year.");
        return false; // la fenêtre reste ouverte pour essayer d'autres codes
    }
}
