// Profil Pilot – Meldungen in zwei Fassungen (Deutsch für Dateien, eingestellte Sprache für die Anzeige)
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later
//
// Bis 1.34 Teil von Texte.cs. Protokolldateien, Fehlerbericht.txt und Fehlerprotokoll bleiben deutsch, das
// Protokoll im Fenster erscheint in der eingestellten Sprache; übersetzt wird schon beim Schreiben, weil es keine
// Ansicht alter Protokolle gibt. Die Texte selbst kommen aus L (L.cs, L.en.cs).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ProfilPilot
{
    /// <summary>
    /// Text in beiden Fassungen: De für Protokolldateien und Fehlerprotokoll, Ui für die Anzeige in der eingestellten
    /// Sprache. Als Argument von L.F/L.De/Msg.Both wird jeweils die passende Fassung eingesetzt; als string gilt Ui.
    /// </summary>
    internal sealed class Msg
    {
        public readonly string De;
        public readonly string Ui;
        /// <summary>Meldung bedeutet „Zugriff verweigert“ (Windows-Fehler 5), gesetzt von Paths.LockDir.</summary>
        public bool Denied;

        public Msg(string de, string ui)
        {
            De = de ?? "";
            Ui = ui ?? "";
        }

        /// <summary>Freier Text (Pfad, Name, Meldung von Windows oder USMT): in beiden Fassungen gleich.</summary>
        public static Msg Raw(string text)
        {
            return new Msg(text, text);
        }

        /// <summary>Text in beiden Fassungen (Deutsch für die Datei, eingestellte Sprache für die Anzeige).</summary>
        public static Msg Both(string de, params object[] args)
        {
            return new Msg(L.De(de, args), L.F(de, args));
        }

        /// <summary>Anzahl mit Wort in Einzahl bzw. Mehrzahl, z. B. „1 Datei“, „3 Dateien“ (Wörter deutsch, in der
        /// Tabelle mit dem Kontext „Einzahl“ bzw. „Mehrzahl“, weil z. B. „Lesezeichen“ in beiden Formen gleich ist).</summary>
        public static Msg Count(int n, string one, string many)
        {
            string num = n.ToString("N0", CultureInfo.CurrentCulture);
            bool single = n == 1;
            string de = single ? one : many;
            return new Msg(num + " " + de, num + " " + L.T(de, single ? "Einzahl" : "Mehrzahl"));
        }

        /// <summary>Meldung einer Ausnahme: eigene (MsgException) in beiden Sprachen, sonst der Originaltext von Windows bzw. .NET.</summary>
        public static Msg Of(Exception ex)
        {
            if (ex == null) return Raw("");
            var m = ex as MsgException;
            return m != null ? m.Text : Raw(ex.Message);
        }

        /// <summary>Texte verbinden (beide Fassungen).</summary>
        public static Msg Join(string separator, IEnumerable<Msg> items)
        {
            var list = items.ToList();
            return new Msg(string.Join(separator, list.Select(x => x.De)), string.Join(separator, list.Select(x => x.Ui)));
        }

        public override string ToString()
        {
            return Ui;
        }

        public static implicit operator string(Msg m)
        {
            return m == null ? null : m.Ui;
        }
    }

    /// <summary>Eigene Fehlermeldung in beiden Sprachen (Message = eingestellte Sprache, Text.De fürs Protokoll).</summary>
    internal sealed class MsgException : System.IO.IOException
    {
        public readonly Msg Text;

        public MsgException(Msg text) : base(text == null ? "" : text.Ui)
        {
            Text = text ?? Msg.Raw("");
        }
    }
}