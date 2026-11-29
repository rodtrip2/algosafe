# Déployer Algosafe

Guide pour une première mise en place dans un service. Rien n'est installé sur le serveur et aucun droit
administrateur n'est nécessaire sur les postes : tout se fait dans la session de chaque utilisateur.

## 1. Prérequis

- Postes Windows 10 (1709 ou plus) ou Windows 11, membres du domaine.
- Domaine avec une clé racine KDS (utilisée par DPAPI-NG) ; contrôleurs de domaine Windows Server 2012 ou plus.
- Un partage réseau où les utilisateurs peuvent lire et écrire. Les droits NTFS restent utiles, mais une
  erreur de droits n'expose plus que des fichiers chiffrés aux noms masqués.
- `algosafe.exe` et `algosafe-agent.exe` : artefact `algosafe-win-x64` de la CI, ou version publiée et signée
  (section 6).

## 2. Organisation du partage

```
\\serveur\partage\
  .algosafe-annuaire\        clés de signature des utilisateurs (créé par « identite creer »)
  .algosafe-services\        liste des services, signée par le responsable des services
  algosafe\mises-a-jour\     versions signées de l'agent (facultatif, section 6)
  Comptabilite\               un dossier chiffré par service ou par équipe
  Personnel - Dupont\        dossiers personnels
```

## 3. Clés de récupération (une fois, hors ligne)

Chaque responsable de service, le responsable des services et la direction (clé de dernier recours) créent leur clé
sur leur propre poste :

```
algosafe recuperation creer --nom "Responsable des services" --sortie E:\cles
```

Le code papier de 48 chiffres s'affiche **une seule fois** : il est imprimé ou recopié, puis rangé sous clé.
Seul le fichier `.pub.json` circule ; le fichier `.prive.json` reste sur la clé USB du détenteur.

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

Dans la session de l'utilisateur, depuis le dossier où se trouvent les deux programmes :

```
algosafe-agent installer --services \\serveur\partage\.algosafe-services --empreinte <empreinte de la section 4>
```

L'agent est copié dans `%LOCALAPPDATA%\Algosafe\programme`, lancé à chaque ouverture de session, et la
liste des services est épinglée : un poste refusera ensuite une autre liste placée au même endroit.
Sans `--services`, la liste est épinglée à sa première ouverture (moins sûr).

Ensuite, par le menu de l'icône près de l'horloge :

1. « Mon empreinte… » crée la clé de signature de l'utilisateur et l'affiche.
2. Un administrateur de dossier l'ajoute par « Partager… » (compte du domaine + empreinte lue de vive voix).
3. L'utilisateur relie le dossier par « Ajouter un dossier existant… », ou crée le sien par « Créer un dossier sécurisé… ».

Sauvegarde quotidienne sur le disque USB personnel : `algosafe-agent sauvegarde E:\`.

Pour retirer l'agent : `algosafe-agent desinstaller`. L'identité, les clés, la liste des dossiers et le
partage sont conservés ; réinstaller retrouve tout.

## 6. Mises à jour signées (facultatif)

Sur le poste de l'éditeur uniquement (jamais dans la CI) :

```
algosafe publication cle --nom "Éditeur" --sortie E:\cle-publication
```

`publication.pub.json` est ajouté au dépôt dans `src/Algosafe.Agent/` avant la compilation ; les agents
compilés ensuite n'acceptent que les versions signées par cette clé :

```
algosafe publier \\serveur\partage\algosafe\mises-a-jour --version 0.3.0 --cle E:\cle-publication\publication.prive.json --notes "…" algosafe.exe algosafe-agent.exe
```

Chaque agent vérifie toutes les heures, installe la nouvelle version dans `%LOCALAPPDATA%\Algosafe\programme`
et redémarre. Une version plus ancienne que celle installée est toujours refusée.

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
| Fichiers à récupérer sans l'utilisateur | `algosafe dechiffrer … --recuperation <clé>.prive.json --motif "…"` : un avis est déposé pour les administrateurs |
| Dossier vidé ou abîmé sur le serveur | l'agent garde les copies du poste (« Suppressions suspectes ») ; restaurer avec `algosafe sauvegarde restaurer` depuis les disques USB |
| Responsable de service remplacé | le responsable des services lance `algosafe services cadre …` ; les agents des administrateurs ré-emballent les dossiers du service |
| Clé du responsable des services perdue | deux responsables de service signent ensemble `algosafe services pole …` |
