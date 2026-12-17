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

// Aide de la commande (français et anglais).
public static partial class Program
{
    private const string Usage = """
        Algosafe, prototype en ligne de commande

          algosafe identite creer                        Crée votre clé de signature dans l'annuaire
          algosafe identite afficher                     Affiche votre SID et l'empreinte de votre clé
          algosafe identite sans-domaine creer --nom <nom> [--annuaire <dossier>]
                                                         Poste hors domaine : crée votre identité et affiche son code papier
          algosafe identite sans-domaine restaurer --annuaire <dossier> --id <K-...>
                                                         Retrouve votre identité sur un nouveau poste (code papier demandé)
          algosafe identite sans-domaine publier --annuaire <dossier>
                                                         Publie votre fiche dans l'annuaire d'un partage (fait aussi à l'ouverture d'un dossier)
          algosafe identite sans-domaine protection compte-windows|tpm|cle-de-securite [--certificat <empreinte>]
                                                         Change ce qui protège vos clés sur ce poste
          algosafe identite post-quantique creer|restaurer --annuaire <dossier> [--code <code>]
                                                         Clé post-quantique de votre compte du domaine (code papier)
          algosafe recuperation creer --nom <nom> --sortie <dossier>
                                                         Crée une clé de récupération et affiche son code papier
          algosafe recuperation post-quantique --prive <fichier.prive.json> [--code <code>]
                                                         Passe une clé de récupération en post-quantique (même code papier)
          algosafe recuperation cle-de-securite essai     Vérifie que Windows et la YubiKey savent ouvrir une clé de récupération
          algosafe recuperation cle-de-securite ajouter|retirer|liste --prive <fichier.prive.json> [--nom <nom>] [--code <code>]
                                                         YubiKey (FIDO2) qui ouvre la clé sans le code papier (le code reste valable)
          algosafe dossier creer <dossier> [--service <nom>]  Clés de récupération prises dans la liste des services
          algosafe dossier creer <dossier> --recuperation <x.pub.json> [...] [--service <nom>]   (sans liste des services)
          algosafe dossier creer <dossier> --personnel       Dossier personnel : aucun service, code papier personnel
          algosafe dossier code-personnel <dossier>      Nouveau code personnel (l'ancien ne servira plus)
          algosafe dossier service <dossier> [--service <nom>]
                                                         Applique la liste des services (nouveau cadre, autre service)
          algosafe dossier afficher <dossier>
          algosafe dossier ajouter <dossier> --sid <SID> --role lecteur|redacteur|coadmin [--empreinte <hex lu par la personne>] [--jusqu-au AAAA-MM-JJ]
          algosafe dossier inviter <dossier> --personne <nom> --role lecteur|redacteur|coadmin --fichier <invitation> [--lieu <où trouver le stockage>]
          algosafe dossier accepter-reponse <dossier> --fichier <réponse>
          algosafe invitation ouvrir --fichier <invitation> --code <code> (--reponse <fichier> | --deposer <dossier partagé>)
          algosafe licence verifier <fichier> [--application windows|android]
                                                         Vérifie une licence signée par l'éditeur (hors ligne)
          algosafe licence installer <fichier>           Copie la licence sur ce poste (%LOCALAPPDATA%\Algosafe\licences)
          algosafe licence etat [--dossier <dossier>]... Licence trouvée sur ce poste et dans les dossiers donnés
          algosafe licence demander --titulaire <nom> --email <adresse> --statut particulier|entreprise|organisme-public|association|autre
              --postes <n> [--nom <contact>] [--applications windows,android] [--type gratuite|payante] [--message <texte>]
                                                         Affiche l'e-mail de demande de licence à envoyer à support@algosafe.fr
          algosafe dossier fin-acces <dossier> --sid <SID> --date AAAA-MM-JJ|aucune
          algosafe dossier retirer <dossier> --sid <SID>
          algosafe dossier transmettre <dossier> --sid <SID>
          algosafe dossier renommer <dossier> --nom <nom>  Nom signé dans le journal (personnes autorisées), puis
                                                         dossier du partage renommé
          algosafe dossier renommer-deplacer <dossier> --qui proprietaire|administrateurs|designes [--sid <SID>,…]
                                                         Qui peut renommer ou déplacer (propriétaire) ; fixe
                                                         l'emplacement actuel (chemin \\serveur\partage\…)
          algosafe chiffrer <dossier> <fichier> [...] [--dans <sous-dossier>]
                                                         Dépose des fichiers chiffrés (<UUID>.sec)
          algosafe lister <dossier>                      Affiche les noms réels, sous-dossiers compris
          algosafe dechiffrer <dossier> <chemin ou UUID> --sortie <dossier>
                      [--recuperation <x.prive.json>|personnelle [--cle-de-securite] [--motif <texte>]]
                                                         Avec une clé de récupération (code demandé, ou YubiKey) :
                                                         un avis signé est déposé pour les administrateurs
          algosafe dossier avis <dossier>                Avis d'utilisation des clés de récupération
          algosafe versions lister <dossier> <fichier>
          algosafe versions restaurer <dossier> <fichier> <numéro>
                                                         Versions précédentes (10 gardées) ; la version remplacée reste dans l'historique
          algosafe corbeille lister|vider <dossier> [--jours 90]
          algosafe corbeille restaurer <dossier> <numéro ou nom>
                                                         Corbeille du dossier : voir, restaurer, vider (90 jours par défaut)
          algosafe dossier en-clair <dossier> [--chiffrer oui]
                                                         Fichiers déposés en clair sur le partage (et les chiffrer)
          algosafe dossier remettre <dossier> [--oui]    Dossier Algosafe rangé dedans chiffré par erreur (0.50 et avant) :
                                                         le remet à sa place sur le partage
          algosafe dossier rechiffrer <dossier>          Rechiffre avec la clé actuelle après un retrait
          algosafe dossier post-quantique <dossier>      Renouvelle la clé pour les membres qui ont une clé post-quantique,
                                                         puis rechiffre (fait aussi par l'agent d'un administrateur)
          algosafe dossier activite <dossier> [--jours 30]
                                                         Journal d'activité signé (qui a fait quoi)
          algosafe dossier verifier <dossier>            Vérifie toutes les signatures (fichiers, versions, corbeille,
                                                         journal d'activité) sans rien modifier

        Liste des services (signée par le responsable des services) :
          algosafe services creer --pole-recuperation <x.pub.json> [--dernier-recours <x.pub.json>]
          algosafe services afficher
          algosafe services ajouter --nom <service> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json> [--pole <pôle>]
          algosafe services pole-ajouter --nom <pôle> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services pole-responsable --nom <pôle> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services pole-retirer --nom <pôle>
          algosafe services rattacher --nom <service> [--pole <pôle>]   (sans --pole : le service ne dépend d'aucun pôle)
          algosafe services cadre --nom <service> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services membre --nom <service> --sid <SID> [--retirer oui] [--partage oui]
                                                         (--partage oui : identifiant partagé du service, pas une personne)
          algosafe services type --nom <service> --sid <SID> --partage oui|non
          algosafe services reglages --nom <service> --sid <SID> [--hors-ligne …] [--hors-ligne-max …] [--parano …] [--dossier-personnel …] [--demarrage-auto …]
                                                         (réglages imposés à ce membre par ses responsables ; l'installateur garde le dernier mot)
          algosafe services pole --sid <SID> --empreinte <hex> --recuperation <x.pub.json>
                     (responsable des services sortant, ou deux responsables de service si sa clé est perdue)
          algosafe services dernier-recours --recuperation <x.pub.json>
          algosafe services domaine --domaine <S-1-5-21-x-y-z|non>
          algosafe services epingler --empreinte <hex>   Au déploiement : épingle la liste sur ce poste (empreinte de « services creer »)
          --services <dossier>   Emplacement de la liste (défaut : .algosafe-services à côté de l'annuaire)

        Réglages du parc (signés par un installateur ; aucun accès aux dossiers) :
          algosafe parc creer                            Crée les réglages ; vous êtes le premier installateur (empreinte affichée)
          algosafe parc afficher
          algosafe parc epingler --empreinte <hex>       Ce poste suit les réglages (et les versions validées par l'installateur)
          algosafe parc regler [--sans-domaine oui|non|libre] [--hors-ligne oui|non|libre] [--hors-ligne-max 7|14|30|libre]
                               [--parano impose|interdit|libre] [--mises-a-jour oui|non|libre] [--demarrage-auto oui|non|libre] [--icone-dossier a|b|c|d|libre] [--partage-transparent oui|non|libre] [--post-quantique oui|non|libre] [--renommer-deplacer proprietaire|administrateurs|libre]
                               [--dossier-personnel autorise|interdit|libre] [--compte-partage oui|non]
          algosafe parc exception <nom> --personnes <SID ou K-...>[,...] [mêmes options] | parc exception <nom> --retirer oui
          algosafe parc personne --sid <SID ou K-...> [mêmes options] | parc personne --sid <…> --retirer oui   (réglages individuels)
          algosafe parc installateur ajouter --sid <SID ou K-...> --empreinte <hex lu par la personne>
          algosafe parc installateur retirer --sid <SID ou K-...>
          algosafe parc postes                           Postes qui suivent ce parc et autres parcs repérés (fiches de présence)
          algosafe parc licence (--titulaire <nom> | --aucune)
                                                         Exige une licence de ce titulaire (sinon lecture seule ; agents 0.30.0 ou plus)
          algosafe parc rattacher --vers <dossier .algosafe-parc> --empreinte <hex donné par son installateur>
                                                         Les postes de ce parc passent à l'autre parc (plus de modification ensuite)
          algosafe parc reprendre --depuis <dossier .algosafe-parc>
                                                         Reprend installateurs et exceptions d'un parc rattaché à celui-ci
          --parc <dossier>       Emplacement des réglages (défaut : .algosafe-parc à côté de l'annuaire)

        Sauvegarde chiffrée et versionnée (disque USB) :
          algosafe sauvegarde faire <disque> <dossier> [...] [--forcer oui]
                                                         Instantané des dossiers (déjà chiffrés) ; arrêt si plus
                                                         de 20 % des fichiers ont changé, sauf --forcer oui
          algosafe sauvegarde lister <disque> [...]
          algosafe sauvegarde restaurer <disque> [...] --vers <dossier> [--dossier <UUID>] [--date <aaaa-mm-jj>]
                      [--code personnel]                 Combine plusieurs disques ; prend l'instantané le plus récent

        Options communes :
          --annuaire <dossier>   Annuaire des clés de signature (défaut : <dossier parent>\.algosafe-annuaire)
          --simulation <SID>     Hors Windows : DPAPI-NG SIMULÉ, NON SÉCURISÉ (tests uniquement)
        """;

