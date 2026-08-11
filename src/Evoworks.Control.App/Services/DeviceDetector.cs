using System;
using System.Collections.Generic;
using System.Management;
using Evoworks.Control.Models;

namespace Evoworks.Control.Services
{
    public sealed class DeviceDetector
    {
        private readonly DeviceRegistry _registry = new DeviceRegistry();

        public IReadOnlyList<KeyboardDevice> Scan()
        {
            Dictionary<string, DetectedDevice> devices = new Dictionary<string, DetectedDevice>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher("SELECT PNPDeviceID, Name, Status FROM Win32_PnPEntity WHERE PNPDeviceID IS NOT NULL"))
                using (ManagementObjectCollection collection = searcher.Get())
                {
                    foreach (ManagementObject item in collection)
                    {
                        string hardwareId = Convert.ToString(item["PNPDeviceID"]);
                        string name = Convert.ToString(item["Name"]);
                        KeyboardDevice device;
                        if (!_registry.TryIdentify(name, hardwareId, out device))
                        {
                            continue;
                        }

                        device.Connection = DeviceRegistry.ClassifyConnection(name, hardwareId);
                        device.Status = Convert.ToString(item["Status"]);
                        string key = string.IsNullOrWhiteSpace(device.VendorId) ? hardwareId : device.VendorId + ":" + device.ProductId;
                        int priority = DevicePriority(hardwareId);
                        DetectedDevice existing;
                        if (!devices.TryGetValue(key, out existing) || priority > existing.Priority)
                        {
                            devices[key] = new DetectedDevice { Device = device, Priority = priority };
                        }
                    }
                }
            }
            catch (ManagementException)
            {
                // Windows can briefly reject a PnP query while a device is changing state.
                // The next scheduled scan is sufficient; no keyboard operation is retried.
            }

            List<KeyboardDevice> result = new List<KeyboardDevice>();
            foreach (DetectedDevice item in devices.Values)
            {
                result.Add(item.Device);
            }
            return result;
        }

        private static int DevicePriority(string hardwareId)
        {
            string id = hardwareId ?? string.Empty;
            if (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase) && id.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase) < 0) return 3;
            if (id.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }

        private sealed class DetectedDevice
        {
            public KeyboardDevice Device { get; set; }
            public int Priority { get; set; }
        }
    }
}
