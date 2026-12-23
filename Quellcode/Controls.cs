// Profil Pilot – eigene Bausteine: Eintragszeile mit Schalter, Fortschrittsbalken, Seiten mit Karten
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>
    /// Zeile eines Sicherungseintrags: Symbol, Name, rechts grau die Größe bzw. ein Hinweis, ganz rechts ein Schalter
    /// im Windows-11-Stil (wie ModernCheck). Nicht verfügbare Einträge sind grau und aus.
    /// </summary>
    internal sealed class ItemRow : Control
    {
        private readonly float k;
        private bool _checked, _hover, _available = true;
        private string _detail = "";
        public readonly Item Item;
        public event EventHandler CheckedChanged;
        private ModernButton _action;

        /// <summary>Knopf in der Zeile, links vom Schalter (z. B. „Ziel wählen …“, ab 1.43).</summary>
        public ModernButton Action
        {
            get { return _action; }
            set
            {
                if (_action == value) return;
                if (_action != null) { Controls.Remove(_action); _action.Dispose(); }
                _action = value;
                if (_action != null) Controls.Add(_action);
                PlaceAction();
                Invalidate();
            }
        }

        private void PlaceAction()
        {
            if (_action != null) _action.Location = new Point(Width - (int)(58 * k) - _action.Width, (Height - _action.Height) / 2);
        }

        protected override void OnSizeChanged(EventArgs e) { PlaceAction(); base.OnSizeChanged(e); }

        public ItemRow(Item item, float scale)
        {
            k = scale;
            Item = item;
            Text = item.Name;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Font = new Font("Segoe UI", 9.5f);
            Cursor = Cursors.Hand;
            TabStop = true;
            Height = (int)(40 * k);
        }

        public bool Checked
        {
            get { return _checked && _available; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        /// <summary>Gewählt, unabhängig davon, ob der Eintrag gerade verfügbar ist (zum Merken der Auswahl).</summary>
        public bool Wanted { get { return _checked; } }

        public bool Available
        {
            get { return _available; }
            set
            {
                if (_available == value) return;
                _available = value;
                Cursor = value ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        public string Detail
        {
            get { return _detail; }
            set { _detail = value ?? ""; Invalidate(); }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _available && Enabled) { Focus(); Checked = !_checked; }
            base.OnMouseClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space && _available && Enabled) { Checked = !_checked; e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool on = _checked && _available, active = _available && Enabled;
            Color text = active ? Ui.Text : Ui.Disabled;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;

            // Schalter rechts
            float tw = 40 * k, th = 20 * k;
            var track = new RectangleF(Width - tw - 2 * k, (Height - th) / 2f, tw, th);
            using (var p = Ui.Rounded(track, th / 2f))
            {
                if (on)
                    using (var b = new SolidBrush(!active ? Ui.Disabled : _hover ? Ui.PrimaryHover : Ui.Primary)) g.FillPath(b, p);
                else
                {
                    using (var b = new SolidBrush(_hover && active ? Ui.Hover : Ui.Card)) g.FillPath(b, p);
                    using (var pen = new Pen(active ? Ui.Muted : Ui.Disabled, 1f * k)) g.DrawPath(pen, p);
                }
            }
            float d = (_hover && active ? 14 : 12) * k;
            float kx = on ? track.Right - 4 * k - d : track.X + 4 * k, ky = track.Y + (th - d) / 2f;
            using (var b = new SolidBrush(on ? (active ? Ui.PrimaryText : Ui.Card) : (active ? Ui.Muted : Ui.Disabled)))
                g.FillEllipse(b, kx, ky, d, d);

            // Symbol und Name links
            int x = 0;
            if (Item.Glyph != '\0')
            {
                int gs = (int)(16 * k);
                var img = MenuHelper.Glyph(Item.Glyph, active ? Ui.Muted : Ui.Disabled, gs);
                if (img != null)
                {
                    g.DrawImage(img, 0, (Height - gs) / 2, gs, gs);
                    img.Dispose();
                }
                x = (int)(30 * k);
            }
            int right = _action != null ? _action.Left - (int)(16 * k) : (int)(track.X - 16 * k);
            int nameW = TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags).Width;
            nameW = Math.Min(nameW, Math.Max(0, right - x));
            TextRenderer.DrawText(g, Text, Font, new Rectangle(x, 0, nameW + 2, Height), text, flags | TextFormatFlags.EndEllipsis);

            // Größe bzw. Hinweis rechtsbündig vor dem Schalter
            int dx = x + nameW + (int)(16 * k);
            if (_detail.Length > 0 && right - dx > (int)(24 * k))
                using (var f = new Font("Segoe UI", 9f))
                    TextRenderer.DrawText(g, _detail, f, new Rectangle(dx, 0, right - dx, Height), active ? Ui.Muted : Ui.Disabled,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            if (Focused && ShowKeyboardCues)
                using (var pen = new Pen(Ui.Text, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    /// <summary>Schmaler Fortschrittsbalken in der Akzentfarbe (wie Windows 11).</summary>
    internal sealed class ProgressLine : Control
    {
        private readonly float k;
        private double _value;

        public ProgressLine(float scale)
        {
            k = scale;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = (int)Math.Max(4, Math.Round(4 * k));
        }

        /// <summary>0 … 1.</summary>
        public double Value
        {
            get { return _value; }
            set
            {
                double v = Math.Max(0, Math.Min(1, value));
                if (Math.Abs(v - _value) < 0.0005) return;
                _value = v;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Card);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float h = Height - 1;
            var track = new RectangleF(0.5f, 0.5f, Width - 1, h);
            using (var p = Ui.Rounded(track, h / 2f))
            using (var b = new SolidBrush(Ui.Border)) g.FillPath(b, p);
            float w = (float)((Width - 1) * _value);
            if (w >= h)
                using (var p = Ui.Rounded(new RectangleF(0.5f, 0.5f, w, h), h / 2f))
                using (var b = new SolidBrush(Ui.Primary)) g.FillPath(b, p);
        }
    }

    /// <summary>Mehrzeiliger Text, dessen Höhe sich nach der Breite richtet.</summary>
    internal sealed class WrapLabel : Label
    {
        public WrapLabel()
        {
            AutoSize = false;
            UseMnemonic = false;
            ForeColor = Ui.Text;
            BackColor = Ui.Card;
        }

        /// <summary>Breite setzen und Höhe an den Text anpassen; Ergebnis: Höhe.</summary>
        public int Fit(int width)
        {
            Width = Math.Max(10, width);
            int h = string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font, new Size(Width, 0),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPrefix).Height;
            Height = h + 2;
            return Visible ? Height : 0;
        }
    }

    /// <summary>Position eines Bausteins: x, y oben links in der Karte, verfügbare Breite; Ergebnis: neue Unterkante.</summary>
    internal delegate int Arranger(int x, int y, int width);

    /// <summary>
    /// Seite im Inhaltsbereich: Karten untereinander, passt sich der Breite an und rollt senkrecht. Angeordnet wird erst,
    /// wenn die Seite im Fenster sitzt (globale Vorgabe „Selbst angeordnete Bildlauf-Seiten“).
    /// </summary>
    internal class Page : Panel
    {
        protected readonly float k;
        public readonly string Title;
        private readonly List<KeyValuePair<Control, Func<int, int>>> _blocks = new List<KeyValuePair<Control, Func<int, int>>>();
        private bool _arranging;

        public Page(float scale, string title)
        {
            k = scale;
            Title = title;
            BackColor = Ui.Back;
            AutoScroll = true;
            AutoScrollMargin = new Size(0, S(24));
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected int S(float v) { return (int)Math.Round(v * k); }

        protected void AddBlock(Control c, Func<int, int> arrange)
        {
            _blocks.Add(new KeyValuePair<Control, Func<int, int>>(c, arrange));
            Controls.Add(c);
        }

        /// <summary>Karte mit Überschrift; content ordnet die Bausteine in der Karte an.</summary>
        protected CardPanel AddCard(string title, Arranger content)
        {
            var card = new CardPanel(k) { Title = title };
            AddBlock(card, w =>
            {
                int top = string.IsNullOrEmpty(title) ? S(18) : S(46);
                int bottom = content(S(20), top, w - S(40));
                return bottom + S(18);
            });
            return card;
        }

        /// <summary>Leiste ohne Karte, z. B. für die Knöpfe unter den Karten.</summary>
        protected Panel AddBar(Arranger content)
        {
            var bar = new Panel { BackColor = Ui.Back };
            AddBlock(bar, w => content(0, 0, w));
            return bar;
        }

        public void Arrange()
        {
            // nur sichtbare Seiten anordnen: Visible der Bausteine ist sonst immer false
            if (_arranging || !IsHandleCreated || !Visible || ClientSize.Width < S(400)) return;
            var form = FindForm();
            if (form != null && form.WindowState == FormWindowState.Minimized) return;
            _arranging = true;
            try
            {
                SuspendLayout();
                int pad = S(28), w = ClientSize.Width - 2 * pad;
                int y = S(4) + AutoScrollPosition.Y;
                foreach (var b in _blocks)
                {
                    if (!b.Key.Visible) continue;
                    int h = b.Value(w);
                    b.Key.SetBounds(pad, y, w, h);
                    y += h + S(16);
                }
                ResumeLayout(true);
            }
            finally { _arranging = false; }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Arrange();
        }

        protected override void OnClientSizeChanged(EventArgs e)
        {
            base.OnClientSizeChanged(e);
            Arrange();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) Arrange();
        }

        /// <summary>Zeile „Bezeichnung  Wert“ in einer Karte.</summary>
        protected static int PlaceRow(Label name, Label value, int x, int y, int width, int nameWidth)
        {
            int h = Math.Max(name.PreferredHeight, value.PreferredHeight) + 4;
            name.SetBounds(x, y, nameWidth, h);
            value.SetBounds(x + nameWidth, y, Math.Max(10, width - nameWidth), h);
            return y + h + 4;
        }

        protected Label MakeLabel(string text, bool muted)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                AutoEllipsis = true,
                UseMnemonic = false,
                ForeColor = muted ? Ui.Muted : Ui.Text,
                BackColor = Ui.Card,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        /// <summary>Kleine graue Zwischenüberschrift in einer Karte (z. B. „Browser-Lesezeichen“).</summary>
        protected Label MakeGroupLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                UseMnemonic = false,
                ForeColor = Ui.Muted,
                BackColor = Ui.Card,
                Font = new Font("Segoe UI Semibold", 9f),
                TextAlign = ContentAlignment.BottomLeft
            };
        }
    }
}
