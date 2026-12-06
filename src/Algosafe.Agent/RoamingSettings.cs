using Algosafe.Core.Keys;
using Algosafe.Core.Settings;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Réglages personnels qui suivent la personne d'un poste à l'autre (0.32.0) : ce poste publie sa section (dossiers reliés,
/// préférences) dans l'annuaire de chacun de ses partages, et un nouveau poste y retrouve celles des autres
/// (« Retrouver mes dossiers et réglages… »). Ne suivent pas : le dossier local, le disque de sauvegarde, les empreintes
/// épinglées (liste des services, parc), qui restent propres à chaque poste.
/// </summary>
internal static class RoamingSettings
{
    // Préférences reprises (noms stables : ils sont enregistrés dans les réglages chiffrés).
    private const string FolderIconKey = "iconeDossier", FolderIconOnShareKey = "iconeSurPartage", TrayIconKey = "iconeZone",
        AlertKey = "iconeAlerte", ShareRedirectKey = "partageTransparent", LanguageKey = "langue", AutoStartKey = "demarrageAuto",
        PurgeKey = "dureeCopieEnClair", DesktopKey = "iconeBureau";

    /// <summary>Section de ce poste, à partir de ses réglages.</summary>
    public static PcSettings Capture(AgentConfig c)
    {
        var prefs = new Dictionary<string, string>
        {
            [FolderIconOnShareKey] = Bool(FolderIcon.OnShare),
            [TrayIconKey] = AppIcons.Variant,
            [AlertKey] = AppIcons.AlertStyle,
            [ShareRedirectKey] = Bool(ShareRedirect.UserChoice),
            [PurgeKey] = c.PurgeMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [DesktopKey] = Bool(Startup.HasDesktopShortcut),
        };
        if (FolderIcon.UserVariant is { } icon) prefs[FolderIconKey] = icon;
        if (Choice is { } lang) prefs[LanguageKey] = lang;
        if (Startup.UserAutoStart is { } auto) prefs[AutoStartKey] = Bool(auto);
        var folders = c.Folders.Select(f => new RoamingFolder(f.SharePath, f.LocalName, f.Offline, f.OfflineDays, f.Paranoid, f.Services, f.Directory)).ToList();
        return new PcSettings(WorkstationTag.Current, Environment.MachineName, DateTimeOffset.UtcNow, folders, prefs);
    }

    private static string Bool(bool b) => b ? "1" : "0";

    /// <summary>
    /// Applique les préférences d'un autre poste à celui-ci (les réglages imposés par l'organisation ou le parc restent
    /// prioritaires). Renvoie vrai si la langue change (elle s'applique au redémarrage de l'agent).
    /// </summary>
    public static bool ApplyPreferences(AgentConfig c, IReadOnlyDictionary<string, string> prefs, Action<string> log)
    {
        bool? Flag(string key) => prefs.TryGetValue(key, out var v) ? v == "1" : null;
        if (prefs.TryGetValue(FolderIconKey, out var icon) && FolderIcon.IsKnown(icon)) FolderIcon.UserVariant = icon;
        if (Flag(FolderIconOnShareKey) is { } onShare) FolderIcon.OnShare = onShare;
        if (prefs.TryGetValue(TrayIconKey, out var tray) && AppIcons.Variants.Any(v => v.Id == tray)) AppIcons.Variant = tray;
        if (prefs.TryGetValue(AlertKey, out var alert) && AppIcons.AlertStyles.Any(v => v.Id == alert)) AppIcons.AlertStyle = alert;
        if (Flag(ShareRedirectKey) is { } redirect) ShareRedirect.UserChoice = redirect;
        if (prefs.TryGetValue(PurgeKey, out var purge) && int.TryParse(purge, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var minutes)
            && minutes is >= 1 and <= 7 * 24 * 60)
            c.PurgeMinutes = minutes;
        if (Flag(AutoStartKey) is { } auto && Startup.AutoStartImposedBy is null) Startup.SetAutoStart(auto);
        if (Flag(DesktopKey) is { } desktop && desktop != Startup.HasDesktopShortcut)
            try { Startup.SetDesktopShortcut(desktop); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { log("Icône du Bureau : " + ex.Message); }
        var language = prefs.TryGetValue(LanguageKey, out var l) && l is "fr" or "en" ? l : null;
        if (language is null || language == Choice) return false;
        Choice = language;
        return true;
    }

    /// <summary>Annuaires où publier : ceux des dossiers reliés (un par partage).</summary>
    private static List<string> Directories(AgentConfig c) =>
        c.Folders.Select(f => ShareLayout.IdentitiesPath(c, f.SharePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Annuaires où chercher : ceux des dossiers reliés, puis ceux que le poste a retenus.</summary>
    private static List<string> KnownDirectories(AgentConfig c) =>
        Directories(c).Concat(new[] { c.Directory, c.LastDirectory }.OfType<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Publie la section de ce poste dans l'annuaire de chacun de ses partages (au mieux, erreurs dans le journal).</summary>
    public static void Publish(AgentConfig c, Action<string> log)
    {
        if (c.Folders.Count == 0) return; // poste sans dossier : rien à retenir, et surtout ne rien effacer
        var mine = Capture(c);
        foreach (var dir in Directories(c))
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                var store = new IdentityStore(dir);
                var protector = PcIdentity.For(store);
                using var me = store.OpenOwn(protector);
                PersonalSettings.Write(dir, protector, me, mine);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or ArgumentException or System.Security.Cryptography.CryptographicException)
            {
                log($"Réglages personnels non enregistrés dans l'annuaire {dir} : {ex.Message}");
            }
        }
    }

    /// <summary>Sections lues dans un annuaire (null : aucune).</summary>
    public static List<PcSettings>? ReadFrom(string directory)
    {
        var store = new IdentityStore(directory);
        var protector = PcIdentity.For(store);
        using var me = store.OpenOwn(protector);
        return PersonalSettings.Read(directory, protector, me);
    }

    /// <summary>Sections de tous les annuaires connus de ce poste (la plus récente de chaque poste), erreurs dans le journal.</summary>
    public static List<PcSettings> ReadAll(AgentConfig c, Action<string> log, IEnumerable<string>? extra = null)
    {
        var byPc = new Dictionary<string, PcSettings>();
        foreach (var dir in KnownDirectories(c).Concat(extra ?? []).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var pc in ReadFrom(dir) ?? [])
                    if (!byPc.TryGetValue(pc.Pc, out var known) || known.Saved < pc.Saved) byPc[pc.Pc] = pc;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
                                           or ArgumentException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException)
            {
                log($"Réglages personnels illisibles dans l'annuaire {dir} : {ex.Message}");
            }
        }
        return byPc.Values.ToList();
    }

    /// <summary>Dossiers des autres postes pas encore reliés ici.</summary>
    public static List<(RoamingFolder Folder, PcSettings From)> Missing(AgentConfig c, IEnumerable<PcSettings> pcs) =>
        PersonalSettings.MissingHere(pcs, WorkstationTag.Current, c.Folders.Select(f => f.SharePath));

    /// <summary>Empreinte d'une proposition (chemins triés), pour ne la faire qu'une fois.</summary>
    public static string OfferKey(IEnumerable<(RoamingFolder Folder, PcSettings From)> missing) =>
        string.Join("|", missing.Select(m => m.Folder.SharePath.ToUpperInvariant()).Order(StringComparer.Ordinal));
}
