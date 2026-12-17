# <img src="assets/algosafe.svg" width="40" height="40" alt=""> Algosafe

*[English version](README.en.md)*

Chiffrement transparent des dossiers partagés sous Windows, sans serveur ni droits d'administrateur.
Chaque fichier est chiffré sur le poste avant d'arriver sur le partage réseau : une erreur de droits
sur le partage n'expose plus que des fichiers illisibles, aux noms masqués.

Ce dépôt contient :

- le **noyau** : format de fichier, liste d'accès, clés de récupération ;
- l'outil en ligne de commande `algosafe` (création de dossiers, gestion des membres, essais) ;
- l'**agent** `algosafe-agent` : chaque dossier chiffré du partage apparaît dans
  `%USERPROFILE%\Algosafe\<nom>` comme avec OneDrive. Les fichiers y sont des espaces réservés
  (nom, taille, date) ; leur contenu n'est déchiffré qu'à l'ouverture, puis effacé du disque une heure
  après la dernière utilisation. Les modifications repartent chiffrées sur le partage.

Le « partage » peut être un dossier réseau (serveur, NAS), un stockage en ligne (kDrive, Google Drive, OneDrive,
Nextcloud…) ou un serveur WebDAV. Une application Android, dans un dépôt séparé, est en cours d'essai.

L'agent et l'outil suivent la langue d'affichage de Windows (français ou anglais). Pour en forcer une :
`ALGOSAFE_LANGUE=fr` ou `en`, ou « Réglages… » dans l'agent. Les noms des commandes et options restent en français.