    private const string UsageEnglish = """
        Algosafe, command-line prototype (command and option names are in French)

          algosafe identite creer                        Creates your signing key in the directory
          algosafe identite afficher                     Shows your SID and your key's fingerprint
          algosafe identite sans-domaine creer --nom <name> [--annuaire <folder>]
                                                         PC outside a domain: creates your identity and shows its paper code
          algosafe identite sans-domaine restaurer --annuaire <folder> --id <K-...>
                                                         Recovers your identity on a new PC (asks for the paper code)
          algosafe identite sans-domaine publier --annuaire <folder>
                                                         Publishes your record in a share's directory (also done when a folder is opened)
          algosafe identite sans-domaine protection compte-windows|tpm|cle-de-securite [--certificat <thumbprint>]
                                                         Changes what protects your keys on this PC
          algosafe identite post-quantique creer|restaurer --annuaire <folder> [--code <code>]
                                                         Post-quantum key of your domain account (paper code)
          algosafe recuperation creer --nom <name> --sortie <folder>
                                                         Creates a recovery key and shows its paper code
          algosafe recuperation post-quantique --prive <file.prive.json> [--code <code>]
                                                         Upgrades a recovery key to post-quantum (same paper code)
          algosafe recuperation cle-de-securite essai     Checks that Windows and the YubiKey can open a recovery key
          algosafe recuperation cle-de-securite ajouter|retirer|liste --prive <file.prive.json> [--nom <name>] [--code <code>]
                                                         YubiKey (FIDO2) that opens the key without the paper code (the code stays valid)
          algosafe dossier creer <folder> [--service <name>]  Recovery keys taken from the department list
          algosafe dossier creer <folder> --recuperation <x.pub.json> [...] [--service <name>]   (without a department list)
          algosafe dossier creer <folder> --personnel    Personal folder: no department, personal paper code
          algosafe dossier code-personnel <folder>       New personal code (the old one will no longer work)
          algosafe dossier service <folder> [--service <name>]
                                                         Applies the department list (new manager, other department)
          algosafe dossier afficher <folder>
          algosafe dossier ajouter <folder> --sid <SID> --role lecteur|redacteur|coadmin [--empreinte <hex read by the person>] [--jusqu-au YYYY-MM-DD]
          algosafe dossier inviter <folder> --personne <name> --role lecteur|redacteur|coadmin --fichier <invitation> [--lieu <where to find the storage>]
          algosafe dossier accepter-reponse <folder> --fichier <answer>
          algosafe invitation ouvrir --fichier <invitation> --code <code> (--reponse <file> | --deposer <shared folder>)
          algosafe licence verifier <file> [--application windows|android]
                                                         Checks a licence signed by the publisher (offline)
          algosafe licence installer <file>              Copies the licence to this PC (%LOCALAPPDATA%\Algosafe\licences)
          algosafe licence etat [--dossier <folder>]...  Licence found on this PC and in the given folders
          algosafe licence demander --titulaire <name> --email <address> --statut particulier|entreprise|organisme-public|association|autre
              --postes <n> [--nom <contact>] [--applications windows,android] [--type gratuite|payante] [--message <text>]
                                                         Prints the licence request email to send to support@algosafe.fr
                                                         (lecteur = reader, redacteur = editor, coadmin = co-administrator)
          algosafe dossier fin-acces <folder> --sid <SID> --date YYYY-MM-DD|aucune
          algosafe dossier retirer <folder> --sid <SID>
          algosafe dossier transmettre <folder> --sid <SID>
          algosafe dossier renommer <folder> --nom <name>  Name signed in the journal (allowed people), then
                                                         share folder renamed
          algosafe dossier renommer-deplacer <folder> --qui proprietaire|administrateurs|designes [--sid <SID>,…]
                                                         Who can rename or move (owner); fixes the current
                                                         location (\\server\share\… path)
          algosafe chiffrer <folder> <file> [...] [--dans <subfolder>]
                                                         Drops encrypted files (<UUID>.sec)
          algosafe lister <folder>                       Shows the real names, subfolders included
          algosafe dechiffrer <folder> <path or UUID> --sortie <folder>
                      [--recuperation <x.prive.json>|personnelle [--cle-de-securite] [--motif <text>]]
                                                         With a recovery key (code requested, or YubiKey):
                                                         a signed notice is left for the administrators
          algosafe dossier avis <folder>                 Notices of recovery key use
          algosafe versions lister <folder> <file>
          algosafe versions restaurer <folder> <file> <number>
                                                         Previous versions (10 kept); the replaced version stays in the history
          algosafe corbeille lister|vider <folder> [--jours 90]
          algosafe corbeille restaurer <folder> <number or name>
                                                         Folder recycle bin: view, restore, empty (90 days by default)
          algosafe dossier en-clair <folder> [--chiffrer oui]
                                                         Files left unencrypted on the share (and encrypt them)
          algosafe dossier remettre <folder> [--oui]     Algosafe folder stored inside, encrypted by mistake (0.50 and
                                                         earlier): puts it back in its place on the share
          algosafe dossier rechiffrer <folder>           Re-encrypts with the current key after a removal
          algosafe dossier post-quantique <folder>       Renews the key for members who have a post-quantum key,
                                                         then re-encrypts (also done by an administrator's agent)
          algosafe dossier activite <folder> [--jours 30]
                                                         Signed activity log (who did what)
          algosafe dossier verifier <folder>             Checks every signature (files, versions, recycle bin,
                                                         activity log) without changing anything

        Department list (signed by the departments manager):
          algosafe services creer --pole-recuperation <x.pub.json> [--dernier-recours <x.pub.json>]
          algosafe services afficher
          algosafe services ajouter --nom <department> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json> [--pole <pole>]
          algosafe services pole-ajouter --nom <pole> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services pole-responsable --nom <pole> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services pole-retirer --nom <pole>
          algosafe services rattacher --nom <department> [--pole <pole>]   (without --pole: the department belongs to no pole)
          algosafe services cadre --nom <department> --cadre <SID> --empreinte <hex> --recuperation <x.pub.json>
          algosafe services membre --nom <department> --sid <SID> [--retirer oui] [--partage oui]
                                                         (--partage oui: shared account of the department, not a person)
          algosafe services type --nom <department> --sid <SID> --partage oui|non
          algosafe services reglages --nom <department> --sid <SID> [--hors-ligne …] [--hors-ligne-max …] [--parano …] [--dossier-personnel …] [--demarrage-auto …]
                                                         (settings enforced on this member by their managers; the installer has the last word)
          algosafe services pole --sid <SID> --empreinte <hex> --recuperation <x.pub.json>
                     (outgoing departments manager, or two department managers if their key is lost)
          algosafe services dernier-recours --recuperation <x.pub.json>
          algosafe services domaine --domaine <S-1-5-21-x-y-z|non>
          algosafe services epingler --empreinte <hex>   At deployment: pins the list on this PC (fingerprint from "services creer")
          --services <folder>    Location of the list (default: .algosafe-services next to the directory)

        Fleet settings (signed by an installer; no access to folders):
          algosafe parc creer                            Creates the settings; you are the first installer (fingerprint shown)
          algosafe parc afficher
          algosafe parc epingler --empreinte <hex>       This PC follows the settings (and the versions approved by the installer)
          algosafe parc regler [--sans-domaine oui|non|libre] [--hors-ligne oui|non|libre] [--hors-ligne-max 7|14|30|libre]
                               [--parano impose|interdit|libre] [--mises-a-jour oui|non|libre] [--demarrage-auto oui|non|libre] [--icone-dossier a|b|c|d|libre] [--partage-transparent oui|non|libre] [--post-quantique oui|non|libre] [--renommer-deplacer proprietaire|administrateurs|libre]
                               [--dossier-personnel autorise|interdit|libre] [--compte-partage oui|non]
                                                         (oui = yes, non = no, libre = left to each person)
          algosafe parc exception <name> --personnes <SID or K-...>[,...] [same options] | parc exception <name> --retirer oui
          algosafe parc personne --sid <SID or K-...> [same options] | parc personne --sid <…> --retirer oui   (individual settings)
          algosafe parc installateur ajouter --sid <SID or K-...> --empreinte <hex read by the person>
          algosafe parc installateur retirer --sid <SID or K-...>
          algosafe parc postes                           PCs that follow this fleet and other fleets found (presence records)
          algosafe parc licence (--titulaire <name> | --aucune)
                                                         Requires a licence for this licensee (otherwise read-only; agents 0.30.0 or later)
          algosafe parc rattacher --vers <.algosafe-parc folder> --empreinte <hex given by its installer>
                                                         The PCs of this fleet move to the other fleet (no more changes afterwards)
          algosafe parc reprendre --depuis <.algosafe-parc folder>
                                                         Takes over installers and exceptions from a fleet attached to this one
          --parc <folder>        Location of the settings (default: .algosafe-parc next to the directory)

        Encrypted, versioned backup (USB drive):
          algosafe sauvegarde faire <drive> <folder> [...] [--forcer oui]
                                                         Snapshot of the folders (already encrypted); stops if more
                                                         than 20% of the files changed, unless --forcer oui
          algosafe sauvegarde lister <drive> [...]
          algosafe sauvegarde restaurer <drive> [...] --vers <folder> [--dossier <UUID>] [--date <yyyy-mm-dd>]
                      [--code personnel]                 Combines several drives; takes the most recent snapshot

        Common options:
          --annuaire <folder>    Directory of signing keys (default: <parent folder>\.algosafe-annuaire)
          --simulation <SID>     Outside Windows: SIMULATED DPAPI-NG, NOT SECURE (tests only)
        Language: set ALGOSAFE_LANGUE=fr or en to override the Windows language.
        """;
}
