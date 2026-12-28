@ECHO OFF
SETLOCAL EnableExtensions
ECHO #######################################
ECHO #  Profil Pilot erstellen             #
ECHO #                                     #
ECHO #  Autor: Guenther Schoder            #
ECHO #         www.westmc002.de            #
ECHO #                                     #
ECHO #  Datum: 26.11.2026 / 26.12.2026     #
ECHO #######################################
ECHO.

CD /D "%~dp0"
SET "RESULT=0"
SET "OFFEN="

REM Nicht aus einer Sicherung starten (Backup\<Name> v<Version>\Erstellen.bat)
FOR %%I IN ("%CD%\..") DO IF /I "%%~nxI"=="Backup" GOTO :ERR_INBACKUP

REM Einstellungen (projektspezifisch anpassen, Platzhalter in [ ] ersetzen)
REM MAJOR     = Hauptversion
REM NAME      = Programmname = Name der EXE ohne .exe (auch Prozessname und Backup-Ordner)
REM NAMESPACE = C#-Namespace, in dem die Klasse AppInfo liegt
REM SRCDIR    = Ordner mit allen .cs-Dateien (VersionInfo.cs wird dort erzeugt)
REM RESDIR    = Ordner mit Icon und GS-Logo.png
REM ICON      = Dateiname des Programm-Icons (.ico) im Ordner RESDIR
REM EXTRAREFS = zusaetzliche Verweise (z. B. /r:System.Web.Extensions.dll), sonst leer lassen
SET "MAJOR=1"
SET "NAME=Profil Pilot"
SET "NAMESPACE=ProfilPilot"
SET "SRCDIR=Quellcode"
SET "RESDIR=Resources"
SET "ICON=ProfilPilot.ico"
SET "EXTRAREFS=/win32manifest:Quellcode\app.manifest /r:System.Web.Extensions.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll"
SET "EXE=%NAME%.exe"
SET "NEWEXE=%NAME%.neu.exe"

REM C#-Compiler aus dem .NET Framework 4 suchen
SET "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
IF NOT EXIST "%CSC%" SET "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
IF NOT EXIST "%CSC%" GOTO :ERR_CSC

REM Das Programm muss beendet sein
:WAITEXE
powershell -NoProfile -Command "if(Get-Process -Name '%NAME%' -ErrorAction SilentlyContinue){exit 1}"
IF NOT ERRORLEVEL 1 GOTO :VERSION
ECHO "%EXE%" laeuft noch. Bitte beenden und dann eine Taste druecken.
PAUSE >NUL
GOTO :WAITEXE

:VERSION
REM Versionsnummer: Haupt.Neben.Jahr.MonatTag
REM Nebenversion = hoechste vorhandene (aktuelle EXE und Backup) + 1
SET "MINOR="
FOR /F "usebackq delims=" %%M IN (`powershell -NoProfile -Command "$m=0; if(Test-Path -LiteralPath '%EXE%'){ $v=(Get-Item -LiteralPath '%EXE%').VersionInfo.FileVersion; if($v -match '^(\d+)\.(\d+)' -and [int]$Matches[1] -eq %MAJOR%){ $m=[int]$Matches[2]+1 } }; if(Test-Path -LiteralPath 'Backup'){ foreach($f in Get-ChildItem -LiteralPath 'Backup'){ if($f.Name -match ' v(\d+)\.(\d+)\.' -and [int]$Matches[1] -eq %MAJOR% -and [int]$Matches[2] -ge $m){ $m=[int]$Matches[2]+1 } } }; $m"`) DO SET "MINOR=%%M"
IF "%MINOR%"=="" GOTO :ERR_VERSION
FOR /F "usebackq delims=" %%V IN (`powershell -NoProfile -Command "Get-Date -Format 'yyyy.MMdd'"`) DO SET "DATEVER=%%V"
SET "VER=%MAJOR%.%MINOR%.%DATEVER%"
REM Angezeigte Version (Plakette, Liesmich, Release, Paket): nur Haupt.Neben
SET "SHORTVER=%MAJOR%.%MINOR%"
ECHO Neue Version: %SHORTVER% (Build %VER%)
ECHO.

