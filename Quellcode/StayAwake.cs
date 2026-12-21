// Profil Pilot – Standby während eines laufenden Vorgangs verhindern
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Runtime.InteropServices;

namespace ProfilPilot
{
    /// <summary>
    /// Hält den Rechner wach, solange eine Kopie-Sicherung, eine Wiederherstellung oder ein USMT-Lauf läuft (ab 1.29,
    /// entschieden 07.12.2026; Vorbild Sync Pilot 1.129, StayAwake.cs). Über eine Energieanforderung von Windows
    /// (PowerCreateRequest/PowerSetRequest, Art „System erforderlich“): verhindert nur den automatischen Standby nach
    /// Leerlauf, der Bildschirm darf ausgehen. Zuklappen, „Energie sparen“ von Hand und ein fast leerer Akku wirken weiter.
    /// Die Anforderung gilt für den ganzen Prozess und erscheint mit Grund unter „powercfg /requests“; Windows hebt sie
    /// spätestens beim Beenden des Programms auf. Profil Pilot führt immer nur einen Vorgang zur Zeit aus.
    /// </summary>
    internal static class StayAwake
    {
        private const int PowerRequestSystemRequired = 1;
        private const uint POWER_REQUEST_CONTEXT_VERSION = 0, POWER_REQUEST_CONTEXT_SIMPLE_STRING = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ReasonContext
        {
            public uint Version;
            public uint Flags;
            [MarshalAs(UnmanagedType.LPWStr)] public string SimpleReasonString;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr PowerCreateRequest(ref ReasonContext context);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PowerSetRequest(IntPtr request, int type);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool PowerClearRequest(IntPtr request, int type);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        private static readonly object Sync = new object();
        private static IntPtr _request = IntPtr.Zero;

        /// <summary>Ein Vorgang beginnt: Standby nach Leerlauf verhindern (mehrfacher Aufruf schadet nicht).</summary>
        public static void Begin()
        {
            lock (Sync)
            {
                if (_request != IntPtr.Zero) return;
                try
                {
                    var ctx = new ReasonContext
                    {
                        Version = POWER_REQUEST_CONTEXT_VERSION,
                        Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
                        SimpleReasonString = L.T("Profil Pilot: Sicherung, Wiederherstellung oder Umzug läuft")
                    };
                    IntPtr h = PowerCreateRequest(ref ctx);
                    if (h == IntPtr.Zero || h == new IntPtr(-1))
                    {
                        ErrorLog.Add("Standby", "Energieanforderung nicht angelegt (Fehler " + Marshal.GetLastWin32Error() + ") – der Vorgang läuft trotzdem");
                        return;
                    }
                    if (!PowerSetRequest(h, PowerRequestSystemRequired))
                    {
                        ErrorLog.Add("Standby", "Energieanforderung nicht gesetzt (Fehler " + Marshal.GetLastWin32Error() + ") – der Vorgang läuft trotzdem");
                        CloseHandle(h);
                        return;
                    }
                    _request = h;
                }
                catch (Exception ex) { ErrorLog.Add("Standby", "Energieanforderung nicht möglich: " + ex.Message); }
            }
        }

        /// <summary>Der Vorgang ist zu Ende: Windows darf wieder in den Standby.</summary>
        public static void End()
        {
            lock (Sync)
            {
                if (_request == IntPtr.Zero) return;
                try
                {
                    PowerClearRequest(_request, PowerRequestSystemRequired);
                    CloseHandle(_request); // beim nächsten Vorgang neu anlegen: so folgt der Grund der eingestellten Sprache
                }
                catch { }
                _request = IntPtr.Zero;
            }
        }
    }
}
