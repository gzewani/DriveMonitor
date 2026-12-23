using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using Timer = System.Windows.Forms.Timer;

namespace DiskInfo
{
    class WidgetForm : Form
    {
        const int WS_EX_LAYERED = 0x00080000;
        const int WS_EX_TOOLWINDOW = 0x00000080;
        const int WM_ERASEBKGND = 0x0014;
        const int WM_PAINT = 0x000F;
        const int WM_DPICHANGED = 0x02E0;
        const int WM_EXITSIZEMOVE = 0x0232;
        const int WM_NCLBUTTONDOWN = 0x00A1;
        const int HTCAPTION = 0x02;

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")] static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        const uint SWP_NOSIZE = 0x0001;
        const uint SWP_NOMOVE = 0x0002;
        const uint SWP_NOACTIVATE = 0x0010;
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern bool ValidateRect(IntPtr hWnd, IntPtr hRegion);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        readonly AppConfig _cfg;
        readonly LayeredSurface _surface = new LayeredSurface();
        readonly ContextMenuStrip _menu = new ContextMenuStrip();
        NotifyIcon _tray;
        IntPtr _trayIconHandle;
        Timer _taskbarTimer;
        Timer _timer;
        PollResult _last;
        int _pollVersion;
        int _busy;
        double _scale = 1.0;

        public WidgetForm(AppConfig cfg)
        {
            _cfg = cfg;

            Text = "Температура дисков";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            TopMost = _cfg.TopMost;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.Black;
            ContextMenuStrip = _menu;
            _menu.Opening += delegate { BuildMenu(); };

            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);

            _timer = new Timer();
            _timer.Tick += delegate { PollAsync(); };
            _timer.Interval = Math.Max(5, _cfg.IntervalSeconds) * 1000;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_LAYERED | WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        protected override void WndProc(ref Message m)
        {
            // Пиксели целиком рисует UpdateLayeredWindow, поэтому
            // стандартную отрисовку WinForms гасим.
            if (m.Msg == WM_ERASEBKGND) { m.Result = (IntPtr)1; return; }
            if (m.Msg == WM_PAINT) { ValidateRect(m.HWnd, IntPtr.Zero); return; }

            if (m.Msg == WM_DPICHANGED)
            {
                uint dpi = (uint)((int)m.WParam & 0xFFFF);
                if (dpi > 0) _scale = dpi / 96.0;
                base.WndProc(ref m);
                Repaint();
                return;
            }

            if (m.Msg == WM_EXITSIZEMOVE)
            {
                base.WndProc(ref m);
                SavePosition();
                Repaint();
                return;
            }

            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            // В мини- и таск-барном режимах виджет приклеен и не таскается
            if (_cfg.MiniMode || _cfg.TaskbarPanel) return;
            // перетаскивание без рамки: отдаём окну системное поведение заголовка
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            _scale = CurrentScale();
            CreateTray();
            PlaceInitial();
            Repaint();
            SyncAutoStart();
            _timer.Start();
            PollAsync();
        }

        const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunValueName = "DiskInfoTemperatureWidget";

