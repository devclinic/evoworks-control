using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using Evoworks.Control.Models;

namespace Evoworks.Control.Services
{
    // VIA uses QMK Raw HID. This implementation intentionally uses normal HID
    // ReadFile/WriteFile I/O rather than HidD_SetOutputReport: the latter is a
    // control transfer which not every HID implementation accepts.
    public sealed class ViaProtocol
    {
        private const byte GetProtocolVersion = 0x01;
        private const byte DynamicKeymapGetKeycode = 0x04;
        private const byte DynamicKeymapSetKeycode = 0x05;
        private const byte DynamicKeymapGetLayerCount = 0x11;
        private const byte CustomMenuSetValue = 0x07;
        private const byte CustomMenuGetValue = 0x08;
        private const byte CustomMenuSave = 0x09;
        private const int ViaV3MinimumProtocolVersion = 11;

        private readonly HidDeviceEnumerator _enumerator = new HidDeviceEnumerator();
        private readonly object _commandGate = new object();
        private string _verifiedDeviceIdentity = string.Empty;
        private int _verifiedProtocolVersion;

        public bool IsVerifiedFor(KeyboardDevice device)
        {
            return device != null &&
                string.Equals(_verifiedDeviceIdentity, IdentityFor(device), StringComparison.OrdinalIgnoreCase) &&
                _verifiedProtocolVersion >= ViaV3MinimumProtocolVersion;
        }

        public void ClearVerification()
        {
            _verifiedDeviceIdentity = string.Empty;
            _verifiedProtocolVersion = 0;
        }

        public ViaHandshakeResult TryHandshake(KeyboardDevice device)
        {
            ClearVerification();
            ViaCommandResult command = Exchange(device, GetProtocolVersion);
            if (!command.IsSuccess) return ViaHandshakeResult.Failed(command.Message);
            if (command.BytesRead < 4 || command.Response[1] != GetProtocolVersion)
            {
                return ViaHandshakeResult.Failed("The wired vendor endpoint returned an unexpected response to the VIA version inquiry.");
            }

            int version = (command.Response[2] << 8) | command.Response[3];
            if (version < ViaV3MinimumProtocolVersion)
            {
                return ViaHandshakeResult.Failed("VIA protocol " + version + " responded, but the verified EVO80 definition requires VIA V3 (protocol 11 or newer).");
            }

            _verifiedDeviceIdentity = IdentityFor(device);
            _verifiedProtocolVersion = version;
            return ViaHandshakeResult.Succeeded(version, command.Endpoint);
        }

        public ViaKeycodeResult TryReadKeycode(KeyboardDevice device, byte layer, byte row, byte column)
        {
            ViaCommandResult command = ExchangeVerified(device, DynamicKeymapGetKeycode, layer, row, column);
            if (!command.IsSuccess) return ViaKeycodeResult.Failed(command.Message);
            if (command.BytesRead < 7 || command.Response[1] != DynamicKeymapGetKeycode || command.Response[2] != layer || command.Response[3] != row || command.Response[4] != column)
            {
                return ViaKeycodeResult.Failed("The keyboard returned an unexpected keymap response.");
            }
            return ViaKeycodeResult.Succeeded((ushort)((command.Response[5] << 8) | command.Response[6]));
        }

        public ViaLayerCountResult TryGetLayerCount(KeyboardDevice device)
        {
            ViaCommandResult command = ExchangeVerified(device, DynamicKeymapGetLayerCount);
            if (!command.IsSuccess) return ViaLayerCountResult.Failed(command.Message);
            if (command.BytesRead < 3 || command.Response[1] != DynamicKeymapGetLayerCount)
            {
                return ViaLayerCountResult.Failed("The keyboard returned an unexpected layer-count response.");
            }

            byte layerCount = command.Response[2];
            if (layerCount == 0 || layerCount > 16)
            {
                return ViaLayerCountResult.Failed("The keyboard returned an unsupported dynamic layer count: " + layerCount + ".");
            }

            return ViaLayerCountResult.Succeeded(layerCount);
        }

