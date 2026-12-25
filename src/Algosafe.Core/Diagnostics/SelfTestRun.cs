using System.Diagnostics;
using System.Globalization;
using System.Text;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Core.Diagnostics;

public enum SelfTestOutcome { Ok, Failed, Skipped }

/// <summary>Résultat d'un essai de la batterie « Options pour les développeurs ».</summary>
public sealed record SelfTestResult(string Group, string Name, SelfTestOutcome Outcome, TimeSpan Duration, string? Detail);

/// <summary>Essai impossible sur ce poste (pas un échec) : la raison figure dans les résultats.</summary>
public sealed class SelfTestSkippedException(string reason) : Exception(reason);

/// <summary>Vérification d'un essai non satisfaite : son message suffit, sans pile d'appels.</summary>
public sealed class SelfTestFailedException(string message) : Exception(message);

/// <summary>
/// Déroulé d'une batterie d'essais : chaque essai est chronométré, un échec n'arrête pas les suivants, et le tout donne un
/// fichier de résultats lisible.
/// </summary>
public sealed class SelfTestRun(CancellationToken cancel = default)
{
    private readonly List<SelfTestResult> _results = [];
    private readonly List<(string Name, string Value)> _facts = [];
    private string _group = "";

    public IReadOnlyList<SelfTestResult> Results => _results;
    public DateTimeOffset Started { get; } = DateTimeOffset.Now;
    public CancellationToken Cancel => cancel;
    public int Passed => _results.Count(r => r.Outcome == SelfTestOutcome.Ok);
    public int Failed => _results.Count(r => r.Outcome == SelfTestOutcome.Failed);
    public int Skipped => _results.Count(r => r.Outcome == SelfTestOutcome.Skipped);
    /// <summary>La batterie a été arrêtée avant la fin.</summary>
    public bool Stopped { get; set; }
    /// <summary>Lignes ajoutées à la fin du fichier (journal technique des essais).</summary>
    public List<string> Log { get; } = [];

    /// <summary>Un essai commence (groupe, nom).</summary>
    public event Action<string, string>? Starting;
    public event Action<SelfTestResult>? Finished;

    /// <summary>Renseignement sur le poste, écrit en tête du fichier.</summary>
    public void Fact(string name, string value) => _facts.Add((name, value));

    public void Group(string name) => _group = name;

    /// <summary>
    /// Fait un essai ; <paramref name="test"/> renvoie un détail facultatif (vitesse, taille) et échoue en levant une exception.
    /// Renvoie vrai s'il a réussi.
    /// </summary>
    public bool Check(string name, Func<string?> test)
    {
        cancel.ThrowIfCancellationRequested();
        Starting?.Invoke(_group, name);
        var watch = Stopwatch.StartNew();
        var outcome = SelfTestOutcome.Ok;
        string? detail;
        try { detail = test(); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { throw; }
        catch (SelfTestSkippedException ex) { outcome = SelfTestOutcome.Skipped; detail = ex.Message; }
        catch (SelfTestFailedException ex) { outcome = SelfTestOutcome.Failed; detail = ex.Message; }
        catch (Exception ex)
        {
            outcome = SelfTestOutcome.Failed;
            detail = $"{ex.GetType().Name} : {ex.Message}";
            Log.Add($"{_group} / {name} : {ex}");
        }
        var result = new SelfTestResult(_group, name, outcome, watch.Elapsed, detail);
        _results.Add(result);
        Finished?.Invoke(result);
        return outcome == SelfTestOutcome.Ok;
    }

    public static void Require(bool condition, string message)
    {
        if (!condition) throw new SelfTestFailedException(message);
    }

    /// <summary>L'action doit être refusée par une exception de type <typeparamref name="TException"/> (ou dérivé).</summary>
    public static void Refused<TException>(Action action, string otherwise) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new SelfTestFailedException(otherwise);
    }

    public string Summary => T($"{Passed} réussi(s), {Failed} échec(s), {Skipped} non fait(s)", $"{Passed} passed, {Failed} failed, {Skipped} not run")
        + (Stopped ? T(" ; arrêté avant la fin", "; stopped before the end") : "");

    /// <summary>Contenu du fichier de résultats (les noms du poste et du compte sont masqués par l'appelant).</summary>
    public string Report(string version)
    {
        var text = new StringBuilder();
        text.AppendLine(T($"Essais d'Algosafe {version}, {Started:yyyy-MM-dd HH:mm:ss}", $"Algosafe {version} self-tests, {Started:yyyy-MM-dd HH:mm:ss}"));
        text.AppendLine(T("Résultat : ", "Result: ") + Summary);
        text.AppendLine(T($"Durée : {Seconds(DateTimeOffset.Now - Started)}", $"Duration: {Seconds(DateTimeOffset.Now - Started)}"));
        foreach (var (name, value) in _facts) text.AppendLine($"{name}{T(" : ", ": ")}{value}");
        if (Failed > 0)
        {
            text.AppendLine().AppendLine(T("Échecs", "Failures"));
            foreach (var r in _results.Where(r => r.Outcome == SelfTestOutcome.Failed)) text.AppendLine($"  {r.Group} / {r.Name}{T(" : ", ": ")}{r.Detail}");
        }
        foreach (var group in _results.GroupBy(r => r.Group))
        {
            text.AppendLine().AppendLine(group.Key);
            foreach (var r in group)
                text.AppendLine($"  {Label(r.Outcome),-9}{r.Name} ({Seconds(r.Duration)}){(string.IsNullOrEmpty(r.Detail) ? "" : T(" : ", ": ") + r.Detail)}");
        }
        if (Log.Count > 0)
        {
            text.AppendLine().AppendLine(T("--- Journal technique des essais ---", "--- Technical log of the tests ---"));
            foreach (var line in Log) text.AppendLine(line);
        }
        return text.ToString();
    }

    public static string Label(SelfTestOutcome outcome) => outcome switch
    {
        SelfTestOutcome.Ok => "OK",
        SelfTestOutcome.Failed => T("ÉCHEC", "FAILED"),
        _ => T("NON FAIT", "NOT RUN"),
    };

    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", CultureInfo.CurrentCulture) + " s";
}
