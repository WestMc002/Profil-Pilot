// Profil Pilot – gemeinsamer Teil der Seiten „Sichern“ und „Wiederherstellen“: Ablauf, Knöpfe, Rückfragen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>Karte „Ablauf“: Stand, Fortschrittsbalken, aktuelle Datei und Protokoll.</summary>
    internal sealed class RunView
    {
        private readonly float k;
        public readonly InfoBar Status; // ab 1.35 im Stil der Info- und Statuszeilen
        public readonly ProgressLine Bar;
        public readonly Label Current;
        public readonly LogCard Log; // ab 1.30 als Karte mit schmaler Bildlaufleiste („Listen in Karten“)
        private readonly Timer _timer = new Timer { Interval = 100 };
        private Job _job;

        public RunView(float scale)
        {
            k = scale;
            Status = new InfoBar(k) { BackColor = Ui.Card };
            Status.SetMessage(L.T("Noch nicht gestartet."), InfoKind.Info);
            Bar = new ProgressLine(k) { BackColor = Ui.Card };
            Current = new Label { AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = Ui.Muted, BackColor = Ui.Card, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 8.75f) };
            Log = new LogCard(k, 9);
            _timer.Tick += (s, e) => Tick();
        }

        private int S(float v) { return (int)Math.Round(v * k); }

        public void AddTo(Control card)
        {
            card.Controls.Add(Status);
            card.Controls.Add(Bar);
            card.Controls.Add(Current);
            card.Controls.Add(Log);
        }

        public int Place(int x, int y, int w)
        {
            Status.SetBounds(x, y, w, S(32));
            y += S(38);
            Bar.SetBounds(x, y, w, Bar.Height);
            y += Bar.Height + S(6);
            Current.SetBounds(x, y, w, S(22));
            y += S(28);
            Log.SetBounds(x, y, w, Log.Height);
            return y + Log.Height;
        }

        public void Start(Job job)
        {
            _job = job;
            Log.Text = "";
            Bar.Value = 0;
            Current.Text = "";
            SetStatus(L.T("Wird vorbereitet …"), Ui.Text);
            _timer.Start();
        }

        /// <summary>Statuszeile setzen; die Farbe bestimmt die Art (grün Erfolg, gelb Warnung, rot Fehler, sonst Hinweis).</summary>
        public void SetStatus(string text, Color color)
        {
            InfoKind kind = color == Ui.Green ? InfoKind.Success : color == Ui.Yellow ? InfoKind.Warning : color == Ui.Red ? InfoKind.Error : InfoKind.Info;
            Status.SetMessage(text, kind);
        }

        private void Tick()
        {
            var job = _job;
            if (job == null) return;
            // neue Protokollzeilen anhängen (bei sehr langen Protokollen den Anfang kürzen, das volle Protokoll steht in der Datei)
            var sb = new StringBuilder();
            string line;
            int n = 0;
            while (n < 500 && job.Lines.TryDequeue(out line)) { sb.Append(line).Append("\r\n"); n++; }
            if (sb.Length > 0)
            {
                if (Log.Box.TextLength > 400000) Log.Box.Text = "…\r\n" + Log.Box.Text.Substring(Log.Box.TextLength - 200000);
                Log.Box.AppendText(sb.ToString());
            }
            if (job.Token.IsCancellationRequested) return;
            if (job.Percent >= 0)
            {
                Bar.Value = job.Percent / 100.0;
                SetStatus((job.Phase.Length > 0 ? job.Phase + " – " : "") + job.Percent + " %", Ui.Text);
                Current.Text = job.Current;
                return;
            }
            long total = job.BytesTotal, done = job.BytesDone;
            int ft = job.FilesTotal, fd = job.FilesDone;
            if (ft == 0 && total == 0)
            {
                SetStatus(job.Phase == "Vorbereiten" ? L.T("Wird vorbereitet …") : job.Phase, Ui.Text);
                Current.Text = job.Current;
                return;
            }
            Bar.Value = total > 0 ? (double)done / total : ft > 0 ? (double)fd / ft : 0;
            SetStatus(L.F("{0} – {1} von {2} · {3} von {4}", job.Phase, Paths.Size(Math.Min(done, total)), Paths.Size(total),
                Math.Min(fd, ft).ToString("N0"), Paths.Count(ft, "Datei", "Dateien")), Ui.Text);
            Current.Text = job.Current;
        }

        public void Stop(string text, Color color, bool full)
        {
            Tick();
            _timer.Stop();
            string line;
            var sb = new StringBuilder();
            while (_job != null && _job.Lines.TryDequeue(out line)) sb.Append(line).Append("\r\n");
            if (sb.Length > 0) Log.Box.AppendText(sb.ToString());
            if (full) Bar.Value = 1;
            Current.Text = "";
            SetStatus(text, color);
            _job = null;
        }
    }

    /// <summary>Grundlage der Seiten „Sichern“ und „Wiederherstellen“.</summary>
    internal abstract class RunPage : Page
    {
        protected readonly MainForm Main;
        protected readonly ModernToolTip Tip = new ModernToolTip();
        protected readonly RunView Run;
        protected readonly List<ItemRow> Rows = new List<ItemRow>();
        protected readonly Dictionary<string, Label> GroupLabels = new Dictionary<string, Label>();
        protected ModernButton StartButton, CancelButton2, OpenButton, ReportButton;
        protected Job CurrentJob;
        protected string LastReport;

        protected RunPage(MainForm main, float scale, string title) : base(scale, title)
        {
            Main = main;
            Run = new RunView(scale);
        }

        /// <summary>Gruppenüberschriften und Zeilen aller Einträge für eine Karte.</summary>
        protected List<Control> BuildRows(IEnumerable<Item> items)
        {
            var list = new List<Control>();
            AppendRows(list, items, null);
            return list;
        }

        /// <summary>Zeilen (mit Gruppenüberschrift) an die Liste anhängen und in die Karte legen.</summary>
        protected void AppendRows(List<Control> list, IEnumerable<Item> items, Control card)
        {
            string last = list.Count > 0 && list[list.Count - 1] is ItemRow ? ((ItemRow)list[list.Count - 1]).Item.Group : null;
            foreach (var it in items)
            {
                if (it.Group != last)
                {
                    var gl = MakeGroupLabel(it.Group);
                    GroupLabels[it.Group] = gl;
                    list.Add(gl);
                    last = it.Group;
                }
                var row = new ItemRow(it, k) { BackColor = Ui.Card };
                Rows.Add(row);
                list.Add(row);
            }
            if (card != null)
                foreach (var c in list)
                    if (c.Parent == null) card.Controls.Add(c);
        }

        /// <summary>Zeilen einer Gruppe samt Überschrift entfernen (z. B. „Weitere Ordner“ neu aufbauen).</summary>
        protected void RemoveGroup(List<Control> list, string group)
        {
            foreach (var c in list.ToList())
            {
                var row = c as ItemRow;
                bool match = row != null ? row.Item.Group == group : c.Text == group;
                if (!match) continue;
                list.Remove(c);
                if (row != null) Rows.Remove(row);
                if (c.Parent != null) c.Parent.Controls.Remove(c);
                c.Dispose();
            }
            GroupLabels.Remove(group);
        }

        /// <summary>Zeilen in der Karte anordnen (unsichtbare und leere Gruppen auslassen).</summary>
        protected int PlaceRows(List<Control> list, int x, int y, int w)
        {
            bool first = true;
            foreach (var c in list)
            {
                if (c is ItemRow)
                {
                    if (!c.Visible) continue;
                    c.SetBounds(x, y, w, S(40));
                    y += S(40);
                }
                else
                {
                    string group = c.Text;
                    bool any = Rows.Any(r => r.Item.Group == group && r.Visible);
                    c.Visible = any;
                    if (!any) continue;
                    if (!first) y += S(10);
                    c.SetBounds(x, y, w, S(26));
                    y += S(28);
                    first = false;
                }
            }
            return y;
        }

        /// <summary>Knopfleiste unter den Karten: rechts „Starten“, links davon „Abbrechen“ und „Öffnen“.</summary>
        protected void BuildBar(string startText, char startGlyph, string openText, char openGlyph)
        {
            OpenButton = new ModernButton(openText, openGlyph, false, k) { Visible = false, Margin = Padding.Empty };
            CancelButton2 = new ModernButton(L.T("Abbrechen"), '\0', false, k) { Enabled = false, Margin = Padding.Empty };
            StartButton = new ModernButton(startText, startGlyph, true, k) { Margin = Padding.Empty };
            ReportButton = new ModernButton(L.T("Bericht öffnen"), MenuHelper.Document, false, k) { Visible = false, Margin = Padding.Empty };
            ModernButton.SameWidth(CancelButton2, StartButton);
            ReportButton.Click += (s, e) => { if (!string.IsNullOrEmpty(LastReport) && File.Exists(LastReport)) Ui.Open(LastReport); };
            CancelButton2.Click += (s, e) =>
            {
                if (CurrentJob == null) return;
                CurrentJob.Cts.Cancel();
                CancelButton2.Enabled = false;
                Run.SetStatus(L.T("Wird abgebrochen …"), Ui.Muted);
            };
            var bar = AddBar((x, y, w) =>
            {
                int r = x + w;
                foreach (var b in new[] { StartButton, CancelButton2, OpenButton, ReportButton })
                {
                    if (!b.Visible) continue;
                    b.Location = new Point(r - b.Width, y);
                    r -= b.Width + S(10);
                }
                return y + StartButton.Height;
            });
            bar.Controls.Add(StartButton);
            bar.Controls.Add(CancelButton2);
            bar.Controls.Add(OpenButton);
            bar.Controls.Add(ReportButton);
        }

        protected virtual void SetRunning(bool on)
        {
            StartButton.Enabled = !on;
            CancelButton2.Enabled = on;
            if (on) { OpenButton.Visible = false; ReportButton.Visible = false; }
            foreach (var r in Rows) r.Enabled = !on;
        }

        /// <summary>
        /// Programm läuft noch: bitten, es zu beenden. true = weiter (beendet oder „Ignorieren“), false = nicht starten.
        /// </summary>
        protected bool AskClose(string process, string name, string why)
        {
            while (Browsers.Running(process))
            {
                var r = MessageBox.Show(FindForm(), L.F("{0} ist geöffnet. {1}\r\n\r\nBitte {0} beenden und „Wiederholen“ wählen. „Ignorieren“ macht trotzdem weiter.", name, why),
                    Ui.AppName, MessageBoxButtons.AbortRetryIgnore, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (r == DialogResult.Ignore) return true;
                if (r != DialogResult.Retry) return false;
            }
            return true;
        }

        /// <summary>Ergebnistext und Farbe nach dem Lauf.</summary>
        /// <param name="doneText">Deutscher Text für „fertig“ mit {0} = Anzahl Dateien und {1} = Größe.</param>
        protected static string Result(Job job, string doneText, out Color color)
        {
            if (job.Errors > 0)
            {
                color = Ui.Red;
                if (job.DeniedCount > 0)
                    return L.F("Fertig mit {0}, davon {1} × Zugriff verweigert – Liste im Umzugsbericht.", Paths.Count(job.Errors, "Fehler", "Fehlern"), job.DeniedCount);
                return L.F("Fertig mit {0} – Einzelheiten im Protokoll.", Paths.Count(job.Errors, "Fehler", "Fehlern"));
            }
            string done = L.F(doneText, Paths.Count(job.FilesDone, "Datei", "Dateien"), Paths.Size(job.BytesDone));
            if (job.Warnings > 0)
            {
                color = Ui.Yellow;
                return L.F("{0} {1} im Protokoll.", done, Paths.Count(job.Warnings, "Hinweis", "Hinweise"));
            }
            color = Ui.Green;
            return done;
        }
    }
}