        public ViaKeymapSnapshotResult TryReadKeymap(KeyboardDevice device, byte layerCount, byte matrixRows, byte matrixColumns)
        {
            List<ProfileKeyBinding> bindings = new List<ProfileKeyBinding>();
            int commandsIssued = 0;
            for (byte layer = 0; layer < layerCount; layer++)
            {
                ViaKeymapSnapshotResult layerResult = TryReadKeymapLayer(device, layer, matrixRows, matrixColumns);
                commandsIssued += layerResult.CommandsIssued;
                if (!layerResult.IsSuccess) return ViaKeymapSnapshotResult.Failed(layerResult.Message, commandsIssued);
                bindings.AddRange(layerResult.Bindings);
            }
            return ViaKeymapSnapshotResult.Succeeded(bindings, commandsIssued);
        }

        public ViaKeymapSnapshotResult TryReadKeymapLayer(KeyboardDevice device, byte layer, byte matrixRows, byte matrixColumns)
        {
            List<ProfileKeyBinding> bindings = new List<ProfileKeyBinding>();
            int commandsIssued = 0;
            for (byte row = 0; row < matrixRows; row++)
            {
                for (byte column = 0; column < matrixColumns; column++)
                {
                    ViaKeycodeResult result = TryReadKeycode(device, layer, row, column);
                    commandsIssued++;
                    if (!result.IsSuccess)
                    {
                        return ViaKeymapSnapshotResult.Failed("Keymap read stopped at layer " + layer + ", matrix " + row + "," + column + ": " + result.Message, commandsIssued);
                    }
                    bindings.Add(new ProfileKeyBinding { Layer = layer, Row = row, Column = column, Keycode = result.Keycode });
                }
            }
            return ViaKeymapSnapshotResult.Succeeded(bindings, commandsIssued);
        }

        public ViaProfileApplyResult TryApplyProfile(KeyboardDevice device, IEnumerable<ProfileKeyBinding> bindings, ProfileLighting lighting)
        {
            if (bindings == null || lighting == null) return ViaProfileApplyResult.Failed("This local profile does not contain a complete keyboard snapshot.", 0, 0);

            int commandsIssued = 0;
            int changesApplied = 0;
            foreach (ProfileKeyBinding binding in bindings
                .GroupBy(item => string.Join(":", item.Layer, item.Row, item.Column))
                .Select(group => group.Last())
                .OrderBy(item => item.Layer)
                .ThenBy(item => item.Row)
                .ThenBy(item => item.Column))
            {
                ViaKeycodeResult current = TryReadKeycode(device, binding.Layer, binding.Row, binding.Column);
                commandsIssued++;
                if (!current.IsSuccess)
                {
                    return ViaProfileApplyResult.Failed("Profile apply stopped before matrix " + binding.Row + "," + binding.Column + ": " + current.Message, commandsIssued, changesApplied);
                }
                if (current.Keycode == binding.Keycode) continue;

                ViaCommandResult write = TryWriteKeycode(device, binding.Layer, binding.Row, binding.Column, binding.Keycode);
                commandsIssued += 2; // set acknowledgement and the required read-back
                if (!write.IsSuccess)
                {
                    return ViaProfileApplyResult.Failed("Profile apply stopped at layer " + binding.Layer + ", matrix " + binding.Row + "," + binding.Column + ": " + write.Message, commandsIssued, changesApplied);
                }
                changesApplied++;
            }

            ViaLightingWriteResult matrix = TryWriteLighting(device, true, lighting.MatrixBrightness, lighting.MatrixEffect, lighting.MatrixSpeed, lighting.MatrixHue, lighting.MatrixSaturation);
            commandsIssued += matrix.ChangesApplied ? 18 : 8;
            if (!matrix.IsSuccess) return ViaProfileApplyResult.Failed("Keymap changes were completed, but matrix lighting could not be applied: " + matrix.Message, commandsIssued, changesApplied);
            if (matrix.ChangesApplied) changesApplied++;

            ViaLightingWriteResult logo = TryWriteLighting(device, false, lighting.LogoBrightness, lighting.LogoEffect, lighting.LogoSpeed, lighting.LogoHue, lighting.LogoSaturation);
            commandsIssued += logo.ChangesApplied ? 18 : 8;
            if (!logo.IsSuccess) return ViaProfileApplyResult.Failed("Keymap and matrix lighting changes were completed, but logo lighting could not be applied: " + logo.Message, commandsIssued, changesApplied);
            if (logo.ChangesApplied) changesApplied++;

            return ViaProfileApplyResult.Succeeded(commandsIssued, changesApplied);
        }

