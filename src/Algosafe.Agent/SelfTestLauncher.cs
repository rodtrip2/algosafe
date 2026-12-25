using System.Diagnostics;
using System.Text;
using Algosafe.Core.Diagnostics;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Lance la batterie d'essais (<see cref="SelfTest"/>) dans un processus à part et suit son déroulement pour la fenêtre des réglages.
/// Les événements arrivent d'un autre fil que celui de l'interface.
/// </summary>
internal sealed class SelfTestLauncher
{
    private readonly object _gate = new();
    private readonly List<SelfTestResult> _results = [];
    private Process? _process;

    public bool Running { get { lock (_gate) return _process is not null; } }
    public bool Stopping { get; private set; }
    /// <summary>Essai en cours, ou null.</summary>
    public string? Current { get; private set; }
    public string? ResultFile { get; private set; }
    /// <summary>La batterie n'est pas allée jusqu'au fichier de résultats.</summary>
    public string? Error { get; private set; }
    public IReadOnlyList<SelfTestResult> Results { get { lock (_gate) return [.. _results]; } }

    public event Action? Changed;

    /// <param name="share">Dossier d'un vrai partage, ou null pour un partage simulé sur ce poste.</param>
    /// <param name="output">Dossier du fichier de résultats (Bureau par défaut).</param>
    /// <param name="executable">Programme à lancer (essais de la CI) ; par défaut, l'agent en cours.</param>
    public void Start(string? share, string? output = null, string? executable = null)
    {
        lock (_gate)
        {
            if (_process is not null) return;
            _results.Clear();
            Stopping = false;
            ResultFile = Error = null;
            Current = T("Démarrage…", "Starting…");
            var start = new ProcessStartInfo(executable ?? Environment.ProcessPath!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            };
            start.ArgumentList.Add(SelfTest.Command);
            start.ArgumentList.Add(SelfTest.FollowOption);
            if (output is not null) start.ArgumentList.Add(output);
            if (share is not null) { start.ArgumentList.Add(SelfTest.ShareOption); start.ArgumentList.Add(share); }
            start.Environment["ALGOSAFE_LANGUE"] = English ? "en" : "fr";
            _process = Process.Start(start)!;
            _ = Task.Run(() => Follow(_process));
        }
        Changed?.Invoke();
    }

    private void Follow(Process process)
    {
        string? other = null;
        try
        {
            while (process.StandardOutput.ReadLine() is { } line)
            {
                var f = line.Split('\t');
                switch (f[0])
                {
                    case SelfTest.StartLine when f.Length == 3: Current = $"{f[1]} : {f[2]}"; break;
                    case SelfTest.EndLine when f.Length == 5 && Enum.TryParse<SelfTestOutcome>(f[1], out var outcome):
                        lock (_gate) _results.Add(new SelfTestResult(f[2], f[3], outcome, TimeSpan.Zero, f[4].Length == 0 ? null : f[4]));
                        break;
                    case SelfTest.FileLine when f.Length == 2: ResultFile = f[1]; break;
                    default: if (line.Length > 0) other = line; break;
                }
                Changed?.Invoke();
            }
            process.WaitForExit();
        }
        catch (IOException ex) { other = ex.Message; }
        if (ResultFile is null) Error = other ?? T($"les essais se sont arrêtés sans résultat (code {process.ExitCode})", $"the tests stopped without a result (code {process.ExitCode})");
        lock (_gate) _process = null;
        Current = null;
        process.Dispose();
        Changed?.Invoke();
    }

    /// <summary>Demande l'arrêt : la batterie finit l'essai en cours, nettoie et écrit ce qu'elle a. Tuée après une minute sans réponse.</summary>
    public void Stop()
    {
        Process process;
        lock (_gate)
        {
            if (_process is null || Stopping) return;
            process = _process;
            Stopping = true;
        }
        try { process.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException) { }
        _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ =>
        {
            try { lock (_gate) if (ReferenceEquals(_process, process)) process.Kill(); }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }, TaskScheduler.Default);
        Changed?.Invoke();
    }
}
