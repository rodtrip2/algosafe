# Deploying Algosafe

*[Version française](INSTALLATION.md)*

Guide for a first rollout in a department. Nothing is installed on the server and no administrator
rights are needed on the PCs: everything happens in each user's session.

Command and option names are in French (for example `creer` = create, `ajouter` = add, `--annuaire` =
directory, `--empreinte` = fingerprint, `--sortie` = output); the tool's messages follow the Windows language.

## 1. Requirements

- Windows 10 (1709 or later) or Windows 11 PCs.
- **With** an Active Directory **domain**: KDS root key (used by DPAPI-NG); Windows Server 2012 or later
  domain controllers. Domain accounts are recognized directly. Note: the KDS root key lets a domain administrator
  open the DPAPI-NG envelopes of every account, hence every folder, without a recovery notice (see the limits in the
  README); protect those accounts accordingly.
- **Without a domain**: nothing to prepare; each person creates their Algosafe identity the first time the agent starts
  (section 5a). Domain and no-domain people can be mixed in the same folder.
- A network share where users can read and write. NTFS permissions remain useful, but a
  permissions mistake now only exposes encrypted files with hidden names.
- `algosafe.exe` and `algosafe-agent.exe`: the CI's `algosafe-win-x64` artifact, or a published and signed version
  (section 6).

## 2. Layout of the share

```
\\server\share\
  .algosafe-annuaire\        users' signing keys (created by "identite creer")
  .algosafe-services\        department list, signed by the departments manager
  .algosafe-parc\            fleet settings, signed by an installer (optional, section 6)
  .algosafe-postes\          agents' presence records (approximate, nameless; section 6)
                             (the agent marks these four folders "hidden": nothing secret, but no need to see them)
  algosafe\mises-a-jour\     signed versions of the agent (optional, section 6)
  Accounting\                one encrypted folder per department or team
  Personal - Smith\          personal folders
```

### Recommended NTFS permissions

Signatures protect the content even when the share's permissions are too broad. These permissions further limit what
a malicious account can **erase, replace or block**. They are optional: for the server administrator to set, if they can.

**Opening the directory to everyone from Algosafe** (0.52.0): if these folders are in a location reserved for some
people, other people's PCs do not appear for the installer. "Manage the fleet…", "PCs and fleets",
**"Open the directory to everyone…"** lets every authenticated account read the `.algosafe-annuaire`, `.algosafe-postes`,
`.algosafe-parc` and `.algosafe-services` folders located beside the fleet settings, and add their own record to the first
two. Existing permissions are kept and encrypted folders do not change. You must own these folders (have created them) or
be allowed to change their permissions; otherwise Algosafe offers the `icacls` commands to send to the owner or the server
administrator. The **permissions of the share itself** (set on the server) cannot be changed by Algosafe. The
`algosafe\mises-a-jour` folder where the installer puts versions is opened too, read-only (0.52.1).

**Moving the directory and the fleet** (0.54.0, installer): "Manage the fleet…", "PCs and fleets",
**"Move the directory and the fleet…"**, then choose a network folder. Algosafe copies there the directory, the fleet
settings, the department list, the updates and the licence located beside the fleet, reads the copy back and compares it,
opens it to everyone, then leaves at the old place a pointer signed with your key. Each PC of the fleet follows it by itself,
within the hour or the next time it starts; encrypted folders do not move. If the copy fails, nothing changes.
Update all PCs to 0.54.0 first: an older version does not follow the pointer and keeps the old location, without the new
settings or updates. Nothing is deleted at the old place: keep it as long as "PCs and fleets" reports PCs that have not
switched, and create the installation USB drive again. A PC that does not follow this fleet keeps the old location. Someone
opening Algosafe for the first time on another PC must first have opened it once, after the move, on their usual PC.

