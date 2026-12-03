using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Copie d'un code secret (code personnel, code papier) dans le presse-papiers : exclu de l'historique du presse-papiers
/// (Windows + V) et de sa synchronisation entre appareils, ignoré par les outils qui surveillent le presse-papiers,
/// puis effacé au bout de <see cref="Lifetime"/> s'il y est encore.
/// </summary>
internal static class SecureClipboard
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(45);

    private static System.Windows.Forms.Timer? _timer;
    private static string? _copied;

    /// <summary>Copie <paramref name="secret"/> ; faux si le presse-papiers est occupé par un autre programme.</summary>
    public static bool Copy(string secret)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, secret);
        // Formats reconnus par Windows (documentation « Clipboard formats ») : 0 = ne pas garder dans l'historique,
        // ne pas envoyer vers le presse-papiers dans le cloud ; le dernier, présent seul, demande aux outils de surveillance de l'ignorer.
        data.SetData("CanIncludeInClipboardHistory", Zero());
        data.SetData("CanUploadToCloudClipboard", Zero());
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", Zero());
        try { Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 100); }
        catch (System.Runtime.InteropServices.ExternalException) { return false; }
        _copied = secret;
        _timer?.Dispose();
        _timer = new System.Windows.Forms.Timer { Interval = (int)Lifetime.TotalMilliseconds };
        _timer.Tick += (_, _) => ClearNow();
        _timer.Start();
        Program.Log("Code copié dans le presse-papiers (exclu de l'historique ; effacé dans " + (int)Lifetime.TotalSeconds + " s). Le code n'est pas journalisé.");
        return true;
    }

    /// <summary>Efface le presse-papiers s'il contient encore le code copié (un texte copié depuis par l'utilisateur est laissé).</summary>
    public static void ClearNow()
    {
        _timer?.Dispose();
        _timer = null;
        var secret = _copied;
        _copied = null;
        if (secret is null) return;
        try { if (Clipboard.ContainsText() && Clipboard.GetText() == secret) Clipboard.Clear(); }
        catch (System.Runtime.InteropServices.ExternalException) { }
    }

    /// <summary>Texte affiché sous le bouton après la copie.</summary>
    public static string CopiedText => T($"Copié. Le presse-papiers sera vidé dans {(int)Lifetime.TotalSeconds} secondes ; le code n'apparaît pas dans l'historique du presse-papiers.",
                                         $"Copied. The clipboard will be cleared in {(int)Lifetime.TotalSeconds} seconds; the code does not appear in the clipboard history.");

    public static string FailedText => T("Le presse-papiers est occupé par un autre programme : réessayez.", "The clipboard is busy with another program: try again.");

    private static MemoryStream Zero() => new(new byte[4]);
}
