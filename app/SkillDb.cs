using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace WildsBuff
{
    internal sealed class Skill
    {
        public int Id;
        public int Cfg;
        public string Name;
        public string Cat;
        public int Lv;
        public string Icon;
    }

    /// <summary>
    /// 技能表。原来在 server.py 里是模块级的三份索引（SKILLS / BY_ID / BY_CFG），
    /// 这里原样搬过来，保证 /api/skills 返回的条目、顺序、去重规则完全一致。
    /// </summary>
    internal static class SkillDb
    {
        static readonly Dictionary<string, string> AliasMap = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "宝藏", "磁铁" },
            { "滑步", "双重撞击" },
        };

        static readonly Dictionary<string, int> CatRank = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            { "随机BUFF", 0 },
            { "主动技能", 1 },
            { "特殊/局外", 2 },
        };

        public static readonly List<Skill> Skills = new List<Skill>();
        public static readonly Dictionary<int, Skill> ById = new Dictionary<int, Skill>();
        public static readonly Dictionary<int, Skill> ByCfg = new Dictionary<int, Skill>();
        public static readonly HashSet<int> CfgSet = new HashSet<int>();
        public static int[] SortedCfgs = Array.Empty<int>();

        public static int Rank(string cat)
        {
            int r;
            return CatRank.TryGetValue(cat ?? string.Empty, out r) ? r : 9;
        }

        public static string AliasName(string name)
        {
            if (string.IsNullOrEmpty(name)) return name ?? string.Empty;
            foreach (var kv in AliasMap)
            {
                if (name.StartsWith(kv.Key, StringComparison.Ordinal))
                    return kv.Value + name.Substring(kv.Key.Length);
            }
            return name;
        }

        public static string IconFor(string iconDir, int cfg)
        {
            try
            {
                if (File.Exists(Path.Combine(iconDir, cfg + ".png"))) return "/icons/" + cfg + ".png";
            }
            catch { }
            return string.Empty;
        }

        public static void Load(string csvPath, string iconDir)
        {
            Skills.Clear();
            ById.Clear();
            ByCfg.Clear();
            CfgSet.Clear();

            var best = new Dictionary<int, Skill>();
            var order = new List<int>();

            foreach (var row in ReadCsv(csvPath))
            {
                string idText, name, cat, cfgText, lvText;
                if (!row.TryGetValue("技能ID", out idText)) continue;
                if (!row.TryGetValue("配置ID", out cfgText)) continue;
                if (!row.TryGetValue("名称", out name)) name = string.Empty;
                if (!row.TryGetValue("分类", out cat)) cat = string.Empty;
                if (!row.TryGetValue("等级", out lvText)) lvText = string.Empty;

                int id, cfg, lv;
                if (!int.TryParse(idText.Trim(), out id)) continue;
                if (!int.TryParse(cfgText.Trim(), out cfg)) continue;
                if (!int.TryParse((lvText ?? string.Empty).Trim(), out lv)) lv = 0;

                var s = new Skill
                {
                    Id = id,
                    Cfg = cfg,
                    Name = AliasName(name),
                    Cat = cat,
                    Lv = lv,
                };

                Skill old;
                if (!best.TryGetValue(cfg, out old))
                {
                    best[cfg] = s;
                    order.Add(cfg);
                }
                else if (Rank(s.Cat) < Rank(old.Cat))
                {
                    best[cfg] = s;   // 分类优先级更高的一条顶替旧条目，位置不变
                }
            }

            foreach (int cfg in order)
            {
                var s = best[cfg];
                s.Icon = IconFor(iconDir, cfg);
                Skills.Add(s);
                ById[s.Id] = s;
            }

            foreach (var s in Skills)
            {
                Skill old;
                if (!ByCfg.TryGetValue(s.Cfg, out old)
                    || (old.Cat != "随机BUFF" && s.Cat == "随机BUFF"))
                {
                    ByCfg[s.Cfg] = s;
                }
            }

            foreach (int cfg in ByCfg.Keys) CfgSet.Add(cfg);

            var arr = new int[CfgSet.Count];
            CfgSet.CopyTo(arr);
            Array.Sort(arr);
            SortedCfgs = arr;
        }

        /// <summary>逐行读 CSV，第一行当表头建列名索引。带引号字段的转义按 RFC4180 处理。</summary>
        static IEnumerable<Dictionary<string, string>> ReadCsv(string path)
        {
            var rows = new List<Dictionary<string, string>>();
            string text;
            try { text = File.ReadAllText(path, Encoding.UTF8); }
            catch { return rows; }

            string[] header = null;
            foreach (var cols in SplitCsv(text))
            {
                if (header == null)
                {
                    header = cols;
                    for (int i = 0; i < header.Length; i++) header[i] = header[i].Trim();
                    continue;
                }
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                for (int i = 0; i < header.Length; i++)
                    d[header[i]] = i < cols.Length ? cols[i] : string.Empty;
                rows.Add(d);
            }
            return rows;
        }

        static List<string[]> SplitCsv(string text)
        {
            var rows = new List<string[]>();
            var cur = new List<string>();
            var sb = new StringBuilder();
            bool quoted = false;
            bool any = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                        else quoted = false;
                    }
                    else sb.Append(c);
                    continue;
                }
                if (c == '"') { quoted = true; any = true; }
                else if (c == ',') { cur.Add(sb.ToString()); sb.Clear(); any = true; }
                else if (c == '\r') { }
                else if (c == '\n')
                {
                    cur.Add(sb.ToString());
                    sb.Clear();
                    rows.Add(cur.ToArray());
                    cur.Clear();
                    any = false;
                }
                else { sb.Append(c); any = true; }
            }
            if (any || sb.Length > 0 || cur.Count > 0)
            {
                cur.Add(sb.ToString());
                rows.Add(cur.ToArray());
            }
            return rows;
        }
    }
}
