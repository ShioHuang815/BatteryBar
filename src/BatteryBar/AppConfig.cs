using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace BatteryBar
{
    /// <summary>Persisted preferences. Kept in %APPDATA%\BatteryBar\config.json.</summary>
    public sealed class AppConfig
    {
        public bool AutoStart;
        public int PollInterval;
        public bool Expanded;
        public bool HasPanelPosition;
        public int PanelX;
        public int PanelY;

        [ScriptIgnore]
        public string ConfigPath;

        public AppConfig()
        {
            AutoStart = true;
            PollInterval = 30;
            Expanded = false;
            HasPanelPosition = false;
            PanelX = 0;
            PanelY = 0;
        }

        public static string DataDirectory
        {
            get
            {
                string overrideDir = Environment.GetEnvironmentVariable("BATTERYBAR_DATA_DIR");
                if (!string.IsNullOrEmpty(overrideDir))
                {
                    return Path.GetFullPath(overrideDir);
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BatteryBar");
            }
        }

        public static string CacheDirectory
        {
            get
            {
                string overrideDir = Environment.GetEnvironmentVariable("BATTERYBAR_DATA_DIR");
                if (!string.IsNullOrEmpty(overrideDir))
                {
                    return Path.GetFullPath(overrideDir);
                }
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryBar");
            }
        }

        public static string LogPath
        {
            get { return Path.Combine(CacheDirectory, "logs", "app.log"); }
        }

        public static AppConfig Load()
        {
            string path = Path.Combine(DataDirectory, "config.json");
            AppConfig config = new AppConfig();
            config.ConfigPath = path;
            try
            {
                if (File.Exists(path))
                {
                    string text = File.ReadAllText(path, Encoding.UTF8);
                    JavaScriptSerializer serializer = new JavaScriptSerializer();
                    AppConfig loaded = serializer.Deserialize<AppConfig>(text);
                    if (loaded != null)
                    {
                        config.AutoStart = loaded.AutoStart;
                        config.PollInterval = NormalizeInterval(loaded.PollInterval);
                        config.HasPanelPosition = loaded.HasPanelPosition;
                        config.PanelX = loaded.PanelX;
                        config.PanelY = loaded.PanelY;
                        // Regular mode is always the compact taskbar strip. The
                        // optional panel is transient and never restored at launch.
                        config.Expanded = false;
                    }
                    config.ConfigPath = path;
                }
            }
            catch (Exception ex)
            {
                Log.Info("Config load failed; using defaults: " + ex.Message);
            }
            return config;
        }

        public void Save()
        {
            try
            {
                string path = string.IsNullOrEmpty(ConfigPath)
                    ? Path.Combine(DataDirectory, "config.json")
                    : ConfigPath;
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }
                JavaScriptSerializer serializer = new JavaScriptSerializer();
                string text = serializer.Serialize(this);
                string temp = path + ".tmp";
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(temp, path);
            }
            catch (Exception ex)
            {
                Log.Info("Config save failed: " + ex.Message);
            }
        }

        public static int NormalizeInterval(int value)
        {
            if (value == 15 || value == 30 || value == 60)
            {
                return value;
            }
            return 30;
        }
    }

    /// <summary>
    /// Per-user autostart through HKCU\...\Run. No elevation or service is needed.
    /// </summary>
    public static class StartupManager
    {
        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "BatteryBar";

        public static bool SetEnabled(bool enabled, string executablePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKeyPath))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    if (enabled)
                    {
                        if (string.IsNullOrEmpty(executablePath))
                        {
                            return false;
                        }
                        string command = "\"" + executablePath + "\" --autostart";
                        key.SetValue(ValueName, command, RegistryValueKind.String);
                    }
                    else
                    {
                        key.DeleteValue(ValueName, false);
                    }
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Info("Autostart update failed: " + ex.Message);
                return false;
            }
        }

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null)
                    {
                        return false;
                    }
                    object value = key.GetValue(ValueName);
                    return value != null && !string.IsNullOrEmpty(Convert.ToString(value));
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
