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

        public PrepPage(MainForm main, float scale) : base(scale, Texte.Get(TextId.NavPrep))
        {
            _main = main;

            var steps = new WrapLabel
            {
                Text = Texte.Get(TextId.PrepSteps)
            };
            var order = AddCard(Texte.Get(TextId.PrepOrder), (x, y, w) =>
            {
                steps.Location = new Point(x, y);
                return y + steps.Fit(w);
            });
            order.Controls.Add(steps);

            int found = 0;
            found += AddBrowser("Google Chrome", "chrome.exe", "chrome://password-manager/settings",
                Texte.Get(TextId.ChromePwHelp));
            found += AddBrowser("Microsoft Edge", "msedge.exe", "edge://settings/passwords",
                Texte.Get(TextId.EdgePwHelp));
            found += AddBrowser("Mozilla Firefox", "firefox.exe", "about:logins",
                Texte.Get(TextId.FirefoxPwHelp));
            if (found == 0)
            {
                var none = new WrapLabel { ForeColor = Ui.Muted, Text = Texte.Get(TextId.NoBrowserFound) };
                var card = AddCard(Texte.Get(TextId.BrowserPasswords), (x, y, w) => { none.Location = new Point(x, y); return y + none.Fit(w); });
                card.Controls.Add(none);
            }

            var more = new WrapLabel
            {
                Text = Texte.Get(TextId.PrepMore)
            };
            var check = AddCard(Texte.Get(TextId.PrepCheckAlso), (x, y, w) => { more.Location = new Point(x, y); return y + more.Fit(w); });
            check.Controls.Add(more);
        }

        /// <summary>Karte für einen installierten Browser; Ergebnis 1, wenn er gefunden wurde.</summary>
        private int AddBrowser(string name, string exeName, string url, string text)
        {
            string exe = Browsers.FindExe(exeName);
            if (exe == null) return 0;
            var info = new WrapLabel
            {
                Text = text + Texte.Get(TextId.ExportNotEncrypted)
            };
            var button = new ModernButton(Texte.Get(TextId.OpenPasswordPage), MenuHelper.Key, false, k) { Margin = Padding.Empty };
            button.Click += (s, e) =>
            {
                if (!Browsers.Open(exe, url))
                    MessageBox.Show(_main, Texte.Get(TextId.CouldNotStart, name), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var card = AddCard(Texte.Get(TextId.PasswordsFor, name), (x, y, w) =>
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
