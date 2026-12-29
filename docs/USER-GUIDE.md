# Algosafe: user guide

*[Version française](GUIDE-UTILISATEUR.md)*

This guide is for the people who use secure folders every day. Part 2 is for the administrators of a
folder, part 3 for the managers who hold a recovery key. Deployment is described in
[INSTALLATION.en.md](INSTALLATION.en.md).

## 1. Day to day

### What Algosafe does

Your secure folders appear in File Explorer, under `Algosafe` in your Windows user folder. You work
there as in any other folder: open, save, rename, move, delete. Algosafe encrypts each file before
sending it to the department's share. On the server, all anyone sees are files with unreadable names:
neither the names nor the content can be read without being on the folder's access list, even by
someone with rights on the server.

The Algosafe icon next to the clock gives access to all the menus. Double-clicking the icon opens the **dashboard**: your folders on the left, their status, settings and tools on the right, without submenus. If it does not appear, the agent is
not running: open "Algosafe" from the Start menu (or the Desktop), or tell the person who installed Algosafe.
Starting at sign-in is set in "Settings…". The agent's version is shown at the top of the icon menu (and when
hovering over the icon).

**Notifications and sync** (0.55.0): a left click on the icon opens a panel; another click (or a click elsewhere, Esc, the
cross) closes it. It shows how many files are synced and how many are left, the file being sent or received, then the list
of notifications. Click a notification to open the detailed problem or the requested action; its cross dismisses it,
"Clear all" empties the list. At startup, notifications are announced by a single balloon. The list starts afresh each time
Algosafe starts: a problem that is not settled comes back to it.

The icon is a yellow padlock by default. "Settings…" offers three other designs (teal "A" tile, green disc with a
keyhole, yellow folder with a padlock) and how a problem with a folder (share unreachable, file refused…) is shown:
an orange badge on the icon (default), or the whole icon turning red.

The agent's windows and messages follow the Windows display language (French or English). You can
choose another one in "Settings…"; it applies the next time the agent starts.

### File icons

| Icon in File Explorer | Meaning |
| --- | --- |
| Cloud | The file is only on the share. It is decrypted when opened (a network is needed). |
| Green check mark on white | A decrypted copy is on the PC. It is erased one hour after it is closed. |
| White check mark on green | The file is kept on the PC ("Always keep on this device" or offline folder). |
| Blue arrows | Not synced yet: changed or created on the PC, encrypted upload waiting (or in progress). |

The small mark shows at the bottom left of the icon (icon views) or in the "Status" column (Details view), on files
**and on folders**: an offline folder carries the white check mark on green. Right-click a file or a subfolder: "Always
keep on this device" keeps it on the PC, "Free up space" gives it back to the share (decrypted copy erased after the usual delay). A folder set to "Available
offline" keeps all its content on the PC.

Algosafe folders have their own icon (by default a yellow folder with a small shield; three other variants can be
chosen in "Settings…", or imposed on the whole fleet by the installer), so you can tell them from ordinary folders at a
glance. On the share, this icon is optional ("Settings…", "Folders and Explorer" section): it writes a `desktop.ini` file that
is visible on the server. PCs without Algosafe see an ordinary folder.

### What the share folder shows

The folder created on the share is the data folder: only the files are visible there. Technical items (the
`.algosafe` folder, the `.algosafe-dossier` headers of subfolders) are hidden. Without the option below, the files
appear encrypted, under unreadable names; a `! Files encrypted by Algosafe.txt` notice (at the top of the list) then
tells anyone who opens the folder that this is neither ransomware nor a fault. Existing folders are tidied on the
agent's first pass. With the option, "Open in File Explorer" opens this share folder directly, showing your files in clear.

### Transparent share folder (optional)

"Transparent share folder" option in "Settings…" (or `algosafe-agent partage-transparent oui`, or imposed on the whole
fleet by the installer), off by default. Once ticked, the encrypted folder on the share, opened in File Explorer or in
an "Open" window (Word…), directly shows your files in clear, with the Algosafe icon, as if nothing were encrypted. One
PC turning it on is enough for everyone who has Algosafe and access to the folder.

- How: Windows' "folder shortcut". Two hidden files are placed in the share folder (`desktop.ini` and `target.lnk`);
  they point to `%LOCALAPPDATA%\Algosafe\liens\<folder id>`, which each agent links to its own local copy. The
  encrypted files do not change.
