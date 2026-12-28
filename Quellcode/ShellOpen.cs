// Profil Pilot – Dateien, Ordner und Adressen öffnen, als Administrator nur mit normalen Rechten über die Windows-Oberfläche
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>
    /// Öffnen, wenn Profil Pilot als Administrator läuft (Regel „Dateien, Ordner und Links als Administrator öffnen“ vom
    /// 26.12.2026, ab 1.46; Vorlage Sync Pilot 1.174, ShellOpen.cs, dazu ohne Warten im UI-Thread und mit
    /// Prüfung des tatsächlich benutzten Desktop-Prozesses): Die Windows-Oberfläche öffnet das Ziel, nachdem geprüft ist, dass sie selbst mit normalen Rechten im eigenen Benutzerkonto läuft. Editor, Explorer oder Browser
    /// bekommen so nur normale Rechte. Bis 1.45 startete Profil Pilot dafür explorer.exe selbst, das reicht nicht.
    /// </summary>
    internal static class ShellOpen
    {
        /// <summary>
        /// Ziele mit laufender Anfrage (nur UI-Thread), Wert true = Wartezeit abgelaufen. Ein Ziel bleibt eingetragen, bis die
        /// ursprüngliche Anfrage wirklich beendet ist: ein weiterer Klick startet nie eine zweite, sonst könnte es sich doppelt öffnen.
        /// </summary>
        private static readonly Dictionary<string, bool> Pending = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private const int WaitMs = 15000;

        /// <summary>
        /// Über die Windows-Oberfläche öffnen, im UI-Thread aufrufen. Kehrt sofort zurück: Prüfung und Start laufen auf einem
        /// eigenen Thread, damit das Fenster bei einem langsamen Explorer bedienbar bleibt; die Rückmeldung kommt danach im
        /// UI-Thread. Geht dieser Weg nicht, wird nichts geöffnet und der Grund gemeldet; läuft nur die Wartezeit ab, ist der
        /// Ausgang unklar (das Ziel kann sich noch öffnen): kein Fehler und kein zweiter Versuch.
        /// target steht in der Meldung; wirft keine Ausnahme.
        /// </summary>
        internal static async void AsNormalUser(string file, string args, string target)
        {
            bool late;
            if (Pending.TryGetValue(target, out late))
            {
                if (late) ShowWaiting(target); // nach der Wartezeit nicht stumm bleiben
                return;
            }
            Pending[target] = false;
            string problem = null;
            bool timeout = false;
            try
            {
                Task<string> work = Start(file, args);
                if (await Task.WhenAny(work, Task.Delay(WaitMs)) != work)
                {
                    timeout = true;
                    Pending[target] = true;
                    ShowWaiting(target);
                }
                problem = await work;
            }
            catch (Exception ex) { problem = ex.GetBaseException().Message; }
            Pending.Remove(target);
            if (problem == null) return;
            // lange nach dem Klick kein Fenster mehr aufmachen, der Hinweis kam schon
            if (timeout) ErrorLog.Add("Profil Pilot", "Verspätet nicht geöffnet: " + target + " – " + problem);
            else Show(L.F("Profil Pilot läuft mit Administratorrechten und hat Folgendes nicht geöffnet:\n{0}\n\nGrund: {1}\n\nBitte selbst öffnen oder Profil Pilot normal starten.", target, problem), MessageBoxIcon.Warning);
        }

        private static void ShowWaiting(string target)
        {
            Show(L.F("Windows hat noch nicht geantwortet. Vielleicht öffnet sich Folgendes noch:\n{0}\n\nBitte kurz warten, bevor es erneut versucht wird.", target), MessageBoxIcon.Information);
        }

        private static void Show(string text, MessageBoxIcon icon)
        {
            try { MessageBox.Show(text, Ui.AppName, MessageBoxButtons.OK, icon); }
            catch (Exception ex) { ErrorLog.Add("Profil Pilot", "Meldung zum Öffnen nicht angezeigt: " + ex.Message); } // z. B. beim Beenden
        }

        /// <summary>Prüfen und öffnen auf einem eigenen STA-Thread. Ergebnis: Grund, warum nicht geöffnet wurde, oder null.</summary>
        private static Task<string> Start(string file, string args)
        {
            var result = new TaskCompletionSource<string>();
            var t = new Thread(delegate ()
            {
                string problem;
                try
                {
                    // vor jedem Zugriff auf die Oberfläche: Konto und Rechte des angemeldeten Explorers
                    problem = Problem(GetShellWindow());
                    if (problem == null)
                        problem = ShellExecuteAsDesktopSta(file, args, Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                }
                catch (Exception ex) { problem = ex.GetBaseException().Message; }
                result.TrySetResult(problem);
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            return result.Task;
        }

        /// <summary>
        /// Darf über den Prozess dieses Fensters geöffnet werden? Grund oder null. Elevated zählt nur auf Systemen ganz ohne
        /// normale Rechte (Benutzerkontensteuerung aus, eingebauter Administrator); in beiden Fällen gehört die Oberfläche
        /// nachweislich zum eigenen Konto.
        /// </summary>
        private static string Problem(IntPtr window)
        {
            ShellState shell = ReadShell(window);
            if (shell == ShellState.Normal || (shell == ShellState.Elevated && NoUnelevatedRights())) return null;
            return shell == ShellState.OtherUser
                ? L.T("Profil Pilot läuft unter einem anderen Benutzerkonto als die Windows-Oberfläche.")
                : L.T("Die Windows-Oberfläche läuft nicht nachweislich mit normalen Rechten.");
        }

        /// <summary>
        /// Programm über den Explorer der Windows-Oberfläche starten (läuft dann mit dessen Rechten, also normal):
        /// ShellWindows → Desktop-Fenster → IShellBrowser → aktive Ansicht → Hintergrund-Objekt → Application
        /// (IShellDispatch2) → ShellExecute. Vor dem Start werden Konto und Rechte des Prozesses geprüft, zu dem genau diese
        /// Ansicht gehört (nicht nur die des Fensters aus GetShellWindow). Ergebnis: Grund oder null.
        /// </summary>
        private static string ShellExecuteAsDesktopSta(string file, string args, string dir)
        {
            object windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))); // ShellWindows
            try
            {
                object loc = 0x0000; // CSIDL_DESKTOP
                object root = null;  // VT_EMPTY
                int hwnd;
                object desktop = ((IShellWindows)windows).FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out hwnd, 1 /* SWFO_NEEDDISPATCH */);
                if (desktop == null) throw new InvalidOperationException("Desktop der Windows-Oberfläche nicht gefunden.");
                Guid sidBrowser = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"); // SID_STopLevelBrowser
                Guid iidBrowser = typeof(IShellBrowser).GUID;
                object browserObj = ((IServiceProvider)desktop).QueryService(ref sidBrowser, ref iidBrowser);
                IShellView view;
                ((IShellBrowser)browserObj).QueryActiveShellView(out view);
                IntPtr window;
                view.GetWindow(out window);
                string problem = Problem(window);
                if (problem != null) return problem;
                Guid iidDispatch = new Guid("00020400-0000-0000-C000-000000000046"); // IDispatch
                object background;
                view.GetItemObject(0 /* SVGIO_BACKGROUND */, ref iidDispatch, out background);
                // IShellFolderViewDual.Application → IShellDispatch2.ShellExecute (spätes Binden über IDispatch, ohne „dynamic“)
                object shell = background.GetType().InvokeMember("Application", System.Reflection.BindingFlags.GetProperty, null, background, null);
                AllowSetForegroundWindow(-1); // das neue Fenster darf nach vorne
                shell.GetType().InvokeMember("ShellExecute", System.Reflection.BindingFlags.InvokeMethod, null, shell,
                    new object[] { file, args, dir, "open", 1 /* SW_SHOWNORMAL */ });
                return null;
            }
            finally { Marshal.FinalReleaseComObject(windows); }
        }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IShellWindows
        {
            [DispId(0x60020008)]
            [return: MarshalAs(UnmanagedType.IDispatch)]
            object FindWindowSW(ref object pvarLoc, ref object pvarLocRoot, int swClass, out int phwnd, int swfwOptions);
        }

        [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IServiceProvider
        {
            [return: MarshalAs(UnmanagedType.IUnknown)]
            object QueryService(ref Guid guidService, ref Guid riid);
        }

        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellBrowser
        {
            void GetWindow(out IntPtr hwnd);                          // IOleWindow
            void ContextSensitiveHelp(bool enter);
            void InsertMenusSB(IntPtr a, IntPtr b);
            void SetMenuSB(IntPtr a, IntPtr b, IntPtr c);
            void RemoveMenusSB(IntPtr a);
            void SetStatusTextSB(IntPtr a);
            void EnableModelessSB(bool a);
            void TranslateAcceleratorSB(IntPtr a, short b);
            void BrowseObject(IntPtr a, uint b);
            void GetViewStateStream(uint a, out IntPtr b);
            void GetControlWindow(uint a, out IntPtr b);
            void SendControlMsg(uint a, uint b, IntPtr c, IntPtr d, out IntPtr e);
            void QueryActiveShellView(out IShellView view);
        }

        [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellView
        {
            void GetWindow(out IntPtr hwnd);                          // IOleWindow
            void ContextSensitiveHelp(bool enter);
            void TranslateAccelerator(IntPtr a);
            void EnableModeless(bool a);
            void UIActivate(uint a);
            void Refresh();
            void CreateViewWindow(IntPtr a, IntPtr b, IntPtr c, IntPtr d, out IntPtr e);
            void DestroyViewWindow();
            void GetCurrentInfo(IntPtr a);
            void AddPropertySheetPages(uint a, IntPtr b, IntPtr c);
            void SaveViewState();
            void SelectItem(IntPtr a, uint b);
            void GetItemObject(uint uItem, ref Guid riid, [MarshalAs(UnmanagedType.IDispatch)] out object ppv);
        }

        private enum ShellState
        {
            /// <summary>Keine Oberfläche oder etwas nicht lesbar: nie öffnen.</summary>
            Unknown,
            /// <summary>Gehört zu einem anderen Benutzerkonto: nie öffnen, auch nicht auf Systemen ohne normale Rechte.</summary>
            OtherUser,
            /// <summary>Eigenes Konto, normale Rechte.</summary>
            Normal,
            /// <summary>Eigenes Konto, Administratorrechte.</summary>
            Elevated
        }

        /// <summary>
        /// Zu welchem Konto gehört der Prozess dieses Fensters der Windows-Oberfläche, und mit welchen Rechten läuft er? Zuerst das Konto, dann
        /// die Rechte: Normal und Elevated gibt es nur bei nachgewiesen gleichem Konto. Das Token wird nur gelesen
        /// (TOKEN_QUERY: Benutzer-SID und Erhöhung), nicht kopiert oder verwendet.
        /// </summary>
        private static ShellState ReadShell(IntPtr shell)
        {
            IntPtr proc = IntPtr.Zero, token = IntPtr.Zero, buffer = IntPtr.Zero;
            try
            {
                if (shell == IntPtr.Zero) return ShellState.Unknown;
                uint pid;
                GetWindowThreadProcessId(shell, out pid);
                if (pid == 0) return ShellState.Unknown;
                proc = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
                if (proc == IntPtr.Zero) return ShellState.Unknown;
                if (!OpenProcessToken(proc, 0x0008, out token)) { token = IntPtr.Zero; return ShellState.Unknown; } // TOKEN_QUERY

                // 1. Konto: Benutzer-SID der Oberfläche (TokenUser) mit dem eigenen Konto vergleichen
                int len;
                GetTokenInformation(token, 1, IntPtr.Zero, 0, out len);
                if (len <= 0 || len >= 4096) return ShellState.Unknown;
                buffer = Marshal.AllocHGlobal(len);
                if (!GetTokenInformation(token, 1, buffer, len, out len)) return ShellState.Unknown;
                System.Security.Principal.SecurityIdentifier shellSid = new System.Security.Principal.SecurityIdentifier(Marshal.ReadIntPtr(buffer));
                using (System.Security.Principal.WindowsIdentity me = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    if (me.User == null) return ShellState.Unknown;
                    if (!shellSid.Equals(me.User)) return ShellState.OtherUser;
                }

                // 2. Rechte (TokenElevation)
                int elevated;
                if (!GetTokenInformation(token, 20, out elevated, 4, out len)) return ShellState.Unknown;
                return elevated == 0 ? ShellState.Normal : ShellState.Elevated;
            }
            catch { return ShellState.Unknown; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                if (token != IntPtr.Zero) CloseHandle(token);
                if (proc != IntPtr.Zero) CloseHandle(proc);
            }
        }

        /// <summary>Gibt es auf diesem System nachweislich keine normalen Rechte für das aktuelle Konto? Im Zweifel false.</summary>
        private static bool NoUnelevatedRights()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System"))
                {
                    if (key == null) return false;
                    object lua = key.GetValue("EnableLUA");
                    if (lua is int && (int)lua == 0) return true; // Benutzerkontensteuerung aus
                    if (!(lua is int)) return false;              // unklar
                    using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    {
                        System.Security.Principal.SecurityIdentifier sid = id.User;
                        // eingebautes Konto „Administrator“: Konto-SID (S-1-5-21-…) mit RID 500
                        bool builtin = sid != null && sid.IsAccountSid() && sid.Value.EndsWith("-500", StringComparison.Ordinal);
                        if (!builtin) return false;
                        object filter = key.GetValue("FilterAdministratorToken");
                        if (filter == null) return true;          // Standard: kein Filter
                        return filter is int && (int)filter == 0;
                    }
                }
            }
            catch { return false; }
        }

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);
        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returned);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);
    }
}