| Location | Recommended permissions | Why |
|---|---|---|
| `.algosafe-annuaire\` | Users: read, and **create files** on this folder only; CREATOR OWNER: full control on files | Everyone drops their own record without being able to rewrite a colleague's. The agent already removes others' right to modify the record it creates, but only if it is allowed to change permissions. |
| `.algosafe-services\` | Write: departments manager and department managers (replacement proposal); read for everyone else | A list replaced by someone else is refused by the PCs, but it would block changes of recovery keys. |
| `.algosafe-parc\` | Write: installers only; read for everyone else | Same reason, for the settings and the updates. |
| `algosafe\mises-a-jour\` | Write: the people who approve updates (installer, otherwise managers); read for everyone else | A version dropped by someone else is refused (signature), but the folder could be emptied. |
| `<folder>\.algosafe\journal\` | Members: read, **create files**; deny "Delete" and "Write data" on existing files | A journal entry is never changed or erased. PCs already put back a deleted entry, but the deny avoids having to. The "Repair the key journal…" repair (diverged journal) moves entries: the server administrator then has to lift this deny for the time of the repair. |

The rest of a folder (`.sec`, subfolders, `.algosafe\versions`, `corbeille`, `ouverts`, `activite`, `tmp`) must stay
readable and writable for members who modify files. For readers, an administrator's agent sets a write deny by
itself when it can.

## 3. Recovery keys (once, offline)

Each department manager, the departments manager and management (last-resort key) create their key
on their own PC:

```
algosafe recuperation creer --nom "Departments manager" --sortie E:\keys
```

The 48-digit paper code is shown **only once**: it is printed or copied by hand, then locked away.
Only the `.pub.json` file is passed around; the `.prive.json` file stays on the holder's USB key.

Without the command line: Algosafe icon menu, "Departments and managers…", "Create my recovery key…".
The same window creates the department list (section 4), adds departments and appoints their managers.

## 4. Department list (departments manager designated by the person deploying)

In the departments manager's session:

```
algosafe identite creer --annuaire \\server\share\.algosafe-annuaire
algosafe services creer --annuaire \\server\share\.algosafe-annuaire --pole-recuperation "E:\keys\Departments manager.pub.json" --dernier-recours "E:\keys\Last resort.pub.json"
```

Write down the **fingerprint to pin** that is shown: it is used to install each PC (section 5). Then, for
each department, once the department manager has created their identity and read their fingerprint out loud
(`algosafe identite afficher`):

```
algosafe services ajouter --services \\server\share\.algosafe-services --nom Accounting --cadre S-1-5-21-… --empreinte <fingerprint read> --recuperation "E:\keys\Accounting manager.pub.json"
```

## 5. Installing each PC

In the user's session, **double-click `algosafe-agent.exe`** (downloaded or copied from the share).
The "Install Algosafe" wizard asks for:

- the **local folder** where the encrypted folders will appear (by default `%USERPROFILE%\Algosafe`, on an internal
  drive of the PC);
- whether **people without a domain** are allowed (box ticked by default; see 5a);
- optionally, the **department list** and its fingerprint (section 4);
- optionally, the **fleet settings** and their fingerprint, given by the installer (section 6).

The agent is copied to `%LOCALAPPDATA%\Algosafe\programme`, started, then run at each sign-in; the
department list is pinned: a PC will then refuse another list placed at the same location. Without a list, it
is pinned the first time it is opened (less safe). Double-clicking a newer version updates the agent;
on the same version, it simply opens the installed agent. The settings can then be found in the icon
menu, "Settings…".

Scripted deployment (no window):

```
algosafe-agent installer --services \\server\share\.algosafe-services --empreinte <fingerprint from section 4> ^
                         [--parc \\server\share\.algosafe-parc --parc-empreinte <fingerprint from section 6>] ^
                         [--dossier-local D:\Algosafe] [--sans-domaine non]
