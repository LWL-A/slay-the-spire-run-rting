using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Godot;

namespace MegaCrit.Sts2.Mods.DPS
{
    /// <summary>
    /// DPS 计分权重（乘区）配置。只管“怎么算分”，不管“满管阈值怎么定”。
    ///
    /// 读取格式：cfg / ini 风格，支持中文注释。
    /// - 以 '#' 或 ';' 开头的行视为注释
    /// - 支持 [weights] 分组；未写分组也会被读取
    /// - 键值对格式：key = value
    /// - value 支持小数
    /// </summary>
    public sealed class DpsWeights
    {
        // ===== 输出端 =====
        public decimal Damage_Direct = 1.0m;        // 直伤
        public decimal Damage_Poison = 1.0m;        // 毒伤（有效）
        public decimal Damage_Doom = 1.0m;          // 灾厄（有效）
        public decimal Damage_Support = 1.0m;       // 辅助增伤（SupportDamageDealt）

        // ===== 防护端 =====
        public decimal Protect_SelfBlock = 1.0m;    // 自保格挡
        public decimal Protect_SupportBlock = 1.5m; // 保护队友格挡
        public decimal Protect_Intercept = 2.0m;    // 拦截挡刀
        public decimal Protect_Prevented = 1.0m;    // 庇护减伤（减力/虚弱等减少的伤害）

        // ===== 辅助端 =====
        public decimal Support_Energy = 1.0m;       // 提供能量（按当前能效折算后的能量分）
        public decimal Support_Draw = 1.0m;         // 抽牌策应（TotalCardsDrawnForTeam）

        // 读取成功后，用于日志显示来源路径
        public string LoadedFromPath = "";

        public static DpsWeights Defaults() => new DpsWeights();

        public static DpsWeights LoadOrDefault(string cfgPath)
        {
            var w = Defaults();
            try
            {
                if (string.IsNullOrEmpty(cfgPath) || !File.Exists(cfgPath))
                    return w;

                var dict = ParseCfg(File.ReadAllLines(cfgPath));
                Apply(dict, w);
                w.LoadedFromPath = cfgPath;
                return w;
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Weights] 读取配置失败，使用默认权重。path={cfgPath} ex={ex}");
                return w;
            }
        }

        public static void EnsureCfgExists(string cfgPath)
        {
            try
            {
                if (string.IsNullOrEmpty(cfgPath) || File.Exists(cfgPath))
                    return;

                var dir = Path.GetDirectoryName(cfgPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(cfgPath, BuildDefaultCfgText(), Encoding.UTF8);
            }
            catch (Exception ex)
            {
                GD.PrintErr($"[DPS][Weights] 写入默认 cfg 失败（可忽略）。path={cfgPath} ex={ex}");
            }
        }

        private static Dictionary<string, string> ParseCfg(IEnumerable<string> lines)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            foreach (var raw in lines)
            {
                if (raw == null) continue;
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#") || line.StartsWith(";")) continue;

                if (line.StartsWith("[") && line.EndsWith("]") && line.Length >= 3)
                {
                    section = line.Substring(1, line.Length - 2).Trim();
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                var key = line.Substring(0, eq).Trim();
                var val = line.Substring(eq + 1).Trim();
                if (key.Length == 0) continue;

                // 允许写成 "weights.xxx" 或在 [weights] 下直接写 "xxx"
                string normalizedKey = key;
                if (!string.IsNullOrEmpty(section) && !key.Contains("."))
                    normalizedKey = $"{section}.{key}";

                dict[normalizedKey] = val;
            }
            return dict;
        }

        private static void Apply(Dictionary<string, string> dict, DpsWeights w)
        {
            // weights.*
            TryDec(dict, "weights.damage_direct", ref w.Damage_Direct);
            TryDec(dict, "weights.damage_poison", ref w.Damage_Poison);
            TryDec(dict, "weights.damage_doom", ref w.Damage_Doom);
            TryDec(dict, "weights.damage_support", ref w.Damage_Support);

            TryDec(dict, "weights.protect_self_block", ref w.Protect_SelfBlock);
            TryDec(dict, "weights.protect_support_block", ref w.Protect_SupportBlock);
            TryDec(dict, "weights.protect_intercept", ref w.Protect_Intercept);
            TryDec(dict, "weights.protect_prevented", ref w.Protect_Prevented);

            TryDec(dict, "weights.support_energy", ref w.Support_Energy);
            TryDec(dict, "weights.support_draw", ref w.Support_Draw);
        }

        private static void TryDec(Dictionary<string, string> dict, string key, ref decimal field)
        {
            if (!dict.TryGetValue(key, out var s) || string.IsNullOrEmpty(s))
                return;

            // 允许写 1,5 或 1.5；统一用 InvariantCulture 解析
            s = s.Replace(',', '.');
            if (decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
                field = v;
        }

        public string ToLogString()
        {
            return $"damage_direct={Damage_Direct} damage_poison={Damage_Poison} damage_doom={Damage_Doom} damage_support={Damage_Support} | " +
                   $"protect_self_block={Protect_SelfBlock} protect_support_block={Protect_SupportBlock} protect_intercept={Protect_Intercept} protect_prevented={Protect_Prevented} | " +
                   $"support_energy={Support_Energy} support_draw={Support_Draw}";
        }

        public static string BuildDefaultCfgText()
        {
            // 中文注释：让玩家能直接改；默认值对应当前代码中的既有乘区
            var sb = new StringBuilder();
            sb.AppendLine("# SlayDPSMod 权重（乘区）配置");
            sb.AppendLine("# 作用：只影响“怎么算分/每一类贡献值乘多少”。不影响能量条阈值（满管多少分）。");
            sb.AppendLine("# 写法：key = value");
            sb.AppendLine("# - 支持小数，比如 1.5");
            sb.AppendLine("# - 以 # 或 ; 开头的是注释");
            sb.AppendLine("# - 推荐在 [weights] 分组下改动");
            sb.AppendLine();
            sb.AppendLine("[weights]");
            sb.AppendLine("# ===== 输出端 =====");
            sb.AppendLine("damage_direct = 1.0      # 直伤");
            sb.AppendLine("damage_poison = 1.0      # 毒伤（有效）");
            sb.AppendLine("damage_doom = 1.0        # 灾厄（有效）");
            sb.AppendLine("damage_support = 1.0     # 辅助增伤（SupportDamageDealt）");
            sb.AppendLine();
            sb.AppendLine("# ===== 防护端 =====");
            sb.AppendLine("protect_self_block = 1.0     # 自保格挡");
            sb.AppendLine("protect_support_block = 1.5  # 保护队友格挡");
            sb.AppendLine("protect_intercept = 2.0      # 拦截挡刀");
            sb.AppendLine("protect_prevented = 1.0      # 庇护减伤（减力/虚弱等减少的伤害）");
            sb.AppendLine();
            sb.AppendLine("# ===== 辅助端 =====");
            sb.AppendLine("support_energy = 1.0     # 提供能量（按当前能效折算后的能量分，再乘该权重）");
            sb.AppendLine("support_draw = 1.0       # 抽牌策应（TotalCardsDrawnForTeam）");
            sb.AppendLine();
            sb.AppendLine("# 提示：配置缺字段会自动回退到默认值；写错也不会崩（会在 godot.log 打印错误并使用默认）。");
            return sb.ToString();
        }
    }
}