        public ViaCommandResult TryWriteKeycode(KeyboardDevice device, byte layer, byte row, byte column, ushort keycode)
        {
            ViaCommandResult command = SendAndConfirm(device, DynamicKeymapSetKeycode, layer, row, column, (byte)(keycode >> 8), (byte)(keycode & 0xff));
            if (!command.IsSuccess) return command;

            // The set command is acknowledged by VIA, but a follow-up read makes
            // the result explicit and prevents the UI claiming a successful edit
            // if a firmware variant silently rejects the stored keycode.
            ViaKeycodeResult stored = TryReadKeycode(device, layer, row, column);
            if (!stored.IsSuccess) return ViaCommandResult.Failed("The keyboard acknowledged the keymap request, but its stored value could not be verified: " + stored.Message);
            if (stored.Keycode != keycode) return ViaCommandResult.Failed("The keyboard kept 0x" + stored.Keycode.ToString("X4") + " instead of the requested 0x" + keycode.ToString("X4") + ". No further changes were sent.");
            return command;
        }

        public ViaLightingResult TryReadLighting(KeyboardDevice device)
        {
            ViaValueResult logoBrightness = ReadCustomScalar(device, 2, 1);
            if (!logoBrightness.IsSuccess) return ViaLightingResult.Failed(logoBrightness.Message);
            ViaValueResult logoEffect = ReadCustomScalar(device, 2, 2);
            if (!logoEffect.IsSuccess) return ViaLightingResult.Failed(logoEffect.Message);
            ViaValueResult logoSpeed = ReadCustomScalar(device, 2, 3);
            if (!logoSpeed.IsSuccess) return ViaLightingResult.Failed(logoSpeed.Message);
            ViaColorResult logoColor = ReadCustomColor(device, 2, 4);
            if (!logoColor.IsSuccess) return ViaLightingResult.Failed(logoColor.Message);
            ViaValueResult matrixBrightness = ReadCustomScalar(device, 3, 1);
            if (!matrixBrightness.IsSuccess) return ViaLightingResult.Failed(matrixBrightness.Message);
            ViaValueResult matrixEffect = ReadCustomScalar(device, 3, 2);
            if (!matrixEffect.IsSuccess) return ViaLightingResult.Failed(matrixEffect.Message);
            ViaValueResult matrixSpeed = ReadCustomScalar(device, 3, 3);
            if (!matrixSpeed.IsSuccess) return ViaLightingResult.Failed(matrixSpeed.Message);
            ViaColorResult matrixColor = ReadCustomColor(device, 3, 4);
            if (!matrixColor.IsSuccess) return ViaLightingResult.Failed(matrixColor.Message);

            return ViaLightingResult.Succeeded(new ViaLightingState
            {
                LogoBrightness = logoBrightness.Value,
                LogoEffect = logoEffect.Value,
                LogoSpeed = logoSpeed.Value,
                LogoHue = logoColor.Hue,
                LogoSaturation = logoColor.Saturation,
                // The EVO80 QMK source returns RGB Matrix brightness normalized
                // to 0-255, while its vendor VIA control and hardware maximum are
                // 0-180. Decode it before it reaches the UI, otherwise reading a
                // value and applying it again would unintentionally brighten it.
                MatrixBrightness = DecodeMatrixBrightness(matrixBrightness.Value),
                MatrixEffect = matrixEffect.Value,
                MatrixSpeed = matrixSpeed.Value,
                MatrixHue = matrixColor.Hue,
                MatrixSaturation = matrixColor.Saturation
            });
        }