- Without Algosafe (or without access to the folder), opening it shows "location is not available".
- If the share is reached by IP address (`\\192.168…`), a dotted name or a network drive mapped to either, Windows treats
  it as "Internet" and asks for confirmation on every opening ("These files might be harmful to your computer"). For every
  linked folder, transparent or not, the agent adds that one server to the account's
  intranet sites (a per-user setting, removed on uninstall), asks you to sign out and back in
  (Explorer keeps zones in memory), then checks the zone Windows gives it. If it stays
  "Internet" (zones enforced by the organisation), a notification says so: use the server's name (see "Server name instead of its IP address"), or ask IT
  to add it to the intranet sites.
- Unticking the option removes those two files from the folders linked to this PC.
- Those two files are on the share: someone who can write there could change them so that the folder leads
  elsewhere. Each agent checks them on every pass, option ticked or not: a `target.lnk` that does not lead to
  `…\Algosafe\liens\<id>` is rewritten (or removed), a modified Algosafe `desktop.ini` is put back, and a `desktop.ini`
  replaced by another one that declares an Explorer handler is reported by a notification.

### Server name instead of its IP address

A network folder can be opened by the server's IP address (`\\192.168.1.10\Share`) or by its name (`\\SERVER\Share`). The
name usually avoids Windows warnings, keeps working if the address changes, and lets Windows check the server's identity on
a company network. Since 0.56.0, when a linked folder uses an IP address, Algosafe looks for the name, checks it, then
offers the replacement in a window:

- **Checked before anything is offered**: the name must lead to the same address, and each folder, opened by that name, must
  be the same one (Algosafe folder identifier, or the folder's number on the server for other folders). Anything not
  verified is left as it is and listed in the window.
- **My Algosafe folders**: only the path remembered by this PC changes, along with the directory, department list and fleet
  paths if they are on the same server. Nothing changes in the files or for the other members.
- **Explorer's Quick access** (tick box in the same window): pinned folders, Algosafe or not, are pinned by the server's
  name, then the old one is removed. They move to the end of the pinned list.
- "Later" postpones the offer by seven days. At any time: "Settings…", "Folders and Explorer", "Look up and check…", or the
  folder's menu.

Some networks, especially at home, do not give server names: the IP address is then kept.

### Folder on online storage (kDrive, Google Drive, OneDrive…)

An Algosafe folder can live in the folder synced by a provider's app: kDrive, Google Drive, OneDrive, iCloud Drive,
Proton Drive, Nextcloud, Dropbox. When creating ("Create a secure folder…") or adding ("Add an existing folder…"), the
**"Online storage…"** button offers those found on the PC. The provider only sees encrypted files with unreadable
names; to share, give access to the folder at the provider, then add or invite the person in Algosafe.

- Without the provider's app: "Online storage…" then **"WebDAV without an app…"** (kDrive, Nextcloud, ownCloud,
  pCloud, NAS…). Enter the WebDAV address of the folder that holds your Algosafe folders, your user name and an **app
  password** created at the provider (never your account password). Algosafe keeps an encrypted copy on the PC, sends
  changes and receives other people's; without a network, it keeps working on the copy.
- Algosafe's technical files (`.algosafe`) are always kept available on the device.
- If two PCs change the same file before being synced, the provider creates a conflicted copy: Algosafe keeps the
  version under the real name and files the other under the file's **previous versions**, with a notice.
- If two administrators change the access list at the same time on two PCs, the provider keeps only one; Algosafe
  sets the other aside and an administrator's agent **redoes it automatically** on the kept list (notice). A removal
  is always redone; if both changed the same person's role or access end, the more restrictive wins. Files encrypted
  meanwhile with the lost key are re-encrypted. Only a lost ownership transfer must be redone by the owner (the notice
  says so).

### Adding a folder from File Explorer

Right-click a folder on the share (or the empty space of an open folder), then "Add to Algosafe…". On Windows 11, the
entry is under "Show more options" (or Shift + right-click).

- **Algosafe folder** (or a folder inside one): Algosafe checks that you are a member and links it to this PC. If it
  is already linked, it opens.
- **Ordinary folder**: two choices.
  - "Encrypt this folder": the folder becomes an Algosafe folder, in the same place, owned by you. Each file is
    encrypted, read back to check it, then its plaintext original is erased from the share. A file left
    unencrypted is flagged afterwards ("unencrypted files") so you can encrypt it in one click. People who
    used to open this folder lose access until you add them as members. Old plaintext copies may remain in the
    server's "Previous versions" and backups. An Algosafe folder already inside it is left alone: it keeps its place
    and its access list.
    Before starting (0.57.0), Algosafe checks that your account may modify and delete every file. If rights are missing,
    it shows the list and offers three choices: "Change the rights" (if you own the files or have full control; only your
    account gets the right), "Do not encrypt these files" (they stay unencrypted on the share) or "Cancel".
    If files are open (0.58.0), Algosafe shows which ones, with the program if it is on your PC, or the person's name when
    Word, Excel, PowerPoint or LibreOffice gives it. "Close on this PC" asks the document to close, as its cross does: save
    if the program offers to. A file open on another PC must be closed there. Then click "Try again", or choose "Skip these
    files" (they stay unencrypted) or "Cancel". These checks also run before encrypting the "unencrypted files".
  - "Create a secure folder inside": a new, empty Algosafe folder inside this one.

