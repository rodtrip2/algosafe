# Algosafe : guide de l'utilisateur

*[English version](USER-GUIDE.md)*

Ce guide s'adresse aux personnes qui utilisent les dossiers sécurisés au quotidien. La partie 2 concerne
les administrateurs d'un dossier, la partie 3 les cadres qui détiennent une clé de récupération. Le
déploiement est décrit dans [INSTALLATION.md](INSTALLATION.md).

## 1. Au quotidien

### Ce que fait Algosafe

Vos dossiers sécurisés apparaissent dans l'Explorateur, sous `Algosafe` dans votre dossier personnel
Windows. Vous y travaillez comme dans n'importe quel dossier : ouvrir, enregistrer, renommer, déplacer,
supprimer. Algosafe chiffre chaque fichier avant de l'envoyer sur le partage du service. Sur le serveur,
on ne voit que des fichiers aux noms illisibles : ni les noms, ni le contenu ne sont lisibles sans faire
partie de la liste d'accès du dossier, même pour quelqu'un qui a les droits du serveur.

L'icône Algosafe près de l'horloge donne accès à tous les menus. Un double-clic sur l'icône ouvre le **tableau de bord** : vos dossiers à gauche, leur état, leurs réglages et leurs outils à droite, sans sous-menus. Si elle n'apparaît pas, l'agent n'est
pas lancé : ouvrez « Algosafe » dans le menu Démarrer (ou sur le Bureau), ou prévenez la personne qui a installé Algosafe.
Le démarrage à l'ouverture de session se règle dans « Réglages… ». La version de l'agent est affichée en tête du
menu de l'icône (et quand on survole l'icône).

**Notifications et synchronisation** (0.55.0) : un clic gauche sur l'icône ouvre un panneau, un autre clic (ou un clic
ailleurs, Échap, la croix) le ferme. Il montre combien de fichiers sont synchronisés et combien il en reste, le fichier en
cours d'envoi ou de réception, puis la liste des notifications. Cliquez sur une notification pour ouvrir le problème détaillé
ou l'action demandée ; sa croix l'efface, « Tout effacer » vide la liste. Au démarrage, les notifications sont
annoncées par une seule bulle. La liste repart de zéro à chaque démarrage d'Algosafe : un problème non réglé y revient.

L'icône est par défaut un cadenas jaune. « Réglages… » propose trois autres dessins (tuile « A » sarcelle, disque
vert et serrure, dossier jaune et cadenas) et la forme de l'alerte quand un dossier a un problème (partage
injoignable, fichier refusé…) : une pastille orange sur l'icône (par défaut), ou toute l'icône en rouge.

### Les icônes des fichiers

| Icône dans l'Explorateur | Signification |
| --- | --- |
| Nuage | Le fichier est sur le partage seulement. Il se déchiffre à l'ouverture (il faut le réseau). |
| Coche verte sur fond blanc | Une copie déchiffrée est sur le poste. Elle est effacée une heure après la fermeture. |
| Coche blanche sur fond vert | Le fichier est gardé sur le poste (« Toujours conserver sur cet appareil » ou dossier hors ligne). |
| Flèches bleues | Pas encore synchronisé : modifié ou créé sur le poste, envoi chiffré en attente (ou en cours). |

Le petit dessin s'affiche en bas à gauche de l'icône (affichage en icônes) ou dans la colonne « Statut » (affichage
Détails), sur les fichiers **et sur les dossiers** : un dossier disponible hors ligne porte la coche blanche sur fond vert.
Clic droit sur un fichier ou un sous-dossier : « Toujours conserver sur cet appareil » le garde sur le poste, « Libérer de
l'espace » le rend au partage (copie en clair effacée après le délai habituel). Un dossier coché « Disponible hors ligne » garde tout son contenu sur le poste.