REM Versionsdatei fuer den Compiler erzeugen
> "%SRCDIR%\VersionInfo.cs" ECHO [assembly: System.Reflection.AssemblyVersion("%VER%")]
>> "%SRCDIR%\VersionInfo.cs" ECHO [assembly: System.Reflection.AssemblyFileVersion("%VER%")]
>> "%SRCDIR%\VersionInfo.cs" ECHO [assembly: System.Reflection.AssemblyInformationalVersion("%VER%")]
>> "%SRCDIR%\VersionInfo.cs" ECHO namespace %NAMESPACE% { public static partial class AppInfo { public const string Version = "%VER%"; } }

REM Kompilieren (zuerst in eine neue Datei, die alte EXE bleibt bei Fehlern erhalten)
IF EXIST "%NEWEXE%" DEL /F /Q "%NEWEXE%"
ECHO Kompiliere %EXE% ...
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 "/out:%NEWEXE%" "/win32icon:%RESDIR%\%ICON%" "/resource:%RESDIR%\%ICON%,%ICON%" "/resource:%RESDIR%\GS-Logo.png,GS-Logo.png" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll %EXTRAREFS% "%SRCDIR%\*.cs" > Erstellen.log 2>&1
SET "RESULT=%ERRORLEVEL%"
TYPE Erstellen.log
IF NOT "%RESULT%"=="0" GOTO :ERR_BUILD

REM Bisherige EXE sichern, falls ihre Version noch keinen Ordner in Backup hat
IF NOT EXIST "%EXE%" GOTO :INSTALL
SET "OLDVER="
FOR /F "usebackq delims=" %%O IN (`powershell -NoProfile -Command "(Get-Item -LiteralPath '%EXE%').VersionInfo.FileVersion"`) DO SET "OLDVER=%%O"
IF "%OLDVER%"=="" SET "OLDVER=unbekannt"
SET "OLDDIR=Backup\%NAME% v%OLDVER%"
IF EXIST "%OLDDIR%\" GOTO :INSTALL
MKDIR "%OLDDIR%"
MOVE /Y "%EXE%" "%OLDDIR%\%EXE%" >NUL
IF ERRORLEVEL 1 GOTO :ERR_BACKUP
ECHO Backup der bisherigen EXE: %OLDDIR%

:INSTALL
MOVE /Y "%NEWEXE%" "%EXE%" >NUL
IF ERRORLEVEL 1 GOTO :ERR_INSTALL
COLOR A0
ECHO Erfolgreich erstellt: %EXE% (Version %SHORTVER%, Build %VER%)

REM Optionale projektspezifische Zusatzschritte hier einfuegen
REM Auswahl am Ende: ohne Antwort nach 10 Sekunden nur ein Testbau, bei /nopause immer.
REM Beim Release entstehen Paket (ZIP mit EXE, Liesmich.txt und Readme.txt) und signiertes Manifest
REM im Ordner Release (Schluessel und Skript in ..\Globale Signatur), ein aelteres Paket wird ersetzt.
REM Bilder fuer GitHub und Pruefung laufen danach in der Test-VM, nicht mehr auf diesem PC.
SET "VMTEST="
IF /I "%~1"=="/nopause" GOTO :NOPAKET
ECHO.
ECHO   1  Nur Testbau
ECHO   2  Release: Paket erstellen und signieren, danach Bilder und Pruefung in der Test-VM
CHOICE /C 12 /T 10 /D 1 /N /M "Auswahl (nach 10 s automatisch 1): "
REM Scheitert die Auswahl selbst (Rueckgabe 255), nur ein Testbau
IF ERRORLEVEL 3 GOTO :NOPAKET
IF NOT ERRORLEVEL 2 GOTO :NOPAKET

ECHO.
ECHO Erstelle und signiere das Release-Paket ...
SET "PAKETDIR=%CD%\Release"
SET "PAKETNAME=%NAME: =-%-%SHORTVER%.zip"
IF EXIST "%PAKETDIR%\" DEL /F /Q "%PAKETDIR%\*.*" >NUL 2>&1
IF NOT EXIST "%PAKETDIR%\" MKDIR "%PAKETDIR%"
powershell -NoProfile -Command "Compress-Archive -LiteralPath '%EXE%','Liesmich.txt','Readme.txt' -DestinationPath '%PAKETDIR%\%PAKETNAME%' -Force"
IF ERRORLEVEL 1 GOTO :ERR_PAKET
SET "SIGNIEREN=%~dp0..\Globale Signatur\Signieren.ps1"
powershell -NoProfile -ExecutionPolicy Bypass -File "%SIGNIEREN%" -Programm "%NAME%" -Version "%SHORTVER%" -Paket "%PAKETDIR%\%PAKETNAME%"
IF ERRORLEVEL 1 GOTO :ERR_PAKET
ECHO Release-Paket erstellt und signiert: Release\%PAKETNAME%
SET "VMTEST=1"
GOTO :NOPAKET

