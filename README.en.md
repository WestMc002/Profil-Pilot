# Profil Pilot

[Deutsche Fassung](README.md)

Moves user profiles when a PC joins a new domain and the user gets a new account there.
Either the most important data in copy mode (without administrator rights) or the complete profile including Windows and program settings with Microsoft's User State Migration Tool (USMT).
In the Windows 11 design (light and dark, with the Windows accent color).

| Light | Dark |
|---|---|
| ![Back up light](Screenshots/hell.png) | ![Back up dark](Screenshots/dunkel.png) |

<details>
<summary>More screenshots</summary>

| Light | Dark |
|---|---|
| ![Restore light](Screenshots/wiederherstellen-hell.png) | ![Restore dark](Screenshots/wiederherstellen-dunkel.png) |
| ![Before the move light](Screenshots/vorbereitung-hell.png) | ![Before the move dark](Screenshots/vorbereitung-dunkel.png) |
| ![About light](Screenshots/info-hell.png) | ![About dark](Screenshots/info-dunkel.png) |

The screenshots show made-up sample data in the German interface. They are created automatically during the build (`"Profil Pilot.exe" --screenshots`).
</details>

## Features

- **Copy mode** – backs up the signed-in user's data to a folder (USB drive, second partition, network drive) and transfers it in the new account:
  - personal folders (Desktop, Documents, Downloads, Pictures, Music, Videos), also when redirected; note for folders in OneDrive
  - bookmarks of Chrome, Edge and Firefox (a Firefox profile is created if needed)
  - Outlook data files (.pst) in the profile, AutoComplete, signatures, Office templates, dictionaries
  - Sticky Notes, Quick access, network drives, network printers, desktop background
  - additional folders of your own and exclusions (file patterns, maximum size)
- **Preview and migration report** – shows before restoring what already exists in the new profile; afterwards a report as HTML for printing
- **Careful restore** – existing files are only replaced if the backup is newer; files are written completely first and then swapped; network drives, printers and your own folders only after explicit confirmation
- **Complete profile (USMT)** – ScanState and LoadState with account mapping (`/mu`), on the same PC with hard links in minutes; for another PC encrypted with a password (AES-256), with a space check, verification of the backup and selectable scope. USMT is not included: Profil Pilot installs it directly from Microsoft at the push of a button or copies it from an existing Windows ADK
- **Passwords** – nothing is extracted from the browsers; the page “Before the move” leads to the browser's export and import function or to sync
- **German and English** – language automatically follows Windows or can be set under Settings › General › Language; manual as `Liesmich.txt` and `Readme.txt`
- **Update check** – checks GitHub for a new version shortly after each start; “Update now” downloads it, replaces the EXE and restarts (can be turned off under Settings › Updates). Optionally “Update automatically”. Only updates with a valid publisher signature are installed (signed manifest next to the ZIP in the release)

## Installation

1. Download the latest `Profil-Pilot-<version>.zip` from [Releases](../../releases).
2. Extract `Profil Pilot.exe` (with `Liesmich.txt` and `Readme.txt`) into a folder of its own with write access, e.g. `C:\Tools\Profil Pilot` or onto a USB stick.
3. Start it in the old profile, go through “Before the move”, “Back up”. After the domain change, start it in the new account and choose “Restore”.

Requirements: Windows 10 (version 1803 or later) or 11 with .NET Framework 4.7.2 or later – included there. For the page “Complete profile”, administrator rights and USMT (installed from Microsoft on request).
Settings and logs are stored under `%LOCALAPPDATA%\Profil Pilot`; the program folder stays unchanged.

## Build it yourself

Run `Erstellen.bat` in the main folder. It uses the C# compiler of .NET Framework 4, which comes with Windows – no Visual Studio needed.
The version is incremented automatically (shown and used in the release as major.minor only, e.g. 1.27; the EXE file version also carries the date), the previous EXE is kept under `Backup`. At the end it asks: “1 Nur Testbau” (test build only, automatic after 10 seconds) or “2 Release”. “2 Release” also creates and signs the package in `Release` and needs the developer's private key for that; images and checks then run in the developer's test VM.

## Project structure

| Path | Content |
|---|---|
| `Quellcode\` | C# source files (WinForms, .NET Framework 4) and `app.manifest`; all texts in `Texte.cs` (German and English) |
| `Resources\` | Icon and GS logo (embedded into the EXE) |
| `Screenshots\` | Images for this page, light and dark (created in a test VM for each release) |
| `Release\` | ZIP and signed manifest of the current version |
| `Erstellen.bat` | Build script |
| `Liesmich.txt` | Full description (German) |
| `Readme.txt` | Full description (English) |

## License

GNU General Public License v3.0 or later – see [LICENSE](LICENSE).

Exception: the GS logo (`Resources\GS-Logo.png`) is not covered by this license. All rights reserved; it may only be passed on unchanged together with the program.

USMT and the Windows ADK belong to Microsoft and are not part of this project; Microsoft's license terms apply to them.
This project is not affiliated with Microsoft, Google or Mozilla. Trademarks mentioned belong to their respective owners.

## Author

Günther Schoder · [www.westmc002.de](https://www.westmc002.de)
