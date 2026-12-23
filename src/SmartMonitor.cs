using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace DiskInfo
{
    class PollResult
    {
        public List<DriveInfo> Drives = new List<DriveInfo>();
        public string GlobalError = "";
        public string SmartCtlPath = "";
        public DateTime UpdatedAt;
        public long DurationMs;
        public int WarnTemp;
        public int CritTemp;
    }

    static class SmartMonitor
    {
        const int DeviceTimeoutMs = 15000;
        const int ScanTimeoutMs = 20000;

        public static PollResult Poll(string configuredSmartCtl, int warnTemp, int critTemp)
        {
            var res = new PollResult { UpdatedAt = DateTime.Now, WarnTemp = warnTemp, CritTemp = critTemp };

            string exe = Smartctl.Locate(configuredSmartCtl);
            res.SmartCtlPath = exe ?? "";
            if (exe == null)
            {
                res.GlobalError = "smartctl.exe не найден. Установите Smartmontools или пропишите путь в diskinfo.json (ключ smartCtlPath).";
                res.UpdatedAt = DateTime.Now;
                res.DurationMs = 0;
                return res;
            }

            string scan = Smartctl.Run(exe, "--scan", ScanTimeoutMs);
            List<string[]> devices = Smartctl.ParseScan(scan);
            if (devices.Count == 0)
            {
                res.GlobalError = "smartctl --scan не вернул ни одного накопителя.";
                res.UpdatedAt = DateTime.Now;
                return res;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            var inv = DiskInventory.Load();
            var results = new DriveInfo[devices.Count];

            // Все диски одним заходом: длительность цикла = самому медленному диску,
            // а не сумме двух волн, что важно при интервалах в несколько секунд.
            int parallelism = Math.Min(8, devices.Count);
            Parallel.For(0, devices.Count, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, i =>
            {
                results[i] = QueryDevice(exe, devices[i][0], devices[i][1]);
                if (results[i] != null) results[i].Position = i;
            });

            sw.Stop();

            var used = new HashSet<DiskInventory.Entry>();
            foreach (DriveInfo d in results)
            {
                if (d == null) continue;
                AttachInventory(d, inv, used);
            }

            foreach (DriveInfo d in results)
            {
                if (d == null) continue;
                d.Key = MakeKey(d);
                d.ShortName = d.Model;
                d.Evaluate(warnTemp, critTemp);
            }

            var ordered = new List<DriveInfo>();
            foreach (DriveInfo d in results) if (d != null) ordered.Add(d);
            ordered.Sort(delegate(DriveInfo a, DriveInfo b)
            {
                int ia = a.DiskIndex >= 0 ? a.DiskIndex : a.Position;
                int ib = b.DiskIndex >= 0 ? b.DiskIndex : b.Position;
                return ia.CompareTo(ib);
            });

            res.Drives = ordered;
            res.DurationMs = sw.ElapsedMilliseconds;
            res.UpdatedAt = DateTime.Now;
            return res;
        }

        static void AttachInventory(DriveInfo d, List<DiskInventory.Entry> inv, HashSet<DiskInventory.Entry> used)
        {
            string norm = Smartctl.NormalizeModel(d.Model);
            DiskInventory.Entry found = null;

            if (norm.Length > 0)
            {
                foreach (DiskInventory.Entry e in inv)
                    if (!used.Contains(e) && e.NormalizedModel == norm) { found = e; break; }
            }

            if (found == null && d.Position >= 0 && d.Position < inv.Count)
            {
                foreach (DiskInventory.Entry e in inv)
                {
                    if (used.Contains(e)) continue;
                    if (e.Index == d.Position) { found = e; break; }
                }
            }

            if (found == null) return;

            used.Add(found);
            d.DiskIndex = found.Index;
            if (found.Letters.Count > 0)
                d.Letters = string.Join(" ", found.Letters.ToArray());
        }

        static string MakeKey(DriveInfo d)
        {
            if (d.Serial != null && d.Serial.Length > 0) return "s:" + d.Serial;
            string norm = Smartctl.NormalizeModel(d.Model);
            if (norm.Length > 0) return "m:" + norm;
            return "d:" + d.DevName;
        }

        static DriveInfo QueryDevice(string exe, string devName, string type)
        {
            var d = new DriveInfo { DevName = devName, Type = type };

            string args = "-j -i -A";
            if (!string.IsNullOrEmpty(type) && type != "auto") args += " -d " + type;
            args += " " + devName;

            string output = Smartctl.Run(exe, args, DeviceTimeoutMs);
            if (output == null)
            {
                d.Error = string.Format("{0}: smartctl не ответил за {1} с", devName, DeviceTimeoutMs / 1000);
                return d;
            }

            Dictionary<string, object> j = Smartctl.ParseJson(output);
            if (j == null)
            {
                d.Error = devName + ": не удалось разобрать JSON от smartctl";
                return d;
            }

            d.Online = true;

            // smartctl при отказе накопителя всё равно печатает валидный JSON,
            // но кладёт причину внутрь smartctl.messages с severity "error"
            List<string> smartErrors = new List<string>();
            Dictionary<string, object> sc = Smartctl.Obj(Smartctl.Get(j, "smartctl"));
            if (sc != null)
            {
                ArrayList msgs = Smartctl.Arr(Smartctl.Get(sc, "messages"));
                if (msgs != null)
                {
                    foreach (object msgObj in msgs)
                    {
                        Dictionary<string, object> msg = Smartctl.Obj(msgObj);
                        if (msg == null) continue;
                        if (!string.Equals(Smartctl.Str(Smartctl.Get(msg, "severity")), "error", StringComparison.OrdinalIgnoreCase))
                            continue;
                        string s = Smartctl.Str(Smartctl.Get(msg, "string"));
                        if (s.Length > 0) smartErrors.Add(s);
                    }
                }
            }

            Dictionary<string, object> dev = Smartctl.Obj(Smartctl.Get(j, "device"));
            if (dev != null)
            {
                string name = Smartctl.Str(Smartctl.Get(dev, "name"));
                if (name.Length > 0) d.DevName = name;
                string t = Smartctl.Str(Smartctl.Get(dev, "type"));
                if (t.Length > 0) d.Type = t;
            }

            d.Model = Smartctl.Str(Smartctl.Get(j, "model_name"));
            d.Serial = Smartctl.Str(Smartctl.Get(j, "serial_number"));

            Dictionary<string, object> support = Smartctl.Obj(Smartctl.Get(j, "smart_support"));
            if (support != null) d.SmartSupported = Smartctl.Flag(Smartctl.Get(support, "available"));

            Dictionary<string, object> temp = Smartctl.Obj(Smartctl.Get(j, "temperature"));
            if (temp != null) d.Temperature = Smartctl.NumOr(Smartctl.Get(temp, "current"));

            Dictionary<string, object> powerOn = Smartctl.Obj(Smartctl.Get(j, "power_on_time"));
            if (powerOn != null) d.PowerOnHours = Smartctl.Num(Smartctl.Get(powerOn, "hours"), 0);

            Dictionary<string, object> log = Smartctl.Obj(Smartctl.Get(j, "nvme_smart_health_information_log"));
            bool sawLog = log != null;
            if (log != null)
            {
                d.CriticalWarning = (int)Smartctl.Num(Smartctl.Get(log, "critical_warning"), 0);
                d.MediaErrors = Smartctl.Num(Smartctl.Get(log, "media_errors"), 0);
                d.PercentageUsed = Smartctl.Num(Smartctl.Get(log, "percentage_used"), -1);
                d.AvailableSpare = Smartctl.Num(Smartctl.Get(log, "available_spare"), -1);
                d.SpareThreshold = Smartctl.Num(Smartctl.Get(log, "available_spare_threshold"), -1);
                long poH = Smartctl.Num(Smartctl.Get(log, "power_on_hours"), 0);
                if (poH > d.PowerOnHours) d.PowerOnHours = poH;

                ArrayList sensors = Smartctl.Arr(Smartctl.Get(log, "temperature_sensors"));
                if (sensors != null && sensors.Count > 0)
                {
                    long max = long.MinValue;
                    foreach (object s in sensors)
                    {
                        long? v = Smartctl.NumOr(s);
                        if (v.HasValue && v.Value > max) max = v.Value;
                    }
                    if (max != long.MinValue) d.MaxSensorTemp = max;
                }
            }
            else
            {
                long spare = Smartctl.Num(Smartctl.Get(j, "spare_available"), -1);
                if (spare >= 0) d.AvailableSpare = spare;
            }

            Dictionary<string, object> attrs = Smartctl.Obj(Smartctl.Get(j, "ata_smart_attributes"));
            bool sawTable = false;
            if (attrs != null)
            {
                ArrayList table = Smartctl.Arr(Smartctl.Get(attrs, "table"));
                if (table != null)
                {
                    sawTable = true;
                    foreach (object rowObj in table)
                    {
                        Dictionary<string, object> row = Smartctl.Obj(rowObj);
                        if (row == null) continue;
                        long id = Smartctl.Num(Smartctl.Get(row, "id"), -1);
                        string whenFailed = Smartctl.Str(Smartctl.Get(row, "when_failed"));
                        if (whenFailed.Length > 0 && id >= 0) d.FailedAttributes[id] = whenFailed;

                        Dictionary<string, object> raw = Smartctl.Obj(Smartctl.Get(row, "raw"));
                        long rawValue = raw != null ? Smartctl.Num(Smartctl.Get(raw, "value"), 0) : 0;
                        if (id >= 0 && rawValue > 0 && IsWatched(id)) d.WatchedAttributes[id] = rawValue;
                    }
                }
            }

            // Ответ без модели и без health-данных — это не «нет данных», а отказ:
            // иначе диск молча висит в списке с прочерком и без тревоги.
            if (smartErrors.Count > 0)
            {
                d.Online = false;
                d.Error = d.DevName + ": " + smartErrors[0];
                return d;
            }
            if (!d.Temperature.HasValue && !sawTable && !sawLog)
            {
                d.Online = false;
                d.Error = d.SmartSupported
                    ? d.DevName + ": накопитель не отвечает на SMART-запросы"
                    : d.DevName + ": SMART не поддерживается или отключён, температура недоступна";
                return d;
            }

            return d;
        }

        static bool IsWatched(long id)
        {
            return id == 5 || id == 187 || id == 197 || id == 198 || id == 199;
        }
    }
}