        public ViaLightingWriteResult TryWriteLighting(KeyboardDevice device, bool matrix, byte brightness, byte effect, byte speed, byte hue, byte saturation)
        {
            byte channel = matrix ? (byte)3 : (byte)2;
            int brightnessMaximum = matrix ? 180 : 105;
            int speedMaximum = matrix ? 255 : 4;
            int effectMaximum = matrix ? 45 : 9;
            if (brightness > brightnessMaximum || speed > speedMaximum || effect > effectMaximum)
            {
                return ViaLightingWriteResult.Failed("That lighting value is outside the verified EVO80 definition range.");
            }

            ViaLightingResult currentResult = TryReadLighting(device);
            if (!currentResult.IsSuccess) return ViaLightingWriteResult.Failed("The current lighting state could not be read, so no lighting write was sent: " + currentResult.Message);

            ViaLightingState current = currentResult.State;
            byte currentBrightness = matrix ? current.MatrixBrightness : current.LogoBrightness;
            byte currentEffect = matrix ? current.MatrixEffect : current.LogoEffect;
            byte currentSpeed = matrix ? current.MatrixSpeed : current.LogoSpeed;
            byte currentHue = matrix ? current.MatrixHue : current.LogoHue;
            byte currentSaturation = matrix ? current.MatrixSaturation : current.LogoSaturation;
            bool changed = false;

            if (currentBrightness != brightness)
            {
                ViaCommandResult result = SendAndConfirm(device, CustomMenuSetValue, channel, 1, brightness);
                if (!result.IsSuccess) return ViaLightingWriteResult.Failed(result.Message);
                changed = true;
            }
            if (currentEffect != effect)
            {
                ViaCommandResult result = SendAndConfirm(device, CustomMenuSetValue, channel, 2, effect);
                if (!result.IsSuccess) return ViaLightingWriteResult.Failed(result.Message);
                changed = true;
            }
            if (currentSpeed != speed)
            {
                ViaCommandResult result = SendAndConfirm(device, CustomMenuSetValue, channel, 3, speed);
                if (!result.IsSuccess) return ViaLightingWriteResult.Failed(result.Message);
                changed = true;
            }
            if (currentHue != hue || currentSaturation != saturation)
            {
                ViaCommandResult result = SendAndConfirm(device, CustomMenuSetValue, channel, 4, hue, saturation);
                if (!result.IsSuccess) return ViaLightingWriteResult.Failed(result.Message);
                changed = true;
            }

            if (!changed) return ViaLightingWriteResult.Succeeded(current, false, "Those " + (matrix ? "matrix" : "logo") + " lighting values are already stored on the keyboard.");

            ViaCommandResult save = SendAndConfirm(device, CustomMenuSave, channel);
            if (!save.IsSuccess) return ViaLightingWriteResult.Failed(save.Message);

            // A read-back is deliberately performed after the single save rather
            // than saving after every slider adjustment. This matches VIA's
            // custom-menu model and makes the persisted keyboard state authoritative.
            ViaLightingResult confirmedResult = TryReadLighting(device);
            if (!confirmedResult.IsSuccess) return ViaLightingWriteResult.Failed("The keyboard accepted the lighting commands, but the saved state could not be verified: " + confirmedResult.Message);

            ViaLightingState confirmed = confirmedResult.State;
            bool matches = matrix
                ? confirmed.MatrixBrightness == brightness && confirmed.MatrixEffect == effect && confirmed.MatrixSpeed == speed && confirmed.MatrixHue == hue && confirmed.MatrixSaturation == saturation
                : confirmed.LogoBrightness == brightness && confirmed.LogoEffect == effect && confirmed.LogoSpeed == speed && confirmed.LogoHue == hue && confirmed.LogoSaturation == saturation;
            if (!matches)
            {
                return ViaLightingWriteResult.Failed("The keyboard returned a different saved " + (matrix ? "matrix" : "logo") + " lighting state after the update. The controls were not changed again; use Read current lighting to inspect it.");
            }

            return ViaLightingWriteResult.Succeeded(confirmed, true, (matrix ? "Matrix" : "Logo") + " lighting applied and verified on the keyboard.");
        }

