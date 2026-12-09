// Profil Pilot – Startzeit von Prozessen über GetProcessTimes
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ProfilPilot
{
    /// <summary>
    /// Startzeit eines Prozesses (UTC-Ticks) über OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION) und GetProcessTimes
    /// (ab 1.30, globale Vorgabe „Startzeit fremder Prozesse“ vom 08.12.2026; Vorlage Sync Pilot 1.132).
    /// Process.StartTime braucht vollen Zugriff und scheitert bei Prozessen mit Administratorrechten; die Update-Skripte
    /// bilden den Wert ebenso (Get-PidStartTicks), damit beide Seiten vergleichbar sind.
    /// </summary>
    internal static class ProcessTimes
    {
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

        /// <summary>Startzeit dieser Instanz (UTC-Ticks), 0 wenn nicht lesbar.</summary>
        public static long Self()
        {
            return FromHandle(GetCurrentProcess());
        }

        /// <summary>Startzeit des Prozesses mit dieser ID (UTC-Ticks), 0 wenn er nicht läuft oder nicht lesbar ist.</summary>
        public static long Of(int pid)
        {
            if (pid <= 0) return 0;
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
            if (h == IntPtr.Zero) return 0;
            try { return FromHandle(h); }
            finally { CloseHandle(h); }
        }

        private static long FromHandle(IntPtr h)
        {
            try
            {
                long creation, exit, kernel, user;
                if (GetProcessTimes(h, out creation, out exit, out kernel, out user) && creation > 0)
                    return DateTime.FromFileTimeUtc(creation).Ticks;
            }
            catch { }
            return 0;
        }

        /// <summary>
        /// Läuft der Prozess mit dieser ID und Startzeit noch? Keine solche ID = beendet. Gleiche Startzeit = läuft, andere =
        /// beendet (ID neu vergeben). Ist die Startzeit nicht lesbar (oder 0 gespeichert), entscheidet der Name aus der
        /// Prozessliste (ohne Zugriffsrechte lesbar): Gehört die ID einem Programm, dessen Name nicht in names steht, gilt
        /// der gespeicherte Prozess als beendet; sonst als laufend (unklar).
        /// </summary>
        public static bool StillRunning(int pid, long start, params string[] names)
        {
            if (pid <= 0) return false;
            Process p;
            try { p = Process.GetProcessById(pid); }
            catch (ArgumentException) { return false; }
            catch { return true; }
            using (p)
            {
                try { if (p.HasExited) return false; } catch { }
                long now = Of(pid);
                if (start != 0 && now != 0) return now == start;
                string name = null;
                try { name = p.ProcessName; } catch { }
                if (name != null && names != null && names.Length > 0)
                {
                    foreach (string n in names)
                        if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return true;
                    return false; // ID gehört inzwischen einem anderen Programm
                }
                return true;
            }
        }
    }
}
