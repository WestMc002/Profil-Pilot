// Profil Pilot – was gesichert werden kann (Ordner, Browser, Office, Windows-Einstellungen)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace ProfilPilot
{
    internal enum ItemKind { Folder, Chromium, Firefox, NetDrives, Printers, Wallpaper, Pst, Autocomplete, Files }

    /// <summary>Ein Eintrag der Sicherung. Quelle und Ablageort in der Sicherung ergeben sich nur aus der Id.</summary>
    internal sealed class Item
    {
        public string Id;
        public string Name;
        /// <summary>Deutscher Name für die Protokolldatei (null = wie Name, z. B. bei weiteren Ordnern).</summary>
        public string NameDe;
        public string Group;
        public char Glyph;
        public ItemKind Kind;
        /// <summary>Ordner im angemeldeten Profil (bei Browsern die Datenwurzel).</summary>
        public string Source;
        /// <summary>Unterordner bzw. Datei in der Sicherung, z. B. „Dateien\Dokumente“.</summary>
        public string Store;
        /// <summary>Prozessname und Programmdatei des Browsers.</summary>
        public string Process;
        public string Exe;
        /// <summary>Ergebnis der Messung.</summary>
        public bool Exists;
        public long Bytes;
        public int Files;
        public string Detail = "";
        /// <summary>Bei Ordnern: andere ausgewählte Ordner, die darin liegen (werden dort nicht doppelt gesichert).</summary>
        public List<string> Nested = new List<string>();
        /// <summary>Ordner liegt in OneDrive (kommt im neuen Profil über OneDrive wieder).</summary>
        public bool OneDrive;
        /// <summary>Vom Benutzer hinzugefügter Ordner („Weitere Ordner“).</summary>
        public bool Extra;
        /// <summary>Bei weiteren Ordnern: Pfad relativ zum Profil, wenn der Ordner im Profil liegt (sonst leer).</summary>
        public string ProfileRelative = "";
        /// <summary>Beim Wiederherstellen mit Administratorrechten: Der Benutzer hat das Ziel (Source) selbst gewählt.</summary>
        public bool TargetChosen;
        /// <summary>Bei Outlook-Datendateien: gefundene .pst-Dateien (außerhalb der persönlichen Ordner).</summary>
        public List<string> PstFiles = new List<string>();
        /// <summary>Bei ItemKind.Files: Dateinamen im Ordner Source.</summary>
        public string[] FileNames = new string[0];
        /// <summary>Wiederherstellen nur, wenn dieser Ordner im neuen Profil existiert (z. B. App installiert).</summary>
        public string RequireDir;

        /// <summary>Name in beiden Sprachen (für Protokollzeilen).</summary>
        public Msg Label { get { return new Msg(NameDe ?? Name, Name); } }
    }

    internal static class Catalog
    {
        public static readonly string GroupFolders = L.T("Persönliche Ordner");
        public static readonly string GroupBrowser = L.T("Browser-Lesezeichen");
        public static readonly string GroupOffice = L.T("Office und Outlook");
        public static readonly string GroupWindows = L.T("Windows-Einstellungen");
        public static readonly string GroupExtra = L.T("Weitere Ordner");
        public const int MaxExtras = 20;

        /// <summary>Deutsche Namen der festen Einträge (Id → Text) für die Protokolldatei.</summary>
        private static readonly Dictionary<string, string> NameIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Desktop", "Desktop" }, { "Dokumente", "Dokumente" }, { "Downloads", "Downloads" },
            { "Bilder", "Bilder" }, { "Musik", "Musik" }, { "Videos", "Videos" },
            { "Signaturen", "Outlook-Signaturen" }, { "Vorlagen", "Office-Vorlagen (z. B. Normal.dotm)" }, { "Woerterbuecher", "Benutzerwörterbücher" },
            { "Outlook", "Outlook-Datendateien (.pst)" }, { "Autovervollstaendigung", "Outlook-Autovervollständigung" }, { "Netzlaufwerke", "Netzlaufwerke" },
            { "Drucker", "Netzwerkdrucker" }, { "Hintergrund", "Desktop-Hintergrund" }, { "Kurznotizen", "Kurznotizen (Sticky Notes)" },
            { "Schnellzugriff", "Schnellzugriff im Explorer (angeheftete Ordner)" }
        };

        /// <summary>Alle Einträge mit den Pfaden des angemeldeten Benutzers.</summary>
        public static List<Item> Create()
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var l = new List<Item>();
            Folder(l, "Desktop", L.T("Desktop"), MenuHelper.Monitor, KnownFolders.Get(KnownFolders.Desktop), GroupFolders, @"Dateien\Desktop");
            Folder(l, "Dokumente", L.T("Dokumente"), MenuHelper.Document, KnownFolders.Get(KnownFolders.Documents), GroupFolders, @"Dateien\Dokumente");
            Folder(l, "Downloads", L.T("Downloads"), MenuHelper.Download, KnownFolders.Get(KnownFolders.Downloads), GroupFolders, @"Dateien\Downloads");
            Folder(l, "Bilder", L.T("Bilder"), MenuHelper.Photo, KnownFolders.Get(KnownFolders.Pictures), GroupFolders, @"Dateien\Bilder");
            Folder(l, "Musik", L.T("Musik"), MenuHelper.Audio, KnownFolders.Get(KnownFolders.Music), GroupFolders, @"Dateien\Musik");
            Folder(l, "Videos", L.T("Videos"), MenuHelper.Video, KnownFolders.Get(KnownFolders.Videos), GroupFolders, @"Dateien\Videos");

            l.Add(new Item { Id = "Chrome", Name = "Google Chrome", Group = GroupBrowser, Glyph = MenuHelper.Globe, Kind = ItemKind.Chromium,
                Source = Path.Combine(local, @"Google\Chrome\User Data"), Store = @"Browser\Chrome", Process = "chrome", Exe = "chrome.exe" });
            l.Add(new Item { Id = "Edge", Name = "Microsoft Edge", Group = GroupBrowser, Glyph = MenuHelper.Globe, Kind = ItemKind.Chromium,
                Source = Path.Combine(local, @"Microsoft\Edge\User Data"), Store = @"Browser\Edge", Process = "msedge", Exe = "msedge.exe" });
            l.Add(new Item { Id = "Firefox", Name = "Mozilla Firefox", Group = GroupBrowser, Glyph = MenuHelper.Globe, Kind = ItemKind.Firefox,
                Source = Path.Combine(roaming, @"Mozilla\Firefox"), Store = @"Browser\Firefox", Process = "firefox", Exe = "firefox.exe" });

            Folder(l, "Signaturen", L.T("Outlook-Signaturen"), MenuHelper.Mail, Path.Combine(roaming, @"Microsoft\Signatures"), GroupOffice, @"Office\Signaturen");
            Folder(l, "Vorlagen", L.T("Office-Vorlagen (z. B. Normal.dotm)"), MenuHelper.Document, Path.Combine(roaming, @"Microsoft\Templates"), GroupOffice, @"Office\Vorlagen");
            Folder(l, "Woerterbuecher", L.T("Benutzerwörterbücher"), MenuHelper.Document, Path.Combine(roaming, @"Microsoft\UProof"), GroupOffice, @"Office\Woerterbuecher");
            l.Add(new Item { Id = "Outlook", Name = L.T("Outlook-Datendateien (.pst)"), Group = GroupOffice, Glyph = MenuHelper.Mail, Kind = ItemKind.Pst,
                Source = CurrentUser.Profile, Store = @"Office\Outlook-Dateien", Process = "outlook" });
            l.Add(new Item { Id = "Autovervollstaendigung", Name = L.T("Outlook-Autovervollständigung"), Group = GroupOffice, Glyph = MenuHelper.Mail, Kind = ItemKind.Autocomplete,
                Source = Path.Combine(local, @"Microsoft\Outlook\RoamCache"), Store = @"Office\Autovervollstaendigung", Process = "outlook" });

            l.Add(new Item { Id = "Netzlaufwerke", Name = L.T("Netzlaufwerke"), Group = GroupWindows, Glyph = MenuHelper.Network, Kind = ItemKind.NetDrives, Store = @"Windows\Netzlaufwerke.txt" });
            l.Add(new Item { Id = "Drucker", Name = L.T("Netzwerkdrucker"), Group = GroupWindows, Glyph = MenuHelper.Print, Kind = ItemKind.Printers, Store = @"Windows\Drucker.txt" });
            l.Add(new Item { Id = "Hintergrund", Name = L.T("Desktop-Hintergrund"), Group = GroupWindows, Glyph = MenuHelper.Photo, Kind = ItemKind.Wallpaper, Store = @"Windows\Hintergrund" });
            string notesPkg = Path.Combine(local, @"Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe");
            l.Add(new Item { Id = "Kurznotizen", Name = L.T("Kurznotizen (Sticky Notes)"), Group = GroupWindows, Glyph = MenuHelper.Document, Kind = ItemKind.Files,
                Source = Path.Combine(notesPkg, "LocalState"), Store = @"Windows\Kurznotizen", Process = "Microsoft.Notes",
                FileNames = new[] { "plum.sqlite", "plum.sqlite-wal", "plum.sqlite-shm" }, RequireDir = notesPkg });
            l.Add(new Item { Id = "Schnellzugriff", Name = L.T("Schnellzugriff im Explorer (angeheftete Ordner)"), Group = GroupWindows, Glyph = MenuHelper.Pin, Kind = ItemKind.Files,
                Source = Path.Combine(roaming, @"Microsoft\Windows\Recent\AutomaticDestinations"), Store = @"Windows\Schnellzugriff",
                FileNames = new[] { "f01b4d95cf55d32a.automaticDestinations-ms" }, RequireDir = Path.Combine(roaming, @"Microsoft\Windows\Recent") });

            // Ordner, die in einem anderen Ordner liegen (z. B. Downloads in Dokumente), dort nicht doppelt sichern
            foreach (var a in l.Where(x => x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
                foreach (var b in l.Where(x => x != a && x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
                    if (Paths.IsInside(b.Source, a.Source) && !Paths.Same(a.Source, b.Source)) a.Nested.Add(b.Source);
            foreach (var it in l)
            {
                string t;
                if (NameIds.TryGetValue(it.Id, out t)) it.NameDe = t;
            }
            var od = OneDriveRoots();
            foreach (var it in l.Where(x => x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
                it.OneDrive = od.Any(r => Paths.IsInside(it.Source, r));
            return l;
        }

        /// <summary>Weiterer Ordner (vom Benutzer gewählt). n = laufende Nummer ab 1.</summary>
        public static Item Extra(int n, string path)
        {
            string leaf = Path.GetFileName(path.TrimEnd('\\'));
            string leafDe = null;
            if (string.IsNullOrEmpty(leaf))
            {
                leaf = L.F("Laufwerk {0}", path.Substring(0, 1));
                leafDe = L.De("Laufwerk {0}", path.Substring(0, 1));
            }
            string rel = "";
            if (Paths.IsInside(path, CurrentUser.Profile) && !Paths.Same(path, CurrentUser.Profile))
                rel = path.TrimEnd('\\').Substring(CurrentUser.Profile.TrimEnd('\\').Length + 1);
            return new Item
            {
                Id = "Weitere" + n,
                Name = leaf,
                NameDe = leafDe,
                Group = GroupExtra,
                Glyph = MenuHelper.Folder,
                Kind = ItemKind.Folder,
                Source = path,
                Store = @"Weitere\" + n + " " + Paths.SafeName(leaf),
                Extra = true,
                ProfileRelative = rel
            };
        }

        /// <summary>
        /// Darf dieser Ordner als weiterer Ordner gesichert werden? Nicht im Netzwerk, nicht das Profil selbst oder ein
        /// Laufwerk, nicht in einem der festen Ordner bzw. um sie herum, nicht doppelt. Ergebnis: Fehlertext oder null.
        /// </summary>
        public static string CheckExtra(string path, List<Item> items)
        {
            if (Paths.IsNetwork(path)) return L.T("Ordner im Netzwerk werden nicht gesichert.");
            if (Path.GetPathRoot(path).TrimEnd('\\').Length >= path.TrimEnd('\\').Length) return L.T("Ein ganzes Laufwerk lässt sich nicht als Ordner sichern.");
            if (Paths.Same(path, CurrentUser.Profile) || Paths.IsInside(CurrentUser.Profile, path)) return L.T("Das ganze Benutzerprofil bitte über „Komplettes Profil (USMT)“ umziehen.");
            if (Paths.IsInside(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return L.T("Ordner von Windows werden nicht gesichert.");
            Msg inProfile = ProtectedInProfile(path);
            if (inProfile != null) return inProfile;
            foreach (var it in items.Where(x => x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
            {
                if (Paths.Same(path, it.Source)) return L.F("Diesen Ordner gibt es schon („{0}“).", it.Name);
                if (Paths.IsInside(path, it.Source)) return L.F("Der Ordner liegt in „{0}“ und wird dort schon gesichert.", it.Name);
                if (Paths.IsInside(it.Source, path)) return L.F("Der Ordner enthält „{0}“. Bitte einen Ordner darin wählen.", it.Name);
            }
            return null;
        }

        /// <summary>
        /// Bereiche im Profil, die Programme und Windows selbst verwalten (AppData mit Autostart und Programmeinstellungen,
        /// versteckte Punkt-Ordner). Weitere Ordner werden dort weder gesichert noch hineingeschrieben. Ergebnis: Grund oder null.
        /// </summary>
        public static Msg ProtectedInProfile(string path)
        {
            string profile = CurrentUser.Profile;
            try { path = Path.GetFullPath(path); }
            catch { return Msg.Both("Pfad ungültig."); }
            if (!Paths.IsInside(path, profile)) return null;
            string rel = path.Substring(profile.TrimEnd('\\').Length).Trim('\\');
            foreach (string part in rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                if (part.StartsWith(".", StringComparison.Ordinal)) return Msg.Both("Versteckte Programmordner (beginnen mit „.“) sind nicht erlaubt.");
            string first = rel.Split('\\')[0];
            if (first.Equals("AppData", StringComparison.OrdinalIgnoreCase)) return Msg.Both("Ordner in AppData (Programmeinstellungen, Autostart) sind nicht erlaubt.");
            if (first.StartsWith("NTUSER", StringComparison.OrdinalIgnoreCase)) return Msg.Both("Nicht erlaubt.");
            return null;
        }

        /// <summary>Liegt das Ziel in einem Systemordner (Windows, Programme, ProgramData)?</summary>
        private static bool InSystemFolder(string target)
        {
            foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
            {
                string p = Environment.GetFolderPath(f);
                if (!string.IsNullOrEmpty(p) && Paths.IsInside(target, p)) return true;
            }
            return false;
        }

        /// <summary>
        /// Ziel außerhalb des eigenen Profils, das beim Wiederherstellen mit Administratorrechten eigens freigegeben werden muss
        /// (z. B. „Dokumente“ auf D: oder im Netzwerk umgeleitet)? Sonst null. Weitere Ordner aus der Sicherung sind dort ganz
        /// gesperrt (BlockedTarget). Mit normalen Rechten begrenzt Windows die Ziele selbst.
        /// </summary>
        public static string OutsideTarget(Item it)
        {
            if (!Usmt.IsElevated || it.Extra || string.IsNullOrEmpty(it.Source) || !Path.IsPathRooted(it.Source)) return null;
            string full = Path.GetFullPath(it.Source);
            return Paths.IsInside(full, CurrentUser.Profile) ? null : full;
        }

        /// <summary>
        /// Ziel für einen weiteren Ordner aus dem gewählten Ordner bilden: heißt er schon so, genau dieser, sonst ein Unterordner
        /// mit dem Namen (z. B. „C:\“ und „Skripte“ ergibt „C:\Skripte“). null, wenn der Name nicht taugt.
        /// </summary>
        public static string ChosenTarget(string picked, string name)
        {
            string leaf = Manifest.SimpleName(name);
            if (leaf.Length == 0) return null;
            string full = Path.GetFullPath(picked);
            if (string.Equals(Path.GetFileName(full.TrimEnd('\\')), leaf, StringComparison.OrdinalIgnoreCase)) return full.TrimEnd('\\');
            string target = Path.GetFullPath(Path.Combine(full, leaf));
            return string.Equals(Path.GetDirectoryName(target).TrimEnd('\\'), full.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? target : null;
        }

        /// <summary>Darf mit Administratorrechten in das Ziel dieses Eintrags geschrieben werden? Ergebnis: Grund oder null.</summary>
        public static Msg ElevatedProblem(Item it, ICollection<string> allowed)
        {
            string target;
            try { target = OutsideTarget(it); }
            catch { return Msg.Both("Ziel ungültig"); }
            if (target == null) return null;
            if (InSystemFolder(target)) return Msg.Both("Ziel in einem Systemordner – nicht erlaubt");
            if (Path.GetPathRoot(target).TrimEnd('\\').Length >= target.TrimEnd('\\').Length) return Msg.Both("Laufwerkswurzel – nicht erlaubt");
            if (Paths.IsInside(target, Path.GetDirectoryName(CurrentUser.Profile))) return Msg.Both("Ziel im Profil eines anderen Benutzers – nicht erlaubt");
            return allowed != null && allowed.Contains(target) ? null : Msg.Both("Ziel außerhalb des Profils nicht freigegeben");
        }

        /// <summary>Ziele, in die ein weiterer Ordner nicht zurückgeschrieben wird. Ergebnis: Grund oder null.</summary>
        /// <param name="approved">Mit Administratorrechten: Ziele außerhalb des Profils, die der Benutzer selbst gewählt hat; null = keine.</param>
        public static Msg BlockedTarget(string target, ICollection<string> approved = null)
        {
            try
            {
                if (string.IsNullOrEmpty(target) || !Manifest.FullLocalPath(target) || Paths.IsNetwork(target)) return Msg.Both("Ziel im Netzwerk oder ungültig – nicht erlaubt");
                if (!string.Equals(Path.GetFullPath(target), target, StringComparison.OrdinalIgnoreCase)) return Msg.Both("Ziel nicht eindeutig – nicht erlaubt");
                if (Path.GetPathRoot(target).TrimEnd('\\').Length >= target.TrimEnd('\\').Length) return Msg.Both("Laufwerkswurzel – nicht erlaubt");
                if (InSystemFolder(target)) return Msg.Both("Ziel in einem Systemordner – nicht erlaubt");
                // Pfad stammt aus der Sicherung: mit Administratorrechten nie außerhalb des eigenen Profils (ab 1.42), außer der
                // Benutzer hat das Ziel selbst gewählt (ab 1.43)
                if (Usmt.IsElevated && !Paths.IsInside(target, CurrentUser.Profile) && (approved == null || !approved.Contains(target))) return Msg.Both("mit Administratorrechten nur im eigenen Profil erlaubt");
                if (!Paths.IsInside(target, CurrentUser.Profile) && Paths.IsInside(target, Path.GetDirectoryName(CurrentUser.Profile)))
                    return Msg.Both("Ziel im Profil eines anderen Benutzers – nicht erlaubt");
                if (Paths.Same(target, CurrentUser.Profile)) return Msg.Both("Profilordner selbst – nicht erlaubt");
                Msg why = ProtectedInProfile(target);
                if (why != null) return new Msg(why.De.TrimEnd('.') + " (Ziel)", why.Ui.TrimEnd('.') + L.T(" (Ziel)"));
                if (Paths.IsLink(target)) return Msg.Both("Ziel ist eine Verknüpfung – nicht erlaubt");
            }
            catch { return Msg.Both("Ziel ungültig"); }
            return null;
        }

        /// <summary>Ordner, in denen OneDrive synchronisiert (persönlich und geschäftlich).</summary>
        public static List<string> OneDriveRoots()
        {
            var l = new List<string>();
            foreach (string v in new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" })
            {
                string p = Environment.GetEnvironmentVariable(v);
                if (!string.IsNullOrEmpty(p) && Directory.Exists(p) && !l.Contains(p, StringComparer.OrdinalIgnoreCase)) l.Add(p);
            }
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\OneDrive\Accounts"))
                    if (k != null)
                        foreach (string name in k.GetSubKeyNames())
                            using (var a = k.OpenSubKey(name))
                            {
                                string p = a == null ? null : a.GetValue("UserFolder") as string;
                                if (!string.IsNullOrEmpty(p) && Directory.Exists(p) && !l.Contains(p, StringComparer.OrdinalIgnoreCase)) l.Add(p);
                            }
            }
            catch { }
            return l;
        }

        /// <summary>
        /// .pst-Dateien im Profil suchen: im ganzen Profil außer AppData (dort nur Microsoft\Outlook) und außer den festen
        /// Ordnern, die selbst gesichert werden. covered = Anzahl .pst in diesen Ordnern.
        /// </summary>
        public static List<string> FindPst(string profile, IEnumerable<string> skip, System.Threading.CancellationToken token, out int covered)
        {
            covered = 0;
            var found = new List<string>();
            var skipList = skip.Where(s => !string.IsNullOrEmpty(s)).ToList();
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var roots = new List<string> { profile, Path.Combine(local, @"Microsoft\Outlook"), Path.Combine(roaming, @"Microsoft\Outlook") };
            string appData = Path.Combine(profile, "AppData");
            foreach (string root in roots)
            {
                if (!Directory.Exists(root)) continue;
                var stack = new Stack<string>();
                stack.Push(root);
                while (stack.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    string dir = stack.Pop();
                    List<FileSystemInfo> entries;
                    try { entries = new DirectoryInfo(LongPath.L(dir)).EnumerateFileSystemInfos().ToList(); }
                    catch { continue; }
                    foreach (var e in entries)
                    {
                        string full = Path.Combine(dir, e.Name);
                        if ((e.Attributes & FileAttributes.Directory) != 0)
                        {
                            if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if (root == profile && Paths.Same(full, appData)) continue;
                            if (root == profile && skipList.Any(s => Paths.Same(full, s)))
                            {
                                int n;
                                try { n = Directory.EnumerateFiles(LongPath.L(full), "*.pst", SearchOption.AllDirectories).Count(); } catch { n = 0; }
                                covered += n;
                                continue;
                            }
                            stack.Push(full);
                            continue;
                        }
                        if (!e.Name.EndsWith(".pst", StringComparison.OrdinalIgnoreCase) || Copier.IsCloudOnly(e.Attributes)) continue;
                        if (!found.Contains(full, StringComparer.OrdinalIgnoreCase)) found.Add(full);
                    }
                }
            }
            return found;
        }

        /// <summary>Neueste Datei „Stream_Autocomplete*.dat“ im Ordner RoamCache von Outlook oder null.</summary>
        public static string AutocompleteFile(string roamCache)
        {
            try
            {
                if (!Directory.Exists(roamCache)) return null;
                var f = new DirectoryInfo(roamCache).EnumerateFiles("Stream_Autocomplete*.dat")
                    .Where(x => (x.Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderByDescending(x => x.LastWriteTimeUtc).FirstOrDefault();
                return f == null ? null : f.FullName;
            }
            catch { return null; }
        }

        private static void Folder(List<Item> l, string id, string name, char glyph, string source, string group, string store)
        {
            l.Add(new Item { Id = id, Name = name, Group = group, Glyph = glyph, Kind = ItemKind.Folder, Source = source, Store = store });
        }

        public static Item Find(List<Item> items, string id)
        {
            return items.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Einträge messen (Größe, Anzahl, Hinweis). Läuft im Hintergrund; bricht bei Abbruch ab.
        /// </summary>
        public static void Measure(Item it, System.Threading.CancellationToken token, CopyFilter filter = null, IEnumerable<string> personalFolders = null)
        {
            it.Exists = false;
            it.Bytes = 0;
            it.Files = 0;
            switch (it.Kind)
            {
                case ItemKind.Folder:
                    if (string.IsNullOrEmpty(it.Source) || !Directory.Exists(LongPath.L(it.Source))) { it.Detail = L.T("nicht vorhanden"); return; }
                    long bytes; int files, cloud;
                    Copier.Measure(it.Source, it.Nested, token, out bytes, out files, out cloud, filter);
                    it.Exists = true;
                    it.Bytes = bytes;
                    it.Files = files;
                    it.Detail = files == 0 ? L.T("leer") : Paths.Size(bytes) + " · " + Paths.Count(files, "Datei", "Dateien");
                    if (it.OneDrive) it.Detail += L.T(" · in OneDrive");
                    if (cloud > 0) it.Detail += L.F(" · {0} nur online", Paths.Count(cloud, "Datei", "Dateien"));
                    if (it.Extra) it.Detail += " · " + it.Source;
                    return;
                case ItemKind.Pst:
                    {
                        int covered;
                        it.PstFiles = FindPst(it.Source, personalFolders ?? new string[0], token, out covered);
                        foreach (string f in it.PstFiles)
                        {
                            try { it.Bytes += new FileInfo(LongPath.L(f)).Length; } catch { }
                        }
                        it.Files = it.PstFiles.Count;
                        it.Exists = it.Files > 0;
                        it.Detail = it.Files == 0 ? L.T("keine außerhalb der persönlichen Ordner") : Paths.Count(it.Files, "Datei", "Dateien") + " · " + Paths.Size(it.Bytes);
                        if (covered > 0) it.Detail += L.F(" · {0} weitere in den persönlichen Ordnern", covered);
                        return;
                    }
                case ItemKind.Autocomplete:
                    {
                        string f = AutocompleteFile(it.Source);
                        it.Exists = f != null;
                        if (f != null)
                        {
                            try { it.Bytes = new FileInfo(f).Length; } catch { }
                            it.Files = 1;
                            it.Detail = Paths.Size(it.Bytes);
                        }
                        else it.Detail = L.T("nicht vorhanden");
                        return;
                    }
                case ItemKind.Files:
                    {
                        foreach (string n in it.FileNames)
                        {
                            try
                            {
                                var fi = new FileInfo(Path.Combine(it.Source, n));
                                if (fi.Exists && (fi.Attributes & FileAttributes.ReparsePoint) == 0) { it.Bytes += fi.Length; it.Files++; }
                            }
                            catch { }
                        }
                        it.Exists = it.Files > 0;
                        it.Detail = it.Exists ? Paths.Size(it.Bytes) : L.T("nicht vorhanden");
                        return;
                    }
                case ItemKind.Chromium:
                    {
                        var profiles = Browsers.ChromiumProfiles(it.Source);
                        it.Exists = profiles.Count > 0;
                        int count = 0;
                        foreach (string p in profiles)
                        {
                            try
                            {
                                var fi = new FileInfo(LongPath.L(Path.Combine(it.Source, p, "Bookmarks")));
                                it.Bytes += fi.Length;
                                it.Files++;
                                count += Bookmarks.Count(Path.Combine(it.Source, p, "Bookmarks"));
                            }
                            catch { }
                        }
                        it.Detail = !Directory.Exists(it.Source) ? L.T("nicht installiert")
                            : profiles.Count == 0 ? L.T("keine Lesezeichen")
                            : Paths.Count(count, "Lesezeichen", "Lesezeichen") + (profiles.Count > 1 ? L.F(" in {0} Profilen", profiles.Count) : "");
                        return;
                    }
                case ItemKind.Firefox:
                    {
                        var profiles = Browsers.FirefoxProfiles(it.Source);
                        it.Exists = profiles.Count > 0;
                        foreach (string p in profiles)
                            foreach (string f in Browsers.FirefoxFiles)
                            {
                                try
                                {
                                    var fi = new FileInfo(LongPath.L(Path.Combine(p, f)));
                                    if (fi.Exists) { it.Bytes += fi.Length; it.Files++; }
                                }
                                catch { }
                            }
                        it.Detail = !Directory.Exists(it.Source) ? L.T("nicht installiert")
                            : profiles.Count == 0 ? L.T("keine Lesezeichen")
                            : Paths.Size(it.Bytes) + (profiles.Count > 1 ? L.F(" · {0} Profile", profiles.Count) : "");
                        return;
                    }
                case ItemKind.NetDrives:
                    {
                        var list = NetDrives.Read();
                        it.Exists = list.Count > 0;
                        it.Files = list.Count;
                        it.Detail = list.Count == 0 ? L.T("keine") : string.Join(", ", list.Select(x => x.Key + " " + x.Value));
                        return;
                    }
                case ItemKind.Printers:
                    {
                        string def;
                        var list = Printers.Read(out def);
                        it.Exists = list.Count > 0;
                        it.Files = list.Count;
                        it.Detail = list.Count == 0 ? L.T("keine") : string.Join(", ", list);
                        return;
                    }
                case ItemKind.Wallpaper:
                    {
                        string file = Wallpaper.Current();
                        it.Exists = file != null;
                        if (file != null)
                        {
                            try { it.Bytes = new FileInfo(file).Length; it.Files = 1; } catch { }
                            it.Detail = Path.GetFileName(file);
                        }
                        else it.Detail = L.T("keins (Farbe oder Diashow)");
                        return;
                    }
            }
        }
    }
}
