Profil Pilot
============

Profil Pilot backs up the data of the signed-in user to a folder and transfers
it to a new user profile – for example when the computer joins a new domain and
the user gets a new account there.

Author: Günther Schoder · www.westmc002.de

Deutsche Fassung: Liesmich.txt


Steps
-----

1. Sign in to the old profile and start Profil Pilot.
   Page “Before the move”: export the passwords from the browsers.
   Page “Back up”: choose the items and a target folder (USB drive, second
   partition or network drive), then “Back up”.
   A folder “<user> YYYY-MM-DD HHMM” is created in the target folder.

2. Join the computer to the new domain and sign in with the new account.

3. Start Profil Pilot, page “Restore”, choose the backup folder, then “Restore”.
   If the backup is next to Profil Pilot (e.g. on the USB stick) and the user
   name is the same, Profil Pilot selects it by itself.
   Ideally restore before Office and the browsers run for the first time.
   Exception Firefox: start it once and close it again so that a profile exists.

4. Import the passwords in the browser, delete the export file, sign out and
   back in once.


What is backed up
-----------------

Personal folders: Desktop, Documents, Downloads, Pictures, Music, Videos
  - also when they are redirected (e.g. to OneDrive)
  - files that are only in OneDrive are not downloaded
  - if folders are in OneDrive, Profil Pilot points this out; they can be
    deselected with one click, because OneDrive brings them back in the new
    profile anyway
  - folder links are not followed
  - if a folder is inside another one (e.g. Downloads inside Documents), it is
    backed up only once

Browser bookmarks
  - Google Chrome and Microsoft Edge: all profiles; in addition one HTML file
    each in the backup's “Browser” folder that can be imported into any browser
  - Mozilla Firefox: bookmarks and history (places.sqlite) of all profiles; if
    the new account has no Firefox profile yet, Profil Pilot creates one

Office and Outlook: Outlook signatures, Office templates (e.g. Normal.dotm),
  custom dictionaries
  - Outlook data files (.pst) anywhere in the profile (outside the personal
    folders); on restore they go to the same place in the new profile
  - Outlook AutoComplete (Stream_Autocomplete from the RoamCache); Outlook must
    have run once in the new profile for this

Sticky Notes and File Explorer Quick access

Additional folders: your own folders (e.g. C:\Data) can be added on the
  “Back up” page. If they are inside the profile, they go to the same place in
  the new profile. On restore they are never preselected; the targets are shown
  again for confirmation before the start. If two targets overlap, the restore does
  not start and names both. Folders in AppData, hidden dot
  folders, system folders and drive roots are blocked as targets.

Exclusions: file patterns (e.g. *.iso; *.tmp) and a maximum size per file.

Windows settings: network drives, network printers including the default
  printer, desktop background


What is not backed up
---------------------

- Browser passwords. The browsers encrypt them with the Windows account; copied
  files would not be readable in the new account. So transfer them with the
  browser's export and import function (page “Before the move”) or through sync
  with the Google or Microsoft account.
  The export file is not encrypted: delete it after the import.
- Programs, licenses, taskbar, Start menu, certificates
- Outlook data files (.pst) outside the profile (e.g. on D:)


Restore
-------

- By default, existing files in the new profile are only replaced if the file in
  the backup is newer (Options). Whatever was already changed in the new profile
  is kept.
- Browser bookmarks are always transferred. The previous file of the new
  profile is kept as “… .vor-Profil-Pilot”.
- Preview: after choosing the backup, Profil Pilot shows for each item how many
  files already exist in the new profile and how many of them are newer there.
- Network drives and printers are not preselected. The servers are shown in the
  list; before connecting, Profil Pilot asks (Windows signs in there with your
  own account). Only the confirmed servers are connected.
- Network drives are only connected if the drive letter is free.
- Network printers come with their driver from the print server. If Windows
  requires administrator rights for this, the log contains a note.


Logs
----

Each run writes a log to the backup folder (“Protokoll Sichern.txt” or
“Protokoll Wiederherstellen.txt”) and to
%LOCALAPPDATA%\Profil Pilot\Protokolle (Settings › Logs › Open).

