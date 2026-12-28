# Déployer Algosafe

*[English version](INSTALLATION.en.md)*

Guide pour une première mise en place dans un service. Rien n'est installé sur le serveur et aucun droit
administrateur n'est nécessaire sur les postes : tout se fait dans la session de chaque utilisateur.

## 1. Prérequis

- Postes Windows 10 (1709 ou plus) ou Windows 11.
- **Avec un domaine** Active Directory : clé racine KDS (utilisée par DPAPI-NG) ; contrôleurs de domaine Windows Server
  2012 ou plus. Les comptes du domaine sont reconnus directement. À savoir : la clé racine KDS permet à un
  administrateur du domaine d'ouvrir les enveloppes DPAPI-NG de tous les comptes, donc tous les dossiers, sans avis
  de récupération (voir les limites dans le README) ; protégez ces comptes en conséquence.
- **Sans domaine** : rien à prévoir ; chaque personne crée son identité Algosafe au premier lancement de l'agent
  (section 5 bis). Domaine et sans domaine peuvent se mélanger dans un même dossier.
- Un partage réseau où les utilisateurs peuvent lire et écrire. Les droits NTFS restent utiles, mais une
  erreur de droits n'expose plus que des fichiers chiffrés aux noms masqués.
- `algosafe.exe` et `algosafe-agent.exe` : artefact `algosafe-win-x64` de la CI, ou version publiée et signée
  (section 6).

## 2. Organisation du partage

```
\\serveur\partage\
  .algosafe-annuaire\        clés de signature des utilisateurs (créé par « identite creer »)
  .algosafe-services\        liste des services, signée par le responsable des services
  .algosafe-parc\            réglages du parc, signés par un installateur (facultatif, section 6)
  .algosafe-postes\          fiches de présence des agents (indicatives, sans nom ; section 6)
                             (ces quatre dossiers sont marqués « cachés » par l'agent : rien de secret, mais inutiles à voir)
  algosafe\mises-a-jour\     versions signées de l'agent (facultatif, section 6)
  Comptabilite\               un dossier chiffré par service ou par équipe
  Personnel - Dupont\        dossiers personnels
```

### Droits NTFS conseillés

Les signatures protègent le contenu même si les droits du partage sont trop larges. Ces droits réduisent en plus ce
qu'un compte malveillant peut **effacer, remplacer ou bloquer**. Ils sont facultatifs : à poser par l'administrateur
du serveur, s'il le peut.

**Ouvrir l'annuaire à tous depuis Algosafe** (0.52.0) : si ces dossiers sont dans un emplacement réservé à certaines
personnes, les postes des autres n'apparaissent pas chez l'installateur. « Gérer le parc… », « Postes et parcs »,
**« Ouvrir l'annuaire à tous… »** donne à tous les comptes authentifiés la lecture de `.algosafe-annuaire`,
`.algosafe-postes`, `.algosafe-parc` et `.algosafe-services` placés à côté des réglages du parc, et le dépôt de leur
propre fiche dans les deux premiers. Les droits déjà en place sont gardés et les dossiers chiffrés ne changent pas. Il faut
être propriétaire de ces dossiers (les avoir créés) ou pouvoir changer leurs autorisations ; sinon Algosafe propose les
commandes `icacls` à transmettre au propriétaire ou à l'administrateur du serveur. Les **autorisations du partage**
lui-même (réglées sur le serveur) ne peuvent pas être changées par Algosafe. Le dossier
`algosafe\mises-a-jour` où l'installateur dépose les versions est ouvert aussi, en lecture seule (0.52.1).

**Déplacer l'annuaire et le parc** (0.54.0, installateur) : « Gérer le parc… », « Postes et parcs »,
**« Déplacer l'annuaire et le parc… »**, puis choisissez un dossier du réseau. Algosafe y copie l'annuaire, les réglages du
parc, la liste des services, les mises à jour et la licence placés à côté du parc, relit la copie et la compare, l'ouvre à
tous, puis laisse à l'ancien endroit un renvoi signé de votre clé. Chaque poste du parc le suit seul, dans l'heure ou à son
prochain démarrage ; les dossiers chiffrés ne bougent pas. En cas d'échec pendant la copie, rien ne change.
Mettez d'abord tous les postes en 0.54.0 : une version plus ancienne ne suit pas le renvoi et garde l'ancien emplacement,
sans les nouveaux réglages ni les mises à jour. Rien n'est supprimé à l'ancien endroit : gardez-le tant que « Postes et
parcs » annonce des postes pas encore passés, et recréez la clé USB d'installation. Un poste qui ne suit pas ce parc garde
l'ancien emplacement. Une personne qui ouvre Algosafe pour la première fois sur un autre poste doit d'abord l'avoir ouvert
une fois, après le déplacement, sur son poste habituel.

