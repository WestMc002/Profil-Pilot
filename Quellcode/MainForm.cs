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
        private readonly NavButton _navMenu, _navPin, _navPrep, _navBackup, _navRestore, _navUsmt, _navMore, _navExit;
        private readonly PrepPage _prep;
        private readonly BackupPage _backup;
        private readonly RestorePage _restore;
        private readonly UsmtPage _usmt;
        private readonly SettingsPage _settings;
        private readonly ModernToolTip _tip = new ModernToolTip();
        private readonly System.Windows.Forms.Timer _navTimer = new System.Windows.Forms.Timer { Interval = 400 };
        private readonly System.Windows.Forms.Timer _navHover = new System.Windows.Forms.Timer { Interval = 400 };
        private Page _current, _previous;
        private bool _navOpen, _userNavigated, _closeWhenDone;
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
        /// <summary>Kennung des Updateauftrags bei „--aktualisieren“ (Named Pipe der alten Instanz).</summary>
        public static string InstallNowToken;
        /// <summary>Versuchskennung aus „--nach-update &lt;Kennung&gt;“, sonst null.</summary>
        public static string UpdateAttemptId;

        public MainForm(Settings prefs, string usmtSid) : this(prefs, usmtSid, false) { }

        /// <summary>demo: Screenshots mit Beispieldaten (keine Prüfung, kein Messen, nichts speichern).</summary>
        public MainForm(Settings prefs, string usmtSid, bool demo)
        {
            Prefs = prefs;
            _demo = demo;
            ElevatedMode = !demo && Usmt.CopyBlocked; // ohne normale Rechte (AlwaysElevated) alle Seiten wie sonst
            Theme.Refresh();
            Text = Ui.AppName;
            Icon = Ui.WindowIcon();
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            StartPosition = FormStartPosition.Manual;
            using (var g = CreateGraphics()) k = g.DpiX / 96f;

            _header = new HeaderPanel(Ui.AppName, L.T("Benutzerprofil sichern und in ein neues Profil übernehmen"), k);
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
            _settings = new SettingsPage(this, k) { Dock = DockStyle.Fill, Visible = false };
            WireSettings();
            _content = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Back, Padding = new Padding(S(4), S(4), S(4), 0) };
            _content.Controls.Add(_prep);
            _content.Controls.Add(_backup);
            _content.Controls.Add(_restore);
            _content.Controls.Add(_usmt);
            _content.Controls.Add(_settings);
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
            _navMenu.AccessibleName = L.T("Navigation aus- bzw. einklappen");
            _tip.SetToolTip(_navMenu, L.T("Navigation aus- bzw. einklappen"));
            _navPin = AddNav("", MenuHelper.Pin, () => SetNavPinned(!Prefs.NavPinned));
            _navPin.IconOnly = true;
            _navPrep = AddNav(L.T("Vor dem Umzug"), MenuHelper.Checklist, () => { _userNavigated = true; ShowPage(_prep); });
            _navBackup = AddNav(L.T("Sichern"), MenuHelper.Upload, () => { _userNavigated = true; ShowPage(_backup); });
            _navRestore = AddNav(L.T("Wiederherstellen"), MenuHelper.Download, () => { _userNavigated = true; ShowPage(_restore); });
            _navUsmt = AddNav(L.T("Komplettes Profil (USMT)"), MenuHelper.Sync, () => { _userNavigated = true; ShowPage(_usmt); });
            // unten: „Einstellungen“ öffnet eine eigene Seite, direkt darunter „Beenden“ (globale Vorgabe vom 03.12.2026)
            _navMore = AddNav(L.T("Einstellungen"), MenuHelper.Settings, () => { _userNavigated = true; ShowPage(_settings); });
            _navExit = AddNav(L.T("Beenden"), MenuHelper.Power, Close);
            _nav.Resize += (s, e) => LayoutNav();
            _navTimer.Tick += (s, e) =>
            {
                if (!_navOpen || Prefs.NavPinned || _nav.Capture || !Visible) return;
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

            // ---------- Fenstergröße und -position (globale Vorgabe vom 03.12.2026, Referenz: Wake on LAN ab 1.113) ----------
            MinimumSize = new Size(S(900), S(620));
            bool keep = !_demo && Prefs.WindowWidth > 0 && Prefs.WindowHeight > 0;
            int w = keep ? Prefs.WindowWidth : S(DefaultWidth);
            int h = keep ? Prefs.WindowHeight : S(DefaultHeight);
            // Layout 1 (ab 1.27): bis 1.26 wuchs das Fenster mit jedem Update um die Hinweisleiste und blieb so gespeichert –
            // einmalig höchstens auf die Standardhöhe begrenzen (eine kleinere gespeicherte Höhe und die Breite bleiben)
            if (keep && Prefs.LayoutVersion < 1) h = Math.Min(h, S(DefaultHeight));
            // Größe skalierungsunabhängig: bei anderer Anzeigeskalierung als beim Speichern umrechnen
            if (keep && Prefs.WindowScale > 0 && Prefs.WindowScale != ScalePercent)
            {
                w = (int)Math.Round(w * (double)ScalePercent / Prefs.WindowScale);
                h = (int)Math.Round(h * (double)ScalePercent / Prefs.WindowScale);
            }
            // immer mittig – auf dem Bildschirm, auf dem das Fenster zuletzt war; fehlt er (oder beim ersten Start):
            // auf dem Bildschirm mit dem Mauszeiger
            Screen screen = Screen.FromPoint(Cursor.Position);
            if (!_demo && !string.IsNullOrEmpty(Prefs.WindowScreen))
                foreach (var sc in Screen.AllScreens)
                    if (string.Equals(sc.DeviceName, Prefs.WindowScreen, StringComparison.OrdinalIgnoreCase)) { screen = sc; break; }
            var wa = screen.WorkingArea;
            Size = new Size(Math.Max(MinimumSize.Width, Math.Min(w, wa.Width)), Math.Max(MinimumSize.Height, Math.Min(h, wa.Height)));
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
            // „Fensterposition merken“: an der gespeicherten Stelle (relativ zum Bildschirm), ganz im Arbeitsbereich gehalten;
            // nur wenn der gespeicherte Bildschirm noch da ist, sonst mittig wie oben
            if (keep && Prefs.WindowRememberPosition && string.Equals(screen.DeviceName, Prefs.WindowScreen, StringComparison.OrdinalIgnoreCase))
            {
                double f = Prefs.WindowScale > 0 ? (double)ScalePercent / Prefs.WindowScale : 1;
                int x = wa.X + (int)Math.Round(Prefs.WindowX * f), y = wa.Y + (int)Math.Round(Prefs.WindowY * f);
                x = Math.Max(wa.Left, Math.Min(x, wa.Right - Width));
                y = Math.Max(wa.Top, Math.Min(y, wa.Bottom - Height));
                Location = new Point(x, y);
            }
            if (keep && Prefs.WindowMaximized) WindowState = FormWindowState.Maximized;
            // auch beim Ziehen speichern (kurz danach), damit nach einem Absturz nicht die alte Größe zurückkommt
            _sizeSave.Tick += (s, e) => { _sizeSave.Stop(); SaveWindowSize(); };
            ResizeEnd += (s, e) => { if (!_demo) { _sizeSave.Stop(); _sizeSave.Start(); } };
            SizeChanged += (s, e) =>
            {
                if (_demo || !IsHandleCreated || WindowState == _lastState) return;
                _lastState = WindowState; // Maximieren/Wiederherstellen
                if (WindowState != FormWindowState.Minimized) { _sizeSave.Stop(); _sizeSave.Start(); }
            };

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

        // ================================================================== Fenstergröße

        private const int DefaultWidth = 1180, DefaultHeight = 900;
        private readonly System.Windows.Forms.Timer _sizeSave = new System.Windows.Forms.Timer { Interval = 1000 };
        private FormWindowState _lastState = FormWindowState.Normal;
        private int ScalePercent { get { return (int)Math.Round(k * 100); } }
        /// <summary>Um so viel ist das Fenster für die Hinweisleiste gewachsen (zählt nicht zur gespeicherten Größe).</summary>
        private int _barGrow;

        /// <summary>„Standardgröße wiederherstellen“: Standardgröße, mittig auf dem aktuellen Bildschirm.</summary>
        private void ResetWindowSize()
        {
            WindowState = FormWindowState.Normal;
            _barGrow = 0;
            var wa = Screen.FromControl(this).WorkingArea;
            Size = new Size(Math.Min(S(DefaultWidth), wa.Width), Math.Min(S(DefaultHeight) + (_updateHost.Visible ? _updateHost.Height : 0), wa.Height));
            if (_updateHost.Visible) _barGrow = Math.Max(0, Height - S(DefaultHeight));
            Location = new Point(wa.X + (wa.Width - Width) / 2, wa.Y + (wa.Height - Height) / 2);
            SaveWindowSize();
        }

        /// <summary>
        /// Normale Größe (ohne Hinweisleiste), maximiert, Bildschirm und Lage speichern. Beim Schließen, vor dem Update-Neustart
        /// und etwa 1 s nach einer Größenänderung oder Verschiebung; nur lokal, nie in den Screenshots.
        /// </summary>
        private void SaveWindowSize()
        {
            if (_demo) return;
            bool changed = false;
            // minimiert: Bildschirm und „maximiert“ nicht aus dem minimierten Zustand ablesen, die bisherigen Werte bleiben
            if (WindowState != FormWindowState.Minimized && IsHandleCreated)
            {
                bool maximized = WindowState == FormWindowState.Maximized;
                var normal = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                var scr = maximized ? Screen.FromControl(this) : Screen.FromRectangle(normal);
                string screen = scr.DeviceName;
                int x = normal.X - scr.WorkingArea.X, y = normal.Y - scr.WorkingArea.Y;
                if (maximized != Prefs.WindowMaximized || !string.Equals(screen, Prefs.WindowScreen, StringComparison.Ordinal) ||
                    x != Prefs.WindowX || y != Prefs.WindowY)
                {
                    Prefs.WindowMaximized = maximized;
                    Prefs.WindowScreen = screen;
                    Prefs.WindowX = x;
                    Prefs.WindowY = y;
                    changed = true;
                }
            }
            if (ScalePercent != Prefs.WindowScale) { Prefs.WindowScale = ScalePercent; changed = true; }
            var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
            // ohne die Höhe der Hinweisleiste speichern, sonst kommt das Fenster nach dem Update-Neustart größer zurück
            if (_barGrow > 0) size = new Size(size.Width, Math.Max(MinimumSize.Height, size.Height - _barGrow));
            if (changed || size.Width != Prefs.WindowWidth || size.Height != Prefs.WindowHeight || Prefs.LayoutVersion != Settings.CurrentLayout)
            {
                Prefs.LayoutVersion = Settings.CurrentLayout;
                Prefs.WindowWidth = size.Width;
                Prefs.WindowHeight = size.Height;
                SavePrefs();
            }
        }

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
                MessageBox.Show(this, L.T("Profil Pilot wird gerade aktualisiert und startet gleich neu. Bitte danach erneut starten."),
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
            // Standby nach Leerlauf verhindern, solange ein Vorgang läuft (ab 1.29, Vorbild Sync Pilot 1.129)
            if (job != null && !_demo) StayAwake.Begin();
            else if (job == null) StayAwake.End();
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
                    MessageBox.Show(this, L.F("Profil Pilot konnte nicht mit Administratorrechten gestartet werden.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Close();
        }

        public void SavePrefs()
        {
            if (_demo || Settings.Problem != null) return; // nicht geladene Einstellungen: beim Start gemeldet, nichts nebenbei schreiben
            try { Prefs.Save(); }
            catch (Exception ex) { ErrorLog.Add("Einstellungen", "Nicht gespeichert: " + ex.Message); }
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
                if (MessageBox.Show(this, L.T("Es läuft gerade ein Vorgang.\r\n\r\nAbbrechen und Profil Pilot beenden?"), Ui.AppName,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
                {
                    _closeWhenDone = true;
                    _job.Cts.Cancel();
                }
                return;
            }
            // ungespeicherte Einstellungen: nachfragen (nicht beim Beenden für ein Update oder einen Neustart)
            if (!_exitForUpdate && e.CloseReason == CloseReason.UserClosing && !ConfirmLeaveSettings())
            {
                e.Cancel = true;
                return;
            }
            _sizeSave.Stop();
            SaveWindowSize();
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
            _tip.SetToolTip(_notice, L.T("Klicken zum Ausblenden"));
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
                    SetNotice(L.F("Update auf Version {0} installiert.", Ui.ShortVersion(v)), Ui.Green);
                    ErrorLog.Add("Update", "Update auf Version " + v + " installiert");
                }
                else if (result != null && result.StartsWith("ZURUECK"))
                {
                    SetNotice(L.T("Vorherige Version wiederhergestellt – das Update kann jetzt erneut installiert werden."), Ui.Green);
                    ErrorLog.Add("Update", "Vorherige Version wiederhergestellt");
                }
                else if (result != null)
                {
                    ErrorLog.Add("Update", "Update nicht installiert: " + result);
                    SetNotice(L.T("Update nicht installiert – die bisherige Version läuft weiter. Einzelheiten stehen im Fehlerprotokoll."), Ui.Red);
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
                    // zuerst den Updateauftrag der alten Instanz über die Named Pipe übernehmen und bestätigen (globale
                    // Vorgabe vom 07.12.2026); ohne Auftrag normal weiterlaufen und nichts installieren
                    string token = InstallNowToken;
                    string approvedVersion = null, approvedSha = null;
                    string refused = await Task.Run(() => UpdateCheck.AcceptRestart(old, token, out approvedVersion, out approvedSha));
                    if (refused != null)
                    {
                        ErrorLog.Add("Update", "Update nicht installiert – Updateauftrag " + refused);
                        InstallNow = false; // ohne Auftrag normal weiterlaufen, die Update-Prüfung läuft wie nach jedem Start
                        return;
                    }
                    Msg waitProblem = await Task.Run(() => WaitForOldInstance(old, 10000));
                    if (waitProblem != null)
                    {
                        ErrorLog.Add("Update", "Update nicht installiert: " + waitProblem.De);
                        MessageBox.Show(this, L.F("Update nicht installiert – {0}\r\n\r\nBitte Profil Pilot vollständig beenden, neu starten und dann aktualisieren.", waitProblem),
                            L.T("Update"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        await EndInstallNow();
                        return;
                    }
                    await CheckForUpdates(true);
                    if (_update == null || !UpdateCheck.CanInstall(_update)) { await EndInstallNow(); return; }
                    // ohne Rückfrage nur genau das Release, dem in der alten Instanz zugestimmt wurde (Version und signierte
                    // Prüfsumme aus dem Auftrag); ist inzwischen ein anderes veröffentlicht, erneut fragen
                    if (!string.Equals(_update.Version, approvedVersion, StringComparison.Ordinal) ||
                        !string.Equals(_update.Sha256, approvedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        ErrorLog.Add("Update", "Updateauftrag für Version " + approvedVersion + ", gefunden wurde " + _update.Version +
                            " (oder eine andere Prüfsumme) – nicht ohne neue Zustimmung installiert");
                        await InstallUpdate(false, false);
                        if (!_exitForUpdate) await EndInstallNow();
                        return;
                    }
                    await InstallUpdate(true, true);
                    if (!_exitForUpdate) await EndInstallNow();
                });
        }

        /// <summary>
        /// Updateauftrag übernommen, aber nichts installiert (kein Update mehr, anderes Release abgelehnt, Installation
        /// gescheitert, Ende der alten Instanz nicht bestätigt): den Merker für die sofortige Installation zurücksetzen und
        /// die normale Update-Prüfung wie nach einem Start ausführen (mit „Automatisch aktualisieren“). Sonst bliebe
        /// „--aktualisieren“ für die ganze Sitzung stehen (globale Vorgabe vom 13.12.2026, Referenz: RDP Pilot ab 1.74).
        /// </summary>
        private async Task EndInstallNow()
        {
            InstallNow = false;
            if (_exitForUpdate || IsDisposed) return;
            ErrorLog.Add("Update", "Updateauftrag ohne Installation beendet – normale Update-Prüfung");
            await CheckForUpdates(false, true);
        }

        /// <summary>
        /// Wartet höchstens timeout ms auf das Ende der Instanz mit dieser Prozess-ID (die alte, erhöhte Instanz vor dem
        /// Neustart mit normalen Rechten). null = Ende steht fest (beendet oder keine solche Prozess-ID mehr), sonst der Grund.
        /// Über PROCESS_QUERY_LIMITED_INFORMATION und GetExitCodeProcess, weil ein normaler Prozess auf einen erhöhten nicht
        /// mit SYNCHRONIZE warten darf. Referenz: Fensterpositionen wiederherstellen ab 2.74, Wake on LAN ab 1.81.
        /// </summary>
        private static Msg WaitForOldInstance(int pid, int timeout)
        {
            if (pid <= 0) return Msg.Both("Die vorherige Instanz ist unbekannt (Start ohne Prozess-ID).");
            if (pid == System.Diagnostics.Process.GetCurrentProcess().Id) return Msg.Both("Ungültige Prozess-ID der vorherigen Instanz.");
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero)
            {
                int error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                if (error == 87) return null; // ERROR_INVALID_PARAMETER: kein Prozess mit dieser ID mehr
                return Msg.Both("Kein Zugriff auf die vorherige Instanz (Windows-Fehler {0}).", error);
            }
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                while (true)
                {
                    uint code;
                    if (!GetExitCodeProcess(h, out code))
                        return Msg.Both("Zustand der vorherigen Instanz nicht lesbar (Windows-Fehler {0}).", System.Runtime.InteropServices.Marshal.GetLastWin32Error());
                    if (code != 259) return null; // nicht mehr STILL_ACTIVE
                    if (timer.ElapsedMilliseconds >= timeout) return Msg.Both("Die vorherige Instanz läuft nach {0} Sekunden noch.", timeout / 1000);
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
            string last = Prefs.UpdateLast == DateTime.MinValue ? "" : L.F("Zuletzt geprüft {0}", L.Date(Prefs.UpdateLast));
            if (_updateError != null && _updateError.Kind == UpdateKind.Failed) return _updateError;
            if (_update != null && _update.Problem != null)
                return new UpdateStatus(UpdateKind.Available, L.F("Version {0} verfügbar", Ui.ShortVersion(_update.Version)), _update.Problem) { More = _update.ProblemDetail ?? "" };
            if (_update != null) return new UpdateStatus(UpdateKind.Available, L.F("Version {0} verfügbar", Ui.ShortVersion(_update.Version)), last);
            if (_updateError != null) return _updateError;
            if (Prefs.UpdateLast == DateTime.MinValue) return new UpdateStatus(UpdateKind.Unknown, L.T("Noch nicht geprüft"), "");
            return new UpdateStatus(UpdateKind.Current, L.T("Aktuell"), last);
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
                _updateBar.Text = L.F("Neue Version {0} verfügbar – installiert ist {1}.", Ui.ShortVersion(_update.Version), Ui.DisplayVersion);
                string blocker = UpdateCheck.InstallBlocker();
                if (blocker == null && _update.Problem != null)
                    blocker = L.F("Profil Pilot installiert dieses Update nicht: {0} {1} Die Release-Seite ist trotzdem erreichbar.", _update.Problem, _update.ProblemDetail);
                // nicht abgeschlossenes Update: „Jetzt aktualisieren“ bietet die Wiederherstellung an
                bool repair = blocker == UpdateCheck.PendingText;
                bool restart = !InstallNow && UpdateCheck.OnlyElevationBlocks(_update);
                _updateBar.Install.Enabled = UpdateCheck.CanInstall(_update) || repair || restart;
                if (repair) blocker += L.T(" Ein Klick stellt die vorherige Version wieder her.");
                if (restart) blocker = L.T("Profil Pilot läuft mit Administratorrechten: Ein Klick startet es mit normalen Rechten neu und installiert dann das Update.");
                _tip.SetToolTip(_updateBar.Install, blocker ?? (string.IsNullOrEmpty(_update.ZipUrl) ? L.T("Im Release ist keine passende ZIP-Datei.") :
                    L.T("ZIP herunterladen, Programm beenden, EXE und Liesmich ersetzen und neu starten.\r\nEinstellungen und Sicherungen bleiben erhalten.")));
                _tip.SetToolTip(_updateBar, string.IsNullOrEmpty(_update.NotesShown) ? L.T("Die Änderungen stehen auf der Release-Seite.") : L.F("Änderungen:\r\n{0}", _update.NotesShown));
            }
            if (show == _updateHost.Visible) return;
            _updateHost.Visible = show;
            // Fenster um die Leiste vergrößern, soweit der Bildschirm reicht, und beim Ausblenden um genau diesen Betrag wieder
            // verkleinern; sonst wuchs das Fenster mit jedem Update, weil die Größe gespeichert wird (globale Vorgabe vom 03.12.2026)
            if (show && WindowState == FormWindowState.Normal)
            {
                var wa = Screen.FromControl(this).WorkingArea;
                int grow = Math.Min(_updateHost.Height, wa.Bottom - Bottom);
                if (grow > 0) { Height += grow; _barGrow = grow; }
            }
            else if (!show && _barGrow > 0)
            {
                if (WindowState == FormWindowState.Normal) Height = Math.Max(MinimumSize.Height, Height - _barGrow);
                _barGrow = 0;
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
            if (_settings.HasChanges) return true; // ungespeicherte Einstellungen nicht verwerfen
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
                if (UpdateCheck.RestartUnelevated(false, _update)) { _exitForUpdate = true; Close(); }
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
                    MessageBox.Show(this, L.T("Es läuft gerade ein Vorgang. Bitte erst danach aktualisieren."), L.T("Update"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!automatic && UpdateCheck.Busy)
            {
                MessageBox.Show(this, L.T("Ein Update läuft bereits."), L.T("Update"), MessageBoxButtons.OK, MessageBoxIcon.Information);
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
                if (MessageBox.Show(this, L.F("Profil Pilot läuft gerade mit Administratorrechten. Für das Update startet Profil Pilot mit normalen Rechten neu und installiert dann Version {0}.\r\nEinstellungen und Sicherungen bleiben erhalten.\r\n\r\nJetzt aktualisieren?", Ui.ShortVersion(info.Version)),
                    L.T("Update"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                if (Busy) return; // während der Rückfrage gestartet
                if (UpdateCheck.RestartUnelevated(false, info))
                {
                    _exitForUpdate = true; // die neue Instanz wartet auf die Einzelinstanz-Sperre und installiert dann
                    Close();
                    return;
                }
                // Neustart nicht möglich: wie bisher auf den normalen Start verweisen (Meldung unten)
            }
            if (!automatic && !UpdateCheck.CanInstall(info))
            {
                string why = UpdateCheck.InstallBlocker() ?? (info.Problem != null ? L.F("Profil Pilot installiert dieses Update nicht: {0}", info.Problem) +
                    (string.IsNullOrEmpty(info.ProblemDetail) ? "" : "\r\n\r\n" + info.ProblemDetail) : L.T("Im Release ist keine passende ZIP-Datei."));
                if (MessageBox.Show(this, L.F("{0}\r\n\r\nRelease-Seite auf GitHub öffnen?", why), L.T("Update"), MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    OpenReleasePage();
                return;
            }
            if (!automatic && MessageBox.Show(this, L.F("Profil Pilot wird beendet, auf Version {0} aktualisiert und neu gestartet.\r\nEinstellungen und Sicherungen bleiben erhalten.\r\n\r\nJetzt aktualisieren?", Ui.ShortVersion(info.Version)), L.T("Update"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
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
                _updateBar.Text = L.F("Lade Version {0} …", Ui.ShortVersion(info.Version));
                await UpdateCheck.Install(info, percent => Post(() => _updateBar.Text = L.F("Lade Version {0} … {1} %", Ui.ShortVersion(info.Version), percent)), false);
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
                        MessageBox.Show(this, L.T("Es läuft gerade ein Vorgang. Bitte erst danach aktualisieren."), L.T("Update"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                if (automatic)
                {
                    // automatisch: keine Meldung – Hinweisleiste bleibt, Kurzmeldung mit „Details“ steht im Info-Fenster
                    _updateError = UpdateStatus.FromError(ex);
                    ErrorLog.Add("Update", "Automatisches Update fehlgeschlagen: " + ex.Message);
                    if (report)
                        MessageBox.Show(this, L.F("Update nicht installiert – Profil Pilot läuft in der bisherigen Version weiter.\r\n\r\n{0}", ex.Message),
                            L.T("Update"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                MessageBox.Show(this, ex.Message, L.T("Update"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // ================================================================== Seiten

        private void ShowPage(Page page)
        {
            if (ElevatedMode && page != _settings) page = _usmt; // mit Adminrechten nur USMT (und die Einstellungen)
            CloseNav();
            // Seite „Einstellungen“ mit ungespeicherten Änderungen verlassen: nachfragen (globale Vorgabe Einstellungsseiten)
            if (_current == _settings && page != _settings)
            {
                if (!ConfirmLeaveSettings()) { SelectNav(); return; }
            }
            if (_current != page)
            {
                SuspendLayout();
                if (_current != null && _current != _settings) _previous = _current;
                if (_current != null) _current.Visible = false;
                _current = page;
                _title.Text = page.Title;
                page.Visible = true;
                page.BringToFront();
                ResumeLayout(true);
                page.Arrange();
            }
            SelectNav();
            _nav.BringToFront();
        }

        /// <summary>Zur normalen Sicherung wechseln (Hinweis auf der USMT-Seite unter Windows Server).</summary>
        public void ShowBackup() { ShowPage(_backup); }

        private void SelectNav()
        {
            _navPrep.Selected = _current == _prep;
            _navBackup.Selected = _current == _backup;
            _navRestore.Selected = _current == _restore;
            _navUsmt.Selected = _current == _usmt;
            _navMore.Selected = _current == _settings;
        }

        /// <summary>
        /// Ungespeicherte Änderungen auf der Seite „Einstellungen“: „Änderungen verwerfen?“ (Vorauswahl „Nein“). true = weiter
        /// (keine Änderungen oder verworfen, dann sind die Werte zurückgesetzt), false = auf der Seite bleiben.
        /// </summary>
        private bool ConfirmLeaveSettings()
        {
            if (_settings == null || !_settings.HasChanges) return true;
            if (_current != _settings) ShowPage(_settings);
            if (MessageBox.Show(this, L.F("Die Änderungen auf der Seite „{0}“ sind noch nicht gespeichert. Änderungen verwerfen?", _settings.Title), Ui.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            _settings.LoadValues(Prefs);
            return true;
        }

        // Screenshots (Demo.cs)
        internal BackupPage DemoBackup { get { return _backup; } }
        internal RestorePage DemoRestore { get { return _restore; } }
        internal void DemoShow(string page)
        {
            ShowPage(page == "vorbereitung" ? (Page)_prep : page == "wiederherstellen" ? (Page)_restore : page == "usmt" ? (Page)_usmt : _backup);
        }

        /// <summary>
        /// Seite „Einstellungen“ (ersetzt seit 1.27 das Menü über dem Zahnrad): Schalter gelten erst mit „Speichern“;
        /// Anleitung, Protokolle, Info und „Standardgröße wiederherstellen“ wirken sofort.
        /// </summary>
        private void WireSettings()
        {
            _settings.OpenManual = () =>
            {
                string p = ManualPath;
                if (File.Exists(p)) Ui.Open(p);
                else MessageBox.Show(this, L.F("{0} wurde im Programmordner nicht gefunden.", Path.GetFileName(p)), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            _settings.OpenLogs = () =>
            {
                try { SafeFile.CreateFolder(Settings.LogFolder); } catch { }
                Shell.OpenFolder(Settings.LogFolder);
            };
            _settings.OpenErrorLog = () =>
            {
                if (Usmt.IsElevated || File.Exists(ErrorLog.FilePath)) Shell.OpenText(ErrorLog.FilePath);
                else MessageBox.Show(this, L.T("Das Fehlerprotokoll ist leer."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            _settings.ShowAbout = () => AboutDialog.ShowFor(this);
            _settings.ResetSize = ResetWindowSize;
            _settings.Cancelled = () =>
            {
                _settings.LoadValues(Prefs);
                ShowPage(_previous ?? (ElevatedMode ? (Page)_usmt : _backup));
            };
            _settings.Saved = v =>
            {
                var old = new SettingsValues { Language = Prefs.Language, RememberPosition = Prefs.WindowRememberPosition,
                    UpdateCheck = Prefs.UpdateCheck, UpdateAutoInstall = Prefs.UpdateAutoInstall };
                Prefs.Language = v.Language;
                Prefs.WindowRememberPosition = v.RememberPosition;
                Prefs.UpdateCheck = v.UpdateCheck;
                Prefs.UpdateAutoInstall = v.UpdateAutoInstall;
                if (!_demo)
                {
                    try { Prefs.Save(); }
                    catch (Exception ex)
                    {
                        Prefs.Language = old.Language;
                        Prefs.WindowRememberPosition = old.RememberPosition;
                        Prefs.UpdateCheck = old.UpdateCheck;
                        Prefs.UpdateAutoInstall = old.UpdateAutoInstall;
                        return L.F("Speichern nicht möglich: {0}", ex.Message);
                    }
                }
                if (v.UpdateAutoInstall && !old.UpdateAutoInstall && _update != null) Post(TryAutoUpdate); // schon eine neue Version bekannt
                // neue Sprache: erst nach dem Speichern der Seite fragen (sonst zählt die Seite noch als geändert)
                if (v.Language != old.Language && L.Resolve(v.Language) != L.Current) Post(OfferLanguageRestart);
                return null;
            };
        }

        /// <summary>Neue Sprache gilt nach einem Neustart: anbieten (mit Adminrechten, im Vorgang oder in den Screenshots beim nächsten Start).</summary>
        private void OfferLanguageRestart()
        {
            if (_demo || ElevatedMode || Busy)
            {
                MessageBox.Show(this, L.T("Die neue Sprache gilt beim nächsten Start von Profil Pilot."), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (MessageBox.Show(this, L.T("Die neue Sprache gilt nach einem Neustart von Profil Pilot.\r\n\r\nJetzt neu starten?"), Ui.AppName, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            if (Busy) return; // während der Rückfrage gestartet
            try
            {
                // die neue Instanz wartet über die Einzelinstanz-Sperre, bis diese beendet ist („--neustart“)
                var psi = new ProcessStartInfo(Application.ExecutablePath, "--neustart")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Application.StartupPath
                };
                using (Process.Start(psi)) { }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, L.F("Profil Pilot konnte nicht neu gestartet werden.\r\n\r\n{0}", ex.Message), Ui.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Close();
        }

        /// <summary>
        /// Anleitung in der eingestellten Sprache: Deutsch = Liesmich.txt, sonst Readme.txt. Fehlt die Datei (Readme.txt kommt
        /// per Update erst mit dem zweiten Update nach der Umstellung), die andere Sprache.
        /// </summary>
        public static string ManualPath
        {
            get
            {
                bool german = L.German;
                string path = Path.Combine(Application.StartupPath, german ? "Liesmich.txt" : "Readme.txt");
                if (File.Exists(path)) return path;
                string other = Path.Combine(Application.StartupPath, german ? "Readme.txt" : "Liesmich.txt");
                return File.Exists(other) ? other : path;
            }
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
            if (_nav == null || _footer == null || _header == null || _navMore == null || _navExit == null) return;
            bool pinned = Prefs.NavPinned;
            bool open = pinned || _navOpen;
            int full = S(230), compact = S(68);
            if (_navSpacer.Width != (pinned ? full : compact)) _navSpacer.Width = pinned ? full : compact;
            int top = _header.Bottom, h = Math.Max(0, _footer.Top - _header.Bottom);
            _nav.SetBounds(0, top, open ? full : compact, h);
            _nav.BringToFront();
            _navPin.Visible = open;
            _navPin.Glyph = pinned ? MenuHelper.Unpin : MenuHelper.Pin;
            string pinText = pinned ? L.T("Navigation lösen (einklappbar)") : L.T("Navigation anpinnen");
            _navPin.AccessibleName = pinText;
            _tip.SetToolTip(_navPin, pinText);
            _nav.Invalidate();
            _navPin.Invalidate();
            LayoutNav();
        }

        private void LayoutNav()
        {
            if (_navMore == null || _navExit == null) return;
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
            // unten „Einstellungen“, direkt darunter „Beenden“
            _navExit.SetBounds(x, _nav.Height - S(14) - h, w, h);
            _navMore.SetBounds(x, _navExit.Top - S(4) - h, w, h);
        }
    }

    /// <summary>
    /// Systemprogramme nur über feste Pfade starten. Läuft Profil Pilot mit Administratorrechten, öffnet alles nur die geprüfte
    /// Windows-Oberfläche (ShellOpen); geht das nicht, bleibt es zu und der Grund wird gemeldet.
    /// </summary>
    internal static class Shell
    {
        /// <summary>Internetadresse im Standardbrowser öffnen.</summary>
        public static void OpenUrl(string url)
        {
            if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return;
            if (Usmt.IsElevated) ShellOpen.AsNormalUser(url, "", url);
            else StartExplorer(url);
        }

        /// <summary>Textdatei im Editor öffnen (fester Pfad).</summary>
        public static void OpenText(string path)
        {
            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
            if (Usmt.IsElevated) { ShellOpen.AsNormalUser(notepad, "\"" + path + "\"", path); return; }
            try { using (Process.Start(new ProcessStartInfo(notepad, "\"" + path + "\"") { UseShellExecute = false })) { } }
            catch { }
        }

        /// <summary>Ordner öffnen. Dass es ein Ordner ist, gibt der Aufrufer vor; das Ziel wird nicht abgefragt.</summary>
        public static void OpenFolder(string path)
        {
            // mit \ am Ende ist eindeutig der Ordner gemeint, nicht z. B. eine gleichnamige .exe
            if (Usmt.IsElevated) ShellOpen.AsNormalUser(path.TrimEnd('\\') + "\\", "", path);
            else StartExplorer(path);
        }

        /// <summary>Explorer selbst starten: nur ohne Administratorrechte.</summary>
        private static void StartExplorer(string target)
        {
            if (Usmt.IsElevated) return;
            try
            {
                string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                using (Process.Start(new ProcessStartInfo(explorer, "\"" + target + "\"") { UseShellExecute = false })) { }
            }
            catch { }
        }
    }
}
