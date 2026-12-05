using Algosafe.Core.Files;
using Algosafe.Core.Invitations;
using Algosafe.Core.Keys;

namespace Algosafe.Mobile.Pages;

/// <summary>
/// Accepter une invitation reçue par message : le fichier .algosafe-invitation et le code reçu par un autre moyen.
/// La réponse (fiche publique du téléphone) est déposée dans le dossier, puis envoyée ; l'agent de la personne qui
/// invite ajoute le téléphone au dossier.
/// </summary>
public sealed class InvitationPage : ContentPage
{
    private Invitation? _invitation;

    public InvitationPage()
    {
        Title = "Invitation";
        var file = new Label { Text = "Aucun fichier choisi." };
        var pick = new Button { Text = "Choisir le fichier d'invitation…" };
        var code = new Entry { Placeholder = "Code reçu à part (25 caractères)" };
        var accept = new Button { Text = "Accepter" };
        var status = new Label { TextColor = Colors.DarkRed };
        pick.Clicked += async (_, _) =>
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Fichier .algosafe-invitation" });
            if (result is null) return;
            try
            {
                await using var s = await result.OpenReadAsync();
                using var ms = new MemoryStream();
                await s.CopyToAsync(ms);
                if (ms.Length > 64 * 1024) throw new InvalidDataException("Fichier trop grand pour une invitation.");
                _invitation = Invitation.FromJson(ms.ToArray());
                file.Text = $"Invitation de {_invitation.InviterName}, valable jusqu'au {_invitation.Expires.LocalDateTime:dd/MM HH:mm}.";
                status.Text = "";
            }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or IOException)
            {
                status.Text = "Ce fichier n'est pas une invitation Algosafe : " + ex.Message;
            }
        };
        accept.Clicked += async (_, _) =>
        {
            status.Text = "";
            try
            {
                if (_invitation is null) throw new InvalidOperationException("Choisissez d'abord le fichier d'invitation.");
                var identity = PhoneSession.Identity ?? throw new InvalidOperationException("Créez d'abord votre identité (Mon identité…).");
                var now = DateTimeOffset.UtcNow;
                var opened = InvitationRules.Open(_invitation, code.Text ?? "", now);
                var folder = PhoneSession.Folders().FirstOrDefault(f => f.FolderId == _invitation.FolderId)
                    ?? throw new InvalidOperationException($"Le dossier « {opened.FolderName} » n'est pas dans votre stockage : demandez à {_invitation.InviterName} de vous le partager chez le fournisseur, puis synchronisez.");
                var journal = FolderJournal.Load(folder.Path);
                if (!journal.Entries[0].Hash().AsSpan().SequenceEqual(_invitation.GenesisHash))
                    throw new InvalidDataException("Le dossier trouvé ne correspond pas à l'invitation.");
                PhoneSession.Pins.Set(_invitation.FolderId, _invitation.GenesisHash);
                var response = InvitationRules.Respond(_invitation, code.Text ?? "", identity.Public, now);
                var path = InvitationRules.ResponsePath(folder.Path, _invitation.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, response.ToJson());
                PhoneSession.TryPublishIdentity();
                await PhoneSession.SyncAsync();
                await DisplayAlert("Invitation acceptée",
                    $"Votre réponse est envoyée. Vous aurez accès à « {opened.FolderName} » dès que l'Algosafe de {_invitation.InviterName} l'aura traitée (ordinateur allumé). Synchronisez ensuite.", "OK");
                await Navigation.PopAsync();
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or UnauthorizedAccessException or ArgumentException or IOException or HttpRequestException or FormatException)
            {
                status.Text = ex.Message;
            }
        };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16, Spacing = 10,
                Children = { file, pick, code, accept, status },
            },
        };
    }
}
