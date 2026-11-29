
# Signaler une faille de sécurité

*[English below](#reporting-a-security-vulnerability)*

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

---

# Reporting a security vulnerability

Algosafe protects sensitive files: please **do not open a public issue** for a vulnerability.

Use GitHub's private reporting: **Security** tab, **Report a vulnerability** button. Describe the
affected version, the steps to reproduce and the effect observed (reading a file without being a member,
signature bypassed, a file name leaked…). Never send real files, PC names, accounts
or SIDs: dummy files are enough.

You will get a first answer within 7 days. A fix is published as soon as possible, then the vulnerability is
described in the release notes.

## Supported versions

Only the latest published version receives security fixes.

## In scope

- the format of `.sec` files, the access list and its signed journal;
- recovery keys and recovery notices;
- the agent (Cloud Files, plaintext copies on the PC, backups, signed updates).

A person who already has administrator rights on the PC, or who is on the access list of a
folder, is not in the threat model: they can read that folder's files.