### Sharing a file

You do not share a single file: you add a person to a folder's access list (see part 2).
Sending a file by email takes it out of Algosafe unencrypted: avoid it for sensitive documents.

### Two people on the same file

If the file is already open on another PC, a notification tells you ("already open by … since 9:12").
If two people save anyway, nothing is lost: the share's version keeps its name and yours is
saved next to it, as "name (conflit Your name date)". Folder menu, "Conflicts to resolve":
keep both, keep yours, or keep the share's.

### "Read-only" or "hidden" files

Since 0.58.0, a file marked "Read-only" or "Hidden" in its properties stays so after it is encrypted, on every PC. Tick or
untick these boxes as usual: the change reaches the others within a few minutes. A PC that is not up to date opens these
files without the mark and, if it changes one, the mark is lost for everyone. "Read-only" prevents a change by mistake, but
any editor can untick it: to stop a person from changing files, make them a reader of the folder. The boxes of folders are
not passed on.

### Finding a file again

- **Previous version**: folder menu, "Previous versions of a file…". The last 10 versions
  are always kept, plus every version of the last 24 h, one per day for 30 days and one per week up to 6 months. Restoring a version does not destroy the current one: it joins the history.
- **Testing your codes**: Algosafe menu, "Test my recovery codes…". The paper code is only checked (nothing is
  opened). Algosafe reminds you a month after installing, then a year after each successful test.
- **Deleted file**: folder menu, "Folder recycle bin…". Items stay there 90 days. A restored file
  goes back to its place, or to "name (restored)" if the name has been taken. A folder administrator can also
  empty it right away ("Empty the recycle bin…"): nobody can restore those items any more.
- **Backup drive**: see "Backing up to your USB drive" below.
- **Search**: icon menu, "Search in Algosafe…". It searches the names of the files and folders of all your
  Algosafe folders, and their content (text, CSV, Word, Excel, PowerPoint, OpenDocument; not PDF yet), ignoring
  case and accents. For the content, the agent keeps an **encrypted** index on this PC, that only your account can
  open and that is never copied to the share. It builds itself in the background after installation. In paranoid
  mode there is no index: only names are searchable.
- **In File Explorer**: the "Algosafe" entry of the navigation pane (on the left, like OneDrive) opens your
  local Algosafe folder. Windows search finds the files there by name.

### Working without a network

Folder menu, "Available offline": the files stay on the PC and open without a network. Changes are
sent when the network comes back. For safety, the copies are erased from the PC after 7 days without
seeing the share (duration adjustable in the same menu: 14 days, 30 days or no limit).

If the PC is stolen, offline copies are only protected by BitLocker. If the disk is not encrypted by BitLocker (or
device encryption), the folder stays available offline but in **paranoid mode** (below): Algosafe keeps an encrypted
copy, and a file is in plaintext only while it is open. The "Paranoid mode" box then says "required: disk without
BitLocker". Turn BitLocker on then restart the agent to get plaintext copies back.

### Paranoid mode

For a very sensitive folder, the folder menu offers "Paranoid mode (no plaintext copy on this PC)":
a file is erased from the PC 2 minutes after it is closed, and at once when you lock the session
or put the PC to sleep. Offline, the folder is kept encrypted on the PC. Opening is a little slower.
Windows search still finds the files by name, but does not index their content: otherwise the words of an
opened file would stay in plaintext in the Windows index after it is erased.

### Backing up to your USB drive

Choose the drive once: "Settings…", "Backup" section, "Choose a disk…" (or "Choose a disk…" on the dashboard's Backup
card). Then plug in your personal backup drive: the agent makes one backup a day, without asking anything. The
drive contains only encrypted files: if it is lost, it reveals neither names nor contents. The agent
reminds you to plug in the drive after 3 days without a backup.

If the agent shows "Backup stopped as a precaution" (more than 20% of the files changed), do not click
"Back up anyway" right away: open a few recent files. If they are unreadable or have a strange
name, it may be ransomware; tell IT immediately and keep the drive unplugged.

