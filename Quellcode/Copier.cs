// Profil Pilot – Ordner messen und kopieren
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace ProfilPilot
{
    /// <summary>Zähler eines Kopiervorgangs.</summary>
    internal sealed class CopyResult
    {
        public int Copied;
        /// <summary>Im Ziel schon gleich vorhanden (gleiche Größe, Änderungszeit und gleicher Inhalt).</summary>
        public int Same;
        /// <summary>Bewusst nicht kopiert (im Ziel neuer, Verknüpfungen).</summary>
        public int Skipped;
        /// <summary>Nur in OneDrive (nicht auf diesem PC), nicht heruntergeladen.</summary>
        public int Cloud;
        public int Failed;
        /// <summary>Durch Ausschlüsse (Muster, Größe) nicht gesichert.</summary>
        public int Excluded;
        public long Bytes;
    }

    /// <summary>
    /// Ausschlüsse beim Sichern: Dateimuster (z. B. „*.iso“) und Höchstgröße; beim Wiederherstellen optional nur eine
    /// Dateiendung (z. B. nur .pst). Muster werden mit Zeitlimit geprüft; eine Zeitüberschreitung schließt die Datei aus.
    /// </summary>
    internal sealed class CopyFilter
    {
        private static readonly TimeSpan RxTimeout = TimeSpan.FromMilliseconds(250);
        private readonly List<Regex> _patterns = new List<Regex>();
        public readonly List<string> Patterns = new List<string>();
        public long MaxBytes;
        public string OnlyExtension;

        /// <summary>Muster durch ; oder , getrennt, z. B. „*.iso; *.tmp; ~*“; maxMb 0 = keine Grenze.</summary>
        public static CopyFilter Parse(string patterns, int maxMb)
        {
            var f = new CopyFilter { MaxBytes = maxMb > 0 ? maxMb * 1024L * 1024L : 0 };
            foreach (string raw in (patterns ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string p = raw.Trim();
                if (p.Length == 0 || p.Length > 100 || p.IndexOfAny(new[] { '\\', '/', ':', '"', '<', '>', '|' }) >= 0) continue;
                if (f.Patterns.Count >= 50) break;
                string rx = "^" + Regex.Escape(p).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                f._patterns.Add(new Regex(rx, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RxTimeout));
                f.Patterns.Add(p);
            }
            return f;
        }

        public bool IsEmpty { get { return _patterns.Count == 0 && MaxBytes <= 0 && OnlyExtension == null; } }

        public bool Excludes(string name, long length)
        {
            if (OnlyExtension != null && !name.EndsWith(OnlyExtension, StringComparison.OrdinalIgnoreCase)) return true;
            if (MaxBytes > 0 && length > MaxBytes) return true;
            foreach (var rx in _patterns)
            {
                try { if (rx.IsMatch(name)) return true; }
                catch (RegexMatchTimeoutException) { return true; }
            }
            return false;
        }

        public Msg Describe()
        {
            var de = new List<string>();
            var ui = new List<string>();
            if (Patterns.Count > 0) { de.Add(string.Join("; ", Patterns)); ui.Add(string.Join("; ", Patterns)); }
            if (MaxBytes > 0) { de.Add(L.De("Dateien über {0}", Paths.Size(MaxBytes))); ui.Add(L.F("Dateien über {0}", Paths.Size(MaxBytes))); }
            return new Msg(string.Join(", ", de), string.Join(", ", ui));
        }
    }

    /// <summary>
    /// Kopiert Ordner rekursiv. Ordner-Verknüpfungen (Junctions, symbolische Links) werden nicht verfolgt, Dateien,
    /// die nur in OneDrive liegen, nicht heruntergeladen. Jede Datei wird erst als „.profilpilot-teil“ geschrieben
    /// und danach umbenannt, damit bei einem Abbruch keine halben Dateien unter dem richtigen Namen liegen.
    /// </summary>
    internal sealed class Copier
    {
        public const string PartSuffix = ".profilpilot-teil";
        private const int RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;

        private readonly Job _job;
        /// <summary>Vorhandene Dateien im Ziel nur ersetzen, wenn die Quelle neuer ist.</summary>
        public bool OnlyNewer;
        /// <summary>Ausschlüsse (null = keine).</summary>
        public CopyFilter Filter;
        private int _excludedLogged;
        /// <summary>
        /// Gerade bearbeitete Ordner (von CopyTree gesperrt). Jeder Zugriff geschieht in einem gesperrten Ordner
        /// (Paths.LockDir): Er und alle übergeordneten Ordner lassen sich währenddessen nicht austauschen, und geöffnete
        /// Quelldateien werden über ihr Handle geprüft (Paths.FileIn).
        /// </summary>
        private DirLock _srcLock, _dstLock;

        /// <summary>
        /// Zielordner für mehrere Schritte gesperrt halten (z. B. Engine.ReplaceSet): CopyFile nimmt dann diese Sperre.
        /// Ergebnis: die bisherige Sperre (zum Zurücksetzen).
        /// </summary>
        public DirLock HoldTarget(DirLock target)
        {
            var previous = _dstLock;
            _dstLock = target;
            return previous;
        }

        public Copier(Job job)
        {
            _job = job;
        }

        public static bool IsCloudOnly(FileAttributes a)
        {
            int v = (int)a;
            return (a & FileAttributes.Offline) != 0 || (v & RecallOnDataAccess) != 0 || (v & RecallOnOpen) != 0;
        }

        /// <summary>Dateien, die nie mitkopiert werden.</summary>
        private static bool Ignore(string name, bool root)
        {
            if (root && name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) return true; // Anzeigename des Ordners, gehört dem Zielprofil
            if (name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;
            if (name.StartsWith("~$", StringComparison.Ordinal)) return true; // Sperrdateien von Office
            if (name.EndsWith(PartSuffix, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool Excluded(string dir, IList<string> exclude)
        {
            if (exclude == null) return false;
            foreach (string x in exclude) if (Paths.Same(dir, x)) return true;
            return false;
        }

        private static List<FileSystemInfo> List(string dir)
        {
            return new DirectoryInfo(LongPath.L(dir)).EnumerateFileSystemInfos().ToList();
        }

        /// <summary>Größe und Anzahl der Dateien, die kopiert würden.</summary>
        public static void Measure(string root, IList<string> exclude, CancellationToken token, out long bytes, out int files, out int cloud, CopyFilter filter = null)
        {
            bytes = 0;
            files = 0;
            cloud = 0;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                string dir = stack.Pop();
                List<FileSystemInfo> entries;
                try { entries = List(dir); }
                catch { continue; }
                foreach (var e in entries)
                {
                    string full = Path.Combine(dir, e.Name);
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (Paths.IsLink(full, e.Attributes) || Excluded(full, exclude)) continue;
                        stack.Push(full);
                        continue;
                    }
                    if (Ignore(e.Name, dir == root) || Paths.IsLink(full, e.Attributes)) continue;
                    if (IsCloudOnly(e.Attributes)) { cloud++; continue; }
                    var fi = e as FileInfo;
                    long len = fi != null ? fi.Length : 0;
                    if (filter != null && filter.Excludes(e.Name, len)) continue;
                    bytes += len;
                    files++;
                }
            }
        }

        /// <summary>Liegt unter root eine Datei mit dieser Endung, die kopiert würde (gleiche Regeln wie Measure)?</summary>
        public static bool Contains(string root, string extension, IList<string> exclude, CancellationToken token, CopyFilter filter)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                try
                {
                    foreach (var e in new DirectoryInfo(LongPath.L(dir)).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        string full = Path.Combine(dir, e.Name);
                        if ((e.Attributes & FileAttributes.Directory) != 0)
                        {
                            if (!Paths.IsLink(full, e.Attributes) && !Excluded(full, exclude)) stack.Push(full);
                            continue;
                        }
                        if (!e.Name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) || Ignore(e.Name, dir == root) ||
                            Paths.IsLink(full, e.Attributes) || IsCloudOnly(e.Attributes)) continue;
                        var fi = e as FileInfo;
                        if (filter == null || !filter.Excludes(e.Name, fi != null ? fi.Length : 0)) return true;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { } // nicht lesbar: meldet das Kopieren selbst
            }
            return false;
        }

        /// <summary>Ordner src nach dst kopieren (dst wird angelegt).</summary>
        public void CopyTree(string src, string dst, IList<string> exclude, CopyResult r)
        {
            // Quelle und Ziel: die ganze Pfadkette einschließlich der Wurzel darf über keine Verknüpfung führen; beide
            // Wurzeln bleiben bis zum Ende gesperrt, darunter wird jeder Ordner gesperrt, solange er bearbeitet wird
            string link = Paths.LinkInChain(dst);
            if (link != null)
            {
                r.Failed++;
                _job.Error(Msg.Both("Nicht kopiert: Der Pfad führt über eine Verknüpfung („{0}“).", link));
                return;
            }
            Msg why;
            try { Directory.CreateDirectory(LongPath.L(dst)); }
            catch (Exception ex)
            {
                r.Failed++;
                _job.Error(Msg.Both("Ordner nicht angelegt: {0} – {1}", dst, Msg.Of(ex)));
                if (ex is UnauthorizedAccessException) _job.Denied(dst);
                return;
            }
            using (var srcRoot = Paths.LockDir(src, null, out why))
            {
                if (srcRoot == null) { r.Failed++; _job.Error(Msg.Both("Nicht kopiert: {0}", why)); if (why.Denied) _job.Denied(src); return; }
                using (var dstRoot = Paths.LockDir(dst, null, out why))
                {
                    if (dstRoot == null) { r.Failed++; _job.Error(Msg.Both("Nicht kopiert: {0}", why)); if (why.Denied) _job.Denied(dst); return; }
                    CopyTree(srcRoot, dstRoot, exclude, r);
                }
            }
        }

        private void CopyTree(DirLock srcRoot, DirLock dstRoot, IList<string> exclude, CopyResult r)
        {
            string src = srcRoot.Path;
            var stack = new Stack<KeyValuePair<string, string>>();
            stack.Push(new KeyValuePair<string, string>(src, dstRoot.Path));
            while (stack.Count > 0)
            {
                _job.Token.ThrowIfCancellationRequested();
                var pair = stack.Pop();
                string sdir = pair.Key, ddir = pair.Value;
                bool top = sdir == src;
                if (!top)
                {
                    try { Directory.CreateDirectory(LongPath.L(ddir)); }
                    catch (Exception ex)
                    {
                        r.Failed++;
                        _job.Error(Msg.Both("Ordner nicht angelegt: {0} – {1}", ddir, Msg.Of(ex)));
                        if (ex is UnauthorizedAccessException) _job.Denied(ddir);
                        continue;
                    }
                }
                Msg why = null;
                DirLock sl = top ? srcRoot : Paths.LockDir(sdir, srcRoot, out why), dl = null;
                if (sl != null) dl = top ? dstRoot : Paths.LockDir(ddir, dstRoot, out why);
                try
                {
                    if (sl == null || dl == null)
                    {
                        if (why != null && why.Denied)
                        {
                            // fehlende Rechte sind ein Fehler, kein bloßer Hinweis (ab 1.42): der ganze Ordner fehlt
                            r.Failed++;
                            _job.Error(Msg.Both("Nicht kopiert: {0}", why));
                            _job.Denied(sl == null ? sdir : ddir);
                            continue;
                        }
                        r.Skipped++;
                        _job.Warn(Msg.Both("Übersprungen: {0}", why ?? Msg.Both("„{0}“ lässt sich nicht sperren oder führt über eine Verknüpfung.", sdir)));
                        continue;
                    }
                    _srcLock = sl;
                    _dstLock = dl;
                    CopyDir(sdir, ddir, top, exclude, stack, r);
                }
                finally
                {
                    _srcLock = _dstLock = null;
                    if (!top)
                    {
                        if (sl != null) sl.Dispose();
                        if (dl != null) dl.Dispose();
                    }
                }
            }
        }

        /// <summary>Inhalt eines (gesperrten) Ordners kopieren; Unterordner kommen auf den Stapel.</summary>
        private void CopyDir(string sdir, string ddir, bool top, IList<string> exclude, Stack<KeyValuePair<string, string>> stack, CopyResult r)
        {
            {
                List<FileSystemInfo> entries;
                try { entries = List(sdir); }
                catch (Exception ex)
                {
                    r.Failed++;
                    _job.Error(Msg.Both("Ordner nicht lesbar: {0} – {1}", sdir, Msg.Of(ex)));
                    if (ex is UnauthorizedAccessException) _job.Denied(sdir);
                    return;
                }
                foreach (var e in entries)
                {
                    _job.Token.ThrowIfCancellationRequested();
                    string s = Path.Combine(sdir, e.Name), d = Path.Combine(ddir, e.Name);
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (Paths.IsLink(s, e.Attributes))
                        {
                            r.Skipped++;
                            _job.Log(Msg.Both("Übersprungen (Ordner-Verknüpfung): {0}", s));
                            continue;
                        }
                        if (Excluded(s, exclude)) continue;
                        stack.Push(new KeyValuePair<string, string>(s, d));
                        continue;
                    }
                    if (Ignore(e.Name, top)) continue;
                    if (Paths.IsLink(s, e.Attributes))
                    {
                        r.Skipped++;
                        _job.Log(Msg.Both("Übersprungen (Datei-Verknüpfung): {0}", s));
                        continue;
                    }
                    if (IsCloudOnly(e.Attributes))
                    {
                        r.Cloud++;
                        _job.Log(Msg.Both("Nur in OneDrive, nicht heruntergeladen: {0}", s));
                        continue;
                    }
                    var fi = e as FileInfo;
                    if (fi == null) continue;
                    if (Filter != null && Filter.Excludes(e.Name, fi.Length))
                    {
                        r.Excluded++;
                        if (++_excludedLogged <= 200) _job.Log(Msg.Both("Ausgeschlossen: {0}", s));
                        else if (_excludedLogged == 201) _job.Log(Msg.Both("Weitere ausgeschlossene Dateien werden nicht einzeln aufgeführt."));
                        continue;
                    }
                    CopyFile(fi, s, d, r);
                }
            }
        }

        /// <summary>
        /// Einzelne Datei kopieren (auch für Browser- und Einstellungsdateien). Die Kopie entsteht unter einem zufälligen Namen
        /// im Zielordner (CreateNew) und ersetzt die vorhandene Datei erst, wenn sie vollständig ist (File.Replace). Schlägt
        /// etwas fehl, bleibt die bisherige Datei unverändert.
        /// </summary>
        public bool CopyFile(FileInfo fi, string s, string d, CopyResult r)
        {
            _job.Current = s;
            long len = fi.Length, done = 0;
            string tmp = null;
            DirLock ownSrc = null, ownDst = null;
            try
            {
                if (Paths.IsLink(s, fi.Attributes))
                {
                    r.Skipped++;
                    _job.Log(Msg.Both("Übersprungen (Datei-Verknüpfung): {0}", s));
                    _job.AddBytes(len);
                    _job.AddFiles(1);
                    return false;
                }
                // Quell- und Zielordner gesperrt (von CopyTree oder hier für diese eine Datei)
                string sdir = Path.GetDirectoryName(s), dir = Path.GetDirectoryName(d);
                Msg why = null;
                DirLock sl = _srcLock != null && Paths.Same(_srcLock.Path, sdir) ? _srcLock : (ownSrc = Paths.LockDir(sdir, null, out why));
                DirLock dl = sl == null ? null : _dstLock != null && Paths.Same(_dstLock.Path, dir) ? _dstLock : (ownDst = Paths.LockDir(dir, null, out why));
                if (sl == null || dl == null || Paths.IsLink(d))
                {
                    r.Failed++;
                    _job.Error(Msg.Both("Nicht kopiert: {0}", why ?? Msg.Both("„{0}“ ist eine Verknüpfung.", d)));
                    _job.AddBytes(len);
                    _job.AddFiles(1);
                    return false;
                }
                var target = new FileInfo(LongPath.L(d));
                if (target.Exists)
                {
                    bool sameStamp = target.Length == len && Math.Abs((target.LastWriteTimeUtc - fi.LastWriteTimeUtc).TotalSeconds) <= 2;
                    if (sameStamp && SameContent(s, d, sl, dl, _job.Token))
                    {
                        r.Same++;
                        _job.AddBytes(len);
                        _job.AddFiles(1);
                        return true;
                    }
                    if (OnlyNewer && target.LastWriteTimeUtc > fi.LastWriteTimeUtc.AddSeconds(2))
                    {
                        r.Skipped++;
                        _job.Log(Msg.Both("Im Ziel neuer, nicht ersetzt: {0}", d));
                        _job.AddBytes(len);
                        _job.AddFiles(1);
                        return true;
                    }
                }
                tmp = Path.Combine(dir, "~" + Guid.NewGuid().ToString("N") + PartSuffix);
                using (var input = new FileStream(LongPath.L(s), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                {
                    // geöffnete Datei über ihr Handle prüfen: liegt sie wirklich im gesperrten Ordner (keine Verknüpfung)?
                    if (!Paths.FileIn(input.SafeFileHandle, sl, Path.GetFileName(s))) throw new MsgException(Msg.Both("„{0}“ ist eine Verknüpfung.", s));
                    using (var output = new FileStream(LongPath.L(tmp), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                    {
                        var buf = new byte[1 << 20];
                        int n;
                        while ((n = input.Read(buf, 0, buf.Length)) > 0)
                        {
                            _job.Token.ThrowIfCancellationRequested();
                            output.Write(buf, 0, n);
                            done += n;
                            _job.AddBytes(n);
                        }
                        output.Flush(true);
                        // Zeitstempel über das Handle der neuen Datei setzen, nicht über ihren Namen
                        Paths.SetTimes(output.SafeFileHandle, fi.CreationTimeUtc, fi.LastWriteTimeUtc);
                    }
                }
                if (File.Exists(LongPath.L(d)))
                {
                    var old = File.GetAttributes(LongPath.L(d));
                    if ((old & FileAttributes.ReadOnly) != 0) File.SetAttributes(LongPath.L(d), old & ~FileAttributes.ReadOnly);
                    try { File.Replace(LongPath.L(tmp), LongPath.L(d), null, true); }
                    catch
                    {
                        if ((old & FileAttributes.ReadOnly) != 0) { try { File.SetAttributes(LongPath.L(d), old); } catch { } }
                        throw;
                    }
                }
                else File.Move(LongPath.L(tmp), LongPath.L(d));
                tmp = null;
                var keep = fi.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden);
                if (keep != 0) File.SetAttributes(LongPath.L(d), keep);
                r.Copied++;
                r.Bytes += done;
                _job.AddBytes(len - done); // Datei hat sich seit der Messung geändert: Fortschritt angleichen
                _job.AddFiles(1);
                return true;
            }
            catch (OperationCanceledException)
            {
                if (tmp != null) TryDelete(tmp);
                throw;
            }
            catch (Exception ex)
            {
                if (tmp != null) TryDelete(tmp);
                r.Failed++;
                _job.Error(s + " – " + ex.Message);
                if (ex is UnauthorizedAccessException) _job.Denied(s);
                _job.AddBytes(len - done);
                _job.AddFiles(1);
                return false;
            }
            finally
            {
                if (ownSrc != null) ownSrc.Dispose();
                if (ownDst != null) ownDst.Dispose();
            }
        }

        /// <summary>
        /// Gleicher Inhalt? (nur aufgerufen, wenn Größe und Änderungszeit schon übereinstimmen) Beide Dateien müssen laut ihrem
        /// Handle wirklich in den gesperrten Ordnern la und lb liegen; eine Verknüpfung oder nicht Lesbares zählt als verschieden.
        /// </summary>
        internal static bool SameContent(string a, string b, DirLock la, DirLock lb, CancellationToken token)
        {
            try
            {
                using (var x = new FileStream(LongPath.L(a), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                using (var y = new FileStream(LongPath.L(b), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
                {
                    if (!Paths.FileIn(x.SafeFileHandle, la, Path.GetFileName(a)) || !Paths.FileIn(y.SafeFileHandle, lb, Path.GetFileName(b))) return false;
                    if (x.Length != y.Length) return false;
                    var bx = new byte[1 << 20];
                    var by = new byte[1 << 20];
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        int nx = ReadFull(x, bx), ny = ReadFull(y, by);
                        if (nx != ny) return false;
                        if (nx == 0) return true;
                        for (int i = 0; i < nx; i++) if (bx[i] != by[i]) return false;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { return false; }
        }

        private static int ReadFull(Stream st, byte[] buf)
        {
            int n = 0, r;
            while (n < buf.Length && (r = st.Read(buf, n, buf.Length - n)) > 0) n += r;
            return n;
        }

        /// <summary>
        /// Vorschau fürs Wiederherstellen: Wie viele Dateien aus src gibt es in dst schon, und wie viele davon sind dort
        /// neuer (würden mit „nur neuere ersetzen“ nicht überschrieben)?
        /// </summary>
        public static void Compare(string src, string dst, CopyFilter filter, CancellationToken token, out int total, out int existing, out int newerInTarget)
        {
            total = existing = newerInTarget = 0;
            var stack = new Stack<KeyValuePair<string, string>>();
            stack.Push(new KeyValuePair<string, string>(src, dst));
            while (stack.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var pair = stack.Pop();
                List<FileSystemInfo> entries;
                try { entries = List(pair.Key); }
                catch { continue; }
                foreach (var e in entries)
                {
                    string d = Path.Combine(pair.Value, e.Name);
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        if (!Paths.IsLink(Path.Combine(pair.Key, e.Name), e.Attributes)) stack.Push(new KeyValuePair<string, string>(Path.Combine(pair.Key, e.Name), d));
                        continue;
                    }
                    if (Ignore(e.Name, pair.Key == src) || Paths.IsLink(Path.Combine(pair.Key, e.Name), e.Attributes)) continue;
                    var fi = e as FileInfo;
                    if (fi == null || (filter != null && filter.Excludes(e.Name, fi.Length))) continue;
                    total++;
                    try
                    {
                        var t = new FileInfo(LongPath.L(d));
                        if (!t.Exists) continue;
                        existing++;
                        if (t.LastWriteTimeUtc > fi.LastWriteTimeUtc.AddSeconds(2)) newerInTarget++;
                    }
                    catch { }
                }
            }
        }

        public static void TryDelete(string path)
        {
            try { if (File.Exists(LongPath.L(path))) File.Delete(LongPath.L(path)); }
            catch { }
        }
    }
}
