# <img src="assets/algosafe.svg" width="40" height="40" alt=""> Algosafe

*[Version française](README.md)*

Transparent encryption of shared folders on Windows, with no server and no administrator rights.
Each file is encrypted on the PC before it reaches the network share: a permissions mistake on the
share only exposes unreadable files with hidden names.

This repository contains:

- the **core**: file format, access list, recovery keys;
- the `algosafe` command-line tool (creating folders, managing members, tests);
- the **agent** `algosafe-agent`: each encrypted folder on the share appears in
  `%USERPROFILE%\Algosafe\<name>`, as with OneDrive. Files there are placeholders
  (name, size, date); their content is decrypted only when opened, then erased from the disk one hour
  after last use. Changes go back to the share encrypted.

The "share" can be a network folder (server, NAS), cloud storage (kDrive, Google Drive, OneDrive, Nextcloud…) or a
WebDAV server. An Android app, in a separate repository, is being tested.

The agent and the tool follow the Windows display language (French or English). To force one, set
`ALGOSAFE_LANGUE=fr` or `en`, or choose it in the agent's "Settings…". Command and option names stay in
French in both languages.

Overview and download: [algosafe.fr](https://algosafe.fr/en/).

Step-by-step deployment (recovery keys, department list, installing the PCs):
[docs/INSTALLATION.en.md](docs/INSTALLATION.en.md).

Guide for users, folder administrators and managers (including the recovery procedure):
[docs/USER-GUIDE.md](docs/USER-GUIDE.md).

## What's new (0.18 to 0.36)

- **Recovery YubiKey** (0.36): a recovery key (managers, last resort) or a personal folder's personal code also opens
  with a FIDO2 YubiKey (PIN and touch), in addition to the paper code, which stays the fallback. "My keys…" > "Recovery
  YubiKey…", or `algosafe recuperation cle-de-securite`. Nothing changes in the folders.
- **Hybrid post-quantum encryption** (0.31): "Post-quantum protection" box in the fleet settings, on from the
  start in fleets created since 0.46.0 (the installer of an older fleet is invited to turn it on in one click; it can still be
  turned off), and on by default on PCs without a fleet since 0.47.0 (box in "Settings…").
  ECDH P-384 + ML-KEM-1024 key exchange, ECDSA P-384 + ML-DSA-87 signatures, following the ANSSI guide (March 2026).
  A folder administrator's agent moves folders to post-quantum on its own; older files stay readable. See
  [Principles](#principles) and the [installation guide](docs/INSTALLATION.en.md).
- **Versions signed with the publisher's security key** (0.16, keys pinned since 0.33): each version is signed with a
  YubiKey (WebAuthn). Two keys, main and backup, are pinned in the agent, which installs no update without that
  signature. See [Signed updates](#signed-updates).
- **Several accounts and several PCs** (0.32): "Recover my folders and settings…" links, on a new PC, the folders of the
  other PCs and brings back the preferences; optional installation for all accounts of a PC; the same person signed in
  on two PCs is warned when opening a file already open on the other one. See
  [Several accounts and several PCs](#several-accounts-and-several-pcs).
- **Licences** (0.29 to 0.35): Algosafe for Windows stays complete and free without a licence. A licence signed by the
  publisher is requested from Settings > General > Licence, shows the details of what it allows and spreads to every PC
  through the share. See [Licences](#licences).
- **Android app** (being tested) and **cloud storage** (0.25 to 0.28): remote invitations by file and one-time code,
  folders in cloud storage or over WebDAV, direct SMB access for the phone. See
  [Invitations, cloud storage and Android](#invitations-cloud-storage-and-android).
- **Off-domain mode** and the **installer role** with **fleet settings**: see
  [Without an Active Directory domain](#without-an-active-directory-domain) and
  [Installer and fleet settings](#installer-and-fleet-settings).
- Also: removing encryption from a folder (0.18); share folder that shows only the files, with an "Encrypted by
  Algosafe" notice (0.19); progress bars for long operations (0.19); department list and roles kept, settings reset and
  "My keys…" window (0.20 to 0.22); organization name signed in the department list (0.23); organization limited to
  its own domain accounts (0.24).

Details of each version are on the [releases page](https://github.com/rodtrip2/algosafe/releases).

## Principles

| Item | Choice |
| --- | --- |
| Content | AES-256-GCM in 64 KiB blocks, a fresh key (FEK) every time the file is saved, every block authenticated (no modification, no truncation) |
| Name on the share | `<UUID>.sec`; the real name, size and date are encrypted in the header (name padded to 256 bytes) |
| Folder key | one envelope per member: DPAPI-NG (`SID=…`, the domain's KDS root key) for a domain account — an OR descriptor is limited to 8 SIDs, hence this choice — or ephemeral ECDH P-256 + HKDF-SHA256 + AES-256-GCM for a person without a domain |
| No-domain identity | ECDSA P-256 signing key + signed ECDH P-256 exchange key; identifier `K-` + fingerprint of the signing key; private keys on the PC (Windows account, TPM chip or security key); backup copy in the directory, encrypted with a 48-digit paper code (Argon2id) |
| Key versions | removing a member creates a new version; each version encrypts the previous one (chain), only the latest carries the envelopes |
| Roles | owner, co-administrator, editor, reader. A co-administrator cannot remove the owner; the owner can transfer ownership |
| Integrity | every file version is signed by its author (ECDSA P-256, or ECDSA P-384 + ML-DSA-87 for an author with a post-quantum key, `.sec` format 2) and carries a signed version number, increased at every save: a PC refuses a version older than the latest it has received (old version put back on the share); every change to the access list is signed by an administrator and chained to the previous one |
| Signing key | on the share, protected by DPAPI-NG for the user's account only (follows the user from one PC to another) |
| Recovery | RSA-OAEP 3072 envelopes; private key encrypted with a 48-digit paper code (Argon2id), and optionally (0.36.0) also by one or more FIDO2 YubiKeys (hmac-secret / PRF secret, PIN + touch, HKDF-SHA256 then AES-256-GCM); the paper code stays valid |
| Post-quantum (0.31.0, fleet setting "Post-quantum protection", on from the start in fleets created since 0.46.0) | hybrid keys following the ANSSI guide (March 2026): ECDH P-384 + ML-KEM-1024 exchange combined with HKDF-SHA384, ECDSA P-384 + ML-DSA-87 signature, SHA-384 fingerprints. Domain account: hybrid envelope around the DPAPI-NG envelope (it takes the account **and** its post-quantum key, kept on the PC, backed up by a paper code). New no-domain identities and recovery keys become hybrid; files by a hybrid author use `.sec` format 2. Migration: an administrator's agent renews the folder key as soon as a member has a post-quantum key, then re-encrypts existing files; a recovery key is upgraded without changing its code (`algosafe recuperation post-quantique`). Old files stay readable |

## Layout of a folder on the share

```
Accounting\
  .algosafe\journal\000001.json     access list, version 1 (signed by the owner)
  .algosafe\journal\000002.json     each change adds a signed entry
  0b6f…e1.sec                        encrypted files
  5c21…9a\                           subfolder (same access list)
    .algosafe-dossier                its real name, encrypted and signed
    77d0…4f.sec
.algosafe-annuaire\S-1-5-21-….json  users' signing keys
```

## Projects

- `src/Algosafe.Core`: library (`.sec` format, key journal, DPAPI-NG, recovery).
- `src/Algosafe.Cli`: the `algosafe` tool, to try everything on a real share.
- `src/Algosafe.Agent`: the agent (Cloud Files API, tray icon, windows).
- `src/Algosafe.Remote.Smb`: direct access to an SMB 2/3 share without Windows (for the Android app).
- `tests/Algosafe.Tests`: automated tests (DPAPI-NG is simulated there).
- `essais/`: Windows test scripts (full test, off-domain with two accounts, post-quantum).
- `outils/page-signature/`: the publisher's web page to sign versions and licences with their security key.

## Build and test

You need the .NET 10 SDK.

```
dotnet test
dotnet run --project src/Algosafe.Cli
```

The GitHub CI also produces a self-contained `algosafe.exe` (Actions tab, `algosafe-win-x64` artifact),
usable on a PC without installing anything.

## Trying it on a domain

On a domain PC, with an ordinary session, with `D:\test` standing in for the share:

```
algosafe recuperation creer --nom "Department manager" --sortie D:\keys
algosafe identite creer --annuaire D:\test\.algosafe-annuaire
algosafe dossier creer D:\test\Accounts --recuperation "D:\keys\Department manager.pub.json" --service Accounting
algosafe chiffrer D:\test\Accounts C:\Users\me\Documents\test.txt
algosafe lister D:\test\Accounts
algosafe dechiffrer D:\test\Accounts test.txt --sortie D:\out
```

A second account creates its identity, then the owner adds it with
`algosafe dossier ajouter D:\test\Accounts --sid S-1-5-21-… --role lecteur` (`lecteur` = reader,
`redacteur` = editor, `coadmin` = co-administrator).

Outside Windows, the `--simulation <SID>` option replaces DPAPI-NG with an **insecure simulation**
(keys stored unencrypted), for tests only.

## Without an Active Directory domain

On a PC outside a domain (individual, non-profit, small organization), each person has an **Algosafe identity**:
on first launch, the agent creates it (name, then a paper code shown only once) or recovers it on a new PC
with that code. The identity is published in the share's directory; a folder administrator adds the person with
"Share…", checking their fingerprint out loud, as for a domain account. The same folder can mix
domain accounts and people without a domain.

```
algosafe identite sans-domaine creer --nom "Alice Martin" --annuaire D:\test\.algosafe-annuaire
algosafe identite sans-domaine restaurer --annuaire D:\test\.algosafe-annuaire --id K-…   (asks for the paper code)
algosafe identite sans-domaine protection tpm | cle-de-securite | compte-windows
algosafe dossier ajouter D:\test\Accounts --sid K-… --role lecteur --empreinte <read by the person>
```

The private keys stay on the PC (`%LOCALAPPDATA%\Algosafe\identite-sans-domaine.json`), protected by the Windows
account by default, or by the TPM chip, or by a security key (YubiKey in PIV mode: ECC P-256 key and certificate in
slot 9d, PIN requested by Windows). Since 0.45.0, the TPM and elliptic-curve certificates protect the keys with an
ECDH exchange; an old TPM protection (RSA OAEP-SHA1) is modernized automatically, an RSA security key moves to
OAEP-SHA256 from "Protect my identity…". The "share" can be a network folder (NAS, a PC sharing a
folder) or any folder common to the people involved.

Test with two local Windows accounts: `essais/essai-sans-domaine.ps1` (steps 1 to 6, one account at a time).
`essai-global.ps1 -HorsDomaine` runs the full test with the current account's no-domain identity.

## Departments and managers

The department list is in `.algosafe-services` next to the folders (one version per file, chained
and signed). The first departments manager, designated by the person deploying, creates it in their session
(`algosafe services creer`). Then:

| Who | Can |
| --- | --- |
| Departments manager | add a department, change a department manager, manage members, change the last-resort key, hand over their role |
| Department manager | add or remove members of their department |
| Two department managers together | replace a departments manager who lost their key (and nothing else) |

Designating a manager requires the fingerprint of their signing key (`--empreinte`, checked out loud):
a key substituted in the directory is refused. Being a member of a department gives no access: it only
chooses the default department of a new folder.

`algosafe dossier creer <folder> [--service X]` takes the recovery keys from the list: the department's
manager, the departments manager and the last-resort key. When the list changes, the agent of a
folder administrator re-wraps once they confirm it (menu "Recovery keys to confirm…", since 0.44.2; new key version, so that the old recovery key does not open
files written afterwards); `algosafe dossier service <folder>` does the same by hand, and `--service Y`
moves the folder to another department (owner only). The folder's journal refuses recovery keys that do not
match the list.

The agent also reopens a folder whose access list was changed by another PC, without restarting.

## Personal folder

`algosafe dossier creer <folder> --personnel` creates a folder that belongs to no department, recoverable with
a **personal paper code** shown only once (its private key, useless without the code, is stored
in the folder's `.algosafe`), and with the department list's last-resort key if there is one.
Recovery: `algosafe dechiffrer <folder> <file> --recuperation personnelle --sortie …` (a notice
is left, as for any recovery key). `algosafe dossier code-personnel <folder>` replaces the
code (owner only; the old one does not open files written afterwards). The owner's agent
adds or replaces the last-resort key when the department list changes. A personal folder cannot
be attached to a department.

## Files dropped unencrypted on the share

A file dropped directly on the share (without going through Algosafe) can be read by anyone with
rights on the server. The agent detects it (every 10 minutes) and warns the members; an editor
encrypts it in place and removes the unencrypted copy from the folder menu, "Unencrypted files on the
share". From the command line: `algosafe dossier en-clair <folder> [--chiffrer oui]`.

Never taken for unencrypted files (0.50.1): another Algosafe folder stored inside (it keeps its place and its own
access list) and the technical folders put beside it (`.algosafe-annuaire`, `.algosafe-services`, `.algosafe-parc`,
`.algosafe-postes`). Up to 0.50.0, encrypting a folder that contained another one encrypted that one's files a second
time and made it unreachable; nothing was lost. The enclosing folder's menu then offers "Put back "X"": the files are put
back as they were in their place on the share, then their copy goes to the enclosing folder's recycle bin. From the
command line: `algosafe dossier remettre <folder> [--oui]`.

## Notice of recovery key use

`algosafe dechiffrer … --recuperation <x.prive.json> [--motif "…"]` leaves, **before** decrypting,
a notice in the folder's `.algosafe\avis`: key used, date, PC, account, file, reason. The notice is
signed by the recovery key itself (RSA-PSS): nobody can forge one in the name of a key
without its code. If the folder is unreachable, the notice waits in `%LOCALAPPDATA%\Algosafe\avis-en-attente`
and is sent the next time the tool or the agent is used.

A folder administrator's agent shows a window for each new notice (and an alert if a
notice is forged or unreadable); the list stays in the folder menu, "Recovery notices".
From the command line: `algosafe dossier avis <folder>`.

## Agent in File Explorer

```
algosafe-agent ajouter "\\server\share\Accounts"      links an Algosafe folder (once)
algosafe-agent                                         starts the agent (icon next to the clock)
algosafe-agent liste | retirer <name>
algosafe-agent hors-ligne <name> oui|non [--jours 7|14|30|illimite]
                                                       folder available offline (also in the icon menu)
algosafe-agent diagnostic                              agent stopped: opens each folder, syncs once, shows the details
```

Icon menu: "Add an existing folder…" (a folder you are a member of) and "Create a secure
folder…" (location on the share, name, department folder with the department chosen from the list,
or personal folder whose paper code is shown only once). The folder is linked at once, without
restarting the agent; "Remove from this computer…" detaches it (the files on the share are not touched).

For each folder: "Share…" (administrators; "Folder members…" for
others) shows the members, their roles and their key fingerprints, and lets you add a
person (domain account + the fingerprint they read out loud), change a role, remove
someone (new key version) and transfer ownership. A reader or an editor can have
**temporary access** ("Temporary access" when adding, or "End date…"; from the command line
`--jusqu-au YYYY-MM-DD` and `algosafe dossier fin-acces`): the date is signed in the access list, an
administrator's agent removes the person the next day (then re-encrypts the files), and the person is warned 3 days before.
"My fingerprint…" shows
the fingerprint of your signing key, and creates it if you do not have one yet.

Double-clicking the downloaded `algosafe-agent.exe` opens the installation wizard (local folder of your choice,
no-domain mode allowed or not, optional department list); "Settings…" in the icon menu changes them later.
`algosafe-agent installer [--services <list> --empreinte <hex>] [--dossier-local <path>] [--sans-domaine non] [--demarrage-auto non] [--bureau oui]`, for
scripted deployment, copies the agent to
`%LOCALAPPDATA%\Algosafe\programme` (where signed updates are applied), starts it at each
sign-in (unless `--demarrage-auto non`), adds it to the Start menu and can pin the department list; `desinstaller` (or Windows "Installed apps") removes it without touching
the identity, the keys or the share. `ajouter` also registers the agent at session start (`HKCU\...\Run` key, no
administrator rights). The log is in `%LOCALAPPDATA%\Algosafe\agent.log`. Menu "Create a diagnostic report"
(or `algosafe-agent rapport`): a zip on the Desktop with the version, the state of the folders and the end of the
log, in which file and folder names, paths, server, PC, user, SIDs and codes are
masked; no content and no key.

Sync rules (`src/Algosafe.Core/Sync/SyncEngine.cs`):

| Situation | Result |
| --- | --- |
| File modified on the PC | sent back encrypted, same identifier; the old version goes to `.algosafe\versions` (10 kept). Folder menu "Previous versions of a file…" (or `algosafe versions lister/restaurer`): an editor restores a version, the one it replaces stays in the history |
| Modified on the PC **and** elsewhere | the share's version keeps the name; yours is saved as "name (conflit User date).ext". Folder menu "Conflicts to resolve": keep both, keep yours (it replaces the file, same identifier) or keep the share's (the copy goes to the recycle bin) |
| Deleted on the PC | moved to the share's `.algosafe\corbeille`, with its original location and who deleted it. Folder menu "Folder recycle bin…" (or `algosafe corbeille lister/restaurer`): an editor puts it back ("name (restored)" if the name is taken). An administrator's agent empties the recycle bin after 90 days |
| File open | neither sent nor replaced while it is open |
| File open on another PC | that PC's agent leaves a signed marker (file identifier and SID, never the name) in `.algosafe\ouverts`, renewed while it stays open (valid 10 min); the other PCs warn when opening ("already open by DOMAIN\name since 9:12") and if both opened it at the same time. Folder menu "Open on other PCs" |
| Activity log | every creation, modification, opening, move, deletion and restore is recorded in `.algosafe\activite` (one small file per event, encrypted with the folder key and signed by its author; kept 13 months, re-encrypted after a removal). Folder menu "Folder activity…" (administrators) or `algosafe dossier activite <folder> [--jours 30]`. A reader without NTFS write rights on the share does not leave their openings there |
| Interrupted operation | a PC turned off or crashed in the middle of an upload leaves an encrypted temporary file in `.algosafe\tmp` (or a stale "open" marker). An administrator's agent deletes, once a day, those that have not changed for 24 h |
| Doubt about the share's integrity (permissions changed, server restore, ransomware) | Folder menu "Check folder integrity" or `algosafe dossier verifier <folder>`: rereads the whole folder without changing anything and checks every signature down to the last byte: key journal, files and subfolders (location included), versions, recycle bin, activity log. Exit code 1 if there is a problem |
| Temporary files (`~$…`, `.tmp`) | ignored |
| Reader only | read-only files, no change sent; on the share, an administrator's agent also sets an NTFS deny on write and delete for each reader (if it is allowed to change the folder's permissions), removed when the reader becomes an editor |
| Version refused on the share (signed by a reader, file or subfolder altered) | not taken as a deletion: the previous version stays on the PC, the user is warned |
| Many items gone from the share without going through Algosafe's recycle bin (at least 3, and at least 10 or 20% of the folder) | safeguard: nothing is erased from the PC; menu "Suspicious deletions (N)" to confirm or keep |
| Many items gone from the PC at once (deleted by mistake, reinstall; same thresholds) | safeguard: nothing is deleted from the share; menu "Deletions on this PC (N)" to put them back or confirm |
| Many files changed on the PC at once (at least 10 and 20% of the folder, or 50; ransomware?) | safeguard: nothing is sent; menu "Pending changes (N)"; "Put the folder back to a date…" for the whole folder |
| Reader whose modified file changes or disappears on the share | their version is kept on their PC only, as "name (conflit …)" |
| Subfolder created, renamed, moved | applied on the share; only its name and signed location are rewritten, no file re-encrypted |
| File or subfolder moved by hand on the share (outside Algosafe) | refused: its location is not the one signed by its author; the PC's copy is kept |
| Subfolder deleted | moved with its content to `.algosafe\corbeille`; deleted elsewhere while you had modified it, it is recreated with your changes |
| Same subfolder renamed on both sides | the share's name wins |
| Folder "available offline", file "Always keep on this device" | kept decrypted on the PC; without the share for 7 days (14, 30 or no limit, chosen in the folder menu), unmodified copies are erased |

## Paranoid mode (optional, per folder)

Folder menu "Paranoid mode (no plaintext copy on this PC)", or `algosafe-agent parano <local name> oui|non`.

- A file is decrypted only when opened and erased from the PC 2 minutes after it is closed (instead of one hour).
  "Always keep on this device" no longer has any effect.
- "Available offline" no longer keeps files unencrypted: the agent keeps an **encrypted copy** of the folder up to date
  (the `.sec` files as they are, the key journal and the subfolder headers, neither recycle bin nor versions) in
  `%LOCALAPPDATA%\Algosafe\copie-chiffree\<identifier>`. Without a network, a file opens from this copy, with the
  same checks (pinned journal, signatures, signed locations), then it is erased once closed.
- When the session is locked, when the PC goes to sleep and when the agent stops, closed plaintext copies are
  erased at once.
- Limits: an open file is unencrypted on the disk while it is in use (BitLocker is still recommended), and a
  modified file stays there until it is sent. The encrypted copy takes the size of the folder; it is erased when the
  mode or offline availability is turned off, when the folder is removed from the PC, and after the maximum duration
  without the share (7 days by default).

## Backup to a USB drive

```
algosafe-agent sauvegarde E:\                              daily backup as soon as the drive is plugged in
algosafe sauvegarde faire E:\ \\server\share\Accounts      snapshot by hand
algosafe sauvegarde lister E:\ F:\
algosafe sauvegarde restaurer E:\ F:\ --vers D:\restore [--dossier <UUID>] [--date 2026-11-20] [--code personnel]
```

The drive receives `Algosafe-sauvegardes\<folder>\objets` (deduplicated content: only what changed is
copied) and `instantanes\<date>.json` (the last of each of the last 14 days, then of each of the 8
previous weeks). **Ransomware safeguard**: if more than 20% of the files changed since
the previous snapshot, the backup stops and the agent warns; "Back up anyway" (or
`--forcer oui`) starts it again once the files are checked. Each backup leaves a trace in
the share's `.algosafe\sauvegardes`: an administrator's agent warns if nobody has backed up the
folder for 7 days. The files are already encrypted and copied with the
journal: the drive reveals neither names nor contents, and each person only backs up the folders they are a
member of. The restore combines the drives of several people, made on different dates: for
each folder, the most recent snapshot (or the most recent before `--date`); each file is
checked by its hash, then the restored folder's journal. The restored folder is encrypted: just
put it back on the share.

Personal folder: each object is also encrypted with a backup key wrapped for the personal code
and the user's account, **not** for the last-resort key (by design):
only the user or their code can reopen the copy. The agent reminds the user to plug in the drive after 3 days
without a backup.

## Invitations, cloud storage and Android

- **Remote invitation** (0.25): "Share…", "Invite by message" creates an `.algosafe-invitation` file to send by email
  and a code (5 groups of 5 characters) to give another way (text message, phone call). The person opens the
  invitation with the code and replies; a folder administrator's agent then adds them as an off-domain member. Valid
  7 days, once. No invitations in the department folders of an organization that accepts only its own domain accounts.
- **Cloud storage** (0.26): an Algosafe folder can sit in the folder synced by kDrive, Google Drive, OneDrive, iCloud
  Drive, Proton Drive, Nextcloud or Dropbox ("Online storage…" button). The provider sees only encrypted files. Its
  conflict copies become previous versions, and two simultaneous changes to the access list are merged automatically
  (a removal is always redone; an addition or a promotion is only reported, to redo with "Share").
- **WebDAV without an app** (0.27): kDrive, Nextcloud, ownCloud, pCloud, NAS… with an app password, protected by the
  Windows account. Algosafe keeps an encrypted copy on the PC and syncs it.
- **Android app** (being tested, separate repository): off-domain identity of its own (key protected by the Android
  keystore, paper code), WebDAV storage or SMB network share (`Algosafe.Remote.Smb`), opening invitations, reading and
  writing folders (encrypted and signed on the phone). Reading is always possible; writing needs a licence that covers
  Android or a yearly Google Play subscription.

## Several accounts and several PCs

- **Several Windows accounts on one PC**: each account installs Algosafe in its profile. Two accounts cannot choose the
  same local folder (0.32). Optional, by an administrator: `algosafe-agent installer --tous-les-comptes` copies the
  program to `%ProgramFiles%\Algosafe`; each account then gets Algosafe at its next sign-in, with the administrator's
  options, and keeps its own settings and updates.
- **One account on several PCs**: access to folders follows the account (domain: nothing to do; off-domain: paper
  code once per PC). Each PC saves its linked folders and preferences in the directory (`<SID>.reglages`, encrypted for
  the person only and signed with their key). On a new PC, "Recover my folders and settings…" offers them. "Open" marks
  carry an anonymous PC tag: the same person with a file open on two PCs is warned.

## Licences

Algosafe for Windows is complete and free without a licence. A licence (`*.algosafe-licence` file) is signed by the
publisher with their security key and checked offline: free or paid, number of PCs, end date, apps covered (Windows,
Android).

- **Request** (0.34): Settings > General > Licence > "Request a licence…", the site's "Licence" page or
  `algosafe licence demander`. Algosafe prepares an email in the person's mail app: Algosafe sends nothing itself.
- **Display** (0.35): Settings > General > Licence shows the holder, the details of what it allows and the publisher
  key that signed it.
- **Spreading** (0.35): "Add a licence…" offers to put it on the share; every PC that follows the share finds it on its
  own and keeps a local copy for offline use.
- **Number of PCs**: beyond the planned number, a new PC becomes read-only. The installer can also require the licence
  in the fleet settings (0.30): a PC without a valid licence then becomes read-only.

## Signed updates

Two sources, both signed before they reach the agents:

- **GitHub versions approved by an installer.** The CI attaches `manifeste.json` (size and SHA-256 of the executables) to
  each published version. An installer's agent (see below) checks
  `api.github.com/repos/rodtrip2/algosafe/releases/latest` once a day, announces the new version, and, if the installer
  approves it, downloads it, checks the hashes, signs the manifest with their own signing key and puts it in
  `algosafe\mises-a-jour`. Without fleet settings, each person approves for their own PC only.

**Publisher signature with their security key (YubiKey).** The publisher's security keys (a main one and a backup)
are pinned in the agent at compile time (`src/Algosafe.Agent/editeur-webauthn.json`), since version 0.33.0. A GitHub
version is announced only if it carries `signature-editeur.json`, and the agents on the share install
a version approved by an installer only if the CI manifest (`manifeste-ci.json`) and that signature are next to it. A
stolen GitHub account or a compromised CI action is therefore no longer enough.

After each release, once the CI has finished, the publisher opens the signing page
(`https://signature.ricart-hamon.com`, code in `outils/page-signature/`) from their phone or any computer, picks the
version, touches their YubiKey (NFC or USB) and enters its PIN. The WebAuthn signature covers the hash of the CI's
`manifeste.json`, byte for byte; the page has it attached to the version by the "Joindre la signature de l'éditeur"
workflow, which first checks it against the pinned keys. The agent checks the page origin, the site, the touch, the PIN
and the ECDSA P-256 signature. The private key never leaves the YubiKey.

Lost key: the remaining key signs a version whose `editeur-webauthn.json` removes the lost key (and adds a new one).
Both lost: agents can no longer update automatically; a version pinning new keys must be reinstalled. The CI actions
are pinned by commit hash and kept up to date by Dependabot.

Every hour (and from the menu "Check for updates"), the agent reads `derniere.json` in
`algosafe\mises-a-jour` next to the folders (`Updates` setting), checks that the signature comes from an installer of the
pinned fleet settings (and the publisher's, if their keys are pinned), refuses any version lower than or equal to the installed
version, copies the files to the PC while checking their hashes, installs them next to itself (the old
executable becomes `.ancien`) and restarts. An agent installed outside the user profile is not updated
automatically. The version number is in `Directory.Build.props`, to be increased before each release.

## Installer and fleet settings

`.algosafe-parc/NNNNNN.json`, next to the folders: chained versions (hash of the previous one), each signed by
an installer of the previous version (the first by the first installer). Content: installers (SID or
K- identity, signing key), settings imposed on the whole fleet (`offDomain`, `offlineAllowed`, `maxOfflineDays`,
`paranoid`, `autoUpdate`, `autoStart`; absent = left free; `personalFolders`, `sharedAccount`; `autoStart` is written only when imposed, and an agent older than 0.4.0 refuses a version that imposes it; likewise for `personalFolders` and `sharedAccount` before 0.5.0) and per-person exceptions. A PC follows them only if they were pinned
explicitly (fingerprint of the first version, given by the installer): never on first opening, since
their installers can have a program installed. Since 0.17.0, `people` (absent when empty) holds individual
settings, and each department of the department list may hold `memberSettings`: settings imposed on its members by
their managers (offline, duration, paranoid, personal folder, automatic start; the strictest wins between two
departments). Order of application, weakest to strongest: department managers, fleet, exceptions (groups), individual
settings, then the PC's Windows group policy. An agent older than 0.17.0 refuses a version that uses these fields. The agent applies the person's settings (exceptions
included) every hour and keeps them in `%LOCALAPPDATA%\Algosafe\parc.json` (also respected by `algosafe`).
The installer has no folder key.

```
algosafe parc creer --annuaire \\server\share\.algosafe-annuaire           fingerprint shown
algosafe parc epingler --empreinte <hex> --annuaire …                      on a PC (or installer --parc-empreinte)
algosafe parc regler --sans-domaine non --hors-ligne-max 14 --annuaire …   libre = stop imposing
algosafe parc exception "Night shift" --personnes S-1-5-…,K-… --hors-ligne-max 30 --annuaire …
algosafe parc personne --sid S-1-5-… --parano impose --annuaire …            individual settings (--retirer oui)
algosafe services reglages --nom Cardiology --sid S-1-5-… --hors-ligne non   settings imposed by a manager
algosafe parc installateur ajouter --sid <SID or K-…> --empreinte <hex read by the person> --annuaire …
algosafe parc afficher --annuaire …
algosafe parc postes --annuaire …                                          PCs and other fleets found
algosafe parc rattacher --vers <other .algosafe-parc> --empreinte <hex> --annuaire …   merge: this fleet joins the other
algosafe parc reprendre --depuis <attached fleet> --annuaire …             takes over its installers and exceptions
```

**Discovery and merging.** Each agent leaves an unsigned, nameless presence record in
`.algosafe-postes/<id>.json` on the shares it uses (version, fingerprint of the fleet followed, fleets seen; identifier =
truncated SHA-256 of the person and the PC), at most once every 20 hours; records older than 90 days are
ignored. A fleet can be attached to another one by a last signed version (`mergedInto`: location + full
fingerprint): the PCs that followed it then pin the other fleet after checking its fingerprint, and the attached
fleet no longer accepts versions.

**Uninstalling**: Windows "Installed apps" (Algosafe entry), menu "Uninstall Algosafe…" or
`algosafe-agent desinstaller`. Identity, keys and share are kept.

## Known limits of the prototype

- Replay of an old version: the signed version number is only checked by PCs that have already received a newer
  version of the file (a PC that discovers the folder accepts what it finds). Files written before this protection
  have no number: they get one at their next modification. Subfolders (name and location) have none.

- A removed member (or a manager whose recovery key is replaced) keeps the key of the old versions.
  An administrator's agent therefore re-encrypts afterwards, little by little (256 MB per pass), everything encrypted with
  these old keys: files, subfolder names, previous versions and recycle bin (or
  `algosafe dossier rechiffrer <folder>`). The content does not change: the other PCs recognize a re-encrypted
  file and have nothing to download. What they had copied or kept offline before their removal stays readable for
  them, and between the removal and the end of re-encryption the old files stay readable. If they drop a file encrypted with an old key
  version, the agents refuse it (new content written with an outdated key by someone who is no longer
  allowed to write) and report it in the log.
- The department list is pinned with its fingerprint (shown by `services creer`): at installation
  (`--services … --empreinte …`, or the setup wizard), or, in the agent's windows, at the first folder added or created
  next to it (the fingerprint is then asked for). The command-line tools and PCs installed earlier still pin it on
  first opening; "Settings…" lets you check the fingerprint afterwards. Without a department list next to the folders, a change
  of recovery keys is accepted if it is signed by an administrator and cites a version of the list;
  it is checked as soon as the list is available.
- A member's public key is read from the share's directory when they are added: the
  "Share" window requires the fingerprint read by the person (at least 16 characters, 32 to certify a person,
  add an installer or appoint a manager); from the command line,
  `--empreinte` is recommended.
- The recovery notice is a transparency measure: the official tool never decrypts without
  having left it (or queued it on the PC), but a modified tool could skip it, and an account
  allowed to write on the share could delete a notice before an administrator's agent
  has seen it. For a backup copy (USB drive), the notice is left in the copy itself. A recovery done offline on
  another copy of the folder (server copy, old backup) warns nobody: a copy of the folder is as sensitive as the
  recovery key, and the managers' written procedure (reason noted before any recovery) remains the safeguard.
- Domain administrators: DPAPI-NG relies on the domain's KDS root key. A domain administrator (or an attacker who has
  taken over that account) can derive the envelopes of every domain account and open every shared folder, without a
  recovery notice. Accepted risk: that account can already install software on the PCs or read the users' sessions.
  To be limited by protecting the domain's administration accounts. People without a domain (ECDH envelope, key
  protected by their local Windows account, the TPM or a security key) are not affected. With post-quantum
  protection, an account's DPAPI-NG envelope is itself encrypted for its post-quantum key, kept on its PC: the KDS
  root key is no longer enough.
- Post-quantum: even when the fleet requires it, the following remain classical for now: no-domain identities and
  signing keys created earlier (ECDSA and ECDH P-256), protection by TPM chip or security key (ECDH P-256 or RSA), recovery
  notices (RSA-PSS) and the signatures of releases and licences (ES256). These algorithms remain compliant with the
  ANSSI guide; their replacement is planned (see the [installation guide](docs/INSTALLATION.en.md)).
- Metadata readable on the share: names and content are encrypted, but anyone who can read the share can see the
  members' SIDs and roles, the folder's department, the labels of the recovery keys (often the managers' names), the
  "opened by" marks (file identifier, SID and time, never the name), and the number, size and dates of files and
  versions. The activity log itself is encrypted.
- Signed location: each file and each subfolder carries, encrypted and signed with its name, the identifier of the
  subfolder that contains it. An item moved by hand on the share (outside Algosafe) is refused: it does not appear
  elsewhere and is not taken as a deletion (the PC's copy is kept). A move made by Algosafe
  re-encrypts and re-signs the file as a stream, without creating a previous version. Files written before this protection
  have no location and stay accepted everywhere until their next modification.
- Network share: a file header is reread only if the file's size or dates changed, or if it was written less than 2 s ago (cache per
  open folder, cleared at each access list change); a pass without structure changes reads the
  share only once.
- Large files: upload, opening and backup are streamed (blocks of 64 KiB to 1 MiB). Renaming
  (the name is encrypted in the header), the choice after a conflict, restoring a version or an item from the
  recycle bin also re-encrypt as a stream (`SecureFolder.WriteFrom`): nothing is loaded into memory or written unencrypted, and
  the source's signature is checked before the result replaces anything.

## Licence

Algosafe is distributed under the [European Union Public Licence (EUPL) 1.2](LICENSE), whose text is equally
authentic in all the languages of the Union ([English version](https://eur-lex.europa.eu/legal-content/EN/TXT/?uri=CELEX:32017D0863)).
A modified and redistributed version, including as an online service, must stay under the EUPL or a
compatible licence. Security vulnerabilities are reported privately:
see [SECURITY.md](SECURITY.md).

## Code signing policy

The executables do not carry an Authenticode signature yet: a code signing certificate is planned. Windows SmartScreen
may therefore show a warning on first launch. Meanwhile:

- The executables `algosafe.exe` and `algosafe-agent.exe` are built only by this repository's GitHub CI,
  from the code published here. No binary built by hand is published.
- Each version is signed by the publisher with their security key (SHA-256 hashes of the CI's `manifeste.json`); the
  agents install an update only with that signature (see [Signed updates](#signed-updates)).
- Each published executable carries a GitHub build provenance attestation linking it to the commit, workflow and
  CI run that produced it: `gh attestation verify algosafe-agent.exe -R rodtrip2/algosafe`.
- Committers and reviewers: [rodtrip2](https://github.com/rodtrip2). Every change
  goes through a pull request reviewed and merged by the owner.
- Approvers: each version is signed by hand by [rodtrip2](https://github.com/rodtrip2).

## Privacy

Algosafe sends no data to any outside service. It reads and writes only in the shared folder
chosen by the organization, on the user's PC and on their backup drive. The one exception, read-only:
once a day, the agent of an installer (or of each person, when there is no installer) checks GitHub's public
releases page to announce new versions, without sending anything. A folder placed in cloud storage or on a WebDAV
server sends only already encrypted files there, to the provider the person chose. A licence request is an email
prepared in the person's mail app, which they send themselves. Diagnostic reports
are created on the Desktop, without file names or contents, and are not sent to anyone
automatically.

This program will not transfer any information to other networked systems unless specifically requested by
the user or the person installing or operating it.
