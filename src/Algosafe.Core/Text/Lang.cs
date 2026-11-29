using System.Globalization;

namespace Algosafe.Core.Text;

/// <summary>
/// Langue de l'interface : français si Windows est en français, anglais sinon. Un choix explicite
/// (HKCU\Software\Algosafe, Langue = « fr » ou « en », réglé dans « Réglages… ») l'emporte.
/// Les textes s'écrivent sur place : <c>Lang.T("Ouvrir", "Open")</c>. Les données signées (descriptions des
/// changements dans les journaux) et le journal technique de l'agent restent en français.
/// </summary>
public static class Lang
{
    private const string UserKey = @"Software\Algosafe", Value = "Langue";
    private static bool? _english;

    /// <summary>Vrai si l'interface est en anglais.</summary>
    public static bool English => _english ??= Resolve();

    /// <summary>
    /// Texte dans la langue de l'interface. Les deux textes sont calculés avant l'appel : n'y mettez jamais
    /// d'action (restauration, suppression…), sinon elle est faite deux fois. Calculez-la avant, dans une variable.
    /// </summary>
    public static string T(string fr, string en) => English ? en : fr;

    /// <summary>Choix enregistré : « fr », « en », ou null (langue de Windows).</summary>
    public static string? Choice
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return null;
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(UserKey);
                return key?.GetValue(Value) is string s && s is "fr" or "en" ? s : null;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return null; }
        }
        set
        {
            if (!OperatingSystem.IsWindows()) return;
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(UserKey);
            if (value is null) key.DeleteValue(Value, throwOnMissingValue: false);
            else key.SetValue(Value, value); // appliqué au prochain démarrage
        }
    }

    /// <summary>Force la langue (essais, ou après un changement dans les réglages). null : recalculer.</summary>
    public static void Set(bool? english) => _english = english;

    private static bool Resolve()
    {
        var env = Environment.GetEnvironmentVariable("ALGOSAFE_LANGUE");
        if (env is "fr" or "en") return env == "en";
        if (Choice is { } c) return c == "en";
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "fr";
    }
}
