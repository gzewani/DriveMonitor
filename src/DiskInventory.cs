using System;
using System.Collections.Generic;
using System.Management;
using System.Text.RegularExpressions;

namespace DiskInfo
{
    // Сопоставление накопителей с буквами томов через WMI.
    // Три дешёвых запроса вместо ассоциативного на каждый диск.
    static class DiskInventory
    {
        public class Entry
        {
            public int Index = -1;
            public string Model = "";
            public string NormalizedModel = "";
            public readonly List<string> Letters = new List<string>();
        }

        static readonly Regex DeviceId = new Regex(@"DeviceID=""([^""]+)""", RegexOptions.Compiled);

        public static List<Entry> Load()
        {
            var entries = new List<Entry>();
            var lettersByPartition = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var partitionToDisk = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT Index,Model,SerialNumber FROM Win32_DiskDrive"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        var e = new Entry();
                        object idx = mo.Properties["Index"] == null ? null : mo.Properties["Index"].Value;
                        if (idx != null) e.Index = (int)Smartctl.Num(idx, -1);
                        e.Model = Smartctl.Str(mo.Properties["Model"] == null ? null : mo.Properties["Model"].Value);
                        e.NormalizedModel = Smartctl.NormalizeModel(e.Model);
                        entries.Add(e);
                    }
                }
            }
            catch { return entries; }

            try
            {
                using (var s = new ManagementObjectSearcher(
                    "SELECT DeviceID,DiskIndex FROM Win32_DiskPartition"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string pid = Smartctl.Str(mo.Properties["DeviceID"] == null ? null : mo.Properties["DeviceID"].Value);
                        object di = mo.Properties["DiskIndex"] == null ? null : mo.Properties["DiskIndex"].Value;
                        if (pid.Length > 0 && di != null)
                            partitionToDisk[pid] = (int)Smartctl.Num(di, -1);
                    }
                }
            }
            catch { }

            try
            {
                using (var s = new ManagementObjectSearcher("SELECT * FROM Win32_LogicalDiskToPartition"))
                {
                    foreach (ManagementObject mo in s.Get())
                    {
                        string ante = ReferenceId(mo.Properties["Antecedent"]);
                        string dep = ReferenceId(mo.Properties["Dependent"]);
                        if (ante.Length > 0 && dep.Length > 0)
                            lettersByPartition[ante] = dep;
                    }
                }
            }
            catch { }

            foreach (KeyValuePair<string, string> kv in lettersByPartition)
            {
                int diskIndex;
                if (!partitionToDisk.TryGetValue(kv.Key, out diskIndex)) continue;
                foreach (Entry e in entries)
                {
                    if (e.Index == diskIndex && !e.Letters.Contains(kv.Value))
                        e.Letters.Add(kv.Value);
                }
            }

            foreach (Entry e in entries) e.Letters.Sort();
            entries.Sort(delegate(Entry a, Entry b) { return a.Index.CompareTo(b.Index); });
            return entries;
        }

        static string ReferenceId(object propertyValue)
        {
            if (propertyValue == null) return "";
            Match m = DeviceId.Match(propertyValue.ToString());
            return m.Success ? m.Groups[1].Value : "";
        }
    }
}