        private ViaValueResult ReadCustomScalar(KeyboardDevice device, byte channel, byte valueId)
        {
            ViaCommandResult command = ExchangeVerified(device, CustomMenuGetValue, channel, valueId);
            if (!command.IsSuccess) return ViaValueResult.Failed(command.Message);
            if (command.BytesRead < 5 || command.Response[1] != CustomMenuGetValue || command.Response[2] != channel || command.Response[3] != valueId)
            {
                return ViaValueResult.Failed("The keyboard returned an unexpected lighting value.");
            }
            return ViaValueResult.Succeeded(command.Response[4]);
        }

        private ViaColorResult ReadCustomColor(KeyboardDevice device, byte channel, byte valueId)
        {
            ViaCommandResult command = ExchangeVerified(device, CustomMenuGetValue, channel, valueId);
            if (!command.IsSuccess) return ViaColorResult.Failed(command.Message);
            if (command.BytesRead < 6 || command.Response[1] != CustomMenuGetValue || command.Response[2] != channel || command.Response[3] != valueId)
            {
                return ViaColorResult.Failed("The keyboard returned an unexpected lighting colour.");
            }
            return ViaColorResult.Succeeded(command.Response[4], command.Response[5]);
        }

        private static byte DecodeMatrixBrightness(byte wireValue)
        {
            // Firmware reports floor(value * 255 / 180). Choosing the smallest
            // hardware value that round-trips to the reported byte preserves a
            // user's current setting when it is read and then saved unchanged.
            int decoded = ((wireValue * 180) + 254) / 255;
            return (byte)Math.Min(180, decoded);
        }

        private ViaCommandResult ExchangeVerified(KeyboardDevice device, byte command, params byte[] data)
        {
            if (!IsVerifiedFor(device)) return ViaCommandResult.Failed("Verify the direct wired VIA connection before changing keyboard settings.");
            return Exchange(device, command, data);
        }

        private ViaCommandResult SendAndConfirm(KeyboardDevice device, byte command, params byte[] data)
        {
            ViaCommandResult result = ExchangeVerified(device, command, data);
            if (!result.IsSuccess) return result;
            if (result.BytesRead < data.Length + 2)
            {
                return ViaCommandResult.Failed("The keyboard acknowledged an incomplete VIA response.");
            }
            if (result.Response[1] == 0xFF)
            {
                return ViaCommandResult.Failed("The keyboard does not support this VIA command on the verified endpoint.");
            }
            if (result.Response[1] != command)
            {
                return ViaCommandResult.Failed("The keyboard returned an unexpected VIA response while applying the change.");
            }
            for (int index = 0; index < data.Length; index++)
            {
                if (result.Response[index + 2] != data[index])
                {
                    return ViaCommandResult.Failed("The keyboard did not echo the requested VIA value, so the update was not marked as successful.");
                }
            }
            return result;
        }

        private ViaCommandResult Exchange(KeyboardDevice device, byte command, params byte[] data)
        {
            if (device == null) return ViaCommandResult.Failed("No keyboard is connected.");
            if (!device.IsWiredConfigurationEligible)
            {
                return ViaCommandResult.Failed(device.IsWirelessReceiver
                    ? "The EVO80 2.4 GHz receiver does not expose a verified VIA transport. Switch the keyboard's hardware selector to USB/cable mode; the direct keyboard should appear as 36B0:300E."
                    : "Connect the EVO80 directly in USB/cable mode before using VIA controls.");
            }

            ushort vendorId;
            ushort productId;
            if (!ushort.TryParse(device.VendorId, System.Globalization.NumberStyles.HexNumber, null, out vendorId) ||
                !ushort.TryParse(device.ProductId, System.Globalization.NumberStyles.HexNumber, null, out productId))
            {
                return ViaCommandResult.Failed("Windows did not provide a usable USB identity.");
            }

            HidEndpoint endpoint = _enumerator.Find(vendorId, productId).FirstOrDefault(item =>
                item.UsagePage == 0xFF60 && item.Usage == 0x0061 && item.OutputReportLength >= 33 && item.InputReportLength >= 33);
            if (endpoint == null)
            {
                return ViaCommandResult.Failed("No 0xFF60:0x0061 Raw HID endpoint was found on the direct wired keyboard.");
            }

            lock (_commandGate)
            {
                return ViaHidTransport.Exchange(endpoint, command, data ?? new byte[0]);
            }
        }