**Restoring**: "Settings…", "Backup" section, "Restore from a backup…" (or "Restore…" on the dashboard's Backup card).
Plug in one or more drives (yours, or those of colleagues who are members of the same folders): for each folder ticked,
the most recent snapshot across all the drives is used, at a given date if needed. The restored folders stay encrypted:
copy them to the share (or ask IT to), then link them with "Add a folder…".

### Alerts to take seriously

| Agent message | What to do |
| --- | --- |
| "Suspicious deletions" | Many files disappeared from the server without going through Algosafe. The agent kept them on your PC. Do not confirm the deletion: tell a folder administrator. |
| "Deletions on this PC" | Many files disappeared from your PC at once (deleted by mistake, Algosafe reinstalled). They stay on the share for everyone until you choose: "No" puts them back on your PC, "Yes" moves them to the folder's recycle bin. |
| "Pending changes" | Many files were changed on your PC at once (ransomware?). Nothing is sent until you choose: "No" puts back the share's version (your files are set aside), "Yes" sends them. After ransomware, an editor can also use "Put the folder back to a date…" in the folder menu. |
| "Unencrypted files on the share" | Someone dropped a file directly on the server. An editor can encrypt it from this menu. |
| "unsigned location" or "version refused" | A file was modified or moved on the server outside Algosafe. Your copy is kept. Tell a folder administrator. |
| "Older versions refused" | A file was replaced on the server by an older version than the one your PC already received. If you have the latest version and may write, Algosafe sends it back by itself. Otherwise, accept these versions (folder menu) only if the server was restored from a backup; if in doubt, tell a folder administrator. |
| "Recovery notices" (administrators) | A recovery key was used to open a file in the folder. Check with the manager that it was planned. |

After an incident on the server, folder menu, "Check folder integrity": every signature
is checked, without changing anything, and the list of damaged files is shown.

When in doubt, icon menu, "Create a diagnostic report": a zip file is left on the Desktop.
It contains no file names, no content and no key, and can be sent to the person who provides support.

**Test battery** (0.53.0): "Settings…" > "Developer options" > "Run the tests" checks on this PC the keys, encryption,
sharing between two people, recovery, backup and the folder in Explorer, then leaves an `algosafe-essais-<date>.txt` file on
the Desktop (PC, account and server names masked). Everything uses fictitious files and a fictitious identity, in a
temporary folder erased at the end: your folders, keys and settings are not touched. "Test on a real share…" runs the same
tests in a network folder. From the command line: `algosafe-agent essais [results folder] [--partage <folder>]`.

### Your paper code (personal folder)

When a personal folder is created, a paper code is shown **only once**. Write it down and lock it
away, far from the PC. The "Copy the code" button puts it in the clipboard (for a password manager, for example):
it does not appear in the clipboard history (Windows + V) and it is erased after 45 seconds. Only it lets you reopen your files if your Windows account is recreated, and only it
opens this folder's backups on your USB drive.

Code lost, or seen by someone else? Dashboard, folder page, "Recovery if an account is lost" card, "New personal
code…". The old code no longer opens files written afterwards; keep it anyway for older files and backups already made.

To reopen the folder after losing your account: dashboard, "Recover files with a code…", choose the folder and
"This folder's personal code".

You can also open this code with a YubiKey (see "Recovery YubiKey" below).

### Recovery YubiKey (optional)

A recovery key (department manager, departments manager, last resort) or a personal folder's personal code can also be
opened with a **YubiKey** (or any FIDO2 security key supporting hmac-secret), without typing the 48 digits: plug it in,
enter its PIN and touch it. The paper code **stays valid**: it is the fallback if the YubiKeys are lost. Preferably
register two YubiKeys (main and spare).

To add one: "My keys…", select the recovery key, "Recovery YubiKey…" (or choose "The personal code of one of my
personal folders"), name it, enter the paper code one last time, then follow the Windows prompts (PIN, touch, twice).
To use it: tick "Use my YubiKey instead of the paper code" in "Recover files…" or in "Restore from a backup…".

Command line: `algosafe recuperation cle-de-securite essai` checks that Windows and the YubiKey can do it;
`algosafe recuperation cle-de-securite ajouter --prive <file.prive.json> --nom "Main YubiKey"` registers it;
`algosafe dechiffrer … --recuperation <file> --cle-de-securite` uses it.

Nothing changes for the folders: only the key's private part (the `.prive.json`) receives the YubiKey. Copy that file
wherever you kept a copy. Windows 11 (or an up-to-date Windows 10) is needed; the YubiKey needs a FIDO2 PIN (YubiKey
Manager, or Windows Settings > Accounts > Sign-in options > Security key).

### On a PC outside a domain: your identity and its paper code

If your PC is not in a company domain, the agent asks you on first launch to **create your
identity** (your name), then shows a paper code **only once**. Write it down and lock it away: on a new
PC, or after reinstalling Windows, "Recover my identity" and this code give you back access to all your
folders. Without it, you would have to ask the administrators of each folder to add you again.

Instead of copying a paper code (or as well), the **"Save to a USB drive…"** button writes it to a text file on a
plugged-in USB drive (never on a disk of the PC or on the network). Then lock that USB drive away, far from the PC,
like the paper: anyone who has the code can use it in your place. A USB drive can fail or get lost: paper remains the
safest copy.

The "Protect my identity…" menu lets you protect your keys with the PC's TPM chip or with a security
key (YubiKey) instead of your Windows account.

### Updates and uninstalling

Updates install themselves: the agent restarts on the new version, without asking you anything. They
were approved beforehand by your organization's installer.

Some boxes may be greyed out with the note "set by the installer" (offline, paranoid mode, people
without a domain): the installer has set them for the whole fleet or for you.

**If you are an installer**, the agent announces each new published version, with its notes. "Yes"
approves it: it is checked, signed with your key and installed by all the PCs. "No" offers it again later,
"Cancel" ignores this version. "Manage the fleet…" sets the agents of the whole fleet, with groups of people
(exceptions). Its **Members** page lists each person, their roles, the settings that apply to them and where they come
from; "Individual settings…" imposes settings on one person only (they take precedence over everything else).

**If you are a department or pole manager**, "Departments and managers…", "Members…", then "Settings…" on a member:
you can impose offline use, its duration, paranoid mode, the personal folder and automatic start. The fleet installer
has the last word; if the person is in several departments, the strictest setting applies. Without an installer (personal use), each person gets the announcement and approves for their own PC.

To remove Algosafe: Windows Settings, Installed apps, **Algosafe**, Uninstall (or icon menu,
"Uninstall Algosafe…"). Your folders stay on the share, and your identity is kept: reinstalling
finds everything again.

## 2. Administering a folder

The person who creates a folder is its owner. They can designate co-administrators.

- **Adding someone**: folder menu, "Share…", "Add…". Choose the person in the list: those who already
  have an Algosafe key come first, then all the accounts of the domain; type a few letters (name, first name or
  login) to filter. The "Browse the directory…" button also opens the usual Windows picker ("Select Users"). You then need their
  **fingerprint**: the person shows it with "My fingerprint…" and reads it to you out loud or on the phone.
  Never accept it by email or chat: this check is what stops another key being slipped in in its place.
  The code is asked **once**: your PC remembers the checked fingerprint (0.42.0) and does not ask again as long as
  the person's key does not change.
- **Certified identities in the fleet** (0.43.0): a fleet installer, the departments manager, a division or department
  manager (for their members) checks a person's fingerprint once, with "Share…" > "Certify an identity…" or the
  "Also certify their identity for the whole fleet" box when adding them. Every fleet member then adds them without
  a code ("Identity certified by …"). A certificate only covers the person's current key, and only while its author
  keeps their role in the pinned fleet settings or department list. Safeguard: each agent warns its user if the key
  recorded for them in a folder is not theirs.
  **At setup** (0.44.0): on a fleet PC, the agent shows the person's **certification code** the first time it opens.
  The installer, on site, notes it or takes a photo, then certifies everyone from their own PC: "Manage the fleet…" >
  "Identities" (people "to certify" first) > "Certify…".
- **Inviting from afar** (0.25.0, person without a domain): "Share…" > "Invite by message…". Enter their name (for
  you), their role and where to find the storage, then "Create the invitation". Send the **invitation file** by email
  (or drop it in a shared folder) and give the **code** (5 groups of 5 characters) through **another channel**: text
  message, call, messaging. An intruder would have to intercept both to pass as the person. They open the file from
  the icon menu, "Open an invitation…", enter the code, then drop their answer in the shared folder (you then add
  them automatically) or send it back to you ("Import an answer…"). The invitation is valid for 7 days and once only;
  their PC pins the folder, which cannot be swapped for another. Also give them access to the storage itself (share,
  kDrive, Google Drive…). No invitations in the departments' folders of an organisation that only allows accounts of
  its domain.
- **Roles**: reader (read only), editor (read and modify), administrator (manages the list).
- **Temporary access**: tick "Temporary access" when adding, or "End date…" later. The person
  is warned 3 days before and removed automatically the day after the date. Only for readers and editors.
  As soon as the date has passed, the person's own PC refuses to open the files, even offline and even if no
  administrator is connected yet to remove them.
- **What the removed person sees**: when their PC learns of the removal (or of the end of their access), it erases
  its copies of the folder by itself (unmodified plaintext copies, offline encrypted copy, search index) and tells
  them. A file they had modified and not yet sent stays in their local folder, to be saved elsewhere.
- **Removing someone**: "Share…", "Remove". The files are then re-encrypted automatically, little by
  little (a few minutes to a few hours depending on the size of the folder): the removed person can no longer
  open them, even with an old copy from the server.
- **Share restored from a backup**: if the restore lost changes to the access list, the first up-to-date PC that
  connects puts them back on its own. If someone changed the list in the meantime, the folder menu offers an
  administrator "Repair the key journal…": put back their PC's journal (recommended; changes made since the restore
  must be redone) or keep the share's.
- **Transferring ownership**: "Share…", "Transfer ownership…". A co-administrator cannot
  remove the owner.
- **Renaming the folder** (owner and co-administrators by default, see below): right-click the folder, "Show more options", "Rename the
  Algosafe folder…" (or the icon menu, or the dashboard). Windows refuses F2 on an Algosafe folder (error 0x8007018B,
  as with OneDrive). The new name is signed in the folder's journal: the folder is renamed on the share and on each
  member's PC, except for those who gave it another name on their PC. If a file is open in it, Algosafe tries again a
  quarter of an hour later. Members need Algosafe 0.37.0 or later. Subfolders are renamed normally with F2. A folder renamed by
  hand on the share (without Algosafe) is found again by every PC, then an administrator's agent gives it back its name.
