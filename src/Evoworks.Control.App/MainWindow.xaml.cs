using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Threading.Tasks;
using Evoworks.Control.Models;
using Evoworks.Control.Services;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Evoworks.Control
{
    public partial class MainWindow : Window
    {
        private readonly DeviceDetector _detector = new DeviceDetector();
        private readonly ProfileStore _profileStore = new ProfileStore();
        private readonly AppSettingsStore _settingsStore = new AppSettingsStore();
        private readonly ProfileService _profileService = new ProfileService();
        private readonly ViaProtocol _viaProtocol = new ViaProtocol();
        private readonly DispatcherTimer _deviceTimer = new DispatcherTimer();
        private readonly DispatcherTimer _deviceChangeDebounceTimer = new DispatcherTimer();
        private readonly DispatcherTimer _automationTimer = new DispatcherTimer();
        private readonly bool _isInstalled = File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "installed.flag"));
        private IList<Profile> _profiles;
        private AppSettings _settings;
        private KeyboardDevice _currentDevice;
        private string _lastDeviceFingerprint = string.Empty;
        private Forms.NotifyIcon _trayIcon;
        private bool _exitRequested;
        private KeyPosition _selectedKey;
        private Button _selectedKeyButton;
        private bool _lightingStateLoaded;
        private bool _isLightingLoading;
        private bool _isKeymapLoading;
        private bool _isDeviceScanning;
        private bool _isVerifying;
        private bool _suppressLayerChange;
        private bool _isProfileOperation;
        private bool _isAutomationApplying;
        private bool _companionInitialized;
        private byte _layerCount = 4;
        private Profile _lastAutomaticallyAppliedProfile;
        private HwndSource _windowSource;
        private int _hidRequests;
        private int _keyboardChanges;
        private DateTime _lastAutoVerificationAttemptUtc = DateTime.MinValue;
        private bool _isLoadingSettings;
        private bool _isRefreshingLogList;

        public MainWindow()
        {
            InitializeComponent();
            _settings = _settingsStore.Load();
            _profiles = _profileStore.Load();
            ProfileSelector.ItemsSource = _profiles;
            ProfileSelector.SelectedIndex = 0;
            LayerSelector.SelectedIndex = 0;
            BuildKeymapVisual();
            ConfigureKeyActions();
            ConfigureLightingEffects();
            InitializeSettingsUi();
            InitializeTrayIcon();

            _deviceTimer.Interval = TimeSpan.FromSeconds(12);
            _deviceTimer.Tick += async delegate { await RunSafelyAsync("Scheduled device scan", delegate { return ScanDevicesAsync(false); }); };
            _deviceChangeDebounceTimer.Interval = TimeSpan.FromMilliseconds(650);
            _deviceChangeDebounceTimer.Tick += DeviceChangeDebounceTimer_Tick;
            _automationTimer.Interval = TimeSpan.FromSeconds(2);
            _automationTimer.Tick += AutomationTimer_Tick;
            SourceInitialized += MainWindow_SourceInitialized;
            Loaded += async delegate { await RunSafelyAsync("Companion initialization", InitializeCompanionAsync); };
            Closing += MainWindow_Closing;
            StateChanged += MainWindow_StateChanged;
            Closed += delegate
            {
                AppLog.Info("Main window closed.");
                _deviceTimer.Stop();
                _deviceChangeDebounceTimer.Stop();
                _automationTimer.Stop();
                if (_windowSource != null) _windowSource.RemoveHook(WindowMessageHook);
                DisposeTrayIcon();
                if (_exitRequested && !Application.Current.Dispatcher.HasShutdownStarted)
                {
                    Application.Current.Shutdown();
                }
            };
        }

        // Called by App when the installed copy is started by Windows. Ensuring
        // the handle gives the hidden companion a message target for device
        // arrival/removal notifications without briefly showing a window.
        public void StartInTray()
        {
            if (!_isInstalled)
            {
                Show();
                return;
            }

            ShowInTaskbar = false;
            new WindowInteropHelper(this).EnsureHandle();
            _ = RunSafelyAsync("Tray companion initialization", InitializeCompanionAsync);
        }

        public void ShowFromExternalActivation()
        {
            if (!IsVisible)
            {
                ShowFromTray();
                return;
            }

            ShowInTaskbar = true;
            WindowState = WindowState.Normal;
            Activate();
        }

        private async Task InitializeCompanionAsync()
        {
            if (_companionInitialized) return;
            _companionInitialized = true;
            await ScanDevicesAsync(true);
            HighlightNavigation("Home");
            _deviceTimer.Start();
        }

        private async Task RunSafelyAsync(string operation, Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception exception)
            {
                AppLog.Error(operation, exception);
                ReportRecoverableError();
            }
        }

        private void MainWindow_SourceInitialized(object sender, EventArgs e)
        {
            _windowSource = PresentationSource.FromVisual(this) as HwndSource;
            if (_windowSource != null) _windowSource.AddHook(WindowMessageHook);
        }

        private IntPtr WindowMessageHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WmDeviceChange = 0x0219;
            const int DbtDevNodesChanged = 0x0007;
            const int DbtDeviceArrival = 0x8000;
            const int DbtDeviceRemoveComplete = 0x8004;
            if (message == WmDeviceChange)
            {
                int eventCode = wParam.ToInt32();
                if (eventCode == DbtDevNodesChanged || eventCode == DbtDeviceArrival || eventCode == DbtDeviceRemoveComplete)
                {
                    // Windows can raise the arrival message before all HID collections
                    // are ready. Delay a single lightweight PnP scan rather than
                    // opening a keyboard endpoint from the WindowProc callback.
                    _deviceChangeDebounceTimer.Stop();
                    _deviceChangeDebounceTimer.Start();
                }
            }
            return IntPtr.Zero;
        }

        private async void DeviceChangeDebounceTimer_Tick(object sender, EventArgs e)
        {
            _deviceChangeDebounceTimer.Stop();
            await RunSafelyAsync("Device arrival scan", delegate { return ScanDevicesAsync(true); });
        }

        private async Task ScanDevicesAsync(bool force)
        {
            if (_isDeviceScanning) return;
            _isDeviceScanning = true;
            IReadOnlyList<KeyboardDevice> found;
            try
            {
                found = await Task.Run(() => _detector.Scan());
            }
            catch (Exception exception)
            {
                AppLog.Error("Windows device discovery failed", exception);
                ReportRecoverableError();
                return;
            }
            finally
            {
                _isDeviceScanning = false;
            }

            KeyboardDevice detected = found.OrderByDescending(item => item.IsWiredConfigurationEligible).FirstOrDefault();
            string fingerprint = detected == null ? "none" : string.Join("|", detected.Model, detected.Connection, detected.HardwareId, detected.DisplayName);
            bool deviceChanged = !string.Equals(fingerprint, _lastDeviceFingerprint, StringComparison.Ordinal);
            if (!force && !deviceChanged && !ShouldAutomaticallyVerify())
            {
                return;
            }

            if (deviceChanged)
            {
                _viaProtocol.ClearVerification();
                _selectedKey = null;
                ClearSelectedKeyVisual();
                _lightingStateLoaded = false;
                _lastAutomaticallyAppliedProfile = null;
            }
            _lastDeviceFingerprint = fingerprint;
            _currentDevice = detected;
            UpdateDeviceUi();
            RefreshProfileUi();

            if (ShouldAutomaticallyVerify())
            {
                _lastAutoVerificationAttemptUtc = DateTime.UtcNow;
                _ = RunSafelyAsync("Automatic wired VIA verification", delegate { return VerifyCurrentDeviceAsync(true); });
            }
        }

        private bool ShouldAutomaticallyVerify()
        {
            return _currentDevice != null &&
                _currentDevice.IsWiredConfigurationEligible &&
                !_viaProtocol.IsVerifiedFor(_currentDevice) &&
                !_isVerifying &&
                DateTime.UtcNow - _lastAutoVerificationAttemptUtc >= TimeSpan.FromSeconds(8);
        }

        private void UpdateDeviceUi()
        {
            bool verified = _viaProtocol.IsVerifiedFor(_currentDevice);
            SetConfigurationControls(verified);
            if (_currentDevice == null)
            {
                HomeConnection.Text = "LOOKING FOR AN EVOWORKS KEYBOARD";
                HomeDeviceName.Text = "No keyboard connected";
                HomeDeviceDetail.Text = "Plug in your EVO80 by USB, receiver, or Bluetooth to begin.";
                TransportText.Text = "Waiting";
                ConnectionDot.Background = new SolidColorBrush(Color.FromRgb(100, 116, 139));
                DeviceHeading.Text = "No supported keyboard detected";
                DeviceDescription.Text = "Device changes are detected immediately, with a lightweight fallback scan while the app is open.";
                DeviceStatus.Text = "OFFLINE";
                DeviceIdentity.Text = "Waiting for PnP discovery";
                DeviceRawIdentity.Text = "Hardware IDs remain local to this PC.";
                PermissionsText.Text = "Discovery and local profiles";
                HomeBatteryText.Text = "Battery status appears when a supported keyboard connection exposes it.";
                BatteryDetailText.Text = "Battery status: no supported EVOWORKS keyboard is connected.";
                ConfigurationText.Text = "Connect the EVO80 directly in USB/cable mode to verify VIA.";
                ConfigurationHint.Text = "No HID endpoint has been opened and no keyboard setting has been changed.";
                VerifyButton.IsEnabled = false;
                VerifyButton.Visibility = Visibility.Collapsed;
                KeymapAvailability.Text = "Connect the EVO80 directly in USB/cable mode to unlock keymap controls.";
                LightingAvailability.Text = "Connect the EVO80 directly in USB/cable mode to unlock direct lighting controls.";
                UpdateDiagnostics();
                return;
            }

            string identity = string.IsNullOrEmpty(_currentDevice.VendorId) ? "Name-based model match" : "VID " + _currentDevice.VendorId + "  /  PID " + _currentDevice.ProductId;
            HomeConnection.Text = "EVOWORKS KEYBOARD DETECTED";
            HomeDeviceName.Text = _currentDevice.Model;
            HomeDeviceDetail.Text = _currentDevice.ConnectionLabel + " · " + (_currentDevice.IsWirelessReceiver ? "receiver detected" : "model identified by Windows");
            TransportText.Text = _currentDevice.ConnectionLabel;
            ConnectionDot.Background = new SolidColorBrush(Color.FromRgb(64, 232, 176));
            DeviceHeading.Text = _currentDevice.Model + " is connected";
            DeviceDescription.Text = _currentDevice.DisplayName + " · " + _currentDevice.ConnectionLabel;
            DeviceStatus.Text = "ONLINE";
            DeviceIdentity.Text = identity;
            DeviceRawIdentity.Text = _currentDevice.HardwareId;
            string batteryStatus = BatteryStatusFor(_currentDevice);
            HomeBatteryText.Text = batteryStatus;
            BatteryDetailText.Text = "Battery: " + batteryStatus;

            if (_currentDevice.IsWiredConfigurationEligible)
            {
                PermissionsText.Text = verified ? "Keymap and lighting ready" : "Checking direct VIA transport";
                ConfigurationText.Text = verified ? "Direct wired VIA configuration is ready." : "Direct wired EVO80 detected; checking VIA automatically.";
                ConfigurationHint.Text = verified
                    ? "The vendor VIA V3 definition is active. Keymap and lighting changes are written only when you explicitly apply them."
                    : "The app uses one read-only VIA version request on the 0xFF60:0x0061 endpoint. No keyboard setting is changed during this check.";
                VerifyButton.IsEnabled = !verified;
                VerifyButton.Visibility = verified ? Visibility.Collapsed : Visibility.Visible;
                VerifyButton.Content = "Retry VIA check";
                KeymapAvailability.Text = verified
                    ? "Choose a key to read and assign its VIA keycode."
                    : "Verify wired VIA to unlock the keymap editor.";
                LightingAvailability.Text = verified
                    ? "Direct logo and matrix controls are available from the verified vendor definition."
                    : "Verify wired VIA to unlock direct RGB controls.";
            }
            else if (_currentDevice.IsWirelessReceiver)
            {
                PermissionsText.Text = "Receiver detected — local profiles only";
                ConfigurationText.Text = "EVO80 2.4 GHz receiver detected.";
                ConfigurationHint.Text = "This receiver is VID 36B0 / PID 3002 and does not forward the verified VIA transport. Switch the keyboard hardware selector to USB/cable mode; the direct keyboard should appear as VID 36B0 / PID 300E.";
                VerifyButton.IsEnabled = false;
                VerifyButton.Visibility = Visibility.Collapsed;
                KeymapAvailability.Text = "The 2.4 GHz receiver is connected. Switch the keyboard to USB/cable mode to edit its keymap.";
                LightingAvailability.Text = "The 2.4 GHz receiver is connected. Switch the keyboard to USB/cable mode for direct RGB control.";
            }
            else
            {
                PermissionsText.Text = "Connection-aware tools only";
                ConfigurationText.Text = _currentDevice.ConnectionLabel + " detected — configuration remains protected.";
                ConfigurationHint.Text = "The stock EVO80 definition has only been verified for a direct USB/cable connection.";
                VerifyButton.IsEnabled = false;
                VerifyButton.Visibility = Visibility.Collapsed;
                KeymapAvailability.Text = "Configuration is intentionally unavailable on " + _currentDevice.ConnectionLabel + ".";
                LightingAvailability.Text = "Direct lighting is intentionally unavailable on " + _currentDevice.ConnectionLabel + ".";
            }
            UpdateDiagnostics();
        }

        private static string BatteryStatusFor(KeyboardDevice device)
        {
            if (device == null) return "Not available.";
            if (device.Connection == ConnectionKind.WiredUsb)
            {
                return "USB power connected. The stock firmware does not expose charging or battery telemetry to Windows.";
            }
            if (device.Connection == ConnectionKind.WirelessReceiver)
            {
                return "Hardware-only indicator: FN + D lights the Esc key. The 2.4 GHz receiver does not expose a numeric battery report.";
            }
            if (device.Connection == ConnectionKind.Bluetooth)
            {
                return "No Bluetooth battery report is exposed by this keyboard to Windows.";
            }
            return "This connection has not exposed a battery report.";
        }

        private void SetConfigurationControls(bool enabled)
        {
            if (KeymapVisual == null) return;
            bool keymapEnabled = enabled && !_isKeymapLoading;
            KeymapVisual.IsEnabled = keymapEnabled;
            KeymapVisual.Opacity = enabled ? 1.0 : 0.5;
            LayerSelector.IsEnabled = keymapEnabled;
            KeyActionSelector.IsEnabled = keymapEnabled;
            CustomKeycodeText.IsEnabled = keymapEnabled;
            ApplyKeyButton.IsEnabled = keymapEnabled && _selectedKey != null;
            ReloadLayerButton.IsEnabled = keymapEnabled;
            LightingControls.IsEnabled = enabled;
            LightingControls.Opacity = enabled ? 1.0 : 0.5;
            SyncLightingButton.IsEnabled = enabled && !_isLightingLoading;
            ApplyMatrixLightingButton.IsEnabled = enabled && !_isLightingLoading;
            ApplyLogoLightingButton.IsEnabled = enabled && !_isLightingLoading;
        }

        private void UpdateDiagnostics()
        {
            StringBuilder details = new StringBuilder();
            details.AppendLine("EVOWORKS Control 0.1.0-beta.3");
            details.AppendLine("Discovery: Windows PnP metadata");
            details.AppendLine("Discovery updates: WM_DEVICECHANGE plus a 12-second fallback scan");
            details.AppendLine("Wired VIA check: automatic, read-only, and configuration-gated");
            details.AppendLine("HID commands issued: " + _hidRequests);
            details.AppendLine("Firmware operations: 0");
            details.AppendLine("Keyboard changes: " + _keyboardChanges);
            details.AppendLine("Definition: EVO80_0924.json (vendor VIA V3)");
            details.AppendLine("Profiles: local snapshots; apply only on explicit request or enabled app automation");
            details.AppendLine("Close behaviour: " + (_isInstalled ? (_settings.CloseBehavior == AppSettings.MinimizeToTray ? "minimize to tray" : "close application") : "portable copies close normally"));
            details.AppendLine("Local recovery logs: " + AppLog.LogDirectory);
            if (_currentDevice == null)
            {
                details.AppendLine("Device: none detected");
            }
            else
            {
                details.AppendLine("Model: " + _currentDevice.Model);
                details.AppendLine("Transport: " + _currentDevice.ConnectionLabel);
                details.AppendLine("Battery: " + BatteryStatusFor(_currentDevice));
                details.AppendLine("Device status: " + _currentDevice.Status);
                details.AppendLine("Identity: " + (string.IsNullOrEmpty(_currentDevice.VendorId) ? "name match" : _currentDevice.VendorId + ":" + _currentDevice.ProductId));
                details.AppendLine("VIA status: " + (_viaProtocol.IsVerifiedFor(_currentDevice) ? "V3 verified, direct wired" : (_currentDevice.IsWiredConfigurationEligible ? "wired verification pending" : "not available on this transport")));
                if (_currentDevice.IsWirelessReceiver)
                {
                    details.AppendLine("Receiver note: 36B0:3002 is EVO80 2.4G; configuration is safely gated.");
                }
            }
            DiagnosticsText.Text = details.ToString();
        }

        private void Navigate_Click(object sender, RoutedEventArgs e)
        {
            string target = Convert.ToString(((Button)sender).Tag);
            ShowPagePanel(target);
            PageTitle.Text = target;
            PageSubtitle.Text = SubtitleFor(target);
            HighlightNavigation(target);
            if (target == "Diagnostics") UpdateDiagnostics();
            if (target == "Keymap" && _viaProtocol.IsVerifiedFor(_currentDevice)) _ = RunSafelyAsync("Load selected keymap layer", LoadSelectedLayerAsync);
            if (target == "Lighting" && _viaProtocol.IsVerifiedFor(_currentDevice)) _ = RunSafelyAsync("Load current lighting", delegate { return LoadLightingStateAsync(); });
            if (target == "Profiles") RefreshProfileUi();
            if (target == "Settings") RefreshSettingsPage();
        }

        private void ShowPagePanel(string target)
        {
            StackPanel selected = target == "Home" ? HomePanel :
                target == "Devices" ? DevicesPanel :
                target == "Keymap" ? KeymapPanel :
                target == "Lighting" ? LightingPanel :
                target == "Profiles" ? ProfilesPanel :
                target == "Diagnostics" ? DiagnosticsPanel : SettingsPanel;
            StackPanel[] panels = { HomePanel, DevicesPanel, KeymapPanel, LightingPanel, ProfilesPanel, DiagnosticsPanel, SettingsPanel };
            foreach (StackPanel panel in panels)
            {
                panel.Visibility = panel == selected ? Visibility.Visible : Visibility.Collapsed;
            }

            selected.Opacity = 0;
            TranslateTransform translate = new TranslateTransform(0, 8);
            selected.RenderTransform = translate;
            selected.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(180)));
        }

        private void HighlightNavigation(string target)
        {
            Button[] navigation = { HomeNav, DevicesNav, KeymapNav, LightingNav, ProfilesNav, DiagnosticsNav, SettingsNav };
            foreach (Button button in navigation)
            {
                bool active = string.Equals(Convert.ToString(button.Tag), target, StringComparison.OrdinalIgnoreCase);
                button.Background = active ? new SolidColorBrush(Color.FromArgb(40, 64, 232, 176)) : Brushes.Transparent;
                button.Foreground = active ? new SolidColorBrush(Color.FromRgb(64, 232, 176)) : (Brush)Application.Current.Resources["TextBrush"];
                button.ApplyTemplate();
                Border activeMark = button.Template.FindName("ActiveMark", button) as Border;
                if (activeMark != null)
                {
                    activeMark.Background = active ? new SolidColorBrush(Color.FromRgb(64, 232, 176)) : Brushes.Transparent;
                }
            }
        }

        private static string SubtitleFor(string target)
        {
            switch (target)
            {
                case "Devices": return "Connection details and the controls available for this keyboard.";
                case "Keymap": return "Read and change keys through a verified wired VIA connection.";
                case "Lighting": return "Direct RGB controls from the EVO80 vendor definition.";
                case "Profiles": return "Capture, apply, and optionally automate your keyboard snapshots.";
                case "Diagnostics": return "Transparent runtime state for every companion decision.";
                case "Settings": return "Companion behaviour, recovery, and local diagnostics.";
                default: return "Your EVOWORKS keyboard, at a glance.";
            }
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            SetRefreshBusy(true);
            try
            {
                await ScanDevicesAsync(true);
            }
            finally
            {
                SetRefreshBusy(false);
            }
        }

        private void SetRefreshBusy(bool busy)
        {
            RefreshDevicesButton.IsEnabled = !busy;
            RefreshDevicesLabel.Text = busy ? "Refreshing..." : "Refresh devices";
            RotateTransform transform = RefreshDevicesGlyph.RenderTransform as RotateTransform;
            if (transform == null)
            {
                transform = new RotateTransform();
                RefreshDevicesGlyph.RenderTransform = transform;
            }
            if (busy)
            {
                transform.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(700)) { RepeatBehavior = RepeatBehavior.Forever });
            }
            else
            {
                transform.BeginAnimation(RotateTransform.AngleProperty, null);
                transform.Angle = 0;
            }
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            if (_isInstalled) HideToTray();
            else WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            if (ShouldMinimizeToTrayOnClose())
            {
                HideToTray();
                AppLog.Info("Close button minimized the companion to the tray.");
                return;
            }

            RequestExit();
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (_isInstalled && WindowState == WindowState.Minimized)
            {
                HideToTray();
            }
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            // The installer creates this short-lived marker immediately before
            // replacing the executable. It lets a hidden-to-tray instance exit
            // cleanly so an in-place update never leaves the old binary locked.
            bool updateInProgress = File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update.pending"));
            if (ShouldMinimizeToTrayOnClose() && !_exitRequested && !updateInProgress)
            {
                e.Cancel = true;
                HideToTray();
                AppLog.Info("Window-close request minimized the companion to the tray.");
                return;
            }

            // With explicit WPF shutdown ownership, every allowed window close
            // must be recorded as an intentional process exit. This also makes
            // an installer update reliably release a hidden tray instance.
            _exitRequested = true;
        }

        private void InitializeTrayIcon()
        {
            if (!_isInstalled) return;
            try
            {
                Drawing.Icon icon = Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                _trayIcon = new Forms.NotifyIcon
                {
                    Icon = icon == null ? Drawing.SystemIcons.Application : (Drawing.Icon)icon.Clone(),
                    Text = "EVOWORKS Control",
                    Visible = true
                };
                if (icon != null) icon.Dispose();
                Forms.ContextMenuStrip menu = new Forms.ContextMenuStrip
                {
                    Renderer = new EvoworksTrayRenderer(),
                    BackColor = Drawing.Color.FromArgb(17, 23, 32),
                    ForeColor = Drawing.Color.FromArgb(243, 247, 252),
                    ShowImageMargin = false,
                    ShowCheckMargin = false,
                    Font = Drawing.SystemFonts.MessageBoxFont
                };
                menu.Items.Add("Open EVOWORKS Control", null, delegate { Dispatcher.BeginInvoke(new Action(ShowFromTray)); });
                menu.Items.Add("Refresh devices", null, delegate { Dispatcher.BeginInvoke(new Action(delegate { _ = RunSafelyAsync("Tray device refresh", delegate { return ScanDevicesAsync(true); }); })); });
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("Exit", null, delegate { Dispatcher.BeginInvoke(new Action(RequestExit)); });
                _trayIcon.ContextMenuStrip = menu;
                _trayIcon.DoubleClick += delegate { Dispatcher.BeginInvoke(new Action(ShowFromTray)); };
            }
            catch
            {
                // A tray icon is optional; failure must never prevent a lightweight portable app from starting.
                AppLog.Info("The optional tray icon could not be created.");
                DisposeTrayIcon();
            }
        }

        private void HideToTray()
        {
            if (!_isInstalled) return;
            if (_trayIcon != null) _trayIcon.Visible = true;
            ShowInTaskbar = false;
            Hide();
        }

        private void ShowFromTray()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        private void RequestExit()
        {
            _exitRequested = true;
            AppLog.Info("Explicit application exit requested.");
            Application.Current.Shutdown();
        }

        private bool ShouldMinimizeToTrayOnClose()
        {
            return _isInstalled && _settings != null && string.Equals(_settings.CloseBehavior, AppSettings.MinimizeToTray, StringComparison.Ordinal);
        }

        private void DisposeTrayIcon()
        {
            if (_trayIcon == null) return;
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        private void InitializeSettingsUi()
        {
            _isLoadingSettings = true;
            try
            {
                bool minimizeToTray = string.Equals(_settings.CloseBehavior, AppSettings.MinimizeToTray, StringComparison.Ordinal);
                CloseToTrayOption.IsChecked = minimizeToTray;
                CloseApplicationOption.IsChecked = !minimizeToTray;
                CloseBehaviorOptions.IsEnabled = _isInstalled;
                CloseBehaviorHint.Text = _isInstalled
                    ? "This preference applies immediately. The tray menu's Exit command always closes the app."
                    : "Portable copies always close normally and do not keep a tray companion. Install the app to enable this choice.";
                ReliabilityStatusText.Text = _isInstalled
                    ? "Installed companion: local crash recovery and tray monitoring are active."
                    : "Portable copy: local crash recovery is active; no startup or tray process is created.";
                RefreshLogViewer();
            }
            finally
            {
                _isLoadingSettings = false;
            }
        }

        private void RefreshSettingsPage()
        {
            InitializeSettingsUi();
        }

        private void CloseBehavior_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingSettings || !_isInstalled || _settings == null) return;
            _settings.CloseBehavior = CloseToTrayOption.IsChecked == true
                ? AppSettings.MinimizeToTray
                : AppSettings.ExitApplication;

            try
            {
                _settingsStore.Save(_settings);
                CloseBehaviorHint.Text = _settings.CloseBehavior == AppSettings.MinimizeToTray
                    ? "Saved. Closing the window now minimizes EVOWORKS Control to the tray. Use tray > Exit to fully close it."
                    : "Saved. Closing the window now exits EVOWORKS Control.";
                AppLog.Info("Close behaviour changed to " + _settings.CloseBehavior + ".");
            }
            catch (Exception exception)
            {
                AppLog.Error("Unable to save close behaviour", exception);
                CloseBehaviorHint.Text = "The preference could not be saved. The current session keeps its existing behaviour.";
            }
        }

        private void RefreshLogs_Click(object sender, RoutedEventArgs e)
        {
            RefreshLogViewer();
        }

        private void RefreshLogViewer()
        {
            if (LogSelector == null || LogContentsText == null) return;
            string previous = LogSelector.SelectedItem as string;
            _isRefreshingLogList = true;
            try
            {
                IList<string> files = AppLog.GetLogFiles();
                LogSelector.ItemsSource = files;
                if (files.Count == 0)
                {
                    LogContentsText.Text = "No local logs have been created yet.";
                    LogStatusText.Text = "Logs are written only for startup, shutdown, recoverable errors, and unexpected failures.";
                    return;
                }

                LogSelector.SelectedItem = files.Contains(previous) ? previous : files[0];
                ShowSelectedLog();
                LogStatusText.Text = files.Count + " local log" + (files.Count == 1 ? " is" : "s are") + " available. The most recent is selected.";
            }
            finally
            {
                _isRefreshingLogList = false;
            }
        }

        private void LogSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isRefreshingLogList) ShowSelectedLog();
        }

        private void ShowSelectedLog()
        {
            if (LogSelector == null || LogContentsText == null) return;
            LogContentsText.Text = AppLog.Read(LogSelector.SelectedItem as string);
        }

        private void CopyLog_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(LogContentsText.Text ?? string.Empty);
                LogStatusText.Text = "Selected log copied to the clipboard.";
            }
            catch (Exception exception)
            {
                AppLog.Error("Unable to copy diagnostic log", exception);
                LogStatusText.Text = "The selected log could not be copied. It remains available locally.";
            }
        }

        private void OpenLogs_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(AppLog.LogDirectory);
                Process.Start("explorer.exe", AppLog.LogDirectory);
            }
            catch (Exception exception)
            {
                AppLog.Error("Unable to open the diagnostic log folder", exception);
                LogStatusText.Text = "The folder could not be opened. Your logs remain at " + AppLog.LogDirectory;
            }
        }

        private void ClearLogs_Click(object sender, RoutedEventArgs e)
        {
            if (!ShowKeyboardConfirmation(
                "LOCAL DIAGNOSTICS",
                "Clear log history?",
                "Remove previous diagnostic logs",
                "The current session log is kept so that any issue in this session can still be diagnosed. No keyboard settings or profiles are changed.",
                "Clear history"))
            {
                return;
            }

            try
            {
                AppLog.ClearHistoricalLogs();
                RefreshLogViewer();
                LogStatusText.Text = "Previous log history was cleared. The current session remains available.";
            }
            catch (Exception exception)
            {
                AppLog.Error("Unable to clear diagnostic log history", exception);
                LogStatusText.Text = "Some logs could not be cleared. Close any program that has a log open and try again.";
            }
        }

        public void ReportRecoverableError()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(ReportRecoverableError));
                return;
            }

            if (ReliabilityStatusText != null)
            {
                ReliabilityStatusText.Text = "A recoverable issue was contained. Details were saved locally under Settings > Crash & diagnostic logs.";
            }
        }

        // NotifyIcon uses a native WinForms menu, so a WPF ContextMenu cannot be
        // attached to it. This renderer keeps the native, accessible behaviour
        // while carrying the same dark and mint visual language as the window.
        private sealed class EvoworksTrayColorTable : Forms.ProfessionalColorTable
        {
            public override Drawing.Color ToolStripDropDownBackground { get { return Drawing.Color.FromArgb(17, 23, 32); } }
            public override Drawing.Color ImageMarginGradientBegin { get { return Drawing.Color.FromArgb(17, 23, 32); } }
            public override Drawing.Color ImageMarginGradientMiddle { get { return Drawing.Color.FromArgb(17, 23, 32); } }
            public override Drawing.Color ImageMarginGradientEnd { get { return Drawing.Color.FromArgb(17, 23, 32); } }
            public override Drawing.Color MenuBorder { get { return Drawing.Color.FromArgb(38, 50, 68); } }
            public override Drawing.Color MenuItemBorder { get { return Drawing.Color.FromArgb(64, 232, 176); } }
            public override Drawing.Color MenuItemSelected { get { return Drawing.Color.FromArgb(38, 69, 71); } }
            public override Drawing.Color MenuItemSelectedGradientBegin { get { return Drawing.Color.FromArgb(38, 69, 71); } }
            public override Drawing.Color MenuItemSelectedGradientEnd { get { return Drawing.Color.FromArgb(29, 54, 57); } }
            public override Drawing.Color MenuItemPressedGradientBegin { get { return Drawing.Color.FromArgb(26, 168, 120); } }
            public override Drawing.Color MenuItemPressedGradientEnd { get { return Drawing.Color.FromArgb(26, 168, 120); } }
            public override Drawing.Color SeparatorDark { get { return Drawing.Color.FromArgb(38, 50, 68); } }
            public override Drawing.Color SeparatorLight { get { return Drawing.Color.FromArgb(17, 23, 32); } }
        }

        private sealed class EvoworksTrayRenderer : Forms.ToolStripProfessionalRenderer
        {
            public EvoworksTrayRenderer() : base(new EvoworksTrayColorTable()) { }

            protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled
                    ? Drawing.Color.FromArgb(243, 247, 252)
                    : Drawing.Color.FromArgb(147, 161, 181);
                base.OnRenderItemText(e);
            }
        }

        private async void Verify_Click(object sender, RoutedEventArgs e)
        {
            await RunSafelyAsync("Manual wired VIA verification", delegate { return VerifyCurrentDeviceAsync(false); });
        }

        private async Task VerifyCurrentDeviceAsync(bool automatic)
        {
            if (_isVerifying || _currentDevice == null || !_currentDevice.IsWiredConfigurationEligible) return;
            _isVerifying = true;
            VerifyButton.IsEnabled = false;
            ConfigurationText.Text = automatic ? "Checking the direct wired VIA endpoint automatically..." : "Checking the direct wired VIA endpoint...";
            KeyboardDevice device = _currentDevice;
            ViaHandshakeResult result;
            try
            {
                result = await Task.Run(() => _viaProtocol.TryHandshake(device));
                _hidRequests++;
            }
            finally
            {
                _isVerifying = false;
            }
            if (result.IsSuccess && device == _currentDevice)
            {
                ConfigurationText.Text = result.Message;
                ConfigurationHint.Text = "The direct wired VIA endpoint is verified. Keymap edits and direct RGB controls use read-back verification.";
                PermissionsText.Text = "Keymap and lighting ready";
                VerifyButton.Visibility = Visibility.Collapsed;
                KeymapAvailability.Text = "VIA V3 verified. Reading the current assignments for this layer.";
                LightingAvailability.Text = "VIA V3 verified. Your current lighting is being read from the keyboard.";
                LightingStatusText.Text = "Reading current lighting...";
                SetConfigurationControls(true);
                await ConfigureLayersAsync();
                if (KeymapPanel.Visibility == Visibility.Visible) _ = RunSafelyAsync("Load verified keymap layer", LoadSelectedLayerAsync);
                if (LightingPanel.Visibility == Visibility.Visible) _ = RunSafelyAsync("Load verified lighting", delegate { return LoadLightingStateAsync(); });
                RefreshProfileUi();
            }
            else
            {
                ConfigurationText.Text = automatic ? "Automatic VIA check did not complete." : "Protocol verification was not completed.";
                ConfigurationHint.Text = result.Message + " The app will retry the read-only check while this direct wired keyboard remains connected.";
                VerifyButton.IsEnabled = _currentDevice != null && _currentDevice.IsWiredConfigurationEligible;
                VerifyButton.Visibility = VerifyButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                SetConfigurationControls(false);
            }
            UpdateDiagnostics();
        }

        private void BuildKeymapVisual()
        {
            KeymapVisual.Children.Clear();
            foreach (KeyGeometry geometry in Evo80AnsiLayout())
            {
                KeyPosition position = new KeyPosition
                {
                    Row = geometry.Row,
                    Column = geometry.Column,
                    Label = geometry.Label
                };
                Button key = new Button
                {
                    Tag = position,
                    Content = CreateKeyContent(position),
                    Style = (Style)Application.Current.Resources["KeyboardKeyButton"],
                    ToolTip = geometry.Label + " - matrix " + geometry.Row + "," + geometry.Column,
                    Width = geometry.Width,
                    Height = 46
                };
                Canvas.SetLeft(key, geometry.Left);
                Canvas.SetTop(key, geometry.Top);
                position.Button = key;
                key.Click += KeymapKey_Click;
                KeymapVisual.Children.Add(key);
            }
        }

        // This follows the ANSI geometry from the bundled VIA definition rather
        // than exposing the electrical 6 x 16 scan matrix as a rectangle. A few
        // scan positions are layout alternatives, so they deliberately remain
        // absent from the ANSI rendering instead of appearing as phantom keys.
        private static IEnumerable<KeyGeometry> Evo80AnsiLayout()
        {
            // A compact physical canvas keeps the entire TKL visible at the
            // default window size without reducing its labels to a token-sized
            // rendering. The matrix coordinates remain exactly the same.
            const double key = 49;
            const double step = 53;
            const double row1 = 53;
            const double row2 = 106;
            const double row3 = 159;
            const double row4 = 212;
            const double row5 = 265;

            yield return Key("Esc", 0, 0, 0, 0, key);
            for (byte column = 1; column <= 12; column++)
            {
                double left = column <= 4 ? 110 + (column - 1) * step : (column <= 8 ? 350 + (column - 5) * step : 590 + (column - 9) * step);
                yield return Key("F" + column, 0, column, left, 0, key);
            }
            yield return Key("F13", 4, 12, 823, 0, key);
            yield return Key("Prt", 0, 13, 876, 0, key);
            yield return Key("Scr", 0, 14, 929, 0, key);
            yield return Key("Pause", 0, 15, 982, 0, key);

            string[] numberRow = { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" };
            for (byte column = 0; column < numberRow.Length; column++) yield return Key(numberRow[column], 1, column, column * step, row1, key);
            yield return Key("Backspace", 1, 13, 689, row1, 104);
            yield return Key("Ins", 1, 14, 876, row1, key);
            yield return Key("Home", 1, 15, 929, row1, key);
            yield return Key("PgUp", 3, 14, 982, row1, key);

            yield return Key("Tab", 2, 0, 0, row2, 75);
            string[] qRow = { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]" };
            for (byte index = 0; index < qRow.Length; index++) yield return Key(qRow[index], 2, (byte)(index + 1), 79 + index * step, row2, key);
            yield return Key("\\", 2, 13, 715, row2, 75);
            yield return Key("Del", 2, 14, 876, row2, key);
            yield return Key("End", 2, 15, 929, row2, key);
            yield return Key("PgDn", 3, 15, 982, row2, key);

            yield return Key("Caps", 3, 0, 0, row3, 90);
            string[] aRow = { "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'" };
            for (byte index = 0; index < aRow.Length; index++) yield return Key(aRow[index], 3, (byte)(index + 1), 94 + index * step, row3, key);
            yield return Key("Enter", 3, 13, 687, row3, 104);

            yield return Key("Shift", 4, 0, 0, row4, 115);
            string[] zRow = { "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/" };
            for (byte index = 0; index < zRow.Length; index++) yield return Key(zRow[index], 4, (byte)(index + 2), 119 + index * step, row4, key);
            yield return Key("Shift", 4, 13, 687, row4, 104);
            yield return Key("Up", 4, 14, 929, row4, key);

            yield return Key("Ctrl", 5, 0, 0, row5, key);
            yield return Key("Win", 5, 1, 53, row5, key);
            yield return Key("Alt", 5, 2, 106, row5, key);
            yield return Key("Space", 5, 5, 243, row5, 316);
            yield return Key("Alt", 5, 9, 610, row5, key);
            yield return Key("Win", 5, 10, 663, row5, key);
            yield return Key("Fn", 5, 11, 716, row5, key);
            yield return Key("Ctrl", 5, 12, 769, row5, key);
            yield return Key("Left", 5, 13, 876, row5, key);
            yield return Key("Down", 5, 14, 929, row5, key);
            yield return Key("Right", 5, 15, 982, row5, key);
        }

        private static KeyGeometry Key(string label, byte row, byte column, double left, double top, double width)
        {
            return new KeyGeometry { Label = label, Row = row, Column = column, Left = left, Top = top, Width = width };
        }

        private static object CreateKeyContent(KeyPosition position)
        {
            StackPanel content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(new TextBlock
            {
                Text = position.Label,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(243, 247, 252)),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            content.Children.Add(new TextBlock
            {
                Text = position.HasAssignment ? CompactKeycode(position.Keycode) : "",
                FontSize = 10,
                Foreground = new SolidColorBrush(Color.FromRgb(147, 161, 181)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return content;
        }

        // The selected-key panel always shows the full friendly name. On the
        // physical overview we use intentional short labels so every key stays
        // readable rather than exposing raw hexadecimal VIA values.
        private static string CompactKeycode(ushort keycode)
        {
            if (keycode == 0x0000) return "Unassigned";
            if (keycode == 0x0001) return "Pass-through";
            if (keycode >= 0x5220 && keycode <= 0x523F) return "MO " + (keycode - 0x5220).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5200 && keycode <= 0x521F) return "Layer " + (keycode - 0x5200).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5240 && keycode <= 0x525F) return "Default " + (keycode - 0x5240).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5260 && keycode <= 0x527F) return "Toggle " + (keycode - 0x5260).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5280 && keycode <= 0x529F) return "One-shot " + (keycode - 0x5280).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x7700 && keycode <= 0x771F) return "Macro " + (keycode - 0x7700).ToString(CultureInfo.InvariantCulture);
            switch (keycode)
            {
                case 0x002A: return "Backspace";
                case 0x0039: return "Caps lock";
                case 0x0046: return "Print screen";
                case 0x0047: return "Scroll lock";
                case 0x0049: return "Insert";
                case 0x004B: return "Page up";
                case 0x004D: return "End";
                case 0x004E: return "Page down";
                case 0x0064: return "Intl \\";
                case 0x00A9: return "Volume +";
                case 0x00AA: return "Volume -";
                case 0x00AB: return "Next track";
                case 0x00AC: return "Previous";
                case 0x00AE: return "Play / pause";
                case 0x00AF: return "Media";
                case 0x00B1: return "Mail";
                case 0x00B2: return "Calculator";
                case 0x00B5: return "Browser home";
                case 0x00BD: return "Brightness +";
                case 0x00BE: return "Brightness -";
                case 0x00E0: return "Left ctrl";
                case 0x00E1: return "Left shift";
                case 0x00E2: return "Left alt";
                case 0x00E3: return "Left win";
                case 0x00E4: return "Right ctrl";
                case 0x00E5: return "Right shift";
                case 0x00E6: return "Right alt";
                case 0x00E7: return "Right win";
                case 0x7820: return "RGB toggle";
                case 0x7821: return "RGB next";
                case 0x7822: return "RGB previous";
                case 0x7823: return "RGB hue +";
                case 0x7824: return "RGB hue -";
                case 0x7825: return "RGB sat +";
                case 0x7826: return "RGB sat -";
                case 0x7827: return "RGB brightness +";
                case 0x7828: return "RGB brightness -";
                case 0x7829: return "RGB speed +";
                case 0x782A: return "RGB speed -";
                case 0x7E00: return "2.4 GHz";
                case 0x7E01: return "BT 1";
                case 0x7E02: return "BT 2";
                case 0x7E03: return "BT 3";
                case 0x7E04: return "USB mode";
                case 0x7E05: return "Battery";
                case 0x7E06: return "Win lock";
                case 0x7E07: return "NKRO";
                case 0x7E08: return "RGB toggle";
                case 0x7E09: return "Reset";
                case 0x7E0A: return "Debounce";
                case 0x7E0D: return "Logo toggle";
                case 0x7E0E: return "Logo next";
                case 0x7E0F: return "Logo previous";
                case 0x7E10: return "Logo hue +";
                case 0x7E11: return "Logo hue -";
                case 0x7E12: return "Logo sat +";
                case 0x7E13: return "Logo sat -";
                case 0x7E14: return "Logo brightness +";
                case 0x7E15: return "Logo brightness -";
                case 0x7E16: return "Logo speed +";
                case 0x7E17: return "Logo speed -";
                case 0x7E18: return "Pair 2.4 GHz";
                case 0x7E19: return "Pair BT 1";
                case 0x7E1A: return "Pair BT 2";
                case 0x7E1B: return "Pair BT 3";
                case 0x7E1C: return "Pair BT 4";
                default: return FriendlyKeycode(keycode);
            }
        }

        private static string FriendlyKeycode(ushort keycode)
        {
            if (keycode == 0x0000) return "No action";
            if (keycode == 0x0001) return "Transparent";
            if (keycode >= 0x0004 && keycode <= 0x001D) return ((char)('A' + keycode - 0x0004)).ToString();
            if (keycode >= 0x001E && keycode <= 0x0026) return (keycode - 0x001D).ToString(CultureInfo.InvariantCulture);
            switch (keycode)
            {
                case 0x0028: return "Enter";
                case 0x0029: return "Esc";
                case 0x002A: return "Backspace";
                case 0x002B: return "Tab";
                case 0x002C: return "Space";
                case 0x002D: return "-";
                case 0x002E: return "=";
                case 0x002F: return "[";
                case 0x0030: return "]";
                case 0x0031: return "\\";
                case 0x0032: return "Non-US #";
                case 0x0033: return ";";
                case 0x0034: return "'";
                case 0x0035: return "`";
                case 0x0036: return ",";
                case 0x0037: return ".";
                case 0x0038: return "/";
                case 0x0039: return "Caps Lock";
                case 0x0046: return "Print Screen";
                case 0x0047: return "Scroll Lock";
                case 0x0048: return "Pause";
                case 0x0049: return "Insert";
                case 0x004A: return "Home";
                case 0x004B: return "Page Up";
                case 0x004C: return "Delete";
                case 0x004D: return "End";
                case 0x004E: return "Page Down";
                case 0x004F: return "Right";
                case 0x0050: return "Left";
                case 0x0051: return "Down";
                case 0x0052: return "Up";
                case 0x0064: return "Non-US \\";
                case 0x00A8: return "Mute";
                case 0x00A9: return "Volume up";
                case 0x00AA: return "Volume down";
                case 0x00AB: return "Next track";
                case 0x00AC: return "Previous track";
                case 0x00AE: return "Play / pause";
                case 0x00AF: return "Media select";
                case 0x00B0: return "Media eject";
                case 0x00B1: return "Mail";
                case 0x00B2: return "Calculator";
                case 0x00B5: return "Browser home";
                case 0x00BD: return "Brightness up";
                case 0x00BE: return "Brightness down";
                case 0x00C0: return "Assistant";
                case 0x00E0: return "Left Ctrl";
                case 0x00E1: return "Left Shift";
                case 0x00E2: return "Left Alt";
                case 0x00E3: return "Left Win";
                case 0x00E4: return "Right Ctrl";
                case 0x00E5: return "Right Shift";
                case 0x00E6: return "Right Alt";
                case 0x00E7: return "Right Win";
            }
            if (keycode >= 0x003A && keycode <= 0x0045) return "F" + (keycode - 0x0039).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x0068 && keycode <= 0x0073) return "F" + (keycode - 0x005B).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5220 && keycode <= 0x523F) return "Momentary layer " + (keycode - 0x5220).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5200 && keycode <= 0x521F) return "Switch to layer " + (keycode - 0x5200).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5240 && keycode <= 0x525F) return "Default layer " + (keycode - 0x5240).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5260 && keycode <= 0x527F) return "Toggle layer " + (keycode - 0x5260).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x5280 && keycode <= 0x529F) return "One-shot layer " + (keycode - 0x5280).ToString(CultureInfo.InvariantCulture);
            if (keycode >= 0x7700 && keycode <= 0x771F) return "Macro " + (keycode - 0x7700).ToString(CultureInfo.InvariantCulture);
            switch (keycode)
            {
                case 0x7C00: return "Bootloader";
                case 0x7C01: return "Reboot keyboard";
                case 0x7C02: return "Debug toggle";
                case 0x7C03: return "Reset keyboard settings";
                case 0x7820: return "Toggle RGB";
                case 0x7821: return "RGB effect next";
                case 0x7822: return "RGB effect previous";
                case 0x7823: return "RGB hue up";
                case 0x7824: return "RGB hue down";
                case 0x7825: return "RGB saturation up";
                case 0x7826: return "RGB saturation down";
                case 0x7827: return "RGB brightness up";
                case 0x7828: return "RGB brightness down";
                case 0x7829: return "RGB speed up";
                case 0x782A: return "RGB speed down";
            }
            if (keycode >= 0x7E00 && keycode <= 0x7E1C)
            {
                string[] evo80 =
                {
                    "2.4 GHz mode", "Bluetooth 1", "Bluetooth 2", "Bluetooth 3", "USB mode", "Show battery on keyboard", "Windows lock", "NKRO toggle", "Toggle RGB", "Reset keyboard settings", "Debounce toggle", "EVO80 custom action", "EVO80 custom action", "Toggle logo RGB", "Logo effect next", "Logo effect previous", "Logo hue up", "Logo hue down", "Logo saturation up", "Logo saturation down", "Logo brightness up", "Logo brightness down", "Logo speed up", "Logo speed down", "Pair 2.4 GHz", "Pair Bluetooth 1", "Pair Bluetooth 2", "Pair Bluetooth 3", "Pair Bluetooth 4"
                };
                return evo80[keycode - 0x7E00];
            }
            return "Custom key";
        }

        private void ConfigureKeyActions()
        {
            List<KeyActionOption> options = new List<KeyActionOption>
            {
                new KeyActionOption("No action", 0x0000),
                new KeyActionOption("Transparent (inherit layer)", 0x0001),
                new KeyActionOption("Escape", 0x0029),
                new KeyActionOption("Tab", 0x002B),
                new KeyActionOption("Enter", 0x0028),
                new KeyActionOption("Space", 0x002C),
                new KeyActionOption("Backspace", 0x002A),
                new KeyActionOption("Delete", 0x004C),
                new KeyActionOption("Left arrow", 0x0050),
                new KeyActionOption("Down arrow", 0x0051),
                new KeyActionOption("Up arrow", 0x0052),
                new KeyActionOption("Right arrow", 0x004F),
                new KeyActionOption("Left Ctrl", 0x00E0),
                new KeyActionOption("Left Shift", 0x00E1),
                new KeyActionOption("Left Alt", 0x00E2),
                new KeyActionOption("Left Windows", 0x00E3),
                new KeyActionOption("Show battery on keyboard (EVO80)", 0x7E05)
            };
            for (int index = 0; index < 26; index++)
            {
                options.Add(new KeyActionOption(((char)('A' + index)).ToString(), (ushort)(0x0004 + index)));
            }
            for (int index = 0; index < 10; index++)
            {
                options.Add(new KeyActionOption((index + 1).ToString(), (ushort)(0x001E + index)));
            }
            for (int index = 0; index < 12; index++)
            {
                options.Add(new KeyActionOption("F" + (index + 1), (ushort)(0x003A + index)));
            }
            KeyActionSelector.ItemsSource = options;
        }

        private void KeymapKey_Click(object sender, RoutedEventArgs e)
        {
            if (!_viaProtocol.IsVerifiedFor(_currentDevice))
            {
                KeymapAvailability.Text = "Verify the direct wired VIA connection first.";
                return;
            }
            Button selectedButton = (Button)sender;
            if (_selectedKeyButton != null && _selectedKeyButton != selectedButton)
            {
                _selectedKeyButton.Background = new SolidColorBrush(Color.FromRgb(23, 32, 44));
            }
            _selectedKeyButton = selectedButton;
            _selectedKeyButton.Background = new SolidColorBrush(Color.FromRgb(20, 76, 69));
            _selectedKey = (KeyPosition)selectedButton.Tag;
            PopulateSelectedKeyDetails();
        }

        private void ClearSelectedKeyVisual()
        {
            if (_selectedKeyButton != null)
            {
                _selectedKeyButton.Background = new SolidColorBrush(Color.FromRgb(23, 32, 44));
                _selectedKeyButton = null;
            }
        }

        private void LayerSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressLayerChange || !_viaProtocol.IsVerifiedFor(_currentDevice)) return;
            _ = RunSafelyAsync("Load selected keymap layer", LoadSelectedLayerAsync);
        }

        private async Task ConfigureLayersAsync()
        {
            KeyboardDevice device = _currentDevice;
            ViaLayerCountResult result = await Task.Run(() => _viaProtocol.TryGetLayerCount(device));
            _hidRequests++;
            if (!result.IsSuccess)
            {
                KeymapAvailability.Text = result.Message;
                UpdateDiagnostics();
                return;
            }

            _layerCount = result.LayerCount;
            byte selectedLayer = (byte)Math.Min((int)SelectedLayer(), _layerCount - 1);
            _suppressLayerChange = true;
            LayerSelector.Items.Clear();
            for (byte layer = 0; layer < _layerCount; layer++)
            {
                string title = layer == 0 ? "Base · Layer 0" : (layer == 1 ? "Fn · Layer 1" : "Layer " + layer);
                LayerSelector.Items.Add(new ComboBoxItem { Content = title, Tag = layer.ToString(CultureInfo.InvariantCulture) });
            }
            LayerSelector.SelectedIndex = selectedLayer;
            _suppressLayerChange = false;
            KeymapAvailability.Text = "VIA V3 verified. Reading the saved assignments for the selected layer.";
            UpdateDiagnostics();
        }

        private async void ReloadLayer_Click(object sender, RoutedEventArgs e)
        {
            await LoadSelectedLayerAsync();
        }

        private async Task LoadSelectedLayerAsync()
        {
            if (_isKeymapLoading || !_viaProtocol.IsVerifiedFor(_currentDevice)) return;
            _isKeymapLoading = true;
            ReloadLayerButton.Content = "Reading...";
            SetConfigurationControls(true);
            byte layer = SelectedLayer();
            KeyboardDevice device = _currentDevice;
            KeymapStatusText.Text = "Reading all 96 assignments for layer " + layer + " from the keyboard...";
            foreach (Button button in KeymapVisual.Children.OfType<Button>())
            {
                KeyPosition position = button.Tag as KeyPosition;
                if (position == null) continue;
                position.HasAssignment = false;
                button.Content = CreateKeyContent(position);
            }
            ViaKeymapSnapshotResult result = await Task.Run(() => _viaProtocol.TryReadKeymapLayer(device, layer, 6, 16));
            _isKeymapLoading = false;
            _hidRequests += result.CommandsIssued;

            if (!_viaProtocol.IsVerifiedFor(_currentDevice) || device != _currentDevice)
            {
                KeymapStatusText.Text = "The keyboard connection changed before the layer could be read.";
                ReloadLayerButton.Content = "Reload layer";
                SetConfigurationControls(_viaProtocol.IsVerifiedFor(_currentDevice));
                return;
            }

            if (!result.IsSuccess)
            {
                KeymapStatusText.Text = result.Message;
                KeymapAvailability.Text = "The selected layer could not be read. No keymap changes were sent.";
                ReloadLayerButton.Content = "Reload layer";
                SetConfigurationControls(true);
                UpdateDiagnostics();
                return;
            }

            foreach (ProfileKeyBinding binding in result.Bindings)
            {
                KeyPosition position = KeymapVisual.Children
                    .OfType<Button>()
                    .Select(button => button.Tag as KeyPosition)
                    .FirstOrDefault(item => item != null && item.Row == binding.Row && item.Column == binding.Column);
                if (position == null) continue;
                position.Keycode = binding.Keycode;
                position.HasAssignment = true;
                position.Button.Content = CreateKeyContent(position);
            }
            KeymapAvailability.Text = "VIA V3 verified. Every visible key now shows its saved assignment for layer " + layer + ".";
            KeymapStatusText.Text = "Layer " + layer + " is current. Select a key to edit it, or reload if you changed it elsewhere.";
            ReloadLayerButton.Content = "Reload layer";
            PopulateSelectedKeyDetails();
            SetConfigurationControls(true);
            UpdateDiagnostics();
        }

        private void PopulateSelectedKeyDetails()
        {
            if (_selectedKey == null) return;
            byte layer = SelectedLayer();
            SelectedKeyText.Text = _selectedKey.Label + " · matrix " + _selectedKey.Row + "," + _selectedKey.Column + " · layer " + layer;
            if (!_selectedKey.HasAssignment)
            {
                CurrentKeycodeText.Text = "The selected layer is still being read.";
                ApplyKeyButton.IsEnabled = false;
                return;
            }
            CurrentKeycodeText.Text = "Current assignment: " + FriendlyKeycode(_selectedKey.Keycode) + " (VIA 0x" + _selectedKey.Keycode.ToString("X4") + ").";
            CustomKeycodeText.Text = "0x" + _selectedKey.Keycode.ToString("X4");
            KeyActionOption option = ((IEnumerable<KeyActionOption>)KeyActionSelector.ItemsSource).FirstOrDefault(item => item.Keycode == _selectedKey.Keycode);
            KeyActionSelector.SelectedItem = option;
            ApplyKeyButton.IsEnabled = !_isKeymapLoading;
        }

        private void KeyActionSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            KeyActionOption option = KeyActionSelector.SelectedItem as KeyActionOption;
            if (option != null)
            {
                CustomKeycodeText.Text = "0x" + option.Keycode.ToString("X4");
            }
        }

        private async void ApplyKey_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedKey == null || !_viaProtocol.IsVerifiedFor(_currentDevice)) return;
            ushort keycode;
            if (!TryParseKeycode(CustomKeycodeText.Text, out keycode))
            {
                CurrentKeycodeText.Text = "Enter a valid hexadecimal (0x0000–0xFFFF) or decimal VIA keycode.";
                return;
            }

            if (!ShowKeyboardConfirmation(
                "KEYMAP CHANGE",
                "Apply key assignment?",
                "Apply " + FriendlyKeycode(keycode) + " (VIA 0x" + keycode.ToString("X4") + ") to " + _selectedKey.Label + " on layer " + SelectedLayer() + ".",
                "This updates the keyboard's stored keymap. It does not flash firmware or use macros.",
                "Apply key")) return;

            KeyboardDevice device = _currentDevice;
            byte layer = SelectedLayer();
            byte row = _selectedKey.Row;
            byte column = _selectedKey.Column;
            ApplyKeyButton.IsEnabled = false;
            ApplyKeyButton.Content = "Applying...";
            ViaCommandResult result = await Task.Run(() => _viaProtocol.TryWriteKeycode(device, layer, row, column, keycode));
            ApplyKeyButton.Content = "Apply to keyboard";
            ApplyKeyButton.IsEnabled = _viaProtocol.IsVerifiedFor(_currentDevice) && _selectedKey != null;
            _hidRequests++;
            if (result.IsSuccess)
            {
                _keyboardChanges++;
                _selectedKey.Keycode = keycode;
                _selectedKey.HasAssignment = true;
                _selectedKey.Button.Content = CreateKeyContent(_selectedKey);
                CurrentKeycodeText.Text = "Applied " + FriendlyKeycode(keycode) + " to the keyboard.";
            }
            else
            {
                CurrentKeycodeText.Text = result.Message;
            }
            UpdateDiagnostics();
        }

        private byte SelectedLayer()
        {
            ComboBoxItem item = LayerSelector.SelectedItem as ComboBoxItem;
            byte layer;
            return item != null && byte.TryParse(Convert.ToString(item.Tag), out layer) ? layer : (byte)0;
        }

        private static bool TryParseKeycode(string raw, out ushort keycode)
        {
            raw = (raw ?? string.Empty).Trim();
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                return ushort.TryParse(raw.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out keycode);
            }
            return ushort.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out keycode);
        }

        private bool ShowKeyboardConfirmation(string eyebrow, string title, string heading, string details, string confirmText)
        {
            ConfirmDialog dialog = new ConfirmDialog(
                this,
                eyebrow,
                title,
                heading,
                details,
                "The keyboard state is changed only after you confirm. Every supported write is verified by reading the stored result back.",
                confirmText);
            return dialog.ShowDialog() == true;
        }

        private void ConfigureLightingEffects()
        {
            string[] logoEffects = { "None", "Wave", "Wave 1", "Wave 2", "Fixed wave", "Wave RGB", "Spectrum", "Breathe", "Breathe RGB", "Light" };
            string[] matrixEffects =
            {
                "None", "Solid colour", "Alphas & mods", "Gradient up/down", "Gradient left/right", "Breathing", "Band saturation", "Band value",
                "Band pinwheel saturation", "Band pinwheel value", "Band spiral saturation", "Band spiral value", "Cycle all", "Cycle left/right",
                "Cycle up/down", "Cycle out/in", "Cycle out/in dual", "Rainbow moving chevron", "Cycle pinwheel", "Cycle spiral", "Dual beacon",
                "Rainbow beacon", "Rainbow pinwheels", "Flower blooming", "Raindrops", "Jellybean raindrops", "Hue breathing", "Hue pendulum",
                "Hue wave", "Pixel flow", "Digital rain", "Solid reactive", "Solid reactive wide", "Solid reactive multiwide", "Solid reactive cross",
                "Solid reactive multicross", "Solid reactive nexus", "Solid reactive multinexus", "Splash", "Multisplash", "Solid splash",
                "Solid multisplash", "Starlight", "Starlight dual hue", "Starlight dual saturation", "Riverflow"
            };
            LogoEffectSelector.ItemsSource = logoEffects.Select((name, value) => new LightingEffectOption(name, (byte)value)).ToList();
            MatrixEffectSelector.ItemsSource = matrixEffects.Select((name, value) => new LightingEffectOption(name, (byte)value)).ToList();
            LogoEffectSelector.SelectedIndex = 0;
            MatrixEffectSelector.SelectedIndex = 1;
        }

        private async void SyncLighting_Click(object sender, RoutedEventArgs e)
        {
            if (!_viaProtocol.IsVerifiedFor(_currentDevice)) return;
            await LoadLightingStateAsync();
        }

        private async Task<bool> LoadLightingStateAsync()
        {
            if (_isLightingLoading || !_viaProtocol.IsVerifiedFor(_currentDevice)) return false;
            _isLightingLoading = true;
            SyncLightingButton.IsEnabled = false;
            SyncLightingButton.Content = "Refreshing...";
            LightingStatusText.Text = "Reading current lighting...";
            KeyboardDevice device = _currentDevice;
            ViaLightingResult result = await Task.Run(() => _viaProtocol.TryReadLighting(device));
            _hidRequests += 8;
            _isLightingLoading = false;
            SyncLightingButton.IsEnabled = _viaProtocol.IsVerifiedFor(_currentDevice);
            SyncLightingButton.Content = "Refresh from keyboard";
            if (device != _currentDevice || !_viaProtocol.IsVerifiedFor(_currentDevice))
            {
                LightingStatusText.Text = "The keyboard connection changed before lighting could be read.";
                return false;
            }
            if (!result.IsSuccess)
            {
                LightingStatusText.Text = result.Message;
                UpdateDiagnostics();
                return false;
            }

            PopulateLightingControls(result.State);
            _lightingStateLoaded = true;
            LightingAvailability.Text = "VIA V3 verified. Direct matrix and logo controls reflect the keyboard's current state.";
            LightingStatusText.Text = "Lighting state read from the keyboard. Adjust a zone, then Apply to save it.";
            UpdateDiagnostics();
            return true;
        }

        private void PopulateLightingControls(ViaLightingState state)
        {
            SetEffect(LogoEffectSelector, state.LogoEffect);
            SetEffect(MatrixEffectSelector, state.MatrixEffect);
            LogoBrightnessSlider.Value = state.LogoBrightness;
            LogoSpeedSlider.Value = state.LogoSpeed;
            MatrixBrightnessSlider.Value = state.MatrixBrightness;
            MatrixSpeedSlider.Value = state.MatrixSpeed;
            LogoColorText.Text = HsToHex(state.LogoHue, state.LogoSaturation);
            MatrixColorText.Text = HsToHex(state.MatrixHue, state.MatrixSaturation);
        }

        private async void ApplyMatrixLighting_Click(object sender, RoutedEventArgs e)
        {
            await ApplyLightingAsync(true);
        }

        private async void ApplyLogoLighting_Click(object sender, RoutedEventArgs e)
        {
            await ApplyLightingAsync(false);
        }

        private async Task ApplyLightingAsync(bool matrix)
        {
            if (!_viaProtocol.IsVerifiedFor(_currentDevice)) return;
            if (!_lightingStateLoaded)
            {
                if (await LoadLightingStateAsync())
                {
                    LightingStatusText.Text = "Current lighting was loaded. Adjust the values you want, then choose Apply again.";
                }
                return;
            }
            ComboBox selector = matrix ? MatrixEffectSelector : LogoEffectSelector;
            LightingEffectOption effect = selector.SelectedItem as LightingEffectOption;
            byte hue;
            byte saturation;
            string colorText = matrix ? MatrixColorText.Text : LogoColorText.Text;
            if (effect == null || !TryHexToHs(colorText, out hue, out saturation))
            {
                LightingStatusText.Text = "Choose an effect and use a valid hex colour such as #40E8B0.";
                return;
            }

            Slider brightness = matrix ? MatrixBrightnessSlider : LogoBrightnessSlider;
            Slider speed = matrix ? MatrixSpeedSlider : LogoSpeedSlider;
            if (!ShowKeyboardConfirmation(
                "LIGHTING CHANGE",
                "Apply " + (matrix ? "matrix" : "logo") + " lighting?",
                "Effect: " + effect.Name + "\nBrightness: " + SliderValue(brightness) + "\nSpeed: " + SliderValue(speed) + "\nColour: " + colorText,
                "This writes only the selected lighting zone to the keyboard. It does not use macros or flash firmware.",
                "Apply lighting")) return;

            LightingStatusText.Text = "Applying direct " + (matrix ? "matrix" : "logo") + " lighting...";
            KeyboardDevice device = _currentDevice;
            byte brightnessValue = SliderValue(brightness);
            byte speedValue = SliderValue(speed);
            Button applyButton = matrix ? ApplyMatrixLightingButton : ApplyLogoLightingButton;
            string applyLabel = matrix ? "Apply matrix lighting" : "Apply logo lighting";
            applyButton.IsEnabled = false;
            applyButton.Content = "Applying...";
            ViaLightingWriteResult result = await Task.Run(() => _viaProtocol.TryWriteLighting(device, matrix, brightnessValue, effect.Value, speedValue, hue, saturation));
            applyButton.Content = applyLabel;
            SetConfigurationControls(_viaProtocol.IsVerifiedFor(_currentDevice));
            _hidRequests += result.ChangesApplied ? 18 : 8;
            if (result.IsSuccess)
            {
                if (result.ChangesApplied) _keyboardChanges++;
                PopulateLightingControls(result.State);
                _lightingStateLoaded = true;
                LightingStatusText.Text = result.Message;
            }
            else
            {
                LightingStatusText.Text = result.Message;
            }
            UpdateDiagnostics();
        }

        private void MatrixBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MatrixBrightnessText != null) MatrixBrightnessText.Text = SliderValue(MatrixBrightnessSlider) + " / 180";
        }

        private void MatrixSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (MatrixSpeedText != null) MatrixSpeedText.Text = SliderValue(MatrixSpeedSlider) + " / 255";
        }

        private void LogoBrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LogoBrightnessText != null) LogoBrightnessText.Text = SliderValue(LogoBrightnessSlider) + " / 105";
        }

        private void LogoSpeedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (LogoSpeedText != null) LogoSpeedText.Text = SliderValue(LogoSpeedSlider) + " / 4";
        }

        private static byte SliderValue(Slider slider)
        {
            return (byte)Math.Round(slider.Value, MidpointRounding.AwayFromZero);
        }

        private static void SetEffect(ComboBox selector, byte value)
        {
            LightingEffectOption effect = ((IEnumerable<LightingEffectOption>)selector.ItemsSource).FirstOrDefault(item => item.Value == value);
            selector.SelectedItem = effect ?? ((IEnumerable<LightingEffectOption>)selector.ItemsSource).FirstOrDefault();
        }

        private static bool TryHexToHs(string text, out byte hue, out byte saturation)
        {
            hue = 0;
            saturation = 0;
            try
            {
                Color color = (Color)ColorConverter.ConvertFromString(text);
                double red = color.R / 255.0;
                double green = color.G / 255.0;
                double blue = color.B / 255.0;
                double max = Math.Max(red, Math.Max(green, blue));
                double min = Math.Min(red, Math.Min(green, blue));
                double delta = max - min;
                double degrees = 0;
                if (delta > 0)
                {
                    if (max == red) degrees = 60 * (((green - blue) / delta) % 6);
                    else if (max == green) degrees = 60 * (((blue - red) / delta) + 2);
                    else degrees = 60 * (((red - green) / delta) + 4);
                }
                if (degrees < 0) degrees += 360;
                hue = (byte)Math.Round((degrees / 360.0) * 255.0, MidpointRounding.AwayFromZero);
                saturation = (byte)Math.Round((max == 0 ? 0 : delta / max) * 255.0, MidpointRounding.AwayFromZero);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string HsToHex(byte hue, byte saturation)
        {
            double h = hue / 255.0 * 360.0;
            double s = saturation / 255.0;
            double c = s;
            double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
            double m = 1 - c;
            double red;
            double green;
            double blue;
            if (h < 60) { red = c; green = x; blue = 0; }
            else if (h < 120) { red = x; green = c; blue = 0; }
            else if (h < 180) { red = 0; green = c; blue = x; }
            else if (h < 240) { red = 0; green = x; blue = c; }
            else if (h < 300) { red = x; green = 0; blue = c; }
            else { red = c; green = 0; blue = x; }
            return string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}",
                (byte)Math.Round((red + m) * 255), (byte)Math.Round((green + m) * 255), (byte)Math.Round((blue + m) * 255));
        }

        private void ProfileSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            RefreshProfileUi();
        }

        private void AddProfile_Click(object sender, RoutedEventArgs e)
        {
            Profile profile = new Profile { Name = "Profile " + (_profiles.Count + 1), ApplicationProcess = string.Empty, LightingPreset = "Calm" };
            _profiles.Add(profile);
            _profileStore.Save(_profiles);
            ProfileSelector.Items.Refresh();
            ProfileSelector.SelectedItem = profile;
            RefreshProfileUi();
        }

        private void AutomationToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (AutomationToggle.IsChecked == true)
            {
                if (!ShowKeyboardConfirmation(
                    "PROFILE AUTOMATION",
                    "Enable automatic profile changes?",
                    "A matching linked app can apply its saved keymap and lighting snapshot to the keyboard.",
                    "Automatic changes require a verified wired connection. The app checks the foreground process every two seconds and skips profiles with no saved snapshot.",
                    "Enable automation"))
                {
                    AutomationToggle.Checked -= AutomationToggle_Changed;
                    AutomationToggle.IsChecked = false;
                    AutomationToggle.Checked += AutomationToggle_Changed;
                    RefreshProfileUi();
                    return;
                }
                _automationTimer.Start();
                AutomationTimer_Tick(this, EventArgs.Empty);
            }
            else
            {
                _automationTimer.Stop();
                _lastAutomaticallyAppliedProfile = null;
                RefreshProfileUi();
            }
        }

        private async void AutomationTimer_Tick(object sender, EventArgs e)
        {
            if (_isAutomationApplying || _isProfileOperation) return;
            string process = _profileService.GetForegroundProcessName();
            Profile matching = _profiles.FirstOrDefault(profile => !string.IsNullOrWhiteSpace(profile.ApplicationProcess) && string.Equals(profile.ApplicationProcess, process, StringComparison.OrdinalIgnoreCase));
            if (matching != null && ProfileSelector.SelectedItem != matching)
            {
                ProfileSelector.SelectedItem = matching;
            }

            if (matching == null)
            {
                _lastAutomaticallyAppliedProfile = null;
                ForegroundAppText.Text = string.IsNullOrEmpty(process)
                    ? "Automation is on; Windows did not expose a foreground process."
                    : "Automation is on. Current foreground app: " + process + ". No linked saved profile matches it.";
                return;
            }

            if (!matching.HasKeyboardSnapshot)
            {
                ForegroundAppText.Text = "Automation found " + matching.Name + " for " + process + ", but it has no saved keyboard snapshot yet.";
                return;
            }

            if (matching == _lastAutomaticallyAppliedProfile)
            {
                ForegroundAppText.Text = "Automation is active. " + matching.Name + " is already current for " + process + ".";
                return;
            }

            _isAutomationApplying = true;
            ForegroundAppText.Text = "Automation is applying " + matching.Name + " for " + process + "...";
            bool applied = await ApplyProfileAsync(matching, false);
            if (applied) _lastAutomaticallyAppliedProfile = matching;
            _isAutomationApplying = false;
        }

        private void RefreshProfileUi()
        {
            if (ProfileSelector == null) return;
            Profile selected = ProfileSelector.SelectedItem as Profile;
            bool wiredReady = _viaProtocol.IsVerifiedFor(_currentDevice);
            if (selected == null)
            {
                ProfileNameText.Text = string.Empty;
                ProfileAppText.Text = string.Empty;
                ProfileSnapshotText.Text = "Choose or create a profile first.";
                CaptureProfileButton.IsEnabled = false;
                ApplyProfileButton.IsEnabled = false;
                CaptureProfileButton.Content = "Capture current keyboard";
                ApplyProfileButton.Content = "Apply saved profile";
                return;
            }

            ProfileNameText.Text = selected.Name ?? string.Empty;
            ProfileAppText.Text = selected.ApplicationProcess ?? string.Empty;
            CaptureProfileButton.IsEnabled = wiredReady && !_isProfileOperation;
            ApplyProfileButton.IsEnabled = wiredReady && selected.HasKeyboardSnapshot && !_isProfileOperation;
            CaptureProfileButton.Content = _isProfileOperation ? "Working..." : "Capture current keyboard";
            ApplyProfileButton.Content = _isProfileOperation ? "Working..." : "Apply saved profile";
            if (selected.HasKeyboardSnapshot)
            {
                string captured = string.IsNullOrWhiteSpace(selected.CapturedUtc) ? "Saved locally" : "Captured " + selected.CapturedUtc;
                ProfileSnapshotText.Text = captured + "\n" + selected.LayerCount + " layers · " + selected.Keymap.Count + " assignments · matrix and logo lighting.";
            }
            else
            {
                ProfileSnapshotText.Text = wiredReady
                    ? "No keyboard snapshot saved yet. Capture reads all VIA layers and the current lighting without changing the keyboard."
                    : "No keyboard snapshot saved yet. Connect and verify the EVO80 in USB/cable mode to capture or apply one.";
            }

            if (!_isProfileOperation && AutomationToggle != null && AutomationToggle.IsChecked != true)
            {
                ForegroundAppText.Text = "Select a profile, save its optional app link, then capture the current keyboard or apply its saved snapshot.";
            }
        }

        private void SaveProfileDetails_Click(object sender, RoutedEventArgs e)
        {
            Profile selected = ProfileSelector.SelectedItem as Profile;
            if (selected == null) return;
            string name = (ProfileNameText.Text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                ForegroundAppText.Text = "A profile needs a name before it can be saved.";
                return;
            }
            selected.Name = name;
            selected.ApplicationProcess = (ProfileAppText.Text ?? string.Empty).Trim();
            _profileStore.Save(_profiles);
            ProfileSelector.Items.Refresh();
            ProfileSelector.SelectedItem = selected;
            RefreshProfileUi();
            ForegroundAppText.Text = "Profile details saved locally.";
        }

        private async void CaptureProfile_Click(object sender, RoutedEventArgs e)
        {
            Profile selected = ProfileSelector.SelectedItem as Profile;
            if (selected == null || !_viaProtocol.IsVerifiedFor(_currentDevice))
            {
                RefreshProfileUi();
                return;
            }
            if (!ShowKeyboardConfirmation(
                "PROFILE CAPTURE",
                "Capture the current keyboard?",
                "Save all active VIA layers plus the current matrix and logo lighting into " + selected.Name + ".",
                "Capture is read-only: it does not change the keyboard. The snapshot stays on this PC because the verified stock firmware exposes one active keyboard state, not verified on-board profile slots.",
                "Capture profile")) return;

            _isProfileOperation = true;
            RefreshProfileUi();
            ProfileSnapshotText.Text = "Capturing the keyboard snapshot. This reads each saved key assignment and the two lighting zones...";
            KeyboardDevice device = _currentDevice;
            ProfileCaptureResult result = await Task.Run(() => CaptureCurrentProfile(device));
            _isProfileOperation = false;
            _hidRequests += result.CommandsIssued;
            if (!result.IsSuccess || device != _currentDevice || !_viaProtocol.IsVerifiedFor(_currentDevice))
            {
                RefreshProfileUi();
                ProfileSnapshotText.Text = result.IsSuccess ? "The keyboard connection changed before the snapshot could be saved." : result.Message;
                return;
            }

            selected.DeviceIdentity = ProfileDeviceIdentity(device);
            selected.LayerCount = result.LayerCount;
            selected.Keymap = result.Keymap.ToList();
            selected.Lighting = ToProfileLighting(result.Lighting);
            selected.CapturedUtc = DateTime.UtcNow.ToString("u", CultureInfo.InvariantCulture);
            _profileStore.Save(_profiles);
            ProfileSelector.Items.Refresh();
            ProfileSelector.SelectedItem = selected;
            RefreshProfileUi();
            ProfileSnapshotText.Text = "Snapshot saved. " + selected.LayerCount + " layers, " + selected.Keymap.Count + " assignments, and both lighting zones are ready to apply.";
            UpdateDiagnostics();
        }

        private async void ApplyProfile_Click(object sender, RoutedEventArgs e)
        {
            Profile selected = ProfileSelector.SelectedItem as Profile;
            await ApplyProfileAsync(selected, true);
        }

        private async Task<bool> ApplyProfileAsync(Profile profile, bool askForConfirmation)
        {
            if (profile == null || !profile.HasKeyboardSnapshot)
            {
                ForegroundAppText.Text = "This profile has no saved keyboard snapshot to apply.";
                return false;
            }
            if (!_viaProtocol.IsVerifiedFor(_currentDevice))
            {
                ForegroundAppText.Text = "Profile application is waiting for a verified direct wired EVO80 connection.";
                return false;
            }
            if (!string.Equals(profile.DeviceIdentity, ProfileDeviceIdentity(_currentDevice), StringComparison.OrdinalIgnoreCase))
            {
                ForegroundAppText.Text = "This snapshot belongs to a different EVOWORKS device identity, so it was not applied.";
                return false;
            }
            if (askForConfirmation && !ShowKeyboardConfirmation(
                "APPLY PROFILE",
                "Apply " + profile.Name + "?",
                "Apply " + profile.LayerCount + " saved layers, " + profile.Keymap.Count + " assignments, and both saved lighting zones to the keyboard.",
                "The app reads each key first and writes only differences. This changes the keyboard's active stored configuration; it does not flash firmware.",
                "Apply profile")) return false;

            _isProfileOperation = true;
            RefreshProfileUi();
            ForegroundAppText.Text = "Applying " + profile.Name + " to the keyboard. Only differences are written and verified...";
            KeyboardDevice device = _currentDevice;
            ViaProfileApplyResult result = await Task.Run(() => _viaProtocol.TryApplyProfile(device, profile.Keymap, profile.Lighting));
            _isProfileOperation = false;
            _hidRequests += result.CommandsIssued;
            if (!result.IsSuccess || device != _currentDevice || !_viaProtocol.IsVerifiedFor(_currentDevice))
            {
                RefreshProfileUi();
                ForegroundAppText.Text = result.IsSuccess ? "The keyboard connection changed before the profile could be verified." : result.Message;
                UpdateDiagnostics();
                return false;
            }

            _keyboardChanges += result.ChangesApplied;
            _lightingStateLoaded = false;
            RefreshProfileUi();
            ForegroundAppText.Text = result.Message + " " + profile.Name + " is now the active keyboard state.";
            UpdateDiagnostics();
            if (LightingPanel.Visibility == Visibility.Visible) _ = RunSafelyAsync("Reload profile lighting", delegate { return LoadLightingStateAsync(); });
            if (KeymapPanel.Visibility == Visibility.Visible) _ = RunSafelyAsync("Reload profile keymap", LoadSelectedLayerAsync);
            return true;
        }

        private ProfileCaptureResult CaptureCurrentProfile(KeyboardDevice device)
        {
            ViaLayerCountResult layers = _viaProtocol.TryGetLayerCount(device);
            if (!layers.IsSuccess) return ProfileCaptureResult.Failed(layers.Message, 1);
            ViaKeymapSnapshotResult keymap = _viaProtocol.TryReadKeymap(device, layers.LayerCount, 6, 16);
            if (!keymap.IsSuccess) return ProfileCaptureResult.Failed(keymap.Message, keymap.CommandsIssued + 1);
            ViaLightingResult lighting = _viaProtocol.TryReadLighting(device);
            if (!lighting.IsSuccess) return ProfileCaptureResult.Failed(lighting.Message, keymap.CommandsIssued + 9);
            return ProfileCaptureResult.Succeeded(layers.LayerCount, keymap.Bindings, lighting.State, keymap.CommandsIssued + 9);
        }

        private static ProfileLighting ToProfileLighting(ViaLightingState state)
        {
            return new ProfileLighting
            {
                LogoBrightness = state.LogoBrightness,
                LogoEffect = state.LogoEffect,
                LogoSpeed = state.LogoSpeed,
                LogoHue = state.LogoHue,
                LogoSaturation = state.LogoSaturation,
                MatrixBrightness = state.MatrixBrightness,
                MatrixEffect = state.MatrixEffect,
                MatrixSpeed = state.MatrixSpeed,
                MatrixHue = state.MatrixHue,
                MatrixSaturation = state.MatrixSaturation
            };
        }

        private static string ProfileDeviceIdentity(KeyboardDevice device)
        {
            if (device == null) return string.Empty;
            return string.Join(":", device.Model ?? string.Empty, device.VendorId ?? string.Empty, device.ProductId ?? string.Empty);
        }

        private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            Clipboard.SetText(DiagnosticsText.Text);
        }

        private sealed class KeyPosition
        {
            public byte Row { get; set; }
            public byte Column { get; set; }
            public string Label { get; set; }
            public ushort Keycode { get; set; }
            public bool HasAssignment { get; set; }
            public Button Button { get; set; }
        }

        private sealed class KeyGeometry
        {
            public string Label { get; set; }
            public byte Row { get; set; }
            public byte Column { get; set; }
            public double Left { get; set; }
            public double Top { get; set; }
            public double Width { get; set; }
        }

        private sealed class ProfileCaptureResult
        {
            public bool IsSuccess { get; private set; }
            public byte LayerCount { get; private set; }
            public IList<ProfileKeyBinding> Keymap { get; private set; }
            public ViaLightingState Lighting { get; private set; }
            public int CommandsIssued { get; private set; }
            public string Message { get; private set; }

            public static ProfileCaptureResult Succeeded(byte layerCount, IList<ProfileKeyBinding> keymap, ViaLightingState lighting, int commandsIssued)
            {
                return new ProfileCaptureResult { IsSuccess = true, LayerCount = layerCount, Keymap = keymap, Lighting = lighting, CommandsIssued = commandsIssued, Message = "Profile captured." };
            }

            public static ProfileCaptureResult Failed(string message, int commandsIssued)
            {
                return new ProfileCaptureResult { Keymap = new List<ProfileKeyBinding>(), CommandsIssued = commandsIssued, Message = message };
            }
        }

        private sealed class KeyActionOption
        {
            public KeyActionOption(string name, ushort keycode)
            {
                Name = name;
                Keycode = keycode;
            }

            public string Name { get; private set; }
            public ushort Keycode { get; private set; }
        }

        private sealed class LightingEffectOption
        {
            public LightingEffectOption(string name, byte value)
            {
                Name = name;
                Value = value;
            }

            public string Name { get; private set; }
            public byte Value { get; private set; }
        }
    }
}
