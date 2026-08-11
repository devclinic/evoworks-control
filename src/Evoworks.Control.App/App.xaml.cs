using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Evoworks.Control.Services;

namespace Evoworks.Control
{
    public partial class App : Application
    {
        private const string InstanceMutexNameBase = @"Local\EVOWORKSControl_31BF31D3_5B18_4E2D_904B_62CB4BB91531";
        private const string ActivateEventNameBase = @"Local\EVOWORKSControl_31BF31D3_Activate";
        private static Mutex _instanceMutex;
        private EventWaitHandle _activateEvent;
        private RegisteredWaitHandle _activationRegistration;

        protected override void OnStartup(StartupEventArgs e)
        {
            AppLog.Start(e.Args);
            DispatcherUnhandledException += App_DispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

            bool createdNew;
            _instanceMutex = new Mutex(true, InstanceMutexName(), out createdNew);
            if (!createdNew)
            {
                AppLog.Info("A second launch handed activation to the existing companion.");
                SignalExistingInstance();
                _instanceMutex.Dispose();
                _instanceMutex = null;
                Shutdown();
                return;
            }

            base.OnStartup(e);
            _activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName());
            _activationRegistration = ThreadPool.RegisterWaitForSingleObject(
                _activateEvent,
                delegate(object state, bool timedOut)
                {
                    if (!timedOut) Dispatcher.BeginInvoke(new Action(ActivateExistingWindow));
                },
                null,
                Timeout.Infinite,
                false);

            MainWindow window = new MainWindow();
            MainWindow = window;
            bool startInTray = e.Args.Any(argument => string.Equals(argument, "--startup", StringComparison.OrdinalIgnoreCase));
            AppLog.Info(startInTray ? "Installed companion started in tray mode." : "Companion window started normally.");
            if (startInTray) window.StartInTray();
            else window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            AppLog.Info("Application exit requested with code " + e.ApplicationExitCode + ".");
            if (_activationRegistration != null) _activationRegistration.Unregister(null);
            if (_activateEvent != null) _activateEvent.Dispose();
            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                _instanceMutex.Dispose();
                _instanceMutex = null;
            }
            base.OnExit(e);
        }

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            AppLog.Error("Unhandled UI exception", e.Exception);

            // HID discovery and an individual UI refresh are recoverable units of
            // work. Keep the companion alive after a normal managed exception,
            // while still preserving a full local record for diagnosis. Runtime
            // failures that can compromise process integrity are never suppressed.
            if (!(e.Exception is OutOfMemoryException) &&
                !(e.Exception is StackOverflowException) &&
                !(e.Exception is AccessViolationException))
            {
                e.Handled = true;
                MainWindow window = MainWindow as MainWindow;
                if (window != null) window.ReportRecoverableError();
            }
        }

        private static void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception exception = e.ExceptionObject as Exception;
            AppLog.Error("Unhandled background exception; runtime terminating=" + e.IsTerminating, exception ?? new Exception(Convert.ToString(e.ExceptionObject)));
        }

        private static void TaskScheduler_UnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            AppLog.Error("Unobserved background task exception", e.Exception);
            e.SetObserved();
        }

        private static void SignalExistingInstance()
        {
            try
            {
                using (EventWaitHandle activation = EventWaitHandle.OpenExisting(ActivateEventName()))
                {
                    activation.Set();
                }
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // The first instance is still creating its event; returning is
                // safer than launching a second process with HID access.
            }
        }

        private static string InstanceMutexName()
        {
            return InstanceObjectName(InstanceMutexNameBase);
        }

        private static string ActivateEventName()
        {
            return InstanceObjectName(ActivateEventNameBase);
        }

        // Test-Beta uses this private, per-process environment value to avoid
        // colliding with a real installed companion that a developer has open.
        // Normal launches never set it and therefore retain one app-wide instance.
        private static string InstanceObjectName(string baseName)
        {
            string scope = Environment.GetEnvironmentVariable("EVOWORKS_CONTROL_TEST_INSTANCE");
            if (string.IsNullOrWhiteSpace(scope)) return baseName;
            string safeScope = new string(scope.Where(char.IsLetterOrDigit).Take(24).ToArray());
            return string.IsNullOrEmpty(safeScope) ? baseName : baseName + "_" + safeScope;
        }

        private void ActivateExistingWindow()
        {
            MainWindow window = Application.Current.MainWindow as MainWindow;
            if (window != null) window.ShowFromExternalActivation();
        }
    }
}
