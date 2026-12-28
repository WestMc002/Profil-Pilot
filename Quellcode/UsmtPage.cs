// Profil Pilot – Seite „Komplettes Profil (USMT)“
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;

namespace ProfilPilot
{
    /// <summary>
    /// Komplettes Profil mit dem User State Migration Tool von Microsoft: im alten Konto sichern (ScanState), im neuen
    /// Konto wiederherstellen (LoadState mit /mu), danach den Speicher löschen (UsmtUtils /rd). USMT braucht
    /// Administratorrechte und wird nicht mitgeliefert (Ordner „USMT“ neben Profil Pilot).
    /// </summary>
    internal sealed class UsmtPage : Page
    {
        private readonly MainForm _main;
        private readonly ModernToolTip _tip = new ModernToolTip();
        private readonly bool _elevated = Usmt.IsElevated;
        private readonly bool _server = Usmt.IsServer; // USMT läuft nicht auf Windows Server (ab 1.41): Sichern, Umfang und Wiederherstellen gesperrt
        private string _tools;
        private readonly WrapLabel _toolInfo, _adminInfo, _scanInfo, _loadInfo, _cleanInfo;
        private readonly ModernButton _toLocal, _install;
        private readonly LinkLabel _license;
        private readonly ModernButton _toolRefresh, _elevate, _profileSelect, _scanPick, _scope, _scanStart, _loadPick, _check, _loadStart, _clean, _cancel, _openLog;
        private readonly ModernTextBox _scanStore, _loadStore, _oldAccount, _newAccount, _password, _password2, _loadPassword;
        private readonly ModernCheck _hardlink, _encrypt, _otherDrives;
        private readonly Label _lPassword, _lPassword2, _lLoadPassword;
        private XmlDocument _config;
        private bool _storeEncrypted;
        private readonly RunView _run;
        private readonly ModernButton _openUsmtLogs;
        /// <summary>Ordner mit den Protokollen von USMT aus dem letzten Lauf (geschützt, unter %ProgramData%).</summary>
        private volatile string _usmtLogs;
        private readonly System.Windows.Forms.Timer _loadTimer = new System.Windows.Forms.Timer { Interval = 600 };
        private List<LocalProfile> _profiles = new List<LocalProfile>();
        private LocalProfile _selected;
        private Job _job;
        private string _lastLog;
        private string _preselect;
        private bool _profilesLoaded;

        /// <summary>Verschlüsselung der USMT-Sicherung (ScanState /encrypt, LoadState /decrypt).</summary>
        private const string Algorithm = "AES_256";

        public UsmtPage(MainForm main, float scale, string preselectSid) : base(scale, L.T("Komplettes Profil (USMT)"))
        {
            _main = main;

            // ---------- Windows Server ----------
            if (_server)
            {
                // auffälliger Hinweis (ab 1.42) mit Weg zur normalen Sicherung; die USMT-Schritte sind darunter ausgeblendet
                bool blocked = main.ElevatedMode;
                var serverInfo = new WrapLabel
                {
                    Text = blocked
                        ? L.T("Sichern und Wiederherstellen mit USMT sind hier nicht möglich. Profil Pilot läuft gerade mit Administratorrechten: Bitte beenden und normal starten, dann gehen die Seiten „Sichern“ und „Wiederherstellen“.")
                        : L.T("Sichern und Wiederherstellen mit USMT sind hier nicht möglich. Bitte stattdessen die Seiten „Sichern“ und „Wiederherstellen“ verwenden.")
                };
                var toBackup = Button(L.T("Zur normalen Sicherung"), MenuHelper.Upload, true);
                toBackup.Visible = !blocked;
                toBackup.Click += (s, e) => _main.ShowBackup();
                var server = AddCard(L.T("USMT läuft nicht auf Windows Server"), (x, y, w) =>
                {
                    serverInfo.Location = new Point(x, y);
                    y += serverInfo.Fit(w);
                    if (blocked) return y;
                    y += S(12);
                    toBackup.Location = new Point(x, y);
                    return y + toBackup.Height;
                });
                server.Notice = true;
                server.TitleSize = 11.5f;
                server.Controls.Add(serverInfo);
                server.Controls.Add(toBackup);
            }

            // ---------- USMT ----------
            _toolInfo = new WrapLabel();
            _toolRefresh = Button(L.T("Erneut suchen"), MenuHelper.Refresh, false);
            _toolRefresh.Click += (s, e) => FindTools();
            _toLocal = Button(L.T("Neben Profil Pilot speichern"), MenuHelper.Save, false);
            _tip.SetToolTip(_toLocal, L.T("USMT aus dem installierten Windows ADK in den Ordner „USMT“ neben Profil Pilot kopieren (z. B. auf den USB-Stick)"));
            _toLocal.Click += async (s, e) => await CopyToLocalAsync();
            _install = Button(L.T("USMT von Microsoft installieren"), MenuHelper.Download, false);
            _tip.SetToolTip(_install, L.T("Den Installer des Windows ADK bei Microsoft laden und daraus nur USMT installieren (braucht Internet und Administratorrechte)"));
            _install.Click += async (s, e) => await InstallAsync();
            _license = new LinkLabel
            {
                Text = L.T("Windows ADK: Download-Seite und Lizenzbedingungen von Microsoft"),
                AutoSize = true,
                BackColor = Ui.Card,
                LinkColor = Ui.AccentText,
                ActiveLinkColor = Ui.AccentText,
                VisitedLinkColor = Ui.AccentText,
                LinkBehavior = LinkBehavior.HoverUnderline
            };
            _license.LinkClicked += (s, e) => Shell.OpenUrl(Usmt.AdkPage);
            var tools = AddCard(L.T("USMT (User State Migration Tool von Microsoft)"), (x, y, w) =>
            {
                _toolInfo.Location = new Point(x, y);
                y += _toolInfo.Fit(w) + S(12);
                int bx = x;
                foreach (var b in new[] { _toolRefresh, _toLocal, _install })
                {
                    if (!b.Visible) continue;
                    if (bx > x && bx + b.Width > x + w) { bx = x; y += b.Height + S(8); }
                    b.Location = new Point(bx, y);
                    bx += b.Width + S(10);
                }
                y += _toolRefresh.Height + S(10);
                _license.Location = new Point(x - S(1), y);
                return y + _license.PreferredHeight;
            });
            tools.Controls.AddRange(new Control[] { _toolInfo, _toolRefresh, _toLocal, _install, _license });

            // ---------- Administratorrechte ----------
            _adminInfo = new WrapLabel
            {
                Text = _elevated
                    ? L.F("Profil Pilot läuft mit Administratorrechten als {0}.", CurrentUser.Name)
                    : L.T("USMT braucht Administratorrechte. Profil Pilot startet dafür neu; Windows fragt nach der Zustimmung bzw. nach einem Administratorkonto.")
            };
            _elevate = Button(L.T("Als Administrator neu starten"), MenuHelper.Shield, true);
            _elevate.Visible = !_elevated && !_server;
            _elevate.Click += (s, e) => _main.RestartElevated(_selected != null ? _selected.Sid : CurrentUser.Sid);
            var admin = AddCard(L.T("Administratorrechte"), (x, y, w) =>
            {
                _adminInfo.Location = new Point(x, y);
                y += _adminInfo.Fit(w);
                if (!_elevate.Visible) return y;
                y += S(12);
                _elevate.Location = new Point(x, y);
                return y + _elevate.Height;
            });
            admin.Controls.Add(_adminInfo);
            admin.Controls.Add(_elevate);
            admin.Visible = !_server;

            // ---------- 1. Sichern ----------
            var lProfile = MakeLabel(L.T("Profil"), true);
            var lScanStore = MakeLabel(L.T("Speicherort"), true);
            _profileSelect = new ModernButton(L.T("Profil wählen …"), '\0', false, k) { DropDown = true, Margin = Padding.Empty, HeightUnits = 32 };
            _profileSelect.UpdateSize();
            _profileSelect.Click += (s, e) => ShowProfileMenu();
            _scanStore = new ModernTextBox(k);
            _scanStore.Box.TextChanged += (s, e) => UpdateScanInfo();
            _scanPick = PickButton(_scanStore, L.T("Speicherort für die USMT-Sicherung wählen"));
            _hardlink = new ModernCheck(L.T("Hardlinks verwenden (schnell, braucht kaum Platz; nur auf demselben Laufwerk wie das Profil)"), k) { BackColor = Ui.Card, Checked = false }; // Standard aus (Kopie im Speicher)
            _hardlink.CheckedChanged += (s, e) => { UpdateEncryption(); UpdateScanInfo(); };
            _otherDrives = new ModernCheck(L.T("Andere Laufwerke einbeziehen (D:, E: …; sonst nur das Profil und das Systemlaufwerk)"), k) { BackColor = Ui.Card, Checked = false };
            _otherDrives.CheckedChanged += (s, e) => UpdateScanInfo();
            _tip.SetToolTip(_otherDrives, L.T("Die Regeln von Microsoft (MigDocs.xml) suchen auf allen lokalen Laufwerken nach Benutzerdaten – auch in Spiele- und Datenlaufwerken. Ausgeschaltet schließt Profil Pilot alle anderen lokalen Laufwerke aus."));
            _encrypt = new ModernCheck(L.T("Sicherung mit Kennwort verschlüsseln (AES-256; z. B. für eine externe Festplatte)"), k) { BackColor = Ui.Card };
            _encrypt.CheckedChanged += (s, e) => { UpdateEncryption(); UpdateScanInfo(); };
            _lPassword = MakeLabel(L.T("Kennwort"), true);
            _lPassword2 = MakeLabel(L.T("Wiederholen", "Kennwort"), true);
            _password = new ModernTextBox(k) { Password = true };
            _password2 = new ModernTextBox(k) { Password = true };
            _tip.SetToolTip(_password.Box, L.T("8 bis 256 Zeichen: Buchstaben (ohne Umlaute), Ziffern und Sonderzeichen, keine Leerzeichen und keine Anführungszeichen"));
            _scope = Button(L.T("Umfang festlegen …"), MenuHelper.Settings, false);
            _tip.SetToolTip(_scope, L.T("USMT ermittelt, welche Programme und Windows-Einstellungen es auf diesem PC übertragen kann; einzelne Bereiche lassen sich abwählen"));
            _scope.Click += async (s, e) => await ScopeAsync();
            _scanInfo = new WrapLabel { ForeColor = Ui.Muted };
            _scanStart = Button(L.T("Profil sichern"), MenuHelper.Upload, true);
            _scanStart.Click += async (s, e) =>
            {
                if (_main.Busy) return;
                try { await ScanAsync(); }
                finally { RemoveEmptyStore(); }
            };
            var scan = AddCard(L.T("1. Profil sichern (im alten Konto bzw. in der alten Domäne)"), (x, y, w) =>
            {
                int lw = S(120);
                lProfile.SetBounds(x, y, lw, S(32));
                _profileSelect.SetBounds(x + lw, y, w - lw, S(32));
                y += S(40);
                lScanStore.SetBounds(x, y, lw, S(32));
                _scanStore.SetBounds(x + lw, y, w - lw - _scanPick.Width - S(8), S(32));
                _scanPick.Location = new Point(x + w - _scanPick.Width, y);
                y += S(40);
                _hardlink.SetBounds(x - S(2), y, w + S(2), S(32));
                y += S(36);
                _otherDrives.SetBounds(x - S(2), y, w + S(2), S(32));
                y += S(36);
                _encrypt.SetBounds(x - S(2), y, w + S(2), S(32));
                y += S(38);
                if (_password.Visible)
                {
                    int pw = Math.Min(S(320), w - lw);
                    _lPassword.SetBounds(x, y, lw, S(32));
                    _password.SetBounds(x + lw, y, pw, S(32));
                    y += S(40);
                    _lPassword2.SetBounds(x, y, lw, S(32));
                    _password2.SetBounds(x + lw, y, pw, S(32));
                    y += S(40);
                }
                _scanInfo.Location = new Point(x, y);
                y += _scanInfo.Fit(w) + S(12);
                _scanStart.Location = new Point(x, y);
                _scope.Location = new Point(_scanStart.Right + S(10), y);
                return y + _scanStart.Height;
            });
            scan.Controls.AddRange(new Control[] { lProfile, _profileSelect, lScanStore, _scanStore, _scanPick, _hardlink, _otherDrives, _encrypt, _lPassword, _password,
                _lPassword2, _password2, _scanInfo, _scanStart, _scope });
            scan.Visible = !_server;

            // ---------- 2. Wiederherstellen ----------
            var lLoadStore = MakeLabel(L.T("Speicherort"), true);
            var lOld = MakeLabel(L.T("Altes Konto"), true);
            var lNew = MakeLabel(L.T("Neues Konto"), true);
            _loadStore = new ModernTextBox(k);
            _loadStore.Box.TextChanged += (s, e) => { _loadTimer.Stop(); _loadTimer.Start(); };
            _loadTimer.Tick += (s, e) => { _loadTimer.Stop(); ReadStore(); };
            _loadPick = PickButton(_loadStore, L.T("USMT-Sicherung wählen (Ordner mit „USMT“)"));
            _oldAccount = new ModernTextBox(k);
            _newAccount = new ModernTextBox(k);
            _tip.SetToolTip(_newAccount.Box, L.T("Konto in der neuen Domäne, z. B. NEUEDOMAENE\\mmuster"));
            _lLoadPassword = MakeLabel(L.T("Kennwort"), true);
            _loadPassword = new ModernTextBox(k) { Password = true };
            _tip.SetToolTip(_loadPassword.Box, L.T("Kennwort, mit dem die Sicherung verschlüsselt wurde"));
            _loadInfo = new WrapLabel { ForeColor = Ui.Muted };
            _check = Button(L.T("Konto prüfen"), MenuHelper.Search, false);
            _check.HeightUnits = 32; // neben dem Eingabefeld
            _check.Click += (s, e) => CheckAccount(true);
            _loadStart = Button(L.T("Profil wiederherstellen"), MenuHelper.Download, true);
            _loadStart.Click += async (s, e) => await LoadAsync();
            var load = AddCard(L.T("2. Profil wiederherstellen (in der neuen Domäne, bevor sich das neue Konto anmeldet)"), (x, y, w) =>
            {
                int lw = S(120);
                lLoadStore.SetBounds(x, y, lw, S(32));
                _loadStore.SetBounds(x + lw, y, w - lw - _loadPick.Width - S(8), S(32));
                _loadPick.Location = new Point(x + w - _loadPick.Width, y);
                y += S(40);
                lOld.SetBounds(x, y, lw, S(32));
                _oldAccount.SetBounds(x + lw, y, w - lw, S(32));
                y += S(40);
                lNew.SetBounds(x, y, lw, S(32));
                _newAccount.SetBounds(x + lw, y, w - lw - _check.Width - S(8), S(32));
                _check.Location = new Point(x + w - _check.Width, y);
                y += S(42);
                if (_loadPassword.Visible)
                {
                    _lLoadPassword.SetBounds(x, y, lw, S(32));
                    _loadPassword.SetBounds(x + lw, y, Math.Min(S(320), w - lw), S(32));
                    y += S(42);
                }
                _loadInfo.Location = new Point(x, y);
                y += _loadInfo.Fit(w) + S(12);
                _loadStart.Location = new Point(x, y);
                return y + _loadStart.Height;
            });
            load.Controls.AddRange(new Control[] { lLoadStore, _loadStore, _loadPick, lOld, _oldAccount, lNew, _newAccount, _check, _lLoadPassword, _loadPassword, _loadInfo, _loadStart });
            load.Visible = !_server;

            // ---------- 3. Aufräumen ----------
            _cleanInfo = new WrapLabel
            {
                ForeColor = Ui.Muted,
                Text = L.T("Erst, wenn sich das neue Konto angemeldet hat und alles da ist: Speicher (Ordner aus Schritt 2) löschen. Bei Hardlinks bleiben die Dateien im Profil erhalten; nur der Speicher verschwindet.")
            };
            _clean = Button(L.T("Speicher löschen"), MenuHelper.Delete, false);
            _clean.Click += async (s, e) => await CleanAsync();
            var clean = AddCard(L.T("3. Aufräumen"), (x, y, w) =>
            {
                _cleanInfo.Location = new Point(x, y);
                y += _cleanInfo.Fit(w) + S(12);
                _clean.Location = new Point(x, y);
                return y + _clean.Height;
            });
            clean.Controls.Add(_cleanInfo);
            clean.Controls.Add(_clean);
            clean.Visible = !_server;

            // ---------- Ablauf ----------
            _run = new RunView(k);
            _cancel = Button(L.T("Abbrechen"), '\0', false); // „Abbrechen“ ohne Symbol (ab 1.36)
            _cancel.Enabled = false;
            _cancel.Click += (s, e) =>
            {
                if (_job == null) return;
                if (MessageBox.Show(FindForm(), L.T("USMT jetzt beenden?\r\n\r\nDie Sicherung bzw. das neue Profil ist dann unvollständig."), Ui.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                _job.Cts.Cancel();
                _cancel.Enabled = false;
                _run.SetStatus(L.T("Wird abgebrochen …"), Ui.Muted);
            };
            _openLog = Button(L.T("Protokoll öffnen"), MenuHelper.Document, false);
            _openLog.Visible = false;
            _openLog.Click += (s, e) => { Ui.OpenFile(_lastLog); };
            _openUsmtLogs = Button(L.T("USMT-Protokolle"), MenuHelper.Folder, false);
            _openUsmtLogs.Visible = false;
            _tip.SetToolTip(_openUsmtLogs, L.T("Protokolle von ScanState, LoadState und UsmtUtils (nur für Administratoren beschreibbar, unter %ProgramData%)"));
            _openUsmtLogs.Click += (s, e) => ShowUsmtLogs();
            var run = AddCard(L.T("Ablauf"), (x, y, w) =>
            {
                y = _run.Place(x, y, w) + S(12);
                _cancel.Location = new Point(x, y);
                _openLog.Location = new Point(_cancel.Right + S(10), y);
                _openUsmtLogs.Location = new Point((_openLog.Visible ? _openLog.Right : _cancel.Right) + S(10), y);
                return y + _cancel.Height;
            });
            _run.AddTo(run);
            run.Controls.Add(_cancel);
            run.Controls.Add(_openLog);
            run.Controls.Add(_openUsmtLogs);

            // ---------- Startwerte ----------
            // Profile erst beim ersten Anzeigen lesen: Konten der alten Domäne aufzulösen kann dauern
            _preselect = Usmt.ValidSid(preselectSid) ? preselectSid : CurrentUser.Sid;
            SelectProfile(null);
            string defaultStore = Path.Combine(Path.GetPathRoot(CurrentUser.Profile), "USMT-Speicher");
            _scanStore.Text = defaultStore;
            _loadStore.Text = Directory.Exists(defaultStore) ? defaultStore : "";
            UpdateEncryption();
            FindTools();
            ReadStore();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) UpdateState(); // ein Vorgang auf einer anderen Seite kann inzwischen begonnen oder geendet haben
            if (Visible && !_profilesLoaded && !_server) LoadProfiles();
        }

        private async void LoadProfiles()
        {
            _profilesLoaded = true;
            _profileSelect.Text = L.T("Profile werden gelesen …");
            List<LocalProfile> list;
            try { list = await Task.Run(() => Usmt.Profiles()); }
            catch { list = new List<LocalProfile>(); }
            if (IsDisposed) return;
            _profiles = list;
            string sid = _preselect;
            if (_selected == null) SelectProfile(_profiles.FirstOrDefault(p => p.Sid == sid));
        }

        private ModernButton Button(string text, char glyph, bool primary)
        {
            var b = new ModernButton(text, glyph, primary, k) { Margin = Padding.Empty };
            return b;
        }

        private ModernButton PickButton(ModernTextBox box, string title)
        {
            var b = new ModernButton("", MenuHelper.Folder, false, k) { Margin = Padding.Empty, HeightUnits = 32 }; // Symbolknopf in Feldhöhe
            _tip.SetToolTip(b, L.T("Durchsuchen …"));
            b.UpdateSize();
            b.Click += (s, e) =>
            {
                string p = FolderPicker.Pick(FindForm(), title, box.Text.Trim());
                if (!string.IsNullOrEmpty(p)) box.Text = p;
            };
            return b;
        }

        // ================================================================== Anzeige

        private void FindTools()
        {
            _tools = Usmt.Find();
            if (_tools == null)
            {
                _toolInfo.Text = L.T("USMT wurde nicht gefunden. USMT gehört zum kostenlosen Windows ADK von Microsoft und wird nicht mit Profil Pilot verteilt:\r\n1.  Auf einem eigenen PC das Windows ADK installieren, nur mit „User State Migration Tool (USMT)“.\r\n2.  Den Ordner „C:\\Program Files (x86)\\Windows Kits\\10\\Assessment and Deployment Kit\\User State Migration Tool\\amd64“ als „USMT“ neben Profil Pilot kopieren (z. B. auf den USB-Stick).");
                _toolInfo.ForeColor = Ui.Text;
            }
            else
            {
                _toolInfo.Text = L.F("Gefunden: {0}\r\nVersion {1}. Vor jedem Lauf kopiert Profil Pilot USMT in einen geschützten Ordner und prüft die Signaturen von Microsoft.", _tools, Usmt.Version(_tools));
                _toolInfo.ForeColor = Ui.Muted;
            }
            if (_tools == null && !_server)
                _toolInfo.Text += L.T("\r\n\r\nOder hier: „USMT von Microsoft installieren“ lädt den Installer des Windows ADK direkt bei Microsoft und installiert daraus nur USMT. Danach kann „Neben Profil Pilot speichern“ es auf den Stick kopieren.");
            // auf den Stick übernehmen: nur, wenn auf diesem PC ein Windows ADK mit USMT installiert ist
            _toLocal.Visible = Usmt.AdkInstalled;
            _install.Visible = !Usmt.AdkInstalled && !_server;
            UpdateState();
        }

        private void UpdateState()
        {
            bool ok = _tools != null && _elevated && _job == null && !_main.Busy;
            _scanStart.Enabled = ok && !_server && _selected != null;
            _scope.Enabled = ok && !_server;
            _loadStart.Enabled = ok && !_server;
            _check.Enabled = _job == null;
            _clean.Enabled = ok;
            _toLocal.Enabled = _job == null && !_main.Busy;
            _install.Enabled = _elevated && _job == null && !_main.Busy;
            _tip.SetToolTip(_install, _elevated
                ? L.T("Den Installer des Windows ADK bei Microsoft laden und daraus nur USMT installieren (braucht Internet)")
                : L.T("Braucht Administratorrechte: erst „Als Administrator neu starten“"));
            _profileSelect.Enabled = _job == null;
            foreach (var c in new Control[] { _scanStore, _scanPick, _hardlink, _otherDrives, _password, _password2, _loadStore, _loadPick, _oldAccount, _newAccount, _loadPassword }) c.Enabled = _job == null;
            _encrypt.Enabled = _job == null && !_hardlink.Checked;
            Arrange();
        }

        private void ShowProfileMenu()
        {
            var b = new ModernMenuBuilder(this);
            var menu = b.CreateMenu();
            foreach (var p in _profiles)
            {
                var profile = p;
                menu.Items.Add(b.Item(p.Display, '\0', () => SelectProfile(profile)));
            }
            if (_profiles.Count == 0) menu.Items.Add(b.Info(L.T("Keine Benutzerprofile gefunden")));
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _profileSelect, new Point(0, _profileSelect.Height));
        }

