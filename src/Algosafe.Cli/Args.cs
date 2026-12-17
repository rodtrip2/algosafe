using System.Security.Cryptography;
using System.Text.Json;
using Algosafe.Core.Backup;
using Algosafe.Core.Files;
using Algosafe.Core.Fleet;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using Algosafe.Core.Updates;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Cli;

/// <summary>Analyse minimale des arguments : positionnels et options --nom valeur (répétables).</summary>
internal sealed class Args
{
    private readonly List<string> _positional = [];
    private readonly List<(string Name, string Value)> _options = [];
    private readonly HashSet<string> _flags = [];
    /// <summary>Options sans valeur.</summary>
    private static readonly HashSet<string> FlagNames = ["personnel", "sans-envoi", "aucune", "cle-de-securite", "oui"];

    public Args(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && FlagNames.Contains(args[i][2..])) _flags.Add(args[i][2..]);
            else if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) throw new ArgumentException(T($"Valeur manquante pour {args[i]}.", $"Missing value for {args[i]}."));
                _options.Add((args[i][2..], args[++i]));
            }
            else _positional.Add(args[i]);
        }
    }

    public string? Positional(int i) => i < _positional.Count ? _positional[i] : null;
    public List<string> PositionalFrom(int i) => _positional.Skip(i).ToList();
    public string RequirePositional(int i, string what) => Positional(i) ?? throw new ArgumentException(T($"Argument manquant : {what}.", $"Missing argument: {what}."));
    public string? Option(string name) => _options.LastOrDefault(o => o.Name == name).Value;
    public IEnumerable<string> Options(string name) => _options.Where(o => o.Name == name).Select(o => o.Value);
    public string Require(string name) => Option(name) ?? throw new ArgumentException(T($"Option manquante : --{name}.", $"Missing option: --{name}."));
    public bool Flag(string name) => _flags.Contains(name);
}
