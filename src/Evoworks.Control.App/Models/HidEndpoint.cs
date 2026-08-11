namespace Evoworks.Control.Models
{
    public sealed class HidEndpoint
    {
        public string Path { get; set; }
        public ushort UsagePage { get; set; }
        public ushort Usage { get; set; }
        public ushort InputReportLength { get; set; }
        public ushort OutputReportLength { get; set; }
        public ushort FeatureReportLength { get; set; }

        public bool IsVendorDefined
        {
            get { return UsagePage >= 0xFF00; }
        }
    }
}
