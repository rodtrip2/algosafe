using System.Diagnostics;
using Algosafe.Core.Licensing;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// « Demander une licence… » (0.34.0) : la personne remplit sa demande, Algosafe prépare un e-mail vers l'éditeur dans sa
/// messagerie (mailto) et copie aussi la demande dans le presse-papiers (au cas où aucune messagerie ne s'ouvre). Rien
/// n'est envoyé par Algosafe lui-même.
/// </summary>
internal sealed class LicenceRequestDialog : SimpleDialog
{
    private readonly TextBox _licensee = new() { Width = 320, MaxLength = LicenceRequest.MaxName };
    private readonly TextBox _contact = new() { Width = 320, MaxLength = LicenceRequest.MaxName };
    private readonly TextBox _email = new() { Width = 320, MaxLength = LicenceRequest.MaxEmail };
    private readonly ComboBox _status = new() { Width = 320, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _seats = new() { Width = 100, Minimum = 1, Maximum = LicenceRequest.MaxSeats, Value = 1 };
    private readonly CheckBox _windows = new() { Text = "Windows", AutoSize = true, Checked = true };
    private readonly CheckBox _android = new() { Text = T("Android (application pour téléphone)", "Android (phone app)"), AutoSize = true };
    private readonly ComboBox _kind = new() { Width = 320, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _message = new() { Width = 320, Height = 90, Multiline = true, ScrollBars = ScrollBars.Vertical, MaxLength = LicenceRequest.MaxMessage };

    public LicenceRequestDialog() : base(T("Demander une licence Algosafe", "Request an Algosafe licence"), T("Préparer l'e-mail", "Prepare the email"))
    {
        AddFull(new Label { AutoSize = true, MaximumSize = new Size(520, 0), Text = T(
            "Algosafe prépare un e-mail de demande dans votre messagerie, adressé à " + LicenceRequest.Address + " : vous l'envoyez vous-même. " +
            "La licence signée vous sera renvoyée par e-mail ; ajoutez-la ensuite avec « Ajouter une licence… ».",
            "Algosafe prepares a request email in your mail app, addressed to " + LicenceRequest.Address + ": you send it yourself. " +
            "The signed licence will be sent back to you by email; then add it with \"Add a licence…\".") });
        AddRow(T("Titulaire (vous ou votre organisation) :", "Licensee (you or your organisation):"), _licensee);
        AddRow(T("Votre nom :", "Your name:"), _contact);
        AddRow(T("Votre adresse e-mail :", "Your email address:"), _email);
        foreach (var s in LicenceRequest.Statuses) _status.Items.Add(T(s.Fr, s.En));
        _status.SelectedIndex = 0;
        AddRow(T("Statut :", "Status:"), _status);
        AddRow(T("Postes et téléphones :", "PCs and phones:"), _seats);
        var apps = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
        apps.Controls.AddRange([_windows, _android]);
        AddRow(T("Applications :", "Applications:"), apps);
        _kind.Items.AddRange([T("Licence gratuite (expliquez pourquoi dans le message)", "Free licence (explain why in the message)"), T("Licence payante", "Paid licence")]);
        _kind.SelectedIndex = 0;
        AddRow(T("Type :", "Type:"), _kind);
        AddRow(T("Message (facultatif) :", "Message (optional):"), _message);
    }

    public LicenceRequest? Request { get; private set; }
    /// <summary>Faux si la messagerie n'a pas pu s'ouvrir (la demande reste dans le presse-papiers).</summary>
    public bool MailOpened { get; private set; }

    protected override bool Accept()
    {
        var request = LicenceRequest.Create(_licensee.Text, _contact.Text, _email.Text, LicenceRequest.Statuses[_status.SelectedIndex].Value,
            (int)_seats.Value, _windows.Checked, _android.Checked, _kind.SelectedIndex == 0 ? LicenceTerms.Free : LicenceTerms.Paid,
            _message.Text.Replace("\r\n", "\n"), "Windows " + Program.ShortVersion, DateOnly.FromDateTime(DateTime.Today));
        var text = $"À : {LicenceRequest.Address}\r\nObjet : {request.EmailSubject()}\r\n\r\n{request.EmailBody().Replace("\n", "\r\n")}";
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException ex) { Program.Log("Demande de licence : presse-papiers indisponible : " + ex.Message); }
        try
        {
            Process.Start(new ProcessStartInfo(request.MailtoUri()) { UseShellExecute = true });
            MailOpened = true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Program.Log("Demande de licence : aucune messagerie ouverte : " + ex.Message);
        }
        Program.Log($"Demande de licence préparée ({request.Id}).");
        Request = request;
        return true;
    }
}
