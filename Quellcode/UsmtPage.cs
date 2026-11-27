// Profil Pilot – Seite „Komplettes Profil (USMT)“
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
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
        private string _tools;
        private readonly WrapLabel _toolInfo, _adminInfo, _scanInfo, _loadInfo, _cleanInfo;
        private readonly ModernButton _toLocal, _install;
        private readonly LinkLabel _license;
        private readonly ModernButton _toolRefresh, _elevate, _profileSelect, _scanPick, _scope, _scanStart, _loadPick, _check, _loadStart, _clean, _cancel, _openLog;
        private readonly ModernTextBox _scanStore, _loadStore, _oldAccount, _newAccount, _password, _password2, _loadPassword;
        private readonly ModernCheck _hardlink, _encrypt;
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

        public UsmtPage(MainForm main, float scale, string preselectSid) : base(scale, "Komplettes Profil (USMT)")
        {
            _main = main;

            // ---------- USMT ----------
            _toolInfo = new WrapLabel();
            _toolRefresh = Button("Erneut suchen", MenuHelper.Refresh, false);
            _toolRefresh.Click += (s, e) => FindTools();
            _toLocal = Button("Neben Profil Pilot speichern", MenuHelper.Save, false);
            _tip.SetToolTip(_toLocal, "USMT aus dem installierten Windows ADK in den Ordner „USMT“ neben Profil Pilot kopieren (z. B. auf den USB-Stick)");
            _toLocal.Click += async (s, e) => await CopyToLocalAsync();
            _install = Button("USMT von Microsoft installieren", MenuHelper.Download, false);
            _tip.SetToolTip(_install, "Den Installer des Windows ADK bei Microsoft laden und daraus nur USMT installieren (braucht Internet und Administratorrechte)");
            _install.Click += async (s, e) => await InstallAsync();
            _license = new LinkLabel
            {
                Text = "Windows ADK: Download-Seite und Lizenzbedingungen von Microsoft",
                AutoSize = true,
                BackColor = Ui.Card,
                LinkColor = Ui.AccentText,
                ActiveLinkColor = Ui.AccentText,
                VisitedLinkColor = Ui.AccentText,
                LinkBehavior = LinkBehavior.HoverUnderline
            };
            _license.LinkClicked += (s, e) => Shell.OpenUrl(Usmt.AdkPage);
            var tools = AddCard("USMT (User State Migration Tool von Microsoft)", (x, y, w) =>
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
                    ? "Profil Pilot läuft mit Administratorrechten als " + CurrentUser.Name + "."
                    : "USMT braucht Administratorrechte. Profil Pilot startet dafür neu; Windows fragt nach der Zustimmung bzw. nach einem Administratorkonto."
            };
            _elevate = Button("Als Administrator neu starten", MenuHelper.Shield, true);
            _elevate.Visible = !_elevated;
            _elevate.Click += (s, e) => _main.RestartElevated(_selected != null ? _selected.Sid : CurrentUser.Sid);
            var admin = AddCard("Administratorrechte", (x, y, w) =>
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

            // ---------- 1. Sichern ----------
            var lProfile = MakeLabel("Profil", true);
            var lScanStore = MakeLabel("Speicherort", true);
            _profileSelect = new ModernButton("Profil wählen …", '\0', false, k) { DropDown = true, Margin = Padding.Empty, HeightUnits = 32 };
            _profileSelect.UpdateSize();
            _profileSelect.Click += (s, e) => ShowProfileMenu();
            _scanStore = new ModernTextBox(k);
            _scanStore.Box.TextChanged += (s, e) => UpdateScanInfo();
            _scanPick = PickButton(_scanStore, "Speicherort für die USMT-Sicherung wählen");
            _hardlink = new ModernCheck("Hardlinks verwenden (schnell, braucht kaum Platz; nur auf demselben Laufwerk wie das Profil)", k) { BackColor = Ui.Card, Checked = true };
            _hardlink.CheckedChanged += (s, e) => { UpdateEncryption(); UpdateScanInfo(); };
            _encrypt = new ModernCheck("Sicherung mit Kennwort verschlüsseln (AES-256; z. B. für eine externe Festplatte)", k) { BackColor = Ui.Card };
            _encrypt.CheckedChanged += (s, e) => { UpdateEncryption(); UpdateScanInfo(); };
            _lPassword = MakeLabel("Kennwort", true);
            _lPassword2 = MakeLabel("Wiederholen", true);
            _password = new ModernTextBox(k) { Password = true };
            _password2 = new ModernTextBox(k) { Password = true };
            _tip.SetToolTip(_password.Box, "8 bis 256 Zeichen: Buchstaben (ohne Umlaute), Ziffern und Sonderzeichen, keine Leerzeichen und keine Anführungszeichen");
            _scope = Button("Umfang festlegen …", MenuHelper.Settings, false);
            _tip.SetToolTip(_scope, "USMT ermittelt, welche Programme und Windows-Einstellungen es auf diesem PC übertragen kann; einzelne Bereiche lassen sich abwählen");
            _scope.Click += async (s, e) => await ScopeAsync();
            _scanInfo = new WrapLabel { ForeColor = Ui.Muted };
            _scanStart = Button("Profil sichern", MenuHelper.Upload, true);
            _scanStart.Click += async (s, e) => await ScanAsync();
            var scan = AddCard("1. Profil sichern (im alten Konto bzw. in der alten Domäne)", (x, y, w) =>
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
            scan.Controls.AddRange(new Control[] { lProfile, _profileSelect, lScanStore, _scanStore, _scanPick, _hardlink, _encrypt, _lPassword, _password,
                _lPassword2, _password2, _scanInfo, _scanStart, _scope });

            // ---------- 2. Wiederherstellen ----------
            var lLoadStore = MakeLabel("Speicherort", true);
            var lOld = MakeLabel("Altes Konto", true);
            var lNew = MakeLabel("Neues Konto", true);
            _loadStore = new ModernTextBox(k);
            _loadStore.Box.TextChanged += (s, e) => { _loadTimer.Stop(); _loadTimer.Start(); };
            _loadTimer.Tick += (s, e) => { _loadTimer.Stop(); ReadStore(); };
            _loadPick = PickButton(_loadStore, "USMT-Sicherung wählen (Ordner mit „USMT“)");
            _oldAccount = new ModernTextBox(k);
            _newAccount = new ModernTextBox(k);
            _tip.SetToolTip(_newAccount.Box, "Konto in der neuen Domäne, z. B. NEUEDOMAENE\\mmuster");
            _lLoadPassword = MakeLabel("Kennwort", true);
            _loadPassword = new ModernTextBox(k) { Password = true };
            _tip.SetToolTip(_loadPassword.Box, "Kennwort, mit dem die Sicherung verschlüsselt wurde");
            _loadInfo = new WrapLabel { ForeColor = Ui.Muted };
            _check = Button("Konto prüfen", MenuHelper.Search, false);
            _check.Click += (s, e) => CheckAccount(true);
            _loadStart = Button("Profil wiederherstellen", MenuHelper.Download, true);
            _loadStart.Click += async (s, e) => await LoadAsync();
            var load = AddCard("2. Profil wiederherstellen (in der neuen Domäne, bevor sich das neue Konto anmeldet)", (x, y, w) =>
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

            // ---------- 3. Aufräumen ----------
            _cleanInfo = new WrapLabel
            {
                ForeColor = Ui.Muted,
                Text = "Erst, wenn sich das neue Konto angemeldet hat und alles da ist: Speicher (Ordner aus Schritt 2) löschen. " +
                       "Bei Hardlinks bleiben die Dateien im Profil erhalten; nur der Speicher verschwindet."
            };
            _clean = Button("Speicher löschen", MenuHelper.Delete, false);
            _clean.Click += async (s, e) => await CleanAsync();
            var clean = AddCard("3. Aufräumen", (x, y, w) =>
            {
                _cleanInfo.Location = new Point(x, y);
                y += _cleanInfo.Fit(w) + S(12);
                _clean.Location = new Point(x, y);
                return y + _clean.Height;
            });
            clean.Controls.Add(_cleanInfo);
            clean.Controls.Add(_clean);

            // ---------- Ablauf ----------
            _run = new RunView(k);
            _cancel = Button("Abbrechen", MenuHelper.Cancel, false);
            _cancel.Enabled = false;
            _cancel.Click += (s, e) =>
            {
                if (_job == null) return;
                if (MessageBox.Show(FindForm(), "USMT jetzt beenden?\r\n\r\nDie Sicherung bzw. das neue Profil ist dann unvollständig.", Ui.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                _job.Cts.Cancel();
                _cancel.Enabled = false;
                _run.SetStatus("Wird abgebrochen …", Ui.Muted);
            };
            _openLog = Button("Protokoll öffnen", MenuHelper.Document, false);
            _openLog.Visible = false;
            _openLog.Click += (s, e) => { if (!string.IsNullOrEmpty(_lastLog) && File.Exists(_lastLog)) Ui.Open(_lastLog); };
            _openUsmtLogs = Button("USMT-Protokolle", MenuHelper.Folder, false);
            _openUsmtLogs.Visible = false;
            _tip.SetToolTip(_openUsmtLogs, "Protokolle von ScanState, LoadState und UsmtUtils (nur für Administratoren beschreibbar, unter %ProgramData%)");
            _openUsmtLogs.Click += (s, e) => ShowUsmtLogs();
            var run = AddCard("Ablauf", (x, y, w) =>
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
            if (Visible && !_profilesLoaded) LoadProfiles();
        }

        private async void LoadProfiles()
        {
            _profilesLoaded = true;
            _profileSelect.Text = "Profile werden gelesen …";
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
            var b = new ModernButton("Auswählen …", MenuHelper.Folder, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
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
                _toolInfo.Text = "USMT wurde nicht gefunden. USMT gehört zum kostenlosen Windows ADK von Microsoft und wird nicht mit Profil Pilot verteilt:\r\n" +
                    "1.  Auf einem eigenen PC das Windows ADK installieren, nur mit „User State Migration Tool (USMT)“.\r\n" +
                    "2.  Den Ordner „C:\\Program Files (x86)\\Windows Kits\\10\\Assessment and Deployment Kit\\User State Migration Tool\\amd64“ " +
                    "als „USMT“ neben Profil Pilot kopieren (z. B. auf den USB-Stick).";
                _toolInfo.ForeColor = Ui.Text;
            }
            else
            {
                _toolInfo.Text = "Gefunden: " + _tools + "\r\nVersion " + Usmt.Version(_tools) +
                    ". Vor jedem Lauf kopiert Profil Pilot USMT in einen geschützten Ordner und prüft die Signaturen von Microsoft.";
                _toolInfo.ForeColor = Ui.Muted;
            }
            if (_tools == null)
                _toolInfo.Text += "\r\n\r\nOder hier: „USMT von Microsoft installieren“ lädt den Installer des Windows ADK direkt bei Microsoft und installiert daraus nur USMT. " +
                    "Danach kann „Neben Profil Pilot speichern“ es auf den Stick kopieren.";
            // auf den Stick übernehmen: nur, wenn auf diesem PC ein Windows ADK mit USMT installiert ist
            _toLocal.Visible = Usmt.AdkInstalled;
            _install.Visible = !Usmt.AdkInstalled;
            UpdateState();
        }

        private void UpdateState()
        {
            bool ok = _tools != null && _elevated && _job == null && !_main.Busy;
            _scanStart.Enabled = ok && _selected != null;
            _scope.Enabled = ok;
            _loadStart.Enabled = ok;
            _check.Enabled = _job == null;
            _clean.Enabled = ok;
            _toLocal.Enabled = _job == null && !_main.Busy;
            _install.Enabled = _elevated && _job == null && !_main.Busy;
            _tip.SetToolTip(_install, _elevated
                ? "Den Installer des Windows ADK bei Microsoft laden und daraus nur USMT installieren (braucht Internet)"
                : "Braucht Administratorrechte: erst „Als Administrator neu starten“");
            _profileSelect.Enabled = _job == null;
            foreach (var c in new Control[] { _scanStore, _scanPick, _hardlink, _password, _password2, _loadStore, _loadPick, _oldAccount, _newAccount, _loadPassword }) c.Enabled = _job == null;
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
            if (_profiles.Count == 0) menu.Items.Add(b.Info("Keine Benutzerprofile gefunden"));
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _profileSelect, new Point(0, _profileSelect.Height));
        }

        private void SelectProfile(LocalProfile p)
        {
            _selected = p;
            _profileSelect.Text = p == null ? "Profil wählen …" : p.Display;
            _tip.SetToolTip(_profileSelect, p == null ? "" : p.Display + "\r\nSID " + p.Sid);
            UpdateScanInfo();
        }

        private void UpdateScanInfo()
        {
            if (_scanInfo == null || _hardlink == null || _encrypt == null) return;
            string store = _scanStore.Text.Trim();
            string text;
            Color color = Ui.Muted;
            if (_selected == null) text = "Bitte das Profil wählen, das gesichert werden soll.";
            else
            {
                string profileRoot = Path.GetPathRoot(_selected.Path);
                bool sameDrive = store.Length > 1 && string.Equals(SafeRoot(store), profileRoot, StringComparison.OrdinalIgnoreCase);
                if (_hardlink.Checked && store.Length > 0 && !sameDrive)
                {
                    text = "Hardlinks gehen nur auf dem Laufwerk des Profils (" + profileRoot.TrimEnd('\\') + "). Bitte dort einen Ordner wählen oder Hardlinks ausschalten.";
                    color = Ui.Red;
                }
                else if (_hardlink.Checked)
                    text = "Gut für den Domänenwechsel auf demselben PC: Die Dateien bleiben, wo sie sind, und werden nur verknüpft. " +
                           "Den Speicherort nicht löschen, bis Schritt 2 erledigt ist.";
                else
                    text = "Die Daten werden in den Speicherort kopiert (z. B. auf eine externe Festplatte, für einen anderen PC). " +
                           "Dort muss genug Platz für das ganze Profil sein.";
                if (_encrypt.Checked)
                    text += "\r\nOhne das Kennwort lässt sich die Sicherung nicht wiederherstellen – bitte gut aufbewahren.";
                text += "\r\nUmfang: " + (_config == null ? "alles, was USMT kennt (Dateien, Programme, Windows-Einstellungen)."
                    : ConfigDialog.Deselected(_config) == 0 ? "alles (angepasst, nichts abgewählt)." : ConfigDialog.Deselected(_config) + " Bereich(e) abgewählt.");
                if (_selected.Loaded && Paths.Same(_selected.Path, CurrentUser.Profile))
                    text += "\r\nDas ist das Profil, mit dem Sie gerade angemeldet sind. Bitte alle Programme schließen.";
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
            if (store.Length == 0) SetLoadInfo("Bitte den Speicherort der USMT-Sicherung wählen.", Ui.Muted);
            else if (!Directory.Exists(store)) SetLoadInfo("Den Ordner gibt es nicht.", Ui.Red);
            else if (!Directory.Exists(Path.Combine(store, "USMT"))) SetLoadInfo("In diesem Ordner liegt keine USMT-Sicherung (Unterordner „USMT“ fehlt).", Ui.Red);
            else if (info == null) SetLoadInfo("USMT-Sicherung gefunden (ohne Angaben von Profil Pilot). Bitte das alte Konto eintragen.", Ui.Muted);
            else
            {
                SetLoadInfo("Gesichert: " + info.Account + " auf " + info.Computer + " am " + info.Date.ToString("dd.MM.yyyy HH:mm") + " Uhr" +
                    (info.Hardlink ? " · mit Hardlinks" : "") + (info.Encrypted ? " · verschlüsselt" : "") + (info.Config ? " · Umfang angepasst" : "") +
                    (info.Complete ? "" : "\r\nDie Sicherung wurde nicht abgeschlossen."), info.Complete ? Ui.Muted : Ui.Red);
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
                if (loud) MessageBox.Show(FindForm(), "Bitte das neue Konto als DOMÄNE\\Benutzer eintragen, z. B. NEUEDOMAENE\\mmuster.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            Cursor = Cursors.WaitCursor;
            string sid;
            try { sid = Usmt.SidOf(acc); }
            finally { Cursor = Cursors.Default; }
            if (sid == null)
            {
                if (loud) MessageBox.Show(FindForm(), "Das Konto „" + acc + "“ wurde nicht gefunden.\r\n\r\nIst der PC schon in der neuen Domäne und der Domänencontroller erreichbar?",
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string state = Usmt.IsLoaded(sid) ? "ist gerade angemeldet – bitte abmelden" : Usmt.HasProfile(sid) ? "hat auf diesem PC schon ein Profil" : "hat noch kein Profil auf diesem PC (gut)";
            if (loud) MessageBox.Show(FindForm(), "Konto gefunden: " + acc + "\r\n" + sid + "\r\n\r\nDas Konto " + state + ".", Ui.AppName, MessageBoxButtons.OK,
                Usmt.IsLoaded(sid) ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
            return sid;
        }

        // ================================================================== Speicherort prüfen

        /// <summary>
        /// Speicherort vorbereiten bzw. prüfen. Neu angelegt wird er nur für Administratoren und SYSTEM; ein vorhandener
        /// Ordner muss ebenso geschützt sein. Auf Datenträgern ohne Rechteverwaltung (exFAT, FAT32) nur nach Rückfrage.
        /// Ergebnis: vollständiger Pfad oder null.
        /// </summary>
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
                MessageBox.Show(form, "Bitte als Speicherort einen Ordner angeben (nicht das Laufwerk selbst), z. B. C:\\USMT-Speicher.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string parent = Path.GetDirectoryName(store);
            if (parent == null || !Directory.Exists(parent) || !Paths.SafeToTouch(parent))
            {
                MessageBox.Show(form, "Der Speicherort muss auf einem lokalen Laufwerk liegen, und der übergeordnete Ordner muss vorhanden sein (ohne Verknüpfungen).",
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            if (!Directory.Exists(store))
            {
                if (!create)
                {
                    MessageBox.Show(form, "Den Ordner „" + store + "“ gibt es nicht.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                if (Protect.HasAcl(store))
                {
                    try { Protect.CreateDir(store, false); }
                    catch (Exception ex)
                    {
                        MessageBox.Show(form, "Der Ordner konnte nicht angelegt werden.\r\n\r\n" + ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return null;
                    }
                    if (!Protect.IsProtected(store))
                    {
                        MessageBox.Show(form, "Der neue Ordner ist nicht wie erwartet geschützt. Bitte einen anderen Speicherort wählen.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return null;
                    }
                    return store;
                }
                if (!ConfirmNoAcl(store)) return null;
                Directory.CreateDirectory(store);
                return store;
            }
            if (Paths.IsReparse(store))
            {
                MessageBox.Show(form, "Der Speicherort ist eine Verknüpfung. Bitte den eigentlichen Ordner angeben.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            // vorhandener Ordner: der Ordner selbst muss geschützt sein; seinen ganzen Inhalt prüft der Vorgang danach
            // (Protect.TreeProblem). Ohne Rechteverwaltung (exFAT, FAT32) gibt es keine Verknüpfungen; zum Wiederherstellen
            // kopiert Profil Pilot die Sicherung dann erst in einen geschützten Bereich.
            if (Protect.IsProtected(store)) return store;
            if (!Protect.HasAcl(store)) return ConfirmNoAcl(store) ? store : null;
            MessageBox.Show(form, create
                ? "Diesen Ordner können auch normale Benutzer ändern. Bitte einen neuen Ordner angeben – Profil Pilot legt ihn geschützt an."
                : "Diesen Ordner können auch normale Benutzer ändern. Wer die Sicherung verändert, könnte bestimmen, was USMT mit Administratorrechten " +
                  "auf diesen PC schreibt. Profil Pilot verwendet deshalb nur Sicherungen aus geschützten Ordnern (so legt Schritt 1 sie an) oder " +
                  "von einem Datenträger ohne Rechteverwaltung (exFAT, FAT32; dann wird die Sicherung vorher in einen geschützten Bereich kopiert).",
                Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }

        private bool ConfirmNoAcl(string store)
        {
            return MessageBox.Show(FindForm(), "„" + store + "“ liegt auf einem Datenträger ohne Rechteverwaltung (z. B. exFAT oder FAT32). " +
                "Jeder mit Zugriff auf den Datenträger kann die Sicherung lesen und verändern.\r\n\r\nTrotzdem verwenden?", Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        // ================================================================== Ablauf

        private async Task<bool> RunJob(string title, string folder, string logName, Func<Job, string> work)
        {
            var job = new Job { Folder = folder };
            _job = job;
            _main.SetJob(job);
            UpdateState();
            _openLog.Visible = false;
            _openUsmtLogs.Visible = false;
            _usmtLogs = null;
            _cancel.Enabled = true;
            _run.Start(job);
            job.Log("Profil Pilot " + AppInfo.Version + " – " + title);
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
                job.Log("Abgebrochen.");
                result = "Abgebrochen.";
                color = Ui.Red;
            }
            catch (Exception ex)
            {
                job.Error(ex.Message);
                result = title + " fehlgeschlagen: " + ex.Message;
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
        /// Protokolle des letzten Laufs zur Auswahl; geöffnet im Editor. Der Ordner ist nur für Administratoren lesbar –
        /// der Editor läuft deshalb wie Profil Pilot mit Administratorrechten (der Explorer liefe ohne und böte an, die
        /// Rechte des Ordners zu ändern).
        /// </summary>
        private void ShowUsmtLogs()
        {
            string dir = _usmtLogs;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            string[] files;
            try { files = Directory.GetFiles(dir, "*.log"); }
            catch { return; }
            if (files.Length == 0) return;
            var b = new ModernMenuBuilder(FindForm());
            var menu = b.CreateMenu();
            foreach (string f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                string file = f;
                menu.Items.Add(b.Item(Path.GetFileName(file), MenuHelper.Document, () => Shell.OpenText(file)));
            }
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _openUsmtLogs, new Point(0, _openUsmtLogs.Height), ToolStripDropDownDirection.BelowRight);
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
                ? "Neben Profil Pilot liegt schon ein Ordner „USMT“ (Version " + Usmt.Version(dst) + ").\r\n\r\nDurch USMT " + Usmt.Version(Usmt.AdkPath) + " aus dem Windows ADK ersetzen?"
                : "USMT " + Usmt.Version(Usmt.AdkPath) + " aus dem Windows ADK nach\r\n" + dst + "\r\nkopieren?";
            if (MessageBox.Show(form, question, Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                Directory.Exists(dst) ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            await RunJob("USMT neben Profil Pilot speichern", null, "Protokoll USMT speichern.txt", job =>
            {
                Usmt.CopyToLocal(job);
                return "Fertig: USMT liegt jetzt neben Profil Pilot.";
            });
            FindTools();
        }

        private async Task InstallAsync()
        {
            if (_main.Busy || !_elevated || Usmt.AdkInstalled) return;
            if (MessageBox.Show(FindForm(), "Profil Pilot lädt jetzt den Installer des Windows ADK direkt bei Microsoft herunter, prüft die Signatur und installiert daraus " +
                "nur das User State Migration Tool. Dafür braucht der PC Internet.\r\n\r\nEs gelten die Lizenzbedingungen von Microsoft für das Windows ADK " +
                "(Link „Download-Seite und Lizenzbedingungen“). Entfernen lässt es sich später unter Einstellungen › Apps („Windows Assessment and Deployment Kit“).\r\n\r\n" +
                "Lizenzbedingungen annehmen und installieren?", Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await RunJob("USMT installieren", null, "Protokoll USMT installieren.txt", job =>
            {
                string work = Usmt.NewWorkFolder();
                try
                {
                    Usmt.DownloadAdkSetup(work, job);
                    job.Phase = "Installieren (nur USMT)";
                    job.SetTotal(0, 0);
                    int code = Usmt.Run(work, "adksetup.exe", "/quiet /norestart /ceip off /features OptionId.UserStateMigrationTool",
                        Path.Combine(work, "kein-fortschritt.log"), job);
                    if (code != 0 && code != 3010)
                    {
                        job.Error("ADK-Setup: Rückgabewert " + code + ". Das Protokoll von ADK-Setup liegt unter %TEMP%\\adk.");
                        return "Installation fehlgeschlagen – Einzelheiten im Protokoll.";
                    }
                    if (!Usmt.AdkInstalled)
                    {
                        job.Error("ADK-Setup meldet Erfolg, USMT wurde aber nicht gefunden: " + Usmt.AdkPath);
                        return "USMT wurde nicht gefunden.";
                    }
                    if (code == 3010) job.Warn("Windows möchte neu starten, um die Installation abzuschließen.");
                    job.Log("USMT installiert: " + Usmt.AdkPath + " (Version " + Usmt.Version(Usmt.AdkPath) + ")");
                    return "Fertig: USMT ist installiert.";
                }
                finally { Usmt.RemoveWork(work); }
            });
            FindTools();
        }

        /// <summary>Config.xml von ScanState erzeugen lassen (/genconfig) und die Bereiche zur Auswahl anzeigen.</summary>
        private async Task ScopeAsync()
        {
            if (_main.Busy || _tools == null || !_elevated) return;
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
            bool ok = await RunJob("USMT-Umfang ermitteln", null, "Protokoll USMT Umfang.txt", job =>
            {
                string work = Usmt.PrepareTools(tools, job);
                try
                {
                    string file = Path.Combine(work, "Config.xml");
                    job.Phase = "Programme und Einstellungen ermitteln";
                    job.SetTotal(0, 0);
                    int code = Usmt.Run(work, "scanstate.exe", Usmt.Quote("/genconfig:" + file) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigDocs.xml")) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigApp.xml")) +
                        " /v:5 " + Usmt.Quote("/l:" + Path.Combine(work, "GenConfig.log")), Path.Combine(work, "kein-fortschritt.log"), job);
                    if (code != 0 || !File.Exists(file))
                    {
                        job.Error("ScanState /genconfig: " + Usmt.ExitText(code));
                        return "Umfang konnte nicht ermittelt werden – Einzelheiten im Protokoll.";
                    }
                    if (new FileInfo(file).Length > 16L * 1024 * 1024) throw new InvalidDataException("Config.xml ist ungewöhnlich groß.");
                    xml = File.ReadAllText(file);
                    return "Umfang ermittelt.";
                }
                finally { KeepLogs(work, "Umfang", job); Usmt.RemoveWork(work); }
            });
            if (!ok || xml == null) return;
            XmlDocument doc;
            try { doc = ConfigDialog.Parse(xml); }
            catch (Exception ex)
            {
                MessageBox.Show(form, "Die Config.xml von USMT konnte nicht gelesen werden.\r\n\r\n" + ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            job.Phase = "Sicherung in einen geschützten Bereich kopieren";
            string mig = Path.Combine(store, @"USMT\USMT.MIG");
            var fi = new FileInfo(mig);
            if (!fi.Exists) { job.Error("USMT.MIG fehlt."); return null; }
            long free = Paths.FreeSpace(work);
            if (free >= 0 && free < fi.Length + 1024L * 1024 * 1024)
            {
                job.Error("Auf dem Systemlaufwerk ist zu wenig Platz, um die Sicherung vorher in einen geschützten Bereich zu kopieren (" +
                    Paths.Size(fi.Length) + " nötig, " + Paths.Size(free) + " frei).");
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
            job.Log("Sicherung in den geschützten Arbeitsordner kopiert (" + Paths.Size(fi.Length) + ").");
            return staged;
        }

        /// <summary>Config.xml aus dem Speicherort sicher lesen und in den Arbeitsordner schreiben. Ergebnis: Pfad oder null.</summary>
        private static string StoreConfig(string store, string work, Job job)
        {
            string file = Path.Combine(store, "Config.xml");
            if (!File.Exists(file)) return null;
            if (Paths.IsReparse(file) || new FileInfo(file).Length > 16L * 1024 * 1024) throw new InvalidDataException("Config.xml im Speicherort ist ungültig.");
            var doc = ConfigDialog.Parse(File.ReadAllText(file));
            string copy = Path.Combine(work, "Config.xml");
            ConfigDialog.Save(doc, copy);
            job.Log("Umfang aus Config.xml: " + ConfigDialog.Deselected(doc) + " Bereich(e) abgewählt.");
            return copy;
        }

        /// <summary>Sicherung prüfen (UsmtUtils /verify). Ergebnis: true, wenn USMT keine Fehler meldet.</summary>
        private static bool Verify(string work, string store, string keyFile, Job job)
        {
            job.Phase = "Sicherung prüfen";
            job.SetTotal(0, 0);
            string args = "/verify:summary " + Usmt.Quote(Path.Combine(store, @"USMT\USMT.MIG")) +
                " " + Usmt.Quote("/l:" + Path.Combine(work, "UsmtUtils-Pruefung.log"));
            if (keyFile != null) args += " /decrypt:" + Algorithm + " " + Usmt.Quote("/keyfile:" + keyFile);
            int code = Usmt.Run(work, "usmtutils.exe", args, Path.Combine(work, "kein-fortschritt.log"), job);
            if (code != 0)
            {
                job.Error("Prüfung der Sicherung: " + Usmt.ExitText(code) + ". Die Sicherung ist möglicherweise beschädigt.");
                return false;
            }
            job.Log("Sicherung geprüft: keine Fehler.");
            return true;
        }

        /// <summary>Größe des Profils grob ermitteln und mit dem freien Platz am Speicherort vergleichen (ohne Hardlinks).</summary>
        private bool EnoughSpace(string profilePath, string store, Job job)
        {
            job.Phase = "Größe des Profils ermitteln";
            long bytes;
            int files, cloud;
            Copier.Measure(profilePath, null, job.Token, out bytes, out files, out cloud);
            long free = Paths.FreeSpace(store);
            job.Log("Profil: etwa " + Paths.Size(bytes) + " in " + files + " Dateien; frei am Speicherort: " + (free >= 0 ? Paths.Size(free) : "unbekannt") + ".");
            if (free < 0 || free >= bytes + 512L * 1024 * 1024) return true;
            string text = "Am Speicherort sind nur " + Paths.Size(free) + " frei; das Profil ist etwa " + Paths.Size(bytes) + " groß.\r\n\r\n" +
                "USMT komprimiert die Daten, oft reicht es trotzdem nicht. Bricht USMT wegen Platzmangel ab, ist die Sicherung unbrauchbar.\r\n\r\nTrotzdem sichern?";
            var answer = (DialogResult)Invoke(new Func<DialogResult>(() => MessageBox.Show(FindForm(), text, Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)));
            if (answer == DialogResult.Yes) { job.Warn("Wenig Platz am Speicherort – trotzdem gesichert."); return true; }
            return false;
        }

        private async Task ScanAsync()
        {
            if (_main.Busy || _tools == null || !_elevated || _selected == null) return;
            var form = FindForm();
            var profile = _selected;
            if (string.IsNullOrEmpty(profile.Account) || !Usmt.ValidAccount(profile.Account))
            {
                MessageBox.Show(form, "Das Konto dieses Profils lässt sich nicht auflösen (z. B. weil der PC die alte Domäne nicht mehr erreicht). " +
                    "Bitte in der alten Domäne sichern.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            bool hardlink = _hardlink.Checked;
            bool encrypt = _encrypt.Checked && !hardlink;
            string password = null;
            if (encrypt)
            {
                password = _password.Text;
                if (!ValidPassword(password))
                {
                    MessageBox.Show(form, "Das Kennwort muss 8 bis 256 Zeichen lang sein: Buchstaben ohne Umlaute, Ziffern und Sonderzeichen, " +
                        "keine Leerzeichen und keine Anführungszeichen.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (password != _password2.Text)
                {
                    MessageBox.Show(form, "Die beiden Kennwörter stimmen nicht überein.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            var config = _config;
            string store = PrepareStore(_scanStore.Text.Trim(), true);
            if (store == null) return;
            if (Paths.IsInside(store, profile.Path))
            {
                MessageBox.Show(form, "Der Speicherort darf nicht im Profil liegen, das gesichert wird.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (hardlink && !string.Equals(SafeRoot(store), Path.GetPathRoot(profile.Path), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(form, "Hardlinks gehen nur auf dem Laufwerk des Profils (" + Path.GetPathRoot(profile.Path).TrimEnd('\\') + ").", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Directory.Exists(Path.Combine(store, "USMT")) && MessageBox.Show(form, "In „" + store + "“ liegt schon eine USMT-Sicherung.\r\n\r\nÜberschreiben?",
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (MessageBox.Show(form, "USMT sichert jetzt das Profil von " + profile.Account + ".\r\n\r\nBitte vorher alle Programme dieses Benutzers schließen (Outlook, Browser, Office).\r\n\r\nStarten?",
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            string tools = _tools;
            bool ok = await RunJob("USMT sichern", null, "Protokoll USMT Sichern.txt", job =>
            {
                // vorhandener Speicher: der ganze Inhalt muss geschützt sein (keine Verknüpfungen, keine fremden Schreibrechte),
                // sonst könnten die Schreibzugriffe mit Administratorrechten umgelenkt werden
                if (Protect.HasAcl(store))
                {
                    job.Phase = "Speicherort prüfen";
                    string problem = Protect.TreeProblem(store, true, job.Token);
                    if (problem != null)
                    {
                        job.Error(problem);
                        return "Nicht gesichert: Der Speicherort ist nicht durchgehend geschützt. Bitte einen neuen Ordner angeben.";
                    }
                }
                if (!hardlink && !EnoughSpace(profile.Path, store, job)) return "Nicht gesichert: zu wenig Platz am Speicherort.";
                var info = new UsmtInfo
                {
                    Account = profile.Account, Sid = profile.Sid, Computer = Environment.MachineName, ProfilePath = profile.Path,
                    Hardlink = hardlink, Encrypted = encrypt, Config = config != null, Date = DateTime.Now
                };
                info.Save(store);
                string storeConfig = Path.Combine(store, "Config.xml");
                if (config == null && File.Exists(storeConfig)) File.Delete(storeConfig); // Rest einer früheren Sicherung
                string work = Usmt.PrepareTools(tools, job);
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
                        Usmt.WriteNew(storeConfig, File.ReadAllBytes(configFile));
                    }
                    string args = Usmt.Quote(store) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigDocs.xml")) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigApp.xml")) +
                        " /ue:*\\* " + Usmt.Quote("/ui:" + profile.Account) +
                        " /localonly /c /o /v:5 " +
                        Usmt.Quote("/l:" + Path.Combine(work, "ScanState.log")) + " " +
                        Usmt.Quote("/progress:" + Path.Combine(work, "ScanState-Fortschritt.log")) +
                        (hardlink ? " /hardlink /nocompress /efs:hardlink" : " /efs:copyraw") +
                        (keyFile != null ? " /encrypt:" + Algorithm + " " + Usmt.Quote("/keyfile:" + keyFile) : "") +
                        (configFile != null ? " " + Usmt.Quote("/config:" + configFile) : "");
                    job.Phase = "ScanState";
                    int code = Usmt.Run(work, "scanstate.exe", args, Path.Combine(work, "ScanState-Fortschritt.log"), job);
                    if (code != 0)
                    {
                        job.Error("ScanState: " + Usmt.ExitText(code) + ". Einzelheiten in ScanState.log (Schaltfläche „USMT-Protokolle“).");
                        return "Sichern fehlgeschlagen (" + Usmt.ExitText(code) + ") – Einzelheiten im Protokoll.";
                    }
                    if (!hardlink && !Verify(work, store, keyFile, job)) return "Gesichert, aber die Prüfung meldet Fehler – Einzelheiten im Protokoll.";
                    info.Complete = true;
                    info.Save(store);
                    job.Log("Fertig. Speicherort: " + store);
                    return "Fertig: Profil von " + profile.Account + " gesichert. Jetzt den PC in die neue Domäne aufnehmen und Schritt 2 ausführen.";
                }
                finally { KeepLogs(work, "Sichern", job); Usmt.RemoveWork(work); }
            });
            if (ok) { _loadStore.Text = store; ReadStore(); }
        }

        private async Task LoadAsync()
        {
            if (_main.Busy || _tools == null || !_elevated) return;
            var form = FindForm();
            string store = PrepareStore(_loadStore.Text.Trim(), false);
            if (store == null) return;
            if (!Directory.Exists(Path.Combine(store, "USMT")) || Paths.IsReparse(Path.Combine(store, "USMT")))
            {
                MessageBox.Show(form, "In diesem Ordner liegt keine USMT-Sicherung (Unterordner „USMT“ fehlt).", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var info = UsmtInfo.Load(store);
            string oldAcc = _oldAccount.Text.Trim(), newAcc = _newAccount.Text.Trim();
            if (!Usmt.ValidAccount(oldAcc))
            {
                MessageBox.Show(form, "Bitte das alte Konto als DOMÄNE\\Benutzer eintragen (so, wie es beim Sichern hieß).", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string sid = CheckAccount(false);
            if (sid == null) { CheckAccount(true); return; }
            if (string.Equals(sid, CurrentUser.Sid, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(form, "Das neue Konto ist das Konto, mit dem Profil Pilot gerade läuft. Bitte mit einem anderen Administratorkonto anmelden " +
                    "(z. B. dem lokalen Administrator) und dann wiederherstellen.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Usmt.IsLoaded(sid))
            {
                MessageBox.Show(form, newAcc + " ist gerade angemeldet. Bitte abmelden (oder den PC neu starten) und dann wiederherstellen.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (info != null && !info.Complete && MessageBox.Show(form, "Die Sicherung wurde nicht abgeschlossen.\r\n\r\nTrotzdem wiederherstellen?", Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (Usmt.HasProfile(sid) && MessageBox.Show(form, newAcc + " hat auf diesem PC schon ein Profil. USMT führt die Daten mit dem vorhandenen Profil zusammen; " +
                "Einstellungen und gleichnamige Dateien können dabei überschrieben werden.\r\n\r\nTrotzdem fortfahren?", Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            bool hardlink = !File.Exists(Path.Combine(store, @"USMT\USMT.MIG"));
            bool encrypted = info != null && info.Encrypted && !hardlink;
            string password = encrypted ? _loadPassword.Text : null;
            if (encrypted && !ValidPassword(password))
            {
                MessageBox.Show(form, "Die Sicherung ist verschlüsselt. Bitte das Kennwort eintragen.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(form, "USMT überträgt jetzt das Profil\r\nvon " + oldAcc + "\r\nauf " + newAcc + (hardlink ? " (mit Hardlinks)" : "") +
                ".\r\n\r\nStarten?", Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            string tools = _tools;
            await RunJob("USMT wiederherstellen", null, "Protokoll USMT Wiederherstellen.txt", job =>
            {
                // nur geschützte Eingaben: auf NTFS/ReFS muss der ganze Speicher geschützt sein (bei Hardlinks gelten die
                // Nutzdateien mit mehreren Verknüpfungen als Daten des alten Profils); ohne Rechteverwaltung wird die
                // komprimierte Sicherung erst in den geschützten Arbeitsordner kopiert und dort geprüft
                bool acl = Protect.HasAcl(store);
                if (acl)
                {
                    job.Phase = "Speicherort prüfen";
                    string problem = Protect.TreeProblem(store, hardlink, job.Token);
                    if (problem != null)
                    {
                        job.Error(problem);
                        return "Nicht wiederhergestellt: Der Speicherort ist nicht durchgehend geschützt – Einzelheiten im Protokoll.";
                    }
                }
                else if (hardlink)
                {
                    job.Error("Eine Sicherung mit Hardlinks kann nicht auf einem Datenträger ohne Rechteverwaltung liegen.");
                    return "Nicht wiederhergestellt: Sicherung unvollständig.";
                }
                string work = Usmt.PrepareTools(tools, job);
                try
                {
                    string keyFile = encrypted ? WriteKeyFile(work, password) : null;
                    string useStore = acl ? store : StageStore(store, work, job);
                    if (useStore == null) return "Nicht wiederhergestellt – Einzelheiten im Protokoll.";
                    if ((keyFile != null || !acl) && !Verify(work, useStore, keyFile, job))
                        return encrypted ? "Nicht wiederhergestellt: Kennwort falsch oder Sicherung beschädigt – Einzelheiten im Protokoll."
                                         : "Nicht wiederhergestellt: Sicherung beschädigt – Einzelheiten im Protokoll.";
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
                    if (code != 0)
                    {
                        job.Error("LoadState: " + Usmt.ExitText(code) + ". Einzelheiten in LoadState.log (Schaltfläche „USMT-Protokolle“).");
                        return "Wiederherstellen fehlgeschlagen (" + Usmt.ExitText(code) + ") – Einzelheiten im Protokoll.";
                    }
                    job.Log("Fertig.");
                    return "Fertig: " + newAcc + " kann sich jetzt anmelden. Danach prüfen und Schritt 3 (Aufräumen) ausführen.";
                }
                finally { KeepLogs(work, "Wiederherstellen", job); Usmt.RemoveWork(work); }
            });
        }

        private async Task CleanAsync()
        {
            if (_main.Busy || _tools == null || !_elevated) return;
            var form = FindForm();
            string store = PrepareStore(_loadStore.Text.Trim(), false);
            if (store == null) return;
            if (Protect.HasAcl(store) && !Protect.IsProtected(store))
            {
                // mit Administratorrechten in einem Ordner löschen, den andere ändern können, wäre angreifbar (Umleitungen)
                MessageBox.Show(form, "Diesen Ordner können auch normale Benutzer ändern. Profil Pilot löscht ihn deshalb nicht mit Administratorrechten.\r\n\r\n" +
                    "Bitte den Ordner im Explorer selbst löschen.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!Directory.Exists(Path.Combine(store, "USMT")) && !File.Exists(Path.Combine(store, Usmt.InfoFile)))
            {
                MessageBox.Show(form, "In diesem Ordner liegt keine USMT-Sicherung.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(form, "Der USMT-Speicher „" + store + "“ wird gelöscht.\r\n\r\nErst löschen, wenn sich das neue Konto angemeldet hat und alle Daten da sind.\r\n\r\nJetzt löschen?",
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            bool hardlink = Directory.Exists(Path.Combine(store, "USMT")) && !File.Exists(Path.Combine(store, @"USMT\USMT.MIG"));
            string tools = _tools;
            bool ok = await RunJob("USMT-Speicher löschen", null, "Protokoll USMT Aufraeumen.txt", job =>
            {
                if (hardlink)
                {
                    string work = Usmt.PrepareTools(tools, job, false); // nur usmtutils, keine Regeldateien
                    try
                    {
                        int code = Usmt.Run(work, "usmtutils.exe", "/rd " + Usmt.Quote(store) + " /y", Path.Combine(work, "kein-fortschritt.log"), job);
                        if (code != 0) { job.Error("UsmtUtils: " + Usmt.ExitText(code)); return "Löschen fehlgeschlagen – Einzelheiten im Protokoll."; }
                    }
                    finally { KeepLogs(work, "Aufraeumen", job); Usmt.RemoveWork(work); }
                }
                if (Directory.Exists(store) && !Paths.IsReparse(store)) Directory.Delete(store, true);
                job.Log("Gelöscht: " + store);
                return "Speicher gelöscht.";
            });
            if (ok) { _loadStore.Text = ""; ReadStore(); }
        }
    }
}
