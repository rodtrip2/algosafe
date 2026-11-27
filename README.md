# Algosafe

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

## Principes

| Élément | Choix |
| --- | --- |
| Contenu | AES-256-GCM par blocs de 64 Ko, une clé (FEK) par fichier, chaque bloc authentifié (ni modification, ni troncature) |
| Nom sur le partage | `<UUID>.sec` ; le nom réel, la taille et la date sont chiffrés dans l'en-tête (nom complété à 256 octets) |
| Clé de dossier | une enveloppe DPAPI-NG par membre (`SID=…`, clé racine KDS du domaine). Un descripteur OR est limité à 8 SID, d'où ce choix |
| Versions de clé | retirer un membre crée une nouvelle version ; chaque version chiffre la précédente (chaîne), seule la dernière porte les enveloppes |
| Rôles | propriétaire, co-administrateur, rédacteur, lecteur. Un co-administrateur ne peut pas retirer le propriétaire ; le propriétaire peut transmettre la propriété |
| Intégrité | chaque version de fichier est signée par son auteur (ECDSA P-256) ; chaque modification de la liste d'accès est signée par un administrateur et chaînée à la précédente |
| Clé de signature | sur le partage, protégée par DPAPI-NG pour le seul compte de l'utilisateur (suit l'utilisateur d'un poste à l'autre) |
| Récupération | enveloppes RSA-OAEP 3072 ; clé privée chiffrée par un code papier de 48 chiffres (Argon2id) |

## Structure d'un dossier sur le partage

```
Cardiologie\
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
- `tests/Algosafe.Tests` : tests automatiques (DPAPI-NG y est simulé).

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
algosafe recuperation creer --nom "Cadre de sante" --sortie D:\cles
algosafe identite creer --annuaire D:\essai\.algosafe-annuaire
algosafe dossier creer D:\essai\Cardio --recuperation "D:\cles\Cadre de sante.pub.json" --service Cardiologie
algosafe chiffrer D:\essai\Cardio C:\Users\moi\Documents\test.txt
algosafe lister D:\essai\Cardio
algosafe dechiffrer D:\essai\Cardio test.txt --sortie D:\sortie
```

Un second compte crée son identité, puis le propriétaire l'ajoute avec
`algosafe dossier ajouter D:\essai\Cardio --sid S-1-5-21-… --role lecteur`.

Hors Windows, l'option `--simulation <SID>` remplace DPAPI-NG par une **simulation non sécurisée**
(clés en clair), uniquement pour les tests.

## Agent dans l'Explorateur

```
algosafe-agent ajouter "\\serveur\partage\Cardio"     relie un dossier Algosafe (une fois)
algosafe-agent                                         démarre l'agent (icône près de l'horloge)
algosafe-agent liste | retirer <nom>
algosafe-agent hors-ligne <nom> oui|non                 dossier disponible hors ligne (aussi dans le menu de l'icône)
algosafe-agent diagnostic                              agent arrêté : ouvre chaque dossier, synchronise une fois, affiche le détail
```

`ajouter` inscrit aussi l'agent au démarrage de la session (clé `HKCU\...\Run`, sans droits
d'administrateur). Le journal est dans `%LOCALAPPDATA%\Algosafe\agent.log`.

Règles de synchronisation (`src/Algosafe.Core/Sync/SyncEngine.cs`) :

| Situation | Résultat |
| --- | --- |
| Fichier modifié sur le poste | renvoyé chiffré, même identifiant ; l'ancienne version va dans `.algosafe\versions` (10 gardées) |
| Modifié sur le poste **et** ailleurs | la version du partage garde le nom ; la vôtre est enregistrée en « nom (conflit Utilisateur date).ext » |
| Supprimé sur le poste | déplacé dans `.algosafe\corbeille` du partage |
| Fichier ouvert | ni envoyé ni remplacé tant qu'il est ouvert |
| Fichiers temporaires (`~$…`, `.tmp`) | ignorés |
| Lecteur seul | fichiers en lecture seule, aucune modification envoyée |
| Sous-dossier créé, renommé, déplacé | répercuté sur le partage ; aucun fichier rechiffré |
| Sous-dossier supprimé | déplacé avec son contenu dans `.algosafe\corbeille` ; supprimé ailleurs alors que vous l'aviez modifié, il est recréé avec vos modifications |
| Même sous-dossier renommé des deux côtés | le nom du partage l'emporte |
| Dossier « disponible hors ligne », fichier « Toujours conserver » | gardé déchiffré sur le poste ; sans partage pendant 7 jours, les copies non modifiées sont effacées |

## Limites connues du prototype

- Un membre retiré garde la clé des anciennes versions : il peut encore lire les fichiers qu'il lisait
  (pas de re-chiffrement, choix de conception) et pourrait déposer un fichier daté de l'ancienne version.
  L'agent devra signaler un fichier d'ancienne version modifié après le retrait.
- Les clés de récupération d'un dossier ne peuvent pas encore être changées : la liste des services
  signée par le cadre de pôle (changement de cadre, ré-emballage) est l'étape suivante.
- La clé publique d'un membre est lue dans l'annuaire du partage au moment de l'ajout :
  l'administrateur doit vérifier son empreinte de vive voix.
- Pas encore d'avis automatique aux administrateurs quand une clé de récupération est utilisée.
- Agent : l'ajout d'un dossier se fait en ligne de commande. L'emplacement d'un fichier ou d'un
  sous-dossier sur le partage n'est pas signé : un membre peut déplacer un fichier d'un sous-dossier à un
  autre sans pouvoir en changer le contenu ni le nom.
- Clé de dernier recours, dossiers personnels, sauvegarde : à venir.
