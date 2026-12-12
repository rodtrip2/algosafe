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

// Commandes « licence ».
public static partial class Program
{
    private static int CheckLicence(Args a)
    {
        var path = a.RequirePositional(2, T("fichier de licence", "licence file"));
        var status = Algosafe.Core.Licensing.Licences.Check(EditorKeys.Pinned, ShareLimits.ReadAllBytes(path, 64 * 1024),
            a.Option("application") ?? Algosafe.Core.Licensing.LicenceTerms.Windows, DateOnly.FromDateTime(DateTime.Today), path);
        foreach (var line in status.Details()) Console.WriteLine(line);
        return status.Valid ? 0 : 1;
    }

    private static int InstallLicence(Args a)
    {
        var target = Algosafe.Core.Licensing.Licences.Install(a.RequirePositional(2, T("fichier de licence", "licence file")), EditorKeys.Pinned,
            Algosafe.Core.Licensing.LicenceTerms.Windows, DateOnly.FromDateTime(DateTime.Today));
        Console.WriteLine(T($"Licence installée : {target}", $"Licence installed: {target}"));
        return 0;
    }

    private static int LicenceState(Args a)
    {
        var status = Algosafe.Core.Licensing.Licences.Find(EditorKeys.Pinned, Algosafe.Core.Licensing.LicenceTerms.Windows,
            DateOnly.FromDateTime(DateTime.Today), a.Options("dossier"));
        foreach (var line in status.Details()) Console.WriteLine(line);
        return 0;
    }

    private static int RequestLicence(Args a)
    {
        var apps = (a.Option("applications") ?? "windows").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (apps.Any(x => x is not ("windows" or "android"))) throw new ArgumentException(T("--applications : windows, android ou windows,android.", "--applications: windows, android or windows,android."));
        if (!int.TryParse(a.Require("postes"), out var seats)) throw new ArgumentException(T("--postes : nombre attendu.", "--postes: number expected."));
        var request = Algosafe.Core.Licensing.LicenceRequest.Create(a.Require("titulaire"), a.Option("nom") ?? "", a.Require("email"), a.Require("statut"), seats,
            apps.Contains("windows"), apps.Contains("android"), a.Option("type") ?? Algosafe.Core.Licensing.LicenceTerms.Free, a.Option("message") ?? "",
            "Windows (ligne de commande) " + (typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?"), DateOnly.FromDateTime(DateTime.Today));
        Console.WriteLine(T($"À : {Algosafe.Core.Licensing.LicenceRequest.Address}", $"To: {Algosafe.Core.Licensing.LicenceRequest.Address}"));
        Console.WriteLine(T("Objet : ", "Subject: ") + request.EmailSubject());
        Console.WriteLine();
        Console.WriteLine(request.EmailBody());
        return 0;
    }
}
