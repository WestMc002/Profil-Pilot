// Profil Pilot – Seite „Einstellungen“ (Allgemein, Hilfe und Protokolle, Fenster, Updates)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>Werte der Seite „Einstellungen“, die erst mit „Speichern“ übernommen werden.</summary>
    internal sealed class SettingsValues
    {
        public string Language;
        public bool RememberPosition, UpdateCheck, UpdateAutoInstall;
    }

    /// <summary>
    /// Einstellungen als eigene Seite im Hauptfenster (globale Vorgabe vom 03.12.2026, Referenz: Wake on LAN ab 1.113): Karten
    /// in fester Reihenfolge (Allgemein, Fachkarte „Hilfe und Protokolle“, Fenster, Updates), jede Zeile mit Titel, grauer
    /// Erklärung und Bedienelement rechts; eine Spalte, ab ca. 900 × Skalierung zwei, ohne Höchstbreite (ab 1.35, Regel vom
    /// 21.12.2026: die Karten wachsen mit der Fensterbreite). Schalter gelten
    /// erst mit „Speichern“; Knöpfe sind Aktionen und wirken sofort, weil sie keine Einstellung ändern.
    /// </summary>
    internal sealed class SettingsPage : Page
    {
        private string _baseline;
        public bool HasChanges { get { return _baseline != null && ChangeTracker.Snapshot(this) != _baseline; } }
        public void ResetChanges() { _baseline = ChangeTracker.Snapshot(this); }

        /// <summary>Übernimmt die Werte (Datei speichern usw.); liefert eine Fehlermeldung oder null.</summary>
        public Func<SettingsValues, string> Saved;
        /// <summary>„Abbrechen“: zurück zur vorherigen Seite (die Werte sind dann schon zurückgesetzt).</summary>
        public Action Cancelled;
        // Aktionen (sofort, ohne Speichern)
        public Action OpenManual, OpenLogs, OpenErrorLog, ShowAbout, ResetSize;

        private readonly Panel _host;
        private readonly CardPanel _cGeneral, _cHelp, _cWindow, _cUpdates;
        private readonly CardPanel[] _cards;
        private readonly ModernPill _langAuto, _langDe, _langEn;
        private readonly Label _lLanguage, _langHint;
        private readonly ModernCheck _position, _check, _auto;
        private readonly ModernButton _save, _cancel;
        private readonly InfoBar _error; // Meldungszeile links neben „Abbrechen“/„Speichern“ (ab 1.35 im Stil der Infozeilen)
        private readonly List<RowRef> _rows = new List<RowRef>();
        private readonly System.Windows.Forms.Timer _savedTimer = new System.Windows.Forms.Timer { Interval = 5000 }; // Erfolg nach 5 s ausblenden

        private sealed class RowRef
        {
            public CardPanel Card;
            public Label Title, Desc;
            public Control Right; // Schalter oder Knopf
        }

        public SettingsPage(MainForm main, float scale) : base(scale, L.T("Einstellungen"))
        {
            _host = new Panel { BackColor = Ui.Back };

            // ---------- Allgemein ----------
            _cGeneral = NewCard(L.T("Allgemein"));
            _lLanguage = new Label { Text = L.T("Sprache"), ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = true, UseMnemonic = false };
            _cGeneral.Controls.Add(_lLanguage);
            _langAuto = new ModernPill(L.F("Automatisch ({0})", L.AutoLanguage.NativeName), k);
            _langDe = new ModernPill(L.Find("de").NativeName, k);
            _langEn = new ModernPill(L.Find("en").NativeName, k);
            foreach (var p in new[] { _langAuto, _langDe, _langEn })
            {
                var pill = p;
                pill.Click += (s, e) => SetLanguage(pill);
                _cGeneral.Controls.Add(pill);
            }
            _langHint = new Label { Text = L.T("Die neue Sprache gilt nach einem Neustart, den Profil Pilot nach dem Speichern anbietet."), ForeColor = Ui.Muted, BackColor = Ui.Card, AutoSize = false, UseMnemonic = false, Font = new Font("Segoe UI", 8.75f) };
            _cGeneral.Controls.Add(_langHint);

            // ---------- Hilfe und Protokolle (Fachkarte) ----------
            _cHelp = NewCard(L.T("Hilfe und Protokolle"));
            ActionRow(_cHelp, L.T("Anleitung"), L.T("Ausführliche Beschreibung aller Funktionen in der eingestellten Sprache."), L.T("Öffnen"), MenuHelper.Document, () => OpenManual);
            ActionRow(_cHelp, L.T("Protokolle"), L.T("Protokolle aller Sicherungen, Wiederherstellungen und USMT-Läufe (Text auf Deutsch)."), L.T("Öffnen"), MenuHelper.Folder, () => OpenLogs);
            ActionRow(_cHelp, L.T("Fehlerprotokoll"), L.T("Technische Fehler und Ergebnisse von Updates (auf Deutsch)."), L.T("Öffnen"), MenuHelper.Document, () => OpenErrorLog);
            ActionRow(_cHelp, L.F("Info über {0}", Ui.AppName), L.T("Version, Stand der Updates und Kontakt."), L.T("Anzeigen"), MenuHelper.Info, () => ShowAbout);

            // ---------- Fenster ----------
            _cWindow = NewCard(L.T("Fenster"));
            _position = Row(_cWindow, L.T("Fensterposition merken"), L.T("Profil Pilot startet an der zuletzt benutzten Stelle statt mittig auf dem Bildschirm."));
            ActionRow(_cWindow, L.T("Standardgröße"), L.T("Fenster wieder in der Standardgröße mittig auf dem aktuellen Bildschirm anzeigen."), L.T("Wiederherstellen"), MenuHelper.ResetSize, () => ResetSize);

            // ---------- Updates ----------
            _cUpdates = NewCard(L.T("Updates"));
            _check = Row(_cUpdates, L.T("Automatisch prüfen"), L.T("Kurz nach jedem Start still auf GitHub nach einer neuen Version sehen."));
            _auto = Row(_cUpdates, L.T("Automatisch aktualisieren"), L.T("Eine neue Version ohne Rückfrage installieren, sobald Profil Pilot nicht beschäftigt ist. Profil Pilot startet danach von selbst neu."));
            _check.CheckedChanged += (s, e) => { _auto.Enabled = _check.Checked; if (!_check.Checked) _auto.Checked = false; };

            // feste Reihenfolge (globale Vorgabe „Einheitliche Anordnung“; Start und Hintergrund sowie Sichern und
            // Wiederherstellen gibt es in Profil Pilot nicht)
            _cards = new[] { _cGeneral, _cHelp, _cWindow, _cUpdates };
            foreach (var c in _cards) _host.Controls.Add(c);

            // ---------- Knöpfe ----------
            _cancel = new ModernButton(L.T("Abbrechen"), '\0', false, k) { Margin = Padding.Empty };
            _save = new ModernButton(L.T("Speichern"), MenuHelper.Save, true, k) { Margin = Padding.Empty };
            ModernButton.SameWidth(_cancel, _save);
            _save.Click += (s, e) => Save();
            _cancel.Click += (s, e) => Cancel();
            _error = new InfoBar(k) { BackColor = Ui.Back, Visible = false };
            _savedTimer.Tick += (s, e) => { _savedTimer.Stop(); if (_error.Kind == InfoKind.Success) _error.Clear(); };
            _host.Controls.Add(_error);
            _host.Controls.Add(_save);
            _host.Controls.Add(_cancel);

            AddBlock(_host, ArrangeAll);
            LoadValues(main.Prefs);
        }

        /// <summary>Werte aus den Einstellungen übernehmen (beim Öffnen, nach „Abbrechen“ oder „Änderungen verwerfen“).</summary>
        public void LoadValues(Settings p)
        {
            SetLanguage(p.Language == "de" ? _langDe : p.Language == "en" ? _langEn : _langAuto);
            _position.Checked = p.WindowRememberPosition;
            _check.Checked = p.UpdateCheck;
            _auto.Checked = p.UpdateCheck && p.UpdateAutoInstall;
            _auto.Enabled = _check.Checked;
            _error.Clear();
            ResetChanges();
        }

        /// <summary>Enter = Speichern, Esc = Abbrechen (globale Vorgabe Einstellungsseiten).</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Cancel(); return true; }
            if (keyData == Keys.Enter)
            {
                // Knöpfe und Auswahl-Pillen lösen mit Enter selbst aus
                var active = ActiveControlOf(this);
                if (!(active is ModernButton) && !(active is ModernPill)) { Save(); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private static Control ActiveControlOf(Control c)
        {
            var form = c.FindForm();
            return form != null ? form.ActiveControl : null;
        }

        private CardPanel NewCard(string title)
        {
            return new CardPanel(k) { Title = title };
        }

        /// <summary>Einstellungszeile: Titel, darunter grau die Erklärung, rechts der Schalter.</summary>
        private ModernCheck Row(CardPanel card, string title, string desc)
        {
            var sw = new ModernCheck("", k) { Width = S(46), BackColor = Ui.Card };
            sw.AccessibleName = title;
            var t = new Label { Text = title, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = true, UseMnemonic = false, Cursor = Cursors.Hand };
            var d = new Label { Text = desc, ForeColor = Ui.Muted, BackColor = Ui.Card, AutoSize = false, UseMnemonic = false, Font = new Font("Segoe UI", 8.75f) };
            t.Click += (s, e) => { if (sw.Enabled) sw.Checked = !sw.Checked; };
            sw.EnabledChanged += (s, e) => { t.ForeColor = sw.Enabled ? Ui.Text : Ui.Disabled; t.Cursor = sw.Enabled ? Cursors.Hand : Cursors.Default; };
            card.Controls.Add(t);
            card.Controls.Add(d);
            card.Controls.Add(sw);
            _rows.Add(new RowRef { Card = card, Title = t, Desc = d, Right = sw });
            return sw;
        }

        /// <summary>Aktionszeile: Titel, grau die Erklärung, rechts ein Knopf (wirkt sofort).</summary>
        private ModernButton ActionRow(CardPanel card, string title, string desc, string button, char glyph, Func<Action> action)
        {
            var b = new ModernButton(button, glyph, false, k) { Margin = Padding.Empty, HeightUnits = 32 }; // Knopf in einer Kartenzeile
            b.AccessibleName = title;
            b.Click += (s, e) => { var a = action(); if (a != null) a(); };
            var t = new Label { Text = title, ForeColor = Ui.Text, BackColor = Ui.Card, AutoSize = true, UseMnemonic = false };
            var d = new Label { Text = desc, ForeColor = Ui.Muted, BackColor = Ui.Card, AutoSize = false, UseMnemonic = false, Font = new Font("Segoe UI", 8.75f) };
            card.Controls.Add(t);
            card.Controls.Add(d);
            card.Controls.Add(b);
            _rows.Add(new RowRef { Card = card, Title = t, Desc = d, Right = b });
            return b;
        }

        private void SetLanguage(ModernPill pill)
        {
            foreach (var p in new[] { _langAuto, _langDe, _langEn }) p.Checked = p == pill;
        }

        private string SelectedLanguage
        {
            get { return _langDe.Checked ? "de" : _langEn.Checked ? "en" : L.AutoSetting; }
        }

        private void Save()
        {
            if (Saved == null) return;
            _savedTimer.Stop();
            _error.Clear();
            string problem = Saved(new SettingsValues
            {
                Language = SelectedLanguage,
                RememberPosition = _position.Checked,
                UpdateCheck = _check.Checked,
                UpdateAutoInstall = _check.Checked && _auto.Checked
            });
            if (IsDisposed) return;
            if (problem != null) { _error.SetMessage(problem, InfoKind.Error); return; }
            ResetChanges(); // gespeicherter Stand ist der neue Ausgangspunkt
            _error.SetMessage(L.T("Einstellungen gespeichert."), InfoKind.Success);
            _savedTimer.Start();
        }

        private void Cancel()
        {
            if (Cancelled != null) Cancelled();
        }

        // ================================================================== Anordnung

        private int TextHeight(Label l, int width)
        {
            if (string.IsNullOrEmpty(l.Text)) return 0;
            return TextRenderer.MeasureText(l.Text, l.Font, new Size(Math.Max(10, width), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height + S(2);
        }

        private const int CardTop = 44; // erste Zeile unter der Kartenüberschrift

        private int LayoutRows(CardPanel card, int W, int y)
        {
            foreach (var r in _rows)
            {
                if (r.Card != card) continue;
                int dw = Math.Max(S(10), W - S(20) - r.Right.Width - S(32));
                int dh = Math.Max(S(20), TextHeight(r.Desc, dw));
                int h = Math.Max(S(64), S(31) + dh + S(10));
                r.Right.SetBounds(W - S(20) - r.Right.Width, y + (h - r.Right.Height) / 2, r.Right.Width, r.Right.Height);
                r.Title.Location = new Point(S(20), y + S(10));
                r.Desc.SetBounds(S(20), y + S(31), dw, dh);
                y += h;
            }
            return y;
        }

        private int LayoutGeneral(int W)
        {
            int p = S(20), g = S(8), y = S(CardTop) + S(6);
            _lLanguage.Location = new Point(p, y + S(2));
            y += S(26);
            int x = p;
            foreach (var pill in new[] { _langAuto, _langDe, _langEn })
            {
                if (x > p && x + pill.Width > W - p) { x = p; y += pill.Height + g; }
                pill.Location = new Point(x, y);
                x += pill.Width + g;
            }
            y += _langAuto.Height + S(6);
            int hh = TextHeight(_langHint, W - 2 * p);
            _langHint.SetBounds(p, y, W - 2 * p, Math.Max(1, hh));
            y += hh + S(8);
            return LayoutRows(_cGeneral, W, y) + S(8);
        }

        /// <summary>Höhe einer Karte bei Breite W (ordnet ihren Inhalt dabei an).</summary>
        private int LayoutCard(CardPanel c, int W)
        {
            if (c == _cGeneral) return LayoutGeneral(W);
            return LayoutRows(c, W, S(CardTop)) + S(8);
        }

        /// <summary>
        /// Karten in einer Spalte, ab ca. 900 × Skalierung Inhaltsbreite in zwei (jede Karte der Reihe nach in die kürzere
        /// Spalte), ohne Höchstbreite; darunter rechts „Abbrechen“ und „Speichern“, links daneben die Meldungszeile. Ergebnis: Höhe.
        /// </summary>
        private int ArrangeAll(int width)
        {
            int gap = S(16);
            int W = Math.Max(S(360), width);
            int bottom;
            if (W >= S(900))
            {
                int cw = (W - gap) / 2, cw2 = W - gap - cw, rx = cw + gap;
                int ly = 0, ry = 0;
                foreach (var c in _cards)
                {
                    bool left = ly <= ry;
                    int w = left ? cw : cw2;
                    int h = LayoutCard(c, w);
                    if (left) { c.SetBounds(0, ly, w, h); ly += h + gap; }
                    else { c.SetBounds(rx, ry, w, h); ry += h + gap; }
                }
                bottom = Math.Max(ly, ry) - gap;
            }
            else
            {
                int ly = 0;
                foreach (var c in _cards)
                {
                    int h = LayoutCard(c, W);
                    c.SetBounds(0, ly, W, h);
                    ly += h + gap;
                }
                bottom = ly - gap;
            }
            int by = bottom + S(20);
            // „Abbrechen“ links, „Speichern“ ganz rechts (globale Vorgabe), links daneben die Meldungszeile
            _save.Location = new Point(W - _save.Width, by);
            _cancel.Location = new Point(_save.Left - S(10) - _cancel.Width, by);
            _error.SetBounds(0, by, Math.Max(S(40), _cancel.Left - S(12)), _save.Height);
            return by + _save.Height;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _savedTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
