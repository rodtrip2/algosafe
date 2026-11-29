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
        foreach (var (thumb, subject, notAfter) in SmartCardKeyProtection.Candidates())
        {
            _thumbprints.Add(thumb);
            _cert.Items.Add(T($"{subject} (jusqu'au {notAfter:dd/MM/yyyy}, {thumb[..8]}…)", $"{subject} (until {notAfter:dd/MM/yyyy}, {thumb[..8]}…)"));
        }
        _card.Enabled = _thumbprints.Count > 0;
        if (_thumbprints.Count == 0)
            AddFull(new Label
            {
                AutoSize = true, MaximumSize = new Size(560, 0),
                Text = T("Aucune clé de sécurité trouvée. Pour une YubiKey : créez une clé RSA 2048 et un certificat dans l'emplacement PIV 9d " +
                       "(YubiKey Manager), branchez la clé, puis rouvrez cette fenêtre.",
                       "No security key found. For a YubiKey: create an RSA 2048 key and a certificate in PIV slot 9d " +
                       "(YubiKey Manager), plug in the key, then reopen this window."),
            });
        else _cert.SelectedIndex = 0;
        if (current == TpmKeyProtection.KindName && tpm) _tpm.Checked = true;
        else if (current.StartsWith(SmartCardKeyProtection.KindPrefix) && _thumbprints.IndexOf(current[SmartCardKeyProtection.KindPrefix.Length..]) is >= 0 and var i)
        { _card.Checked = true; _cert.SelectedIndex = i; }
        else _windows.Checked = true;
        _card.CheckedChanged += (_, _) => _cert.Enabled = _card.Checked;
        Load += (_, _) => _cert.Enabled = _card.Checked;
    }

    public string? Applied { get; private set; }

    protected override bool Accept()
    {
        ILocalKeyProtection to = _tpm.Checked ? new TpmKeyProtection()
            : _card.Checked ? new SmartCardKeyProtection(_thumbprints[_cert.SelectedIndex])
            : new WindowsAccountKeyProtection();
        if (to.Kind == PcIdentity.CurrentProtection) return true;
        PcIdentity.ChangeProtection(to);
        Applied = to.Kind;
        Program.Log($"Protection de l'identité sans domaine changée : {to.Kind}.");
        return true;
    }
}