In addition there is a migration report as an HTML file (“Umzugsbericht
Sichern.html” or “Umzugsbericht Wiederherstellen.html”): what was transferred,
notes, errors and what is still to do – for printing or for the customer.
Files and folders the account cannot access are listed there together under
“Access denied”, as well as at the end of the log.

If the backup target is not encrypted with BitLocker, Profil Pilot points this
out (e.g. for a USB stick).

While a backup, a restore or a USMT run is in progress, the PC does not go to
sleep on its own (the screen may turn off; closing the lid or “Sleep” by hand
still work). Visible under “powercfg /requests”.


Technical details
-----------------

- Copy mode runs without administrator rights, as the signed-in user
  (exception: accounts without normal rights, see “Complete profile”)
- Long paths (over 260 characters) are supported
- Each file is first written completely under a random name
  (“~… .profilpilot-teil”) and only then replaces the existing file. If
  something fails, the previous file stays unchanged.
- Files that belong together (Firefox database, Sticky Notes) are all prepared
  first and then swapped together; on an error everything is rolled back; if
  that does not work completely, the log names every affected file with its
  temporary name. The previous files are kept as “… .vor-Profil-Pilot”.
  During the backup, Profil Pilot records for each file of the set whether it
  existed (“Dateisatz.txt”). If the list is missing, does not name every file,
  the main file is missing or the backup does not match the list, everything
  stays as it is. Older backups (up to 1.5 without a mandatory list, early 1.6
  pre-releases with a plain list of names) are still transferred if the main
  file and all listed files are present; the log points out the weaker proof.
  The target folder stays locked during the whole swap, the new files are
  created under random names.
- Same size and modification time are not enough: Profil Pilot then compares
  the content before a file counts as “already present”.
- Links (symbolic links, junctions) are neither followed in the source nor
  written in the target – every part of the path from the drive on is checked.
  If a folder leads through a link, it is skipped (noted in the log). Files and
  folders managed by OneDrive do not count as links. Each folder stays locked
  while Profil Pilot works in it: neither it nor a folder above it can be
  renamed or replaced then. Each opened source file is checked through its
  handle, timestamps are set through the handle of the new file.
- The backup is not encrypted. If it is on the network or on a drive without
  BitLocker, Profil Pilot points this out before the start.
- Settings: %LOCALAPPDATA%\Profil Pilot\Einstellungen.ini. If the file cannot be
  read, Profil Pilot asks at startup: “Start over” (the old file is kept as
  “Einstellungen-alt-<date>.ini”), “Continue without saving” or “Exit”. It is
  never overwritten without asking.


Settings and window
-------------------

“Settings” at the bottom of the navigation opens a page of its own. Changes take
effect only with “Save”; “Cancel” (or Esc) discards them. Leaving the page with
unsaved changes asks first.

- General: language (see below)
- Help and logs: manual, log folder, error log, About
- Window: “Remember window position” and “Default size” › “Restore”
- Updates: “Check automatically” and “Update automatically”

“Exit” directly below closes Profil Pilot.

Profil Pilot starts centered on the screen where the window was last, in the
size last used (also maximized); if that screen is missing, on the screen with
the mouse pointer. With “Remember window position” (off by default) it starts
where it was last instead. The size does not depend on the display scaling. Up
to version 1.26 the window grew with every update by the height of the update
bar; a height that became too large this way is limited once to the default
height when 1.27 first starts.


Language
--------

Profil Pilot is available in German and English. The default is “Automatic”:
German if the Windows display language is German, otherwise English. You can
change it under Settings › General › Language (Automatic, Deutsch, English); the
new language takes effect after saving and a restart, which Profil Pilot offers
right away.

All windows, messages, the log in the window and the migration report appear in
the selected language. The log files (“Protokoll … .txt”), the USMT error report
(Fehlerbericht.txt), the error log, technical details and the folder names in
the backup stay German – so a backup fits every version regardless of the
language.

The manual is available as Liesmich.txt (German) and Readme.txt (English);
Settings › Manual › Open (or “Manual” in the About window) opens the file in the
selected language. The first update to
the bilingual version does not bring Readme.txt yet; it comes with the next
update (or right away with the ZIP from GitHub).