        private static string IdentityFor(KeyboardDevice device)
        {
            if (device == null) return string.Empty;
            return string.Join("|", device.VendorId ?? string.Empty, device.ProductId ?? string.Empty, device.HardwareId ?? string.Empty);
        }
    }

    public sealed class ViaHandshakeResult
    {
        public bool IsSuccess { get; private set; }
        public string Message { get; private set; }
        public int ProtocolVersion { get; private set; }
        public HidEndpoint Endpoint { get; private set; }

        public static ViaHandshakeResult Succeeded(int version, HidEndpoint endpoint)
        {
            return new ViaHandshakeResult { IsSuccess = true, ProtocolVersion = version, Endpoint = endpoint, Message = "VIA V3 protocol " + version + " verified on the direct wired EVO80." };
        }

        public static ViaHandshakeResult Failed(string message) { return new ViaHandshakeResult { Message = message }; }
    }

    public sealed class ViaCommandResult
    {
        public bool IsSuccess { get; private set; }
        public string Message { get; private set; }
        public HidEndpoint Endpoint { get; private set; }
        public byte[] Response { get; private set; }
        public int BytesRead { get; private set; }

        public static ViaCommandResult Succeeded(HidEndpoint endpoint, byte[] response, int bytesRead)
        {
            return new ViaCommandResult { IsSuccess = true, Message = "Command completed.", Endpoint = endpoint, Response = response, BytesRead = bytesRead };
        }

        public static ViaCommandResult Failed(string message) { return new ViaCommandResult { Message = message, Response = new byte[0] }; }
    }

    public sealed class ViaKeycodeResult
    {
        public bool IsSuccess { get; private set; }
        public ushort Keycode { get; private set; }
        public string Message { get; private set; }
        public static ViaKeycodeResult Succeeded(ushort keycode) { return new ViaKeycodeResult { IsSuccess = true, Keycode = keycode, Message = "Keycode read." }; }
        public static ViaKeycodeResult Failed(string message) { return new ViaKeycodeResult { Message = message }; }
    }

    public sealed class ViaLayerCountResult
    {
        public bool IsSuccess { get; private set; }
        public byte LayerCount { get; private set; }
        public string Message { get; private set; }
        public static ViaLayerCountResult Succeeded(byte layerCount) { return new ViaLayerCountResult { IsSuccess = true, LayerCount = layerCount, Message = "Layer count read." }; }
        public static ViaLayerCountResult Failed(string message) { return new ViaLayerCountResult { Message = message }; }
    }

    public sealed class ViaKeymapSnapshotResult
    {
        public bool IsSuccess { get; private set; }
        public IList<ProfileKeyBinding> Bindings { get; private set; }
        public int CommandsIssued { get; private set; }
        public string Message { get; private set; }

        public static ViaKeymapSnapshotResult Succeeded(IList<ProfileKeyBinding> bindings, int commandsIssued)
        {
            return new ViaKeymapSnapshotResult { IsSuccess = true, Bindings = bindings, CommandsIssued = commandsIssued, Message = "Keymap read." };
        }

        public static ViaKeymapSnapshotResult Failed(string message, int commandsIssued)
        {
            return new ViaKeymapSnapshotResult { Bindings = new List<ProfileKeyBinding>(), CommandsIssued = commandsIssued, Message = message };
        }
    }

