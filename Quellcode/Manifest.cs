// Profil Pilot – Inhaltsverzeichnis einer Sicherung (Profil Pilot.ini)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProfilPilot
{
    /// <summary>
    /// Kopf und Inhalt einer Sicherung. Die Datei liegt im Sicherungsordner und kann von außen kommen: Sie wird mit
    /// Größengrenze gelesen, nur bekannte Einträge werden übernommen, und Pfade in der Sicherung ergeben sich nie aus
    /// der Datei, sondern nur aus der Id des Eintrags (siehe Catalog).
    /// </summary>
    /// <summary>Weiterer Ordner in der Sicherung: Originalpfad, Ablageordner und – falls im Profil – Pfad relativ zum Profil.</summary>
    internal sealed class ExtraInfo
    {
        public string Path = "";
        public string Folder = "";
        public string Relative = "";
    }

    internal sealed class Manifest
    {
        public const string FileName = "Profil Pilot.ini";
        /// <summary>
        /// Format 1: bis 1.5 (Dateiliste „Dateisatz.txt“ freiwillig, nur Namen). Format 2 (Vorabstände von 1.6): Dateiliste
        /// Pflicht, aber nur Namen. Format 3 ab 1.6: Dateiliste mit Status je erwarteter Datei (gesichert / gab es nicht);
        /// fehlt sie, ist sie unvollständig oder passt sie nicht zur Sicherung, wird der Eintrag vor jeder Änderung abgelehnt.
        /// </summary>
        public const int CurrentFormat = 3;
        /// <summary>Ab diesem Format ist die Dateiliste Pflicht.</summary>
        public const int FormatWithFileSets = 2;
        /// <summary>Ab diesem Format nennt die Dateiliste für jede erwartete Datei einen Status.</summary>
        public const int FormatWithSetState = 3;
        private const long MaxSize = 256 * 1024;

        public int Format = CurrentFormat;
        public string ProgramVersion = "";
        public string User = "";
        public string Sid = "";
        public string Computer = "";
        public DateTime Date = DateTime.Now;
        /// <summary>false = Sicherung wurde abgebrochen.</summary>
        public bool Complete = true;
        /// <summary>Gesicherte Einträge: Id → (Dateien, Bytes).</summary>
        public readonly Dictionary<string, KeyValuePair<int, long>> Items = new Dictionary<string, KeyValuePair<int, long>>(StringComparer.OrdinalIgnoreCase);
        public string FirefoxDefault = "";
        public string WallpaperFile = "";
        public string WallpaperStyle = "";
        public readonly Dictionary<string, ExtraInfo> Extras = new Dictionary<string, ExtraInfo>(StringComparer.OrdinalIgnoreCase);
        private static readonly Regex ExtraId = new Regex("^Weitere([1-9][0-9]?)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

        /// <summary>Nummer eines weiteren Ordners aus der Id („Weitere3“ → 3) oder 0.</summary>
        public static int ExtraNumber(string id)
        {
            try
            {
                var m = ExtraId.Match(id ?? "");
                int n;
                return m.Success && int.TryParse(m.Groups[1].Value, out n) && n <= Catalog.MaxExtras ? n : 0;
            }
            catch (RegexMatchTimeoutException) { return 0; }
        }

        public void Set(string id, int files, long bytes)
        {
            Items[id] = new KeyValuePair<int, long>(files, bytes);
        }

        public void Save(string folder)
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append("[Profil Pilot]\r\n");
            Add(sb, "Format", Format.ToString(c));
            Add(sb, "Programmversion", AppInfo.Version);
            Add(sb, "Benutzer", User);
            Add(sb, "SID", Sid);
            Add(sb, "Rechner", Computer);
            Add(sb, "Datum", Date.ToString("yyyy-MM-ddTHH:mm:ss", c));
            Add(sb, "Vollstaendig", Complete ? "1" : "0");
            sb.Append("\r\n[Inhalt]\r\n");
            foreach (var x in Items)
            {
                Add(sb, x.Key + ".Dateien", x.Value.Key.ToString(c));
                Add(sb, x.Key + ".Bytes", x.Value.Value.ToString(c));
            }
            if (FirefoxDefault.Length > 0) Add(sb, "Firefox.Standardprofil", FirefoxDefault);
            if (WallpaperFile.Length > 0) Add(sb, "Hintergrund.Datei", WallpaperFile);
            if (WallpaperStyle.Length > 0) Add(sb, "Hintergrund.Anordnung", WallpaperStyle);
            foreach (var x in Extras)
            {
                Add(sb, x.Key + ".Pfad", x.Value.Path);
                Add(sb, x.Key + ".Ordner", x.Value.Folder);
                Add(sb, x.Key + ".ImProfil", x.Value.Relative);
            }
            string path = Path.Combine(folder, FileName), tmp = path + ".neu";
            File.WriteAllText(LongPath.L(tmp), sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(LongPath.L(path))) File.Replace(LongPath.L(tmp), LongPath.L(path), null);
            else File.Move(LongPath.L(tmp), LongPath.L(path));
        }

        private static void Add(StringBuilder sb, string key, string value)
        {
            sb.Append(key).Append('=').Append(Job.Clean(value ?? "")).Append("\r\n");
        }

        /// <summary>Sicherung lesen; null mit Fehlertext, wenn keine gültige Sicherung.</summary>
        public static Manifest Load(string folder, out string error)
        {
            error = null;
            try
            {
                string path = Path.Combine(folder, FileName);
                var fi = new FileInfo(LongPath.L(path));
                if (!fi.Exists) { error = L.F("In diesem Ordner liegt keine Sicherung von Profil Pilot ({0} fehlt).", FileName); return null; }
                // ein Öffnen, Grenze beim Lesen (nicht erst die Größe prüfen und dann erneut öffnen)
                var content = SafeIo.ReadLines(LongPath.L(path), (int)MaxSize, Encoding.UTF8);
                if (content == null) { error = L.F("{0} ist zu groß.", FileName); return null; }
                var known = new HashSet<string>(Catalog.Create().Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
                var m = new Manifest { Format = 0 };
                var c = CultureInfo.InvariantCulture;
                var files = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var bytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in content)
                {
                    int i = raw.IndexOf('=');
                    if (i <= 0) continue;
                    string key = raw.Substring(0, i).Trim(), v = Job.Clean(raw.Substring(i + 1).Trim());
                    if (v.Length > 1024) continue;
                    switch (key)
                    {
                        case "Format": int.TryParse(v, NumberStyles.Integer, c, out m.Format); continue;
                        case "Programmversion": m.ProgramVersion = v; continue;
                        case "Benutzer": m.User = v; continue;
                        case "SID": m.Sid = v; continue;
                        case "Rechner": m.Computer = v; continue;
                        case "Datum":
                            DateTime d;
                            if (DateTime.TryParseExact(v, "yyyy-MM-ddTHH:mm:ss", c, DateTimeStyles.None, out d)) m.Date = d;
                            continue;
                        case "Vollstaendig": m.Complete = v != "0"; continue;
                        case "Firefox.Standardprofil": m.FirefoxDefault = SimpleName(v); continue;
                        case "Hintergrund.Datei": m.WallpaperFile = SimpleName(v); continue;
                        case "Hintergrund.Anordnung": m.WallpaperStyle = v.Length <= 8 ? v : ""; continue;
                    }
                    int dot = key.LastIndexOf('.');
                    if (dot <= 0) continue;
                    string id = key.Substring(0, dot), field = key.Substring(dot + 1);
                    int extra = ExtraNumber(id);
                    if (!known.Contains(id) && extra == 0) continue;
                    if (extra > 0 && (field == "Pfad" || field == "Ordner" || field == "ImProfil"))
                    {
                        ExtraInfo x;
                        if (!m.Extras.TryGetValue(id, out x)) m.Extras[id] = x = new ExtraInfo();
                        if (field == "Pfad") x.Path = v;
                        else if (field == "Ordner") x.Folder = v;
                        else x.Relative = v;
                        continue;
                    }
                    if (field == "Dateien") { int n; if (int.TryParse(v, NumberStyles.Integer, c, out n) && n >= 0) files[id] = n; }
                    else if (field == "Bytes") { long n; if (long.TryParse(v, NumberStyles.Integer, c, out n) && n >= 0) bytes[id] = n; }
                }
                if (m.Format < 1) { error = L.F("{0} ist nicht lesbar.", FileName); return null; }
                if (m.Format > CurrentFormat) { error = L.T("Diese Sicherung stammt von einer neueren Version von Profil Pilot. Bitte Profil Pilot aktualisieren."); return null; }
                // weitere Ordner nur mit gültigen Angaben übernehmen
                foreach (string id in m.Extras.Keys.ToList())
                {
                    var x = m.Extras[id];
                    if (!ValidExtra(ExtraNumber(id), x)) { m.Extras.Remove(id); files.Remove(id); bytes.Remove(id); }
                }
                foreach (string id in files.Keys.Union(bytes.Keys, StringComparer.OrdinalIgnoreCase).ToList())
                    if (ExtraNumber(id) > 0 && !m.Extras.ContainsKey(id)) { files.Remove(id); bytes.Remove(id); }
                foreach (string id in files.Keys.Union(bytes.Keys, StringComparer.OrdinalIgnoreCase))
                {
                    int n;
                    long b;
                    files.TryGetValue(id, out n);
                    bytes.TryGetValue(id, out b);
                    m.Set(id, n, b);
                }
                return m;
            }
            catch (Exception ex)
            {
                error = L.F("Die Sicherung konnte nicht gelesen werden: {0}", ex.Message);
                return null;
            }
        }

        private static bool ValidExtra(int n, ExtraInfo x)
        {
            if (n <= 0) return false;
            if (SimpleName(x.Folder).Length == 0 || !x.Folder.StartsWith(n + " ", StringComparison.Ordinal)) return false;
            // nur vollständige lokale Pfade „X:\…“: „\Ordner“ (ohne Laufwerk) und „C:Ordner“ (relativ zum aktuellen Ordner) gelten
            // zwar als „rooted“, hängen aber vom aktuellen Ordner ab (globale Vorgabe vom 27.11.2026: relative Pfade vor der
            // Prüfung genau so auflösen wie beim Zugriff – hier gar nicht erst annehmen); UNC und Gerätepfade ebenso nicht
            if (!FullLocalPath(x.Path) || x.Path.Contains("..")) return false;
            if (x.Path.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0) return false;
            if (x.Relative.Length > 0)
            {
                if (System.IO.Path.IsPathRooted(x.Relative) || x.Relative.Contains("..") || x.Relative.Contains(":") || x.Relative.StartsWith("\\")) return false;
                foreach (string part in x.Relative.Split('\\'))
                    if (SimpleName(part).Length == 0) return false;
            }
            return true;
        }

        /// <summary>Vollständiger Pfad mit Laufwerksbuchstaben („X:\…“), kein UNC-, Geräte- oder relativer Pfad.</summary>
        public static bool FullLocalPath(string p)
        {
            return p != null && p.Length >= 3 && p.Length <= 1024 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= 'a' && p[0] <= 'z')) &&
                p[1] == ':' && p[2] == '\\' && p.IndexOf(':', 2) < 0 && !p.Contains("/");
        }

        /// <summary>Nur ein einfacher Datei- bzw. Ordnername (keine Pfade, kein „..“), sonst leer.</summary>
        public static string SimpleName(string v)
        {
            if (string.IsNullOrEmpty(v) || v.Length > 255 || v == "." || v == "..") return "";
            if (v.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || v.Contains("..")) return "";
            return v;
        }
    }
}
