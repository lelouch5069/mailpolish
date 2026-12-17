using System;
using System.IO;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MailPolishDesktop
{
    public class AppSettings
    {
        public string ApiKey = "";
        public string BaseUrl = "https://api.deepseek.com";
        public string Model = "deepseek-flash";
        public bool RewriteThinking = false; // 默认极速直出（0.4-1.2s）；可随时在浮窗右下角一键切「轻思考」
        public int PerfSchemaVersion = 0;
        public string Variant = "US";
        public string About = "";
        public string Terms = "PO, ETA, ETD, FOB, CIF, DDP, DC, BOL, B/L, ASN, SKU, FCL, LCL, reefer, cold chain, pallet, case pack, demurrage, detention";
        public bool LiveEnabled = true;
        public bool AutoPrePolish = true;       // 写完停顿后静默预润色，Alt+Enter 或单击零等待替换
        public int PauseMs = 1800;
        public int DailyCap = 500;
        public string Theme = "light"; // light | dark
        public bool AlwaysShowOrb = false;
        public bool SelectionBarEnabled = true;      // 划词选中后在上方显示轻量快捷条
        public bool SelectionHoverAutoPolish = true; // 鼠标停在选中文字上满 0.6 秒自动弹出修改建议
        public bool DoubleCopyTrigger = true;        // DeepL 风格：选中后连按两下 Ctrl+C+C 直接弹出改写
        public string LastDirection = "multi";
        public string LastScenario = "auto";
        public string LastStrength = "deep";
        // 默认锚定在邮件编辑区右上角空白处（紧邻你的回复内容，告别长距离拖鼠标到底部）
        public string DockAnchor = "top_right"; // top_right | bottom_right
        public double DockOffsetX = -18;
        public double DockOffsetY = 10;
    }

    public class UsageStats
    {
        public string Day = "";
        public int Calls = 0;
        public double Cost = 0;
        public string Month = "";
        public int MonthCalls = 0;
        public double MonthCost = 0;
    }

    public static class SettingsStore
    {
        private static readonly string AppDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MailPolishDesktop");
        private static readonly string SettingsPath = Path.Combine(AppDir, "settings.json");
        private static readonly string UsagePath = Path.Combine(AppDir, "usage.json");
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        public static AppSettings Load()
        {
            var def = new AppSettings { PerfSchemaVersion = 1 };
            try
            {
                if (!File.Exists(SettingsPath)) return def;
                var raw = File.ReadAllText(SettingsPath);
                var loaded = Json.Deserialize<AppSettings>(raw);
                if (loaded == null) return def;
                bool needSave = false;
                if (loaded.PerfSchemaVersion < 1)
                {
                    // 平滑迁移到极速直出模式（仍可随时在浮窗右下角 1 键切回「轻思考」）
                    loaded.RewriteThinking = false;
                    loaded.PerfSchemaVersion = 1;
                    needSave = true;
                }
                if (string.IsNullOrWhiteSpace(loaded.BaseUrl)) loaded.BaseUrl = def.BaseUrl;
                if (string.IsNullOrWhiteSpace(loaded.Model)) loaded.Model = def.Model;
                if (string.IsNullOrWhiteSpace(loaded.Variant)) loaded.Variant = "US";
                if (loaded.PauseMs < 800 || loaded.PauseMs > 10000) loaded.PauseMs = 1800;
                if (loaded.DailyCap < 10 || loaded.DailyCap > 10000) loaded.DailyCap = 500;
                if (string.IsNullOrWhiteSpace(loaded.Theme)) loaded.Theme = "light";
                if (string.IsNullOrWhiteSpace(loaded.LastDirection)) loaded.LastDirection = "multi";
                if (string.IsNullOrWhiteSpace(loaded.LastScenario)) loaded.LastScenario = "auto";
                if (string.IsNullOrWhiteSpace(loaded.LastStrength)) loaded.LastStrength = "deep";
                // 旧版 settings.json 无 DockAnchor 字段时，自动平滑迁移到右上角默认停靠
                if (string.IsNullOrWhiteSpace(loaded.DockAnchor))
                {
                    loaded.DockAnchor = "top_right";
                    loaded.DockOffsetX = -18;
                    loaded.DockOffsetY = 10;
                    needSave = true;
                }
                if (needSave) Save(loaded);
                return loaded;
            }
            catch
            {
                return def;
            }
        }

        public static void Save(AppSettings s)
        {
            try
            {
                if (!Directory.Exists(AppDir)) Directory.CreateDirectory(AppDir);
                File.WriteAllText(SettingsPath, Json.Serialize(s));
            }
            catch { }
        }

        public static UsageStats LoadUsage()
        {
            string day = DateTime.Now.ToString("yyyy-MM-dd");
            string month = DateTime.Now.ToString("yyyy-MM");
            var u = new UsageStats { Day = day, Month = month };
            try
            {
                if (File.Exists(UsagePath))
                {
                    var loaded = Json.Deserialize<UsageStats>(File.ReadAllText(UsagePath));
                    if (loaded != null) u = loaded;
                }
            }
            catch { }
            if (u.Day != day) { u.Day = day; u.Calls = 0; u.Cost = 0; }
            if (u.Month != month) { u.Month = month; u.MonthCalls = 0; u.MonthCost = 0; }
            return u;
        }

        public static UsageStats RecordUsage(double cost)
        {
            var u = LoadUsage();
            u.Calls += 1;
            u.Cost += cost;
            u.MonthCalls += 1;
            u.MonthCost += cost;
            try
            {
                if (!Directory.Exists(AppDir)) Directory.CreateDirectory(AppDir);
                File.WriteAllText(UsagePath, Json.Serialize(u));
            }
            catch { }
            return u;
        }

        private const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "MailPolishDesktop";

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegKey, false))
                {
                    if (key == null) return false;
                    var val = key.GetValue(RunValueName) as string;
                    return !string.IsNullOrEmpty(val);
                }
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enable, string exePath)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunRegKey, true))
                {
                    if (key == null) return;
                    if (enable && !string.IsNullOrEmpty(exePath))
                        key.SetValue(RunValueName, "\"" + exePath + "\"");
                    else
                        key.DeleteValue(RunValueName, false);
                }
            }
            catch { }
        }
    }
}
