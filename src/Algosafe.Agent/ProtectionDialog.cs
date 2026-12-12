using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Protection des clés de l'identité sans domaine sur ce poste : compte Windows (par défaut), puce TPM, ou clé de sécurité
/// (YubiKey en mode PIV, carte à puce). L'identité, l'empreinte et le code papier ne changent pas.
/// </summary>
internal sealed class ProtectionDialog : SimpleDialog
{
    private readonly RadioButton _windows = new() { Text = T("Compte Windows de ce poste (aucune saisie)", "Windows account of this PC (nothing to type)"), AutoSize = true };
    private readonly RadioButton _tpm = new() { Text = T("Puce TPM de ce poste (une copie du profil Windows ne suffit plus)", "TPM chip of this PC (a copy of the Windows profile is no longer enough)"), AutoSize = true };
    private readonly RadioButton _card = new() { Text = T("Clé de sécurité ou carte à puce (code PIN demandé à l'ouverture)", "Security key or smart card (PIN asked at start)"), AutoSize = true };
    private readonly ComboBox _cert = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 420 };
    private readonly List<string> _thumbprints = [];
    private readonly List<bool> _ec = [];

    public ProtectionDialog() : base(T("Algosafe — protection de mon identité", "Algosafe — protect my identity"), T("Appliquer", "Apply"))
    {
        var current = PcIdentity.CurrentProtection ?? "compte-windows";
        AddFull(new Label
        {
            AutoSize = true, MaximumSize = new Size(560, 0),
            Text = T("Vos clés Algosafe restent sur ce poste. Choisissez ce qui les protège. Votre empreinte et votre code papier ne changent pas : " +
                   "en cas de perte de la clé de sécurité ou de changement de poste, le code papier vous rend votre identité.",
                   "Your Algosafe keys stay on this PC. Choose what protects them. Your fingerprint and paper code do not change: " +
                   "if you lose the security key or change PC, the paper code gives you back your identity."),
        });
        AddFull(_windows);
        bool tpm = TpmKeyProtection.IsAvailable();
        _tpm.Enabled = tpm;
        if (!tpm) _tpm.Text += T(" — aucune puce TPM utilisable", " — no usable TPM chip");
        AddFull(_tpm);
        AddFull(_card);
        AddRow(T("Certificat :", "Certificate:"), _cert);
        foreach (var (thumb, subject, notAfter, ec) in SmartCardKeyProtection.Candidates())
        {
            _thumbprints.Add(thumb);
            _ec.Add(ec);
            var kind = ec ? T("courbe elliptique", "elliptic curve") : "RSA";
            _cert.Items.Add(T($"{subject} ({kind}, jusqu'au {notAfter:dd/MM/yyyy}, {thumb[..8]}…)", $"{subject} ({kind}, until {notAfter:dd/MM/yyyy}, {thumb[..8]}…)"));
        }
        _card.Enabled = _thumbprints.Count > 0;
        if (_thumbprints.Count == 0)
            AddFull(new Label
            {
                AutoSize = true, MaximumSize = new Size(560, 0),
                Text = T("Aucune clé de sécurité trouvée. Pour une YubiKey : créez une clé ECC P-256 et un certificat dans l'emplacement PIV 9d " +
                       "(YubiKey Manager), branchez la clé, puis rouvrez cette fenêtre.",
                       "No security key found. For a YubiKey: create an ECC P-256 key and a certificate in PIV slot 9d " +
                       "(YubiKey Manager), plug in the key, then reopen this window."),
            });
        else _cert.SelectedIndex = 0;
        if (current.StartsWith("tpm", StringComparison.Ordinal) && tpm) _tpm.Checked = true;
        else if (current.StartsWith("cle-de-securite", StringComparison.Ordinal) && _thumbprints.IndexOf(current[(current.IndexOf(':') + 1)..]) is >= 0 and var i)
        { _card.Checked = true; _cert.SelectedIndex = i; }
        if (HardwareProtection.IsLegacy(current) && current != TpmKeyProtection.KindName)
            AddFull(new Label
            {
                AutoSize = true, MaximumSize = new Size(560, 0), ForeColor = Color.DarkOrange,
                Text = T("Votre clé de sécurité utilise un ancien chiffrement (RSA PKCS#1 v1.5). Cliquez sur « Appliquer » pour passer à OAEP-SHA256 si la clé l'accepte, " +
                       "ou mieux, choisissez un certificat à courbe elliptique.",
                       "Your security key uses an old encryption (RSA PKCS#1 v1.5). Click \"Apply\" to move to OAEP-SHA256 if the key accepts it, " +
                       "or better, choose an elliptic-curve certificate."),
            });
        else _windows.Checked = true;
        _card.CheckedChanged += (_, _) => _cert.Enabled = _card.Checked;
        Load += (_, _) => _cert.Enabled = _card.Checked;
    }

    public string? Applied { get; private set; }

    protected override bool Accept()
    {
        var current = PcIdentity.CurrentProtection;
        // Même choix qu'avant, protection déjà moderne : rien à faire (sans essai, donc sans code PIN).
        if (_windows.Checked && current == "compte-windows") return true;
        if (_tpm.Checked && current is not null && current.StartsWith("tpm", StringComparison.Ordinal) && !HardwareProtection.IsLegacy(current)) return true;
        if (_card.Checked && current is not null && current.EndsWith(_thumbprints[_cert.SelectedIndex], StringComparison.Ordinal) && !HardwareProtection.IsLegacy(current)) return true;
        ILocalKeyProtection to = _tpm.Checked ? TpmKeyProtection.Best()
            : _card.Checked ? SmartCardKeyProtection.For(_thumbprints[_cert.SelectedIndex], _ec[_cert.SelectedIndex])
            : new WindowsAccountKeyProtection();
        if (to.Kind == current) return true;
        PcIdentity.ChangeProtection(to);
        Applied = to.Kind;
        Program.Log($"Protection de l'identité sans domaine changée : {to.Kind}.");
        return true;
    }
}