    public sealed class ViaProfileApplyResult
    {
        public bool IsSuccess { get; private set; }
        public int CommandsIssued { get; private set; }
        public int ChangesApplied { get; private set; }
        public string Message { get; private set; }

        public static ViaProfileApplyResult Succeeded(int commandsIssued, int changesApplied)
        {
            return new ViaProfileApplyResult { IsSuccess = true, CommandsIssued = commandsIssued, ChangesApplied = changesApplied, Message = changesApplied == 0 ? "This profile already matches the keyboard." : "Profile applied and verified on the keyboard." };
        }

        public static ViaProfileApplyResult Failed(string message, int commandsIssued, int changesApplied)
        {
            return new ViaProfileApplyResult { CommandsIssued = commandsIssued, ChangesApplied = changesApplied, Message = message };
        }
    }

    public sealed class ViaValueResult
    {
        public bool IsSuccess { get; private set; }
        public byte Value { get; private set; }
        public string Message { get; private set; }
        public static ViaValueResult Succeeded(byte value) { return new ViaValueResult { IsSuccess = true, Value = value }; }
        public static ViaValueResult Failed(string message) { return new ViaValueResult { Message = message }; }
    }

    public sealed class ViaColorResult
    {
        public bool IsSuccess { get; private set; }
        public byte Hue { get; private set; }
        public byte Saturation { get; private set; }
        public string Message { get; private set; }
        public static ViaColorResult Succeeded(byte hue, byte saturation) { return new ViaColorResult { IsSuccess = true, Hue = hue, Saturation = saturation }; }
        public static ViaColorResult Failed(string message) { return new ViaColorResult { Message = message }; }
    }

    public sealed class ViaLightingState
    {
        public byte LogoBrightness { get; set; }
        public byte LogoEffect { get; set; }
        public byte LogoSpeed { get; set; }
        public byte LogoHue { get; set; }
        public byte LogoSaturation { get; set; }
        public byte MatrixBrightness { get; set; }
        public byte MatrixEffect { get; set; }
        public byte MatrixSpeed { get; set; }
        public byte MatrixHue { get; set; }
        public byte MatrixSaturation { get; set; }
    }

    public sealed class ViaLightingResult
    {
        public bool IsSuccess { get; private set; }
        public ViaLightingState State { get; private set; }
        public string Message { get; private set; }
        public static ViaLightingResult Succeeded(ViaLightingState state) { return new ViaLightingResult { IsSuccess = true, State = state, Message = "Lighting state read." }; }
        public static ViaLightingResult Failed(string message) { return new ViaLightingResult { Message = message }; }
    }

    public sealed class ViaLightingWriteResult
    {
        public bool IsSuccess { get; private set; }
        public bool ChangesApplied { get; private set; }
        public ViaLightingState State { get; private set; }
        public string Message { get; private set; }

        public static ViaLightingWriteResult Succeeded(ViaLightingState state, bool changesApplied, string message)
        {
            return new ViaLightingWriteResult { IsSuccess = true, ChangesApplied = changesApplied, State = state, Message = message };
        }

        public static ViaLightingWriteResult Failed(string message)
        {
            return new ViaLightingWriteResult { Message = message };
        }
    }

    internal static class ViaHidTransport
    {
        private const uint GenericRead = 0x80000000;
        private const uint GenericWrite = 0x40000000;
        private const uint FileShareRead = 0x01;
        private const uint FileShareWrite = 0x02;
        private const uint OpenExisting = 3;
        private const uint FileFlagOverlapped = 0x40000000;
        private const int ErrorIoPending = 997;
        private const uint WaitObject0 = 0;
        private const uint WaitTimeout = 258;
        private const uint RequestTimeoutMilliseconds = 1500;