- **Moving the folder on the share** (another folder, another share, a new server): move it normally on the server,
  then, on each PC, folder menu or dashboard, "Change network location…", and choose the folder itself or a folder
  that contains it. Algosafe recognises it by its identifier and checks its whole journal before resuming; nothing
  changes for the other members nor in the format. The other linked folders that were at the same old location are
  offered at the same time, and the department list and directory moved with them are followed. Without doing
  anything, a PC also finds on its own a folder put near the old one (up to two levels below the old parent folder or
  the folder above it) or next to its other folders, if only one copy exists. Open to every member. Command line:
  `algosafe-agent emplacement <local name> <new path>`. Also useful to open the share by the server's name instead of
  its IP address.
- **Who can rename or move the folder** (owner, 0.39.0): folder menu, "Who can rename or move…": the owner only, the
  administrators (default), or the administrators and ticked members. The choice is signed in the journal with the
  folder's **current location** (its parent folder, without the server name). From then on, a move made without
  Algosafe is no longer followed: PCs suspend syncing, and an allowed person's agent puts the folder back (or offers
  "Confirm its current location…" if it cannot). To move it: "Move the folder…" (same share; a pointer left in the old
  folder helps the other PCs find it). For another server: have it moved, then "Change network location…" by an
  allowed person, who confirms the new location. The fleet installer can enforce the rule on all folders ("Rename or
  move a folder" in Manage the fleet): each folder owner's agent then writes it into the folder. Members need
  Algosafe 0.39.0 or later. Command line: `algosafe dossier renommer-deplacer <folder> --qui
  proprietaire|administrateurs|designes [--sid …]`.
- **Folder activity**: who created, modified, opened, moved, deleted or restored what, over 13 months.
- **Recovery if an account is lost**: dashboard, folder page. The card shows who can recover the folder. The owner of
  a department folder can **attach it to another department** ("Change department…"): the new department's manager
  recovers it from then on, the old one no longer opens files written afterwards. The department list must have changed
  since the folder was last attached (the departments manager adds the wanted department, for example).
- **Removing encryption** (owner and co-administrators): folder menu or dashboard, "Remove encryption…", or
  right-click the folder in File Explorer, "Remove Algosafe encryption…" (under "Show more options" on Windows 11).
  The files are decrypted **where they are on the share** and become ordinary files, readable by anyone with access to
  the server folder. Algosafe's previous versions, recycle bin and activity log are erased. You can stop and resume
  ("Resume removing the encryption…"); during the operation, the members' PCs no longer synchronise this folder. Once
  finished, each PC detaches the folder by itself and tells its user; a file modified and not yet sent stays in their
  local folder, to be copied to the share. To protect the folder again: right-click, "Add to Algosafe…", "Encrypt this
  folder".

### Departments and managers

Icon menu, dashboard, or "Settings…" > "Organisation", "Departments and managers…": everyone sees who the departments manager is, each
department's manager and members, and their own role.

- **Departments manager**: adds a department ("Add a department…"), changes its manager ("Change manager…"),
  hands over their own role ("Hand over the departments manager role…", in the "Departments manager" card; tick "Provisionally" if that person will not keep it) and
  sets the last-resort key from its card: "Create the last-resort key…" (with the management person who will hold it)
  or "Add an existing key…" while there is none, then "Replace…" or "Remove…". Once the key is saved, the same card
  offers "Use the last-resort key…" to the person who holds it. To appoint a department manager,
  they need that person's fingerprint, read aloud, and the `.pub.json` file of their recovery key.
- **Poles** ("Poles" section, 0.15.0): the departments manager creates poles ("Add a pole…") with their manager,
  and attaches each department to a pole ("Departments" > "Pole…"). The **pole manager** adds departments to their
  pole, changes their managers and members; they touch neither other poles nor departments without a pole. The
  folders of an attached department are recoverable by its manager and by the pole manager (no longer by the
  departments manager); an administrator of each folder confirms the change (menu "Recovery keys to confirm…"), then their agent re-wraps. A department without a pole stays recoverable by the
  departments manager. To build a pole before you have its future manager's key, click "Create a provisional
  key and assign later…" (pole or department): you become its manager with a "… - provisoire" key, shown as
  "(provisional)" in the lists, then "Change manager…" when the time comes
  and destroy that key once the folders are re-wrapped. The list fingerprint does not change. Agents older than 0.15.0 refuse a list that contains a
  pole: update the PCs first.
- **Department manager**: manages their department's members ("Members…"). Being a member gives access to no
  folder: it only sets the department suggested when the person creates a folder.
  When adding one, you state whether the member is **a person** or **a shared account of the department** (common
  session on a ward PC…); "It is a shared account" / "It is a person" changes this type later. A shared account is
  shown as such everywhere (Share, activity, "opened by"…), cannot have a personal folder, administer a folder or be
  a manager. Agents older than 0.14.0 refuse a department list that contains a shared account: update the PCs first.
- **Create my recovery key…** (bottom left of the window): each manager creates their key on their own PC,
  preferably on a USB drive. The paper code is shown only once; only the `.pub.json` file is given to the
  departments manager.
- If the share has no department list yet, the window offers to create it: the person who creates it becomes
  the departments manager. The list fingerprint is then shown under "General", for installing the PCs.
- **Provisionally**: a department manager can create the list to start with their own departments, then hand the
  role over later ("Hand over the departments manager role…") to the intended person. Tick "Provisionally" and create a recovery key
  reserved for this role ("Create the provisional key…"). Your own department manager key is created afterwards,
  when adding your department ("Add a department…" > "Create my key…"). The list fingerprint does not change with the
  handover. After the handover, the agents re-wrap the folders; then destroy the provisional key (`.prive.json` and
  paper code), which would still open the files written before. The new departments manager can add the
  last-resort key afterwards. The handover can be repeated as often as needed (for example: department manager →
  pole manager → director of care), always signed by the current manager. If the departments are attached to a
  pole from the start, the provisional key wraps none of their folders. A key that is still a department's or a
  pole's key is kept after the handover.

- **Provisional role: is a recovery key needed?** Yes, always. Every role (departments, pole or department manager)
  records a recovery key in the list, and the folders concerned are protected for it from the appointment, even a
  provisional one. Use a key **reserved for this role** ("Create the provisional key…", named "… - provisoire"), never
  your own key: at the handover, the folders are re-wrapped for the holder's key, then you destroy the provisional key.
- **Organisation** (0.20.0): tree of roles, from the departments manager to poles, departments, managers and members,
  with each one's state: provisional (orange), "you", recovery key, and whether the signing key in the list is still the
  one in the directory (red otherwise: the person must be appointed again). A click shows the details; "Change
  manager…" and "Members…" act on the chosen item. A "Fleet" branch shows the fleet settings' installers, with the
  same check of their signing key.
- **Where to keep the list** (0.20.0): preferably at the root of the share, away from the encrypted folders (the creation
  window offers "At the root of the share"); the key directory goes with it. PCs look for it in every parent folder.
- **If all folders were deleted** (0.20.0): the PC remembers the last verified list and opens it with no linked folder.
  If the list itself is gone, "Departments and managers…" offers "Put the list back here" (or elsewhere) from the copy
  every PC keeps: same poles, departments, managers, keys and fingerprint, nothing to re-enter on the other PCs. If the
  directory is gone, your agent puts your record back (PC copy) instead of creating a new key: you keep your roles.
  Since 0.40.0 it does so by itself as soon as it opens your identity, with no action from you: others find you in the
  directory again right away.
  Likewise for the fleet settings: the PC remembers the last ones followed, and "Become the fleet installer…" first
  offers to put back those you were an installer of (same fingerprint) rather than create new ones.
- **Organisation name** (0.23.0): the departments manager can name the organisation ("Departments and managers" >
  "General" > "Name the organisation…", or when creating the list). The name is signed in the department list and shown
  at the top of the role tree and in the settings; department managers cannot change it. A named list is only read by
  agents 0.23.0 or later.
- **Domain accounts only** (0.24.0): the departments manager can allow only accounts of the Active Directory domain in
  the departments' folders ("Departments and managers" > "General" > "Domain accounts only…", from a PC of the domain,
  or `algosafe services domaine --domaine S-1-5-21-…`). The rule is signed in the department list, so it applies to every
  PC, even outside the fleet. Local accounts, accounts of another domain and people without a domain can no longer be
  added; those who were already members are removed 14 days later by a folder administrator's agent (warned every day
  until then), then the files are re-encrypted. A person without a domain added after the rule, by a PC that ignores it,
  is removed at once. An owner outside the domain is not removed: they must hand ownership over. Personal folders stay
  governed by the fleet ("People without a domain") and the `SansDomaine=0` Windows policy. Only agents 0.24.0 or later
  read such a list.
