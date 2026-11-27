// Profil Pilot – Umfang der USMT-Sicherung festlegen (Config.xml)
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
using System.Xml;

namespace ProfilPilot
{
    /// <summary>
    /// Zeigt die Bereiche aus der von ScanState erzeugten Config.xml (/genconfig) als Schalter. Abgewählte Bereiche bekommen
    /// migrate="no" und werden weder gesichert noch wiederhergestellt.
    /// </summary>
    internal sealed class ConfigDialog : FixedForm
    {
        private readonly float k;
        private readonly XmlDocument _doc;
        private readonly List<KeyValuePair<XmlElement, ModernCheck>> _checks = new List<KeyValuePair<XmlElement, ModernCheck>>();

        private static readonly string[][] Sections =
        {
            new[] { "Documents", "Dateien und Ordner" },
            new[] { "Applications", "Programme und ihre Einstellungen" },
            new[] { "WindowsComponents", "Windows-Einstellungen" }
        };

        public XmlDocument Result { get { return _doc; } }

        /// <summary>Config.xml sicher lesen (keine DTD, keine externen Verweise, höchstens 16 MB).</summary>
        public static XmlDocument Parse(string xml)
        {
            var doc = new XmlDocument { XmlResolver = null };
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16L * 1024 * 1024 };
            using (var sr = new StringReader(xml))
            using (var r = XmlReader.Create(sr, settings)) doc.Load(r);
            if (doc.DocumentElement == null || doc.DocumentElement.Name != "Configuration") throw new InvalidDataException("Config.xml hat keinen bekannten Aufbau.");
            Sanitize(doc);
            return doc;
        }

        /// <summary>
        /// Nur die drei Bereiche mit ihren Komponenten behalten (Attribute displayname, migrate, ID). Alles andere – etwa
        /// ProfileControl, das Gruppenmitgliedschaften ändern kann – fliegt raus; die Datei kann aus einem fremden Speicherort stammen.
        /// </summary>
        private static void Sanitize(XmlDocument doc)
        {
            var root = doc.DocumentElement;
            var allowed = new HashSet<string>(Sections.Select(x => x[0]));
            foreach (var n in root.ChildNodes.Cast<XmlNode>().ToList())
                if (!(n is XmlElement) || !allowed.Contains(n.Name)) root.RemoveChild(n);
            foreach (var a in root.Attributes.Cast<XmlAttribute>().ToList()) root.Attributes.Remove(a);
            foreach (XmlElement section in root.ChildNodes) Clean(section, false);
        }

        private static void Clean(XmlElement e, bool component)
        {
            foreach (var a in e.Attributes.Cast<XmlAttribute>().ToList())
                if (!component || (a.Name != "displayname" && a.Name != "migrate" && a.Name != "ID")) e.Attributes.Remove(a);
            if (component)
            {
                string m = e.GetAttribute("migrate");
                if (m != "yes" && m != "no") e.SetAttribute("migrate", "yes");
            }
            foreach (var n in e.ChildNodes.Cast<XmlNode>().ToList())
            {
                var child = n as XmlElement;
                if (child == null || child.Name != "component") e.RemoveChild(n);
                else Clean(child, true);
            }
        }