        private void SelectProfile(LocalProfile p)
        {
            _selected = p;
            _profileSelect.Text = p == null ? L.T("Profil wählen …") : p.Display;
            _tip.SetToolTip(_profileSelect, p == null ? "" : p.Display + "\r\nSID " + p.Sid);
            UpdateScanInfo();
            UpdateState(); // „Profil sichern“ geht erst mit gewähltem Profil
        }

        private void UpdateScanInfo()
        {
            if (_scanInfo == null || _hardlink == null || _encrypt == null) return;
            string store = _scanStore.Text.Trim();
            string text;
            Color color = Ui.Muted;
            if (_selected == null) text = L.T("Bitte das Profil wählen, das gesichert werden soll.");
            else
            {
                string profileRoot = Path.GetPathRoot(_selected.Path);
                bool sameDrive = store.Length > 1 && string.Equals(SafeRoot(store), profileRoot, StringComparison.OrdinalIgnoreCase);
                if (_hardlink.Checked && store.Length > 0 && !sameDrive)
                {
                    text = L.F("Hardlinks gehen nur auf dem Laufwerk des Profils ({0}). Bitte dort einen Ordner wählen oder Hardlinks ausschalten.", profileRoot.TrimEnd('\\'));
                    color = Ui.Red;
                }
                else if (!_hardlink.Checked && _otherDrives != null && _otherDrives.Checked && store.Length > 0 && OnSystemDrive(store))
                {
                    text = L.T("Mit „Andere Laufwerke einbeziehen“ muss der Speicherort auf einem anderen Laufwerk als Windows liegen (z. B. externe Festplatte), weil die Größe nicht vorhersehbar ist.");
                    color = Ui.Red;
                }
                else if (_hardlink.Checked)
                    text = L.T("Gut für den Domänenwechsel auf demselben PC: Die Dateien bleiben, wo sie sind, und werden nur verknüpft. Den Speicherort nicht löschen, bis Schritt 2 erledigt ist.");
                else
                    text = L.T("Die Daten werden in den Speicherort kopiert (z. B. auf eine externe Festplatte, für einen anderen PC). Dort muss genug Platz für das ganze Profil sein.");
                if (_encrypt.Checked)
                    text += L.T("\r\nOhne das Kennwort lässt sich die Sicherung nicht wiederherstellen – bitte gut aufbewahren.");
                text += _config == null ? L.T("\r\nUmfang: alles, was USMT kennt (Dateien, Programme, Windows-Einstellungen).")
                    : ConfigDialog.Deselected(_config) == 0 ? L.T("\r\nUmfang: alles (angepasst, nichts abgewählt).") : L.F("\r\nUmfang: {0} Bereich(e) abgewählt.", ConfigDialog.Deselected(_config));
                if (_selected.Loaded && Paths.Same(_selected.Path, CurrentUser.Profile))
                    text += L.T("\r\nDas ist das Profil, mit dem Sie gerade angemeldet sind. Bitte alle Programme schließen.");
            }
            _scanInfo.Text = text;
            _scanInfo.ForeColor = color;
            Arrange();
        }

        /// <summary>Verschlüsseln geht nur ohne Hardlinks (USMT verschlüsselt nur die komprimierte Datei USMT.MIG).</summary>
        private void UpdateEncryption()
        {
            if (_encrypt == null || _hardlink == null) return;
            if (_hardlink.Checked && _encrypt.Checked) _encrypt.Checked = false;
            _encrypt.Enabled = !_hardlink.Checked && _job == null;
            bool show = _encrypt.Checked && !_hardlink.Checked;
            _lPassword.Visible = _password.Visible = _lPassword2.Visible = _password2.Visible = show;
            if (!show) { _password.Text = ""; _password2.Text = ""; }
            Arrange();
        }

