# Profil Pilot

[English version](README.en.md)

Zieht Benutzerprofile um, wenn ein PC in eine neue Domäne kommt und der Benutzer dort ein neues Konto bekommt.
Entweder die wichtigsten Daten im Kopiermodus (ohne Administratorrechte) oder das komplette Profil samt Windows- und Programmeinstellungen mit dem User State Migration Tool (USMT) von Microsoft.
Im Design von Windows 11 (hell und dunkel, mit der Windows-Akzentfarbe).

| Hell | Dunkel |
|---|---|
| ![Sichern hell](Screenshots/hell.png) | ![Sichern dunkel](Screenshots/dunkel.png) |

<details>
<summary>Weitere Screenshots</summary>

| Hell | Dunkel |
|---|---|
| ![Wiederherstellen hell](Screenshots/wiederherstellen-hell.png) | ![Wiederherstellen dunkel](Screenshots/wiederherstellen-dunkel.png) |
| ![Vor dem Umzug hell](Screenshots/vorbereitung-hell.png) | ![Vor dem Umzug dunkel](Screenshots/vorbereitung-dunkel.png) |
| ![Info hell](Screenshots/info-hell.png) | ![Info dunkel](Screenshots/info-dunkel.png) |

Die Screenshots zeigen erfundene Beispieldaten. Sie entstehen automatisch beim Erstellen (`"Profil Pilot.exe" --screenshots`).
</details>

## Funktionen

- **Kopiermodus** – sichert die Daten des angemeldeten Benutzers in einen Ordner (USB-Datenträger, zweite Partition, Netzlaufwerk) und übernimmt sie im neuen Konto:
  - persönliche Ordner (Desktop, Dokumente, Downloads, Bilder, Musik, Videos), auch umgeleitet; Hinweis bei Ordnern in OneDrive
  - Lesezeichen von Chrome, Edge und Firefox (Firefox-Profil wird bei Bedarf angelegt)
  - Outlook-Datendateien (.pst) im Profil, Autovervollständigung, Signaturen, Office-Vorlagen, Wörterbücher
  - Kurznotizen, Schnellzugriff, Netzlaufwerke, Netzwerkdrucker, Desktop-Hintergrund
  - weitere eigene Ordner und Ausschlüsse (Dateimuster, Höchstgröße)
- **Vorschau und Umzugsbericht** – zeigt vor dem Wiederherstellen, was es im neuen Profil schon gibt; danach ein Bericht als HTML zum Ausdrucken
- **Vorsichtig beim Wiederherstellen** – vorhandene Dateien nur ersetzen, wenn die Sicherung neuer ist; Dateien werden erst vollständig geschrieben und dann ausgetauscht; Netzlaufwerke, Drucker und eigene Ordner nur nach ausdrücklicher Bestätigung
- **Komplettes Profil (USMT)** – ScanState und LoadState mit Kontozuordnung (`/mu`), auf demselben PC mit Hardlinks in Minuten; für einen anderen PC mit Kennwort verschlüsselt (AES-256), mit Platzprüfung, Prüfung der Sicherung und wählbarem Umfang. USMT wird nicht mitgeliefert: Profil Pilot installiert es auf Knopfdruck direkt von Microsoft oder kopiert es aus einem vorhandenen Windows ADK
- **Kennwörter** – keine Entnahme aus den Browsern; die Seite „Vor dem Umzug“ führt zur Export- und Importfunktion des Browsers bzw. zur Synchronisierung
- **Deutsch und Englisch** – Sprache automatisch nach Windows oder unter Einstellungen › Allgemein › Sprache; Anleitung als `Liesmich.txt` und `Readme.txt`
- **Update-Prüfung** – sucht kurz nach jedem Start auf GitHub nach einer neuen Version; „Jetzt aktualisieren“ lädt sie herunter, ersetzt die EXE und startet neu (abschaltbar unter Einstellungen › Updates). Auf Wunsch „Automatisch aktualisieren“. Installiert werden nur Updates mit gültiger Signatur des Herausgebers (signiertes Manifest neben dem ZIP im Release)

## Installation

1. Unter [Releases](../../releases) die neueste `Profil-Pilot-<Version>.zip` herunterladen.
2. `Profil Pilot.exe` (mit `Liesmich.txt` und `Readme.txt`) in einen eigenen Ordner mit Schreibrechten entpacken, z. B. `C:\Tools\Profil Pilot` oder auf einen USB-Stick.
3. Im alten Profil starten, „Vor dem Umzug“ durchgehen, „Sichern“. Nach dem Domänenwechsel im neuen Konto starten und „Wiederherstellen“.

Voraussetzungen: Windows 10 (ab Version 1803) oder 11 mit .NET Framework 4.7.2 oder neuer – ist dort vorhanden. Für die Seite „Komplettes Profil“ Administratorrechte und USMT (wird auf Wunsch von Microsoft installiert).
Einstellungen und Protokolle liegen unter `%LOCALAPPDATA%\Profil Pilot`, der Programmordner bleibt unverändert.

## Selbst kompilieren

`Erstellen.bat` im Hauptordner ausführen. Sie nutzt den C#-Compiler aus dem .NET Framework 4, der bei Windows dabei ist – ein Visual Studio ist nicht nötig.
Die Version wird dabei automatisch hochgezählt (angezeigt und im Release nur Haupt.Neben, z. B. 1.27; die Dateiversion der EXE trägt zusätzlich das Datum), die bisherige EXE wird unter `Backup` gesichert. Am Ende fragt sie: „1 Nur Testbau“ (nach 10 Sekunden automatisch) oder „2 Release“. „2 Release“ erstellt und signiert zusätzlich das Paket in `Release` und braucht dafür den privaten Schlüssel des Entwicklers; Bilder und Prüfung laufen danach in dessen Test-VM.

## Projektaufbau

| Pfad | Inhalt |
|---|---|
| `Quellcode\` | C#-Quelldateien (WinForms, .NET Framework 4) und `app.manifest` |
| `Resources\` | Icon und GS-Logo (werden in die EXE eingebettet) |
| `Screenshots\` | Bilder für diese Seite, hell und dunkel (entstehen beim Release in einer Test-VM) |
| `Release\` | ZIP und signiertes Manifest der aktuellen Version |
| `Erstellen.bat` | Build-Skript |
| `Liesmich.txt` | Ausführliche Beschreibung |
| `Readme.txt` | Ausführliche Beschreibung auf Englisch |

## Lizenz

GNU General Public License v3.0 oder später – siehe [LICENSE](LICENSE).

Ausnahme: Das GS-Logo (`Resources\GS-Logo.png`) steht nicht unter dieser Lizenz. Alle Rechte vorbehalten; es darf nur unverändert zusammen mit dem Programm weitergegeben werden.

USMT und das Windows ADK gehören Microsoft und sind nicht Teil dieses Projekts; für sie gelten die Lizenzbedingungen von Microsoft.
Dieses Projekt ist nicht mit Microsoft, Google oder Mozilla verbunden. Genannte Marken gehören ihren jeweiligen Inhabern.

## Autor

Günther Schoder · [www.westmc002.de](https://www.westmc002.de)