        /// <summary>Config.xml als UTF-8 speichern.</summary>
        public static void Save(XmlDocument doc, string path)
        {
            var copy = (XmlDocument)doc.Clone();
            if (copy.FirstChild is XmlDeclaration) copy.RemoveChild(copy.FirstChild);
            var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(true), Indent = true };
            using (var w = XmlWriter.Create(path, settings)) copy.Save(w);
        }

        /// <summary>Anzahl der abgewählten Bereiche.</summary>
        public static int Deselected(XmlDocument doc)
        {
            int n = 0;
            foreach (var s in Sections)
            {
                var section = doc.DocumentElement[s[0]];
                if (section == null) continue;
                foreach (XmlNode c in section.ChildNodes)
                {
                    var e = c as XmlElement;
                    if (e != null && e.Name == "component" && e.GetAttribute("migrate") == "no") n++;
                }
            }
            return n;
        }

        public ConfigDialog(Form owner, XmlDocument doc)
        {
            _doc = (XmlDocument)doc.Clone();
            Theme.Refresh();
            Text = "Umfang der USMT-Sicherung";
            Icon = Ui.WindowIcon();
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Ui.Back;
            Font = new Font("Segoe UI", 9.5f);
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            int W = S(660), pad = S(24);

            var intro = new WrapLabel
            {
                BackColor = Ui.Back,
                ForeColor = Ui.Muted,
                Text = "Abgewählte Bereiche überträgt USMT nicht. Im Zweifel alles ausgewählt lassen; die Liste stammt von USMT selbst und " +
                       "hängt davon ab, was auf diesem PC installiert ist."
            };
            intro.Location = new Point(pad, S(18));
            intro.Fit(W - 2 * pad);
            Controls.Add(intro);

            var list = new Panel { AutoScroll = true, BackColor = Ui.Card, Location = new Point(pad, intro.Bottom + S(12)), Size = new Size(W - 2 * pad, S(430)) };
            int y = S(8), iw = list.Width - S(40);
            foreach (var sec in Sections)
            {
                var section = _doc.DocumentElement[sec[0]];
                if (section == null) continue;
                var items = section.ChildNodes.OfType<XmlElement>().Where(x => x.Name == "component").ToList();
                if (items.Count == 0) continue;
                var head = new Label
                {
                    Text = sec[1],
                    AutoSize = false,
                    Font = new Font("Segoe UI Semibold", 9f),
                    ForeColor = Ui.Muted,
                    BackColor = Ui.Card,
                    TextAlign = ContentAlignment.BottomLeft,
                    Location = new Point(S(12), y),
                    Size = new Size(iw, S(26))
                };
                list.Controls.Add(head);
                y += S(28);
                foreach (var el in items)
                {
                    string name = el.GetAttribute("displayname");
                    if (string.IsNullOrEmpty(name)) name = el.GetAttribute("ID");
                    var check = new ModernCheck(Job.Clean(name), k)
                    {
                        BackColor = Ui.Card,
                        Checked = el.GetAttribute("migrate") != "no",
                        Location = new Point(S(10), y),
                        Size = new Size(iw, S(32))
                    };
                    list.Controls.Add(check);
                    _checks.Add(new KeyValuePair<XmlElement, ModernCheck>(el, check));
                    y += S(32);
                }
                y += S(8);
            }
            Controls.Add(list);

            int by = list.Bottom + S(16);
            var all = new ModernButton("Alle", '\0', false, k) { Margin = Padding.Empty };
            all.Click += (s, e) => { foreach (var c in _checks) c.Value.Checked = true; };
            var none = new ModernButton("Keine", '\0', false, k) { Margin = Padding.Empty };
            none.Click += (s, e) => { foreach (var c in _checks) c.Value.Checked = false; };
            var ok = new ModernButton("Übernehmen", '\0', true, k) { Margin = Padding.Empty };
            ok.Click += (s, e) =>
            {
                foreach (var c in _checks) c.Key.SetAttribute("migrate", c.Value.Checked ? "yes" : "no");
                DialogResult = DialogResult.OK;
            };
            var cancel = new ModernButton("Abbrechen", '\0', false, k) { Margin = Padding.Empty, DialogResult = DialogResult.Cancel };
            all.Location = new Point(pad, by);
            none.Location = new Point(all.Right + S(8), by);
            ok.Location = new Point(W - pad - ok.Width, by);
            cancel.Location = new Point(ok.Left - S(8) - cancel.Width, by);
            Controls.AddRange(new Control[] { all, none, cancel, ok });
            AcceptButton = ok;
            CancelButton = cancel;
            ClientSize = new Size(W, by + ok.Height + S(20));
            Theme.Apply(this);
        }

        private int S(float v) { return (int)Math.Round(v * k); }
    }
}
