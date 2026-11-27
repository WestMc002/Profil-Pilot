// Profil Pilot – Sichern und Wiederherstellen (läuft im Hintergrund)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ProfilPilot
{
    internal static class Engine
    {
        public const string BackupLog = "Protokoll Sichern.txt";
        public const string RestoreLog = "Protokoll Wiederherstellen.txt";
        private const string Aside = ".vor-Profil-Pilot";

        // ================================================================== Sichern

        /// <summary>
        /// Ausgewählte Einträge in einen neuen Ordner unter targetRoot sichern („&lt;Benutzer&gt; JJJJ-MM-TT HHMM“).
        /// Der Ordner steht danach in job.Folder (auch bei Abbruch).
        /// </summary>
        public static void Backup(List<Item> items, string targetRoot, Job job, CopyFilter filter)
        {
            job.Phase = "Vorbereiten";
            job.Log("Profil Pilot " + AppInfo.Version + " – Sichern");
            job.Log("Benutzer: " + CurrentUser.Name + " auf " + Environment.MachineName);
            if (filter != null && !filter.IsEmpty) job.Log("Ausgeschlossen werden: " + filter.Describe());
            var personal = items.Where(i => i.Kind == ItemKind.Folder && !i.Extra && !string.IsNullOrEmpty(i.Source)).Select(i => i.Source).ToList();
            long total = 0;
            int files = 0;
            foreach (var it in items)
            {
                job.Token.ThrowIfCancellationRequested();
                job.Current = it.Name;
                Catalog.Measure(it, job.Token, filter, personal);
                total += it.Bytes;
                files += it.Files;
            }
            job.SetTotal(total, files);

            string baseName = Paths.SafeName(Environment.UserName) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmm");
            string folder = Path.Combine(targetRoot, baseName);
            for (int n = 2; Directory.Exists(LongPath.L(folder)); n++) folder = Path.Combine(targetRoot, baseName + " (" + n + ")");
            Directory.CreateDirectory(LongPath.L(folder));
            job.Folder = folder;
            job.Log("Ziel: " + folder);

            var m = new Manifest
            {
                User = CurrentUser.Name,
                Sid = CurrentUser.Sid,
                Computer = Environment.MachineName,
                Date = DateTime.Now
            };
            var copier = new Copier(job) { OnlyNewer = false, Filter = filter };
            try
            {
                foreach (var it in items)
                {
                    job.Token.ThrowIfCancellationRequested();
                    job.Phase = it.Name;
                    job.Log("— " + it.Name + " —");
                    RunItem(it, job, () => BackupItem(it, folder, copier, m, job));
                }
            }
            catch (OperationCanceledException)
            {
                m.Complete = false;
                try { m.Save(folder); } catch { }
                throw;
            }
            m.Save(folder);
        }

        /// <summary>Einen Eintrag ausführen und das Ergebnis für den Bericht festhalten.</summary>
        private static void RunItem(Item it, Job job, Action work)
        {
            int e0 = job.Errors, w0 = job.Warnings;
            job.Note = null;
            job.Skipped = false;
            try { work(); }
            catch (OperationCanceledException)
            {
                job.Entry(it.Name, "Fehler", "abgebrochen");
                throw;
            }
            catch (Exception ex)
            {
                job.Error(it.Name + ": " + ex.Message);
            }
            string status = job.Errors > e0 ? "Fehler" : job.Warnings > w0 ? "Hinweis" : job.Skipped ? "übersprungen" : "OK";
            job.Entry(it.Name, status, job.Note ?? "");
        }

        private static string RelativeTo(string path, string root)
        {
            if (!Paths.IsInside(path, root) || Paths.Same(path, root)) return null;
            return path.Substring(root.TrimEnd('\\').Length + 1);
        }

        private static void BackupItem(Item it, string folder, Copier copier, Manifest m, Job job)
        {
            var r = new CopyResult();
            string store = Path.Combine(folder, it.Store);
            switch (it.Kind)
            {
                case ItemKind.Folder:
                    if (!it.Exists) { job.Log("Nicht vorhanden – übersprungen."); job.Skipped = true; job.Note = "nicht vorhanden"; return; }
                    if (it.Extra) job.Log("Ordner: " + it.Source);
                    foreach (string nested in it.Nested) job.Log("Ohne " + nested + " (eigener Eintrag)");
                    copier.CopyTree(it.Source, store, it.Nested, r);
                    m.Set(it.Id, r.Copied + r.Same, r.Bytes);
                    if (it.Extra) m.Extras[it.Id] = new ExtraInfo { Path = it.Source, Folder = Path.GetFileName(it.Store), Relative = it.ProfileRelative ?? "" };
                    job.Note = Summary(r);
                    job.Log(job.Note);
                    return;

                case ItemKind.Pst:
                    {
                        if (it.PstFiles.Count == 0) { job.Log("Keine .pst-Dateien außerhalb der persönlichen Ordner."); job.Skipped = true; job.Note = "keine gefunden"; return; }
                        foreach (string f in it.PstFiles)
                        {
                            string rel = RelativeTo(f, CurrentUser.Profile);
                            if (rel == null) { job.Warn(".pst-Datei außerhalb des Profils nicht gesichert: " + f); continue; }
                            string dst = Path.Combine(store, rel);
                            Directory.CreateDirectory(LongPath.L(Path.GetDirectoryName(dst)));
                            if (copier.CopyFile(new FileInfo(LongPath.L(f)), f, dst, r)) job.Log(f);
                        }
                        m.Set(it.Id, r.Copied + r.Same, r.Bytes);
                        job.Note = Paths.Count(r.Copied + r.Same, "Datei", "Dateien") + " (" + Paths.Size(r.Bytes) + ")";
                        return;
                    }

                case ItemKind.Autocomplete:
                    {
                        string f = Catalog.AutocompleteFile(it.Source);
                        if (f == null) { job.Log("Nicht vorhanden – übersprungen."); job.Skipped = true; job.Note = "nicht vorhanden"; return; }
                        Directory.CreateDirectory(LongPath.L(store));
                        if (copier.CopyFile(new FileInfo(LongPath.L(f)), f, Path.Combine(store, "Stream_Autocomplete.dat"), r))
                        {
                            m.Set(it.Id, 1, r.Bytes);
                            job.Note = Paths.Size(r.Bytes);
                        }
                        return;
                    }

                case ItemKind.Files:
                    {
                        int n = 0;
                        var present = new List<string>();
                        foreach (string name in it.FileNames)
                        {
                            string src = Path.Combine(it.Source, name);
                            var fi = new FileInfo(LongPath.L(src));
                            if (!fi.Exists || (fi.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                            present.Add(name);
                            Directory.CreateDirectory(LongPath.L(store));
                            if (copier.CopyFile(fi, src, Path.Combine(store, name), r)) n++;
                        }
                        if (n == 0) { job.Log("Nicht vorhanden – übersprungen."); job.Skipped = true; job.Note = "nicht vorhanden"; return; }
                        WriteSet(store, present, job);
                        m.Set(it.Id, n, r.Bytes);
                        job.Note = Paths.Size(r.Bytes);
                        return;
                    }

                case ItemKind.Chromium:
                    {
                        var profiles = Browsers.ChromiumProfiles(it.Source);
                        if (profiles.Count == 0) { job.Log("Keine Lesezeichen gefunden."); job.Skipped = true; job.Note = "keine Lesezeichen"; return; }
                        int total = 0;
                        foreach (string p in profiles)
                        {
                            string src = Path.Combine(it.Source, p, "Bookmarks");
                            string dir = Path.Combine(store, p);
                            Directory.CreateDirectory(LongPath.L(dir));
                            string dst = Path.Combine(dir, "Bookmarks");
                            if (!copier.CopyFile(new FileInfo(LongPath.L(src)), src, dst, r)) continue;
                            string name = Browsers.ChromiumProfileName(it.Source, p);
                            string html = Path.Combine(folder, "Browser", "Lesezeichen " + it.Id + (profiles.Count > 1 ? " - " + Paths.SafeName(name) : "") + ".html");
                            try
                            {
                                int count = Bookmarks.ToHtml(dst, html);
                                total += count;
                                job.Log("Profil „" + name + "“: " + Paths.Count(count, "Lesezeichen", "Lesezeichen") + ", zusätzlich als " + Path.GetFileName(html));
                            }
                            catch (Exception ex) { job.Warn("Profil „" + name + "“: HTML-Datei nicht erstellt – " + ex.Message); }
                        }
                        m.Set(it.Id, total, r.Bytes);
                        job.Note = Paths.Count(total, "Lesezeichen", "Lesezeichen") + ", zusätzlich als HTML-Datei";
                        return;
                    }

                case ItemKind.Firefox:
                    {
                        if (Browsers.Running(it.Process)) job.Warn("Firefox lief während der Sicherung – die neuesten Lesezeichen fehlen eventuell.");
                        var profiles = Browsers.FirefoxProfiles(it.Source);
                        if (profiles.Count == 0) { job.Log("Keine Lesezeichen gefunden."); job.Skipped = true; job.Note = "keine Lesezeichen"; return; }
                        string def = Browsers.FirefoxDefault(it.Source);
                        foreach (string p in profiles)
                        {
                            string dir = Path.Combine(store, Path.GetFileName(p));
                            Directory.CreateDirectory(LongPath.L(dir));
                            var present = new List<string>();
                            foreach (string f in Browsers.FirefoxFiles)
                            {
                                string src = Path.Combine(p, f);
                                var fi = new FileInfo(LongPath.L(src));
                                if (!fi.Exists) continue;
                                present.Add(f);
                                copier.CopyFile(fi, src, Path.Combine(dir, f), r);
                            }
                            WriteSet(dir, present, job);
                            job.Log("Profil „" + Path.GetFileName(p) + "“ gesichert" + (Paths.Same(p, def) ? " (Standardprofil)" : ""));
                        }
                        if (def != null) m.FirefoxDefault = Path.GetFileName(def);
                        else if (profiles.Count == 1) m.FirefoxDefault = Path.GetFileName(profiles[0]);
                        m.Set(it.Id, profiles.Count, r.Bytes);
                        job.Note = Paths.Count(profiles.Count, "Profil", "Profile") + " (" + Paths.Size(r.Bytes) + ")";
                        return;
                    }

                case ItemKind.NetDrives:
                    {
                        var list = NetDrives.Read();
                        WriteText(store, NetDrives.Write(list));
                        foreach (var x in list) job.Log(x.Key + " " + x.Value);
                        if (list.Count == 0) job.Log("Keine Netzlaufwerke verbunden.");
                        job.AddFiles(list.Count);
                        m.Set(it.Id, list.Count, 0);
                        job.Note = list.Count == 0 ? "keine" : string.Join(", ", list.Select(x => x.Key + " " + x.Value));
                        return;
                    }

                case ItemKind.Printers:
                    {
                        string def;
                        var list = Printers.Read(out def);
                        WriteText(store, Printers.Write(list, def));
                        foreach (string p in list) job.Log(p);
                        if (list.Count == 0) job.Log("Keine Netzwerkdrucker verbunden.");
                        if (def != null) job.Log("Standarddrucker: " + def);
                        job.AddFiles(list.Count);
                        m.Set(it.Id, list.Count, 0);
                        job.Note = list.Count == 0 ? "keine" : string.Join(", ", list);
                        return;
                    }

                case ItemKind.Wallpaper:
                    {
                        string file = Wallpaper.Current();
                        if (file == null) { job.Log("Kein Hintergrundbild eingestellt."); job.Skipped = true; job.Note = "keins eingestellt"; return; }
                        string ext = Path.GetExtension(file).ToLowerInvariant();
                        if (!Wallpaper.Extensions.Contains(ext)) ext = ".jpg"; // TranscodedWallpaper hat keine Endung, ist aber ein JPEG
                        Directory.CreateDirectory(LongPath.L(store));
                        string name = "Hintergrund" + ext;
                        if (copier.CopyFile(new FileInfo(LongPath.L(file)), file, Path.Combine(store, name), r))
                        {
                            m.WallpaperFile = name;
                            m.WallpaperStyle = Wallpaper.Style();
                            m.Set(it.Id, 1, r.Bytes);
                            job.Log(file);
                            job.Note = Path.GetFileName(file);
                        }
                        return;
                    }
            }
        }

        private static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(LongPath.L(Path.GetDirectoryName(path)));
            File.WriteAllText(LongPath.L(path), text, new UTF8Encoding(false));
        }

        private static string Summary(CopyResult r)
        {
            var parts = new List<string>();
            parts.Add(Paths.Count(r.Copied, "Datei", "Dateien") + " kopiert (" + Paths.Size(r.Bytes) + ")");
            if (r.Same > 0) parts.Add(Paths.Count(r.Same, "Datei", "Dateien") + " schon vorhanden");
            if (r.Skipped > 0) parts.Add(r.Skipped + " übersprungen");
            if (r.Cloud > 0) parts.Add(r.Cloud + " nur in OneDrive");
            if (r.Excluded > 0) parts.Add(r.Excluded + " ausgeschlossen");
            if (r.Failed > 0) parts.Add(r.Failed + " Fehler");
            return string.Join(", ", parts);
        }

        // ================================================================== Wiederherstellen

        /// <summary>Ausgewählte Einträge aus der Sicherung in das angemeldete Profil übernehmen.</summary>
        public static void Restore(Manifest m, string folder, List<Item> items, bool onlyNewer, Job job)
        {
            job.Folder = folder;
            job.Phase = "Vorbereiten";
            job.Log("Profil Pilot " + AppInfo.Version + " – Wiederherstellen");
            job.Log("Sicherung: " + folder);
            job.Log("Gesichert von " + m.User + " auf " + m.Computer + " am " + m.Date.ToString("dd.MM.yyyy HH:mm"));
            job.Log("Ziel: " + CurrentUser.Name + " (" + CurrentUser.Profile + ")");
            if (!m.Complete) job.Warn("Die Sicherung wurde damals abgebrochen und ist unvollständig.");

            long total = 0;
            int files = 0;
            foreach (var it in items)
            {
                job.Token.ThrowIfCancellationRequested();
                string store = Path.Combine(folder, it.Store);
                if (it.Kind == ItemKind.Folder || it.Kind == ItemKind.Chromium || it.Kind == ItemKind.Firefox || it.Kind == ItemKind.Pst)
                {
                    if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) continue;
                    long b;
                    int f, c;
                    Copier.Measure(store, null, job.Token, out b, out f, out c);
                    total += b;
                    files += f;
                }
                else
                {
                    KeyValuePair<int, long> v;
                    if (m.Items.TryGetValue(it.Id, out v)) files += v.Key;
                }
            }
            job.SetTotal(total, files);

            var copier = new Copier(job) { OnlyNewer = onlyNewer };
            foreach (var it in items)
            {
                job.Token.ThrowIfCancellationRequested();
                job.Phase = it.Name;
                job.Log("— " + it.Name + " —");
                RunItem(it, job, () => RestoreItem(m, folder, it, copier, job));
            }
        }

        private static void RestoreItem(Manifest m, string folder, Item it, Copier copier, Job job)
        {
            var r = new CopyResult();
            string store = Path.Combine(folder, it.Store);
            switch (it.Kind)
            {
                case ItemKind.Folder:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn("Nicht in der Sicherung – übersprungen."); return; }
                        if (string.IsNullOrEmpty(it.Source)) { job.Error("Zielordner für " + it.Name + " nicht gefunden."); return; }
                        if (Paths.IsInside(it.Source, store)) { job.Error("Zielordner liegt in der Sicherung – übersprungen."); return; }
                        if (it.Extra)
                        {
                            // Ziel unmittelbar vor dem Schreiben noch einmal prüfen
                            string why = Catalog.BlockedTarget(it.Source);
                            if (why != null) { job.Error(it.Source + ": " + why); return; }
                        }
                        job.Log("Nach " + it.Source);
                        copier.CopyTree(store, it.Source, null, r);
                        job.Note = Summary(r);
                        job.Log(job.Note);
                        return;
                    }

                case ItemKind.Pst:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn("Nicht in der Sicherung – übersprungen."); return; }
                        // nur .pst-Dateien, und nur innerhalb des Profils (Pfade relativ zum Profil)
                        var saved = copier.Filter;
                        copier.Filter = new CopyFilter { OnlyExtension = ".pst" };
                        try { copier.CopyTree(store, CurrentUser.Profile, null, r); }
                        finally { copier.Filter = saved; }
                        job.Note = Summary(r);
                        job.Log(job.Note);
                        return;
                    }

                case ItemKind.Autocomplete:
                    {
                        string src = Path.Combine(store, "Stream_Autocomplete.dat");
                        var fi = new FileInfo(LongPath.L(src));
                        if (!fi.Exists || fi.Length > 64L * 1024 * 1024 || (fi.Attributes & FileAttributes.ReparsePoint) != 0) { job.Warn("Nicht in der Sicherung – übersprungen."); return; }
                        string target = Catalog.AutocompleteFile(it.Source);
                        if (target == null)
                        {
                            job.Warn("Outlook ist in diesem Profil noch nicht eingerichtet. Outlook einmal starten (Konto einrichten), beenden und dann „Wiederherstellen“ nur für die Autovervollständigung erneut ausführen.");
                            return;
                        }
                        if (Browsers.Running("outlook")) { job.Warn("Outlook läuft – bitte beenden und diesen Eintrag erneut wiederherstellen."); return; }
                        if (ReplaceSet(copier, r, job, Path.GetDirectoryName(target), new[] { src }, new[] { Path.GetFileName(target) }, null)) job.Note = "übernommen";
                        return;
                    }

                case ItemKind.Files:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn("Nicht in der Sicherung – übersprungen."); return; }
                        if (!string.IsNullOrEmpty(it.RequireDir) && !Directory.Exists(it.RequireDir))
                        {
                            job.Warn(it.Name + ": hier noch nicht vorhanden (App nicht installiert oder noch nie gestartet) – übersprungen.");
                            return;
                        }
                        if (!string.IsNullOrEmpty(it.Process) && Browsers.Running(it.Process)) { job.Warn(it.Name + " ist geöffnet – bitte schließen und diesen Eintrag erneut wiederherstellen."); return; }
                        if (Directory.Exists(it.Source) && Paths.IsReparse(it.Source)) { job.Warn(it.Source + " ist eine Verknüpfung – übersprungen."); return; }
                        var sources = new List<string>();
                        foreach (string name in it.FileNames)
                        {
                            string src = Path.Combine(store, name);
                            var fi = new FileInfo(LongPath.L(src));
                            sources.Add(fi.Exists && fi.Length <= 256L * 1024 * 1024 && !Paths.IsLink(src, fi.Attributes) ? src : null);
                        }
                        if (sources[0] == null) { job.Warn(it.Name + ": „" + it.FileNames[0] + "“ fehlt in der Sicherung – nichts geändert."); return; }
                        string incomplete = SetProblem(store, it.FileNames, sources);
                        if (incomplete != null) { job.Warn(it.Name + ": " + incomplete + " – nichts geändert."); return; }
                        Directory.CreateDirectory(it.Source);
                        if (ReplaceSet(copier, r, job, it.Source, sources, it.FileNames, null))
                            job.Note = Paths.Count(sources.Count(x => x != null), "Datei", "Dateien") + " übernommen";
                        return;
                    }

                case ItemKind.Chromium:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn("Nicht in der Sicherung – übersprungen."); return; }
                        if (Browsers.FindExe(it.Exe) == null)
                        {
                            job.Warn(it.Name + " ist hier nicht installiert. Die Lesezeichen liegen als HTML-Datei im Ordner „Browser“ der Sicherung.");
                            return;
                        }
                        if (Browsers.Running(it.Process)) job.Warn(it.Name + " läuft – die Lesezeichen werden eventuell beim Beenden überschrieben.");
                        var saved = copier.OnlyNewer;
                        copier.OnlyNewer = false;
                        try
                        {
                            foreach (var d in new DirectoryInfo(LongPath.L(store)).EnumerateDirectories())
                            {
                                if ((d.Attributes & FileAttributes.ReparsePoint) != 0 || !Browsers.IsChromiumDir(d.Name)) continue;
                                string src = Path.Combine(store, d.Name, "Bookmarks");
                                var fi = new FileInfo(LongPath.L(src));
                                if (!fi.Exists) continue;
                                string targetDir = Path.Combine(it.Source, d.Name);
                                if (!Directory.Exists(targetDir))
                                {
                                    if (d.Name != "Default")
                                    {
                                        job.Warn("Profil „" + d.Name + "“ gibt es hier nicht. Die Lesezeichen bitte aus der HTML-Datei im Ordner „Browser“ der Sicherung importieren.");
                                        continue;
                                    }
                                    Directory.CreateDirectory(targetDir);
                                }
                                else if (Paths.IsReparse(targetDir)) { job.Warn("Profilordner „" + d.Name + "“ ist eine Verknüpfung – übersprungen."); continue; }
                                if (ReplaceSet(copier, r, job, targetDir, new[] { src }, new[] { "Bookmarks" }, null))
                                    job.Log("Profil „" + d.Name + "“: Lesezeichen übernommen");
                            }
                        }
                        finally { copier.OnlyNewer = saved; }
                        job.Note = Paths.Count(r.Copied, "Profil", "Profile") + " übernommen";
                        return;
                    }

                case ItemKind.Firefox:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn("Nicht in der Sicherung – übersprungen."); return; }
                        if (Browsers.FindExe(it.Exe) == null)
                        {
                            job.Warn("Firefox ist hier nicht installiert – übersprungen.");
                            return;
                        }
                        if (Browsers.Running(it.Process)) { job.Warn("Firefox läuft – bitte beenden und „Wiederherstellen“ nur für Firefox erneut ausführen."); return; }
                        string target = Browsers.FirefoxDefault(it.Source);
                        if (target == null)
                        {
                            job.Log("Firefox hat in diesem Profil noch kein Profil – wird angelegt …");
                            target = Browsers.CreateFirefoxProfile(Browsers.FindExe(it.Exe), it.Source, job);
                            if (target == null)
                            {
                                job.Warn("Das Firefox-Profil konnte nicht angelegt werden. Firefox einmal starten und beenden, dann „Wiederherstellen“ nur für Firefox erneut ausführen.");
                                return;
                            }
                            job.Log("Firefox-Profil angelegt: " + Path.GetFileName(target));
                        }
                        string srcDir = null;
                        if (m.FirefoxDefault.Length > 0 && Directory.Exists(Path.Combine(store, m.FirefoxDefault))) srcDir = Path.Combine(store, m.FirefoxDefault);
                        else
                        {
                            var dirs = new DirectoryInfo(LongPath.L(store)).EnumerateDirectories().Where(x => (x.Attributes & FileAttributes.ReparsePoint) == 0).ToList();
                            if (dirs.Count == 1) srcDir = Path.Combine(store, dirs[0].Name);
                        }
                        if (srcDir == null || Paths.IsReparse(srcDir) || !File.Exists(Path.Combine(srcDir, "places.sqlite")))
                        {
                            job.Warn("Kein eindeutiges Firefox-Profil in der Sicherung gefunden.");
                            return;
                        }
                        // erst alles neben die Ziele kopieren, dann die bisherigen Dateien (auch -wal, -shm) beiseitelegen und tauschen
                        var sources = new List<string>();
                        foreach (string f in Browsers.FirefoxFiles)
                        {
                            string src = Path.Combine(srcDir, f);
                            var fi = new FileInfo(LongPath.L(src));
                            sources.Add(fi.Exists && !Paths.IsLink(src, fi.Attributes) ? src : null);
                        }
                        if (sources[0] == null) { job.Warn("places.sqlite fehlt in der Sicherung – nichts geändert."); return; }
                        string incomplete = SetProblem(srcDir, Browsers.FirefoxFiles, sources);
                        if (incomplete != null) { job.Warn("Firefox: " + incomplete + " – nichts geändert."); return; }
                        if (!ReplaceSet(copier, r, job, target, sources, Browsers.FirefoxFiles, new[] { "places.sqlite-shm", "favicons.sqlite-shm" })) return;
                        job.Log("Lesezeichen in das Profil „" + Path.GetFileName(target) + "“ übernommen");
                        job.Note = "übernommen";
                        return;
                    }

                case ItemKind.NetDrives:
                    {
                        var list = NetDrives.Parse(ReadText(store));
                        if (list.Count == 0) { job.Log("Keine Netzlaufwerke in der Sicherung."); job.Skipped = true; job.Note = "keine"; return; }
                        int connected = 0;
                        foreach (var x in list)
                        {
                            job.Token.ThrowIfCancellationRequested();
                            job.Current = x.Key + " " + x.Value;
                            if (NetDrives.InUse(x.Key)) job.Log(x.Key + " ist schon belegt – " + x.Value + " nicht verbunden");
                            else if (Allowed(job, x.Value))
                            {
                                int code = NetDrives.Connect(x.Key, x.Value);
                                if (code == 0) { job.Log(x.Key + " " + x.Value + " verbunden"); connected++; }
                                else job.Warn(x.Key + " " + x.Value + ": " + Printers.ErrorText(code));
                            }
                            job.AddFiles(1);
                        }
                        job.Note = connected + " von " + list.Count + " verbunden";
                        return;
                    }

                case ItemKind.Printers:
                    {
                        string def;
                        var list = Printers.Parse(ReadText(store), out def);
                        if (list.Count == 0) job.Log("Keine Netzwerkdrucker in der Sicherung.");
                        int connected = 0;
                        foreach (string p in list)
                        {
                            job.Token.ThrowIfCancellationRequested();
                            job.Current = p;
                            job.AddFiles(1);
                            if (!Allowed(job, p)) continue;
                            int code = Printers.Connect(p);
                            if (code == 0) { job.Log(p + " verbunden"); connected++; }
                            else job.Warn(p + ": " + Printers.ErrorText(code));
                        }
                        job.Note = list.Count == 0 ? "keine" : connected + " von " + list.Count + " verbunden";
                        if (def != null && (!def.StartsWith(@"\\", StringComparison.Ordinal) || Allowed(job, def)))
                        {
                            int code = Printers.SetDefault(def);
                            if (code == 0) job.Log("Standarddrucker: " + def);
                            else job.Warn("Standarddrucker " + def + " nicht gesetzt: " + Printers.ErrorText(code));
                        }
                        return;
                    }

                case ItemKind.Wallpaper:
                    {
                        string name = m.WallpaperFile;
                        if (name.Length == 0 || !Wallpaper.Extensions.Contains(Path.GetExtension(name).ToLowerInvariant())) { job.Log("Kein Hintergrundbild in der Sicherung."); return; }
                        string src = Path.Combine(store, name);
                        var fi = new FileInfo(LongPath.L(src));
                        if (!fi.Exists || fi.Length > Wallpaper.MaxSize || (fi.Attributes & FileAttributes.ReparsePoint) != 0) { job.Warn("Hintergrundbild fehlt in der Sicherung."); return; }
                        string dir = Path.Combine(Settings.Folder, "Hintergrund");
                        Directory.CreateDirectory(dir);
                        string dst = Path.Combine(dir, name);
                        var saved = copier.OnlyNewer;
                        copier.OnlyNewer = false;
                        bool ok;
                        try { ok = copier.CopyFile(fi, src, dst, r); }
                        finally { copier.OnlyNewer = saved; }
                        if (!ok) return;
                        if (Wallpaper.Apply(dst, m.WallpaperStyle)) { job.Log("Hintergrundbild eingestellt"); job.Note = "eingestellt"; }
                        else job.Warn("Hintergrundbild nicht eingestellt (eventuell per Gruppenrichtlinie vorgegeben).");
                        return;
                    }
            }
        }

        /// <summary>Kleine Textdatei aus der Sicherung lesen (höchstens 64 KB).</summary>
        /// <summary>Server, die Netzlaufwerke bzw. Drucker der Sicherung ansprechen würden (für Anzeige und Freigabe).</summary>
        public static List<string> Servers(string folder, Item it)
        {
            var l = new List<string>();
            try
            {
                string store = Path.Combine(folder, it.Store);
                IEnumerable<string> uncs;
                if (it.Kind == ItemKind.NetDrives) uncs = NetDrives.Parse(ReadText(store)).Select(x => x.Value);
                else if (it.Kind == ItemKind.Printers)
                {
                    string def;
                    var list = Printers.Parse(ReadText(store), out def);
                    uncs = def != null && def.StartsWith(@"\\", StringComparison.Ordinal) ? list.Concat(new[] { def }) : list;
                }
                else return l;
                foreach (string u in uncs)
                {
                    string s = Printers.Server(u);
                    if (s != null && !l.Contains(s)) l.Add(s);
                }
            }
            catch { }
            return l;
        }

        private static bool Allowed(Job job, string unc)
        {
            string s = Printers.Server(unc);
            if (s != null && job.Servers != null && job.Servers.Contains(s)) return true;
            job.Warn(unc + ": Server nicht freigegeben – nicht verbunden.");
            return false;
        }

        private static string[] ReadText(string path)
        {
            var fi = new FileInfo(LongPath.L(path));
            if (!fi.Exists) return new string[0];
            if (fi.Length > 64 * 1024 || (fi.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException(Path.GetFileName(path) + " ist ungültig.");
            return File.ReadAllLines(LongPath.L(path), Encoding.UTF8);
        }

        /// <summary>Vorhandene Datei im neuen Profil umbenennen statt überschreiben (… .vor-Profil-Pilot).</summary>
        private const string SetFile = "Dateisatz.txt";

        /// <summary>
        /// Beim Sichern festhalten, welche Dateien eines zusammengehörigen Satzes (z. B. Datenbank mit -wal) vorhanden
        /// waren. Beim Wiederherstellen muss genau dieser Satz vollständig in der Sicherung liegen.
        /// </summary>
        private static void WriteSet(string dir, List<string> names, Job job)
        {
            try { File.WriteAllText(LongPath.L(Path.Combine(dir, SetFile)), string.Join("\r\n", names) + "\r\n", new UTF8Encoding(false)); }
            catch (Exception ex) { job.Warn("Dateiliste nicht geschrieben: " + ex.Message); }
        }

        /// <summary>
        /// Ist der Dateisatz in der Sicherung vollständig? null = ja. Ohne Dateiliste (Sicherung einer älteren Version)
        /// gilt nur die Hauptdatei als Pflicht. sources[i] ist null, wenn names[i] in der Sicherung fehlt oder nicht nutzbar ist.
        /// </summary>
        private static string SetProblem(string dir, IList<string> names, IList<string> sources)
        {
            string list = Path.Combine(dir, SetFile);
            try
            {
                var fi = new FileInfo(LongPath.L(list));
                if (!fi.Exists) return null;
                if (fi.Length > 4096 || Paths.IsLink(list, fi.Attributes)) return "Dateiliste der Sicherung ungültig";
                foreach (string raw in File.ReadAllLines(LongPath.L(list), Encoding.UTF8))
                {
                    string name = raw.Trim().TrimStart('\uFEFF');
                    if (name.Length == 0) continue;
                    int i = -1;
                    for (int k = 0; k < names.Count; k++) if (string.Equals(names[k], name, StringComparison.OrdinalIgnoreCase)) i = k;
                    if (i < 0) return "Dateiliste der Sicherung ungültig";
                    if (sources[i] == null) return "Sicherung unvollständig („" + names[i] + "“ fehlt)";
                }
                return null;
            }
            catch { return "Dateiliste der Sicherung nicht lesbar"; }
        }

        /// <summary>Bisherige Datei umbenennen. Ergebnis: neuer Name oder null, wenn es die Datei nicht gab.</summary>
        private static string MoveAside(string path, Job job)
        {
            if (!File.Exists(LongPath.L(path))) return null;
            string aside = path + Aside;
            if (File.Exists(LongPath.L(aside))) aside = path + Aside + "-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            File.Move(LongPath.L(path), LongPath.L(aside));
            job.Log("Bisherige Datei umbenannt: " + Path.GetFileName(aside));
            return aside;
        }

        private const string Staged = ".profilpilot-neu";

        /// <summary>
        /// Zusammengehörige Dateien (z. B. Datenbank mit -wal) ersetzen: erst alle neuen Dateien vollständig neben die Ziele
        /// kopieren, dann die bisherigen beiseitelegen (bleiben als „… .vor-Profil-Pilot“ erhalten) und die neuen einsetzen.
        /// Schlägt ein Schritt fehl, wird alles zurückgerollt. sources[i] = Quelldatei oder null, names[i] = Name im Ziel;
        /// alsoAside = weitere Zieldateien, die nur beiseitegelegt werden (z. B. -shm).
        /// </summary>
        private static bool ReplaceSet(Copier copier, CopyResult r, Job job, string targetDir, IList<string> sources, IList<string> names, IEnumerable<string> alsoAside)
        {
            if (Paths.IsLink(targetDir)) { job.Warn("„" + targetDir + "“ ist eine Verknüpfung – nichts geändert."); return false; }
            var staged = new List<KeyValuePair<string, string>>(); // bereitgestellt -> endgültig
            var moved = new List<KeyValuePair<string, string>>();  // bisher -> beiseite
            var placed = new List<string>();
            var scratch = new CopyResult();
            bool saved = copier.OnlyNewer;
            copier.OnlyNewer = false;
            try
            {
                for (int i = 0; i < names.Count; i++)
                {
                    if (sources[i] == null) continue;
                    string final = Path.Combine(targetDir, names[i]), stage = final + Staged;
                    if (Paths.IsLink(stage) || Paths.IsLink(final)) throw new IOException("„" + final + "“ ist eine Verknüpfung.");
                    Copier.TryDelete(stage);
                    if (!copier.CopyFile(new FileInfo(LongPath.L(sources[i])), sources[i], stage, scratch)) throw new IOException("Kopie von „" + names[i] + "“ fehlgeschlagen.");
                    staged.Add(new KeyValuePair<string, string>(stage, final));
                }
                foreach (string name in names.Concat(alsoAside ?? Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    string path = Path.Combine(targetDir, name);
                    string aside = MoveAside(path, job);
                    if (aside != null) moved.Add(new KeyValuePair<string, string>(path, aside));
                }
                foreach (var x in staged)
                {
                    File.Move(LongPath.L(x.Key), LongPath.L(x.Value));
                    placed.Add(x.Value);
                }
                r.Copied += staged.Count;
                r.Bytes += scratch.Bytes;
                return true;
            }
            catch (OperationCanceledException)
            {
                Rollback(staged, moved, placed, job);
                throw;
            }
            catch (Exception ex)
            {
                Rollback(staged, moved, placed, job);
                r.Failed++;
                job.Error("Nicht übernommen, bisherige Dateien unverändert: " + ex.Message);
                return false;
            }
            finally { copier.OnlyNewer = saved; }
        }

        private static void Rollback(List<KeyValuePair<string, string>> staged, List<KeyValuePair<string, string>> moved, List<string> placed, Job job)
        {
            foreach (string p in placed) Copier.TryDelete(p);
            foreach (var x in staged) Copier.TryDelete(x.Key);
            foreach (var x in moved)
            {
                try { File.Move(LongPath.L(x.Value), LongPath.L(x.Key)); }
                catch (Exception ex) { job.Error("Zurückbenennen fehlgeschlagen: " + x.Value + " – " + ex.Message); }
            }
        }

        /// <summary>Protokoll in den Sicherungsordner und nach %LOCALAPPDATA%\Profil Pilot\Protokolle schreiben.</summary>
        public static string SaveLog(Job job, string fileName)
        {
            string text = job.Text;
            string local = null;
            try
            {
                Directory.CreateDirectory(Settings.LogFolder);
                local = Path.Combine(Settings.LogFolder, Path.GetFileNameWithoutExtension(fileName) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".txt");
                File.WriteAllText(local, text, new UTF8Encoding(true));
            }
            catch { local = null; }
            string folder = job.Folder;
            if (!string.IsNullOrEmpty(folder))
            {
                try
                {
                    string p = Path.Combine(folder, fileName);
                    File.AppendAllText(LongPath.L(p), text + "\r\n", new UTF8Encoding(true));
                    return p;
                }
                catch { }
            }
            return local;
        }
    }
}
