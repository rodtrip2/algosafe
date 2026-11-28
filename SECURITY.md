# Signaler une faille de sécurité

Algosafe protège des fichiers sensibles : merci de **ne pas ouvrir de ticket public** pour une faille.

Utilisez le signalement privé de GitHub : onglet **Security**, bouton **Report a vulnerability**. Décrivez la
version concernée, les étapes pour reproduire et l'effet constaté (lecture d'un fichier sans être membre,
signature contournée, fuite d'un nom de fichier…). N'envoyez jamais de vrais fichiers, noms de postes, comptes
ou SID : des fichiers fictifs suffisent.

Vous recevrez une première réponse sous 7 jours. Une correction est publiée dès que possible, puis la faille est
décrite dans les notes de version.

## Versions suivies

Seule la dernière version publiée reçoit des corrections de sécurité.

## Ce qui est dans le périmètre

- le format des fichiers `.sec`, la liste d'accès et son journal signé ;
- les clés de récupération et les avis de récupération ;
- l'agent (Cloud Files, copies en clair sur le poste, sauvegardes, mises à jour signées).

Une personne qui a déjà les droits d'administrateur sur le poste, ou qui fait partie de la liste d'accès d'un
dossier, n'est pas dans le modèle de menace : elle peut lire les fichiers de ce dossier.