| Emplacement | Droits conseillés | Pourquoi |
|---|---|---|
| `.algosafe-annuaire\` | Utilisateurs : lire, et **créer des fichiers** sur ce dossier seulement ; CREATOR OWNER : contrôle total sur les fichiers | Chacun dépose sa fiche sans pouvoir réécrire celle d'un collègue. L'agent retire déjà aux autres le droit de modifier la fiche qu'il crée, mais seulement s'il a le droit de changer les autorisations. |
| `.algosafe-services\` | Écriture : responsable des services et responsables de service (proposition de remplacement) ; lecture pour les autres | Une liste remplacée par quelqu'un d'autre est refusée par les postes, mais elle bloquerait les changements de clés de récupération. |
| `.algosafe-parc\` | Écriture : installateurs seulement ; lecture pour les autres | Même raison, pour les réglages et les mises à jour. |
| `algosafe\mises-a-jour\` | Écriture : les personnes qui valident les mises à jour (installateur, sinon responsables) ; lecture pour les autres | Une version déposée par quelqu'un d'autre est refusée (signature), mais le dossier pourrait être vidé. |
| `<dossier>\.algosafe\journal\` | Membres : lire, **créer des fichiers** ; refuser « Supprimer » et « Écrire des données » sur les fichiers existants | Une entrée du journal ne se modifie ni ne s'efface jamais. Les postes remettent déjà une entrée supprimée, mais le refus évite d'avoir à le faire. La réparation « Réparer le journal de clés… » (journal divergent) déplace des entrées : elle demande alors que l'administrateur du serveur lève ce refus le temps de la réparation. |

Le reste d'un dossier (`.sec`, sous-dossiers, `.algosafe\versions`, `corbeille`, `ouverts`, `activite`, `tmp`) doit
rester en lecture et écriture pour les membres qui modifient des fichiers. Pour les lecteurs, l'agent d'un
administrateur pose de lui-même un refus d'écriture quand il le peut.

## 3. Clés de récupération (une fois, hors ligne)

Chaque responsable de service, le responsable des services et la direction (clé de dernier recours) créent leur clé
sur leur propre poste :

```
algosafe recuperation creer --nom "Responsable des services" --sortie E:\cles
```

Le code papier de 48 chiffres s'affiche **une seule fois** : il est imprimé ou recopié, puis rangé sous clé.
Seul le fichier `.pub.json` circule ; le fichier `.prive.json` reste sur la clé USB du détenteur.

Sans ligne de commande : menu de l'icône Algosafe, « Services et responsables… », « Créer ma clé de récupération… ».
La même fenêtre crée la liste des services (section 4), ajoute les services et désigne leurs responsables.

## 4. Liste des services (responsable des services désigné par le déployeur)

Dans la session du responsable des services :

```
algosafe identite creer --annuaire \\serveur\partage\.algosafe-annuaire
algosafe services creer --annuaire \\serveur\partage\.algosafe-annuaire --pole-recuperation "E:\cles\Responsable des services.pub.json" --dernier-recours "E:\cles\Dernier recours.pub.json"
```

Notez l'**empreinte à épingler** affichée : elle sert à installer chaque poste (section 5). Puis, pour
chaque service, une fois que le responsable de service a créé son identité et lu son empreinte de vive voix
(`algosafe identite afficher`) :

```
algosafe services ajouter --services \\serveur\partage\.algosafe-services --nom Comptabilite --cadre S-1-5-21-… --empreinte <empreinte lue> --recuperation "E:\cles\Responsable compta.pub.json"
```

## 5. Installation sur chaque poste

Dans la session de l'utilisateur, **double-cliquez sur `algosafe-agent.exe`** (téléchargé ou copié depuis le partage).
L'assistant « Installer Algosafe » demande :

- le **dossier local** où apparaîtront les dossiers chiffrés (par défaut `%USERPROFILE%\Algosafe`, sur un disque
  interne du poste) ;
- si les **personnes sans domaine** sont autorisées (case cochée par défaut ; voir 5 bis) ;
- facultativement, la **liste des services** et son empreinte (section 4).
- facultativement, les **réglages du parc** et leur empreinte, donnés par l'installateur (section 6).

L'agent est copié dans `%LOCALAPPDATA%\Algosafe\programme`, démarré, puis lancé à chaque ouverture de session ; la
liste des services est épinglée : un poste refusera ensuite une autre liste placée au même endroit. Sans liste, elle
est épinglée à sa première ouverture (moins sûr). Double-cliquer sur une version plus récente met à jour l'agent ;
sur la même version, cela ouvre simplement l'agent installé. Les réglages se retrouvent ensuite dans le menu de
l'icône, « Réglages… ».

Déploiement par script (sans fenêtre) :

```
algosafe-agent installer --services \\serveur\partage\.algosafe-services --empreinte <empreinte de la section 4> ^
                         [--parc \\serveur\partage\.algosafe-parc --parc-empreinte <empreinte de la section 6>] ^
                         [--dossier-local D:\Algosafe] [--sans-domaine non]