        /// <summary>Kennwort für die USMT-Schlüsseldatei: 8–256 druckbare ASCII-Zeichen ohne Leerzeichen und Anführungszeichen.</summary>
        private static bool ValidPassword(string p)
        {
            if (p == null || p.Length < 8 || p.Length > 256) return false;
            foreach (char c in p) if (c < (char)0x21 || c > (char)0x7E || c == '"') return false;
            return true;
        }

        /// <summary>Schlüsseldatei im geschützten Arbeitsordner anlegen (das Kennwort steht so nie in der Befehlszeile oder im Protokoll).</summary>
        private static string WriteKeyFile(string work, string password)
        {
            string file = Path.Combine(work, "Schluessel.txt");
            File.WriteAllText(file, password, System.Text.Encoding.ASCII);
            return file;
        }

        private static string SafeRoot(string path)
        {
            try { return Path.GetPathRoot(Path.GetFullPath(path)); }
            catch { return ""; }
        }

        /// <summary>Angaben zur gewählten USMT-Sicherung lesen und die Kontofelder vorbelegen.</summary>
        private void ReadStore()
        {
            string store = _loadStore.Text.Trim();
            var info = store.Length > 0 && Directory.Exists(store) ? UsmtInfo.Load(store) : null;
            _storeEncrypted = info != null && info.Encrypted;
            _lLoadPassword.Visible = _loadPassword.Visible = _storeEncrypted;
            if (!_storeEncrypted) _loadPassword.Text = "";
            if (store.Length == 0) SetLoadInfo(L.T("Bitte den Speicherort der USMT-Sicherung wählen."), Ui.Muted);
            else if (!Directory.Exists(store)) SetLoadInfo(L.T("Den Ordner gibt es nicht."), Ui.Red);
            else if (!Directory.Exists(Path.Combine(store, "USMT"))) SetLoadInfo(L.T("In diesem Ordner liegt keine USMT-Sicherung (Unterordner „USMT“ fehlt)."), Ui.Red);
            else if (info == null) SetLoadInfo(L.T("USMT-Sicherung gefunden (ohne Angaben von Profil Pilot). Bitte das alte Konto eintragen."), Ui.Muted);
            else
            {
                SetLoadInfo(L.F("Gesichert: {0} auf {1} am {2}", info.Account, info.Computer, L.DateTimeText(info.Date)) +
                    (info.Hardlink ? L.T(" · mit Hardlinks") : "") + (info.Encrypted ? L.T(" · verschlüsselt") : "") + (info.Config ? L.T(" · Umfang angepasst") : "") +
                    (info.Complete ? "" : L.T("\r\nDie Sicherung wurde nicht abgeschlossen.")), info.Complete ? Ui.Muted : Ui.Red);
                if (_oldAccount.Text.Trim().Length == 0 || !Usmt.ValidAccount(_oldAccount.Text.Trim())) _oldAccount.Text = info.Account;
                if (_newAccount.Text.Trim().Length == 0 && info.Account.Contains("\\"))
                {
                    string user = info.Account.Substring(info.Account.IndexOf('\\') + 1);
                    string domain = Environment.UserDomainName;
                    bool inDomain = !string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase);
                    _newAccount.Text = (inDomain ? domain : "NEUEDOMAENE") + "\\" + user;
                }
            }
        }

        private void SetLoadInfo(string text, Color color)
        {
            _loadInfo.Text = text;
            _loadInfo.ForeColor = color;
            Arrange();
        }