        // Автозапуск сверяется с конфигом при каждом старте: если portable-папку
        // перенесли, в Run должен лежать актуальный путь, а не старый.
        void SyncAutoStart()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (_cfg.AutoStart)
                        key.SetValue(RunValueName, "\"" + Application.ExecutablePath + "\"");
                    else if (key.GetValue(RunValueName) != null)
                        key.DeleteValue(RunValueName);
                }
            }
            catch
            {
                // нет доступа к HKCU Run — автозапуск просто не включится
            }
        }

        void CreateTray()
        {
            _tray = new NotifyIcon();
            _tray.MouseUp += delegate(object s, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Right) _menu.Show(Cursor.Position);
            };
            _tray.DoubleClick += delegate { ToggleWindowVisible(); };
            _tray.Visible = _cfg.TrayIcon;
        }

        void ToggleWindowVisible()
        {
            Visible = !Visible;
            if (Visible) Repaint();
        }

        // Значок перерисовывается на каждый опрос; старый GDI-хендл уничтожаем
        // сами, иначе по одному значку в минуту текла бы утечка
        void UpdateTrayIcon()
        {
            if (_tray == null || !_cfg.TrayIcon) return;
            DriveInfo sel = _last == null ? null : SelectDriveFor(_last.Drives, _cfg);
            _tray.Text = TrayTooltip(sel);

            IntPtr previous = _trayIconHandle;
            using (Bitmap bmp = WidgetRenderer.RenderTrayIcon(sel, _last == null))
            {
                _trayIconHandle = bmp.GetHicon();
            }
            _tray.Icon = Icon.FromHandle(_trayIconHandle);
            if (previous != IntPtr.Zero) DestroyIcon(previous);
        }

        static string TrayTooltip(DriveInfo sel)
        {
            string s;
            if (sel == null) s = "Опрос SMART…";
            else if (!sel.Online) s = sel.Label() + ": SMART не читается";
            else if (sel.Temperature.HasValue) s = sel.Label() + ": " + sel.Temperature.Value + " °C";
            else s = sel.Label() + ": температура недоступна";
            if (s.Length > 63) s = s.Substring(0, 63);
            return s;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_timer != null) { _timer.Stop(); _timer.Dispose(); }
            if (_taskbarTimer != null) { _taskbarTimer.Stop(); _taskbarTimer.Dispose(); _taskbarTimer = null; }
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            if (_trayIconHandle != IntPtr.Zero) { DestroyIcon(_trayIconHandle); _trayIconHandle = IntPtr.Zero; }
            SavePosition();
            ConfigStore.Save(_cfg);
            _surface.Dispose();
            base.OnFormClosed(e);
        }

        double CurrentScale()
        {
            if (!IsHandleCreated) return 1.0;
            uint dpi = GetDpiForWindow(Handle);
            if (dpi == 0) dpi = GetDpiForSystem();
            if (dpi == 0) dpi = 96;
            return dpi / 96.0;
        }

        void DockMini(Size size)
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            SetBounds(wa.Right - size.Width - 8, wa.Top + (wa.Height - size.Height) / 2, size.Width, size.Height);
        }

        // Пустое место в полосе таск-бара слева от кластера трея: правая граница —
        // левый край TrayNotifyWnd (этот же класс и в Win10, и в Win11). Перемеряем
        // на каждом кадре: количество значков трея меняет эту границу.
        void AnchorTaskbar(Size size)
        {
            IntPtr tray = FindWindow("Shell_TrayWnd", null);
            RECT tr;
            if (tray == IntPtr.Zero || !IsWindowVisible(tray) || !GetWindowRect(tray, out tr)) return;
            int height = tr.Bottom - tr.Top;
            if (height <= 0 || height > 200) return;

            Rectangle screen = Screen.PrimaryScreen.Bounds;
            bool atBottom = Math.Abs(tr.Bottom - screen.Bottom) <= 4;
            bool atTop = Math.Abs(tr.Top - screen.Top) <= 4;
            if (!atBottom && !atTop) return;

            int leftEdge = tr.Right;
            IntPtr notify = FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
            RECT nr;
            if (notify != IntPtr.Zero && GetWindowRect(notify, out nr) && nr.Left > tr.Left)
                leftEdge = nr.Left;

            int x = leftEdge - 8 - size.Width;
            if (x < tr.Left + 8) x = tr.Right - size.Width - 260;   // мест нет — всё равно на полосе
            int y = atBottom ? tr.Bottom - size.Height - 4 : tr.Top + 4;
            SetBounds(x, y, size.Width, size.Height);
        }

        // Таск-бар в Windows сам имеет WS_EX_TOPMOST: клик по нему поднимает
        // explorer над нашим topmost-окном, и панель «уходит под» полосу.
        // Короткий таймер возвращает нам верхнее положение и перемеряет якорь.
        void TaskbarTick(object sender, EventArgs e)
        {
            if (!IsHandleCreated) return;
            AnchorTaskbar(Size);
            SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        void PlaceInitial()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Size size = WidgetRenderer.Measure(BuildModel());

            if (_cfg.MiniMode)
            {
                DockMini(size);
                return;
            }
            if (_cfg.TaskbarPanel)
            {
                AnchorTaskbar(size);
                return;
            }

            if (_cfg.HasPosition)
            {
                int x = _cfg.Left;
                int y = _cfg.Top;
                if (x < wa.Left - size.Width || x > wa.Right || y < wa.Top - size.Height || y > wa.Bottom)
                {
                    x = wa.Right - size.Width - 24;
                    y = wa.Bottom - size.Height - 24;
                }
                SetBounds(x, y, size.Width, size.Height);
            }
            else
            {
                SetBounds(wa.Right - size.Width - 24, wa.Bottom - size.Height - 24, size.Width, size.Height);
            }
        }

        void SavePosition()
        {
            if (!IsHandleCreated) return;
            _cfg.HasPosition = true;
            _cfg.Left = Left;
            _cfg.Top = Top;
        }

        // ---------- опрос ----------

        void PollAsync()
        {
            if (Interlocked.Exchange(ref _busy, 1) == 1) return;
            int version = Interlocked.Increment(ref _pollVersion);
            int warn = _cfg.WarnTemp;
            int crit = _cfg.CritTemp;
            string configured = _cfg.SmartCtlPath;

            ThreadPool.QueueUserWorkItem(delegate
            {
                PollResult result;
                try
                {
                    result = SmartMonitor.Poll(configured, warn, crit);
                }
                catch (Exception ex)
                {
                    result = new PollResult
                    {
                        GlobalError = "Сбой опроса: " + ex.Message,
                        UpdatedAt = DateTime.Now
                    };
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }

                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new Action<PollResult, int>(OnPollResult), result, version);
                }
                catch { }
            });
        }

        void OnPollResult(PollResult result, int version)
        {
            if (version != _pollVersion) return;
            _last = result;
            CheckMiniAlarm();
            Repaint();
        }

        bool _miniAlarm;

        // Звук один раз на переход «читается -> не читается», а не на каждый опрос
        void CheckMiniAlarm()
        {
            bool critical = false;
            if (_cfg.MiniMode && _last != null)
            {
                foreach (DriveInfo d in _last.Drives)
                {
                    if (d.Level >= Severity.Critical) { critical = true; break; }
                }
            }
            if (critical && !_miniAlarm) PlayAlarm();
            _miniAlarm = critical;
        }

        static void PlayAlarm()
        {
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    Console.Beep(880, 250);
                    Thread.Sleep(150);
                    Console.Beep(880, 250);
                }
                catch
                {
                    // без звукового устройства — просто молчим
                }
            });
        }

        // ---------- модель для отрисовки ----------

        public static DriveInfo SelectDrivePublic(PollResult last, AppConfig cfg)
        {
            return last == null ? null : SelectDriveFor(last.Drives, cfg);
        }

        static DriveInfo SelectDriveFor(List<DriveInfo> drives, AppConfig cfg)
        {
            if (drives.Count == 0) return null;
            if (!cfg.AutoHottest && !string.IsNullOrEmpty(cfg.SelectedKey))
            {
                foreach (DriveInfo d in drives)
                    if (d.Key == cfg.SelectedKey) return d;
            }
            DriveInfo hottest = null;
            foreach (DriveInfo d in drives)
            {
                if (!d.Temperature.HasValue) continue;
                if (hottest == null || d.Temperature.Value > hottest.Temperature.Value) hottest = d;
            }
            return hottest ?? drives[0];
        }

        RenderModel BuildModel()
        {
            return BuildRenderModel(_last, _cfg, _scale);
        }

        // Статический, чтобы headless-режим --render рисовал ровно тот же кадр,
        // что и окно, без захвата экрана.
        public static RenderModel BuildRenderModel(PollResult last, AppConfig cfg, double scale)
        {
            var m = new RenderModel { Scale = scale, Mini = cfg.MiniMode, Taskbar = cfg.TaskbarPanel && !cfg.MiniMode };

            if (last == null)
            {
                m.Loading = true;
                return m;
            }

            List<DriveInfo> drives = last.Drives;
            DriveInfo sel = SelectDriveFor(drives, cfg);
            m.Selected = sel;

            // Тревога — по любому накопителю, а не только по показываемому:
            // critical красит и мини, и обычное окно, warning даёт жёлтую рамку в мини.
            foreach (DriveInfo d in drives)
            {
                if (d.Level >= Severity.Critical) m.Danger = true;
                else if (d.Level >= Severity.Warning) m.MinorAlert = true;
            }

            var others = new List<DriveInfo>();
            foreach (DriveInfo d in drives)
                if (!ReferenceEquals(d, sel)) others.Add(d);
            others.Sort(delegate(DriveInfo a, DriveInfo b)
            {
                long ta = a.Temperature.HasValue ? a.Temperature.Value : int.MinValue;
                long tb = b.Temperature.HasValue ? b.Temperature.Value : int.MinValue;
                int c = tb.CompareTo(ta);
                if (c != 0) return c;
                return string.CompareOrdinal(a.DevName, b.DevName);
            });
            foreach (DriveInfo d in others) m.Others.Add(d);

            // Глобальную ошибку (нет smartctl и т.п.) показываем в нижней строке,
            // чтобы не дублировать её в блоке предупреждений.
            var warns = new List<KeyValuePair<Severity, string>>();

            var withIssues = new List<DriveInfo>();
            foreach (DriveInfo d in drives)
                if (d.Level >= Severity.Warning) withIssues.Add(d);
            withIssues.Sort(delegate(DriveInfo a, DriveInfo b)
            {
                int c = ((int)b.Level).CompareTo((int)a.Level);
                if (c != 0) return c;
                if (ReferenceEquals(a, sel)) return -1;
                if (ReferenceEquals(b, sel)) return 1;
                return 0;
            });
            foreach (DriveInfo d in withIssues)
            {
                if (warns.Count >= 3) break;
                if (d.Warnings.Count > 0)
                    warns.Add(new KeyValuePair<Severity, string>(d.Level, d.Warnings[0]));
            }
            foreach (KeyValuePair<Severity, string> w in warns) m.Warnings.Add(w);

            m.Footer = BuildFooterFor(last, cfg, drives.Count);
            return m;
        }

        static string BuildFooterFor(PollResult last, AppConfig cfg, int driveCount)
        {
            if (last == null) return "ожидание первого опроса";
            string parts = "обновлено " + last.UpdatedAt.ToString("HH:mm:ss");
            if (driveCount > 0) parts += " · " + driveCount + " " + PluralDrives(driveCount);
            parts += " · каждые " + DescribeInterval(cfg.IntervalSeconds);
            if (!string.IsNullOrEmpty(last.GlobalError)) parts = last.GlobalError;
            else if (driveCount == 0) parts += " · накопители не найдены";
            return parts;
        }

        static string PluralDrives(int n)
        {
            int mod10 = n % 10, mod100 = n % 100;
            if (mod10 == 1 && mod100 != 11) return "накопитель";
            if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return "накопителя";
            return "накопителей";
        }

        static string DescribeInterval(int seconds)
        {
            if (seconds % 60 == 0) return (seconds / 60) + " мин";
            if (seconds < 60) return seconds + " с";
            return (seconds / 60) + "." + ((seconds % 60) / 6).ToString("0") + " мин";
        }

        // ---------- отрисовка ----------

        void Repaint()
        {
            if (!IsHandleCreated || IsDisposed) return;

            RenderModel model = BuildModel();
            Size size = WidgetRenderer.Measure(model);
            if (size.Width != Width || size.Height != Height)
            {
                SuspendLayout();
                Size = size;
                ResumeLayout(false);
            }

            // Позиция пересчитывается на каждый кадр: док у края экрана и якорь
            // в таск-баре зависят от меняющейся геометрии (значки трея, DPI).
            if (model.Mini) DockMini(size);
            else if (model.Taskbar) AnchorTaskbar(size);

            bool wantTaskbarTimer = model.Taskbar;
            if (_taskbarTimer == null && wantTaskbarTimer)
            {
                _taskbarTimer = new Timer();
                _taskbarTimer.Interval = 400;
                _taskbarTimer.Tick += TaskbarTick;
            }
            if (_taskbarTimer != null) _taskbarTimer.Enabled = wantTaskbarTimer;

            using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                WidgetRenderer.Draw(bmp, model);
                _surface.Present(Handle, bmp, _cfg.OpacityPercent);
            }

            UpdateTrayIcon();
        }

        // ---------- меню ----------

        void BuildMenu()
        {
            _menu.Items.Clear();

            var header = new ToolStripMenuItem("Отображаемый накопитель");
            header.Enabled = false;
            _menu.Items.Add(header);

            var auto = new ToolStripMenuItem("Самый горячий накопитель");
            auto.Checked = _cfg.AutoHottest;
            auto.Click += delegate
            {
                _cfg.AutoHottest = true;
                _cfg.SelectedKey = "";
                ConfigStore.Save(_cfg);
                Repaint();
            };
            _menu.Items.Add(auto);

            if (_last != null)
            {
                foreach (DriveInfo d in _last.Drives)
                {
                    DriveInfo copy = d;
                    string temp = copy.Temperature.HasValue ? copy.Temperature.Value + " °C" : "нет данных";
                    string label = (copy.Letters.Length > 0 ? copy.Letters + " · " : "") + copy.Model;
                    if (label.Length == 0) label = copy.DevName;
                    var item = new ToolStripMenuItem(label + "  —  " + temp);
                    item.Checked = !_cfg.AutoHottest && _cfg.SelectedKey == copy.Key;
                    item.Click += delegate
                    {
                        _cfg.AutoHottest = false;
                        _cfg.SelectedKey = copy.Key;
                        ConfigStore.Save(_cfg);
                        Repaint();
                    };
                    _menu.Items.Add(item);
                }
            }

            _menu.Items.Add(new ToolStripSeparator());

            var refresh = new ToolStripMenuItem("Обновить сейчас");
            refresh.Click += delegate { PollAsync(); };
            _menu.Items.Add(refresh);

            _menu.Items.Add(BuildIntervalMenu());
            _menu.Items.Add(BuildThresholdMenu("Порог предупреждения", new[] { 45, 50, 55, 60, 65, 70, 75 }, _cfg.WarnTemp,
                v => { _cfg.WarnTemp = v; if (_cfg.CritTemp <= _cfg.WarnTemp) _cfg.CritTemp = _cfg.WarnTemp + 5; }));
            _menu.Items.Add(BuildThresholdMenu("Порог критической температуры", new[] { 55, 60, 65, 70, 75, 80, 85, 90 }, _cfg.CritTemp,
                v => { _cfg.CritTemp = v; if (_cfg.CritTemp <= _cfg.WarnTemp) _cfg.WarnTemp = _cfg.CritTemp - 5; }));
            _menu.Items.Add(BuildOpacityMenu());

            var topmost = new ToolStripMenuItem("Всегда поверх окон");
            topmost.Checked = _cfg.TopMost;
            topmost.Click += delegate
            {
                _cfg.TopMost = !_cfg.TopMost;
                TopMost = _cfg.TopMost;
                ConfigStore.Save(_cfg);
            };
            _menu.Items.Add(topmost);

            var mini = new ToolStripMenuItem("Мини-режим");
            mini.Checked = _cfg.MiniMode;
            mini.Click += delegate
            {
                _cfg.MiniMode = !_cfg.MiniMode;
                if (_cfg.MiniMode) _cfg.TaskbarPanel = false;
                _miniAlarm = false;
                ConfigStore.Save(_cfg);
                Repaint();
            };
            _menu.Items.Add(mini);

            var taskbarPanel = new ToolStripMenuItem("Панель в таск-баре");
            taskbarPanel.Checked = _cfg.TaskbarPanel;
            taskbarPanel.Click += delegate
            {
                _cfg.TaskbarPanel = !_cfg.TaskbarPanel;
                if (_cfg.TaskbarPanel) _cfg.MiniMode = false;
                _miniAlarm = false;
                ConfigStore.Save(_cfg);
                Repaint();
            };
            _menu.Items.Add(taskbarPanel);

            var trayItem = new ToolStripMenuItem("Значок в системном трее");
            trayItem.Checked = _cfg.TrayIcon;
            trayItem.Click += delegate
            {
                _cfg.TrayIcon = !_cfg.TrayIcon;
                if (_tray != null) _tray.Visible = _cfg.TrayIcon;
                ConfigStore.Save(_cfg);
                UpdateTrayIcon();
            };
            _menu.Items.Add(trayItem);

            var autostart = new ToolStripMenuItem("Запускать при входе в Windows");
            autostart.Checked = _cfg.AutoStart;
            autostart.Click += delegate
            {
                _cfg.AutoStart = !_cfg.AutoStart;
                ConfigStore.Save(_cfg);
                SyncAutoStart();
            };
            _menu.Items.Add(autostart);

            _menu.Items.Add(new ToolStripSeparator());

            var exit = new ToolStripMenuItem("Выход");
            exit.Click += delegate { Close(); };
            _menu.Items.Add(exit);
        }

        ToolStripMenuItem BuildIntervalMenu()
        {
            var parent = new ToolStripMenuItem("Интервал опроса");
            int[] options = { 5, 10, 15, 30, 60, 120, 300, 600 };
            foreach (int seconds in options)
            {
                var item = new ToolStripMenuItem(DescribeInterval(seconds));
                item.Checked = _cfg.IntervalSeconds == seconds;
                item.Click += delegate
                {
                    _cfg.IntervalSeconds = seconds;
                    _timer.Interval = seconds * 1000;
                    ConfigStore.Save(_cfg);
                    Repaint();
                };
                parent.DropDownItems.Add(item);
            }
            return parent;
        }

        ToolStripMenuItem BuildThresholdMenu(string title, int[] values, int currentValue, Action<int> apply)
        {
            var parent = new ToolStripMenuItem(title);
            foreach (int v in values)
            {
                var item = new ToolStripMenuItem(v + " °C");
                item.Checked = v == currentValue;
                item.Click += delegate
                {
                    apply(v);
                    ConfigStore.Save(_cfg);
                    Repaint();
                };
                parent.DropDownItems.Add(item);
            }
            return parent;
        }

        ToolStripMenuItem BuildOpacityMenu()
        {
            var parent = new ToolStripMenuItem("Прозрачность");
            int[] values = { 100, 92, 80, 65, 50 };
            foreach (int v in values)
            {
                var item = new ToolStripMenuItem(v + "%");
                item.Click += delegate
                {
                    _cfg.OpacityPercent = v;
                    ConfigStore.Save(_cfg);
                    Repaint();
                };
                parent.DropDownItems.Add(item);
            }
            return parent;
        }
    }
}