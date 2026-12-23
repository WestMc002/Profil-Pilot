// Profil Pilot – Pfade: lange Pfade, bekannte Ordner, Prüfungen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ProfilPilot
{
    /// <summary>Pfade für Dateizugriffe mit \\?\ verlängern (Pfade über 260 Zeichen, z. B. tief verschachtelte Dokumente).</summary>
    internal static class LongPath
    {
        public static string L(string path)
        {
            if (string.IsNullOrEmpty(path)) return path;
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path;
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) return @"\\?\UNC\" + path.Substring(2);
            return @"\\?\" + path;
        }
    }

    /// <summary>Bekannte Ordner des angemeldeten Benutzers (auch wenn sie umgeleitet sind, z. B. nach OneDrive).</summary>
    internal static class KnownFolders
    {
        public static readonly Guid Desktop = new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
        public static readonly Guid Documents = new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
        public static readonly Guid Downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        public static readonly Guid Pictures = new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB");
        public static readonly Guid Music = new Guid("4BD8D571-6D19-48D3-BE97-422220080E43");
        public static readonly Guid Videos = new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC");

        [DllImport("shell32.dll")]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out IntPtr path);

        public static string Get(Guid id)
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(id, 0, IntPtr.Zero, out p) != 0 || p == IntPtr.Zero) return null;
                return Marshal.PtrToStringUni(p);
            }
            catch { return null; }
            finally { if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p); }
        }
    }

    internal static class Paths
    {
        /// <summary>Liegt path in parent (oder ist gleich)?</summary>
        public static bool IsInside(string path, string parent)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(parent)) return false;
            string a = Norm(path), b = Norm(parent);
            return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
        }

        public static bool Same(string a, string b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string Norm(string p)
        {
            try { p = Path.GetFullPath(p); } catch { }
            return p.TrimEnd('\\') + "\\";
        }

        /// <summary>Netzwerkpfad oder Netzlaufwerk? Im Zweifel ja (fail-closed).</summary>
        public static bool IsNetwork(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return true;
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path)));
                return d.DriveType == DriveType.Network || d.DriveType == DriveType.Unknown || d.DriveType == DriveType.NoRootDirectory;
            }
            catch { return true; }
        }

        /// <summary>
        /// Für automatische Zugriffe (Suche nach Sicherungen beim Start): nur lokale Pfade, in denen kein Pfadteil
        /// eine Umleitung (Reparse Point) ist. Im Zweifel nein.
        /// </summary>
        public static bool SafeToTouch(string path)
        {
            try
            {
                if (IsNetwork(path)) return false;
                string full = Path.GetFullPath(path);
                string root = Path.GetPathRoot(full);
                string current = root;
                foreach (string part in full.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    current = Path.Combine(current, part);
                    var di = new DirectoryInfo(current);
                    if (!di.Exists) return false;
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>Ordner selbst ist eine Umleitung (Verknüpfung, Junction)?</summary>
        public static bool IsReparse(string dir)
        {
            try { return (new DirectoryInfo(LongPath.L(dir)).Attributes & FileAttributes.ReparsePoint) != 0; }
            catch { return true; }
        }

        /// <summary>Freier Platz im Ziel (auch für Netzwerkpfade); -1 = unbekannt.</summary>
        public static long FreeSpace(string dir)
        {
            try
            {
                ulong free, total, totalFree;
                string probe = dir;
                while (!string.IsNullOrEmpty(probe) && !Directory.Exists(probe)) probe = Path.GetDirectoryName(probe);
                if (string.IsNullOrEmpty(probe)) return -1;
                if (GetDiskFreeSpaceEx(probe.EndsWith("\\") ? probe : probe + "\\", out free, out total, out totalFree)) return (long)free;
            }
            catch { }
            return -1;
        }

        /// <summary>
        /// BitLocker-Schutz eines Laufwerks über die Shell (ohne Adminrechte): true = verschlüsselt bzw. gesperrt,
        /// false = nicht verschlüsselt, null = unbekannt (z. B. kein BitLocker verfügbar). Nur im UI-Thread aufrufen.
        /// </summary>
        public static bool? BitLocker(string root)
        {
            object shell = null, folder = null, self = null;
            try
            {
                var t = Type.GetTypeFromProgID("Shell.Application");
                if (t == null) return null;
                shell = Activator.CreateInstance(t);
                folder = t.InvokeMember("NameSpace", BindingFlags.InvokeMethod, null, shell, new object[] { root });
                if (folder == null) return null;
                self = folder.GetType().InvokeMember("Self", BindingFlags.GetProperty, null, folder, null);
                if (self == null) return null;
                object v = self.GetType().InvokeMember("ExtendedProperty", BindingFlags.InvokeMethod, null, self, new object[] { "System.Volume.BitLockerProtection" });
                if (v == null) return null;
                int n = Convert.ToInt32(v);
                if (n == 1 || n == 3 || n == 6) return true;
                if (n == 2 || n == 4 || n == 5) return false;
                return null;
            }
            catch { return null; }
            finally
            {
                foreach (var o in new[] { self, folder, shell })
                    if (o != null && Marshal.IsComObject(o)) { try { Marshal.ReleaseComObject(o); } catch { } }
            }
        }

        // ---------------------------------------------------------------- Verknüpfungen

        private const uint NameSurrogate = 0x20000000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FindData
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string AltName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string name, out FindData data);

        [DllImport("kernel32.dll")]
        private static extern bool FindClose(IntPtr h);

        /// <summary>
        /// Verweist der Eintrag auf ein anderes Ziel (symbolische Verknüpfung, Junction, Bereitstellungspunkt)? Maßgeblich ist das
        /// Name-Surrogate-Bit des Reparse-Tags; Platzhalter von OneDrive, Deduplizierung usw. tragen Daten und gelten nicht als
        /// Verknüpfung. Im Zweifel ja.
        /// </summary>
        public static bool IsLink(string path, FileAttributes attributes)
        {
            if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
            try
            {
                FindData d;
                IntPtr h = FindFirstFileW(LongPath.L(path.TrimEnd('\\')), out d);
                if (h == new IntPtr(-1)) return true;
                FindClose(h);
                if ((d.Attributes & (uint)FileAttributes.ReparsePoint) == 0) return false;
                return (d.Reserved0 & NameSurrogate) != 0;
            }
            catch { return true; }
        }

        /// <summary>Wie <see cref="IsLink(string, FileAttributes)"/>, Attribute werden gelesen; fehlt der Eintrag: nein.</summary>
        public static bool IsLink(string path)
        {
            try
            {
                var a = File.GetAttributes(LongPath.L(path));
                return IsLink(path, a);
            }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch { return true; }
        }

        /// <summary>
        /// Führt der Pfad über eine Verknüpfung? Prüft jeden vorhandenen Pfadteil von der Wurzel an (ohne ihr zu folgen),
        /// den Pfad selbst eingeschlossen. Nicht vorhandene Teile am Ende zählen nicht. Im Zweifel ja. Ergebnis: der erste
        /// Pfadteil, der eine Verknüpfung ist (bzw. der Pfad selbst bei einem Fehler), sonst null.
        /// </summary>
        public static string LinkInChain(string path)
        {
            try
            {
                string full = Path.GetFullPath(path).TrimEnd('\\');
                string root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root)) return path;
                string cur = root.TrimEnd('\\');
                foreach (string part in full.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    cur = cur + "\\" + part;
                    FileAttributes a;
                    try { a = File.GetAttributes(LongPath.L(cur)); }
                    catch (FileNotFoundException) { return null; }
                    catch (DirectoryNotFoundException) { return null; }
                    if (IsLink(cur, a)) return cur;
                }
                return null;
            }
            catch { return path; }
        }

        // ---------------------------------------------------------------- Ordner gegen Austausch sperren

        [StructLayout(LayoutKind.Sequential)]
        private struct AttributeTagInfo
        {
            public uint Attributes;
            public uint ReparseTag;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, out AttributeTagInfo info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buffer, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetLongPathNameW(string shortPath, StringBuilder buffer, uint length);

        /// <summary>Tatsächlicher Pfad hinter einem geöffneten Handle (\\?\C:\… bzw. \\?\UNC\…), ohne abschließenden \; null bei Fehler.</summary>
        public static string FinalPath(SafeFileHandle h)
        {
            var sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n >= sb.Capacity)
            {
                sb = new StringBuilder((int)n + 1);
                n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            }
            if (n == 0 || n >= sb.Capacity) return null;
            return sb.ToString(0, (int)n).TrimEnd('\\');
        }

        /// <summary>
        /// Gibt es path unter root, ohne dass ein Teil darunter eine Verknüpfung ist? Jeder Pfadteil wird einzeln angesehen, und
        /// jeder Ordner davor bleibt dabei gesperrt (LockDir, geprüft am Handle). So wird nichts außerhalb von root berührt, auch
        /// wenn jemand gleichzeitig Ordner austauscht. true = vorhanden, false = nicht vorhanden, null = Verknüpfung oder unklar.
        /// </summary>
        public static bool? ExistsBelow(string root, string path)
        {
            var locks = new List<DirLock>();
            try
            {
                string full = Path.GetFullPath(path).TrimEnd('\\');
                if (!IsInside(full, root)) return null;
                Msg why;
                var top = LockDir(root, null, out why);
                if (top == null) return null;
                locks.Add(top);
                string current = top.Path.TrimEnd('\\');
                string[] parts = full.Substring(current.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < parts.Length; i++)
                {
                    current = current + "\\" + parts[i];
                    FileAttributes a;
                    try { a = File.GetAttributes(LongPath.L(current)); }
                    catch (FileNotFoundException) { return false; }
                    catch (DirectoryNotFoundException) { return false; }
                    if (IsLink(current, a)) return null;
                    if (i == parts.Length - 1) break;
                    var next = LockDir(current, top, out why);
                    if (next == null) return null;
                    locks.Add(next);
                }
                return true;
            }
            catch { return null; }
            finally
            {
                for (int i = locks.Count - 1; i >= 0; i--) locks[i].Dispose();
            }
        }

        /// <summary>
        /// Pfad zum Vergleichen auflösen: vollständig und mit ausgeschriebenen Kurznamen (8.3), auch wenn der Ordner selbst noch
        /// nicht existiert (dann zählt der nächste vorhandene darüber). Verknüpfungen braucht es hier nicht: In solche Ziele
        /// schreibt das Kopieren ohnehin nicht.
        /// </summary>
        public static string Resolve(string path)
        {
            string full = Path.GetFullPath(path).TrimEnd('\\'), current = full, rest = "";
            while (!string.IsNullOrEmpty(current) && current.Length > 3)
            {
                var sb = new StringBuilder(1024);
                uint n = GetLongPathNameW(LongPath.L(current), sb, (uint)sb.Capacity);
                if (n > 0 && n < sb.Capacity)
                {
                    string found = sb.ToString(0, (int)n);
                    if (found.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) found = @"\\" + found.Substring(8);
                    else if (found.StartsWith(@"\\?\", StringComparison.Ordinal)) found = found.Substring(4);
                    return rest.Length == 0 ? found.TrimEnd('\\') : Path.Combine(found, rest);
                }
                string leaf = Path.GetFileName(current);
                rest = rest.Length == 0 ? leaf : Path.Combine(leaf, rest);
                current = Path.GetDirectoryName(current);
            }
            return full;
        }

        /// <summary>Kurznamen (8.3) im Pfad ausschreiben; bei Fehler unverändert.</summary>
        private static string LongName(string path)
        {
            var sb = new StringBuilder(1024);
            uint n = GetLongPathNameW(LongPath.L(path), sb, (uint)sb.Capacity);
            if (n == 0 || n >= sb.Capacity) return LongPath.L(path);
            return sb.ToString(0, (int)n);
        }

        /// <summary>
        /// Ordner für die Dauer eines Vorgangs gegen Austausch sperren. Das Handle hat Lesezugriff, gibt das Löschen aber
        /// nicht frei: Solange es offen ist, kann niemand den Ordner löschen oder umbenennen, und NTFS benennt auch keinen
        /// übergeordneten Ordner um, unter dem etwas geöffnet ist. Nach dem Öffnen wird geprüft, dass das Handle wirklich
        /// auf diesen Pfad zeigt (kein Pfadteil ist eine Verknüpfung). Unter einer gehaltenen Sperre (parent) wird der
        /// tatsächliche Pfad mit dem der Sperre verglichen – das gilt auch für Netzlaufwerke und DFS. Ohne parent: auf
        /// lokalen Laufwerken genauer Vergleich, im Netzwerk die Prüfung jedes Pfadteils (Paths.LinkInChain).
        /// Ergebnis: Sperre oder null (Grund in problem).
        /// </summary>
        public static DirLock LockDir(string dir, DirLock parent, out Msg problem)
        {
            problem = null;
            string full;
            try
            {
                full = Path.GetFullPath(dir);
                if (full.Length > 3) full = full.TrimEnd('\\'); // Laufwerkswurzel bleibt „C:\“
            }
            catch { problem = Msg.Both("„{0}“ ist kein gültiger Pfad.", dir); return null; }
            string open = LongPath.L(full);
            // FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | SYNCHRONIZE; Freigabe Lesen und Schreiben, nicht Löschen;
            // OPEN_EXISTING; FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT (eine Verknüpfung selbst öffnen)
            var h = CreateFileW(open, 0x00100081, 3, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
            if (h.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 5)
                {
                    problem = Msg.Both("Zugriff auf „{0}“ verweigert.", full);
                    problem.Denied = true;
                    return null;
                }
                problem = err == 32 ? Msg.Both("„{0}“ lässt sich nicht sperren (wird gerade verwendet).", full) : Msg.Both("„{0}“ lässt sich nicht sperren (Fehler {1}).", full, err);
                return null;
            }
            bool ok = false;
            try
            {
                AttributeTagInfo info;
                if (!GetFileInformationByHandleEx(h, 9, out info, (uint)Marshal.SizeOf(typeof(AttributeTagInfo))) ||
                    (info.Attributes & (uint)FileAttributes.Directory) == 0)
                {
                    problem = Msg.Both("„{0}“ ist kein Ordner.", full);
                    return null;
                }
                if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 && (info.ReparseTag & NameSurrogate) != 0)
                {
                    problem = Msg.Both("„{0}“ ist eine Verknüpfung.", full);
                    return null;
                }
                string final = FinalPath(h);
                if (final == null) { problem = Msg.Both("„{0}“: tatsächlicher Pfad nicht ermittelbar.", full); return null; }
                bool match;
                if (parent != null)
                {
                    if (!IsInside(full, parent.Path) || Same(full, parent.Path)) { problem = Msg.Both("„{0}“ liegt nicht unter „{1}“.", full, parent.Path); return null; }
                    string rel = full.Substring(parent.Path.TrimEnd('\\').Length);
                    match = string.Equals(final, parent.Final + rel, StringComparison.OrdinalIgnoreCase);
                }
                else if (!IsNetwork(full))
                    match = string.Equals(final, LongName(full).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                else match = true; // Netzwerk: Ziel des Laufwerks bzw. DFS nicht vergleichbar – Pfadteile unten einzeln prüfen
                if (!match) { problem = Msg.Both("„{0}“ führt über eine Verknüpfung (tatsächlich: {1}).", full, final); return null; }
                // erst nach dem Sperren: Der Pfad kann sich jetzt nicht mehr ändern
                string link = LinkInChain(full);
                if (link != null) { problem = Msg.Both("„{0}“ ist eine Verknüpfung.", link); return null; }
                ok = true;
                return new DirLock(h, full, final);
            }
            finally { if (!ok) h.Dispose(); }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileTime(SafeFileHandle h, ref long created, IntPtr accessed, ref long written);

        /// <summary>Erstellungs- und Änderungszeit über das Handle setzen.</summary>
        public static void SetTimes(SafeFileHandle h, DateTime createdUtc, DateTime writtenUtc)
        {
            long c = createdUtc.ToFileTimeUtc(), w = writtenUtc.ToFileTimeUtc();
            if (!SetFileTime(h, ref c, IntPtr.Zero, ref w)) throw new MsgException(Msg.Both("Zeitstempel nicht gesetzt (Fehler {0}).", Marshal.GetLastWin32Error()));
        }

        /// <summary>Gehört die geöffnete Datei wirklich zum gesperrten Ordner (keine Verknüpfung auf etwas anderes)?</summary>
        public static bool FileIn(SafeFileHandle file, DirLock dir, string name)
        {
            string final = FinalPath(file);
            return final != null && string.Equals(final, dir.Final + "\\" + name, StringComparison.OrdinalIgnoreCase);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool GetDiskFreeSpaceEx(string dir, out ulong free, out ulong total, out ulong totalFree);

        /// <summary>Text für Ordner- und Dateinamen tauglich machen.</summary>
        public static string SafeName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "Benutzer";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
            s = s.Trim().TrimEnd('.');
            return s.Length == 0 ? "Benutzer" : s;
        }

        /// <summary>Größe lesbar: 1,2 GB.</summary>
        public static string Size(long bytes)
        {
            var c = CultureInfo.CurrentCulture;
            if (bytes < 0) return "?";
            if (bytes < 1024) return bytes.ToString("N0", c) + " Bytes";
            double v = bytes / 1024.0;
            if (v < 1024) return v.ToString("0", c) + " KB";
            v /= 1024;
            if (v < 1024) return v.ToString(v < 10 ? "0.0" : "0", c) + " MB";
            v /= 1024;
            return v.ToString(v < 100 ? "0.0" : "0", c) + " GB";
        }

        /// <summary>Anzahl mit Wort in Einzahl bzw. Mehrzahl (beide Sprachen, als string gilt die eingestellte).</summary>
        public static Msg Count(int n, string one, string many)
        {
            return Msg.Count(n, one, many);
        }
    }

    /// <summary>Angemeldeter Benutzer.</summary>
    /// <summary>Gesperrter Ordner (siehe <see cref="Paths.LockDir"/>); Dispose gibt ihn wieder frei.</summary>
    internal sealed class DirLock : IDisposable
    {
        private readonly SafeFileHandle _handle;
        /// <summary>Pfad, wie er verwendet wird (ohne abschließenden \, außer bei einer Laufwerkswurzel).</summary>
        public readonly string Path;
        /// <summary>Tatsächlicher Pfad laut Handle (\\?\…, ohne abschließenden \).</summary>
        public readonly string Final;

        public DirLock(SafeFileHandle handle, string path, string final)
        {
            _handle = handle;
            Path = path;
            Final = final;
        }

        public void Dispose() { _handle.Dispose(); }
    }

    internal static class CurrentUser
    {
        // Screenshots (Demo.Active): erfundenes Konto, kein echter Benutzer-, Rechner- oder Pfadname im Bild
        private const string DemoLogin = "mmuster", DemoSid = "S-1-5-21-1111111111-2222222222-3333333333-1105";

        public static string Name
        {
            get
            {
                if (Demo.Active) return (Demo.NewAccount ? "NEUEFIRMA\\" : "ALTEFIRMA\\") + DemoLogin;
                try { using (var id = WindowsIdentity.GetCurrent()) return id.Name; }
                catch { return Environment.UserDomainName + "\\" + Environment.UserName; }
            }
        }

        public static string Sid
        {
            get
            {
                if (Demo.Active) return Demo.NewAccount ? DemoSid.Replace("-1105", "-2207") : DemoSid;
                try { using (var id = WindowsIdentity.GetCurrent()) return id.User == null ? "" : id.User.Value; }
                catch { return ""; }
            }
        }

        public static string Profile
        {
            get { return Demo.Active ? @"C:\Users\" + DemoLogin + (Demo.NewAccount ? ".NEUEFIRMA" : "") : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); }
        }

        /// <summary>Anmeldename ohne Domäne (für Ordnernamen und Anzeige).</summary>
        public static string Login { get { return Demo.Active ? DemoLogin : Environment.UserName; } }

        /// <summary>Rechnername (für die Anzeige).</summary>
        public static string Computer { get { return Demo.Active ? "PC-BUERO-07" : Environment.MachineName; } }
    }
}