        /// <summary>Neues Konto prüfen. Ergebnis: SID oder null.</summary>
        private string CheckAccount(bool loud)
        {
            string acc = _newAccount.Text.Trim();
            if (!Usmt.ValidAccount(acc))
            {
                if (loud) MessageBox.Show(FindForm(), L.T("Bitte das neue Konto als DOMÄNE\\Benutzer eintragen, z. B. NEUEDOMAENE\\mmuster."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            Cursor = Cursors.WaitCursor;
            string sid;
            try { sid = Usmt.SidOf(acc); }
            finally { Cursor = Cursors.Default; }
            if (sid == null)
            {
                if (loud) MessageBox.Show(FindForm(), L.F("Das Konto „{0}“ wurde nicht gefunden.\r\n\r\nIst der PC schon in der neuen Domäne und der Domänencontroller erreichbar?", acc),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string state = Usmt.IsLoaded(sid) ? L.T("ist gerade angemeldet – bitte abmelden") : Usmt.HasProfile(sid) ? L.T("hat auf diesem PC schon ein Profil") : L.T("hat noch kein Profil auf diesem PC (gut)");
            if (loud) MessageBox.Show(FindForm(), L.F("Konto gefunden: {0}\r\n{1}\r\n\r\nDas Konto {2}.", acc, sid, state), Ui.AppName, MessageBoxButtons.OK,
                Usmt.IsLoaded(sid) ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            return sid;
        }

        // ================================================================== Speicherort prüfen

        /// <summary>
        /// Speicherort vorbereiten bzw. prüfen. Neu angelegt wird er nur für Administratoren und SYSTEM; ein vorhandener
        /// Ordner muss ebenso geschützt sein. Auf Datenträgern ohne Rechteverwaltung (exFAT, FAT32) nur nach Rückfrage.
        /// Ergebnis: vollständiger Pfad oder null.
        /// </summary>
        /// <summary>Zuletzt von PrepareStore neu angelegter Speicherort (eigener Ordner nur für USMT).</summary>
        private string _createdStore;

        /// <summary>
        /// Neu angelegten Speicherort wieder entfernen, wenn nichts hineingeschrieben wurde (z. B. zu wenig Platz oder Rückfrage
        /// verneint). Bliebe er stehen, gälte er nach einem Neustart als fremder Ordner, und eine unvollständige Sicherung darin
        /// würde nicht mehr automatisch gelöscht. Gelöscht wird nur ein leerer Ordner (Delete ohne Unterordner scheitert sonst).
        /// </summary>
        private void RemoveEmptyStore()
        {
            string store = _createdStore;
            if (store == null || _main.Busy) return;
            try
            {
                if (Directory.Exists(store))
                {
                    if (Paths.IsReparse(store) || (Protect.HasAcl(store) && !Protect.IsProtected(store))) return;
                    if (Directory.EnumerateFileSystemEntries(store).Any()) return;
                    Directory.Delete(store, false);
                }
                _createdStore = null;
            }
            catch (Exception) { } // bleibt stehen: ein leerer Ordner stört nicht
        }

        private string PrepareStore(string store, bool create)
        {
            var form = FindForm();
            try
            {
                if (!Path.IsPathRooted(store)) throw new ArgumentException();
                store = Path.GetFullPath(store).TrimEnd('\\');
                if (store.Length <= 3 || store.StartsWith(@"\\?\", StringComparison.Ordinal)) throw new ArgumentException();
            }
            catch
            {
                MessageBox.Show(form, L.T("Bitte als Speicherort einen Ordner angeben (nicht das Laufwerk selbst), z. B. C:\\USMT-Speicher."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string parent = Path.GetDirectoryName(store);
            if (parent == null || !Directory.Exists(parent) || !Paths.SafeToTouch(parent))
            {
                MessageBox.Show(form, L.T("Der Speicherort muss auf einem lokalen Laufwerk liegen, und der übergeordnete Ordner muss vorhanden sein (ohne Verknüpfungen)."),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            if (Protect.HasAcl(store))
            {
                bool ownFolder;
                string chain = Protect.ChainProblem(store, out ownFolder);
                if (chain != null && ownFolder && Directory.Exists(store) && !Paths.IsReparse(store))
                {
                    // nur der Speicherort selbst passt nicht: anbieten, ihn zu schützen
                    if (!OfferRepair(store, chain, create)) return null;
                    chain = Protect.ChainProblem(store);
                }
                if (chain != null)
                {
                    MessageBox.Show(form, ChainText(chain), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
            }
            if (!Directory.Exists(store))
            {
                if (!create)
                {
                    MessageBox.Show(form, L.F("Den Ordner „{0}“ gibt es nicht.", store), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                if (Protect.HasAcl(store))
                {
                    try { Protect.CreateDir(store, false); }
                    catch (Exception ex)
                    {
                        MessageBox.Show(form, L.F("Der Ordner konnte nicht angelegt werden.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return null;
                    }
                    if (!Protect.IsProtected(store))
                    {
                        MessageBox.Show(form, L.T("Der neue Ordner ist nicht wie erwartet geschützt. Bitte einen anderen Speicherort wählen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return null;
                    }
                    _createdStore = store;
                    return store;
                }
                if (!ConfirmNoAcl(store)) return null;
                Directory.CreateDirectory(store);
                _createdStore = store;
                return store;
            }
            if (Paths.IsReparse(store))
            {
                MessageBox.Show(form, L.T("Der Speicherort ist eine Verknüpfung. Bitte den eigentlichen Ordner angeben."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            // vorhandener Ordner: der Ordner selbst muss geschützt sein; seinen ganzen Inhalt prüft der Vorgang danach
            // (Protect.TreeProblem). Ohne Rechteverwaltung (exFAT, FAT32) gibt es keine Verknüpfungen; zum Wiederherstellen
            // kopiert Profil Pilot die Sicherung dann erst in einen geschützten Bereich.
            if (Protect.IsProtected(store)) return store;
            if (!Protect.HasAcl(store)) return ConfirmNoAcl(store) ? store : null;
            if (Paths.IsReparse(store)) return null;
            if (!OfferRepair(store, L.F("„{0}“ können auch normale Benutzer ändern.", store), create)) return null;
            string rest = Protect.ChainProblem(store);
            if (rest != null)
            {
                MessageBox.Show(form, ChainText(rest), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            if (Protect.IsProtected(store)) return store;
            MessageBox.Show(form, create
                ? L.T("Diesen Ordner können auch normale Benutzer ändern. Bitte einen neuen Ordner angeben – Profil Pilot legt ihn geschützt an.")
                : L.T("Diesen Ordner können auch normale Benutzer ändern. Wer die Sicherung verändert, könnte bestimmen, was USMT mit Administratorrechten auf diesen PC schreibt. Profil Pilot verwendet deshalb nur Sicherungen aus geschützten Ordnern (so legt Schritt 1 sie an) oder von einem Datenträger ohne Rechteverwaltung (exFAT, FAT32; dann wird die Sicherung vorher in einen geschützten Bereich kopiert)."),
                Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }

        /// <summary>
        /// Laufende Programme des zu sichernden Kontos melden und auf Wunsch beenden (AppCheck). Ergebnis: null = abbrechen,
        /// "" = nichts lief, sonst eine Zeile fürs Protokoll.
        /// </summary>
        private async Task<Msg> CloseUserApps(string sid, string account)
        {
            List<RunningApp> apps;
            try { apps = AppCheck.Find(sid); }
            catch { return Msg.Raw(""); }
            if (apps.Count == 0) return Msg.Raw("");
            var form = FindForm();
            try
            {
                string list = AppCheck.Describe(apps);
                var answer = MessageBox.Choose(form, L.F("Für {0} laufen noch Programme, teils unsichtbar im Hintergrund:\r\n{1}.\r\n\r\nIhre Dateien sind dann gesperrt und fehlen in der Sicherung (z. B. Favoriten und Verlauf von Edge). Beim Beenden gehen nicht gespeicherte Änderungen in diesen Programmen verloren.", account, list),
                    MessageBoxIcon.Warning, L.T("Programme beenden"), L.T("Ohne Beenden weiter"), L.T("Abbrechen"), MessageBoxDefaultButton.Button1);
                if (answer == DialogResult.Cancel) return null;
                if (answer == DialogResult.No) return Msg.Both("Hinweis: Programme liefen noch und wurden nicht beendet: {0}.", list);
                Cursor = Cursors.WaitCursor;
                List<RunningApp> still;
                try { still = await Task.Run(() => AppCheck.End(apps)); }
                finally { Cursor = Cursors.Default; }
                if (still.Count > 0)
                {
                    MessageBox.Show(form, L.F("Nicht alle Programme ließen sich beenden: {0}.\r\n\r\nBitte von Hand beenden (z. B. im Task-Manager) und dann erneut sichern.", AppCheck.Describe(still)), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                return Msg.Both("Vor dem Sichern beendet: {0}.", list);
            }
            finally { AppCheck.Release(apps); }
        }

        /// <summary>
        /// „Berechtigungen anpassen“ anbieten: Speicherort (und alles darin) bekommt Besitzer Administratoren und Rechte nur für
        /// Administratoren und SYSTEM. Bei einem leeren Ordner ist das unbedenklich (Vorauswahl „anpassen“). Liegt schon
        /// etwas darin, hätte es jemand verändert haben können – dann Warnung und Vorauswahl „Abbrechen“.
        /// Ergebnis: true, wenn angepasst wurde.
        /// </summary>
        private bool OfferRepair(string store, string problem, bool create)
        {
            var form = FindForm();
            bool empty;
            try { empty = !Directory.EnumerateFileSystemEntries(store).Any(); }
            catch { empty = false; }
            string text = empty ? L.F("{0}\r\n\r\nUSMT arbeitet mit Administratorrechten; der Speicherort darf deshalb nur Administratoren gehören. Profil Pilot kann die Berechtigungen anpassen: Besitzer und Zugriff nur noch Administratoren und SYSTEM.", problem) : L.F("{0}\r\n\r\nUSMT arbeitet mit Administratorrechten; der Speicherort darf deshalb nur Administratoren gehören. Profil Pilot kann die Berechtigungen anpassen: Besitzer und Zugriff nur noch Administratoren und SYSTEM – auch für alles, was darin liegt.\r\n\r\nAchtung: Im Ordner liegt schon etwas. Bisher hätten es auch normale Benutzer verändern können. Nur anpassen, wenn sicher ist, dass niemand sonst darauf Zugriff hatte{1}", problem, create ? "." : L.T(" – USMT spielt die Sicherung mit Administratorrechten ein."));
            if (!MessageBox.Confirm(form, text, MessageBoxIcon.Warning, L.T("Berechtigungen anpassen"), empty)) return false;
            try
            {
                Protect.Repair(store);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, L.F("Die Berechtigungen ließen sich nicht anpassen.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private static string ChainText(string chain)
        {
            return L.F("{0}\r\n\r\nUSMT arbeitet mit Administratorrechten. Wer den Speicherort oder einen übergeordneten Ordner austauschen kann, könnte bestimmen, welche Sicherung USMT liest oder wohin es schreibt.\r\n\r\nBitte einen Speicherort direkt auf einem Laufwerk wählen (z. B. C:\\USMT-Speicher) oder in einem Ordner, den nur Administratoren ändern dürfen.", chain);
        }

        /// <summary>
        /// Vorgang am Speicherort mit Sperre ausführen: Der übergeordnete Ordner wird gesperrt (Paths.LockDir), damit weder
        /// er noch ein Ordner darüber bis zum Ende ausgetauscht werden kann; den Speicherort selbst können normale Benutzer
        /// ohnehin nicht umbenennen (Protect.ChainProblem, nach dem Sperren erneut geprüft).
        /// </summary>
        private static string Guarded(string store, Job job, string failed, Func<string> body)
        {
            job.Phase = L.T("Speicherort sperren");
            Msg problem;
            using (var hold = Paths.LockDir(Path.GetDirectoryName(store), null, out problem))
            {
                if (hold == null)
                {
                    job.Error(problem);
                    return L.F("{0}: Der Speicherort lässt sich nicht gegen Austausch sperren – Einzelheiten im Protokoll.", failed);
                }
                if (Paths.IsReparse(store)) { job.Error(Msg.Both("„{0}“ ist eine Verknüpfung.", store)); return L.F("{0} – Einzelheiten im Protokoll.", failed); }
                if (Protect.HasAcl(store))
                {
                    problem = Protect.ChainProblem(store);
                    if (problem != null)
                    {
                        job.Error(problem);
                        return L.F("{0}: Der Speicherort ist nicht gegen Austausch geschützt – Einzelheiten im Protokoll.", failed);
                    }
                }
                return body();
            }
        }

        private bool ConfirmNoAcl(string store)
        {
            return MessageBox.Show(FindForm(), L.F("„{0}“ liegt auf einem Datenträger ohne Rechteverwaltung (z. B. exFAT oder FAT32). Jeder mit Zugriff auf den Datenträger kann die Sicherung lesen und verändern.\r\n\r\nTrotzdem verwenden?", store), Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // ================================================================== Ablauf

        private async Task<bool> RunJob(Msg title, string folder, string logName, Func<Job, string> work)
        {
            var job = new Job { Folder = folder };
            if (!_main.TryStartJob(job)) return false; // Update bestätigt: kein neuer Vorgang mehr
            _job = job;
            UpdateState();
            _openLog.Visible = false;
            _openUsmtLogs.Visible = false;
            _usmtLogs = null;
            _cancel.Enabled = true;
            _run.Start(job);
            job.Log(Msg.Both("Profil Pilot {0} – {1}", AppInfo.Version, title));
            string result;
            Color color;
            bool ok = false;
            try
            {
                result = await Task.Run(() => work(job));
                ok = job.Errors == 0;
                color = ok ? (job.Warnings > 0 ? Ui.Yellow : Ui.Green) : Ui.Red;
            }
            catch (OperationCanceledException)
            {
                job.Log(Msg.Both("Abgebrochen."));
                result = L.T("Abgebrochen.");
                color = Ui.Red;
            }
            catch (Exception ex)
            {
                job.Error(Msg.Of(ex));
                result = L.F("{0} fehlgeschlagen: {1}", title, ex.Message);
                color = Ui.Red;
            }
            _lastLog = Engine.SaveLog(job, logName);
            _run.Stop(result, color, ok);
            _job = null;
            _cancel.Enabled = false;
            _openLog.Visible = !string.IsNullOrEmpty(_lastLog);
            _openUsmtLogs.Visible = !string.IsNullOrEmpty(_usmtLogs);
            _main.SetJob(null);
            UpdateState();
            return ok;
        }


        /// <summary>
        /// Protokolle des letzten Laufs zur Auswahl. Der Ordner ist nur für Administratoren lesbar: Der Editor bekäme mit
        /// normalen Rechten keinen Zugriff und darf keine Administratorrechte bekommen, deshalb zeigt Profil Pilot sie ab 1.46
        /// selbst (LogDialog). Nur auf Systemen ohne normale Rechte öffnet der Editor.
        /// </summary>
        private void ShowUsmtLogs()
        {
            string dir = _usmtLogs;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var files = new List<string>();
            try
            {
                string report = Path.Combine(dir, Usmt.ReportFile);
                if (File.Exists(report)) files.Add(report); // Fehlerbericht zuerst
                files.AddRange(Directory.GetFiles(dir, "*.log").OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            }
            catch { return; }
            if (files.Count == 0) return;
            var b = new ModernMenuBuilder(FindForm());
            var menu = b.CreateMenu();
            foreach (string f in files)
            {
                string file = f;
                menu.Items.Add(b.Item(Path.GetFileName(file), MenuHelper.Document, () => ShowUsmtLog(file)));
            }
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _openUsmtLogs, new Point(0, _openUsmtLogs.Height), ToolStripDropDownDirection.BelowRight);
        }

        private void ShowUsmtLog(string file)
        {
            if (!Usmt.CopyBlocked) { Shell.OpenText(file); return; }
            try
            {
                using (var d = new LogDialog(Path.GetFileName(file), LogDialog.Read(file))) d.ShowDialog(FindForm());
            }
            catch (Exception ex)
            {
                MessageBox.Show(FindForm(), L.F("Das Protokoll lässt sich nicht lesen:\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>USMT-Protokolle aus dem Arbeitsordner aufbewahren (nicht im Speicherort).</summary>
        private void KeepLogs(string work, string title, Job job)
        {
            string dir = Usmt.KeepLogs(work, title, job);
            if (dir != null) _usmtLogs = dir;
        }

        private async Task CopyToLocalAsync()
        {
            if (_main.Busy || !Usmt.AdkInstalled) return;
            var form = FindForm();
            string dst = Usmt.LocalPath;
            string question = Directory.Exists(dst)
                ? L.F("Neben Profil Pilot liegt schon ein Ordner „USMT“ (Version {0}).\r\n\r\nDurch USMT {1} aus dem Windows ADK ersetzen?", Usmt.Version(dst), Usmt.Version(Usmt.AdkPath))
                : L.F("USMT {0} aus dem Windows ADK nach\r\n{1}\r\nkopieren?", Usmt.Version(Usmt.AdkPath), dst);
            if (MessageBox.Show(form, question, Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                Directory.Exists(dst) ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            await RunJob(Msg.Both("USMT neben Profil Pilot speichern"), null, "Protokoll USMT speichern.txt", job =>
            {
                Usmt.CopyToLocal(job);
                return L.T("Fertig: USMT liegt jetzt neben Profil Pilot.");
            });
            FindTools();
        }

        private async Task InstallAsync()
        {
            if (_main.Busy || !_elevated || Usmt.AdkInstalled) return;
            if (MessageBox.Show(FindForm(), L.T("Profil Pilot lädt jetzt den Installer des Windows ADK direkt bei Microsoft herunter, prüft die Signatur und installiert daraus nur das User State Migration Tool. Dafür braucht der PC Internet.\r\n\r\nEs gelten die Lizenzbedingungen von Microsoft für das Windows ADK (Link „Download-Seite und Lizenzbedingungen“). Entfernen lässt es sich später unter Einstellungen › Apps („Windows Assessment and Deployment Kit“).\r\n\r\nLizenzbedingungen annehmen und installieren?"), Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await RunJob(Msg.Both("USMT installieren"), null, "Protokoll USMT installieren.txt", job =>
            {
                string work = Usmt.NewWorkFolder(job);
                try
                {
                    Usmt.DownloadAdkSetup(work, job);
                    job.Phase = L.T("Installieren (nur USMT)");
                    job.SetTotal(0, 0);
                    int code = Usmt.Run(work, "adksetup.exe", "/quiet /norestart /ceip off /features OptionId.UserStateMigrationTool",
                        Path.Combine(work, "kein-fortschritt.log"), job);
                    if (code != 0 && code != 3010)
                    {
                        job.Error(Msg.Both("ADK-Setup: Rückgabewert {0}. Das Protokoll von ADK-Setup liegt unter %TEMP%\\adk.", code));
                        return L.T("Installation fehlgeschlagen – Einzelheiten im Protokoll.");
                    }
                    if (!Usmt.AdkInstalled)
                    {
                        job.Error(Msg.Both("ADK-Setup meldet Erfolg, USMT wurde aber nicht gefunden: {0}", Usmt.AdkPath));
                        return L.T("USMT wurde nicht gefunden.");
                    }
                    if (code == 3010) job.Warn(Msg.Both("Windows möchte neu starten, um die Installation abzuschließen."));
                    job.Log(Msg.Both("USMT installiert: {0} (Version {1})", Usmt.AdkPath, Usmt.Version(Usmt.AdkPath)));
                    return L.T("Fertig: USMT ist installiert.");
                }
                finally { Usmt.RemoveWork(work); }
            });
            FindTools();
        }

        /// <summary>Config.xml von ScanState erzeugen lassen (/genconfig) und die Bereiche zur Auswahl anzeigen.</summary>
        private async Task ScopeAsync()
        {
            if (_main.Busy || _tools == null || !_elevated || _server) return;
            var form = FindForm();
            if (_config != null)
            {
                using (var d = new ConfigDialog(form, _config))
                    if (d.ShowDialog(form) == DialogResult.OK) _config = d.Result;
                UpdateScanInfo();
                return;
            }
            string tools = _tools;
            string xml = null;
            bool ok = await RunJob(Msg.Both("USMT-Umfang ermitteln"), null, "Protokoll USMT Umfang.txt", job =>
            {
                string work = Usmt.PrepareTools(tools, job);
                try
                {
                    string file = Path.Combine(work, "Config.xml");
                    job.Phase = L.T("Programme und Einstellungen ermitteln");
                    job.SetTotal(0, 0);
                    int code = Usmt.Run(work, "scanstate.exe", Usmt.Quote("/genconfig:" + file) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigDocs.xml")) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigApp.xml")) +
                        " /v:5 " + Usmt.Quote("/l:" + Path.Combine(work, "GenConfig.log")), Path.Combine(work, "kein-fortschritt.log"), job);
                    if (code != 0 || !File.Exists(file))
                    {
                        job.Error(Msg.Both("ScanState /genconfig: {0}.{1} Einzelheiten in GenConfig.log (Schaltfläche „USMT-Protokolle“).", Usmt.ExitText(code), Usmt.ExitHint(code)));
                        return L.T("Umfang konnte nicht ermittelt werden – Einzelheiten im Protokoll.");
                    }
                    xml = SafeIo.ReadText(file, 16 * 1024 * 1024, System.Text.Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                    if (xml == null) throw new MsgException(Msg.Both("Config.xml ist ungewöhnlich groß."));
                    return L.T("Umfang ermittelt.");
                }
                finally { KeepLogs(work, "Umfang", job); Usmt.RemoveWork(work); }
            });
            if (!ok || xml == null) return;
            XmlDocument doc;
            try { doc = ConfigDialog.Parse(xml); }
            catch (Exception ex)
            {
                MessageBox.Show(form, L.F("Die Config.xml von USMT konnte nicht gelesen werden.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (var dlg = new ConfigDialog(form, doc))
                if (dlg.ShowDialog(form) == DialogResult.OK) _config = dlg.Result;
            UpdateScanInfo();
        }

        /// <summary>
        /// Komprimierte Sicherung von einem Datenträger ohne Rechteverwaltung in den geschützten Arbeitsordner kopieren
        /// (dort kann sie niemand mehr verändern). Ergebnis: Speicherort im Arbeitsordner oder null.
        /// </summary>
        private static string StageStore(string store, string work, Job job)
        {
            job.Phase = L.T("Sicherung in einen geschützten Bereich kopieren");
            string mig = Path.Combine(store, @"USMT\USMT.MIG");
            var fi = new FileInfo(mig);
            if (!fi.Exists) { job.Error(Msg.Both("USMT.MIG fehlt.")); return null; }
            long free = Paths.FreeSpace(work);
            if (free >= 0 && free < fi.Length + 1024L * 1024 * 1024)
            {
                job.Error(Msg.Both("Auf dem Systemlaufwerk ist zu wenig Platz, um die Sicherung vorher in einen geschützten Bereich zu kopieren ({0} nötig, {1} frei).", Paths.Size(fi.Length), Paths.Size(free)));
                return null;
            }
            string staged = Path.Combine(work, "Speicher");
            Directory.CreateDirectory(Path.Combine(staged, "USMT"));
            string dst = Path.Combine(staged, @"USMT\USMT.MIG");
            job.SetTotal(fi.Length, 1);
            using (var input = new FileStream(mig, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan))
            using (var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var buf = new byte[1 << 20];
                int n;
                while ((n = input.Read(buf, 0, buf.Length)) > 0)
                {
                    job.Token.ThrowIfCancellationRequested();
                    output.Write(buf, 0, n);
                    job.AddBytes(n);
                }
            }
            job.Log(Msg.Both("Sicherung in den geschützten Arbeitsordner kopiert ({0}).", Paths.Size(fi.Length)));
            return staged;
        }

        /// <summary>Config.xml aus dem Speicherort sicher lesen und in den Arbeitsordner schreiben. Ergebnis: Pfad oder null.</summary>
        private static string StoreConfig(string store, string work, Job job)
        {
            string file = Path.Combine(store, "Config.xml");
            if (!File.Exists(file)) return null;
            if (Paths.IsReparse(file)) throw new MsgException(Msg.Both("Config.xml im Speicherort ist ungültig."));
            string text = SafeIo.ReadText(file, 16 * 1024 * 1024, System.Text.Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
            if (text == null) throw new MsgException(Msg.Both("Config.xml im Speicherort ist ungültig."));
            var doc = ConfigDialog.Parse(text);
            string copy = Path.Combine(work, "Config.xml");
            ConfigDialog.Save(doc, copy);
            job.Log(Msg.Both("Umfang aus Config.xml: {0} Bereich(e) abgewählt.", ConfigDialog.Deselected(doc)));
            return copy;
        }

        /// <summary>Sicherung prüfen (UsmtUtils /verify). Ergebnis: true, wenn USMT keine Fehler meldet.</summary>
        private static bool Verify(string work, string store, string keyFile, Job job)
        {
            job.Phase = L.T("Sicherung prüfen");
            job.SetTotal(0, 0);
            string args = "/verify:summary " + Usmt.Quote(Path.Combine(store, @"USMT\USMT.MIG")) +
                " " + Usmt.Quote("/l:" + Path.Combine(work, "UsmtUtils-Pruefung.log"));
            if (keyFile != null) args += " /decrypt:" + Algorithm + " " + Usmt.Quote("/keyfile:" + keyFile);
            int code = Usmt.Run(work, "usmtutils.exe", args, Path.Combine(work, "kein-fortschritt.log"), job);
            if (code != 0)
            {
                job.Error(Msg.Both("Prüfung der Sicherung: {0}.{1} Die Sicherung ist möglicherweise beschädigt.", Usmt.ExitText(code), Usmt.ExitHint(code)));
                return false;
            }
            job.Log(Msg.Both("Sicherung geprüft: keine Fehler."));
            return true;
        }

        /// <summary>Platz, der auf dem Systemlaufwerk nach einer Sicherung mindestens frei bleiben muss.</summary>
        private const long SystemReserve = 10L * 1024 * 1024 * 1024;

        /// <summary>
        /// Größe des Profils grob ermitteln und mit dem freien Platz am Speicherort vergleichen (ohne Hardlinks). Auf dem
        /// Systemlaufwerk wird nicht gesichert, wenn danach weniger als SystemReserve frei bliebe; sonst Rückfrage.
        /// USMT nimmt mehr mit als das Profil (Daten auf dem Systemlaufwerk, auf Wunsch andere Laufwerke); vorher verlässlich
        /// schätzen lässt sich das nicht. Deshalb ab 1.42: „Andere Laufwerke“ nie auf das Systemlaufwerk sichern, und während
        /// ScanState läuft, überwacht SystemSpaceGuard die Reserve.
        /// </summary>
        private bool EnoughSpace(string profilePath, string store, bool otherDrives, Job job)
        {
            string root = SafeRoot(store);
            bool systemDrive = OnSystemDrive(store);
            if (otherDrives && systemDrive)
            {
                job.Error(Msg.Both("„Andere Laufwerke einbeziehen“ geht nicht mit einem Speicherort auf dem Systemlaufwerk: Die Größe ist nicht vorhersehbar, Windows könnte der Platz ausgehen."));
                Invoke(new Action(() => MessageBox.Show(FindForm(), L.T("Andere Laufwerke sind einbezogen: Wie groß die Sicherung wird, lässt sich vorher nicht verlässlich sagen. Auf dem Systemlaufwerk könnte Windows der Platz ausgehen – Profil Pilot sichert so nicht.\r\n\r\nBitte einen Speicherort auf einem anderen Laufwerk wählen (z. B. eine externe Festplatte) oder „Andere Laufwerke einbeziehen“ ausschalten."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning)));
                return false;
            }
            job.Phase = L.T("Größe des Profils ermitteln");
            long bytes;
            int files, cloud;
            Copier.Measure(profilePath, null, job.Token, out bytes, out files, out cloud);
            long free = Paths.FreeSpace(store);
            job.Log(Msg.Both("Profil: etwa {0} in {1} Dateien; frei am Speicherort: {2}.", Paths.Size(bytes), files, free >= 0 ? Msg.Raw(Paths.Size(free)) : Msg.Both("unbekannt")));
            if (otherDrives)
                job.Warn(Msg.Both("Andere Laufwerke sind einbezogen: Die Sicherung kann deutlich größer werden als das Profil (z. B. Spiele- oder Datenlaufwerke). Der freie Platz wird nur gegen die Größe des Profils geprüft."));
            if (free < 0)
            {
                if (!systemDrive) return true;
                job.Error(Msg.Both("Der freie Platz auf dem Systemlaufwerk ist nicht ermittelbar."));
                return false;
            }
            bool sameDrive = string.Equals(root, Path.GetPathRoot(profilePath), StringComparison.OrdinalIgnoreCase);
            string hint = sameDrive
                ? L.T("„Hardlinks verwenden“ einschalten (braucht kaum Platz, nur auf demselben PC) oder einen Speicherort auf einem anderen Laufwerk wählen")
                : L.T("einen Speicherort mit mehr Platz wählen");
            // Systemlaufwerk: nie so weit füllen, dass Windows selbst der Platz ausgeht – hier keine Rückfrage
            if (systemDrive && free - bytes < SystemReserve)
            {
                job.Error(Msg.Both("Zu wenig Platz auf dem Systemlaufwerk: {0} frei, das Profil ist etwa {1} groß. Danach blieben weniger als {2} für Windows.", Paths.Size(free), Paths.Size(bytes), Paths.Size(SystemReserve)));
                string stop = L.F("Auf dem Systemlaufwerk sind nur {0} frei; das Profil ist etwa {1} groß.\r\n\r\nDanach blieben weniger als {2} für Windows – Profil Pilot sichert so nicht.\r\n\r\nBitte {3}.", Paths.Size(free), Paths.Size(bytes), Paths.Size(SystemReserve), hint);
                Invoke(new Action(() => MessageBox.Show(FindForm(), stop, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning)));
                return false;
            }
            if (free >= bytes + 512L * 1024 * 1024) return true;
            string text = L.F("Am Speicherort sind nur {0} frei; das Profil ist etwa {1} groß.\r\n\r\nUSMT komprimiert die Daten, oft reicht es trotzdem nicht. Bricht USMT wegen Platzmangel ab, ist die Sicherung unbrauchbar (Profil Pilot löscht sie dann wieder, wenn es den Ordner selbst angelegt hat).\r\n\r\nBesser: {2}.\r\n\r\nTrotzdem sichern?", Paths.Size(free), Paths.Size(bytes), hint);
            var answer = (DialogResult)Invoke(new Func<DialogResult>(() => MessageBox.Show(FindForm(), text, Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)));
            if (answer == DialogResult.Yes) { job.Warn(Msg.Both("Wenig Platz am Speicherort – trotzdem gesichert.")); return true; }
            return false;
        }

        private static bool OnSystemDrive(string store)
        {
            return string.Equals(SafeRoot(store), Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>So viele Messungen des freien Platzes dürfen nacheinander scheitern (alle 500 ms, also rund 5 Sekunden).</summary>
        private const int MaxSpaceFailures = 10;

        /// <summary>
        /// Überwachung, während ScanState auf das Systemlaufwerk sichert (guard für Usmt.Run): liefert den Grund zum Beenden, sobald
        /// die Reserve unterschritten ist oder sich der freie Platz mehrmals nacheinander nicht messen lässt, sonst null. Eine
        /// gelungene Messung setzt den Zähler zurück; Beginn und Ende einer Störung stehen im Protokoll.
        /// </summary>
        private static Func<Msg> SystemSpaceGuard(string store, Job job)
        {
            int failures = 0;
            return () =>
            {
                long free = Paths.FreeSpace(store);
                if (free < 0)
                {
                    failures++;
                    if (failures == 1) job.Warn(Msg.Both("Der freie Platz auf dem Systemlaufwerk ließ sich nicht messen – neuer Versuch."));
                    if (failures < MaxSpaceFailures) return null;
                    return Msg.Both("Sicherung beendet: Der freie Platz auf dem Systemlaufwerk ließ sich {0}-mal nacheinander nicht messen. Ohne Messung könnte Windows der Platz ausgehen.", failures);
                }
                if (failures > 0)
                {
                    job.Log(Msg.Both("Freier Platz auf dem Systemlaufwerk wieder messbar: {0}.", Paths.Size(free)));
                    failures = 0;
                }
                return SystemSpaceProblem(free);
            };
        }

        /// <summary>Grund zum Beenden, wenn auf dem Systemlaufwerk weniger als die Reserve frei ist, sonst null.</summary>
        private static Msg SystemSpaceProblem(long free)
        {
            if (free >= SystemReserve) return null;
            return Msg.Both("Sicherung beendet: Auf dem Systemlaufwerk sind nur noch {0} frei, mindestens {1} müssen für Windows bleiben. USMT sichert mehr als nur das Profil. Bitte einen Speicherort auf einem anderen Laufwerk wählen.", Paths.Size(free), Paths.Size(SystemReserve));
        }

        /// <summary>Erster freier Ordnername neben store („USMT-Speicher 2“, „USMT-Speicher 3“ …) oder null.</summary>
        private static string FreeStore(string store)
        {
            for (int i = 2; i < 100; i++)
            {
                string p = store + " " + i;
                if (!Directory.Exists(p) && !File.Exists(p)) return p;
            }
            return null;
        }

        /// <summary>
        /// Profil sichern. Liegt am Speicherort schon eine Sicherung, kommt die neue in einen neuen Ordner daneben (chosen); die alte
        /// (oldStore) bleibt bis zum erfolgreichen Abschluss unverändert und wird erst danach zum Löschen angeboten.
        /// </summary>
        private async Task ScanAsync(string chosen = null, string oldStore = null)
        {
            if (_main.Busy || _tools == null || !_elevated || _server || _selected == null) return;
            var form = FindForm();
            var profile = _selected;
            if (string.IsNullOrEmpty(profile.Account) || !Usmt.ValidAccount(profile.Account))
            {
                MessageBox.Show(form, L.T("Das Konto dieses Profils lässt sich nicht auflösen (z. B. weil der PC die alte Domäne nicht mehr erreicht). Bitte in der alten Domäne sichern."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bool hardlink = _hardlink.Checked;
            bool otherDrives = _otherDrives.Checked;
            bool encrypt = _encrypt.Checked && !hardlink;
            string password = null;
            if (encrypt)
            {
                password = _password.Text;
                if (!ValidPassword(password))
                {
                    MessageBox.Show(form, L.T("Das Kennwort muss 8 bis 256 Zeichen lang sein: Buchstaben ohne Umlaute, Ziffern und Sonderzeichen, keine Leerzeichen und keine Anführungszeichen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (password != _password2.Text)
                {
                    MessageBox.Show(form, L.T("Die beiden Kennwörter stimmen nicht überein."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            var config = _config;
            string store = PrepareStore(chosen ?? _scanStore.Text.Trim(), true);
            if (store == null) return;
            if (Paths.IsInside(store, profile.Path))
            {
                MessageBox.Show(form, L.T("Der Speicherort darf nicht im Profil liegen, das gesichert wird."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (hardlink && !string.Equals(SafeRoot(store), Path.GetPathRoot(profile.Path), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(form, L.F("Hardlinks gehen nur auf dem Laufwerk des Profils ({0}).", Path.GetPathRoot(profile.Path).TrimEnd('\\')), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // nie überschreiben: Scheitert ScanState mittendrin, wäre die alte Sicherung unbrauchbar
            if (Directory.EnumerateFileSystemEntries(store).Any())
            {
                bool oldHardlink;
                var old = UsmtInfo.Load(store);
                if (old != null && StoreShape(store, out oldHardlink) == null)
                {
                    // eine Sicherung von Profil Pilot: nie vorab löschen – bricht die neue ab oder scheitert sie, gäbe es sonst gar keine
                    string next = FreeStore(store);
                    if (next == null)
                    {
                        MessageBox.Show(form, L.F("Neben „{0}“ ist kein freier Ordnername mehr zu finden. Bitte einen neuen Ordner angeben.", store), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    string what = L.F("Profil {0}, {1}", old.Account.Length > 0 ? old.Account : L.T("unbekannt"), L.DateTimeText(old.Date)) +
                        (old.Complete ? "" : L.T(", nicht abgeschlossen")) + (oldHardlink ? L.T(", Hardlinks") : "");
                    if (!MessageBox.Confirm(form, L.F("In „{0}“ liegt schon eine USMT-Sicherung ({1}). Sie bleibt erhalten.\r\n\r\nDie neue Sicherung kommt in einen neuen Ordner:\r\n{2}\r\n\r\nReicht der Platz nicht für beide: hier abbrechen und die alte Sicherung vorher mit „Speicher löschen“ entfernen. Sie ist dann auch weg, wenn die neue Sicherung abgebrochen wird oder scheitert.", store, what, next),
                        MessageBoxIcon.Question, L.T("In neuen Ordner sichern"), true)) return;
                    // danach zum Löschen anbieten: nur eine Sicherung desselben Profils
                    await ScanAsync(next, string.Equals(old.Sid, profile.Sid, StringComparison.OrdinalIgnoreCase) ? store : null);
                    return;
                }
                MessageBox.Show(form, L.F("In „{0}“ liegt schon etwas{1}.\r\n\r\nProfil Pilot überschreibt keine vorhandenen Inhalte – scheitert die neue Sicherung, wäre sonst auch die alte verloren. Bitte einen neuen Ordner angeben (Profil Pilot legt ihn an) oder die alte Sicherung erst mit „Speicher löschen“ entfernen.", store, Directory.Exists(Path.Combine(store, "USMT")) ? L.T(" (eine USMT-Sicherung)") : ""),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(form, L.F("USMT sichert jetzt das Profil von {0}.\r\n\r\nBitte vorher alle Programme dieses Benutzers schließen (Outlook, Browser, Office).\r\n\r\nStarten?", profile.Account),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            // laufende Programme dieses Kontos (Edge oft unsichtbar im Hintergrund): Dateien wären sonst gesperrt
            Msg appNote = await CloseUserApps(profile.Sid, profile.Account);
            if (appNote == null) return;

            // eigener Ordner nur für USMT: von Profil Pilot frisch angelegt (leer ist er ohnehin, siehe oben)
            bool fresh = Paths.Same(_createdStore, store);
            bool faultless = false; // vollständig: ScanState ohne übersprungene Fehler, Prüfung bestanden
            string tools = _tools;
            bool ok = await RunJob(Msg.Both("USMT sichern"), null, "Protokoll USMT Sichern.txt", job => Guarded(store, job, L.T("Nicht gesichert"), () =>
            {
                // nach dem Sperren erneut: Der Speicherort muss leer und geschützt sein
                if (Directory.EnumerateFileSystemEntries(store).Any())
                {
                    job.Error(Msg.Both("„{0}“ ist nicht mehr leer.", store));
                    return L.T("Nicht gesichert: Profil Pilot überschreibt keine vorhandenen Inhalte. Bitte einen neuen Ordner angeben.");
                }
                if (Protect.HasAcl(store) && !Protect.IsProtected(store))
                {
                    job.Error(Msg.Both("„{0}“ ist nicht geschützt.", store));
                    return L.T("Nicht gesichert: Der Speicherort ist nicht geschützt. Bitte einen neuen Ordner angeben.");
                }
                if (!hardlink && !EnoughSpace(profile.Path, store, otherDrives, job)) return L.T("Nicht gesichert: zu wenig Platz am Speicherort.");
                if (appNote.De.Length > 0) job.Log(appNote);
                bool created = fresh;
                if (hardlink && !created)
                    job.Log(Msg.Both("Hinweis: Diesen Hardlink-Speicher wird Profil Pilot später nicht automatisch löschen (den leeren Ordner hat nicht Profil Pilot angelegt). Für einen automatisch löschbaren Speicher einen Ordner angeben, den es noch nicht gibt."));
                // erst alles bereitstellen, was scheitern kann (Werkzeuge, Schlüsseldatei, Config.xml im Arbeitsordner) – am
                // vorhandenen Speicher ändert sich bis dahin nichts
                string work = Usmt.PrepareTools(tools, job);
                bool removeOnFailure = false, configWritten = false;
                try
                {
                    string keyFile = encrypt ? WriteKeyFile(work, password) : null;
                    // Config.xml im geschützten Arbeitsordner erzeugen und von dort an USMT geben; in den Speicherort nur eine Kopie
                    // fürs Wiederherstellen (neu angelegt, dann ersetzt)
                    string configFile = null;
                    if (config != null)
                    {
                        configFile = Path.Combine(work, "Config.xml");
                        ConfigDialog.Save(config, configFile);
                    }
                    job.Token.ThrowIfCancellationRequested();
                    // ab hier wird in den (leeren) Speicher geschrieben: Angaben (noch „nicht abgeschlossen“), Config.xml
                    var info = new UsmtInfo
                    {
                        Account = profile.Account, Sid = profile.Sid, Computer = Environment.MachineName, ProfilePath = profile.Path,
                        Hardlink = hardlink, Encrypted = encrypt, Config = config != null, Created = created, Date = DateTime.Now
                    };
                    // erste Anlage exklusiv: eine inzwischen entstandene gleichnamige Datei wird nie ersetzt (Abbruch)
                    info.Save(store, true);
                    string storeConfig = Path.Combine(store, "Config.xml");
                    if (configFile != null) { Usmt.CreateExclusive(storeConfig, File.ReadAllBytes(configFile)); configWritten = true; }
                    string stock = Path.Combine(store, Usmt.StockFile);
                    string excludeFile = Usmt.WriteExclusion(work, profile.Path, !otherDrives, store, job);
                    string args = Usmt.Quote(store) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigDocs.xml")) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigApp.xml")) +
                        (excludeFile != null ? " " + Usmt.Quote("/i:" + excludeFile) : "") +
                        " /ue:*\\* " + Usmt.Quote("/ui:" + profile.Account) +
                        " /localonly /c /v:5 " + // ohne /o: ScanState überschreibt nie eine vorhandene Sicherung
                        Usmt.Quote("/l:" + Path.Combine(work, "ScanState.log")) + " " +
                        Usmt.Quote("/progress:" + Path.Combine(work, "ScanState-Fortschritt.log")) +
                        (hardlink ? " /hardlink /nocompress /efs:hardlink" : " /efs:copyraw") +
                        (keyFile != null ? " /encrypt:" + Algorithm + " " + Usmt.Quote("/keyfile:" + keyFile) : "") +
                        (configFile != null ? " " + Usmt.Quote("/config:" + configFile) : "");
                    // unmittelbar vor dem Start: Im Speicher liegen nur die eben geschriebenen eigenen Dateien
                    var unexpected = new DirectoryInfo(store).EnumerateFileSystemInfos()
                        .Where(x => !((x.Attributes & FileAttributes.Directory) == 0 &&
                            (x.Name.Equals(Usmt.InfoFile, StringComparison.OrdinalIgnoreCase) || (configFile != null && x.Name.Equals("Config.xml", StringComparison.OrdinalIgnoreCase)))))
                        .Select(x => x.Name).ToList();
                    if (unexpected.Count > 0)
                    {
                        job.Error(Msg.Both("Im Speicherort ist inzwischen etwas hinzugekommen (z. B. „{0}“).", unexpected[0]));
                        return L.T("Nicht gesichert: Profil Pilot überschreibt keine vorhandenen Inhalte. Bitte einen neuen Ordner angeben.");
                    }
                    // unmittelbar vor dem Start noch einmal: Läuft inzwischen wieder etwas (z. B. Edge-Autostart)?
                    var again = AppCheck.Find(profile.Sid);
                    try
                    {
                        if (again.Count > 0)
                            job.Warn(Msg.Both("Inzwischen laufen wieder Programme von {0}: {1}. Deren gesperrte Dateien fehlen dann in der Sicherung (siehe Fehlerbericht).", profile.Account, AppCheck.Describe(again)));
                    }
                    finally { AppCheck.Release(again); }
                    job.Phase = "ScanState";
                    removeOnFailure = created && !hardlink; // ab hier kann eine große, halbfertige Sicherung entstehen
                    int code;
                    Func<Msg> guard = null; // Hardlinks brauchen kaum Platz
                    if (!hardlink && OnSystemDrive(store)) guard = SystemSpaceGuard(store, job);
                    try { code = Usmt.Run(work, "scanstate.exe", args, Path.Combine(work, "ScanState-Fortschritt.log"), job, guard); }
                    catch (MsgException)
                    {
                        if (!removeOnFailure) job.Warn(Msg.Both("Die unvollständige Sicherung in {0} belegt weiter Platz. Bitte mit „Speicher löschen“ oder von Hand entfernen.", store));
                        throw;
                    }
                    catch (UsmtStillRunningException)
                    {
                        // Ende von ScanState nicht bestätigt: Speicher und Arbeitsordner bleiben für eine spätere Bereinigung stehen
                        removeOnFailure = false;
                        job.Warn(Msg.Both("Die halbfertige Sicherung in {0} bleibt stehen, weil ScanState noch laufen könnte. Bitte später prüfen und von Hand löschen.", store));
                        throw;
                    }
                    if (code == 0 || code == Usmt.ErrorsSkipped) removeOnFailure = false;
                    if (code == Usmt.ErrorsSkipped)
                        job.Warn(Msg.Both("ScanState: {0}. Diese Dateien oder Einstellungen fehlen in der Sicherung – Einzelheiten in Fehlerbericht.txt und ScanState.log (Schaltfläche „USMT-Protokolle“).", Usmt.ExitText(code)));
                    else if (code != 0)
                    {
                        job.Error(Msg.Both("ScanState: {0}.{1} Einzelheiten in Fehlerbericht.txt und ScanState.log (Schaltfläche „USMT-Protokolle“).", Usmt.ExitText(code), Usmt.ExitHint(code)));
                        return L.F("Sichern fehlgeschlagen ({0}) – Einzelheiten im Protokoll.", Usmt.ExitText(code));
                    }
                    if (!hardlink && !Verify(work, store, keyFile, job)) return L.T("Gesichert, aber die Prüfung meldet Fehler – Einzelheiten im Protokoll.");
                    if (hardlink)
                    {
                        // Bestand festhalten: Beim Löschen darf im Speicher nichts liegen, was USMT nicht angelegt hat
                        List<string> single;
                        var entries = StockOf(store, out single);
                        Usmt.CreateExclusive(stock, new System.Text.UTF8Encoding(false).GetBytes(string.Join("\r\n", entries) + "\r\n"));
                        job.Log(Msg.Both("Bestand des Speichers festgehalten: {0}.", Paths.Count(entries.Count, "Eintrag", "Einträge")));
                    }
                    info.Complete = true;
                    info.Save(store);
                    faultless = code == 0;
                    job.Log(Msg.Both("Fertig. Speicherort: {0}", store));
                    if (oldStore != null) job.Log(Msg.Both("Die bisherige Sicherung ist noch vorhanden: {0}", oldStore));
                    return L.F("Fertig: Profil von {0} gesichert{1}. Jetzt den PC in die neue Domäne aufnehmen und Schritt 2 ausführen.", profile.Account, code == Usmt.ErrorsSkipped ? L.T(" (einzelne Fehler übersprungen, siehe Protokoll)") : "");
                }
                finally
                {
                    // ScanState gescheitert oder abgebrochen: die halbfertige Sicherung belegt sonst viel Platz und ist unbrauchbar
                    if (removeOnFailure) RemoveFailedStore(store, configWritten, job);
                    KeepLogs(work, "Sichern", job);
                    Usmt.RemoveWork(work); // bleibt stehen, solange ScanState noch laufen könnte (Kennzeichen im Arbeitsordner)
                }
            }));
            if (ok) { _loadStore.Text = store; ReadStore(); }
            // erst jetzt, mit fertiger neuer Sicherung, die alte anbieten; mit übersprungenen Fehlern bleibt sie ohne Frage liegen
            if (ok && faultless && oldStore != null && Directory.Exists(oldStore)) await CleanAsync(oldStore, store);
        }

        private async Task LoadAsync()
        {
            if (_main.Busy || _tools == null || !_elevated || _server) return;
            var form = FindForm();
            string store = PrepareStore(_loadStore.Text.Trim(), false);
            if (store == null) return;
            if (!Directory.Exists(Path.Combine(store, "USMT")) || Paths.IsReparse(Path.Combine(store, "USMT")))
            {
                MessageBox.Show(form, L.T("In diesem Ordner liegt keine USMT-Sicherung (Unterordner „USMT“ fehlt)."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var info = UsmtInfo.Load(store);
            string oldAcc = _oldAccount.Text.Trim(), newAcc = _newAccount.Text.Trim();
            if (!Usmt.ValidAccount(oldAcc))
            {
                MessageBox.Show(form, L.T("Bitte das alte Konto als DOMÄNE\\Benutzer eintragen (so, wie es beim Sichern hieß)."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string sid = CheckAccount(false);
            if (sid == null) { CheckAccount(true); return; }
            if (string.Equals(sid, CurrentUser.Sid, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(form, L.T("Das neue Konto ist das Konto, mit dem Profil Pilot gerade läuft. Bitte mit einem anderen Administratorkonto anmelden (z. B. dem lokalen Administrator) und dann wiederherstellen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Usmt.IsLoaded(sid))
            {
                MessageBox.Show(form, L.F("{0} ist gerade angemeldet. Bitte abmelden (oder den PC neu starten) und dann wiederherstellen.", newAcc), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (info != null && !info.Complete && MessageBox.Show(form, L.T("Die Sicherung wurde nicht abgeschlossen.\r\n\r\nTrotzdem wiederherstellen?"), Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (Usmt.HasProfile(sid) && MessageBox.Show(form, L.F("{0} hat auf diesem PC schon ein Profil. USMT führt die Daten mit dem vorhandenen Profil zusammen; Einstellungen und gleichnamige Dateien können dabei überschrieben werden.\r\n\r\nTrotzdem fortfahren?", newAcc), Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            bool hardlink = !File.Exists(Path.Combine(store, @"USMT\USMT.MIG"));
            bool encrypted = info != null && info.Encrypted && !hardlink;
            string password = encrypted ? _loadPassword.Text : null;
            if (encrypted && !ValidPassword(password))
            {
                MessageBox.Show(form, L.T("Die Sicherung ist verschlüsselt. Bitte das Kennwort eintragen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(form, L.F("USMT überträgt jetzt das Profil\r\nvon {0}\r\nauf {1}{2}.\r\n\r\nStarten?", oldAcc, newAcc, hardlink ? L.T(" (mit Hardlinks)") : ""), Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            string tools = _tools;
            await RunJob(Msg.Both("USMT wiederherstellen"), null, "Protokoll USMT Wiederherstellen.txt", job => Guarded(store, job, L.T("Nicht wiederhergestellt"), () =>
            {
                // nur geschützte Eingaben: auf NTFS/ReFS muss der ganze Speicher geschützt sein (bei Hardlinks gelten die
                // Nutzdateien mit mehreren Verknüpfungen als Daten des alten Profils); ohne Rechteverwaltung wird die
                // komprimierte Sicherung erst in den geschützten Arbeitsordner kopiert und dort geprüft
                bool acl = Protect.HasAcl(store);
                if (acl)
                {
                    job.Phase = L.T("Speicherort prüfen");
                    Msg problem = Protect.TreeProblem(store, hardlink && info != null && info.Hardlink, job.Token);
                    if (problem != null)
                    {
                        job.Error(problem);
                        return L.T("Nicht wiederhergestellt: Der Speicherort ist nicht durchgehend geschützt – Einzelheiten im Protokoll.");
                    }
                }
                else if (hardlink)
                {
                    job.Error(Msg.Both("Eine Sicherung mit Hardlinks kann nicht auf einem Datenträger ohne Rechteverwaltung liegen."));
                    return L.T("Nicht wiederhergestellt: Sicherung unvollständig.");
                }
                string work = Usmt.PrepareTools(tools, job);
                try
                {
                    string keyFile = encrypted ? WriteKeyFile(work, password) : null;
                    string useStore = acl ? store : StageStore(store, work, job);
                    if (useStore == null) return L.T("Nicht wiederhergestellt – Einzelheiten im Protokoll.");
                    if ((keyFile != null || !acl) && !Verify(work, useStore, keyFile, job))
                        return encrypted ? L.T("Nicht wiederhergestellt: Kennwort falsch oder Sicherung beschädigt – Einzelheiten im Protokoll.")
                                         : L.T("Nicht wiederhergestellt: Sicherung beschädigt – Einzelheiten im Protokoll.");
                    string configFile = StoreConfig(store, work, job);
                    string args = Usmt.Quote(useStore) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigDocs.xml")) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigApp.xml")) +
                        " " + Usmt.Quote("/mu:" + oldAcc + ":" + newAcc) +
                        " /c /v:5 " +
                        Usmt.Quote("/l:" + Path.Combine(work, "LoadState.log")) + " " +
                        Usmt.Quote("/progress:" + Path.Combine(work, "LoadState-Fortschritt.log")) +
                        (hardlink ? " /hardlink /nocompress" : "") +
                        (keyFile != null ? " /decrypt:" + Algorithm + " " + Usmt.Quote("/keyfile:" + keyFile) : "") +
                        (configFile != null ? " " + Usmt.Quote("/config:" + configFile) : "");
                    job.Phase = "LoadState";
                    int code = Usmt.Run(work, "loadstate.exe", args, Path.Combine(work, "LoadState-Fortschritt.log"), job);
                    if (code == Usmt.ErrorsSkipped)
                        job.Warn(Msg.Both("LoadState: {0}. Diese Dateien oder Einstellungen wurden nicht übernommen – Einzelheiten in Fehlerbericht.txt und LoadState.log (Schaltfläche „USMT-Protokolle“).", Usmt.ExitText(code)));
                    else if (code != 0)
                    {
                        job.Error(Msg.Both("LoadState: {0}.{1} Einzelheiten in Fehlerbericht.txt und LoadState.log (Schaltfläche „USMT-Protokolle“).", Usmt.ExitText(code), Usmt.ExitHint(code)));
                        return L.F("Wiederherstellen fehlgeschlagen ({0}) – Einzelheiten im Protokoll.", Usmt.ExitText(code));
                    }
                    job.Log(Msg.Both("Fertig."));
                    return L.F("Fertig: {0} kann sich jetzt anmelden{1}. Danach prüfen und Schritt 3 (Aufräumen) ausführen.", newAcc, code == Usmt.ErrorsSkipped ? L.T(" (einzelne Fehler übersprungen, siehe Protokoll)") : "");
                }
                finally { KeepLogs(work, "Wiederherstellen", job); Usmt.RemoveWork(work); }
            }));
        }

        /// <summary>Einträge eines USMT-Speichers, die Profil Pilot beim Aufräumen löschen darf (alles andere bleibt).</summary>
        private static readonly Regex OwnLeftover = new Regex(@"^(Profil Pilot USMT\.ini|Profil Pilot Bestand\.txt|Config\.xml)\.[0-9a-f]{32}\.neu$", RegexOptions.CultureInvariant, Rx.Timeout);

        private static bool OwnEntry(FileSystemInfo e)
        {
            bool dir = (e.Attributes & FileAttributes.Directory) != 0;
            if (dir) return e.Name.Equals("USMT", StringComparison.OrdinalIgnoreCase) && (e.Attributes & FileAttributes.ReparsePoint) == 0;
            if (e.Name.Equals(Usmt.InfoFile, StringComparison.OrdinalIgnoreCase) || e.Name.Equals("Config.xml", StringComparison.OrdinalIgnoreCase) ||
                e.Name.Equals(Usmt.StockFile, StringComparison.OrdinalIgnoreCase)) return true;
            try { return OwnLeftover.IsMatch(e.Name); }
            catch (RegexMatchTimeoutException) { return false; }
        }

        /// <summary>
        /// Weitere Inhalte, die nicht zur USMT-Sicherung gehören: im Speicherort alles außer den eigenen Einträgen, bei einer
        /// komprimierten Sicherung zusätzlich alles im Ordner „USMT“ außer USMT.MIG (Pfade relativ zum Speicherort).
        /// </summary>
        private static List<string> Foreign(string store, bool hardlink)
        {
            var list = new DirectoryInfo(store).EnumerateFileSystemInfos().Where(e => !OwnEntry(e)).Select(e => e.Name).ToList();
            string usmt = Path.Combine(store, "USMT");
            if (!hardlink && Directory.Exists(usmt) && !Paths.IsReparse(usmt))
                list.AddRange(new DirectoryInfo(usmt).EnumerateFileSystemInfos()
                    .Where(e => !(e.Name.Equals("USMT.MIG", StringComparison.OrdinalIgnoreCase) && (e.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0))
                    .Select(e => @"USMT\" + e.Name));
            return list;
        }

        /// <summary>
        /// Alle Einträge unter „USMT“ eines Hardlink-Speichers, relativ zum Speicherort, sortiert. Ordner enden auf „\“,
        /// Dateien tragen ihre Kennung („Pfad|Volume:Dateinummer“), damit eine ausgetauschte Datei gleichen Namens auffällt.
        /// single: Nutzdateien (USMT\File), deren Inhalt UsmtUtils endgültig löschen würde – gezählt je Dateikennung über
        /// den ganzen Speicher: Hat eine Datei nicht mehr Verknüpfungen, als im Speicher liegen, gibt es außerhalb (im
        /// Profil) keine mehr. Verknüpfungen werden nicht betreten (die Baumprüfung lehnt sie ohnehin ab).
        /// </summary>
        private static List<string> StockOf(string store, out List<string> single)
        {
            var list = new List<string>();
            single = new List<string>();
            string root = store.TrimEnd('\\');
            string payload = @"USMT\File\";
            var links = new Dictionary<string, uint>(StringComparer.Ordinal);   // Kennung -> Verknüpfungen insgesamt
            var inStore = new Dictionary<string, int>(StringComparer.Ordinal);  // Kennung -> Verknüpfungen im Speicher
            var firstPayload = new Dictionary<string, string>(StringComparer.Ordinal); // Kennung -> erste Nutzdatei
            var stack = new Stack<string>();
            stack.Push(Path.Combine(root, "USMT"));
            while (stack.Count > 0)
            {
                foreach (var e in new DirectoryInfo(stack.Pop()).EnumerateFileSystemInfos())
                {
                    string rel = e.FullName.Substring(root.Length + 1);
                    if ((e.Attributes & FileAttributes.Directory) != 0)
                    {
                        list.Add(rel + "\\");
                        if ((e.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(e.FullName);
                        continue;
                    }
                    string id;
                    uint total;
                    if (!Protect.FileId(e.FullName, out id, out total)) throw new MsgException(Msg.Both("Kennung von „{0}“ nicht lesbar.", e.FullName));
                    list.Add(rel + "|" + id);
                    links[id] = total;
                    int n;
                    inStore[id] = inStore.TryGetValue(id, out n) ? n + 1 : 1;
                    if (rel.StartsWith(payload, StringComparison.OrdinalIgnoreCase) && !firstPayload.ContainsKey(id)) firstPayload[id] = rel;
                }
            }
            foreach (var x in firstPayload)
                if (links[x.Key] <= inStore[x.Key]) single.Add(x.Value);
            single.Sort(StringComparer.OrdinalIgnoreCase);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }

        /// <summary>Beim Sichern festgehaltener Bestand (null = fehlt oder ungültig).</summary>
        private static HashSet<string> ReadStock(string store)
        {
            try
            {
                var fi = new FileInfo(Path.Combine(store, Usmt.StockFile));
                if (!fi.Exists || (fi.Attributes & FileAttributes.ReparsePoint) != 0) return null;
                var lines = SafeIo.ReadLines(fi.FullName, 256 * 1024 * 1024, System.Text.Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                if (lines == null) return null;
                return new HashSet<string>(lines.Where(x => x.Length > 0), StringComparer.OrdinalIgnoreCase);
            }
            catch { return null; }
        }

        /// <summary>
        /// Löschbestand, wie er dem Benutzer zur Bestätigung gezeigt wird: oberste Ebene des Speicherorts und Inhalt von
        /// „USMT“ (Dateien mit Größe und Änderungszeit); beim Hardlink-Speicher der ganze Baum unter „USMT“ mit Dateikennung
        /// (nicht Größe und Zeit – die Nutzdateien gehören zugleich zum Profil und dürfen sich ändern, gelöscht wird nur der Verweis).
        /// </summary>
        private static List<string> Snapshot(string store, bool hardlink)
        {
            List<string> single;
            return hardlink ? Snapshot(store, StockOf(store, out single)) : Snapshot(store, (List<string>)null);
        }

        /// <summary>Löschbestand aus der obersten Ebene und einem schon ermittelten Bestand unter „USMT“ (Hardlink), sonst wie oben.</summary>
        private static List<string> Snapshot(string store, List<string> hardlinkStock)
        {
            var list = new List<string>();
            foreach (var e in new DirectoryInfo(store).EnumerateFileSystemInfos()) list.Add(Entry(e, e.Name));
            if (hardlinkStock != null) list.AddRange(hardlinkStock);
            else
            {
                string usmt = Path.Combine(store, "USMT");
                foreach (var e in new DirectoryInfo(usmt).EnumerateFileSystemInfos()) list.Add(Entry(e, @"USMT\" + e.Name));
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        private static string Entry(FileSystemInfo e, string rel)
        {
            if ((e.Attributes & FileAttributes.Directory) != 0) return rel + "\\";
            var fi = (FileInfo)e;
            return rel + "|" + fi.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" +
                fi.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Hardlink-Speicher nur löschen, wenn er Profil Pilot gehört: als eigener Ordner nur für USMT angelegt, unter „USMT“
        /// liegt nichts, was nicht genau so (Pfad und Dateikennung) im beim Sichern festgehaltenen Bestand steht, und jede
        /// Nutzdatei hat noch eine weitere Verknüpfung (im Profil). Ergebnis: Grund oder null.
        /// </summary>
        private static Msg HardlinkOwned(string store)
        {
            List<string> snap;
            return HardlinkOwned(store, out snap);
        }

        /// <summary>
        /// Wie oben; snap = Löschbestand (Snapshot) aus demselben Durchlauf – so werten Bestandsvergleich und Prüfung der
        /// Verknüpfungen außerhalb des Speichers genau denselben Stand aus.
        /// </summary>
        private static Msg HardlinkOwned(string store, out List<string> snap)
        {
            snap = null;
            var info = UsmtInfo.Load(store);
            if (info == null || !info.Created)
                return Msg.Both("Den Speicherort hat nicht Profil Pilot als eigenen Ordner nur für USMT angelegt.");
            var stock = ReadStock(store);
            if (stock == null) return Msg.Both("Der beim Sichern festgehaltene Bestand ({0}) fehlt oder ist ungültig.", Usmt.StockFile);
            List<string> single;
            var now = StockOf(store, out single);
            snap = Snapshot(store, now);
            var extra = now.Where(x => !stock.Contains(x)).ToList();
            if (extra.Count > 0)
                return Msg.Both("Im Speicher liegen {0}, die USMT beim Sichern nicht so angelegt hat (z. B. „{1}“, neu oder ausgetauscht).", Paths.Count(extra.Count, "Eintrag", "Einträge"), extra[0].Split('|')[0]);
            if (single.Count > 0)
                return single.Count == 1 ? Msg.Both("{0} im Speicher hat keine weitere Verknüpfung mehr außerhalb des Speichers (z. B. „{1}“, etwa im Profil gelöscht); UsmtUtils würde ihren Inhalt endgültig löschen.", Paths.Count(single.Count, "Datei", "Dateien"), single[0])
                                         : Msg.Both("{0} im Speicher haben keine weitere Verknüpfung mehr außerhalb des Speichers (z. B. „{1}“, etwa im Profil gelöscht); UsmtUtils würde deren Inhalt endgültig löschen.", Paths.Count(single.Count, "Datei", "Dateien"), single[0]);
            return null;
        }

        /// <summary>
        /// Ist das eine vollständige USMT-Sicherung von Profil Pilot? Angaben (Profil Pilot USMT.ini) und Aufbau müssen
        /// zusammenpassen: Ordner „USMT“ vorhanden, und USMT.MIG genau dann, wenn die Angaben keinen Hardlink-Speicher nennen.
        /// Ergebnis: Grund oder null; hardlink = Art des Speichers.
        /// </summary>
        private static Msg StoreShape(string store, out bool hardlink)
        {
            hardlink = false;
            var info = UsmtInfo.Load(store);
            string usmt = Path.Combine(store, "USMT");
            if (info == null) return Msg.Both("Die Angaben von Profil Pilot ({0}) fehlen.", Usmt.InfoFile);
            if (!Directory.Exists(usmt) || Paths.IsReparse(usmt)) return Msg.Both("Der Unterordner „USMT“ fehlt.");
            hardlink = !File.Exists(Path.Combine(usmt, "USMT.MIG"));
            if (hardlink != info.Hardlink)
                return info.Hardlink ? Msg.Both("Laut Angaben ein Hardlink-Speicher, es liegt aber eine komprimierte Sicherung (USMT.MIG) darin.")
                                     : Msg.Both("Laut Angaben eine komprimierte Sicherung, USMT.MIG fehlt aber.");
            if (hardlink && (!Directory.Exists(Path.Combine(usmt, "File")) || Paths.IsReparse(Path.Combine(usmt, "File"))))
                return Msg.Both("Im Hardlink-Speicher fehlt der Datenbereich (USMT\\File).");
            return null;
        }

        /// <summary>
        /// „Speicher löschen“. Mit <paramref name="chosen"/> für einen bestimmten Ordner (alte Sicherung, nachdem die neue in
        /// <paramref name="newStore"/> fertig ist, siehe ScanAsync), sonst für den Speicherort aus Schritt 2. Ergebnis: true, wenn der Löschvorgang ohne Fehler lief.
        /// </summary>
        private async Task<bool> CleanAsync(string chosen = null, string newStore = null)
        {
            if (_main.Busy || _tools == null || !_elevated) return false;
            var form = FindForm();
            string store = PrepareStore(chosen ?? _loadStore.Text.Trim(), false);
            if (store == null) return false;
            if (Protect.HasAcl(store) && !Protect.IsProtected(store))
            {
                // mit Administratorrechten in einem Ordner löschen, den andere ändern können, wäre angreifbar (Umleitungen)
                MessageBox.Show(form, L.T("Diesen Ordner können auch normale Benutzer ändern. Profil Pilot löscht ihn deshalb nicht mit Administratorrechten.\r\n\r\nBitte den Ordner im Explorer selbst löschen."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            bool hardlink;
            Msg shape = StoreShape(store, out hardlink);
            if (shape != null)
            {
                MessageBox.Show(form, L.F("„{0}“ ist keine vollständige USMT-Sicherung von Profil Pilot:\r\n{1}\r\n\r\nProfil Pilot löscht den Ordner deshalb nicht. Bitte den Inhalt prüfen und den Ordner bei Bedarf selbst löschen.", store, shape),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            var foreign = Foreign(store, hardlink);
            if (hardlink && foreign.Count > 0)
            {
                // UsmtUtils /rd löscht immer den ganzen Ordner
                MessageBox.Show(form, L.F("Im Speicherort liegen außer der Sicherung noch {0} (z. B. „{1}“).\r\n\r\nEinen Hardlink-Speicher kann Profil Pilot nur als Ganzes löschen. Bitte diese Einträge erst an einen anderen Ort verschieben.", Paths.Count(foreign.Count, "weiterer Eintrag", "weitere Einträge"), foreign[0]), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            // konkreten Löschbestand erfassen; nach dem Sperren muss genau dieser Bestand noch vorliegen
            List<string> snapshot;
            Msg owned = null;
            Cursor = Cursors.WaitCursor;
            try
            {
                snapshot = await Task.Run(() =>
                {
                    if (hardlink) owned = HardlinkOwned(store);
                    return Snapshot(store, hardlink);
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, L.F("Der Inhalt des Speichers lässt sich nicht ermitteln: {0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally { Cursor = Cursors.Default; }
            if (owned != null)
            {
                MessageBox.Show(form, L.F("Diesen Hardlink-Speicher löscht Profil Pilot nicht automatisch:\r\n{0}\r\n\r\nUsmtUtils würde alles darin löschen. Bitte den Inhalt prüfen und den Speicher bei Bedarf selbst mit „usmtutils /rd“ entfernen.", owned),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            string question;
            if (hardlink)
            {
                int files = snapshot.Count(x => x.StartsWith(@"USMT\", StringComparison.OrdinalIgnoreCase) && !x.EndsWith("\\"));
                int dirs = snapshot.Count(x => x.StartsWith(@"USMT\", StringComparison.OrdinalIgnoreCase) && x.EndsWith("\\"));
                question = L.F("Der Hardlink-Speicher „{0}“ wird als Ganzes gelöscht (UsmtUtils):\r\n{1} in {2}, alle beim Sichern von USMT angelegt.\r\n\r\nDie Dateien selbst bleiben im Profil erhalten; gelöscht werden nur die Verweise im Speicher.", store, Paths.Count(files, "Datei", "Dateien"), Paths.Count(dirs, "Ordner", "Ordnern"));
            }
            else
            {
                question = L.F("Die USMT-Sicherung in „{0}“ wird gelöscht (USMT\\USMT.MIG, Angaben, Config.xml).", store) +
                    (foreign.Count == 0 ? "" : foreign.Count == 1
                        ? L.F("\r\n\r\n{0} (z. B. „{1}“) bleibt erhalten, und mit ihm die Ordner, in denen sie liegen.", Paths.Count(foreign.Count, "Weiterer Eintrag", "Weitere Einträge"), foreign[0])
                        : L.F("\r\n\r\n{0} (z. B. „{1}“) bleiben erhalten, und mit ihnen die Ordner, in denen sie liegen.", Paths.Count(foreign.Count, "Weiterer Eintrag", "Weitere Einträge"), foreign[0]));
            }
            if (MessageBox.Show(form, question + (newStore != null ? L.F("\r\n\r\nDas ist die bisherige Sicherung. Die neue ist fertig und liegt in „{0}“.", newStore)
                    : L.T("\r\n\r\nErst löschen, wenn sich das neue Konto angemeldet hat und alle Daten da sind.") + L.T("\r\n\r\nDie Sicherung ist danach endgültig weg – auch wenn eine spätere neue Sicherung abgebrochen wird oder scheitert.")) + L.T("\r\n\r\nJetzt löschen?"),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            string tools = _tools;
            bool ok = await RunJob(Msg.Both("USMT-Speicher löschen"), null, "Protokoll USMT Aufraeumen.txt", job => Guarded(store, job, L.T("Nicht gelöscht"), () =>
            {
                // nach dem Sperren erneut: Aufbau, fremde Inhalte und der ganze Baum (Rechte, keine Verknüpfungen)
                bool now;
                Msg problem = StoreShape(store, out now);
                if (problem == null && now != hardlink) problem = Msg.Both("Die Sicherung hat sich seit der Rückfrage geändert.");
                if (problem == null && hardlink) problem = HardlinkOwned(store);
                if (problem == null && !Snapshot(store, hardlink).SequenceEqual(snapshot, StringComparer.Ordinal))
                    problem = Msg.Both("Der Inhalt des Speichers hat sich seit der Rückfrage geändert. Bitte „Speicher löschen“ erneut wählen – Profil Pilot zeigt dann den aktuellen Umfang zur Bestätigung.");
                if (problem == null && Protect.HasAcl(store))
                {
                    job.Phase = L.T("Speicherort prüfen");
                    problem = Protect.TreeProblem(store, hardlink, job.Token);
                }
                if (problem != null) { job.Error(problem); return L.T("Nicht gelöscht – Einzelheiten im Protokoll."); }
                if (hardlink)
                {
                    string work = Usmt.PrepareTools(tools, job, false); // nur usmtutils, keine Regeldateien
                    try
                    {
                        // Bestand und Verknüpfungen im Profil unmittelbar vor dem Löschen noch einmal (nach der langen Baumprüfung
                        // und dem Bereitstellen von USMT): Fällt bis hierher eine Verknüpfung im Profil weg, bricht Profil Pilot ab
                        job.Phase = L.T("Bestand prüfen");
                        List<string> snap;
                        Msg last = HardlinkOwned(store, out snap);
                        if (last == null && !snap.SequenceEqual(snapshot, StringComparer.Ordinal))
                            last = Msg.Both("Der Inhalt des Speichers hat sich seit der Rückfrage geändert.");
                        if (last != null) { job.Error(last); return L.T("Nicht gelöscht – Einzelheiten im Protokoll."); }
                        int code = Usmt.Run(work, "usmtutils.exe", "/rd " + Usmt.Quote(store) + " /y", Path.Combine(work, "kein-fortschritt.log"), job);
                        if (code != 0) { job.Error(Msg.Both("UsmtUtils: {0}.{1}", Usmt.ExitText(code), Usmt.ExitHint(code))); return L.T("Löschen fehlgeschlagen – Einzelheiten im Protokoll."); }
                    }
                    finally { KeepLogs(work, "Aufraeumen", job); Usmt.RemoveWork(work); }
                    job.Log(Msg.Both("Gelöscht: {0}", store));
                    return L.T("Speicher gelöscht.");
                }
                // komprimierte Sicherung: nur die bekannten Dateien löschen, Ordner nur, wenn sie danach leer sind
                job.Phase = L.T("Löschen");
                string usmt = Path.Combine(store, "USMT");
                DeleteKnown(Path.Combine(usmt, "USMT.MIG"), job);
                if (!Directory.EnumerateFileSystemEntries(usmt).Any()) { Directory.Delete(usmt, false); job.Log(Msg.Both("Leeren Ordner gelöscht: {0}", usmt)); }
                foreach (var e in new DirectoryInfo(store).EnumerateFileSystemInfos()
                    .Where(x => (x.Attributes & FileAttributes.Directory) == 0 && OwnEntry(x)).ToList())
                    DeleteKnown(e.FullName, job);
                var rest = Foreign(store, false);
                if (rest.Count > 0)
                {
                    job.Log(Msg.Both("Weitere Einträge bleiben erhalten, deshalb bleiben auch ihre Ordner: {0}", string.Join(", ", rest.Take(10)) + (rest.Count > 10 ? " …" : "")));
                    return L.T("Sicherung gelöscht; weitere Inhalte und ihre Ordner bleiben erhalten.");
                }
                Directory.Delete(store, false);
                job.Log(Msg.Both("Leeren Ordner gelöscht: {0}", store));
                return L.T("Speicher gelöscht.");
            }));
            if (ok && (newStore == null || Paths.Same(_loadStore.Text.Trim(), store))) { _loadStore.Text = Directory.Exists(store) ? store : ""; ReadStore(); }
            return ok;
        }

        /// <summary>
        /// Halbfertige Sicherung nach einem gescheiterten oder abgebrochenen ScanState löschen. Nur für einen komprimierten
        /// Speicher, den Profil Pilot bei diesem Lauf frisch angelegt hat und der vor dem Start leer war (beides geprüft), und nur
        /// nach bestätigtem Ende von ScanState.
        /// - Ungeschützter Speicher (z. B. Medium ohne Rechteverwaltung): keine automatische Bereinigung, weil andere dort
        ///   parallel Dateien ablegen können, die sonst mitgelöscht würden.
        /// - Geschützter Speicher: nur die Dateien dieses Laufs (Angaben, ggf. Config.xml, USMT\USMT.MIG); alles andere bleibt,
        ///   Ordner nur, wenn sie danach leer sind.
        /// </summary>
        private static void RemoveFailedStore(string store, bool configWritten, Job job)
        {
            try
            {
                if (!Directory.Exists(store)) return;
                if (Paths.IsReparse(store)) { job.Warn(Msg.Both("Die unvollständige Sicherung wurde nicht gelöscht: „{0}“ ist eine Verknüpfung.", store)); return; }
                if (!Protect.IsProtected(store)) { job.Warn(Msg.Both("Die halbfertige Sicherung in {0} wurde nicht automatisch gelöscht, weil der Speicherort nicht geschützt ist (andere können dort Dateien ablegen). Bitte prüfen und von Hand löschen.", store)); return; }
                string usmt = Path.Combine(store, "USMT");
                bool usmtDir = Directory.Exists(usmt);
                if (usmtDir && Paths.IsReparse(usmt)) { job.Warn(Msg.Both("Die unvollständige Sicherung wurde nicht gelöscht: „{0}“ ist eine Verknüpfung. Bitte mit „Speicher löschen“ oder von Hand entfernen.", usmt)); return; }
                var known = new List<string> { Path.Combine(store, Usmt.InfoFile) };
                if (configWritten) known.Add(Path.Combine(store, "Config.xml"));
                if (usmtDir) known.Add(Path.Combine(usmt, "USMT.MIG"));
                foreach (string file in known) DeleteKnown(file, job);
                // was jetzt noch da ist, stammt nicht (eindeutig) von diesem Lauf: stehen lassen
                string rest = null;
                if (usmtDir)
                {
                    rest = Directory.EnumerateFileSystemEntries(usmt).FirstOrDefault();
                    if (rest == null) Directory.Delete(usmt, false);
                }
                if (rest == null) rest = Directory.EnumerateFileSystemEntries(store).FirstOrDefault();
                if (rest != null)
                {
                    job.Warn(Msg.Both("Halbfertige Sicherung in {0} nur teilweise gelöscht: Es liegen dort Einträge, die nicht von diesem Lauf stammen (z. B. {1}); sie bleiben stehen.", store, rest));
                    return;
                }
                Directory.Delete(store, false);
                job.Log(Msg.Both("Unvollständige Sicherung gelöscht, der Platz ist wieder frei: {0}", store));
            }
            catch (Exception ex)
            {
                job.Warn(Msg.Both("Die unvollständige Sicherung in „{0}“ ließ sich nicht ganz löschen ({1}). Bitte mit „Speicher löschen“ oder von Hand entfernen.", store, Msg.Of(ex)));
            }
        }

        /// <summary>Eine bekannte Datei der Sicherung löschen (keine Verknüpfung, schreibgeschützt aufheben).</summary>
        private static void DeleteKnown(string file, Job job)
        {
            var fi = new FileInfo(file);
            if (!fi.Exists) return;
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) throw new MsgException(Msg.Both("„{0}“ ist eine Verknüpfung.", file));
            if ((fi.Attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
            job.Log(Msg.Both("Gelöscht: {0}", file));
        }
    }
}
