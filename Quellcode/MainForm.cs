// Profil Pilot – Hauptfenster: Kopf, Navigation links, Seiten, Fußzeile
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProfilPilot
{
    internal sealed class MainForm : Form
    {
        public readonly Settings Prefs;
        private readonly float k;
        private readonly HeaderPanel _header;
        private readonly SignatureFooter _footer;
        private readonly Panel _nav, _navSpacer, _content;
        private readonly Label _title;
        private readonly NavButton _navMenu, _navPin, _navPrep, _navBackup, _navRestore, _navUsmt, _navMore;
        private readonly PrepPage _prep;
        private readonly BackupPage _backup;
        private readonly RestorePage _restore;
        private readonly UsmtPage _usmt;
        private readonly ModernToolTip _tip = new ModernToolTip();
        private readonly System.Windows.Forms.Timer _navTimer = new System.Windows.Forms.Timer { Interval = 400 };
        private readonly System.Windows.Forms.Timer _navHover = new System.Windows.Forms.Timer { Interval = 400 };
        private Page _current;
        private bool _navOpen, _navMenuOpen, _userNavigated, _closeWhenDone;
        private readonly bool _demo;
        /// <summary>
        /// Läuft mit Administratorrechten (Neustart für USMT): nur die USMT-Seite. Kopiermodus, „Vor dem Umzug“ und alle
        /// Browserstarts bleiben dem normalen Programm vorbehalten, sonst liefen Programme aus HKCU mit Adminrechten.
        /// </summary>
        public readonly bool ElevatedMode;

        // Update-Prüfung über GitHub: still etwa 15 s nach dem Start, danach alle 6 Stunden (höchstens alle 20 Stunden)
        private readonly System.Windows.Forms.Timer _updateTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        private readonly System.Windows.Forms.Timer _autoUpdateRetry = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
        private UpdateInfo _update;        // neuere Version (null = keine)
        private UpdateStatus _updateError; // Fehler bzw. „Nur Vorabversionen“ der letzten Prüfung (Info-Fenster)
        private bool _updateRunning, _installing, _autoUpdateHooked, _exitForUpdate;
        private readonly Panel _updateHost; // Hinweisleiste oben im Inhalt, nur bei neuer Version sichtbar
        private readonly UpdateBar _updateBar;
        private readonly Label _notice;     // kurze Meldung oben im Inhalt (z. B. Ergebnis eines Updates)
        private readonly System.Windows.Forms.Timer _noticeTimer = new System.Windows.Forms.Timer { Interval = 15000 };
        /// <summary>Neustart durch das Update-Skript (--nach-update): Ergebnis melden.</summary>
        public static bool AfterUpdate;
        /// <summary>„--aktualisieren“: mit normalen Rechten neu gestartet, um das Update ohne weitere Rückfrage zu installieren.</summary>
        public static bool InstallNow;
        /// <summary>Prozess-ID der alten Instanz bei „--aktualisieren“; installiert wird erst nach ihrem bestätigten Ende.</summary>
        public static int InstallNowWaitFor;
        /// <summary>Versuchskennung aus „--nach-update &lt;Kennung&gt;“, sonst null.</summary>
        public static string UpdateAttemptId;

        public MainForm(Settings prefs, string usmtSid) : this(prefs, usmtSid, false) { }

        /// <summary>demo: Screenshots mit Beispieldaten (keine Prüfung, kein Messen, nichts speichern).</summary>
        public MainForm(Settings prefs, string usmtSid, bool demo)
        {
            Prefs = prefs;
            _demo = demo;
            ElevatedMode = !demo && Usmt.IsElevated;
            Theme.Refresh();
            Text = Ui.AppName;
            Icon = Ui.WindowIcon();
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            StartPosition = FormStartPosition.Manual;
            using (var g = CreateGraphics()) k = g.DpiX / 96f;

            _header = new HeaderPanel(Ui.AppName, "Benutzerprofil sichern und in ein neues Profil übernehmen", k);
            _footer = new SignatureFooter(k);

            // ---------- Seiten ----------
            _title = new Label
            {
                Dock = DockStyle.Top,
                Height = S(56),
                Font = new Font("Segoe UI Semibold", 20f),
                ForeColor = Ui.Text,
                BackColor = Ui.Back,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false,
                Padding = new Padding(S(24), 0, 0, 0)
            };
            _prep = new PrepPage(this, k) { Dock = DockStyle.Fill, Visible = false };
            _backup = new BackupPage(this, k) { Dock = DockStyle.Fill, Visible = false };
            _restore = new RestorePage(this, k) { Dock = DockStyle.Fill, Visible = false };
            _usmt = new UsmtPage(this, k, usmtSid) { Dock = DockStyle.Fill, Visible = false };
            _content = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Back, Padding = new Padding(S(4), S(4), S(4), 0) };
            _content.Controls.Add(_prep);
            _content.Controls.Add(_backup);
            _content.Controls.Add(_restore);
            _content.Controls.Add(_usmt);
            _content.Controls.Add(_title);

            // ---------- Update-Hinweis und Meldungen (oberhalb des Seitentitels) ----------
            _updateBar = new UpdateBar(k) { Dock = DockStyle.Fill };
            _updateBar.Install.Click += async (s, e) => await InstallUpdate();
            _updateBar.Page.Click += (s, e) => OpenReleasePage();
            _updateBar.Later.Click += (s, e) => ShowUpdateBar(false);
            _updateHost = new Panel { Dock = DockStyle.Top, Height = S(64), BackColor = Ui.Back, Padding = new Padding(S(24), S(10), S(24), S(2)), Visible = false };
            _updateHost.Controls.Add(_updateBar);
            _notice = new Label
            {
                Dock = DockStyle.Top,
                Height = S(34),
                AutoSize = false,
                BackColor = Ui.Back,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false,
                Padding = new Padding(S(24), S(8), S(24), 0),
                Visible = false
            };
            _noticeTimer.Tick += (s, e) => { _noticeTimer.Stop(); _notice.Visible = false; };
            _content.Controls.Add(_notice);
            _content.Controls.Add(_updateHost);

            // ---------- Navigation ----------
            _navSpacer = new Panel { Dock = DockStyle.Left, BackColor = Ui.Back };
            _nav = new Panel { BackColor = Ui.Back };
            _nav.Paint += (s, e) =>
            {
                if (_navOpen && !Prefs.NavPinned)
                    using (var p = new Pen(Ui.Border)) e.Graphics.DrawLine(p, _nav.Width - 1, 0, _nav.Width - 1, _nav.Height);
            };
            _navMenu = AddNav("", MenuHelper.Menu, () =>
            {
                if (Prefs.NavPinned) SetNavPinned(false);
                else { _navOpen = !_navOpen; ApplyNav(); }
            });
            _navMenu.AccessibleName = "Navigation aus- bzw. einklappen";
            _tip.SetToolTip(_navMenu, "Navigation aus- bzw. einklappen");
            _navPin = AddNav("", MenuHelper.Pin, () => SetNavPinned(!Prefs.NavPinned));
            _navPin.IconOnly = true;
            _navPrep = AddNav("Vor dem Umzug", MenuHelper.Checklist, () => { _userNavigated = true; ShowPage(_prep); });
            _navBackup = AddNav("Sichern", MenuHelper.Upload, () => { _userNavigated = true; ShowPage(_backup); });
            _navRestore = AddNav("Wiederherstellen", MenuHelper.Download, () => { _userNavigated = true; ShowPage(_restore); });
            _navUsmt = AddNav("Komplettes Profil (USMT)", MenuHelper.Sync, () => { _userNavigated = true; ShowPage(_usmt); });
            _navMore = AddNav("Einstellungen", MenuHelper.Settings, ShowSettingsMenu);
            _nav.Resize += (s, e) => LayoutNav();
            _navTimer.Tick += (s, e) =>
            {
                if (!_navOpen || Prefs.NavPinned || _nav.Capture || _navMenuOpen || !Visible) return;
                if (!_nav.RectangleToScreen(_nav.ClientRectangle).Contains(Cursor.Position)) { _navOpen = false; ApplyNav(); }
            };
            _navTimer.Start();
            _navHover.Tick += (s, e) =>
            {
                _navHover.Stop();
                if (Prefs.NavPinned || _navOpen || !Visible || !OverNav()) return;
                _navOpen = true;
                ApplyNav();
            };
            HookNavHover(_nav);

            Controls.Add(_content);
            Controls.Add(_navSpacer);
            Controls.Add(_footer);
            Controls.Add(_header);
            Controls.Add(_nav); // nicht angedockt: liegt ausgeklappt über dem Inhalt
            _nav.BringToFront();
            Resize += (s, e) => ApplyNav();
            _footer.LocationChanged += (s, e) => ApplyNav();
            _header.SizeChanged += (s, e) => ApplyNav();
            _navOpen = Prefs.NavPinned;
            ApplyNav();

            // ---------- Fenstergröße ----------
            MinimumSize = new Size(S(900), S(620));
            var wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int w = Prefs.WindowWidth > 0 ? Prefs.WindowWidth : S(1180);
            int h = Prefs.WindowHeight > 0 ? Prefs.WindowHeight : S(900);
            Size = new Size(Math.Min(w, wa.Width), Math.Min(h, wa.Height));
            Location = new Point(wa.X + Math.Max(0, (wa.Width - Width) / 2), wa.Y + Math.Max(0, (wa.Height - Height) / 2));

            bool usmtStart = usmtSid != null || ElevatedMode;
            _userNavigated = usmtStart;
            ShowPage(usmtStart ? (Page)_usmt : _backup);
            if (!_demo)
            {
                if (!ElevatedMode)
                    Shown += (s, e) =>
                    {
                        _backup.StartMeasure();
                        FindBackupAsync();
                    };
                AboutDialog.Updates = MakeUpdateHooks(); // Info-Fenster: Stand, „Jetzt prüfen“, automatisch prüfen/aktualisieren
                StartUpdateTimer();
            }
            Theme.Apply(this);
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        // ================================================================== Vorgänge

        /// <summary>
        /// Läuft gerade eine Sicherung oder Wiederherstellung, oder ist ein Update bestätigt (dann startet kein neuer Vorgang
        /// mehr, Regel „Hintergrundarbeit vor dem Beenden“)?
        /// </summary>
        public bool Busy { get { return _job != null || _updateGate; } }

        private volatile Job _job;
        private volatile bool _updateGate;

        /// <summary>
        /// Vorgang anmelden. Ab der Bestätigung eines Updates nicht mehr möglich (false, mit Hinweis): Das Programm wird gleich
        /// beendet, ein neuer Vorgang würde mittendrin abgebrochen.
        /// </summary>
        public bool TryStartJob(Job job)
        {
            if (_updateGate)
            {
                MessageBox.Show(this, "Profil Pilot wird gerade aktualisiert und startet gleich neu. Bitte danach erneut starten.",
                    Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            if (_job != null) return false;
            SetJob(job);
            return true;
        }

        public void SetJob(Job job)
        {
            _job = job;
            if (job == null && _closeWhenDone) BeginInvoke(new Action(Close));
            if (job == null && _update != null && !_closeWhenDone) BeginInvoke(new Action(TryAutoUpdate)); // wartendes automatisches Update
        }

        /// <summary>
        /// Mit Administratorrechten neu starten (für USMT). Windows fragt nach Zustimmung bzw. einem Administratorkonto.
        /// Das neue Fenster öffnet die Seite „Komplettes Profil (USMT)“ und wählt das Profil mit dieser SID vor.
        /// </summary>
        public void RestartElevated(string sid)
        {
            if (Busy) return;
            try
            {
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--usmt " + (Usmt.ValidSid(sid) ? sid : "-"))
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WorkingDirectory = Application.StartupPath
                };
                using (Process.Start(psi)) { }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) // 1223 = in der Abfrage abgebrochen
                    MessageBox.Show(this, "Profil Pilot konnte nicht mit Administratorrechten gestartet werden.\r\n\r\n" + ex.Message, Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Close();
        }

        public void SavePrefs()
        {
            if (_demo) return;
            try { Prefs.Save(); } catch { }
        }

        /// <summary>Im neuen Profil: passende Sicherung (gleicher Benutzername, anderes Konto) suchen und gleich anbieten.</summary>
        private async void FindBackupAsync()
        {
            string found = null;
            try { found = await Task.Run(() => RestorePage.FindBackup(Prefs)); }
            catch { }
            if (IsDisposed) return;
            if (found != null)
            {
                _restore.LoadSource(found, false);
                if (!_userNavigated && !Busy && _restore.HasSource) ShowPage(_restore);
            }
            else if (!string.IsNullOrEmpty(Prefs.LastSource) && Paths.SafeToTouch(Prefs.LastSource))
                _restore.LoadSource(Prefs.LastSource, false);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_job != null && !_exitForUpdate)
            {
                e.Cancel = true;
                if (MessageBox.Show(this, "Es läuft gerade ein Vorgang.\r\n\r\nAbbrechen und Profil Pilot beenden?", Ui.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                {
                    _closeWhenDone = true;
                    _job.Cts.Cancel();
                }
                return;
            }
            if (WindowState == FormWindowState.Normal)
            {
                Prefs.WindowWidth = Width;
                Prefs.WindowHeight = Height;
            }
            SavePrefs();
            _backup.Shutdown();
            base.OnFormClosing(e);
        }

        // ================================================================== Meldungen

        /// <summary>Kurze Meldung oben im Inhalt; Erfolg verschwindet nach 15 s, Fehler bleiben bis zum Klick.</summary>
        private void SetNotice(string text, Color color)
        {
            _noticeTimer.Stop();
            _notice.Text = text;
            _notice.ForeColor = color;
            _notice.Visible = true;
            _notice.Cursor = Cursors.Hand;
            _notice.Click -= HideNotice;
            _notice.Click += HideNotice;
            _tip.SetToolTip(_notice, "Klicken zum Ausblenden");
            if (color != Ui.Red) _noticeTimer.Start();
        }

        private void HideNotice(object sender, EventArgs e) { _notice.Visible = false; }

        private void Post(Action a)
        {
            if (IsDisposed) return;
            try { BeginInvoke(a); } catch { }
        }

        // ================================================================== Update-Prüfung (wie Wake on LAN)

        private void StartUpdateTimer()
        {
            if (AfterUpdate)
            {
                // Neustart durch das Update-Skript: Ergebnis melden (Technisches nur ins Fehlerprotokoll)
                string result = UpdateCheck.LastResult(UpdateAttemptId);
                if (result != null && result.StartsWith("OK"))
                {
                    string v = result.Substring(2).Trim();
                    SetNotice("Update auf Version " + v + " installiert.", Ui.Green);
                    ErrorLog.Add("Update", "Update auf Version " + v + " installiert");
                }
                else if (result != null && result.StartsWith("ZURUECK"))
                {
                    SetNotice("Vorherige Version wiederhergestellt – das Update kann jetzt erneut installiert werden.", Ui.Green);
                    ErrorLog.Add("Update", "Vorherige Version wiederhergestellt");
                }
                else if (result != null)
                {
                    ErrorLog.Add("Update", "Update nicht installiert: " + result);
                    SetNotice("Update nicht installiert – die bisherige Version läuft weiter. Einzelheiten stehen im Fehlerprotokoll.", Ui.Red);
                }
            }
            // still kurz nach jedem Start ohne die 20-Stunden-Sperre; danach alle 6 Stunden nachsehen, ob die Prüfung fällig ist
            bool atStart = true;
            _updateTimer.Tick += async (s, e) =>
            {
                _updateTimer.Interval = 6 * 3600000;
                bool first = atStart;
                atStart = false;
                await CheckForUpdates(false, first);
            };
            _updateTimer.Start();
            // „--aktualisieren“: gleich prüfen und installieren (ohne neue Rückfrage); Fehler werden gemeldet
            if (InstallNow && !_demo && !UpdateCheck.IsElevated)
                Post(async () =>
                {
                    // erst nach dem bestätigten Ende der alten Instanz installieren (Referenz: Wake on LAN 1.81,
                    // Fensterpositionen wiederherstellen 2.74: WaitForOldInstance); sonst melden und nichts tun
                    int old = InstallNowWaitFor;
                    string waitProblem = await Task.Run(() => WaitForOldInstance(old, 10000));
                    if (waitProblem != null)
                    {
                        ErrorLog.Add("Update", "Update nicht installiert: " + waitProblem);
                        MessageBox.Show(this, "Update nicht installiert – " + waitProblem + "\r\n\r\nBitte Profil Pilot vollständig beenden, neu starten und dann aktualisieren.",
                            "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    await CheckForUpdates(true);
                    if (_update != null && UpdateCheck.CanInstall(_update)) await InstallUpdate(true, true);
                });
        }

        /// <summary>
        /// Wartet höchstens timeout ms auf das Ende der Instanz mit dieser Prozess-ID (die alte, erhöhte Instanz vor dem
        /// Neustart mit normalen Rechten). null = Ende steht fest (beendet oder keine solche Prozess-ID mehr), sonst der Grund.
        /// Über PROCESS_QUERY_LIMITED_INFORMATION und GetExitCodeProcess, weil ein normaler Prozess auf einen erhöhten nicht
        /// mit SYNCHRONIZE warten darf. Referenz: Fensterpositionen wiederherstellen ab 2.74, Wake on LAN ab 1.81.
        /// </summary>
        private static string WaitForOldInstance(int pid, int timeout)
        {
            if (pid <= 0) return "Die vorherige Instanz ist unbekannt (Start ohne Prozess-ID).";
            if (pid == System.Diagnostics.Process.GetCurrentProcess().Id) return "Ungültige Prozess-ID der vorherigen Instanz.";
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero)
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if (error == 87) return null; // ERROR_INVALID_PARAMETER: kein Prozess mit dieser ID mehr
                return "Kein Zugriff auf die vorherige Instanz (Windows-Fehler " + error + ").";
            }
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    uint code;
                    if (!GetExitCodeProcess(h, out code))
                        return "Zustand der vorherigen Instanz nicht lesbar (Windows-Fehler " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + ").";
                    if (code != 259) return null; // nicht mehr STILL_ACTIVE
                    if (timer.ElapsedMilliseconds >= timeout) return "Die vorherige Instanz läuft nach " + (timeout / 1000) + " Sekunden noch.";
                    System.Threading.Thread.Sleep(200);
                }
            }
            finally { CloseHandle(h); }
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
        private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetExitCodeProcess")]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", EntryPoint = "CloseHandle")]
        private static extern bool CloseHandle(IntPtr handle);

        private UpdateHooks MakeUpdateHooks()
        {
            return new UpdateHooks
            {
                Status = UpdateState,
                Auto = () => Prefs.UpdateCheck,
                SetAuto = on =>
                {
                    Prefs.UpdateCheck = on;
                    SavePrefs();
                },
                CheckNow = () => CheckForUpdates(true),
                AutoInstall = () => Prefs.UpdateAutoInstall,
                SetAutoInstall = on =>
                {
                    Prefs.UpdateAutoInstall = on;
                    SavePrefs();
                    if (on && _update != null) TryAutoUpdate(); // schon eine neue Version bekannt: gleich versuchen
                },
                CanInstall = () => UpdateCheck.CanInstall(_update) || (_update != null && UpdateCheck.RepairPending) || (!InstallNow && UpdateCheck.OnlyElevationBlocks(_update)),
                Install = () => Post(() => { var t = InstallUpdate(); }), // erst nach dem Schließen des Info-Fensters
                OpenPage = OpenReleasePage
            };
        }

        /// <summary>Stand für das Info-Fenster: Symbol, Überschrift und zweite Zeile.</summary>
        private UpdateStatus UpdateState()
        {
            string last = Prefs.UpdateLast == DateTime.MinValue ? "" : "Zuletzt geprüft " + Prefs.UpdateLast.ToString("dd.MM.yyyy");
            if (_updateError != null && _updateError.Kind == UpdateKind.Failed) return _updateError;
            if (_update != null && _update.Problem != null)
                return new UpdateStatus(UpdateKind.Available, "Version " + _update.Version + " verfügbar", _update.Problem) { More = _update.ProblemDetail ?? "" };
            if (_update != null) return new UpdateStatus(UpdateKind.Available, "Version " + _update.Version + " verfügbar", last);
            if (_updateError != null) return _updateError;
            if (Prefs.UpdateLast == DateTime.MinValue) return new UpdateStatus(UpdateKind.Unknown, "Noch nicht geprüft", "");
            return new UpdateStatus(UpdateKind.Current, "Aktuell", last);
        }

        private Task<UpdateStatus> CheckForUpdates(bool manual) { return CheckForUpdates(manual, false); }

        /// <summary>
        /// Neueste Version auf GitHub abfragen. Automatisch (manual = false) still: beim Start (atStart) immer,
        /// die Nachprüfung alle 6 Stunden höchstens alle 20 Stunden. Fehler stehen nur im Info-Fenster.
        /// </summary>
        private async Task<UpdateStatus> CheckForUpdates(bool manual, bool atStart)
        {
            if (_demo || _updateRunning) return UpdateState();
            if (!manual && (!Prefs.UpdateCheck || (!atStart && (DateTime.Now - Prefs.UpdateLast).TotalHours < 20))) return UpdateState();
            _updateRunning = true;
            try
            {
                // Reste unterbrochener Updates, bei denen nichts zurückzusetzen ist, still aufräumen (nur unter der Sperre)
                var release = await Task.Run(() => { UpdateCheck.QuietCleanup(); return UpdateCheck.Latest(); });
                _updateError = null;
                Prefs.UpdateLast = DateTime.Now;
                SavePrefs();
                if (UpdateCheck.IsNewer(release.Version))
                {
                    _update = release;
                    ShowUpdateBar(true);
                    // „Automatisch aktualisieren“: ohne Rückfrage installieren, sobald nichts mehr läuft (nicht bei „Jetzt prüfen“)
                    if (Prefs.UpdateAutoInstall && !manual && (UpdateCheck.CanInstall(release) || (!InstallNow && UpdateCheck.OnlyElevationBlocks(release)))) Post(TryAutoUpdate);
                }
                else
                {
                    _update = null;
                    ShowUpdateBar(false);
                }
            }
            catch (Exception ex)
            {
                var st = UpdateStatus.FromError(ex);
                if (st.Kind != UpdateKind.Failed)
                {
                    // „Nur Vorabversionen“ ist kein Fehler: gilt als geprüft
                    _update = null;
                    _updateError = st;
                    Prefs.UpdateLast = DateTime.Now;
                    SavePrefs();
                }
                else _updateError = st;
            }
            finally { _updateRunning = false; }
            return UpdateState();
        }

        private void ShowUpdateBar(bool show)
        {
            show = show && _update != null;
            if (show)
            {
                _updateBar.Text = "Neue Version " + _update.Version + " verfügbar – installiert ist " + Ui.Version + ".";
                string blocker = UpdateCheck.InstallBlocker();
                if (blocker == null && _update.Problem != null)
                    blocker = "Profil Pilot installiert dieses Update nicht: " + _update.Problem + " " + _update.ProblemDetail + " Die Release-Seite ist trotzdem erreichbar.";
                // nicht abgeschlossenes Update: „Jetzt aktualisieren“ bietet die Wiederherstellung an
                bool repair = blocker == UpdateCheck.PendingText;
                bool restart = !InstallNow && UpdateCheck.OnlyElevationBlocks(_update);
                _updateBar.Install.Enabled = UpdateCheck.CanInstall(_update) || repair || restart;
                if (repair) blocker += " Ein Klick stellt die vorherige Version wieder her.";
                if (restart) blocker = "Profil Pilot läuft mit Administratorrechten: Ein Klick startet es mit normalen Rechten neu und installiert dann das Update.";
                _tip.SetToolTip(_updateBar.Install, blocker ?? (string.IsNullOrEmpty(_update.ZipUrl) ? "Im Release ist keine passende ZIP-Datei." :
                    "ZIP herunterladen, Programm beenden, EXE und Liesmich ersetzen und neu starten.\r\nEinstellungen und Sicherungen bleiben erhalten."));
                _tip.SetToolTip(_updateBar, string.IsNullOrEmpty(_update.Notes) ? "Die Änderungen stehen auf der Release-Seite." : "Änderungen:\r\n" + _update.Notes);
            }
            if (show == _updateHost.Visible) return;
            _updateHost.Visible = show;
            // Fenster um die Leiste vergrößern, soweit der Bildschirm reicht
            if (show && WindowState == FormWindowState.Normal)
            {
                var wa = Screen.FromControl(this).WorkingArea;
                int grow = Math.Min(_updateHost.Height, wa.Bottom - Bottom);
                if (grow > 0) Height += grow;
            }
        }

        private void OpenReleasePage()
        {
            Ui.Open(_update != null && !string.IsNullOrEmpty(_update.Url) ? _update.Url : UpdateCheck.ReleasesPage);
        }

        /// <summary>Beschäftigt: ein Vorgang läuft oder ein Dialog ist offen. Dann nicht automatisch aktualisieren.</summary>
        private bool BusyForUpdate()
        {
            if (Busy) return true;
            foreach (Form f in Application.OpenForms)
                if (f.Visible && f.Modal) return true;
            return false;
        }

        /// <summary>„Automatisch aktualisieren“: installieren, wenn nichts läuft – sonst alle 5 Minuten erneut versuchen.</summary>
        private void TryAutoUpdate()
        {
            if (_update == null || _installing || _demo || !Prefs.UpdateAutoInstall || !Prefs.UpdateCheck) return;
            // läuft Profil Pilot mit Administratorrechten: mit normalen Rechten neu starten und dort installieren
            // (nie nach „--aktualisieren“, damit sich nichts im Kreis startet)
            bool restart = !InstallNow && UpdateCheck.OnlyElevationBlocks(_update);
            if (!restart && (!UpdateCheck.CanInstall(_update) || UpdateCheck.Busy)) return;
            if (BusyForUpdate())
            {
                if (!_autoUpdateHooked)
                {
                    _autoUpdateHooked = true;
                    _autoUpdateRetry.Tick += (s, e) => { _autoUpdateRetry.Stop(); TryAutoUpdate(); };
                }
                _autoUpdateRetry.Stop();
                _autoUpdateRetry.Start();
                return;
            }
            if (restart)
            {
                if (UpdateCheck.RestartUnelevated(false)) { _exitForUpdate = true; Close(); }
                return;
            }
            Post(() => { var t = InstallUpdate(true); });
        }

        private Task InstallUpdate() { return InstallUpdate(false, false); }
        private Task InstallUpdate(bool automatic) { return InstallUpdate(automatic, false); }

        /// <param name="report">Fehler melden, auch ohne Rückfrage (nach „--aktualisieren“ wollte der Benutzer das Update ausdrücklich).</param>
        private async Task InstallUpdate(bool automatic, bool report)
        {
            if (_update == null || _installing) return;
            var info = _update;
            if (Busy)
            {
                if (!automatic)
                    MessageBox.Show(this, "Es läuft gerade ein Vorgang. Bitte erst danach aktualisieren.", "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!automatic && UpdateCheck.Busy)
            {
                MessageBox.Show(this, "Ein Update läuft bereits.", "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            UpdateCheck.QuietCleanup();
            if (!automatic && UpdateCheck.RepairPending)
            {
                // ein früheres Update wurde nicht abgeschlossen: erst die vorherige Version wiederherstellen
                if (UpdateCheck.OfferRepair(this, false))
                {
                    ErrorLog.Add("Update", "Vorherige Version wird wiederhergestellt");
                    _exitForUpdate = true; // das Skript wartet auf das Programmende und startet danach neu
                    Close();
                }
                return;
            }
            if (!automatic && !InstallNow && UpdateCheck.OnlyElevationBlocks(info))
            {
                // nicht mit Administratorrechten aktualisieren, sondern mit normalen Rechten neu starten und dort installieren
                if (MessageBox.Show(this, "Profil Pilot läuft gerade mit Administratorrechten. Für das Update startet Profil Pilot mit normalen Rechten neu " +
                    "und installiert dann Version " + info.Version + ".\r\nEinstellungen und Sicherungen bleiben erhalten.\r\n\r\nJetzt aktualisieren?",
                    "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (Busy) return; // während der Rückfrage gestartet
                if (UpdateCheck.RestartUnelevated(false))
                {
                    _exitForUpdate = true; // die neue Instanz wartet auf die Einzelinstanz-Sperre und installiert dann
                    Close();
                    return;
                }
                // Neustart nicht möglich: wie bisher auf den normalen Start verweisen (Meldung unten)
            }
            if (!automatic && !UpdateCheck.CanInstall(info))
            {
                string why = UpdateCheck.InstallBlocker() ?? (info.Problem != null ? "Profil Pilot installiert dieses Update nicht: " + info.Problem +
                    (string.IsNullOrEmpty(info.ProblemDetail) ? "" : "\r\n\r\n" + info.ProblemDetail) : "Im Release ist keine passende ZIP-Datei.");
                if (MessageBox.Show(this, why + "\r\n\r\nRelease-Seite auf GitHub öffnen?", "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    OpenReleasePage();
                return;
            }
            if (!automatic && MessageBox.Show(this, "Profil Pilot wird beendet, auf Version " + info.Version + " aktualisiert und neu gestartet.\r\n" +
                "Einstellungen und Sicherungen bleiben erhalten.\r\n\r\nJetzt aktualisieren?", "Update", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (Busy) return; // während der Rückfrage gestartet
            // ab hier startet kein neuer Vorgang mehr (Regel „Hintergrundarbeit vor dem Beenden“); unmittelbar vor dem Start
            // des Update-Skripts wird noch einmal geprüft
            _updateGate = true;
            UpdateCheck.BeforeStart = () => _job != null ? "Es läuft gerade ein Vorgang." : null;
            _installing = true;
            foreach (var b in new[] { _updateBar.Install, _updateBar.Page, _updateBar.Later }) b.Enabled = false;
            string barText = _updateBar.Text;
            try
            {
                _updateBar.Text = "Lade Version " + info.Version + " …";
                await UpdateCheck.Install(info, percent => Post(() => _updateBar.Text = "Lade Version " + info.Version + " … " + percent + " %"), false);
                ErrorLog.Add("Update", "Update auf Version " + info.Version + " wird " + (automatic ? "automatisch " : "") + "installiert");
                _exitForUpdate = true; // wirklich beenden – das Skript wartet darauf und startet neu
                Close();
            }
            catch (Exception ex)
            {
                UpdateCheck.BeforeStart = null;
                _updateGate = false;
                _updateBar.Text = barText;
                foreach (var b in new[] { _updateBar.Page, _updateBar.Later }) b.Enabled = true;
                _updateBar.Install.Enabled = UpdateCheck.CanInstall(info) || UpdateCheck.RepairPending;
                _installing = false;
                if (ex.Data.Contains("Verschoben"))
                {
                    // doch noch ein Vorgang: verschieben; automatisch erneut, sobald er fertig ist (SetJob ruft TryAutoUpdate)
                    ErrorLog.Add("Update", ex.Message);
                    if (!automatic)
                        MessageBox.Show(this, "Es läuft gerade ein Vorgang. Bitte erst danach aktualisieren.", "Update", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (automatic)
                {
                    // automatisch: keine Meldung – Hinweisleiste bleibt, Kurzmeldung mit „Details“ steht im Info-Fenster
                    _updateError = UpdateStatus.FromError(ex);
                    ErrorLog.Add("Update", "Automatisches Update fehlgeschlagen: " + ex.Message);
                    if (report)
                        MessageBox.Show(this, "Update nicht installiert – Profil Pilot läuft in der bisherigen Version weiter.\r\n\r\n" + ex.Message,
                            "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                MessageBox.Show(this, ex.Message, "Update", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ================================================================== Seiten

        private void ShowPage(Page page)
        {
            if (ElevatedMode) page = _usmt; // mit Adminrechten nur USMT
            CloseNav();
            if (_current != page)
            {
                SuspendLayout();
                if (_current != null) _current.Visible = false;
                _current = page;
                _title.Text = page.Title;
                page.Visible = true;
                page.BringToFront();
                ResumeLayout(true);
                page.Arrange();
            }
            _navPrep.Selected = page == _prep;
            _navBackup.Selected = page == _backup;
            _navRestore.Selected = page == _restore;
            _navUsmt.Selected = page == _usmt;
            _nav.BringToFront();
        }

        // Screenshots (Demo.cs)
        internal BackupPage DemoBackup { get { return _backup; } }
        internal RestorePage DemoRestore { get { return _restore; } }
        internal void DemoShow(string page)
        {
            ShowPage(page == "vorbereitung" ? (Page)_prep : page == "wiederherstellen" ? (Page)_restore : page == "usmt" ? (Page)_usmt : _backup);
        }

        private void ShowSettingsMenu()
        {
            CloseNav();
            var current = _current == _prep ? _navPrep : _current == _restore ? _navRestore : _current == _usmt ? _navUsmt : _navBackup;
            current.Selected = false;
            _navMore.Selected = true;
            _navMenuOpen = true;
            var b = new ModernMenuBuilder(this);
            var menu = b.CreateMenu();
            menu.Items.Add(b.Item("Info über " + Ui.AppName, MenuHelper.Info, () => AboutDialog.ShowFor(this)));
            menu.Items.Add(b.Item("Anleitung", MenuHelper.Document, () =>
            {
                string p = Path.Combine(Application.StartupPath, "Liesmich.txt");
                if (File.Exists(p)) Ui.Open(p);
                else MessageBox.Show(this, "Liesmich.txt wurde im Programmordner nicht gefunden.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(b.Item("Protokolle öffnen", MenuHelper.Folder, () =>
            {
                try { Directory.CreateDirectory(Settings.LogFolder); } catch { }
                Shell.OpenFolder(Settings.LogFolder);
            }));
            menu.Items.Add(b.Item("Fehlerprotokoll", MenuHelper.Document, () =>
            {
                if (File.Exists(ErrorLog.FilePath)) Shell.OpenText(ErrorLog.FilePath);
                else MessageBox.Show(this, "Das Fehlerprotokoll ist leer.", Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }));
            menu.Closed += (s, e) =>
            {
                _navMenuOpen = false;
                if (!_navMore.IsDisposed) _navMore.Selected = false;
                if (!current.IsDisposed) current.Selected = true;
                BeginInvoke(new Action(menu.Dispose));
            };
            MenuHelper.ShowOnScreen(menu, _navMore, new Point(_navMore.Width + S(4), _navMore.Height), ToolStripDropDownDirection.AboveRight);
        }

        // ================================================================== Navigation (wie Wake on LAN)

        private bool OverNav() { return _nav.RectangleToScreen(_nav.ClientRectangle).Contains(Cursor.Position); }

        private void HookNavHover(Control c)
        {
            c.MouseEnter += (s, e) => { if (!Prefs.NavPinned && !_navOpen && !_navHover.Enabled) _navHover.Start(); };
            c.MouseLeave += (s, e) => { if (!OverNav()) _navHover.Stop(); };
            foreach (Control child in c.Controls) HookNavHover(child);
        }

        private NavButton AddNav(string text, char glyph, Action click)
        {
            var b = new NavButton(text, glyph, k);
            b.Click += (s, e) => click();
            _nav.Controls.Add(b);
            return b;
        }

        private void CloseNav()
        {
            if (!Prefs.NavPinned && _navOpen) { _navOpen = false; ApplyNav(); }
        }

        private void SetNavPinned(bool pinned)
        {
            Prefs.NavPinned = pinned;
            SavePrefs();
            _navOpen = pinned;
            ApplyNav();
        }

        private void ApplyNav()
        {
            if (_nav == null || _footer == null || _header == null || _navMore == null) return;
            bool pinned = Prefs.NavPinned;
            bool open = pinned || _navOpen;
            int full = S(230), compact = S(68);
            if (_navSpacer.Width != (pinned ? full : compact)) _navSpacer.Width = pinned ? full : compact;
            int top = _header.Bottom, h = Math.Max(0, _footer.Top - _header.Bottom);
            _nav.SetBounds(0, top, open ? full : compact, h);
            _nav.BringToFront();
            _navPin.Visible = open;
            _navPin.Glyph = pinned ? MenuHelper.Unpin : MenuHelper.Pin;
            string pinText = pinned ? "Navigation lösen (einklappbar)" : "Navigation anpinnen";
            _navPin.AccessibleName = pinText;
            _tip.SetToolTip(_navPin, pinText);
            _nav.Invalidate();
            _navPin.Invalidate();
            LayoutNav();
        }

        private void LayoutNav()
        {
            if (_navMore == null) return;
            int x = S(10), w = _nav.Width - S(20), h = S(40);
            int y = S(4);
            _navMenu.SetBounds(x, y, S(48), h);
            _navPin.SetBounds(_nav.Width - S(10) - S(36), y + (h - S(36)) / 2, S(36), S(36));
            y += h + S(10);
            foreach (var b in new[] { _navPrep, _navBackup, _navRestore, _navUsmt })
            {
                // Sichtbarkeit aus der Regel, nicht aus b.Visible: der Getter liefert false, solange das Fenster noch nicht angezeigt ist
                bool show = !ElevatedMode || b == _navUsmt;
                if (b.Visible != show) b.Visible = show;
                if (!show) continue;
                b.SetBounds(x, y, w, h);
                y += h + S(4);
            }
            _navMore.SetBounds(x, _nav.Height - S(14) - h, w, h);
        }
    }

    /// <summary>Systemprogramme nur über feste Pfade starten.</summary>
    internal static class Shell
    {
        /// <summary>Internetadresse im Standardbrowser öffnen (über den Explorer, auch aus einem Programm mit Adminrechten nicht erhöht).</summary>
        public static void OpenUrl(string url)
        {
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            OpenFolder(url);
        }

        /// <summary>Textdatei im Editor öffnen (fester Pfad; aus einem Programm mit Adminrechten ebenfalls erhöht).</summary>
        public static void OpenText(string path)
        {
            try
            {
                string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
                using (Process.Start(new ProcessStartInfo(notepad, "\"" + path + "\"") { UseShellExecute = false })) { }
            }
            catch { }
        }

        public static void OpenFolder(string path)
        {
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                using (Process.Start(new ProcessStartInfo(explorer, "\"" + path + "\"") { UseShellExecute = false })) { }
            }
            catch { }
        }
    }
}
