using System;
using System.Collections.Generic;
using Godot;

namespace MegaCrit.Sts2.Mods.DPS
{
    /// <summary>
    /// UI 本地化（跟随游戏语言）。
    /// - 读取 res://localization/zhs.json 与 res://localization/eng.json
    /// - 根据 TranslationServer.GetLocale() 自动选择
    /// </summary>
    public static class DpsLoc
    {
        private static string _loadedLang = "";
        private static Dictionary<string, string> _table = new(StringComparer.OrdinalIgnoreCase);

        public static string T(string key, string fallback)
        {
            EnsureLoaded();
            if (_table.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v))
                return v;
            return fallback;
        }

        public static string F(string key, string fallbackFormat, params object[] args)
        {
            string fmt = T(key, fallbackFormat);
            try { return string.Format(fmt, args); }
            catch { return string.Format(fallbackFormat, args); }
        }

        private static void EnsureLoaded()
        {
            string lang = DetectLang();
            if (string.Equals(_loadedLang, lang, StringComparison.OrdinalIgnoreCase) && _table.Count > 0)
                return;

            _loadedLang = lang;
            _table = LoadTable(lang);
        }

        private static string DetectLang()
        {
            try
            {
                // 例：zh_CN / en / en_US
                string locale = TranslationServer.GetLocale();
                if (!string.IsNullOrEmpty(locale) && locale.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                    return "zhs";
            }
            catch { }
            return "eng";
        }

        private static Dictionary<string, string> LoadTable(string lang)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = $"res://localization/{lang}.cfg";
                using var fa = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
                if (fa == null)
                {
                    GD.PrintErr($"[DPS][Loc] 未找到本地化文件：{path}（将使用 fallback 文案）");
                    return dict;
                }
                string text = fa.GetAsText();
                ParseCfgInto(text, dict);
                GD.Print($"[DPS][Loc] 已加载 UI 语言表：{lang} keys={dict.Count}");
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Loc] 加载失败（将使用 fallback 文案）。lang={lang} ex={ex}");
            }
            return dict;
        }

        private static void ParseCfgInto(string text, Dictionary<string, string> dict)
        {
            if (string.IsNullOrEmpty(text)) return;
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            foreach (var raw in lines)
            {
                if (raw == null) continue;
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) continue; // 允许分组，但我们不依赖

                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                var key = line.Substring(0, eq).Trim();
                var val = line.Substring(eq + 1).Trim();
                if (key.Length == 0) continue;

                // 支持行尾注释：value # comment / value ; comment
                int commentHash = val.IndexOf('#');
                int commentSemi = val.IndexOf(';');
                int cut = -1;
                if (commentHash >= 0) cut = commentHash;
                if (commentSemi >= 0) cut = cut < 0 ? commentSemi : Math.Min(cut, commentSemi);
                if (cut >= 0) val = val.Substring(0, cut).Trim();

                // 支持引号包裹
                if (val.Length >= 2 && ((val.StartsWith("\"") && val.EndsWith("\"")) || (val.StartsWith("'") && val.EndsWith("'"))))
                    val = val.Substring(1, val.Length - 2);

                // 支持 \n 转义
                val = val.Replace("\\n", "\n");

                dict[key] = val;
            }
        }
    }
}

