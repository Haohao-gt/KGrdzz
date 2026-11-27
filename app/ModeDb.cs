using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace WildsBuff
{
    /// <summary>
    /// 对局类型字典：MatchType(=BattleManager+0x50) → 模式名 / 总人数 / 每队人数 / 是否允许 AI。
    /// 数据由 work\02_scripts\gen_modes_json.py 从 configdata\levelconfigexport\*.json 编译而来，
    /// 落盘在 work\data\modes.json。查不到就返回 null，调用方退回原来的「人机局/真人局」判断。
    /// </summary>
    internal static class ModeDb
    {
        internal sealed class ModeInfo
        {
            public string Name = string.Empty;   // 中文模式名
            public string File = string.Empty;   // 配置文件名（chaosbrawl / newplayer …）
            public int Total;                    // 总人数
            public int PerTeam;                  // 每队人数
            public int Camps;                    // 队伍数
            public bool HasAI;                   // 是否允许 AI 填充

            /// <summary>3v3v3 / 9 人 这类紧凑描述。</summary>
            public string LayoutText()
            {
                if (PerTeam > 1 && Camps > 1)
                {
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < Camps; i++)
                    {
                        if (i > 0) sb.Append('v');
                        sb.Append(PerTeam.ToString(CultureInfo.InvariantCulture));
                    }
                    return sb.ToString();
                }
                return Total > 0 ? Total.ToString(CultureInfo.InvariantCulture) + "人" : string.Empty;
            }
        }

        private static readonly Dictionary<int, ModeInfo> Map = new Dictionary<int, ModeInfo>();

        public static int Count => Map.Count;

        public static void Load(string path)
        {
            Map.Clear();
            try
            {
                if (!File.Exists(path)) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                foreach (var kv in doc.RootElement.EnumerateObject())
                {
                    if (!int.TryParse(kv.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                        continue;
                    var v = kv.Value;
                    var m = new ModeInfo
                    {
                        Name = Str(v, "name"),
                        File = Str(v, "file"),
                        Total = Int(v, "total"),
                        PerTeam = Int(v, "perTeam"),
                        Camps = Int(v, "camps"),
                        HasAI = Bool(v, "hasAI"),
                    };
                    if (m.Name.Length > 0) Map[id] = m;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("modes.json 读取失败：" + ex.Message);
            }
        }

        public static ModeInfo Get(int matchType)
        {
            return Map.TryGetValue(matchType, out var m) ? m : null;
        }

        private static string Str(JsonElement e, string k)
        {
            return e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
        }

        private static int Int(JsonElement e, string k)
        {
            if (!e.TryGetProperty(k, out var v)) return 0;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n)) return n;
            return v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out int p) ? p : 0;
        }

        private static bool Bool(JsonElement e, string k)
        {
            if (!e.TryGetProperty(k, out var v)) return false;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n != 0;
        }
    }
}
