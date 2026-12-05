namespace Algosafe.Mobile.Pages;

/// <summary>Choix du stockage : WebDAV (kDrive, Nextcloud, ownCloud, pCloud, NAS…) ou partage réseau SMB (réseau interne ou VPN).</summary>
public sealed class StoragePage : ContentPage
{
    public StoragePage()
    {
        Title = "Stockage";
        var current = PhoneSession.Settings;
        var kind = new Picker { Title = "Type de stockage", ItemsSource = new List<string> { "WebDAV (kDrive, Nextcloud…)", "Partage réseau (SMB)" }, SelectedIndex = current?.Kind == "smb" ? 1 : 0 };
        var domain = new Entry { Placeholder = "Domaine (facultatif)", Text = current?.Domain };
        var help = new Label();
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
                var settings = new StorageSettings(kind.SelectedIndex == 1 ? "smb" : "webdav", (address.Text ?? "").Trim(), (user.Text ?? "").Trim(),
                    kind.SelectedIndex == 1 && !string.IsNullOrWhiteSpace(domain.Text) ? domain.Text.Trim() : null);
                if (settings.Address.Length == 0 || settings.User.Length == 0 || string.IsNullOrEmpty(password.Text))
                    throw new ArgumentException("Adresse, identifiant et mot de passe obligatoires.");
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
        void KindChanged()
        {
            bool smb = kind.SelectedIndex == 1;
            domain.IsVisible = smb;
            address.Placeholder = smb ? @"\\serveur\partage\dossier" : "https://…/remote.php/dav/files/nom/Algosafe/";
            address.Keyboard = smb ? Keyboard.Default : Keyboard.Url;
            password.Placeholder = smb ? "Mot de passe du compte" : "Mot de passe d'application";
            help.Text = smb
                ? "Partage réseau Windows qui contient les dossiers Algosafe, joignable en Wi-Fi interne ou par VPN. Compte du domaine (ou du serveur) et son mot de passe ; les fichiers restent chiffrés."
                : "Adresse WebDAV du dossier qui contient les dossiers Algosafe. Créez un mot de passe d'application chez le fournisseur : n'utilisez pas celui de votre compte. Le fournisseur ne voit que des fichiers chiffrés.";
        }
        kind.SelectedIndexChanged += (_, _) => KindChanged();
        KindChanged();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 16, Spacing = 10,
                Children =
                {
                    kind, help, address, domain, user, password,
                    save, status,
                },
            },
        };
    }
}
