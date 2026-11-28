using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace KGrdzz
{
    /// <summary>
    /// 无界面自检：把宿主真在用的 GameMemory 代码路径直接跑一遍，
    /// 结果写 work/04_logs/selftest.log（GUI 子系统进程控制台不可靠）。
    /// 用法：
    ///   KGrdzz.exe --selftest read
    ///   KGrdzz.exe --selftest pull --dir 6 --dist 40 --seconds 3
    ///   KGrdzz.exe --selftest item
    ///   KGrdzz.exe --selftest additem --skill 1234 --amount 1
    /// </summary>
    static class Headless
    {
        static readonly StringBuilder Report = new StringBuilder();
        static string _logPath;

        static void Say(string line)
        {
            string s = DateTime.Now.ToString("HH:mm:ss.fff") + "  " + line;
            Report.AppendLine(s);
            try { if (_logPath != null) File.AppendAllText(_logPath, s + Environment.NewLine, Encoding.UTF8); } catch { }
            try { Console.WriteLine(s); } catch { }
        }

        public static int Run(string[] args)
        {
            string root = Host.RootDir;
            string dir = Path.Combine(root, "work", "04_logs");
            try { Directory.CreateDirectory(dir); } catch { }
            _logPath = Path.Combine(dir, "selftest.log");
            try { File.WriteAllText(_logPath, string.Empty, Encoding.UTF8); } catch { }

            string sub = args.Length > 1 ? args[1].ToLowerInvariant() : "read";
            var opt = Parse(args, 2);

            Say("=== 自检 " + sub + " ===");

            // 发布包验签：不碰游戏，只看这份文件是不是官方签的那一份（打包脚本会跑这个）
            if (sub == "guard")
            {
                string guardDetail;
                BuildKind kind = Guard.Inspect(root, out guardDetail);
                Say("kind=" + kind + "  detail=" + guardDetail);
                string tool;
                Say(Guard.ReverseToolPresent(out tool) ? "反调试命中：" + tool : "反调试：无异常");
                return kind == BuildKind.Official ? 0 : 3;
            }

            GameMemory gm = GameMemory.Instance;
            gm.RootDir = root;

            string msg;
            if (!gm.Connect(out msg))
            {
                Say("连接失败：" + msg);
                return 2;
            }
            Say("连接成功：" + msg);

            uint bm = gm.BattleManager();
            int state = bm == 0 ? -1 : (int)gm.U32(bm + 0x090);
            Say(string.Format(CultureInfo.InvariantCulture, "对局 bm={0:X8} state={1}", bm, state));
            if (state != 2)
                Say("[注意] state != 2，当前不在对局中，写操作会失败或无效");

            int rc;
            switch (sub)
            {
                case "read": rc = DoRead(gm); break;
                case "pull": rc = DoPull(gm, opt); break;
                case "item": rc = DoItem(gm); break;
                case "itemstate": rc = DoItemState(gm); break;
                case "ring": rc = DoRing(gm, opt); break;
                case "items": rc = DoItems(); break;
                // 开关清单自检：--selftest switches（确认前端能拿到哪些开关）
                case "switches":
                {
                    Say("=== 开关清单 ===");
                    int n = 0;
                    foreach (var s in GameMemory.SwitchList)
                    {
                        Say(string.Format(CultureInfo.InvariantCulture,
                            "  {0,-14} {1,-12} impl={2}", s.Key, s.Label, s.Impl));
                        n++;
                    }
                    Say("共 " + n + " 个开关");
                    Say("=== 结束 rc=0 ===");
                    rc = 0;
                    break;
                }
                // 跳板字节自检（不碰游戏）：--selftest stub
                case "stub":
                {
                    uint stub = 0x20000000, ctrl = stub + 0xF00;
                    uint logic = gm.LogicBase != 0 ? gm.LogicBase : 0x6AB10000;
                    byte[] body = GameMemory.SkillPickStubPreview(stub, ctrl, logic);
                    var sb = new System.Text.StringBuilder();
                    for (int i = 0; i < body.Length; i++)
                        sb.Append(body[i].ToString("X2", CultureInfo.InvariantCulture));
                    Say(string.Format(CultureInfo.InvariantCulture,
                        "stub origin={0:X8} control={1:X8} logic={2:X8} len={3}", stub, ctrl, logic, body.Length));
                    Say("hex=" + sb);
                    Say("site jump=" + System.BitConverter.ToString(GameMemory.SkillPickJumpPreview(logic + 0x7B0D5, stub)));
                    Say("=== 结束 rc=0 ===");
                    rc = 0;
                    break;
                }
                // 开关自检：--selftest switch --key item_interval --on 1

                case "switch":
                {
                    string key = opt.ContainsKey("key") ? opt["key"] : "item_interval";
                    bool on = GetInt(opt, "on", 1) != 0;
                    string smsg;
                    bool ok = gm.SetSwitch(key, on, out smsg);
                    Say((ok ? "开关成功：" : "开关失败：") + smsg);
                    rc = ok ? 0 : 6;
                    break;
                }
                // 同进程内装/卸一次跳板，验证“写魔数 → 诊断能认出自家页 → 关掉后还原原字节”。
                case "hold":
                {
                    string smsg;
                    Say("开启：" + gm.SetSwitch("item_interval", true, out smsg) + " · " + smsg);
                    Say(gm.DiagnoseStubs());
                    System.Threading.Thread.Sleep(1200);
                    Say("关闭：" + gm.SetSwitch("item_interval", false, out smsg) + " · " + smsg);
                    Say(gm.DiagnoseStubs());
                    rc = 0;
                    break;
                }
                case "diff":
                {
                    uint bmd = bm == 0 ? gm.BattleManager() : bm;
                    if (GetInt(opt, "ent", 0) != 0) bmd = gm.Entity();
                    byte[] a = gm.Read(bmd, 0x800), b = null;
                    System.Threading.Thread.Sleep(2000);
                    b = gm.Read(bmd, 0x800);
                    if (a == null || b == null) { Say("bm 读取失败"); rc = 3; break; }
                    int n = 0;
                    for (int i = 0; i + 4 <= a.Length; i += 4)
                    {
                        if (BitConverter.ToUInt32(a, i) == BitConverter.ToUInt32(b, i)) continue;
                        if (n++ < 14) Say(string.Format(CultureInfo.InvariantCulture,
                            "bm+{0:X3}: {1:X8} -> {2:X8}", i,
                            BitConverter.ToUInt32(a, i), BitConverter.ToUInt32(b, i)));
                    }
                    Say("2 秒内变化 dword 数=" + n + " / " + (a.Length / 4));
                    rc = 0;
                    break;
                }
                case "disptest":
                {
                    string dmsg;
                    Say("安装：" + gm.InstallDispatchForTest(out dmsg) + " · " + dmsg);
                    for (int i = 0; i < 40; i++)
                    {
                        System.Threading.Thread.Sleep(250);
                        Say(i.ToString("00") + " " + gm.ProbeDispatch());
                    }
                    rc = 0;
                    break;
                }
                case "stat": rc = DoStat(gm); break;
                // 无限选BUFF 验收：--selftest endless [--on 1 --seconds 20]
                case "endless": rc = DoEndless(gm, opt); break;
                // 技能槽位补丁自检：--selftest slots [--want 12]
                case "slots": rc = DoSlots(gm, opt); break;
                // 远程扩容 stub 字节自检（不执行）：--selftest slotstub [--want 20]
                case "slotstub":
                    Say("stub：" + gm.SlotStubHex(Math.Max(1, GetInt(opt, "want", 2))));
                    rc = 0;
                    break;
                // 远程 push_back 通路自检（在目标进程里造空 vector 追加）：--selftest slotpush [--want 3]
                case "slotpush":
                    Say("slotpush：" + gm.SlotVectorSelfTest(GetInt(opt, "want", 3)));
                    rc = 0;
                    break;
                // 数值项写入通路自检：--selftest write --key deaths --val -9999
                case "write":
                {
                    string key = opt.ContainsKey("key") ? opt["key"] : "kills";
                    double val = GetFloat(opt, "val", 0);
                    string wmsg;
                    bool ok = gm.WriteVal(key, val, out wmsg);
                    Say((ok ? "写入成功：" : "写入失败：") + wmsg);
                    rc = ok ? 0 : 5;
                    break;
                }
                case "additem": rc = DoAddItem(gm, opt); break;
                // 玩家持续策略自检：--selftest pmode --mode revive --on 1 [--keys 1,2] [--value 100]
                case "pmode":
                {
                    string mode = opt.ContainsKey("mode") ? opt["mode"] : "revive";
                    bool on = GetInt(opt, "on", 1) != 0;
                    var pkeys = new List<int>();
                    string raw = opt.ContainsKey("keys") ? opt["keys"] : string.Empty;
                    foreach (var part in raw.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        int k;
                        if (int.TryParse(part, out k)) pkeys.Add(k);
                    }
                    if (pkeys.Count == 0)
                        foreach (var p in gm.Players()) if (!p.Me) pkeys.Add(p.Key);
                    int? pval = opt.ContainsKey("value") ? (int?)GetInt(opt, "value", 0) : null;
                    string pmsg;
                    bool pok = gm.SetPlayerMode(pkeys.ToArray(), mode, on, pval, out pmsg);
                    Say("pmode " + mode + (on ? " on" : " off") + " -> " + (pok ? "成功" : "失败") + " · " + pmsg);
                    rc = pok ? 0 : 6;
                    break;
                }
                case "stubs":
                    foreach (var line in gm.DiagnoseStubs().Split('\n'))
                        Say(line.TrimEnd('\r'));
                    rc = 0; break;
                case "reclaim":
                    gm.ReclaimOwnStubsForTest();
                    rc = 0; break;
                default:
                    Say("未知子命令：" + sub);
                    return 1;
            }
            Say("=== 结束 rc=" + rc + " ===");
            return rc;
        }

        static Dictionary<string, string> Parse(string[] args, int from)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = from; i < args.Length; i++)
            {
                string a = args[i];
                if (!a.StartsWith("--", StringComparison.Ordinal)) continue;
                string k = a.Substring(2);
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    d[k] = args[++i];
                else
                    d[k] = "1";
            }
            return d;
        }

        static int GetInt(Dictionary<string, string> o, string k, int def)
        {
            string v;
            int n;
            return o.TryGetValue(k, out v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : def;
        }

        static float GetFloat(Dictionary<string, string> o, string k, float def)
        {
            string v;
            float n;
            return o.TryGetValue(k, out v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? n : def;
        }

        // Skill/item ids exceed float32's 24-bit mantissa (252010020 would round to
        // 252010016 and be rejected as an unknown kind), so id arguments are read as
        // double exactly like the JSON bridge does.
        static double GetDouble(Dictionary<string, string> o, string k, double def)
        {
            string v;
            double n;
            return o.TryGetValue(k, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out n) ? n : def;
        }

        static int DoRead(GameMemory gm)
        {
            uint hero = gm.Entity();
            Say(string.Format(CultureInfo.InvariantCulture, "hero={0:X8}", hero));
            var ps = gm.Players();
            Say("players=" + ps.Count);
            float hx = 0, hy = 0;
            foreach (var p in ps)
            {
                if (!p.Me) continue;
                hx = p.X; hy = p.Y;
            }
            foreach (var p in ps)
            {
                double d = Math.Sqrt((p.X - hx) * (p.X - hx) + (p.Y - hy) * (p.Y - hy));
                // 昵称/角色/皮肤一并输出：玩家页这两列的取值正确性靠这条日志复核。
                Say(string.Format(CultureInfo.InvariantCulture,
                    "#{0} ent={1:X8} hp={2}/{3} camp={4} score={5} pos=({6:0.00},{7:0.00}) dist={8:0.00}{9} {10} nick={11} char={12} skin={13} alive={14}",
                    p.Key, p.Ent, p.Hp, p.HpMax, p.Camp, p.Score, p.X, p.Y, d, p.Me ? " <me>" : "", p.Model,
                    p.Nickname.Length == 0 ? "(空)" : p.Nickname,
                    p.Character.Length == 0 ? "(未识别)" : p.Character,
                    p.Skin.Length == 0 ? "-" : p.Skin,
                    p.Alive.HasValue ? (p.Alive.Value ? "活" : "亡") : "未知"));
            }
            return 0;
        }

        // stat 结构里 0x84 是击杀数（数值面板已实机验证）。死亡/助攻在结算里
        // 明显起作用，但偏移没有配置证据，所以把 0x70–0xA0 整段按 dword 打出来：
        // 进对局打一局、对照结算页的 K/D/A 就知道哪两个偏移是死亡和助攻。
        // 无限选BUFF 验收：先打印等级分数表与实体档位，再可选开关采样。
        //   --selftest endless                 只看现状
        //   --selftest endless --on 1 --seconds 20   开开关，每 0.5s 采样一次
        static int DoEndless(GameMemory gm, Dictionary<string, string> opt)
        {
            uint bm = gm.BattleManager();
            uint ent = gm.Entity();
            if (bm == 0 || ent == 0)
            {
                Say("未在对局中（BattleManager 或实体为空），先开一局再来");
                Say("=== 结束 rc=3 ===");
                return 3;
            }
            uint thr = gm.U32(bm + 0xC4u);
            uint thrEnd = gm.U32(bm + 0xC8u);
            int maxLv = thrEnd > thr ? (int)((thrEnd - thr) / 4) : 0;
            Say(string.Format(CultureInfo.InvariantCulture,
                "等级分数表 {0:X8}..{1:X8}  档数 maxLv={2}", thr, thrEnd, maxLv));
            for (int i = 0; i < maxLv && i < 20; i++)
            {
                Say("  thr[" + i + "]=" + gm.I32(thr + (uint)i * 4u));
            }
            Say(string.Format(CultureInfo.InvariantCulture,
                "实体 lv(0x140)={0}  分数(0x13C)={1}  上次出卡(0x3E0)={2}  卡池级={3}  手牌={4}",
                gm.I32(ent + 0x140u), gm.I32(ent + 0x13Cu), gm.I32(ent + 0x3E0u),
                gm.Level(), gm.Cards().Count));

            if (GetInt(opt, "force", 0) == 1)
            {
                int lv = gm.I32(ent + 0x140u);
                if (lv + 1 >= maxLv)
                {
                    Say("当前已在最高档，force 需要 lv+1 < maxLv");
                }
                else
                {
                    int nxt = gm.I32(thr + (uint)(lv + 1) * 4u);
                    Say("强制跨档：保持 lv=" + lv + "，分数压到 " + (nxt - 1) + "，再写满 " + nxt);
                    gm.WriteU32(ent + 0x140u, (uint)lv);
                    gm.WriteU32(ent + 0x3E0u, (uint)lv);
                    gm.WriteU32(ent + 0x13Cu, (uint)(nxt - 1));
                    Thread.Sleep(400);
                    Say("压档后 lv=" + gm.I32(ent + 0x140u) + "  分数=" + gm.I32(ent + 0x13Cu) +
                        "  卡池级=" + gm.Level() + "  手牌=" + gm.Cards().Count);
                    gm.WriteU32(ent + 0x13Cu, (uint)nxt);
                    for (int i = 0; i < 8; i++)
                    {
                        Thread.Sleep(300);
                        uint e2 = gm.Entity();
                        Say(string.Format(CultureInfo.InvariantCulture,
                            "force t={0,4:0.0}s  lv={1}  分数={2}  上次出卡={3}  卡池级={4}  手牌={5}  卡={6}",
                            (i + 1) * 0.3,
                            gm.I32(e2 + 0x140u), gm.I32(e2 + 0x13Cu), gm.I32(e2 + 0x3E0u),
                            gm.Level(), gm.Cards().Count, CardsBrief(gm)));
                    }
                    Say("=== 结束 rc=0 ===");
                    return 0;
                }
            }

            if (GetInt(opt, "force", 0) == 2)
            {
                int top = maxLv - 1, frz = top - 1;
                int need = gm.I32(thr + (uint)(frz + 1) * 4u);
                Say("顶档循环测试：模拟已到顶档 lv=" + top + "、分数压到 " + (need - 1) + "，开开关看是否反复出卡");
                gm.WriteU32(ent + 0x140u, (uint)top);
                gm.WriteU32(ent + 0x3E0u, (uint)frz);
                gm.WriteU32(ent + 0x13Cu, (uint)(need - 1));
                Thread.Sleep(300);
                Say("压档后 lv=" + gm.I32(ent + 0x140u) + "  分数=" + gm.I32(ent + 0x13Cu) +
                    "  卡池级=" + gm.Level() + "  手牌=" + gm.Cards().Count);
                string m0;
                bool ok0 = gm.SetSwitch("endless_pick", true, out m0);
                Say("开无限选BUFF：" + (ok0 ? "成功" : "失败") + " · " + m0);
                for (int i = 0; i < 20; i++)
                {
                    Thread.Sleep(400);
                    uint e2 = gm.Entity();
                    Say(string.Format(CultureInfo.InvariantCulture,
                        "top t={0,4:0.0}s  lv={1}  分数={2}  上次出卡={3}  卡池级={4}  手牌={5}  卡={6}",
                        (i + 1) * 0.4,
                        gm.I32(e2 + 0x140u), gm.I32(e2 + 0x13Cu), gm.I32(e2 + 0x3E0u),
                        gm.Level(), gm.Cards().Count, CardsBrief(gm)));
                }
                string m1;
                gm.SetSwitch("endless_pick", false, out m1);
                Say("关无限选BUFF · " + m1);
                Say("=== 结束 rc=0 ===");
                return 0;
            }

            bool on = GetInt(opt, "on", 0) != 0;
            if (!on)
            {
                Say("=== 结束 rc=0 ===");
                return 0;
            }
            string msg;
            bool ok = gm.SetSwitch("endless_pick", true, out msg);
            Say("开无限选BUFF：" + (ok ? "成功" : "失败") + " · " + msg);
            if (!ok) { Say("=== 结束 rc=4 ==="); return 4; }

            double secs = GetFloat(opt, "seconds", 20f);
            int steps = (int)Math.Max(1, secs / 0.5);
            for (int i = 0; i < steps; i++)
            {
                Thread.Sleep(500);
                uint e2 = gm.Entity();
                Say(string.Format(CultureInfo.InvariantCulture,
                    "t={0,5:0.0}s  lv={1}  分数={2}  上次出卡={3}  卡池级={4}  手牌={5}  卡={6}",
                    (i + 1) * 0.5,
                    e2 != 0 ? gm.I32(e2 + 0x140u) : -1,
                    e2 != 0 ? gm.I32(e2 + 0x13Cu) : -1,
                    e2 != 0 ? gm.I32(e2 + 0x3E0u) : -1,
                    gm.Level(), gm.Cards().Count,
                    CardsBrief(gm)));
            }
            bool ok2 = gm.SetSwitch("endless_pick", false, out msg);
            Say("关无限选BUFF：" + (ok2 ? "成功" : "失败") + " · " + msg);
            Say("=== 结束 rc=0 ===");
            return 0;
        }

        static string CardsBrief(GameMemory gm)
        {
            var cs = gm.Cards();
            if (cs.Count == 0) return "-";
            var sb = new StringBuilder();
            foreach (var c in cs)
            {
                if (sb.Length > 0) sb.Append('/');
                object id;
                string s = c.TryGetValue("id", out id) ? Convert.ToString(id, CultureInfo.InvariantCulture) : "?";
                if (s == "0")
                {
                    object cfgv;
                    s = c.TryGetValue("cfg", out cfgv) ? "cfg:" + Convert.ToString(cfgv, CultureInfo.InvariantCulture) : "0";
                }
                sb.Append(s);
            }
            return sb.ToString();
        }

        static int DoStat(GameMemory gm)        {
            uint stat = gm.StatNode();
            if (stat == 0)
            {
                Say("stat 节点为空：还没进对局");
                return 3;
            }
            Say(string.Format(CultureInfo.InvariantCulture,
                "stat={0:X8}  当前 0x84(击杀数)={1}", stat, gm.U32(stat + 0x84)));
            for (uint off = 0x70; off <= 0xA0; off += 4)
            {
                uint v = gm.U32(stat + off);
                Say(string.Format(CultureInfo.InvariantCulture,
                    "  +0x{0:X3}  u32={1,-12} i32={2}", off, v, (int)v));
            }
            return 0;
        }

        // 技能槽位补丁自检：改写 SMapInfo::GetMaxSkillNum() → 回读 → 还原 → 回读。
        static int DoSlots(GameMemory gm, Dictionary<string, string> opt)
        {
            int want = GetInt(opt, "want", 12);
            if (!gm.Connected) { Say("未连接游戏"); return 2; }
            Say("函数头(10B) 初始：" + gm.SlotHeadHex());
            Say("状态 初始：" + Brief(gm.SkillSlotState()));
            string msg;
            bool ok = gm.SetSkillSlotCap(want, out msg);
            Say((ok ? "应用成功：" : "应用失败：") + msg);
            Say("函数头(10B) 应用后：" + gm.SlotHeadHex());
            Say("状态 应用后：" + Brief(gm.SkillSlotState()));
            bool off = gm.ClearSkillSlotCap(out msg);
            Say((off ? "还原成功：" : "还原失败：") + msg);
            Say("函数头(10B) 还原后：" + gm.SlotHeadHex());
            Say("状态 还原后：" + Brief(gm.SkillSlotState()));
            return ok && off ? 0 : 4;
        }

        static string Brief(Dictionary<string, object> d)
        {
            var sb = new StringBuilder();
            foreach (var kv in d)
            {
                if (sb.Length > 0) sb.Append("  ");
                sb.Append(kv.Key).Append('=').Append(kv.Value);
            }
            return sb.ToString();
        }

        // 吸人验收：把目标拉到 dir 指定的方位、dist 指定的距离，
        // 逐 50ms 采样每个目标与自机的距离，统计有没有被钉在目标点上。
        static int DoPull(GameMemory gm, Dictionary<string, string> opt)
        {
            int direction = GetInt(opt, "dir", 0);
            float dist = GetFloat(opt, "dist", 1.6f);
            double seconds = GetFloat(opt, "seconds", 3f);
            string layout = opt.ContainsKey("layout") ? opt["layout"] : "direction";
            if (direction < 0 || direction > 7) { Say("dir 只能是 0–7"); return 1; }
            if (dist < 0 || dist > 100) { Say("dist 只能 0–100"); return 1; }

            var ps = gm.Players();
            var keys = new List<int>();
            foreach (var p in ps) if (!p.Me) keys.Add(p.Key);
            Say("目标玩家 " + keys.Count + " 名；layout=" + layout
                + " dir=" + direction + " dist=" + dist.ToString("0.##", CultureInfo.InvariantCulture));
            if (keys.Count == 0) { Say("没有其他玩家，无法验收"); return 3; }

            string msg;
            bool ok = gm.SetPlayerMode(keys.ToArray(), "pull", true, null, out msg, layout, direction, dist);
            Say("开吸人：" + (ok ? "成功" : "失败") + " · " + msg);
            if (!ok) return 4;

            double angle = Math.PI * direction / 4;
            float tx = (float)(Math.Cos(angle) * dist);
            float ty = (float)(Math.Sin(angle) * dist);

            var hits = new Dictionary<int, int>();
            var samples = new Dictionary<int, List<double>>();
            int loops = 0;
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < until)
            {
                float hx = 0, hy = 0;
                bool haveHero = false;
                var now = gm.Players();
                foreach (var p in now) if (p.Me) { hx = p.X; hy = p.Y; haveHero = true; }
                if (haveHero)
                {
                    foreach (var p in now)
                    {
                        if (p.Me) continue;
                        double dx = p.X - hx - tx, dy = p.Y - hy - ty;
                        double err = Math.Sqrt(dx * dx + dy * dy);
                        List<double> list;
                        if (!samples.TryGetValue(p.Key, out list)) { list = new List<double>(); samples[p.Key] = list; }
                        list.Add(err);
                        if (err <= 3.0)
                        {
                            int c;
                            hits.TryGetValue(p.Key, out c);
                            hits[p.Key] = c + 1;
                        }
                    }
                }
                loops++;
                Thread.Sleep(50);
            }

            ok = gm.SetPlayerMode(keys.ToArray(), "pull", false, null, out msg);
            Say("关吸人：" + (ok ? "成功" : "失败") + " · " + msg);

            Say("采样 " + loops + " 轮");
            int good = 0, total = 0;
            foreach (int k in keys)
            {
                List<double> list;
                if (!samples.TryGetValue(k, out list) || list.Count == 0) { Say("#" + k + " 无采样"); continue; }
                list.Sort();
                double best = list[0];
                double median = list[list.Count / 2];
                int c;
                hits.TryGetValue(k, out c);
                double ratio = 100.0 * c / list.Count;
                total++;
                if (c > 0) good++;
                Say(string.Format(CultureInfo.InvariantCulture,
                    "#{0} 采样{1} 命中{2}({3:0}%) 最佳误差{4:0.00} 中位误差{5:0.00}",
                    k, list.Count, c, ratio, best, median));
            }
            Say("结论：" + good + "/" + total + " 名玩家至少一次落到目标点 ±3 单位内");
            return good > 0 ? 0 : 5;
        }

        // 八方向验收：每个目标应落在以自机为圆心、半径 dist 的圆上，按 45° 分桶统计。
        // 单点命中模型对八方向不适用，所以这里判的是“半径对不对 + 方位桶是否摊开”。
        static int DoRing(GameMemory gm, Dictionary<string, string> opt)
        {
            float dist = GetFloat(opt, "dist", 5f);
            double seconds = GetFloat(opt, "seconds", 2f);
            if (dist <= 0 || dist > 100) { Say("dist 只能 (0,100]"); return 1; }

            var ps = gm.Players();
            var keys = new List<int>();
            foreach (var p in ps) if (!p.Me) keys.Add(p.Key);
            Say("目标玩家 " + keys.Count + " 名；layout=eight dist="
                + dist.ToString("0.##", CultureInfo.InvariantCulture));
            if (keys.Count == 0) { Say("没有其他玩家，无法验收"); return 3; }

            string msg;
            bool ok = gm.SetPlayerMode(keys.ToArray(), "pull", true, null, out msg, "eight", 0, dist);
            Say("开吸人：" + (ok ? "成功" : "失败") + " · " + msg);
            if (!ok) return 4;

            var radii = new Dictionary<int, List<double>>();
            var bucketSets = new Dictionary<int, HashSet<int>>();
            int loops = 0;
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < until)
            {
                float hx = 0, hy = 0;
                bool haveHero = false;
                var now = gm.Players();
                foreach (var p in now) if (p.Me) { hx = p.X; hy = p.Y; haveHero = true; }
                if (haveHero)
                {
                    foreach (var p in now)
                    {
                        if (p.Me) continue;
                        double dx = p.X - hx, dy = p.Y - hy;
                        double r = Math.Sqrt(dx * dx + dy * dy);
                        List<double> list;
                        if (!radii.TryGetValue(p.Key, out list)) { list = new List<double>(); radii[p.Key] = list; }
                        list.Add(r);
                        double deg = (Math.Atan2(dy, dx) * 180.0 / Math.PI + 360.0) % 360.0;
                        int bucket = (int)Math.Round(deg / 45.0) % 8;
                        HashSet<int> seen;
                        if (!bucketSets.TryGetValue(p.Key, out seen)) { seen = new HashSet<int>(); bucketSets[p.Key] = seen; }
                        seen.Add(bucket);
                    }
                }
                loops++;
                Thread.Sleep(50);
            }

            ok = gm.SetPlayerMode(keys.ToArray(), "pull", false, null, out msg);
            Say("关吸人：" + (ok ? "成功" : "失败") + " · " + msg);
            Say("采样 " + loops + " 轮");

            var used = new HashSet<int>();
            int onRing = 0;
            foreach (int k in keys)
            {
                List<double> list;
                HashSet<int> seen;
                if (!radii.TryGetValue(k, out list) || list.Count == 0) { Say("#" + k + " 无采样"); continue; }
                list.Sort();
                double median = list[list.Count / 2];
                bucketSets.TryGetValue(k, out seen);
                var bl = seen == null ? new List<int>() : new List<int>(seen);
                bl.Sort();
                foreach (int b in bl) used.Add(b);
                bool good = Math.Abs(median - dist) <= dist * 0.35;
                if (good) onRing++;
                Say(string.Format(CultureInfo.InvariantCulture,
                    "#{0} 中位半径{1:0.00} 方位桶[{2}] 判定{3}",
                    k, median, string.Join("/", bl), good ? "在环上" : "偏离"));
            }
            Say("八方向覆盖 " + used.Count + "/8 个方位桶；在环上 " + onRing + "/" + keys.Count + " 名");
            return used.Count >= 6 && onRing >= 1 ? 0 : 5;
        }

        static int DoItemState(GameMemory gm)
        {
            Say(gm.ItemStateLine());
            return 0;
        }

        static int DoItems()
        {            var list = GameMemory.ItemChoices();
            Say("道具种类 " + list.Count + " 项");
            foreach (var row in list)
            {
                Say(string.Format(CultureInfo.InvariantCulture, "id={0} name={1} ready={2} buff={3} frames={4} note={5}",
                    row["id"], row["name"], row["ready"], row["buff"], row["frames"], row["note"]));
            }
            return list.Count > 0 ? 0 : 8;
        }

        static int DoItem(GameMemory gm)
        {
            string msg;
            bool on = gm.SetItemInterval(true, out msg);
            Say("开道具无间隔：" + (on ? "成功" : "失败") + " · " + msg);
            Say("属性 ItemIntervalOn=" + gm.ItemIntervalOn);
            bool off = gm.SetItemInterval(false, out msg);
            Say("关道具无间隔：" + (off ? "成功" : "失败") + " · " + msg);
            Say("属性 ItemIntervalOn=" + gm.ItemIntervalOn);
            return on && off && !gm.ItemIntervalOn ? 0 : 6;
        }

        static int DoAddItem(GameMemory gm, Dictionary<string, string> opt)
        {
            double skill = GetDouble(opt, "skill", 0);
            double amount = GetDouble(opt, "amount", 1);
            if (skill <= 0) { Say("缺少 --skill"); return 1; }
            string msg;
            bool ok = gm.AddItem(skill, amount, out msg);
            Say("添加道具 " + skill + " × " + amount + "：" + (ok ? "成功" : "失败") + " · " + msg);
            return ok ? 0 : 7;
        }
    }
}
