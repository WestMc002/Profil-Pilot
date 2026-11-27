// Profil Pilot – Fehlerprotokoll und Zeitlimit für Regex-Prüfungen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text;

namespace ProfilPilot
{
    /// <summary>
    /// Zeitlimit für Regex-Prüfungen fremder Daten (Dateien, Sicherungen, Netz): 250 ms. Eine Zeitüberschreitung
    /// (RegexMatchTimeoutException) gilt als „nicht eindeutig prüfbar“ und führt zur Ablehnung.
    /// </summary>
    internal static class Rx
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);
    }

    /// <summary>
    /// Fehlerprotokoll in %LOCALAPPDATA%\Profil Pilot\Fehler.log (Technisches zu Updates und unerwarteten Fehlern).
    /// Ab 256 KB wird es in Fehler.alt.log umbenannt statt eingelesen und gekürzt.
    /// </summary>
    internal static class ErrorLog
    {
        private static readonly object Sync = new object();

        /// <summary>Beim Erstellen der Screenshots nichts schreiben.</summary>
        public static bool Disabled;

        public static string FilePath { get { return Path.Combine(Settings.Folder, "Fehler.log"); } }

        public static void Add(string source, string text)
        {
            if (Disabled) return;
            string line = DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "  " + Job.Clean(source ?? "") + ": " + Job.Clean(text ?? "");
            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(Settings.Folder);
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 256 * 1024)
                    {
                        string old = Path.Combine(Settings.Folder, "Fehler.alt.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, line + "\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }

        /// <summary>Längeren Text (z. B. Ausnahme mit Stapel) als Block anhängen.</summary>
        public static void AddBlock(string header, string text)
        {
            if (Disabled) return;
            lock (Sync)
            {
                try
                {
                    Directory.CreateDirectory(Settings.Folder);
                    var fi = new FileInfo(FilePath);
                    if (fi.Exists && fi.Length > 256 * 1024)
                    {
                        string old = Path.Combine(Settings.Folder, "Fehler.alt.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(FilePath, old);
                    }
                    File.AppendAllText(FilePath, DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") + "  " + header + "\r\n" + text + "\r\n\r\n", Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}
