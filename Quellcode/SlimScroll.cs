// Profil Pilot – Listen in Karten mit schmaler Bildlaufleiste wie in Windows 11
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>
    /// Liste in einer Karte nach „Listen in Karten“ (globale Vorgabe vom 08.12.2026, ab 1.30; Vorbild Sync Pilot 1.140,
    /// Wake on LAN 1.124, Dock Pilot 1.99): Rahmen mit runden Ecken (8 × Skalierung), je 4 × Skalierung Luft oben und
    /// unter der letzten Zeile, schmale Bildlaufleiste. Der Inhalt ist um die Breite der Windows-Leiste breiter als sein
    /// Ausschnitt; deren Leiste liegt also außerhalb des sichtbaren Bereichs. Ohne Spaltenkopf (Profil Pilot hat keine
    /// Listen mit Spalten).
    /// </summary>
    internal class ScrollCard : Panel
    {
        protected readonly float k;
        private readonly Panel _clip;
        private Control _content;
        public SlimScrollBar Bar { get; private set; }

        /// <summary>
        /// Farbe der Luft oben, wenn die erste Zeile eine getönte Gruppe ist („Trennlinien und Gruppen“, ergänzt 10.12.2026):
        /// kein weißer Streifen zwischen Rahmen und Gruppenzeile. Color.Empty = Kartenfarbe.
        /// </summary>
        public Color TopAir { get; set; }

        /// <summary>Farbe getönter Gruppenzeilen: Mitte zwischen Kartenfarbe und Fensterfarbe (wie der Spaltenkopf).</summary>
        public static Color GroupTint { get { return Accent.Mix(Ui.Card, Ui.Back, 0.5); } }

        public ScrollCard(float scale)
        {
            k = scale;
            BackColor = Ui.Back;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            // seitlich 2 × Skalierung, damit Inhalt und Bildlaufleiste die runden Ecken des Rahmens nicht überdecken
            Padding = new Padding(S(2), S(4), S(2), S(4));
            _clip = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Card };
            _clip.Resize += delegate { PlaceContent(); };
            Controls.Add(_clip);
        }

        protected int S(float v) { return (int)Math.Round(v * k); }

        /// <summary>Inhalt (TextBox oder Panel mit eigenem Bildlauf) und die Schritte für Bildlauf und Mausrad festlegen.</summary>
        protected void SetContent(Control content, SlimScrollBar bar)
        {
            _content = content;
            _clip.Controls.Add(content);
            Bar = bar;
            bar.Dock = DockStyle.Right;
            bar.Width = S(14);
            Controls.Add(bar);
            bar.BringToFront();
            _clip.BringToFront();
            PlaceContent();
        }

        /// <summary>Sichtbare Breite des Inhalts (ohne die außerhalb liegende Windows-Leiste).</summary>
        public int ViewWidth { get { return _clip.ClientSize.Width; } }

        private void PlaceContent()
        {
            if (_content == null) return;
            _content.Bounds = new Rectangle(0, 0, _clip.ClientSize.Width + SystemInformation.VerticalScrollBarWidth, _clip.ClientSize.Height);
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Ui.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 8 * k))
            {
                using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, path);
                if (!TopAir.IsEmpty)
                {
                    var clip = g.Clip;
                    g.SetClip(path);
                    using (var b = new SolidBrush(TopAir)) g.FillRectangle(b, 0, 0, Width, Padding.Top);
                    g.Clip = clip;
                }
                using (var pen = new Pen(Ui.Border)) g.DrawPath(pen, path);
            }
        }
    }

    /// <summary>Protokoll als Karte: schreibgeschütztes, mehrzeiliges Textfeld mit schmaler Bildlaufleiste.</summary>
    internal sealed class LogCard : ScrollCard
    {
        public readonly ScrollTextBox Box;

        public LogCard(float scale, int lines) : base(scale)
        {
            Box = new ScrollTextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = Ui.Card,
                ForeColor = Ui.Text,
                Font = new Font("Segoe UI", 9f),
                Multiline = true,
                ReadOnly = true,
                WordWrap = true,
                MaxLength = 0,
                ScrollBars = ScrollBars.Vertical // immer da, damit die Zeilenbreite mit und ohne Bildlauf gleich bleibt
            };
            // Einheit der Leiste beim Textfeld: Zeilen; Bildlauf relativ über EM_LINESCROLL (ohne 16-Bit-Grenze)
            var bar = new SlimScrollBar(Box, scale, (from, to) => SendMessage(Box.Handle, 0xB6, IntPtr.Zero, new IntPtr(to - from)), 3);
            Box.Scrolled += delegate { bar.Sync(); };
            SetContent(Box, bar);
            int lineH = TextRenderer.MeasureText("Ag", Box.Font).Height;
            Height = Padding.Vertical + lineH * lines + S(8);
            Cursor = Cursors.IBeam;
        }

        public override string Text
        {
            get { return Box != null ? Box.Text : base.Text; }
            set { if (Box != null) Box.Text = value ?? ""; else base.Text = value; }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    }

    /// <summary>Auswahlliste als Karte: Panel mit eigenem Inhalt (Kästchen, Zwischenüberschriften) und schmaler Leiste.</summary>
    internal sealed class PanelCard : ScrollCard
    {
        public readonly ScrollPanel Inner;

        public PanelCard(float scale, int wheelStep) : base(scale)
        {
            Inner = new ScrollPanel { AutoScroll = true, BackColor = Ui.Card };
            // Einheit beim Panel: Pixel; Bildlauf über AutoScrollPosition
            var bar = new SlimScrollBar(Inner, scale, (from, to) => Inner.AutoScrollPosition = new Point(0, Math.Max(0, to)), wheelStep);
            Inner.Scrolled += delegate { bar.Sync(); };
            SetContent(Inner, bar);
        }
    }

    /// <summary>TextBox, die nach Bildlauf, Größenänderung und jedem Neuzeichnen Bescheid gibt (für die eigene Leiste).</summary>
    internal sealed class ScrollTextBox : TextBox
    {
        public event EventHandler Scrolled;

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            // WM_VSCROLL, WM_MOUSEWHEEL, WM_PAINT, WM_SIZE, WM_KEYUP (Bildlauf per Tastatur)
            if (m.Msg == 0x115 || m.Msg == 0x20A || m.Msg == 0x0F || m.Msg == 0x05 || m.Msg == 0x101)
            {
                var h = Scrolled;
                if (h != null) h(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Panel mit Bildlauf, das nach Bildlauf, Größenänderung und Neuzeichnen Bescheid gibt.</summary>
    internal sealed class ScrollPanel : Panel
    {
        public event EventHandler Scrolled;

        public ScrollPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x115 || m.Msg == 0x20A || m.Msg == 0x0F || m.Msg == 0x05)
            {
                var h = Scrolled;
                if (h != null) h(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>
    /// Schmale Bildlaufleiste wie in Windows 11: nur der abgerundete Schieber (3 × Skalierung, beim Überfahren 6), ohne
    /// Bahn und Pfeile. Liest Stand und Seitengröße des Ziels (GetScrollInfo, senkrecht) und scrollt über die übergebene
    /// Aktion. Ziehen, Klick neben den Schieber (seitenweise) und Mausrad.
    /// </summary>
    internal sealed class SlimScrollBar : Control
    {
        private readonly Control _target;
        private readonly float _k;
        private readonly Action<int, int> _scroll; // (bisheriger Stand, neuer Stand)
        private readonly int _wheelStep;
        private int _min, _max, _page, _pos;
        private bool _hover, _drag;
        private int _dragY, _dragPos;

        public SlimScrollBar(Control target, float scale, Action<int, int> scroll, int wheelStep)
        {
            _target = target;
            _k = scale;
            _scroll = scroll;
            _wheelStep = Math.Max(1, wheelStep);
            BackColor = Ui.Card;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        private int S(float v) { return (int)Math.Round(v * _k); }

        private bool Active { get { return _page > 0 && _max - _min + 1 > _page; } }

        /// <summary>Stand des Ziels übernehmen; nur bei Änderung neu zeichnen.</summary>
        public void Sync()
        {
            int min = 0, max = 0, page = 0, pos = 0;
            if (_target.IsHandleCreated)
            {
                var si = new SCROLLINFO();
                si.cbSize = (uint)Marshal.SizeOf(typeof(SCROLLINFO));
                si.fMask = 0x17; // SIF_ALL
                if (GetScrollInfo(_target.Handle, 1, ref si)) { min = si.nMin; max = si.nMax; page = (int)si.nPage; pos = si.nPos; }
            }
            if (min == _min && max == _max && page == _page && pos == _pos) return;
            _min = min; _max = max; _page = page; _pos = pos;
            Invalidate();
        }

        private Rectangle Thumb
        {
            get
            {
                int total = _max - _min + 1;
                int h = Math.Max(S(24), (int)((long)Height * _page / Math.Max(1, total)));
                h = Math.Min(h, Height);
                int range = Math.Max(1, total - _page);
                int y = (int)((long)(Height - h) * (_pos - _min) / range);
                int w = _hover || _drag ? S(6) : S(3);
                return new Rectangle(Width - S(4) - w, y, w, h);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Ui.Card);
            if (!Active) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = Thumb;
            using (var path = Ui.Rounded(new RectangleF(r.X, r.Y, r.Width, r.Height), r.Width / 2f))
            using (var b = new SolidBrush(_hover || _drag ? Ui.Muted : Color.FromArgb(160, Ui.Muted)))
                g.FillPath(b, path);
        }

        private void ScrollTo(int target)
        {
            if (!Active || !_target.IsHandleCreated) return;
            target = Math.Max(_min, Math.Min(target, _max - _page + 1));
            if (target == _pos) return;
            _scroll(_pos, target);
            Sync();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !Active) return;
            var t = Thumb;
            if (e.Y >= t.Top && e.Y < t.Bottom) { _drag = true; _dragY = e.Y; _dragPos = _pos; Capture = true; Invalidate(); }
            else ScrollTo(_pos + (e.Y < t.Top ? -_page : _page));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_drag) return;
            int free = Height - Thumb.Height;
            if (free <= 0) return;
            int total = _max - _min + 1;
            ScrollTo(_dragPos + (int)Math.Round((double)(e.Y - _dragY) * (total - _page) / free));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_drag) return;
            _drag = false;
            Capture = false;
            _hover = ClientRectangle.Contains(e.Location);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines <= 0) lines = 3;
            ScrollTo(_pos - Math.Sign(e.Delta) * lines * _wheelStep / 3);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SCROLLINFO
        {
            public uint cbSize, fMask;
            public int nMin, nMax;
            public uint nPage;
            public int nPos, nTrackPos;
        }

        [DllImport("user32.dll")]
        private static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref SCROLLINFO info);
    }
}
