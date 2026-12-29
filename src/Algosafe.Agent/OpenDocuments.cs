using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Algosafe.Core.Files;
using Algosafe.Core.Sync;

namespace Algosafe.Agent;

/// <summary>Fichier ouvert par un programme, avec ce qu'on a pu apprendre de lui.</summary>
/// <param name="Program">Programme de ce poste qui l'a ouvert (null : inconnu, ou sur un autre poste).</param>
/// <param name="Windows">Fenêtres de ce poste qui montrent ce document : on peut leur demander de se fermer.</param>
/// <param name="Owner">Personne nommée par la suite bureautique.</param>
internal sealed record OpenDocument(AccessItem Item, string? Program, IReadOnlyList<nint> Windows, string? Owner);

/// <summary>
/// Qui tient un fichier ? Sur ce poste : la fenêtre dont le titre porte le nom du document, sinon le gestionnaire de
/// redémarrage de Windows. Ailleurs : seulement le nom laissé par la suite bureautique (<see cref="DocumentOwner"/>).
/// Fermer un fichier ouvert sur un autre poste demande d'être administrateur du serveur et perdrait ce qui n'est pas
/// enregistré : Algosafe ne le fait pas.
/// </summary>
internal static class OpenDocuments
{
    /// <summary>Au-delà, seuls les titres de fenêtres sont comparés : chaque question au gestionnaire de redémarrage prend du temps.</summary>
    private const int MaxRestartManager = 40;

    private static readonly string[] Office = ["WINWORD", "EXCEL", "POWERPNT", "VISIO", "WINPROJ", "MSPUB", "soffice.bin"];

    /// <summary>Le titre d'un navigateur ou de l'Explorateur peut porter ce nom sans tenir le fichier, et le fermer emporterait le reste.</summary>
    private static readonly string[] Ignored = ["explorer", "msedge", "chrome", "firefox", "brave", "opera", "iexplore", "msedgewebview2"];

    public static List<OpenDocument> Find(IReadOnlyList<AccessItem> items, Action? step = null, CancellationToken cancel = default)
    {
        var windows = VisibleWindows();
        var result = new List<OpenDocument>();
        for (int i = 0; i < items.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var leaf = Path.GetFileName(items[i].PhysicalPath);
            var mine = DocumentOwner.IsMarker(leaf) ? [] : windows.Where(w => Shows(w.Title, leaf, Office.Contains(w.Process, StringComparer.OrdinalIgnoreCase))).ToList();
            var program = mine.Count > 0 ? ProgramName(mine[0].Pid) : i < MaxRestartManager ? Holder(items[i].PhysicalPath) : null;
            result.Add(new OpenDocument(items[i], program, mine.Select(w => w.Handle).ToList(), DocumentOwner.Of(items[i].PhysicalPath)));
            step?.Invoke();
        }
        return result;
    }

    /// <summary>
    /// Demande aux fenêtres de se fermer, comme un clic sur leur croix : le programme propose d'enregistrer et peut refuser.
    /// Aucun programme n'est arrêté de force.
    /// </summary>
    public static void AskToClose(IEnumerable<OpenDocument> documents)
    {
        foreach (var window in documents.SelectMany(d => d.Windows).Distinct())
        {
            SetForegroundWindow(window); // sa question « Enregistrer ? » ne doit pas rester cachée derrière une autre fenêtre
            PostMessageW(window, 0x0010 /* WM_CLOSE */, 0, 0);
        }
    }

    /// <summary>
    /// Le titre désigne-t-il ce fichier ? Nom complet avec son extension ; dans une suite bureautique, aussi le nom seul en
    /// début de titre (Windows masque souvent les extensions).
    /// </summary>
    internal static bool Shows(string title, string leaf, bool office)
    {
        for (int at = title.IndexOf(leaf, StringComparison.OrdinalIgnoreCase); at >= 0; at = title.IndexOf(leaf, at + 1, StringComparison.OrdinalIgnoreCase))
            // « budget.xlsx » n'est ni « mon budget.xlsx » ni « budget.xlsx2 ».
            if (StartsName(title, at) && (at + leaf.Length == title.Length || !char.IsLetterOrDigit(title[at + leaf.Length]))) return true;
        var stem = Path.GetFileNameWithoutExtension(leaf);
        return office && stem.Length > 0 && title.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
            && (title.Length == stem.Length || title[stem.Length..].TrimStart() is ['-' or '–' or '—' or '[' or '(', ..] && title[stem.Length] == ' ');
    }

    /// <summary>Le nom commence-t-il ici : début du titre, dossier (« \ »), marque « modifié » (« * ») ou séparateur ?</summary>
    private static bool StartsName(string title, int at)
    {
        var before = title[..at];
        return before.Length == 0 || before[^1] is '\\' or '/' or '*' or '"' or '«' or '[' or '(' || before.TrimEnd() is "" or [.., '-' or '–' or '—' or ':' or '«' or '*'];
    }

    private readonly record struct Window(nint Handle, int Pid, string Process, string Title);

    private static List<Window> VisibleWindows()
    {
        var found = new List<Window>();
        var names = new Dictionary<int, string>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle)) return true;
            var text = new char[512];
            int length = GetWindowTextW(handle, text, text.Length);
            if (length == 0) return true;
            GetWindowThreadProcessId(handle, out var pid);
            if (pid == Environment.ProcessId) return true;
            if (!names.TryGetValue(pid, out var name)) names[pid] = name = ProcessName(pid);
            if (!Ignored.Contains(name, StringComparer.OrdinalIgnoreCase)) found.Add(new Window(handle, pid, name, new string(text, 0, length)));
            return true;
        }, 0);
        return found;
    }

    private static string ProcessName(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.ProcessName; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; } // terminé entre-temps
    }

    /// <summary>« Microsoft Excel » plutôt que « EXCEL ».</summary>
    private static string ProgramName(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            var name = p.ProcessName;
            try { return p.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } d ? d.Trim() : name; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return name; }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return ""; }
    }

    /// <summary>Programme de ce poste qui tient le fichier, d'après le gestionnaire de redémarrage de Windows (null s'il ne sait pas).</summary>
    internal static string? Holder(string path)
    {
        if (RmStartSession(out var session, 0, new char[33]) != 0) return null;
        try
        {
            if (RmRegisterResources(session, 1, [path], 0, null, 0, null) != 0) return null;
            uint count = 8;
            var infos = new RmProcessInfo[count];
            if (RmGetList(session, out _, ref count, infos, out _) != 0) return null;
            return infos.Take((int)count).Where(p => p.Process.Pid != Environment.ProcessId)
                .Select(p => ProgramName(p.Process.Pid) is { Length: > 0 } name ? name : p.AppName).FirstOrDefault(n => !string.IsNullOrEmpty(n));
        }
        finally { _ = RmEndSession(session); }
    }

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, [Out] char[] text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RmUniqueProcess { public int Pid; public FILETIME Started; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RmProcessInfo
    {
        public RmUniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int Type;
        public uint Status;
        public uint TerminalSession;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmStartSession(out uint session, int flags, [Out] char[] key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, RmUniqueProcess[]? processes, uint services, string[]? serviceNames);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcessInfo[] infos, out uint reasons);
    [DllImport("rstrtmgr.dll")] private static extern int RmEndSession(uint session);
}