Les dossiers Algosafe ont leur propre icône (par défaut, un dossier jaune avec un petit bouclier ; trois autres
variantes au choix dans « Réglages… », ou imposées à tout le parc par l'installateur) : on les distingue d'un coup
d'œil des dossiers ordinaires. Sur le partage, cette icône est facultative (« Réglages… », section « Dossiers et Explorateur ») : elle écrit un
fichier `desktop.ini` visible sur le serveur. Les postes sans Algosafe y voient un dossier ordinaire.

### Ce que montre le dossier du partage

Le dossier créé sur le partage est le dossier des données : on n'y voit que les fichiers. Les éléments techniques
(dossier `.algosafe`, en-têtes `.algosafe-dossier` des sous-dossiers) sont cachés. Sans l'option ci-dessous, les
fichiers y apparaissent chiffrés, sous des noms illisibles ; un avis `! Fichiers chiffrés par Algosafe.txt` (en tête
de liste) explique alors à toute personne qui ouvre le dossier qu'il ne s'agit ni d'un rançongiciel ni d'une panne.
Les dossiers existants sont mis en ordre au premier passage de l'agent. Avec l'option, le menu « Ouvrir dans
l'Explorateur » ouvre directement ce dossier du partage, qui montre vos fichiers en clair.

### Dossier du partage transparent (facultatif)

Option « Dossier du partage transparent » dans « Réglages… » (ou `algosafe-agent partage-transparent oui`, ou imposée
à tout le parc par l'installateur), coupée par défaut. Une fois cochée, le dossier chiffré du partage, ouvert dans
l'Explorateur ou dans une fenêtre « Ouvrir » (Word…), affiche directement vos fichiers en clair, avec l'icône Algosafe,
comme si rien n'était chiffré. Il suffit qu'un seul poste l'active pour que ce soit le cas chez toutes les personnes
qui ont Algosafe et accès au dossier.

- Comment : c'est le « raccourci de dossier » de Windows. Deux fichiers cachés sont posés dans le dossier du partage
  (`desktop.ini` et `target.lnk`) ; ils désignent `%LOCALAPPDATA%\Algosafe\liens\<identifiant du dossier>`, que chaque
  agent fait pointer vers sa propre copie du poste. Les fichiers chiffrés ne changent pas.
- Sans Algosafe (ou sans accès au dossier), l'ouverture affiche « emplacement indisponible ».
- Si le partage est désigné par son adresse IP (`\\192.168…`), un nom à points ou un lecteur réseau relié à l'un des
  deux, Windows le classe « Internet » et demande confirmation à chaque ouverture (« L'ouverture de ces fichiers peut
  endommager l'ordinateur »). Pour tout dossier relié, transparent ou non, l'agent ajoute
  ce seul serveur aux sites intranet du compte (réglage de l'utilisateur, retiré à la désinstallation), et invite à rouvrir la session
  (l'Explorateur garde les zones en mémoire), puis vérifie la zone que Windows lui donne. Si elle reste « Internet » (zones imposées par l'organisation), une bulle le signale :
  utilisez alors le nom du serveur (ci-dessous), ou demandez au service informatique de l'ajouter aux sites intranet.
- Décocher l'option retire ces deux fichiers des dossiers reliés à ce poste.
- Ces deux fichiers sont sur le partage : quelqu'un qui peut y écrire pourrait les modifier pour que le dossier mène
  ailleurs. Chaque agent les vérifie à chaque passage, option cochée ou non : un `target.lnk` qui ne mène pas à
  `…\Algosafe\liens\<identifiant>` est réécrit (ou retiré), un `desktop.ini` d'Algosafe modifié est remis, et un
  `desktop.ini` remplacé par un autre qui déclare un gestionnaire de l'Explorateur est signalé par une bulle.

### Nom du serveur au lieu de son adresse IP

Un dossier réseau peut être ouvert par l'adresse IP du serveur (`\\192.168.1.10\Partage`) ou par son nom
(`\\SERVEUR\Partage`). Le nom évite le plus souvent les avertissements de Windows, tient si l'adresse change, et permet à
Windows de vérifier l'identité du serveur sur un réseau d'entreprise. Depuis la 0.56.0, quand un dossier relié passe par une
adresse IP, Algosafe cherche le nom, le vérifie, puis propose le remplacement dans une fenêtre :

- **Vérification avant toute proposition** : le nom doit mener à la même adresse, et chaque dossier, ouvert par ce nom,
  doit être le même (identifiant du dossier Algosafe, numéro du dossier sur le serveur pour les autres). Ce qui n'est pas
  vérifié est laissé tel quel et listé dans la fenêtre.
- **Mes dossiers Algosafe** : seul le chemin retenu par ce poste change, avec celui de l'annuaire, de la liste des services
  et du parc s'ils sont sur le même serveur. Rien ne change dans les fichiers ni pour les autres membres.
- **Accès rapide de l'Explorateur** (case à cocher dans la même fenêtre) : les dossiers épinglés, d'Algosafe ou non, sont
  épinglés par le nom du serveur, puis l'ancien est retiré. Ils passent à la fin de la liste épinglée.
- « Plus tard » repousse la proposition de sept jours. À tout moment : « Réglages… », « Dossiers et Explorateur »,
  « Chercher et vérifier… », ou le menu du dossier.

Certains réseaux, surtout chez les particuliers, ne donnent pas le nom des serveurs : l'adresse IP est alors gardée.

### Dossier sur un stockage en ligne (kDrive, Google Drive, OneDrive…)

Un dossier Algosafe peut se trouver dans le dossier synchronisé par l'application d'un fournisseur : kDrive, Google
Drive, OneDrive, iCloud Drive, Proton Drive, Nextcloud, Dropbox. À la création (« Créer un dossier sécurisé… ») ou à
l'ajout (« Ajouter un dossier existant… »), le bouton **« Stockage en ligne… »** propose ceux trouvés sur le poste. Le
fournisseur ne voit que des fichiers chiffrés aux noms illisibles ; pour partager, donnez l'accès au dossier chez le
fournisseur puis ajoutez ou invitez la personne dans Algosafe.

- Sans l'application du fournisseur : « Stockage en ligne… » puis **« WebDAV sans application… »** (kDrive, Nextcloud,
  ownCloud, pCloud, NAS…). Indiquez l'adresse WebDAV du dossier qui contient vos dossiers Algosafe, votre identifiant et
  un **mot de passe d'application** créé chez le fournisseur (jamais le mot de passe du compte). Algosafe en garde une
  copie chiffrée sur le poste, envoie les changements et reçoit ceux des autres ; sans réseau, il continue sur la copie.
- Les fichiers techniques d'Algosafe (`.algosafe`) restent toujours disponibles sur l'appareil.
- Si deux postes modifient le même fichier avant d'être synchronisés, le fournisseur crée une copie en conflit :
  Algosafe garde la version au vrai nom et range l'autre dans les **versions précédentes** du fichier, avec un avis.
- Si deux administrateurs modifient la liste d'accès en même temps sur deux postes, le fournisseur n'en garde qu'une ;
  Algosafe met l'autre de côté et l'agent d'un administrateur la **refait automatiquement** sur la liste gardée (avis).
  Un retrait est toujours refait ; si les deux ont changé le rôle ou la fin d'accès d'une même personne, le plus
  restrictif l'emporte. Les fichiers chiffrés entre-temps avec la clé perdue sont rechiffrés. Seule une transmission
  de propriété perdue est à refaire par le propriétaire (l'avis le dit).

### Ajouter un dossier depuis l'Explorateur

Clic droit sur un dossier du partage (ou dans le vide d'un dossier ouvert), puis « Ajouter à Algosafe… ». Sous
Windows 11, l'entrée est dans « Afficher plus d'options » (ou Maj + clic droit).

- **Dossier Algosafe** (ou dossier rangé dans l'un d'eux) : Algosafe vérifie que vous en êtes membre et le relie à ce
  poste. S'il l'est déjà, il s'ouvre.
- **Dossier ordinaire** : deux choix.
  - « Chiffrer ce dossier » : le dossier devient un dossier Algosafe, au même emplacement, dont vous êtes
    propriétaire. Chaque fichier est chiffré, relu pour vérification, puis son original en clair est effacé du partage.
    Un fichier laissé en clair est signalé ensuite (« fichiers en clair ») pour le chiffrer d'un clic. Les personnes qui ouvraient ce dossier n'y ont plus accès tant que vous ne les ajoutez pas
    comme membres. Les anciennes copies en clair peuvent rester dans les « Versions précédentes » et les sauvegardes
    du serveur. Un dossier Algosafe déjà rangé dedans n'est pas touché : il garde sa place et sa liste d'accès.
    Avant de commencer (0.57.0), Algosafe vérifie que votre compte a le droit de modifier et de supprimer chaque fichier.
    S'il en manque, il montre la liste et propose trois choix : « Modifier les droits » (si vous êtes propriétaire des
    fichiers ou en avez le contrôle total ; seul votre compte reçoit le droit), « Ne pas chiffrer ces fichiers » (ils
    restent en clair sur le partage) ou « Annuler ».
    Si des fichiers sont ouverts (0.58.0), Algosafe montre lesquels, avec le programme s'il est sur votre poste, ou le nom
    de la personne quand Word, Excel, PowerPoint ou LibreOffice l'indique. « Fermer sur ce poste » demande au document de
    se fermer, comme avec la croix : enregistrez si le programme le propose. Un fichier ouvert sur un autre poste doit être
    fermé là-bas. Cliquez ensuite sur « Réessayer », ou choisissez « Ignorer ces fichiers » (ils restent en clair) ou
    « Annuler ». Ces vérifications ont lieu aussi avant de chiffrer les « fichiers en clair ».
  - « Créer un dossier sécurisé à l'intérieur » : un nouveau dossier Algosafe, vide, rangé dans celui-ci.

### Partager un fichier

On ne partage pas un fichier seul : on ajoute une personne à la liste d'accès d'un dossier (voir partie 2).
Envoyer un fichier par messagerie le fait sortir d'Algosafe en clair : évitez-le pour les documents sensibles.

### Deux personnes sur le même fichier

Si le fichier est déjà ouvert sur un autre poste, une bulle vous le dit (« déjà ouvert par … depuis 9 h 12 »).
Si deux personnes enregistrent quand même, rien n'est perdu : la version du partage garde son nom et la
vôtre est enregistrée à côté, sous « nom (conflit Votre nom date) ». Menu du dossier, « Conflits à résoudre » :
garder les deux, garder la vôtre, ou garder celle du partage.

### Fichiers « lecture seule » ou « cachés »

Depuis la 0.58.0, un fichier marqué « Lecture seule » ou « Caché » dans ses propriétés le reste après son chiffrement, sur
tous les postes. Cochez ou décochez ces cases comme d'habitude : le changement arrive chez les autres en quelques minutes.
Un poste qui n'est pas à jour ouvre ces fichiers sans la marque et, s'il en modifie un, la marque est perdue pour tous.
« Lecture seule » évite une modification par erreur, mais chaque rédacteur peut la décocher : pour empêcher une personne de
modifier les fichiers, faites-en un lecteur du dossier. Les cases des dossiers ne sont pas transmises.

### Retrouver un fichier

- **Version précédente** : menu du dossier, « Versions précédentes d'un fichier… ». Les 10 dernières versions
  sont toujours gardées, ainsi que toutes celles des dernières 24 h, une par jour pendant 30 jours et une par semaine
  jusqu'à 6 mois. Remettre une version ne détruit pas la version actuelle : elle rejoint l'historique.
- **Tester ses codes** : menu Algosafe, « Tester mes codes de récupération… ». Le code papier est seulement vérifié (rien
  n'est ouvert). Algosafe le rappelle un mois après l'installation, puis un an après chaque essai réussi.
- **Fichier supprimé** : menu du dossier, « Corbeille du dossier… ». Les éléments restent 90 jours. Un fichier
  restauré revient à sa place, ou sous « nom (restauré) » si le nom a été repris. Un administrateur du dossier peut
  aussi la vider tout de suite (« Vider la corbeille… ») : plus personne ne peut alors restaurer ces éléments.
- **Disque de sauvegarde** : voir « Sauvegarder sur votre disque USB » plus bas.
- **Rechercher** : menu de l'icône, « Rechercher dans Algosafe… ». La recherche porte sur les noms des fichiers
  et des dossiers de tous vos dossiers Algosafe, et sur leur contenu (textes, CSV, Word, Excel, PowerPoint,
  OpenDocument ; pas encore les PDF), sans tenir compte des majuscules ni des accents. Pour le contenu, l'agent tient
  sur ce poste un index **chiffré**, que seul votre compte peut ouvrir et qui n'est jamais copié sur le partage. Il
  se construit tout seul, en arrière-plan, après l'installation. En mode parano, il n'y a pas d'index : seuls les
  noms sont cherchables.
- **Dans l'Explorateur** : l'entrée « Algosafe » du volet de navigation (à gauche, comme OneDrive) ouvre votre
  dossier local Algosafe. La recherche de Windows y trouve les fichiers par leur nom.

### Travailler sans réseau

Menu du dossier, « Disponible hors ligne » : les fichiers restent sur le poste et s'ouvrent sans réseau. Les
modifications partent au retour du réseau. Par sécurité, les copies sont effacées du poste après 7 jours sans
voir le partage (durée réglable dans le même menu : 14 jours, 30 jours ou sans limite).

Les copies hors ligne ne sont protégées, en cas de vol du poste, que par BitLocker. Si le disque n'est pas chiffré par
BitLocker (ou le chiffrement de l'appareil), le dossier reste disponible hors ligne mais en **mode parano** (ci-dessous) :
Algosafe garde une copie chiffrée, et un fichier n'est en clair que pendant son ouverture. La case « Mode parano »
indique alors « imposé : disque sans BitLocker ». Activez BitLocker puis redémarrez l'agent pour retrouver les copies
en clair.

### Mode parano

Pour un dossier très sensible, le menu du dossier propose « Mode parano (aucune copie en clair sur ce poste) » :
un fichier est effacé du poste 2 minutes après sa fermeture, et tout de suite quand vous verrouillez la session
ou mettez le poste en veille. Hors ligne, le dossier est gardé chiffré sur le poste. C'est un peu plus lent à
l'ouverture. La recherche de Windows trouve toujours les fichiers par leur nom, mais n'indexe pas leur contenu :
sinon, les mots d'un fichier ouvert resteraient en clair dans l'index de Windows après son effacement.

### Sauvegarder sur votre disque USB

Choisissez le disque une fois : « Réglages… », section « Sauvegarde », « Choisir un disque… » (ou, dans le tableau de
bord, « Choisir un disque… » sur la carte Sauvegarde). Branchez ensuite votre disque de sauvegarde personnel : l'agent fait une sauvegarde par jour, sans rien demander. Le
disque ne contient que des fichiers chiffrés : perdu, il ne révèle ni noms ni contenus. L'agent vous rappelle
de brancher le disque après 3 jours sans sauvegarde.

Si l'agent affiche « Sauvegarde arrêtée par précaution » (plus de 20 % des fichiers ont changé), ne cliquez pas tout de
suite sur « Sauvegarder quand même » : ouvrez quelques fichiers récents. S'ils sont illisibles ou ont un nom
étrange, c'est peut-être un rançongiciel ; prévenez immédiatement l'informatique et gardez le disque débranché.

**Restaurer** : « Réglages… », section « Sauvegarde », « Restaurer depuis une sauvegarde… » (ou « Restaurer… » sur la carte
Sauvegarde du tableau de bord). Branchez un ou plusieurs disques (les vôtres, ou ceux de collègues membres des mêmes
dossiers) : pour chaque dossier coché, l'instantané le plus récent de l'ensemble des disques est repris, à la date
voulue si besoin. Les dossiers restaurés restent chiffrés : copiez-les sur le partage (ou demandez-le à l'informatique),
puis reliez-les avec « Ajouter un dossier… ».

### Les alertes à prendre au sérieux

| Message de l'agent | Que faire |
| --- | --- |
| « Suppressions suspectes » | Beaucoup de fichiers ont disparu du serveur sans passer par Algosafe. L'agent les a gardés sur votre poste. Ne confirmez pas la suppression : prévenez un administrateur du dossier. |
| « Suppressions sur ce poste » | Beaucoup de fichiers ont disparu de votre poste d'un coup (suppression par erreur, Algosafe réinstallé). Ils restent sur le partage pour tout le monde tant que vous n'avez pas choisi : « Non » les remet sur votre poste, « Oui » les met dans la corbeille du dossier. |
| « Modifications en attente » | Beaucoup de fichiers ont été modifiés sur votre poste d'un coup (rançongiciel ?). Rien n'est envoyé tant que vous n'avez pas choisi : « Non » remet la version du partage (vos fichiers sont mis de côté), « Oui » les envoie. Après un rançongiciel, un rédacteur peut aussi utiliser « Remettre le dossier à une date… » dans le menu du dossier. |
| « Fichiers en clair sur le partage » | Quelqu'un a déposé un fichier directement sur le serveur. Un rédacteur peut le chiffrer par ce menu. |
| « emplacement non signé » ou « version refusée » | Un fichier a été modifié ou déplacé sur le serveur hors d'Algosafe. Votre copie est gardée. Prévenez un administrateur du dossier. |
| « Versions plus anciennes refusées » | Un fichier a été remplacé sur le serveur par une version plus ancienne que celle que votre poste a déjà reçue. Si vous avez la dernière version et le droit d'écrire, Algosafe la renvoie tout seul. Sinon, n'acceptez ces versions (menu du dossier) que si le serveur a été restauré depuis une sauvegarde ; dans le doute, prévenez un administrateur du dossier. |
| « Avis de récupération » (administrateurs) | Une clé de récupération a servi à ouvrir un fichier du dossier. Vérifiez auprès du cadre que c'était prévu. |

Après un incident sur le serveur, menu du dossier, « Vérifier l'intégrité du dossier » : toutes les signatures
sont contrôlées, sans rien modifier, et la liste des fichiers abîmés s'affiche.

En cas de doute, menu de l'icône, « Créer un rapport de diagnostic » : un fichier zip est déposé sur le Bureau.
Il ne contient ni noms de fichiers, ni contenu, ni clé, et peut être envoyé à la personne qui assure le support.

**Batterie d'essais** (0.53.0) : « Réglages… » > « Options pour les développeurs » > « Lancer les essais » vérifie sur ce poste
les clés, le chiffrement, le partage entre deux personnes, la récupération, la sauvegarde et le dossier dans l'Explorateur,
puis dépose un fichier `algosafe-essais-<date>.txt` sur le Bureau (noms du poste, du compte et du serveur masqués). Tout se
passe sur des fichiers et une identité fictifs, dans un dossier temporaire effacé à la fin : vos dossiers, vos clés et vos
réglages ne sont pas touchés. « Essayer sur un vrai partage… » fait les mêmes essais dans un dossier du réseau. En ligne de
commande : `algosafe-agent essais [dossier des résultats] [--partage <dossier>]`.

### Votre code papier (dossier personnel)

À la création d'un dossier personnel, un code papier s'affiche **une seule fois**. Recopiez-le et rangez-le
sous clé, loin du poste. Le bouton « Copier le code » le met dans le presse-papiers (pour un gestionnaire de mots
de passe, par exemple) : il n'apparaît pas dans l'historique du presse-papiers (Windows + V) et il est effacé au bout
de 45 secondes. Lui seul vous permet de rouvrir vos fichiers si votre compte Windows est recréé, et lui
seul ouvre les sauvegardes de ce dossier sur votre disque USB.

Code perdu, ou vu par quelqu'un d'autre ? Tableau de bord, page du dossier, carte « Récupération en cas de compte
perdu », « Nouveau code personnel… ». L'ancien code n'ouvre plus les fichiers écrits ensuite ; gardez-le quand même
pour les fichiers plus anciens et les sauvegardes déjà faites.

Pour rouvrir le dossier après la perte de votre compte : tableau de bord, « Récupérer des fichiers avec un code… »,
choisissez le dossier et « Le code personnel de ce dossier ».

Vous pouvez aussi ouvrir ce code avec une YubiKey (voir « YubiKey de récupération » ci-dessous).

### YubiKey de récupération (facultatif)

Une clé de récupération (responsable de service, responsable des services, dernier recours) ou le code personnel d'un
dossier personnel peut aussi s'ouvrir avec une **YubiKey** (ou toute clé de sécurité FIDO2 qui gère hmac-secret), sans
saisir les 48 chiffres : il suffit de la brancher, de taper son code PIN et de la toucher. Le code papier **reste
valable** : c'est le secours si les YubiKeys sont perdues. Enregistrez de préférence deux YubiKeys (principale et secours).

Pour en ajouter une : « Mes clés… », sélectionnez la clé de récupération, « YubiKey de récupération… » (ou choisissez
« Le code personnel d'un de mes dossiers personnels »), donnez-lui un nom, saisissez le code papier une dernière fois,
puis suivez les fenêtres de Windows (code PIN, toucher, deux fois). Pour l'utiliser : cochez « Utiliser ma YubiKey au
lieu du code papier » dans « Récupérer des fichiers… » ou dans « Restaurer depuis une sauvegarde… ».

En ligne de commande : `algosafe recuperation cle-de-securite essai` vérifie que Windows et la YubiKey en sont capables ;
`algosafe recuperation cle-de-securite ajouter --prive <fichier.prive.json> --nom "YubiKey principale"` l'enregistre ;
`algosafe dechiffrer … --recuperation <fichier> --cle-de-securite` l'utilise.

Rien ne change pour les dossiers : seule la partie privée de la clé (le `.prive.json`) reçoit la YubiKey. Recopiez ce
fichier partout où vous en gardiez une copie. Windows 11 (ou Windows 10 à jour) est nécessaire ; la YubiKey doit avoir
un code PIN FIDO2 (YubiKey Manager, ou Paramètres Windows > Comptes > Options de connexion > Clé de sécurité).

### Sur un poste hors domaine : votre identité et son code papier

Si votre poste n'est pas dans un domaine d'entreprise, l'agent vous demande au premier lancement de **créer votre
identité** (votre nom), puis affiche un code papier **une seule fois**. Recopiez-le et rangez-le sous clé : sur un nouveau
poste, ou après une réinstallation de Windows, « Retrouver mon identité » et ce code vous rendent l'accès à tous vos
dossiers. Sans lui, il faudrait demander aux administrateurs de chaque dossier de vous ajouter à nouveau.

Au lieu de recopier un code papier (ou en plus), le bouton **« Enregistrer sur une clé USB… »** l'écrit dans un fichier
texte sur une clé USB branchée (jamais sur un disque du PC ni sur le réseau). Rangez ensuite cette clé USB sous clé,
loin du PC, comme le papier : toute personne qui a le code peut s'en servir à votre place. Une clé USB s'abîme ou se
perd : le papier reste la copie la plus sûre.

Le menu « Protection de mon identité… » permet de protéger vos clés par la puce TPM du poste ou par une clé de
sécurité (YubiKey) au lieu de votre compte Windows.

### Mises à jour et désinstallation

Les mises à jour s'installent seules : l'agent redémarre sur la nouvelle version, sans rien vous demander. Elles
ont été validées avant par l'installateur de votre structure.

Certaines cases peuvent être grisées avec la mention « réglé par l'installateur » (hors ligne, mode parano, personnes
sans domaine) : l'installateur les a fixées pour tout le parc ou pour vous.

**Si vous êtes installateur**, l'agent vous annonce chaque nouvelle version publiée, avec ses notes. « Oui » la
valide : elle est vérifiée, signée avec votre clé et installée par tous les postes. « Non » la repropose plus tard,
« Annuler » ignore cette version. « Gérer le parc… » règle les agents de tout le parc, avec des groupes de personnes
(exceptions). Sa page **Membres** liste chaque personne, ses rôles, les réglages qui s'appliquent à elle et leur origine ;
« Réglages individuels… » impose des réglages à une seule personne (ils passent devant tout le reste).

**Si vous êtes responsable de service ou de pôle**, « Services et responsables… », « Membres… », puis « Réglages… »
sur un membre : vous pouvez lui imposer le hors ligne, sa durée, le mode parano, le dossier personnel et le démarrage
automatique. L'installateur du parc garde le dernier mot ; si la personne est dans plusieurs services, le réglage le
plus strict s'applique. Sans installateur (usage personnel), chacun reçoit l'annonce et valide pour son propre poste.

Pour retirer Algosafe : Paramètres Windows, Applications installées, **Algosafe**, Désinstaller (ou menu de l'icône,
« Désinstaller Algosafe… »). Vos dossiers restent sur le partage, et votre identité est gardée : une réinstallation
retrouve tout.

## 2. Administrer un dossier

La personne qui crée un dossier en est la propriétaire. Elle peut désigner des co-administrateurs.

- **Ajouter quelqu'un** : menu du dossier, « Partager… », « Ajouter… ». Choisissez la personne dans la liste :
  celles qui ont déjà une clé Algosafe apparaissent d'abord, puis tous les comptes du domaine ; tapez quelques lettres
  (nom, prénom ou identifiant) pour filtrer. Le bouton « Parcourir l'annuaire… » ouvre aussi le sélecteur habituel de
  Windows (« Sélectionnez des utilisateurs »). Il faut ensuite son
  **empreinte** : la personne l'affiche par « Mon empreinte… » et vous la lit de vive voix ou au téléphone.
  Ne l'acceptez jamais par messagerie : c'est ce contrôle qui empêche qu'une autre clé soit glissée à sa place.
  Le code n'est demandé qu'**une fois** : votre poste retient l'empreinte vérifiée (0.42.0) et ne la redemande plus
  tant que la clé de la personne ne change pas.
- **Identités certifiées dans le parc** (0.43.0) : un installateur du parc, le responsable des services, un responsable
  de pôle ou de service (pour ses membres) vérifie l'empreinte d'une personne une seule fois, par « Partager… » >
  « Certifier une identité… » ou la case « Certifier aussi son identité pour tout le parc » à l'ajout. Ensuite, tous les
  membres du parc l'ajoutent sans code (« Identité certifiée par … »). Le certificat ne vaut que pour sa clé actuelle et
  tant que son auteur garde son rôle dans les réglages du parc ou la liste des services épinglés. Garde-fou : chaque agent
  prévient son utilisateur si la clé notée pour lui dans un dossier n'est pas la sienne.
  **À l'installation** (0.44.0) : sur un poste du parc, l'agent affiche à sa première ouverture le **code de
  certification** de la personne. L'installateur, sur place, le note ou le photographie, puis certifie tout le monde
  depuis son poste : « Gérer le parc… » > « Identités » (personnes « à certifier » en tête) > « Certifier… ».
- **Inviter à distance** (0.25.0, personne sans domaine) : « Partager… » > « Inviter par message… ». Indiquez son nom
  (pour vous), son rôle et où trouver le stockage, puis « Créer l'invitation ». Envoyez le **fichier d'invitation** par
  e-mail (ou déposez-le dans un dossier partagé) et donnez le **code** (5 groupes de 5 caractères) par un **autre
  moyen** : SMS, appel, messagerie. Un intrus devrait intercepter les deux pour se faire passer pour la personne. Elle
  ouvre le fichier par le menu de l'icône, « Ouvrir une invitation… », saisit le code, puis dépose sa réponse dans le
  dossier partagé (vous l'ajoutez alors automatiquement) ou vous la renvoie (« Importer une réponse… »). L'invitation
  vaut 7 jours et une seule fois ; son poste épingle le dossier, qui ne peut pas être remplacé par un autre. Donnez-lui
  aussi l'accès au stockage lui-même (partage, kDrive, Google Drive…). Pas d'invitation dans les dossiers des services
  d'une organisation qui n'autorise que les comptes de son domaine.
- **Rôles** : lecteur (lit seulement), rédacteur (lit et modifie), administrateur (gère la liste).
- **Accès temporaire** : cochez « Accès temporaire, jusqu'au » à l'ajout, ou « Date de fin… » ensuite. La personne
  est prévenue 3 jours avant et retirée automatiquement le lendemain de la date. Réservé aux lecteurs et rédacteurs.
  Dès la date passée, son propre poste refuse d'ouvrir les fichiers, même hors ligne et même si aucun administrateur
  n'est encore connecté pour la retirer.
- **Ce que voit la personne retirée** : quand son poste apprend le retrait (ou la fin de son accès), il efface de
  lui-même ses copies du dossier (copies en clair non modifiées, copie chiffrée hors ligne, index de recherche) et la
  prévient. Un fichier qu'elle avait modifié et pas encore envoyé reste dans son dossier local, à enregistrer ailleurs.
- **Retirer quelqu'un** : « Partager… », « Retirer ». Les fichiers sont ensuite rechiffrés automatiquement, petit à
  petit (quelques minutes à quelques heures selon la taille du dossier) : la personne retirée ne peut plus les
  ouvrir, même avec une ancienne copie du serveur.
- **Partage restauré depuis une sauvegarde** : si la restauration a fait perdre des modifications de la liste
  d'accès, le premier poste à jour qui se connecte les remet tout seul. Si quelqu'un a modifié la liste entre-temps,
  le menu du dossier propose à un administrateur « Réparer le journal de clés… » : remettre le journal de son poste
  (recommandé, les modifications faites depuis la restauration sont à refaire) ou garder celui du partage.
- **Transmettre la propriété** : « Partager… », « Transmettre la propriété… ». Un co-administrateur ne peut pas
  retirer la propriétaire.
- **Renommer le dossier** (propriétaire et co-administrateurs par défaut, voir ci-dessous) : clic droit sur le dossier, « Afficher plus
  d'options », « Renommer le dossier Algosafe… » (ou menu de l'icône, ou tableau de bord). Windows refuse F2 sur un
  dossier Algosafe (erreur 0x8007018B, comme pour OneDrive). Le nouveau nom est signé dans le journal du dossier : le
  dossier est renommé sur le partage et sur le poste de chaque membre, sauf pour qui lui a donné un autre nom sur son
  poste. Si un fichier y est ouvert, Algosafe réessaie un quart d'heure plus tard. Les membres doivent avoir Algosafe
  0.37.0 ou plus récent. Les sous-dossiers, eux, se renomment normalement avec F2. Un dossier renommé à la main sur le
  partage (sans Algosafe) est retrouvé par tous les postes, puis l'agent d'un administrateur lui redonne son nom.
- **Déplacer le dossier sur le partage** (autre dossier, autre partage, nouveau serveur) : déplacez-le normalement sur
  le serveur, puis, sur chaque poste, menu du dossier ou tableau de bord, « Changer l'emplacement réseau… », et
  choisissez le dossier lui-même ou un dossier qui le contient. Algosafe le reconnaît à son identifiant et vérifie tout
  son journal avant de reprendre ; rien ne change pour les autres membres ni dans le format. Les autres dossiers reliés
  qui étaient au même ancien emplacement sont proposés dans la foulée, et la liste des services et l'annuaire déplacés
  avec eux sont suivis. Sans rien faire, un poste retrouve aussi seul un dossier rangé près de l'ancien (jusqu'à deux
  niveaux sous l'ancien dossier parent ou le dossier au-dessus) ou à côté de ses autres dossiers, s'il n'en existe
  qu'une copie. Ouvert à tout membre. En ligne de commande : `algosafe-agent emplacement <nom local> <nouveau chemin>`.
  Utile aussi pour ouvrir le partage par le nom du serveur au lieu de son adresse IP.
- **Qui peut renommer ou déplacer le dossier** (propriétaire, 0.39.0) : menu du dossier, « Qui peut renommer ou
  déplacer… » : le propriétaire seul, les administrateurs (par défaut), ou les administrateurs et des membres cochés.
  Le choix est signé dans le journal avec l'**emplacement actuel** du dossier (son dossier parent, sans le nom du
  serveur). Dès lors, un déplacement fait sans Algosafe n'est plus suivi : les postes suspendent la synchronisation, et
  l'agent d'une personne autorisée remet le dossier à sa place (ou propose « Confirmer son emplacement actuel… » s'il ne
  peut pas). Pour le déplacer : « Déplacer le dossier… » (même partage ; un renvoi laissé dans l'ancien dossier aide les
  autres postes à le retrouver). Pour un autre serveur : le faire déplacer, puis « Changer l'emplacement réseau… » par
  une personne autorisée, qui confirme le nouvel emplacement. L'installateur du parc peut imposer la règle à tous les
  dossiers (« Renommer ou déplacer un dossier » dans Gérer le parc) : l'agent du propriétaire de chaque dossier
  l'inscrit alors dans le dossier. Les membres doivent avoir Algosafe 0.39.0 ou plus récent. En ligne de commande :
  `algosafe dossier renommer-deplacer <dossier> --qui proprietaire|administrateurs|designes [--sid …]`.
- **Activité du dossier** : qui a créé, modifié, ouvert, déplacé, supprimé ou restauré quoi, sur 13 mois.
- **Récupération en cas de compte perdu** : tableau de bord, page du dossier. La carte indique qui peut récupérer le
  dossier. La propriétaire d'un dossier de service peut le **rattacher à un autre service** (« Changer de service… ») :
  le responsable du nouveau service le récupère désormais, l'ancien n'ouvre plus les fichiers écrits ensuite. Il faut
  que la liste des services ait changé depuis le dernier rattachement du dossier (le responsable des services y ajoute
  par exemple le service voulu).
- **Retirer le chiffrement** (propriétaire et co-administrateurs) : menu du dossier ou tableau de bord, « Retirer le
  chiffrement… », ou clic droit sur le dossier dans l'Explorateur, « Retirer le chiffrement d'Algosafe… » (sous
  « Afficher plus d'options » avec Windows 11). Les fichiers sont déchiffrés **à leur place sur le partage** et
  deviennent des fichiers ordinaires, lisibles par toute personne qui a accès au dossier du serveur. Les versions
  précédentes, la corbeille et le journal d'activité d'Algosafe sont effacés. On peut arrêter puis reprendre
  (« Reprendre le retrait du chiffrement… ») ; pendant l'opération, les postes des membres ne synchronisent plus ce
  dossier. Une fois fini, chaque poste détache le dossier tout seul et prévient son utilisateur ; un fichier modifié
  et pas encore envoyé reste dans son dossier local, à recopier sur le partage. Pour protéger le dossier de nouveau :
  clic droit, « Ajouter à Algosafe… », « Chiffrer ce dossier ».

### Services et responsables

Menu de l'icône, tableau de bord, ou « Réglages… » > « Organisation », « Services et responsables… » : chacun y voit qui est responsable des
services, le responsable de chaque service et ses membres, et son propre rôle.

- **Responsable des services** : ajoute un service (« Ajouter un service… »), change son responsable
  (« Changer de responsable… »), transmet son propre rôle (« Transmettre le rôle de responsable des services… », dans la
  carte « Responsable des services » ; case « À titre provisoire » si la personne ne le gardera pas) et règle la clé de dernier recours depuis sa carte : « Créer la clé de dernier
  recours… » (en présence de la personne de la direction qui la détiendra) ou « Ajouter une clé déjà créée… » tant
  qu'il n'y en a pas, puis « Remplacer… » ou « Retirer… ». Une fois la clé enregistrée, la même carte propose
  « Utiliser la clé de dernier recours… » à la personne qui la détient. Pour désigner un responsable de service, il lui faut son empreinte, lue de vive voix, et le fichier
  `.pub.json` de sa clé de récupération.
- **Pôles** (section « Pôles », 0.15.0) : le responsable des services crée des pôles (« Ajouter un pôle… ») avec leur
  responsable (cadre de pôle), et rattache chaque service à un pôle (« Services » > « Pôle… »). Le **responsable de
  pôle** ajoute des services à son pôle, change leurs responsables et leurs membres ; il ne touche ni aux autres pôles,
  ni aux services sans pôle. Les dossiers d'un service rattaché sont récupérables par son responsable et par le
  responsable du pôle (et non plus par le responsable des services) ; un administrateur de chaque dossier confirme le changement (menu « Clés de récupération à confirmer… »), puis son agent ré-emballe. Un
  service sans pôle reste récupérable par le responsable des services. Pour construire un pôle avant d'avoir la clé
  de son futur cadre de pôle, cliquez sur « Créer une clé provisoire et attribuer plus tard… » (pôle ou
  service) : vous en devenez responsable avec une clé « … - provisoire », signalée « (provisoire) » dans les listes, puis « Changer de responsable… » le moment venu et détruisez cette clé une fois les dossiers ré-emballés. L'empreinte de la liste ne change pas. Les
  agents antérieurs à 0.15.0 refusent une liste qui contient un pôle : mettez d'abord les postes à jour.
- **Responsable de service** : gère les membres de son service (« Membres… »). Être membre ne donne accès à aucun
  dossier : cela choisit seulement le service proposé quand la personne crée un dossier.
  À l'ajout, on précise si le membre est **une personne** ou **un identifiant partagé du service** (session commune
  d'un poste de soins…) ; « C'est un identifiant partagé » / « C'est une personne » change ce type ensuite. Un
  identifiant partagé est affiché comme tel partout (Partager, activité, « ouvert par »…), ne peut pas avoir de
  dossier personnel, ni administrer un dossier, ni être responsable. Les agents antérieurs à 0.14.0 refusent une
  liste des services qui contient un identifiant partagé : mettez d'abord les postes à jour.
- **Créer ma clé de récupération…** (en bas à gauche de la fenêtre) : chaque responsable crée sa clé sur son propre
  poste, de préférence sur une clé USB. Le code papier s'affiche une seule fois ; seul le fichier `.pub.json` se
  donne au responsable des services.
- Si le partage n'a pas encore de liste des services, la fenêtre propose de la créer : la personne qui la crée
  devient responsable des services. L'empreinte de la liste s'affiche ensuite dans « Général », pour l'installation
  des postes.
- **À titre provisoire** : un responsable de service peut créer la liste pour démarrer avec ses propres services,
  puis transmettre le rôle plus tard (« Transmettre le rôle de responsable des services… ») à la personne prévue. Cochez « À titre provisoire »
  et cliquez sur « Créer la clé provisoire… » : cette clé est réservée à ce rôle. Votre propre clé de responsable de
  service se crée ensuite, à l'ajout de votre service (« Ajouter un service… » > « Créer ma clé… »). L'empreinte de la liste
  ne change pas avec la passation. Après la passation, les agents ré-emballent les dossiers ; détruisez alors la clé
  provisoire (`.prive.json` et code papier), qui ouvrirait encore les fichiers écrits avant. La clé de dernier
  recours peut être ajoutée ensuite par le nouveau responsable des services. La passation peut se répéter autant de
  fois que nécessaire (par exemple : cadre de service → cadre de pôle → directeur des soins), toujours signée par le
  responsable du moment. Si les services sont rattachés à un pôle dès le départ, la clé provisoire n'emballe aucun de
  leurs dossiers. Une clé qui reste celle d'un service ou d'un pôle se garde après la passation.
- **Rôle provisoire : faut-il une clé de récupération ?** Oui, toujours. Chaque rôle (responsable des services, de
  pôle, de service) inscrit une clé de récupération dans la liste, et les dossiers concernés sont protégés pour elle
  dès sa désignation, même provisoire. Utilisez une clé **réservée à ce rôle** (« Créer la clé provisoire… », nommée
  « … - provisoire »), jamais votre clé personnelle : à la passation, les dossiers sont ré-emballés pour la clé du
  titulaire, puis vous détruisez la clé provisoire.
- **Organisation** (0.20.0) : arborescence des rôles, du responsable des services aux pôles, services, responsables
  et membres, avec l'état de chacun : provisoire (orange), « vous », clé de récupération, et si la clé de signature
  inscrite dans la liste est toujours celle de l'annuaire (rouge sinon : la personne doit être redésignée). Un clic
  affiche le détail ; « Changer de responsable… » et « Membres… » agissent sur l'élément choisi. Une branche « Parc »
  montre les installateurs des réglages du parc, avec le même contrôle de leur clé de signature.
- **Où ranger la liste** (0.20.0) : de préférence à la racine du partage, à l'écart des dossiers chiffrés (la fenêtre de
  création propose « À la racine du partage ») ; l'annuaire des clés va avec elle. Les postes la cherchent dans tous les
  dossiers parents de leurs dossiers.
- **Si tous les dossiers ont été supprimés** (0.20.0) : le poste retient la dernière liste vérifiée et la rouvre sans
  dossier relié. Si la liste elle-même a disparu, « Services et responsables… » propose « Remettre la liste ici » (ou
  ailleurs) depuis la copie que chaque poste garde : mêmes pôles, services, responsables, clés et empreinte, aucune
  empreinte à ressaisir sur les autres postes. Si l'annuaire a disparu, votre agent y remet votre fiche (copie du poste)
  au lieu de vous créer une nouvelle clé : vous gardez vos rôles. Depuis la 0.40.0, il le fait de lui-même dès qu'il
  ouvre votre identité, sans attendre une action de votre part : les autres vous retrouvent aussitôt dans l'annuaire. De même pour les réglages du parc : le poste retient
  les derniers suivis, et « Devenir installateur du parc… » propose d'abord de remettre ceux dont vous étiez installateur
  (même empreinte) plutôt que d'en créer d'autres.
- **Nom de l'organisation** (0.23.0) : le responsable des services peut nommer l'organisation (« Services et
  responsables » > « Général » > « Nommer l'organisation… », ou dès la création de la liste). Le nom est signé dans la
  liste des services et s'affiche en tête de l'arborescence des rôles et dans les réglages ; les responsables de service
  ne peuvent pas le changer. Une liste nommée n'est lue que par les agents 0.23.0 ou plus récents.
- **Comptes du domaine seulement** (0.24.0) : le responsable des services peut n'autoriser que les comptes du domaine
  Active Directory dans les dossiers des services (« Services et responsables » > « Général » > « Comptes du domaine
  seulement… », depuis un poste du domaine, ou `algosafe services domaine --domaine S-1-5-21-…`). La règle est signée
  dans la liste des services : elle vaut pour tous les postes, même hors du parc. Les comptes locaux, ceux d'un autre
  domaine et les personnes sans domaine ne peuvent plus être ajoutés ; ceux qui étaient déjà membres sont retirés
  14 jours plus tard par l'agent d'un administrateur du dossier (prévenu chaque jour d'ici là), puis les fichiers sont
  rechiffrés. Une personne sans domaine ajoutée après la règle, par un poste qui l'ignore, est retirée tout de suite. Un
  propriétaire hors domaine n'est pas retiré : il doit transmettre la propriété. Les dossiers personnels restent réglés
  par le parc (« Personnes sans domaine ») et la stratégie Windows `SansDomaine=0`. Liste lue seulement par les agents
  0.24.0 ou plus récents.
- **Mes clés** (0.22.0, menu de l'icône ou tableau de bord) : la liste des clés que vous possédez — clé de signature,
  identité hors domaine, clés de récupération de vos rôles (et celles trouvées dans « Algosafe-cles » de vos clés USB ou
  d'un dossier choisi) — avec leur protection et leur usage. « Exporter la sélection… » ou « Tout exporter… » copie leurs
  fichiers tels quels (toujours protégés) dans un dossier daté avec un LISEZMOI.txt ; « Importer ma clé de signature… »
  remet une clé exportée dans l'annuaire (même compte Windows).
- **Repartir de zéro** (0.21.0) : « Réglages… » > « Organisation » > « Réinitialiser les réglages… ». Le poste oublie la
  liste des services, les réglages du parc et leurs empreintes (mémoire rangée dans un dossier daté, pas effacée) ; les
  dossiers chiffrés restent reliés. Au choix : mettre de côté la liste du partage (responsable des services) et les
  réglages du parc (installateur) — renommés « …mis-de-cote-date », tous les postes les perdent ; et effacer votre clé de
  signature, **sans retour** (une nouvelle est créée ; un autre administrateur devra vous rajouter aux dossiers que vous
  administriez). Confirmation : taper REINITIALISER. L'agent redémarre ensuite.
### Partages communs entre deux organisations (groupement)

Pour des dossiers communs à deux organisations (par exemple deux hôpitaux d'un même groupement), on n'unit pas leurs
listes des services : on crée une **troisième liste, celle du groupement**, à la racine du partage commun.

1. Sur le partage commun, la personne qui sera responsable des services du groupement clique sur « Créer la liste
   des services » (en lui donnant le nom du groupement). **Avec un responsable commun**, c'est lui. **Sans responsable
   commun**, les deux organisations désignent l'un de leurs responsables pour tenir ce rôle, et l'autre devient
   responsable d'un service ou d'un pôle du groupement.
2. On y crée les services communs (ou un pôle par organisation) avec leurs responsables, qui gardent leur clé de
   récupération habituelle : seul leur `.pub.json` est donné.
3. Chaque poste concerné vérifie l'empreinte de cette liste une fois (lue de vive voix), comme pour sa propre liste.
   Un poste suit ainsi deux listes : celle de son organisation pour ses dossiers, celle du groupement pour les dossiers
   du partage commun (chaque dossier prend la liste la plus proche dans ses dossiers parents).
4. Les membres des dossiers communs s'ajoutent avec « Partager… » comme d'habitude. Si les deux organisations ne sont
   pas dans le même domaine (ni dans des domaines approuvés), les personnes de l'autre organisation utilisent une
   identité sans domaine.

Les dossiers communs sont récupérables par les responsables désignés dans la liste du groupement, jamais par ceux de
la liste propre de chaque organisation. Aucune liste n'est modifiée : rien ne change pour les dossiers existants.

## 3. Cadres : utiliser une clé de récupération

Une clé de récupération sert quand plus personne ne peut ouvrir un dossier : membre absent longtemps, compte
supprimé, poste remplacé. Chaque utilisation est **signalée aux administrateurs du dossier** par un avis signé
que personne ne peut fabriquer.

Procédure :

1. Notez par écrit qui demande l'accès, pour quel dossier, et pourquoi.
2. Munissez-vous de votre clé (clé USB, YubiKey ou fichier `.prive.json`) et de votre code papier.
3. Sur votre poste : « Services et responsables… », « Récupérer des fichiers… » (ou, dans le tableau de bord,
   « Récupérer des fichiers avec un code… »). Choisissez le dossier du partage, votre fichier `.prive.json`, saisissez
   votre code papier (ou cochez « Utiliser ma YubiKey ») et le motif, puis cochez seulement les fichiers nécessaires. Un avis part **avant** que chaque
   fichier ne soit déchiffré. (En ligne de commande : `algosafe dechiffrer … --recuperation <votre clé> --motif "raison"`.)
4. Remettez le fichier à la personne autorisée, puis effacez la copie déchiffrée.
5. Si le dossier doit continuer à vivre, demandez à un administrateur d'ajouter la nouvelle personne plutôt que
   de répéter la récupération.

L'avis est déposé sur le partage, ou dans la copie elle-même pour une sauvegarde sur disque USB. **Limite** : une
récupération faite sur une autre copie du dossier, hors ligne (copie du serveur, ancienne sauvegarde), ne peut prévenir
personne. Une copie du dossier est donc aussi sensible que la clé de récupération : gardez la trace écrite de l'étape 1
dans tous les cas.

Ne communiquez jamais votre code papier, même à l'informatique. Si vous pensez qu'il a été vu, prévenez le cadre
de pôle : il remplace votre clé, et l'ancienne n'ouvre pas les fichiers écrits ensuite.

**Dossier personnel** : seul son propriétaire peut le récupérer, avec son code papier personnel. La clé de dernier
recours, détenue par une personne désignée par la direction, n'est utilisée que sur demande écrite de la direction, et l'accès au
dossier sur le serveur doit en plus être ouvert par l'informatique. Elle ne permet pas d'ouvrir les sauvegardes
personnelles sur disque USB.
