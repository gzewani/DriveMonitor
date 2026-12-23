using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DiskInfo
{
    static class Program
    {
        const string MutexName = @"Local\DriveMonitorWidget";

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 0 && (args[0] == "--selftest" || args[0] == "-t"))
                return SelfTest();

            if (args.Length > 0 && args[0] == "--render")
                return Render(args);

            if (args.Length > 0 && args[0] == "--icon")
                return RenderIcon(args);



            bool createdNew;
            Mutex mutex = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                MessageBox.Show("Виджет температуры дисков уже запущен.", "Температура дисков",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                AppConfig cfg = ConfigStore.Load();
                using (var form = new WidgetForm(cfg))
                {
                    Application.Run(form);
                }
            }
            finally
            {
                GC.KeepAlive(mutex);
                mutex.Close();
            }
            return 0;
        }

        // Проверка слоя данных без интерфейса: удобно на другой машине,
        // чтобы убедиться, что smartctl найден и temperatures читаются.
        static int SelfTest()
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            AppConfig cfg = ConfigStore.Load();
            PollResult r;
            try
            {
                r = SmartMonitor.Poll(cfg.SmartCtlPath, cfg.WarnTemp, cfg.CritTemp);
            }
            catch (Exception ex)
            {
                Console.WriteLine("СБОЙ: " + Describe(ex));
                return 2;
            }

            Console.WriteLine("smartctl : " + (string.IsNullOrEmpty(r.SmartCtlPath) ? "НЕ НАЙДЕН" : r.SmartCtlPath));
            Console.WriteLine("пороги   : предупреждение " + r.WarnTemp + " C, критический " + r.CritTemp + " C");
            Console.WriteLine("опрос    : " + r.DurationMs + " мс");

            if (!string.IsNullOrEmpty(r.GlobalError))
            {
                Console.WriteLine("ОШИБКА  : " + r.GlobalError);
                return 1;
            }

            Console.WriteLine("накопителей: " + r.Drives.Count);
            Console.WriteLine();
            foreach (DriveInfo d in r.Drives)
            {
                string letters = d.Letters.Length > 0 ? d.Letters : "-";
                string temp = d.Temperature.HasValue ? d.Temperature.Value + " C" : "нет данных";
                string sensors = d.MaxSensorTemp.HasValue ? " (датчики до " + d.MaxSensorTemp.Value + " C)" : "";
                Console.WriteLine("  [{0,2}] {1,-16} {2,-28} {3,6}{4}",
                    d.DiskIndex, letters, d.Model.Length > 28 ? d.Model.Substring(0, 28) : d.Model, temp, sensors);
                Console.WriteLine("        тип={0} том-буквы={1} наработка={2} ч износ={3} ключ={4}",
                    d.Type, letters, d.PowerOnHours, d.PercentageUsed, d.Key);
                foreach (string w in d.Warnings)
                    Console.WriteLine("        ! [" + d.Level + "] " + w);
            }

            Console.WriteLine();
            Console.WriteLine("конфиг   : " + ConfigStore.ConfigFile);
            return 0;
        }



        // Картинка трей-значка в PNG: DriveMonitor.exe --icon [out.png]
        static int RenderIcon(string[] args)
        {
            AppConfig cfg = ConfigStore.Load();
            string outPath = args.Length > 1 ? args[1]
                : System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.png");
            PollResult r = SmartMonitor.Poll(cfg.SmartCtlPath, cfg.WarnTemp, cfg.CritTemp);
            DriveInfo sel = WidgetForm.SelectDrivePublic(r, cfg);
            using (Bitmap bmp = WidgetRenderer.RenderTrayIcon(sel, r == null || r.Drives.Count == 0))
            {
                bmp.Save(outPath, ImageFormat.Png);
            }
            Console.WriteLine("saved " + outPath + " selected=" + (sel == null ? "-" : sel.Model));
            return 0;
        }

        // Рендер кадра виджета в PNG без окна и без захвата экрана:
        // DriveMonitor.exe --render [warnTemp] [critTemp] [out.png]
        static int Render(string[] args)
        {
            AppConfig cfg = ConfigStore.Load();
            int warn = cfg.WarnTemp;
            int crit = cfg.CritTemp;
            string outPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "render.png");

            int v;
            if (args.Length > 1 && int.TryParse(args[1], out v) && v > 0) warn = v;
            if (args.Length > 2 && int.TryParse(args[2], out v) && v > 0) crit = v;
            if (args.Length > 3 && !args[3].StartsWith("--")) outPath = args[3];

            bool forceMini = false, forceDanger = false, forceFull = false, forceMinor = false, forceTaskbar = false;
            foreach (string a in args)
            {
                if (a == "--mini") forceMini = true;
                else if (a == "--danger") forceDanger = true;
                else if (a == "--full") forceFull = true;
                else if (a == "--minor") forceMinor = true;
                else if (a == "--taskbar") forceTaskbar = true;
            }
            if (forceMini) cfg.MiniMode = true;
            if (forceFull) cfg.MiniMode = false;
            if (forceTaskbar) cfg.TaskbarPanel = true;

            PollResult r;
            try
            {
                r = SmartMonitor.Poll(cfg.SmartCtlPath, warn, crit);
            }
            catch (Exception ex)
            {
                Console.WriteLine("СБОЙ: " + Describe(ex));
                return 2;
            }

            RenderModel model = WidgetForm.BuildRenderModel(r, cfg, 1.0);
            if (forceDanger) model.Danger = true;
            if (forceMinor) { model.Danger = false; model.MinorAlert = true; }
            Size size = WidgetRenderer.Measure(model);
            using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
            {
                WidgetRenderer.Draw(bmp, model);
                bmp.Save(outPath, ImageFormat.Png);
            }

            Console.WriteLine("saved " + outPath);
            Console.WriteLine("size " + size.Width + "x" + size.Height +
                " | warnings " + model.Warnings.Count +
                " | selected " + (model.Selected == null ? "-" : model.Selected.Model));
            return 0;
        }

        // Parallel.For оборачивает тело в AggregateException, поэтому раскрываем цепочку
        static string Describe(Exception ex)
        {
            var sb = new StringBuilder();
            Exception cur = ex;
            for (int depth = 0; cur != null && depth < 5; depth++)
            {
                if (depth > 0) sb.Append("  <--  ");
                sb.Append(cur.GetType().Name).Append(": ").Append(cur.Message);
                if (!string.IsNullOrEmpty(cur.StackTrace))
                    sb.Append("\n      ").Append(cur.StackTrace.Replace("\n", "\n      "));
                cur = cur.InnerException;
            }
            return sb.ToString();
        }
    }
}