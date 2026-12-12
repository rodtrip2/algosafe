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

/// <summary>
/// Outil en ligne de commande du prototype. Il manipule directement un dossier (local ou sur le partage)
/// pour valider le format et les règles d'accès avant d'écrire l'agent avec l'API Cloud Files.
/// </summary>
public static class Program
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

    public static int Main(string[] args)
    {
        // Fiche d'identité du compte mémorisée sur le poste (fiche fabriquée ou remplacée dans l'annuaire refusée).
        // Pas en simulation : les essais y créent plusieurs identités factices pour le même compte.
        if (!args.Contains("--simulation")) IdentityStore.Guard = new OwnIdentityGuard(PinStore.Default());
        try
        {
            var a = new Args(args);
            var sent = RecoveryNotices.FlushQueue();
            if (sent > 0) Console.WriteLine(T($"{sent} avis de récupération en attente envoyé(s) aux administrateurs.", $"{sent} pending recovery notice(s) sent to the administrators."));
            switch (a.Positional(0), a.Positional(1))
            {
                case ("identite", "creer"): return CreateIdentity(a);
                case ("identite", "afficher"): return ShowIdentity(a);
                case ("identite", "post-quantique") when a.Positional(2) == "creer": return CreateDomainPostQuantum(a);
                case ("identite", "post-quantique") when a.Positional(2) == "restaurer": return RestoreDomainPostQuantum(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "creer": return CreateOffDomainIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "restaurer": return RestoreOffDomainIdentity(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "protection": return ChangeOffDomainProtection(a);
                case ("identite", "sans-domaine") when a.Positional(2) == "publier": return PublishOffDomainIdentity(a);
                case ("recuperation", "creer"): return CreateRecovery(a);
                case ("recuperation", "post-quantique"): return UpgradeRecovery(a);
                case ("recuperation", "cle-de-securite"): return RecoverySecurityKeyCommand(a);
                case ("dossier", "creer"): return CreateFolder(a);
                case ("dossier", "afficher"): return ShowFolder(a);
                case ("dossier", "ajouter"): return AddMember(a);
                case ("dossier", "inviter"): return Invite(a);
                case ("dossier", "accepter-reponse"): return AcceptAnswer(a);
                case ("invitation", "ouvrir"): return OpenInvitation(a);
                case ("licence", "verifier"): return CheckLicence(a);
                case ("licence", "installer"): return InstallLicence(a);
                case ("licence", "etat"): return LicenceState(a);
                case ("licence", "demander"): return RequestLicence(a);
                case ("dossier", "retirer"): return RemoveMember(a);
                case ("dossier", "fin-acces"): return SetExpiry(a);
                case ("dossier", "transmettre"): return Transfer(a);
                case ("dossier", "renommer"): return RenameFolder(a);
                case ("dossier", "renommer-deplacer"): return SetMoveControl(a);
                case ("dossier", "avis"): return ShowNotices(a);
                case ("dossier", "service"): return ApplyServices(a);
                case ("dossier", "en-clair"): return PlainFiles(a);
                case ("dossier", "rechiffrer"): return Reencrypt(a);
                case ("dossier", "post-quantique"): return UpgradeFolderPostQuantum(a);
                case ("dossier", "activite"): return ShowActivity(a);
                case ("dossier", "verifier"): return VerifyFolder(a);
                case ("corbeille", "lister" or "restaurer" or "vider"): return Trash(a);
                case ("versions", "lister" or "restaurer"): return Versions(a);
                case ("dossier", "code-personnel"): return NewPersonalCode(a);
                case ("services", "creer"): return CreateServices(a);
                case ("services", "afficher"): return ShowServices(a);
                case ("services", "ajouter"): return EditServices(a, (l, me) => ServiceRules.AddService(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation")), a.Option("pole")));
                case ("services", "pole-ajouter"): return EditServices(a, (l, me) => ServiceRules.AddPole(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "pole-responsable"): return EditServices(a, (l, me) => ServiceRules.ChangePoleManager(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "pole-retirer"): return EditServices(a, (l, me) => ServiceRules.RemovePole(l, a.Require("nom")));
                case ("services", "rattacher"): return EditServices(a, (l, me) => ServiceRules.SetServicePole(l, a.Require("nom"), a.Option("pole")));
                case ("services", "cadre"): return EditServices(a, (l, me) => ServiceRules.ChangeCadre(l, a.Require("nom"), a.Require("cadre"),
                    VerifiedKey(a, a.Require("cadre")), ReadPublic(a.Require("recuperation"))));
                case ("services", "membre"): return EditServices(a, (l, me) => ServiceRules.SetMember(l, a.Require("nom"), a.Require("sid"),
                    a.Option("retirer") is not ("oui" or "1"), shared: a.Option("partage") is "oui" or "1"));
                case ("services", "type"): return EditServices(a, (l, me) => ServiceRules.SetShared(l, a.Require("nom"), a.Require("sid"),
                    a.Require("partage") switch { "oui" or "1" => true, "non" or "0" => false, var v => throw new ArgumentException(T($"--partage : oui ou non, pas « {v} ».", $"--partage: oui or non, not \"{v}\".")) }));
                case ("services", "reglages"):
                {
                    var service = a.Require("nom");
                    var sid = a.Require("sid");
                    return EditServices(a, (l, me) => ServiceRules.SetMemberSettings(l, service, sid,
                        FleetOptions(a, l.Service(service)?.SettingsOf(sid) ?? FleetSettings.None)));
                }
                case ("services", "dernier-recours"): return EditServices(a, (l, me) => ServiceRules.SetLastResort(l, ReadPublic(a.Require("recuperation"))));
                case ("services", "domaine"): return EditServices(a, (l, me) => ServiceRules.SetDomainOnly(l,
                    a.Require("domaine") is "non" or "no" ? null : a.Require("domaine")));
                case ("services", "pole"): return ChangePole(a);
                case ("parc", "creer"): return CreateFleet(a);
                case ("parc", "afficher"): return ShowFleet(a);
                case ("parc", "epingler"):
                {
                    var d = FleetDirectory.PinExplicit(FleetPath(a), PinStore.Default(), a.Require("empreinte"));
                    Console.WriteLine(T($"Réglages du parc épinglés sur ce poste ({d.Path}, version {d.Current.Sequence}). L'agent les applique dans l'heure.", $"Fleet settings pinned on this PC ({d.Path}, version {d.Current.Sequence}). The agent applies them within the hour."));
                    return 0;
                }
                case ("parc", "regler"): return EditFleet(a, (r, k, me) => FleetRules.SetSettings(r, FleetOptions(a, r.Settings), k, me));
                case ("parc", "exception"):
                {
                    var name = a.RequirePositional(2, T("nom de l'exception", "exception name"));
                    var existing = LoadFleet(a).Current.Exceptions.FirstOrDefault(e => string.Equals(e.Label, name, StringComparison.OrdinalIgnoreCase));
                    if (a.Option("retirer") is "oui" or "1")
                        return EditFleet(a, (r, k, me) => FleetRules.SetException(r, name, [], FleetSettings.None, k, me));
                    var sids = a.Option("personnes") is { } list ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
                        : existing?.Sids.ToList() ?? throw new ArgumentException(T("Option manquante : --personnes.", "Missing option: --personnes."));
                    return EditFleet(a, (r, k, me) => FleetRules.SetException(r, name, sids, FleetOptions(a, existing?.Settings ?? FleetSettings.None), k, me));
                }
                case ("parc", "personne"):
                {
                    var sid = a.Require("sid");
                    var current = LoadFleet(a).Current.Person(sid)?.Settings ?? FleetSettings.None;
                    var settings = a.Option("retirer") is "oui" or "1" ? FleetSettings.None : FleetOptions(a, current);
                    return EditFleet(a, (r, k, me) => FleetRules.SetPerson(r, sid, sid, settings, k, me));
                }
                case ("parc", "installateur") when a.Positional(2) == "ajouter":
                    return EditFleet(a, (r, k, me) => FleetRules.AddInstaller(r,
                        FleetRules.InstallerFromStore(FleetIdentities(a), a.Require("sid"), a.Require("sid"), a.Require("empreinte")), k, me));
                case ("parc", "postes"): return FleetPosts(a);
                case ("parc", "licence"):
                    return EditFleet(a, (r, k, me) => FleetRules.SetRequiredLicence(r, a.Option("titulaire") is { } t ? t
                        : a.Flag("aucune") ? null : throw new ArgumentException(T("Option manquante : --titulaire <nom> ou --aucune.", "Missing option: --titulaire <name> or --aucune.")), k, me));
                case ("parc", "rattacher"):
                {
                    var target = FleetDirectory.Load(a.Require("vers"));
                    var current = LoadFleet(a);
                    return EditFleet(a, (r, k, me) => FleetRules.MergeInto(current, target, a.Require("empreinte"), k, me));
                }
                case ("parc", "reprendre"):
                {
                    var merged = FleetDirectory.Load(a.Require("depuis"));
                    var mine = LoadFleet(a);
                    if (merged.Current.MergedInto?.Fingerprint != mine.Fingerprint)
                        throw new InvalidOperationException(T("Ce parc n'est pas rattaché au vôtre : seul un parc rattaché par un de ses installateurs peut être repris.", "This fleet is not attached to yours: only a fleet attached by one of its installers can be taken over."));
                    foreach (var i in merged.Current.Installers.Where(i => mine.Current.Installer(i.Sid) is null))
                        EditFleet(a, (r, k, me) => FleetRules.AddInstaller(r, i, k, me));
                    return merged.Current.Exceptions.Count == 0 ? 0 : EditFleet(a, (r, k, me) => FleetRules.ImportExceptions(r, merged.Current, k, me));
                }
                case ("parc", "installateur") when a.Positional(2) == "retirer":
                    return EditFleet(a, (r, k, me) => FleetRules.RemoveInstaller(r, a.Require("sid"), k, me));
                case ("services", "epingler"):
                {
                    var path = ServicesPath(a);
                    var d = ServiceDirectory.PinExplicit(path, PinStore.Default(), a.Require("empreinte"));
                    Console.WriteLine(T($"Liste des services épinglée sur ce poste ({path}, version {d.Current.Sequence}).", $"Department list pinned on this PC ({path}, version {d.Current.Sequence})."));
                    return 0;
                }
                case ("sauvegarde", "faire"): return BackupFolders(a);
                case ("sauvegarde", "lister"): return ListBackups(a);
                case ("sauvegarde", "restaurer"): return RestoreBackups(a);
                case ("chiffrer", _): return EncryptFiles(a);
                case ("lister", _): return ListFiles(a);
                case ("dechiffrer", _): return DecryptFile(a);
                default: Console.WriteLine(English ? UsageEnglish : Usage); return a.Positional(0) is null ? 0 : 2;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                       or ArgumentException or IOException or System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine(T("Erreur : ", "Error: ") + ex.Message);
            return 1;
        }
    }

    // ---------- Identité et récupération ----------

    private static int CreateIdentity(Args a)
    {
        var protector = Protector(a);
        var store = Identities(a, a.Option("annuaire") ?? throw new ArgumentException(T("Précisez --annuaire.", "Specify --annuaire.")));
        var record = store.Create(protector);
        Console.WriteLine(T($"Clé de signature créée pour {record.Sid}.", $"Signing key created for {record.Sid}."));
        Console.WriteLine(T($"Empreinte : {Fingerprint(record.PublicKey)}", $"Fingerprint: {Fingerprint(record.PublicKey)}"));
        Console.WriteLine(T("Faites vérifier cette empreinte de vive voix par les administrateurs qui vous ajoutent.", "Have the administrators who add you check this fingerprint out loud."));
        return 0;
    }

    private static int ShowIdentity(Args a)
    {
        var protector = Protector(a);
        var record = new IdentityStore(a.Require("annuaire")).Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException(T("Aucune clé de signature pour ce compte dans cet annuaire.", "No signing key for this account in this directory."));
        if (record.Name is not null) Console.WriteLine(T($"Nom : {record.Name}", $"Name: {record.Name}"));
        Console.WriteLine(T($"Compte : {record.Sid}", $"Account: {record.Sid}"));
        Console.WriteLine(T($"Empreinte : {Fingerprint(record.PublicKey)}", $"Fingerprint: {Fingerprint(record.PublicKey)}"));
        return 0;
    }

    /// <summary>Clé post-quantique du compte du domaine (comme l'agent quand le parc l'impose) ; code papier affiché une fois.</summary>
    private static int CreateDomainPostQuantum(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        var (store, protector, record) = DomainAccount(a);
        var local = PcIdentity.LoadPostQuantum(record.Sid);
        if (DomainPostQuantum.VerifiedPublicKey(record) is { } published)
        {
            Console.WriteLine(local is not null && local.PublicKey.AsSpan().SequenceEqual(published)
                ? T("Ce compte a déjà sa clé post-quantique sur ce poste.", "This account already has its post-quantum key on this PC.")
                : T("La fiche porte déjà une clé post-quantique : retrouvez-la avec « identite post-quantique restaurer ».", "The record already carries a post-quantum key: recover it with \"identite post-quantique restaurer\"."));
            return local is not null && local.PublicKey.AsSpan().SequenceEqual(published) ? 0 : 1;
        }
        using var signing = store.OpenOwn(protector);
        if (local?.Backup is not null)
        {
            store.PublishPostQuantum(DomainPostQuantum.Attach(record, signing, local));
            Console.WriteLine(T("Clé post-quantique de ce poste publiée dans l'annuaire.", "This PC's post-quantum key published in the directory."));
            return 0;
        }
        var (updated, created, code) = DomainPostQuantum.Create(record, signing, new WindowsAccountKeyProtection());
        PcIdentity.SavePostQuantum(created);
        store.PublishPostQuantum(updated);
        Console.WriteLine(T($"Clé post-quantique créée pour {record.Sid} et publiée.", $"Post-quantum key created for {record.Sid} and published."));
        Console.WriteLine();
        Console.WriteLine(T("  CODE PAPIER : ", "  PAPER CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier : il retrouve cette clé sur un autre poste. Il ne sera plus jamais affiché.", "Write this code down on paper: it recovers this key on another PC. It will never be shown again."));
        return 0;
    }

    private static int RestoreDomainPostQuantum(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        var (_, _, record) = DomainAccount(a);
        if (DomainPostQuantum.VerifiedPublicKey(record) is null) throw new InvalidOperationException(T("Cette fiche n'a pas de clé post-quantique.", "This record has no post-quantum key."));
        var code = a.Option("code");
        if (code is null) { Console.Write(T("Code papier post-quantique : ", "Post-quantum paper code: ")); code = Console.ReadLine() ?? ""; }
        PcIdentity.SavePostQuantum(DomainPostQuantum.Restore(record, code, new WindowsAccountKeyProtection()));
        Console.WriteLine(T("Clé post-quantique retrouvée sur ce poste.", "Post-quantum key recovered on this PC."));
        return 0;
    }

    private static (IdentityStore Store, IMemberKeyProtector Protector, IdentityRecord Record) DomainAccount(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        if (PcIdentity.Own() is not null) throw new InvalidOperationException(T("Identité sans domaine : elle est hybride dès sa création quand le parc l'impose ; rien à faire ici.", "No-domain identity: it is hybrid from creation when the fleet requires it; nothing to do here."));
        var store = new IdentityStore(a.Require("annuaire"));
        var protector = Protector(a, explicitStore: store);
        var record = store.Find(protector.CurrentUserSid)
            ?? throw new InvalidOperationException(T("Aucune clé de signature pour ce compte dans cet annuaire (algosafe identite creer).", "No signing key for this account in this directory (algosafe identite creer)."));
        return (store, protector, record);
    }

    private static int CreateOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("L'identité sans domaine est protégée par le compte Windows : commande réservée à Windows.", "The no-domain identity is protected by the Windows account: Windows-only command."));
        if (PcIdentity.HasOffDomainIdentity) throw new InvalidOperationException(T("Ce compte a déjà une identité sans domaine sur ce poste : ", "This account already has a no-domain identity on this PC: ") + PcIdentity.DefaultFile);
        var (record, local, code) = OffDomainIdentity.Create(a.Require("nom"), new WindowsAccountKeyProtection());
        Console.WriteLine(T($"Identité créée : {record.Name} ({record.Sid})", $"Identity created: {record.Name} ({record.Sid})"));
        Console.WriteLine(T($"Empreinte : {Fingerprint(record.PublicKey)}", $"Fingerprint: {Fingerprint(record.PublicKey)}"));
        Console.WriteLine();
        Console.WriteLine(T("  CODE PAPIER : ", "  PAPER CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier et gardez-le en lieu sûr : il permet de retrouver votre identité sur un autre poste.", "Write this code down on paper and keep it somewhere safe: it lets you recover your identity on another PC."));
        Console.WriteLine(T("Il ne sera plus jamais affiché.", "It will never be shown again."));
        var file = new PcIdentityFile(local, record);
        PcIdentity.Save(file);
        if (a.Option("annuaire") is { } dir) { new IdentityStore(dir).PublishOffDomain(record); Console.WriteLine(T("Fiche publiée dans ", "Record published in ") + dir); }
        else Console.WriteLine(T("La fiche sera publiée dans l'annuaire du partage à l'ouverture de votre premier dossier.", "The record will be published in the share's directory when you open your first folder."));
        return 0;
    }

    private static int RestoreOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("L'identité sans domaine est protégée par le compte Windows : commande réservée à Windows.", "The no-domain identity is protected by the Windows account: Windows-only command."));
        if (PcIdentity.HasOffDomainIdentity) throw new InvalidOperationException(T("Ce compte a déjà une identité sans domaine sur ce poste : ", "This account already has a no-domain identity on this PC: ") + PcIdentity.DefaultFile);
        var id = a.Require("id");
        var record = new IdentityStore(a.Require("annuaire")).Find(id) ?? throw new InvalidOperationException(T($"Aucune fiche {id} dans cet annuaire.", $"No record {id} in this directory."));
        // Le code est lu au clavier, jamais en argument (il resterait dans l'historique).
        var local = OffDomainIdentity.Restore(record, Passphrase(T($"Code papier de {record.Name} : ", $"Paper code for {record.Name}: ")), new WindowsAccountKeyProtection());
        PcIdentity.Save(new PcIdentityFile(local, record));
        Console.WriteLine(T($"Identité retrouvée sur ce poste : {record.Name} ({record.Sid}).", $"Identity recovered on this PC: {record.Name} ({record.Sid})."));
        return 0;
    }

    private static int PublishOffDomainIdentity(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        var file = PcIdentityFile.Load(PcIdentity.DefaultFile) ?? throw new InvalidOperationException(T("Pas d'identité sans domaine sur ce poste.", "No no-domain identity on this PC."));
        new IdentityStore(a.Require("annuaire")).PublishOffDomain(file.Public);
        Console.WriteLine(T($"Fiche de {file.Public.Name} ({file.Public.Sid}) publiée.", $"Record of {file.Public.Name} ({file.Public.Sid}) published."));
        return 0;
    }

    private static int ChangeOffDomainProtection(Args a)
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException(T("Commande réservée à Windows.", "Windows-only command."));
        ILocalKeyProtection to = a.RequirePositional(3, "protection") switch
        {
            "compte-windows" => new WindowsAccountKeyProtection(),
            "tpm" => TpmKeyProtection.IsAvailable() ? new TpmKeyProtection() : throw new InvalidOperationException(T("Aucune puce TPM utilisable sur ce poste.", "No usable TPM chip on this PC.")),
            "cle-de-securite" => new SmartCardKeyProtection(a.Option("certificat")
                ?? SmartCardKeyProtection.Candidates() switch
                {
                    [var only] => only.Thumbprint,
                    [] => throw new InvalidOperationException(T("Aucune clé de sécurité trouvée (certificat RSA sur carte à puce, ex. YubiKey PIV 9d).", "No security key found (RSA certificate on a smart card, e.g. YubiKey PIV 9d).")),
                    var many => throw new ArgumentException(T("Plusieurs certificats : précisez --certificat parmi ", "Several certificates: specify --certificat among ") + string.Join(", ", many.Select(c => $"{c.Thumbprint} ({c.Subject})"))),
                }),
            var other => throw new ArgumentException(T($"Protection inconnue : {other}.", $"Unknown protection: {other}.")),
        };
        PcIdentity.ChangeProtection(to);
        Console.WriteLine(T($"Clés de votre identité désormais protégées par : {to.Kind}.", $"Your identity keys are now protected by: {to.Kind}."));
        return 0;
    }

    private static int CreateRecovery(Args a)
    {
        var name = a.Require("nom");
        var dir = a.Require("sortie");
        Directory.CreateDirectory(dir);
        var (pub, priv, code) = RecoveryKeys.Generate(name, hybrid: PostQuantumPolicy.NewKeysHybrid);
        var baseName = Path.Combine(dir, SafeFileName(name));
        File.WriteAllText(baseName + ".pub.json", JsonSerializer.Serialize(pub, JsonOptions));
        File.WriteAllText(baseName + ".prive.json", JsonSerializer.Serialize(priv, JsonOptions));
        Console.WriteLine(T($"Clé de récupération « {name} » créée :", $"Recovery key \"{name}\" created:"));
        Console.WriteLine(T($"  publique : {baseName}.pub.json   (à donner aux créateurs de dossiers)", $"  public:  {baseName}.pub.json   (give it to folder creators)"));
        Console.WriteLine(T($"  privée   : {baseName}.prive.json (inutilisable sans le code)", $"  private: {baseName}.prive.json (useless without the code)"));
        Console.WriteLine();
        Console.WriteLine(T("  CODE PAPIER : ", "  PAPER CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier et remettez-le au détenteur. Il ne sera plus jamais affiché.", "Write this code down on paper and hand it to the holder. It will never be shown again."));
        return 0;
    }

    private static int UpgradeRecovery(Args a)
    {
        var path = a.Require("prive");
        var code = a.Option("code");
        if (code is null)
        {
            Console.Write(T("Code papier de cette clé : ", "Paper code of this key: "));
            code = Console.ReadLine() ?? "";
        }
        var pubPath = RecoveryKeyFiles.Upgrade(path, code);
        var pub = RecoveryKeyFiles.ReadPublic(pubPath);
        Console.WriteLine(T("Clé de récupération passée en post-quantique ; le code papier ne change pas.", "Recovery key upgraded to post-quantum; the paper code does not change."));
        Console.WriteLine(T($"  nouvelle clé publique : {pubPath}", $"  new public key: {pubPath}"));
        Console.WriteLine(T($"  empreinte : {Convert.ToHexString(pub.Fingerprint)}", $"  fingerprint: {Convert.ToHexString(pub.Fingerprint)}"));
        Console.WriteLine();
        Console.WriteLine(T("Ensuite : le responsable des services note cette nouvelle clé dans la liste des services (« algosafe services cadre » ou",
                            "Next: the departments manager records this new key in the department list (\"algosafe services cadre\" or"));
        Console.WriteLine(T("« services pole-responsable », même personne), puis les agents des administrateurs renouvellent la clé des dossiers.",
                            "\"services pole-responsable\", same person), then the administrators' agents renew the folders' key."));
        Console.WriteLine(T("Recopiez aussi le nouveau .prive.json partout où l'ancien était gardé (disques de sauvegarde, copie de secours).",
                            "Also copy the new .prive.json wherever the old one was kept (backup disks, safe copy)."));
        return 0;
    }

    private static IPrfSecurityKey SecurityKeyDevice()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException(T("Les clés de sécurité ne sont prises en charge que sous Windows.", "Security keys are only supported on Windows."));
        return new WindowsSecurityKey();
    }

    private static int RecoverySecurityKeyCommand(Args a)
    {
        var action = a.RequirePositional(2, "essai|ajouter|retirer|liste");
        if (action == "essai")
        {
            // Clé de récupération jetable : on vérifie la chaîne complète (création, secret PRF, réouverture) sans rien écrire.
            var device = SecurityKeyDevice();
            Console.WriteLine(T("Branchez votre YubiKey : Windows va demander son code PIN puis de la toucher, deux fois.", "Plug in your YubiKey: Windows will ask for its PIN then for a touch, twice."));
            var (pub, priv, code) = RecoveryKeys.Generate("essai", new Argon2Parameters(1024, 1, 1));
            var withKey = RecoveryKeys.AddSecurityKey(priv, code, device, "essai");
            Console.WriteLine(T("Identifiant créé et secret obtenu. Réouverture : code PIN et toucher encore une fois.", "Credential created and secret obtained. Reopening: PIN and touch once more."));
            using var opened = RecoveryKeys.OpenWithSecurityKey(withKey, device);
            var envelope = RecoveryKeys.Wrap(pub.PublicKey, [42]);
            if (opened.Unwrap(envelope) is not [42]) throw new InvalidOperationException(T("Réouverture incohérente.", "Inconsistent reopening."));
            Console.WriteLine(T($"ESSAI RÉUSSI : cette YubiKey peut servir de clé de récupération (API WebAuthn de Windows {(OperatingSystem.IsWindows() ? WindowsSecurityKey.ApiVersion() : 0)}).",
                                $"TEST PASSED: this YubiKey can be used as a recovery key (Windows WebAuthn API {(OperatingSystem.IsWindows() ? WindowsSecurityKey.ApiVersion() : 0)})."));
            return 0;
        }
        var path = a.Require("prive");
        switch (action)
        {
            case "liste":
            {
                var file = RecoveryKeyFiles.ReadPrivate(path);
                var keys = file.SecurityKeys ?? [];
                Console.WriteLine(T($"Clé de récupération « {file.Label} » : code papier + {keys.Count} clé(s) de sécurité.", $"Recovery key \"{file.Label}\": paper code + {keys.Count} security key(s)."));
                foreach (var k in keys) Console.WriteLine($"  - {k.Label}");
                return 0;
            }
            case "ajouter":
            {
                var name = a.Require("nom");
                var code = a.Option("code");
                if (code is null)
                {
                    Console.Write(T("Code papier de cette clé : ", "Paper code of this key: "));
                    code = Console.ReadLine() ?? "";
                }
                Console.WriteLine(T("Branchez la YubiKey : Windows va demander son code PIN puis de la toucher, deux fois.", "Plug in the YubiKey: Windows will ask for its PIN then for a touch, twice."));
                var file = RecoveryKeyFiles.AddSecurityKey(path, code, SecurityKeyDevice(), name);
                Console.WriteLine(T($"YubiKey « {name} » ajoutée : elle ouvre maintenant cette clé de récupération ({file.SecurityKeys!.Count} clé(s) de sécurité). Le code papier reste valable : gardez-le.",
                                    $"YubiKey \"{name}\" added: it now opens this recovery key ({file.SecurityKeys!.Count} security key(s)). The paper code stays valid: keep it."));
                Console.WriteLine(T("Recopiez ce .prive.json partout où l'ancien était gardé (clé USB, copie de secours).", "Copy this .prive.json wherever the old one was kept (USB drive, safe copy)."));
                return 0;
            }
            case "retirer":
            {
                var name = a.Require("nom");
                var file = RecoveryKeyFiles.RemoveSecurityKey(path, name);
                Console.WriteLine(T($"YubiKey « {name} » retirée ({file.SecurityKeys?.Count ?? 0} restante(s)).", $"YubiKey \"{name}\" removed ({file.SecurityKeys?.Count ?? 0} left)."));
                Console.WriteLine(T("Les anciennes copies du .prive.json l'acceptent encore : remplacez-les aussi.", "Old copies of the .prive.json still accept it: replace them too."));
                return 0;
            }
            default: throw new ArgumentException(T($"Action inconnue : {action}.", $"Unknown action: {action}."));
        }
    }

    // ---------- Dossier et liste d'accès ----------

    private static int CreateFolder(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, folder);
        var explicitRecovery = a.Options("recuperation").Select(ReadPublic).ToList();
        var services = explicitRecovery.Count == 0 || a.Flag("personnel") ? LoadServices(a, folder) : null;
        if (!a.Flag("personnel") && explicitRecovery.Count == 0 && services is null)
            throw new ArgumentException(T("Aucune liste des services trouvée : précisez --services, ou donnez les clés de récupération avec --recuperation.", "No department list found: specify --services, or give the recovery keys with --recuperation."));
        var created = FolderCreation.Create(folder, protector, Identities(a, folder), PinStore.Default(), services,
            a.Option("service"), a.Flag("personnel"), explicitRecovery);
        if (created.Service is not null && explicitRecovery.Count == 0)
            Console.WriteLine(T($"Service {created.Service} : récupération par {string.Join(", ", created.Recovery.Select(r => r.Label))}.", $"Department {created.Service}: recovery by {string.Join(", ", created.Recovery.Select(r => r.Label))}."));
        Console.WriteLine(T($"Dossier Algosafe créé ({created.FolderId}). Vous en êtes le propriétaire.", $"Algosafe folder created ({created.FolderId}). You are its owner."));
        if (created.PersonalCode is not null) PrintPersonalCode(created.PersonalCode, created.Recovery.Count > 1);
        return 0;
    }

    private static void PrintPersonalCode(string code, bool lastResort)
    {
        Console.WriteLine();
        Console.WriteLine(T("  CODE PERSONNEL : ", "  PERSONAL CODE: ") + code);
        Console.WriteLine();
        Console.WriteLine(T("Recopiez ce code sur papier et gardez-le chez vous : lui seul vous rendra vos fichiers si votre compte", "Write this code down on paper and keep it at home: only it will give you back your files if your account"));
        Console.WriteLine(T("est perdu. Il ne sera plus jamais affiché.", "is lost. It will never be shown again.") + (lastResort
            ? T(" La clé de dernier recours de la direction peut aussi l'ouvrir, sur une procédure écrite (vous en seriez averti).", " Management's last-resort key can also open it, under a written procedure (you would be told).")
            : ""));
    }

    /// <summary>Nouveau code personnel : nouvelle version de clé, l'ancien code n'ouvre plus les fichiers écrits ensuite.</summary>
    private static int NewPersonalCode(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        if (journal.Current.Service is not null) throw new InvalidOperationException(T("Ce dossier est rattaché à un service : ses clés de récupération viennent de la liste des services.", "This folder belongs to a department: its recovery keys come from the department list."));
        if (journal.Current.Member(protector.CurrentUserSid)?.Role != Role.Owner) throw new UnauthorizedAccessException(T("Seul le propriétaire change le code personnel.", "Only the owner can change the personal code."));
        var lastResort = LoadServices(a, folder)?.Current.LastResort;
        var (pub, priv, code) = PersonalFolder.NewKey(Environment.UserName);
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var recovery = PersonalFolder.Recovery(pub, lastResort);
        var (record, newRing) = FolderKeys.Rewrap(journal.Current, ring, recovery, null, null, protector, key);
        newRing.Dispose();
        journal.Append(record);
        PersonalFolder.SavePrivate(folder, priv);
        PrintPersonalCode(code, lastResort is not null);
        return 0;
    }

    private static int ShowFolder(Args a)
    {
        var journal = LoadJournal(a.RequirePositional(2, T("dossier", "folder")));
        var c = journal.Current;
        Console.WriteLine(T($"Dossier {c.FolderId}", $"Folder {c.FolderId}") + (c.Service is null ? T(" (personnel)", " (personal)") : T($" — service {c.Service}", $" — department {c.Service}")));
        Console.WriteLine(T($"Version de clé {c.KeyVersion}, {journal.Entries.Count} entrée(s) de journal vérifiée(s).", $"Key version {c.KeyVersion}, {journal.Entries.Count} journal entries verified."));
        Console.WriteLine(T("Membres :", "Members:"));
        foreach (var m in c.Members.OrderBy(m => m.Role))
            Console.WriteLine($"  {m.Role.ToDisplay(),-18} {m.Sid}  {T("empreinte", "fingerprint")} {Fingerprint(m.SigningPublicKey)[..19]}…{(m.Expires is { } end ? T($"  jusqu'au {end.LocalDateTime:dd/MM/yyyy HH:mm}", $"  until {end.LocalDateTime:yyyy-MM-dd HH:mm}") : "")}");
        Console.WriteLine(T("Clés de récupération :", "Recovery keys:"));
        foreach (var r in c.Recovery) Console.WriteLine($"  {r.Label}");
        return 0;
    }

    private static int AddMember(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var sid = a.Require("sid");
        var role = ParseRole(a.Require("role"));
        var protector = Protector(a, folder);
        var identities = Identities(a, folder);
        var member = identities.Find(sid) ?? throw new InvalidOperationException(T($"{sid} n'a pas encore de clé de signature dans l'annuaire.", $"{sid} has no signing key in the directory yet."));
        if (a.Option("empreinte") is { } spoken && !FolderAccess.FingerprintMatches(member.PublicKey, spoken))
            throw new UnauthorizedAccessException(T($"L'empreinte de {sid} dans l'annuaire est {Fingerprint(member.PublicKey)} : elle ne correspond pas. Ne l'ajoutez pas.", $"The fingerprint of {sid} in the directory is {Fingerprint(member.PublicKey)}: it does not match. Do not add this person."));
        var journal = LoadJournal(folder);
        if (journal.Current.Service is not null && DomainRuleOf(a, folder) is { } rule && !rule.Allows(sid))
            throw new UnauthorizedAccessException(T($"La liste des services n'autorise que les comptes du domaine {rule.DomainSid} : {sid} n'en fait pas partie.",
                $"The department list only allows accounts of the {rule.DomainSid} domain: {sid} is not one of them."));
        using var key = identities.OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var until = a.Option("jusqu-au") is { } d ? EndOfDay(d) : (DateTimeOffset?)null;
        if (journal.Current.Member(sid) is not null)
        {
            // Déjà membre : changement de rôle, avec une nouvelle version de clé s'il perd le droit d'écrire (revue du 12/12, E1).
            var (changed, newRing) = FolderKeys.ChangeRole(journal.Current, ring, sid, role, protector, key);
            newRing?.Dispose();
            journal.Append(changed);
        }
        else journal.Append(FolderKeys.AddMember(journal.Current, ring, sid, role, member.PublicKey, protector, key, until));
        Console.WriteLine(T($"{sid} : {role.ToDisplay()}{(until is { } u ? $" jusqu'au {u.LocalDateTime:dd/MM/yyyy}" : "")}. Empreinte de sa clé : {Fingerprint(member.PublicKey)}",
            $"{sid}: {role.ToDisplay()}{(until is { } u2 ? $" until {u2.LocalDateTime:yyyy-MM-dd}" : "")}. Fingerprint of their key: {Fingerprint(member.PublicKey)}"));
        return 0;
    }

    /// <summary>Invitations envoyées depuis ce poste : même dossier que l'agent, qui accepte aussi les réponses déposées.</summary>
    private static Algosafe.Core.Invitations.PendingInvitations PendingStore()
    {
        var protection = new WindowsAccountKeyProtection();
        return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Algosafe", "invitations"), b => protection.Protect(b), protection.Unprotect);
    }

    private static FolderAccess FolderAccessFor(Args a, string folder)
    {
        var journal = LoadJournal(folder);
        return new FolderAccess(() => LoadJournal(folder), Protector(a, folder), Identities(a, folder))
        {
            DomainRule = journal.Current.Service is null ? null : DomainRuleOf(a, folder),
        };
    }

    private static int Invite(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var person = a.Require("personne");
        var role = ParseRole(a.Require("role"));
        var output = a.Require("fichier");
        var access = FolderAccessFor(a, folder);
        var me = PcIdentity.OwnPublic?.Name ?? $"{Environment.UserDomainName}\\{Environment.UserName}";
        var (invitation, code) = access.Invite(me, role, Path.GetFileName(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar)), a.Option("lieu"), DateTimeOffset.UtcNow);
        PendingStore().Save(invitation, person, code);
        File.WriteAllBytes(output, invitation.ToJson());
        Console.WriteLine(T($"Invitation enregistrée dans {output}, valable jusqu'au {invitation.Expires.LocalDateTime:dd/MM/yyyy HH:mm}.", $"Invitation saved to {output}, valid until {invitation.Expires.LocalDateTime:yyyy-MM-dd HH:mm}."));
        Console.WriteLine(T($"Code à donner par un autre canal (SMS, appel) : {code}", $"Code to give through another channel (text message, call): {code}"));
        return 0;
    }

    private static int AcceptAnswer(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var response = Algosafe.Core.Invitations.InvitationResponse.FromJson(Algosafe.Core.Files.ShareLimits.ReadAllBytes(a.Require("fichier"), Algosafe.Core.Files.ShareLimits.IdentityRecord + 16 * 1024));
        var store = PendingStore();
        var pending = store.Find(response.InvitationId, DateTimeOffset.UtcNow)
            ?? throw new InvalidOperationException(T("Aucune invitation en attente sur ce poste ne correspond à cette réponse.", "No invitation waiting on this PC matches this answer."));
        FolderAccessFor(a, folder).AcceptInvitation(pending.Invitation, pending.Code, response, DateTimeOffset.UtcNow);
        store.Remove(pending.Invitation.Id);
        Console.WriteLine(T($"{response.Identity.Name} ({response.Identity.Sid}) ajouté(e) : {pending.Invitation.Role.ToDisplay()}.", $"{response.Identity.Name} ({response.Identity.Sid}) added: {pending.Invitation.Role.ToDisplay()}."));
        return 0;
    }

    private static int CheckLicence(Args a)
    {
        var path = a.RequirePositional(2, T("fichier de licence", "licence file"));
        var status = Algosafe.Core.Licensing.Licences.Check(EditorKeys.Pinned, ShareLimits.ReadAllBytes(path, 64 * 1024),
            a.Option("application") ?? Algosafe.Core.Licensing.LicenceTerms.Windows, DateOnly.FromDateTime(DateTime.Today), path);
        foreach (var line in status.Details()) Console.WriteLine(line);
        return status.Valid ? 0 : 1;
    }

    private static int InstallLicence(Args a)
    {
        var target = Algosafe.Core.Licensing.Licences.Install(a.RequirePositional(2, T("fichier de licence", "licence file")), EditorKeys.Pinned,
            Algosafe.Core.Licensing.LicenceTerms.Windows, DateOnly.FromDateTime(DateTime.Today));
        Console.WriteLine(T($"Licence installée : {target}", $"Licence installed: {target}"));
        return 0;
    }

    private static int LicenceState(Args a)
    {
        var status = Algosafe.Core.Licensing.Licences.Find(EditorKeys.Pinned, Algosafe.Core.Licensing.LicenceTerms.Windows,
            DateOnly.FromDateTime(DateTime.Today), a.Options("dossier"));
        foreach (var line in status.Details()) Console.WriteLine(line);
        return 0;
    }

    private static int RequestLicence(Args a)
    {
        var apps = (a.Option("applications") ?? "windows").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (apps.Any(x => x is not ("windows" or "android"))) throw new ArgumentException(T("--applications : windows, android ou windows,android.", "--applications: windows, android or windows,android."));
        if (!int.TryParse(a.Require("postes"), out var seats)) throw new ArgumentException(T("--postes : nombre attendu.", "--postes: number expected."));
        var request = Algosafe.Core.Licensing.LicenceRequest.Create(a.Require("titulaire"), a.Option("nom") ?? "", a.Require("email"), a.Require("statut"), seats,
            apps.Contains("windows"), apps.Contains("android"), a.Option("type") ?? Algosafe.Core.Licensing.LicenceTerms.Free, a.Option("message") ?? "",
            "Windows (ligne de commande) " + (typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "?"), DateOnly.FromDateTime(DateTime.Today));
        Console.WriteLine(T($"À : {Algosafe.Core.Licensing.LicenceRequest.Address}", $"To: {Algosafe.Core.Licensing.LicenceRequest.Address}"));
        Console.WriteLine(T("Objet : ", "Subject: ") + request.EmailSubject());
        Console.WriteLine();
        Console.WriteLine(request.EmailBody());
        return 0;
    }

    private static int OpenInvitation(Args a)
    {
        var invitation = Algosafe.Core.Invitations.Invitation.FromJson(Algosafe.Core.Files.ShareLimits.ReadAllBytes(a.Require("fichier"), 64 * 1024));
        var code = a.Require("code");
        var opened = Algosafe.Core.Invitations.InvitationRules.Open(invitation, code, DateTimeOffset.UtcNow);
        var own = PcIdentity.OwnPublic ?? throw new InvalidOperationException(T("Ce poste n'a pas d'identité sans domaine : « algosafe identite sans-domaine creer --nom <nom> » d'abord.", "This PC has no no-domain identity: run \"algosafe identite sans-domaine creer --nom <name>\" first."));
        var pins = PinStore.Default();
        if (pins.Get(invitation.FolderId) is { } pinned && !pinned.AsSpan().SequenceEqual(invitation.GenesisHash))
            throw new UnauthorizedAccessException(T("Ce poste connaît déjà ce dossier avec une autre empreinte : invitation refusée.", "This PC already knows this folder with another fingerprint: invitation refused."));
        pins.Set(invitation.FolderId, invitation.GenesisHash);
        Console.WriteLine(T($"{invitation.InviterName} (empreinte {Fingerprint(invitation.InviterSigningKey)}) vous invite au dossier « {opened.FolderName} » : {invitation.Role.ToDisplay()}.",
            $"{invitation.InviterName} (fingerprint {Fingerprint(invitation.InviterSigningKey)}) invites you to the \"{opened.FolderName}\" folder: {invitation.Role.ToDisplay()}."));
        if (opened.Location is { } l) Console.WriteLine(T($"Stockage : {l}", $"Storage: {l}"));
        var answer = Algosafe.Core.Invitations.InvitationRules.Respond(invitation, code, own, DateTimeOffset.UtcNow).ToJson();
        if (a.Option("deposer") is { } shared)
        {
            if (!FolderJournal.Exists(shared) || !FolderJournal.Load(shared).Entries[0].Hash().AsSpan().SequenceEqual(invitation.GenesisHash))
                throw new UnauthorizedAccessException(T("Ce dossier n'est pas celui de l'invitation.", "This folder is not the one of the invitation."));
            var target = Algosafe.Core.Invitations.InvitationRules.ResponsePath(shared, invitation.Id);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, answer);
            Console.WriteLine(T($"Réponse déposée : {target}", $"Answer dropped: {target}"));
        }
        else
        {
            var output = a.Require("reponse");
            File.WriteAllBytes(output, answer);
            Console.WriteLine(T($"Réponse enregistrée : {output} (à renvoyer à la personne qui vous invite).", $"Answer saved: {output} (send it back to the person who invites you)."));
        }
        return 0;
    }

    /// <summary>Règle « comptes du domaine seulement » de la liste des services du dossier (épinglée sur ce poste), sinon null.</summary>
    private static DomainRule? DomainRuleOf(Args a, string folder)
    {
        var path = a.Option("services") ?? FolderServicesPath(folder);
        return ServiceDirectory.Exists(path) && ServiceDirectory.IsPinned(path, PinStore.Default())
            ? ServiceDirectory.LoadPinned(path, PinStore.Default()).Current.DomainOnly : null;
    }

    /// <summary>Fin d'accès : la date donnée, à 23:59 heure locale.</summary>
    private static DateTimeOffset EndOfDay(string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day))
            throw new ArgumentException(T("Date attendue au format AAAA-MM-JJ.", "Date expected in YYYY-MM-DD format."));
        var end = DateTime.SpecifyKind(day.Date.AddDays(1).AddMinutes(-1), DateTimeKind.Local);
        return new DateTimeOffset(end);
    }

    private static int SetExpiry(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var sid = a.Require("sid");
        var date = a.Require("date");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        DateTimeOffset? until = date is "aucune" or "non" ? null : EndOfDay(date);
        journal.Append(FolderKeys.SetExpiry(journal.Current, sid, until, protector, key));
        Console.WriteLine(until is { } u ? T($"{sid} : accès jusqu'au {u.LocalDateTime:dd/MM/yyyy} (retiré ensuite par l'agent d'un administrateur).", $"{sid}: access until {u.LocalDateTime:yyyy-MM-dd} (then removed by an administrator's agent).") : T($"{sid} : accès sans date de fin.", $"{sid}: access with no end date."));
        return 0;
    }

    private static int RemoveMember(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var sid = a.Require("sid");
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.RemoveMember(journal.Current, ring, sid, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine(T($"{sid} retiré. Nouvelle version de clé : {record.KeyVersion}. L'agent d'un administrateur rechiffre ensuite les fichiers existants (ou : algosafe dossier rechiffrer).", $"{sid} removed. New key version: {record.KeyVersion}. An administrator's agent then re-encrypts the existing files (or: algosafe dossier rechiffrer)."));
        return 0;
    }

    private static int Transfer(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        journal.Append(FolderKeys.TransferOwnership(journal.Current, a.Require("sid"), protector, key));
        Console.WriteLine(T("Propriété transmise. Vous êtes maintenant co-administrateur.", "Ownership transferred. You are now a co-administrator."));
        return 0;
    }

    /// <summary>Renomme un dossier : nom signé dans le journal, puis dossier du partage renommé (les agents suivent).</summary>
    private static int RenameFolder(Args a)
    {
        var folder = Path.GetFullPath(a.RequirePositional(2, T("dossier", "folder"))).TrimEnd('\\', '/');
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        var name = FolderKeys.CheckName(a.Require("nom"));
        var target = Path.Combine(Path.GetDirectoryName(folder)!, name);
        if (!string.Equals(target, folder, StringComparison.OrdinalIgnoreCase) && Directory.Exists(target))
            throw new IOException(T("Un autre dossier porte déjà ce nom.", "Another folder already has this name."));
        journal.Append(FolderKeys.Rename(journal.Current, name, protector, key));
        Console.WriteLine(T($"Nom « {name} » signé dans le journal.", $"Name \"{name}\" signed in the journal."));
        if (!string.Equals(target, folder, StringComparison.Ordinal))
        {
            try { Directory.Move(folder, target); Console.WriteLine(T($"Dossier renommé : {target}", $"Folder renamed: {target}")); }
            catch (IOException ex)
            {
                Console.Error.WriteLine(T($"Dossier du partage non renommé ({ex.Message}) : l'agent d'un administrateur le renommera plus tard.",
                    $"Share folder not renamed ({ex.Message}): an administrator's agent will rename it later."));
            }
        }
        return 0;
    }

    /// <summary>Qui peut renommer ou déplacer le dossier (0.39.0), et emplacement actuel fixé.</summary>
    private static int SetMoveControl(Args a)
    {
        var folder = Path.GetFullPath(a.RequirePositional(2, T("dossier", "folder"))).TrimEnd('\\', '/');
        var protector = Protector(a, folder);
        var journal = LoadJournal(folder);
        using var key = Identities(a, folder).OpenOwn(protector);
        var control = a.Require("qui").ToLowerInvariant();
        var movers = a.Option("sid") is { } sids ? sids.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null;
        var location = Algosafe.Core.Sync.FolderLocation.KeyOf(folder, Algosafe.Core.Files.CloudStorage.Roots().Select(r => r.Path));
        journal.Append(FolderKeys.SetMoveControl(journal.Current, control, movers, location, protector, key));
        Console.WriteLine(T($"Règle « {control} » signée dans le journal.", $"Rule \"{control}\" signed in the journal."));
        Console.WriteLine(location is null
            ? T("Emplacement non fixé (dossier local) : les déplacements restent suivis.", "Location not fixed (local folder): moves are still followed.")
            : T($"Emplacement fixé : {location}", $"Location fixed: {location}"));
        return 0;
    }

    // ---------- Fichiers ----------

    private static int EncryptFiles(Args a)
    {
        var path = a.RequirePositional(1, T("dossier", "folder"));
        var files = a.PositionalFrom(2);
        if (files.Count == 0) throw new ArgumentException(T("Aucun fichier à chiffrer.", "No file to encrypt."));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        var me = journal.Current.Member(protector.CurrentUserSid);
        if (me is null || !me.Role.CanWrite()) throw new UnauthorizedAccessException(T("Vous n'avez pas le droit d'écrire dans ce dossier.", "You are not allowed to write in this folder."));
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        var (_, existing) = folder.Scan();
        // --dans "Comptes rendus/2026" : sous-dossier de destination, créé au besoin.
        var target = (a.Option("dans") ?? "").Replace('\\', '/').Trim('/');
        var parent = "";
        foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            parent = FolderPaths.Combine(parent, part);
            if (folder.FindDirectory(parent) is null) { folder.CreateDirectory(parent); Console.WriteLine(T($"[dossier] {parent}", $"[folder] {parent}")); }
        }
        foreach (var file in files)
        {
            var name = FolderPaths.Combine(target, Path.GetFileName(file));
            var known = existing.FirstOrDefault(e => FolderPaths.Same(e.Name, name));
            using var input = File.OpenRead(file);
            var entry = folder.Write(name, input, new FileInfo(file).LastWriteTimeUtc, known?.FileId, known?.VersionTag);
            Console.WriteLine($"{entry.Name} -> {Path.GetRelativePath(path, entry.SecPath)}");
        }
        return 0;
    }

    private static int ListFiles(Args a)
    {
        var path = a.RequirePositional(1, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        var errors = new List<string>();
        var (dirs, files) = folder.Scan(errors);
        foreach (var d in dirs.OrderBy(d => d.Path, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine(T($"[dossier] {d.Path}  ({Path.GetRelativePath(path, d.PhysicalPath)})", $"[folder] {d.Path}  ({Path.GetRelativePath(path, d.PhysicalPath)})"));
        foreach (var e in files.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine($"{e.Name,-40} {e.Length,12:N0} {T("o", "B")}  v{e.KeyVersion}  {e.AuthorSid ?? T("auteur inconnu", "unknown author")}  ({Path.GetRelativePath(path, e.SecPath)})");
        foreach (var err in errors) Console.WriteLine(T($"illisible : {err}", $"unreadable: {err}"));
        return 0;
    }

    private static int DecryptFile(Args a)
    {
        var path = a.RequirePositional(1, T("dossier", "folder"));
        var target = a.RequirePositional(2, T("nom ou UUID", "name or UUID")).Replace('\\', '/');
        var outDir = a.Require("sortie");
        var journal = LoadJournal(path);

        FolderKeyRing ring;
        RecoveryKey? recoveryKey = null;
        string? recoveryLabel = null;
        var recoveryPath = a.Option("recuperation");
        if (recoveryPath is not null)
        {
            var priv = recoveryPath == "personnelle" ? PersonalFolder.LoadPrivate(path)
                : JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(recoveryPath), JsonOptions)!;
            if (a.Flag("cle-de-securite"))
            {
                Console.WriteLine(T($"Clé de récupération « {priv.Label} » : branchez votre YubiKey (code PIN puis toucher).", $"Recovery key \"{priv.Label}\": plug in your YubiKey (PIN then touch)."));
                recoveryKey = RecoveryKeys.OpenWithSecurityKey(priv, SecurityKeyDevice());
            }
            else
            {
                Console.Write(T($"Code de récupération « {priv.Label} » : ", $"Recovery code \"{priv.Label}\": "));
                var code = a.Option("code") ?? Console.ReadLine() ?? "";
                Console.WriteLine();
                recoveryKey = RecoveryKeys.Open(priv, code);
            }
            recoveryLabel = priv.Label;
            ring = FolderKeys.UnlockWithRecovery(journal.Current, recoveryKey);
        }
        else ring = FolderKeys.Unlock(journal.Current, Protector(a, path));

        using var rsaScope = recoveryKey;
        using var folder = new SecureFolder(path, journal, ring, null, "");
        var files = folder.List();
        var entry = Guid.TryParse(Path.GetFileNameWithoutExtension(target), out var g)
            ? files.FirstOrDefault(e => e.FileId == g)
            : files.FirstOrDefault(e => FolderPaths.Same(e.Name, target))
              ?? files.SingleOrDefault(e => FolderPaths.Same(e.Leaf, target)); // nom seul, s'il est unique
        if (entry is null) throw new FileNotFoundException(T("Fichier introuvable : ", "File not found: ") + target);
        if (recoveryKey is not null)
        {
            // L'avis part (ou attend sur le poste) AVANT tout déchiffrement de contenu.
            var notice = RecoveryNotices.Create(journal.Current.FolderId, recoveryKey, recoveryLabel!, entry.Name, a.Option("motif"));
            Console.WriteLine(RecoveryNotices.Deliver(path, notice)
                ? T("Clé de récupération utilisée : un avis signé a été déposé pour les administrateurs du dossier.", "Recovery key used: a signed notice was left for the folder's administrators.")
                : T("Clé de récupération utilisée : dossier injoignable, l'avis partira à la prochaine utilisation de l'outil.", "Recovery key used: folder unreachable, the notice will be sent the next time the tool is used."));
        }
        Directory.CreateDirectory(outDir);
        var tmp = Path.Combine(outDir, $".{Guid.NewGuid():N}.tmp");
        RemoteEntry info;
        try
        {
            using var output = File.Create(tmp);
            info = folder.DecryptTo(entry.FileId, output);
        }
        catch { File.Delete(tmp); throw; }
        var dest = Path.Combine(outDir, SafeFileName(info.Leaf));
        File.Move(tmp, dest, overwrite: true);
        File.SetLastWriteTimeUtc(dest, info.Modified.UtcDateTime);
        Console.WriteLine(T($"Déchiffré : {dest} (auteur {info.AuthorSid}, signature vérifiée)", $"Decrypted: {dest} (author {info.AuthorSid}, signature verified)"));
        return 0;
    }

    private static int PlainFiles(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        bool encrypt = a.Option("chiffrer") is "oui";
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            encrypt ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var plain = folder.FindPlainFiles();
        if (plain.Count == 0) { Console.WriteLine(T("Aucun fichier en clair sur le partage.", "No unencrypted file on the share.")); return 0; }
        foreach (var p in plain)
        {
            if (encrypt) { folder.EncryptPlainFile(p); Console.WriteLine(T($"chiffré et retiré : {p.LogicalPath}", $"encrypted and removed: {p.LogicalPath}")); }
            else Console.WriteLine(T($"EN CLAIR : {p.LogicalPath}  ({p.Length:N0} o, {p.PhysicalPath})", $"UNENCRYPTED: {p.LogicalPath}  ({p.Length:N0} B, {p.PhysicalPath})"));
        }
        return encrypt ? 0 : 1;
    }

    private static int ShowActivity(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        int days = int.TryParse(a.Option("jours"), out var d) ? d : 30;
        var rejected = new List<string>();
        foreach (var e in folder.ReadActivity(DateTimeOffset.UtcNow.AddDays(-days), rejected).AsEnumerable().Reverse())
            Console.WriteLine($"{e.At.LocalDateTime:dd/MM/yyyy HH:mm}  {e.Sid}  {e.Describe()}");
        foreach (var r in rejected) Console.WriteLine(T($"ignoré : {r}", $"ignored: {r}"));
        return 0;
    }

    private static int VerifyFolder(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path); // le journal de clés est vérifié (chaîne et signatures) au chargement
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), null, protector.CurrentUserSid);
        var r = folder.Verify();
        foreach (var p in r.Problems) Console.WriteLine(T($"PROBLÈME : {p}", $"PROBLEM: {p}"));
        Console.WriteLine(T($"Journal de clés : {journal.Entries.Count} entrée(s), chaîne et signatures valides.", $"Key journal: {journal.Entries.Count} entries, chain and signatures valid."));
        Console.WriteLine(T($"Vérifiés : {r.Files} fichier(s), {r.Versions} version(s) précédente(s), {r.TrashFiles} fichier(s) en corbeille, {r.ActivityEntries} événement(s) d'activité.", $"Verified: {r.Files} file(s), {r.Versions} previous version(s), {r.TrashFiles} file(s) in the recycle bin, {r.ActivityEntries} activity event(s)."));
        Console.WriteLine(r.Ok ? T("Aucun problème.", "No problem.") : T($"{r.Problems.Count} problème(s).", $"{r.Problems.Count} problem(s)."));
        return r.Ok ? 0 : 1;
    }

    private static int Reencrypt(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        // Versions déjà vues valides par l'agent de ce poste : les anciennes versions et la corbeille d'une personne retirée
        // ne sont rechiffrées que si ce poste les connaissait.
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector), Identities(a, path).OpenOwn(protector), protector.CurrentUserSid)
            { IsKnownVersion = KnownVersions.For(journal.Current.FolderId).Contains };
        var below = journal.RevokedBelow();
        if (below == 0) { Console.WriteLine(T("Aucun accès retiré : rien à rechiffrer.", "No access removed: nothing to re-encrypt.")); return 0; }
        var r = folder.ReencryptOldFiles(below);
        foreach (var e in r.Errors) Console.WriteLine(T($"non rechiffré : {e}", $"not re-encrypted: {e}"));
        Console.WriteLine(T($"{r.Done} élément(s) rechiffré(s) avec la clé v{journal.Current.KeyVersion} ; {r.Remaining} restant(s).", $"{r.Done} item(s) re-encrypted with key v{journal.Current.KeyVersion}; {r.Remaining} remaining."));
        return r.Remaining == 0 ? 0 : 1;
    }

    /// <summary>Migration post-quantique d'un dossier (administrateur) : nouvelle version de clé si utile, puis rechiffrement.</summary>
    private static int UpgradeFolderPostQuantum(Args a)
    {
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var access = FolderAccessFor(a, path);
        var protector = Protector(a, path);
        var who = FolderKeys.PostQuantumUpgradable(access.Current, protector).Select(m => m.Sid).ToList();
        if (access.UpgradeToPostQuantum() is { } record)
            Console.WriteLine(T($"Nouvelle version de clé {record.KeyVersion} : enveloppe post-quantique pour {string.Join(", ", who)}.", $"New key version {record.KeyVersion}: post-quantum envelope for {string.Join(", ", who)}."));
        else Console.WriteLine(T("Aucun membre de plus ne peut recevoir une enveloppe post-quantique.", "No further member can receive a post-quantum envelope."));
        var (done, total) = FolderKeys.PostQuantumCoverage(LoadJournal(path).Current);
        Console.WriteLine(T($"Protection post-quantique : {done} enveloppe(s) sur {total} (membres et clés de récupération).", $"Post-quantum protection: {done} envelope(s) out of {total} (members and recovery keys)."));
        return Reencrypt(a);
    }

    private static int Versions(Args a)
    {
        var restore = a.Positional(1) == "restaurer";
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var name = a.RequirePositional(3, T("fichier", "file")).Replace('\\', '/');
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            restore ? Identities(a, path).OpenOwn(protector) : null, protector.CurrentUserSid);
        var file = folder.List().FirstOrDefault(e => FolderPaths.Same(e.Name, name))
            ?? throw new ArgumentException(T($"« {name} » n'est pas dans ce dossier (voir : algosafe lister).", $"\"{name}\" is not in this folder (see: algosafe lister)."));
        var versions = folder.ListVersions(file.FileId);
        if (!restore)
        {
            if (versions.Count == 0) { Console.WriteLine(T("Aucune version précédente.", "No previous version.")); return 0; }
            for (int i = 0; i < versions.Count; i++)
            {
                var v = versions[i];
                Console.WriteLine(T($"{i + 1,3}. remplacée le {v.ReplacedAt.ToLocalTime():dd/MM/yyyy HH:mm}  {v.Length:N0} o  {v.AuthorSid}", $"{i + 1,3}. replaced on {v.ReplacedAt.ToLocalTime():yyyy-MM-dd HH:mm}  {v.Length:N0} B  {v.AuthorSid}"));
            }
            return 0;
        }
        var n = int.TryParse(a.RequirePositional(4, T("numéro", "number")), out var k) && k >= 1 && k <= versions.Count ? k
            : throw new ArgumentException(T("Numéro de version inconnu (voir : algosafe versions lister).", "Unknown version number (see: algosafe versions lister)."));
        folder.RestoreVersion(file.FileId, versions[n - 1]);
        Console.WriteLine(T($"Version {n} remise pour {file.Name} ; la version remplacée est gardée dans l'historique.", $"Version {n} restored for {file.Name}; the replaced version is kept in the history."));
        return 0;
    }

    private static int Trash(Args a)
    {
        var verb = a.Positional(1)!;
        var path = a.RequirePositional(2, T("dossier", "folder"));
        var protector = Protector(a, path);
        var journal = LoadJournal(path);
        using var folder = new SecureFolder(path, journal, FolderKeys.Unlock(journal.Current, protector),
            verb == "lister" ? null : Identities(a, path).OpenOwn(protector), protector.CurrentUserSid);
        if (verb == "vider")
        {
            var days = int.TryParse(a.Option("jours"), out var d) ? d : (int)SecureFolder.DefaultTrashRetention.TotalDays;
            // T() reçoit ses deux textes déjà calculés : l'action doit être faite une seule fois, avant.
            var purged = folder.PurgeTrash(TimeSpan.FromDays(days));
            Console.WriteLine(T($"{purged} élément(s) supprimé(s) depuis plus de {days} jours retiré(s) de la corbeille.", $"{purged} item(s) deleted more than {days} days ago removed from the recycle bin."));
            return 0;
        }
        var items = folder.ListTrash();
        if (verb == "lister")
        {
            if (items.Count == 0) { Console.WriteLine(T("Corbeille vide.", "Recycle bin empty.")); return 0; }
            for (int i = 0; i < items.Count; i++)
            {
                var t = items[i];
                var what = t.IsDirectory ? T($"[dossier, {t.Files} fichier(s)]", $"[folder, {t.Files} file(s)]") : T($"{t.Length:N0} o", $"{t.Length:N0} B");
                Console.WriteLine(T($"{i + 1,3}. {t.Name}  {what}  supprimé le {t.DeletedAt.ToLocalTime():dd/MM/yyyy HH:mm}{(t.DeletedBy is null ? "" : " par " + t.DeletedBy)}", $"{i + 1,3}. {t.Name}  {what}  deleted on {t.DeletedAt.ToLocalTime():yyyy-MM-dd HH:mm}{(t.DeletedBy is null ? "" : " by " + t.DeletedBy)}"));
            }
            return 0;
        }
        var which = a.RequirePositional(3, T("numéro ou nom", "number or name"));
        var item = int.TryParse(which, out var n) && n >= 1 && n <= items.Count ? items[n - 1]
            : items.FirstOrDefault(t => string.Equals(t.Name, which, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException(T($"« {which} » n'est pas dans la corbeille (voir : algosafe corbeille lister).", $"\"{which}\" is not in the recycle bin (see: algosafe corbeille lister)."));
        var restored = folder.RestoreFromTrash(item);
        Console.WriteLine(T($"Restauré : {restored}", $"Restored: {restored}"));
        return 0;
    }

    private static int ShowNotices(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var journal = LoadJournal(folder);
        var reports = RecoveryNotices.Read(folder, journal);
        if (reports.Count == 0) { Console.WriteLine(T("Aucune clé de récupération n'a été utilisée sur ce dossier.", "No recovery key has been used on this folder.")); return 0; }
        foreach (var r in reports) Console.WriteLine((r.Valid ? "  " : "! ") + r.Describe());
        return reports.All(r => r.Valid) ? 0 : 1;
    }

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

    // ---------- Liste des services ----------

    private static string ServicesPath(Args a, string? folder = null)
    {
        if (a.Option("services") is { } explicitPath) return explicitPath;
        if (folder is not null) return FolderServicesPath(folder);
        if (a.Option("annuaire") is { } dir) return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(dir))!, ServiceDirectory.DefaultName);
        throw new ArgumentException(T("Précisez --services <dossier de la liste des services>.", "Specify --services <department list folder>."));
    }

    /// <summary>Liste des services épinglée, ou null si elle n'existe pas à l'emplacement attendu.</summary>
    private static ServiceDirectory? LoadServices(Args a, string? folder = null)
    {
        var path = ServicesPath(a, folder);
        return ServiceDirectory.Exists(path) ? ServiceDirectory.LoadPinned(path, PinStore.Default()) : null;
    }

    private static IdentityStore ServiceIdentities(Args a) =>
        new(a.Option("annuaire") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ServicesPath(a)))!, ".algosafe-annuaire"));

    private static RecoveryPublicKey ReadPublic(string path) =>
        JsonSerializer.Deserialize<RecoveryPublicKey>(File.ReadAllText(path), JsonOptions) ?? throw new InvalidDataException(T("Clé publique illisible : ", "Unreadable public key: ") + path);

    /// <summary>
    /// Clé de signature d'un cadre, lue dans l'annuaire : l'empreinte vérifiée de vive voix (--empreinte, 16 caractères au moins)
    /// doit correspondre, sinon une clé substituée dans l'annuaire passerait inaperçue.
    /// </summary>
    private static byte[] VerifiedKey(Args a, string sid) => ServiceRules.VerifiedKey(ServiceIdentities(a), sid, a.Require("empreinte"));

    private static int CreateServices(Args a)
    {
        var path = ServicesPath(a);
        var protector = Protector(a, path);
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var lastResort = a.Option("dernier-recours") is { } lr ? ReadPublic(lr) : null;
        var directory = ServiceDirectory.Create(path, ServiceRules.Create(key, protector.CurrentUserSid, ReadPublic(a.Require("pole-recuperation")), lastResort));
        PinStore.Default().SetNamed(ServiceDirectory.PinName(path), directory.Versions[0].Hash());
        Console.WriteLine(T($"Liste des services créée dans {path}. Vous êtes responsable des services.", $"Department list created in {path}. You are the departments manager."));
        Console.WriteLine(T($"Empreinte à épingler sur chaque poste : {Convert.ToHexString(directory.Versions[0].Hash())}", $"Fingerprint to pin on each PC: {Convert.ToHexString(directory.Versions[0].Hash())}"));
        return 0;
    }

    private static int ShowServices(Args a)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a));
        var l = services.Current;
        Console.WriteLine(T($"Liste des services, version {l.Sequence} ({l.Timestamp.ToLocalTime():dd/MM/yyyy HH:mm}) : {l.Change}", $"Department list, version {l.Sequence} ({l.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm}): {l.Change}"));
        Console.WriteLine(T($"Responsable des services : {l.PoleSid}  empreinte {Fingerprint(l.PoleSigningKey)}  récupération « {l.PoleRecovery.Label} »", $"Departments manager: {l.PoleSid}  fingerprint {Fingerprint(l.PoleSigningKey)}  recovery \"{l.PoleRecovery.Label}\""));
        Console.WriteLine(l.LastResort is null ? T("Clé de dernier recours : aucune", "Last-resort key: none") : T($"Clé de dernier recours : « {l.LastResort.Label} »", $"Last-resort key: \"{l.LastResort.Label}\""));
        Console.WriteLine(l.DomainOnly is { } rule
            ? T($"Comptes du domaine {rule.DomainSid} seulement (depuis le {rule.Since.LocalDateTime:dd/MM/yyyy}, retrait des autres le {rule.RemovalDate.LocalDateTime:dd/MM/yyyy})", $"Accounts of the {rule.DomainSid} domain only (since {rule.Since.LocalDateTime:yyyy-MM-dd}, others removed on {rule.RemovalDate.LocalDateTime:yyyy-MM-dd})")
            : T("Comptes autorisés : tous", "Allowed accounts: all"));
        foreach (var pole in l.PoleList.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            Console.WriteLine(T($"Pôle {pole.Name} : responsable {pole.CadreSid}  empreinte {Fingerprint(pole.CadreSigningKey)}  récupération « {pole.CadreRecovery.Label} »", $"Pole {pole.Name}: manager {pole.CadreSid}  fingerprint {Fingerprint(pole.CadreSigningKey)}  recovery \"{pole.CadreRecovery.Label}\""));
        foreach (var s in l.Services.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            Console.WriteLine(s.Pole is null ? T($"Service {s.Name}", $"Department {s.Name}") : T($"Service {s.Name} (pôle {s.Pole})", $"Department {s.Name} (pole {s.Pole})"));
            Console.WriteLine(T($"  responsable de service : {s.CadreSid}  empreinte {Fingerprint(s.CadreSigningKey)}  récupération « {s.CadreRecovery.Label} »", $"  department manager: {s.CadreSid}  fingerprint {Fingerprint(s.CadreSigningKey)}  recovery \"{s.CadreRecovery.Label}\""));
            foreach (var m in s.Members)
            {
                Console.WriteLine(s.IsShared(m) ? T($"  membre : {m} (identifiant partagé)", $"  member: {m} (shared account)") : T($"  membre : {m}", $"  member: {m}"));
                if (s.SettingsOf(m) is { IsEmpty: false } ms) Console.WriteLine(T($"    réglages imposés : {ms.Describe()}", $"    enforced settings: {ms.Describe()}"));
            }
        }
        if (services.Proposal is { } proposal)
            Console.WriteLine(T($"En attente d'une seconde signature : {proposal.Change} (signée par {string.Join(", ", proposal.Signatures.Select(x => x.Sid))})", $"Waiting for a second signature: {proposal.Change} (signed by {string.Join(", ", proposal.Signatures.Select(x => x.Sid))})"));
        return 0;
    }

    private static int EditServices(Args a, Func<ServiceListRecord, string, ServiceListRecord> edit)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a));
        var protector = Protector(a);
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var next = ServiceRules.Sign(edit(services.Current, protector.CurrentUserSid), protector.CurrentUserSid, key);
        services.Append(next);
        Console.WriteLine(T($"Liste des services, version {next.Sequence} : {next.Change}.", $"Department list, version {next.Sequence}: {next.Change}."));
        Console.WriteLine(T("Les agents des administrateurs de dossiers appliqueront les nouvelles clés de récupération.", "The folder administrators' agents will apply the new recovery keys."));
        return 0;
    }

    /// <summary>Passation par le responsable des services, ou remplacement co-signé par deux responsables de service (clé de pôle perdue).</summary>
    private static int ChangePole(Args a)
    {
        var services = LoadServices(a) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a));
        var protector = Protector(a);
        var me = protector.CurrentUserSid;
        using var key = ServiceIdentities(a).OpenOwn(protector);
        var sid = a.Require("sid");
        var current = services.Current;
        if (me == current.PoleSid)
            return EditServices(a, (l, _) => ServiceRules.ChangePole(l, sid, VerifiedKey(a, sid), ReadPublic(a.Require("recuperation"))));
        if (!current.Services.Any(s => s.CadreSid == me))
            throw new UnauthorizedAccessException(T("Seuls le responsable des services ou deux responsables de service peuvent changer le responsable des services.", "Only the departments manager or two department managers can change the departments manager."));
        var proposal = services.Proposal;
        var draft = ServiceRules.ChangePole(current, sid, VerifiedKey(a, sid), ReadPublic(a.Require("recuperation")));
        if (proposal is not null && proposal.PoleSid == sid && proposal.PoleSigningKey.AsSpan().SequenceEqual(draft.PoleSigningKey)
            && proposal.PoleRecovery.PublicKey.AsSpan().SequenceEqual(draft.PoleRecovery.PublicKey))
        {
            var signed = ServiceRules.Sign(proposal, me, key);
            services.Append(signed);
            Console.WriteLine(T($"Seconde signature apposée : {sid} est le nouveau responsable des services (version {signed.Sequence}).", $"Second signature added: {sid} is the new departments manager (version {signed.Sequence})."));
            return 0;
        }
        services.Propose(ServiceRules.Sign(draft, me, key));
        Console.WriteLine(T("Proposition signée. Un second responsable de service doit lancer la même commande pour la valider.", "Proposal signed. A second department manager must run the same command to confirm it."));
        return 0;
    }

    /// <summary>Applique la liste des services au dossier : nouveau cadre, ou rattachement à un autre service (propriétaire).</summary>
    private static int ApplyServices(Args a)
    {
        var folder = a.RequirePositional(2, T("dossier", "folder"));
        var services = LoadServices(a, folder) ?? throw new DirectoryNotFoundException(T("Pas de liste des services à ", "No department list at ") + ServicesPath(a, folder));
        var protector = Protector(a, folder);
        var journal = SecureFolder.LoadJournal(folder, PinStore.Default(), services.At);
        var service = a.Option("service") ?? journal.Current.Service ?? throw new InvalidOperationException(T("Dossier personnel : il n'est rattaché à aucun service.", "Personal folder: it belongs to no department."));
        var list = services.Current;
        var expected = list.RecoveryFor(service) ?? throw new ArgumentException(T($"Service inconnu : {service}.", $"Unknown department: {service}."));
        service = list.Service(service)!.Name;
        if (service == journal.Current.Service
            && FolderKeys.SameRecovery(expected.Select(r => r.PublicKey), journal.Current.Recovery.Select(r => r.PublicKey)))
        {
            Console.WriteLine(T("Le dossier est déjà à jour avec la liste des services.", "The folder is already up to date with the department list."));
            return 0;
        }
        using var key = Identities(a, folder).OpenOwn(protector);
        using var ring = FolderKeys.Unlock(journal.Current, protector);
        var (record, newRing) = FolderKeys.Rewrap(journal.Current, ring, expected, service, list.Sequence, protector, key);
        newRing.Dispose();
        journal.Append(record);
        Console.WriteLine(T($"Service {service}, récupération par {string.Join(", ", expected.Select(r => r.Label))} (version de clé {record.KeyVersion}).", $"Department {service}, recovery by {string.Join(", ", expected.Select(r => r.Label))} (key version {record.KeyVersion})."));
        return 0;
    }

    // ---------- Sauvegarde ----------

    private static int BackupFolders(Args a)
    {
        var disk = a.RequirePositional(2, T("disque", "drive"));
        var folders = a.PositionalFrom(3);
        if (folders.Count == 0) throw new ArgumentException(T("Aucun dossier à sauvegarder.", "No folder to back up."));
        int failures = 0;
        foreach (var folder in folders)
        {
            try
            {
                var protector = Protector(a, folder);
                var journal = LoadJournal(folder);
                if (journal.Current.Member(protector.CurrentUserSid) is null)
                    throw new UnauthorizedAccessException(T("vous n'êtes pas membre de ce dossier", "you are not a member of this folder"));
                var lastResorts = LoadServices(a, folder)?.Versions.Where(v => v.LastResort is not null).Select(v => v.LastResort!.PublicKey).ToList();
                var personal = BackupStore.PersonalKeysOf(journal.Current, lastResorts);
                var r = BackupStore.Backup(disk, folder, journal, protector, personal, force: a.Option("forcer") is "oui");
                BackupStore.WriteMarker(folder, protector.CurrentUserSid);
                Console.WriteLine(T($"{folder} : {r.Files} fichier(s), {r.NewObjects} nouveau(x) ({r.NewBytes:N0} o){(personal is null ? "" : ", dossier personnel")}.", $"{folder}: {r.Files} file(s), {r.NewObjects} new ({r.NewBytes:N0} B){(personal is null ? "" : ", personal folder")}."));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                                           or InvalidOperationException or CryptographicException)
            {
                failures++;
                Console.Error.WriteLine(T($"{folder} : ÉCHEC ({ex.Message})", $"{folder}: FAILED ({ex.Message})"));
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static int ListBackups(Args a)
    {
        foreach (var disk in a.PositionalFrom(2))
            foreach (var id in BackupStore.Folders(disk))
            {
                var snaps = BackupStore.Snapshots(disk, id);
                if (snaps.Count == 0) continue;
                var last = snaps[^1].Snapshot;
                Console.WriteLine(T($"{disk}  dossier {id}{(last.Personal ? " (personnel)" : "")} : {snaps.Count} instantané(s), dernier le "
                    + $"{last.Taken.ToLocalTime():dd/MM/yyyy HH:mm} par {last.Account} sur {last.Machine}",
                    $"{disk}  folder {id}{(last.Personal ? " (personal)" : "")}: {snaps.Count} snapshot(s), latest on "
                    + $"{last.Taken.ToLocalTime():yyyy-MM-dd HH:mm} by {last.Account} on {last.Machine}"));
            }
        return 0;
    }

    private static int RestoreBackups(Args a)
    {
        var disks = a.PositionalFrom(2);
        if (disks.Count == 0) throw new ArgumentException(T("Indiquez au moins un disque de sauvegarde.", "Give at least one backup drive."));
        var dest = a.Require("vers");
        DateTimeOffset? until = a.Option("date") is { } d ? DateTimeOffset.Parse(d).AddDays(1) : null;
        var ids = a.Option("dossier") is { } one ? [Guid.Parse(one)] : disks.SelectMany(BackupStore.Folders).Distinct().ToList();
        int restored = 0;
        foreach (var id in ids)
        {
            var latest = BackupStore.Latest(disks, id, until);
            if (latest is null) { Console.WriteLine(T($"{id} : aucun instantané.", $"{id}: no snapshot.")); continue; }
            var (disk, snap) = latest.Value;
            var target = Path.Combine(dest, id.ToString());
            RecoveryKey? code = null;
            if (snap.Personal && a.Option("code") is "personnel")
            {
                var priv = JsonSerializer.Deserialize<RecoveryPrivateFile>(File.ReadAllText(BackupStore.PersonalPrivateCopy(disk, id)), JsonOptions)!;
                Console.Write(T($"Code « {priv.Label} » : ", $"Code \"{priv.Label}\": "));
                code = RecoveryKeys.Open(priv, Console.ReadLine() ?? "");
            }
            using (code)
            {
                try
                {
                    int n = BackupStore.Restore(disk, snap, target, snap.Personal && code is null ? Protector(a) : null, code);
                    Console.WriteLine(T($"{id} : {n} fichier(s) restauré(s) depuis {disk} (instantané du {snap.Taken.ToLocalTime():dd/MM/yyyy HH:mm}) dans {target}", $"{id}: {n} file(s) restored from {disk} (snapshot of {snap.Taken.ToLocalTime():yyyy-MM-dd HH:mm}) to {target}"));
                    restored++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                                               or CryptographicException)
                {
                    Console.Error.WriteLine(T($"{id} : ÉCHEC ({ex.Message})", $"{id}: FAILED ({ex.Message})"));
                }
            }
        }
        Console.WriteLine(T("Les dossiers restaurés sont chiffrés : replacez-les sur le partage (ou reliez-les à l'agent) pour les ouvrir.", "The restored folders are encrypted: put them back on the share (or link them to the agent) to open them."));
        return restored > 0 ? 0 : 1;
    }

    /// <summary>Lecture sans écho ; ALGOSAFE_PHRASE permet l'automatisation sur le poste de l'éditeur.</summary>
    private static string Passphrase(string prompt)
    {
        if (Environment.GetEnvironmentVariable("ALGOSAFE_PHRASE") is { } env) return env;
        Console.Write(prompt);
        if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
        var sb = new System.Text.StringBuilder();
        while (true)
        {
            var k = Console.ReadKey(intercept: true);
            if (k.Key == ConsoleKey.Enter) break;
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; continue; }
            if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        }
        Console.WriteLine();
        return sb.ToString();
    }

    // ---------- Utilitaires ----------

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// Protecteur des enveloppes. <paramref name="folder"/> (ou --annuaire) donne l'annuaire où lire la clé publique
    /// des membres sans domaine.
    /// </summary>
    private static IMemberKeyProtector Protector(Args a, string? folder = null, IdentityStore? explicitStore = null)
    {
        var store = explicitStore ?? (folder is not null ? Identities(a, folder) : a.Option("annuaire") is { } d ? new IdentityStore(d) : null);
        var sim = a.Option("simulation");
        if (sim is not null)
        {
            Console.Error.WriteLine(T("ATTENTION : DPAPI-NG simulé, les clés sont stockées en clair. Tests uniquement.", "WARNING: simulated DPAPI-NG, keys are stored unencrypted. Tests only."));
            return new IdentityProtector(new InsecureSimulationProtector(sim), store, null);
        }
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException(T("DPAPI-NG n'existe que sous Windows. Ailleurs, utilisez --simulation <SID> pour tester.", "DPAPI-NG only exists on Windows. Elsewhere, use --simulation <SID> to test."));
        if (PcIdentity.Own() is { } own)
            return store is not null ? PcIdentity.For(store) : new IdentityProtector(null, null, own);
        if (!PcIdentity.IsDomainJoined() && !PcIdentity.OffDomainAllowed)
            throw new InvalidOperationException(T("Ce poste n'est pas dans un domaine et le mode sans domaine y est désactivé (réglages de l'agent ou stratégie de l'organisation).", "This PC is not in a domain and no-domain mode is turned off on it (agent settings or organization policy)."));
        if (!PcIdentity.IsDomainJoined())
            throw new InvalidOperationException(T("Ce poste n'est pas dans un domaine : créez d'abord votre identité avec « algosafe identite sans-domaine creer --nom <nom> » " +
                                                "(ou retrouvez-la avec « identite sans-domaine restaurer »).",
                                                "This PC is not in a domain: first create your identity with \"algosafe identite sans-domaine creer --nom <name>\" " +
                                                "(or recover it with \"identite sans-domaine restaurer\")."));
        var domain = DpapiNgProtector.Create();
        return new IdentityProtector(domain, store, null) { DomainPostQuantumKey = PcIdentity.DomainPostQuantumKey(domain.CurrentUserSid) };
    }

    private static IdentityStore Identities(Args a, string folder)
    {
        if (a.Option("annuaire") is { } explicitPath) return new(explicitPath);
        var services = a.Option("services") ?? FolderServicesPath(folder);
        return new(ShareLocator.Directory(folder, ServiceDirectory.Exists(services) ? services : null, [])
                   ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, TechnicalFolders.Directory));
    }

    /// <summary>
    /// Liste des services d'un dossier : à côté de lui (comme avant la 0.19.3), sinon la plus proche des dossiers parents
    /// déjà épinglée sur ce poste (une liste trouvée plus haut n'est jamais épinglée sans son empreinte).
    /// </summary>
    private static string FolderServicesPath(string folder)
    {
        var beside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(folder))!, ServiceDirectory.DefaultName);
        if (ServiceDirectory.Exists(beside)) return beside;
        return ShareLocator.Up(folder, ServiceDirectory.DefaultName, p => ServiceDirectory.Exists(p) && ServiceDirectory.IsPinned(p, PinStore.Default())).FirstOrDefault() ?? beside;
    }

    private static FolderJournal LoadJournal(string folder)
    {
        // La liste des services, si elle est à côté du dossier, sert à vérifier les changements de clés de récupération.
        var servicesPath = FolderServicesPath(folder);
        var services = ServiceDirectory.Exists(servicesPath) ? ServiceDirectory.LoadPinned(servicesPath, PinStore.Default()) : null;
        return SecureFolder.LoadJournal(folder, PinStore.Default(), services is null ? null : services.At);
    }

    private static Role ParseRole(string s) => s.ToLowerInvariant() switch
    {
        "lecteur" => Role.Reader, "redacteur" or "rédacteur" => Role.Writer,
        "coadmin" or "co-administrateur" => Role.CoAdmin,
        _ => throw new ArgumentException(T("Rôle inconnu : lecteur, redacteur ou coadmin.", "Unknown role: lecteur, redacteur or coadmin.")),
    };

    private static string Fingerprint(byte[] publicKey)
    {
        var hex = Convert.ToHexString(Algosafe.Core.Signing.SigningPublicKey.FingerprintOf(publicKey));
        return string.Join(" ", Enumerable.Range(0, 8).Select(i => hex.Substring(i * 4, 4)));
    }

    private static string SafeFileName(string name)
    {
        var clean = new string(Path.GetFileName(name).Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '\\' or '/' or ':' ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) || clean is "." or ".." ? "fichier" : clean;
    }
}

