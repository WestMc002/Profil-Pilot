// Profil Pilot – Umzugsbericht (HTML, druckbar bzw. als PDF speicherbar)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace ProfilPilot
{
    /// <summary>Angaben für den Kopf des Berichts.</summary>
    internal sealed class ReportHead
    {
        public string Title = "";
        /// <summary>Bezeichnung → Wert (z. B. „Rechner“ → „PC-0815“).</summary>
        public readonly List<KeyValuePair<string, string>> Facts = new List<KeyValuePair<string, string>>();
        /// <summary>Was danach noch zu tun ist.</summary>
        public readonly List<string> Todo = new List<string>();
        public string Result = "";
        public bool Ok;

        public void Add(string name, string value)
        {
            if (!string.IsNullOrEmpty(value)) Facts.Add(new KeyValuePair<string, string>(name, value));
        }
    }

    internal static class Report
    {
        /// <summary>Bericht schreiben: in den Sicherungsordner (falls vorhanden) und nach %LOCALAPPDATA%\Profil Pilot\Protokolle. Ergebnis: Pfad oder null.</summary>
        public static string Save(Job job, ReportHead head, string fileName)
        {
            string html = Build(job, head);
            string result = null;
            if (!string.IsNullOrEmpty(job.Folder))
            {
                try
                {
                    string p = Path.Combine(job.Folder, fileName);
                    SafeFile.WriteText(LongPath.L(p), html, new UTF8Encoding(true));
                    result = p;
                }
                catch { }
            }
            try
            {
                string p = Path.Combine(Settings.LogFolder, Path.GetFileNameWithoutExtension(fileName) + " " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".html");
                SafeFile.WriteText(p, html, new UTF8Encoding(true), true, true);
                if (result == null) result = p;
            }
            catch { }
            return result;
        }

        /// <summary>Ergebnis eines Eintrags (intern „OK“, „Fehler“, „Hinweis“, „übersprungen“) in der eingestellten Sprache.</summary>
        private static string StatusText(string status)
        {
            switch (status)
            {
                case "OK": return L.T("OK");
                case "Fehler": return L.T("Fehler");
                case "Hinweis": return L.T("Hinweis");
                case "übersprungen": return L.T("übersprungen");
                default: return status;
            }
        }

        private static string E(string s)
        {
            return WebUtility.HtmlEncode(Job.Clean(s ?? ""));
        }

        private static string Build(Job job, ReportHead head)
        {
            var sb = new StringBuilder();
            sb.Append("<!DOCTYPE html>\r\n<html lang=\"").Append(L.German ? "de" : "en").Append("\">\r\n<head>\r\n<meta charset=\"utf-8\">\r\n<title>").Append(E(head.Title)).Append("</title>\r\n");
            sb.Append("<style>\r\n");
            sb.Append("body{font-family:'Segoe UI',Arial,sans-serif;font-size:10.5pt;color:#1b1b1b;margin:32px auto;max-width:860px;padding:0 24px;}\r\n");
            sb.Append("h1{font-size:20pt;font-weight:600;margin:0 0 4px 0;}\r\n");
            sb.Append("h2{font-size:13pt;font-weight:600;margin:28px 0 8px 0;}\r\n");
            sb.Append(".sub{color:#616161;margin:0 0 20px 0;}\r\n");
            sb.Append("table{border-collapse:collapse;width:100%;}\r\n");
            sb.Append("td,th{text-align:left;vertical-align:top;padding:6px 10px;border-bottom:1px solid #e0e0e0;}\r\n");
            sb.Append("th{font-weight:600;background:#f3f3f3;}\r\n");
            sb.Append("table.facts td:first-child{color:#616161;width:180px;}\r\n");
            sb.Append(".ok{color:#0f7b0f;font-weight:600;} .warn{color:#9d5d00;font-weight:600;} .err{color:#c42b1c;font-weight:600;} .skip{color:#616161;}\r\n");
            sb.Append(".result{padding:12px 16px;border-radius:6px;margin:16px 0;}\r\n");
            sb.Append(".result.good{background:#dff6dd;} .result.bad{background:#fde7e9;}\r\n");
            sb.Append("ul.todo{list-style:none;padding-left:0;} ul.todo li{padding:4px 0 4px 28px;position:relative;}\r\n");
            sb.Append("ul.todo li:before{content:'';position:absolute;left:4px;top:7px;width:13px;height:13px;border:1.5px solid #616161;border-radius:3px;}\r\n");
            sb.Append("ul.problems li{margin:3px 0;}\r\n");
            sb.Append(".foot{color:#8a8a8a;font-size:9pt;margin-top:36px;border-top:1px solid #e0e0e0;padding-top:8px;}\r\n");
            sb.Append("@media print{body{margin:0;max-width:none;} .result{-webkit-print-color-adjust:exact;print-color-adjust:exact;}}\r\n");
            sb.Append("</style>\r\n</head>\r\n<body>\r\n");

            sb.Append("<h1>").Append(E(head.Title)).Append("</h1>\r\n");
            sb.Append("<p class=\"sub\">").Append(E(L.F("Erstellt am {0} um {1} Uhr", L.Date(DateTime.Now), DateTime.Now.ToString("HH:mm")))).Append("</p>\r\n");

            sb.Append("<table class=\"facts\">\r\n");
            foreach (var f in head.Facts) sb.Append("<tr><td>").Append(E(f.Key)).Append("</td><td>").Append(E(f.Value)).Append("</td></tr>\r\n");
            sb.Append("</table>\r\n");

            sb.Append("<div class=\"result ").Append(head.Ok ? "good" : "bad").Append("\">").Append(E(head.Result)).Append("</div>\r\n");

            List<ReportEntry> entries;
            List<string> problems;
            lock (job.Entries) entries = job.Entries.ToList();
            lock (job.Problems) problems = job.Problems.ToList();
            if (entries.Count > 0)
            {
                sb.Append("<h2>").Append(E(L.T("Ergebnis je Eintrag"))).Append("</h2>\r\n<table>\r\n<tr><th>").Append(E(L.T("Eintrag"))).Append("</th><th>")
                  .Append(E(L.T("Ergebnis"))).Append("</th><th>").Append(E(L.T("Einzelheiten"))).Append("</th></tr>\r\n");
                foreach (var e in entries)
                {
                    string css = e.Status == "OK" ? "ok" : e.Status == "Fehler" ? "err" : e.Status == "Hinweis" ? "warn" : "skip";
                    sb.Append("<tr><td>").Append(E(e.Name)).Append("</td><td class=\"").Append(css).Append("\">").Append(E(StatusText(e.Status)))
                      .Append("</td><td>").Append(E(e.Text)).Append("</td></tr>\r\n");
                }
                sb.Append("</table>\r\n");
            }

            int deniedCount = job.DeniedCount;
            if (deniedCount > 0)
            {
                sb.Append("<h2>").Append(E(L.T("Zugriff verweigert"))).Append("</h2>\r\n<p>")
                  .Append(E(L.T("Diese Dateien und Ordner wurden nicht übertragen, weil das angemeldete Konto dort keine Rechte hat. Bitte die Berechtigungen anpassen und den Vorgang wiederholen oder die Dateien von Hand kopieren.")))
                  .Append("</p>\r\n<ul class=\"problems\">\r\n");
                foreach (string p in job.DeniedList()) sb.Append("<li>").Append(E(p)).Append("</li>\r\n");
                if (deniedCount > Job.MaxDenied) sb.Append("<li>").Append(E(L.F("… und {0} weitere", deniedCount - Job.MaxDenied))).Append("</li>\r\n");
                sb.Append("</ul>\r\n");
            }

            if (problems.Count > 0)
            {
                sb.Append("<h2>").Append(E(L.T("Hinweise und Fehler"))).Append("</h2>\r\n<ul class=\"problems\">\r\n");
                foreach (string p in problems) sb.Append("<li>").Append(E(p)).Append("</li>\r\n");
                sb.Append("</ul>\r\n");
            }

            if (head.Todo.Count > 0)
            {
                sb.Append("<h2>").Append(E(L.T("Noch zu erledigen"))).Append("</h2>\r\n<ul class=\"todo\">\r\n");
                foreach (string t in head.Todo) sb.Append("<li>").Append(E(t)).Append("</li>\r\n");
                sb.Append("</ul>\r\n");
            }

            sb.Append("<p class=\"foot\">").Append(E(L.F("Profil Pilot {0} · Das vollständige Protokoll liegt im Sicherungsordner.", AppInfo.Version))).Append("</p>\r\n");
            sb.Append("</body>\r\n</html>\r\n");
            return sb.ToString();
        }
    }
}
