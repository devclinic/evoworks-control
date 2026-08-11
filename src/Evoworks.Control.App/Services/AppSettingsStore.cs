using System;
using System.IO;
using System.Runtime.Serialization.Json;
using Evoworks.Control.Models;

namespace Evoworks.Control.Services
{
    public sealed class AppSettingsStore
    {
        private readonly string _path;

        public AppSettingsStore()
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EVOWORKS Control");
            _path = Path.Combine(directory, "settings.json");
        }

        public AppSettings Load()
        {
            if (!File.Exists(_path)) return new AppSettings();

            try
            {
                using (FileStream stream = File.OpenRead(_path))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppSettings));
                    AppSettings settings = serializer.ReadObject(stream) as AppSettings;
                    if (settings == null || (settings.CloseBehavior != AppSettings.MinimizeToTray && settings.CloseBehavior != AppSettings.ExitApplication))
                    {
                        return new AppSettings();
                    }

                    return settings;
                }
            }
            catch (Exception)
            {
                // A broken preferences file must never stop the keyboard
                // companion from launching. The next save replaces it.
                return new AppSettings();
            }
        }

        public void Save(AppSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            string directory = Path.GetDirectoryName(_path);
            Directory.CreateDirectory(directory);
            string temporaryPath = _path + ".tmp";

            try
            {
                using (FileStream stream = File.Create(temporaryPath))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppSettings));
                    serializer.WriteObject(stream, settings);
                }

                if (File.Exists(_path))
                {
                    try
                    {
                        File.Replace(temporaryPath, _path, null);
                    }
                    catch (PlatformNotSupportedException)
                    {
                        File.Copy(temporaryPath, _path, true);
                        File.Delete(temporaryPath);
                    }
                    catch (IOException)
                    {
                        File.Copy(temporaryPath, _path, true);
                        File.Delete(temporaryPath);
                    }
                }
                else
                {
                    File.Move(temporaryPath, _path);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }
    }
}