/// <summary>Analyse minimale des arguments : positionnels et options --nom valeur (répétables).</summary>
internal sealed class Args
{
    private readonly List<string> _positional = [];
    private readonly List<(string Name, string Value)> _options = [];
    private readonly HashSet<string> _flags = [];
    /// <summary>Options sans valeur.</summary>
    private static readonly HashSet<string> FlagNames = ["personnel", "sans-envoi", "aucune", "cle-de-securite"];

    public Args(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && FlagNames.Contains(args[i][2..])) _flags.Add(args[i][2..]);
            else if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) throw new ArgumentException(T($"Valeur manquante pour {args[i]}.", $"Missing value for {args[i]}."));
                _options.Add((args[i][2..], args[++i]));
            }
            else _positional.Add(args[i]);
        }
    }

    public string? Positional(int i) => i < _positional.Count ? _positional[i] : null;
    public List<string> PositionalFrom(int i) => _positional.Skip(i).ToList();
    public string RequirePositional(int i, string what) => Positional(i) ?? throw new ArgumentException(T($"Argument manquant : {what}.", $"Missing argument: {what}."));
    public string? Option(string name) => _options.LastOrDefault(o => o.Name == name).Value;
    public IEnumerable<string> Options(string name) => _options.Where(o => o.Name == name).Select(o => o.Value);
    public string Require(string name) => Option(name) ?? throw new ArgumentException(T($"Option manquante : --{name}.", $"Missing option: --{name}."));
    public bool Flag(string name) => _flags.Contains(name);
}
