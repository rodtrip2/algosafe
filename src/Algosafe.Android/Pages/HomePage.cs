using Algosafe.Core.Keys;

namespace Algosafe.Mobile.Pages;

/// <summary>Accueil : identité, stockage, synchronisation et dossiers.</summary>
public sealed class HomePage : ContentPage
{
    private readonly Label _identity = new() { FontSize = 15 };
    private readonly Label _storage = new() { FontSize = 15 };
    private readonly Label _status = new() { FontSize = 13, TextColor = Colors.Gray };
    private readonly VerticalStackLayout _folders = new() { Spacing = 6 };
    private readonly Button _sync = new() { Text = "Synchroniser" };

    public HomePage()
    {
        Title = "Algosafe";
        var identityButton = new Button { Text = "Mon identité…" };
        identityButton.Clicked += async (_, _) => await Navigation.PushAsync(new IdentityPage());
        var storageButton = new Button { Text = "Stockage…" };
        storageButton.Clicked += async (_, _) => await Navigation.PushAsync(new StoragePage());
        var inviteButton = new Button { Text = "Ouvrir une invitation…" };
        inviteButton.Clicked += async (_, _) => await Navigation.PushAsync(new InvitationPage());
        _sync.Clicked += async (_, _) => await SyncAsync();

        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16, Spacing = 10,
                Children =
                {
                    _identity, identityButton,
                    _storage, storageButton,
                    _sync, _status,
                    new Label { Text = "Dossiers", FontSize = 18, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 12, 0, 0) },
                    _folders,
                    inviteButton,
                },
            },
        };
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Refresh();
    }

    private void Refresh()
    {
        var id = PhoneSession.Identity;
        _identity.Text = id is null ? "Pas encore d'identité sur ce téléphone." : $"Identité : {id.Public.Name}\n{id.Public.Sid}";
        var s = PhoneSession.Settings;
        _storage.Text = s is null ? "Aucun stockage choisi." : $"Stockage {s.Kind.ToUpperInvariant()} : {s.Address}";
        _sync.IsEnabled = s is not null;
        _folders.Children.Clear();
        var folders = PhoneSession.Folders();
        if (folders.Count == 0)
            _folders.Children.Add(new Label { Text = s is null ? "Choisissez un stockage, puis synchronisez." : "Aucun dossier Algosafe trouvé : synchronisez, ou demandez une invitation.", TextColor = Colors.Gray });
        foreach (var f in folders)
        {
            var b = new Button
            {
                Text = f.MyRole is { } role ? $"{f.Name} ({role.ToDisplay()})" : $"{f.Name} (pas membre)",
                IsEnabled = f.MyRole is not null,
                HorizontalOptions = LayoutOptions.Fill,
            };
            b.Clicked += async (_, _) => await Navigation.PushAsync(new FolderPage(f));
            _folders.Children.Add(b);
        }
    }

    private async Task SyncAsync()
    {
        _sync.IsEnabled = false;
        _status.Text = "Synchronisation…";
        try
        {
            var r = await PhoneSession.SyncAsync();
            _status.Text = $"À jour ({DateTime.Now:HH:mm}) : {r.Downloaded} reçu(s), {r.Uploaded} envoyé(s)"
                + (r.Conflicts > 0 ? $", {r.Conflicts} conflit(s)" : "") + (r.Errors.Count > 0 ? $"\n{string.Join("\n", r.Errors.Take(3))}" : "");
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or TaskCanceledException)
        {
            _status.Text = "Synchronisation impossible : " + ex.Message;
        }
        finally
        {
            _sync.IsEnabled = true;
            Refresh();
        }
    }
}
