// Profil Pilot – Screenshots mit Beispieldaten (hell und dunkel) für GitHub
// Copyright (C) 2026 Günther Schoder · https://www.westmc002.de
// Lizenz: GNU General Public License v3.0 oder später (siehe LICENSE)
// SPDX-License-Identifier: GPL-3.0-or-later

using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ProfilPilot
{
    /// <summary>
    /// Erzeugt die Screenshots für die README aus erfundenen Beispieldaten. Aufruf: "Profil Pilot.exe" --screenshots [Zielordner].
    /// Profil, Einstellungen und Protokolle werden dabei weder gelesen noch verändert: Konto, Rechner und Messwerte sind
    /// erfunden (CurrentUser, BackupPage.DemoFill), die Sicherung zum Wiederherstellen ist ein Beispiel-Manifest im Temp-Ordner.
    /// Ablage: hell.png / dunkel.png (Seite „Sichern“) und &lt;name&gt;-hell.png / &lt;name&gt;-dunkel.png.
    /// Jedes Bild wird einmal vor schwarzem und einmal vor weißem Hintergrund aufgenommen; daraus ergeben sich
    /// durchsichtige runde Ecken und der Windows-Schatten. (Vorlage: Wake on LAN, Demo.cs)
    /// </summary>
    internal static class Demo
    {
        /// <summary>true, solange die Screenshots erstellt werden (erfundenes Konto, kein privater Pfad im Bild).</summary>
        public static bool Active;
        /// <summary>Beispielkonto in der neuen Domäne (Seite „Wiederherstellen“) statt in der alten.</summary>
        public static bool NewAccount;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);

        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        public static bool RunScreenshots(string outDir)
        {
            string temp = Path.Combine(Path.GetTempPath(), "Profil Pilot Screenshots " + Guid.NewGuid().ToString("N"));
            try
            {
                Active = true;
                ErrorLog.Disabled = true;
                Directory.CreateDirectory(outDir);
                try { File.Delete(Path.Combine(outDir, "Fehler.txt")); } catch { }
                string backup = Path.Combine(temp, "mmuster");
                CreateDemoBackup(backup);

                // Maus aus dem Bild (rechts unten auf dem Hauptbildschirm)
                var area = Screen.PrimaryScreen.WorkingArea;
                Cursor.Position = new Point(area.Right - 2, area.Bottom - 2);

                using (var backdrop = new Backdrop())
                {
                    // Hintergrundfläche einmal vorab anzeigen
                    backdrop.Cover(new Rectangle(area.Right - 2, area.Bottom - 2, 1, 1), Color.Black, IntPtr.Zero);
                    Pump(300);
                    backdrop.Hide();

                    foreach (bool dark in new[] { false, true })
                    {
                        Theme.Override = dark;
                        Theme.Refresh();
                        string suffix = dark ? "dunkel" : "hell";

                        // altes Konto: Sichern (Titelbild) und „Vor dem Umzug“
                        NewAccount = false;
                        using (var main = NewMain(area))
                        {
                            main.DemoShow("sichern");
                            main.DemoBackup.DemoFill();
                            ShowForShot(main);
                            main.DemoBackup.DemoFill(); // nach dem Anzeigen noch einmal (Anordnung mit endgültiger Breite)
                            Pump(400);
                            Shot(backdrop, main, Path.Combine(outDir, suffix + ".png"));
                            main.DemoShow("vorbereitung");
                            Pump(600);
                            Shot(backdrop, main, Path.Combine(outDir, "vorbereitung-" + suffix + ".png"));
                            main.Close();
                        }
                        Pump(300);

                        // neues Konto: Wiederherstellen aus der Beispielsicherung
                        NewAccount = true;
                        using (var main = NewMain(area))
                        {
                            main.DemoShow("wiederherstellen");
                            ShowForShot(main);
                            main.DemoRestore.DemoLoad(backup, @"E:\Umzug\mmuster " + DateTime.Now.ToString("yyyy-MM-dd") + " 0915");
                            Pump(800);
                            Shot(backdrop, main, Path.Combine(outDir, "wiederherstellen-" + suffix + ".png"));
                            main.Close();
                        }
                        Pump(300);
                        NewAccount = false;

                        using (var about = new AboutDialog(null))
                        {
                            ShowForShot(about);
                            Shot(backdrop, about, Path.Combine(outDir, "info-" + suffix + ".png"));
                            about.Close();
                        }
                        Pump(300);
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(Path.Combine(outDir, "Fehler.txt"), ex.ToString()); } catch { }
                return false;
            }
            finally
            {
                Theme.Override = null;
                Active = false;
                NewAccount = false;
                ErrorLog.Disabled = false;
                try { Directory.Delete(temp, true); } catch { }
            }
        }

        private static MainForm NewMain(Rectangle area)
        {
            var main = new MainForm(new Settings { ReadOnly = true, NavPinned = true }, null, true);
            main.StartPosition = FormStartPosition.Manual;
            main.Size = new Size(Math.Min(area.Width - 2 * S(main, 24), S(main, 1180)), Math.Min(area.Height - 2 * S(main, 24), S(main, 860)));
            main.Location = new Point(area.Left + (area.Width - main.Width) / 2, area.Top + Math.Max(0, (area.Height - main.Height) / 2));
            return main;
        }

        /// <summary>Beispielsicherung: nur das Manifest und die Listen für Netzlaufwerke und Drucker (keine Dateien).</summary>
        private static void CreateDemoBackup(string dir)
        {
            Directory.CreateDirectory(Path.Combine(dir, "Windows"));
            var m = new Manifest
            {
                User = @"ALTEFIRMA\mmuster",
                Sid = "S-1-5-21-1111111111-2222222222-3333333333-1105",
                Computer = "PC-BUERO-07",
                Date = DateTime.Today.AddHours(9).AddMinutes(15)
            };
            m.Set("Desktop", 37, 412L << 20);
            m.Set("Dokumente", 1284, 3170L << 20);
            m.Set("Downloads", 512, 6830L << 20);
            m.Set("Bilder", 2310, 9420L << 20);
            m.Set("Videos", 14, 2250L << 20);
            m.Set("Chrome", 1, 96L << 10);
            m.Set("Edge", 1, 41L << 10);
            m.Set("Signaturen", 6, 182L << 10);
            m.Set("Vorlagen", 2, 64L << 10);
            m.Set("Outlook", 1, 1840L << 20);
            m.Set("Autovervollstaendigung", 1, 312L << 10);
            m.Set("Netzlaufwerke", 2, 0);
            m.Set("Drucker", 1, 0);
            m.Set("Hintergrund", 1, 2200L << 10);
            m.Set("Kurznotizen", 2, 88L << 10);
            m.Set("Schnellzugriff", 1, 9L << 10);
            m.Save(dir);
            File.WriteAllText(Path.Combine(dir, @"Windows\Netzlaufwerke.txt"), "H:\t\\\\fileserver\\home$\\mmuster\r\nP:\t\\\\fileserver\\projekte\r\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(dir, @"Windows\Drucker.txt"), "\\\\printserver\\Buero-Farbe\r\nStandard=\\\\printserver\\Buero-Farbe\r\n", new UTF8Encoding(false));
        }

        private static void ShowForShot(Form f)
        {
            f.ShowInTaskbar = false;
            f.Show();
            f.TopMost = true;
            f.Activate();
            Pump(1500); // Aufbau und Symbole
        }

        private static void Shot(Backdrop backdrop, Form f, string file)
        {
            Cursor.Position = new Point(Screen.PrimaryScreen.WorkingArea.Right - 2, Screen.PrimaryScreen.WorkingArea.Bottom - 2);
            ToFront(f);
            Pump(200);
            Save(Capture(backdrop, f.Handle, FrameBounds(f), Margin(f)), file);
        }

        private static int S(Control c, float v)
        {
            try { using (var g = c.CreateGraphics()) return (int)Math.Round(v * g.DpiX / 96f); }
            catch { return (int)v; }
        }

        /// <summary>Sichtbarer Fensterrahmen ohne den unsichtbaren Größenänderungsrand.</summary>
        private static Rectangle FrameBounds(Form f)
        {
            RECT r;
            return DwmGetWindowAttribute(f.Handle, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf(typeof(RECT))) == 0
                ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom)
                : f.Bounds;
        }

        /// <summary>Rand um das Fenster für den Schatten (24 Einheiten).</summary>
        private static int Margin(Control c)
        {
            return S(c, 24);
        }

        /// <summary>Nimmt den Bereich vor schwarzem und vor weißem Hintergrund auf und berechnet daraus die Durchsichtigkeit.</summary>
        private static Bitmap Capture(Backdrop backdrop, IntPtr target, Rectangle bounds, int margin)
        {
            // nur der sichtbare Bildschirm: liegt das Fenster am Rand, wäre der Bereich daneben sonst schwarz
            var r = Rectangle.Intersect(Rectangle.Inflate(bounds, margin, margin), Screen.FromHandle(target).Bounds);
            Diag("  vor der Aufnahme vorn: " + Describe(GetForegroundWindow()) + (GetForegroundWindow() == target ? " (Ziel)" : " (NICHT das Ziel)"));
            using (var onBlack = GrabOn(backdrop, r, Color.Black, target))
            {
                using (var onWhite = GrabOn(backdrop, r, Color.White, target))
                {
                    backdrop.Hide();
                    return Combine(onBlack, onWhite);
                }
            }
        }

        /// <summary>
        /// Bereich vor einfarbigem Hintergrund aufnehmen. Die Ecken liegen außerhalb des Fensterschattens und müssen die
        /// Hintergrundfarbe zeigen; ist die Fläche noch nicht gezeichnet, wird nachgefasst (sonst entsteht ein schwarzer Rand).
        /// </summary>
        private static Bitmap GrabOn(Backdrop backdrop, Rectangle r, Color color, IntPtr target)
        {
            backdrop.Cover(r, color, target);
            Pump(300);
            Bitmap bmp = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                if (bmp != null) { bmp.Dispose(); backdrop.Cover(r, color, target); Pump(500); }
                bmp = Grab(r);
                if (Near(bmp.GetPixel(0, 0), color) && Near(bmp.GetPixel(bmp.Width - 1, bmp.Height - 1), color) &&
                    Near(bmp.GetPixel(bmp.Width - 1, 0), color) && Near(bmp.GetPixel(0, bmp.Height - 1), color)) break;
            }
            return bmp;
        }

        private static bool Near(Color a, Color b)
        {
            return Math.Abs(a.R - b.R) < 16 && Math.Abs(a.G - b.G) < 16 && Math.Abs(a.B - b.B) < 16;
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        /// <summary>
        /// Fenster wirklich in den Vordergrund holen, damit die Titelleiste aktiv gezeichnet wird. Windows lässt das einem
        /// Programm, das gerade nicht vorn ist (Start aus der Erstellen.bat), nur eingeschränkt zu. Reihenfolge:
        /// 1. SetForegroundWindow mit der Eingabe-Warteschlange des aktuellen Vordergrundfensters verbunden (AttachThreadInput),
        /// 2. ein einzelner Mausklick in die freie Mitte der eigenen Titelleiste – echte Eingabe darf immer aktivieren.
        /// Ein Abfangen von WM_NCACTIVATE wirkt unter Windows 11 nicht: die Titelleiste zeichnet DWM nach dem echten Zustand.
        /// </summary>
        private static void ToFront(Form f)
        {
            Diag("Aufnahme „" + f.Text + "“ 0x" + f.Handle.ToInt64().ToString("X") + ", vorn: " + Describe(GetForegroundWindow()));
            for (int attempt = 0; attempt < 2 && GetForegroundWindow() != f.Handle; attempt++)
            {
                IntPtr fore = GetForegroundWindow();
                uint pid;
                uint foreThread = fore == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fore, out pid);
                uint ownThread = GetCurrentThreadId();
                bool attached = foreThread != 0 && foreThread != ownThread && AttachThreadInput(ownThread, foreThread, true);
                Diag("  Versuch " + (attempt + 1) + ": AttachThreadInput " + (attached ? "ok" : "nicht verbunden (Fehler " + Marshal.GetLastWin32Error() + ")"));
                try
                {
                    BringWindowToTop(f.Handle);
                    SetForegroundWindow(f.Handle);
                    f.Activate();
                }
                finally
                {
                    if (attached) AttachThreadInput(ownThread, foreThread, false);
                }
                Pump(300);
            }
            if (GetForegroundWindow() != f.Handle) ClickCaption(f);
            Diag("Vorn nach ToFront: " + Describe(GetForegroundWindow()) + (GetForegroundWindow() == f.Handle ? " (Ziel)" : " (NICHT das Ziel)"));
        }

        // ------------------------------------------------------------- Diagnose der Aktivierung (nur Screenshot-Modus)

        private static string _diagFile;

        /// <summary>
        /// Protokoll für die Aktivierung der Fenster beim Aufnehmen: %TEMP%\Profil Pilot Screenshots.log (bei jedem Lauf neu).
        /// Liegt nicht im Projektordner und kommt nicht auf GitHub.
        /// </summary>
        private static void Diag(string line)
        {
            try
            {
                if (_diagFile == null)
                {
                    _diagFile = Path.Combine(Path.GetTempPath(), "Profil Pilot Screenshots.log");
                    File.WriteAllText(_diagFile, "Profil Pilot " + AppInfo.Version + " – Screenshots " + DateTime.Now.ToString("dd.MM.yyyy HH:mm:ss") +
                        "\r\n", new UTF8Encoding(false));
                }
                File.AppendAllText(_diagFile, DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line + "\r\n", new UTF8Encoding(false));
            }
            catch { }
        }

        /// <summary>Fenster kurz beschreiben: Handle, Klasse, Titel und ob es zu Profil Pilot gehört.</summary>
        private static string Describe(IntPtr h)
        {
            if (h == IntPtr.Zero) return "kein Fenster";
            var cls = new StringBuilder(256);
            var title = new StringBuilder(256);
            GetClassName(h, cls, cls.Capacity);
            GetWindowText(h, title, title.Capacity);
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            bool own = pid == (uint)Process.GetCurrentProcess().Id;
            return "0x" + h.ToInt64().ToString("X") + " [" + cls + "] „" + title + "“" + (own ? " (Profil Pilot)" : " (Prozess " + pid + ")");
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

        private static int _lastClick = Environment.TickCount - 100000;

        /// <summary>Einmal in die freie Mitte der Titelleiste klicken (kein Doppelklick: sonst würde das Fenster maximiert).</summary>
        private static void ClickCaption(Form f)
        {
            Rectangle frame = FrameBounds(f);
            var p = new Point(frame.Left + frame.Width / 2, frame.Top + S(f, 16));
            if (!frame.Contains(p)) return;
            int wait = (int)GetDoubleClickTime() + 200 - (Environment.TickCount - _lastClick);
            if (wait > 0) Pump(wait);
            Point old = Cursor.Position;
            Cursor.Position = p;
            Pump(100);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero); // MOUSEEVENTF_LEFTDOWN
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero); // MOUSEEVENTF_LEFTUP
            _lastClick = Environment.TickCount;
            Pump(400);
            Diag("  Klick in die Titelleiste bei " + p.X + "," + p.Y + " (Fenster dort: " + Describe(WindowFromPoint(p)) + "), danach vorn: " +
                Describe(GetForegroundWindow()));
            Cursor.Position = old;
            Pump(200);
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point p);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);

        private static Bitmap Grab(Rectangle r)
        {
            var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
            return bmp;
        }

        private static Bitmap Combine(Bitmap onBlack, Bitmap onWhite)
        {
            int w = onBlack.Width, h = onBlack.Height;
            var rect = new Rectangle(0, 0, w, h);
            var result = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var bd = onBlack.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var wd = onWhite.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            var od = result.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int n = bd.Stride * h;
                var b = new byte[n];
                var wh = new byte[n];
                var o = new byte[n];
                Marshal.Copy(bd.Scan0, b, 0, n);
                Marshal.Copy(wd.Scan0, wh, 0, n);
                for (int i = 0; i + 3 < n; i += 4)
                {
                    int diff = ((wh[i] - b[i]) + (wh[i + 1] - b[i + 1]) + (wh[i + 2] - b[i + 2])) / 3;
                    int a = Math.Max(0, Math.Min(255, 255 - diff));
                    if (a == 0) continue; // ganz durchsichtig
                    for (int c = 0; c < 3; c++) o[i + c] = (byte)Math.Min(255, b[i + c] * 255 / a);
                    o[i + 3] = (byte)a;
                }
                Marshal.Copy(o, 0, od.Scan0, n);
            }
            finally
            {
                onBlack.UnlockBits(bd);
                onWhite.UnlockBits(wd);
                result.UnlockBits(od);
            }
            return result;
        }

        private static void Save(Bitmap bmp, string file)
        {
            using (bmp) bmp.Save(file, ImageFormat.Png);
        }

        /// <summary>Wartet und verarbeitet dabei die Fensternachrichten (Zeichnen, Laden).</summary>
        private static void Pump(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        }

        /// <summary>Einfarbige Fläche hinter dem aufgenommenen Bereich.</summary>
        private sealed class Backdrop : Form
        {
            public Backdrop()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    var cp = base.CreateParams;
                    cp.ExStyle |= 0x08000000 | 0x00000080; // WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW
                    return cp;
                }
            }

            public void Cover(Rectangle r, Color color, IntPtr target)
            {
                BackColor = color;
                Bounds = r;
                if (!Visible) Show();
                // vor alle anderen Fenster legen, danach das aufgenommene Fenster bzw. Menü wieder davor
                SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, NoMoveSizeActivate);
                SetWindowPos(target, HwndTopmost, 0, 0, 0, 0, NoMoveSizeActivate);
                Refresh();
            }

            private static readonly IntPtr HwndTopmost = new IntPtr(-1);
            private const uint NoMoveSizeActivate = 0x0001 | 0x0002 | 0x0010; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE

            [DllImport("user32.dll")]
            private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        }
    }
}
