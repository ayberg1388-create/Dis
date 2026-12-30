using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Management;
using System.Text.RegularExpressions;

namespace KdC1
{
    public class PortItem
    {
        public string Name, Title;
        public bool Usb, Bluetooth;
        public override string ToString() { return Title; }
    }

    public static class PortFinder
    {
        /// Список портов и предупреждения о драйверах кабеля.
        public static List<PortItem> Scan(List<string> warnings)
        {
            var res = new List<PortItem>();
            try
            {
                using (var q = new ManagementObjectSearcher("SELECT Name, PNPDeviceID, ConfigManagerErrorCode FROM Win32_PnPEntity"))
                    foreach (ManagementObject o in q.Get())
                    {
                        string name = o["Name"] as string ?? "", id = (o["PNPDeviceID"] as string ?? "").ToUpperInvariant();
                        int err = o["ConfigManagerErrorCode"] == null ? 0 : Convert.ToInt32(o["ConfigManagerErrorCode"]);
                        bool cable = Regex.IsMatch(id, "VID_(1A86|067B|10C4|0403)");
                        if (cable && (err != 0 || name.ToUpperInvariant().Contains("PHASED OUT") || name.Contains("PLEASE CONTACT")))
                        {
                            string what = id.Contains("VID_1A86") ? "CH340 (драйвер CH341SER)" : id.Contains("VID_067B")
                                ? "Prolific PL2303 (новый драйвер Windows не принимает старые чипы, нужен старый драйвер)"
                                : id.Contains("VID_10C4") ? "Silicon Labs CP210x" : "FTDI";
                            warnings.Add("Кабель виден, но драйвер не работает: " + what + ". См. вкладку «Помощь».");
                        }
                        var m = Regex.Match(name, @"\((COM\d+)\)");
                        if (m.Success && err == 0)
                            res.Add(new PortItem { Name = m.Groups[1].Value, Title = m.Groups[1].Value + " – " + name.Replace(m.Value, "").Trim(),
                                Usb = id.StartsWith("USB") || id.StartsWith("FTDIBUS"), Bluetooth = id.StartsWith("BTH") });
                    }
            }
            catch { /* WMI отключён - обойдёмся простым списком */ }
            foreach (string raw in SerialPort.GetPortNames())
            {
                var m = Regex.Match(raw, @"^COM\d+");
                if (m.Success && !res.Exists(p => p.Name == m.Value)) res.Add(new PortItem { Name = m.Value, Title = m.Value });
            }
            return res;
        }

        public static List<string> Candidates(List<PortItem> all)
        {
            var l = all.FindAll(p => p.Usb);
            if (l.Count == 0) l = all.FindAll(p => !p.Bluetooth);
            return l.ConvertAll(p => p.Name);
        }
    }
}
