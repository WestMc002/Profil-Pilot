// Profil Pilot – Pfade: lange Pfade, bekannte Ordner, Prüfungen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;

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

        public static string Count(int n, string one, string many)
        {
            return n.ToString("N0", CultureInfo.CurrentCulture) + " " + (n == 1 ? one : many);
        }
    }

    /// <summary>Angemeldeter Benutzer.</summary>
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