```

**Raccourci et démarrage automatique** : l'installation ajoute « Algosafe » au menu Démarrer (et au Bureau si la case est
cochée, ou `--bureau oui` par script) ; la désinstallation les retire. Le démarrage à l'ouverture de session peut être
désactivé dans « Réglages… » (ou `--demarrage-auto non` par script) : l'agent ne démarre alors que par son raccourci.
Pour tout un parc : réglage « Démarrage à l'ouverture de session » dans « Gérer le parc… » (section 6, agents 0.4.0 ou plus),
ou valeur DWORD `DemarrageAuto` (0 ou 1) dans `HKLM\SOFTWARE\Policies\Algosafe`, prioritaire.

**Désactiver le mode sans domaine** : décochez la case à l'installation ou dans « Réglages… » (par utilisateur), ou,
pour tout un parc et sans que l'utilisateur puisse le réactiver, posez la valeur DWORD `SansDomaine = 0` dans
`HKLM\SOFTWARE\Policies\Algosafe` (stratégie de groupe ou script d'administration). Désactivé, l'agent ne propose
plus de créer d'identité sans domaine ni d'ajouter une personne sans domaine ; les membres déjà présents restent
visibles et gérables (retrait, rôle).

Ensuite, par le menu de l'icône près de l'horloge :

1. « Mon empreinte… » crée la clé de signature de l'utilisateur et l'affiche.
2. Un administrateur de dossier l'ajoute par « Partager… » (compte du domaine + empreinte lue de vive voix).
3. L'utilisateur relie le dossier par « Ajouter un dossier existant… », ou crée le sien par « Créer un dossier sécurisé… ».

Sauvegarde quotidienne sur le disque USB personnel : « Réglages… », section « Sauvegarde » (ou `algosafe-agent sauvegarde E:\`).

### 5 bis. Postes hors domaine

Au premier lancement, l'agent ouvre « Algosafe — votre identité » :

- **Créer mon identité** : la personne saisit son nom ; un code papier de 48 chiffres s'affiche une seule fois. Il permet
  de retrouver l'identité sur un autre poste ou après une réinstallation de Windows : à recopier et ranger sous clé.
- **Retrouver mon identité** : choisir le dossier du partage (pour trouver l'annuaire), son nom, puis taper le code papier.

L'identité est publiée dans `.algosafe-annuaire` à l'ouverture du premier dossier. Pour l'ajouter à un dossier, un
administrateur choisit « Personne sans domaine (annuaire) » dans « Partager… », « Ajouter… », et vérifie l'empreinte
lue de vive voix. Les refus NTFS pour les lecteurs ne s'appliquent pas à ces personnes (pas de compte Windows sur le
serveur) : seules les signatures protègent alors contre l'écriture.

Par défaut, les clés sont protégées par le compte Windows. Le menu « Protection de mon identité… » permet de passer à la
puce TPM du poste ou à une clé de sécurité (YubiKey en mode PIV, préparée avec YubiKey Manager : emplacement 9d, clé RSA
2048, certificat autosigné). L'empreinte et le code papier ne changent pas ; si la clé de sécurité est perdue, le code
papier rend l'identité.

Pour retirer l'agent : `algosafe-agent desinstaller`. L'identité, les clés, la liste des dossiers et le
partage sont conservés ; réinstaller retrouve tout.

### 5 ter. Plusieurs comptes sur un PC, plusieurs PC pour un compte

- **Plusieurs comptes Windows sur un même PC** : chaque compte installe Algosafe pour lui (programme, réglages et
  dossiers locaux dans son profil). Deux comptes ne peuvent pas choisir le même dossier local : un dossier qui appartient
  à un autre compte, situé dans le profil d'un autre compte ou dans un dossier synchronisé (OneDrive…) est refusé
  (0.32.0). Hors domaine, chaque compte a sa propre identité, sauf s'il la retrouve avec le même code papier.
- **Un même compte sur plusieurs PC** : l'accès aux dossiers suit le compte (domaine : rien à faire ; hors domaine :
  code papier une fois par PC). Quand la même personne ouvre un fichier sur deux PC à la fois, chaque PC prévient
  (« ouvert par vous, sur un autre poste ») : les marques « ouvert » portent un repère anonyme du poste depuis 0.32.0
  (les agents plus anciens ne voient pas ces marques).
- **Dossiers et préférences qui suivent la personne** (0.32.0) : chaque poste enregistre la liste de ses dossiers reliés
  et les préférences personnelles (icônes, langue, démarrage automatique, icône du Bureau, durée des copies en clair,
  dossier du partage transparent) dans l'annuaire, fichier `<SID>.reglages`, chiffré pour la personne seule et signé de
  sa clé. Sur un nouveau poste, « Retrouver mes dossiers et réglages… » (menu de l'icône) les propose ; la fenêtre
  s'ouvre d'elle-même au premier démarrage d'un poste sans dossier quand l'annuaire est connu (identité retrouvée par
  code papier) ou dès le premier dossier relié. Restent propres à chaque poste : le dossier local, le disque de
  sauvegarde, les empreintes épinglées (liste des services, parc) et la protection de l'identité (TPM, clé de sécurité).
  Compte du domaine avec clé post-quantique : saisir d'abord son code papier sur le nouveau poste.
- **Installation pour tous les comptes** (facultative, administrateur, 0.32.0) : dans une invite de commandes
  « Exécuter en tant qu'administrateur », `algosafe-agent installer --tous-les-comptes` (avec, au besoin, les mêmes
  options que pour un poste : `--services … --empreinte …`, `--parc … --parc-empreinte …`, `--sans-domaine`,
  `--demarrage-auto`, `--bureau`). Le programme va dans `%ProgramFiles%\Algosafe` ; à sa prochaine ouverture de session,
  chaque compte reçoit Algosafe dans son profil, avec ces options, et garde ensuite ses propres réglages et mises à jour
  automatiques. Un compte qui désinstalle Algosafe n'est plus réinstallé. Retrait : `algosafe-agent desinstaller
  --tous-les-comptes` (ou « Algosafe (tous les comptes) » dans Applications installées) ; les comptes gardent leur copie.
  Recommandée quand c'est possible (0.44.5) : les empreintes données à l'installation restent dans `%ProgramFiles%\Algosafe`,
  où seuls les administrateurs écrivent. Au démarrage puis toutes les heures, l'agent y compare ses épingles et ses
  emplacements (liste des services, parc), gardés dans le profil de l'utilisateur, et remet ceux de l'installation s'ils
  ont été changés (alerte à l'écran : programme indésirable possible sous le compte de l'utilisateur).

## 6. Installateur et mises à jour

### Le rôle d'installateur

L'installateur règle le comportement des agents de tout le parc et valide les mises à jour. Il n'a accès à aucun
dossier. Il peut y en avoir plusieurs.

1. Sur le poste du premier installateur (agent installé, un dossier relié) : menu de l'icône, **« Devenir installateur
   du parc… »** (ou `algosafe parc creer --annuaire \\serveur\partage\.algosafe-annuaire`). Les réglages sont créés
   dans `.algosafe-parc` sur le partage, et une **empreinte** s'affiche.
2. Chaque poste doit épingler cette empreinte pour suivre les réglages du parc : champ « Réglages du parc » de
   l'assistant d'installation, `algosafe-agent installer --parc \\serveur\partage\.algosafe-parc --parc-empreinte <hex>`,
   ou « Réglages… » sur un poste déjà installé. Sans épingle, les réglages du parc sont ignorés : un installateur peut
   faire installer un programme sur les postes, ils ne sont donc jamais adoptés à la première ouverture.
   **Le plus simple** : dans « Gérer le parc… », **« Créer le programme d'installation des postes… »** ouvre directement le choix
   de l'emplacement (dossier du partage ou clé USB) et y enregistre l'agent de votre version et `installer-algosafe.cmd`,
   qui contient déjà l'emplacement et l'empreinte du parc (un lecteur réseau est remplacé par son chemin
   `\\serveur\partage`). La case **« Inclure la liste des services »** (cochée si une liste est trouvée à côté des
   réglages du parc ou de vos dossiers) y ajoute aussi la liste des services et son empreinte, comme
   `--services … --empreinte …` : chaque poste l'épingle sans rien demander. L'empreinte vient de **votre** poste : déjà
   affichée si la liste y est vérifiée, sinon à saisir (donnée par le responsable des services) et comparée à la liste
   avant d'être incluse ; les postes ne la lisent jamais sur le partage. Sur chaque poste, un double-clic sur ce script
   installe Algosafe sans droit administrateur ; le détail ne s'affiche qu'en cas d'échec (aussi dans
   `%TEMP%\algosafe-installation.txt`). L'installation réussit **même si le poste n'atteint pas encore le partage**
   (hors réseau, droits pas encore donnés) : l'empreinte complète inscrite dans le script est épinglée telle quelle, et
   les réglages du parc (et la liste des services) sont vérifiés contre elle puis appliqués dès que le poste atteint le
   partage ; des réglages d'empreinte différente y seront refusés. Une empreinte saisie à la main (raccourcie) exige
   en revanche que le partage soit joignable. Une fois par personne : les versions suivantes arrivent par les mises à jour
   validées. Il ne contient aucun secret, mais sur le partage le dossier ne doit être **modifiable que par les
   installateurs** (quiconque peut y écrire pourrait remplacer le programme installé sur les postes) ; une clé USB
   reste sous le contrôle de l'installateur.
3. **« Gérer le parc… »** (installateurs seulement) :
   - réglages pour tout le parc, chacun « Libre » ou imposé : personnes sans domaine (autorisées ou interdites),
     disponible hors ligne (autorisé ou interdit), durée hors ligne maximale (7, 14 ou 30 jours), mode parano (imposé
     ou interdit), mises à jour automatiques (oui ou non), démarrage à l'ouverture de session (oui ou non, agents 0.4.0 ou plus : un agent plus ancien refuserait les réglages, la fenêtre prévient s'il en reste), dossier personnel (autorisé ou interdit, agents 0.5.0 ou plus) ;
   - **exceptions** pour certaines personnes (comptes du domaine ou identités sans domaine), qui remplacent ces réglages.
     Une exception peut marquer des **comptes partagés** (session commune d'un poste de soins, agents 0.5.0 ou plus) :
     ils apparaissent « (compte partagé) » chez tous les agents du parc (membres, activité) et ne peuvent pas créer de
     dossier personnel. Algosafe ne distingue pas les personnes qui utilisent ce compte : pour un compte hors domaine,
     c'est l'installateur qui reçoit et garde le code papier de son identité, à l'installation du poste ;
   - ajout et retrait d'installateurs (empreinte lue de vive voix, comme pour un membre de dossier).

Chaque modification est une nouvelle version signée par un installateur ; les agents l'appliquent dans l'heure et la
gardent sans partage. Un réglage imposé grise la case correspondante chez l'utilisateur. La stratégie Windows
(`HKLM\SOFTWARE\Policies\Algosafe`, section 5) reste prioritaire pour le mode sans domaine.

En ligne de commande : `algosafe parc afficher | regler | exception | installateur ajouter|retirer` (voir le README).

### Parcs installés en parallèle : les repérer et les fusionner

Chaque agent dépose, une fois par jour, une fiche de présence dans `.algosafe-postes` sur chaque partage où il a des
dossiers : version de l'agent, parc suivi (ou aucun) et parcs vus sur ces partages. Elle ne contient ni nom de personne
ni nom de poste (identifiant masqué). Algosafe ne voit que les partages utilisés : sans serveur, il ne parcourt pas tout
le domaine.

- Un poste installé avec le programme d'installation, mais sans aucun dossier relié, s'inscrit dans l'annuaire placé à
  côté des réglages du parc (0.52.0) : il apparaît dans « Identités », prêt à être certifié. Si l'accès lui est refusé,
  il réessaie toutes les heures.
- Un poste dont les dossiers utilisent un autre annuaire s'inscrit **aussi** dans celui du parc, avec la même clé (0.52.2).
  Une autre clé déjà inscrite au même nom n'est pas remplacée (le journal du poste le signale).
- **Mettre à jour des postes déjà installés avec la clé USB** : recréer d'abord le programme d'installation depuis un poste
  à jour (il contient la version de ce poste), puis le lancer dans la session de chaque personne. L'identité, les clés,
  les dossiers reliés et les réglages sont conservés.
- Un installateur est prévenu (bulle) quand son agent repère un autre parc. « Gérer le parc… » montre combien de postes
  suivent son parc (et avec quelle version), combien n'en suivent aucun, et les autres parcs repérés (emplacement,
  empreinte, installateurs, nombre de postes). `algosafe parc postes` donne la même chose.
- **Fusionner le parc B dans le parc A** :
  1. un installateur de A donne l'empreinte de A (« Gérer le parc… ») à un installateur de B ;
  2. l'installateur de B choisit « Rattacher ce parc à un autre… » et saisit cette empreinte (ou
     `algosafe parc rattacher --vers <dossier .algosafe-parc de A> --empreinte <hex>`). C'est la dernière version de B ;
  3. dans l'heure, les postes qui suivaient B suivent A, sans rien saisir : le rattachement est signé par un installateur
     qu'ils suivaient déjà, et l'empreinte complète de A y est notée. Si A est injoignable, ils gardent les réglages de B ;
  4. un installateur de A reprend les installateurs et exceptions de B (« Reprendre ses installateurs et exceptions… »
     ou `algosafe parc reprendre --depuis <dossier de B>`).

### Versions publiées sur GitHub, validées par l'installateur

À chaque version publiée sur la [page des versions](https://github.com/rodtrip2/algosafe/releases), la CI joint
`algosafe.exe`, `algosafe-agent.exe` et `manifeste.json` (version, taille et empreinte SHA-256 de chaque fichier).
Une fois par jour (et par le menu « Rechercher une mise à jour »), l'agent consulte cette page :

- **Chez un installateur**, une fenêtre annonce la nouvelle version et ses notes : « Oui » la valide, « Non » la
  repropose plus tard, « Annuler » ignore cette version. Validée, elle est téléchargée, vérifiée (taille et empreinte
  du manifeste), **signée avec la clé de l'installateur**, puis déposée dans `algosafe\mises-a-jour` sur le partage.
- **Chez les autres personnes**, rien n'est annoncé : leur agent installe ce qui est déposé sur le partage, seulement
  si la signature est celle d'un installateur des réglages du parc épinglés (ou de la clé de l'éditeur, si elle est
  intégrée à l'agent). L'installateur peut couper les mises à jour automatiques pour certaines personnes (exception).
- **Sans réglages du parc** (particulier, petite structure), chacun valide pour son propre poste : la version
  annoncée est vérifiée puis installée sur ce poste uniquement.

En déposant une version, l'installateur efface du partage les plus anciennes : seules la nouvelle et la précédente
restent dans `algosafe\mises-a-jour` (les agents n'utilisent que la dernière). Chaque poste efface aussi ses copies
locales des versions téléchargées (`%LOCALAPPDATA%\Algosafe\mises-a-jour`) une fois la mise à jour installée, et, une
minute après chaque démarrage (0.40.0), celles qu'il n'avait pas pu effacer (encore tenues par l'antivirus) ainsi que
les anciens exécutables `*.ancien` laissés à côté de l'agent dans `%LOCALAPPDATA%\Algosafe\programme`.

Une version inférieure ou égale à celle installée est toujours refusée. Aucune donnée n'est envoyée à GitHub : l'agent
lit seulement la page publique des versions.

### Versions signées par l'éditeur

Dès que les clés de sécurité de l'éditeur sont épinglées dans l'agent (`src/Algosafe.Agent/editeur-webauthn.json`),
une version publiée sur GitHub n'est proposée qu'une fois signée par l'éditeur avec sa YubiKey, sur la page de
signature. Avant sa signature, l'agent indique « publiée mais pas encore signée par l'éditeur » : rien à faire, elle
sera proposée ensuite. L'installateur qui la valide dépose la signature de l'éditeur sur le partage avec la version.

Chaque agent vérifie toutes les heures le dossier `algosafe\mises-a-jour`, installe la nouvelle version dans
`%LOCALAPPDATA%\Algosafe\programme` et redémarre. Il cherche ce dossier à côté de son premier dossier relié ; s'il n'y en a
pas là, il prend celui placé à côté des réglages du parc (0.52.1).

### Licence (facultative)

Algosafe pour Windows est complet et gratuit sans licence. Une licence, signée par l'éditeur avec sa clé de sécurité
(fichier `*.algosafe-licence`, vérifié hors ligne), affiche seulement « Enregistré : <titulaire> » dans Réglages >
Général ; sans licence, « Non enregistré » et rien n'est bloqué. La même licence, si elle couvre Android, permet d'écrire
depuis l'application Android. Pour tout l'établissement, posez le fichier à la racine du partage ou à côté de la liste
des services ; sur un seul poste : « Ajouter une licence… » ou `algosafe licence installer <fichier>`. Le nombre de
postes compte : chaque poste dépose déjà une fiche de présence anonyme (`.algosafe-postes`) ; un poste qui trouve une
place libre est admis et le reste (même au renouvellement de la licence) ; un nouveau poste au-delà du nombre prévu passe
en lecture seule dans tous les dossiers. Une place se libère après 90 jours sans fiche. Le compte est approximatif (une
personne sur deux postes compte deux fois). Vérification : `algosafe licence verifier <fichier>`.

Propagation (0.35.0) : « Ajouter une licence… » propose de la déposer sur le partage (dossier des réglages du parc, sinon
de la liste des services, sinon dossier parent du partage) : tous les postes qui suivent ce partage la trouvent seuls,
et chacun en garde une copie locale pour la reconnaître aussi hors réseau. Réglages > Général > Licence détaille ses
autorisations et la clé de l'éditeur qui l'a signée.

Pour qu'on ne puisse pas lever le blocage en retirant le fichier de licence, l'installateur peut **exiger la licence**
dans les réglages du parc (Gérer le parc > Général > « Licence exigée », ou `algosafe parc licence --titulaire <nom>`) :
un poste du parc sans licence valide de ce titulaire passe en lecture seule. Ce réglage signé demande des agents 0.30.0
ou plus : un agent plus ancien refuserait la version du parc qui l'utilise. Le dernier blocage est gardé sur le poste
(il s'applique dès le démarrage, même partage injoignable).

Demande de licence (0.34.0) : Réglages > Général > Licence > « Demander une licence… » (ou la page « Licence » du site,
ou `algosafe licence demander`). Titulaire, statut (particulier, entreprise, organisme public, association), nombre de
postes et de téléphones, Windows et/ou Android, gratuite ou payante, message. Algosafe prépare un e-mail vers
support@algosafe.fr dans la messagerie de la personne (et le copie dans le presse-papiers) : rien n'est envoyé par
Algosafe. L'e-mail contient un bloc « DEMANDE DE LICENCE ALGOSAFE » que l'éditeur colle dans la section « Demandes »
de sa page de signature ; « Accepter » préremplit la licence à signer, qu'il renvoie par e-mail.

### Protection post-quantique (0.31.0, activée d'emblée depuis 0.46.0)

Pour des fichiers qui doivent rester confidentiels après 2030, l'ANSSI recommande d'ajouter aux algorithmes actuels un
algorithme post-quantique (approche hybride). Algosafe le fait quand l'installateur coche **Protection post-quantique**
dans les réglages du parc (`algosafe parc regler --post-quantique oui`). Vérifiez d'abord, dans la fenêtre du parc, que
tous les postes ont un agent 0.31.0 ou plus récent : un agent antérieur refuse ces réglages.

Depuis 0.46.0, un **parc neuf** est créé avec la protection post-quantique déjà activée. Pour un **parc créé avant**,
l'agent de l'installateur affiche une invitation avec un bouton **Activer maintenant** (qui signe aussitôt les réglages),
**Plus tard** (rappel dans 7 jours) ou **Ne plus demander**. Dans tous les cas, « Gérer le parc… » permet de la couper
(« Non ») ou de la laisser libre. Sur un poste qui ne suit **aucun parc** (0.47.0), elle est aussi activée par défaut ; la personne peut la couper dans
« Réglages… » > Organisation. Les personnes avec qui elle partage des dossiers doivent alors avoir un agent 0.31.0 ou plus.

Une fois la case cochée :

1. **Chaque compte du domaine** reçoit une clé post-quantique, gardée sur son poste ; l'agent affiche une seule fois un
   code papier de 48 chiffres qui la retrouve sur un autre poste. Sa fiche de l'annuaire porte la clé publique, signée.
2. **L'agent de chaque administrateur de dossier** renouvelle la clé du dossier dès qu'un membre a sa clé post-quantique
   (au plus tard dans l'heure), puis rechiffre les fichiers existants, 256 Mo par passage. Rien à faire à la main.
3. **Chaque détenteur d'une clé de récupération** la passe en post-quantique, sur un poste de confiance, sans changer de
   code papier : `algosafe recuperation post-quantique --prive <cle>.prive.json`. Il recopie ensuite le nouveau
   `.prive.json` partout où l'ancien était gardé. Le responsable des services note la nouvelle clé publique dans la liste
   (`algosafe services cadre` ou `services pole-responsable`, même personne ; l'empreinte change, vérifiez-la de vive
   voix) ; les agents des administrateurs renouvellent alors la clé des dossiers concernés. Même chose pour la clé de
   dernier recours (`services dernier-recours`). Un dossier personnel passe en post-quantique avec « Nouveau code
   personnel ».
4. Les **nouvelles identités sans domaine** et les nouvelles clés de signature sont hybrides ; leurs fichiers sont
   écrits au format `.sec` 2. Les anciens fichiers restent lisibles.

Limites actuelles : les identités sans domaine et les clés de signature déjà créées restent classiques (ECDSA et ECDH
P-256) ; les protections par puce TPM ou clé de sécurité, les avis de récupération (RSA-PSS) et les signatures de
publication et de licence (ES256) aussi. Ces algorithmes restent conformes au guide de l'ANSSI ; leur remplacement est
prévu dans une version suivante.

### Désinstaller

Paramètres Windows › Applications › Applications installées › **Algosafe** › Désinstaller, ou menu de l'icône
« Désinstaller Algosafe… ». Par script : `algosafe-agent desinstaller`. L'agent et son lancement à l'ouverture de
session sont retirés ; l'identité, les clés, le dossier local et le partage ne sont pas touchés (une réinstallation
retrouve tout).

## 7. Vérifications après déploiement

- `algosafe-agent diagnostic` (agent arrêté) ouvre chaque dossier, synchronise une fois et affiche le détail.
- `algosafe lister \\serveur\partage\Comptabilite` affiche les noms réels ; dans l'Explorateur du serveur,
  on ne voit que des `<UUID>.sec`.
- `algosafe dossier en-clair \\serveur\partage\Comptabilite` liste les fichiers déposés en clair par erreur.
- Le journal de l'agent est dans `%LOCALAPPDATA%\Algosafe\agent.log`.

## Que faire si…

| Situation | Réponse |
| --- | --- |
| Un utilisateur a perdu l'accès (compte recréé, autre SID) | un administrateur du dossier le retire puis l'ajoute avec son nouveau compte |
| Fichiers à récupérer sans l'utilisateur | « Services et responsables… », « Récupérer des fichiers… » (ou `algosafe dechiffrer … --recuperation <clé>.prive.json --motif "…"`) : un avis est déposé pour les administrateurs |
| Dossier vidé ou abîmé sur le serveur | l'agent garde les copies du poste (« Suppressions suspectes ») ; restaurer depuis les disques USB : « Réglages… », « Sauvegarde », « Restaurer depuis une sauvegarde… » (ou `algosafe sauvegarde restaurer`) |
| Responsable de service remplacé | le responsable des services lance `algosafe services cadre …` ; un administrateur de chaque dossier confirme les nouvelles clés (menu « Clés de récupération à confirmer… »), puis son agent ré-emballe |
| Clé du responsable des services perdue | deux responsables de service signent ensemble `algosafe services pole …` |
