# Développements futurs

Idées validées en principe mais pas encore développées. Chacune sera proposée en détail avant d'être faite.

## Partenariat entre deux listes des services

Aujourd'hui, deux organisations partagent des dossiers grâce à une liste du groupement distincte (voir le guide,
« Partages communs entre deux organisations »). Plus tard : un partenariat signé par les deux responsables des
services, chacun reconnaissant la liste de l'autre (empreinte), pour qu'un dossier commun soit rattaché à un service
de chaque organisation et récupérable par les responsables des deux côtés, sans troisième liste.

- Changement de format de la liste des services (les agents antérieurs refuseront une liste qui l'utilise).
- À décider : retrait du partenariat par l'un des deux seul, sort des dossiers communs après retrait, affichage dans
  l'arborescence des rôles.

## Application iPhone

L'application téléphone est développée d'abord pour Android (.NET MAUI, autonome : identité propre, WebDAV puis SMB,
lecture puis écriture). La version iPhone est mise
de côté à cause du coût du compte Apple Developer (99 $ par an) ; le même code MAUI pourra la produire plus tard.

## Accès direct à Google Drive, OneDrive et Proton Drive

Les stockages en ligne passent d'abord par l'application de chaque fournisseur, puis par WebDAV (kDrive, Nextcloud,
NAS). Plus tard, sur demande : accès direct par les API Google Drive et Microsoft Graph, et Proton Drive quand son SDK
sera ouvert aux applications tierces (préversion non prise en charge pour les tiers en janvier 2026). iCloud Drive n'a
pas d'API publique : il reste accessible seulement par son application. Ces API prendraient place derrière
`IRemoteStore` (0.27.0), comme WebDAV.

## Copie WebDAV partielle

En 0.27.0, un stockage WebDAV utilisé sans application est recopié en entier (fichiers chiffrés) sur l'appareil. Plus
tard : ne recopier que les dossiers dont on est membre, et télécharger les fichiers à l'ouverture.

## Application Android : diffusion

En 0.29.0, l'APK d'essai produit par la CI est signé avec une clé de débogage (installation à la main). Pour une
diffusion (Play Store, F-Droid ou téléchargement direct), une clé de signature Android de l'éditeur sera nécessaire,
gardée hors de la CI comme la clé de publication.
