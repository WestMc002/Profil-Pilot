// Profil Pilot – Seite „Vor dem Umzug“: Reihenfolge, Kennwörter der Browser, was sonst zu prüfen ist
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>
    /// Kennwörter übernimmt Profil Pilot bewusst nicht selbst: Die Browser verschlüsseln sie an das Windows-Konto, und ein
    /// Programm, das sie ausliest, arbeitet wie Schadsoftware. Stattdessen führt die Seite zum Export und Import im Browser.
    /// </summary>
    internal sealed class PrepPage : Page
    {
        private readonly MainForm _main;

        public PrepPage(MainForm main, float scale) : base(scale, L.T("Vor dem Umzug"))
        {
            _main = main;

            var steps = new WrapLabel
            {
                Text = L.T("1.  Im alten Profil: Kennwörter aus den Browsern exportieren (siehe unten), dann „Sichern“.\r\n2.  Rechner in die neue Domäne aufnehmen und mit dem neuen Konto anmelden.\r\n3.  Profil Pilot starten und „Wiederherstellen“ – am besten, bevor Office und die Browser zum ersten Mal laufen. Ausnahme Firefox: einmal starten und wieder beenden, damit es ein Profil gibt.\r\n4.  Kennwörter im Browser importieren, die Exportdatei löschen und einmal ab- und wieder anmelden.")
            };
            var order = AddCard(L.T("Reihenfolge"), (x, y, w) =>
            {
                steps.Location = new Point(x, y);
                return y + steps.Fit(w);
            });
            order.Controls.Add(steps);

            int found = 0;
            found += AddBrowser("Google Chrome", "chrome.exe", "chrome://password-manager/settings",
                L.T("Exportieren: Kennwortseite öffnen › „Passwörter exportieren“ › Datei speichern.\r\nImportieren (neues Profil): Kennwortseite öffnen › „Passwörter importieren“ › Datei wählen."));
            found += AddBrowser("Microsoft Edge", "msedge.exe", "edge://settings/passwords",
                L.T("Exportieren: Kennwortseite öffnen › „…“ (Weitere Aktionen) › „Kennwörter exportieren“.\r\nImportieren (neues Profil): Kennwortseite öffnen › „…“ › „Kennwörter importieren“."));
            found += AddBrowser("Mozilla Firefox", "firefox.exe", "about:logins",
                L.T("Exportieren: Kennwortseite öffnen › „…“ › „Zugangsdaten exportieren …“.\r\nImportieren (neues Profil): Kennwortseite öffnen › „…“ › „Aus Datei importieren …“."));
            if (found == 0)
            {
                var none = new WrapLabel { ForeColor = Ui.Muted, Text = L.T("Weder Chrome noch Edge noch Firefox wurden gefunden.") };
                var card = AddCard(L.T("Kennwörter der Browser"), (x, y, w) => { none.Location = new Point(x, y); return y + none.Fit(w); });
                card.Controls.Add(none);
            }

            var more = new WrapLabel
            {
                Text = L.T("•  Outlook: Datendateien (.pst) sucht Profil Pilot im Profil und sichert sie mit; .pst-Dateien auf anderen Laufwerken von Hand sichern. Postfächer auf Exchange bzw. Microsoft 365 kommen von selbst.\r\n•  OneDrive: Dateien, die nur online liegen, lädt Profil Pilot nicht herunter – sie kommen im neuen Profil über OneDrive wieder.\r\n•  Programme werden nicht übertragen. Lizenzen und Anmeldungen (z. B. Fachsoftware) im neuen Profil prüfen.\r\n•  Zertifikate (z. B. für E-Mail-Verschlüsselung oder VPN) bei Bedarf in der Zertifikatsverwaltung mit eigenem Kennwort exportieren.\r\n•  Nicht übernommen werden: Taskleiste und Startmenü, gespeicherte Kennwörter von Windows. WLAN-Profile bleiben am Rechner.\r\n•  Den Domänenwechsel selbst (Rechner aus- und in die neue Domäne aufnehmen) macht Profil Pilot nicht.\r\n•  Statt nur der Daten das komplette Profil samt Programmeinstellungen umziehen: Seite „Komplettes Profil (USMT)“.")
            };
            var check = AddCard(L.T("Außerdem prüfen"), (x, y, w) => { more.Location = new Point(x, y); return y + more.Fit(w); });
            check.Controls.Add(more);
        }

        /// <summary>Karte für einen installierten Browser; Ergebnis 1, wenn er gefunden wurde.</summary>
        private int AddBrowser(string name, string exeName, string url, string text)
        {
            string exe = Browsers.FindExe(exeName);
            if (exe == null) return 0;
            var info = new WrapLabel
            {
                Text = text + L.T("\r\n\r\nDie Exportdatei ist nicht verschlüsselt: nach dem Import löschen und nicht in der Sicherung liegen lassen. Einfacher, wenn vorhanden: im Browser mit dem Google- bzw. Microsoft-Konto anmelden und synchronisieren.")
            };
            bool copy = Usmt.IsElevated; // Browser nie mit Administratorrechten starten (Pfad aus HKCU): Adresse zum Einfügen anbieten
            if (copy) info.Text += L.F("\r\n\r\nProfil Pilot läuft mit Administratorrechten und startet den Browser deshalb nicht selbst. Bitte {0} öffnen und diese Adresse eingeben: {1}", name, url);
            var button = new ModernButton(copy ? L.T("Adresse kopieren") : L.T("Kennwortseite öffnen"), copy ? MenuHelper.Copy : MenuHelper.Key, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
            button.Click += (s, e) =>
            {
                if (copy)
                {
                    try { Clipboard.SetText(url); }
                    catch (Exception ex) { MessageBox.Show(_main, L.F("Die Adresse konnte nicht kopiert werden.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                    return;
                }
                if (!Browsers.Open(exe, url))
                    MessageBox.Show(_main, L.F("{0} konnte nicht gestartet werden.", name), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var card = AddCard(L.F("Kennwörter: {0}", name), (x, y, w) =>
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