Complete profile (USMT)
-----------------------

Instead of just the data, this page moves the whole profile including the
settings of Windows and programs. For this, Profil Pilot uses Microsoft's User
State Migration Tool (USMT).

USMT is not included (it belongs to Microsoft). Two ways:
  - “Install USMT from Microsoft” (with administrator rights and internet):
    Profil Pilot downloads the Windows ADK installer directly from Microsoft,
    checks the signature and installs only USMT from it. Microsoft's license
    terms apply. To remove it: Settings › Apps › “Windows Assessment and
    Deployment Kit”.
  - “Save next to Profil Pilot”: if a Windows ADK is installed on the PC,
    Profil Pilot copies USMT into the “USMT” folder next to itself (e.g. onto
    the USB stick). Set it up once like this on your own PC and then use it
    anywhere without installing.

The USMT version must match Windows. “Install USMT from Microsoft” downloads
ADK 10.1.26100, which covers Windows 10 and 11. Special newer versions (e.g.
ADK 10.1.28000 for Windows 11 26H1 Arm64) only run on at least their own
Windows version; Profil Pilot detects this before the start and reports it.
USMT start errors (e.g. 0xC0000139: Windows function missing) are shown with a
note on the cause.

USMT only runs on Windows 10 and 11, not on Windows Server. A notice is
shown there instead of the USMT steps; the normal backup (pages “Back up” and
“Restore”) also works on a server.

USMT needs administrator rights. “Restart as administrator” restarts Profil
Pilot; Windows asks for consent or for an administrator account. With
administrator rights, Profil Pilot only shows this page: Back up, Restore and
“Before the move” (starts browsers) only work in the normally started program.
Exception: if the account has no normal rights (built-in “Administrator” account,
e.g. on Windows Server, or User Account Control turned off), all pages are
available and run with administrator rights. Profil Pilot then does not start
browsers itself but shows the address for copying. When restoring, it then only
writes to your own profile; if e.g. “Documents” is on another drive, it asks
first. For additional folders from the backup that were outside the profile (e.g.
C:\Data), you choose the target yourself with “Choose target …”; without this
choice they are not restored.

If Profil Pilot is running with administrator rights, it opens the manual,
reports, logs, folders and links only through the Windows desktop of the
signed-in user, so that Notepad, File Explorer and the browser do not get
administrator rights. If that is not possible (e.g. because consent was given
with another administrator account), it opens nothing and shows the reason and
the path.

Which USMT folder is used: if there are several (next to Profil Pilot and an
installed ADK), Profil Pilot first takes a folder that is protected throughout,
e.g. the ADK under “Program Files”.

