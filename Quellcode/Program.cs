// Profil Pilot – Programmstart
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Profil Pilot")]
[assembly: AssemblyProduct("Profil Pilot")]
// Version (Haupt.Neben.Jahr.MonatTag) erzeugt Erstellen.bat in VersionInfo.cs (AppInfo.Version)
[assembly: AssemblyDescription("Profil Pilot")]
[assembly: AssemblyCopyright("© 2026 Günther Schoder")]

namespace ProfilPilot
{
    internal static class Program
    {
        private static Mutex _instance;

        [STAThread]
        private static int Main(string[] args)
        {
            // Lange Pfade (\\?\…) zulassen. Muss vor dem ersten Dateizugriff stehen, sonst gilt die alte Pfadbehandlung
            // (die EXE wird ohne Zielframework-Angabe gebaut und liefe sonst im Kompatibilitätsmodus von .NET 4.0).
            try
            {
                AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling", false);
                AppContext.SetSwitch("Switch.System.IO.BlockLongPaths", false);
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Screenshots mit Beispieldaten (hell und dunkel) für GitHub, z. B. aus der Erstellen.bat
            if (args.Length > 0 && string.Equals(args[0], "--screenshots", StringComparison.OrdinalIgnoreCase))
            {
                L.Set("de"); // Screenshots für GitHub immer deutsch
                string outDir = args.Length > 1 ? args[1] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Screenshots");
                return Demo.RunScreenshots(outDir) ? 0 : 1;
            }

            // Neustart durch das Update-Skript: „--nach-update [<Kennung>]“ (Kennung des Versuchs, 32 Hex-Zeichen).
            // Wie ein normaler Start; das Fenster meldet das Ergebnis. /tray wird angenommen, Profil Pilot hat aber keinen Infobereich.
            if (args.Length >= 1 && args.Length <= 3 && string.Equals(args[0], "--nach-update", StringComparison.OrdinalIgnoreCase))
            {
                MainForm.AfterUpdate = true;
                bool ok = true;
                for (int i = 1; i < args.Length; i++)
                {
                    if (args[i].Equals("/tray", StringComparison.OrdinalIgnoreCase)) continue;
                    if (i == 1 && UpdateCheck.IsAttemptId(args[i])) MainForm.UpdateAttemptId = args[i];
                    else ok = false;
                }
                if (!ok) { MainForm.AfterUpdate = false; MainForm.UpdateAttemptId = null; }
                args = new string[0];
            }

            // "--aktualisieren <Prozess-ID> <Kennung> [/tray]": Profil Pilot lief mit Administratorrechten und hat sich für das
            // Update mit normalen Rechten neu gestartet. Installiert wird ohne weitere Rückfrage nur, wenn der Updateauftrag der
            // alten Instanz über die Named Pipe mit dieser Kennung übernommen wurde (MainForm: UpdateCheck.AcceptRestart) und
            // ihr Ende feststeht; löst nie einen weiteren Neustart aus. Ohne Prozess-ID und Kennung wird nicht installiert.
            // /tray wird angenommen, Profil Pilot hat aber keinen Infobereich.
            if (args.Length >= 1 && args.Length <= 4 && string.Equals(args[0], "--aktualisieren", StringComparison.OrdinalIgnoreCase))
            {
                int pid;
                bool ok = args.Length >= 3 &&
                    int.TryParse(args[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out pid) && pid > 0 &&
                    UpdateCheck.IsAttemptId(args[2]) &&
                    (args.Length == 3 || args[3].Equals("/tray", StringComparison.OrdinalIgnoreCase));
                if (ok)
                {
                    MainForm.InstallNow = true;
                    MainForm.InstallNowWaitFor = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
                    MainForm.InstallNowToken = args[2];
                }
                else ErrorLog.Add("Update", "Aufruf mit --aktualisieren ohne gültige Prozess-ID und Kennung – es wird nicht installiert");
                args = new string[0];
            }

            // „--neustart“: nach dem Wechsel der Sprache neu gestartet (wartet wie ein Neustart auf die alte Instanz)
            bool languageRestart = false;
            if (args.Length == 1 && string.Equals(args[0], "--neustart", StringComparison.OrdinalIgnoreCase))
            {
                languageRestart = true;
                args = new string[0];
            }

            // Sprache früh setzen (auch für Meldungen vor dem Hauptfenster)
            var settings = Settings.Load();
            L.Set(settings.Language);

            // „--usmt <SID>“: Neustart mit Administratorrechten für die Seite „Komplettes Profil (USMT)“
            string usmtSid = null;
            if (args.Length == 2 && string.Equals(args[0], "--usmt", StringComparison.OrdinalIgnoreCase))
                usmtSid = Usmt.ValidSid(args[1]) ? args[1] : "";

            // Nur ein Fenster je Benutzer: ein zweiter Start holt das laufende Fenster nach vorne.
            // Beim Neustart mit Administratorrechten kurz warten, bis das bisherige Fenster zu ist.
            // Hat eine Instanz mit Administratorrechten die Sperre angelegt, kann eine normale Instanz sie nicht öffnen
            // (UnauthorizedAccessException, noch bevor gewartet wird). Bei einem Neustart („--aktualisieren“, „--nach-update“)
            // deshalb alle 200 ms erneut versuchen, höchstens 10 s, danach kein Start und ein Eintrag im Fehlerprotokoll;
            // ohne Neustart still beenden (globale Vorgabe vom 28.11.2026, Referenz: WindowGrid ab 1.73).
            bool first = false;
            bool restart = MainForm.AfterUpdate || MainForm.InstallNow || languageRestart;
            var waited = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    _instance = new Mutex(true, "Local\\ProfilPilot.Fenster", out first);
                    if (!first && (usmtSid != null || restart))
                    {
                        // Neustart (Adminrechte, nach dem Update bzw. für das Update): kurz warten, bis die alte Instanz ganz beendet ist
                        try { first = _instance.WaitOne(15000); }
                        catch (AbandonedMutexException) { first = true; }
                    }
                    break;
                }
                catch (UnauthorizedAccessException)
                {
                    // anderes Konto (Zustimmung mit einem anderen Administratorkonto): Mutex des Benutzers nicht zugänglich
                    if (usmtSid != null) { first = true; break; }
                    // Sperre einer Instanz mit Administratorrechten
                    if (!restart) { first = false; break; }
                    if (waited.ElapsedMilliseconds >= 10000)
                    {
                        ErrorLog.Add("Profil Pilot", "Nicht neu gestartet: Eine Instanz mit Administratorrechten hält nach 10 Sekunden noch die Einzelinstanz-Sperre.");
                        return 0;
                    }
                    Thread.Sleep(200);
                }
            }
            if (!first)
            {
                ActivateRunning();
                return 0;
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => ShowCrash(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => ShowCrash(e.ExceptionObject as Exception);

            if (!CheckSettings(ref settings)) return 0;
            Application.Run(new MainForm(settings, usmtSid));
            GC.KeepAlive(_instance);
            return 0;
        }

        /// <summary>
        /// Einstellungen vorhanden, aber nicht lesbar: fragen. Ohne ausdrückliches „Neu beginnen“ wird die Datei bis zum Neustart
        /// nicht geschrieben. Rückgabe: false = beenden.
        /// </summary>
        private static bool CheckSettings(ref Settings settings)
        {
            string problem = Settings.Problem;
            if (problem == null) return true;
            var answer = MessageBox.Choose(null, L.F("Die Einstellungen können nicht geladen werden.\r\n{0}\r\n\r\n{1}\r\n\r\n„Ohne Speichern weiter“: Die Datei bleibt unverändert und wird bis zum Neustart nicht geschrieben. Es gelten Standardwerte, automatische Updates laufen nicht.\r\n„Neu beginnen“: Profil Pilot fängt mit Standardwerten an, die alte Datei bleibt als Kopie im selben Ordner.", problem, Settings.FilePath),
                MessageBoxIcon.Warning, L.T("Neu beginnen"), L.T("Ohne Speichern weiter"), L.T("Beenden"), MessageBoxDefaultButton.Button2);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes)
            {
                try { settings = Settings.StartOver(); }
                catch (Exception ex)
                {
                    MessageBox.Show(L.F("Die alte Datei konnte nicht umbenannt werden: {0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            return true;
        }

        /// <summary>Unerwarteter Fehler: Details nach Fehler.log schreiben und kurz melden.</summary>
        private static void ShowCrash(Exception ex)
        {
            ErrorLog.AddBlock("Unerwarteter Fehler in Version " + AppInfo.Version, ex == null ? "Unbekannter Fehler" : ex.ToString());
            try
            {
                MessageBox.Show(L.F("Unerwarteter Fehler: {0}\r\n\r\nEinzelheiten stehen im Fehlerprotokoll.", ex == null ? L.T("unbekannt") : ex.Message),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        private static void ActivateRunning()
        {
            try
            {
                var me = Process.GetCurrentProcess();
                foreach (var p in Process.GetProcessesByName(me.ProcessName))
                {
                    using (p)
                    {
                        if (p.Id == me.Id || p.SessionId != me.SessionId || p.MainWindowHandle == IntPtr.Zero) continue;
                        if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                        SetForegroundWindow(p.MainWindowHandle);
                        return;
                    }
                }
            }
            catch { }
        }
    }
}
