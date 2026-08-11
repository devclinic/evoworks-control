namespace Evoworks.Control.Models
{
    public sealed class DeviceCapabilities
    {
        public bool Keymap { get; set; }
        public bool Layers { get; set; }
        public bool Macros { get; set; }
        public bool RgbMatrix { get; set; }
        public bool Battery { get; set; }
        public bool Firmware { get; set; }
    }
}
