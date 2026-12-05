using Algosafe.Core.Keys;

namespace Algosafe.Mobile.Pages;

/// <summary>Identité du téléphone : création (code papier obligatoire) ou reprise d'une identité existante.</summary>
public sealed class IdentityPage : ContentPage
{
    public IdentityPage()
    {
        Title = "Mon identité";
        var layout = new VerticalStackLayout { Padding = 16, Spacing = 10 };
        Content = new ScrollView { Content = layout };

        if (PhoneSession.Identity is { } id)
        {
            layout.Children.Add(new Label { Text = $"Nom : {id.Public.Name}", FontSize = 16 });
            layout.Children.Add(new Label { Text = "Identifiant (à lire à voix haute à la personne qui vous ajoute) :" });
            layout.Children.Add(new Label { Text = id.Public.Sid, FontFamily = "monospace", FontSize = 15 });
            layout.Children.Add(new Label { Text = "Clés protégées par le magasin de clés d'Android.", TextColor = Colors.Gray });
            return;
        }

        var name = new Entry { Placeholder = "Votre nom (prénom et nom)" };
        var create = new Button { Text = "Créer mon identité" };
        var status = new Label { TextColor = Colors.DarkRed };
        create.Clicked += async (_, _) =>
        {
            try
            {
                create.IsEnabled = false;
                var code = await Task.Run(() => PhoneSession.CreateIdentity(name.Text ?? ""));
                await DisplayAlert("Code papier", "Recopiez ce code sur papier et rangez-le en lieu sûr. Il permet de retrouver votre identité si vous perdez ce téléphone ; il ne sera plus affiché.\n\n" + code, "Je l'ai recopié");
                await Navigation.PopAsync();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                status.Text = ex.Message;
                create.IsEnabled = true;
            }
        };
        layout.Children.Add(new Label { Text = "Nouvelle identité", FontSize = 18, FontAttributes = FontAttributes.Bold });
        layout.Children.Add(name);
        layout.Children.Add(create);

        // Reprise : identité déjà créée (sur un PC ou un autre téléphone), retrouvée dans l'annuaire du stockage.
        layout.Children.Add(new Label { Text = "Identité existante", FontSize = 18, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 16, 0, 0) });
        var records = SafeList();
        if (records.Count == 0)
        {
            layout.Children.Add(new Label { Text = "Choisissez d'abord le stockage et synchronisez : les identités publiées y apparaîtront.", TextColor = Colors.Gray });
        }
        else
        {
            var picker = new Picker { Title = "Votre identité", ItemsSource = records.Select(r => $"{r.Name} — {r.Sid}").ToList() };
            var code = new Entry { Placeholder = "Code papier", Keyboard = Keyboard.Numeric };
            var restore = new Button { Text = "Retrouver mon identité" };
            restore.Clicked += async (_, _) =>
            {
                if (picker.SelectedIndex < 0) { status.Text = "Choisissez votre identité."; return; }
                try
                {
                    restore.IsEnabled = false;
                    var record = records[picker.SelectedIndex];
                    await Task.Run(() => PhoneSession.RestoreIdentity(record, code.Text ?? ""));
                    await Navigation.PopAsync();
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException or FormatException)
                {
                    status.Text = ex.Message;
                    restore.IsEnabled = true;
                }
            };
            layout.Children.Add(picker);
            layout.Children.Add(code);
            layout.Children.Add(restore);
        }
        layout.Children.Add(status);
    }

    private static List<IdentityRecord> SafeList()
    {
        try { return PhoneSession.Directory().ListOffDomain().Where(r => r.Backup is not null).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
