using System;

namespace Evoworks.Control.Models
{
    public enum ConnectionKind
    {
        Unknown,
        WiredUsb,
        WirelessReceiver,
        Bluetooth
    }

    public sealed class KeyboardDevice
    {
        public string Model { get; set; }
        public string DisplayName { get; set; }
        public string HardwareId { get; set; }
        public string VendorId { get; set; }
        public string ProductId { get; set; }
        public string Status { get; set; }
        public ConnectionKind Connection { get; set; }
        public DeviceCapabilities Capabilities { get; set; }
        public bool IsCandidate { get; set; }
        public bool IsWiredConfigurationEligible
        {
            get
            {
                return Connection == ConnectionKind.WiredUsb &&
                    string.Equals(VendorId, "36B0", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(ProductId, "300E", StringComparison.OrdinalIgnoreCase) &&
                    Capabilities != null && Capabilities.Keymap;
            }
        }

        public bool IsWirelessReceiver
        {
            get { return Connection == ConnectionKind.WirelessReceiver && string.Equals(VendorId, "36B0", StringComparison.OrdinalIgnoreCase) && string.Equals(ProductId, "3002", StringComparison.OrdinalIgnoreCase); }
        }

        public string ConnectionLabel
        {
            get
            {
                switch (Connection)
                {
                    case ConnectionKind.WiredUsb: return "Wired USB";
                    case ConnectionKind.WirelessReceiver: return "2.4 GHz receiver";
                    case ConnectionKind.Bluetooth: return "Bluetooth";
                    default: return "USB transport needs confirmation";
                }
            }
        }
    }
}
