using Algosafe.Core.Sync;

namespace Algosafe.Mobile.Pages;

/// <summary>Contenu d'un dossier Algosafe : sous-dossiers et fichiers ; un fichier s'ouvre déchiffré dans une autre application.</summary>
public sealed class FolderPage : ContentPage
{
    private readonly PhoneFolder _folder;
    private readonly string _path;
    private readonly VerticalStackLayout _list = new() { Spacing = 4 };
    private readonly Label _status = new() { TextColor = Colors.DarkRed };

    public FolderPage(PhoneFolder folder, string path = "")
    {
        _folder = folder;
        _path = path;
        Title = path.Length == 0 ? folder.Name : FolderPaths.Leaf(path);
        Content = new ScrollView { Content = new VerticalStackLayout { Padding = 16, Spacing = 8, Children = { _list, _status } } };
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        _list.Children.Clear();
        _status.Text = "";
        try
        {
            var (dirs, files, errors) = await Task.Run(() =>
            {
                using var f = PhoneSession.Open(_folder);
                var errs = new List<string>();
                var (d, fl) = f.Scan(errs);
                return (d, fl, errs);
            });
            foreach (var d in dirs.Where(d => FolderPaths.Same(FolderPaths.Parent(d.Path), _path)).OrderBy(d => d.Leaf, StringComparer.CurrentCultureIgnoreCase))
            {
                var b = new Button { Text = "📁 " + d.Leaf, HorizontalOptions = LayoutOptions.Fill };
                b.Clicked += async (_, _) => await Navigation.PushAsync(new FolderPage(_folder, d.Path));
                _list.Children.Add(b);
            }
            foreach (var e in files.Where(e => FolderPaths.Same(FolderPaths.Parent(e.Name), _path)).OrderBy(e => e.Leaf, StringComparer.CurrentCultureIgnoreCase))
            {
                var b = new Button { Text = $"{e.Leaf}  ·  {Size(e.Length)}  ·  {e.Modified.LocalDateTime:dd/MM/yy HH:mm}", HorizontalOptions = LayoutOptions.Fill };
                b.Clicked += async (_, _) => await OpenAsync(e);
                _list.Children.Add(b);
            }
            if (_list.Children.Count == 0) _list.Children.Add(new Label { Text = "Dossier vide.", TextColor = Colors.Gray });
            if (errors.Count > 0) _status.Text = $"{errors.Count} élément(s) illisible(s).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            _status.Text = "Ouverture impossible : " + ex.Message;
        }
    }

    private async Task OpenAsync(RemoteEntry entry)
    {
        try
        {
            var target = PlainCache.NewPath(entry.Leaf);
            await Task.Run(() =>
            {
                using var f = PhoneSession.Open(_folder);
                using var output = File.Create(target);
                f.DecryptTo(entry.FileId, output);
            });
            await Launcher.Default.OpenAsync(new OpenFileRequest(entry.Leaf, new ReadOnlyFile(target)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or System.Security.Cryptography.CryptographicException)
        {
            _status.Text = "Lecture impossible : " + ex.Message;
        }
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} o",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} Ko",
        _ => $"{bytes / 1024.0 / 1024.0:0.#} Mo",
    };
}
