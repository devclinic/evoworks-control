namespace Evoworks.Control.Models
{
    public sealed class AppSettings
    {
        public const string MinimizeToTray = "MinimizeToTray";
        public const string ExitApplication = "ExitApplication";

        // The installed companion defaults to the convention used by keyboard
        // companion software: closing its window leaves the lightweight tray
        // companion available. Portable copies always close normally.
        public string CloseBehavior { get; set; } = MinimizeToTray;
    }
}
