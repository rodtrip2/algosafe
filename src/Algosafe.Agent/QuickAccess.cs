using System.Reflection;
using System.Runtime.InteropServices;

namespace Algosafe.Agent;

/// <summary>
/// Dossiers épinglés dans l'Accès rapide de l'Explorateur (0.56.0). Windows n'a pas d'interface dédiée : on passe par
/// l'objet d'automation « Shell.Application » et les mêmes commandes que le clic droit (« Épingler à l'Accès rapide »,
/// « Désépingler »). Ces appels demandent un fil STA, créé ici pour ne pas figer l'interface.
/// </summary>
internal static class QuickAccess
{
    private const string Location = "shell:::{679f85cb-0220-4080-b29b-5540cc05aab6}";

    /// <summary>Dossiers épinglés (les dossiers « fréquents », ajoutés par Windows, n'en font pas partie).</summary>
    public static IReadOnlyList<string> Pinned() => OnSta(shell => Items(shell).Where(i => i.Pinned).Select(i => i.Path).ToList());

    /// <summary>
    /// Épingle <paramref name="to"/>, vérifie qu'il y est, puis seulement désépingle <paramref name="from"/> : un échec
    /// laisse l'ancien en place. Renvoie faux si le nouveau n'a pas pu être épinglé ou l'ancien retiré.
    /// </summary>
    public static bool Replace(string from, string to) => OnSta(shell =>
    {
        bool Has(string path) => Items(shell).Any(i => i.Pinned && Same(i.Path, path));
        // La commande bascule sur certaines versions de Windows : jamais appelée sur un dossier déjà épinglé.
        if (!Has(to))
        {
            if (Call(shell, "NameSpace", to) is not { } folder || Get(folder, "Self") is not { } self) return false;
            Call(self, "InvokeVerb", "pintohome");
            if (!Wait(() => Has(to))) return false;
        }
        foreach (var old in Items(shell).Where(i => i.Pinned && Same(i.Path, from)).ToList()) Call(old.Item, "InvokeVerb", "unpinfromhome");
        return Wait(() => !Has(from));
    });

    /// <summary>Retire un dossier épinglé (essais).</summary>
    internal static void Unpin(string path) => OnSta(shell =>
    {
        foreach (var i in Items(shell).Where(i => i.Pinned && Same(i.Path, path)).ToList()) Call(i.Item, "InvokeVerb", "unpinfromhome");
        return Wait(() => !Items(shell).Any(i => i.Pinned && Same(i.Path, path)));
    });

    /// <summary>Épingle un dossier (essais).</summary>
    internal static bool Pin(string path) => Replace(path + "|", path);

    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private static List<(object Item, string Path, bool Pinned)> Items(object shell)
    {
        var list = new List<(object, string, bool)>();
        if (Call(shell, "NameSpace", Location) is not { } home || Call(home, "Items") is not { } items) return list;
        int count = Convert.ToInt32(Get(items, "Count"), System.Globalization.CultureInfo.InvariantCulture);
        for (int i = 0; i < count; i++)
            if (Call(items, "Item", i) is { } item && Get(item, "Path") is string path)
                list.Add((item, path, Call(item, "ExtendedProperty", "System.Home.IsPinned") is true));
        return list;
    }

    private static bool Wait(Func<bool> done)
    {
        var limit = Environment.TickCount64 + 5000;
        while (!done())
        {
            if (Environment.TickCount64 > limit) return false;
            Application.DoEvents(); // l'Explorateur traite la commande par messages
            Thread.Sleep(100);
        }
        return true;
    }

    private static object? Call(object target, string name, params object[] args) =>
        target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, args, System.Globalization.CultureInfo.InvariantCulture);

    private static object? Get(object target, string name) =>
        target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Exécute sur un fil STA. Une erreur du shell devient une <see cref="IOException"/>.</summary>
    private static T OnSta<T>(Func<object, T> action)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new IOException("Shell.Application introuvable.");
                var shell = Activator.CreateInstance(type)!;
                try { result = action(shell); }
                finally { Marshal.FinalReleaseComObject(shell); }
            }
            catch (Exception ex) { error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex; }
        }) { IsBackground = true, Name = "Accès rapide" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return error is null ? result : throw new IOException(error.Message, error);
    }
}
