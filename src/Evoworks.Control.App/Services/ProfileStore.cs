using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using Evoworks.Control.Models;

namespace Evoworks.Control.Services
{
    public sealed class ProfileStore
    {
        private readonly string _path;

        public ProfileStore()
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EVOWORKS Control");
            _path = Path.Combine(directory, "profiles.json");
        }

        public IList<Profile> Load()
        {
            if (!File.Exists(_path))
            {
                return DefaultProfiles();
            }

            try
            {
                using (FileStream stream = File.OpenRead(_path))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<Profile>));
                    return (List<Profile>)serializer.ReadObject(stream);
                }
            }
            catch (Exception)
            {
                return DefaultProfiles();
            }
        }

        public void Save(IList<Profile> profiles)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            using (FileStream stream = File.Create(_path))
            {
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(List<Profile>));
                serializer.WriteObject(stream, new List<Profile>(profiles));
            }
        }

        private static IList<Profile> DefaultProfiles()
        {
            return new List<Profile>
            {
                new Profile { Name = "Desktop", ApplicationProcess = string.Empty, LightingPreset = "Calm" },
                new Profile { Name = "Gaming", ApplicationProcess = string.Empty, LightingPreset = "Reactive" },
                new Profile { Name = "Creative", ApplicationProcess = string.Empty, LightingPreset = "Focus" }
            };
        }
    }
}
