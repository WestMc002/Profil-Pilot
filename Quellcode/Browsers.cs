// Profil Pilot – Browser: Profile finden, Lesezeichen als HTML, Passwortseiten
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ProfilPilot
{
    internal static class Browsers
    {
        /// <summary>Firefox-Dateien mit den Lesezeichen (places.sqlite enthält Lesezeichen und Verlauf).</summary>
        public static readonly string[] FirefoxFiles = { "places.sqlite", "places.sqlite-wal", "favicons.sqlite", "favicons.sqlite-wal" };

        private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(250);
        private static readonly Regex ChromiumDir = new Regex(@"^(Default|Profile [0-9]{1,3})$", RegexOptions.CultureInvariant, RxTimeout);

        /// <summary>Gültiger Profilordner von Chrome/Edge („Default“, „Profile 1“ …)?</summary>
        public static bool IsChromiumDir(string name)
        {
            try { return ChromiumDir.IsMatch(name ?? ""); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        /// <summary>Profilordner von Chrome bzw. Edge mit Lesezeichen-Datei.</summary>
        public static List<string> ChromiumProfiles(string userData)
        {
            var l = new List<string>();
            try
            {
                if (!Directory.Exists(userData)) return l;
                foreach (var d in new DirectoryInfo(userData).EnumerateDirectories())
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0 || !IsChromiumDir(d.Name)) continue;
                    if (File.Exists(Path.Combine(d.FullName, "Bookmarks"))) l.Add(d.Name);
                }
            }
            catch { }
            l.Sort((a, b) => a == "Default" ? -1 : b == "Default" ? 1 : string.Compare(a, b, StringComparison.OrdinalIgnoreCase));
            return l;
        }

        /// <summary>Anzeigename eines Chrome-/Edge-Profils aus „Local State“ (sonst der Ordnername).</summary>
        public static string ChromiumProfileName(string userData, string dir)
        {
            try
            {
                string file = Path.Combine(userData, "Local State");
                var fi = new FileInfo(file);
                if (!fi.Exists) return dir;
                string text = SafeIo.ReadText(file, 16 * 1024 * 1024, Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                if (text == null) return dir;
                var root = Json.Parse(text) as Dictionary<string, object>;
                var profile = Json.Get(root, "profile") as Dictionary<string, object>;
                var cache = Json.Get(profile, "info_cache") as Dictionary<string, object>;
                var entry = Json.Get(cache, dir) as Dictionary<string, object>;
                string name = Json.Get(entry, "name") as string;
                return string.IsNullOrWhiteSpace(name) ? dir : Job.Clean(name).Trim();
            }
            catch { return dir; }
        }

        /// <summary>Firefox-Profilordner (vollständige Pfade) mit places.sqlite.</summary>
        public static List<string> FirefoxProfiles(string root)
        {
            var l = new List<string>();
            foreach (var p in FirefoxIni(root))
            {
                if (File.Exists(Path.Combine(p.Value, "places.sqlite")) && !l.Contains(p.Value, StringComparer.OrdinalIgnoreCase)) l.Add(p.Value);
            }
            return l;
        }

        /// <summary>Standardprofil von Firefox (vollständiger Pfad) oder null.</summary>
        public static string FirefoxDefault(string root)
        {
            var all = FirefoxIni(root);
            // „Install…“-Abschnitte nennen das Profil, das diese Firefox-Installation benutzt
            foreach (var p in all) if (p.Key == "install") return p.Value;
            foreach (var p in all) if (p.Key == "default") return p.Value;
            var any = all.Where(p => p.Key == "profile").Select(p => p.Value).ToList();
            return any.Count == 1 ? any[0] : null;
        }

        /// <summary>
        /// profiles.ini lesen. Ergebnis: (Art, Pfad) mit Art „install“, „default“ oder „profile“.
        /// Nur Profile innerhalb des Firefox-Ordners (relative Pfade ohne „..“), keine Verknüpfungen.
        /// </summary>
        private static List<KeyValuePair<string, string>> FirefoxIni(string root)
        {
            var result = new List<KeyValuePair<string, string>>();
            try
            {
                string ini = Path.Combine(root, "profiles.ini");
                var fi = new FileInfo(ini);
                if (!fi.Exists) return result;
                var iniLines = SafeIo.ReadLines(ini, 1024 * 1024, Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                if (iniLines == null) return result;
                string section = "";
                var values = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in iniLines)
                {
                    string line = raw.Trim();
                    if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2); continue; }
                    int i = line.IndexOf('=');
                    if (i <= 0 || section.Length == 0) continue;
                    Dictionary<string, string> d;
                    if (!values.TryGetValue(section, out d)) values[section] = d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                }
                foreach (var s in values)
                {
                    string v;
                    if (s.Key.StartsWith("Install", StringComparison.OrdinalIgnoreCase) && s.Value.TryGetValue("Default", out v))
                    {
                        string p = Resolve(root, v, true);
                        if (p != null) result.Add(new KeyValuePair<string, string>("install", p));
                    }
                }
                foreach (var s in values)
                {
                    string v;
                    if (!s.Key.StartsWith("Profile", StringComparison.OrdinalIgnoreCase) || !s.Value.TryGetValue("Path", out v)) continue;
                    string rel;
                    bool relative = !s.Value.TryGetValue("IsRelative", out rel) || rel == "1";
                    string p = Resolve(root, v, relative);
                    if (p == null) continue;
                    string def;
                    bool isDefault = s.Value.TryGetValue("Default", out def) && def == "1";
                    result.Add(new KeyValuePair<string, string>(isDefault ? "default" : "profile", p));
                }
            }
            catch { }
            return result;
        }

        private static string Resolve(string root, string value, bool relative)
        {
            if (string.IsNullOrEmpty(value) || !relative) return null; // absolute Profilpfade werden nicht übernommen
            string v = value.Replace('/', '\\');
            if (v.Contains("..") || Path.IsPathRooted(v)) return null;
            string full = Path.GetFullPath(Path.Combine(root, v));
            if (!Paths.IsInside(full, root) || !Directory.Exists(full) || Paths.IsReparse(full)) return null;
            return full;
        }

        /// <summary>
        /// Firefox einmal unsichtbar starten (-headless), damit es im neuen Profil sein Standardprofil anlegt; sobald
        /// places.sqlite da ist, wird genau dieser Prozess beendet. Ergebnis: Profilordner oder null.
        /// </summary>
        public static string CreateFirefoxProfile(string exe, string root, Job job)
        {
            if (string.IsNullOrEmpty(exe) || Running("firefox") || Usmt.IsElevated) return null; // Pfad aus HKCU: nie mit Adminrechten
            string profile = null;
            bool cancelled = false;
            using (var p = Process.Start(new ProcessStartInfo(exe, "-headless -no-remote about:blank")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            }))
            {
                if (p == null) return null;
                try
                {
                    var until = DateTime.UtcNow.AddSeconds(60);
                    while (DateTime.UtcNow < until)
                    {
                        if (job.Token.IsCancellationRequested) { cancelled = true; break; }
                        Thread.Sleep(500);
                        profile = FirefoxDefault(root);
                        if (profile != null && File.Exists(Path.Combine(profile, "places.sqlite")))
                        {
                            Thread.Sleep(3000); // Firefox die Datenbank fertig anlegen lassen
                            break;
                        }
                        if (p.HasExited) break;
                    }
                }
                finally
                {
                    try
                    {
                        if (!p.HasExited)
                        {
                            p.Kill();
                            p.WaitForExit(10000);
                        }
                    }
                    catch { }
                }
            }
            // die Inhaltsprozesse von Firefox beenden sich mit dem Hauptprozess
            for (int i = 0; i < 20 && Running("firefox"); i++) Thread.Sleep(500);
            if (cancelled) throw new OperationCanceledException();
            return profile != null && File.Exists(Path.Combine(profile, "places.sqlite")) ? profile : null;
        }

        /// <summary>Läuft der Browser in dieser Sitzung?</summary>
        public static bool Running(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return false;
            int session;
            using (var me = Process.GetCurrentProcess()) session = me.SessionId;
            bool found = false;
            foreach (var p in Process.GetProcessesByName(processName))
            {
                try { if (p.SessionId == session) found = true; }
                catch { }
                finally { p.Dispose(); }
            }
            return found;
        }

        /// <summary>Programmdatei aus „App Paths“ (z. B. chrome.exe) – nur lokale .exe, keine Netzwerkpfade.</summary>
        public static string FindExe(string exe)
        {
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (var b = RegistryKey.OpenBaseKey(hive, view))
                        using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                        {
                            string v = k == null ? null : k.GetValue("") as string;
                            if (string.IsNullOrWhiteSpace(v)) continue;
                            v = Environment.ExpandEnvironmentVariables(v.Trim().Trim('"'));
                            if (!v.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !Path.IsPathRooted(v)) continue;
                            if (Paths.IsNetwork(v) || !File.Exists(v)) continue;
                            if ((File.GetAttributes(v) & FileAttributes.ReparsePoint) != 0) continue;
                            return v;
                        }
                    }
                    catch { }
                }
            return null;
        }

        /// <summary>Browser mit einer Adresse starten (direkt, ohne Shell). Nie mit Administratorrechten.</summary>
        public static bool Open(string exe, string url)
        {
            if (Usmt.IsElevated) return false; // der Pfad kommt aus HKCU – mit Adminrechten nichts davon starten
            try
            {
                using (Process.Start(new ProcessStartInfo(exe, "\"" + url + "\"") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) })) { }
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>Lesezeichen von Chrome/Edge (Datei „Bookmarks“, JSON) zählen und als HTML zum Importieren schreiben.</summary>
    internal static class Bookmarks
    {
        private const long MaxSize = 64L * 1024 * 1024;

        private static Dictionary<string, object> Load(string jsonPath)
        {
            var fi = new FileInfo(LongPath.L(jsonPath));
            if (!fi.Exists) throw new MsgException(Msg.Both("Lesezeichen-Datei fehlt."));
            string text = SafeIo.ReadText(LongPath.L(jsonPath), (int)MaxSize, Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
            if (text == null) throw new MsgException(Msg.Both("Lesezeichen-Datei ist zu groß."));
            Dictionary<string, object> root;
            // Meldung des JSON-Lesers nicht weitergeben: Sie enthält den Inhalt der Datei (hier die Lesezeichen)
            try { root = Json.Parse(text) as Dictionary<string, object>; } catch (Exception) { root = null; }
            if (root == null) throw new MsgException(Msg.Both("Lesezeichen-Datei ist nicht lesbar."));
            return root;
        }

        public static int Count(string jsonPath)
        {
            try
            {
                int count = 0;
                Walk(Load(jsonPath), null, ref count);
                return count;
            }
            catch { return 0; }
        }

        /// <summary>HTML-Datei im Netscape-Format (importierbar in Chrome, Edge und Firefox). Ergebnis: Anzahl Lesezeichen.</summary>
        public static int ToHtml(string jsonPath, string htmlPath)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE NETSCAPE-Bookmark-file-1>\r\n");
            sb.Append("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\r\n");
            sb.Append("<TITLE>Bookmarks</TITLE>\r\n<H1>Bookmarks</H1>\r\n<DL><p>\r\n");
            int count = 0;
            Walk(Load(jsonPath), sb, ref count);
            sb.Append("</DL><p>\r\n");
            SafeFile.WriteText(LongPath.L(htmlPath), sb.ToString(), new UTF8Encoding(false));
            return count;
        }

        private static void Walk(Dictionary<string, object> root, StringBuilder sb, ref int count)
        {
            var roots = Json.Get(root, "roots") as Dictionary<string, object>;
            if (roots == null) throw new MsgException(Msg.Both("Lesezeichen-Datei hat keinen bekannten Aufbau."));
            foreach (string key in new[] { "bookmark_bar", "other", "synced" })
            {
                var node = Json.Get(roots, key) as Dictionary<string, object>;
                if (node != null) Folder(node, sb, key == "bookmark_bar", 0, ref count);
            }
        }

        private static void Folder(Dictionary<string, object> folder, StringBuilder sb, bool toolbar, int depth, ref int count)
        {
            if (depth > 100) return;
            var children = Json.Get(folder, "children") as IList;
            if (sb != null)
            {
                string name = Json.Get(folder, "name") as string ?? "";
                sb.Append("<DT><H3").Append(toolbar ? " PERSONAL_TOOLBAR_FOLDER=\"true\"" : "").Append('>').Append(Enc(name)).Append("</H3>\r\n<DL><p>\r\n");
            }
            if (children != null)
                foreach (var c in children)
                {
                    var node = c as Dictionary<string, object>;
                    if (node == null) continue;
                    string type = Json.Get(node, "type") as string;
                    if (type == "folder") Folder(node, sb, false, depth + 1, ref count);
                    else if (type == "url")
                    {
                        string url = Json.Get(node, "url") as string;
                        if (string.IsNullOrEmpty(url)) continue;
                        count++;
                        if (sb != null)
                            sb.Append("<DT><A HREF=\"").Append(Enc(url)).Append("\" ADD_DATE=\"").Append(UnixTime(Json.Get(node, "date_added") as string))
                              .Append("\">").Append(Enc(Json.Get(node, "name") as string ?? url)).Append("</A>\r\n");
                    }
                }
            if (sb != null) sb.Append("</DL><p>\r\n");
        }

        private static string Enc(string s)
        {
            return WebUtility.HtmlEncode(Job.Clean(s ?? ""));
        }

        /// <summary>Chrome-Zeit (Mikrosekunden seit 1601) in Unix-Sekunden.</summary>
        private static string UnixTime(string chrome)
        {
            long v;
            if (!long.TryParse(chrome, out v)) return "0";
            long unix = v / 1000000 - 11644473600L;
            return unix > 0 ? unix.ToString() : "0";
        }
    }

    internal static class Json
    {
        public static object Parse(string text)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; // Tiefe: Standardgrenze 100, nicht erhöhen
            return ser.DeserializeObject(text);
        }

        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v : null;
        }
    }
}
