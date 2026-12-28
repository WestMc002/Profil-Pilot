// Profil Pilot – eigene Dateien sicher schreiben (gemeinsame Vorlage SafeFile.cs für alle Programme)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace ProfilPilot
{
    /// <summary>
    /// Dateien schreiben, anhängen, umbenennen und löschen (Globale Richtlinien › Eigene Dateien speichern).
    ///
    /// Immer: Hilfsdatei mit zufälligem Namen, nur neu angelegt, bis zum Schluss exklusiv offen und über denselben Handle
    /// umbenannt. Bei einem Fehler bleibt die bisherige Datei.
    ///
    /// Mit Administratorrechten und check (automatisch geschriebene Dateien; im eigenen Datenordner immer): Der Ordner gehört
    /// dem Benutzer, also kann ihn jedes seiner Programme ändern oder umleiten. Deshalb wird er einmal geöffnet, am Handle
    /// geprüft (keine Umleitung in irgendeinem Pfadteil) und gegen Umbenennen gesperrt; jeder weitere Schritt läuft relativ zu
    /// diesem Handle, nie noch einmal über den Pfad. Der eigene Datenordner muss außerdem im Profilordner des Kontos liegen.
    /// Sonst wird nichts geschrieben (RedirectedException).
    ///
    /// Mit normalen Rechten oder ohne check (vom Benutzer gewählte Ziele): über den Pfad, damit Netzlaufwerke und umgeleitete
    /// Ordner funktionieren.
    ///
    /// Grundlage: WindowGrid 1.111; CopyAccess und kurze Namen aus RDP Pilot 1.83; Profilordner und Anlegen mehrerer Ebenen aus
    /// Profil Pilot 1.38. OpenChecked Teil für Teil aus Fensterpositionen wiederherstellen 2.94.
    /// Stand der Vorlage: 23.12.2026 20:30 (SUBST-Laufwerke werden abgelehnt, bevor etwas angelegt wird; Ordner Teil für Teil seit 00:52). Fehler in dieser Datei an den Master-Chat melden, damit alle Programme dieselbe Korrektur bekommen.
    /// </summary>
    internal static class SafeFile
    {
        // ================================================================== Je Programm anpassen (sonst nur Namensraum und erste Zeile)

        /// <summary>Läuft das Programm mit Administratorrechten? Im Zweifel ja.</summary>
        private static bool IsAdmin
        {
            get
            {
                try
                {
                    using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
                }
                catch (Exception) { return true; }
            }
        }

        /// <summary>Eigener Datenordner unter %LOCALAPPDATA% bzw. %APPDATA%; null, wenn das Programm keinen hat.</summary>
        private static string DataFolder { get { return Settings.Folder; } }

        private static string TextRedirected(string folder)
        {
            return L.F("Der Ordner ist umgeleitet oder nicht sicher prüfbar. Mit Administratorrechten wird dort nichts geschrieben: {0}", folder);
        }

        private static string TextLink(string file)
        {
            return L.F("„{0}“ ist eine Verknüpfung.", file);
        }

        private static string TextAccess(string file, string reason)
        {
            return L.F("„{0}“ bleibt unverändert, weil sich die Zugriffsrechte nicht übernehmen lassen: {1}", file, reason);
        }

        private static string TextChanged(string file)
        {
            return L.F("„{0}“ wird gerade von einem anderen Programm geändert und wurde nicht ersetzt.", file);
        }

        // ================================================================== Ab hier in allen Programmen gleich

        /// <summary>Mit Administratorrechten: Der Ordner ist umgeleitet, liegt nicht im Profil oder ist nicht prüfbar.</summary>
        internal sealed class RedirectedException : IOException
        {
            public RedirectedException(string folder) : base(TextRedirected(folder)) { }
        }

        private const uint GenericRead = 0x80000000, GenericWrite = 0x40000000, DeleteAccess = 0x00010000;
        private const uint ReadControl = 0x00020000, WriteDac = 0x00040000, Synchronize = 0x00100000;
        private const uint ReadAttributes = 0x80, ListAndTraverse = 0x21;
        private const uint ShareRead = 1, ShareWrite = 2, ShareDelete = 4;
        private const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000; // OpenReparsePoint: gleicher Wert bei CreateFile und NtCreateFile
        // NtCreateFile: Vorgehen und Optionen
        private const uint NtOpen = 1, NtCreate = 2, NtOpenIf = 3;
        private const uint DirectoryFile = 0x1, WriteThrough = 0x2, SynchronousIo = 0x20, NonDirectory = 0x40;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetFileInformationByHandle(SafeFileHandle h, int infoClass, byte[] info, int size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle h, StringBuilder path, uint size, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetLongPathNameW")]
        private static extern uint GetLongPathName(string path, StringBuilder longPath, uint size);

        [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetUserProfileDirectoryW")]
        private static extern bool GetUserProfileDirectory(IntPtr token, StringBuilder dir, ref int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInfoByHandle
        {
            public uint Attributes, CreateLow, CreateHigh, AccessLow, AccessHigh, WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle h, out FileInfoByHandle info);

        [StructLayout(LayoutKind.Sequential)]
        private struct UnicodeString
        {
            public ushort Length, MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ObjectAttributes
        {
            public int Length;
            public IntPtr RootDirectory, ObjectName;
            public uint Attributes;
            public IntPtr SecurityDescriptor, SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoStatusBlock
        {
            public IntPtr Status, Information;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtCreateFile(out SafeFileHandle h, uint access, ref ObjectAttributes attributes, out IoStatusBlock io,
            IntPtr allocationSize, uint fileAttributes, uint share, uint disposition, uint options, IntPtr ea, uint eaLength);

        [DllImport("ntdll.dll")]
        private static extern int NtSetInformationFile(SafeFileHandle h, out IoStatusBlock io, byte[] info, int length, int infoClass);

        [DllImport("ntdll.dll")]
        private static extern int RtlNtStatusToDosError(int status);

        private static IOException Error(int code)
        {
            return new IOException(new Win32Exception(code).Message, unchecked((int)0x80070000) | code);
        }

        // ------------------------------------------------------------------ Aufrufe

        /// <summary>Datei vollständig schreiben und in einem Schritt austauschen; bei Fehlern bleibt die bisherige Datei.</summary>
        /// <param name="replace">false: schlägt fehl, wenn es die Zieldatei schon gibt</param>
        /// <param name="check">automatisch geschriebene Datei: Ordner als Administrator prüfen, fehlende Ordner anlegen</param>
        /// <param name="keepAccess">Zugriffsrechte einer vorhandenen Zieldatei übernehmen (wie File.Replace), bevor etwas geschrieben
        /// wird; gelingt das nicht, bleibt die bisherige Datei und es gibt eine IOException mit dem Grund</param>
        /// <param name="before">läuft unmittelbar vor jedem Versuch umzubenennen (also auch mehrfach) und kann mit einer Ausnahme abbrechen</param>
        internal static void WriteBytes(string path, byte[] data, bool replace = true, bool check = false, bool keepAccess = true, Action before = null)
        {
            string full = Path.GetFullPath(path), name = Path.GetFileName(full);
            using (var folder = new Folder(Path.GetDirectoryName(full), check, check))
                for (int i = 0; !TryWrite(folder, name, full, data, replace, keepAccess, before, i >= 4); i++) Thread.Sleep(50);
        }

        /// <summary>
        /// Ein Versuch. Ergebnis false: Die Zieldatei wurde inzwischen angelegt, ausgetauscht oder hat andere Rechte; sie bleibt
        /// stehen, und es wird mit neuer Prüfung wiederholt (beim letzten Versuch eine IOException).
        /// - Fehlte sie bei der Rechteprüfung, wird ohne Ersetzen umbenannt.
        /// - War sie da, werden Kennung und Rechte unmittelbar vor jedem Versuch umzubenennen noch einmal verglichen. Prüfen und Ersetzen sind
        ///   in Windows zwei Schritte; eine Änderung genau dazwischen bleibt möglich.
        /// </summary>
        private static bool TryWrite(Folder folder, string name, string full, byte[] data, bool replace, bool keepAccess, Action before, bool last)
        {
            Target old = replace && keepAccess ? ReadTarget(folder, name, full) : null;
            FileSecurity access = old == null ? null : old.Access;
            SafeFileHandle h;
            try { h = OpenTemp(folder, name, access != null); }
            catch (IOException ex)
            {
                // Netzwerkfreigabe mit „Ändern“ statt „Vollzugriff“: ohne das Recht öffnen; reicht es dann nicht, bricht CopyAccess ab
                if (access == null || Code(ex) != 5) throw;
                h = OpenTemp(folder, name, false);
            }
            using (var fs = new FileStream(h, FileAccess.ReadWrite, 65536))
            {
                bool done = false;
                try
                {
                    folder.Verify(h);
                    if (access != null)
                        try { CopyAccess(access, fs); }
                        catch (Exception ex) { throw new IOException(TextAccess(full, ex.Message), ex); }
                    fs.Write(data, 0, data.Length);
                    fs.Flush(true);
                    // vor jedem Versuch umzubenennen: erst Kennung und Rechte, dann before (Inhaltsprüfung des Aufrufers)
                    Func<bool> unchanged = () =>
                    {
                        if (old != null && old.Exists && !old.Same(ReadTarget(folder, name, full))) return false;
                        if (before != null) before();
                        return true;
                    };
                    try
                    {
                        if (!folder.Rename(h, name, replace && (old == null || old.Exists), unchanged))
                        {
                            if (last) throw new IOException(TextChanged(full));
                            return false;
                        }
                    }
                    catch (IOException ex)
                    {
                        int code = Code(ex);
                        // 80, 183: Datei vorhanden
                        if (old == null || old.Exists || (code != 80 && code != 183)) throw;
                        if (last) throw new IOException(TextChanged(full), ex);
                        return false;
                    }
                    done = true;
                    return true;
                }
                finally
                {
                    if (!done) Delete(h); // nur über den eigenen Handle, nie über den Pfad
                }
            }
        }

        private static SafeFileHandle OpenTemp(Folder folder, string name, bool rights)
        {
            return folder.Open(name + "." + Guid.NewGuid().ToString("N") + ".tmp",
                GenericRead | GenericWrite | DeleteAccess | (rights ? ReadControl | WriteDac : 0), 0, NtCreate, WriteThrough);
        }

        /// <summary>Wie WriteBytes; die Kennung der Kodierung (BOM) kommt an den Anfang.</summary>
        internal static void WriteText(string path, string text, Encoding encoding, bool replace = true, bool check = false)
        {
            byte[] bom = encoding.GetPreamble(), body = encoding.GetBytes(text), data = new byte[bom.Length + body.Length];
            Buffer.BlockCopy(bom, 0, data, 0, bom.Length);
            Buffer.BlockCopy(body, 0, data, bom.Length, body.Length);
            WriteBytes(path, data, replace, check);
        }

        /// <summary>
        /// Text an ein Protokoll mit festem Namen anhängen (UTF-8). Ist es größer als maxBytes, wird es vorher in oldName
        /// umbenannt (ersetzt das ältere). Geschrieben wird nur, wenn der Handle wirklich diese Datei zeigt: keine Verknüpfung,
        /// kein zweiter Name (Hardlink).
        /// </summary>
        internal static void Append(string path, string text, long maxBytes = long.MaxValue, string oldName = null, bool check = true)
        {
            string full = Path.GetFullPath(path), name = Path.GetFileName(full);
            using (var folder = new Folder(Path.GetDirectoryName(full), check, check))
            {
                if (oldName != null)
                {
                    bool rotate;
                    using (FileStream fs = OpenLog(folder, name, full)) rotate = fs.Length > maxBytes;
                    if (rotate)
                        try
                        {
                            using (SafeFileHandle h = folder.Open(name, DeleteAccess, ShareRead, NtOpen, 0)) folder.Rename(h, oldName, true);
                        }
                        catch (IOException) { } // z. B. gerade in einem Editor geöffnet: weiter anhängen
                }
                using (FileStream fs = OpenLog(folder, name, full))
                {
                    if (fs.Length == 0) fs.Write(new byte[] { 0xEF, 0xBB, 0xBF }, 0, 3);
                    else fs.Seek(0, SeekOrigin.End);
                    byte[] b = new UTF8Encoding(false).GetBytes(text);
                    fs.Write(b, 0, b.Length);
                }
            }
        }

        /// <summary>
        /// Neue Datei anlegen und offen zurückgeben (z. B. Laufprotokoll, das während eines Laufs offen bleibt). Geschrieben wird
        /// nur über diesen Handle, die Datei wird nie noch einmal über den Pfad geöffnet. Gibt es sie schon, schlägt es fehl.
        /// Andere Programme können sie währenddessen lesen, aber nicht ändern, umbenennen oder löschen.
        /// </summary>
        internal static FileStream CreateNewFile(string path, bool check = true)
        {
            string full = Path.GetFullPath(path);
            using (var folder = new Folder(Path.GetDirectoryName(full), check, check))
            {
                SafeFileHandle h = folder.Open(Path.GetFileName(full), GenericRead | GenericWrite, ShareRead, NtCreate, 0);
                bool ok = false;
                try
                {
                    folder.Verify(h);
                    var fs = new FileStream(h, FileAccess.ReadWrite, 4096);
                    ok = true;
                    return fs;
                }
                finally { if (!ok) h.Dispose(); }
            }
        }

        /// <summary>Datei im selben Ordner umbenennen; ohne replace schlägt es fehl, wenn es den neuen Namen schon gibt.</summary>
        internal static void RenameFile(string path, string newName, bool replace = false, bool check = true)
        {
            string full = Path.GetFullPath(path);
            using (var folder = new Folder(Path.GetDirectoryName(full), check, false))
            using (SafeFileHandle h = folder.Open(Path.GetFileName(full), DeleteAccess, ShareRead | ShareWrite | ShareDelete, NtOpen, 0))
            {
                folder.Verify(h);
                folder.Rename(h, newName, replace);
            }
        }

        /// <summary>Datei löschen; eine Verknüpfung wird selbst gelöscht, nicht ihr Ziel.</summary>
        internal static void DeleteFile(string path, bool check = true)
        {
            string full = Path.GetFullPath(path);
            using (var folder = new Folder(Path.GetDirectoryName(full), check, false))
            using (SafeFileHandle h = folder.Open(Path.GetFileName(full), DeleteAccess, ShareRead | ShareWrite | ShareDelete, NtOpen, 0))
            {
                folder.Verify(h);
                if (!Delete(h)) throw Error(Marshal.GetLastWin32Error());
            }
        }

        /// <summary>Ordner anlegen, falls er fehlt (auch mehrere Ebenen).</summary>
        internal static void CreateFolder(string dir)
        {
            using (new Folder(Path.GetFullPath(dir), true, true)) { }
        }

        // ------------------------------------------------------------------ Umsetzung

        /// <summary>
        /// Zielordner. Gebunden (Administratorrechte und check): geprüfter Handle, alles relativ dazu. Sonst nur der Pfad.
        /// </summary>
        private sealed class Folder : IDisposable
        {
            private readonly string _path;
            private readonly SafeFileHandle _handle; // null: nicht gebunden
            private readonly string _final;          // tatsächlicher Pfad laut Handle

            public Folder(string path, bool check, bool create)
            {
                _path = path;
                bool own = DataFolder != null && Inside(Plain(path), Path.GetFullPath(DataFolder));
                if (!IsAdmin || (!check && !own))
                {
                    if (create) Directory.CreateDirectory(path);
                    return;
                }
                path = Plain(path);
                string profile = null;
                // Der Wert „Local AppData“ steht in HKCU und ist änderbar, der Profilordner in HKLM nicht. Ob der Ordner darin liegt,
                // prüft OpenChecked am geöffneten Handle, vorher wird auf den Pfad nicht zugegriffen
                // Auch den Profilordner Teil für Teil öffnen; Grenze ist der tatsächlich geöffnete Pfad
                if (own)
                    using (SafeFileHandle p = OpenChecked(ProfileFolder(), false, null)) profile = FinalPath(p);
                _handle = OpenChecked(path, create, profile);
                _final = FinalPath(_handle);
            }

            public void Dispose()
            {
                if (_handle != null) _handle.Dispose();
            }

            /// <summary>Datei mit einfachem Namen öffnen oder anlegen; Verknüpfungen wird nicht gefolgt.</summary>
            public SafeFileHandle Open(string name, uint access, uint share, uint disposition, uint options)
            {
                CheckName(name);
                if (_handle != null) return OpenIn(_handle, name, access, share, disposition, options | NonDirectory);
                SafeFileHandle h = CreateFile(Path.Combine(_path, name), access | ReadAttributes, share, IntPtr.Zero,
                    disposition == NtOpen ? 3u : disposition == NtCreate ? 1u : 4u, // OPEN_EXISTING, CREATE_NEW, OPEN_ALWAYS
                    (uint)FileAttributes.Normal | OpenReparsePoint | ((options & WriteThrough) != 0 ? 0x80000000 : 0), IntPtr.Zero);
                if (h.IsInvalid) throw Error(Marshal.GetLastWin32Error());
                return h;
            }

            /// <summary>Gebunden: Liegt die geöffnete Datei wirklich in diesem Ordner?</summary>
            public void Verify(SafeFileHandle h)
            {
                if (_handle == null) return;
                string final = FinalPath(h);
                int cut = final.LastIndexOf('\\');
                if (cut < 0 || !string.Equals(final.Substring(0, cut), _final, StringComparison.OrdinalIgnoreCase)) throw new RedirectedException(_path);
            }

            /// <summary>Genau die geöffnete Datei in diesem Ordner umbenennen. Ist das Ziel gerade offen, kurz wiederholen.</summary>
            /// <param name="unchanged">wird vor jedem Versuch gefragt; bei false wird nicht umbenannt (Ergebnis false)</param>
            public bool Rename(SafeFileHandle h, string newName, bool replace, Func<bool> unchanged = null)
            {
                CheckName(newName);
                byte[] name = Encoding.Unicode.GetBytes(_handle != null ? newName : Path.Combine(_path, newName));
                int rootAt = IntPtr.Size, lengthAt = IntPtr.Size * 2, nameAt = lengthAt + 4; // BOOLEAN (aufgefüllt), HANDLE, ULONG, Name
                var info = new byte[nameAt + name.Length + 8];
                info[0] = (byte)(replace ? 1 : 0);
                if (_handle != null)
                    Buffer.BlockCopy(BitConverter.GetBytes(_handle.DangerousGetHandle().ToInt64()), 0, info, rootAt, IntPtr.Size);
                Buffer.BlockCopy(BitConverter.GetBytes(name.Length), 0, info, lengthAt, 4);
                Buffer.BlockCopy(name, 0, info, nameAt, name.Length);
                for (int i = 0; ; i++)
                {
                    if (unchanged != null && !unchanged()) return false;
                    int code = 0;
                    if (_handle != null)
                    {
                        IoStatusBlock io;
                        int status = NtSetInformationFile(h, out io, info, info.Length, 10); // FileRenameInformation
                        GC.KeepAlive(_handle);
                        if (status < 0) code = RtlNtStatusToDosError(status);
                    }
                    else if (!SetFileInformationByHandle(h, 3, info, info.Length)) code = Marshal.GetLastWin32Error(); // FileRenameInfo
                    if (code == 0) return true;
                    // 5 Zugriff verweigert, 32/33 von einem anderen Programm geöffnet
                    if (i >= 19 || (code != 5 && code != 32 && code != 33)) throw Error(code);
                    Thread.Sleep(50);
                }
            }
        }

        /// <summary>
        /// Ordner öffnen, ohne je einer Umleitung zu folgen: erst das lokale Laufwerk, dann jeden Pfadteil einzeln relativ zum
        /// schon geprüften Ordner darüber. Eine Verknüpfung wird dabei selbst geöffnet und abgelehnt, bevor der nächste Teil an
        /// der Reihe ist, ein Netzwerkziel also nie berührt. Mit create werden fehlende Ordner angelegt. Solange der Handle offen
        /// ist (Löschen nicht freigegeben), kann niemand den Ordner oder einen darüber umbenennen.
        /// </summary>
        /// <param name="top">Der Ordner muss hier oder darunter liegen, hier und darüber wird nichts angelegt (Profilordner); null = keine Grenze</param>
        private static SafeFileHandle OpenChecked(string path, bool create, string top)
        {
            string root = Path.GetPathRoot(path);
            if (string.IsNullOrEmpty(root) || root.Length != 3 || root[1] != ':') throw new RedirectedException(path);
            DriveType type = new DriveInfo(root).DriveType;
            if (type == DriveType.Network || type == DriveType.Unknown || type == DriveType.NoRootDirectory) throw new RedirectedException(path);
            SafeFileHandle h = CreateFile(root, ListAndTraverse | ReadAttributes, ShareRead | ShareWrite, IntPtr.Zero, 3, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid) throw Error(Marshal.GetLastWin32Error());
            bool ok = false;
            try
            {
                // SUBST-Laufwerk (zeigt auf einen anderen Ordner): ablehnen, bevor darunter etwas angelegt wird
                if (!IsAt(h, root)) throw new RedirectedException(path);
                foreach (string part in path.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    SafeFileHandle next;
                    try { next = OpenIn(h, part, ListAndTraverse, ShareRead | ShareWrite, NtOpen, DirectoryFile); }
                    catch (IOException ex)
                    {
                        int code = Code(ex); // 2 Datei, 3 Pfad nicht gefunden
                        if (!create || (code != 2 && code != 3)) throw;
                        if (top != null && !Inside(FinalPath(h), top)) throw new RedirectedException(path);
                        next = OpenIn(h, part, ListAndTraverse, ShareRead | ShareWrite, NtOpenIf, DirectoryFile);
                    }
                    h.Dispose(); // der offene Unterordner hält die Ordner darüber fest
                    h = next;
                    FileInfoByHandle info;
                    if (!GetFileInformationByHandle(h, out info) || (info.Attributes & (uint)FileAttributes.ReparsePoint) != 0) throw new RedirectedException(path);
                }
                // zusätzlich der Vergleich mit dem tatsächlichen Pfad (z. B. SUBST-Laufwerke) und die Lage im Profil
                if (!IsAt(h, path) || (top != null && !Inside(FinalPath(h), top))) throw new RedirectedException(path);
                ok = true;
                return h;
            }
            finally { if (!ok) h.Dispose(); }
        }

        /// <summary>Eintrag mit einfachem Namen im geöffneten Ordner öffnen oder anlegen; Verknüpfungen wird nicht gefolgt.</summary>
        private static SafeFileHandle OpenIn(SafeFileHandle folder, string name, uint access, uint share, uint disposition, uint options)
        {
            CheckName(name);
            IntPtr buffer = Marshal.StringToHGlobalUni(name), text = IntPtr.Zero;
            try
            {
                var us = new UnicodeString();
                us.Length = us.MaximumLength = (ushort)(name.Length * 2);
                us.Buffer = buffer;
                text = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UnicodeString)));
                Marshal.StructureToPtr(us, text, false);
                var oa = new ObjectAttributes();
                oa.Length = Marshal.SizeOf(typeof(ObjectAttributes));
                oa.RootDirectory = folder.DangerousGetHandle();
                oa.ObjectName = text;
                oa.Attributes = 0x40; // OBJ_CASE_INSENSITIVE
                IoStatusBlock io;
                SafeFileHandle h;
                int status = NtCreateFile(out h, access | Synchronize | ReadAttributes, ref oa, out io, IntPtr.Zero, (uint)FileAttributes.Normal,
                    share, disposition, options | SynchronousIo | OpenReparsePoint, IntPtr.Zero, 0);
                GC.KeepAlive(folder);
                if (status < 0) throw Error(RtlNtStatusToDosError(status));
                return h;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
                if (text != IntPtr.Zero) Marshal.FreeHGlobal(text);
            }
        }

        private static void CheckName(string name)
        {
            if (string.IsNullOrEmpty(name) || name == "." || name == ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new IOException(name);
        }

        private static FileStream OpenLog(Folder folder, string name, string full)
        {
            SafeFileHandle h = folder.Open(name, GenericRead | GenericWrite, ShareRead, NtOpenIf, 0);
            bool ok = false;
            try
            {
                FileInfoByHandle fi;
                if (!GetFileInformationByHandle(h, out fi)) throw Error(Marshal.GetLastWin32Error());
                // manche Netzwerkserver melden 0 Namen
                if ((fi.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || fi.Links > 1) throw new IOException(TextLink(full));
                folder.Verify(h);
                var fs = new FileStream(h, FileAccess.ReadWrite, 4096);
                ok = true;
                return fs;
            }
            finally { if (!ok) h.Dispose(); }
        }

        /// <summary>Stand der bisherigen Zieldatei: Kennung und Zugriffsrechte.</summary>
        private sealed class Target
        {
            public bool Exists;
            public FileSecurity Access; // null: fehlt oder Laufwerk ohne Rechte (z. B. exFAT)
            public string Id = "";      // Laufwerk und Dateinummer: ändert sich, wenn die Datei ausgetauscht wird

            public bool Same(Target now)
            {
                return Exists == now.Exists && Id == now.Id && (Access == null ? "" : AccessKey(Access)) == (now.Access == null ? "" : AccessKey(now.Access));
            }
        }

        /// <summary>Stand der Zieldatei lesen. Sind die Rechte nicht lesbar, ist das ein Fehler: Sonst könnten strengere unbemerkt verloren gehen.</summary>
        private static Target ReadTarget(Folder folder, string name, string full)
        {
            try { return ReadTarget(folder, name); }
            catch (Exception ex) { throw new IOException(TextAccess(full, ex.Message), ex); }
        }

        private static Target ReadTarget(Folder folder, string name)
        {
            SafeFileHandle h;
            for (int i = 0; ; i++)
            {
                try { h = folder.Open(name, GenericRead, ShareRead | ShareWrite | ShareDelete, NtOpen, 0); break; }
                catch (IOException ex)
                {
                    int code = Code(ex);
                    if (code == 2 || code == 3) return new Target();
                    // 5 Zugriff verweigert, 32/33 von einem anderen Programm geöffnet: kurz wiederholen
                    if (i >= 19 || (code != 5 && code != 32 && code != 33)) throw;
                }
                Thread.Sleep(50);
            }
            using (var fs = new FileStream(h, FileAccess.Read, 1))
            {
                FileInfoByHandle fi;
                if (!GetFileInformationByHandle(h, out fi)) throw Error(Marshal.GetLastWin32Error());
                var t = new Target { Exists = true, Id = fi.Volume.ToString("X8") + fi.IndexHigh.ToString("X8") + fi.IndexLow.ToString("X8") };
                try { t.Access = fs.GetAccessControl(); }
                catch (NotSupportedException) { }
                return t;
            }
        }

        /// <summary>
        /// Rechte der bisherigen Datei auf die Hilfsdatei übertragen. Hat sie schon dieselben (beide erben sie vom Ordner), ist
        /// nichts zu tun; so gelingt das Speichern auch auf Netzwerkfreigaben, die das Setzen von Rechten nicht erlauben.
        /// </summary>
        private static void CopyAccess(FileSecurity access, FileStream target)
        {
            if (AccessKey(target.GetAccessControl()) == AccessKey(access)) return;
            // über die Binärform, weil .NET nur als geändert markierte Rechte schreibt
            var security = new FileSecurity();
            security.SetSecurityDescriptorBinaryForm(access.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
            target.SetAccessControl(security);
        }

        /// <summary>Rechte als vergleichbarer Text: gegen Vererbung geschützt oder nicht, dann alle Einträge.</summary>
        private static string AccessKey(FileSecurity access)
        {
            string sddl = access.GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            int first = sddl.IndexOf('(');
            return (access.AreAccessRulesProtected ? "P" : "") + (first < 0 ? sddl : sddl.Substring(first));
        }

        /// <summary>Windows-Fehlernummer (Exception.HResult ist in .NET 4.0 nicht öffentlich).</summary>
        private static int Code(IOException ex)
        {
            return Marshal.GetHRForException(ex) & 0xFFFF;
        }

        private static bool Delete(SafeFileHandle h)
        {
            return SetFileInformationByHandle(h, 4, new byte[] { 1 }, 1); // FileDispositionInfo
        }

        /// <summary>Profilordner des angemeldeten Kontos laut Windows (Token), nicht aus änderbaren Werten in HKCU oder der Umgebung.</summary>
        private static string ProfileFolder()
        {
            using (WindowsIdentity id = WindowsIdentity.GetCurrent())
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (!GetUserProfileDirectory(id.Token, sb, ref size)) throw Error(Marshal.GetLastWin32Error());
                return Path.GetFullPath(sb.ToString());
            }
        }

        /// <summary>Ist path der Ordner parent oder liegt er darunter (reiner Textvergleich)?</summary>
        private static bool Inside(string path, string parent)
        {
            return (path.TrimEnd('\\') + "\\").StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Kurze Namen (C:\Users\VORNAM~1\…) ausschreiben, auch wenn die letzten Ordner noch fehlen. Umleitungen werden
        /// dabei nicht aufgelöst, sie fallen beim Vergleich mit dem Handle also auf.</summary>
        private static string LongName(string path)
        {
            var sb = new StringBuilder(32768);
            uint n = GetLongPathName(path, sb, (uint)sb.Capacity);
            if (n > 0 && n < sb.Capacity) return sb.ToString();
            string plain = path.TrimEnd('\\'), parent = Path.GetDirectoryName(plain);
            return string.IsNullOrEmpty(parent) ? path : Path.Combine(LongName(parent), Path.GetFileName(plain));
        }

        /// <summary>Zeigt der Handle wirklich diesen Pfad?</summary>
        private static bool IsAt(SafeFileHandle h, string path)
        {
            string final = FinalPath(h);
            return final.Length > 0 && (string.Equals(final, path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                                        string.Equals(final, LongName(path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Pfad ohne \\?\ (Schreibweise für lange Pfade).</summary>
        private static string Plain(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(8);
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
        }

        /// <summary>Tatsächlicher Pfad ohne \\?\ und ohne abschließenden \; leer bei Fehler.</summary>
        private static string FinalPath(SafeFileHandle h)
        {
            var sb = new StringBuilder(32768);
            uint n = GetFinalPathNameByHandle(h, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n >= sb.Capacity) return "";
            return Plain(sb.ToString()).TrimEnd('\\');
        }
    }
}