:ERR_PAKET
COLOR C0
SET "RESULT=1"
ECHO Fehler: Das Release-Paket konnte nicht erstellt oder signiert werden.
IF EXIST "%PAKETDIR%\" DEL /F /Q "%PAKETDIR%\*.*" >NUL 2>&1

:NOPAKET

REM Sicherung: komplettes Projekt nach Backup\<Projekt> v<Version>
SET "BAKDIR=Backup\%NAME% v%VER%"
ECHO.
ECHO Sichere nach %BAKDIR% ...
ROBOCOPY "%CD%" "%CD%\%BAKDIR%" /E /XD "%CD%\Backup" "%CD%\USMT" "%CD%\Release" /XF "%NEWEXE%" "Erstellen.log" /R:1 /W:1 /NFL /NDL /NJH /NJS /NP >NUL
IF ERRORLEVEL 8 GOTO :ERR_SNAPSHOT
ECHO Gesichert.

REM Release: Test-VM in einem eigenen Fenster starten (setzt die VM auf ihren Snapshot zurueck)
IF NOT DEFINED VMTEST GOTO :Ende
SET "VMSTART=%~dp0..\Globale Vorgaben\Werkzeuge\Test-VM starten.bat"
IF NOT EXIST "%VMSTART%" GOTO :NOVM
ECHO.
ECHO Test-VM wird gestartet: Bilder und Pruefung laufen dort von selbst.
START "Test-VM" CMD /C ""%VMSTART%" /programm "%NAME%""
GOTO :Ende

:NOVM
ECHO.
SET "OFFEN=1"& ECHO Hinweis: Test-VM starten.bat nicht gefunden. Das Paket ist fertig, Bilder und Pruefung fehlen noch.
GOTO :Ende

:ERR_INBACKUP
COLOR C0
SET "RESULT=1"
ECHO Fehler: Diese Erstellen.bat liegt in einer Sicherung - bitte die im Projektordner starten.
GOTO :Ende

:ERR_CSC
COLOR C0
SET "RESULT=1"
ECHO Fehler: csc.exe aus .NET Framework 4 wurde nicht gefunden.
GOTO :Ende

:ERR_VERSION
COLOR C0
SET "RESULT=1"
ECHO Fehler: Die neue Versionsnummer konnte nicht ermittelt werden.
GOTO :Ende

:ERR_BUILD
COLOR C0
ECHO.
ECHO Fehler beim Kompilieren - siehe Erstellen.log
GOTO :Ende

:ERR_BACKUP
COLOR C0
SET "RESULT=1"
ECHO Fehler: Die alte EXE konnte nicht nach Backup verschoben werden.
IF EXIST "%NEWEXE%" DEL /F /Q "%NEWEXE%"
GOTO :Ende

:ERR_INSTALL
COLOR C0
SET "RESULT=1"
ECHO Fehler: Die neue EXE konnte nicht an ihren Platz verschoben werden.
ECHO Sie liegt als "%NEWEXE%" im Projektordner.
GOTO :Ende

:ERR_SNAPSHOT
COLOR C0
SET "RESULT=1"
ECHO Sicherung fehlgeschlagen.

:Ende
ECHO.
REM Ohne Fehler und Hinweise schliesst sich das Fenster nach 10 Sekunden, sonst bleibt es offen
IF /I "%~1"=="/nopause" GOTO :Schluss
IF NOT "%RESULT%"=="0" SET "OFFEN=1"
IF DEFINED OFFEN PAUSE
IF DEFINED OFFEN GOTO :Schluss
ECHO Fertig. Dieses Fenster schliesst sich nach 10 Sekunden, mit einer Taste sofort.
"%SystemRoot%\System32\timeout.exe" /T 10 >NUL

:Schluss
ENDLOCAL & EXIT /B %RESULT%