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

// Commandes « parc » : réglages du parc signés.
public static partial class Program
{
    // ---------- Réglages du parc ----------

    private static string FleetPath(Args a)
    {
        if (a.Option("parc") is { } explicitPath) return explicitPath;
        if (a.Option("annuaire") is { } dir) return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, FleetDirectory.DefaultName);
        throw new ArgumentException(T("Précisez --parc <dossier des réglages du parc> (ou --annuaire).", "Specify --parc <fleet settings folder> (or --annuaire)."));
    }

    private static IdentityStore FleetIdentities(Args a) =>
        new(a.Option("annuaire") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FleetPath(a)))!, ".algosafe-annuaire"));

    /// <summary>Réglages épinglés sur ce poste (l'installateur qui les a créés ici les a épinglés à la création).</summary>
    private static FleetDirectory LoadFleet(Args a)
    {
        var path = FleetPath(a);
        if (!FleetDirectory.Exists(path)) throw new DirectoryNotFoundException(T("Pas de réglages du parc à ", "No fleet settings at ") + path);
        return FleetDirectory.LoadPinned(path, PinStore.Default())
            ?? throw new InvalidOperationException(T("Ces réglages du parc ne sont pas épinglés sur ce poste : « algosafe parc epingler --empreinte <hex> ».", "These fleet settings are not pinned on this PC: \"algosafe parc epingler --empreinte <hex>\"."));
    }

    private static int CreateFleet(Args a)
    {
        var path = FleetPath(a);
        var store = FleetIdentities(a);
        var protector = Protector(a, null, store);
        using var key = store.OpenOwn(protector);
        var sid = protector.CurrentUserSid;
        var d = FleetDirectory.Create(path, FleetRules.Create(key, sid, a.Option("nom") ?? sid), PinStore.Default());
        Console.WriteLine(T($"Réglages du parc créés dans {path}. Vous êtes installateur.", $"Fleet settings created in {path}. You are an installer."));
        Console.WriteLine(T($"Empreinte à donner pour chaque installation (--parc-empreinte) : {d.Fingerprint}", $"Fingerprint to give for each installation (--parc-empreinte): {d.Fingerprint}"));
        return 0;
    }

    private static int ShowFleet(Args a)
    {
        var d = LoadFleet(a);
        var r = d.Current;
        Console.WriteLine(T($"Réglages du parc, version {r.Sequence} ({r.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}, {r.SignerSid}) : {r.Change}", $"Fleet settings, version {r.Sequence} ({r.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}, {r.SignerSid}): {r.Change}"));
        Console.WriteLine(T($"Empreinte : {d.Fingerprint}", $"Fingerprint: {d.Fingerprint}"));
        foreach (var i in r.Installers) Console.WriteLine(T($"Installateur : {i.Name} ({i.Sid})  empreinte {Fingerprint(i.SigningKey)}", $"Installer: {i.Name} ({i.Sid})  fingerprint {Fingerprint(i.SigningKey)}"));
        Console.WriteLine(T($"Tout le parc : {r.Settings.Describe()}", $"Whole fleet: {r.Settings.Describe()}"));
        foreach (var e in r.Exceptions) Console.WriteLine(T($"Exception « {e.Label} » ({string.Join(", ", e.Sids)}) : {e.Settings.Describe()}", $"Exception \"{e.Label}\" ({string.Join(", ", e.Sids)}): {e.Settings.Describe()}"));
        foreach (var p in r.PeopleList) Console.WriteLine(T($"Réglages individuels de {p.Sid} : {p.Settings.Describe()}", $"Individual settings of {p.Sid}: {p.Settings.Describe()}"));
        return 0;
    }

    private static int FleetPosts(Args a)
    {
        var d = LoadFleet(a);
        var parent = Path.GetDirectoryName(Path.GetFullPath(d.Path).TrimEnd('\\', '/'))!;
        var survey = FleetSurvey.Of(d.Fingerprint, Presence.List(parent, DateTimeOffset.UtcNow));
        Console.WriteLine(T($"{survey.Following} poste(s) suivent ce parc, {survey.WithoutFleet} sans parc (fiches de présence de {parent}, indicatif).", $"{survey.Following} PC(s) follow this fleet, {survey.WithoutFleet} without a fleet (presence records in {parent}, approximate)."));
        foreach (var v in survey.Versions.OrderBy(v => v.Key)) Console.WriteLine(T($"  agent {v.Key} : {v.Value} poste(s)", $"  agent {v.Key}: {v.Value} PC(s)"));
        foreach (var (f, posts) in survey.Others)
            Console.WriteLine(T($"Autre parc : {f.Path}  empreinte {f.Fingerprint}  {posts} poste(s)", $"Other fleet: {f.Path}  fingerprint {f.Fingerprint}  {posts} PC(s)") +
                              (f.MergedInto == d.Fingerprint ? T("  (rattaché à ce parc)", "  (attached to this fleet)") : f.MergedInto is not null ? T("  (rattaché à un autre parc)", "  (attached to another fleet)") : ""));
        return 0;
    }

    private static int EditFleet(Args a, Func<FleetRecord, Algosafe.Core.Signing.SigningKey, string, FleetRecord> edit)
    {
        var d = LoadFleet(a);
        var store = FleetIdentities(a);
        var protector = Protector(a, null, store);
        using var key = store.OpenOwn(protector);
        var next = edit(d.Current, key, protector.CurrentUserSid);
        d.Append(next);
        Console.WriteLine(T($"Réglages du parc, version {next.Sequence} : {next.Change}. Les agents les appliquent dans l'heure.", $"Fleet settings, version {next.Sequence}: {next.Change}. The agents apply them within the hour."));
        return 0;
    }

    /// <summary>Options --sans-domaine, --hors-ligne, --hors-ligne-max, --parano, --mises-a-jour, --demarrage-auto appliquées à <paramref name="current"/>.</summary>
    internal static FleetSettings FleetOptions(Args a, FleetSettings current)
    {
        static bool? Choice(string? v, bool? keep, string yes, string no) => v switch
        {
            null => keep,
            "libre" => null,
            _ when v == yes || v == "oui" => true,
            _ when v == no || v == "non" => false,
            _ => throw new ArgumentException(T($"Valeur inconnue : {v} (attendu {yes}, {no} ou libre).", $"Unknown value: {v} (expected {yes}, {no} or libre).")),
        };
        int? days = a.Option("hors-ligne-max") switch
        {
            null => current.MaxOfflineDays,
            "libre" => null,
            "7" => 7, "14" => 14, "30" => 30,
            var v => throw new ArgumentException(T($"Durée hors ligne maximale : 7, 14, 30 ou libre (pas {v}).", $"Maximum offline duration: 7, 14, 30 or libre (not {v}).")),
        };
        return new FleetSettings(
            Choice(a.Option("sans-domaine"), current.OffDomain, "oui", "non"),
            Choice(a.Option("hors-ligne"), current.OfflineAllowed, "oui", "non"),
            days,
            Choice(a.Option("parano"), current.Paranoid, "impose", "interdit"),
            Choice(a.Option("mises-a-jour"), current.AutoUpdate, "oui", "non"))
        {
            AutoStart = Choice(a.Option("demarrage-auto"), current.AutoStart, "oui", "non"),
            PersonalFolders = Choice(a.Option("dossier-personnel"), current.PersonalFolders, "autorise", "interdit"),
            FolderIcon = a.Option("icone-dossier")?.ToLowerInvariant() switch
            {
                null => current.FolderIcon,
                "libre" => null,
                var v when FleetSettings.FolderIcons.Contains(v) => v,
                var v => throw new ArgumentException(T($"--icone-dossier : « {v} » (attendu : a, b, c, d ou libre).", $"--icone-dossier: \"{v}\" (expected: a, b, c, d or libre).")),
            },
            ShareRedirect = Choice(a.Option("partage-transparent"), current.ShareRedirect, "oui", "non"),
            PostQuantum = Choice(a.Option("post-quantique"), current.PostQuantum, "oui", "non"),
            FolderMoveControl = a.Option("renommer-deplacer")?.ToLowerInvariant() switch
            {
                null => current.FolderMoveControl,
                "libre" => null,
                Algosafe.Core.Keys.FolderKeys.MoveByOwner => Algosafe.Core.Keys.FolderKeys.MoveByOwner,
                Algosafe.Core.Keys.FolderKeys.MoveByAdmins => Algosafe.Core.Keys.FolderKeys.MoveByAdmins,
                var v => throw new ArgumentException(T($"--renommer-deplacer : « {v} » (attendu : proprietaire, administrateurs ou libre).", $"--renommer-deplacer: \"{v}\" (expected: proprietaire, administrateurs or libre).")),
            },
            SharedAccount = a.Option("compte-partage") switch
            {
                null => current.SharedAccount,
                "oui" => true,
                "libre" or "non" => null,
                var v => throw new ArgumentException(T($"--compte-partage : « {v} » (attendu : oui ou non).", $"--compte-partage: \"{v}\" (expected: oui or non).")),
            },
        };
    }
}
