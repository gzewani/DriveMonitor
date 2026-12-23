using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace DiskInfo
{
    // Запуск smartctl и приведение его JSON-вывода к удобному виду.
    static class Smartctl
    {
        // Корни ниже уже содержат имя папки пакета, поэтому относительный путь — только bin\
        static readonly string[] Candidates =
        {
            @"bin\smartctl.exe",
            @"smartctl.exe",
        };

        static string _cached;
        static bool _searched;

        public static string Locate(string configured)
        {
            if (_searched && _cached != null) return _cached;

            string found = null;
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;

            if (!string.IsNullOrEmpty(configured) && File.Exists(configured))
                found = configured;

            if (found == null)
            {
                string beside = Path.Combine(exeDir, "smartctl.exe");
                if (File.Exists(beside)) found = beside;
            }

            if (found == null)
            {
                var roots = new List<string>
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SmartMontools"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "smartmontools"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "SmartMontools"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "smartmontools"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "smartmontools"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "smartmontools"),
                    @"C:\ProgramData\chocolatey\bin",
                    @"C:\tools\smartmontools\bin",
                };
                foreach (string root in roots)
                {
                    foreach (string rel in Candidates)
                    {
                        string full = Path.Combine(root, rel);
                        if (File.Exists(full)) { found = full; break; }
                    }
                    if (found != null) break;
                }
            }

            if (found == null)
            {
                string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
                foreach (string dir in pathEnv.Split(';'))
                {
                    if (dir.Trim().Length == 0) continue;
                    try
                    {
                        string full = Path.Combine(dir.Trim(), "smartctl.exe");
                        if (File.Exists(full)) { found = full; break; }
                    }
                    catch { }
                }
            }

            _cached = found;
            _searched = true;
            return found;
        }

        // Возвращает stdout или null, если процесс не успел/не стартовал.
        public static string Run(string exe, string args, int timeoutMs)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            var sb = new StringBuilder();
            Process p = null;
            try
            {
                p = Process.Start(psi);
            }
            catch
            {
                return null;
            }
            if (p == null) return null;

            using (p)
            {
                p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (e.Data != null) lock (sb) { sb.AppendLine(e.Data); }
                };
                p.ErrorDataReceived += delegate { };
                try
                {
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                }
                catch { }

                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(2000); } catch { }
                    return null;
                }
                p.WaitForExit();
            }

            lock (sb) { return sb.ToString(); }
        }

        // Экземпляр создаётся на каждый вызов: JavaScriptSerializer не потокобезопасен,
        // а опрос накопителей идёт параллельно.
        public static Dictionary<string, object> ParseJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                var ser = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024, RecursionLimit = 128 };
                return ser.Deserialize<Dictionary<string, object>>(text);
            }
            catch { return null; }
        }

        public static Dictionary<string, object> Obj(object o)
        {
            return o as Dictionary<string, object>;
        }

        // Десериализатор отдаёт обычный Dictionary: индексация по несуществующему
        // ключу бросает KeyNotFoundException, а поля в выводе smartctl опциональны.
        public static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v)) return v;
            return null;
        }

        public static ArrayList Arr(object o)
        {
            return o as ArrayList;
        }

        public static string Str(object o)
        {
            if (o == null) return "";
            string s = o.ToString().Trim();
            return s;
        }

        public static long Num(object o, long fallback)
        {
            if (o == null) return fallback;
            if (o is double) return (long)Math.Round((double)o);
            if (o is bool) return ((bool)o) ? 1 : 0;
            long v;
            if (long.TryParse(o.ToString(), out v)) return v;
            double d;
            if (double.TryParse(o.ToString(), out d)) return (long)Math.Round(d);
            return fallback;
        }

        public static long? NumOr(object o)
        {
            if (o == null) return null;
            if (o is double) return (long)Math.Round((double)o);
            long v;
            if (long.TryParse(o.ToString(), out v)) return v;
            double d;
            if (double.TryParse(o.ToString(), out d)) return (long)Math.Round(d);
            return null;
        }

        public static bool Flag(object o)
        {
            if (o is bool) return (bool)o;
            return Num(o, 0) != 0;
        }

        // /dev/sda -d ata # /dev/sda, ATA device
        public static List<string[]> ParseScan(string scanOutput)
        {
            var list = new List<string[]>();
            if (string.IsNullOrEmpty(scanOutput)) return list;
            foreach (string rawLine in scanOutput.Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line[0] == '#') continue;
                string[] parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (!parts[0].StartsWith("/dev/")) continue;
                string type = "auto";
                for (int i = 1; i + 1 < parts.Length; i++)
                {
                    if (parts[i] == "-d" && parts[i + 1].Length > 0) { type = parts[i + 1]; break; }
                }
                list.Add(new string[] { parts[0], type });
            }
            return list;
        }

        public static string NormalizeModel(string model)
        {
            if (string.IsNullOrEmpty(model)) return "";
            return Regex.Replace(model.ToLowerInvariant(), @"[^a-z0-9]", "");
        }
    }
}