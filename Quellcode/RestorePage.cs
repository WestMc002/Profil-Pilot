// Profil Pilot – Seite „Wiederherstellen“
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProfilPilot
{
    internal sealed class RestorePage : RunPage
    {
        private readonly List<Item> _items = Catalog.Create();
        private readonly List<Control> _list;
        private readonly CardPanel _what;
        private readonly ModernTextBox _source;
        private readonly ModernButton _pick;
        private readonly WrapLabel _sourceInfo, _targetWarn, _empty, _optionInfo;
        private readonly ModernCheck _onlyNewer;
        private readonly System.Windows.Forms.Timer _loadTimer = new System.Windows.Forms.Timer { Interval = 600 };
        private Manifest _manifest;
        private string _folder;
        private string _lastLog;
        /// <summary>Einträge, die in der gewählten Sicherung stehen (Visible taugt dafür nicht, solange die Seite verborgen ist).</summary>
        private readonly HashSet<ItemRow> _present = new HashSet<ItemRow>();
        /// <summary>Angabe aus der Sicherung je Zeile (ohne Vorschau), damit die Vorschau sie ergänzen kann.</summary>
        private readonly Dictionary<ItemRow, string> _baseDetail = new Dictionary<ItemRow, string>();
        private CancellationTokenSource _previewCts;

        public RestorePage(MainForm main, float scale) : base(main, scale, L.T("Wiederherstellen"))
        {
            // ---------- Sicherung ----------
            _source = new ModernTextBox(k);
            _source.Box.TextChanged += (s, e) => { _loadTimer.Stop(); _loadTimer.Start(); };
            _loadTimer.Tick += (s, e) => { _loadTimer.Stop(); LoadSource(_source.Text.Trim(), false); };
            _pick = new ModernButton("", MenuHelper.Folder, false, k) { Margin = Padding.Empty, HeightUnits = 32 }; // Symbolknopf in Feldhöhe
            Tip.SetToolTip(_pick, L.T("Durchsuchen …"));
            _pick.UpdateSize();
            _pick.Click += (s, e) =>
            {
                string p = FolderPicker.Pick(FindForm(), L.T("Sicherung von Profil Pilot wählen (Ordner mit „Profil Pilot.ini“)"), _source.Text.Trim());
                if (!string.IsNullOrEmpty(p)) { _source.Text = p; _loadTimer.Stop(); LoadSource(p, true); }
            };
            _sourceInfo = new WrapLabel { ForeColor = Ui.Muted, Text = L.F("Bitte den Ordner der Sicherung wählen, z. B. „{0}“.", Paths.SafeName(CurrentUser.Login) + " 2026-11-26 1403") };
            var src = AddCard(L.T("Sicherung"), (x, y, w) =>
            {
                _source.SetBounds(x, y, Math.Max(S(80), w - _pick.Width - S(8)), S(32));
                _pick.Location = new Point(x + w - _pick.Width, y);
                y += S(32) + S(10);
                _sourceInfo.Location = new Point(x, y);
                return y + _sourceInfo.Fit(w);
            });
            src.Controls.AddRange(new Control[] { _source, _pick, _sourceInfo });

            // ---------- Ziel ----------
            var lUser = MakeLabel(L.T("Benutzer"), true);
            var vUser = MakeLabel(CurrentUser.Name, false);
            var lProfile = MakeLabel(L.T("Profilordner"), true);
            var vProfile = MakeLabel(CurrentUser.Profile, false);
            _targetWarn = new WrapLabel { ForeColor = Ui.Yellow, Visible = false };
            var dst = AddCard(L.T("Ziel: angemeldeter Benutzer"), (x, y, w) =>
            {
                y = PlaceRow(lUser, vUser, x, y, w, S(130));
                y = PlaceRow(lProfile, vProfile, x, y, w, S(130)) - 4;
                if (_targetWarn.Visible)
                {
                    _targetWarn.Location = new Point(x, y + S(8));
                    y += S(8) + _targetWarn.Fit(w);
                }
                return y;
            });
            dst.Controls.AddRange(new Control[] { lUser, vUser, lProfile, vProfile, _targetWarn });

            // ---------- Was wird wiederhergestellt ----------
            _list = BuildRows(_items);
            foreach (var r in Rows) r.Visible = false;
            _empty = new WrapLabel { ForeColor = Ui.Muted, Text = L.T("Noch keine Sicherung gewählt.") };
            _what = AddCard(L.T("Was wird wiederhergestellt"), (x, y, w) =>
            {
                if (_manifest == null || _present.Count == 0)
                {
                    _empty.Visible = true;
                    _empty.Location = new Point(x, y);
                    foreach (var g in GroupLabels.Values) g.Visible = false;
                    return y + _empty.Fit(w);
                }
                _empty.Visible = false;
                return PlaceRows(_list, x, y, w);
            });
            _what.Controls.Add(_empty);
            foreach (var c in _list) _what.Controls.Add(c);

            // ---------- Optionen ----------
            _onlyNewer = new ModernCheck(L.T("Vorhandene Dateien nur ersetzen, wenn die Sicherung neuer ist"), k) { BackColor = Ui.Card, Checked = main.Prefs.OnlyNewer };
            _onlyNewer.CheckedChanged += (s, e) => StartPreview();
            _optionInfo = new WrapLabel
            {
                ForeColor = Ui.Muted,
                Text = L.T("Empfohlen. So bleibt nichts verloren, was im neuen Profil schon geändert wurde. Lesezeichen, Kurznotizen, Schnellzugriff und Autovervollständigung werden immer übernommen; die bisherige Datei bleibt als „… .vor-Profil-Pilot“ erhalten.")
            };
            var opt = AddCard(L.T("Optionen"), (x, y, w) =>
            {
                _onlyNewer.SetBounds(x - S(2), y, w + S(2), S(32));
                y += S(36);
                _optionInfo.Location = new Point(x, y);
                return y + _optionInfo.Fit(w);
            });
            opt.Controls.Add(_onlyNewer);
            opt.Controls.Add(_optionInfo);

            // ---------- Ablauf und Knöpfe ----------
            var run = AddCard(L.T("Ablauf"), Run.Place);
            Run.AddTo(run);
            BuildBar(L.T("Wiederherstellen"), MenuHelper.Download, L.T("Protokoll öffnen"), MenuHelper.Document);
            StartButton.Enabled = false;
            StartButton.Click += async (s, e) => await StartAsync();
            OpenButton.Click += (s, e) => { if (!string.IsNullOrEmpty(_lastLog) && File.Exists(_lastLog)) Ui.Open(_lastLog); };
        }

        public bool HasSource { get { return _manifest != null; } }

        /// <summary>Sicherung laden und anzeigen. loud: Fehler als Meldung (bei Auswahl), sonst nur als Text.</summary>
        public void LoadSource(string folder, bool loud)
        {
            if (Main.Busy) return;
            if (_source.Text.Trim() != folder) _source.Text = folder;
            _loadTimer.Stop();
            if (_previewCts != null) _previewCts.Cancel();
            _manifest = null;
            _folder = null;
            string error = null;
            if (folder.Length == 0) error = "";
            else
            {
                try
                {
                    if (!Path.IsPathRooted(folder)) error = L.T("Bitte einen vollständigen Pfad angeben.");
                    else
                    {
                        folder = Path.GetFullPath(folder);
                        if (!Directory.Exists(folder)) error = L.T("Den Ordner gibt es nicht.");
                        else if (Paths.IsReparse(folder)) error = L.T("Der Ordner ist eine Verknüpfung. Bitte den eigentlichen Ordner angeben.");
                        else _manifest = Manifest.Load(folder, out error);
                    }
                }
                catch (Exception ex) { error = ex.Message; }
            }
            RemoveGroup(_list, Catalog.GroupExtra);
            _items.RemoveAll(i => i.Extra);
            _present.Clear();
            _baseDetail.Clear();
            if (_manifest == null)
            {
                _sourceInfo.Text = string.IsNullOrEmpty(error) ? L.T("Bitte den Ordner der Sicherung wählen.") : error;
                _sourceInfo.ForeColor = string.IsNullOrEmpty(error) ? Ui.Muted : Ui.Red;
                if (loud && !string.IsNullOrEmpty(error)) MessageBox.Show(FindForm(), error, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                foreach (var r in Rows) r.Visible = false;
                _targetWarn.Visible = false;
                StartButton.Enabled = false;
                Arrange();
                return;
            }
            _folder = folder;
            var m = _manifest;
            _sourceInfo.Text = L.F("Gesichert von {0} auf {1} am {2} um {3} Uhr", m.User, m.Computer, L.Date(m.Date), m.Date.ToString("HH:mm")) +
                (m.Complete ? "" : L.T("\r\nDie Sicherung wurde abgebrochen und ist unvollständig."));
            _sourceInfo.ForeColor = m.Complete ? Ui.Muted : Ui.Red;

            bool same = m.Sid.Length > 0 && string.Equals(m.Sid, CurrentUser.Sid, StringComparison.OrdinalIgnoreCase);
            _targetWarn.Text = L.T("Die Sicherung stammt von diesem Benutzerkonto. Wiederherstellen ist hier nur sinnvoll, wenn Dateien verloren gegangen sind.");
            _targetWarn.Visible = same;

            // weitere Ordner aus der Sicherung
            var extras = new List<Item>();
            foreach (var x in m.Extras.OrderBy(e => Manifest.ExtraNumber(e.Key)))
            {
                var it = Catalog.Extra(Manifest.ExtraNumber(x.Key), x.Value.Path);
                it.Store = @"Weitere\" + x.Value.Folder;
                it.Name = Path.GetFileName(x.Value.Path.TrimEnd('\\'));
                it.NameDe = null;
                it.ProfileRelative = x.Value.Relative;
                // Ziel einmal vollständig auflösen: genau dieser Pfad wird geprüft (BlockedTarget) und später beschrieben
                string target = x.Value.Relative.Length > 0 ? Path.Combine(CurrentUser.Profile, x.Value.Relative) : x.Value.Path;
                try { target = Path.GetFullPath(target); }
                catch { target = ""; }
                it.Source = target;
                extras.Add(it);
            }
            _items.AddRange(extras);
            AppendRows(_list, extras, _what);

            foreach (var r in Rows)
            {
                KeyValuePair<int, long> v;
                bool has = m.Items.TryGetValue(r.Item.Id, out v);
                r.Visible = has;
                if (!has) continue;
                _present.Add(r);
                string blocked = r.Item.Extra ? Catalog.BlockedTarget(r.Item.Source) : null;
                r.Available = blocked == null && (r.Item.Kind != ItemKind.Folder || !string.IsNullOrEmpty(r.Item.Source));
                // weitere Ordner nur auf ausdrücklichen Wunsch (das Ziel steht dabei und wird beim Start noch einmal bestätigt)
                // ebenso Netzlaufwerke und Drucker: sie verbinden sich mit Servern aus der Sicherung
                r.Checked = r.Available && !r.Item.Extra && r.Item.Kind != ItemKind.NetDrives && r.Item.Kind != ItemKind.Printers;
                if (r.Item.Extra && blocked != null && Usmt.IsElevated)
                {
                    // mit Administratorrechten gilt der Pfad aus der Sicherung nicht: der Benutzer wählt das Ziel selbst
                    blocked = L.F("Ziel fehlt – bisher {0}", r.Item.Source);
                    var row = r;
                    var choose = new ModernButton(L.T("Ziel wählen …"), MenuHelper.Folder, false, k) { Margin = Padding.Empty, HeightUnits = 30 };
                    choose.Click += (s, e) => ChooseTarget(row, v.Key, v.Value);
                    r.Action = choose;
                }
                string d = blocked ?? (!r.Available ? L.T("Zielordner fehlt") : Detail(r.Item, v.Key, v.Value));
                if (r.Item.Extra && blocked == null) d += L.F(" · nach {0}", r.Item.Source);
                if (r.Item.Kind == ItemKind.NetDrives || r.Item.Kind == ItemKind.Printers)
                {
                    var servers = Engine.Servers(_folder, r.Item);
                    if (servers.Count > 0) d += L.F(" · Server: {0}", string.Join(", ", servers.Take(4)) + (servers.Count > 4 ? " …" : ""));
                }
                r.Detail = d;
                _baseDetail[r] = d;
                Tip.SetToolTip(r, r.Item.Name + (string.IsNullOrEmpty(r.Item.Source) || r.Action != null ? "" : L.F("\r\nNach {0}", r.Item.Source)));
            }
            StartButton.Enabled = _present.Any(r => r.Available);
            Arrange();
            StartPreview();
        }

        /// <summary>Ziel eines weiteren Ordners wählen (nur mit Administratorrechten, siehe Catalog.BlockedTarget).</summary>
        private void ChooseTarget(ItemRow row, int files, long bytes)
        {
            if (Main.Busy) return;
            var form = FindForm();
            string name = row.Item.Name, old = row.Item.Source, start = null;
            try
            {
                foreach (string p in new[] { old, Path.GetDirectoryName(old) })
                    if (!string.IsNullOrEmpty(p) && Paths.SafeToTouch(p)) { start = p; break; }
            }
            catch { }
            string picked = FolderPicker.Pick(form, L.F("Ordner wählen, in den „{0}“ kommt (oder den Ordner „{0}“ selbst)", name), start);
            if (string.IsNullOrEmpty(picked) || Main.Busy || row.IsDisposed) return;
            string target;
            try { target = Catalog.ChosenTarget(picked, name); }
            catch { target = null; }
            string why = target == null ? L.T("Ziel ungültig") : (string)Catalog.BlockedTarget(target, new[] { target });
            if (why != null)
            {
                MessageBox.Show(form, L.F("„{0}“ geht nicht als Ziel: {1}.", target ?? picked, why), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            row.Item.Source = target;
            row.Item.ProfileRelative = Paths.IsInside(target, CurrentUser.Profile) ? target.Substring(CurrentUser.Profile.TrimEnd('\\').Length + 1) : "";
            row.Item.TargetChosen = true;
            row.Available = true;
            row.Checked = true;
            string d = Detail(row.Item, files, bytes) + L.F(" · nach {0}", target);
            row.Detail = d;
            _baseDetail[row] = d;
            Tip.SetToolTip(row, name + L.F("\r\nNach {0}", target));
            StartButton.Enabled = true;
            StartPreview();
        }

        private static string Detail(Item it, int files, long bytes)
        {
            switch (it.Kind)
            {
                case ItemKind.Folder: return files == 0 ? L.T("leer") : Paths.Size(bytes) + " · " + Paths.Count(files, "Datei", "Dateien");
                case ItemKind.Pst: return Paths.Count(files, "Datei", "Dateien") + " · " + Paths.Size(bytes);
                case ItemKind.Chromium: return Paths.Count(files, "Lesezeichen", "Lesezeichen");
                case ItemKind.Firefox: return Paths.Size(bytes);
                case ItemKind.NetDrives: return Paths.Count(files, "Laufwerk", "Laufwerke");
                case ItemKind.Printers: return Paths.Count(files, "Drucker", "Drucker");
                case ItemKind.Wallpaper: return L.T("Bild");
                case ItemKind.Autocomplete:
                case ItemKind.Files: return Paths.Size(bytes);
            }
            return "";
        }

        // ================================================================== Vorschau

        /// <summary>Im Hintergrund zählen, wie viele Dateien es im Ziel schon gibt (und wie viele dort neuer sind).</summary>
        /// <summary>Screenshots: Sicherung aus dem Beispielordner laden, im Feld aber einen neutralen Pfad zeigen.</summary>
        public void DemoLoad(string folder, string shownPath)
        {
            LoadSource(folder, false);
            _source.Text = shownPath;
            _loadTimer.Stop();
        }

        private void StartPreview()
        {
            if (Demo.Active) return; // Screenshots: das echte Profil nicht vergleichen
            if (_previewCts != null) _previewCts.Cancel();
            if (_manifest == null || _folder == null) return;
            _previewCts = new CancellationTokenSource();
            var token = _previewCts.Token;
            string folder = _folder;
            bool onlyNewer = _onlyNewer.Checked;
            var rows = _present.Where(r => r.Available && (r.Item.Kind == ItemKind.Folder || r.Item.Kind == ItemKind.Pst)).ToList();
            var jobs = rows.Select(r => new
            {
                Row = r,
                Store = Path.Combine(folder, r.Item.Store),
                Target = r.Item.Kind == ItemKind.Pst ? CurrentUser.Profile : r.Item.Source,
                Filter = r.Item.Kind == ItemKind.Pst ? new CopyFilter { OnlyExtension = ".pst" } : null
            }).ToList();
            Task.Run(() =>
            {
                foreach (var j in jobs)
                {
                    if (token.IsCancellationRequested) return;
                    int total, existing, newer;
                    try
                    {
                        if (!Directory.Exists(LongPath.L(j.Store)) || Paths.IsReparse(j.Store) || string.IsNullOrEmpty(j.Target) || !Directory.Exists(j.Target)) continue;
                        Copier.Compare(j.Store, j.Target, j.Filter, token, out total, out existing, out newer);
                    }
                    catch { continue; }
                    if (existing == 0) continue;
                    string note = L.F("{0} davon gibt es schon", existing) + (newer > 0 ? (onlyNewer ? L.F(", {0} dort neuer (bleiben)", newer) : L.F(", {0} dort neuer (werden ersetzt)", newer)) : "");
                    var row = j.Row;
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            string b;
                            if (token.IsCancellationRequested || row.IsDisposed || !_baseDetail.TryGetValue(row, out b)) return;
                            row.Detail = b + " · " + note;
                        }));
                    }
                    catch { return; }
                }
            });
        }

        /// <summary>
        /// Beim Start eine passende Sicherung suchen: gleicher Benutzername, aber anderes Konto (neue Domäne).
        /// Gesucht wird nur in lokalen Ordnern ohne Umleitung: zuletzt benutzte Ordner und der Programmordner (z. B. USB-Stick).
        /// </summary>
        public static string FindBackup(Settings prefs)
        {
            var roots = new List<string>();
            if (!string.IsNullOrEmpty(prefs.LastSource)) roots.Add(prefs.LastSource);
            if (!string.IsNullOrEmpty(prefs.LastTarget)) roots.Add(prefs.LastTarget);
            roots.Add(Application.StartupPath);
            string sid = CurrentUser.Sid, user = Environment.UserName;
            string best = null;
            DateTime bestDate = DateTime.MinValue;
            foreach (string root in roots)
            {
                try
                {
                    if (!Paths.SafeToTouch(root)) continue;
                    var dirs = new List<string> { root };
                    dirs.AddRange(new DirectoryInfo(root).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
                        .Take(200).Select(d => d.FullName));
                    foreach (string dir in dirs)
                    {
                        if (!File.Exists(Path.Combine(dir, Manifest.FileName))) continue;
                        string error;
                        var m = Manifest.Load(dir, out error);
                        if (m == null || !m.Complete || string.Equals(m.Sid, sid, StringComparison.OrdinalIgnoreCase)) continue;
                        string name = m.User.Contains("\\") ? m.User.Substring(m.User.LastIndexOf('\\') + 1) : m.User;
                        if (!string.Equals(name, user, StringComparison.OrdinalIgnoreCase)) continue;
                        if (m.Date > bestDate) { bestDate = m.Date; best = dir; }
                    }
                }
                catch { }
            }
            return best;
        }

        // ================================================================== Wiederherstellen

        protected override void SetRunning(bool on)
        {
            base.SetRunning(on);
            _source.Enabled = !on;
            _pick.Enabled = !on;
            _onlyNewer.Enabled = !on;
        }

        private async Task StartAsync()
        {
            if (Main.Busy || _manifest == null) return;
            var form = FindForm();
            var selected = Rows.Where(r => _present.Contains(r) && r.Checked).Select(r => r.Item).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(form, L.T("Bitte mindestens einen Eintrag wählen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // Sicherung noch einmal lesen (könnte sich seit der Auswahl geändert haben)
            string error;
            var m = Manifest.Load(_folder, out error);
            if (m == null)
            {
                MessageBox.Show(form, error, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bool same = m.Sid.Length > 0 && string.Equals(m.Sid, CurrentUser.Sid, StringComparison.OrdinalIgnoreCase);
            if (same && MessageBox.Show(form, L.F("Die Sicherung stammt von diesem Benutzerkonto ({0}).\r\n\r\nTrotzdem in dieses Profil wiederherstellen?", m.User),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!_onlyNewer.Checked && MessageBox.Show(form, L.T("Vorhandene Dateien im Profil werden durch die Sicherung ersetzt – auch wenn sie neuer sind.\r\n\r\nFortfahren?"),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var extras = selected.Where(i => i.Extra).ToList();
            if (extras.Count > 0 && MessageBox.Show(form, L.F("Weitere Ordner aus der Sicherung werden hierhin geschrieben:\r\n\r\n{0}\r\n\r\nNur bestätigen, wenn die Sicherung von Ihnen stammt und die Ziele stimmen. Fortfahren?", string.Join("\r\n", extras.Select(i => "•  " + i.Source + (i.ProfileRelative.Length == 0 ? L.T("   (außerhalb des Profils)") : "")))),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            // mit Administratorrechten (Konto ohne normale Rechte): Ziele außerhalb des Profils eigens freigeben
            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in selected)
            {
                string outside;
                try { outside = Catalog.OutsideTarget(it); }
                catch { continue; } // ungültiger Pfad: lehnt der Ablauf ab
                if (outside != null) targets.Add(outside);
            }
            // selbst gewählte Ziele weiterer Ordner: oben schon mit den anderen weiteren Ordnern bestätigt
            var chosen = extras.Where(i => i.TargetChosen).Select(i => i.Source).ToList();
            if (targets.Count > 0 && MessageBox.Show(form, L.F("Profil Pilot läuft mit Administratorrechten. Diese Ordner liegen außerhalb Ihres Profils und werden mit vollen Rechten beschrieben:\r\n\r\n{0}\r\n\r\nNur bestätigen, wenn die Ziele stimmen. Fortfahren?", string.Join("\r\n", targets.OrderBy(x => x).Select(x => "•  " + x))),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            targets.UnionWith(chosen);
            var servers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in selected.Where(i => i.Kind == ItemKind.NetDrives || i.Kind == ItemKind.Printers))
                foreach (string sv in Engine.Servers(_folder, it)) servers.Add(sv);
            if (servers.Count > 0 && MessageBox.Show(form, L.F("Für Netzlaufwerke und Drucker verbindet sich Windows mit diesen Servern und meldet sich dort mit Ihrem Konto an:\r\n\r\n{0}\r\n\r\nNur bestätigen, wenn Sie die Server kennen. Verbinden?", string.Join("\r\n", servers.OrderBy(x => x).Select(x => "•  \\\\" + x))), Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            foreach (var b in selected.Where(i => i.Kind == ItemKind.Chromium || i.Kind == ItemKind.Firefox))
                if (!AskClose(b.Process, b.Name, L.T("Der Browser würde die übernommenen Lesezeichen beim Beenden wieder überschreiben."))) return;
            if (selected.Any(i => i.Kind == ItemKind.Pst || i.Kind == ItemKind.Autocomplete) &&
                !AskClose("outlook", "Outlook", L.T("Outlook hält seine Dateien offen; Datendateien und Autovervollständigung lassen sich sonst nicht übernehmen."))) return;
            foreach (var f in selected.Where(i => i.Kind == ItemKind.Files && !string.IsNullOrEmpty(i.Process)))
                if (!AskClose(f.Process, f.Name, L.T("Die Daten lassen sich sonst nicht übernehmen."))) return;

            Main.Prefs.LastSource = _folder;
            Main.Prefs.OnlyNewer = _onlyNewer.Checked;
            Main.SavePrefs();
            if (_previewCts != null) _previewCts.Cancel();

            var job = new Job { Servers = servers, Targets = targets };
            if (!Main.TryStartJob(job)) return; // Update bestätigt: kein neuer Vorgang mehr
            CurrentJob = job;
            SetRunning(true);
            Run.Start(job);
            string folder = _folder;
            bool onlyNewer = _onlyNewer.Checked;
            var watch = Stopwatch.StartNew();
            string result;
            Color color;
            bool full = false;
            try
            {
                await Task.Run(() => Engine.Restore(m, folder, selected, onlyNewer, job));
                result = Result(job, "Fertig: {0} ({1}) verarbeitet.", out color);
                full = job.Conflicts == null;
                if (!full) result = L.T("Nicht gestartet: Ziele überschneiden sich. Es wurde nichts geschrieben.");
            }
            catch (OperationCanceledException)
            {
                job.Log(Msg.Both("Abgebrochen."));
                result = job.Writing ? L.T("Abgebrochen – es wurde nur ein Teil übernommen.") : L.T("Abgebrochen – es wurde noch nichts geschrieben.");
                color = Ui.Red;
            }
            catch (Exception ex)
            {
                job.Error(Msg.Of(ex));
                result = L.F("Wiederherstellen fehlgeschlagen: {0}", ex.Message);
                color = Ui.Red;
            }
            watch.Stop();
            _lastLog = Engine.SaveLog(job, Engine.RestoreLog);
            LastReport = Report.Save(job, BuildReport(job, m, selected, onlyNewer, result, full && job.Errors == 0, watch.Elapsed), "Umzugsbericht Wiederherstellen.html");
            if (full && selected.Any(i => i.Kind == ItemKind.NetDrives || i.Kind == ItemKind.Printers || i.Kind == ItemKind.Wallpaper || i.Id == "Schnellzugriff"))
                result += L.T(" Tipp: einmal ab- und wieder anmelden.");
            Run.Stop(result, color, full);
            CurrentJob = null;
            SetRunning(false);
            OpenButton.Visible = !string.IsNullOrEmpty(_lastLog);
            ReportButton.Visible = !string.IsNullOrEmpty(LastReport);
            Arrange();
            Main.SetJob(null);
            StartPreview();
            if (job.Conflicts != null) ShowConflicts(job.Conflicts, selected.Any(i => i.TargetChosen));
        }

        /// <summary>Überschneidungen anzeigen, die der Ablauf vor dem ersten Schreiben gefunden hat.</summary>
        private void ShowConflicts(List<Msg> conflicts, bool chosen)
        {
            string list = string.Join("\r\n", conflicts.Take(8).Select(c => "•  " + c.Ui)) + (conflicts.Count > 8 ? "\r\n" + L.F("… und {0} weitere", conflicts.Count - 8) : "");
            string fix = chosen
                ? L.T("Bitte mit „Ziel wählen …“ ein anderes Ziel wählen oder einen der beiden Einträge ausschalten.")
                : L.T("Bitte einen der beiden Einträge ausschalten.");
            MessageBox.Show(FindForm(), L.F("Einige Ziele überschneiden sich. Dieselbe Datei könnte dann zweimal geschrieben werden:\r\n\r\n{0}\r\n\r\n{1}\r\n\r\nEs wurde noch nichts geschrieben.", list, fix), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private ReportHead BuildReport(Job job, Manifest m, List<Item> selected, bool onlyNewer, string result, bool ok, TimeSpan time)
        {
            var h = new ReportHead { Title = L.T("Umzugsbericht – Wiederherstellen"), Result = result, Ok = ok };
            h.Add(L.T("Neuer Benutzer"), CurrentUser.Name);
            h.Add(L.T("Rechner"), Environment.MachineName);
            h.Add(L.T("Profilordner"), CurrentUser.Profile);
            h.Add(L.T("Gesichert von"), L.F("{0} auf {1} am {2}", m.User, m.Computer, L.DateTimeText(m.Date)));
            h.Add(L.T("Sicherung"), job.Folder);
            h.Add(L.T("Vorhandene Dateien"), onlyNewer ? L.T("nur ersetzt, wenn die Sicherung neuer war") : L.T("durch die Sicherung ersetzt"));
            h.Add(L.T("Dauer"), BackupPage.Duration(time));
            h.Todo.Add(L.T("Kennwörter in den Browsern importieren und die Exportdatei danach löschen (Seite „Vor dem Umzug“)."));
            if (selected.Any(i => i.Kind == ItemKind.Pst))
                h.Todo.Add(L.T("Outlook-Datendateien einbinden, falls sie nicht von selbst erscheinen: Outlook › Datei › Öffnen und exportieren › Outlook-Datendatei öffnen."));
            if (selected.Any(i => i.Kind == ItemKind.Autocomplete))
                h.Todo.Add(L.T("Outlook starten und prüfen, ob die Autovervollständigung der E-Mail-Adressen da ist."));
            if (selected.Any(i => i.Kind == ItemKind.Chromium || i.Kind == ItemKind.Firefox))
                h.Todo.Add(L.T("Browser starten und die Lesezeichen prüfen. Fehlt etwas: HTML-Datei aus dem Ordner „Browser“ der Sicherung importieren."));
            if (selected.Any(i => i.Kind == ItemKind.NetDrives || i.Kind == ItemKind.Printers || i.Kind == ItemKind.Wallpaper || i.Id == "Schnellzugriff"))
                h.Todo.Add(L.T("Einmal ab- und wieder anmelden, dann Netzlaufwerke, Drucker und Hintergrund prüfen."));
            h.Todo.Add(L.T("Programme, Lizenzen, Anmeldungen und Zertifikate im neuen Profil prüfen."));
            h.Todo.Add(L.T("Ist alles da: die Sicherung löschen (sie enthält persönliche Daten)."));
            return h;
        }
    }
}
