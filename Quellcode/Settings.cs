// Profil Pilot – Einstellungen (je Benutzer unter %LOCALAPPDATA%\Profil Pilot)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.IO;
using System.Text;

namespace ProfilPilot
{
    internal sealed class Settings
    {
        public bool NavPinned = true;
        /// <summary>
        /// Fenster (globale Vorgabe „Fenstergröße und -position“): normale Größe ohne Hinweisleiste, maximiert, Bildschirm
        /// (Gerätename), Skalierung in Prozent beim Speichern, Lage relativ zum Arbeitsbereich (nur mit „Fensterposition merken“).
        /// </summary>
        public int WindowWidth;
        public int WindowHeight;
        public bool WindowMaximized;
        public string WindowScreen = "";
        public int WindowScale;
        public int WindowX, WindowY;
        public bool WindowRememberPosition;
        /// <summary>
        /// Layout der gespeicherten Fenstergröße. 1 (ab 1.27): bis 1.26 wuchs das Fenster mit jedem Update um die Hinweisleiste
        /// und blieb so gespeichert – eine größere Höhe wird einmal auf die Standardhöhe begrenzt.
        /// </summary>
        public int LayoutVersion;
        public const int CurrentLayout = 1;
        /// <summary>Zuletzt gewählter Ordner für Sicherungen.</summary>
        public string LastTarget = "";
        /// <summary>Zuletzt gewählte Sicherung zum Wiederherstellen.</summary>
        public string LastSource = "";
        /// <summary>Beim Sichern abgewählte Einträge (Ids, durch Komma getrennt).</summary>
        public string Deselected = "";
        /// <summary>Beim Wiederherstellen vorhandene Dateien nur ersetzen, wenn die Sicherung neuer ist.</summary>
        public bool OnlyNewer = true;
        /// <summary>Weitere Ordner zum Sichern (durch | getrennt).</summary>
        public string Extras = "";
        /// <summary>Ausschlüsse beim Sichern, z. B. „*.iso; *.tmp“.</summary>
        public string Exclude = "";
        /// <summary>Dateien über dieser Größe (MB) nicht sichern; 0 = keine Grenze.</summary>
        public int MaxFileMb;
        /// <summary>Updates: beim Start still auf GitHub prüfen (Standard an), neue Version ohne Rückfrage installieren (Standard aus).</summary>
        public bool UpdateCheck = true;
        public bool UpdateAutoInstall;
        /// <summary>Zeitpunkt der letzten Prüfung (lokal; gespeichert in UTC, ISO 8601).</summary>
        public DateTime UpdateLast = DateTime.MinValue;
        /// <summary>Sprache der Oberfläche: Auto (nach Windows), DE oder EN.</summary>
        public string Language = L.AutoSetting; // Code („de“, „en“) oder „Auto“
        /// <summary>Screenshots: nichts speichern.</summary>
        public bool ReadOnly;

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Profil Pilot"); }
        }

        public static string FilePath { get { return Path.Combine(Folder, "Einstellungen.ini"); } }

        public static string LogFolder { get { return Path.Combine(Folder, "Protokolle"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                var fi = new FileInfo(FilePath);
                if (!fi.Exists) return s;
                var lines = SafeIo.ReadLines(FilePath, 64 * 1024, Encoding.UTF8); // ein Öffnen, Grenze beim Lesen
                if (lines == null) return s;
                foreach (string line in lines)
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string key = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    switch (key)
                    {
                        case "NavigationAngepinnt": s.NavPinned = v != "0"; break;
                        case "FensterBreite": int.TryParse(v, out s.WindowWidth); break;
                        case "FensterHoehe": int.TryParse(v, out s.WindowHeight); break;
                        case "FensterMaximiert": s.WindowMaximized = v == "1"; break;
                        case "FensterBildschirm": s.WindowScreen = v; break;
                        case "FensterSkalierung": int.TryParse(v, out s.WindowScale); break;
                        case "FensterX": int.TryParse(v, out s.WindowX); break;
                        case "FensterY": int.TryParse(v, out s.WindowY); break;
                        case "FensterPositionMerken": s.WindowRememberPosition = v == "1"; break;
                        case "FensterLayout": int.TryParse(v, out s.LayoutVersion); break;
                        case "LetztesZiel": s.LastTarget = v; break;
                        case "LetzteSicherung": s.LastSource = v; break;
                        case "Abgewaehlt": s.Deselected = v; break;
                        case "NurNeuere": s.OnlyNewer = v != "0"; break;
                        case "WeitereOrdner": s.Extras = v; break;
                        case "Ausschluesse": s.Exclude = v; break;
                        case "MaxDateiMB": int.TryParse(v, out s.MaxFileMb); if (s.MaxFileMb < 0) s.MaxFileMb = 0; break;
                        case "Sprache": s.Language = L.ParseSetting(v); break;
                        case "UpdatesPruefen": s.UpdateCheck = v != "0"; break;
                        case "UpdatesAutomatisch": s.UpdateAutoInstall = v == "1"; break;
                        case "UpdatesZuletzt":
                            DateTime t;
                            if (DateTime.TryParseExact(v, "yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out t))
                                s.UpdateLast = DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
                            break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            if (ReadOnly) return;
            var sb = new StringBuilder();
            sb.Append("[Profil Pilot]\r\n");
            Add(sb, "NavigationAngepinnt", NavPinned ? "1" : "0");
            Add(sb, "FensterBreite", WindowWidth.ToString());
            Add(sb, "FensterHoehe", WindowHeight.ToString());
            Add(sb, "FensterMaximiert", WindowMaximized ? "1" : "0");
            Add(sb, "FensterBildschirm", WindowScreen);
            Add(sb, "FensterSkalierung", WindowScale.ToString());
            Add(sb, "FensterX", WindowX.ToString());
            Add(sb, "FensterY", WindowY.ToString());
            Add(sb, "FensterPositionMerken", WindowRememberPosition ? "1" : "0");
            Add(sb, "FensterLayout", LayoutVersion.ToString());
            Add(sb, "LetztesZiel", LastTarget);
            Add(sb, "LetzteSicherung", LastSource);
            Add(sb, "Abgewaehlt", Deselected);
            Add(sb, "NurNeuere", OnlyNewer ? "1" : "0");
            Add(sb, "WeitereOrdner", Extras);
            Add(sb, "Ausschluesse", Exclude);
            Add(sb, "MaxDateiMB", MaxFileMb.ToString());
            Add(sb, "Sprache", Language);
            Add(sb, "UpdatesPruefen", UpdateCheck ? "1" : "0");
            Add(sb, "UpdatesAutomatisch", UpdateAutoInstall ? "1" : "0");
            Add(sb, "UpdatesZuletzt", UpdateLast == DateTime.MinValue ? "" :
                UpdateLast.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".neu";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
            else File.Move(tmp, FilePath);
        }

        private static void Add(StringBuilder sb, string key, string value)
        {
            sb.Append(key).Append('=').Append(Job.Clean(value ?? "")).Append("\r\n");
        }
    }
}
