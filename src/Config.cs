using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace DiskInfo
{
    public class AppConfig
    {
        public string SelectedKey { get; set; }
        public bool AutoHottest { get; set; }
        public int IntervalSeconds { get; set; }
        public int WarnTemp { get; set; }
        public int CritTemp { get; set; }
        public int OpacityPercent { get; set; }
        public bool TopMost { get; set; }
        public bool MiniMode { get; set; }
        public bool TaskbarPanel { get; set; }
        public bool TrayIcon { get; set; }
        public bool AutoStart { get; set; }
        public bool HasPosition { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public string SmartCtlPath { get; set; }
    }

    static class ConfigStore
    {
        public static string ConfigFile
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "drivemonitor.json"); }
        }

        public static AppConfig Load()
        {
            var cfg = new AppConfig
            {
                SelectedKey = "",
                AutoHottest = true,
                IntervalSeconds = 120,
                WarnTemp = 60,
                CritTemp = 70,
                OpacityPercent = 88,
                TopMost = true,
                MiniMode = false,
                TaskbarPanel = false,
                TrayIcon = true,
                AutoStart = false,
                HasPosition = false,
                Left = 0,
                Top = 0,
                SmartCtlPath = ""
            };
            try
            {
                if (!File.Exists(ConfigFile)) return cfg;
                string text = File.ReadAllText(ConfigFile, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(text)) return cfg;

                var ser = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
                var d = ser.Deserialize<AppConfig>(text);
                if (d == null) return cfg;

                if (d.SelectedKey != null) cfg.SelectedKey = d.SelectedKey;
                cfg.AutoHottest = d.AutoHottest;
                cfg.IntervalSeconds = Clamp(d.IntervalSeconds, 5, 3600, cfg.IntervalSeconds);
                cfg.WarnTemp = Clamp(d.WarnTemp, 30, 90, cfg.WarnTemp);
                cfg.CritTemp = Clamp(d.CritTemp, 35, 100, cfg.CritTemp);
                if (cfg.CritTemp <= cfg.WarnTemp) cfg.CritTemp = cfg.WarnTemp + 5;
                cfg.OpacityPercent = Clamp(d.OpacityPercent, 40, 100, cfg.OpacityPercent);
                cfg.TopMost = d.TopMost;
                cfg.MiniMode = d.MiniMode;
                cfg.TaskbarPanel = d.TaskbarPanel;
                cfg.TrayIcon = d.TrayIcon;
                cfg.AutoStart = d.AutoStart;
                cfg.HasPosition = d.HasPosition;
                cfg.Left = d.Left;
                cfg.Top = d.Top;
                if (d.SmartCtlPath != null) cfg.SmartCtlPath = d.SmartCtlPath;
            }
            catch
            {
                // повреждённый конфиг не должен мешать запуску
            }
            return cfg;
        }

        public static void Save(AppConfig cfg)
        {
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
                File.WriteAllText(ConfigFile, ser.Serialize(cfg), Encoding.UTF8);
            }
            catch
            {
                // каталог только для чтения — продолжаем без сохранения
            }
        }

        // 0 означает «ключ отсутствовал в файле», поэтому подставляем значение по умолчанию
        static int Clamp(int value, int min, int max, int fallback)
        {
            if (value == 0) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }
}