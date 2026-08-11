using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace Evoworks.Control.Services
{
    // Local-only operational logging. It deliberately records no key presses,
    // HID payloads, profile contents, or other keyboard data.
    public static class AppLog
    {
        private static readonly object SyncRoot = new object();
        private static string _currentLogPath;

        public static string LogDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EVOWORKS Control", "Logs");
            }
        }

        public static void Start(string[] startupArguments)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                _currentLogPath = Path.Combine(LogDirectory, "session-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".log");
                TrimHistory();
                Write("INFO", "Session started" + (startupArguments != null && startupArguments.Length > 0 ? " with startup arguments." : "."));
            }
            catch
            {
                // Logging is diagnostic only. It must not prevent startup.
            }
        }

        public static void Info(string message)
        {
            Write("INFO", message);
        }

        public static void Error(string context, Exception exception)
        {
            if (exception == null) return;
            Write("ERROR", context + Environment.NewLine + exception);
        }

        public static IList<string> GetLogFiles()
        {
            try
            {
                if (!Directory.Exists(LogDirectory)) return new List<string>();
                return Directory.GetFiles(LogDirectory, "*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Select(Path.GetFileName)
                    .ToList();
            }
            catch
            {
                return new List<string>();
            }
        }

        public static string Read(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return "Select a log to view it.";
            string safeName = Path.GetFileName(fileName);
            if (!string.Equals(safeName, fileName, StringComparison.Ordinal)) return "The selected log name is invalid.";

            try
            {
                string path = Path.Combine(LogDirectory, safeName);
                if (!File.Exists(path)) return "This log is no longer available.";
                const int maximumCharacters = 180000;
                string contents = File.ReadAllText(path, Encoding.UTF8);
                return contents.Length <= maximumCharacters
                    ? contents
                    : "[Showing the most recent " + maximumCharacters + " characters.]" + Environment.NewLine + contents.Substring(contents.Length - maximumCharacters);
            }
            catch (Exception exception)
            {
                return "Unable to read this log: " + exception.Message;
            }
        }

        public static void ClearHistoricalLogs()
        {
            try
            {
                if (!Directory.Exists(LogDirectory)) return;
                foreach (string path in Directory.GetFiles(LogDirectory, "*.log"))
                {
                    if (!string.Equals(path, _currentLogPath, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                }
                Info("Historical diagnostic logs cleared by the user.");
            }
            catch (Exception exception)
            {
                Error("Unable to clear historical logs", exception);
                throw;
            }
        }

        private static void Write(string level, string message)
        {
            bool entered = false;
            try
            {
                entered = Monitor.TryEnter(SyncRoot, 100);
                if (!entered) return;
                Directory.CreateDirectory(LogDirectory);
                if (string.IsNullOrEmpty(_currentLogPath))
                {
                    _currentLogPath = Path.Combine(LogDirectory, "session-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".log");
                }

                string entry = DateTime.UtcNow.ToString("O") + " [" + level + "] " + (message ?? string.Empty) + Environment.NewLine;
                File.AppendAllText(_currentLogPath, entry, Encoding.UTF8);
            }
            catch
            {
                // Avoid recursive failures while reporting a failure.
            }
            finally
            {
                if (entered) Monitor.Exit(SyncRoot);
            }
        }

        private static void TrimHistory()
        {
            try
            {
                foreach (string path in Directory.GetFiles(LogDirectory, "*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .Skip(19))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Retention is best effort only.
            }
        }
    }
}
