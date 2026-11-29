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
                return dir;
            }
            catch (Exception ex)
            {
                job.Warn("USMT-Protokolle konnten nicht aufbewahrt werden: " + ex.Message);
                return null;
            }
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
        };

        private static string Sha256(string file)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// USMT in einen neuen, geschützten Arbeitsordner kopieren und prüfen: alle .exe/.dll von Microsoft signiert; die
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
            int checkedFiles = 0;
            foreach (string f in Directory.EnumerateFiles(work, "*.*", SearchOption.AllDirectories))
            {
                string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                if (ext != ".exe" && ext != ".dll") continue;
                job.Token.ThrowIfCancellationRequested();
                string why;
                if (!Signature.IsMicrosoft(f, out why))
                    throw new InvalidOperationException("USMT-Datei nicht von Microsoft signiert: " + f.Substring(work.Length + 1) + " (" + why + ")");
                checkedFiles++;
            }
            job.Log("USMT " + Version(work) + ": " + checkedFiles + " Programmdateien geprüft, alle von Microsoft signiert.");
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
                DataReceivedEventHandler log = (s, e) =>
                {
                    string line = e.Data;
                    if (!string.IsNullOrWhiteSpace(line)) job.Log("  " + line.Trim());
                };
                p.OutputDataReceived += log;
                p.ErrorDataReceived += log;
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                while (!p.WaitForExit(500))
                {
                    ReadProgress(progressFile, job);
                    if (job.Token.IsCancellationRequested)
                    {
                        job.Log(exe + " wird beendet …");
                        try { p.Kill(); } catch { }
                        p.WaitForExit(15000);
                        throw new OperationCanceledException();
                    }
                }
                p.WaitForExit(); // auch die umgeleitete Ausgabe vollständig lesen
                ReadProgress(progressFile, job);
                return p.ExitCode;
            }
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

        /// <summary>Rückgabewert von USMT in Worten (bekannte Werte, sonst nur die Zahl).</summary>
        public static string ExitText(int code)
        {
            switch (code)
            {
                case 0: return "erfolgreich";
                case 3010: return "erfolgreich, Neustart nötig";
                case 2: return "abgebrochen";
                case 11: return "ungültige Angaben auf der Befehlszeile";
                case 34: return "keine ausreichenden Rechte";
                case 61: return "wegen eines Fehlers angehalten";
            }
            return "Rückgabewert " + code;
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
                            return "„" + d + "“ kann auch ein normaler Benutzer umbenennen oder ersetzen.";
                    }
                    string parent = System.IO.Path.GetDirectoryName(d);
                    if (parent != null && ForeignRight(Directory.GetAccessControl(parent), ReplaceChildMask))
                        return "In „" + parent + "“ kann auch ein normaler Benutzer Ordner umbenennen oder löschen.";
                }
                return null;
            }
            catch (Exception ex) { return "Rechte des Speicherorts nicht prüfbar: " + ex.Message; }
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

    /// <summary>Authenticode-Signatur prüfen (WinVerifyTrust) und Herausgeber Microsoft verlangen.</summary>
    internal static class Signature
    {
        private static readonly Guid GenericVerifyV2 = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint cbStruct;
            public IntPtr pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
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
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, IntPtr data);

        public static bool IsMicrosoft(string path, out string why)
        {
            why = "";
            IntPtr pPath = IntPtr.Zero, pFile = IntPtr.Zero, pData = IntPtr.Zero;
            try
            {
                pPath = Marshal.StringToHGlobalUni(path);
                var file = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustFileInfo)), pcwszFilePath = pPath };
                pFile = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustFileInfo)));
                Marshal.StructureToPtr(file, pFile, false);
                var data = new WinTrustData
                {
                    cbStruct = (uint)Marshal.SizeOf(typeof(WinTrustData)),
                    dwUIChoice = 2,       // WTD_UI_NONE
                    fdwRevocationChecks = 0,
                    dwUnionChoice = 1,    // WTD_CHOICE_FILE
                    pFile = pFile,
                    dwStateAction = 0,
                    dwProvFlags = 0x1000  // WTD_CACHE_ONLY_URL_RETRIEVAL: keine Netzwerkabfragen
                };
                pData = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(WinTrustData)));
                Marshal.StructureToPtr(data, pData, false);
                int result = WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, pData);
                if (result != 0) { why = "Signatur ungültig oder fehlt, 0x" + result.ToString("X8"); return false; }
                using (var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(path)))
                {
                    foreach (string part in cert.Subject.Split(','))
                        if (part.Trim() == "O=Microsoft Corporation") return true;
                    why = "Herausgeber ist nicht Microsoft";
                    return false;
                }
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return false;
            }
            finally
            {
                if (pData != IntPtr.Zero) Marshal.FreeHGlobal(pData);
                if (pFile != IntPtr.Zero) Marshal.FreeHGlobal(pFile);
                if (pPath != IntPtr.Zero) Marshal.FreeHGlobal(pPath);
            }
        }
    }
}