- **My keys** (0.22.0, icon menu or dashboard): the list of the keys you own — signing key, no-domain identity, recovery
  keys of your roles (and those found in "Algosafe-cles" on your USB drives or a chosen folder) — with their protection
  and use. "Export the selection…" or "Export all…" copies their files as they are (still protected) into a dated folder
  with a README.txt; "Import my signing key…" puts an exported key back in the directory (same Windows account).
- **Start from scratch** (0.21.0): "Settings…" > "Organisation" > "Reset the settings…". The PC forgets the department
  list, the fleet settings and their fingerprints (memory stored in a dated folder, not erased); encrypted folders stay
  linked. Optionally: set aside the share's list (departments manager) and fleet settings (installer), renamed
  "…mis-de-cote-date", so every PC loses them; and erase your signing key, **with no way back** (a new one is created;
  another administrator will have to add you again to the folders you administered). Confirmation: type REINITIALISER.
  The agent then restarts.
### Shared folders between two organisations (group)

For folders shared by two organisations (for instance two hospitals in the same group), their department lists are not
merged: a **third list, the group's**, is created at the root of the common share.

1. On the common share, the person who will be the group's departments manager clicks "Create the department list"
   (giving it the group's name). **With a common manager**, that is them. **Without a common manager**, the two
   organisations appoint one of their managers to hold this role, and the other becomes manager of a department or
   pole of the group.
2. The common departments (or one pole per organisation) are created there with their managers, who keep their usual
   recovery key: only their `.pub.json` is handed over.
3. Each PC involved checks this list's fingerprint once (read aloud), as for its own list. A PC then follows two lists:
   its organisation's for its folders, the group's for the folders on the common share (each folder uses the nearest
   list among its parent folders).
4. Members of the common folders are added with "Share…" as usual. If the two organisations are not in the same domain
   (nor in trusted domains), people from the other organisation use a no-domain identity.

Common folders can be recovered by the managers named in the group's list, never by those of each organisation's own
list. No list is changed: nothing changes for existing folders.

## 3. Managers: using a recovery key

A recovery key is for when nobody can open a folder any more: a member away for a long time, an account
deleted, a PC replaced. Every use is **reported to the folder's administrators** by a signed notice
that nobody can forge.

Procedure:

1. Write down who is asking for access, for which folder, and why.
2. Bring your key (USB key, YubiKey or `.prive.json` file) and your paper code.
3. On your PC: "Departments and managers…", "Recover files…" (or "Recover files with a code…" on the dashboard).
   Choose the share folder and your `.prive.json` file, enter your paper code (or tick "Use my YubiKey") and the reason, then tick only the files
   needed. A notice is sent **before** each file is decrypted. (Command line: `algosafe dechiffrer … --recuperation <your key> --motif "reason"`.)
4. Hand the file to the authorized person, then delete the decrypted copy.
5. If the folder must go on being used, ask an administrator to add the new person rather than
   repeating the recovery.

The notice is dropped on the share, or in the copy itself for a backup on a USB drive. **Limit**: a recovery made on
another copy of the folder, offline (copy of the server, old backup), cannot tell anyone. A copy of the folder is
therefore as sensitive as the recovery key: keep the written record of step 1 in every case.

Never give out your paper code, not even to IT. If you think it has been seen, tell the departments
manager: they replace your key, and the old one does not open files written afterwards.

**Personal folder**: only its owner can recover it, with their personal paper code. The last-resort
key, held by a person designated by management, is used only on management's written request, and access to the
folder on the server must also be opened by IT. It cannot open personal backups on a USB drive.
