using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Chiffrement sur place d'un dossier devenu dossier Algosafe : barre de progression, arrêt possible entre deux fichiers.
/// Ce qui n'est pas chiffré reste en clair et sera signalé par l'agent (« fichiers en clair »).
/// </summary>
internal sealed class ImportForm : Form
{
    private readonly ProgressDisplay _progress = new();
    private readonly Button _stop = new() { Text = T("Arrêter", "Stop"), AutoSize = true };
    private readonly CancellationTokenSource _cancel = new();

    public FolderImport.Result? Result { get; private set; }
    public Exception? Error { get; private set; }
    public bool Stopped => _cancel.IsCancellationRequested;

    /// <param name="skip">Éléments laissés en clair à la demande de la personne (droits insuffisants, fichier ouvert).</param>
    public ImportForm(AgentConfig config, string folder, IReadOnlySet<string>? skip = null)
    {
        Text = T("Chiffrement de « ", "Encrypting \"") + Path.GetFileName(folder) + T(" »", "\"");
        Icon = AppIcons.Main;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ControlBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(460, 0),
            Text = T("Chaque fichier est chiffré, relu pour vérification, puis son original en clair est effacé du partage.",
                     "Each file is encrypted, read back to check it, then its plaintext original is erased from the share."),
        });
        layout.Controls.AddRange(_progress.Controls);
        layout.Controls.Add(_stop);
        Controls.Add(layout);
        _stop.Click += (_, _) => { _cancel.Cancel(); _stop.Enabled = false; _progress.Stopping(T("Arrêt après le fichier en cours…", "Stopping after the current file…")); };
        Shown += async (_, _) =>
        {
            // Avancement en octets, signalé aussi pendant un gros fichier, avec le temps restant (ProgressDisplay).
            var progress = _progress;
            try
            {
                Result = await Task.Run(() =>
                {
                    using var secure = ShareLayout.Open(config, folder);
                    return FolderImport.Run(secure, progress, _cancel.Token, skip);
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or System.Security.Cryptography.CryptographicException)
            {
                Program.Log($"Chiffrement du dossier {folder} : {ex}");
                Error = ex;
            }
            DialogResult = DialogResult.OK;
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _cancel.Dispose(); _progress.Dispose(); }
        base.Dispose(disposing);
    }
}
