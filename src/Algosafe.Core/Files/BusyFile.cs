namespace Algosafe.Core.Files;

/// <summary>
/// Fichier momentanément tenu par un autre programme (01/12 : algosafe-agent.exe de la 0.15.6, tout juste téléchargé, était
/// encore ouvert par l'antivirus quand l'agent le relisait pour vérifier son empreinte). Windows répond alors « partage
/// refusé » ou « verrou refusé » : l'opération est refaite toutes les secondes, jusqu'à <see cref="Patience"/>, au lieu
/// d'abandonner la mise à jour au premier refus. Toute autre erreur remonte tout de suite.
/// </summary>
public static class BusyFile
{
    /// <summary>Durée maximale d'attente (une analyse antivirus d'un exécutable de 120 Mo peut prendre une minute).</summary>
    public static TimeSpan Patience { get; set; } = TimeSpan.FromSeconds(90);

    /// <summary>Pause entre deux essais.</summary>
    public static TimeSpan Pause { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Vrai pour ERROR_SHARING_VIOLATION (32) et ERROR_LOCK_VIOLATION (33).</summary>
    public static bool IsBusy(Exception ex) => ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33;

    public static void Retry(Action operation) => Retry(() => { operation(); return true; });

    public static T Retry<T>(Func<T> operation)
    {
        var until = DateTime.UtcNow + Patience;
        while (true)
        {
            try { return operation(); }
            catch (IOException ex) when (IsBusy(ex) && DateTime.UtcNow < until) { Thread.Sleep(Pause); }
        }
    }

    public static async Task RetryAsync(Func<Task> operation)
    {
        var until = DateTime.UtcNow + Patience;
        while (true)
        {
            try { await operation(); return; }
            catch (IOException ex) when (IsBusy(ex) && DateTime.UtcNow < until) { await Task.Delay(Pause); }
        }
    }
}
