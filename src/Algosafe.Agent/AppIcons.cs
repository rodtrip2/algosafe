using System.Reflection;

namespace Algosafe.Agent;

/// <summary>Icônes d'Algosafe (bouclier, nuage et serrure), intégrées au programme.</summary>
internal static class AppIcons
{
    private static Icon? _main, _warning, _trayMain, _trayWarning;

    /// <summary>Icône normale : fenêtres et zone de notification.</summary>
    public static Icon Main => _main ??= Load("algosafe.ico") ?? SystemIcons.Shield;

    /// <summary>Icône avec pastille d'alerte : zone de notification quand un dossier a un problème.</summary>
    public static Icon Warning => _warning ??= Load("algosafe-alerte.ico") ?? SystemIcons.Warning;

    /// <summary>Versions à la taille de la zone de notification (16 px à 100 %), dessinées à cette taille.</summary>
    public static Icon TrayMain => _trayMain ??= new Icon(Main, SystemInformation.SmallIconSize);

    public static Icon TrayWarning => _trayWarning ??= new Icon(Warning, SystemInformation.SmallIconSize);

    private static Icon? Load(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        return stream is null ? null : new Icon(stream);
    }
}
