// Profil Pilot – laufender Vorgang: Fortschritt, Protokoll, Abbruch
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace ProfilPilot
{
    /// <summary>
    /// Zustand eines Sicherungs- bzw. Wiederherstellungslaufs. Der Arbeits-Thread schreibt, die Oberfläche liest
    /// alle 100 ms (Fortschritt, aktuelle Datei, neue Protokollzeilen).
    /// </summary>
    /// <summary>Zeile im Umzugsbericht: Eintrag, Ergebnis (OK, Hinweis, Fehler, übersprungen), Kurztext.</summary>
    internal sealed class ReportEntry
    {
        public string Name = "";
        public string Status = "";
        public string Text = "";
    }

    internal sealed class Job
    {
        public readonly CancellationTokenSource Cts = new CancellationTokenSource();
        public CancellationToken Token { get { return Cts.Token; } }

        private long _bytesDone, _bytesTotal;
        private int _filesDone, _filesTotal;
        public int Errors;
        public int Warnings;

        /// <summary>Aktueller Schritt (z. B. „Dokumente“) und aktuelle Datei.</summary>
        public volatile string Phase = "";
        public volatile string Current = "";
        /// <summary>Ordner der Sicherung (beim Sichern der neu angelegte, beim Wiederherstellen der gewählte).</summary>
        public volatile string Folder = "";
        /// <summary>Fortschritt in Prozent, wenn ein fremdes Programm (USMT) ihn meldet; -1 = nach Bytes und Dateien.</summary>
        public volatile int Percent = -1;
        /// <summary>Kurztext und „übersprungen“ für den Bericht, gesetzt vom laufenden Eintrag.</summary>
        public string Note;
        public bool Skipped;
        /// <summary>Server, mit denen sich Netzlaufwerke und Drucker verbinden dürfen (vor dem Start bestätigt); null = keine.</summary>
        public HashSet<string> Servers;

        public readonly ConcurrentQueue<string> Lines = new ConcurrentQueue<string>();
        /// <summary>Ergebnis je Eintrag für den Umzugsbericht (nur vom Arbeits-Thread geschrieben, gelesen nach dem Ende).</summary>
        public readonly List<ReportEntry> Entries = new List<ReportEntry>();
        /// <summary>Hinweise und Fehler im Wortlaut (für den Bericht).</summary>
        public readonly List<string> Problems = new List<string>();
        private readonly StringBuilder _all = new StringBuilder();
        private readonly object _lock = new object();

        public long BytesDone { get { return Interlocked.Read(ref _bytesDone); } }
        public long BytesTotal { get { return Interlocked.Read(ref _bytesTotal); } }
        public int FilesDone { get { return Thread.VolatileRead(ref _filesDone); } }
        public int FilesTotal { get { return Thread.VolatileRead(ref _filesTotal); } }

        public void SetTotal(long bytes, int files)
        {
            Interlocked.Exchange(ref _bytesTotal, bytes);
            Interlocked.Exchange(ref _filesTotal, files);
        }

        public void AddBytes(long n) { if (n != 0) Interlocked.Add(ref _bytesDone, n); }
        public void AddFiles(int n) { if (n != 0) Interlocked.Add(ref _filesDone, n); }

        /// <summary>
        /// Protokollzeile: in die Protokolldatei auf Deutsch (m.De), im Fenster in der eingestellten Sprache (m.Ui).
        /// Freie Texte (Pfade, Meldungen von Windows und USMT) über Log(string) – in beiden gleich.
        /// </summary>
        public void Log(Msg m)
        {
            string time = DateTime.Now.ToString("HH:mm:ss") + "  ";
            lock (_lock) _all.Append(time).Append(Clean(m.De)).Append("\r\n");
            Lines.Enqueue(time + Clean(m.Ui));
        }

        public void Log(string line)
        {
            Log(Msg.Raw(line));
        }

        public void Error(Msg m)
        {
            Interlocked.Increment(ref Errors);
            Log(Texte.Both(TextId.LogError, m));
            lock (_lock) if (Problems.Count < 200) Problems.Add(Texte.Get(TextId.ProblemError, Clean(m.Ui)));
        }

        public void Error(string line)
        {
            Error(Msg.Raw(line));
        }

        public void Warn(Msg m)
        {
            Interlocked.Increment(ref Warnings);
            Log(Texte.Both(TextId.LogNote, m));
            lock (_lock) if (Problems.Count < 200) Problems.Add(Texte.Get(TextId.ProblemNote, Clean(m.Ui)));
        }

        public void Warn(string line)
        {
            Warn(Msg.Raw(line));
        }

        public void Entry(string name, string status, string text)
        {
            lock (_lock) Entries.Add(new ReportEntry { Name = name, Status = status, Text = Clean(text) });
        }

        /// <summary>Ganzes Protokoll als Text.</summary>
        public string Text { get { lock (_lock) return _all.ToString(); } }

        /// <summary>Steuerzeichen (Zeilenumbrüche usw.) aus Text entfernen, z. B. aus Dateinamen in Protokollzeilen.</summary>
        public static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c < ' ' || c == (char)0x7F || c == (char)0x2028 || c == (char)0x2029 ? ' ' : c);
            return sb.ToString();
        }
    }
}
