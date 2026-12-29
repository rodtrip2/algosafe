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

/// <summary>Réglages de l'agent, dans %LOCALAPPDATA%\Algosafe\agent.json.</summary>
public sealed class AgentConfig
{
    public List<FolderLink> Folders { get; set; } = [];
    /// <summary>Dossier local qui contient les dossiers synchronisés (par défaut %USERPROFILE%\Algosafe).</summary>
    public string? LocalRoot { get; set; }
    /// <summary>Annuaire des clés de signature, s'il n'est pas à côté des dossiers.</summary>
    public string? Directory { get; set; }
    /// <summary>Liste des services signée par le responsable des services, si elle n'est pas à côté des dossiers.</summary>
    public string? Services { get; set; }
    /// <summary>
    /// Dernière liste des services vérifiée sur ce poste, et son annuaire (0.20.0) : retenus même quand plus aucun dossier
    /// n'est relié, pour que « Services et responsables… » la retrouve (avant, elle n'était cherchée qu'à côté des dossiers).
    /// Simple mémoire du poste : contrairement à <see cref="Services"/>, elle ne remplace pas la liste trouvée près d'un dossier.
    /// </summary>
    public string? LastServices { get; set; }
    public string? LastDirectory { get; set; }
    /// <summary>Derniers réglages du parc suivis par ce poste (0.20.0) : retrouvés même sans dossier relié.</summary>
    public string? LastFleet { get; set; }
    /// <summary>Ancien dossier du parc après un déplacement suivi (0.54.0) : l'installateur y voit les postes pas encore passés au nouveau.</summary>
    public string? FleetMovedFrom { get; set; }
    /// <summary>Empreinte dont le code de certification a déjà été montré à l'ouverture (0.44.0) : une fois par clé.</summary>
    public string? CertificationCodeShown { get; set; }
    /// <summary>Ancienne protection de clé de sécurité déjà signalée (0.45.0, revue du 12/12 F1) : une fois par protection.</summary>
    public string? LegacyProtectionNoticeShown { get; set; }
    /// <summary>
    /// Invitation de l'installateur à activer la protection post-quantique d'un parc d'avant 0.46.0 : empreinte du parc pour
    /// lequel il a choisi « Ne plus demander » (null : on peut demander).
    /// </summary>
    public string? PostQuantumInviteDeclined { get; set; }
    /// <summary>« Plus tard » : pas de nouvelle invitation avant cette date.</summary>
    public DateTimeOffset? PostQuantumInviteAfter { get; set; }
    /// <summary>
    /// Protection post-quantique coupée par la personne (0.47.0) : ne compte que sur un poste qui ne suit aucun parc, où elle
    /// est activée par défaut. Dans un parc, c'est le réglage de l'installateur qui s'applique.
    /// </summary>
    public bool PostQuantumOff { get; set; }
    /// <summary>Remplacement de l'adresse IP d'un serveur par son nom (0.56.0) : « Ne plus me le proposer ».</summary>
    public bool ServerNameDeclined { get; set; }
    /// <summary>« Plus tard » : pas de nouvelle proposition avant cette date.</summary>
    public DateTimeOffset? ServerNameAfter { get; set; }
    public int PurgeMinutes { get; set; } = 60;
    /// <summary>Dossier des mises à jour signées (par défaut « algosafe\mises-a-jour » à côté des dossiers).</summary>
    public string? Updates { get; set; }
    /// <summary>Disque de sauvegarde (par ex. « E:\\ ») : sauvegarde quotidienne dès qu'il est branché.</summary>
    public string? Backup { get; set; }
    /// <summary>Réglages du parc signés par les installateurs, s'ils ne sont pas à côté des dossiers.</summary>
    public string? Fleet { get; set; }
    /// <summary>
    /// Dossiers des autres postes de la personne déjà proposés sur ce poste (0.32.0), pour ne pas reposer la question à
    /// chaque démarrage : liste triée des chemins du partage.
    /// </summary>
    public string? RoamingOffered { get; set; }

    public static string AppData => Algosafe.Core.LocalData.Root;
    public static string ConfigPath => Path.Combine(AppData, "agent.json");
    public string Root => LocalRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Algosafe");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AgentConfig Load() =>
        File.Exists(ConfigPath) ? JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(ConfigPath), Options) ?? new() : new();

    public void Save()
    {
        System.IO.Directory.CreateDirectory(AppData);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, Options));
    }
}
