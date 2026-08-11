using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Evoworks.Control.Models;

namespace Evoworks.Control.Services
{
    public sealed class DeviceRegistry
    {
        private static readonly Regex VidPidPattern = new Regex(@"VID_([0-9A-F]{4}).*PID_([0-9A-F]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public bool TryIdentify(string deviceName, string hardwareId, out KeyboardDevice device)
        {
            device = null;
            string composite = string.Concat(deviceName ?? string.Empty, " ", hardwareId ?? string.Empty);
            Match match = VidPidPattern.Match(composite);
            string vid = match.Success ? match.Groups[1].Value.ToUpperInvariant() : string.Empty;
            string pid = match.Success ? match.Groups[2].Value.ToUpperInvariant() : string.Empty;
            bool namedEvo80 = composite.IndexOf("EVO80", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              composite.IndexOf("EV080", StringComparison.OrdinalIgnoreCase) >= 0;
            bool namedEvoworks = composite.IndexOf("EVOWORKS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  composite.IndexOf("EVO75", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  composite.IndexOf("EV075", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                  namedEvo80;
            // Windows reports 36B0:3002 as "EVO80 2.4G": it is the receiver,
            // not the USB keyboard. The vendor VIA definition identifies the
            // direct wired keyboard as 36B0:300E.
            bool receiverIdentity = vid == "36B0" && pid == "3002";
            bool wiredViaIdentity = vid == "36B0" && pid == "300E";
            bool candidateIdentity = receiverIdentity || wiredViaIdentity;
            // 36B0 is the verified EVO80 vendor ID. Retaining an unknown 36B0
            // product as a detection-only candidate lets future EVOWORKS boards
            // appear immediately, but no HID configuration is attempted until a
            // matching definition is added to the registry.
            bool evoworksVendorIdentity = vid == "36B0";

            if (!namedEvoworks && !evoworksVendorIdentity)
            {
                return false;
            }

            device = new KeyboardDevice
            {
                Model = namedEvo80 || candidateIdentity ? "EVO80" : "EVOWORKS keyboard",
                DisplayName = receiverIdentity
                    ? "EVO80 2.4G receiver"
                    : (string.IsNullOrWhiteSpace(deviceName) ? (namedEvo80 ? "EVOWORKS EVO80" : "EVOWORKS keyboard candidate") : deviceName),
                HardwareId = hardwareId ?? string.Empty,
                VendorId = vid,
                ProductId = pid,
                IsCandidate = !candidateIdentity,
                Capabilities = new DeviceCapabilities
                {
                    Keymap = wiredViaIdentity,
                    Layers = wiredViaIdentity,
                    Macros = wiredViaIdentity,
                    RgbMatrix = wiredViaIdentity
                }
            };
            return true;
        }

        public static ConnectionKind ClassifyConnection(string deviceName, string hardwareId)
        {
            string name = string.Concat(deviceName ?? string.Empty, " ", hardwareId ?? string.Empty);
            Match match = VidPidPattern.Match(name);
            if (match.Success && string.Equals(match.Groups[1].Value, "36B0", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(match.Groups[2].Value, "3002", StringComparison.OrdinalIgnoreCase)) return ConnectionKind.WirelessReceiver;
                if (string.Equals(match.Groups[2].Value, "300E", StringComparison.OrdinalIgnoreCase)) return ConnectionKind.WiredUsb;
            }
            if (name.IndexOf("BTHLE", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("BTHENUM", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Bluetooth", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ConnectionKind.Bluetooth;
            }

            if (name.IndexOf("2.4", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("receiver", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("dongle", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ConnectionKind.WirelessReceiver;
            }

            // The EVO80's documented wired device is named EV080. Windows does not
            // always expose an upstream USB parent for a generic HID collection.
            if (name.IndexOf("EV080", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("EVO80", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("USB\\", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return ConnectionKind.WiredUsb;
            }

            return ConnectionKind.Unknown;
        }
    }
}
