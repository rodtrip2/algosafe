using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Algosafe.Core;
using Algosafe.Core.Diagnostics;
using Algosafe.Core.Keys;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Batterie d'essais de « Options pour les développeurs » : <c>algosafe-agent essais [dossier des résultats] [--partage dossier]</c>.
/// <para>
/// Elle tourne dans un processus à part, à côté de l'agent, avec ses propres données (<see cref="LocalData.Isolate"/>), une identité
/// et des fichiers fictifs : les dossiers reliés, les clés, les épingles et les réglages du poste ne sont ni lus par les essais, ni
/// modifiés. Tout est effacé à la fin ; les restes d'une batterie interrompue le sont au lancement suivant.
/// </para>
/// </summary>
internal static class SelfTest
{
    public const string Command = "essais", CopyCommand = "essais-copier", FollowOption = "--suivi", ShareOption = "--partage";
    /// <summary>Lignes envoyées à la fenêtre des réglages (<see cref="SelfTestLauncher"/>), champs séparés par des tabulations.</summary>
    public const string StartLine = "DEBUT", EndLine = "FIN", FileLine = "FICHIER";
    private const string Prefix = "algosafe-essais-", RemoteNote = "partage-distant.txt", LocalName = "Explorateur";

    /// <summary>0 : tout est réussi ; 1 : au moins un échec, ou batterie arrêtée ; 2 : pas lancée.</summary>
    public static int Run(string[] args)
    {
        bool follow = args.Contains(FollowOption);
        if (!follow) AttachConsole(-1);
        using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        if (!follow) output.WriteLine();
        using var mutex = new Mutex(true, @"Local\Algosafe-essais", out bool first);
        if (!first)
        {
            output.WriteLine(T("Des essais sont déjà en cours sur ce poste.", "Self-tests are already running on this PC."));
            return 2;
        }
        string? chosenShare = null, results = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == ShareOption && i + 1 < args.Length) chosenShare = Path.GetFullPath(args[++i]);
            else if (args[i] != FollowOption) results = Path.GetFullPath(args[i]);
        }
        results ??= Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        using var stop = new CancellationTokenSource();
        if (follow) StopWhenInputCloses(stop);
        var run = new SelfTestRun(stop.Token);
        run.Starting += (group, name) => output.WriteLine(follow ? Line(StartLine, group, name) : $"{group} / {name}…");
        run.Finished += r => output.WriteLine(follow ? Line(EndLine, r.Outcome.ToString(), r.Group, r.Name, r.Detail ?? "") : $"  {SelfTestRun.Label(r.Outcome)}{(r.Detail is null ? "" : " : " + r.Detail)}");

        var masker = Masker(chosenShare);
        Facts(run, chosenShare);
        Battery(run, chosenShare);

        Directory.CreateDirectory(results);
        var file = Path.Combine(results, $"{Prefix}{run.Started:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(file, masker.Mask(run.Report(Program.ShortVersion)), new UTF8Encoding(true));
        output.WriteLine(follow ? Line(FileLine, file) : $"{run.Summary}{Environment.NewLine}{file}");
        return run.Failed == 0 && !run.Stopped ? 0 : 1;
    }

    private static string Line(params string[] fields) => string.Join('\t', fields.Select(f => f.ReplaceLineEndings(" ").Replace('\t', ' ')));

    /// <summary>Fenêtre fermée, « Arrêter » ou agent quitté : l'entrée se ferme, la batterie s'arrête et nettoie.</summary>
    private static void StopWhenInputCloses(CancellationTokenSource stop) => new Thread(() =>
    {
        try { using var input = Console.OpenStandardInput(); while (input.ReadByte() >= 0) { } }
        catch (IOException) { }
        try { stop.Cancel(); } catch (ObjectDisposedException) { }
    })
    { IsBackground = true }.Start();

    private static ReportMasker Masker(string? chosenShare)
    {
        var masker = new ReportMasker();
        masker.AddSecret(Environment.MachineName, "[poste]");
        masker.AddSecret(Environment.UserName, "[utilisateur]");
        masker.AddSecret(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "[profil]");
        if (Environment.UserDomainName != Environment.MachineName) masker.AddSecret(Environment.UserDomainName, "[domaine]");
        if (chosenShare is not null) masker.AddFolder("", chosenShare);
        return masker;
    }

    private static void Facts(SelfTestRun run, string? chosenShare)
    {
        string YesNo(bool b) => b ? T("oui", "yes") : T("non", "no");
        run.Fact("Windows", $"{Environment.OSVersion.Version}, .NET {Environment.Version}");
        run.Fact(T("Agent installé", "Agent installed"), Installer.IsInstalledCopy ? T("oui (copie installée)", "yes (installed copy)") : Installer.InstalledVersion()?.ToString(3) ?? T("non", "no"));
        run.Fact(T("Poste joint à un domaine", "PC joined to a domain"), YesNo(PcIdentity.IsDomainJoined()));
        run.Fact(T("Identité essayée", "Identity tested"), UsesDomain ? T("compte du domaine (DPAPI-NG)", "domain account (DPAPI-NG)") : T("sans domaine (compte Windows)", "no domain (Windows account)"));
        run.Fact(T("Nouvelles clés post-quantiques", "New keys post-quantum"), YesNo(PostQuantumPolicy.NewKeysHybrid));
        run.Fact("BitLocker", YesNo(DiskEncryption.IsProtected(Path.GetTempPath())));
        run.Fact(T("Partage", "Share"), chosenShare is null ? T("simulé sur ce poste", "simulated on this PC") : T("dossier choisi", "chosen folder") + (new Uri(chosenShare).IsUnc ? T(" (réseau)", " (network)") : ""));
    }

    /// <summary>Même choix que l'agent : l'identité sans domaine si ce poste en a une, sinon le compte du domaine.</summary>
    private static bool UsesDomain => !PcIdentity.HasOffDomainIdentity && PcIdentity.IsDomainJoined();

    private static void Battery(SelfTestRun run, string? chosenShare)
    {
        bool domain = UsesDomain, hybrid = PostQuantumPolicy.NewKeysHybrid;
        // À partir d'ici, plus rien ne touche aux vraies données de ce compte.
        var work = Path.Combine(Path.GetTempPath(), Prefix + Guid.NewGuid().ToString("N"));
        CleanLeftovers(run);
        LocalData.Isolate(Path.Combine(work, "donnees"));
        IdentityStore.Guard = new OwnIdentityGuard(PinStore.Default(), IdentityFileAcl.OwnerOf, IdentityFileAcl.Harden);
        PostQuantumPolicy.Source = () => hybrid;
        var share = chosenShare is null ? Path.Combine(work, "partage") : Path.Combine(chosenShare, Path.GetFileName(work));
        if (chosenShare is not null) File.WriteAllText(Path.Combine(work, RemoteNote), share);
        try
        {
            IMemberKeyProtector? protector = null;
            var identities = new IdentityStore(Path.Combine(share, ".algosafe-annuaire"));
            run.Group(T("Préparation", "Preparation"));
            run.Check(T("Créer le dossier d'essai et une identité fictive", "Create the test folder and a fictitious identity"), () =>
            {
                Directory.CreateDirectory(share);
                if (domain)
                {
                    protector = PcIdentity.For(identities);
                    identities.Create(protector);
                }
                else
                {
                    var protection = new WindowsAccountKeyProtection();
                    var (record, local, _) = OffDomainIdentity.Create("Essai Algosafe", protection);
                    identities.PublishOffDomain(record);
                    protector = new IdentityProtector(null, identities, OffDomainIdentity.Open(local, protection));
                }
                return null;
            });
            if (run.Failed > 0 || protector is null) return;
            new CoreSelfTest(run, work, share, protector, identities, PinStore.Default()).Run();
            new ExplorerSelfTest(run, work, share, Path.Combine(work, "local"), LocalName, protector, identities).Run();
        }
        catch (OperationCanceledException) when (run.Cancel.IsCancellationRequested) { run.Stopped = true; }
        catch (Exception ex)
        {
            run.Stopped = true;
            run.Log.Add(T("Batterie interrompue : ", "Battery interrupted: ") + ex);
        }
        finally
        {
            if (Clean(work) is { } left) run.Log.Add(T("Restes à effacer au prochain lancement : ", "Leftovers to erase at the next run: ") + left);
        }
    }

    /// <summary>Batteries tuées en route (une seule tourne à la fois : tout ce qui reste est abandonné).</summary>
    private static void CleanLeftovers(SelfTestRun run)
    {
        foreach (var old in Directory.GetDirectories(Path.GetTempPath(), Prefix + "*"))
            if (IsOurs(old)) run.Log.Add(T("Restes d'essais interrompus : ", "Leftovers of interrupted tests: ") + (Clean(old) ?? T("effacés", "erased")));
    }

    /// <summary>Nom exact d'un dossier de batterie : préfixe et identifiant tiré au hasard.</summary>
    internal static bool IsOurs(string path) =>
        Path.GetFileName(path) is { } name && name.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParseExact(name[Prefix.Length..], "N", out _);

    /// <summary>Efface un dossier de batterie et sa partie sur le partage choisi. Renvoie ce qui n'a pas pu l'être.</summary>
    private static string? Clean(string work)
    {
        try
        {
            try { CloudFiles.SyncRoot.Unregister(Path.Combine(work, "local", LocalName)); } catch (IOException) { } // déjà retirée, ou jamais déclarée
            var note = Path.Combine(work, RemoteNote);
            // Seul le dossier créé par cette batterie, qui porte le même nom qu'elle.
            if (File.Exists(note) && File.ReadAllText(note) is var remote && Path.GetFileName(remote) == Path.GetFileName(work)) Delete(remote);
            Delete(work);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    private static void Delete(string directory)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                foreach (var f in Directory.EnumerateFiles(directory, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                    if (File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(directory, recursive: true);
                return;
            }
            // Antivirus ou indexation qui tient encore un fichier : quelques secondes suffisent.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(500); }
        }
    }

    /// <summary>
    /// « Autre programme » des essais de l'Explorateur : lit un fichier et écrit son contenu ailleurs. Il faut un processus
    /// séparé, car l'agent refuse de déchiffrer pour lui-même.
    /// </summary>
    public static int Copy(string from, string to)
    {
        try
        {
            using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(to, FileMode.Create, FileAccess.Write);
            input.CopyTo(output);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            using var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false));
            error.Write(ex.Message);
            return 1;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);
}
