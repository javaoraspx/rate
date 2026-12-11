using System;
using System.IO;
using System.Web.Script.Serialization;

namespace RateMonitor
{
    public class AppSettings
    {
        public string ServerUrl { get; set; }
        public string Token { get; set; }
        public string Pair { get; set; }
        public double TargetRate { get; set; }
        public int DisplayDigits { get; set; }
        public int PollInterval { get; set; }
        public int AlertCooldown { get; set; }
        public bool CheckUpdates { get; set; }
        public bool ShowFloating { get; set; }
        public bool FloatingTopMost { get; set; }
        public bool ShowTaskbarText { get; set; }
        public int TaskbarRightOffset { get; set; }
        public string SkippedVersion { get; set; }

        public static string SettingsDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RateMonitor"); }
        }

        public static string SettingsPath
        {
            get { return Path.Combine(SettingsDirectory, "settings.json"); }
        }

        public static string LogPath
        {
            get { return Path.Combine(SettingsDirectory, "app.log"); }
        }

        public AppSettings Clone()
        {
            return (AppSettings)MemberwiseClone();
        }

        public static AppSettings CreateDefault()
        {
            return new AppSettings
            {
                ServerUrl = "",
                Token = "",
                Pair = "USD_CNY",
                TargetRate = 0,
                DisplayDigits = 3,
                PollInterval = 10,
                AlertCooldown = 1800,
                CheckUpdates = true,
                ShowFloating = true,
                FloatingTopMost = true,
                ShowTaskbarText = true,
                TaskbarRightOffset = 260,
                SkippedVersion = ""
            };
        }

        public static AppSettings Load()
        {
            Directory.CreateDirectory(SettingsDirectory);
            if (!File.Exists(SettingsPath)) return CreateDefault();
            try
            {
                string json = File.ReadAllText(SettingsPath);
                AppSettings loaded = new JavaScriptSerializer().Deserialize<AppSettings>(json);
                if (loaded == null) return CreateDefault();
                if (loaded.DisplayDigits < 1 || loaded.DisplayDigits > 6) loaded.DisplayDigits = 3;
                bool hasFloating = json.IndexOf("ShowFloating", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!hasFloating)
                {
                    loaded.ShowFloating = true;
                    loaded.FloatingTopMost = true;
                }
                bool hasTaskbarText = json.IndexOf("ShowTaskbarText", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!hasTaskbarText) loaded.ShowTaskbarText = true;
                if (loaded.TaskbarRightOffset < 60 || loaded.TaskbarRightOffset > 1000) loaded.TaskbarRightOffset = 260;
                return loaded;
            }
            catch
            {
                return CreateDefault();
            }
        }

        public void Save()
        {
            Directory.CreateDirectory(SettingsDirectory);
            string temporary = SettingsPath + ".tmp";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this));
            if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
            File.Move(temporary, SettingsPath);
        }

        public static void Log(string message)
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
            }
            catch
            {
                // 日志失败不影响主流程
            }
        }
    }
}
