using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace AIStudioVoiceTyper
{
    public sealed class HotkeyPreset
    {
        public string Id;
        public string Label;
        public string Mode; // "toggle" or "hold"
        public string ShortKey;

        public HotkeyPreset(string id, string label, string mode, string shortKey)
        {
            Id = id;
            Label = label;
            Mode = mode;
            ShortKey = shortKey;
        }
    }

    public sealed class HistoryItem
    {
        public double ts;
        public string text;
        public string target;
        public int ai_ms;
        public int paste_ms;
    }

    public sealed class AppConfig
    {
        public int port;
        public string hotkey_preset;
        public string typing_method; // "clipboard" or "unicode"
        public int settle_ms;        // 35 (Ultra), 80 (Balanced), 180 (Safe)
        public bool add_trailing_space;
        public bool keep_in_clipboard;
        public bool sound_feedback;
        public bool always_show_pill;
        public bool auto_wake_window;
        public bool stealth_mode;
        public bool wake_word_enabled;
        public int hud_x;
        public int hud_y;

        public AppConfig()
        {
            port = 47821;
            hotkey_preset = "ctrl_alt_v";
            typing_method = "clipboard";
            settle_ms = 35;
            add_trailing_space = true;
            keep_in_clipboard = false;
            sound_feedback = true;
            always_show_pill = false;
            auto_wake_window = false;
            stealth_mode = true;
            wake_word_enabled = true;
            hud_x = -1;
            hud_y = -1;
        }
    }

    public static class ConfigStore
    {
        public const string AppName = "VoiceNest";
        public const string RunRegKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunRegValue = "VoiceNest";
        private const string LegacyRunRegValue = "AIStudioVoiceTyper";

        public static readonly HotkeyPreset[] Presets = new HotkeyPreset[]
        {
            new HotkeyPreset("ctrl_alt_v", "Ctrl + Alt + V (Toggle)", "toggle", "Ctrl+Alt+V"),
            new HotkeyPreset("ctrl_shift_space", "Ctrl + Shift + Space (Toggle)", "toggle", "Ctrl+Shift+Space"),
            new HotkeyPreset("f9_toggle", "F9 (Toggle)", "toggle", "F9"),
            new HotkeyPreset("ralt_hold", "Right Alt (Hold to Talk)", "hold", "Right Alt"),
            new HotkeyPreset("capslock_hold", "CapsLock (Hold to Talk)", "hold", "CapsLock"),
            new HotkeyPreset("f9_hold", "F9 (Hold to Talk)", "hold", "F9"),
            new HotkeyPreset("f8_hold", "F8 (Hold to Talk)", "hold", "F8"),
        };

        public static HotkeyPreset GetPreset(string id)
        {
            for (int i = 0; i < Presets.Length; i++)
            {
                if (string.Equals(Presets[i].Id, id, StringComparison.OrdinalIgnoreCase))
                    return Presets[i];
            }
            return Presets[0];
        }

        public static string GetConfigDir()
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "AIStudioVoiceTyper");
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public static AppConfig LoadConfig()
        {
            AppConfig cfg = new AppConfig();
            string path = Path.Combine(GetConfigDir(), "config.json");
            if (!File.Exists(path)) return cfg;
            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> dict = ser.Deserialize<Dictionary<string, object>>(raw);
                if (dict != null)
                {
                    if (dict.ContainsKey("port") && dict["port"] != null) cfg.port = Convert.ToInt32(dict["port"]);
                    if (dict.ContainsKey("hotkey_preset") && dict["hotkey_preset"] != null) cfg.hotkey_preset = Convert.ToString(dict["hotkey_preset"]);
                    if (dict.ContainsKey("typing_method") && dict["typing_method"] != null) cfg.typing_method = Convert.ToString(dict["typing_method"]);
                    if (dict.ContainsKey("settle_ms") && dict["settle_ms"] != null) cfg.settle_ms = Math.Max(15, Math.Min(350, Convert.ToInt32(dict["settle_ms"])));
                    if (dict.ContainsKey("add_trailing_space") && dict["add_trailing_space"] != null) cfg.add_trailing_space = Convert.ToBoolean(dict["add_trailing_space"]);
                    if (dict.ContainsKey("keep_in_clipboard") && dict["keep_in_clipboard"] != null) cfg.keep_in_clipboard = Convert.ToBoolean(dict["keep_in_clipboard"]);
                    if (dict.ContainsKey("sound_feedback") && dict["sound_feedback"] != null) cfg.sound_feedback = Convert.ToBoolean(dict["sound_feedback"]);
                    if (dict.ContainsKey("always_show_pill") && dict["always_show_pill"] != null) cfg.always_show_pill = Convert.ToBoolean(dict["always_show_pill"]);
                    if (dict.ContainsKey("auto_wake_window") && dict["auto_wake_window"] != null) cfg.auto_wake_window = Convert.ToBoolean(dict["auto_wake_window"]);
                    if (dict.ContainsKey("stealth_mode") && dict["stealth_mode"] != null) cfg.stealth_mode = Convert.ToBoolean(dict["stealth_mode"]);
                    if (dict.ContainsKey("wake_word_enabled") && dict["wake_word_enabled"] != null) cfg.wake_word_enabled = Convert.ToBoolean(dict["wake_word_enabled"]);
                    if (dict.ContainsKey("hud_x") && dict["hud_x"] != null) cfg.hud_x = Convert.ToInt32(dict["hud_x"]);
                    if (dict.ContainsKey("hud_y") && dict["hud_y"] != null) cfg.hud_y = Convert.ToInt32(dict["hud_y"]);
                }
            }
            catch { }
            return cfg;
        }

        public static void SaveConfig(AppConfig cfg)
        {
            try
            {
                string path = Path.Combine(GetConfigDir(), "config.json");
                string tmp = path + ".tmp";
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string json = ser.Serialize(cfg);
                File.WriteAllText(tmp, json, Encoding.UTF8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        public static List<HistoryItem> LoadHistory()
        {
            List<HistoryItem> list = new List<HistoryItem>();
            string path = Path.Combine(GetConfigDir(), "history.json");
            if (!File.Exists(path)) return list;
            try
            {
                string raw = File.ReadAllText(path, Encoding.UTF8);
                JavaScriptSerializer ser = new JavaScriptSerializer();
                List<HistoryItem> parsed = ser.Deserialize<List<HistoryItem>>(raw);
                if (parsed != null)
                {
                    for (int i = 0; i < parsed.Count && i < 50; i++)
                    {
                        if (parsed[i] != null && !string.IsNullOrEmpty(parsed[i].text))
                            list.Add(parsed[i]);
                    }
                }
            }
            catch { }
            return list;
        }

        public static void SaveHistory(List<HistoryItem> items)
        {
            try
            {
                string path = Path.Combine(GetConfigDir(), "history.json");
                string tmp = path + ".tmp";
                List<HistoryItem> trimmed = items.Count > 50 ? items.GetRange(0, 50) : items;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                File.WriteAllText(tmp, ser.Serialize(trimmed), Encoding.UTF8);
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegKey, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunRegValue);
                    return val != null && !string.IsNullOrEmpty(val.ToString());
                }
            }
            catch { return false; }
        }

        public static void SetAutoStart(bool enabled, string exePath)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegKey, true))
                {
                    if (key == null) return;
                    key.DeleteValue(LegacyRunRegValue, false);
                    if (enabled)
                        key.SetValue(RunRegValue, "\"" + exePath + "\"");
                    else
                        key.DeleteValue(RunRegValue, false);
                }
            }
            catch { }
        }
    }
}
