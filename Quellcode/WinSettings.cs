// Profil Pilot – Windows-Einstellungen: Netzlaufwerke, Netzwerkdrucker, Desktop-Hintergrund
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ProfilPilot
{
    internal static class NetDrives
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private class NETRESOURCE
        {
            public int dwScope;
            public int dwType;
            public int dwDisplayType;
            public int dwUsage;
            public string lpLocalName;
            public string lpRemoteName;
            public string lpComment;
            public string lpProvider;
        }

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetAddConnection2(NETRESOURCE netResource, string password, string username, int flags);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        private static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

        private const int RESOURCETYPE_DISK = 1, CONNECT_UPDATE_PROFILE = 1;

        /// <summary>Verbundene und gespeicherte Netzlaufwerke: („Z:“, „\\server\freigabe“).</summary>
        public static List<KeyValuePair<string, string>> Read()
        {
            var l = new List<KeyValuePair<string, string>>();
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey("Network"))
                    if (k != null)
                        foreach (string name in k.GetSubKeyNames())
                            using (var sub = k.OpenSubKey(name))
                            {
                                string remote = sub == null ? null : sub.GetValue("RemotePath") as string;
                                string letter = name.ToUpperInvariant() + ":";
                                if (Valid(letter, remote)) l.Add(new KeyValuePair<string, string>(letter, remote));
                            }
            }
            catch { }
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Network) continue;
                    string letter = d.Name.Substring(0, 2).ToUpperInvariant();
                    if (l.Any(x => x.Key == letter)) continue;
                    var sb = new StringBuilder(1024);
                    int len = sb.Capacity;
                    if (WNetGetConnection(letter, sb, ref len) == 0 && Valid(letter, sb.ToString()))
                        l.Add(new KeyValuePair<string, string>(letter, sb.ToString()));
                }
            }
            catch { }
            return l.OrderBy(x => x.Key).ToList();
        }

        public static bool Valid(string letter, string remote)
        {
            if (string.IsNullOrEmpty(letter) || letter.Length != 2 || letter[1] != ':' || letter[0] < 'A' || letter[0] > 'Z') return false;
            return Printers.ValidUnc(remote);
        }

        public static string Write(List<KeyValuePair<string, string>> list)
        {
            var sb = new StringBuilder();
            sb.Append("# Netzlaufwerke (Laufwerk<Tab>Freigabe), erstellt von Profil Pilot\r\n");
            foreach (var x in list) sb.Append(x.Key).Append('\t').Append(x.Value).Append("\r\n");
            return sb.ToString();
        }

        public static List<KeyValuePair<string, string>> Parse(IEnumerable<string> lines)
        {
            var l = new List<KeyValuePair<string, string>>();
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int i = line.IndexOf('\t');
                if (i <= 0) continue;
                string letter = line.Substring(0, i).Trim().ToUpperInvariant(), remote = line.Substring(i + 1).Trim();
                if (Valid(letter, remote) && !l.Any(x => x.Key == letter)) l.Add(new KeyValuePair<string, string>(letter, remote));
                if (l.Count >= 26) break;
            }
            return l;
        }

        public static bool InUse(string letter)
        {
            try { return DriveInfo.GetDrives().Any(d => d.Name.StartsWith(letter, StringComparison.OrdinalIgnoreCase)); }
            catch { return true; }
        }

        /// <summary>Laufwerk dauerhaft verbinden (mit den Anmeldedaten des angemeldeten Benutzers). 0 = erfolgreich.</summary>
        public static int Connect(string letter, string remote)
        {
            var nr = new NETRESOURCE { dwType = RESOURCETYPE_DISK, lpLocalName = letter, lpRemoteName = remote };
            return WNetAddConnection2(nr, null, null, CONNECT_UPDATE_PROFILE);
        }
    }

    internal static class Printers
    {
        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool AddPrinterConnection(string name);

        [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDefaultPrinter(string name);

        /// <summary>Servername aus \\server\freigabe (klein geschrieben), sonst null.</summary>
        public static string Server(string unc)
        {
            if (!ValidUnc(unc)) return null;
            int sep = unc.IndexOf('\\', 2);
            return unc.Substring(2, sep - 2).ToLowerInvariant();
        }

        /// <summary>\\server\name, ohne Steuerzeichen, ohne Gerätepfade.</summary>
        public static bool ValidUnc(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 512 || !s.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
            if (s.Any(c => c < ' ' || c == '"' || c == '\u007f')) return false;
            int sep = s.IndexOf('\\', 2);
            return sep > 2 && sep < s.Length - 1;
        }

        /// <summary>Verbundene Netzwerkdrucker des Benutzers; def = Standarddrucker (auch lokal) oder null.</summary>
        public static List<string> Read(out string def)
        {
            var l = new List<string>();
            def = null;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Printers\Connections"))
                    if (k != null)
                        foreach (string name in k.GetSubKeyNames())
                        {
                            // Schlüssel „,,server,drucker“
                            var parts = name.Split(',');
                            if (parts.Length < 4) continue;
                            string unc = @"\\" + parts[2] + @"\" + string.Join(",", parts.Skip(3));
                            if (ValidUnc(unc) && !l.Contains(unc, StringComparer.OrdinalIgnoreCase)) l.Add(unc);
                        }
            }
            catch { }
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Windows"))
                {
                    string device = k == null ? null : k.GetValue("Device") as string;
                    if (!string.IsNullOrEmpty(device))
                    {
                        int i = device.IndexOf(",winspool", StringComparison.OrdinalIgnoreCase);
                        string name = i > 0 ? device.Substring(0, i) : device;
                        if (name.Length > 0 && name.Length <= 512 && !name.Any(c => c < ' ')) def = name;
                    }
                }
            }
            catch { }
            return l;
        }

        public static string Write(List<string> list, string def)
        {
            var sb = new StringBuilder();
            sb.Append("# Netzwerkdrucker, erstellt von Profil Pilot\r\n");
            foreach (string p in list) sb.Append(p).Append("\r\n");
            if (!string.IsNullOrEmpty(def)) sb.Append("Standard=").Append(def).Append("\r\n");
            return sb.ToString();
        }

        public static List<string> Parse(IEnumerable<string> lines, out string def)
        {
            var l = new List<string>();
            def = null;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (line.StartsWith("Standard=", StringComparison.OrdinalIgnoreCase))
                {
                    string v = line.Substring(9).Trim();
                    if (v.Length > 0 && v.Length <= 512 && !v.Any(c => c < ' ')) def = v;
                    continue;
                }
                if (ValidUnc(line) && !l.Contains(line, StringComparer.OrdinalIgnoreCase)) l.Add(line);
                if (l.Count >= 200) break;
            }
            return l;
        }

        /// <summary>Drucker verbinden (Treiber kommt vom Druckserver). 0 = erfolgreich, sonst Windows-Fehlercode.</summary>
        public static int Connect(string unc)
        {
            return AddPrinterConnection(unc) ? 0 : Marshal.GetLastWin32Error();
        }

        public static int SetDefault(string name)
        {
            return SetDefaultPrinter(name) ? 0 : Marshal.GetLastWin32Error();
        }

        /// <summary>Meldung von Windows zum Fehlercode (im Original), sonst „Fehler n“.</summary>
        public static Msg ErrorText(int code)
        {
            try { return Msg.Raw(new Win32Exception(code).Message + " (" + code + ")"); }
            catch { return Texte.Both(TextId.ErrorCode, code); }
        }
    }

    internal static class Wallpaper
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SystemParametersInfo(int action, int param, string value, int winIni);

        private const int SPI_SETDESKWALLPAPER = 0x14, SPIF_UPDATEINIFILE = 1, SPIF_SENDCHANGE = 2;
        public static readonly string[] Extensions = { ".jpg", ".jpeg", ".png", ".bmp" };
        public const long MaxSize = 64L * 1024 * 1024;

        /// <summary>Datei des aktuellen Hintergrundbilds oder null.</summary>
        public static string Current()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                {
                    string v = k == null ? null : k.GetValue("WallPaper") as string;
                    if (!string.IsNullOrEmpty(v) && File.Exists(v) && Extensions.Contains(Path.GetExtension(v).ToLowerInvariant())) return v;
                }
                // Windows legt eine Kopie des Bilds ab, auch wenn das Original nicht mehr da ist
                string t = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (File.Exists(t)) return t;
            }
            catch { }
            return null;
        }

        /// <summary>Anordnung (Füllen, Strecken …) als „WallpaperStyle;TileWallpaper“.</summary>
        public static string Style()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
                    if (k != null) return (k.GetValue("WallpaperStyle") as string ?? "") + ";" + (k.GetValue("TileWallpaper") as string ?? "");
            }
            catch { }
            return "";
        }

        public static bool Apply(string file, string style)
        {
            try
            {
                var parts = (style ?? "").Split(';');
                if (parts.Length == 2 && IsDigits(parts[0]) && IsDigits(parts[1]))
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", true))
                        if (k != null)
                        {
                            k.SetValue("WallpaperStyle", parts[0]);
                            k.SetValue("TileWallpaper", parts[1]);
                        }
            }
            catch { }
            return SystemParametersInfo(SPI_SETDESKWALLPAPER, 0, file, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
        }

        private static bool IsDigits(string s)
        {
            return s.Length > 0 && s.Length <= 2 && s.All(char.IsDigit);
        }
    }
}
