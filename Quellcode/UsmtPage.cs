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

        public UsmtPage(MainForm main, float scale, string preselectSid) : base(scale, Texte.Get(TextId.NavUsmt))
        {
            _main = main;

            // ---------- USMT ----------
            _toolInfo = new WrapLabel();
            _toolRefresh = Button(Texte.Get(TextId.SearchAgain), MenuHelper.Refresh, false);
            _toolRefresh.Click += (s, e) => FindTools();
            _toLocal = Button(Texte.Get(TextId.SaveNextToApp), MenuHelper.Save, false);
            _tip.SetToolTip(_toLocal, Texte.Get(TextId.SaveNextToAppTip));
            _toLocal.Click += async (s, e) => await CopyToLocalAsync();
            _install = Button(Texte.Get(TextId.InstallUsmt), MenuHelper.Download, false);
            _tip.SetToolTip(_install, Texte.Get(TextId.InstallUsmtTip));
            _install.Click += async (s, e) => await InstallAsync();
            _license = new LinkLabel
            {
                Text = Texte.Get(TextId.AdkLink),
                AutoSize = true,
                BackColor = Ui.Card,
                LinkColor = Ui.AccentText,
                ActiveLinkColor = Ui.AccentText,
                VisitedLinkColor = Ui.AccentText,
                LinkBehavior = LinkBehavior.HoverUnderline
            };
            _license.LinkClicked += (s, e) => Shell.OpenUrl(Usmt.AdkPage);
            var tools = AddCard(Texte.Get(TextId.CardUsmtTool), (x, y, w) =>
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
                    ? Texte.Get(TextId.RunningAsAdminAs, CurrentUser.Name)
                    : Texte.Get(TextId.UsmtNeedsAdminRestart)
            };
            _elevate = Button(Texte.Get(TextId.RestartAsAdmin), MenuHelper.Shield, true);
            _elevate.Visible = !_elevated;
            _elevate.Click += (s, e) => _main.RestartElevated(_selected != null ? _selected.Sid : CurrentUser.Sid);
            var admin = AddCard(Texte.Get(TextId.CardAdminRights), (x, y, w) =>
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
            var lProfile = MakeLabel(Texte.Get(TextId.LabelProfile), true);
            var lScanStore = MakeLabel(Texte.Get(TextId.LabelStore), true);
            _profileSelect = new ModernButton(Texte.Get(TextId.ChooseProfile), '\0', false, k) { DropDown = true, Margin = Padding.Empty, HeightUnits = 32 };
            _profileSelect.UpdateSize();
            _profileSelect.Click += (s, e) => ShowProfileMenu();
            _scanStore = new ModernTextBox(k);
            _scanStore.Box.TextChanged += (s, e) => UpdateScanInfo();
            _scanPick = PickButton(_scanStore, Texte.Get(TextId.PickUsmtStore));
            _hardlink = new ModernCheck(Texte.Get(TextId.UseHardlinks), k) { BackColor = Ui.Card, Checked = false }; // Standard aus (Kopie im Speicher)
            _hardlink.CheckedChanged += (s, e) => { UpdateEncryption(); UpdateScanInfo(); };
            _otherDrives = new ModernCheck(Texte.Get(TextId.OtherDrives), k) { BackColor = Ui.Card, Checked = false };
            _otherDrives.CheckedChanged += (s, e) => UpdateScanInfo();
            _tip.SetToolTip(_otherDrives, Texte.Get(TextId.OtherDrivesTip));
            _encrypt = new ModernCheck(Texte.Get(TextId.EncryptBackup), k) { BackColor = Ui.Card };
            _encrypt.CheckedChanged += (s, e) => { UpdateEncryption(); UpdateScanInfo(); };
            _lPassword = MakeLabel(Texte.Get(TextId.LabelPassword), true);
            _lPassword2 = MakeLabel(Texte.Get(TextId.LabelRepeat), true);
            _password = new ModernTextBox(k) { Password = true };
            _password2 = new ModernTextBox(k) { Password = true };
            _tip.SetToolTip(_password.Box, Texte.Get(TextId.PasswordTip));
            _scope = Button(Texte.Get(TextId.SetScope), MenuHelper.Settings, false);
            _tip.SetToolTip(_scope, Texte.Get(TextId.SetScopeTip));
            _scope.Click += async (s, e) => await ScopeAsync();
            _scanInfo = new WrapLabel { ForeColor = Ui.Muted };
            _scanStart = Button(Texte.Get(TextId.BackUpProfile), MenuHelper.Upload, true);
            _scanStart.Click += async (s, e) => await ScanAsync();
            var scan = AddCard(Texte.Get(TextId.CardStep1), (x, y, w) =>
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

            // ---------- 2. Wiederherstellen ----------
            var lLoadStore = MakeLabel(Texte.Get(TextId.LabelStore), true);
            var lOld = MakeLabel(Texte.Get(TextId.LabelOldAccount), true);
            var lNew = MakeLabel(Texte.Get(TextId.LabelNewAccount), true);
            _loadStore = new ModernTextBox(k);
            _loadStore.Box.TextChanged += (s, e) => { _loadTimer.Stop(); _loadTimer.Start(); };
            _loadTimer.Tick += (s, e) => { _loadTimer.Stop(); ReadStore(); };
            _loadPick = PickButton(_loadStore, Texte.Get(TextId.PickUsmtBackup));
            _oldAccount = new ModernTextBox(k);
            _newAccount = new ModernTextBox(k);
            _tip.SetToolTip(_newAccount.Box, Texte.Get(TextId.NewAccountTip));
            _lLoadPassword = MakeLabel(Texte.Get(TextId.LabelPassword), true);
            _loadPassword = new ModernTextBox(k) { Password = true };
            _tip.SetToolTip(_loadPassword.Box, Texte.Get(TextId.LoadPasswordTip));
            _loadInfo = new WrapLabel { ForeColor = Ui.Muted };
            _check = Button(Texte.Get(TextId.CheckAccount), MenuHelper.Search, false);
            _check.Click += (s, e) => CheckAccount(true);
            _loadStart = Button(Texte.Get(TextId.RestoreProfile), MenuHelper.Download, true);
            _loadStart.Click += async (s, e) => await LoadAsync();
            var load = AddCard(Texte.Get(TextId.CardStep2), (x, y, w) =>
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
                Text = Texte.Get(TextId.CleanInfo)
            };
            _clean = Button(Texte.Get(TextId.DeleteStore), MenuHelper.Delete, false);
            _clean.Click += async (s, e) => await CleanAsync();
            var clean = AddCard(Texte.Get(TextId.CardStep3), (x, y, w) =>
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
            _cancel = Button(Texte.Get(TextId.Cancel), MenuHelper.Cancel, false);
            _cancel.Enabled = false;
            _cancel.Click += (s, e) =>
            {
                if (_job == null) return;
                if (MessageBox.Show(FindForm(), Texte.Get(TextId.StopUsmtQuestion), Ui.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                _job.Cts.Cancel();
                _cancel.Enabled = false;
                _run.SetStatus(Texte.Get(TextId.Cancelling), Ui.Muted);
            };
            _openLog = Button(Texte.Get(TextId.OpenLog), MenuHelper.Document, false);
            _openLog.Visible = false;
            _openLog.Click += (s, e) => { if (!string.IsNullOrEmpty(_lastLog) && File.Exists(_lastLog)) Ui.Open(_lastLog); };
            _openUsmtLogs = Button(Texte.Get(TextId.UsmtLogs), MenuHelper.Folder, false);
            _openUsmtLogs.Visible = false;
            _tip.SetToolTip(_openUsmtLogs, Texte.Get(TextId.UsmtLogsTip));
            _openUsmtLogs.Click += (s, e) => ShowUsmtLogs();
            var run = AddCard(Texte.Get(TextId.CardRun), (x, y, w) =>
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
            _profileSelect.Text = Texte.Get(TextId.ReadingProfiles);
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
            var b = new ModernButton(Texte.Get(TextId.Choose), MenuHelper.Folder, false, k) { Margin = Padding.Empty, HeightUnits = 32 };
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
                _toolInfo.Text = Texte.Get(TextId.UsmtNotFound);
                _toolInfo.ForeColor = Ui.Text;
            }
            else
            {
                _toolInfo.Text = Texte.Get(TextId.UsmtFound, _tools, Usmt.Version(_tools));
                _toolInfo.ForeColor = Ui.Muted;
            }
            if (_tools == null)
                _toolInfo.Text += Texte.Get(TextId.OrInstallHere);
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
                ? Texte.Get(TextId.InstallUsmtTipAdmin)
                : Texte.Get(TextId.NeedsAdminFirst));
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
            if (_profiles.Count == 0) menu.Items.Add(b.Info(Texte.Get(TextId.NoProfilesFound)));
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            MenuHelper.ShowOnScreen(menu, _profileSelect, new Point(0, _profileSelect.Height));
        }

        private void SelectProfile(LocalProfile p)
        {
            _selected = p;
            _profileSelect.Text = p == null ? Texte.Get(TextId.ChooseProfile) : p.Display;
            _tip.SetToolTip(_profileSelect, p == null ? "" : p.Display + "\r\nSID " + p.Sid);
            UpdateScanInfo();
        }

        private void UpdateScanInfo()
        {
            if (_scanInfo == null || _hardlink == null || _encrypt == null) return;
            string store = _scanStore.Text.Trim();
            string text;
            Color color = Ui.Muted;
            if (_selected == null) text = Texte.Get(TextId.ChooseProfileToBackup);
            else
            {
                string profileRoot = Path.GetPathRoot(_selected.Path);
                bool sameDrive = store.Length > 1 && string.Equals(SafeRoot(store), profileRoot, StringComparison.OrdinalIgnoreCase);
                if (_hardlink.Checked && store.Length > 0 && !sameDrive)
                {
                    text = Texte.Get(TextId.HardlinksSameDrive, profileRoot.TrimEnd('\\'));
                    color = Ui.Red;
                }
                else if (_hardlink.Checked)
                    text = Texte.Get(TextId.HardlinksGood);
                else
                    text = Texte.Get(TextId.CopyInfo);
                if (_encrypt.Checked)
                    text += Texte.Get(TextId.KeepPassword);
                text += _config == null ? Texte.Get(TextId.ScopeAll)
                    : ConfigDialog.Deselected(_config) == 0 ? Texte.Get(TextId.ScopeAllCustom) : Texte.Get(TextId.ScopeDeselected, ConfigDialog.Deselected(_config));
                if (_selected.Loaded && Paths.Same(_selected.Path, CurrentUser.Profile))
                    text += Texte.Get(TextId.CurrentProfileWarn);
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
            if (store.Length == 0) SetLoadInfo(Texte.Get(TextId.ChooseUsmtStore), Ui.Muted);
            else if (!Directory.Exists(store)) SetLoadInfo(Texte.Get(TextId.FolderNotExists), Ui.Red);
            else if (!Directory.Exists(Path.Combine(store, "USMT"))) SetLoadInfo(Texte.Get(TextId.NoUsmtBackupHere), Ui.Red);
            else if (info == null) SetLoadInfo(Texte.Get(TextId.UsmtBackupNoInfo), Ui.Muted);
            else
            {
                SetLoadInfo(Texte.Get(TextId.UsmtBackedUp, info.Account, info.Computer, Texte.DateTimeText(info.Date)) +
                    (info.Hardlink ? Texte.Get(TextId.WithHardlinks) : "") + (info.Encrypted ? Texte.Get(TextId.Encrypted) : "") + (info.Config ? Texte.Get(TextId.ScopeCustomized) : "") +
                    (info.Complete ? "" : Texte.Get(TextId.BackupNotFinished)), info.Complete ? Ui.Muted : Ui.Red);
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
                if (loud) MessageBox.Show(FindForm(), Texte.Get(TextId.EnterNewAccount), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            Cursor = Cursors.WaitCursor;
            string sid;
            try { sid = Usmt.SidOf(acc); }
            finally { Cursor = Cursors.Default; }
            if (sid == null)
            {
                if (loud) MessageBox.Show(FindForm(), Texte.Get(TextId.AccountNotFound, acc),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string state = Usmt.IsLoaded(sid) ? Texte.Get(TextId.AccountSignedIn) : Usmt.HasProfile(sid) ? Texte.Get(TextId.AccountHasProfile) : Texte.Get(TextId.AccountNoProfile);
            if (loud) MessageBox.Show(FindForm(), Texte.Get(TextId.AccountFound, acc, sid, state), Ui.AppName, MessageBoxButtons.OK,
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
                MessageBox.Show(form, Texte.Get(TextId.StoreNotDrive), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            string parent = Path.GetDirectoryName(store);
            if (parent == null || !Directory.Exists(parent) || !Paths.SafeToTouch(parent))
            {
                MessageBox.Show(form, Texte.Get(TextId.StoreLocalParent),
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
                    MessageBox.Show(form, Texte.Get(TextId.FolderNotExistsNamed, store), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                if (Protect.HasAcl(store))
                {
                    try { Protect.CreateDir(store, false); }
                    catch (Exception ex)
                    {
                        MessageBox.Show(form, Texte.Get(TextId.FolderCreateFailed, ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                        return null;
                    }
                    if (!Protect.IsProtected(store))
                    {
                        MessageBox.Show(form, Texte.Get(TextId.NewFolderNotProtected), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                MessageBox.Show(form, Texte.Get(TextId.StoreIsLink), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            // vorhandener Ordner: der Ordner selbst muss geschützt sein; seinen ganzen Inhalt prüft der Vorgang danach
            // (Protect.TreeProblem). Ohne Rechteverwaltung (exFAT, FAT32) gibt es keine Verknüpfungen; zum Wiederherstellen
            // kopiert Profil Pilot die Sicherung dann erst in einen geschützten Bereich.
            if (Protect.IsProtected(store)) return store;
            if (!Protect.HasAcl(store)) return ConfirmNoAcl(store) ? store : null;
            if (Paths.IsReparse(store)) return null;
            if (!OfferRepair(store, Texte.Get(TextId.UsersCanChange, store), create)) return null;
            string rest = Protect.ChainProblem(store);
            if (rest != null)
            {
                MessageBox.Show(form, ChainText(rest), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }
            if (Protect.IsProtected(store)) return store;
            MessageBox.Show(form, create
                ? Texte.Get(TextId.UsersCanChangeCreate)
                : Texte.Get(TextId.UsersCanChangeLoad),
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
                var answer = MessageBox.Choose(form, Texte.Get(TextId.AppsRunningQuestion, account, list),
                    MessageBoxIcon.Warning, Texte.Get(TextId.EndPrograms), Texte.Get(TextId.ContinueWithout), Texte.Get(TextId.Cancel), MessageBoxDefaultButton.Button1);
                if (answer == DialogResult.Cancel) return null;
                if (answer == DialogResult.No) return Texte.Both(TextId.AppsNotEnded, list);
                Cursor = Cursors.WaitCursor;
                List<RunningApp> still;
                try { still = await Task.Run(() => AppCheck.End(apps)); }
                finally { Cursor = Cursors.Default; }
                if (still.Count > 0)
                {
                    MessageBox.Show(form, Texte.Get(TextId.AppsCouldNotEnd, AppCheck.Describe(still)), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
                return Texte.Both(TextId.AppsEnded, list);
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
            string text = empty ? Texte.Get(TextId.RepairText, problem) : Texte.Get(TextId.RepairTextFull, problem, create ? "." : Texte.Get(TextId.RepairTextLoadEnd));
            if (!MessageBox.Confirm(form, text, MessageBoxIcon.Warning, Texte.Get(TextId.AdjustPermissions), empty)) return false;
            try
            {
                Protect.Repair(store);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(form, Texte.Get(TextId.PermissionsFailed, ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private static string ChainText(string chain)
        {
            return Texte.Get(TextId.ChainText, chain);
        }

        /// <summary>
        /// Vorgang am Speicherort mit Sperre ausführen: Der übergeordnete Ordner wird gesperrt (Paths.LockDir), damit weder
        /// er noch ein Ordner darüber bis zum Ende ausgetauscht werden kann; den Speicherort selbst können normale Benutzer
        /// ohnehin nicht umbenennen (Protect.ChainProblem, nach dem Sperren erneut geprüft).
        /// </summary>
        private static string Guarded(string store, Job job, string failed, Func<string> body)
        {
            job.Phase = Texte.Get(TextId.PhaseLockStore);
            Msg problem;
            using (var hold = Paths.LockDir(Path.GetDirectoryName(store), null, out problem))
            {
                if (hold == null)
                {
                    job.Error(problem);
                    return Texte.Get(TextId.CannotLockStore, failed);
                }
                if (Paths.IsReparse(store)) { job.Error(Texte.Both(TextId.IsLink, store)); return Texte.Get(TextId.DetailsInLog, failed); }
                if (Protect.HasAcl(store))
                {
                    problem = Protect.ChainProblem(store);
                    if (problem != null)
                    {
                        job.Error(problem);
                        return Texte.Get(TextId.StoreNotGuarded, failed);
                    }
                }
                return body();
            }
        }

        private bool ConfirmNoAcl(string store)
        {
            return MessageBox.Show(FindForm(), Texte.Get(TextId.NoAclQuestion, store), Ui.AppName,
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
            job.Log(Texte.Both(TextId.LogUsmtHeader, AppInfo.Version, title));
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
                job.Log(Texte.Both(TextId.LogCancelled));
                result = Texte.Get(TextId.LogCancelled);
                color = Ui.Red;
            }
            catch (Exception ex)
            {
                job.Error(Texte.Of(ex));
                result = Texte.Get(TextId.TitleFailed, title, ex.Message);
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
                ? Texte.Get(TextId.UsmtFolderExistsQuestion, Usmt.Version(dst), Usmt.Version(Usmt.AdkPath))
                : Texte.Get(TextId.UsmtCopyQuestion, Usmt.Version(Usmt.AdkPath), dst);
            if (MessageBox.Show(form, question, Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                Directory.Exists(dst) ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            await RunJob(Texte.Both(TextId.TitleSaveUsmt), null, "Protokoll USMT speichern.txt", job =>
            {
                Usmt.CopyToLocal(job);
                return Texte.Get(TextId.UsmtSavedDone);
            });
            FindTools();
        }

        private async Task InstallAsync()
        {
            if (_main.Busy || !_elevated || Usmt.AdkInstalled) return;
            if (MessageBox.Show(FindForm(), Texte.Get(TextId.InstallAdkQuestion), Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            await RunJob(Texte.Both(TextId.TitleInstallUsmt), null, "Protokoll USMT installieren.txt", job =>
            {
                string work = Usmt.NewWorkFolder(job);
                try
                {
                    Usmt.DownloadAdkSetup(work, job);
                    job.Phase = Texte.Get(TextId.PhaseInstallUsmt);
                    job.SetTotal(0, 0);
                    int code = Usmt.Run(work, "adksetup.exe", "/quiet /norestart /ceip off /features OptionId.UserStateMigrationTool",
                        Path.Combine(work, "kein-fortschritt.log"), job);
                    if (code != 0 && code != 3010)
                    {
                        job.Error(Texte.Both(TextId.AdkSetupFailed, code));
                        return Texte.Get(TextId.InstallFailed);
                    }
                    if (!Usmt.AdkInstalled)
                    {
                        job.Error(Texte.Both(TextId.AdkSetupNoUsmt, Usmt.AdkPath));
                        return Texte.Get(TextId.UsmtNotFoundShort);
                    }
                    if (code == 3010) job.Warn(Texte.Both(TextId.WindowsWantsRestart));
                    job.Log(Texte.Both(TextId.UsmtInstalledLog, Usmt.AdkPath, Usmt.Version(Usmt.AdkPath)));
                    return Texte.Get(TextId.UsmtInstalledDone);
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
            bool ok = await RunJob(Texte.Both(TextId.TitleScope), null, "Protokoll USMT Umfang.txt", job =>
            {
                string work = Usmt.PrepareTools(tools, job);
                try
                {
                    string file = Path.Combine(work, "Config.xml");
                    job.Phase = Texte.Get(TextId.PhaseScope);
                    job.SetTotal(0, 0);
                    int code = Usmt.Run(work, "scanstate.exe", Usmt.Quote("/genconfig:" + file) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigDocs.xml")) +
                        " " + Usmt.Quote("/i:" + Path.Combine(work, "MigApp.xml")) +
                        " /v:5 " + Usmt.Quote("/l:" + Path.Combine(work, "GenConfig.log")), Path.Combine(work, "kein-fortschritt.log"), job);
                    if (code != 0 || !File.Exists(file))
                    {
                        job.Error(Texte.Both(TextId.GenConfigFailed, Usmt.ExitText(code), Usmt.ExitHint(code)));
                        return Texte.Get(TextId.ScopeFailed);
                    }
                    xml = SafeIo.ReadText(file, 16 * 1024 * 1024, System.Text.Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                    if (xml == null) throw new MsgException(Texte.Both(TextId.ConfigTooLarge));
                    return Texte.Get(TextId.ScopeDone);
                }
                finally { KeepLogs(work, "Umfang", job); Usmt.RemoveWork(work); }
            });
            if (!ok || xml == null) return;
            XmlDocument doc;
            try { doc = ConfigDialog.Parse(xml); }
            catch (Exception ex)
            {
                MessageBox.Show(form, Texte.Get(TextId.ConfigUnreadable, ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            job.Phase = Texte.Get(TextId.PhaseStage);
            string mig = Path.Combine(store, @"USMT\USMT.MIG");
            var fi = new FileInfo(mig);
            if (!fi.Exists) { job.Error(Texte.Both(TextId.MigMissing)); return null; }
            long free = Paths.FreeSpace(work);
            if (free >= 0 && free < fi.Length + 1024L * 1024 * 1024)
            {
                job.Error(Texte.Both(TextId.StageNoSpace, Paths.Size(fi.Length), Paths.Size(free)));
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
            job.Log(Texte.Both(TextId.StagedLog, Paths.Size(fi.Length)));
            return staged;
        }

        /// <summary>Config.xml aus dem Speicherort sicher lesen und in den Arbeitsordner schreiben. Ergebnis: Pfad oder null.</summary>
        private static string StoreConfig(string store, string work, Job job)
        {
            string file = Path.Combine(store, "Config.xml");
            if (!File.Exists(file)) return null;
            if (Paths.IsReparse(file)) throw new MsgException(Texte.Both(TextId.StoreConfigInvalid));
            string text = SafeIo.ReadText(file, 16 * 1024 * 1024, System.Text.Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
            if (text == null) throw new MsgException(Texte.Both(TextId.StoreConfigInvalid));
            var doc = ConfigDialog.Parse(text);
            string copy = Path.Combine(work, "Config.xml");
            ConfigDialog.Save(doc, copy);
            job.Log(Texte.Both(TextId.ScopeFromConfig, ConfigDialog.Deselected(doc)));
            return copy;
        }

        /// <summary>Sicherung prüfen (UsmtUtils /verify). Ergebnis: true, wenn USMT keine Fehler meldet.</summary>
        private static bool Verify(string work, string store, string keyFile, Job job)
        {
            job.Phase = Texte.Get(TextId.PhaseVerify);
            job.SetTotal(0, 0);
            string args = "/verify:summary " + Usmt.Quote(Path.Combine(store, @"USMT\USMT.MIG")) +
                " " + Usmt.Quote("/l:" + Path.Combine(work, "UsmtUtils-Pruefung.log"));
            if (keyFile != null) args += " /decrypt:" + Algorithm + " " + Usmt.Quote("/keyfile:" + keyFile);
            int code = Usmt.Run(work, "usmtutils.exe", args, Path.Combine(work, "kein-fortschritt.log"), job);
            if (code != 0)
            {
                job.Error(Texte.Both(TextId.VerifyFailed, Usmt.ExitText(code), Usmt.ExitHint(code)));
                return false;
            }
            job.Log(Texte.Both(TextId.VerifyOk));
            return true;
        }

        /// <summary>Platz, der auf dem Systemlaufwerk nach einer Sicherung mindestens frei bleiben muss.</summary>
        private const long SystemReserve = 10L * 1024 * 1024 * 1024;

        /// <summary>
        /// Größe des Profils grob ermitteln und mit dem freien Platz am Speicherort vergleichen (ohne Hardlinks). Auf dem
        /// Systemlaufwerk wird nicht gesichert, wenn danach weniger als SystemReserve frei bliebe; sonst Rückfrage.
        /// </summary>
        private bool EnoughSpace(string profilePath, string store, bool otherDrives, Job job)
        {
            job.Phase = Texte.Get(TextId.PhaseMeasureProfile);
            long bytes;
            int files, cloud;
            Copier.Measure(profilePath, null, job.Token, out bytes, out files, out cloud);
            long free = Paths.FreeSpace(store);
            job.Log(Texte.Both(TextId.ProfileSizeLog, Paths.Size(bytes), files, free >= 0 ? Msg.Raw(Paths.Size(free)) : Texte.Both(TextId.UnknownLower)));
            if (otherDrives)
                job.Warn(Texte.Both(TextId.OtherDrivesWarn));
            if (free < 0) return true;
            string root = SafeRoot(store);
            bool sameDrive = string.Equals(root, Path.GetPathRoot(profilePath), StringComparison.OrdinalIgnoreCase);
            bool systemDrive = string.Equals(root, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase);
            string hint = sameDrive
                ? Texte.Get(TextId.HintHardlinks)
                : Texte.Get(TextId.HintMoreSpace);
            // Systemlaufwerk: nie so weit füllen, dass Windows selbst der Platz ausgeht – hier keine Rückfrage
            if (systemDrive && free - bytes < SystemReserve)
            {
                job.Error(Texte.Both(TextId.SystemDriveLog, Paths.Size(free), Paths.Size(bytes), Paths.Size(SystemReserve)));
                string stop = Texte.Get(TextId.SystemDriveStop, Paths.Size(free), Paths.Size(bytes), Paths.Size(SystemReserve), hint);
                Invoke(new Action(() => MessageBox.Show(FindForm(), stop, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning)));
                return false;
            }
            if (free >= bytes + 512L * 1024 * 1024) return true;
            string text = Texte.Get(TextId.LowSpaceQuestion, Paths.Size(free), Paths.Size(bytes), hint);
            var answer = (DialogResult)Invoke(new Func<DialogResult>(() => MessageBox.Show(FindForm(), text, Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)));
            if (answer == DialogResult.Yes) { job.Warn(Texte.Both(TextId.LowSpaceContinued)); return true; }
            return false;
        }

        private async Task ScanAsync()
        {
            if (_main.Busy || _tools == null || !_elevated || _selected == null) return;
            var form = FindForm();
            var profile = _selected;
            if (string.IsNullOrEmpty(profile.Account) || !Usmt.ValidAccount(profile.Account))
            {
                MessageBox.Show(form, Texte.Get(TextId.AccountUnresolvable), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                    MessageBox.Show(form, Texte.Get(TextId.PasswordRules), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (password != _password2.Text)
                {
                    MessageBox.Show(form, Texte.Get(TextId.PasswordsDiffer), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            var config = _config;
            string store = PrepareStore(_scanStore.Text.Trim(), true);
            if (store == null) return;
            if (Paths.IsInside(store, profile.Path))
            {
                MessageBox.Show(form, Texte.Get(TextId.StoreInProfile), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (hardlink && !string.Equals(SafeRoot(store), Path.GetPathRoot(profile.Path), StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(form, Texte.Get(TextId.HardlinksSameDriveShort, Path.GetPathRoot(profile.Path).TrimEnd('\\')), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            // nie überschreiben: Scheitert ScanState mittendrin, wäre die alte Sicherung unbrauchbar
            if (Directory.EnumerateFileSystemEntries(store).Any())
            {
                bool oldHardlink;
                var old = UsmtInfo.Load(store);
                if (old != null && StoreShape(store, out oldHardlink) == null)
                {
                    // eine Sicherung von Profil Pilot: „Sicherung löschen“ anbieten (mit allen Prüfungen von „Speicher löschen“),
                    // danach gleich weiter mit dem Sichern
                    string what = Texte.Get(TextId.OldBackupWhat, old.Account.Length > 0 ? old.Account : Texte.Get(TextId.UnknownLower), Texte.DateTimeText(old.Date)) +
                        (old.Complete ? "" : Texte.Get(TextId.NotFinishedSuffix)) + (oldHardlink ? Texte.Get(TextId.HardlinksSuffix) : "");
                    if (!MessageBox.Confirm(form, Texte.Get(TextId.OldBackupQuestion, store, what),
                        MessageBoxIcon.Warning, Texte.Get(TextId.DeleteBackup), false)) return;
                    if (!await CleanAsync(store, true)) return;
                    if (Directory.Exists(store) && Directory.EnumerateFileSystemEntries(store).Any())
                    {
                        MessageBox.Show(form, Texte.Get(TextId.MoreContentLeft, store), Ui.AppName,
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    await ScanAsync(); // von vorn: Speicherort neu anlegen und alle Prüfungen
                    return;
                }
                MessageBox.Show(form, Texte.Get(TextId.StoreNotEmpty, store, Directory.Exists(Path.Combine(store, "USMT")) ? Texte.Get(TextId.AUsmtBackup) : ""),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(form, Texte.Get(TextId.ScanQuestion, profile.Account),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            // laufende Programme dieses Kontos (Edge oft unsichtbar im Hintergrund): Dateien wären sonst gesperrt
            Msg appNote = await CloseUserApps(profile.Sid, profile.Account);
            if (appNote == null) return;

            // eigener Ordner nur für USMT: von Profil Pilot frisch angelegt (leer ist er ohnehin, siehe oben)
            bool fresh = Paths.Same(_createdStore, store);
            string tools = _tools;
            bool ok = await RunJob(Texte.Both(TextId.TitleScan), null, "Protokoll USMT Sichern.txt", job => Guarded(store, job, Texte.Get(TextId.NotBackedUpWord), () =>
            {
                // nach dem Sperren erneut: Der Speicherort muss leer und geschützt sein
                if (Directory.EnumerateFileSystemEntries(store).Any())
                {
                    job.Error(Texte.Both(TextId.NoLongerEmpty, store));
                    return Texte.Get(TextId.NotBackedUpNotEmpty);
                }
                if (Protect.HasAcl(store) && !Protect.IsProtected(store))
                {
                    job.Error(Texte.Both(TextId.NotProtected, store));
                    return Texte.Get(TextId.NotBackedUpNotProtected);
                }
                if (!hardlink && !EnoughSpace(profile.Path, store, otherDrives, job)) return Texte.Get(TextId.NotBackedUpNoSpace);
                if (appNote.De.Length > 0) job.Log(appNote);
                bool created = fresh;
                if (hardlink && !created)
                    job.Log(Texte.Both(TextId.HardlinkNotAutoDelete));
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
                    string excludeFile = otherDrives ? null : Usmt.WriteDriveExclusion(work, profile.Path, job);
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
                        job.Error(Texte.Both(TextId.SomethingAdded, unexpected[0]));
                        return Texte.Get(TextId.NotBackedUpNotEmpty);
                    }
                    // unmittelbar vor dem Start noch einmal: Läuft inzwischen wieder etwas (z. B. Edge-Autostart)?
                    var again = AppCheck.Find(profile.Sid);
                    try
                    {
                        if (again.Count > 0)
                            job.Warn(Texte.Both(TextId.AppsAgain, profile.Account, AppCheck.Describe(again)));
                    }
                    finally { AppCheck.Release(again); }
                    job.Phase = "ScanState";
                    removeOnFailure = created && !hardlink; // ab hier kann eine große, halbfertige Sicherung entstehen
                    int code;
                    try { code = Usmt.Run(work, "scanstate.exe", args, Path.Combine(work, "ScanState-Fortschritt.log"), job); }
                    catch (UsmtStillRunningException)
                    {
                        // Ende von ScanState nicht bestätigt: Speicher und Arbeitsordner bleiben für eine spätere Bereinigung stehen
                        removeOnFailure = false;
                        job.Warn(Texte.Both(TextId.StoreKeptStillRunning, store));
                        throw;
                    }
                    if (code == 0 || code == Usmt.ErrorsSkipped) removeOnFailure = false;
                    if (code == Usmt.ErrorsSkipped)
                        job.Warn(Texte.Both(TextId.ScanSkipped, Usmt.ExitText(code)));
                    else if (code != 0)
                    {
                        job.Error(Texte.Both(TextId.ScanFailedLog, Usmt.ExitText(code), Usmt.ExitHint(code)));
                        return Texte.Get(TextId.ScanFailed, Usmt.ExitText(code));
                    }
                    if (!hardlink && !Verify(work, store, keyFile, job)) return Texte.Get(TextId.ScanVerifyErrors);
                    if (hardlink)
                    {
                        // Bestand festhalten: Beim Löschen darf im Speicher nichts liegen, was USMT nicht angelegt hat
                        List<string> single;
                        var entries = StockOf(store, out single);
                        Usmt.CreateExclusive(stock, new System.Text.UTF8Encoding(false).GetBytes(string.Join("\r\n", entries) + "\r\n"));
                        job.Log(Texte.Both(TextId.StockRecorded, Paths.Count(entries.Count, TextId.EntryOne, TextId.EntryMany)));
                    }
                    info.Complete = true;
                    info.Save(store);
                    job.Log(Texte.Both(TextId.DoneStore, store));
                    return Texte.Get(TextId.ScanDone, profile.Account, code == Usmt.ErrorsSkipped ? Texte.Get(TextId.SomeErrorsSkipped) : "");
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
        }

        private async Task LoadAsync()
        {
            if (_main.Busy || _tools == null || !_elevated) return;
            var form = FindForm();
            string store = PrepareStore(_loadStore.Text.Trim(), false);
            if (store == null) return;
            if (!Directory.Exists(Path.Combine(store, "USMT")) || Paths.IsReparse(Path.Combine(store, "USMT")))
            {
                MessageBox.Show(form, Texte.Get(TextId.NoUsmtBackupHere), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var info = UsmtInfo.Load(store);
            string oldAcc = _oldAccount.Text.Trim(), newAcc = _newAccount.Text.Trim();
            if (!Usmt.ValidAccount(oldAcc))
            {
                MessageBox.Show(form, Texte.Get(TextId.EnterOldAccount), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string sid = CheckAccount(false);
            if (sid == null) { CheckAccount(true); return; }
            if (string.Equals(sid, CurrentUser.Sid, StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(form, Texte.Get(TextId.NewAccountIsCurrent), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (Usmt.IsLoaded(sid))
            {
                MessageBox.Show(form, Texte.Get(TextId.NewAccountSignedIn, newAcc), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (info != null && !info.Complete && MessageBox.Show(form, Texte.Get(TextId.NotFinishedQuestion), Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (Usmt.HasProfile(sid) && MessageBox.Show(form, Texte.Get(TextId.HasProfileQuestion, newAcc), Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            bool hardlink = !File.Exists(Path.Combine(store, @"USMT\USMT.MIG"));
            bool encrypted = info != null && info.Encrypted && !hardlink;
            string password = encrypted ? _loadPassword.Text : null;
            if (encrypted && !ValidPassword(password))
            {
                MessageBox.Show(form, Texte.Get(TextId.EnterPasswordEncrypted), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (MessageBox.Show(form, Texte.Get(TextId.LoadQuestion, oldAcc, newAcc, hardlink ? Texte.Get(TextId.WithHardlinksParen) : ""), Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            string tools = _tools;
            await RunJob(Texte.Both(TextId.TitleLoad), null, "Protokoll USMT Wiederherstellen.txt", job => Guarded(store, job, Texte.Get(TextId.NotRestoredWord), () =>
            {
                // nur geschützte Eingaben: auf NTFS/ReFS muss der ganze Speicher geschützt sein (bei Hardlinks gelten die
                // Nutzdateien mit mehreren Verknüpfungen als Daten des alten Profils); ohne Rechteverwaltung wird die
                // komprimierte Sicherung erst in den geschützten Arbeitsordner kopiert und dort geprüft
                bool acl = Protect.HasAcl(store);
                if (acl)
                {
                    job.Phase = Texte.Get(TextId.PhaseCheckStore);
                    Msg problem = Protect.TreeProblem(store, hardlink && info != null && info.Hardlink, job.Token);
                    if (problem != null)
                    {
                        job.Error(problem);
                        return Texte.Get(TextId.NotRestoredNotProtected);
                    }
                }
                else if (hardlink)
                {
                    job.Error(Texte.Both(TextId.HardlinkNoAcl));
                    return Texte.Get(TextId.NotRestoredIncomplete);
                }
                string work = Usmt.PrepareTools(tools, job);
                try
                {
                    string keyFile = encrypted ? WriteKeyFile(work, password) : null;
                    string useStore = acl ? store : StageStore(store, work, job);
                    if (useStore == null) return Texte.Get(TextId.NotRestoredDetails);
                    if ((keyFile != null || !acl) && !Verify(work, useStore, keyFile, job))
                        return encrypted ? Texte.Get(TextId.NotRestoredPassword)
                                         : Texte.Get(TextId.NotRestoredDamaged);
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
                        job.Warn(Texte.Both(TextId.LoadSkipped, Usmt.ExitText(code)));
                    else if (code != 0)
                    {
                        job.Error(Texte.Both(TextId.LoadFailedLog, Usmt.ExitText(code), Usmt.ExitHint(code)));
                        return Texte.Get(TextId.LoadFailed, Usmt.ExitText(code));
                    }
                    job.Log(Texte.Both(TextId.LogDone));
                    return Texte.Get(TextId.LoadDone, newAcc, code == Usmt.ErrorsSkipped ? Texte.Get(TextId.SomeErrorsSkipped) : "");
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
                    if (!Protect.FileId(e.FullName, out id, out total)) throw new MsgException(Texte.Both(TextId.FileIdUnreadable, e.FullName));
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
                return Texte.Both(TextId.NotOwnStore);
            var stock = ReadStock(store);
            if (stock == null) return Texte.Both(TextId.StockMissing, Usmt.StockFile);
            List<string> single;
            var now = StockOf(store, out single);
            snap = Snapshot(store, now);
            var extra = now.Where(x => !stock.Contains(x)).ToList();
            if (extra.Count > 0)
                return Texte.Both(TextId.ExtraInStore, Paths.Count(extra.Count, TextId.EntryOne, TextId.EntryMany), extra[0].Split('|')[0]);
            if (single.Count > 0)
                return single.Count == 1 ? Texte.Both(TextId.SingleLinkOne, Paths.Count(single.Count, TextId.File, TextId.Files), single[0])
                                         : Texte.Both(TextId.SingleLinkMany, Paths.Count(single.Count, TextId.File, TextId.Files), single[0]);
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
            if (info == null) return Texte.Both(TextId.InfoMissing, Usmt.InfoFile);
            if (!Directory.Exists(usmt) || Paths.IsReparse(usmt)) return Texte.Both(TextId.UsmtSubfolderMissing);
            hardlink = !File.Exists(Path.Combine(usmt, "USMT.MIG"));
            if (hardlink != info.Hardlink)
                return info.Hardlink ? Texte.Both(TextId.ShapeHardlinkButMig)
                                     : Texte.Both(TextId.ShapeMigMissing);
            if (hardlink && (!Directory.Exists(Path.Combine(usmt, "File")) || Paths.IsReparse(Path.Combine(usmt, "File"))))
                return Texte.Both(TextId.ShapeNoPayload);
            return null;
        }

        /// <summary>
        /// „Speicher löschen“. Mit <paramref name="chosen"/> für einen bestimmten Ordner (z. B. vor einer neuen Sicherung, siehe
        /// ScanAsync), sonst für den Speicherort aus Schritt 2. Ergebnis: true, wenn der Löschvorgang ohne Fehler lief.
        /// </summary>
        private async Task<bool> CleanAsync(string chosen = null, bool beforeBackup = false)
        {
            if (_main.Busy || _tools == null || !_elevated) return false;
            var form = FindForm();
            string store = PrepareStore(chosen ?? _loadStore.Text.Trim(), false);
            if (store == null) return false;
            if (Protect.HasAcl(store) && !Protect.IsProtected(store))
            {
                // mit Administratorrechten in einem Ordner löschen, den andere ändern können, wäre angreifbar (Umleitungen)
                MessageBox.Show(form, Texte.Get(TextId.NoDeleteUnprotected), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            bool hardlink;
            Msg shape = StoreShape(store, out hardlink);
            if (shape != null)
            {
                MessageBox.Show(form, Texte.Get(TextId.NotCompleteBackup, store, shape),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            var foreign = Foreign(store, hardlink);
            if (hardlink && foreign.Count > 0)
            {
                // UsmtUtils /rd löscht immer den ganzen Ordner
                MessageBox.Show(form, Texte.Get(TextId.ForeignInHardlink, Paths.Count(foreign.Count, TextId.MoreEntryOne, TextId.MoreEntryMany), foreign[0]), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
                MessageBox.Show(form, Texte.Get(TextId.StoreContentUnknown, ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            finally { Cursor = Cursors.Default; }
            if (owned != null)
            {
                MessageBox.Show(form, Texte.Get(TextId.HardlinkNotOwned, owned),
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            string question;
            if (hardlink)
            {
                int files = snapshot.Count(x => x.StartsWith(@"USMT\", StringComparison.OrdinalIgnoreCase) && !x.EndsWith("\\"));
                int dirs = snapshot.Count(x => x.StartsWith(@"USMT\", StringComparison.OrdinalIgnoreCase) && x.EndsWith("\\"));
                question = Texte.Get(TextId.DeleteHardlinkQuestion, store, Paths.Count(files, TextId.File, TextId.Files), Paths.Count(dirs, TextId.FolderOne, TextId.FolderMany));
            }
            else
            {
                question = Texte.Get(TextId.DeleteMigQuestion, store) +
                    (foreign.Count == 0 ? "" : foreign.Count == 1
                        ? Texte.Get(TextId.ForeignKeptOne, Paths.Count(foreign.Count, TextId.MoreEntryOneCap, TextId.MoreEntryManyCap), foreign[0])
                        : Texte.Get(TextId.ForeignKeptMany, Paths.Count(foreign.Count, TextId.MoreEntryOneCap, TextId.MoreEntryManyCap), foreign[0]));
            }
            if (MessageBox.Show(form, question + (beforeBackup ? Texte.Get(TextId.ThenNewBackup) : Texte.Get(TextId.DeleteOnlyWhen)) + Texte.Get(TextId.DeleteNow),
                Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            string tools = _tools;
            bool ok = await RunJob(Texte.Both(TextId.TitleClean), null, "Protokoll USMT Aufraeumen.txt", job => Guarded(store, job, Texte.Get(TextId.NotDeletedWord), () =>
            {
                // nach dem Sperren erneut: Aufbau, fremde Inhalte und der ganze Baum (Rechte, keine Verknüpfungen)
                bool now;
                Msg problem = StoreShape(store, out now);
                if (problem == null && now != hardlink) problem = Texte.Both(TextId.BackupChanged);
                if (problem == null && hardlink) problem = HardlinkOwned(store);
                if (problem == null && !Snapshot(store, hardlink).SequenceEqual(snapshot, StringComparer.Ordinal))
                    problem = Texte.Both(TextId.StoreChangedAgain);
                if (problem == null && Protect.HasAcl(store))
                {
                    job.Phase = Texte.Get(TextId.PhaseCheckStore);
                    problem = Protect.TreeProblem(store, hardlink, job.Token);
                }
                if (problem != null) { job.Error(problem); return Texte.Get(TextId.NotDeletedDetails); }
                if (hardlink)
                {
                    string work = Usmt.PrepareTools(tools, job, false); // nur usmtutils, keine Regeldateien
                    try
                    {
                        // Bestand und Verknüpfungen im Profil unmittelbar vor dem Löschen noch einmal (nach der langen Baumprüfung
                        // und dem Bereitstellen von USMT): Fällt bis hierher eine Verknüpfung im Profil weg, bricht Profil Pilot ab
                        job.Phase = Texte.Get(TextId.PhaseCheckStock);
                        List<string> snap;
                        Msg last = HardlinkOwned(store, out snap);
                        if (last == null && !snap.SequenceEqual(snapshot, StringComparer.Ordinal))
                            last = Texte.Both(TextId.StoreChanged);
                        if (last != null) { job.Error(last); return Texte.Get(TextId.NotDeletedDetails); }
                        int code = Usmt.Run(work, "usmtutils.exe", "/rd " + Usmt.Quote(store) + " /y", Path.Combine(work, "kein-fortschritt.log"), job);
                        if (code != 0) { job.Error(Texte.Both(TextId.UsmtUtilsFailed, Usmt.ExitText(code), Usmt.ExitHint(code))); return Texte.Get(TextId.DeleteFailed); }
                    }
                    finally { KeepLogs(work, "Aufraeumen", job); Usmt.RemoveWork(work); }
                    job.Log(Texte.Both(TextId.Deleted, store));
                    return Texte.Get(TextId.StoreDeleted);
                }
                // komprimierte Sicherung: nur die bekannten Dateien löschen, Ordner nur, wenn sie danach leer sind
                job.Phase = Texte.Get(TextId.PhaseDelete);
                string usmt = Path.Combine(store, "USMT");
                DeleteKnown(Path.Combine(usmt, "USMT.MIG"), job);
                if (!Directory.EnumerateFileSystemEntries(usmt).Any()) { Directory.Delete(usmt, false); job.Log(Texte.Both(TextId.EmptyFolderDeleted, usmt)); }
                foreach (var e in new DirectoryInfo(store).EnumerateFileSystemInfos()
                    .Where(x => (x.Attributes & FileAttributes.Directory) == 0 && OwnEntry(x)).ToList())
                    DeleteKnown(e.FullName, job);
                var rest = Foreign(store, false);
                if (rest.Count > 0)
                {
                    job.Log(Texte.Both(TextId.FoldersKept, string.Join(", ", rest.Take(10)) + (rest.Count > 10 ? " …" : "")));
                    return Texte.Get(TextId.BackupDeletedRestKept);
                }
                Directory.Delete(store, false);
                job.Log(Texte.Both(TextId.EmptyFolderDeleted, store));
                return Texte.Get(TextId.StoreDeleted);
            }));
            if (ok && (!beforeBackup || Paths.Same(_loadStore.Text.Trim(), store))) { _loadStore.Text = Directory.Exists(store) ? store : ""; ReadStore(); }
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
                if (Paths.IsReparse(store)) { job.Warn(Texte.Both(TextId.IncompleteNotDeletedLink, store)); return; }
                if (!Protect.IsProtected(store)) { job.Warn(Texte.Both(TextId.IncompleteKeptUnprotected, store)); return; }
                string usmt = Path.Combine(store, "USMT");
                bool usmtDir = Directory.Exists(usmt);
                if (usmtDir && Paths.IsReparse(usmt)) { job.Warn(Texte.Both(TextId.IncompleteNotDeletedLinkHint, usmt)); return; }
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
                    job.Warn(Texte.Both(TextId.IncompleteUnknownKept, store, rest));
                    return;
                }
                Directory.Delete(store, false);
                job.Log(Texte.Both(TextId.IncompleteDeleted, store));
            }
            catch (Exception ex)
            {
                job.Warn(Texte.Both(TextId.IncompletePartlyDeleted, store, Texte.Of(ex)));
            }
        }

        /// <summary>Eine bekannte Datei der Sicherung löschen (keine Verknüpfung, schreibgeschützt aufheben).</summary>
        private static void DeleteKnown(string file, Job job)
        {
            var fi = new FileInfo(file);
            if (!fi.Exists) return;
            if ((fi.Attributes & FileAttributes.ReparsePoint) != 0) throw new MsgException(Texte.Both(TextId.IsLink, file));
            if ((fi.Attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
            job.Log(Texte.Both(TextId.Deleted, file));
        }
    }
}
