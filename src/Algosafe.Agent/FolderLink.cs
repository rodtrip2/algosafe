using Algosafe.Core.Diagnostics;
using System.Security.AccessControl;
using System.Text.Json;
using Algosafe.Agent.CloudFiles;
using Algosafe.Core.Keys;
using Algosafe.Core.Recovery;
using Algosafe.Core.Services;
using Algosafe.Core.Sync;
using static Algosafe.Core.Text.Lang;

namespace Algosafe.Agent;


/// <summary>Un dossier du partage relié à un dossier local de l'utilisateur.</summary>
public sealed record FolderLink(string SharePath, string LocalName)
{
    /// <summary>Identifiant du dossier, retenu pour pouvoir démarrer sans le partage (hors ligne).</summary>
    public Guid? FolderId { get; set; }
    /// <summary>Disponible hors ligne : tous les fichiers restent déchiffrés sur le poste (7 jours au plus sans partage).</summary>
    public bool Offline { get; set; }
    /// <summary>Durée sans contact avec le partage avant d'effacer les copies en clair : 7 jours par défaut, 14 ou 30 ; 0 = sans limite.</summary>
    public int? OfflineDays { get; set; }
    /// <summary>
    /// Mode parano (facultatif) : aucune copie en clair gardée sur le poste. Un fichier est déchiffré à l'ouverture et
    /// effacé 2 minutes après sa fermeture ; « disponible hors ligne » garde une copie chiffrée des .sec à la place.
    /// </summary>
    public bool Paranoid { get; set; }
    /// <summary>Liste des services retenue (et épinglée) à l'ajout du dossier, si elle n'est pas juste à côté de lui (0.19.3).</summary>
    public string? Services { get; set; }
    /// <summary>Annuaire retenu à l'ajout du dossier, s'il n'est pas juste à côté de lui (0.19.3).</summary>
    public string? Directory { get; set; }
    /// <summary>
    /// Dernier nom du dossier vu par ce poste (0.37.0) : le nom signé dans le journal, sinon celui du dossier du partage.
    /// La copie locale suit un renommage tant que son nom est celui-ci (pas de « nom sur ce poste » choisi à part).
    /// </summary>
    public string? LastName { get; set; }

    /// <summary>Copie chiffrée du dossier sur le poste (mode parano et disponible hors ligne).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string MirrorPath => Path.Combine(AgentConfig.AppData, "copie-chiffree", (FolderId ?? Guid.Empty).ToString());

    /// <summary>Efface la copie chiffrée (dossier retiré du poste, désinstallation).</summary>
    /// <summary>
    /// À appeler juste après avoir désinscrit la racine Cloud Files (retrait du dossier, désinstallation) : Windows efface
    /// alors les espaces réservés jamais ouverts. Ils sont oubliés de l'état de synchronisation, pour que le dossier, s'il
    /// revient sur ce poste (réinstallation, ré-ajout), les recrée depuis le partage au lieu de les croire supprimés par
    /// l'utilisateur et de les mettre dans la corbeille du partage. Renvoie le nombre d'éléments oubliés.
    /// </summary>
    public int ForgetRemovedPlaceholders(string localPath)
    {
        if (FolderId is not { } id) return 0;
        var statePath = Path.Combine(AgentConfig.AppData, "etat", id + ".json");
        try
        {
            if (!File.Exists(statePath) && !File.Exists(statePath + ".bak")) return 0;
            var state = SyncState.Load(statePath);
            int n = state.ForgetMissing(localPath);
            if (n > 0) state.Save(statePath);
            return n;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return 0; }
    }

    public void DeleteMirror() { try { EncryptedMirror.Delete(MirrorPath); } catch (IOException) { } DeleteIndex(); }

    /// <summary>Index de recherche dans le contenu, chiffré, sur ce poste seulement (jamais en mode parano).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string IndexPath => Path.Combine(AgentConfig.AppData, "index", (FolderId ?? Guid.Empty) + ".idx");

    public bool DeleteIndex() => Algosafe.Core.Search.ContentIndex.Delete(IndexPath);

    /// <summary>Limite effective (null : sans limite).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public TimeSpan? OfflineLimit => OfflineDays switch { null => SyncEngine.OfflineLimit, 0 => null, var d => TimeSpan.FromDays(d.Value) };

    [System.Text.Json.Serialization.JsonIgnore] public string OfflineLabel => OfflineDays switch { null or 7 => T("7 jours", "7 days"), 0 => T("sans limite", "no limit"), var d => T($"{d} jours", $"{d} days") };
}
