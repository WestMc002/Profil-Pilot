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
    /// Begrenztes Lesen (globale Vorgabe vom 27.11.2026, Referenz: WindowGrid ab 1.72, Wake on LAN ab 1.81): die Datei
    /// einmal öffnen und die Grenze beim Lesen durchsetzen; ist sie größer, gilt sie als ungültig (null). Prüfen und
    /// Einlesen laufen danach über denselben Inhalt – nicht erst FileInfo.Length prüfen und dann erneut öffnen.
    /// </summary>
    internal static class SafeIo
    {
        /// <summary>
        /// Höchstens max Bytes lesen; null, wenn die Datei größer ist. Der Puffer wächst mit dem Inhalt (große Grenzen wie
        /// beim Bestand eines Hardlink-Speichers belegen nicht vorab so viel Speicher).
        /// </summary>
        public static byte[] ReadBytes(string path, int max)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var ms = new MemoryStream())
            {
                byte[] buf = new byte[81920];
                long total = 0;
                int n;
                while ((n = fs.Read(buf, 0, (int)Math.Min(buf.Length, (long)max + 1 - total))) > 0)
                {
                    ms.Write(buf, 0, n);
                    total += n;
                    if (total > max) return null;
                }
                return ms.ToArray();
            }
        }

        /// <summary>Text mit Grenze lesen (BOM wird erkannt, sonst die angegebene Codierung); null, wenn zu groß.</summary>
        public static string ReadText(string path, int max, Encoding encoding)
        {
            byte[] raw = ReadBytes(path, max);
            if (raw == null) return null;
            using (var r = new StreamReader(new MemoryStream(raw), encoding, true)) return r.ReadToEnd();
        }

        /// <summary>Wie ReadText, aber als Zeilen (Zeilenenden wie File.ReadAllLines); null, wenn zu groß.</summary>
        public static string[] ReadLines(string path, int max, Encoding encoding)
        {
            string text = ReadText(path, max, encoding);
            if (text == null) return null;
            var lines = new System.Collections.Generic.List<string>(text.Split('\n'));
            for (int i = 0; i < lines.Count; i++) if (lines[i].EndsWith("\r")) lines[i] = lines[i].Substring(0, lines[i].Length - 1);
            if (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
            return lines.ToArray();
        }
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
