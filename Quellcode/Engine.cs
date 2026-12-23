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
            job.Log(Msg.Both("Profil Pilot {0} – Sichern", AppInfo.Version));
            if (Usmt.CopyBlocked)
            {
                // der Kopiermodus läuft nur ohne Administratorrechte (Pfade und Programme aus dem Benutzerprofil), außer es gibt keine normalen
                job.Error(Msg.Both("Profil Pilot läuft gerade mit Administratorrechten. Bitte normal starten und dann sichern."));
                return;
            }
            job.Log(Msg.Both("Benutzer: {0} auf {1}", CurrentUser.Name, Environment.MachineName));
            if (filter != null && !filter.IsEmpty) job.Log(Msg.Both("Ausgeschlossen werden: {0}", filter.Describe()));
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
            job.Log(Msg.Both("Ziel: {0}", folder));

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
                    job.Log(Msg.Both("— {0} —", it.Label));
                    RunItem(it, job, () => BackupItem(it, folder, copier, m, job));
                }
            }
            catch (OperationCanceledException)
            {
                m.Complete = false;
                try { m.Save(folder); }
                catch (Exception ex) { job.Warn(Msg.Both("Angaben zur Sicherung nicht gespeichert: {0}", ex.Message)); }
                throw;
            }
            LogDenied(job);
            m.Save(folder);
        }

        /// <summary>Zusammenfassung „Zugriff verweigert“ am Ende des Protokolls (die Liste steht auch im Umzugsbericht).</summary>
        private static void LogDenied(Job job)
        {
            int n = job.DeniedCount;
            if (n == 0) return;
            job.Log(Msg.Both("— Zugriff verweigert —"));
            job.Log(Msg.Both("{0} × Zugriff verweigert. Das angemeldete Konto hat dort keine Rechte:", n));
            foreach (string p in job.DeniedList()) job.Log("  " + p);
            if (n > Job.MaxDenied) job.Log(Msg.Both("… und {0} weitere", n - Job.MaxDenied));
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
                job.Entry(it.Name, "Fehler", L.T("abgebrochen"));
                throw;
            }
            catch (Exception ex)
            {
                job.Error(Msg.Both("{0}: {1}", it.Label, Msg.Of(ex)));
                if (ex is UnauthorizedAccessException) job.Denied(string.IsNullOrEmpty(it.Source) ? it.Name : it.Source);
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
                    if (!it.Exists) { job.Log(Msg.Both("Nicht vorhanden – übersprungen.")); job.Skipped = true; job.Note = L.T("nicht vorhanden"); return; }
                    if (it.Extra) job.Log(Msg.Both("Ordner: {0}", it.Source));
                    foreach (string nested in it.Nested) job.Log(Msg.Both("Ohne {0} (eigener Eintrag)", nested));
                    copier.CopyTree(it.Source, store, it.Nested, r);
                    m.Set(it.Id, r.Copied + r.Same, r.Bytes);
                    if (it.Extra) m.Extras[it.Id] = new ExtraInfo { Path = it.Source, Folder = Path.GetFileName(it.Store), Relative = it.ProfileRelative ?? "" };
                    LogSummary(job, r);
                    return;

                case ItemKind.Pst:
                    {
                        if (it.PstFiles.Count == 0) { job.Log(Msg.Both("Keine .pst-Dateien außerhalb der persönlichen Ordner.")); job.Skipped = true; job.Note = L.T("keine gefunden"); return; }
                        foreach (string f in it.PstFiles)
                        {
                            string rel = RelativeTo(f, CurrentUser.Profile);
                            if (rel == null) { job.Warn(Msg.Both(".pst-Datei außerhalb des Profils nicht gesichert: {0}", f)); continue; }
                            string dst = Path.Combine(store, rel);
                            Directory.CreateDirectory(LongPath.L(Path.GetDirectoryName(dst)));
                            if (copier.CopyFile(new FileInfo(LongPath.L(f)), f, dst, r)) job.Log(f);
                        }
                        m.Set(it.Id, r.Copied + r.Same, r.Bytes);
                        job.Note = L.F("{0} ({1})", Paths.Count(r.Copied + r.Same, "Datei", "Dateien"), Paths.Size(r.Bytes));
                        return;
                    }

                case ItemKind.Autocomplete:
                    {
                        string f = Catalog.AutocompleteFile(it.Source);
                        if (f == null) { job.Log(Msg.Both("Nicht vorhanden – übersprungen.")); job.Skipped = true; job.Note = L.T("nicht vorhanden"); return; }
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
                        if (n == 0) { job.Log(Msg.Both("Nicht vorhanden – übersprungen.")); job.Skipped = true; job.Note = L.T("nicht vorhanden"); return; }
                        WriteSet(store, it.FileNames, present, job);
                        m.Set(it.Id, n, r.Bytes);
                        job.Note = Paths.Size(r.Bytes);
                        return;
                    }

                case ItemKind.Chromium:
                    {
                        var profiles = Browsers.ChromiumProfiles(it.Source);
                        if (profiles.Count == 0) { job.Log(Msg.Both("Keine Lesezeichen gefunden.")); job.Skipped = true; job.Note = L.T("keine Lesezeichen"); return; }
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
                                job.Log(Msg.Both("Profil „{0}“: {1}, zusätzlich als {2}", name, Paths.Count(count, "Lesezeichen", "Lesezeichen"), Path.GetFileName(html)));
                            }
                            catch (Exception ex) { job.Warn(Msg.Both("Profil „{0}“: HTML-Datei nicht erstellt – {1}", name, Msg.Of(ex))); }
                        }
                        m.Set(it.Id, total, r.Bytes);
                        job.Note = L.F("{0}, zusätzlich als HTML-Datei", Paths.Count(total, "Lesezeichen", "Lesezeichen"));
                        return;
                    }

                case ItemKind.Firefox:
                    {
                        if (Browsers.Running(it.Process)) job.Warn(Msg.Both("Firefox lief während der Sicherung – die neuesten Lesezeichen fehlen eventuell."));
                        var profiles = Browsers.FirefoxProfiles(it.Source);
                        if (profiles.Count == 0) { job.Log(Msg.Both("Keine Lesezeichen gefunden.")); job.Skipped = true; job.Note = L.T("keine Lesezeichen"); return; }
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
                            WriteSet(dir, Browsers.FirefoxFiles, present, job);
                            job.Log(Paths.Same(p, def) ? Msg.Both("Profil „{0}“ gesichert (Standardprofil)", Path.GetFileName(p)) : Msg.Both("Profil „{0}“ gesichert", Path.GetFileName(p)));
                        }
                        if (def != null) m.FirefoxDefault = Path.GetFileName(def);
                        else if (profiles.Count == 1) m.FirefoxDefault = Path.GetFileName(profiles[0]);
                        m.Set(it.Id, profiles.Count, r.Bytes);
                        job.Note = L.F("{0} ({1})", Paths.Count(profiles.Count, "Profil", "Profile"), Paths.Size(r.Bytes));
                        return;
                    }

                case ItemKind.NetDrives:
                    {
                        var list = NetDrives.Read();
                        WriteText(store, NetDrives.Write(list));
                        foreach (var x in list) job.Log(x.Key + " " + x.Value);
                        if (list.Count == 0) job.Log(Msg.Both("Keine Netzlaufwerke verbunden."));
                        job.AddFiles(list.Count);
                        m.Set(it.Id, list.Count, 0);
                        job.Note = list.Count == 0 ? L.T("keine") : string.Join(", ", list.Select(x => x.Key + " " + x.Value));
                        return;
                    }

                case ItemKind.Printers:
                    {
                        string def;
                        var list = Printers.Read(out def);
                        WriteText(store, Printers.Write(list, def));
                        foreach (string p in list) job.Log(p);
                        if (list.Count == 0) job.Log(Msg.Both("Keine Netzwerkdrucker verbunden."));
                        if (def != null) job.Log(Msg.Both("Standarddrucker: {0}", def));
                        job.AddFiles(list.Count);
                        m.Set(it.Id, list.Count, 0);
                        job.Note = list.Count == 0 ? L.T("keine") : string.Join(", ", list);
                        return;
                    }

                case ItemKind.Wallpaper:
                    {
                        string file = Wallpaper.Current();
                        if (file == null) { job.Log(Msg.Both("Kein Hintergrundbild eingestellt.")); job.Skipped = true; job.Note = L.T("keins eingestellt"); return; }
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
            SafeFile.WriteText(LongPath.L(path), text, new UTF8Encoding(false));
        }

        private static Msg Summary(CopyResult r)
        {
            var parts = new List<Msg>();
            parts.Add(Msg.Both("{0} kopiert ({1})", Paths.Count(r.Copied, "Datei", "Dateien"), Paths.Size(r.Bytes)));
            if (r.Same > 0) parts.Add(Msg.Both("{0} schon vorhanden", Paths.Count(r.Same, "Datei", "Dateien")));
            if (r.Skipped > 0) parts.Add(Msg.Both("{0} übersprungen", r.Skipped));
            if (r.Cloud > 0) parts.Add(Msg.Both("{0} nur in OneDrive", r.Cloud));
            if (r.Excluded > 0) parts.Add(Msg.Both("{0} ausgeschlossen", r.Excluded));
            if (r.Failed > 0) parts.Add(Msg.Both("{0} Fehler", r.Failed));
            return Msg.Join(", ", parts);
        }

        /// <summary>Zusammenfassung ins Protokoll (Deutsch in die Datei) und als Kurztext in den Bericht.</summary>
        private static void LogSummary(Job job, CopyResult r)
        {
            Msg sum = Summary(r);
            job.Note = sum;
            job.Log(sum);
        }

        // ================================================================== Wiederherstellen

        /// <summary>
        /// Überschneiden sich die Ziele der ausgewählten Einträge (gleich oder ineinander)? Dann könnte dieselbe Datei zweimal
        /// geschrieben werden, und die Reihenfolge entschiede, welche Fassung bleibt. Weitere Ordner gelten schon bei
        /// Verschachtelung als Konflikt. Liegen nur Ordner ineinander, die Windows selbst so angelegt hat (z. B. „Bilder“ in
        /// „Dokumente“), zählt es erst, wenn der äußere in der Sicherung wirklich Inhalte für den inneren hat.
        /// Ergebnis: je Konflikt eine Meldung mit beiden Einträgen, leer = keine.
        /// Läuft nur im Hintergrund (Restore, vor dem ersten Schreiben) und ist abbrechbar: Die Suche nach .pst-Dateien und der
        /// Vergleich ihrer Inhalte können bei großen Sicherungen oder im Netzwerk lange dauern.
        /// </summary>
        private static List<Msg> TargetConflicts(string folder, IEnumerable<Item> items, Job job)
        {
            var result = new List<Msg>();
            var dirs = new List<KeyValuePair<Item, string>>();
            Item pst = null;
            foreach (var it in items)
            {
                if (it.Kind == ItemKind.Pst) { pst = it; continue; } // Ziel ist das ganze Profil, aber nur einzelne .pst-Dateien: unten
                if (it.Kind != ItemKind.Folder && it.Kind != ItemKind.Files && it.Kind != ItemKind.Chromium && it.Kind != ItemKind.Firefox && it.Kind != ItemKind.Autocomplete) continue;
                if (string.IsNullOrEmpty(it.Source) || !Path.IsPathRooted(it.Source)) continue; // meldet der Eintrag selbst
                dirs.Add(new KeyValuePair<Item, string>(it, Paths.Resolve(it.Source)));
            }
            for (int i = 0; i < dirs.Count; i++)
                for (int j = i + 1; j < dirs.Count; j++)
                {
                    job.Token.ThrowIfCancellationRequested();
                    var a = dirs[i];
                    var b = dirs[j];
                    if (Paths.Same(a.Value, b.Value))
                    {
                        result.Add(Msg.Both("„{0}“ und „{1}“ gehen beide nach {2}", a.Key.Label, b.Key.Label, a.Value));
                        continue;
                    }
                    bool bInA = Paths.IsInside(b.Value, a.Value);
                    if (!bInA && !Paths.IsInside(a.Value, b.Value)) continue;
                    var outer = bInA ? a : b;
                    var inner = bInA ? b : a;
                    if (!outer.Key.Extra && !inner.Key.Extra)
                    {
                        string rel = RelativeTo(inner.Value, outer.Value);
                        if (rel == null || Paths.ExistsBelow(folder, Path.Combine(folder, outer.Key.Store, rel)) == false) continue; // Verknüpfung: im Zweifel ein Konflikt
                    }
                    result.Add(Msg.Both("Das Ziel von „{0}“ ({1}) liegt im Ziel von „{2}“ ({3})", inner.Key.Label, inner.Value, outer.Key.Label, outer.Value));
                }
            if (pst != null)
            {
                string store = Path.Combine(folder, pst.Store), profile = Paths.Resolve(CurrentUser.Profile);
                foreach (string rel in PstInStore(folder, store, job))
                {
                    string target = Path.Combine(profile, rel);
                    foreach (var d in dirs.Where(x => x.Key.Kind == ItemKind.Folder && Paths.IsInside(target, x.Value)))
                    {
                        string inside = RelativeTo(target, d.Value);
                        // nur ein Konflikt, wenn der andere Eintrag an dieser Stelle eine andere Fassung hat (eine .pst in einem weiteren
                        // Ordner im Profil liegt in beiden Einträgen, dann ist es dieselbe Datei)
                        if (inside == null || !DiffersInStore(folder, Path.Combine(store, rel), Path.Combine(folder, d.Key.Store, inside), job)) continue;
                        result.Add(Msg.Both("Das Ziel von „{0}“ ({1}) liegt im Ziel von „{2}“ ({3})", pst.Label, target, d.Key.Label, d.Value));
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// Gibt es die zweite Datei, und ist sie eine andere Fassung (Größe, Änderungszeit oder Inhalt)? Beide liegen in der
        /// Sicherung folder. Geprüft wird wie beim Kopieren: Die Ordner sind währenddessen gesperrt und müssen laut Handle wirklich
        /// unter der Sicherung liegen, ebenso die geöffneten Dateien. Verknüpfungen und Unklares zählen als verschieden (Konflikt).
        /// </summary>
        private static bool DiffersInStore(string folder, string first, string second, Job job)
        {
            if (Paths.ExistsBelow(folder, second) == false) return false;
            if (Paths.ExistsBelow(folder, first) != true || Paths.ExistsBelow(folder, second) != true) return true;
            Msg why;
            using (var root = Paths.LockDir(folder, null, out why))
            {
                if (root == null) return true;
                using (var la = Paths.LockDir(Path.GetDirectoryName(first), root, out why))
                {
                    if (la == null) return true;
                    using (var lb = Paths.LockDir(Path.GetDirectoryName(second), root, out why))
                    {
                        if (lb == null) return true;
                        var a = new FileInfo(LongPath.L(first));
                        var b = new FileInfo(LongPath.L(second));
                        if (!a.Exists || !b.Exists || Paths.IsLink(first, a.Attributes) || Paths.IsLink(second, b.Attributes)) return true;
                        if (a.Length != b.Length || Math.Abs((a.LastWriteTimeUtc - b.LastWriteTimeUtc).TotalSeconds) > 2) return true;
                        job.Log(Msg.Both("Doppelt in der Sicherung, Inhalte werden verglichen: {0}", Path.GetFileName(first)));
                        job.Current = first;
                        return !Copier.SameContent(first, second, la, lb, job.Token);
                    }
                }
            }
        }

        /// <summary>
        /// .pst-Dateien in der Sicherung (Pfade relativ zum Eintrag); Verknüpfungen werden nicht betreten. Der Sicherungsordner und
        /// jeder Unterordner sind beim Auflisten gesperrt und müssen laut Handle wirklich dort liegen, auch wenn die Sicherung
        /// gleichzeitig verändert wird. Lässt sich ein Ordner nicht so öffnen: MsgException (dann wird nichts wiederhergestellt).
        /// </summary>
        private static List<string> PstInStore(string folder, string store, Job job)
        {
            var list = new List<string>();
            if (Paths.ExistsBelow(folder, store) != true) return list; // fehlt oder Verknüpfung: das Kopieren übernimmt daraus nichts
            Msg why;
            using (var root = Paths.LockDir(folder, null, out why))
            {
                if (root == null) throw new MsgException(why);
                var stack = new Stack<string>();
                stack.Push("");
                while (stack.Count > 0)
                {
                    job.Token.ThrowIfCancellationRequested();
                    string rel = stack.Pop();
                    string path = Path.Combine(store, rel);
                    job.Current = path;
                    using (var dir = Paths.LockDir(path, root, out why))
                    {
                        if (dir == null) throw new MsgException(why);
                        foreach (var e in new DirectoryInfo(LongPath.L(path)).EnumerateFileSystemInfos())
                        {
                            string r = Path.Combine(rel, e.Name);
                            if (Paths.IsLink(Path.Combine(store, r), e.Attributes)) continue;
                            if ((e.Attributes & FileAttributes.Directory) != 0) stack.Push(r);
                            else if (e.Name.EndsWith(".pst", StringComparison.OrdinalIgnoreCase)) list.Add(r);
                        }
                    }
                }
            }
            return list;
        }

        /// <summary>Ausgewählte Einträge aus der Sicherung in das angemeldete Profil übernehmen.</summary>
        public static void Restore(Manifest m, string folder, List<Item> items, bool onlyNewer, Job job)
        {
            job.Folder = folder;
            job.Phase = "Vorbereiten";
            job.Log(Msg.Both("Profil Pilot {0} – Wiederherstellen", AppInfo.Version));
            if (Usmt.CopyBlocked)
            {
                job.Error(Msg.Both("Profil Pilot läuft gerade mit Administratorrechten. Bitte normal starten und dann wiederherstellen."));
                return;
            }
            job.Log(Msg.Both("Sicherung: {0}", folder));
            job.Log(new Msg(L.De("Gesichert von {0} auf {1} am {2}", m.User, m.Computer, m.Date.ToString("dd.MM.yyyy HH:mm")),
                            L.F("Gesichert von {0} auf {1} am {2}", m.User, m.Computer, L.DateTimeText(m.Date))));
            job.Log(Msg.Both("Ziel: {0} ({1})", CurrentUser.Name, CurrentUser.Profile));
            if (!m.Complete) job.Warn(Msg.Both("Die Sicherung wurde damals abgebrochen und ist unvollständig."));

            // vor dem ersten Schreiben: kein Ziel darf sich mit einem anderen überschneiden (die Seite zeigt sie danach an)
            var conflicts = TargetConflicts(folder, items, job);
            if (conflicts.Count > 0)
            {
                job.Conflicts = conflicts;
                foreach (var c in conflicts) job.Error(Msg.Both("Ziele überschneiden sich: {0}", c));
                job.Log(Msg.Both("Nichts wiederhergestellt."));
                return;
            }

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
            job.Token.ThrowIfCancellationRequested();
            job.Writing = true;
            foreach (var it in items)
            {
                job.Token.ThrowIfCancellationRequested();
                job.Phase = it.Name;
                job.Log(Msg.Both("— {0} —", it.Label));
                RunItem(it, job, () => RestoreItem(m, folder, it, copier, job));
            }
            LogDenied(job);
        }

        private static void RestoreItem(Manifest m, string folder, Item it, Copier copier, Job job)
        {
            var r = new CopyResult();
            string store = Path.Combine(folder, it.Store);
            // mit Administratorrechten nur ins eigene Profil und in vorher bestätigte Ordner schreiben
            Msg problem = Catalog.ElevatedProblem(it, job.Targets);
            if (problem != null) { job.Error(Msg.Both("{0}: {1}", it.Source, problem)); return; }
            switch (it.Kind)
            {
                case ItemKind.Folder:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn(Msg.Both("Nicht in der Sicherung – übersprungen.")); return; }
                        if (string.IsNullOrEmpty(it.Source)) { job.Error(Msg.Both("Zielordner für {0} nicht gefunden.", it.Label)); return; }
                        if (Paths.IsInside(it.Source, store)) { job.Error(Msg.Both("Zielordner liegt in der Sicherung – übersprungen.")); return; }
                        if (it.Extra)
                        {
                            // Ziel unmittelbar vor dem Schreiben noch einmal prüfen
                            Msg why = Catalog.BlockedTarget(it.Source, job.Targets);
                            if (why != null) { job.Error(Msg.Both("{0}: {1}", it.Source, why)); return; }
                        }
                        job.Log(Msg.Both("Nach {0}", it.Source));
                        copier.CopyTree(store, it.Source, null, r);
                        LogSummary(job, r);
                        return;
                    }

                case ItemKind.Pst:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn(Msg.Both("Nicht in der Sicherung – übersprungen.")); return; }
                        // nur .pst-Dateien, und nur innerhalb des Profils (Pfade relativ zum Profil)
                        var saved = copier.Filter;
                        copier.Filter = new CopyFilter { OnlyExtension = ".pst" };
                        try { copier.CopyTree(store, CurrentUser.Profile, null, r); }
                        finally { copier.Filter = saved; }
                        LogSummary(job, r);
                        return;
                    }

                case ItemKind.Autocomplete:
                    {
                        string src = Path.Combine(store, "Stream_Autocomplete.dat");
                        var fi = new FileInfo(LongPath.L(src));
                        if (!fi.Exists || fi.Length > 64L * 1024 * 1024 || (fi.Attributes & FileAttributes.ReparsePoint) != 0) { job.Warn(Msg.Both("Nicht in der Sicherung – übersprungen.")); return; }
                        string target = Catalog.AutocompleteFile(it.Source);
                        if (target == null)
                        {
                            job.Warn(Msg.Both("Outlook ist in diesem Profil noch nicht eingerichtet. Outlook einmal starten (Konto einrichten), beenden und dann „Wiederherstellen“ nur für die Autovervollständigung erneut ausführen."));
                            return;
                        }
                        if (Browsers.Running("outlook")) { job.Warn(Msg.Both("Outlook läuft – bitte beenden und diesen Eintrag erneut wiederherstellen.")); return; }
                        if (ReplaceSet(copier, r, job, Path.GetDirectoryName(target), new[] { src }, new[] { Path.GetFileName(target) }, null)) job.Note = L.T("übernommen");
                        return;
                    }

                case ItemKind.Files:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn(Msg.Both("Nicht in der Sicherung – übersprungen.")); return; }
                        if (!string.IsNullOrEmpty(it.RequireDir) && !Directory.Exists(it.RequireDir))
                        {
                            job.Warn(Msg.Both("{0}: hier noch nicht vorhanden (App nicht installiert oder noch nie gestartet) – übersprungen.", it.Label));
                            return;
                        }
                        if (!string.IsNullOrEmpty(it.Process) && Browsers.Running(it.Process)) { job.Warn(Msg.Both("{0} ist geöffnet – bitte schließen und diesen Eintrag erneut wiederherstellen.", it.Label)); return; }
                        if (Directory.Exists(it.Source) && Paths.IsReparse(it.Source)) { job.Warn(Msg.Both("{0} ist eine Verknüpfung – übersprungen.", it.Source)); return; }
                        var sources = new List<string>();
                        foreach (string name in it.FileNames)
                        {
                            string src = Path.Combine(store, name);
                            var fi = new FileInfo(LongPath.L(src));
                            sources.Add(fi.Exists && fi.Length <= 256L * 1024 * 1024 && !Paths.IsLink(src, fi.Attributes) ? src : null);
                        }
                        if (sources[0] == null) { job.Warn(Msg.Both("{0}: „{1}“ fehlt in der Sicherung – nichts geändert.", it.Label, it.FileNames[0])); return; }
                        Msg note;
                        Msg incomplete = SetProblem(store, it.FileNames, sources, m.Format, out note);
                        if (incomplete != null) { job.Warn(Msg.Both("{0}: {1} – nichts geändert.", it.Label, incomplete)); return; }
                        if (note != null) job.Warn(Msg.Both("{0}: {1}", it.Label, note));
                        Directory.CreateDirectory(it.Source);
                        if (ReplaceSet(copier, r, job, it.Source, sources, it.FileNames, null))
                            job.Note = L.F("{0} übernommen", Paths.Count(sources.Count(x => x != null), "Datei", "Dateien"));
                        return;
                    }

                case ItemKind.Chromium:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn(Msg.Both("Nicht in der Sicherung – übersprungen.")); return; }
                        if (Browsers.FindExe(it.Exe) == null)
                        {
                            job.Warn(Msg.Both("{0} ist hier nicht installiert. Die Lesezeichen liegen als HTML-Datei im Ordner „Browser“ der Sicherung.", it.Label));
                            return;
                        }
                        if (Browsers.Running(it.Process)) job.Warn(Msg.Both("{0} läuft – die Lesezeichen werden eventuell beim Beenden überschrieben.", it.Label));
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
                                        job.Warn(Msg.Both("Profil „{0}“ gibt es hier nicht. Die Lesezeichen bitte aus der HTML-Datei im Ordner „Browser“ der Sicherung importieren.", d.Name));
                                        continue;
                                    }
                                    Directory.CreateDirectory(targetDir);
                                }
                                else if (Paths.IsReparse(targetDir)) { job.Warn(Msg.Both("Profilordner „{0}“ ist eine Verknüpfung – übersprungen.", d.Name)); continue; }
                                if (ReplaceSet(copier, r, job, targetDir, new[] { src }, new[] { "Bookmarks" }, null))
                                    job.Log(Msg.Both("Profil „{0}“: Lesezeichen übernommen", d.Name));
                            }
                        }
                        finally { copier.OnlyNewer = saved; }
                        job.Note = L.F("{0} übernommen", Paths.Count(r.Copied, "Profil", "Profile"));
                        return;
                    }

                case ItemKind.Firefox:
                    {
                        if (!Directory.Exists(LongPath.L(store)) || Paths.IsReparse(store)) { job.Warn(Msg.Both("Nicht in der Sicherung – übersprungen.")); return; }
                        if (Browsers.FindExe(it.Exe) == null)
                        {
                            job.Warn(Msg.Both("Firefox ist hier nicht installiert – übersprungen."));
                            return;
                        }
                        if (Browsers.Running(it.Process)) { job.Warn(Msg.Both("Firefox läuft – bitte beenden und „Wiederherstellen“ nur für Firefox erneut ausführen.")); return; }
                        string target = Browsers.FirefoxDefault(it.Source);
                        if (target == null)
                        {
                            job.Log(Msg.Both("Firefox hat in diesem Profil noch kein Profil – wird angelegt …"));
                            target = Browsers.CreateFirefoxProfile(Browsers.FindExe(it.Exe), it.Source, job);
                            if (target == null)
                            {
                                job.Warn(Msg.Both("Das Firefox-Profil konnte nicht angelegt werden. Firefox einmal starten und beenden, dann „Wiederherstellen“ nur für Firefox erneut ausführen."));
                                return;
                            }
                            job.Log(Msg.Both("Firefox-Profil angelegt: {0}", Path.GetFileName(target)));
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
                            job.Warn(Msg.Both("Kein eindeutiges Firefox-Profil in der Sicherung gefunden."));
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
                        if (sources[0] == null) { job.Warn(Msg.Both("places.sqlite fehlt in der Sicherung – nichts geändert.")); return; }
                        Msg note;
                        Msg incomplete = SetProblem(srcDir, Browsers.FirefoxFiles, sources, m.Format, out note);
                        if (incomplete != null) { job.Warn(Msg.Both("{0}: {1} – nichts geändert.", "Firefox", incomplete)); return; }
                        if (note != null) job.Warn(Msg.Both("{0}: {1}", "Firefox", note));
                        if (!ReplaceSet(copier, r, job, target, sources, Browsers.FirefoxFiles, new[] { "places.sqlite-shm", "favicons.sqlite-shm" })) return;
                        job.Log(Msg.Both("Lesezeichen in das Profil „{0}“ übernommen", Path.GetFileName(target)));
                        job.Note = L.T("übernommen");
                        return;
                    }

                case ItemKind.NetDrives:
                    {
                        var list = NetDrives.Parse(ReadText(store));
                        if (list.Count == 0) { job.Log(Msg.Both("Keine Netzlaufwerke in der Sicherung.")); job.Skipped = true; job.Note = L.T("keine"); return; }
                        int connected = 0;
                        foreach (var x in list)
                        {
                            job.Token.ThrowIfCancellationRequested();
                            job.Current = x.Key + " " + x.Value;
                            if (NetDrives.InUse(x.Key)) job.Log(Msg.Both("{0} ist schon belegt – {1} nicht verbunden", x.Key, x.Value));
                            else if (Allowed(job, x.Value))
                            {
                                int code = NetDrives.Connect(x.Key, x.Value);
                                if (code == 0) { job.Log(Msg.Both("{0} verbunden", x.Key + " " + x.Value)); connected++; }
                                else job.Warn(Msg.Both("{0}: {1}", x.Key + " " + x.Value, Printers.ErrorText(code)));
                            }
                            job.AddFiles(1);
                        }
                        job.Note = L.F("{0} von {1} verbunden", connected, list.Count);
                        return;
                    }

                case ItemKind.Printers:
                    {
                        string def;
                        var list = Printers.Parse(ReadText(store), out def);
                        if (list.Count == 0) job.Log(Msg.Both("Keine Netzwerkdrucker in der Sicherung."));
                        int connected = 0;
                        foreach (string p in list)
                        {
                            job.Token.ThrowIfCancellationRequested();
                            job.Current = p;
                            job.AddFiles(1);
                            if (!Allowed(job, p)) continue;
                            int code = Printers.Connect(p);
                            if (code == 0) { job.Log(Msg.Both("{0} verbunden", p)); connected++; }
                            else job.Warn(Msg.Both("{0}: {1}", p, Printers.ErrorText(code)));
                        }
                        job.Note = list.Count == 0 ? L.T("keine") : L.F("{0} von {1} verbunden", connected, list.Count);
                        if (def != null && (!def.StartsWith(@"\\", StringComparison.Ordinal) || Allowed(job, def)))
                        {
                            int code = Printers.SetDefault(def);
                            if (code == 0) job.Log(Msg.Both("Standarddrucker: {0}", def));
                            else job.Warn(Msg.Both("Standarddrucker {0} nicht gesetzt: {1}", def, Printers.ErrorText(code)));
                        }
                        return;
                    }

                case ItemKind.Wallpaper:
                    {
                        string name = m.WallpaperFile;
                        if (name.Length == 0 || !Wallpaper.Extensions.Contains(Path.GetExtension(name).ToLowerInvariant())) { job.Log(Msg.Both("Kein Hintergrundbild in der Sicherung.")); return; }
                        string src = Path.Combine(store, name);
                        var fi = new FileInfo(LongPath.L(src));
                        if (!fi.Exists || fi.Length > Wallpaper.MaxSize || (fi.Attributes & FileAttributes.ReparsePoint) != 0) { job.Warn(Msg.Both("Hintergrundbild fehlt in der Sicherung.")); return; }
                        string dir = Path.Combine(Settings.Folder, "Hintergrund");
                        Directory.CreateDirectory(dir);
                        string dst = Path.Combine(dir, name);
                        var saved = copier.OnlyNewer;
                        copier.OnlyNewer = false;
                        bool ok;
                        try { ok = copier.CopyFile(fi, src, dst, r); }
                        finally { copier.OnlyNewer = saved; }
                        if (!ok) return;
                        if (Wallpaper.Apply(dst, m.WallpaperStyle)) { job.Log(Msg.Both("Hintergrundbild eingestellt")); job.Note = L.T("eingestellt"); }
                        else job.Warn(Msg.Both("Hintergrundbild nicht eingestellt (eventuell per Gruppenrichtlinie vorgegeben)."));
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
            job.Warn(Msg.Both("{0}: Server nicht freigegeben – nicht verbunden.", unc));
            return false;
        }

        private static string[] ReadText(string path)
        {
            var fi = new FileInfo(LongPath.L(path));
            if (!fi.Exists) return new string[0];
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) throw new MsgException(Msg.Both("{0} ist ungültig.", Path.GetFileName(path)));
            // ein Öffnen, Grenze beim Lesen
            var lines = SafeIo.ReadLines(LongPath.L(path), 64 * 1024, Encoding.UTF8);
            if (lines == null) throw new MsgException(Msg.Both("{0} ist ungültig.", Path.GetFileName(path)));
            return lines;
        }

        /// <summary>Vorhandene Datei im neuen Profil umbenennen statt überschreiben (… .vor-Profil-Pilot).</summary>
        private const string SetFile = "Dateisatz.txt";

        /// <summary>Erste Zeile der Dateiliste ab Format 3; danach je Datei des Satzes „+Name“ (gesichert) oder „-Name“ (gab es nicht).</summary>
        private const string SetHeader = "Profil Pilot Dateisatz 2";

        /// <summary>
        /// Beim Sichern festhalten, welche Dateien eines zusammengehörigen Satzes (z. B. Datenbank mit -wal) vorhanden
        /// waren – für jede erwartete Datei ausdrücklich ja oder nein. Beim Wiederherstellen muss die Sicherung genau dazu passen.
        /// </summary>
        private static void WriteSet(string dir, IList<string> names, ICollection<string> present, Job job)
        {
            var sb = new StringBuilder(SetHeader + "\r\n");
            foreach (string name in names)
                sb.Append(present.Contains(name, StringComparer.OrdinalIgnoreCase) ? '+' : '-').Append(name).Append("\r\n");
            try { SafeFile.WriteText(LongPath.L(Path.Combine(dir, SetFile)), sb.ToString(), new UTF8Encoding(false)); }
            catch (Exception ex) { job.Error(Msg.Both("Dateiliste nicht geschrieben – dieser Eintrag lässt sich nicht wiederherstellen: {0}", Msg.Of(ex))); }
        }

        /// <summary>
        /// Passt der Dateisatz in der Sicherung zur Dateiliste? null = ja. sources[i] ist null, wenn names[i] in der Sicherung
        /// fehlt oder nicht nutzbar ist. Ab Format 3 muss die Liste jede erwartete Datei genau einmal mit Status nennen, die
        /// Hauptdatei (names[0]) als gesichert; jede als gesichert genannte Datei muss da sein, und eine als nicht vorhanden
        /// genannte darf nicht da sein. Format 2 (Liste Pflicht, nur Namen) und Format 1 (Liste freiwillig): Die Hauptdatei
        /// und alle genannten Dateien müssen da sein; dass die Liste vollständig ist, lässt sich dann nicht belegen – note
        /// sagt das im Protokoll.
        /// </summary>
        private static Msg SetProblem(string dir, IList<string> names, IList<string> sources, int format, out Msg note)
        {
            note = null;
            string list = Path.Combine(dir, SetFile);
            try
            {
                var fi = new FileInfo(LongPath.L(list));
                if (!fi.Exists)
                {
                    if (format >= Manifest.FormatWithFileSets) return Msg.Both("Dateiliste der Sicherung fehlt (Sicherung unvollständig)");
                    note = Msg.Both("Sicherung einer älteren Version ohne Dateiliste – nur die Hauptdatei ließ sich prüfen.");
                    return null;
                }
                if (Paths.IsLink(list, fi.Attributes)) return Msg.Both("Dateiliste der Sicherung ungültig");
                var raw = SafeIo.ReadLines(LongPath.L(list), 4096, Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                if (raw == null) return Msg.Both("Dateiliste der Sicherung ungültig");
                var lines = raw.Select(x => x.Trim().TrimStart('\uFEFF')).Where(x => x.Length > 0).ToList();
                bool withState = lines.Count > 0 && lines[0] == SetHeader;
                if (!withState)
                {
                    if (format >= Manifest.FormatWithSetState) return Msg.Both("Dateiliste der Sicherung ungültig");
                    bool main = false;
                    foreach (string name in lines)
                    {
                        int i = Index(names, name);
                        if (i < 0) return Msg.Both("Dateiliste der Sicherung ungültig");
                        if (sources[i] == null) return Msg.Both("Sicherung unvollständig („{0}“ fehlt)", names[i]);
                        if (i == 0) main = true;
                    }
                    if (!main) return Msg.Both("Dateiliste der Sicherung ungültig (Hauptdatei „{0}“ nicht aufgeführt)", names[0]);
                    note = Msg.Both("Sicherung einer früheren Version: Die Dateiliste nennt nur Namen, ob sie vollständig ist, lässt sich nicht belegen. Hauptdatei und alle genannten Dateien sind vorhanden.");
                    return null;
                }
                var state = new char[names.Count];
                foreach (string line in lines.Skip(1))
                {
                    int i = line.Length > 1 && (line[0] == '+' || line[0] == '-') ? Index(names, line.Substring(1)) : -1;
                    if (i < 0 || state[i] != '\0') return Msg.Both("Dateiliste der Sicherung ungültig");
                    state[i] = line[0];
                }
                for (int i = 0; i < names.Count; i++)
                {
                    if (state[i] == '\0') return Msg.Both("Dateiliste der Sicherung unvollständig („{0}“ nicht aufgeführt)", names[i]);
                    if (i == 0 && state[i] != '+') return Msg.Both("Dateiliste der Sicherung ungültig (Hauptdatei „{0}“ nicht gesichert)", names[0]);
                    if (state[i] == '+' && sources[i] == null) return Msg.Both("Sicherung unvollständig („{0}“ fehlt)", names[i]);
                    if (state[i] == '-' && sources[i] != null) return Msg.Both("Dateiliste widerspricht der Sicherung („{0}“ liegt vor, war beim Sichern aber nicht vorhanden)", names[i]);
                }
                return null;
            }
            catch { return Msg.Both("Dateiliste der Sicherung nicht lesbar"); }
        }

        private static int Index(IList<string> names, string name)
        {
            for (int k = 0; k < names.Count; k++) if (string.Equals(names[k], name, StringComparison.OrdinalIgnoreCase)) return k;
            return -1;
        }

        /// <summary>Bisherige Datei umbenennen. Ergebnis: neuer Name oder null, wenn es die Datei nicht gab.</summary>
        private static string MoveAside(string path, Job job)
        {
            if (!File.Exists(LongPath.L(path))) return null;
            string aside = path + Aside;
            if (File.Exists(LongPath.L(aside))) aside = path + Aside + "-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            File.Move(LongPath.L(path), LongPath.L(aside));
            job.Log(Msg.Both("Bisherige Datei umbenannt: {0}", Path.GetFileName(aside)));
            return aside;
        }

        private const string Staged = ".profilpilot-neu";

        /// <summary>
        /// Zusammengehörige Dateien (z. B. Datenbank mit -wal) ersetzen: erst alle neuen Dateien vollständig neben die Ziele
        /// kopieren, dann die bisherigen beiseitelegen (bleiben als „… .vor-Profil-Pilot“ erhalten) und die neuen einsetzen.
        /// Schlägt ein Schritt fehl, wird alles zurückgerollt. sources[i] = Quelldatei oder null, names[i] = Name im Ziel;
        /// alsoAside = weitere Zieldateien, die nur beiseitegelegt werden (z. B. -shm). Der Zielordner bleibt während der
        /// ganzen Übernahme einschließlich Rückrollen gesperrt (Paths.LockDir); die neuen Dateien entstehen unter
        /// zufälligen Namen und werden erst am Ende eingesetzt.
        /// </summary>
        private static bool ReplaceSet(Copier copier, CopyResult r, Job job, string targetDir, IList<string> sources, IList<string> names, IEnumerable<string> alsoAside)
        {
            Msg why;
            using (var hold = Paths.LockDir(targetDir, null, out why))
            {
                if (hold == null) { job.Warn(Msg.Both("{0} – nichts geändert.", why)); return false; }
                var previous = copier.HoldTarget(hold);
                try { return ReplaceLocked(copier, r, job, hold.Path, sources, names, alsoAside); }
                finally { copier.HoldTarget(previous); }
            }
        }

        private static bool ReplaceLocked(Copier copier, CopyResult r, Job job, string targetDir, IList<string> sources, IList<string> names, IEnumerable<string> alsoAside)
        {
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
                    string final = Path.Combine(targetDir, names[i]), stage = final + "." + Guid.NewGuid().ToString("N") + Staged;
                    if (Paths.IsLink(final)) throw new MsgException(Msg.Both("„{0}“ ist eine Verknüpfung.", final));
                    if (!copier.CopyFile(new FileInfo(LongPath.L(sources[i])), sources[i], stage, scratch)) throw new MsgException(Msg.Both("Kopie von „{0}“ fehlgeschlagen.", names[i]));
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
                var left = Rollback(staged, moved, placed, job);
                if (left.Count > 0) job.Error(Msg.Both("Abgebrochen; Zurückrollen unvollständig – {0}", Msg.Join("; ", left)));
                throw;
            }
            catch (Exception ex)
            {
                var left = Rollback(staged, moved, placed, job);
                r.Failed++;
                if (left.Count == 0) job.Error(Msg.Both("Nicht übernommen, bisherige Dateien unverändert: {0}", Msg.Of(ex)));
                else job.Error(Msg.Both("Nicht übernommen ({0}), und das Zurückrollen ist unvollständig – bitte von Hand zurückbenennen: {1}", Msg.Of(ex), Msg.Join("; ", left)));
                return false;
            }
            finally { copier.OnlyNewer = saved; }
        }

        /// <summary>
        /// Übernahme zurückrollen: neue Dateien entfernen, bisherige zurückbenennen. Ergebnis: was nicht wieder hergestellt
        /// werden konnte (leer = alles wie vorher) – neue und vorbereitete Dateien, die noch im Ziel liegen, und bisherige Dateien, die noch
        /// unter ihrem Ausweichnamen liegen, jeweils mit Pfad.
        /// </summary>
        private static List<Msg> Rollback(List<KeyValuePair<string, string>> staged, List<KeyValuePair<string, string>> moved, List<string> placed, Job job)
        {
            var left = new List<Msg>();
            foreach (string p in placed)
            {
                try { if (File.Exists(LongPath.L(p))) File.Delete(LongPath.L(p)); }
                catch (Exception ex)
                {
                    job.Error(Msg.Both("Neue Datei nicht entfernt: {0} – {1}", p, Msg.Of(ex)));
                    left.Add(Msg.Both("die neue Datei „{0}“ liegt noch im Ziel", p));
                }
            }
            foreach (var x in staged)
            {
                try { if (File.Exists(LongPath.L(x.Key))) File.Delete(LongPath.L(x.Key)); }
                catch (Exception ex)
                {
                    job.Error(Msg.Both("Vorbereitete Datei nicht entfernt: {0} – {1}", x.Key, Msg.Of(ex)));
                    left.Add(Msg.Both("die vorbereitete Datei „{0}“ liegt noch im Ziel", x.Key));
                }
            }
            foreach (var x in moved)
            {
                try { File.Move(LongPath.L(x.Value), LongPath.L(x.Key)); }
                catch (Exception ex)
                {
                    job.Error(Msg.Both("Zurückbenennen fehlgeschlagen: {0} → {1} – {2}", x.Value, x.Key, Msg.Of(ex)));
                    left.Add(Msg.Both("„{0}“ liegt noch als „{1}“", x.Key, x.Value));
                }
            }
            return left;
        }

        /// <summary>Protokoll in den Sicherungsordner und nach %LOCALAPPDATA%\Profil Pilot\Protokolle schreiben.</summary>
        public static string SaveLog(Job job, string fileName)
        {
            string text = job.Text;
            string local = null;
            try
            {
                local = Path.Combine(Settings.LogFolder, Path.GetFileNameWithoutExtension(fileName) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".txt");
                SafeFile.WriteText(local, text, new UTF8Encoding(true), true, true);
            }
            catch { local = null; }
            string folder = job.Folder;
            if (!string.IsNullOrEmpty(folder))
            {
                try
                {
                    string p = Path.Combine(folder, fileName);
                    SafeFile.Append(LongPath.L(p), text + "\r\n", check: false); // Sicherungsordner, auch im Netzwerk
                    return p;
                }
                catch { }
            }
            return local;
        }
    }
}
