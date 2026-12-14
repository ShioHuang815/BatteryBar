using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace BatteryBar.Tools
{
    internal static class ProbeProgram
    {
        private static int Main(string[] args)
        {
            try
            {
                int loops = 1;
                int waitMs = 0;
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--loop" && i + 1 < args.Length)
                    {
                        int.TryParse(args[i + 1], out loops);
                        i++;
                    }
                    else if (args[i] == "--wait" && i + 1 < args.Length)
                    {
                        int.TryParse(args[i + 1], out waitMs);
                        i++;
                    }
                }
                if (loops < 1) loops = 1;

                AppConfig config = AppConfig.Load();
                Log.Configure(AppConfig.LogPath);
                BatteryService service = new BatteryService(config);
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                BatterySnapshot snapshot = null;
                for (int loop = 0; loop < loops; loop++)
                {
                    snapshot = service.RefreshOnce();
                    Dictionary<string, object> root = new Dictionary<string, object>();
                    root["updatedAt"] = snapshot.UpdatedAt.HasValue ? snapshot.UpdatedAt.Value.ToString("o", CultureInfo.InvariantCulture) : null;
                    List<object> devices = new List<object>();
                    foreach (DeviceReading d in snapshot.Devices)
                    {
                        Dictionary<string, object> item = new Dictionary<string, object>();
                        item["role"] = d.Role;
                        item["present"] = d.Present;
                        item["brand"] = d.Brand ?? "";
                        item["name"] = d.Name ?? "";
                        item["percent"] = d.Percent.HasValue ? (object)d.Percent.Value : null;
                        item["state"] = d.State ?? "";
                        item["source"] = d.Source ?? "";
                        item["note"] = d.Note ?? "";
                        item["stale"] = d.Stale;
                        item["charging"] = d.Charging;
                        devices.Add(item);
                    }
                    root["devices"] = devices;
                    string json = serializer.Serialize(root);
                    Console.OutputEncoding = new UTF8Encoding(false);
                    Console.WriteLine(json);
                    if (loop < loops - 1 && waitMs > 0)
                    {
                        Thread.Sleep(waitMs);
                    }
                }
                service.Dispose();

                bool allPresent = snapshot != null && snapshot.Devices.Count == 2;
                foreach (DeviceReading d in snapshot.Devices)
                {
                    if (!d.Present || !d.Percent.HasValue)
                    {
                        allPresent = false;
                    }
                }
                return allPresent ? 0 : 5;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.ToString());
                return 1;
            }
        }
    }
}
