namespace Algosafe.Mobile.Pages;

/// <summary>Choix du stockage : WebDAV (kDrive, Nextcloud, ownCloud, pCloud, NAS…) ; le partage réseau SMB suivra.</summary>
public sealed class StoragePage : ContentPage
{
    public StoragePage()
    {
        Title = "Stockage";
        var current = PhoneSession.Settings;
        var address = new Entry { Placeholder = "https://…/remote.php/dav/files/nom/Algosafe/", Keyboard = Keyboard.Url, Text = current?.Address };
        var user = new Entry { Placeholder = "Identifiant", Text = current?.User };
        var password = new Entry { Placeholder = "Mot de passe d'application", IsPassword = true };
        var status = new Label { TextColor = Colors.DarkRed };
        var save = new Button { Text = "Se connecter" };
        save.Clicked += async (_, _) =>
        {
            status.Text = "";
            save.IsEnabled = false;
            try
            {
                var settings = new StorageSettings("webdav", (address.Text ?? "").Trim(), (user.Text ?? "").Trim());
                if (settings.Address.Length == 0 || settings.User.Length == 0 || string.IsNullOrEmpty(password.Text))
                    throw new ArgumentException("Adresse, identifiant et mot de passe d'application obligatoires.");
                var store = await PhoneSession.OpenStoreAsync(settings, password.Text);
                try { await store.ListAsync(""); }
                finally { (store as IDisposable)?.Dispose(); }
                await PhoneSession.SaveSettingsAsync(settings, password.Text!);
                status.TextColor = Colors.Gray;
                status.Text = "Connecté. Première copie…";
                await PhoneSession.SyncAsync();
                await Navigation.PopAsync();
            }
            catch (Exception ex) when (ex is ArgumentException or UriFormatException or IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException or TaskCanceledException)
            {
                status.TextColor = Colors.DarkRed;
                status.Text = ex.Message;
            }
            finally { save.IsEnabled = true; }
        };
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16, Spacing = 10,
                Children =
                {
                    new Label { Text = "Adresse WebDAV du dossier qui contient les dossiers Algosafe." },
                    address, user, password,
                    new Label { Text = "Créez un mot de passe d'application chez le fournisseur : n'utilisez pas celui de votre compte. Le fournisseur ne voit que des fichiers chiffrés.", TextColor = Colors.Gray },
                    save, status,
                },
            },
        };
    }
}
