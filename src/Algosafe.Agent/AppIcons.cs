using System.Reflection;
using Microsoft.Win32;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;

/// <summary>
/// Icônes d'Algosafe, intégrées au programme (sources : assets/generer-icones.py). L'icône de la zone de notification
/// et des fenêtres se choisit dans « Réglages… » parmi quatre variantes, ainsi que sa forme quand un dossier a un
/// problème : pastille orange, ou toute l'icône en rouge. L'exe garde la variante A.
/// </summary>
internal static class AppIcons
{
    private const string UserKey = @"Software\Algosafe", VariantValue = "IconeZone", AlertValue = "IconeAlerte";
    public const string DefaultVariant = "a";

    /// <summary>Variantes proposées ; « a » par défaut.</summary>
    public static IReadOnlyList<(string Id, string Name)> Variants =>
    [
        ("a", T("A · Cadenas jaune (par défaut)", "A · Yellow padlock (default)")),
        ("b", T("B · Tuile « A » sarcelle", "B · Teal \"A\" tile")),
        ("c", T("C · Disque vert et serrure", "C · Green disc with a keyhole")),
        ("d", T("D · Dossier jaune et cadenas", "D · Yellow folder with a padlock")),
    ];

    /// <summary>Forme de l'alerte : « pastille » (par défaut) ou « rouge » (toute l'icône change de couleur).</summary>
    public static IReadOnlyList<(string Id, string Name)> AlertStyles =>
    [
        ("pastille", T("Pastille orange sur l'icône (par défaut)", "Orange badge on the icon (default)")),
        ("rouge", T("Toute l'icône en rouge", "The whole icon turns red")),
    ];

    public static string Variant
    {
        get => Read(VariantValue, Variants) ?? DefaultVariant;
        set { Write(VariantValue, value == DefaultVariant ? null : value); Reset(); }
    }

    public static string AlertStyle
    {
        get => Read(AlertValue, AlertStyles) ?? "pastille";
        set { Write(AlertValue, value == "pastille" ? null : value); Reset(); }
    }

    private static readonly Dictionary<string, Icon> Cache = [];
    private static Icon? _exe;

    /// <summary>Icône de l'exe (variante A), au cas où une variante manquerait.</summary>
    private static Icon Exe => _exe ??= Load("algosafe.ico") ?? SystemIcons.Shield;

    /// <summary>Icône normale des fenêtres et de la zone de notification (variante choisie).</summary>
    public static Icon Main => Get(Variant, "");

    /// <summary>Icône d'alerte : zone de notification quand un dossier a un problème.</summary>
    public static Icon Warning => Get(Variant, "-" + AlertStyle);

    /// <summary>Versions à la taille de la zone de notification (16 px à 100 %), dessinées à cette taille.</summary>
    public static Icon TrayMain => Small(Main, "tray");

    public static Icon TrayWarning => Small(Warning, "tray-alerte");

    /// <summary>Une variante et un état (« », « -pastille », « -rouge »), pour l'aperçu des réglages.</summary>
    public static Icon Get(string variant, string state)
    {
        var name = $"algosafe-zone-{variant}{state}.ico";
        lock (Cache)
        {
            if (!Cache.TryGetValue(name, out var icon)) Cache[name] = icon = Load(name) ?? Exe;
            return icon;
        }
    }

    private static Icon Small(Icon icon, string key)
    {
        lock (Cache)
        {
            key = $"{key}:{Variant}:{AlertStyle}";
            if (!Cache.TryGetValue(key, out var small)) Cache[key] = small = new Icon(icon, SystemInformation.SmallIconSize);
            return small;
        }
    }

    /// <summary>Réglage changé : les icônes suivantes sont relues (les anciennes restent valables pour les fenêtres ouvertes).</summary>
    private static void Reset()
    {
        lock (Cache) foreach (var k in Cache.Keys.Where(k => k.Contains(':')).ToList()) Cache.Remove(k);
    }

    private static string? Read(string value, IReadOnlyList<(string Id, string Name)> known)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(UserKey);
            return k?.GetValue(value) is string v && known.Any(x => x.Id == v) ? v : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    private static void Write(string value, string? data)
    {
        using var k = Registry.CurrentUser.CreateSubKey(UserKey);
        if (data is null) k.DeleteValue(value, throwOnMissingValue: false);
        else k.SetValue(value, data);
    }

    private static Icon? Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        return stream is null ? null : new Icon(stream);
    }
}
