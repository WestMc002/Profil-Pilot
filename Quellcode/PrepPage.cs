// Profil Pilot – Seite „Vor dem Umzug“: Reihenfolge, Passwörter der Browser, was sonst zu prüfen ist
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>
    /// Passwörter übernimmt Profil Pilot bewusst nicht selbst: Die Browser verschlüsseln sie an das Windows-Konto, und ein
    /// Programm, das sie ausliest, arbeitet wie Schadsoftware. Stattdessen führt die Seite zum Export und Import im Browser.
    /// </summary>
    internal sealed class PrepPage : Page
    {
        private readonly MainForm _main;

        public PrepPage(MainForm main, float scale) : base(scale, "Vor dem Umzug")
        {
            _main = main;

            var steps = new WrapLabel
            {
                Text = "1.  Im alten Profil: Passwörter aus den Browsern exportieren (siehe unten), dann „Sichern“.\r\n" +
                       "2.  Rechner in die neue Domäne aufnehmen und mit dem neuen Konto anmelden.\r\n" +
                       "3.  Profil Pilot starten und „Wiederherstellen“ – am besten, bevor Office und die Browser zum ersten Mal laufen. " +
                       "Ausnahme Firefox: einmal starten und wieder beenden, damit es ein Profil gibt.\r\n" +
                       "4.  Passwörter im Browser importieren, die Exportdatei löschen und einmal ab- und wieder anmelden."
            };
            var order = AddCard("Reihenfolge", (x, y, w) =>
            {
                steps.Location = new Point(x, y);
                return y + steps.Fit(w);
            });
            order.Controls.Add(steps);

            int found = 0;
            found += AddBrowser("Google Chrome", "chrome.exe", "chrome://password-manager/settings",
                "Exportieren: Passwortseite öffnen › „Passwörter exportieren“ › Datei speichern.\r\n" +
                "Importieren (neues Profil): Passwortseite öffnen › „Passwörter importieren“ › Datei wählen.");
            found += AddBrowser("Microsoft Edge", "msedge.exe", "edge://settings/passwords",
                "Exportieren: Passwortseite öffnen › „…“ (Weitere Aktionen) › „Kennwörter exportieren“.\r\n" +
                "Importieren (neues Profil): Passwortseite öffnen › „…“ › „Kennwörter importieren“.");
            found += AddBrowser("Mozilla Firefox", "firefox.exe", "about:logins",
                "Exportieren: Passwortseite öffnen › „…“ › „Zugangsdaten exportieren …“.\r\n" +
                "Importieren (neues Profil): Passwortseite öffnen › „…“ › „Aus Datei importieren …“.");
            if (found == 0)
            {
                var none = new WrapLabel { ForeColor = Ui.Muted, Text = "Weder Chrome noch Edge noch Firefox wurden gefunden." };
                var card = AddCard("Passwörter der Browser", (x, y, w) => { none.Location = new Point(x, y); return y + none.Fit(w); });
                card.Controls.Add(none);
            }

            var more = new WrapLabel
            {
                Text = "•  Outlook: Datendateien (.pst) sucht Profil Pilot im Profil und sichert sie mit; .pst-Dateien auf anderen Laufwerken von Hand sichern. Postfächer auf Exchange bzw. Microsoft 365 kommen von selbst.\r\n" +
                       "•  OneDrive: Dateien, die nur online liegen, lädt Profil Pilot nicht herunter – sie kommen im neuen Profil über OneDrive wieder.\r\n" +
                       "•  Programme werden nicht übertragen. Lizenzen und Anmeldungen (z. B. Fachsoftware) im neuen Profil prüfen.\r\n" +
                       "•  Zertifikate (z. B. für E-Mail-Verschlüsselung oder VPN) bei Bedarf in der Zertifikatsverwaltung mit eigenem Kennwort exportieren.\r\n" +
                       "•  Nicht übernommen werden: Taskleiste und Startmenü, gespeicherte Kennwörter von Windows. WLAN-Profile bleiben am Rechner.\r\n" +
                       "•  Den Domänenwechsel selbst (Rechner aus- und in die neue Domäne aufnehmen) macht Profil Pilot nicht.\r\n" +
                       "•  Statt nur der Daten das komplette Profil samt Programmeinstellungen umziehen: Seite „Komplettes Profil (USMT)“."
            };
            var check = AddCard("Außerdem prüfen", (x, y, w) => { more.Location = new Point(x, y); return y + more.Fit(w); });
            check.Controls.Add(more);
        }

        /// <summary>Karte für einen installierten Browser; Ergebnis 1, wenn er gefunden wurde.</summary>
        private int AddBrowser(string name, string exeName, string url, string text)
        {
            string exe = Browsers.FindExe(exeName);
            if (exe == null) return 0;
            var info = new WrapLabel
            {
                Text = text + "\r\n\r\nDie Exportdatei ist nicht verschlüsselt: nach dem Import löschen und nicht in der Sicherung liegen lassen. " +
                       "Einfacher, wenn vorhanden: im Browser mit dem Google- bzw. Microsoft-Konto anmelden und synchronisieren."
            };
            var button = new ModernButton("Passwortseite öffnen", MenuHelper.Key, false, k) { Margin = Padding.Empty };
            button.Click += (s, e) =>
            {
                if (!Browsers.Open(exe, url))
                    MessageBox.Show(_main, name + " konnte nicht gestartet werden.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var card = AddCard("Passwörter: " + name, (x, y, w) =>
            {
                info.Location = new Point(x, y);
                y += info.Fit(w) + S(12);
                button.Location = new Point(x, y);
                return y + button.Height;
            });
            card.Controls.Add(info);
            card.Controls.Add(button);
            return 1;
        }
    }
}