Présentation et téléchargement : [algosafe.fr](https://algosafe.fr/).

Déploiement pas à pas (clés de récupération, liste des services, installation des postes) :
[docs/INSTALLATION.md](docs/INSTALLATION.md).

Guide pour les utilisateurs, les administrateurs de dossier et les cadres (dont la procédure de récupération) :
[docs/GUIDE-UTILISATEUR.md](docs/GUIDE-UTILISATEUR.md).

## Nouveautés récentes (0.18 à 0.36)

- **YubiKey de récupération** (0.36) : une clé de récupération (responsables, dernier recours) ou le code personnel d'un
  dossier personnel s'ouvre aussi avec une YubiKey FIDO2 (code PIN et toucher), en plus du code papier qui reste le
  secours. « Mes clés… » > « YubiKey de récupération… », ou `algosafe recuperation cle-de-securite`. Rien ne change dans
  les dossiers.
- **Chiffrement post-quantique hybride** (0.31) : case « Protection post-quantique » des réglages du parc, activée
  d'emblée dans les parcs créés depuis 0.46.0 (l'installateur d'un parc plus ancien est invité à l'activer d'un clic ; elle
  reste désactivable), et par défaut sur les postes sans parc depuis 0.47.0 (case dans « Réglages… »). Échange ECDH P-384 + ML-KEM-1024, signature ECDSA P-384 + ML-DSA-87, selon le guide de l'ANSSI (mars 2026).
  L'agent d'un administrateur fait passer les dossiers en post-quantique de lui-même ; les anciens fichiers restent
  lisibles. Voir [Principes](#principes) et le [guide d'installation](docs/INSTALLATION.md).
- **Versions signées par la clé de sécurité de l'éditeur** (0.16, clés épinglées depuis 0.33) : chaque version est
  signée avec une YubiKey (WebAuthn). Deux clés, principale et de secours, sont épinglées dans l'agent, qui n'installe
  aucune mise à jour sans cette signature. Voir [Mises à jour signées](#mises-à-jour-signées).
- **Plusieurs comptes et plusieurs PC** (0.32) : « Retrouver mes dossiers et réglages… » relie sur un nouveau poste les
  dossiers des autres postes et reprend les préférences ; installation facultative pour tous les comptes d'un PC ; la
  même personne connectée sur deux PC est prévenue quand elle ouvre un fichier déjà ouvert ailleurs. Voir
  [Plusieurs comptes et plusieurs PC](#plusieurs-comptes-et-plusieurs-pc).
- **Licences** (0.29 à 0.35) : Algosafe pour Windows reste complet et gratuit sans licence. Une licence signée par
  l'éditeur se demande depuis Réglages > Général > Licence, affiche le détail de ses autorisations et se propage à
  tous les postes par le partage. Voir [Licences](#licences).
- **Application Android** (en essai) et **stockages en ligne** (0.25 à 0.28) : invitations à distance par fichier et
  code à usage unique, dossiers dans un stockage en ligne ou par WebDAV, accès SMB direct pour le téléphone. Voir
  [Invitations, stockages en ligne et Android](#invitations-stockages-en-ligne-et-android).
- **Mode sans domaine** et **rôle d'installateur** avec les **réglages du parc** : voir
  [Sans domaine Active Directory](#sans-domaine-active-directory) et
  [Installateur et réglages du parc](#installateur-et-réglages-du-parc).
- Aussi : retrait du chiffrement d'un dossier (0.18) ; dossier du partage qui ne montre que les fichiers, avec un avis
  « Fichiers chiffrés par Algosafe » (0.19) ; barres de progression des traitements longs (0.19) ; liste des services et
  rôles conservés, réinitialisation des réglages et fenêtre « Mes clés… » (0.20 à 0.22) ; nom de l'organisation signé
  dans la liste des services (0.23) ; organisation réservée aux comptes de son domaine (0.24).

Le détail de chaque version est sur la [page des versions](https://github.com/rodtrip2/algosafe/releases).

## Principes

| Élément | Choix |
| --- | --- |
| Contenu | AES-256-GCM par blocs de 64 Kio, une clé (FEK) neuve à chaque enregistrement du fichier, chaque bloc authentifié (ni modification, ni troncature) |
| Nom sur le partage | `<UUID>.sec` ; le nom réel, la taille et la date sont chiffrés dans l'en-tête (nom complété à 256 octets) |
| Clé de dossier | une enveloppe par membre : DPAPI-NG (`SID=…`, clé racine KDS du domaine) pour un compte du domaine — un descripteur OR est limité à 8 SID, d'où ce choix — ou ECDH P-256 éphémère + HKDF-SHA256 + AES-256-GCM pour une personne sans domaine |
| Identité sans domaine | clé de signature ECDSA P-256 + clé d'échange ECDH P-256 signée ; identifiant `K-` + empreinte de la clé de signature ; clés privées sur le poste (compte Windows, puce TPM ou clé de sécurité) ; copie de secours dans l'annuaire, chiffrée par un code papier de 48 chiffres (Argon2id) |
| Versions de clé | retirer un membre crée une nouvelle version ; chaque version chiffre la précédente (chaîne), seule la dernière porte les enveloppes |
| Rôles | propriétaire, co-administrateur, rédacteur, lecteur. Un co-administrateur ne peut pas retirer le propriétaire ; le propriétaire peut transmettre la propriété |
| Intégrité | chaque version de fichier est signée par son auteur (ECDSA P-256, ou ECDSA P-384 + ML-DSA-87 pour un auteur à clé post-quantique, fichiers `.sec` 2) et porte un numéro de version signé, augmenté à chaque enregistrement : un poste refuse une version plus ancienne que la dernière qu'il a reçue (ancienne version remise sur le partage) ; chaque modification de la liste d'accès est signée par un administrateur et chaînée à la précédente |
| Clé de signature | sur le partage, protégée par DPAPI-NG pour le seul compte de l'utilisateur (suit l'utilisateur d'un poste à l'autre) |
| Récupération | enveloppes RSA-OAEP 3072 ; clé privée chiffrée par un code papier de 48 chiffres (Argon2id), et en option (0.36.0) aussi par une ou plusieurs YubiKeys FIDO2 (secret hmac-secret / PRF, code PIN + toucher, HKDF-SHA256 puis AES-256-GCM) ; le code papier reste valable |
| Post-quantique (0.31.0, réglage du parc « Protection post-quantique », activé d'emblée dans les parcs créés depuis 0.46.0) | clés hybrides selon le guide de l'ANSSI (mars 2026) : échange ECDH P-384 + ML-KEM-1024 combinés par HKDF-SHA384, signature ECDSA P-384 + ML-DSA-87, empreintes SHA-384. Compte du domaine : enveloppe hybride autour de l'enveloppe DPAPI-NG (il faut le compte **et** sa clé post-quantique, gardée sur le poste, copie de secours par code papier). Les nouvelles identités sans domaine et clés de récupération deviennent hybrides ; les fichiers d'un auteur hybride sont au format `.sec` 2. Migration : l'agent d'un administrateur renouvelle la clé du dossier dès qu'un membre a sa clé post-quantique, puis rechiffre les fichiers existants ; une clé de récupération passe en post-quantique sans changer de code (`algosafe recuperation post-quantique`). Les anciens fichiers restent lisibles |

## Structure d'un dossier sur le partage

```
Comptabilite\
  .algosafe\journal\000001.json     liste d'accès, version 1 (signée par le propriétaire)
  .algosafe\journal\000002.json     chaque modification ajoute une entrée signée
  0b6f…e1.sec                        fichiers chiffrés
  5c21…9a\                           sous-dossier (même liste d'accès)
    .algosafe-dossier                son nom réel, chiffré et signé
    77d0…4f.sec
.algosafe-annuaire\S-1-5-21-….json  clés de signature des utilisateurs
```

## Projets

- `src/Algosafe.Core` : bibliothèque (format `.sec`, journal de clé, DPAPI-NG, récupération).
- `src/Algosafe.Cli` : outil `algosafe` pour essayer le tout sur un vrai partage.
- `src/Algosafe.Agent` : l'agent (API Cloud Files, icône près de l'horloge, fenêtres).
- `src/Algosafe.Remote.Smb` : accès direct à un partage SMB 2/3 sans Windows (pour l'application Android).
- `tests/Algosafe.Tests` : tests automatiques (DPAPI-NG y est simulé).
- `essais/` : scripts d'essai sous Windows (essai global, sans domaine à deux comptes, post-quantique).
- `outils/page-signature/` : page web de l'éditeur pour signer les versions et les licences avec sa clé de sécurité.

## Compiler et tester

Il faut le SDK .NET 10.

```
dotnet test
dotnet run --project src/Algosafe.Cli
```

La CI GitHub produit aussi `algosafe.exe` autonome (onglet Actions, artefact `algosafe-win-x64`),
utilisable sur un poste sans rien installer.

## Essai sur le domaine

Sur un poste du domaine, avec une session ordinaire, `D:\essai` jouant le rôle du partage :

```
algosafe recuperation creer --nom "Responsable de service" --sortie D:\cles
algosafe identite creer --annuaire D:\essai\.algosafe-annuaire
algosafe dossier creer D:\essai\Compta --recuperation "D:\cles\Responsable de service.pub.json" --service Comptabilite
algosafe chiffrer D:\essai\Compta C:\Users\moi\Documents\test.txt
algosafe lister D:\essai\Compta
algosafe dechiffrer D:\essai\Compta test.txt --sortie D:\sortie
```

Un second compte crée son identité, puis le propriétaire l'ajoute avec
`algosafe dossier ajouter D:\essai\Compta --sid S-1-5-21-… --role lecteur`.

Hors Windows, l'option `--simulation <SID>` remplace DPAPI-NG par une **simulation non sécurisée**
(clés en clair), uniquement pour les tests.

## Sans domaine Active Directory

Sur un poste hors domaine (particulier, association, petite structure), chaque personne a une **identité Algosafe** :
au premier lancement, l'agent la crée (nom, puis code papier affiché une seule fois) ou la retrouve sur un nouveau poste
avec ce code. L'identité est publiée dans l'annuaire du partage ; un administrateur de dossier ajoute la personne par
« Partager… » en vérifiant son empreinte de vive voix, comme pour un compte du domaine. Un même dossier peut mélanger
comptes du domaine et personnes sans domaine.

```
algosafe identite sans-domaine creer --nom "Alice Martin" --annuaire D:\essai\.algosafe-annuaire
algosafe identite sans-domaine restaurer --annuaire D:\essai\.algosafe-annuaire --id K-…   (code papier demandé)
algosafe identite sans-domaine protection tpm | cle-de-securite | compte-windows
algosafe dossier ajouter D:\essai\Compta --sid K-… --role lecteur --empreinte <lue par la personne>
```

Les clés privées restent sur le poste (`%LOCALAPPDATA%\Algosafe\identite-sans-domaine.json`), protégées par le compte
Windows par défaut, ou par la puce TPM, ou par une clé de sécurité (YubiKey en mode PIV : clé ECC P-256 et certificat dans
l'emplacement 9d, code PIN demandé par Windows). Depuis 0.45.0, le TPM et les certificats à courbe elliptique
protègent les clés par un échange ECDH ; une ancienne protection TPM (RSA OAEP-SHA1) est modernisée automatiquement,
une clé de sécurité RSA passe en OAEP-SHA256 depuis « Protection de mon identité… ». Le « partage » peut être un dossier réseau (NAS, PC qui partage un
dossier) ou tout dossier commun aux personnes.

Essai avec deux comptes Windows locaux : `essais/essai-sans-domaine.ps1` (étapes 1 à 6, une par compte à tour de rôle).
`essai-global.ps1 -HorsDomaine` déroule l'essai complet avec l'identité sans domaine du compte courant.

## Services et cadres

La liste des services est dans `.algosafe-services` à côté des dossiers (une version par fichier, chaînée
et signée). Le premier responsable des services la crée dans sa session (`algosafe services creer`), désigné par le
déployeur. Ensuite :

| Qui | Peut |
| --- | --- |
| Responsable des services | ajouter un service, changer un responsable de service, gérer les membres, changer la clé de dernier recours, transmettre son rôle |
| Responsable de service | ajouter ou retirer les membres de son service |
| Deux responsables de service ensemble | remplacer un responsable des services qui a perdu sa clé (et rien d'autre) |

Désigner un cadre demande l'empreinte de sa clé de signature (`--empreinte`, vérifiée de vive voix) :
une clé substituée dans l'annuaire est refusée. Être membre d'un service ne donne aucun accès : cela
choisit seulement le service par défaut d'un nouveau dossier.

`algosafe dossier creer <dossier> [--service X]` prend les clés de récupération dans la liste : responsable
du service, responsable des services et clé de dernier recours. Quand la liste change, l'agent d'un
administrateur du dossier ré-emballe après sa confirmation (menu « Clés de récupération à confirmer… », depuis 0.44.2 ; nouvelle version de clé, pour que l'ancienne clé de
récupération n'ouvre pas les fichiers écrits ensuite) ; `algosafe dossier service <dossier>` fait de même
à la main, et `--service Y` rattache le dossier à un autre service (propriétaire seulement). Le journal du
dossier refuse des clés de récupération qui ne correspondent pas à la liste.

L'agent rouvre aussi un dossier dont la liste d'accès a été modifiée par un autre poste, sans redémarrer.

## Dossier personnel

`algosafe dossier creer <dossier> --personnel` crée un dossier rattaché à aucun service, récupérable par
un **code papier personnel** affiché une seule fois (sa clé privée, inutilisable sans le code, est rangée
dans `.algosafe` du dossier), et par la clé de dernier recours de la liste des services si elle existe.
Récupération : `algosafe dechiffrer <dossier> <fichier> --recuperation personnelle --sortie …` (un avis
est déposé comme pour toute clé de récupération). `algosafe dossier code-personnel <dossier>` remplace le
code (propriétaire seulement ; l'ancien n'ouvre pas les fichiers écrits ensuite). L'agent du propriétaire
ajoute ou remplace la clé de dernier recours quand la liste des services change. Un dossier personnel ne
peut pas être rattaché à un service.

## Fichiers déposés en clair sur le partage

Un fichier déposé directement sur le partage (sans passer par Algosafe) est lisible par quiconque a les
droits du serveur. L'agent le détecte (toutes les 10 minutes) et prévient les membres ; un rédacteur le
chiffre à son emplacement et retire la copie en clair par le menu du dossier, « Fichiers en clair sur le
partage ». En ligne de commande : `algosafe dossier en-clair <dossier> [--chiffrer oui]`.

Ne sont jamais pris pour des fichiers en clair (0.50.1) : un autre dossier Algosafe rangé dedans (il garde sa place et
sa propre liste d'accès) et les dossiers techniques posés à côté de lui (`.algosafe-annuaire`, `.algosafe-services`,
`.algosafe-parc`, `.algosafe-postes`). Jusqu'à la 0.50.0, chiffrer un dossier qui en contenait un autre chiffrait une
seconde fois les fichiers de celui-ci et le rendait injoignable ; rien n'était perdu. Le menu du dossier englobant
propose alors « Remettre en place « X » » : les fichiers sont remis tels quels à leur place sur le partage, puis leur
copie part dans la corbeille du dossier englobant. En ligne de commande : `algosafe dossier remettre <dossier> [--oui]`.

## Avis d'utilisation d'une clé de récupération

`algosafe dechiffrer … --recuperation <x.prive.json> [--motif "…"]` dépose, **avant** de déchiffrer,
un avis dans `.algosafe\avis` du dossier : clé utilisée, date, poste, compte, fichier, motif. L'avis est
signé par la clé de récupération elle-même (RSA-PSS) : personne ne peut en fabriquer un au nom d'une clé
sans son code. Si le dossier est injoignable, l'avis attend dans `%LOCALAPPDATA%\Algosafe\avis-en-attente`
et part à la prochaine utilisation de l'outil ou de l'agent.

L'agent d'un administrateur du dossier affiche une fenêtre à chaque nouvel avis (et une alerte si un
avis est falsifié ou illisible) ; la liste reste dans le menu du dossier, « Avis de récupération ».
En ligne de commande : `algosafe dossier avis <dossier>`.

## Agent dans l'Explorateur

```
algosafe-agent ajouter "\\serveur\partage\Compta"     relie un dossier Algosafe (une fois)
algosafe-agent                                         démarre l'agent (icône près de l'horloge)
algosafe-agent liste | retirer <nom>
algosafe-agent hors-ligne <nom> oui|non [--jours 7|14|30|illimite]
                                                       dossier disponible hors ligne (aussi dans le menu de l'icône)
algosafe-agent diagnostic                              agent arrêté : ouvre chaque dossier, synchronise une fois, affiche le détail
```

Menu de l'icône : « Ajouter un dossier existant… » (dossier dont vous êtes membre) et « Créer un dossier
sécurisé… » (emplacement sur le partage, nom, dossier de service avec le service choisi dans la liste,
ou dossier personnel dont le code papier s'affiche une seule fois). Le dossier est relié aussitôt, sans
redémarrer l'agent ; « Retirer de cet ordinateur » le détache (les fichiers du partage ne sont pas touchés).

Pour chaque dossier : « Partager… » (administrateurs ; « Membres du dossier… » pour
les autres) affiche les membres, leurs rôles et l'empreinte de leur clé, et permet d'ajouter une
personne (compte du domaine + empreinte qu'elle lit de vive voix), de changer un rôle, de retirer
quelqu'un (nouvelle version de clé) et de transmettre la propriété. Un lecteur ou un rédacteur peut avoir un
**accès temporaire** (« Accès temporaire, jusqu'au » à l'ajout, ou « Date de fin… » ; en ligne de commande
`--jusqu-au AAAA-MM-JJ` et `algosafe dossier fin-acces`) : la date est signée dans la liste d'accès, l'agent d'un
administrateur retire la personne le lendemain (puis rechiffre les fichiers), et la personne est prévenue 3 jours avant.
Dès la date passée, le poste de la personne refuse de lui-même de déchiffrer (même hors ligne, même copie chiffrée) ;
à la fin de l'accès ou au retrait, il efface ses copies non modifiées, sa copie chiffrée hors ligne et son index.
« Mon empreinte… » affiche
l'empreinte de votre clé de signature, et la crée si vous n'en avez pas encore.

Double-cliquer sur `algosafe-agent.exe` téléchargé ouvre l'assistant d'installation (dossier local au choix, mode sans
domaine autorisé ou non, liste des services facultative) ; « Réglages… » dans le menu de l'icône les modifie ensuite.
`algosafe-agent installer [--services <liste> --empreinte <hex>] [--dossier-local <chemin>] [--sans-domaine non] [--demarrage-auto non] [--bureau oui]`, pour un
déploiement par script, copie l'agent dans
`%LOCALAPPDATA%\Algosafe\programme` (là où les mises à jour signées s'appliquent), le lance à chaque
ouverture de session (sauf `--demarrage-auto non`), l'ajoute au menu Démarrer et peut épingler la liste des services ; `desinstaller` (ou « Applications installées » de Windows) l'enlève sans toucher à
l'identité, aux clés ni au partage. `ajouter` inscrit aussi l'agent au démarrage de la session (clé `HKCU\...\Run`, sans droits
d'administrateur). Le journal est dans `%LOCALAPPDATA%\Algosafe\agent.log` ; les noms de fichiers et de sous-dossiers
n'y figurent pas en clair : chacun est remplacé par une étiquette propre au poste (« [nom 3fa2c1b0].docx », HMAC du
chemin avec une clé du poste, `%LOCALAPPDATA%\Algosafe\journal-noms.cle`). Menu « Créer un rapport de diagnostic »
(ou `algosafe-agent rapport`) : un zip sur le Bureau avec la version, l'état des dossiers et la fin du
journal, où noms de fichiers et de dossiers, chemins, serveur, poste, utilisateur, SID et codes sont
masqués ; aucun contenu ni aucune clé.

Règles de synchronisation (`src/Algosafe.Core/Sync/SyncEngine.cs`) :

| Situation | Résultat |
| --- | --- |
| Fichier modifié sur le poste | renvoyé chiffré, même identifiant ; l'ancienne version va dans `.algosafe\versions` (10 gardées). Menu du dossier « Versions précédentes d'un fichier… » (ou `algosafe versions lister/restaurer`) : un rédacteur remet une version, celle qu'elle remplace reste dans l'historique |
| Modifié sur le poste **et** ailleurs | la version du partage garde le nom ; la vôtre est enregistrée en « nom (conflit Utilisateur date).ext ». Menu du dossier « Conflits à résoudre » : garder les deux, la vôtre (elle remplace le fichier, même identifiant) ou celle du partage (la copie va dans la corbeille) |
| Supprimé sur le poste | déplacé dans `.algosafe\corbeille` du partage, avec son emplacement d'origine et qui l'a supprimé. Menu du dossier « Corbeille du dossier… » (ou `algosafe corbeille lister/restaurer`) : un rédacteur le remet à sa place (« nom (restauré) » si le nom est repris). L'agent d'un administrateur vide la corbeille après 90 jours |
| Fichier ouvert | ni envoyé ni remplacé tant qu'il est ouvert |
| Fichier ouvert sur un autre poste | l'agent de ce poste dépose une marque signée (identifiant du fichier et SID, jamais le nom) dans `.algosafe\ouverts`, renouvelée tant qu'il reste ouvert (10 min de validité) ; les autres postes préviennent à l'ouverture (« déjà ouvert par DOMAINE\nom depuis 9 h 12 ») et si les deux l'ont ouvert en même temps. Menu du dossier « Ouverts sur d'autres postes » |
| Journal d'activité | chaque création, modification, ouverture, déplacement, suppression et restauration est notée dans `.algosafe\activite` (un petit fichier par événement, chiffré avec la clé du dossier et signé par son auteur ; gardé 13 mois, rechiffré après un retrait). Menu du dossier « Activité du dossier… » (administrateurs) ou `algosafe dossier activite <dossier> [--jours 30]`. Un lecteur sans droit d'écriture NTFS sur le partage n'y laisse pas ses ouvertures |
| Opération interrompue | un poste éteint ou planté au milieu d'un envoi laisse un fichier temporaire chiffré dans `.algosafe\tmp` (ou une marque « ouvert » périmée). L'agent d'un administrateur efface une fois par jour ceux qui n'ont pas bougé depuis 24 h |
| Doute sur l'intégrité du partage (droits modifiés, restauration du serveur, rançongiciel) | Menu du dossier « Vérifier l'intégrité du dossier » ou `algosafe dossier verifier <dossier>` : relit tout le dossier sans rien modifier et vérifie chaque signature jusqu'au dernier octet : journal de clés, fichiers et sous-dossiers (emplacement compris), versions, corbeille, journal d'activité. Code de sortie 1 s'il y a un problème |
| Fichiers temporaires (`~$…`, `.tmp`) | ignorés |
| Lecteur seul | fichiers en lecture seule, aucune modification envoyée ; sur le partage, l'agent d'un administrateur pose en plus un refus NTFS d'écrire et de supprimer pour chaque lecteur (s'il a le droit de modifier les autorisations du dossier), retiré quand le lecteur devient rédacteur |
| Version refusée sur le partage (signée par un lecteur, fichier ou sous-dossier altéré) | pas prise pour une suppression : la version précédente reste sur le poste, l'utilisateur est prévenu |
| Nombreux éléments disparus du partage sans passer par la corbeille d'Algosafe (au moins 3, et au moins 10 ou 20 % du dossier) | garde-fou : rien n'est effacé du poste ; menu « Suppressions suspectes (N) » pour confirmer ou garder |
| Nombreux éléments disparus du poste d'un coup (suppression par erreur, réinstallation ; mêmes seuils) | garde-fou : rien n'est supprimé du partage ; menu « Suppressions sur ce poste (N) » pour les remettre ou confirmer |
| Nombreux fichiers modifiés sur le poste d'un coup (au moins 10 et 20 % du dossier, ou 50 ; rançongiciel ?) | garde-fou : rien n'est envoyé ; menu « Modifications en attente (N) » ; « Remettre le dossier à une date… » pour tout le dossier |
| Lecteur dont le fichier modifié change ou disparaît sur le partage | sa version est gardée sur son poste seulement, sous « nom (conflit …) » |
| Sous-dossier créé, renommé, déplacé | répercuté sur le partage ; seul son nom et son emplacement signé sont réécrits, aucun fichier rechiffré |
| Fichier ou sous-dossier déplacé à la main sur le partage (hors d'Algosafe) | refusé : son emplacement n'est pas celui signé par son auteur ; la copie du poste est gardée |
| Sous-dossier supprimé | déplacé avec son contenu dans `.algosafe\corbeille` ; supprimé ailleurs alors que vous l'aviez modifié, il est recréé avec vos modifications |
| Même sous-dossier renommé des deux côtés | le nom du partage l'emporte |
| Dossier « disponible hors ligne », fichier « Toujours conserver » | gardé déchiffré sur le poste ; sans partage pendant 7 jours (14, 30 ou sans limite au choix, menu du dossier), les copies non modifiées sont effacées |

## Mode parano (facultatif, par dossier)

Menu du dossier « Mode parano (aucune copie en clair sur ce poste) », ou `algosafe-agent parano <nom local> oui|non`.

- Un fichier n'est déchiffré qu'à l'ouverture et effacé du poste 2 minutes après sa fermeture (au lieu d'une heure).
  « Toujours conserver sur cet appareil » n'a plus d'effet.
- « Disponible hors ligne » ne garde plus les fichiers en clair : l'agent tient à jour une **copie chiffrée** du dossier
  (les `.sec` tels quels, le journal de clés et les en-têtes des sous-dossiers, ni corbeille ni versions) dans
  `%LOCALAPPDATA%\Algosafe\copie-chiffree\<identifiant>`. Sans réseau, un fichier s'ouvre depuis cette copie, avec les
  mêmes vérifications (journal épinglé, signatures, emplacements signés), puis il est effacé une fois fermé.
- Au verrouillage de la session, à la mise en veille et à l'arrêt de l'agent, les copies en clair fermées sont
  effacées tout de suite.
- Imposé pour un dossier « Disponible hors ligne » dont le disque n'est pas protégé par BitLocker (propriété
  `System.Volume.BitLockerProtection` du Shell, lue sans droits d'administrateur ; seuls « activé » et « verrouillé »
  comptent, un état illisible aussi impose le mode).
- Limites : un fichier ouvert est en clair sur le disque le temps de son utilisation (BitLocker reste conseillé), et un
  fichier modifié y reste jusqu'à son envoi. La copie chiffrée occupe la taille du dossier ; elle est effacée quand le
  mode ou la disponibilité hors ligne est désactivé, quand le dossier est retiré du poste, et après la durée maximale
  sans partage (7 jours par défaut).

## Sauvegarde sur disque USB

```
algosafe-agent sauvegarde E:\                          sauvegarde quotidienne dès que le disque est branché
algosafe sauvegarde faire E:\ \\serveur\partage\Compta     instantané à la main
algosafe sauvegarde lister E:\ F:\
algosafe sauvegarde restaurer E:\ F:\ --vers D:\restauration [--dossier <UUID>] [--date 2026-11-20] [--code personnel]
```

Le disque reçoit `Algosafe-sauvegardes\<dossier>\objets` (contenu dédoublonné : seul ce qui a changé est
copié) et `instantanes\<date>.json` (le dernier de chacun des 14 derniers jours, puis de chacune des 8
semaines précédentes). **Garde-fou rançongiciel** : si plus de 20 % des fichiers ont changé depuis
l'instantané précédent, la sauvegarde s'arrête et l'agent prévient ; « Sauvegarder quand même » (ou
`--forcer oui`) la relance une fois les fichiers vérifiés. Chaque sauvegarde laisse une trace dans
`.algosafe\sauvegardes` du partage : l'agent d'un administrateur prévient si personne n'a sauvegardé le
dossier depuis 7 jours. Les fichiers sont déjà chiffrés et copiés avec le
journal : le disque ne révèle ni noms ni contenus, et chacun ne sauvegarde que les dossiers dont il est
membre. La restauration combine les disques de plusieurs personnes, faits à des dates différentes : pour
chaque dossier, l'instantané le plus récent (ou le plus récent avant `--date`) ; chaque fichier est
vérifié par son empreinte, puis le journal du dossier restauré. Le dossier restauré est chiffré : il
suffit de le replacer sur le partage.

Dossier personnel : chaque objet est en plus chiffré par une clé de sauvegarde emballée pour le code
personnel et le compte de l'utilisateur, **pas** pour la clé de dernier recours (décision du 26/11) :
seul l'utilisateur ou son code rouvrent la copie. L'agent rappelle de brancher le disque après 3 jours
sans sauvegarde.

## Invitations, stockages en ligne et Android

- **Invitation à distance** (0.25) : « Partager… », « Inviter par message » crée un fichier `.algosafe-invitation` à
  envoyer par e-mail et un code (5 groupes de 5 caractères) à donner par un autre moyen (SMS, appel). La personne
  ouvre l'invitation avec le code et répond ; l'agent d'un administrateur l'ajoute alors comme membre sans domaine.
  Valable 7 jours, une seule fois. Pas d'invitation dans les dossiers de service d'une organisation qui n'accepte que
  les comptes de son domaine.
- **Stockage en ligne** (0.26) : un dossier Algosafe peut se trouver dans le dossier synchronisé par kDrive, Google
  Drive, OneDrive, iCloud Drive, Proton Drive, Nextcloud ou Dropbox (bouton « Stockage en ligne… »). Le fournisseur ne
  voit que des fichiers chiffrés. Ses copies en conflit deviennent des versions précédentes, et deux modifications
  simultanées de la liste d'accès sont réunies automatiquement (un retrait est toujours refait ; un ajout ou une promotion est seulement signalé, à refaire avec « Partager »).
- **WebDAV sans application** (0.27) : kDrive, Nextcloud, ownCloud, pCloud, NAS… avec un mot de passe d'application,
  protégé par le compte Windows. Algosafe garde une copie chiffrée sur le poste et la synchronise.
- **Application Android** (en essai, dépôt séparé) : identité sans domaine propre au téléphone (clé protégée par le
  magasin de clés Android, code papier), stockage WebDAV ou partage réseau SMB (`Algosafe.Remote.Smb`), ouverture des
  invitations, lecture et écriture des dossiers (chiffré et signé sur le téléphone). La lecture est toujours possible ;
  l'écriture demande une licence qui couvre Android ou un abonnement annuel Google Play.

## Plusieurs comptes et plusieurs PC

- **Plusieurs comptes Windows sur un PC** : chaque compte installe Algosafe dans son profil. Deux comptes ne peuvent pas
  choisir le même dossier local (0.32). Facultatif, par un administrateur : `algosafe-agent installer
  --tous-les-comptes` copie le programme dans `%ProgramFiles%\Algosafe` ; chaque compte reçoit ensuite Algosafe à sa
  prochaine session, avec les options de l'administrateur, et garde ses propres réglages et mises à jour.
- **Un compte sur plusieurs PC** : l'accès aux dossiers suit le compte (domaine : rien à faire ; sans domaine : code
  papier une fois par PC). Chaque poste enregistre ses dossiers reliés et ses préférences dans l'annuaire
  (`<SID>.reglages`, chiffré pour la personne seule et signé de sa clé). Sur un nouveau poste, « Retrouver mes dossiers
  et réglages… » les propose. Les marques « ouvert » portent un repère anonyme du poste : la même personne ouverte
  sur deux PC est prévenue.

## Licences

Algosafe pour Windows est complet et gratuit sans licence. Une licence (fichier `*.algosafe-licence`) est signée par
l'éditeur avec sa clé de sécurité et vérifiée hors ligne : gratuite ou payante, nombre de postes, date de fin,
applications couvertes (Windows, Android).

- **Demande** (0.34) : Réglages > Général > Licence > « Demander une licence… », la page « Licence » du site ou
  `algosafe licence demander`. Algosafe prépare un e-mail dans la messagerie de la personne : rien n'est envoyé par
  Algosafe.
- **Affichage** (0.35) : Réglages > Général > Licence montre le titulaire, le détail des autorisations et la clé de
  l'éditeur qui l'a signée.
- **Propagation** (0.35) : « Ajouter une licence… » propose de la déposer sur le partage ; tous les postes qui le suivent
  la trouvent seuls et en gardent une copie locale pour hors réseau.
- **Nombre de postes** : au-delà du nombre prévu, un nouveau poste passe en lecture seule. L'installateur peut aussi
  exiger la licence dans les réglages du parc (0.30) : un poste sans licence valide passe alors en lecture seule.

## Mises à jour signées

Deux sources, toutes deux signées avant d'arriver aux agents :

- **Versions GitHub validées par un installateur.** La CI joint `manifeste.json` (taille et SHA-256 des exécutables) à
  chaque version publiée. L'agent d'un installateur (voir ci-dessous) consulte une fois par jour
  `api.github.com/repos/rodtrip2/algosafe/releases/latest`, annonce la nouvelle version, et, si l'installateur la
  valide, la télécharge, vérifie les empreintes, signe le manifeste avec sa propre clé de signature et le dépose dans
  `algosafe\mises-a-jour`. Sans réglages du parc, chacun valide pour son poste seulement.

**Signature de l'éditeur avec sa clé de sécurité (YubiKey).** Les clés de sécurité de l'éditeur (une principale, une de
secours) sont épinglées dans l'agent à la compilation (`src/Algosafe.Agent/editeur-webauthn.json`), depuis la version
0.33.0. Une version GitHub n'est annoncée que si elle porte `signature-editeur.json`, et les agents du partage
n'installent une version validée par un installateur que si le manifeste de la CI (`manifeste-ci.json`) et cette
signature sont déposés à côté. Un compte GitHub volé ou une action de la CI compromise ne suffit donc plus.

Après chaque version, une fois la CI terminée, l'éditeur ouvre la page de signature
(`https://signature.ricart-hamon.com`, code dans `outils/page-signature/`) depuis son téléphone ou n'importe quel
ordinateur, choisit la version, touche sa YubiKey (NFC ou USB) et saisit son code PIN. La signature WebAuthn porte sur
l'empreinte du `manifeste.json` de la CI, octet pour octet ; la page la fait joindre à la version par le workflow
« Joindre la signature de l'éditeur », qui la vérifie d'abord contre les clés épinglées. L'agent vérifie l'origine de
la page, le site, le toucher, le code PIN et la signature ECDSA P-256. La clé privée ne quitte jamais la YubiKey.

Clé perdue : la clé restante signe une version dont `editeur-webauthn.json` retire la clé perdue (et en ajoute une
nouvelle). Les deux perdues : les agents ne peuvent plus être mis à jour automatiquement, il faut réinstaller une
version épinglant de nouvelles clés. Les actions de la CI sont épinglées par empreinte de commit, mises à jour par Dependabot.

Toutes les heures (et par le menu « Rechercher une mise à jour »), l'agent lit `derniere.json` dans
`algosafe\mises-a-jour` à côté des dossiers (réglage `Updates`), vérifie que la signature vient d'un installateur des
réglages du parc épinglés (et celle de l'éditeur si ses clés sont épinglées), refuse toute version inférieure ou égale à la version
installée, copie les fichiers sur le poste en vérifiant leurs empreintes, les installe à côté de lui (l'ancien
exécutable devient `.ancien`) et redémarre. L'agent installé hors du profil utilisateur n'est pas mis à jour
automatiquement. Le numéro de version est dans `Directory.Build.props`, à augmenter avant chaque publication.

## Installateur et réglages du parc

`.algosafe-parc/NNNNNN.json`, à côté des dossiers : versions chaînées (empreinte de la précédente), chacune signée par
un installateur de la version précédente (la première par le premier installateur). Contenu : installateurs (SID ou
identité K-, clé de signature), réglages imposés à tout le parc (`offDomain`, `offlineAllowed`, `maxOfflineDays`,
`paranoid`, `autoUpdate`, `autoStart` ; absent = libre ; `personalFolders`, `sharedAccount` ; `autoStart` n'est écrit que s'il est imposé, et un agent antérieur à 0.4.0 refuse une version qui l'impose ; de même pour `personalFolders` et `sharedAccount` avant 0.5.0) et exceptions par personne. Un poste ne les suit que s'ils ont été épinglés
explicitement (empreinte de la première version, donnée par l'installateur) : jamais à la première ouverture, puisque
leurs installateurs peuvent faire installer un programme. Depuis 0.17.0, `people` (absent quand il est vide) porte des
réglages individuels, et chaque service de la liste des services peut porter `memberSettings` : réglages imposés à ses
membres par leurs responsables (hors ligne, durée, parano, dossier personnel, démarrage automatique ; le plus strict
l'emporte entre deux services). Ordre d'application, du plus faible au plus fort : responsables de service, parc,
exceptions (groupes), réglages individuels, puis stratégie de groupe Windows du poste. Un agent antérieur à 0.17.0 refuse
une version qui utilise ces champs. L'agent applique les réglages de la personne (exceptions
comprises) toutes les heures et les garde dans `%LOCALAPPDATA%\Algosafe\parc.json` (respecté aussi par `algosafe`).
L'installateur n'a aucune clé de dossier.

```
algosafe parc creer --annuaire \\serveur\partage\.algosafe-annuaire          empreinte affichée
algosafe parc epingler --empreinte <hex> --annuaire …                       sur un poste (ou installer --parc-empreinte)
algosafe parc regler --sans-domaine non --hors-ligne-max 14 --annuaire …    libre = ne plus imposer
algosafe parc exception "Équipe de nuit" --personnes S-1-5-…,K-… --hors-ligne-max 30 --annuaire …
algosafe parc personne --sid S-1-5-… --parano impose --annuaire …            réglages individuels (--retirer oui)
algosafe services reglages --nom Cardiologie --sid S-1-5-… --hors-ligne non  réglages imposés par un responsable
algosafe parc installateur ajouter --sid <SID ou K-…> --empreinte <hex lu par la personne> --annuaire …
algosafe parc afficher --annuaire …
algosafe parc postes --annuaire …                                           postes et autres parcs repérés
algosafe parc rattacher --vers <autre .algosafe-parc> --empreinte <hex> --annuaire …   fusion : ce parc rejoint l'autre
algosafe parc reprendre --depuis <parc rattaché> --annuaire …               reprend ses installateurs et exceptions
```

**Repérage et fusion.** Chaque agent dépose une fiche de présence non signée et sans nom dans
`.algosafe-postes/<id>.json` sur les partages qu'il utilise (version, empreinte du parc suivi, parcs vus ; identifiant =
SHA-256 tronqué de la personne et du poste), au plus une fois toutes les 20 heures ; les fiches de plus de 90 jours sont
ignorées. Un parc peut être rattaché à un autre par une dernière version signée (`mergedInto` : emplacement + empreinte
complète) : les postes qui le suivaient épinglent alors l'autre parc après avoir vérifié son empreinte, et le parc
rattaché n'accepte plus de version.

**Désinstallation** : « Applications installées » de Windows (entrée Algosafe), menu « Désinstaller Algosafe… » ou
`algosafe-agent desinstaller`. Identité, clés et partage sont conservés.

## Limites connues du prototype

- Rejeu d'une ancienne version : le numéro de version signé n'est vérifié que par les postes qui ont déjà reçu une
  version plus récente du fichier (un poste qui découvre le dossier accepte ce qu'il trouve). Les fichiers écrits
  avant cette protection n'ont pas de numéro : ils en prennent un à leur prochaine modification. Les sous-dossiers
  (nom et emplacement) n'en ont pas.

- Un membre retiré (ou un cadre dont la clé de récupération est remplacée) garde la clé des anciennes versions.
  L'agent d'un administrateur rechiffre donc ensuite, peu à peu (256 Mo par passage), tout ce qui est chiffré avec
  ces anciennes clés : fichiers, noms des sous-dossiers, versions précédentes et corbeille (ou
  `algosafe dossier rechiffrer <dossier>`). Le contenu ne change pas : les autres postes reconnaissent un fichier
  rechiffré et n'ont rien à télécharger. Ce qu'il avait copié ou gardé hors ligne avant son retrait reste lisible pour
  lui, et entre le retrait et la fin du rechiffrement les anciens fichiers restent lisibles. S'il dépose un fichier chiffré avec une ancienne version
  de clé, les agents le refusent (nouveauté écrite avec une clé dépassée par quelqu'un qui n'a plus le
  droit d'écrire) et le signalent dans le journal.
- La liste des services est épinglée avec son empreinte (affichée par `services creer`) : à l'installation
  (`--services … --empreinte …`, ou l'assistant), ou, dans les fenêtres de l'agent, au premier dossier ajouté ou créé
  à côté d'elle (l'empreinte est alors demandée). Les outils en ligne de commande et les postes déjà installés
  l'épinglent encore à la première ouverture ; « Réglages… » permet de vérifier l'empreinte après coup. Sans liste des services à côté des dossiers, un changement
  de clés de récupération est accepté s'il est signé par un administrateur et cite une version de la liste ;
  il est vérifié dès que la liste est disponible.
- La clé publique d'un membre est lue dans l'annuaire du partage au moment de l'ajout : la fenêtre
  « Partager » exige l'empreinte lue par la personne (16 caractères au moins, 32 pour certifier une personne,
  ajouter un installateur ou désigner un responsable) ; en ligne de commande,
  `--empreinte` est conseillé.
- L'avis de récupération est une mesure de transparence : l'outil officiel ne déchiffre jamais sans
  l'avoir déposé (ou mis en attente sur le poste), mais un outil modifié pourrait s'en passer, et un compte
  qui a le droit d'écrire sur le partage pourrait effacer un avis avant que l'agent d'un administrateur
  l'ait vu. Pour une copie de sauvegarde (disque USB), l'avis est déposé dans la copie elle-même. Une récupération
  faite hors ligne sur une autre copie du dossier (copie du serveur, ancienne sauvegarde) ne prévient personne : une
  copie du dossier est aussi sensible que la clé de récupération, et la procédure écrite des cadres (motif noté
  avant toute récupération) reste la garantie.
- Administrateurs du domaine : DPAPI-NG s'appuie sur la clé racine KDS du domaine. Un administrateur du domaine (ou un
  attaquant qui en a pris le compte) peut dériver les enveloppes de tous les comptes du domaine et ouvrir tous les
  dossiers partagés, sans avis de récupération. Risque accepté : ce compte peut déjà installer un logiciel sur les
  postes ou lire la session des utilisateurs. À limiter par la protection des comptes d'administration du domaine. Les
  personnes sans domaine (enveloppe ECDH, clé protégée par leur compte Windows local, le TPM ou une clé de sécurité)
  ne sont pas concernées. Avec la protection post-quantique, l'enveloppe DPAPI-NG d'un compte est elle-même chiffrée
  pour sa clé post-quantique, gardée sur son poste : la clé racine KDS ne suffit plus.
- Post-quantique : même quand le parc l'impose, restent classiques pour l'instant les identités sans domaine et clés de
  signature déjà créées (ECDSA et ECDH P-256), les protections par puce TPM ou clé de sécurité (ECDH P-256 ou RSA), les avis de
  récupération (RSA-PSS) et les signatures des versions et des licences (ES256). Ces algorithmes restent conformes au
  guide de l'ANSSI ; leur remplacement est prévu (voir le [guide d'installation](docs/INSTALLATION.md)).
- Métadonnées en clair sur le partage : les noms et le contenu sont chiffrés, mais restent lisibles par qui lit le
  partage les SID et rôles des membres, le service du dossier, les libellés des clés de récupération (souvent le nom
  des cadres), les marques « ouvert par » (identifiant du fichier, SID et heure, jamais le nom), le nombre, la taille
  et les dates des fichiers et des versions. Le journal d'activité, lui, est chiffré.
- Emplacement signé : chaque fichier et chaque sous-dossier porte, chiffré et signé avec son nom, l'identifiant du
  sous-dossier qui le contient. Un élément déplacé à la main sur le partage (hors d'Algosafe) est refusé : il n'apparaît
  pas ailleurs et n'est pas pris pour une suppression (la copie du poste est gardée). Un déplacement fait par Algosafe
  rechiffre et resigne le fichier en flux, sans créer de version précédente. Les fichiers écrits avant cette protection
  n'ont pas d'emplacement et restent acceptés partout jusqu'à leur prochaine modification.
- Partage réseau : un en-tête de fichier n'est relu que si la taille ou les dates du fichier ont changé, ou s'il a été écrit il y a moins de 2 s (cache par
  dossier ouvert, vidé à chaque changement de liste d'accès) ; un passage sans changement de structure ne parcourt le
  partage qu'une fois.
- Gros fichiers : l'envoi, l'ouverture et la sauvegarde se font en flux (blocs de 64 Kio à 1 Mio). Le renommage
  (le nom est chiffré dans l'en-tête), le choix après un conflit, la restauration d'une version ou d'un élément de la
  corbeille rechiffrent aussi en flux (`SecureFolder.WriteFrom`) : rien n'est chargé en mémoire ni écrit en clair, et
  la signature de la source est vérifiée avant que le résultat ne remplace quoi que ce soit.

## Licence

Algosafe est distribué sous [licence publique de l'Union européenne (EUPL) 1.2](LICENSE), dont le texte fait foi en
français comme dans les autres langues de l'Union ([version française](https://eur-lex.europa.eu/legal-content/FR/TXT/?uri=CELEX:32017D0863)).
Une version modifiée et redistribuée, y compris sous forme de service en ligne, doit rester sous EUPL ou une
licence compatible. Les failles de sécurité se signalent en privé :
voir [SECURITY.md](SECURITY.md).

## Code signing policy (politique de signature du code)

Les exécutables ne portent pas encore de signature Authenticode : la mise en place d'un certificat de signature de code
est prévue. Windows SmartScreen peut donc afficher un avertissement au premier lancement. En attendant :

- Les exécutables `algosafe.exe` et `algosafe-agent.exe` sont construits uniquement par la CI GitHub de ce
  dépôt, à partir du code publié ici. Aucun binaire construit à la main n'est publié.
- Chaque version est signée par l'éditeur avec sa clé de sécurité (empreintes SHA-256 du `manifeste.json` de la CI) ;
  les agents n'installent une mise à jour qu'avec cette signature (voir [Mises à jour signées](#mises-à-jour-signées)).
- Chaque exécutable publié porte une attestation de provenance GitHub qui le relie au commit, au workflow et à
  l'exécution de la CI qui l'ont produit : `gh attestation verify algosafe-agent.exe -R rodtrip2/algosafe`.
- Committers and reviewers (auteurs et relecteurs) : [rodtrip2](https://github.com/rodtrip2). Toute modification
  passe par une pull request relue et fusionnée par le propriétaire.
- Approvers : chaque version est signée à la main par [rodtrip2](https://github.com/rodtrip2).

## Confidentialité

Algosafe n'envoie aucune donnée à un service extérieur. Il ne lit et n'écrit que dans le dossier partagé
choisi par l'organisation, sur le poste de l'utilisateur et sur son disque de sauvegarde. Seule exception, en
lecture : une fois par jour, l'agent d'un installateur (ou de chaque personne, sans installateur) consulte la page
publique des versions sur GitHub pour annoncer les nouvelles versions, sans rien y envoyer. Un dossier placé sur un
stockage en ligne ou un serveur WebDAV n'y envoie que des fichiers déjà chiffrés, chez le fournisseur choisi par la
personne. Une demande de licence est un e-mail préparé dans sa messagerie, qu'elle envoie elle-même. Les rapports de
diagnostic sont créés sur le Bureau, sans noms de fichiers ni contenus, et ne sont envoyés à personne
automatiquement.

This program will not transfer any information to other networked systems unless specifically requested by
the user or the person installing or operating it.