```

**Shortcut and automatic start**: installation adds "Algosafe" to the Start menu (and to the Desktop if the box is
ticked, or `--bureau oui` by script); uninstalling removes them. Starting at sign-in can be turned off in
"Settings…" (or `--demarrage-auto non` by script): the agent then starts only from its shortcut.
For a whole fleet: the "Start at sign-in" setting in "Manage the fleet…" (section 6, agents 0.4.0 or later),
or the DWORD value `DemarrageAuto` (0 or 1) in `HKLM\SOFTWARE\Policies\Algosafe`, which takes precedence.

**Turning off no-domain mode**: untick the box at installation or in "Settings…" (per user), or,
for a whole fleet and without the user being able to turn it back on, set the DWORD value `SansDomaine = 0` in
`HKLM\SOFTWARE\Policies\Algosafe` (group policy or administration script). When it is off, the agent no longer offers
to create a no-domain identity or to add a person without a domain; members already present stay
visible and manageable (removal, role).

**Language**: the agent follows the Windows display language (French or English). A user can choose another
one in "Settings…" (value `Langue` = `fr` or `en` in `HKCU\Software\Algosafe`); the environment variable
`ALGOSAFE_LANGUE` takes precedence, for example in test scripts.

Then, from the icon menu next to the clock:

1. "My fingerprint…" creates the user's signing key and shows it.
2. A folder administrator adds the user with "Share…" (domain account + fingerprint read out loud).
3. The user links the folder with "Add an existing folder…", or creates their own with "Create a secure folder…".

Daily backup to the personal USB drive: "Settings…", "Backup" section (or `algosafe-agent sauvegarde E:\`).

### 5a. PCs outside a domain

On first launch, the agent opens "Algosafe — your identity":

- **Create my identity**: the person types their name; a 48-digit paper code is shown only once. It lets them
  recover the identity on another PC or after reinstalling Windows: to be copied down and locked away.
- **Recover my identity**: choose the share's folder (to find the directory), their name, then type the paper code.

The identity is published in `.algosafe-annuaire` when the first folder is opened. To add the person to a folder, an
administrator chooses "Person without a domain (directory)" in "Share…", "Add…", and checks the fingerprint
read out loud. NTFS denies for readers do not apply to these people (no Windows account on the
server): only signatures then protect against writing.

By default, the keys are protected by the Windows account. The "Protect my identity…" menu switches to the
PC's TPM chip or to a security key (YubiKey in PIV mode, prepared with YubiKey Manager: slot 9d, RSA
2048 key, self-signed certificate). The fingerprint and the paper code do not change; if the security key is lost, the paper
code gives the identity back.

To remove the agent: `algosafe-agent desinstaller`. The identity, the keys, the list of folders and the
share are kept; reinstalling finds everything again.

### 5b. Several accounts on one PC, several PCs for one account

- **Several Windows accounts on the same PC**: each account installs Algosafe for itself (program, settings and local
  folders in its profile). Two accounts cannot pick the same local folder: a folder owned by another account, located in
  another account's profile or inside a synced folder (OneDrive…) is refused (0.32.0). Outside a domain, each account has
  its own identity, unless it recovers it with the same paper code.
- **The same account on several PCs**: access to folders follows the account (domain: nothing to do; outside a domain:
  paper code once per PC). When the same person opens a file on two PCs at once, each PC warns ("open by you, on another
  PC"): "open" marks carry an anonymous PC tag since 0.32.0 (older agents do not see these marks).
- **Folders and preferences that follow the person** (0.32.0): each PC saves the list of its linked folders and the
  personal preferences (icons, language, automatic startup, Desktop icon, plain copy lifetime, transparent share folder)
  in the directory, file `<SID>.reglages`, encrypted for the person alone and signed with their key. On a new PC,
  "Recover my folders and settings…" (icon menu) offers them; the window opens by itself at the first start of a PC with
  no folder when the directory is known (identity recovered with the paper code) or as soon as the first folder is
  linked. Stay specific to each PC: the local folder, the backup disk, pinned fingerprints (service list, fleet) and the
  identity protection (TPM, security key). Domain account with a post-quantum key: enter its paper code on the new PC first.
- **Installation for all accounts** (optional, administrator, 0.32.0): in a command prompt opened with "Run as
  administrator", `algosafe-agent installer --tous-les-comptes` (with, if needed, the same options as for one PC:
  `--services … --empreinte …`, `--parc … --parc-empreinte …`, `--sans-domaine`, `--demarrage-auto`, `--bureau`). The
  program goes to `%ProgramFiles%\Algosafe`; at its next sign-in, each account gets Algosafe in its profile, with these
  options, and then keeps its own settings and automatic updates. An account that uninstalls Algosafe is not reinstalled.
  Removal: `algosafe-agent desinstaller --tous-les-comptes` (or "Algosafe (all accounts)" in Installed apps); accounts
  keep their copy.
  Recommended when possible (0.44.5): the fingerprints given at installation stay in `%ProgramFiles%\Algosafe`, where
  only administrators write. At startup then every hour, the agent compares its pins and locations (service list, fleet),
  kept in the user's profile, with them, and puts back those of the installation if they were changed (on-screen alert:
  possible unwanted program running under the user's account).

## 6. Installer and updates

### The installer role

The installer sets how the agents of the whole fleet behave and approves updates. They have access to no
folder. There can be several.

1. On the first installer's PC (agent installed, one folder linked): icon menu, **"Become the fleet
   installer…"** (or `algosafe parc creer --annuaire \\server\share\.algosafe-annuaire`). The settings are created
   in `.algosafe-parc` on the share, and a **fingerprint** is shown.
2. Each PC must pin this fingerprint to follow the fleet settings: "Fleet settings" field of
   the installation wizard, `algosafe-agent installer --parc \\server\share\.algosafe-parc --parc-empreinte <hex>`,
   or "Settings…" on a PC already installed. Without a pin, the fleet settings are ignored: an installer can
   have a program installed on the PCs, so they are never adopted on first opening.
   **The simplest way**: in "Manage the fleet…", **"Create the installation program for the PCs…"** directly opens the choice
   of location (a folder on the share or a USB drive) and saves there the agent of your version and `installer-algosafe.cmd`,
   which already contains the location and fingerprint of the fleet (a network drive is replaced by its
   `\\server\share` path). The **"Include the department list"** box (ticked when a list is found next to the fleet
   settings or your folders) also adds the department list and its fingerprint, like `--services … --empreinte …`:
   each PC pins it without asking. The fingerprint comes from **your** PC: shown if the list is already checked there,
   otherwise entered (given by the departments manager) and compared with the list before being included; the PCs
   never read it from the share. On each PC, double-clicking this script installs
   Algosafe without administrator rights; details are shown only if it fails (also in
   `%TEMP%\algosafe-installation.txt`). Installation succeeds **even if the PC cannot reach the share yet**
   (offline, access not granted yet): the full fingerprint written in the script is pinned as is, and the fleet
   settings (and the department list) are checked against it and applied as soon as the PC reaches the share;
   settings with another fingerprint will be refused there. A fingerprint typed by hand (shortened) does require the
   share to be reachable. Once per person: later versions arrive through approved updates. It
   holds no secret, but on the share **only installers must be able to modify the folder** (anyone who can write there
   could replace the program installed on the PCs); a USB drive stays under the installer's control.
3. **"Manage the fleet…"** (installers only):
   - settings for the whole fleet, each one left free or imposed: people without a domain (allowed or forbidden),
     available offline (allowed or forbidden), maximum offline duration (7, 14 or 30 days), paranoid mode (imposed
     or forbidden), automatic updates (yes or no), start at sign-in (yes or no, agents 0.4.0 or later: an older agent would refuse the settings, the window warns if any remain), personal folder (allowed or forbidden, agents 0.5.0 or later);
   - **exceptions** for some people (domain accounts or no-domain identities), which replace these settings.
     An exception can mark **shared accounts** (common session of a care PC, agents 0.5.0 or later): they appear as
     "(shared account)" in every agent of the fleet (members, activity) and cannot create a personal folder. Algosafe
     does not tell apart the people who use that account: for an account outside a domain, the installer receives and
     keeps the paper code of its identity when installing the PC;
   - adding and removing installers (fingerprint read out loud, as for a folder member).

Each change is a new version signed by an installer; the agents apply it within the hour and
keep it without the share. An imposed setting greys out the corresponding box for the user. The Windows policy
(`HKLM\SOFTWARE\Policies\Algosafe`, section 5) still takes precedence for no-domain mode.

From the command line: `algosafe parc afficher | regler | exception | installateur ajouter|retirer` (see the README).

### Fleets installed in parallel: finding and merging them

Once a day, each agent leaves a presence record in `.algosafe-postes` on each share where it has
folders: agent version, fleet followed (or none) and fleets seen on these shares. It contains neither a person's name
nor a PC name (masked identifier). Algosafe only sees the shares in use: without a server, it does not scan the whole
domain.

- A PC installed with the installation program but with no linked folder registers in the directory located beside the
  fleet settings (0.52.0): it appears under "Identities", ready to be certified. If access is denied, it tries again
  every hour.
- A PC whose folders use another directory **also** registers in the fleet's, with the same key (0.52.2). Another key
  already registered under the same account is not replaced (the PC's log says so).
- **Updating PCs that are already installed with the USB drive**: first create the installation program again from an
  up-to-date PC (it contains that PC's version), then run it in each person's session. The identity, keys, linked folders
  and settings are kept.
- An installer is told (notification) when their agent finds another fleet. "Manage the fleet…" shows how many PCs
  follow their fleet (and with which version), how many follow none, and the other fleets found (location,
  fingerprint, installers, number of PCs). `algosafe parc postes` gives the same.
- **Merging fleet B into fleet A**:
  1. an installer of A gives A's fingerprint ("Manage the fleet…") to an installer of B;
  2. the installer of B chooses "Merge this fleet into another…" and types this fingerprint (or
     `algosafe parc rattacher --vers <.algosafe-parc folder of A> --empreinte <hex>`). This is B's last version;
  3. within the hour, the PCs that followed B follow A, without typing anything: the attachment is signed by an installer
     they already followed, and A's full fingerprint is recorded in it. If A is unreachable, they keep B's settings;
  4. an installer of A takes over B's installers and exceptions ("Take over its installers and exceptions…"
     or `algosafe parc reprendre --depuis <folder of B>`).

### Versions published on GitHub, approved by the installer

For each version published on the [releases page](https://github.com/rodtrip2/algosafe/releases), the CI attaches
`algosafe.exe`, `algosafe-agent.exe` and `manifeste.json` (version, size and SHA-256 hash of each file).
Once a day (and from the menu "Check for updates"), the agent checks this page:

- **For an installer**, a window announces the new version and its notes: "Yes" approves it, "No" offers it
  again later, "Cancel" ignores this version. Once approved, it is downloaded, checked (size and hash from
  the manifest), **signed with the installer's key**, then put in `algosafe\mises-a-jour` on the share.
- **For other people**, nothing is announced: their agent installs what is put on the share, only
  if the signature is that of an installer of the pinned fleet settings (or of the publisher's key, if it is
  built into the agent). The installer can turn off automatic updates for some people (exception).
- **Without fleet settings** (individual, small organization), each person approves for their own PC: the announced
  version is checked then installed on this PC only.

When putting a version on the share, the installer deletes the oldest ones: only the new version and the previous one
stay in `algosafe\mises-a-jour` (agents only use the latest). Each PC also deletes its local copies of downloaded
versions (`%LOCALAPPDATA%\Algosafe\mises-a-jour`) once the update is installed and, one minute after each start (0.40.0),
those it could not delete (still held by the antivirus) as well as the old `*.ancien` executables left next to the agent
in `%LOCALAPPDATA%\Algosafe\programme`.

A version lower than or equal to the installed one is always refused. No data is sent to GitHub: the agent
only reads the public releases page.

### Versions signed by the publisher

As soon as the publisher's security keys are pinned in the agent (`src/Algosafe.Agent/editeur-webauthn.json`), a
version published on GitHub is offered only once the publisher has signed it with their YubiKey on the signing page.
Until then, the agent says "published but not signed by the publisher yet": nothing to do, it will be offered
afterwards. The installer who approves it puts the publisher's signature on the share with the version.

Every hour, each agent checks the `algosafe\mises-a-jour` folder, installs the new version in
`%LOCALAPPDATA%\Algosafe\programme` and restarts. It looks for this folder beside its first linked folder; if there is
none there, it uses the one beside the fleet settings (0.52.1).

### Licence (optional)

Algosafe for Windows is complete and free without a licence. A licence, signed by the publisher with their security key
(`*.algosafe-licence` file, checked offline), only shows "Registered: <licensee>" in Settings > General; without one,
"Not registered". Without a licence, nothing is blocked. The same licence, if it covers Android, allows writing from the Android app. For a
whole organisation, put the file at the root of the share or next to the departments list; on a single PC: "Add a
licence…" or `algosafe licence installer <file>`. The number of seats counts: each device already drops an anonymous presence record
(`.algosafe-postes`); a device that finds a free seat is admitted and stays so (even when the licence is renewed); a new
device beyond the number becomes read-only in all folders. A seat is freed after 90 days without a record. The count is
approximate (one person on two devices counts twice). Check: `algosafe licence verifier <file>`.

Propagation (0.35.0): "Add a licence…" offers to put it on the share (fleet settings folder, otherwise the departments
list folder, otherwise the share's parent folder): every PC that follows this share finds it with nothing to do, and
each keeps a local copy so it is recognised offline too. Settings > General > Licence details what it allows and the
publisher key that signed it.

So that nobody can lift the block by removing the licence file, the installer can **require the licence** in the fleet
settings (Manage the fleet > General > "Required licence", or `algosafe parc licence --titulaire <name>`): a PC of the
fleet without a valid licence for that licensee becomes read-only. This signed setting needs agents 0.30.0 or later: an
older agent would refuse the fleet version that uses it. The last block is kept on the PC (it applies from start-up,
even with the share unreachable).

Licence request (0.34.0): Settings > General > Licence > "Request a licence…" (or the "Licence" page of the website, or
`algosafe licence demander`). Licensee, status (individual, company, public body, non-profit), number of PCs and phones,
Windows and/or Android, free or paid, message. Algosafe prepares an email to support@algosafe.fr in the person's mail
app (and copies it to the clipboard): Algosafe itself sends nothing. The email holds an "ALGOSAFE LICENCE REQUEST"
block that the publisher pastes into the "Requests" section of the signing page; "Accept" prefills the licence to sign,
which is sent back by email.

### Post-quantum protection (0.31.0, on from the start since 0.46.0)

For files that must stay confidential after 2030, ANSSI recommends adding a post-quantum algorithm to the current ones
(hybrid approach). Algosafe does so when the installer ticks **Post-quantum protection** in the fleet settings
(`algosafe parc regler --post-quantique oui`). First check in the fleet window that every PC runs agent 0.31.0 or
later: an older agent refuses these settings.

Since 0.46.0, a **new fleet** is created with post-quantum protection already on. For a **fleet created earlier**, the
installer's agent shows an invitation with a **Turn it on now** button (which signs the settings right away), **Later**
(asked again in 7 days) or **Don't ask again**. In every case, "Manage the fleet…" lets you turn it off ("No") or leave it
free. On a PC that follows **no fleet** (0.47.0), it is also on by default; the person can turn it off in "Settings…" >
Organisation. The people they share folders with then need agent 0.31.0 or later.

Once the box is ticked:

1. **Each domain account** gets a post-quantum key, kept on its PC; the agent shows once a 48-digit paper code that
   restores it on another PC. Its directory record carries the signed public key.
2. **Each folder administrator's agent** renews the folder key as soon as a member has a post-quantum key (within the
   hour), then re-encrypts existing files, 256 MB per pass. Nothing to do by hand.
3. **Each recovery key holder** upgrades it to post-quantum, on a trusted PC, keeping the same paper code:
   `algosafe recuperation post-quantique --prive <key>.prive.json`. They then copy the new `.prive.json` wherever the old
   one was kept. The departments manager records the new public key in the list (`algosafe services cadre` or
   `services pole-responsable`, same person; the fingerprint changes, check it in person); the administrators' agents
   then renew the key of the folders concerned. Same for the last-resort key (`services dernier-recours`). A personal
   folder becomes post-quantum with "New personal code".
4. **New no-domain identities** and new signing keys are hybrid; their files are written in `.sec` format 2. Old files
   stay readable.

Current limits: no-domain identities and signing keys created earlier stay classical (ECDSA and ECDH P-256); so do the
TPM and security key protections, recovery notices (RSA-PSS) and publishing and licence signatures (ES256). These
algorithms remain compliant with the ANSSI guide; replacing them is planned for a later version.

### Uninstalling

Windows Settings › Apps › Installed apps › **Algosafe** › Uninstall, or icon menu
"Uninstall Algosafe…". By script: `algosafe-agent desinstaller`. The agent and its start at sign-in
are removed; the identity, the keys, the local folder and the share are not touched (reinstalling
finds everything again).

## 7. Checks after deployment

- `algosafe-agent diagnostic` (agent stopped) opens each folder, syncs once and shows the details.
- `algosafe lister \\server\share\Accounting` shows the real names; in the server's File Explorer,
  only `<UUID>.sec` files are visible.
- `algosafe dossier en-clair \\server\share\Accounting` lists the files dropped unencrypted by mistake.
- The agent's log is in `%LOCALAPPDATA%\Algosafe\agent.log` (in French).

## What to do if…

| Situation | Answer |
| --- | --- |
| A user lost access (account recreated, different SID) | a folder administrator removes them, then adds them with their new account |
| Files to recover without the user | "Departments and managers…", "Recover files…" (or `algosafe dechiffrer … --recuperation <key>.prive.json --motif "…"`): a notice is left for the administrators |
| Folder emptied or damaged on the server | the agent keeps the PC's copies ("Suspicious deletions"); restore from the USB drives: "Settings…", "Backup", "Restore from a backup…" (or `algosafe sauvegarde restaurer`) |
| Department manager replaced | the departments manager runs `algosafe services cadre …`; an administrator of each folder confirms the new keys (menu "Recovery keys to confirm…"), then their agent re-wraps |
| Departments manager's key lost | two department managers sign `algosafe services pole …` together |