        public static ViaCommandResult Exchange(HidEndpoint endpoint, byte command, byte[] data)
        {
            try
            {
                using (SafeFileHandle handle = CreateFile(endpoint.Path, GenericRead | GenericWrite, FileShareRead | FileShareWrite, IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero))
                {
                    if (handle.IsInvalid)
                    {
                        return ViaCommandResult.Failed("Windows could not open the wired VIA endpoint: " + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                    }

                    int outputLength = Math.Max(33, (int)endpoint.OutputReportLength);
                    byte[] request = new byte[outputLength];
                    request[0] = 0; // HID report ID
                    request[1] = command;
                    if (data.Length > outputLength - 2) return ViaCommandResult.Failed("The VIA request is larger than the keyboard's report size.");
                    Buffer.BlockCopy(data, 0, request, 2, data.Length);

                    string ioError;
                    int bytesWritten;
                    if (!PerformIo(handle, request, true, out bytesWritten, out ioError)) return ViaCommandResult.Failed("Unable to send the VIA request: " + ioError);
                    if (bytesWritten != request.Length) return ViaCommandResult.Failed("Windows wrote an incomplete VIA request.");

                    byte[] response = new byte[Math.Max(33, (int)endpoint.InputReportLength)];
                    int bytesRead;
                    if (!PerformIo(handle, response, false, out bytesRead, out ioError)) return ViaCommandResult.Failed("The keyboard did not answer the VIA request: " + ioError);
                    return ViaCommandResult.Succeeded(endpoint, response, bytesRead);
                }
            }
            catch (UnauthorizedAccessException ex) { return ViaCommandResult.Failed("Windows denied access to the wired VIA endpoint: " + ex.Message); }
            catch (Exception ex) { return ViaCommandResult.Failed("HID communication error: " + ex.Message); }
        }

        private static bool PerformIo(SafeFileHandle handle, byte[] buffer, bool write, out int bytesTransferred, out string error)
        {
            bytesTransferred = 0;
            error = string.Empty;
            IntPtr eventHandle = CreateEvent(IntPtr.Zero, true, false, null);
            if (eventHandle == IntPtr.Zero || eventHandle == new IntPtr(-1))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }

            try
            {
                NativeOverlapped overlapped = new NativeOverlapped { EventHandle = eventHandle };
                uint transferred;
                bool completed = write
                    ? WriteFile(handle, buffer, (uint)buffer.Length, out transferred, ref overlapped)
                    : ReadFile(handle, buffer, (uint)buffer.Length, out transferred, ref overlapped);
                if (!completed)
                {
                    int lastError = Marshal.GetLastWin32Error();
                    if (lastError != ErrorIoPending)
                    {
                        error = new Win32Exception(lastError).Message;
                        return false;
                    }

                    uint wait = WaitForSingleObject(eventHandle, RequestTimeoutMilliseconds);
                    if (wait == WaitTimeout)
                    {
                        CancelIoEx(handle, ref overlapped);
                        WaitForSingleObject(eventHandle, 100);
                        error = "timed out after " + RequestTimeoutMilliseconds + " ms";
                        return false;
                    }
                    if (wait != WaitObject0)
                    {
                        CancelIoEx(handle, ref overlapped);
                        error = "Windows could not wait for the HID operation.";
                        return false;
                    }
                    if (!GetOverlappedResult(handle, ref overlapped, out transferred, false))
                    {
                        error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                        return false;
                    }
                }

                bytesTransferred = (int)transferred;
                return true;
            }
            finally
            {
                CloseHandle(eventHandle);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeOverlapped
        {
            public IntPtr Internal;
            public IntPtr InternalHigh;
            public uint Offset;
            public uint OffsetHigh;
            public IntPtr EventHandle;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool WriteFile(SafeFileHandle handle, byte[] buffer, uint bytesToWrite, out uint bytesWritten, ref NativeOverlapped overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ReadFile(SafeFileHandle handle, byte[] buffer, uint bytesToRead, out uint bytesRead, ref NativeOverlapped overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetOverlappedResult(SafeFileHandle handle, ref NativeOverlapped overlapped, out uint bytesTransferred, bool wait);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CancelIoEx(SafeFileHandle handle, ref NativeOverlapped overlapped);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateEvent(IntPtr attributes, bool manualReset, bool initialState, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
