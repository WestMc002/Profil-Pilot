// Profil Pilot – Protokoll von USMT im eigenen Fenster anzeigen
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>Schreibgeschützte Anzeige eines Protokolls (veränderbar, ohne gemerkte Größe).</summary>
    internal sealed class LogDialog : FixedForm
    {
        private readonly float k;
        private const int MaxView = 4 * 1024 * 1024;

        public LogDialog(string title, string text)
        {
            Theme.Refresh();
            Text = title;
            Icon = Ui.WindowIcon();
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            Resizable = true;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            int w = S(760), pad = S(24);
            var card = new LogCard(k, 24) { Location = new Point(pad, S(20)), Width = w - 2 * pad };
            card.Text = text;
            Controls.Add(card);
            var copy = new ModernButton(L.T("Kopieren"), MenuHelper.Copy, false, k) { Margin = Padding.Empty };
            copy.Click += (s, e) =>
            {
                try { if (card.Box.TextLength > 0) Clipboard.SetText(card.Box.SelectionLength > 0 ? card.Box.SelectedText : card.Box.Text); }
                catch { } // Zwischenablage gerade belegt
            };
            var close = new ModernButton(L.T("Schließen"), '\0', true, k) { Margin = Padding.Empty, DialogResult = DialogResult.Cancel };
            ModernButton.SameWidth(copy, close);
            int y = card.Bottom + S(16);
            close.Location = new Point(w - pad - close.Width, y);
            copy.Location = new Point(close.Left - S(10) - copy.Width, y);
            Controls.AddRange(new Control[] { copy, close });
            AcceptButton = close;
            CancelButton = close;
            ActiveControl = close;
            ClientSize = new Size(w, y + close.Height + S(20));
            card.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            copy.Anchor = close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            Theme.Apply(this);
        }

        /// <summary>
        /// Protokoll lesen, von sehr großen nur das Ende (höchstens 4 MB). Unicode an der Kennung erkannt, sonst UTF-8 mit
        /// Kennung oder die Zeichentabelle der Konsole, in der USMT schreibt.
        /// </summary>
        public static string Read(string file)
        {
            byte[] head = new byte[3], data;
            bool cut;
            using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                int n = 0, r;
                while (n < 3 && (r = fs.Read(head, n, 3 - n)) > 0) n += r;
                long start = Math.Max(0, fs.Length - MaxView);
                start -= start % 2; // bei Unicode nicht mitten im Zeichen anfangen
                cut = start > 0;
                fs.Position = start;
                data = new byte[(int)Math.Min(MaxView + 1L, fs.Length - start)];
                n = 0;
                while (n < data.Length && (r = fs.Read(data, n, data.Length - n)) > 0) n += r;
                if (n < data.Length) Array.Resize(ref data, n);
            }
            Encoding enc;
            if (head[0] == 0xFF && head[1] == 0xFE) enc = Encoding.Unicode;
            else if (head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF) enc = Encoding.UTF8;
            else
            {
                try { enc = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
                catch { enc = Encoding.Default; }
            }
            string text = enc.GetString(data).TrimStart('\uFEFF').Replace("\0", "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            if (!cut) return text;
            int line = text.IndexOf('\n');
            return L.T("… (Anfang gekürzt, das vollständige Protokoll liegt im Ordner der USMT-Protokolle)") + "\r\n" + (line >= 0 ? text.Substring(line + 1) : text);
        }

        private int S(float v) { return (int)Math.Round(v * k); }
    }
}