Steps for a domain change on the same PC:
  1. In the old domain: choose the profile, the storage location (suggestion
     C:\USMT-Speicher), “Back up profile”. “Use hard links” is off by default;
     when turned on, the files stay where they are, which takes only minutes
     and needs hardly any space.
  2. Join the PC to the new domain. Sign in with an administrator account (not
     with the user's new account!), start Profil Pilot as administrator, enter
     the new account (NEWDOMAIN\user), “Check account”, “Restore profile”.
  3. The user signs in with the new account. If everything is there: “Delete
     store”.

Before the backup, Profil Pilot checks whether programs of the account are
still running (Edge – often invisible in the background –, Chrome, Firefox,
Outlook, Word, Excel, PowerPoint, OneNote, Access, Teams). Their files would be
locked and missing from the backup. The choices are “Close programs” (exactly
these processes; first closed normally, after 5 seconds ended hard, unsaved
changes are lost), “Continue without closing” and “Cancel”.

“Include other drives” is off by default. Otherwise Microsoft's rules
(MigDocs.xml) search all local drives for user data and take along e.g. whole
game libraries or data drives; the backup then becomes much larger than the
profile. When off, Profil Pilot excludes all other local drives (the profile
and data on the system drive are backed up). For a domain change on the same
PC, the other drives stay as they are anyway. When on and without hard links, the
storage location must be on a different drive than Windows because the size cannot
be predicted.

For another PC: leave hard links off and choose an external drive as the
storage location. Then:
  - Profil Pilot checks beforehand whether there is enough free space; on the
    system drive it only backs up if at least 10 GB remain free afterwards, and
    it stops the backup as soon as this limit is reached while running or the free
    space cannot be measured several times in a row,
  - Profil Pilot deletes a half-finished backup again if USMT fails or is
    cancelled – only in a protected folder it created itself, only the files of
    this run and only once ScanState has verifiably ended; on media without
    permissions (e.g. exFAT) it is kept and deleted by hand,
  - Profil Pilot cleans up work folders of earlier runs under %ProgramData%
    only once the end of the USMT program started from them is verified;
    otherwise it reports the folder with its path in the log and checks it
    again on the next run,
  - the backup can be encrypted with a password (AES-256); the password is
    requested on restore. No password, no restore – keep it safe,
  - UsmtUtils checks the finished backup (/verify).

“Set scope …”: USMT determines which programs and Windows settings it knows on
this PC (Config.xml). Individual areas can be deselected. The selection is kept
in the storage location and also applies on restore. The window can be resized;
the list grows with it.

Security:
  - Before each run, Profil Pilot copies USMT into a new folder under
    %ProgramData% that only administrators can change, checks every .exe and
    .dll there for a valid Microsoft signature and only starts this copy.
    Some files of the Windows ADK have no embedded signature. They count as
    checked if a Microsoft catalog in the Windows catalog store covers them, if
    they come from a folder that is protected throughout (e.g. ADK under
    “Program Files”) or if their checksum matches a known Microsoft version;
    otherwise Profil Pilot stops. USMT from a USB stick therefore only works
    with a version that Profil Pilot knows.
  - The rule files MigApp.xml and MigDocs.xml have no signature. Profil Pilot
    only takes them from a folder that is protected throughout – contents and
    all parent folders, e.g. Windows ADK under “Program Files”; the folder stays
    locked while copying – or if their checksum matches a known Microsoft
    version. If USMT is e.g. on a USB stick and the version is not known,
    please use “Install USMT from Microsoft”.
  - Profil Pilot creates the storage location so that only administrators and
    SYSTEM can access it. An existing storage location is checked completely
    before each run (every folder and every file, no links); with hard links,
    only the files in the data area (USMT\File) count as data of the old
    profile. Profil Pilot does not use folders that standard users can change.
    If it is only the storage location itself (e.g. it does not belong to the
    administrators), Profil Pilot offers “Adjust permissions”: owner and access
    then only administrators and SYSTEM, also for everything inside. If the
    folder already contains something, it warns first, because a standard user
    could have changed it until then. Profil Pilot never changes parent folders.
  - Standard users must not be able to rename or replace the parent folders
    either (owner and rights up to the drive). A storage location directly on a
    drive (e.g. C:\USMT-Speicher) always fits. During the run, the parent
    folder stays locked.
  - Drives without permissions (exFAT, FAT32) only after confirmation. To
    restore, Profil Pilot first copies the backup from there into the protected
    working folder and checks it (the system drive needs enough space for this).
  - Details and Config.xml in the storage location are created anew and then
    replaced in one step; Profil Pilot passes Config.xml to USMT from the
    protected working folder. Nothing changes at the storage location until
    USMT, the key file and Config.xml are ready.
  - Profil Pilot only backs up into an empty folder and does not overwrite an
    existing backup – if the new one failed, the old one would not be kept
    either. If there is already a Profil Pilot backup, the new one goes into a new
    folder next to it after a prompt (e.g. “USMT-Speicher 2”). The old one stays
    unchanged and is only offered for deletion once the new one is complete
    without errors and belongs to the same profile. If there is not enough space
    for both, first remove the old one with “Delete store”; it is then gone even
    if the new one fails. USMT does not include existing backups next to it. If
    the folder contains anything else, enter a new one. It is checked once more
    right before the start, and ScanState runs without the overwrite option (/o).
  - Profil Pilot does not write USMT logs to the storage location but to
    %ProgramData%\Profil Pilot Protokolle (USMT). Only administrators and SYSTEM
    may read and write there, because the logs name accounts and paths.
    “USMT logs” shows them in a separate window (Notepad would have no access with
    normal rights; on systems without normal rights Notepad opens them), very
    large ones only with the last 4 MB. The error report (Fehlerbericht.txt)
    comes first: errors from ScanState or LoadState grouped by type, with the
    count and up to five examples per type. The normal log only gets the
    counts per error code, without paths.
  - “Delete store” only if the Profil Pilot details and the structure of the
    backup match and the whole store passes the check (rights, no links). For a
    compressed backup, only the known files are deleted (USMT\USMT.MIG,
    details, Config.xml); other content stays, folders are only deleted if they
    are empty afterwards. UsmtUtils deletes a hard-link store as a whole – so
    only if Profil Pilot created the folder itself just for USMT (new and
    empty), it contains nothing that is not exactly – path and file ID – in the
    contents record made during the backup (“Profil Pilot Bestand.txt”), and
    every file still has a link outside the store (counted per file across the
    whole store; checked last right before UsmtUtils starts). Anyone who
    deletes a file in the profile at exactly that moment loses it – so do not
    clean up in the profile anymore before the cleanup. The contents shown for
    confirmation are compared again after locking; if anything has changed,
    nothing is deleted. Profil Pilot does not delete a storage location that
    standard users can change with administrator rights.
  - The password never appears on the command line or in the log; USMT gets it
    through a key file in the protected working folder, which is deleted
    afterwards.
  - A Config.xml from the storage location is cleaned before use: only the
    selection of areas is kept (no changes to group memberships).


Updates
-------

Shortly after each start, Profil Pilot silently checks GitHub for a new version
(about 15 s afterwards); if Profil Pilot stays open, it checks every 6 hours
(at most once in 20 hours). If there is a new version, a notice bar appears at
the top: “Update now” downloads the ZIP, closes Profil Pilot, replaces the EXE
and the manuals and restarts (settings and backups are kept; program folder
without write access: Windows asks for administrator rights).
“Release page” opens GitHub, “Later” hides the notice.

About window (click the version): status of the last check and “Check now”
(with a new version “Update”). “Check automatically” and “Update automatically”
are under Settings › Updates; with the check turned off, the About window shows
“Automatic check off” (the date of the last check is in the tooltip).

Version number: from 1.27 only the major and minor version is shown (e.g. 1.27);
the full number with the date is in the tooltip of the version in the About
window and in the file properties of the EXE.

“Update automatically” (off by default, only together with “Check
automatically”): if the automatic check finds a new version, it is installed
without asking and Profil Pilot restarts. If a backup or restore is running or
a dialog is open, it waits and tries again every 5 minutes. Once an update has
been confirmed, no new task can be started; right before closing, Profil Pilot
checks once more that nothing is running, otherwise the update is postponed. If
Profil Pilot is under “Program Files”, Windows asks for administrator rights
with every update.

Signature: every release contains, next to the ZIP, a manifest signed by the
publisher with the checksum. Profil Pilot only installs an update if this
signature is valid; otherwise it only offers the release page.

If Profil Pilot is running with administrator rights (page “Complete
profile”), it restarts itself with standard rights for the update and installs
there – with “Update now” after a confirmation, with “Update automatically”
without one. The old instance hands over the update order through a channel with a
one-time ID that only the own user account can open; without this order the
new instance installs nothing. Without a further confirmation it only installs
exactly the version that was approved; if another one has been published in the
meantime, Profil Pilot asks again. If nothing is installed after that (e.g.
because there is no update any more), Profil Pilot checks for updates as after
any start. On systems without standard rights (User Account Control off or
the built-in “Administrator” account, e.g. on Windows Server), the update runs
with administrator rights through a protected working folder. If the Windows
desktop belongs to another user account or the state is unclear, Profil Pilot
asks you to start it normally in that account. If an update was interrupted
(e.g. crash or power failure), “Update now” offers to restore the previous
version. Technical details are in the error log (Settings › Error log).

Only the public release list (api.github.com) is queried, without sign-in and
without personal data. Nothing is replaced automatically in the project folder
(with Erstellen.bat).


License
-------

GNU General Public License v3.0 or later.
© 2026 Günther Schoder
