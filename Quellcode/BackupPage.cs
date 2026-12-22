// Profil Pilot – Seite „Sichern“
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
    internal sealed class BackupPage : RunPage
    {
        private static readonly string Pending = L.T("wird ermittelt …");
        private readonly List<Item> _items = Catalog.Create();
        private readonly List<Control> _list;
        private readonly CardPanel _what;
        private readonly WrapLabel _oneDriveInfo, _extraInfo, _excludeInfo, _targetInfo;
        private readonly ModernButton _oneDriveOff, _addExtra, _removeExtra, _pick, _selectNone, _selectDefault;
        private readonly ModernTextBox _target, _exclude, _maxMb;
        private readonly HashSet<string> _deselected;
        private readonly System.Windows.Forms.Timer _infoTimer = new System.Windows.Forms.Timer { Interval = 400 };
        private readonly System.Windows.Forms.Timer _filterTimer = new System.Windows.Forms.Timer { Interval = 800 };
        private readonly Dictionary<string, bool?> _bitLocker = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        private CancellationTokenSource _measureCts;
        private Task _measureTask;
        private string _lastFolder;
        private bool _shown;

        public BackupPage(MainForm main, float scale) : base(main, scale, L.T("Sichern"))
        {
            _deselected = new HashSet<string>((main.Prefs.Deselected ?? "").Split(','), StringComparer.OrdinalIgnoreCase);

            // ---------- Angemeldeter Benutzer ----------
            var lUser = MakeLabel(L.T("Benutzer"), true);
            var vUser = MakeLabel(CurrentUser.Name, false);
            var lProfile = MakeLabel(L.T("Profilordner"), true);
            var vProfile = MakeLabel(CurrentUser.Profile, false);
            var lPc = MakeLabel(L.T("Rechner"), true);
            var vPc = MakeLabel(CurrentUser.Computer, false);
            var who = AddCard(L.T("Angemeldeter Benutzer"), (x, y, w) =>
            {
                y = PlaceRow(lUser, vUser, x, y, w, S(130));
                y = PlaceRow(lProfile, vProfile, x, y, w, S(130));
                return PlaceRow(lPc, vPc, x, y, w, S(130)) - 4;
            });
            who.Controls.AddRange(new Control[] { lUser, vUser, lProfile, vProfile, lPc, vPc });

            // ---------- Was wird gesichert ----------
            _oneDriveInfo = new WrapLabel
            {
                ForeColor = Ui.Text,
                Text = L.T("Einige Ordner liegen in OneDrive. Sie kommen im neuen Profil von selbst wieder, sobald sich der Benutzer dort mit demselben OneDrive-Konto anmeldet. Sichern würde sie nur doppelt kopieren.")
            };
            _oneDriveOff = new ModernButton(L.T("OneDrive-Ordner abwählen"), MenuHelper.Cloud, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
            _oneDriveOff.Click += (s, e) =>
            {
                foreach (var row in Rows.Where(x => x.Item.OneDrive)) row.Checked = false;
                UpdateOneDrive();
            };
            // Alle abwählen (z. B. um nur einen Ordner zu sichern) bzw. Standardauswahl (alles) wiederherstellen – wie Deploy Pilot
            _selectNone = new ModernButton(L.T("Alle abwählen"), MenuHelper.ClearSelection, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
            _selectNone.UpdateSize();
            _selectNone.Click += (s, e) => { foreach (var row in Rows) row.Checked = false; UpdateOneDrive(); };
            _selectDefault = new ModernButton(L.T("Standard"), MenuHelper.Undo, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
            _selectDefault.UpdateSize();
            _selectDefault.Click += (s, e) => { foreach (var row in Rows) row.Checked = true; UpdateOneDrive(); };
            _list = BuildRows(_items);
            foreach (var r in Rows) InitRow(r);
            _what = AddCard(L.T("Was wird gesichert"), (x, y, w) =>
            {
                // Knöpfe rechts neben der Überschrift, senkrecht mittig zur Titelzeile
                int by = S(24) - _selectNone.Height / 2;
                _selectNone.Location = new Point(x + w - _selectNone.Width, by);
                _selectDefault.Location = new Point(_selectNone.Left - S(8) - _selectDefault.Width, by);
                if (_oneDriveInfo.Visible)
                {
                    _oneDriveInfo.Location = new Point(x, y);
                    y += _oneDriveInfo.Fit(w) + S(8);
                    _oneDriveOff.Location = new Point(x, y);
                    y += _oneDriveOff.Height + S(12);
                }
                return PlaceRows(_list, x, y, w);
            });
            _what.Controls.Add(_selectNone);
            _what.Controls.Add(_selectDefault);
            _what.Controls.Add(_oneDriveInfo);
            _what.Controls.Add(_oneDriveOff);
            foreach (var c in _list) _what.Controls.Add(c);
            _oneDriveInfo.Visible = false;
            _oneDriveOff.Visible = false;

            // ---------- Weitere Ordner ----------
            _extraInfo = new WrapLabel
            {
                ForeColor = Ui.Muted,
                Text = L.T("Zusätzliche Ordner, z. B. C:\\Daten oder ein Ordner im Profil. Sie erscheinen oben unter „Weitere Ordner“. Liegt ein Ordner im Profil, landet er beim Wiederherstellen an der gleichen Stelle im neuen Profil.")
            };
            _addExtra = new ModernButton(L.T("Ordner hinzufügen …"), MenuHelper.Add, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
            _addExtra.Click += (s, e) => AddExtra();
            _removeExtra = new ModernButton(L.T("Ordner entfernen …"), MenuHelper.Delete, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
            _removeExtra.Click += (s, e) => ShowRemoveMenu();
            var extras = AddCard(L.T("Weitere Ordner"), (x, y, w) =>
            {
                _extraInfo.Location = new Point(x, y);
                y += _extraInfo.Fit(w) + S(12);
                _addExtra.Location = new Point(x, y);
                _removeExtra.Location = new Point(_addExtra.Right + S(10), y);
                return y + _addExtra.Height;
            });
            extras.Controls.AddRange(new Control[] { _extraInfo, _addExtra, _removeExtra });

            // ---------- Ausschlüsse ----------
            var lExclude = MakeLabel(L.T("Dateien"), true);
            var lMax = MakeLabel(L.T("Größer als (MB)"), true);
            _exclude = new ModernTextBox(k) { Text = main.Prefs.Exclude ?? "" };
            _maxMb = new ModernTextBox(k) { Text = main.Prefs.MaxFileMb > 0 ? main.Prefs.MaxFileMb.ToString() : "" };
            Tip.SetToolTip(_exclude.Box, L.T("Muster durch ; getrennt, z. B. *.iso; *.tmp; *.vhdx"));
            Tip.SetToolTip(_maxMb.Box, L.T("Dateien über dieser Größe nicht sichern; leer = keine Grenze"));
            _excludeInfo = new WrapLabel { ForeColor = Ui.Muted };
            _exclude.Box.TextChanged += (s, e) => { _filterTimer.Stop(); _filterTimer.Start(); };
            _maxMb.Box.TextChanged += (s, e) => { _filterTimer.Stop(); _filterTimer.Start(); };
            _filterTimer.Tick += (s, e) => { _filterTimer.Stop(); ApplyFilter(); };
            var excl = AddCard(L.T("Ausschlüsse (nur persönliche und weitere Ordner)"), (x, y, w) =>
            {
                int lw = S(130);
                lExclude.SetBounds(x, y, lw, S(32));
                _exclude.SetBounds(x + lw, y, w - lw, S(32));
                y += S(40);
                lMax.SetBounds(x, y, lw, S(32));
                _maxMb.SetBounds(x + lw, y, S(120), S(32));
                y += S(42);
                _excludeInfo.Location = new Point(x, y);
                return y + _excludeInfo.Fit(w);
            });
            excl.Controls.AddRange(new Control[] { lExclude, _exclude, lMax, _maxMb, _excludeInfo });
            UpdateExcludeInfo();

            // ---------- Ziel ----------
            _target = new ModernTextBox(k) { Text = main.Prefs.LastTarget ?? "" };
            _target.Box.TextChanged += (s, e) => { _infoTimer.Stop(); _infoTimer.Start(); };
            _pick = new ModernButton("", MenuHelper.Folder, false, k) { Margin = Padding.Empty, HeightUnits = 32 }; // Symbolknopf in Feldhöhe
            Tip.SetToolTip(_pick, L.T("Durchsuchen …"));
            _pick.UpdateSize();
            _pick.Click += (s, e) =>
            {
                string p = FolderPicker.Pick(FindForm(), L.T("Ordner für die Sicherung wählen"), _target.Text.Trim());
                if (!string.IsNullOrEmpty(p)) _target.Text = p;
            };
            _targetInfo = new WrapLabel { ForeColor = Ui.Muted };
            var whereCard = AddCard(L.T("Ziel"), (x, y, w) =>
            {
                _target.SetBounds(x, y, Math.Max(S(80), w - _pick.Width - S(8)), S(32));
                _pick.Location = new Point(x + w - _pick.Width, y);
                y += S(32) + S(10);
                _targetInfo.Location = new Point(x, y);
                return y + _targetInfo.Fit(w);
            });
            whereCard.Controls.AddRange(new Control[] { _target, _pick, _targetInfo });
            _infoTimer.Tick += (s, e) => { _infoTimer.Stop(); UpdateTargetInfo(); };

            // ---------- Ablauf und Knöpfe ----------
            var run = AddCard(L.T("Ablauf"), Run.Place);
            Run.AddTo(run);
            BuildBar(L.T("Sichern"), MenuHelper.Upload, L.T("Ordner öffnen"), MenuHelper.Folder);
            StartButton.Click += async (s, e) => await StartAsync();
            OpenButton.Click += (s, e) => { if (CurrentJob == null && !string.IsNullOrEmpty(_lastFolder)) Shell.OpenFolder(_lastFolder); };

            RebuildExtras();
        }

        private void InitRow(ItemRow r)
        {
            r.Checked = !_deselected.Contains(r.Item.Id);
            r.Detail = Pending;
            r.CheckedChanged += (s, e) => { _infoTimer.Stop(); _infoTimer.Start(); UpdateOneDrive(); };
        }

        // ================================================================== Weitere Ordner

        private List<string> ExtraPaths()
        {
            return (Main.Prefs.Extras ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim()).Where(p => p.Length > 0).Take(Catalog.MaxExtras).ToList();
        }

        /// <summary>„Weitere Ordner“ aus den Einstellungen neu aufbauen.</summary>
        private void RebuildExtras()
        {
            RemoveGroup(_list, Catalog.GroupExtra);
            _items.RemoveAll(i => i.Extra);
            var extras = new List<Item>();
            int n = 0;
            foreach (string p in ExtraPaths())
            {
                if (Catalog.CheckExtra(p, _items.Concat(extras).ToList()) != null) continue;
                extras.Add(Catalog.Extra(++n, p));
            }
            _items.AddRange(extras);
            int before = Rows.Count;
            AppendRows(_list, extras, _what);
            foreach (var r in Rows.Skip(before)) InitRow(r);
            _removeExtra.Enabled = extras.Count > 0;
            Arrange();
            if (_shown) RestartMeasure();
        }

        private void AddExtra()
        {
            if (Main.Busy) return;
            var paths = ExtraPaths();
            if (paths.Count >= Catalog.MaxExtras)
            {
                MessageBox.Show(FindForm(), L.F("Es lassen sich höchstens {0} weitere Ordner sichern.", Catalog.MaxExtras), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string p = FolderPicker.Pick(FindForm(), L.T("Weiteren Ordner zum Sichern wählen"), null);
            if (string.IsNullOrEmpty(p)) return;
            try { p = Path.GetFullPath(p).TrimEnd('\\'); }
            catch { return; }
            string error = Catalog.CheckExtra(p, _items);
            if (error != null)
            {
                MessageBox.Show(FindForm(), error, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            paths.Add(p);
            Main.Prefs.Extras = string.Join("|", paths);
            Main.SavePrefs();
            RebuildExtras();
        }

        private void ShowRemoveMenu()
        {
            var paths = ExtraPaths();
            if (paths.Count == 0 || Main.Busy) return;
            var b = new ModernMenuBuilder(this);
            var menu = b.CreateMenu();
            foreach (string p in paths)
            {
                string path = p;
                menu.Items.Add(b.Item(path, '\0', () =>
                {
                    var list = ExtraPaths();
                    list.RemoveAll(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase));
                    Main.Prefs.Extras = string.Join("|", list);
                    Main.SavePrefs();
                    RebuildExtras();
                }));
            }
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _removeExtra, new Point(0, _removeExtra.Height));
        }

        // ================================================================== Ausschlüsse

        private CopyFilter CurrentFilter()
        {
            int mb;
            if (!int.TryParse(_maxMb.Text.Trim(), out mb) || mb < 0) mb = 0;
            return CopyFilter.Parse(_exclude.Text, mb);
        }

        private void ApplyFilter()
        {
            int mb;
            string max = _maxMb.Text.Trim();
            if (max.Length > 0 && (!int.TryParse(max, out mb) || mb < 0)) { UpdateExcludeInfo(); return; }
            Main.Prefs.Exclude = _exclude.Text.Trim();
            Main.Prefs.MaxFileMb = max.Length == 0 ? 0 : int.Parse(max);
            Main.SavePrefs();
            UpdateExcludeInfo();
            if (_shown) RestartMeasure();
        }

        private void UpdateExcludeInfo()
        {
            int mb;
            string max = _maxMb.Text.Trim();
            if (max.Length > 0 && (!int.TryParse(max, out mb) || mb < 0))
            {
                _excludeInfo.Text = L.T("Bitte bei der Größe eine ganze Zahl in MB eintragen (oder leer lassen).");
                _excludeInfo.ForeColor = Ui.Red;
            }
            else
            {
                var f = CurrentFilter();
                _excludeInfo.Text = f.IsEmpty ? L.T("Keine Ausschlüsse. Beispiel: *.iso; *.tmp; *.vhdx") : L.F("Nicht gesichert werden: {0}.", f.Describe());
                _excludeInfo.ForeColor = Ui.Muted;
            }
            Arrange();
        }

        // ================================================================== Messen

        /// <summary>Größe der Einträge im Hintergrund ermitteln (nach dem Anzeigen des Fensters).</summary>
        public void StartMeasure()
        {
            _shown = true;
            RestartMeasure();
        }

        private async void RestartMeasure()
        {
            await StopMeasureAsync();
            if (IsDisposed || Main.Busy) return;
            _measureCts = new CancellationTokenSource();
            var token = _measureCts.Token;
            var rows = Rows.ToList();
            var filter = CurrentFilter();
            var personal = _items.Where(i => i.Kind == ItemKind.Folder && !i.Extra && !string.IsNullOrEmpty(i.Source)).Select(i => i.Source).ToList();
            foreach (var r in rows) r.Detail = Pending;
            _measureTask = Task.Run(() =>
            {
                foreach (var row in rows)
                {
                    if (token.IsCancellationRequested) return;
                    var it = row.Item;
                    try { Catalog.Measure(it, token, filter, personal); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception ex) { it.Exists = false; it.Detail = L.F("nicht lesbar: {0}", Msg.Of(ex)); }
                    var r = row;
                    try { BeginInvoke(new Action(() => ShowMeasure(r))); }
                    catch { return; }
                }
            });
        }

        private async Task StopMeasureAsync()
        {
            var task = _measureTask;
            if (task == null) return;
            if (_measureCts != null) _measureCts.Cancel();
            try { await task; }
            catch { }
            if (_measureTask == task) _measureTask = null;
        }

        /// <summary>Screenshots: erfundene Messwerte statt das Profil zu lesen.</summary>
        public void DemoFill()
        {
            var demo = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "Desktop", new object[] { 37, 412L << 20, null } },
                { "Dokumente", new object[] { 1284, 3170L << 20, null } },
                { "Downloads", new object[] { 512, 6830L << 20, null } },
                { "Bilder", new object[] { 2310, 9420L << 20, null } },
                { "Musik", new object[] { 0, 0L, L.T("leer") } },
                { "Videos", new object[] { 14, 2250L << 20, null } },
                { "Chrome", new object[] { 1, 96L << 10, "212 Lesezeichen" } },
                { "Edge", new object[] { 1, 41L << 10, "58 Lesezeichen" } },
                { "Firefox", new object[] { 0, 0L, L.T("nicht installiert") } },
                { "Signaturen", new object[] { 6, 182L << 10, null } },
                { "Vorlagen", new object[] { 2, 64L << 10, null } },
                { "Woerterbuecher", new object[] { 1, 4L << 10, null } },
                { "Outlook", new object[] { 1, 1840L << 20, "1 Datei · 1,8 GB" } },
                { "Autovervollstaendigung", new object[] { 1, 312L << 10, null } },
                { "Netzlaufwerke", new object[] { 2, 0L, @"H: \\fileserver\home$\mmuster, P: \\fileserver\projekte" } },
                { "Drucker", new object[] { 1, 0L, @"\\printserver\Buero-Farbe" } },
                { "Hintergrund", new object[] { 1, 2200L << 10, "img0.jpg" } },
                { "Kurznotizen", new object[] { 2, 88L << 10, null } },
                { "Schnellzugriff", new object[] { 1, 9L << 10, null } }
            };
            foreach (var r in Rows)
            {
                var it = r.Item;
                object[] v;
                it.OneDrive = false;
                if (!demo.TryGetValue(it.Id, out v)) { it.Exists = false; it.Detail = L.T("nicht vorhanden"); }
                else
                {
                    it.Files = (int)v[0];
                    it.Bytes = (long)v[1];
                    it.Exists = it.Files > 0;
                    it.Detail = (string)v[2] ?? (it.Kind == ItemKind.Folder ? Paths.Size(it.Bytes) + " · " + Paths.Count(it.Files, "Datei", "Dateien") : Paths.Size(it.Bytes));
                }
                ShowMeasure(r);
            }
            _target.Text = @"E:\Umzug";
            _infoTimer.Stop();
            _targetInfo.Text = L.F("Darin wird der Ordner „{0}“ angelegt.", "mmuster " + DateTime.Now.ToString("yyyy-MM-dd HHmm")) + L.F("\r\nBenötigt: ca. {0}", "23,6 GB") + L.F(" · frei: {0}", "412 GB");
            _targetInfo.ForeColor = Ui.Muted;
            Arrange();
        }

        public void Shutdown()
        {
            if (_measureCts != null) _measureCts.Cancel();
        }

        private void ShowMeasure(ItemRow r)
        {
            if (r.IsDisposed) return;
            r.Available = r.Item.Exists;
            r.Detail = r.Item.Detail;
            string tip = r.Item.Name + (string.IsNullOrEmpty(r.Item.Source) ? "" : "\r\n" + r.Item.Source) + "\r\n" + r.Item.Detail;
            if (r.Item.Kind == ItemKind.Pst && r.Item.PstFiles.Count > 0) tip += "\r\n\r\n" + string.Join("\r\n", r.Item.PstFiles.Take(20));
            if (r.Item.Kind == ItemKind.Wallpaper)
            {
                // ganzer Pfad des Bilds (in der Zeile steht nur der Dateiname)
                string file = Wallpaper.Current();
                if (file != null) tip += "\r\n" + file;
            }
            Tip.SetToolTip(r, tip);
            UpdateOneDrive();
            _infoTimer.Stop();
            _infoTimer.Start();
        }

        private void UpdateOneDrive()
        {
            bool show = Rows.Any(r => r.Item.OneDrive && r.Checked);
            if (_oneDriveInfo.Visible == show) return;
            _oneDriveInfo.Visible = show;
            _oneDriveOff.Visible = show;
            Arrange();
        }

        private void UpdateTargetInfo()
        {
            string t = _target.Text.Trim();
            bool pending = Rows.Any(r => r.Detail == Pending && r.Checked);
            long need = Rows.Where(r => r.Checked).Sum(r => r.Item.Bytes);
            Color color = Ui.Muted;
            string text;
            if (t.Length == 0) text = L.T("Bitte einen Ordner wählen, z. B. auf einem USB-Datenträger, einer zweiten Partition oder einem Netzlaufwerk.");
            else
            {
                text = L.F("Darin wird der Ordner „{0}“ angelegt.", Paths.SafeName(CurrentUser.Login) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmm"));
                long free = -1;
                bool local = false;
                // Netzwerkpfade nicht bei jeder Eingabe abfragen (kann hängen); geprüft wird beim Start
                try { local = Path.IsPathRooted(t) && !Paths.IsNetwork(t); if (local) free = Paths.FreeSpace(t); } catch { }
                text += (pending ? L.T("\r\nBenötigt: wird ermittelt") : L.F("\r\nBenötigt: ca. {0}", Paths.Size(need))) + (free >= 0 ? L.F(" · frei: {0}", Paths.Size(free)) : "");
                if (!pending && free >= 0 && need > free) color = Ui.Red;
                if (local)
                {
                    string hint = BitLockerHint(t);
                    if (hint != null) text += "\r\n" + L.F("Hinweis: {0}", hint);
                }
            }
            _targetInfo.Text = text;
            _targetInfo.ForeColor = color;
            Arrange();
        }

        /// <summary>Hinweis, wenn die Sicherung auf einem unverschlüsselten Laufwerk (außer dem Systemlaufwerk) landet.</summary>
        private string BitLockerHint(string path)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(path));
                string system = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
                if (string.IsNullOrEmpty(root) || string.Equals(root, system, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(root)) return null;
                bool? state;
                if (!_bitLocker.TryGetValue(root, out state)) _bitLocker[root] = state = Paths.BitLocker(root);
                var type = new DriveInfo(root).DriveType;
                if (state == false || (state == null && type == DriveType.Removable))
                    return L.F("{0} ist nicht mit BitLocker verschlüsselt. Geht der Datenträger verloren, sind die Daten lesbar – am besten vorher BitLocker To Go einschalten (Rechtsklick auf das Laufwerk im Explorer).", root.TrimEnd('\\'));
            }
            catch { }
            return null;
        }

        // ================================================================== Sichern

        protected override void SetRunning(bool on)
        {
            base.SetRunning(on);
            foreach (var c in new Control[] { _target, _pick, _exclude, _maxMb, _addExtra, _removeExtra, _oneDriveOff, _selectNone, _selectDefault }) c.Enabled = !on;
            if (!on) _removeExtra.Enabled = ExtraPaths().Count > 0;
        }

        private bool _starting; // Prüfungen vor dem Start laufen: kein zweiter Start

        private async Task StartAsync()
        {
            if (_starting) return;
            _starting = true;
            try { await StartCoreAsync(); }
            finally { _starting = false; }
        }

        /// <summary>
        /// Sperrt ein laufendes Outlook etwas von der Auswahl? Ja bei Outlook-Datendateien und Autovervollständigung, bei Ordnern
        /// nur, wenn wirklich eine .pst darin liegt. Dauert die Suche länger als 5 Sekunden (z. B. im Netzwerk), im Zweifel ja.
        /// </summary>
        private async Task<bool> UsesOutlookAsync(List<Item> selected)
        {
            if (selected.Any(i => i.Kind == ItemKind.Pst || i.Kind == ItemKind.Autocomplete)) return true;
            var folders = selected.Where(i => i.Kind == ItemKind.Folder && !string.IsNullOrEmpty(i.Source)).ToList();
            if (folders.Count == 0) return false;
            var filter = CurrentFilter();
            var cts = new CancellationTokenSource(); // nicht freigeben: Die Suche kann nach der Wartezeit noch kurz laufen
            var search = Task.Run(() =>
            {
                try { return folders.Any(i => Copier.Contains(i.Source, ".pst", i.Nested, cts.Token, filter)); }
                catch (OperationCanceledException) { return true; }
            });
            UseWaitCursor = true;
            try
            {
                if (await Task.WhenAny(search, Task.Delay(5000)) == search) return await search;
                cts.Cancel();
                return true;
            }
            finally { UseWaitCursor = false; }
        }

        private async Task StartCoreAsync()
        {
            if (Main.Busy) return;
            var form = FindForm();
            var selected = Rows.Where(r => r.Checked).Select(r => r.Item).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(form, L.T("Bitte mindestens einen Eintrag zum Sichern wählen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string max = _maxMb.Text.Trim();
            int mbCheck;
            if (max.Length > 0 && (!int.TryParse(max, out mbCheck) || mbCheck < 0))
            {
                MessageBox.Show(form, L.T("Bitte bei den Ausschlüssen eine ganze Zahl in MB eintragen (oder das Feld leer lassen)."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string target = _target.Text.Trim();
            if (target.Length == 0)
            {
                string p = FolderPicker.Pick(form, L.T("Ordner für die Sicherung wählen"), null);
                if (string.IsNullOrEmpty(p)) return;
                _target.Text = target = p;
            }
            try
            {
                if (!Path.IsPathRooted(target)) throw new ArgumentException();
                target = Path.GetFullPath(target);
            }
            catch
            {
                MessageBox.Show(form, L.T("Der Zielordner ist ungültig. Bitte einen vollständigen Pfad angeben oder „Durchsuchen …“ benutzen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Directory.Exists(target))
            {
                if (MessageBox.Show(form, L.F("Den Ordner „{0}“ gibt es noch nicht.\r\n\r\nJetzt anlegen?", target), Ui.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                try { Directory.CreateDirectory(target); }
                catch (Exception ex)
                {
                    MessageBox.Show(form, L.F("Der Ordner konnte nicht angelegt werden.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }
            foreach (var it in selected.Where(i => i.Kind == ItemKind.Folder && !string.IsNullOrEmpty(i.Source)))
                if (Paths.IsInside(target, it.Source))
                {
                    MessageBox.Show(form, L.F("Der Zielordner liegt in „{0}“, der selbst gesichert wird. Bitte einen anderen Ordner wählen.", it.Name),
                        Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            // Schutzstatus vor dem Start: Die Sicherung selbst ist nicht verschlüsselt
            string unprotected = Paths.IsNetwork(target)
                ? L.T("Die Sicherung landet im Netzwerk. Wer auf die Freigabe zugreifen kann, kann die Daten lesen.")
                : BitLockerHint(target);
            if (unprotected != null && selected.Any(i => i.Kind == ItemKind.Pst || i.Kind == ItemKind.Files || i.Kind == ItemKind.Folder) &&
                MessageBox.Show(form, L.F("{0}\r\n\r\nProfil Pilot verschlüsselt die Sicherung nicht selbst (persönliche Dateien, Outlook-Datendateien, Kurznotizen). Nach dem Wiederherstellen die Sicherung löschen.\r\n\r\nTrotzdem sichern?", unprotected),
                    Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            long need = selected.Sum(i => i.Bytes), free = Paths.FreeSpace(target);
            if (free >= 0 && need > free && MessageBox.Show(form, L.F("Im Ziel sind nur {0} frei, gebraucht werden ca. {1}.\r\n\r\nTrotzdem beginnen?", Paths.Size(free), Paths.Size(need)),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (Browsers.Running("outlook") && await UsesOutlookAsync(selected) &&
                !AskClose("outlook", "Outlook", L.T("Outlook-Dateien (z. B. Datendateien .pst) lassen sich so nicht vollständig sichern."))) return;
            if (Main.Busy || IsDisposed) return; // während der Suche kann z. B. ein Update begonnen haben
            var ff = selected.FirstOrDefault(i => i.Kind == ItemKind.Firefox);
            if (ff != null && !AskClose(ff.Process, "Firefox", L.T("Die Lesezeichen sind erst nach dem Beenden vollständig gespeichert."))) return;
            foreach (var f in selected.Where(i => i.Kind == ItemKind.Files && !string.IsNullOrEmpty(i.Process)))
                if (!AskClose(f.Process, f.Name, L.T("Die Daten sind erst nach dem Schließen vollständig gespeichert."))) return;

            Main.Prefs.LastTarget = target;
            Main.Prefs.Deselected = string.Join(",", Rows.Where(r => !r.Wanted).Select(r => r.Item.Id));
            Main.SavePrefs();

            await StopMeasureAsync();
            var filter = CurrentFilter();
            var job = new Job();
            if (!Main.TryStartJob(job)) return; // Update bestätigt: kein neuer Vorgang mehr
            CurrentJob = job;
            SetRunning(true);
            Run.Start(job);
            var watch = Stopwatch.StartNew();
            string result;
            Color color;
            bool full = false;
            try
            {
                await Task.Run(() => Engine.Backup(selected, target, job, filter));
                result = Result(job, "Fertig: {0} ({1}) gesichert.", out color);
                full = true;
            }
            catch (OperationCanceledException)
            {
                job.Log(Msg.Both("Abgebrochen."));
                result = L.T("Abgebrochen – die Sicherung ist unvollständig.");
                color = Ui.Red;
            }
            catch (Exception ex)
            {
                job.Error(Msg.Of(ex));
                result = L.F("Sicherung fehlgeschlagen: {0}", ex.Message);
                color = Ui.Red;
            }
            watch.Stop();
            Engine.SaveLog(job, Engine.BackupLog);
            LastReport = Report.Save(job, BuildReport(job, filter, result, full && job.Errors == 0, watch.Elapsed), "Umzugsbericht Sichern.html");
            Run.Stop(result, color, full);
            _lastFolder = job.Folder;
            CurrentJob = null;
            SetRunning(false);
            OpenButton.Visible = !string.IsNullOrEmpty(_lastFolder);
            ReportButton.Visible = !string.IsNullOrEmpty(LastReport);
            foreach (var r in Rows) ShowMeasure(r);
            Arrange();
            Main.SetJob(null);
        }

        private ReportHead BuildReport(Job job, CopyFilter filter, string result, bool ok, TimeSpan time)
        {
            var h = new ReportHead { Title = L.T("Umzugsbericht – Sichern"), Result = result, Ok = ok };
            h.Add(L.T("Benutzer"), CurrentUser.Name);
            h.Add(L.T("Rechner"), Environment.MachineName);
            h.Add(L.T("Profilordner"), CurrentUser.Profile);
            h.Add(L.T("Sicherung"), job.Folder);
            h.Add(L.T("Dauer"), Duration(time));
            if (filter != null && !filter.IsEmpty) h.Add(L.T("Ausgeschlossen"), filter.Describe());
            var skippedOneDrive = Rows.Where(r => r.Item.OneDrive && !r.Checked).Select(r => r.Item.Name).ToList();
            if (skippedOneDrive.Count > 0) h.Add(L.T("Über OneDrive"), string.Join(", ", skippedOneDrive));
            h.Todo.Add(L.T("Passwörter aus den Browsern exportieren (Seite „Vor dem Umzug“), falls noch nicht geschehen."));
            h.Todo.Add(L.T("PC in die neue Domäne aufnehmen und mit dem neuen Konto anmelden."));
            h.Todo.Add(L.T("Profil Pilot starten und „Wiederherstellen“ ausführen – möglichst bevor Office und die Browser zum ersten Mal laufen."));
            if (skippedOneDrive.Count > 0) h.Todo.Add(L.F("Im neuen Profil bei OneDrive anmelden: {0} kommen darüber wieder.", string.Join(", ", skippedOneDrive)));
            h.Todo.Add(L.T("Die Sicherung erst löschen, wenn im neuen Profil alles geprüft ist."));
            return h;
        }

        public static string Duration(TimeSpan t)
        {
            if (t.TotalMinutes < 1) return L.F("{0} Sekunden", Math.Max(1, (int)t.TotalSeconds));
            if (t.TotalHours < 1) return L.F("{0} Minuten {1} Sekunden", (int)t.TotalMinutes, t.Seconds);
            return L.F("{0} Stunden {1} Minuten", (int)t.TotalHours, t.Minutes);
        }
    }
}
