// Profil Pilot – laufende Programme des Benutzers vor dem Sichern erkennen und auf Wunsch beenden
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace ProfilPilot
{
    /// <summary>Ein laufender Prozess eines Programms aus der Liste, über ein offenes Handle gebunden.</summary>
    internal sealed class RunningApp
    {
        public string Name;
        public int Pid;
        internal AppCheck.ProcHandle Handle;
    }

    /// <summary>
    /// Vor dem Sichern: Laufen Programme des zu sichernden Kontos, deren Dateien USMT sonst gesperrt vorfindet (Edge läuft oft
    /// unsichtbar im Hintergrund)? Erkannt werden nur Prozesse aus einer festen Liste, die genau diesem Konto gehören (Benutzer-SID
    /// aus dem Prozesstoken). Jeder Prozess bleibt über ein offenes Handle gebunden – die Prozess-ID kann bis zum Beenden nicht neu
    /// vergeben werden. Beenden nur nach Rückfrage und nur genau diese Prozesse: erst WM_CLOSE an ihre Fenster, nach 5 Sekunden
    /// TerminateProcess über das Handle.
    /// </summary>
    internal static class AppCheck
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "msedge", "Microsoft Edge" }, { "chrome", "Google Chrome" }, { "firefox", "Firefox" },
            { "outlook", "Outlook" }, { "winword", "Word" }, { "excel", "Excel" }, { "powerpnt", "PowerPoint" },
            { "onenote", "OneNote" }, { "msaccess", "Access" }, { "ms-teams", "Teams" }, { "teams", Texte.Get(TextId.TeamsClassic) }
        };

        private const uint QueryLimited = 0x1000, Synchronize = 0x00100000, Terminate = 0x0001;

        /// <summary>Laufende Programme aus der Liste, die dem Konto mit dieser SID gehören. Handles mit <see cref="Release"/> freigeben.</summary>
        public static List<RunningApp> Find(string sid)
        {
            var result = new List<RunningApp>();
            if (string.IsNullOrEmpty(sid)) return result;
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcesses())
            {
                try
                {
                    string label;
                    if (p.Id == me || !Names.TryGetValue(p.ProcessName, out label)) continue;
                    ProcHandle h = OpenProcess(QueryLimited | Synchronize | Terminate, false, p.Id);
                    if (h.IsInvalid) { h.Dispose(); continue; } // kein Zugriff: nicht beendbar, also auslassen
                    string owner = OwnerSid(h);
                    if (owner == null || !string.Equals(owner, sid, StringComparison.OrdinalIgnoreCase) || WaitForSingleObject(h, 0) == 0)
                    {
                        h.Dispose();
                        continue;
                    }
                    result.Add(new RunningApp { Name = label, Pid = p.Id, Handle = h });
                }
                catch { }
                finally { p.Dispose(); }
            }
            return result;
        }

        /// <summary>Kurzbeschreibung, z. B. „Microsoft Edge (5 Prozesse), Outlook“.</summary>
        public static string Describe(IEnumerable<RunningApp> apps)
        {
            return string.Join(", ", apps.GroupBy(a => a.Name).OrderBy(g => g.Key)
                .Select(g => g.Count() > 1 ? Texte.Get(TextId.Processes, g.Key, g.Count()) : g.Key));
        }

        /// <summary>
        /// Genau diese Prozesse beenden: WM_CLOSE an ihre sichtbaren Hauptfenster, höchstens 5 Sekunden warten, dann
        /// TerminateProcess über das gebundene Handle. Ergebnis: Prozesse, die danach noch laufen.
        /// </summary>
        public static List<RunningApp> End(List<RunningApp> apps)
        {
            var pids = new HashSet<uint>(apps.Select(a => (uint)a.Pid));
            EnumWindowsProc close = (hwnd, lParam) =>
            {
                uint pid;
                GetWindowThreadProcessId(hwnd, out pid);
                if (pids.Contains(pid) && IsWindowVisible(hwnd) && GetWindow(hwnd, 4) == IntPtr.Zero) // GW_OWNER
                    PostMessage(hwnd, 0x0010, IntPtr.Zero, IntPtr.Zero); // WM_CLOSE
                return true;
            };
            EnumWindows(close, IntPtr.Zero);
            GC.KeepAlive(close);
            var watch = Stopwatch.StartNew();
            foreach (var a in apps)
            {
                long left = 5000 - watch.ElapsedMilliseconds;
                WaitForSingleObject(a.Handle, left > 0 ? (uint)left : 0);
            }
            foreach (var a in apps)
                if (WaitForSingleObject(a.Handle, 0) != 0) TerminateProcess(a.Handle, 1);
            var still = new List<RunningApp>();
            foreach (var a in apps)
                if (WaitForSingleObject(a.Handle, 3000) != 0) still.Add(a);
            return still;
        }

        public static void Release(IEnumerable<RunningApp> apps)
        {
            foreach (var a in apps)
                if (a.Handle != null) a.Handle.Dispose();
        }

        /// <summary>Benutzer-SID aus dem Token des Prozesses (TokenUser), sonst null.</summary>
        private static string OwnerSid(ProcHandle process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, 0x0008, out token)) return null; // TOKEN_QUERY
            try
            {
                int size;
                GetTokenInformation(token, 1, IntPtr.Zero, 0, out size); // TokenUser
                if (size <= 0 || size > 4096) return null;
                IntPtr buffer = Marshal.AllocHGlobal(size);
                try
                {
                    if (!GetTokenInformation(token, 1, buffer, size, out size)) return null;
                    IntPtr sid = Marshal.ReadIntPtr(buffer); // TOKEN_USER.User.Sid
                    return new SecurityIdentifier(sid).Value;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            finally { CloseHandle(token); }
        }

        internal sealed class ProcHandle : SafeHandleZeroOrMinusOneIsInvalid
        {
            public ProcHandle() : base(true) { }
            protected override bool ReleaseHandle() { return CloseHandle(handle); }
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern ProcHandle OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")]
        private static extern uint WaitForSingleObject(ProcHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(ProcHandle handle, uint exitCode);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(ProcHandle process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    }
}
