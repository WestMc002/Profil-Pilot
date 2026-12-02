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
        public static readonly string GroupFolders = Texte.Get(TextId.GroupFolders);
        public static readonly string GroupBrowser = Texte.Get(TextId.GroupBrowser);
        public static readonly string GroupOffice = Texte.Get(TextId.GroupOffice);
        public static readonly string GroupWindows = Texte.Get(TextId.GroupWindows);
        public static readonly string GroupExtra = Texte.Get(TextId.GroupExtra);
        public const int MaxExtras = 20;

        /// <summary>Übersetzte Namen der festen Einträge (Id → Text), für den deutschen Namen in der Protokolldatei.</summary>
        private static readonly Dictionary<string, TextId> NameIds = new Dictionary<string, TextId>(StringComparer.OrdinalIgnoreCase)
        {
            { "Desktop", TextId.ItemDesktop }, { "Dokumente", TextId.ItemDocuments }, { "Downloads", TextId.ItemDownloads },
            { "Bilder", TextId.ItemPictures }, { "Musik", TextId.ItemMusic }, { "Videos", TextId.ItemVideos },
            { "Signaturen", TextId.ItemSignatures }, { "Vorlagen", TextId.ItemTemplates }, { "Woerterbuecher", TextId.ItemDictionaries },
            { "Outlook", TextId.ItemPst }, { "Autovervollstaendigung", TextId.ItemAutocomplete }, { "Netzlaufwerke", TextId.ItemNetDrives },
            { "Drucker", TextId.ItemPrinters }, { "Hintergrund", TextId.ItemWallpaper }, { "Kurznotizen", TextId.ItemStickyNotes },
            { "Schnellzugriff", TextId.ItemQuickAccess }
        };

        /// <summary>Alle Einträge mit den Pfaden des angemeldeten Benutzers.</summary>
        public static List<Item> Create()
        {
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var l = new List<Item>();
            Folder(l, "Desktop", Texte.Get(TextId.ItemDesktop), MenuHelper.Monitor, KnownFolders.Get(KnownFolders.Desktop), GroupFolders, @"Dateien\Desktop");
            Folder(l, "Dokumente", Texte.Get(TextId.ItemDocuments), MenuHelper.Document, KnownFolders.Get(KnownFolders.Documents), GroupFolders, @"Dateien\Dokumente");
            Folder(l, "Downloads", Texte.Get(TextId.ItemDownloads), MenuHelper.Download, KnownFolders.Get(KnownFolders.Downloads), GroupFolders, @"Dateien\Downloads");
            Folder(l, "Bilder", Texte.Get(TextId.ItemPictures), MenuHelper.Photo, KnownFolders.Get(KnownFolders.Pictures), GroupFolders, @"Dateien\Bilder");
            Folder(l, "Musik", Texte.Get(TextId.ItemMusic), MenuHelper.Audio, KnownFolders.Get(KnownFolders.Music), GroupFolders, @"Dateien\Musik");
            Folder(l, "Videos", Texte.Get(TextId.ItemVideos), MenuHelper.Video, KnownFolders.Get(KnownFolders.Videos), GroupFolders, @"Dateien\Videos");

            l.Add(new Item { Id = "Chrome", Name = "Google Chrome", Group = GroupBrowser, Glyph = MenuHelper.Globe, Kind = ItemKind.Chromium,
                Source = Path.Combine(local, @"Google\Chrome\User Data"), Store = @"Browser\Chrome", Process = "chrome", Exe = "chrome.exe" });
            l.Add(new Item { Id = "Edge", Name = "Microsoft Edge", Group = GroupBrowser, Glyph = MenuHelper.Globe, Kind = ItemKind.Chromium,
                Source = Path.Combine(local, @"Microsoft\Edge\User Data"), Store = @"Browser\Edge", Process = "msedge", Exe = "msedge.exe" });
            l.Add(new Item { Id = "Firefox", Name = "Mozilla Firefox", Group = GroupBrowser, Glyph = MenuHelper.Globe, Kind = ItemKind.Firefox,
                Source = Path.Combine(roaming, @"Mozilla\Firefox"), Store = @"Browser\Firefox", Process = "firefox", Exe = "firefox.exe" });

            Folder(l, "Signaturen", Texte.Get(TextId.ItemSignatures), MenuHelper.Mail, Path.Combine(roaming, @"Microsoft\Signatures"), GroupOffice, @"Office\Signaturen");
            Folder(l, "Vorlagen", Texte.Get(TextId.ItemTemplates), MenuHelper.Document, Path.Combine(roaming, @"Microsoft\Templates"), GroupOffice, @"Office\Vorlagen");
            Folder(l, "Woerterbuecher", Texte.Get(TextId.ItemDictionaries), MenuHelper.Document, Path.Combine(roaming, @"Microsoft\UProof"), GroupOffice, @"Office\Woerterbuecher");
            l.Add(new Item { Id = "Outlook", Name = Texte.Get(TextId.ItemPst), Group = GroupOffice, Glyph = MenuHelper.Mail, Kind = ItemKind.Pst,
                Source = CurrentUser.Profile, Store = @"Office\Outlook-Dateien", Process = "outlook" });
            l.Add(new Item { Id = "Autovervollstaendigung", Name = Texte.Get(TextId.ItemAutocomplete), Group = GroupOffice, Glyph = MenuHelper.Mail, Kind = ItemKind.Autocomplete,
                Source = Path.Combine(local, @"Microsoft\Outlook\RoamCache"), Store = @"Office\Autovervollstaendigung", Process = "outlook" });

            l.Add(new Item { Id = "Netzlaufwerke", Name = Texte.Get(TextId.ItemNetDrives), Group = GroupWindows, Glyph = MenuHelper.Network, Kind = ItemKind.NetDrives, Store = @"Windows\Netzlaufwerke.txt" });
            l.Add(new Item { Id = "Drucker", Name = Texte.Get(TextId.ItemPrinters), Group = GroupWindows, Glyph = MenuHelper.Print, Kind = ItemKind.Printers, Store = @"Windows\Drucker.txt" });
            l.Add(new Item { Id = "Hintergrund", Name = Texte.Get(TextId.ItemWallpaper), Group = GroupWindows, Glyph = MenuHelper.Photo, Kind = ItemKind.Wallpaper, Store = @"Windows\Hintergrund" });
            string notesPkg = Path.Combine(local, @"Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe");
            l.Add(new Item { Id = "Kurznotizen", Name = Texte.Get(TextId.ItemStickyNotes), Group = GroupWindows, Glyph = MenuHelper.Document, Kind = ItemKind.Files,
                Source = Path.Combine(notesPkg, "LocalState"), Store = @"Windows\Kurznotizen", Process = "Microsoft.Notes",
                FileNames = new[] { "plum.sqlite", "plum.sqlite-wal", "plum.sqlite-shm" }, RequireDir = notesPkg });
            l.Add(new Item { Id = "Schnellzugriff", Name = Texte.Get(TextId.ItemQuickAccess), Group = GroupWindows, Glyph = MenuHelper.Pin, Kind = ItemKind.Files,
                Source = Path.Combine(roaming, @"Microsoft\Windows\Recent\AutomaticDestinations"), Store = @"Windows\Schnellzugriff",
                FileNames = new[] { "f01b4d95cf55d32a.automaticDestinations-ms" }, RequireDir = Path.Combine(roaming, @"Microsoft\Windows\Recent") });

            // Ordner, die in einem anderen Ordner liegen (z. B. Downloads in Dokumente), dort nicht doppelt sichern
            foreach (var a in l.Where(x => x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
                foreach (var b in l.Where(x => x != a && x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
                    if (Paths.IsInside(b.Source, a.Source) && !Paths.Same(a.Source, b.Source)) a.Nested.Add(b.Source);
            foreach (var it in l)
            {
                TextId t;
                if (NameIds.TryGetValue(it.Id, out t)) it.NameDe = Texte.German(t);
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
                leaf = Texte.Get(TextId.DriveName, path.Substring(0, 1));
                leafDe = Texte.German(TextId.DriveName, path.Substring(0, 1));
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
            if (Paths.IsNetwork(path)) return Texte.Get(TextId.ExtraNetwork);
            if (Path.GetPathRoot(path).TrimEnd('\\').Length >= path.TrimEnd('\\').Length) return Texte.Get(TextId.ExtraWholeDrive);
            if (Paths.Same(path, CurrentUser.Profile) || Paths.IsInside(CurrentUser.Profile, path)) return Texte.Get(TextId.ExtraWholeProfile);
            if (Paths.IsInside(path, Environment.GetFolderPath(Environment.SpecialFolder.Windows))) return Texte.Get(TextId.ExtraWindows);
            Msg inProfile = ProtectedInProfile(path);
            if (inProfile != null) return inProfile;
            foreach (var it in items.Where(x => x.Kind == ItemKind.Folder && !string.IsNullOrEmpty(x.Source)))
            {
                if (Paths.Same(path, it.Source)) return Texte.Get(TextId.ExtraExists, it.Name);
                if (Paths.IsInside(path, it.Source)) return Texte.Get(TextId.ExtraInside, it.Name);
                if (Paths.IsInside(it.Source, path)) return Texte.Get(TextId.ExtraContains, it.Name);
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
            catch { return Texte.Both(TextId.PathInvalid); }
            if (!Paths.IsInside(path, profile)) return null;
            string rel = path.Substring(profile.TrimEnd('\\').Length).Trim('\\');
            foreach (string part in rel.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                if (part.StartsWith(".", StringComparison.Ordinal)) return Texte.Both(TextId.HiddenFolderNotAllowed);
            string first = rel.Split('\\')[0];
            if (first.Equals("AppData", StringComparison.OrdinalIgnoreCase)) return Texte.Both(TextId.AppDataNotAllowed);
            if (first.StartsWith("NTUSER", StringComparison.OrdinalIgnoreCase)) return Texte.Both(TextId.NotAllowed);
            return null;
        }

        /// <summary>Ziele, in die ein weiterer Ordner nicht zurückgeschrieben wird. Ergebnis: Grund oder null.</summary>
        public static Msg BlockedTarget(string target)
        {
            try
            {
                if (string.IsNullOrEmpty(target) || !Manifest.FullLocalPath(target) || Paths.IsNetwork(target)) return Texte.Both(TextId.TargetNetwork);
                if (!string.Equals(Path.GetFullPath(target), target, StringComparison.OrdinalIgnoreCase)) return Texte.Both(TextId.TargetAmbiguous);
                if (Path.GetPathRoot(target).TrimEnd('\\').Length >= target.TrimEnd('\\').Length) return Texte.Both(TextId.TargetDriveRoot);
                foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
                {
                    string p = Environment.GetFolderPath(f);
                    if (!string.IsNullOrEmpty(p) && Paths.IsInside(target, p)) return Texte.Both(TextId.TargetSystem);
                }
                if (!Paths.IsInside(target, CurrentUser.Profile) && Paths.IsInside(target, Path.GetDirectoryName(CurrentUser.Profile)))
                    return Texte.Both(TextId.TargetOtherProfile);
                if (Paths.Same(target, CurrentUser.Profile)) return Texte.Both(TextId.TargetProfileItself);
                Msg why = ProtectedInProfile(target);
                if (why != null) return new Msg(why.De.TrimEnd('.') + Texte.German(TextId.TargetSuffix), why.Ui.TrimEnd('.') + Texte.Get(TextId.TargetSuffix));
                if (Paths.IsLink(target)) return Texte.Both(TextId.TargetLink);
            }
            catch { return Texte.Both(TextId.TargetInvalid); }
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
                    if (string.IsNullOrEmpty(it.Source) || !Directory.Exists(LongPath.L(it.Source))) { it.Detail = Texte.Get(TextId.NotPresent); return; }
                    long bytes; int files, cloud;
                    Copier.Measure(it.Source, it.Nested, token, out bytes, out files, out cloud, filter);
                    it.Exists = true;
                    it.Bytes = bytes;
                    it.Files = files;
                    it.Detail = files == 0 ? Texte.Get(TextId.Empty) : Paths.Size(bytes) + " · " + Paths.Count(files, TextId.File, TextId.Files);
                    if (it.OneDrive) it.Detail += Texte.Get(TextId.InOneDrive);
                    if (cloud > 0) it.Detail += Texte.Get(TextId.OnlineOnly, Paths.Count(cloud, TextId.File, TextId.Files));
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
                        it.Detail = it.Files == 0 ? Texte.Get(TextId.PstNoneOutside) : Paths.Count(it.Files, TextId.File, TextId.Files) + " · " + Paths.Size(it.Bytes);
                        if (covered > 0) it.Detail += Texte.Get(TextId.PstMoreInFolders, covered);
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
                        else it.Detail = Texte.Get(TextId.NotPresent);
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
                        it.Detail = it.Exists ? Paths.Size(it.Bytes) : Texte.Get(TextId.NotPresent);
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
                        it.Detail = !Directory.Exists(it.Source) ? Texte.Get(TextId.NotInstalled)
                            : profiles.Count == 0 ? Texte.Get(TextId.NoBookmarks)
                            : Paths.Count(count, TextId.Bookmark, TextId.Bookmarks) + (profiles.Count > 1 ? Texte.Get(TextId.InProfiles, profiles.Count) : "");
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
                        it.Detail = !Directory.Exists(it.Source) ? Texte.Get(TextId.NotInstalled)
                            : profiles.Count == 0 ? Texte.Get(TextId.NoBookmarks)
                            : Paths.Size(it.Bytes) + (profiles.Count > 1 ? Texte.Get(TextId.ProfilesCount, profiles.Count) : "");
                        return;
                    }
                case ItemKind.NetDrives:
                    {
                        var list = NetDrives.Read();
                        it.Exists = list.Count > 0;
                        it.Files = list.Count;
                        it.Detail = list.Count == 0 ? Texte.Get(TextId.None) : string.Join(", ", list.Select(x => x.Key + " " + x.Value));
                        return;
                    }
                case ItemKind.Printers:
                    {
                        string def;
                        var list = Printers.Read(out def);
                        it.Exists = list.Count > 0;
                        it.Files = list.Count;
                        it.Detail = list.Count == 0 ? Texte.Get(TextId.None) : string.Join(", ", list);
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
                        else it.Detail = Texte.Get(TextId.NoWallpaper);
                        return;
                    }
            }
        }
    }
}
