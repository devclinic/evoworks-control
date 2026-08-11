using System.Collections.Generic;

namespace Evoworks.Control.Models
{
    // The stock EVO80 VIA firmware exposes one active keyboard state rather
    // than a verified set of native on-board profile slots. Profiles therefore
    // live locally and contain an explicit, restorable snapshot of that state.
    public sealed class Profile
    {
        public string Name { get; set; }
        public string ApplicationProcess { get; set; }
        public string LightingPreset { get; set; }
        public string DeviceIdentity { get; set; }
        public int LayerCount { get; set; }
        public List<ProfileKeyBinding> Keymap { get; set; }
        public ProfileLighting Lighting { get; set; }
        public string CapturedUtc { get; set; }

        public bool HasKeyboardSnapshot
        {
            get { return Keymap != null && Keymap.Count > 0 && Lighting != null; }
        }
    }

    public sealed class ProfileKeyBinding
    {
        public byte Layer { get; set; }
        public byte Row { get; set; }
        public byte Column { get; set; }
        public ushort Keycode { get; set; }
    }

    public sealed class ProfileLighting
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
}
