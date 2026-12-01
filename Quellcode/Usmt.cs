// Profil Pilot – USMT (User State Migration Tool von Microsoft): finden, geschützt bereitstellen, ausführen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ProfilPilot
{
    /// <summary>Benutzerprofil auf diesem PC.</summary>
    internal sealed class LocalProfile
    {
        public string Sid = "";
        public string Account = "";
        public string Path = "";
        /// <summary>Profil ist gerade geladen (Benutzer angemeldet).</summary>
        public bool Loaded;

        public string Display
        {
            get { return (Account.Length > 0 ? Account : Sid) + "  (" + Path + ")" + (Loaded ? " – angemeldet" : ""); }
        }
    }

    /// <summary>Angaben zur USMT-Sicherung, von Profil Pilot neben den Speicher gelegt (Profil Pilot USMT.ini).</summary>
    internal sealed class UsmtInfo
    {
        public string Account = "";
        public string Sid = "";
        public string Computer = "";
        public string ProfilePath = "";
        public DateTime Date = DateTime.Now;
        public bool Hardlink;
        public bool Complete;
        public bool Encrypted;
        public bool Config;
        /// <summary>Profil Pilot hat den Speicherort selbst als eigenen Ordner nur für USMT angelegt.</summary>
        public bool Created;

        public void Save(string store)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("[Profil Pilot USMT]\r\nFormat=1\r\n");
            sb.Append("Programmversion=").Append(AppInfo.Version).Append("\r\n");
            sb.Append("Benutzer=").Append(Job.Clean(Account)).Append("\r\n");
            sb.Append("SID=").Append(Job.Clean(Sid)).Append("\r\n");
            sb.Append("Rechner=").Append(Job.Clean(Computer)).Append("\r\n");
            sb.Append("Profilordner=").Append(Job.Clean(ProfilePath)).Append("\r\n");
            sb.Append("Datum=").Append(Date.ToString("yyyy-MM-ddTHH:mm:ss", c)).Append("\r\n");
            sb.Append("Hardlink=").Append(Hardlink ? "1" : "0").Append("\r\n");
            sb.Append("Vollstaendig=").Append(Complete ? "1" : "0").Append("\r\n");
            sb.Append("Verschluesselt=").Append(Encrypted ? "1" : "0").Append("\r\n");
            sb.Append("Umfang=").Append(Config ? "angepasst" : "alles").Append("\r\n");
            sb.Append("Angelegt=").Append(Created ? "1" : "0").Append("\r\n");
            Usmt.WriteNew(System.IO.Path.Combine(store, Usmt.InfoFile), new UTF8Encoding(false).GetBytes(sb.ToString()));
        }

        public static UsmtInfo Load(string store)
        {
            try
            {
                string p = System.IO.Path.Combine(store, Usmt.InfoFile);
                var fi = new FileInfo(p);
                if (!fi.Exists) return null;
                var lines = SafeIo.ReadLines(p, 64 * 1024, Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                if (lines == null) return null;
                var u = new UsmtInfo();
                foreach (string raw in lines)
                {
                    int i = raw.IndexOf('=');
                    if (i <= 0) continue;
                    string k = raw.Substring(0, i).Trim(), v = Job.Clean(raw.Substring(i + 1).Trim());
                    if (v.Length > 512) continue;
                    switch (k)
                    {
                        case "Benutzer": u.Account = Usmt.ValidAccount(v) ? v : ""; break;
                        case "SID": u.Sid = v; break;
                        case "Rechner": u.Computer = v; break;
                        case "Profilordner": u.ProfilePath = v; break;
                        case "Datum":
                            DateTime d;
                            if (DateTime.TryParseExact(v, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) u.Date = d;
                            break;
                        case "Hardlink": u.Hardlink = v == "1"; break;
                        case "Vollstaendig": u.Complete = v == "1"; break;
                        case "Verschluesselt": u.Encrypted = v == "1"; break;
                        case "Umfang": u.Config = v == "angepasst"; break;
                        case "Angelegt": u.Created = v == "1"; break;
                    }
                }
                return u;
            }
            catch { return null; }
        }
    }

    internal static class Usmt
    {
        public const string InfoFile = "Profil Pilot USMT.ini";
        /// <summary>Bestand eines Hardlink-Speichers nach dem Sichern (alle Einträge unter „USMT“), für das spätere Löschen.</summary>
        public const string StockFile = "Profil Pilot Bestand.txt";

        /// <summary>
        /// Datei im Speicherort schreiben, ohne einer Umleitung zu folgen: erst vollständig unter einem neuen, zufälligen
        /// Namen anlegen (CreateNew), dann die vorhandene Datei in einem Schritt ersetzen. Ist der Eintrag eine Verknüpfung,
        /// wird abgebrochen.
        /// </summary>
        public static void WriteNew(string path, byte[] data)
        {
            if (Paths.IsLink(path)) throw new IOException("„" + path + "“ ist eine Verknüpfung.");
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".neu";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
                tmp = null;
            }
            finally { if (tmp != null) try { File.Delete(tmp); } catch { } }
        }
        public const string LogFolder = "Protokolle";
        private const string WorkPrefix = "Profil Pilot USMT-";
        private const long MaxToolBytes = 512L * 1024 * 1024;
        private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(250);
        private static readonly Regex AccountRx = new Regex(@"^[^\\/""\[\]:;|=,+*?<>@\x00-\x1f]{1,64}\\[^\\/""\[\]:;|=,+*?<>@\x00-\x1f]{1,104}$", RegexOptions.CultureInvariant, RxTimeout);
        private static readonly Regex SidRx = new Regex(@"^S-1-5-21(-[0-9]{1,10}){3,4}$", RegexOptions.CultureInvariant, RxTimeout);

        public static bool IsElevated
        {
            get
            {
                try { using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
                catch { return false; }
            }
        }

        /// <summary>Konto in der Form DOMÄNE\Benutzer (ohne Anführungszeichen und Sonderzeichen).</summary>
        public static bool ValidAccount(string s)
        {
            try { return !string.IsNullOrEmpty(s) && AccountRx.IsMatch(s) && s == s.Trim(); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        public static bool ValidSid(string s)
        {
            try { return !string.IsNullOrEmpty(s) && SidRx.IsMatch(s); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        // ================================================================== USMT finden

        /// <summary>
        /// Ordner mit scanstate.exe und loadstate.exe: „USMT“ neben Profil Pilot (auch mit Unterordner amd64 bzw.
        /// „User State Migration Tool\amd64“) oder eine Installation des Windows ADK. Nur lokale Ordner ohne Umleitung.
        /// </summary>
        public static string Find()
        {
            string app = Application.StartupPath;
            var candidates = new[]
            {
                LocalPath,
                System.IO.Path.Combine(app, @"USMT\amd64"),
                System.IO.Path.Combine(app, @"USMT\User State Migration Tool\amd64"),
                AdkPath
            };
            var found = new List<string>();
            foreach (string d in candidates)
            {
                try
                {
                    if (File.Exists(System.IO.Path.Combine(d, "scanstate.exe")) && File.Exists(System.IO.Path.Combine(d, "loadstate.exe")) && Paths.SafeToTouch(d))
                        found.Add(d);
                }
                catch { }
            }
            // ein durchgehend geschützter Ordner (z. B. ADK unter „Programme“) geht vor: dessen Regeldateien gelten ohne
            // bekannte Prüfsumme (PrepareTools); ein ungeschützter Ordner neben Profil Pilot würde sonst blockieren
            foreach (string d in found)
            {
                try { if (Protect.SourceProtected(d, System.Threading.CancellationToken.None)) return d; }
                catch { }
            }
            return found.Count > 0 ? found[0] : null;
        }

        /// <summary>USMT aus einer Installation des Windows ADK.</summary>
        public static string AdkPath
        {
            get
            {
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                return System.IO.Path.Combine(pf86, @"Windows Kits\10\Assessment and Deployment Kit\User State Migration Tool\amd64");
            }
        }

        public static bool AdkInstalled
        {
            get { return File.Exists(System.IO.Path.Combine(AdkPath, "scanstate.exe")) && File.Exists(System.IO.Path.Combine(AdkPath, "loadstate.exe")); }
        }

        /// <summary>Ordner „USMT“ neben Profil Pilot (z. B. auf dem USB-Stick).</summary>
        public static string LocalPath { get { return System.IO.Path.Combine(Application.StartupPath, "USMT"); } }

        /// <summary>Download-Seite und Lizenzbedingungen des Windows ADK bei Microsoft.</summary>
        public const string AdkPage = "https://learn.microsoft.com/windows-hardware/get-started/adk-install";
        /// <summary>Installer des aktuellen Windows ADK (Weiterleitung von Microsoft auf die jeweils neueste Fassung).</summary>
        private const string AdkSetupUrl = "https://go.microsoft.com/fwlink/?linkid=2289980";
        private const long MaxSetupBytes = 32L * 1024 * 1024;

        /// <summary>
        /// USMT aus dem installierten ADK in den Ordner „USMT“ neben Profil Pilot kopieren. Erst in „USMT.neu“, dann
        /// austauschen; ein vorhandener Ordner wird ersetzt.
        /// </summary>
        public static void CopyToLocal(Job job)
        {
            string src = AdkPath, dst = LocalPath, tmp = dst + ".neu", old = dst + ".alt";
            if (!AdkInstalled) throw new InvalidOperationException("Auf diesem PC ist kein Windows ADK mit USMT installiert.");
            if (!Paths.SafeToTouch(Application.StartupPath))
                throw new InvalidOperationException("Der Ordner von Profil Pilot liegt im Netzwerk oder hinter einer Verknüpfung.");
            foreach (string d in new[] { tmp, old })
                if (Directory.Exists(d))
                {
                    if (Paths.IsReparse(d)) throw new InvalidOperationException(d + " ist eine Verknüpfung.");
                    Directory.Delete(d, true);
                }
            if (Directory.Exists(dst) && Paths.IsReparse(dst)) throw new InvalidOperationException(dst + " ist eine Verknüpfung.");
            long bytes;
            int files, cloud;
            Copier.Measure(src, null, job.Token, out bytes, out files, out cloud);
            job.SetTotal(bytes, files);
            job.Phase = "Kopieren";
            job.Log("Von " + src);
            job.Log("Nach " + dst);
            var r = new CopyResult();
            new Copier(job) { OnlyNewer = false }.CopyTree(src, tmp, null, r);
            if (r.Failed > 0)
            {
                try { Directory.Delete(tmp, true); } catch { }
                throw new IOException(r.Failed + " Dateien konnten nicht kopiert werden.");
            }
            if (Directory.Exists(dst)) Directory.Move(dst, old);
            Directory.Move(tmp, dst);
            if (Directory.Exists(old)) { try { Directory.Delete(old, true); } catch { job.Warn("Alter Ordner nicht gelöscht: " + old); } }
            job.Log(r.Copied + " Dateien (" + Paths.Size(r.Bytes) + ") kopiert, USMT " + Version(dst) + ".");
        }

        /// <summary>
        /// Installer des Windows ADK bei Microsoft laden (nur HTTPS, nur Microsoft-Server, höchstens 32 MB) und auf eine
        /// gültige Signatur von Microsoft prüfen. Ergebnis: Pfad der Datei im geschützten Arbeitsordner.
        /// </summary>
        public static string DownloadAdkSetup(string work, Job job)
        {
            ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; // TLS 1.2
            string file = System.IO.Path.Combine(work, "adksetup.exe");
            job.Phase = "Herunterladen";
            job.Log("Lade den Installer des Windows ADK von Microsoft: " + AdkSetupUrl);
            var req = (HttpWebRequest)WebRequest.Create(AdkSetupUrl);
            req.UserAgent = "Profil Pilot/" + AppInfo.Version;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 5;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            using (var resp = (HttpWebResponse)req.GetResponse())
            {
                var uri = resp.ResponseUri;
                string host = uri.Host.ToLowerInvariant();
                if (uri.Scheme != Uri.UriSchemeHttps || !(host == "microsoft.com" || host.EndsWith(".microsoft.com", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Der Download wurde auf einen fremden Server umgeleitet: " + uri.Host);
                if (resp.ContentLength > MaxSetupBytes) throw new InvalidOperationException("Der Download ist ungewöhnlich groß.");
                job.Log("Von " + uri.GetLeftPart(UriPartial.Path));
                if (resp.ContentLength > 0) job.SetTotal(resp.ContentLength, 1);
                using (var input = resp.GetResponseStream())
                using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buf = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = input.Read(buf, 0, buf.Length)) > 0)
                    {
                        job.Token.ThrowIfCancellationRequested();
                        total += n;
                        if (total > MaxSetupBytes) throw new InvalidOperationException("Der Download ist ungewöhnlich groß.");
                        output.Write(buf, 0, n);
                        job.AddBytes(n);
                    }
                    output.Flush(true);
                }
            }
            job.AddFiles(1);
            string why;
            if (!Signature.IsMicrosoft(file, out why)) throw new InvalidOperationException("Der Installer ist nicht gültig von Microsoft signiert (" + why + ").");
            job.Log("Installer geprüft: von Microsoft signiert, Version " + FileVersionInfo.GetVersionInfo(file).ProductVersion + ".");
            return file;
        }

        /// <summary>Ordner für die Protokolle von USMT: nur für Administratoren beschreibbar, nicht im Speicherort.</summary>
        public static string LogRoot
        {
            get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Profil Pilot Protokolle (USMT)"); }
        }

        /// <summary>
        /// Protokolle von USMT aus dem Arbeitsordner in einen eigenen, geschützten Unterordner von <see cref="LogRoot"/> kopieren.
        /// Der Prozess mit Administratorrechten schreibt so nie in den Speicherort. Ergebnis: Ordner oder null.
        /// </summary>
        public static string KeepLogs(string work, string title, Job job)
        {
            try
            {
                var logs = new DirectoryInfo(work).GetFiles("*.log").Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 && f.Length > 0).ToList();
                if (logs.Count == 0) return null;
                string root = LogRoot;
                // nur Administratoren und SYSTEM: die Protokolle (/v:5) nennen Konten und Pfade anderer Benutzer
                if (!Directory.Exists(root)) Protect.CreateDir(root, false);
                if (!Protect.IsProtected(root))
                {
                    job.Warn("„" + root + "“ ist nicht geschützt (von jemand anderem angelegt?) – USMT-Protokolle werden nicht aufbewahrt.");
                    return null;
                }
                Protect.Restrict(root); // frühere Fassungen gaben „Benutzer“ Leserechte
                if (Protect.OthersCanRead(root))
                {
                    job.Warn("„" + root + "“ enthält noch Rechte für andere Konten – USMT-Protokolle werden nicht aufbewahrt.");
                    return null;
                }
                string dir = System.IO.Path.Combine(root, DateTime.Now.ToString("yyyy-MM-dd HHmmss", CultureInfo.InvariantCulture) + " " + title);
                Protect.CreateDir(dir, false);
                foreach (var f in logs) f.CopyTo(System.IO.Path.Combine(dir, f.Name), false);
                job.Log("USMT-Protokolle: " + dir);
                ErrorReport(dir, job);
                return dir;
            }
            catch (Exception ex)
            {
                job.Warn("USMT-Protokolle konnten nicht aufbewahrt werden: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Regeldatei, die alle anderen lokalen Laufwerke (außer dem Systemlaufwerk und dem Laufwerk des Profils) von der
        /// Sicherung ausschließt. MigDocs.xml sucht sonst auf allen lokalen Laufwerken nach Benutzerdaten und nimmt z. B. ganze
        /// Spielebibliotheken mit. unconditionalExclude gilt unabhängig von allen Regeln zum Einschließen. Ergebnis: Pfad der
        /// Datei im Arbeitsordner oder null, wenn es keine anderen lokalen Laufwerke gibt.
        /// </summary>
        public static string WriteDriveExclusion(string work, string profilePath, Job job)
        {
            string system = System.IO.Path.GetPathRoot(Environment.SystemDirectory);
            string profileRoot = System.IO.Path.GetPathRoot(profilePath);
            var drives = new List<string>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed && d.DriveType != DriveType.Removable) continue;
                    string root = d.Name;
                    if (root.Length != 3 || root[1] != ':' || !char.IsLetter(root[0])) continue;
                    if (string.Equals(root, system, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(root, profileRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    drives.Add(root.Substring(0, 2).ToUpperInvariant());
                }
                catch { }
            }
            if (drives.Count == 0) return null;
            var xml = new StringBuilder();
            xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\r\n");
            xml.Append("<migration urlid=\"http://www.microsoft.com/migration/1.0/migxmlext/profilpilotlaufwerke\">\r\n");
            xml.Append("  <component type=\"Documents\" context=\"UserAndSystem\">\r\n");
            xml.Append("    <displayName>Profil Pilot: andere Laufwerke ausschließen</displayName>\r\n");
            xml.Append("    <role role=\"Data\">\r\n      <rules>\r\n        <unconditionalExclude>\r\n          <objectSet>\r\n");
            foreach (string drive in drives)
                xml.Append("            <pattern type=\"File\">").Append(drive).Append("\\* [*]</pattern>\r\n");
            xml.Append("          </objectSet>\r\n        </unconditionalExclude>\r\n      </rules>\r\n    </role>\r\n  </component>\r\n</migration>\r\n");
            string file = System.IO.Path.Combine(work, "ProfilPilot-Laufwerke.xml");
            WriteNew(file, new UTF8Encoding(false).GetBytes(xml.ToString()));
            job.Log("Andere Laufwerke ausgeschlossen: " + string.Join(", ", drives) + ".");
            return file;
        }

        /// <summary>Name des Fehlerberichts im Protokollordner (wird unter „USMT-Protokolle“ zuerst angeboten).</summary>
        public const string ReportFile = "Fehlerbericht.txt";

        private const int ReportExamples = 5, ReportGroups = 500, ReportLineMax = 4096;
        private static readonly Regex ReportBracket = new Regex(@"\[[^\]\r\n]{0,1024}\]", RegexOptions.CultureInvariant, RxTimeout);
        private static readonly Regex ReportPath = new Regex(@"(?:[A-Za-z]:\\|\\\\)[^\s,;""']*", RegexOptions.CultureInvariant, RxTimeout);
        private static readonly Regex ReportReg = new Regex(@"\bHK(?:LM|CU|U|CR|CC|EY_[A-Z_]+)\\[^\s,;""']*", RegexOptions.CultureInvariant, RxTimeout);
        private static readonly Regex ReportGle = new Regex(@"gle=0x([0-9A-Fa-f]{1,8})", RegexOptions.CultureInvariant, RxTimeout);

        private sealed class ReportGroup
        {
            public string Key;
            public string Category;
            public int Count;
            public readonly List<string> Examples = new List<string>();
        }

        /// <summary>
        /// Umzugsbericht: Fehler aus ScanState.log bzw. LoadState.log nach Art zusammenfassen (Pfade, Registry-Pfade und Objekte
        /// in eckigen Klammern durch Platzhalter ersetzt), mit Anzahl und bis zu fünf Beispielen je Art. Der Bericht liegt im
        /// geschützten Protokollordner (nur Administratoren), denn die Beispiele nennen Pfade. Ins normale Protokoll kommen nur
        /// Anzahlen je Fehlercode, keine Pfade oder Namen.
        /// </summary>
        private static void ErrorReport(string dir, Job job)
        {
            try
            {
                var text = new StringBuilder();
                bool any = false;
                foreach (string name in new[] { "ScanState.log", "LoadState.log" })
                {
                    string file = System.IO.Path.Combine(dir, name);
                    if (!File.Exists(file)) continue;
                    any = true;
                    int errors = 0, warnings = 0;
                    var groups = new Dictionary<string, ReportGroup>(StringComparer.Ordinal);
                    var other = new ReportGroup { Key = "(weitere Fehlerarten, nicht einzeln aufgeführt)", Category = "" };
                    // USMT schreibt seine Logs in der OEM-Codepage (ohne BOM); mit BOM gilt die angegebene Kodierung
                    Encoding oem;
                    try { oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
                    catch { oem = Encoding.Default; }
                    using (var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read), oem, true))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            int at = line.IndexOf(", Error ", StringComparison.Ordinal);
                            if (at < 0)
                            {
                                if (line.IndexOf(", Warning ", StringComparison.Ordinal) >= 0) warnings++;
                                continue;
                            }
                            errors++;
                            string rest = line.Substring(at + 8).Trim();
                            if (rest.Length > ReportLineMax) rest = rest.Substring(0, ReportLineMax) + " …";
                            string code = "";
                            if (rest.StartsWith("[0x", StringComparison.Ordinal))
                            {
                                int end = rest.IndexOf(']');
                                if (end > 0 && end < 20) { code = rest.Substring(0, end + 1); rest = rest.Substring(end + 1).Trim(); }
                            }
                            string key, category;
                            try
                            {
                                Match gle = ReportGle.Match(rest);
                                category = (code + (gle.Success ? " Windows-Fehler " + Convert.ToInt32(gle.Groups[1].Value, 16) : "")).Trim();
                                key = ReportBracket.Replace(rest, "[…]");
                                key = ReportReg.Replace(key, "<Registry>");
                                key = ReportPath.Replace(key, "<Pfad>");
                            }
                            catch (RegexMatchTimeoutException)
                            {
                                category = code;
                                key = "(nicht auswertbar)";
                            }
                            if (category.Length == 0) category = "ohne Code";
                            key = category + " | " + key;
                            ReportGroup g;
                            if (!groups.TryGetValue(key, out g))
                            {
                                if (groups.Count >= ReportGroups) g = other;
                                else groups[key] = g = new ReportGroup { Key = key, Category = category };
                            }
                            g.Count++;
                            if (g.Examples.Count < ReportExamples) g.Examples.Add(rest);
                        }
                    }
                    var list = groups.Values.OrderByDescending(x => x.Count).ToList();
                    if (other.Count > 0) list.Add(other);
                    text.Append(name).Append(": ").Append(errors).Append(" Fehler, ").Append(warnings).Append(" Warnungen\r\n");
                    text.Append(new string('=', 78)).Append("\r\n");
                    foreach (var g in list)
                    {
                        text.Append("\r\n").Append(g.Count.ToString(CultureInfo.InvariantCulture).PadLeft(6)).Append(" ×  ").Append(g.Key).Append("\r\n");
                        foreach (string example in g.Examples) text.Append("          z. B. ").Append(example).Append("\r\n");
                    }
                    text.Append("\r\n\r\n");
                    // ins normale Protokoll: nur Anzahlen je Fehlercode (keine Pfade, keine Namen)
                    if (errors > 0)
                    {
                        var codes = list.GroupBy(x => x.Category).Select(x => new { Code = x.Key, Count = x.Sum(y => y.Count) })
                            .OrderByDescending(x => x.Count).Take(5)
                            .Select(x => x.Count + " × " + (x.Code.Length == 0 ? "sonstige" : x.Code) + Meaning(x.Code));
                        job.Log("Fehlerbericht " + name + ": " + errors + " Fehler – " + string.Join("; ", codes) + ". Einzelheiten in " + ReportFile +
                            " (Schaltfläche „USMT-Protokolle“).");
                    }
                }
                if (!any) return;
                string header = "Profil Pilot " + AppInfo.Version + " – Fehlerbericht vom " + DateTime.Now.ToString("dd.MM.yyyy HH:mm", CultureInfo.GetCultureInfo("de-DE")) + "\r\n" +
                    "Gleichartige Fehler sind zusammengefasst (Pfade als <Pfad>, Registry-Pfade als <Registry>, Objekte als […]), mit bis zu " +
                    ReportExamples + " Beispielen.\r\n\r\n";
                using (var fs = new FileStream(System.IO.Path.Combine(dir, ReportFile), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(true).GetBytes(header + text);
                    fs.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception ex)
            {
                job.Warn("Fehlerbericht konnte nicht erstellt werden: " + ex.Message);
            }
        }

        /// <summary>Bekannte Windows-Fehler kurz erklärt (für das Protokoll).</summary>
        private static string Meaning(string category)
        {
            int at = category.IndexOf("Windows-Fehler ", StringComparison.Ordinal);
            if (at < 0) return "";
            switch (category.Substring(at + 15))
            {
                case "2": case "3": return " (nicht gefunden)";
                case "5": return " (Zugriff verweigert)";
                case "32": case "33": return " (Datei in Benutzung)";
                case "112": return " (Datenträger voll)";
                case "362": case "388": case "395": case "396": case "397": case "398": case "399": case "400": return " (Clouddatei, z. B. OneDrive)";
                case "1920": return " (Datei nicht zugänglich)";
            }
            return "";
        }

        /// <summary>Neuer, nur für Administratoren beschreibbarer Arbeitsordner unter %ProgramData%.</summary>
        public static string NewWorkFolder()
        {
            if (!IsElevated) throw new InvalidOperationException("Dafür braucht Profil Pilot Administratorrechte.");
            CleanOldWorkFolders();
            string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            string work = System.IO.Path.Combine(root, WorkPrefix + Guid.NewGuid().ToString("N"));
            Protect.CreateDir(work, false);
            if (!Protect.IsProtected(work)) throw new InvalidOperationException("Der Arbeitsordner ist nicht geschützt.");
            return work;
        }

        public static string Version(string dir)
        {
            try { return FileVersionInfo.GetVersionInfo(System.IO.Path.Combine(dir, "scanstate.exe")).ProductVersion ?? ""; }
            catch { return ""; }
        }

        // ================================================================== Profile auf diesem PC

        public static List<LocalProfile> Profiles()
        {
            var l = new List<LocalProfile>();
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList"))
                    if (k != null)
                        foreach (string sid in k.GetSubKeyNames())
                        {
                            if (!ValidSid(sid)) continue;
                            using (var s = k.OpenSubKey(sid))
                            {
                                string path = s == null ? null : s.GetValue("ProfileImagePath") as string;
                                if (string.IsNullOrEmpty(path)) continue;
                                var p = new LocalProfile { Sid = sid, Path = Environment.ExpandEnvironmentVariables(path), Account = AccountOf(sid) ?? "" };
                                p.Loaded = IsLoaded(sid);
                                l.Add(p);
                            }
                        }
            }
            catch { }
            return l.OrderBy(p => p.Account.Length == 0 ? 1 : 0).ThenBy(p => p.Account, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static string AccountOf(string sid)
        {
            try { return new SecurityIdentifier(sid).Translate(typeof(NTAccount)).Value; }
            catch { return null; }
        }

        /// <summary>Konto in eine SID auflösen (Domänencontroller muss erreichbar sein); null = nicht gefunden.</summary>
        public static string SidOf(string account)
        {
            try { return ((SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier))).Value; }
            catch { return null; }
        }

        public static bool IsLoaded(string sid)
        {
            try { using (var k = Registry.Users.OpenSubKey(sid)) return k != null; }
            catch { return false; }
        }

        public static bool HasProfile(string sid)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid))
                    return k != null;
            }
            catch { return false; }
        }

        // ================================================================== Geschützt bereitstellen

        /// <summary>
        /// USMT in einen neuen, nur für Administratoren beschreibbaren Ordner unter %ProgramData% kopieren und dort jede
        /// .exe und .dll auf eine gültige Signatur von Microsoft prüfen. Ausgeführt wird nur diese Kopie: Der Ordner neben
        /// Profil Pilot (z. B. auf einem USB-Stick) könnte zwischen Prüfung und Start ausgetauscht werden.
        /// </summary>
        /// <summary>
        /// SHA-256 der Regeldateien MigApp.xml und MigDocs.xml aus Microsoft-Fassungen von USMT (Windows ADK). Die XML-Dateien
        /// tragen keine Signatur; aus einem Ordner, den auch normale Benutzer ändern können (z. B. USB-Stick neben Profil Pilot),
        /// werden sie nur mit einer dieser Prüfsummen verwendet. Neue ADK-Fassungen hier ergänzen.
        /// </summary>
        private static readonly string[] KnownRules =
        {
            "c7f431dc0146147017c29362af521e10e1a5953285ad9579c5d08c2f11b90803",    // MigApp.xml (ADK 10, amd64/arm64/x86 gleich)
            "cf906c729266d2c11fc22c417a16f8d8b77ee7d557d078d9ecd3e2b2f4effd46",    // MigDocs.xml (ADK 10, amd64/arm64/x86 gleich)
        };

        /// <summary>
        /// SHA-256 von USMT-Programmdateien aus Microsoft-Fassungen, die weder eine eigene Signatur tragen noch über einen
        /// Katalog von Windows signiert sind (z. B. USMT vom USB-Stick auf einem PC ohne Windows ADK). Neue ADK-Fassungen
        /// hier ergänzen.
        /// </summary>
        private static readonly string[] KnownTools =
        {
            "98c48d393470d693907ae6d5859694f3cfa5ced8875eb01c97077bde59d40375",    // amd64 ReplacementManifests7 shmig.dll (ADK 10)
            "ce2d41211915f35e4a533b9d869a6ed52cfc7495089ace2281aa70e243cecc52",    // amd64 ReplacementManifests7 TlsRepPlugin.dll (ADK 10)
            "c51affe25fcf2c06993787dc2918854566f9cbf3ae6c91519c1b2427121ce451",    // amd64 ReplacementManifests7 WSearchMigPlugin.dll (ADK 10)
            "0bac4ecbbb1c17654306d5eb07f61593c7c05d36905a98905b5394f978d49624",    // amd64 ReplacementManifests8 shmig.dll (ADK 10)
            "adf94255d113ca0e74cb50cc0354f5d29eb0b58b1a883c43fd007a1fc7c71969",    // amd64 ReplacementManifests8 WSearchMigPlugin.dll (ADK 10)
            "d842cd2e1a1298816eb851e319d5cbb2ac9d599d87334a43a2af5092b56c604e",    // x86 ReplacementManifests7 shmig.dll (ADK 10)
            "f585b2a9b584e020160997e4d3060609df182a2ae8906ba6fc3c62469402a842",    // x86 ReplacementManifests7 TlsRepPlugin.dll (ADK 10)
            "5d5ee5b404440489117614689b852c6793726100b85a9a6f9a92228565999fce",    // x86 ReplacementManifests7 WSearchMigPlugin.dll (ADK 10)
            "e568c308f5c727157d52f5e79e503a763bac6238d28f696862edfc0322b1d3fc",    // x86 ReplacementManifests8 shmig.dll (ADK 10)
            "4606e2a43052287244ebe8fc48706e777782dbf81d8924dcba4a41b8c13e2b97",    // x86 ReplacementManifests8 WSearchMigPlugin.dll (ADK 10)
        };

        private static string Sha256(string file)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// USMT in einen neuen, geschützten Arbeitsordner kopieren und prüfen: alle .exe/.dll von Microsoft signiert (Dateien
        /// ohne Signatur nur aus einem durchgehend geschützten Ordner oder mit bekannter Prüfsumme, KnownTools); die
        /// Regeldateien (rules = true) nur aus einem durchgehend geschützten Ordner (z. B. ADK unter „Programme“) oder mit
        /// bekannter Prüfsumme (KnownRules). Der Quellordner bleibt während Prüfung und Kopie gesperrt (Paths.LockDir):
        /// Weder er noch ein Ordner darüber lässt sich dann austauschen; als geschützt gilt er nur, wenn auch die
        /// übergeordneten Ordner normalen Benutzern verschlossen sind (Protect.SourceProtected).
        /// </summary>
        public static string PrepareTools(string source, Job job, bool rules = true)
        {
            if (!IsElevated) throw new InvalidOperationException("USMT braucht Administratorrechte.");
            string problem;
            using (var hold = Paths.LockDir(source, null, out problem))
            {
                if (hold == null) throw new InvalidOperationException("USMT-Ordner: " + problem);
                return PrepareLocked(hold.Path, job, rules);
            }
        }

        private static string PrepareLocked(string source, Job job, bool rules)
        {
            // vor dem Kopieren prüfen: einem geschützten, gesperrten Ordner kann während des Kopierens niemand etwas unterschieben
            bool sourceProtected = Protect.SourceProtected(source, job.Token);
            string work = NewWorkFolder();
            job.Log("USMT wird bereitgestellt: " + source);
            long total = 0;
            int count = 0;
            var stack = new Stack<KeyValuePair<string, string>>();
            stack.Push(new KeyValuePair<string, string>(source, work));
            while (stack.Count > 0)
            {
                job.Token.ThrowIfCancellationRequested();
                var pair = stack.Pop();
                foreach (var e in new DirectoryInfo(pair.Key).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    string d = System.IO.Path.Combine(pair.Value, e.Name);
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        Directory.CreateDirectory(d);
                        stack.Push(new KeyValuePair<string, string>(e.FullName, d));
                        continue;
                    }
                    var fi = (FileInfo)e;
                    total += fi.Length;
                    if (++count > 3000 || total > MaxToolBytes) throw new InvalidOperationException("Der USMT-Ordner ist ungewöhnlich groß.");
                    File.Copy(fi.FullName, d, false);
                }
            }
            foreach (string f in new[] { "scanstate.exe", "loadstate.exe", "usmtutils.exe", "MigApp.xml", "MigDocs.xml" })
                if (!File.Exists(System.IO.Path.Combine(work, f))) throw new FileNotFoundException("Im USMT-Ordner fehlt " + f + ".");
            if (rules)
            {
                string tooNew = BuildProblem(work);
                if (tooNew != null)
                {
                    RemoveWork(work);
                    throw new InvalidOperationException(tooNew);
                }
            }
            int checkedFiles = 0, knownFiles = 0, protectedFiles = 0;
            foreach (string f in Directory.EnumerateFiles(work, "*.*", SearchOption.AllDirectories))
            {
                string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".exe" && ext != ".dll") continue;
                job.Token.ThrowIfCancellationRequested();
                string why;
                if (!Signature.IsMicrosoft(f, out why))
                {
                    // ohne Signatur: aus einem durchgehend geschützten Ordner (z. B. installiertes ADK) oder mit bekannter Prüfsumme
                    if (Array.IndexOf(KnownTools, Sha256(f)) >= 0) knownFiles++;
                    else if (sourceProtected) protectedFiles++;
                    else
                    {
                        RemoveWork(work);
                        throw new InvalidOperationException("USMT-Datei nicht von Microsoft signiert: " + f.Substring(work.Length + 1) + " (" + why + "). " +
                            "Die Fassung ist Profil Pilot nicht bekannt, und der USMT-Ordner kann auch von normalen Benutzern geändert werden. " +
                            "Bitte USMT über „USMT von Microsoft installieren“ auf diesem PC verwenden oder den USMT-Ordner in einen geschützten " +
                            "Ordner legen (z. B. unter „Programme“).");
                    }
                }
                checkedFiles++;
            }
            string extra = "";
            if (knownFiles > 0) extra += ", " + knownFiles + " ohne Signatur mit bekannter Prüfsumme einer Microsoft-Fassung";
            if (protectedFiles > 0) extra += ", " + protectedFiles + " ohne Signatur aus einem geschützten Ordner";
            job.Log("USMT " + Version(work) + ": " + checkedFiles + " Programmdateien geprüft" +
                (extra.Length == 0 ? ", alle von Microsoft signiert." : " – von Microsoft signiert" + extra + "."));
            if (rules)
            {
                foreach (string name in new[] { "MigApp.xml", "MigDocs.xml" })
                {
                    string hash = Sha256(System.IO.Path.Combine(work, name));
                    job.Log(name + " SHA-256 " + hash);
                    if (!sourceProtected && Array.IndexOf(KnownRules, hash) < 0)
                    {
                        RemoveWork(work);
                        throw new InvalidOperationException("Die Regeldatei " + name + " ist Profil Pilot nicht als Microsoft-Fassung bekannt, und der USMT-Ordner " +
                            "kann auch von normalen Benutzern geändert werden. Bitte USMT über „USMT von Microsoft installieren“ auf diesem PC verwenden " +
                            "oder den USMT-Ordner in einen geschützten Ordner legen (z. B. unter „Programme“).");
                    }
                }
                job.Log(sourceProtected ? "Regeldateien aus einem geschützten Ordner." : "Regeldateien entsprechen einer bekannten Microsoft-Fassung.");
            }
            return work;
        }

        public static void RemoveWork(string work)
        {
            try
            {
                if (string.IsNullOrEmpty(work)) return;
                string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                if (!string.Equals(System.IO.Path.GetDirectoryName(work), root, StringComparison.OrdinalIgnoreCase)) return;
                if (!System.IO.Path.GetFileName(work).StartsWith(WorkPrefix, StringComparison.OrdinalIgnoreCase)) return;
                if (Paths.IsReparse(work)) return;
                Directory.Delete(work, true);
            }
            catch { }
        }

        /// <summary>Reste früherer Läufe (älter als eine Stunde, geschützt, keine Verknüpfung) entfernen.</summary>
        private static void CleanOldWorkFolders()
        {
            try
            {
                string root = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                foreach (var d in new DirectoryInfo(root).EnumerateDirectories(WorkPrefix + "*"))
                {
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (DateTime.UtcNow - d.LastWriteTimeUtc < TimeSpan.FromHours(1)) continue;
                    if (!Protect.IsProtected(d.FullName)) continue;
                    RemoveWork(d.FullName);
                }
            }
            catch { }
        }

        // ================================================================== Ausführen

        public static string Quote(string switchAndValue)
        {
            return "\"" + switchAndValue + "\"";
        }

        /// <summary>
        /// USMT-Programm starten, Ausgabe ins Protokoll, Fortschritt aus der Fortschrittsdatei lesen. Abbruch beendet genau
        /// diesen Prozess (über das gehaltene Process-Objekt). Ergebnis: Rückgabewert.
        /// </summary>
        public static int Run(string work, string exe, string args, string progressFile, Job job)
        {
            Encoding oem;
            try { oem = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { oem = Encoding.Default; }
            var psi = new ProcessStartInfo(System.IO.Path.Combine(work, exe), args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = work,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = oem,
                StandardErrorEncoding = oem
            };
            job.Log(exe + " " + args);
            using (var p = new Process { StartInfo = psi })
            {
                p.Start();
                var outPump = PumpOutput(p.StandardOutput.BaseStream, oem, job);
                var errPump = PumpOutput(p.StandardError.BaseStream, oem, job);
                while (!p.WaitForExit(500))
                {
                    ReadProgress(progressFile, job);
                    if (job.Token.IsCancellationRequested)
                    {
                        job.Log(exe + " wird beendet …");
                        try { p.Kill(); } catch { }
                        p.WaitForExit(15000);
                        outPump.Join(2000);
                        errPump.Join(2000);
                        throw new OperationCanceledException();
                    }
                }
                p.WaitForExit();
                outPump.Join(10000); // auch die umgeleitete Ausgabe vollständig lesen
                errPump.Join(10000);
                ReadProgress(progressFile, job);
                return p.ExitCode;
            }
        }

        /// <summary>Fortschrittszeilen der Konsole („(1 of 2):  42% done“, „… - 1200 files“): stehen schon in der Fortschrittsanzeige.</summary>
        private static readonly Regex ConsoleNoise = new Regex(@"(\(\d+ of \d+\):\s*\d+% done|\s-\s\d+ files)$", RegexOptions.CultureInvariant, RxTimeout);

        /// <summary>
        /// Konsolenausgabe von USMT zeilenweise ins Protokoll. USMT schreibt die meisten Zeilen in UTF-16, einzelne (z. B.
        /// „ScanState return code“) aber einbytig; ältere Fassungen alles in der OEM-Codepage. Deshalb wird jeder gelesene Block
        /// für sich erkannt: viele Nullbytes an ungeraden Stellen = UTF-16 (ein übriges Byte wird zum nächsten Block
        /// mitgenommen), sonst OEM. Fortschrittszeilen werden ausgelassen.
        /// </summary>
        private static System.Threading.Thread PumpOutput(Stream stream, Encoding oem, Job job)
        {
            var t = new System.Threading.Thread(() =>
            {
                var buffer = new byte[8192];
                var pending = new List<byte>();
                var current = new StringBuilder();
                Action flush = () =>
                {
                    string text = current.ToString().Trim();
                    current.Length = 0;
                    if (text.Length == 0) return;
                    try { if (ConsoleNoise.IsMatch(text)) return; }
                    catch (RegexMatchTimeoutException) { }
                    job.Log("  " + text);
                };
                Action<string> feed = chunk =>
                {
                    foreach (char c in chunk)
                    {
                        if (c == '\r' || c == '\n') flush();
                        else if (c != '\0' && c != '\uFEFF') current.Append(c);
                    }
                };
                try
                {
                    int read;
                    while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        for (int i = 0; i < read; i++) pending.Add(buffer[i]);
                        byte[] data = pending.ToArray();
                        pending.Clear();
                        int odd = 0, pairs = data.Length / 2;
                        for (int i = 1; i < data.Length; i += 2) if (data[i] == 0) odd++;
                        bool wide = pairs > 0 && odd * 2 >= pairs; // mindestens die Hälfte der Zeichen mit Nullbyte
                        if (wide)
                        {
                            int even = data.Length - data.Length % 2;
                            feed(Encoding.Unicode.GetString(data, 0, even));
                            if (even < data.Length) pending.Add(data[even]); // halbes Zeichen: mit dem nächsten Block
                        }
                        else feed(oem.GetString(data));
                    }
                    if (pending.Count > 0) feed(oem.GetString(pending.ToArray()));
                }
                catch { }
                flush();
            });
            t.IsBackground = true;
            t.Start();
            return t;
        }

        /// <summary>Letzten Stand aus der Fortschrittsdatei von USMT lesen (Zeilen „…, Schlüssel, Wert“).</summary>
        private static void ReadProgress(string file, Job job)
        {
            try
            {
                if (!File.Exists(file)) return;
                byte[] data;
                bool unicode;
                using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var head = new byte[2];
                    int h = fs.Read(head, 0, 2);
                    unicode = h == 2 && (head[0] == 0xFF && head[1] == 0xFE || head[1] == 0);
                    long start = Math.Max(0, fs.Length - 65536);
                    if (unicode && start % 2 == 1) start++;
                    fs.Seek(start, SeekOrigin.Begin);
                    data = new byte[fs.Length - start];
                    int n = 0, r;
                    while (n < data.Length && (r = fs.Read(data, n, data.Length - n)) > 0) n += r;
                    if (n < data.Length) Array.Resize(ref data, n);
                }
                string text = unicode ? Encoding.Unicode.GetString(data) : Encoding.UTF8.GetString(data);
                foreach (string raw in text.Split('\n'))
                {
                    var parts = raw.Split(',');
                    if (parts.Length < 4) continue;
                    string key = parts[parts.Length - 2].Trim(), value = parts[parts.Length - 1].Trim();
                    int pct;
                    if (key.Equals("totalPercentageCompleted", StringComparison.OrdinalIgnoreCase) && int.TryParse(value, out pct) && pct >= 0 && pct <= 100)
                        job.Percent = pct;
                    else if (key.Equals("PHASE", StringComparison.OrdinalIgnoreCase))
                        job.Phase = Phase(value);
                }
                if (job.Percent < 0) job.Percent = 0;
            }
            catch { }
        }

        private static string Phase(string v)
        {
            switch (v.ToLowerInvariant())
            {
                case "initializing": return "Vorbereiten";
                case "scanning": return "Durchsuchen";
                case "collecting": return "Sammeln";
                case "saving": return "Speichern";
                case "estimating": return "Größe ermitteln";
                case "applying": return "Übernehmen";
                case "done": return "Fertig";
            }
            return Job.Clean(v).Length > 40 ? "" : Job.Clean(v);
        }

        /// <summary>
        /// Rückgabewert 3 (USMT_WOULD_HAVE_FAILED): Lauf abgeschlossen, mindestens ein Fehler wegen /c übersprungen
        /// (z. B. gesperrte Datei). Kein Abbruch, aber ein Hinweis.
        /// </summary>
        public const int ErrorsSkipped = 3;

        /// <summary>Rückgabewert von USMT in Worten (bekannte Werte, sonst nur die Zahl).</summary>
        public static string ExitText(int code)
        {
            switch (code)
            {
                case 0: return "erfolgreich";
                case 3010: return "erfolgreich, Neustart nötig";
                case ErrorsSkipped: return "abgeschlossen, einzelne Fehler übersprungen (/c)";
                case 2: return "abgebrochen";
                case 11: return "ungültige Angaben auf der Befehlszeile";
                case 34: return "keine ausreichenden Rechte";
                case 61: return "wegen eines Fehlers angehalten";
                case unchecked((int)0xC0000139): return "eine benötigte Windows-Funktion fehlt (0xC0000139)";
                case unchecked((int)0xC0000135): return "eine benötigte DLL fehlt (0xC0000135)";
                case unchecked((int)0xC000007B): return "Programmdatei passt nicht zu diesem Windows (0xC000007B)";
                case unchecked((int)0xC0000005): return "abgestürzt (0xC0000005)";
            }
            if (code < 0) return "abgebrochen, Fehler 0x" + code.ToString("X8");
            return "Rückgabewert " + code;
        }

        /// <summary>Hinweis zu Startfehlern von Windows (NTSTATUS), sonst leer. Beginnt mit einem Leerzeichen.</summary>
        public static string ExitHint(int code)
        {
            switch (code)
            {
                case unchecked((int)0xC0000139):
                    return " Meist ist die USMT-Fassung für eine neuere Windows-Version gebaut als die auf diesem PC. Bitte das Windows ADK " +
                        "verwenden, das zu Windows auf diesem PC passt („USMT von Microsoft installieren“).";
                case unchecked((int)0xC0000135):
                case unchecked((int)0xC000007B):
                    return " Der USMT-Ordner ist unvollständig oder enthält Dateien einer anderen Architektur bzw. Fassung. Bitte USMT neu " +
                        "bereitstellen („USMT von Microsoft installieren“) und den Ordner für die Architektur dieses PCs verwenden.";
            }
            return "";
        }

        /// <summary>Build-Nummer von Windows auf diesem PC (CurrentBuildNumber), 0 wenn unbekannt.</summary>
        public static int WindowsBuild()
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    int build;
                    object v = k == null ? null : k.GetValue("CurrentBuildNumber");
                    if (v != null && int.TryParse(v.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out build)) return build;
                }
            }
            catch { }
            return Environment.OSVersion.Version.Build;
        }

        /// <summary>
        /// Letzte Fassung des Windows ADK, deren USMT laut Microsoft auch auf älteren Windows-Versionen läuft (10.1.26100,
        /// Windows 10 und 11). Neuere Fassungen (z. B. 10.1.28000 für Windows 11 26H1 Arm64) nur auf mindestens ihrer eigenen
        /// Windows-Build; sonst bricht ScanState mit 0xC0000139 ab.
        /// </summary>
        private const int LastDownlevelUsmtBuild = 26100;

        /// <summary>Fehlertext, wenn diese USMT-Fassung auf diesem Windows nicht läuft, sonst null.</summary>
        public static string BuildProblem(string dir)
        {
            int usmt;
            try { usmt = FileVersionInfo.GetVersionInfo(System.IO.Path.Combine(dir, "scanstate.exe")).FileBuildPart; }
            catch { return null; }
            int windows = WindowsBuild();
            if (usmt <= LastDownlevelUsmtBuild || windows <= 0 || usmt <= windows) return null;
            return "USMT " + Version(dir) + " ist für eine neuere Windows-Version gebaut (Build " + usmt + ") als Windows auf diesem PC " +
                "(Build " + windows + ") und läuft hier nicht. Bitte das Windows ADK verwenden, das zu Windows auf diesem PC passt: " +
                "„USMT von Microsoft installieren“ lädt die passende Fassung; ein anderes installiertes ADK vorher deinstallieren.";
        }
    }

    /// <summary>Ordner mit Rechten nur für Administratoren und SYSTEM anlegen bzw. prüfen.</summary>
    internal static class Protect
    {
        // Write, AppendData, WriteEA, WriteAttributes, Delete, DeleteSubdirectoriesAndFiles, ChangePermissions,
        // TakeOwnership, GENERIC_WRITE, GENERIC_ALL (globale Vorgabe „Schutzprüfung“)
        private const int WriteMask = 0x500D0156;
        private static readonly string[] Trusted =
        {
            "S-1-5-32-544", // Administratoren
            "S-1-5-18",     // SYSTEM
            "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" // TrustedInstaller
        };

        public static void CreateDir(string path, bool usersRead)
        {
            if (Directory.Exists(path)) throw new IOException("Der Ordner gibt es schon: " + path);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            ds.SetOwner(admins);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            ds.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            if (usersRead)
                ds.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                    FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.CreateDirectory(path, ds);
        }

        /// <summary>Kein Reparse Point, Besitzer Administratoren/SYSTEM/TrustedInstaller, niemand sonst darf schreiben.</summary>
        public static bool IsProtected(string dir)
        {
            try
            {
                if (Paths.IsReparse(dir)) return false;
                return AclProtected(Directory.GetAccessControl(dir));
            }
            catch { return false; }
        }

        /// <summary>Wie <see cref="IsProtected"/>, für eine Datei.</summary>
        public static bool IsProtectedFile(string file)
        {
            try
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return false;
                return AclProtected(File.GetAccessControl(file));
            }
            catch { return false; }
        }

        private static bool AclProtected(FileSystemSecurity acl)
        {
            var owner = acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (owner == null || !Trusted.Contains(owner.Value)) return false;
            foreach (FileSystemAccessRule r in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow) continue;
                if ((r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (Trusted.Contains(r.IdentityReference.Value)) continue;
                if (((int)r.FileSystemRights & WriteMask) != 0) return false;
            }
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ByHandleInfo
        {
            public uint Attributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
            public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out ByHandleInfo info);

        /// <summary>
        /// Kennung einer Datei (Volume-Seriennummer und Dateinummer, z. B. „1A2B3C4D:0001000000012345“) und Anzahl ihrer
        /// Hardlinks, ohne einer Verknüpfung zu folgen. false bei Fehler.
        /// </summary>
        public static bool FileId(string file, out string id, out uint links)
        {
            id = null;
            links = 0;
            using (var h = CreateFileW(LongPath.L(file), 0x80, 7, IntPtr.Zero, 3, 0x00200000 | 0x02000000, IntPtr.Zero))
            {
                if (h.IsInvalid) return false;
                ByHandleInfo info;
                if (!GetFileInformationByHandle(h, out info)) return false;
                id = info.Volume.ToString("X8") + ":" + info.IndexHigh.ToString("X8") + info.IndexLow.ToString("X8");
                links = info.Links;
                return true;
            }
        }

        /// <summary>Anzahl der Hardlinks einer Datei (ohne einer Verknüpfung zu folgen); 0 bei Fehler.</summary>
        private static uint LinkCount(string file)
        {
            // FILE_READ_ATTRIBUTES, alle Freigaben, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS
            using (var h = CreateFileW(LongPath.L(file), 0x80, 7, IntPtr.Zero, 3, 0x00200000 | 0x02000000, IntPtr.Zero))
            {
                if (h.IsInvalid) return 0;
                ByHandleInfo info;
                return GetFileInformationByHandle(h, out info) ? info.Links : 0;
            }
        }

        /// <summary>
        /// Ganzen Ordnerbaum prüfen: keine Verknüpfungen, jeder Ordner und jede Datei geschützt (Besitzer und Schreibrecht
        /// nur Administratoren, SYSTEM, TrustedInstaller). hardlinkPayload (nur für einen bestätigten Hardlink-Speicher):
        /// Dateien mit mehreren Hardlinks im Datenbereich von USMT („&lt;Speicher&gt;\USMT\File\…“, dort legt USMT
        /// ohne Komprimierung die Dateien ab) sind die Nutzdaten – dieselben Dateien wie im alten Profil, mit dessen
        /// Rechten – und werden nur auf Verknüpfungen geprüft. Alles andere (Profil-Pilot-Dateien, Config.xml, Katalog
        /// und Steuerdateien von USMT) wird immer vollständig geprüft. Ergebnis: Grund oder null.
        /// </summary>
        public static string TreeProblem(string root, bool hardlinkPayload, System.Threading.CancellationToken token)
        {
            if (!IsProtected(root)) return "„" + root + "“ ist nicht geschützt.";
            var stack = new Stack<string>();
            stack.Push(root);
            int count = 0;
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                foreach (var e in new DirectoryInfo(LongPath.L(dir)).EnumerateFileSystemInfos())
                {
                    if (++count > 2000000) return "Der Ordner enthält ungewöhnlich viele Einträge.";
                    string full = System.IO.Path.Combine(dir, e.Name);
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return "„" + full + "“ ist eine Verknüpfung.";
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (!IsProtected(LongPath.L(full))) return "„" + full + "“ ist nicht geschützt.";
                        stack.Push(full);
                        continue;
                    }
                    if (hardlinkPayload && InPayload(root, full) && LinkCount(full) > 1) continue;
                    if (!IsProtectedFile(LongPath.L(full))) return "„" + full + "“ ist nicht geschützt.";
                }
            }
            return null;
        }

        /// <summary>
        /// Werkzeugordner durchgehend geschützt? Inhalt (TreeProblem) und Weg dorthin (ChainProblem): Nur dann dürfen die
        /// unsignierten Regeldateien ohne bekannte Prüfsumme verwendet werden.
        /// </summary>
        public static bool SourceProtected(string dir, System.Threading.CancellationToken token)
        {
            try { return HasAcl(dir) && ChainProblem(dir) == null && TreeProblem(dir, false, token) == null; }
            catch (OperationCanceledException) { throw; }
            catch { return false; }
        }

        /// <summary>Liegt die Datei im Datenbereich von USMT, also unter „&lt;root&gt;\USMT\File\“?</summary>
        private static bool InPayload(string root, string full)
        {
            string rel = full.Substring(root.TrimEnd('\\').Length).Trim('\\');
            var parts = rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3 && parts[0].Equals("USMT", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("File", StringComparison.OrdinalIgnoreCase);
        }

        // DELETE, WRITE_DAC, WRITE_OWNER, GENERIC_ALL: erlaubt, den Ordner selbst umzubenennen oder sich das zu erlauben
        private const int ReplaceSelfMask = 0x100D0000;
        // FILE_DELETE_CHILD, GENERIC_ALL: erlaubt, Einträge eines Ordners umzubenennen oder zu löschen
        private const int ReplaceChildMask = 0x10000040;

        /// <summary>
        /// Kann ein normaler Benutzer den Speicherort oder einen übergeordneten Ordner austauschen (umbenennen, löschen,
        /// durch einen anderen ersetzen)? Geprüft wird jeder Ordner von der Laufwerkswurzel bis zum Speicherort: Besitzer
        /// nur Administratoren/SYSTEM/TrustedInstaller, kein fremdes Recht zum Löschen oder Rechteändern, und im
        /// übergeordneten Ordner kein fremdes Recht, Unterordner zu löschen. Ein noch nicht vorhandener Speicherort zählt
        /// nur über seinen übergeordneten Ordner. Ergebnis: Grund oder null.
        /// </summary>
        public static string ChainProblem(string store)
        {
            bool own;
            return ChainProblem(store, out own);
        }

        /// <param name="ownFolder">true, wenn das Problem am Speicherort selbst liegt (Besitzer oder Rechte des Ordners) und
        /// sich deshalb mit <see cref="Repair"/> beheben lässt; Probleme übergeordneter Ordner nicht.</param>
        public static string ChainProblem(string store, out bool ownFolder)
        {
            ownFolder = false;
            try
            {
                string full = System.IO.Path.GetFullPath(store).TrimEnd('\\');
                string root = System.IO.Path.GetPathRoot(full);
                for (string d = full; d != null && d.TrimEnd('\\').Length > root.TrimEnd('\\').Length; d = System.IO.Path.GetDirectoryName(d))
                {
                    if (Directory.Exists(d))
                    {
                        var acl = Directory.GetAccessControl(d);
                        var owner = acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
                        if (owner == null || !Trusted.Contains(owner.Value) || ForeignRight(acl, ReplaceSelfMask))
                        {
                            ownFolder = string.Equals(d.TrimEnd('\\'), full, StringComparison.OrdinalIgnoreCase);
                            return "„" + d + "“ kann auch ein normaler Benutzer umbenennen oder ersetzen" +
                                (owner == null || !Trusted.Contains(owner.Value) ? " (Besitzer ist " + Name(owner) + ")." : ".");
                        }
                    }
                    string parent = System.IO.Path.GetDirectoryName(d);
                    if (parent != null && ForeignRight(Directory.GetAccessControl(parent), ReplaceChildMask))
                        return "In „" + parent + "“ kann auch ein normaler Benutzer Ordner umbenennen oder löschen.";
                }
                return null;
            }
            catch (Exception ex) { return "Rechte des Speicherorts nicht prüfbar: " + ex.Message; }
        }

        /// <summary>Kontoname zu einer SID für Meldungen (sonst die SID selbst).</summary>
        private static string Name(SecurityIdentifier sid)
        {
            if (sid == null) return "unbekannt";
            try { return sid.Translate(typeof(NTAccount)).Value; }
            catch { return sid.Value; }
        }

        /// <summary>
        /// Berechtigungen eines Speicherorts anpassen („Berechtigungen anpassen“): Besitzer Administratoren für den Ordner und
        /// alles darin, Rechte nur für Administratoren und SYSTEM, Unterobjekte erben nur noch vom Ordner. Erst wird alles auf
        /// Verknüpfungen geprüft (dann keine Änderung), danach geändert. Nur mit Administratorrechten.
        /// </summary>
        public static void Repair(string dir)
        {
            if (Paths.IsReparse(dir)) throw new IOException("„" + dir + "“ ist eine Verknüpfung.");
            var items = new List<FileSystemInfo>();
            var open = new Stack<string>();
            open.Push(dir);
            while (open.Count > 0)
            {
                foreach (var e in new DirectoryInfo(open.Pop()).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("„" + e.FullName + "“ ist eine Verknüpfung – nichts geändert.");
                    items.Add(e);
                    if ((e.Attributes & FileAttributes.Directory) != 0) open.Push(e.FullName);
                }
            }
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            // zuerst die Rechte (Administratoren dürfen danach alles), dann die Besitzer
            Restrict(dir);
            var top = new DirectorySecurity();
            top.SetOwner(admins);
            Directory.SetAccessControl(dir, top);
            foreach (var e in items)
            {
                if ((e.Attributes & FileAttributes.Directory) != 0)
                {
                    var ds = new DirectorySecurity();
                    ds.SetOwner(admins);
                    Directory.SetAccessControl(e.FullName, ds);
                }
                else
                {
                    var fs = new FileSecurity();
                    fs.SetOwner(admins);
                    File.SetAccessControl(e.FullName, fs);
                }
            }
        }

        private static bool ForeignRight(FileSystemSecurity acl, int mask)
        {
            foreach (FileSystemAccessRule r in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow) continue;
                if ((r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
                if (Trusted.Contains(r.IdentityReference.Value)) continue;
                if (((int)r.FileSystemRights & mask) != 0) return true;
            }
            return false;
        }

        /// <summary>
        /// Rechte eines Protokollordners nachträglich auf Administratoren und SYSTEM beschränken (frühere Fassungen gaben
        /// der Gruppe „Benutzer“ Leserechte). Unterordner erben danach nur noch vom Ordner; Dateien erben ohnehin.
        /// </summary>
        public static void Restrict(string dir)
        {
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
            var ds = new DirectorySecurity();
            ds.SetAccessRuleProtection(true, false);
            ds.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(dir, ds);
            // jedes Unterobjekt einzeln: explizite Regeln entfernen, Schutz vor Vererbung aufheben – danach gelten nur noch
            // die Rechte des Ordners (Administratoren, SYSTEM). Verknüpfungen werden nicht betreten.
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                foreach (var e in new DirectoryInfo(stack.Pop()).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        Directory.SetAccessControl(e.FullName, InheritOnly(new DirectorySecurity(), Directory.GetAccessControl(e.FullName)));
                        stack.Push(e.FullName);
                    }
                    else File.SetAccessControl(e.FullName, InheritOnly(new FileSecurity(), File.GetAccessControl(e.FullName)));
                }
            }
        }

        /// <summary>Neue Rechte ohne explizite Regeln und mit Vererbung vom Ordner (leere DACL, nicht geschützt).</summary>
        private static T InheritOnly<T>(T fresh, T old) where T : FileSystemSecurity
        {
            fresh.SetAccessRuleProtection(false, false);
            foreach (FileSystemAccessRule r in old.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                fresh.RemoveAccessRuleSpecific(r);
            return fresh;
        }

        /// <summary>Hat ein Objekt im Protokollordner noch Rechte für andere Konten als Administratoren/SYSTEM? (Kontrolle nach Restrict)</summary>
        public static bool OthersCanRead(string dir)
        {
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                string d = stack.Pop();
                if (ForeignRules(Directory.GetAccessControl(d))) return true;
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) return true;
                    if ((e.Attributes & FileAttributes.Directory) != 0) stack.Push(e.FullName);
                    else if (ForeignRules(File.GetAccessControl(e.FullName))) return true;
                }
            }
            return false;
        }

        private static bool ForeignRules(FileSystemSecurity acl)
        {
            foreach (FileSystemAccessRule r in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                if (r.AccessControlType != AccessControlType.Allow) continue;
                string sid = r.IdentityReference.Value;
                if (sid != "S-1-5-32-544" && sid != "S-1-5-18") return true;
            }
            return false;
        }

        /// <summary>Datenträger mit Rechteverwaltung (NTFS, ReFS)? exFAT und FAT32 kennen keine Rechte.</summary>
        public static bool HasAcl(string path)
        {
            try
            {
                string f = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path))).DriveFormat;
                return f.Equals("NTFS", StringComparison.OrdinalIgnoreCase) || f.Equals("ReFS", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }

    /// <summary>
    /// Authenticode-Signatur prüfen (WinVerifyTrust) und Herausgeber Microsoft verlangen. Trägt eine Datei keine eigene
    /// Signatur, wird sie im Katalogspeicher von Windows gesucht (Katalogsignatur, z. B. Dateien des Windows ADK); der
    /// Herausgeber wird aus der geprüften Signatur selbst gelesen (Signaturkette von WinVerifyTrust).
    /// </summary>
    internal static class Signature
    {
        private static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        private const int TrustNoSignature = unchecked((int)0x800B0100);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustCatalogInfo
        {
            public uint cbStruct;
            public uint dwCatalogVersion;
            public IntPtr pcwszCatalogFilePath;
            public IntPtr pcwszMemberTag;
            public IntPtr pcwszMemberFilePath;
            public IntPtr hMemberFile;
            public IntPtr pbCalculatedFileHash;
            public uint cbCalculatedFileHash;
            public IntPtr pcCatalogContext;
            public IntPtr hCatAdmin;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WinTrustData
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pUnion;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct CatalogInfo
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string wszCatalogFile;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, IntPtr data);
        [DllImport("wintrust.dll")]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr hStateData);
        [DllImport("wintrust.dll")]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr pProvData, uint idxSigner, bool fCounterSigner, uint idxCounterSigner);
        [DllImport("wintrust.dll")]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr pSgnr, uint idxCert);

        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminAcquireContext(out IntPtr phCatAdmin, IntPtr pgSubsystem, uint dwFlags);
        [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptCATAdminAcquireContext2(out IntPtr phCatAdmin, IntPtr pgSubsystem, string pwszHashAlgorithm, IntPtr pStrongHashPolicy, uint dwFlags);
        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminReleaseContext(IntPtr hCatAdmin, uint dwFlags);
        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle(IntPtr hFile, ref uint pcbHash, byte[] pbHash, uint dwFlags);
        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr hCatAdmin, IntPtr hFile, ref uint pcbHash, byte[] pbHash, uint dwFlags);
        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr hCatAdmin, byte[] pbHash, uint cbHash, uint dwFlags, IntPtr phPrevCatInfo);
        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr hCatAdmin, IntPtr hCatInfo, uint dwFlags);
        [DllImport("wintrust.dll", SetLastError = true)]
        private static extern bool CryptCATCatalogInfoFromContext(IntPtr hCatInfo, ref CatalogInfo psCatInfo, uint dwFlags);

        /// <summary>Gültige Signatur von Microsoft: eingebettet oder über einen Katalog im Katalogspeicher von Windows.</summary>
        public static bool IsMicrosoft(string path, out string why)
        {
            bool unsigned;
            if (Embedded(path, out why, out unsigned)) return true;
            if (!unsigned) return false;
            string catWhy;
            if (Catalog(path, out catWhy)) return true;
            why = "keine eigene Signatur; " + catWhy;
            return false;
        }

        private static bool Embedded(string path, out string why, out bool unsigned)
        {
            why = "";
            unsigned = false;
            IntPtr pPath = IntPtr.Zero, pFile = IntPtr.Zero;
            try
            {
                pPath = Marshal.StringToHGlobalUni(path);
                var file = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo)), pcwszFilePath = pPath };
                pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
                Marshal.StructureToPtr(file, pFile, false);
                int result;
                bool ok = Verify(1, pFile, out result, out why);    // WTD_CHOICE_FILE
                unsigned = result == TrustNoSignature;
                return ok;
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return false;
            }
            finally
            {
                if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile);
                if (pPath != IntPtr.Zero) Marshal.FreeHGlobal(pPath);
            }
        }

        /// <summary>Datei im Katalogspeicher suchen (SHA-256, dann SHA-1) und die Katalogsignatur prüfen.</summary>
        private static bool Catalog(string path, out string why)
        {
            why = "auch nicht über einen Katalog von Windows signiert";
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                foreach (string algorithm in new[] { "SHA256", "SHA1" })
                {
                    IntPtr admin = IntPtr.Zero;
                    bool modern = true;
                    try
                    {
                        try
                        {
                            if (!CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, algorithm, IntPtr.Zero, 0)) admin = IntPtr.Zero;
                        }
                        catch (EntryPointNotFoundException)
                        {
                            // Windows 7: nur SHA-1
                            modern = false;
                            if (algorithm != "SHA1" || !CryptCATAdminAcquireContext(out admin, IntPtr.Zero, 0)) admin = IntPtr.Zero;
                        }
                        if (admin == IntPtr.Zero) continue;
                        fs.Position = 0;
                        byte[] hash = new byte[64];
                        uint size = (uint)hash.Length;
                        IntPtr handle = fs.SafeFileHandle.DangerousGetHandle();
                        bool hashed = modern
                            ? CryptCATAdminCalcHashFromFileHandle2(admin, handle, ref size, hash, 0)
                            : CryptCATAdminCalcHashFromFileHandle(handle, ref size, hash, 0);
                        if (!hashed || size == 0 || size > hash.Length) continue;
                        Array.Resize(ref hash, (int)size);
                        string result;
                        if (CatalogVerify(admin, path, hash, out result)) return true;
                        if (result != null) why = result;
                    }
                    finally
                    {
                        if (admin != IntPtr.Zero) CryptCATAdminReleaseContext(admin, 0);
                    }
                }
            }
            return false;
        }

        /// <summary>Jeden Katalog mit diesem Hash prüfen, bis einer gültig von Microsoft signiert ist. null = kein Katalog gefunden.</summary>
        private static bool CatalogVerify(IntPtr admin, string path, byte[] hash, out string why)
        {
            why = null;
            string tag = BitConverter.ToString(hash).Replace("-", "");
            IntPtr info = IntPtr.Zero;
            IntPtr pHash = IntPtr.Zero, pTag = IntPtr.Zero, pMember = IntPtr.Zero;
            try
            {
                pHash = Marshal.AllocHGlobal(hash.Length);
                Marshal.Copy(hash, 0, pHash, hash.Length);
                pTag = Marshal.StringToHGlobalUni(tag);
                pMember = Marshal.StringToHGlobalUni(path);
                IntPtr prev = IntPtr.Zero;
                for (int n = 0; n < 32; n++)
                {
                    IntPtr prevBox = Marshal.AllocHGlobal(IntPtr.Size);
                    try
                    {
                        Marshal.WriteIntPtr(prevBox, prev);
                        info = CryptCATAdminEnumCatalogFromHash(admin, hash, (uint)hash.Length, 0, prev == IntPtr.Zero ? IntPtr.Zero : prevBox);
                        // die Funktion gibt den vorigen Kontext selbst frei
                    }
                    finally { Marshal.FreeHGlobal(prevBox); }
                    if (info == IntPtr.Zero) return false;
                    prev = info;
                    var ci = new CatalogInfo { cbStruct = (uint)Marshal.SizeOf(typeof(CatalogInfo)) };
                    if (!CryptCATCatalogInfoFromContext(info, ref ci, 0) || string.IsNullOrEmpty(ci.wszCatalogFile)) continue;
                    IntPtr pCat = IntPtr.Zero, pUnion = IntPtr.Zero;
                    try
                    {
                        pCat = Marshal.StringToHGlobalUni(ci.wszCatalogFile);
                        var cat = new WinTrustCatalogInfo
                        {
                            cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustCatalogInfo)),
                            pcwszCatalogFilePath = pCat,
                            pcwszMemberTag = pTag,
                            pcwszMemberFilePath = pMember,
                            pbCalculatedFileHash = pHash,
                            cbCalculatedFileHash = (uint)hash.Length,
                            hCatAdmin = admin
                        };
                        pUnion = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustCatalogInfo)));
                        Marshal.StructureToPtr(cat, pUnion, false);
                        int result;
                        string catWhy;
                        if (Verify(2, pUnion, out result, out catWhy)) return true;    // WTD_CHOICE_CATALOG
                        why = "Katalog " + System.IO.Path.GetFileName(ci.wszCatalogFile) + ": " + catWhy;
                    }
                    finally
                    {
                        if (pUnion != IntPtr.Zero) Marshal.FreeHGlobal(pUnion);
                        if (pCat != IntPtr.Zero) Marshal.FreeHGlobal(pCat);
                    }
                }
                return false;
            }
            finally
            {
                if (info != IntPtr.Zero) CryptCATAdminReleaseCatalogContext(admin, info, 0);
                if (pMember != IntPtr.Zero) Marshal.FreeHGlobal(pMember);
                if (pTag != IntPtr.Zero) Marshal.FreeHGlobal(pTag);
                if (pHash != IntPtr.Zero) Marshal.FreeHGlobal(pHash);
            }
        }

        /// <summary>
        /// WinVerifyTrust mit Zustand aufrufen und den Herausgeber aus dem Zertifikat des geprüften Signierers lesen
        /// (keine zweite, getrennte Auswertung der Datei).
        /// </summary>
        private static bool Verify(uint choice, IntPtr pUnion, out int result, out string why)
        {
            why = "";
            IntPtr pData = IntPtr.Zero;
            bool opened = false;
            try
            {
                var data = new WinTrustData
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData)),
                    dwUIChoice = 2,       // WTD_UI_NONE
                    fdwRevocationChecks = 0,
                    dwUnionChoice = choice,
                    pUnion = pUnion,
                    dwStateAction = 1,    // WTD_STATEACTION_VERIFY
                    dwProvFlags = 0x1000  // WTD_CACHE_ONLY_URL_RETRIEVAL: keine Netzwerkabfragen
                };
                pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustData)));
                Marshal.StructureToPtr(data, pData, false);
                result = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, pData);
                opened = true;
                if (result != 0) { why = "Signatur ungültig oder fehlt, 0x" + result.ToString("X8"); return false; }
                var state = (WinTrustData)Marshal.PtrToStructure(pData, typeof(WinTrustData));
                IntPtr provider = WTHelperProvDataFromStateData(state.hWVTStateData);
                IntPtr signer = provider == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                IntPtr provCert = signer == IntPtr.Zero ? IntPtr.Zero : WTHelperGetProvCertFromChain(signer, 0);
                IntPtr context = provCert == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(provCert, IntPtr.Size);    // CRYPT_PROVIDER_CERT.pCert
                if (context == IntPtr.Zero) { why = "Signierer nicht lesbar"; return false; }
                using (var cert = new X509Certificate2(context))
                {
                    foreach (string part in cert.Subject.Split(','))
                        if (part.Trim() == "O=Microsoft Corporation") return true;
                    why = "Herausgeber ist nicht Microsoft";
                    return false;
                }
            }
            catch (Exception ex)
            {
                result = -1;
                why = ex.Message;
                return false;
            }
            finally
            {
                if (pData != IntPtr.Zero)
                {
                    if (opened)
                    {
                        try
                        {
                            var close = (WinTrustData)Marshal.PtrToStructure(pData, typeof(WinTrustData));
                            close.dwStateAction = 2;    // WTD_STATEACTION_CLOSE
                            Marshal.StructureToPtr(close, pData, false);
                            WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, pData);
                        }
                        catch { }
                    }
                    Marshal.FreeHGlobal(pData);
                }
            }
        }
    }
}
