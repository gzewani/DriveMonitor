using System;
using System.Collections.Generic;
using System.Text;

namespace DiskInfo
{
    enum Severity
    {
        Ok = 0,
        Info = 1,
        Warning = 2,
        Critical = 3
    }

    class DriveInfo
    {
        public string DevName = "";
        public string Type = "auto";
        public string Model = "";
        public string Serial = "";
        public int DiskIndex = -1;
        public int Position = -1;
        public string Letters = "";

        public bool Online;
        public string Error = "";
        public bool SmartSupported = true;

        public long? Temperature;
        public long? MaxSensorTemp;
        public long PowerOnHours;
        public long PercentageUsed = -1;
        public int CriticalWarning;
        public long MediaErrors;
        public long AvailableSpare = -1;
        public long SpareThreshold = -1;

        // id атрибута -> текст when_failed (предотказ)
        public readonly Dictionary<long, string> FailedAttributes = new Dictionary<long, string>();
        // id атрибута -> сырое значение
        public readonly Dictionary<long, long> WatchedAttributes = new Dictionary<long, long>();

        public readonly List<string> Warnings = new List<string>();
        public Severity Level = Severity.Ok;
        public string Key = "";
        public string ShortName = "";

        static readonly Dictionary<long, string> WatchNames = new Dictionary<long, string>
        {
            { 5,   "переназначенные секторы" },
            { 187, "неисправимые ошибки чтения" },
            { 197, "ожидающие секторы" },
            { 198, "ошибки оффлайн-чтения" },
            { 199, "ошибки CRC интерфейса" },
        };

        public string Label()
        {
            if (Letters.Length > 0) return Letters + " · " + Model;
            return Model.Length > 0 ? Model : DevName;
        }

        public string ShortLabel()
        {
            if (Letters.Length > 0) return Letters;
            if (ShortName.Length > 0) return ShortName;
            // у отказавшего накопителя модель не читается — показываем имя устройства
            return DevName.Length > 0 ? DevName : "?";
        }

        public void Evaluate(int warnTemp, int critTemp)
        {
            Warnings.Clear();
            Level = Severity.Ok;

            if (!Online)
            {
                // Нечитаемый SMART — это авария, а не просто предупреждение:
                // окно должно краснеть, поэтому критический уровень.
                Add(Severity.Critical, Error.Length > 0 ? Error : "SMART недоступен");
                return;
            }

            if (Temperature.HasValue)
            {
                long t = Temperature.Value;
                if (t >= critTemp)
                    Add(Severity.Critical, string.Format("{0}: температура {1} °C ≥ критического порога {2} °C", Label(), t, critTemp));
                else if (t >= warnTemp)
                    Add(Severity.Warning, string.Format("{0}: температура {1} °C ≥ порога {2} °C", Label(), t, warnTemp));
            }
            else
            {
                Add(Severity.Warning, Label() + ": температура не определена");
            }

            // Пороги применяем только к композитной температуре: у NVMe
            // локальные датчики штатно на 10-15 °C выше, и проверка по ним
            // даёт постоянную ложную тревогу. Максимум датчика уходит в DetailLine().

            if (Type == "nvme")
            {
                EvaluateNvme();
            }
            else
            {
                EvaluateAta();
            }

            if (Level == Severity.Ok && !SmartSupported)
                Add(Severity.Info, Label() + ": SMART не поддерживается накопителем");
        }

        void EvaluateNvme()
        {
            if (CriticalWarning != 0)
            {
                var bits = new List<string>();
                if ((CriticalWarning & 0x01) != 0) bits.Add("резерв пространства");
                if ((CriticalWarning & 0x02) != 0) bits.Add("температура");
                if ((CriticalWarning & 0x04) != 0) bits.Add("надёжность");
                if ((CriticalWarning & 0x08) != 0) bits.Add("режим только чтение");
                if ((CriticalWarning & 0x10) != 0) bits.Add("отказ резервного питания");
                Add(Severity.Critical, string.Format("{0}: критическое предупреждение NVMe ({1})",
                    Label(), bits.Count > 0 ? string.Join(", ", bits.ToArray()) : "0x" + CriticalWarning.ToString("X2")));
            }
            if (MediaErrors > 0)
                Add(Severity.Warning, string.Format("{0}: ошибки носителя NVMe — {1}", Label(), MediaErrors));
            if (AvailableSpare >= 0 && SpareThreshold > 0 && AvailableSpare <= SpareThreshold)
                Add(Severity.Warning, string.Format("{0}: резерв {1}% не выше порога {2}%", Label(), AvailableSpare, SpareThreshold));
            if (PercentageUsed >= 100)
                Add(Severity.Warning, string.Format("{0}: ресурс накопителя исчерпан ({1}%)", Label(), PercentageUsed));
        }

        void EvaluateAta()
        {
            foreach (KeyValuePair<long, string> kv in FailedAttributes)
                Add(Severity.Critical, string.Format("{0}: атрибут {1} — предотвращённый отказ ({2})", Label(), kv.Key, kv.Value));

            foreach (KeyValuePair<long, long> kv in WatchedAttributes)
            {
                string name;
                if (!WatchNames.TryGetValue(kv.Key, out name)) name = "атрибут " + kv.Key;
                if (kv.Key == 199)
                    Add(Severity.Info, string.Format("{0}: {1} — {2}", Label(), name, kv.Value));
                else
                    Add(Severity.Warning, string.Format("{0}: {1} — {2}", Label(), name, kv.Value));
            }
        }

        void Add(Severity s, string msg)
        {
            Warnings.Add(msg);
            if (s > Level) Level = s;
        }

        public string StatusText()
        {
            switch (Level)
            {
                case Severity.Critical: return "КРИТИЧНО";
                case Severity.Warning: return "ВНИМАНИЕ";
                case Severity.Info: return "INFORM";
                default: return "";
            }
        }

        public string DetailLine()
        {
            var sb = new StringBuilder();
            if (PowerOnHours > 0) sb.Append("наработка ").Append(FormatHours(PowerOnHours)).Append(" ч");
            if (PercentageUsed >= 0)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append("износ ").Append(PercentageUsed).Append('%');
            }
            if (AvailableSpare >= 0)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append("резерв ").Append(AvailableSpare).Append('%');
            }
            if (Temperature.HasValue && MaxSensorTemp.HasValue && MaxSensorTemp.Value > Temperature.Value)
            {
                if (sb.Length > 0) sb.Append(" · ");
                sb.Append("датчик до ").Append(MaxSensorTemp.Value).Append(" °C");
            }
            return sb.ToString();
        }

        public static string FormatHours(long hours)
        {
            if (hours < 10000) return hours.ToString();
            return (hours / 1000.0).ToString("0.0") + "k";
        }
    }
}