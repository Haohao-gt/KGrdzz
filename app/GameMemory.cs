using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace KGrdzz
{
    internal sealed class CheatDef
    {
        public string Key;
        public string Label;
        public int Off;
        public string Base;        // ent / stat / pos
        public string Typ;         // u32 / f32
        public bool Lockable;
        public long Init;
    }

    internal sealed class SwitchDef
    {
        public string Key;
        public string Label;
        public bool Impl;
    }

    internal sealed class PatchDef
    {
        public string Key;
        public byte[] Orig;
        public byte[] Dock;
    }

    internal sealed class BattleSnapshot
    {
        public bool InBattle;
        public bool Live;
        public int State = -1;
        public uint Frame;
        public double Clock;
        public long Score = -1;
        public int End = -1;
        public int Leader = -1;
        public uint Hero;
        public string ScoreAddr = string.Empty;

        // ── 对局类型（人机 / 真人）─────────────────────────────────
        public int MatchType = -1;      // BattleManager::getMatchType() = bm+0x50，原始枚举值
        public bool SingleMode;         // BattleManager::getSingleMode() = bm+0x84
        public bool ExerciseMode;       // BattleManager::getExerciseMode() = bm+0x85
        public int Bots;                // 除自己以外的 AI 英雄数
        public int Humans;              // 除自己以外的真人英雄数
        public string Kind = "unknown"; // bot / human / mixed / solo / unknown
        public string KindText = "未知";
        public int SlotCap;             // 本局技能档位数（= 等级分数表长度）

        // ── 模式字典（work\data\modes.json，MatchType 查表）────────────
        public string ModeName = string.Empty;   // 中文模式名，查不到为空
        public string ModeFile = string.Empty;
        public int ModeTotal;                    // 总人数
        public int ModePerTeam;                  // 每队人数
        public int ModeCamps;                    // 队伍数
        public bool ModeHasAI;                   // 规则上是否允许 AI 填充
        public string ModeLayout = string.Empty; // 3v3v3 / 9人

        public Dictionary<string, object> ToMap()
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "inBattle", InBattle },
                { "live", Live },
                { "state", State },
                { "frame", Frame },
                { "clock", Clock },
                { "score", Score },
                { "end", End },
                { "leader", Leader },
                { "hero", Hero },
                { "scoreAddr", ScoreAddr },
                { "matchType", MatchType },
                { "singleMode", SingleMode },
                { "exerciseMode", ExerciseMode },
                { "bots", Bots },
                { "humans", Humans },
                { "kind", Kind },
                { "kindText", KindText },
                { "slotCap", SlotCap },
                { "modeName", ModeName },
                { "modeFile", ModeFile },
                { "modeTotal", ModeTotal },
                { "modePerTeam", ModePerTeam },
                { "modeCamps", ModeCamps },
                { "modeHasAI", ModeHasAI },
                { "modeLayout", ModeLayout },
            };
        }
    }

    /// <summary>
    /// 内存层。server.py 里 Game 类的一对一移植：偏移、指针链、锁定节奏、
    /// 补丁特征码全部保持原样，只把 ctypes 换成了 P/Invoke、numpy 换成了 Span。
    ///
    /// 线程模型：所有公开方法都可以从任意线程调用，内部用自己的锁保护状态；
    /// 会 sleep 的（battle/settle）和会长时间扫描的（build_map/find_cfg）只应该
    /// 在后台线程被调用 —— Bridge 那边统一丢进线程池。
    /// </summary>
    internal sealed partial class GameMemory
    {
        // 懒加载：构造函数要读 SwitchList，而静态字段是按声明顺序初始化的，
        // 写成 `= new GameMemory()` 会在 SwitchList 还是 null 的时候就被调起来。
        static GameMemory _instance;
        public static GameMemory Instance
        {
            get
            {
                if (_instance != null) return _instance;
                lock (typeof(GameMemory))
                {
                    if (_instance == null) _instance = new GameMemory();
                    return _instance;
                }
            }
        }

        // ── 偏移（全部来自 GameLogic.dll 反编译 / CE 表实测，见 docs/内存偏移.md）──
        const int BM_SLOT = 0xF7010;      // GameLogic.dll -> BattleManager* 单例槽（大厅为 0）
        const int OFF_CURTIME = 0x034;    // float 对局已进行秒数
        const int OFF_FRAME = 0x040;      // int   帧计数（30/s）
        const int OFF_LEADER = 0x074;     // int   当前第一名 playerKey（-1 = 无）
        const int OFF_STATE = 0x090;      // int   MatchState 0/1/2/3
        const int OFF_END = 0x160;        // int   结算倒计时帧数（-1 = 空闲）
        const int OFF_SCORE = 0x13C;      // int   Entity 当局分数
        const int OFF_SCORELV = 0x140;    // int   Entity 分数等级索引（HUD 等级 = 这个 + 1）
        const int OFF_LASTEP = 0x3E0;     // int   上次出卡时确认到的分数等级（= 卡池对象 +0x0C）
        const int OFF_THR = 0xC4;         // vector<int> 等级分数表（BattleManager 内）
        const int OFF_THR_END = 0xC8;
        const int OFF_THR_CAP = 0xCC;     // vector capacity
        const int OFF_MATCHTYPE = 0x50;   // int   BattleManager::getMatchType()
        const int OFF_SINGLE = 0x84;      // bool  BattleManager::getSingleMode()
        const int OFF_EXERCISE = 0x85;    // bool  BattleManager::getExerciseMode()
        const int OFF_AI = 0x3D0;         // int   Hero::getAIType()  0=真人操控 非0=AI
        const int OFF_STAT = 0xF7248;     // GameLogic.dll -> 战绩节点
        const int OFF_POS = 0x10;         // 实体 -> 坐标节点
        const int OFF_DIR = 0x268;        // 朝向（角度量化，44≈45°）
        const int OFF_WB = 0xE0;          // 快刀：实体 +0xE0 解引用
        const int OFF_WB_ATK = 0x4;
        const byte WB_VALUE = 50;

        const uint ENT_ROOT = 0xAAAEEC;

        static readonly int[] EntityChain = { 0xB4, 0x2B8, 0x2B4, 0x2E4 };

        public static readonly List<CheatDef> CheatList = new List<CheatDef>
        {
            new CheatDef { Key = "score",  Label = "当局分数", Off = 0x13C, Base = "ent",  Typ = "u32", Lockable = false, Init = 8888 },
            new CheatDef { Key = "hp",     Label = "血量",     Off = 0x258, Base = "ent",  Typ = "u32", Lockable = true,  Init = 10000 },
            new CheatDef { Key = "hp_max", Label = "血量上限", Off = 0x254, Base = "ent",  Typ = "u32", Lockable = false, Init = 99999 },
            new CheatDef { Key = "pickup", Label = "拾取范围", Off = 0x278, Base = "ent",  Typ = "u32", Lockable = true,  Init = 525 },
            new CheatDef { Key = "item",   Label = "道具数",   Off = 0x1DC, Base = "ent",  Typ = "u32", Lockable = false, Init = 50 },
            new CheatDef { Key = "speed",  Label = "移速",     Off = 0x26C, Base = "ent",  Typ = "u32", Lockable = true,  Init = 450 },
            new CheatDef { Key = "size",   Label = "人物大小", Off = 0x0A0, Base = "ent",  Typ = "u32", Lockable = false, Init = 350 },
            // 物理碰撞：Entity::getPhysicalRadius @ GameLogic!0x1000BCE0 → return *(int*)(this+0x14C)
            // 同族的 getPhysicalRectA/B @ 0x1000BD00 / 0x1000BD20 读的是 +0x150 / +0x154（碰撞矩形两边）。
            new CheatDef { Key = "collision", Label = "碰撞体积", Off = 0x14C, Base = "ent", Typ = "u32", Lockable = true, Init = 33 },
        // 等级 = HUD 上那个数字（0x120）；技等 = 分数等级索引（0x140，出卡档位，HUD 等级 = 技等 + 1）
        new CheatDef { Key = "level",  Label = "等级",     Off = 0x120, Base = "ent",  Typ = "u32", Lockable = false, Init = 9 },
        new CheatDef { Key = "skilllv",Label = "技等",     Off = 0x140, Base = "ent",  Typ = "u32", Lockable = false, Init = 8 },
            new CheatDef { Key = "atk",    Label = "普攻距离", Off = 0x274, Base = "ent",  Typ = "u32", Lockable = true,  Init = 4000 },
            new CheatDef { Key = "kills",  Label = "击杀数",   Off = 0x84,  Base = "stat", Typ = "u32", Lockable = true,  Init = 100 },
            // 战绩三连：击杀 0x84 / 死亡 0x88 / 助攻 0x8C（CT：GameLogic+0xF7248 → +8 → +0x14 → +0x8x）。
            // 死亡与助攻在结算里当“负分/加分项”用，必须允许写负数，所以走 i32 不做 0 下界钳制。
            new CheatDef { Key = "deaths", Label = "死亡数",   Off = 0x88,  Base = "stat", Typ = "i32", Lockable = true,  Init = 0 },
            new CheatDef { Key = "assists",Label = "助攻数",   Off = 0x8C,  Base = "stat", Typ = "i32", Lockable = false, Init = 0 },
            new CheatDef { Key = "combo",  Label = "连击数",   Off = 0x198, Base = "stat", Typ = "u32", Lockable = true,  Init = 5201314 },
            new CheatDef { Key = "posx",   Label = "坐标X",    Off = 0x2C,  Base = "pos",  Typ = "f32", Lockable = false, Init = 164 },
            new CheatDef { Key = "posy",   Label = "坐标Y",    Off = 0x30,  Base = "pos",  Typ = "f32", Lockable = false, Init = 164 },
        };

        public static readonly List<SwitchDef> SwitchList = new List<SwitchDef>
        {
            new SwitchDef { Key = "stamina_lock", Label = "锁定体力", Impl = true },
            new SwitchDef { Key = "zombie",       Label = "僵尸跳",   Impl = true },
            new SwitchDef { Key = "freeze",       Label = "凝固空气", Impl = true },
            new SwitchDef { Key = "fast",         Label = "快刀",     Impl = true },
            new SwitchDef { Key = "warp",         Label = "V键瞬移",  Impl = true },
            new SwitchDef { Key = "item_interval", Label = "道具无间隔", Impl = true },
            new SwitchDef { Key = "endless_pick", Label = "无限选BUFF", Impl = true },
        };

        // 代码补丁：和 KGrdzz 的「求破_改_深入静态」完全同一组特征码，8 字节
        //   僵尸跳：C6 40 04 01 (mov byte [rax+4],1) → 80 68 04 01 (sub byte [rax+4],1)
        //   凝固空气：55 8B EC (push ebp;mov ebp,esp) → C3 8B EC (ret)
        public static readonly Dictionary<string, PatchDef> CodePatch =
            new Dictionary<string, PatchDef>(StringComparer.Ordinal)
        {
            { "zombie", new PatchDef { Key = "zombie",
                Orig = new byte[] { 0xC6, 0x40, 0x04, 0x01, 0x8B, 0x4D, 0xD4 },
                Dock = new byte[] { 0x80, 0x68, 0x04, 0x01, 0x8B, 0x4D, 0xD4 } } },
            { "freeze", new PatchDef { Key = "freeze",
                Orig = new byte[] { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0x8D, 0x0B },
                Dock = new byte[] { 0xC3, 0x8B, 0xEC, 0x6A, 0xFF, 0x68, 0x8D, 0x0B } } },
        };

        // 方向档位（44≈45°、88≈90°… 共 8 档），值 = (dx, dy)
        static readonly int[,] DirVec = new int[8, 2]
        {
            { 1, 0 }, { 1, 1 }, { 0, 1 }, { -1, 1 }, { -1, 0 }, { -1, -1 }, { 0, -1 }, { 1, -1 },
        };

        static readonly Dictionary<string, CheatDef> CheatByKey = BuildCheatIndex();
        static readonly Dictionary<string, SwitchDef> SwitchByKey = BuildSwitchIndex();

        static Dictionary<string, CheatDef> BuildCheatIndex()
        {
            var d = new Dictionary<string, CheatDef>(StringComparer.Ordinal);
            foreach (var c in CheatList) d[c.Key] = c;
            return d;
        }

        static Dictionary<string, SwitchDef> BuildSwitchIndex()
        {
            var d = new Dictionary<string, SwitchDef>(StringComparer.Ordinal);
            foreach (var s in SwitchList) d[s.Key] = s;
            return d;
        }

        // ── 状态 ──────────────────────────────────────────────────────
        readonly object _gate = new object();
        IntPtr _h;
        uint _pid;
        uint _coco;
        uint _logic;
        uint _hero;
        uint _vecBegin;
        uint _vecEnd;
        bool _mapReady;
        int _mapProgress;
        Dictionary<int, uint> _ptrMap = new Dictionary<int, uint>();
        uint _cfgVt;
        readonly List<string> _logs = new List<string>();
        int _armCount;
        long _armUntil;             // Environment.TickCount64 到期时刻
        uint[] _armPlan;            // 每槽：目标指针（0 = 不写）
        readonly Dictionary<string, double> _locks = new Dictionary<string, double>(StringComparer.Ordinal);
        bool _lockStamina;
        Thread _lockThread;
        Thread _armThread;
        long _lockLast;
        readonly Dictionary<string, bool> _sw = new Dictionary<string, bool>(StringComparer.Ordinal);
        readonly Dictionary<string, List<uint>> _patches = new Dictionary<string, List<uint>>(StringComparer.Ordinal);
        double _warpValue = 1.2;
        // 无限选 BUFF：卡池手数 / 下一次允许重掷的时刻 / 两段式写分数的阶段
        int _epCount;
        long _epNext;
        int _epPhase;
        int _epDeals;
        string _rootDir = AppContext.BaseDirectory;

        GameMemory()
        {
            foreach (var s in SwitchList) _sw[s.Key] = false;
        }

        public string RootDir
        {
            get { return _rootDir; }
            set { if (!string.IsNullOrEmpty(value)) _rootDir = value; }
        }

        // ── 只读属性 ──────────────────────────────────────────────────
        public bool Connected { get { lock (_gate) return _h != IntPtr.Zero; } }
        public uint Pid { get { lock (_gate) return _pid; } }
        public uint Hero { get { lock (_gate) return _hero; } }
        public bool MapReady { get { lock (_gate) return _mapReady; } }
        public int MapProgress { get { lock (_gate) return _mapProgress; } }
        public long LockLast { get { return Interlocked.Read(ref _lockLast); } }

        public double WarpValue
        {
            get { lock (_gate) return _warpValue; }
            set { lock (_gate) _warpValue = value; }
        }

        public int ArmedSeconds
        {
            get
            {
                long until;
                lock (_gate) until = _armUntil;
                if (until == 0) return 0;
                long left = (until - Environment.TickCount64 + 999) / 1000;
                return left > 0 ? (int)left : 0;
            }
        }

        public bool SwitchOn(string key)
        {
            lock (_gate)
            {
                bool v;
                return _sw.TryGetValue(key, out v) && v;
            }
        }

        public void SetWarpValueRaw(double v) { lock (_gate) _warpValue = v; }

        // ── 日志 ──────────────────────────────────────────────────────
        /// <summary>
        /// 一条日志两个去处：内存列表（页面「日志」页轮询 /api/logs 用）和磁盘（Diag 统一写
        /// 程序目录 logs\KGrdzz.log）。以前写 work\04_logs\host.log，装在只读目录就全丢，
        /// 而且用户根本不知道去哪找。
        /// </summary>
        public void Log(string msg)
        {
            string line = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
            lock (_gate)
            {
                _logs.Add(line);
                if (_logs.Count > 200) _logs.RemoveRange(0, _logs.Count - 200);
            }
            // 热键 V 每帧都可能触发，落盘限流 2 秒一条；内存列表与界面不受影响。
            if (msg != null && msg.StartsWith("热键V", StringComparison.Ordinal) && !Diag.HotkeyThrottle()) return;
            Diag.Info(msg);
        }

        public List<string> Logs
        {
            get
            {
                lock (_gate) return new List<string>(_logs);
            }
        }

        // ── 基础：地址换算 ────────────────────────────────────────────
        static IntPtr P(uint a) { return (IntPtr)(long)a; }
        static uint U(IntPtr p) { return (uint)(long)p; }

        public byte[] Read(uint addr, int n)
        {
            IntPtr h;
            lock (_gate) h = _h;
            if (h == IntPtr.Zero || addr == 0 || n <= 0) return null;
            var buf = new byte[n];
            nuint got;
            if (!Native.ReadProcessMemory(h, P(addr), buf, (nuint)n, out got)) return null;
            if ((long)got != n) return null;
            return buf;
        }

        public uint U32(uint addr)
        {
            var d = Read(addr, 4);
            return d == null ? 0u : BitConverter.ToUInt32(d, 0);
        }

        public int I32(uint addr)
        {
            var d = Read(addr, 4);
            return d == null ? 0 : BitConverter.ToInt32(d, 0);
        }

        public float F32(uint addr)
        {
            var d = Read(addr, 4);
            return d == null ? 0f : BitConverter.ToSingle(d, 0);
        }

        public bool WriteU32(uint addr, uint val)
        {
            if (addr == 0) return false;
            return WriteRaw(addr, BitConverter.GetBytes(val));
        }

        /// <summary>写裸字节：先放开写权限，写完把原保护位还回去。</summary>
        public bool WriteRaw(uint addr, byte[] buf)
        {
            IntPtr h;
            lock (_gate) h = _h;
            if (h == IntPtr.Zero || addr == 0 || buf == null || buf.Length == 0) return false;

            uint old;
            Native.VirtualProtectEx(h, P(addr), (nuint)buf.Length, Native.PAGE_EXECUTE_READWRITE, out old);
            nuint got;
            bool ok = Native.WriteProcessMemory(h, P(addr), buf, (nuint)buf.Length, out got);
            Native.VirtualProtectEx(h, P(addr), (nuint)buf.Length, old, out old);
            return ok && (long)got == buf.Length;
        }

        // ── 连接 ──────────────────────────────────────────────────────
        public static uint FindPid()
        {
            var arr = new uint[4096];
            uint need;
            if (!Native.EnumProcesses(arr, (uint)(arr.Length * 4), out need)) return 0;
            int count = (int)(need / 4);
            var sb = new StringBuilder(1024);
            for (int i = 0; i < count; i++)
            {
                uint pid = arr[i];
                if (pid == 0) continue;
                IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_INFORMATION, false, pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    sb.Clear();
                    uint size = 1024;
                    if (Native.QueryFullProcessImageNameW(h, 0, sb, ref size)
                        && sb.ToString().ToLowerInvariant().EndsWith("\\wilds.exe", StringComparison.Ordinal))
                        return pid;
                }
                finally { Native.CloseHandle(h); }
            }
            return 0;
        }

        public bool Connect(out string msg)
        {
            uint pid = FindPid();
            if (pid == 0) { msg = "未找到 Wilds.exe，请先启动游戏"; return false; }

            IntPtr h = Native.OpenProcess(Native.PROCESS_ALL_ACCESS, false, pid);
            if (h == IntPtr.Zero) { msg = "无法打开进程（权限不足）"; return false; }

            var mods = new IntPtr[1024];
            uint need;
            Native.EnumProcessModulesEx(h, mods, (uint)(mods.Length * IntPtr.Size), out need, Native.LIST_MODULES_32BIT);
            uint coco = 0, logic = 0;
            int mcount = (int)(need / (uint)IntPtr.Size);
            var nb = new StringBuilder(260);
            for (int i = 0; i < mcount && i < mods.Length; i++)
            {
                if (mods[i] == IntPtr.Zero) continue;
                nb.Clear();
                Native.GetModuleBaseNameW(h, mods[i], nb, 260);
                string n = nb.ToString().ToLowerInvariant();
                if (n == "libcocos2d.dll") coco = U(mods[i]);
                if (n == "gamelogic.dll") logic = U(mods[i]);
            }
            if (coco == 0 || logic == 0)
            {
                Native.CloseHandle(h);
                msg = "未加载游戏模块（还在启动器界面？）";
                return false;
            }

            lock (_pgGate)
            {
            if (_shutdownPrepared)
            {
                Native.CloseHandle(h);
                msg = "宿主正在退出，连接已取消";
                return false;
            }
            if (!ClearItemLifecycle(out msg))
            {
                Native.CloseHandle(h);
                return false;
            }
            ClearPlayerOps();
            IntPtr oldHandle;
            lock (_gate)
            {
                oldHandle = _h;
                _h = h;
                _pid = pid;
                _coco = coco;
                _logic = logic;
                _cfgVt = 0;
                _hero = 0;
                _vecBegin = 0;
                _vecEnd = 0;
                _ptrMap = new Dictionary<int, uint>();
                // 重新连接 = 新进程，旧的补丁地址/锁定值全部作废
                _patches.Clear();
                _locks.Clear();
                _lockStamina = false;
                _armUntil = 0;
                _armPlan = null;
                foreach (var s in SwitchList) _sw[s.Key] = false;
            }
            if (oldHandle != IntPtr.Zero && oldHandle != h) { try { Native.CloseHandle(oldHandle); } catch { } }
            }

            // 新进程里可能还留着上一次运行（被强杀）的自家跳板，连接后先接管还原，
            // 免得两个道具功能把自家人当成外部占用而拒绝安装。
            ReclaimOwnStubsBestEffort();
            Log(string.Format(CultureInfo.InvariantCulture,
                "已连接 PID {0}  libcocos2d={1:X8}  GameLogic={2:X8}", pid, coco, logic));
            PatchPopup();
            RefreshHero();
            lock (_gate) { _mapReady = true; _mapProgress = 100; }
            msg = "已连接 PID " + pid;
            return true;
        }

        bool _shutdownPrepared;

        // Hold _pgGate throughout cleanup and handle replacement. Both patch owners
        // retain their records and the old connection when restoration fails.
        bool ClearItemLifecycle(out string msg)
        {
            if (!ClearItemDispatch(out msg)) return false;
            if (!ClearItemInterval(out msg)) return false;
            msg = "道具调度与间隔补丁已清理";
            return true;
        }

        public bool TryDisconnect(out string msg)
        {
            lock (_pgGate)
            {
                if (!ClearItemLifecycle(out msg)) return false;
                ClearPlayerOps();
                IntPtr h;
                lock (_gate) { h = _h; _h = IntPtr.Zero; }
                if (h != IntPtr.Zero) { try { Native.CloseHandle(h); } catch { } }
                msg = "游戏连接已断开";
                return true;
            }
        }

        public void Disconnect()
        {
            if (!TryDisconnect(out string msg)) Log(msg);
        }

        public bool PrepareShutdown(out string msg)
        {
            lock (_pgGate)
            {
                if (!TryDisconnect(out msg)) return false;
                // Blocks a Connect request already queued on a bridge worker from
                // publishing a new handle after successful shutdown preparation.
                _shutdownPrepared = true;
                return true;
            }
        }

        // ── 指针链 ────────────────────────────────────────────────────
        // 自检/诊断用：GameLogic 实际载入基址
        internal uint LogicBase { get { lock (_gate) return _logic; } }

        public uint BattleManager()
        {
            uint logic;
            lock (_gate) logic = _logic;
            return logic == 0 ? 0u : U32(logic + (uint)BM_SLOT);
        }

        /// <summary>本地玩家实体指针，只走指针链，不要求卡池就绪。</summary>
        public uint Entity()
        {
            uint coco;
            lock (_gate) coco = _coco;
            if (coco == 0) return 0;
            uint p = U32(coco + ENT_ROOT);
            for (int i = 0; i < EntityChain.Length; i++)
            {
                if (p == 0) return 0;
                p = U32(p + (uint)EntityChain[i]);
            }
            return p;
        }

        public uint StatNode()
        {
            uint logic;
            lock (_gate) logic = _logic;
            if (logic == 0) return 0;
            // CE stores offsets leaf-first: 84/198,14,8,4,4.
            uint node = U32(logic + (uint)OFF_STAT);
            foreach (uint offset in new uint[] { 0x4, 0x4, 0x8, 0x14 })
            {
                if (node == 0) return 0;
                node = U32(node + offset);
            }
            return node;
        }

        public uint PosNode()
        {
            uint e = Entity();
            return e == 0 ? 0u : U32(e + (uint)OFF_POS);
        }

        public bool RefreshHero()
        {
            uint coco;
            lock (_gate) coco = _coco;
            if (coco == 0) return false;
            uint p = U32(coco + ENT_ROOT);
            for (int i = 0; i < EntityChain.Length; i++)
            {
                if (p == 0) return false;
                p = U32(p + (uint)EntityChain[i]);
            }
            if (p == 0) return false;
            uint sr = p + 0x3D4;
            uint begin = U32(sr + 0x1C);
            uint end = U32(sr + 0x20);
            lock (_gate)
            {
                _hero = p;
                _vecBegin = begin;
                _vecEnd = end;
            }
            return begin != 0 && end > begin;
        }

        // ── 对局快照 ──────────────────────────────────────────────────
        public BattleSnapshot Battle()
        {
            var o = new BattleSnapshot();
            if (!Connected) return o;
            uint bm = BattleManager();
            if (bm == 0) return o;

            o.InBattle = true;
            uint f1 = U32(bm + (uint)OFF_FRAME);
            Thread.Sleep(60);
            uint f2 = U32(bm + (uint)OFF_FRAME);
            int st = I32(bm + (uint)OFF_STATE);
            o.Frame = f2;
            o.State = st;
            o.Live = (f1 != f2) && st == 2;
            o.End = I32(bm + (uint)OFF_END);
            o.Leader = I32(bm + (uint)OFF_LEADER);
            o.Clock = Math.Round(F32(bm + (uint)OFF_CURTIME), 2);
            uint e = Entity();
            o.Hero = e;
            o.Score = e != 0 ? U32(e + (uint)OFF_SCORE) : -1;
            o.ScoreAddr = e != 0 ? (e + (uint)OFF_SCORE).ToString("X8", CultureInfo.InvariantCulture) : string.Empty;

            // 对局类型：MatchType 是客户端自己的枚举，单/练习模式是明面开关；
            // 人机判据用 Hero::getAIType()（ent+0x3D0），0 = 真人操控，非 0 = AI 接管。
            o.MatchType = I32(bm + (uint)OFF_MATCHTYPE);
            o.SingleMode = FlagAt(bm + (uint)OFF_SINGLE);
            o.ExerciseMode = FlagAt(bm + (uint)OFF_EXERCISE);
            o.SlotCap = ThrCount(bm);

            uint tb = U32(bm + 0x14), te = U32(bm + 0x18);
            if (tb != 0 && te > tb)
            {
                long tn = (te - tb) / 8;
                if (tn > 0 && tn <= 8192)
                {
                    var trav = Read(tb, (int)tn * 8);
                    if (trav != null)
                    {
                        int bots = 0, humans = 0;
                        for (int i = 0; i < (int)tn; i++)
                        {
                            uint ent = BitConverter.ToUInt32(trav, i * 8 + 4);
                            if (ent == 0 || ent == e) continue;
                            if (!IsPlayerModel(ReadCStr(U32(ent + (uint)OFF_MODEL), 80))) continue;
                            if (I32(ent + (uint)OFF_AI) != 0) bots++; else humans++;
                        }
                        o.Bots = bots;
                        o.Humans = humans;
                    }
                }
            }
            if (o.Bots > 0 && o.Humans > 0) { o.Kind = "mixed"; o.KindText = "人机混合"; }
            else if (o.Bots > 0) { o.Kind = "bot"; o.KindText = "人机局"; }
            else if (o.Humans > 0) { o.Kind = "human"; o.KindText = "真人局"; }
            else if (o.SingleMode) { o.Kind = "solo"; o.KindText = "单人（无其他玩家）"; }
            else { o.Kind = "unknown"; o.KindText = "未知"; }

            // 模式字典：查得到就把名字挂上，查不到保持上面的人机/真人结论，不硬猜。
            var mode = ModeDb.Get(o.MatchType);
            if (mode != null)
            {
                o.ModeName = mode.Name;
                o.ModeFile = mode.File;
                o.ModeTotal = mode.Total;
                o.ModePerTeam = mode.PerTeam;
                o.ModeCamps = mode.Camps;
                o.ModeHasAI = mode.HasAI;
                o.ModeLayout = mode.LayoutText();
            }
            ProbeMatchType(bm, o);
            return o;
        }

        // ── MatchType 标定探针 ────────────────────────────────────────
        // 0x50 这个值到底是不是 modes.csv 的 id，从没在局内对齐过（报告 §7-1）。
        // 每进一局记一行 (MatchType, 实测人数, AI/真人拆分)，打几局回来就能反推。
        static uint _probeBm;
        static int _probeMt = int.MinValue;

        void ProbeMatchType(uint bm, BattleSnapshot o)
        {
            try
            {
                if (string.IsNullOrEmpty(RootDir)) return;
                if (o.Bots + o.Humans <= 0) return;              // 人还没刷齐，不记
                if (bm == _probeBm && o.MatchType == _probeMt) return; // 同一局只记一次
                _probeBm = bm;
                _probeMt = o.MatchType;
                string dir = Path.Combine(RootDir, "work", "data");
                Directory.CreateDirectory(dir);
                string f = Path.Combine(dir, "matchtype_probe.csv");
                bool head = !File.Exists(f);
                using (var w = new StreamWriter(f, true, new UTF8Encoding(false)))
                {
                    if (head) w.WriteLine("time,matchType,playersWithMe,bots,humans,kind,dictMode,slotCap");
                    w.WriteLine(string.Join(",",
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                        o.MatchType.ToString(CultureInfo.InvariantCulture),
                        (o.Bots + o.Humans + 1).ToString(CultureInfo.InvariantCulture),
                        o.Bots.ToString(CultureInfo.InvariantCulture),
                        o.Humans.ToString(CultureInfo.InvariantCulture),
                        o.Kind,
                        o.ModeName.Length > 0 ? o.ModeName : "-",
                        o.SlotCap.ToString(CultureInfo.InvariantCulture)));
                }
            }
            catch
            {
                // 探针失败不影响主流程
            }
        }

        /// <summary>读单字节布尔（getSingleMode / getExerciseMode 都是 bool 字段）。</summary>
        bool FlagAt(uint addr)
        {
            var b = Read(addr, 1);
            return b != null && b.Length == 1 && b[0] != 0;
        }

        int ThrCount(uint bm)        {
            if (bm == 0) return 0;
            uint b = U32(bm + (uint)OFF_THR), en = U32(bm + (uint)OFF_THR_END);
            if (b == 0 || en <= b) return 0;
            long n = (en - b) / 4;
            return n > 0 && n <= 64 ? (int)n : 0;
        }

        /// <summary>秒结算：点火 BattleManager+0x160 = 0，走游戏原生结算，一个字节都不碰分数。</summary>
        public bool Settle(out string msg)
        {
            if (!Connected) { msg = "尚未连接游戏"; return false; }
            uint bm = BattleManager();
            if (bm == 0) { msg = "尚未进入对局（BattleManager 为空）"; return false; }

            int end = I32(bm + (uint)OFF_END);
            if (end >= 0)
            {
                msg = "结算倒计时已在运行（剩 " + end + " 帧），无需重复触发";
                return false;
            }

            uint f1 = U32(bm + (uint)OFF_FRAME);
            Thread.Sleep(60);
            uint f2 = U32(bm + (uint)OFF_FRAME);
            int st = I32(bm + (uint)OFF_STATE);
            if (f1 == f2) { msg = "战斗未运行（帧 " + f2 + " 冻结）：游戏在后台或已暂停"; return false; }
            if (st != 2) { msg = "当前不在对战中（MatchState=" + st + "）"; return false; }

            // 只写一次 0 的话，游戏状态机会把倒计时重新拉回满值（表现成「点了没反应」）。
            // 所以点火之后在后台把它按在 0，直到 MatchState 变成结算（3）。
            Log("秒结算：点火并压住倒计时");
            if (!WriteU32(bm + (uint)OFF_END, 0)) { msg = "结算写入失败（权限不足）"; return false; }
            uint bmAddr = bm;
            try
            {
                var th = new System.Threading.Thread(delegate ()
                {
                    try
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        int seen = -1;
                        while (sw.ElapsedMilliseconds < 1500)
                        {
                            seen = I32(bmAddr + (uint)OFF_STATE);
                            if (seen == 3) { Log("秒结算：已进入结算"); return; }
                            WriteU32(bmAddr + (uint)OFF_END, 0);
                            System.Threading.Thread.Sleep(12);
                        }
                        Log("秒结算：压了 1.5s 仍停在对战（MatchState=" + seen + "），先停手不再覆盖");
                    }
                    catch { }
                });
                th.IsBackground = true;
                th.Start();
            }
            catch { }
            msg = "已点火，正在把结算倒计时按到 0（最多 1.5s）";
            return true;
        }

        /// <summary>只改分、不点火：按 CT 表地址单次写入 4 字节，不做高频覆盖。</summary>
        public bool SetScore(long score, out string msg)
        {
            if (!Connected) { msg = "尚未连接游戏"; return false; }
            uint ent = Entity();
            if (ent == 0) { msg = "未定位到本地玩家实体（实体链为空）"; return false; }

            score = Math.Max(0, Math.Min(2000000000L, score));
            uint addr = ent + (uint)OFF_SCORE;
            int before = I32(addr);
            if (!WriteU32(addr, (uint)score))
            {
                msg = "写入失败（0x" + addr.ToString("X8") + " 不可写）";
                return false;
            }
            int after = I32(addr);
            if (after != (int)score)
            {
                msg = "写入未生效（0x" + addr.ToString("X8") + " 读回 " + after + "）";
                return false;
            }
            msg = string.Format(CultureInfo.InvariantCulture,
                "单次写入 {0} → 0x{1:X8}（原值 {2}，读回 {3}）", score, addr, before, after);
            return true;
        }

        // ── 数值项 ────────────────────────────────────────────────────
        public uint AddrOf(string key, uint ent = 0, uint stat = 0, uint pos = 0)
        {
            CheatDef c;
            if (!CheatByKey.TryGetValue(key ?? string.Empty, out c)) return 0;
            uint baseAddr;
            if (c.Base == "stat") baseAddr = stat != 0 ? stat : StatNode();
            else if (c.Base == "pos")
            {
                baseAddr = pos != 0 ? pos : PosNode();
                if (baseAddr == 0) baseAddr = ent != 0 ? ent : Entity();
            }
            else baseAddr = ent != 0 ? ent : Entity();
            return baseAddr == 0 ? 0u : baseAddr + (uint)c.Off;
        }

        public double? ReadVal(string key, uint ent = 0)
        {
            CheatDef c;
            if (!CheatByKey.TryGetValue(key ?? string.Empty, out c)) return null;
            uint a = AddrOf(key, ent);
            if (a == 0) return null;
            if (c.Typ == "f32") return Math.Round(F32(a), 3);
            if (c.Typ == "i32") return I32(a);
            return U32(a);
        }

        /// <summary>单次写入一个数值项，写完立刻读回校验。</summary>
        public bool WriteVal(string key, double val, out string msg)
        {
            CheatDef c;
            if (!CheatByKey.TryGetValue(key ?? string.Empty, out c))
            {
                msg = "未知功能 " + key;
                return false;
            }
            uint a = AddrOf(key);
            if (a == 0)
            {
                msg = "未定位到「" + c.Label + "」的地址（实体链为空）";
                return false;
            }

            byte[] buf;
            double want;
            if (c.Typ == "f32")
            {
                want = Math.Round(val, 3);
                buf = BitConverter.GetBytes((float)val);
            }
            else if (c.Typ == "i32")
            {
                // 有符号项原样写：结算把死亡数当负分项，负数才是我们要的输入。
                long sv = (long)Math.Round(val);
                if (sv < int.MinValue) sv = int.MinValue;
                if (sv > int.MaxValue) sv = int.MaxValue;
                want = sv;
                buf = BitConverter.GetBytes((int)sv);
            }
            else
            {
                long v = (long)val;
                if (v < 0) v = 0;
                if (v > 0xFFFFFFFFL) v = 0xFFFFFFFFL;
                want = v;
                buf = BitConverter.GetBytes((uint)v);
            }

            double? before = ReadVal(key);
            if (!WriteRaw(a, buf))
            {
                msg = "「" + c.Label + "」写入失败（0x" + a.ToString("X8") + " 不可写）";
                return false;
            }
            double? after = ReadVal(key);
            bool ok = c.Typ == "f32"
                ? (after.HasValue && Math.Abs(after.Value - want) < 0.005)
                : (after.HasValue && after.Value == want);
            if (!ok)
            {
                msg = "「" + c.Label + "」写入未生效（0x" + a.ToString("X8") + " 读回 " + Fmt(after) + "）";
                return false;
            }
            msg = c.Label + " " + Fmt(want) + " → 0x" + a.ToString("X8")
                + "（原值 " + Fmt(before) + "，读回 " + Fmt(after) + "）";
            return true;
        }

        static string Fmt(double? v)
        {
            if (!v.HasValue) return "null";
            double d = v.Value;
            return Math.Abs(d - Math.Round(d)) < 0.0005
                ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture)
                : d.ToString("0.###", CultureInfo.InvariantCulture);
        }

        public bool SetLock(string key, bool on, double? val, out string msg)
        {
            CheatDef c;
            if (!CheatByKey.TryGetValue(key ?? string.Empty, out c))
            {
                msg = "未知功能 " + key;
                return false;
            }
            if (!c.Lockable)
            {
                msg = "「" + c.Label + "」是单次写入项，不需要锁定";
                return false;
            }
            if (!on)
            {
                lock (_gate) _locks.Remove(key);
                msg = "已解锁「" + c.Label + "」";
                return true;
            }
            double v = val.HasValue ? val.Value : (ReadVal(key) ?? double.NaN);
            if (double.IsNaN(v))
            {
                msg = "「" + c.Label + "」读不到当前值，无法锁定";
                return false;
            }
            string m;
            if (!WriteVal(key, v, out m)) { msg = m; return false; }
            lock (_gate) _locks[key] = v;
            EnsureLockThread();
            msg = "已锁定「" + c.Label + "」= " + Fmt(v) + "（每 50ms 回写）";
            return true;
        }

        public bool SetSwitch(string key, bool on, out string msg)
        {
            SwitchDef sw;
            if (!SwitchByKey.TryGetValue(key ?? string.Empty, out sw))
            {
                msg = "未知功能 " + key;
                return false;
            }
            if (key == "item_interval") return SetItemInterval(on, out msg);
            if (key == "skill_pick") return SetSkillPick(on, out msg);   // 兼容旧入口，已并入「无限选BUFF」
            if (!Connected) { msg = "未连接游戏进程"; return false; }

            if (key == "stamina_lock")
            {
                if (on && Entity() == 0) { msg = "未定位到本地玩家实体（实体链为空）"; return false; }
                lock (_gate) { _lockStamina = on; _sw[key] = on; }
                if (on)
                {
                    EnsureLockThread();
                    msg = "体力已锁定（每 50ms 回满到体力上限）";
                    return true;
                }
                msg = "体力已解锁";
                return true;
            }
            if (key == "fast")
            {
                if (on && Entity() == 0) { msg = "未定位到本地玩家实体（实体链为空）"; return false; }
                lock (_gate) _sw[key] = on;
                if (on)
                {
                    EnsureLockThread();
                    msg = "快刀已开启（每 50ms 把攻击状态字节写成 " + WB_VALUE + "）";
                    return true;
                }
                msg = "快刀已关闭";
                return true;
            }
            if (key == "warp")
            {
                // 只切状态：热键由宿主按这个开关挂/卸钩子，没有内存操作
                lock (_gate) _sw[key] = on;
                msg = on
                    ? string.Format(CultureInfo.InvariantCulture,
                        "V键瞬移已启用（游戏在前台按 V 向前冲 {0:0.00} 格）", WarpValue)
                    : "V键瞬移已关闭（热键已卸载，V 恢复原样）";
                return true;
            }
            if (key == "endless_pick")
            {
                if (on && Entity() == 0) { msg = "未定位到本地玩家实体（实体链为空）"; return false; }
                if (on && BattleManager() == 0) { msg = "未定位到对局（还没开局）"; return false; }
                if (!on)
                {
                    lock (_gate) { _sw[key] = false; _epPhase = 0; }
                    string smOff;
                    SetSkillPick(false, out smOff);
                    msg = "无限选BUFF 已关闭（等级回正常出卡，选卡恢复原版）";
                    return true;
                }
                // 记下当前手数：之后卡池条数一涨就说明这一手被点掉了，
                // 再把手牌档位推回最高档的前一级，重新触发一次出卡。
                int cnt = 0;
                if (RefreshHero())
                {
                    uint b, e;
                    lock (_gate) { b = _vecBegin; e = _vecEnd; }
                    cnt = (int)((e - b) / 16);
                }
                lock (_gate)
                {
                    _sw[key] = true;
                    _epCount = cnt;
                    _epPhase = 0;
                    _epNext = Environment.TickCount64 + 300;
                }
                EnsureLockThread();
                string smOn;
                bool pickOk = SetSkillPick(true, out smOn);
                msg = "无限选BUFF 已开启（顶到最高档后每选一手自动回退再出卡）"
                    + (pickOk ? "；" + smOn : "；选卡跳板没装上：" + smOn);
                return true;
            }
            string m;
            bool ok = ApplyPatch(key, on, out m);
            if (ok) lock (_gate) _sw[key] = on;
            msg = m;
            return ok;
        }

        // ── 模块扫描 / 代码补丁 ───────────────────────────────────────
        List<KeyValuePair<string, IntPtr>> ModuleList()
        {
            var outList = new List<KeyValuePair<string, IntPtr>>();
            IntPtr h;
            lock (_gate) h = _h;
            if (h == IntPtr.Zero) return outList;

            var mods = new IntPtr[1024];
            uint need;
            Native.EnumProcessModulesEx(h, mods, (uint)(mods.Length * IntPtr.Size), out need, Native.LIST_MODULES_32BIT);
            int count = (int)(need / (uint)IntPtr.Size);
            var nb = new StringBuilder(260);
            for (int i = 0; i < count && i < mods.Length; i++)
            {
                if (mods[i] == IntPtr.Zero) continue;
                nb.Clear();
                Native.GetModuleBaseNameW(h, mods[i], nb, 260);
                outList.Add(new KeyValuePair<string, IntPtr>(nb.ToString().ToLowerInvariant(), mods[i]));
            }
            return outList;
        }

        bool ModuleSpan(IntPtr hmod, out uint baseAddr, out int size)
        {
            baseAddr = 0;
            size = 0;
            IntPtr h;
            lock (_gate) h = _h;
            if (h == IntPtr.Zero) return false;
            Native.MODULEINFO mi;
            if (!Native.GetModuleInformation(h, hmod, out mi, (uint)Marshal.SizeOf(typeof(Native.MODULEINFO)))) return false;
            baseAddr = U(mi.lpBaseOfDll);
            size = (int)mi.SizeOfImage;
            return true;
        }

        /// <summary>在已加载模块的映像里搜特征码，返回全部命中地址（分块时带重叠，跨块命中不会漏）。</summary>
        public List<uint> ScanBytes(byte[] pat)
        {
            var hits = new List<uint>();
            if (!Connected || pat == null || pat.Length == 0) return hits;

            int keep = Math.Max(0, pat.Length - 1);
            foreach (var kv in ModuleList())
            {
                uint baseAddr;
                int size;
                if (!ModuleSpan(kv.Value, out baseAddr, out size)) continue;
                if (baseAddr == 0 || size <= 0) continue;

                int off = 0;
                byte[] carry = Array.Empty<byte>();
                while (off < size)
                {
                    int n = Math.Min(0x10000, size - off);
                    var buf = Read(baseAddr + (uint)off, n);
                    off += n;
                    if (buf == null)
                    {
                        carry = Array.Empty<byte>();
                        continue;
                    }
                    var blob = new byte[carry.Length + buf.Length];
                    if (carry.Length > 0) Buffer.BlockCopy(carry, 0, blob, 0, carry.Length);
                    Buffer.BlockCopy(buf, 0, blob, carry.Length, buf.Length);

                    int start = 0;
                    while (start <= blob.Length - pat.Length)
                    {
                        int i = blob.AsSpan(start).IndexOf(pat);
                        if (i < 0) break;
                        i += start;
                        hits.Add((uint)((long)baseAddr + off - blob.Length + i));
                        start = i + 1;
                    }
                    if (keep > 0 && blob.Length >= keep)
                    {
                        carry = new byte[keep];
                        Buffer.BlockCopy(blob, blob.Length - keep, carry, 0, keep);
                    }
                    else carry = Array.Empty<byte>();
                }
            }
            return hits;
        }

        /// <summary>打 / 还原 KGrdzz 同款内联补丁。</summary>
        public bool ApplyPatch(string key, bool on, out string msg)
        {
            PatchDef cfg;
            if (!CodePatch.TryGetValue(key ?? string.Empty, out cfg))
            {
                msg = "没定义补丁 " + key;
                return false;
            }
            byte[] orig = cfg.Orig, dock = cfg.Dock;
            List<uint> addrs;
            lock (_gate)
            {
                List<uint> saved;
                addrs = _patches.TryGetValue(key, out saved) && saved != null
                    ? new List<uint>(saved) : new List<uint>();
            }

            if (on)
            {
                if (addrs.Count == 0)
                {
                    addrs = ScanBytes(orig);
                    if (addrs.Count > 0) { lock (_gate) _patches[key] = new List<uint>(addrs); }
                    else
                    {
                        addrs = ScanBytes(dock);
                        if (addrs.Count > 0)
                        {
                            lock (_gate) _patches[key] = new List<uint>(addrs);
                            msg = "「" + key + "」补丁本来就在位（" + addrs.Count + " 处）";
                            return true;
                        }
                        msg = "没找到特征码 " + Hex(orig) + "，游戏版本对不上";
                        return false;
                    }
                }
                int ok = 0;
                foreach (uint a in addrs) if (WriteRaw(a, dock)) ok++;
                if (ok == 0) { msg = "补丁写入被拒（" + addrs.Count + " 处）"; return false; }
                msg = "已打补丁 " + ok + " 处：" + Hex(orig) + " → " + Hex(dock);
                return true;
            }

            if (addrs.Count == 0) addrs = ScanBytes(dock);
            int restored = 0;
            foreach (uint a in addrs) if (WriteRaw(a, orig)) restored++;
            lock (_gate) _patches.Remove(key);
            if (restored == 0) { msg = "没找到已打的补丁，无需还原"; return false; }
            msg = "已还原 " + restored + " 处：" + Hex(dock) + " → " + Hex(orig);
            return true;
        }

        static string Hex(byte[] b)
        {
            if (b == null) return string.Empty;
            var sb = new StringBuilder(b.Length * 3);
            for (int i = 0; i < b.Length; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(b[i].ToString("X2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>只读自检：两个特征码在内存里各命中几处。</summary>
        public Dictionary<string, Dictionary<string, int>> VerifyPatches()
        {
            var o = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            foreach (var kv in CodePatch)
            {
                List<uint> saved;
                int savedCount;
                lock (_gate) savedCount = _patches.TryGetValue(kv.Key, out saved) && saved != null ? saved.Count : 0;
                o[kv.Key] = new Dictionary<string, int>(StringComparer.Ordinal)
                {
                    { "orig", ScanBytes(kv.Value.Orig).Count },
                    { "patched", ScanBytes(kv.Value.Dock).Count },
                    { "saved", savedCount },
                };
            }
            return o;
        }

        // ── 瞬移 ──────────────────────────────────────────────────────
        /// <summary>读实体 +0x268 的朝向，按 8 档方向把坐标平移 N。</summary>
        public bool Warp(double grids, out string msg)
        {
            if (!Connected) { msg = "未连接游戏进程"; return false; }
            uint e = Entity();
            if (e == 0) { msg = "未定位到本地玩家实体（实体链为空）"; return false; }

            uint d = U32(e + (uint)OFF_DIR);
            int bucket = (int)Math.Round((d % 360) / 45.0) % 8;
            if (bucket < 0) bucket += 8;
            int dx = DirVec[bucket, 0], dy = DirVec[bucket, 1];

            uint xa = AddrOf("posx"), ya = AddrOf("posy");
            if (xa == 0 || ya == 0) { msg = "坐标地址为空（实体链为空）"; return false; }

            float x0 = F32(xa), y0 = F32(ya);
            float nx = (float)(x0 + dx * grids), ny = (float)(y0 + dy * grids);
            if (dx != 0) WriteRaw(xa, BitConverter.GetBytes(nx));
            if (dy != 0) WriteRaw(ya, BitConverter.GetBytes(ny));

            msg = string.Format(CultureInfo.InvariantCulture,
                "方向 {0}° → 位移 {1:0.00}：X {2:0.0}→{3:0.0}  Y {4:0.0}→{5:0.0}",
                d, grids, x0, nx, y0, ny);
            return true;
        }

        // ── 锁定线程 ──────────────────────────────────────────────────
        void EnsureLockThread()
        {
            lock (_gate)
            {
                if (_lockThread != null && _lockThread.IsAlive) return;
                _lockThread = new Thread(LockLoop) { IsBackground = true, Name = "wilds-lock" };
                _lockThread.Start();
            }
        }

        /// <summary>锁定线程：数值锁定 50ms 一轮，顺带处理 锁定体力 / 快刀。</summary>
        void LockLoop()
        {
            while (true)
            {
                Thread.Sleep(50);
                if (!Connected) continue;
                try
                {
                    List<KeyValuePair<string, double>> items;
                    bool stam, fast;
                    lock (_gate)
                    {
                        items = new List<KeyValuePair<string, double>>(_locks);
                        stam = _lockStamina;
                        _sw.TryGetValue("fast", out fast);
                    }
                    foreach (var kv in items)
                    {
                        string m;
                        WriteVal(kv.Key, kv.Value, out m);
                    }
                    if (stam || fast)
                    {
                        uint e = Entity();
                        if (e != 0)
                        {
                            if (stam)
                            {
                                uint cap = U32(e + 0x260);
                                if (cap != 0) WriteRaw(e + 0x25C, BitConverter.GetBytes(cap));
                            }
                            if (fast)
                            {
                                uint n = U32(e + (uint)OFF_WB);
                                if (n != 0) WriteRaw(n + (uint)OFF_WB_ATK, new byte[] { WB_VALUE });
                            }
                        }
                    }
                    bool endless;
                    lock (_gate) endless = _sw.TryGetValue("endless_pick", out bool ep) && ep;
                    if (endless) EndlessPickStep();
                    Interlocked.Exchange(ref _lockLast, Environment.TickCount64);
                }
                catch { }
            }
        }

        /// <summary>
        /// 无限选 BUFF：一局能升几档由 BattleManager+0xC4 等级分数表的长度决定
        /// （自带道具 10 档、不带 9 档），档位用完就再也刷不出三张卡。
        /// 这里把分数等级索引钉在最高档的**前一级**，再两段式重写当局分数，
        /// 让游戏自己再走一次「升级 → 出卡 → 三张卡」，于是每点掉一手就又有一手新的。
        /// 等级始终落在配置范围内，不会踩到按等级取配置的那条越界崩溃。
        /// </summary>
        void EndlessPickStep()
        {
            try
            {
                uint bm = BattleManager();
                if (bm == 0) return;
                uint thr = U32(bm + (uint)OFF_THR);
                uint thrEnd = U32(bm + (uint)OFF_THR_END);
                if (thr == 0 || thrEnd <= thr) return;
                int maxLv = (int)((thrEnd - thr) / 4);
                if (maxLv < 3) return;
                int top = maxLv - 1;      // 最高可升到的分数等级索引
                int freeze = top - 1;     // 钉住的档位：freeze+1 == top < maxLv，升级检查放行
                if (freeze < 1) return;

                uint ent = Entity();
                if (ent == 0) return;
                int lv = I32(ent + (uint)OFF_SCORELV);
                long now = Environment.TickCount64;

                int cnt = 0;
                if (RefreshHero())
                {
                    uint b, e;
                    lock (_gate) { b = _vecBegin; e = _vecEnd; }
                    cnt = (int)((e - b) / 16);
                }

                lock (_gate)
                {
                    if (now < _epNext) return;
                    if (cnt > _epCount) _epCount = cnt;   // 这一手已经被点掉

                    if (_epPhase == 1)
                    {
                        // 第二段：分数抬到阈值 → 游戏判定可升级 → 重新出三张卡
                        int need = I32(thr + (uint)(freeze + 1) * 4);
                        if (need <= 0) { _epPhase = 0; return; }
                        WriteRaw(ent + (uint)OFF_SCORE, BitConverter.GetBytes(need));
                        _epPhase = 0;
                        _epDeals++;
                        _epNext = now + 2000;
                        Log("无限选BUFF：已回到第 " + (freeze + 1).ToString(CultureInfo.InvariantCulture)
                            + " 档并补满分数，等游戏重新出牌");
                        return;
                    }

                    if (lv < top) return;     // 还在正常升级，不干预

                    // 每局最多送 40 手：卡池计划条目会随出牌一直累加，给个上限避免无限膨胀
                    if (_epDeals >= 40)
                    {
                        _sw["endless_pick"] = false;
                        Log("无限选BUFF：本局已送出 40 手，自动关闭（重新打开可继续）");
                        return;
                    }

                    int next = I32(thr + (uint)(freeze + 1) * 4);
                    if (next <= 0) return;
                    // 第一段：档位回退 + 分数压到阈值下一分（制造一次分数变化）
                    WriteRaw(ent + (uint)OFF_SCORELV, BitConverter.GetBytes(freeze));
                    WriteRaw(ent + (uint)OFF_LASTEP, BitConverter.GetBytes(freeze));
                    WriteRaw(ent + (uint)OFF_SCORE, BitConverter.GetBytes(next - 1));
                    _epPhase = 1;
                    _epNext = now + 120;
                }
            }
            catch (Exception ex) { Log("无限选BUFF 异常: " + ex.Message); }
        }

        // ── 状态汇总 ──────────────────────────────────────────────────        /// <summary>一次轮询返回所有数值项的当前值 + 锁定状态 + 开关状态。</summary>
        public Dictionary<string, object> CheatState()
        {
            var known = new Dictionary<string, bool>(StringComparer.Ordinal);
            foreach (var s in SwitchList) known[s.Key] = s.Impl;

            var outMap = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "ready", false },
                { "values", new Dictionary<string, object>(StringComparer.Ordinal) },
                { "locks", new List<string>() },
                { "switches", new Dictionary<string, bool>(StringComparer.Ordinal) },
                { "known", known },
                { "patched", new List<string>() },
                { "warpValue", 0.0 },
            };

            List<string> locks;
            Dictionary<string, bool> sws = new Dictionary<string, bool>(StringComparer.Ordinal);
            List<string> patched;
            double warpValue;
            lock (_gate)
            {
                locks = new List<string>(_locks.Keys);
                foreach (var kv in _sw) sws[kv.Key] = kv.Value;
                patched = new List<string>(_patches.Keys);
                warpValue = _warpValue;
            }
            locks.Sort(StringComparer.Ordinal);
            patched.Sort(StringComparer.Ordinal);
            sws["item_interval"] = ItemIntervalOn;
            sws["skill_pick"] = SkillPickOn;
            outMap["locks"] = locks;
            outMap["switches"] = sws;
            outMap["patched"] = patched;
            outMap["warpValue"] = warpValue;

            if (!Connected) return outMap;

            uint ent = Entity();
            outMap["ready"] = ent != 0;
            if (ent == 0) return outMap;

            uint stat = StatNode(), pos = PosNode();
            var values = (Dictionary<string, object>)outMap["values"];
            foreach (var c in CheatList)
            {
                uint a = AddrOf(c.Key, ent, stat, pos);
                if (a == 0) values[c.Key] = null;
                else if (c.Typ == "f32") values[c.Key] = Math.Round(F32(a), 3);
                else values[c.Key] = U32(a);
            }
            outMap["dir"] = U32(ent + (uint)OFF_DIR);
            outMap["posNode"] = pos != 0 ? "0x" + pos.ToString("X8") : string.Empty;
            outMap["statNode"] = stat != 0 ? "0x" + stat.ToString("X8") : string.Empty;
            return outMap;
        }

        // ── 故意保留的空实现位（弹窗补丁）──────────────────────────────
        void PatchPopup()
        {
            try
            {
                uint logic;
                lock (_gate) logic = _logic;
                if (logic == 0) return;
                uint addr = logic + 0x4D02A;
                var cur = Read(addr, 6);
                if (cur == null || cur.Length < 6) return;
                if (cur[0] == 0x83 && cur[1] == 0xC4)
                {
                    Log("弹窗补丁已在位");
                    return;
                }
                uint expect = (logic + 0xC8194) & 0xFFFFFFFFu;
                if (cur[0] != 0xFF || cur[1] != 0x15 || BitConverter.ToUInt32(cur, 2) != expect)
                {
                    Log("弹窗补丁跳过：字节不符 " + Hex(cur));
                    return;
                }
                var patch = new byte[] { 0x83, 0xC4, 0x10, 0x90, 0x90, 0x90 };
                bool ok = WriteRaw(addr, patch);
                IntPtr h;
                lock (_gate) h = _h;
                if (h != IntPtr.Zero) Native.FlushInstructionCache(h, P(addr), 6);
                Log(ok ? "弹窗补丁已应用" : "弹窗补丁写入失败");
            }
            catch (Exception ex) { Log("弹窗补丁异常: " + ex.Message); }
        }

        // ── 技能对象索引 ──────────────────────────────────────────────
        /// <summary>卡池里 SkillConfig 的 vtable，用作类型校验。随 ASLR 变化，不能硬编码。</summary>
        uint ConfigVtable()
        {
            lock (_gate) { if (_cfgVt != 0) return _cfgVt; }
            if (!RefreshHero()) return 0;

            uint begin, end;
            lock (_gate) { begin = _vecBegin; end = _vecEnd; }
            int n = (int)((end - begin) / 16);
            for (int i = 0; i < n; i++)
            {
                uint p = U32(begin + (uint)(i * 16));
                if (p == 0) continue;
                uint vt = U32(p);
                if (vt > 0x00400000 && vt < 0x7FFF0000)
                {
                    lock (_gate) _cfgVt = vt;
                    return vt;
                }
            }
            return 0;
        }

        /// <summary>目标 cfg 已经在卡池里时，直接复用游戏自己创建的那个对象。</summary>
        uint PoolConfig(int cfg)
        {
            if (!RefreshHero()) return 0;
            uint begin, end;
            lock (_gate) { begin = _vecBegin; end = _vecEnd; }
            int n = (int)((end - begin) / 16);
            for (int i = 0; i < n; i++)
            {
                uint p = U32(begin + (uint)(i * 16));
                if (p != 0 && U32(p + 4) == (uint)cfg) return p;
            }
            return 0;
        }

        uint AnchorPtr()
        {
            try
            {
                if (!RefreshHero()) return 0;
                uint begin, end;
                lock (_gate) { begin = _vecBegin; end = _vecEnd; }
                int n = (int)((end - begin) / 16);
                if (n < 1) return 0;
                var raw = Read(begin + (uint)((n - 1) * 16), 4);
                return raw == null ? 0u : BitConverter.ToUInt32(raw, 0);
            }
            catch { return 0; }
        }

        uint FindCfg(int cfg)
        {
            lock (_gate)
            {
                uint cached;
                if (_ptrMap.TryGetValue(cfg, out cached)) return cached;
            }

            uint hit = PoolConfig(cfg);
            if (hit != 0)
            {
                lock (_gate) _ptrMap[cfg] = hit;
                return hit;
            }

            uint anchor = AnchorPtr();
            if (anchor == 0) return 0;

            // 只认和卡池同 vtable 的对象：堆里同一串 cfgId 还会出现在技能表、
            // 缓存、UI 节点等结构里，它们第 4 字节同样是"像代码指针"的值，
            // 直接按"前 4 字节像指针"取第一条会拿到类型不对的对象。
            uint vt = ConfigVtable();
            if (vt == 0) return 0;

            long lo = Math.Max(0, (long)anchor - 0x200000);
            long hi = (long)anchor + 0x200000;
            long addr = lo;
            long deadline = Environment.TickCount64 + 4000;
            IntPtr h;
            lock (_gate) h = _h;

            while (addr < hi && Environment.TickCount64 < deadline)
            {
                Native.MEMORY_BASIC_INFORMATION mbi;
                if ((long)Native.VirtualQueryEx(h, (IntPtr)addr, out mbi,
                        (nuint)Marshal.SizeOf(typeof(Native.MEMORY_BASIC_INFORMATION))) == 0) break;
                long baseAddr = (long)mbi.BaseAddress;
                long size = (long)mbi.RegionSize;
                if (size <= 0) break;
                long regEnd = baseAddr + size;
                long start = Math.Max(baseAddr, lo);
                long stop = Math.Min(regEnd, hi);

                if (stop > start && mbi.State == Native.MEM_COMMIT
                    && Native.IsReadable(mbi.Protect) && (mbi.Protect & Native.PAGE_GUARD) == 0)
                {
                    int length = (int)(stop - start);
                    if (length <= 0x800000)
                    {
                        var data = Read((uint)start, length);
                        if (data != null && data.Length >= 8)
                        {
                            int cnt = data.Length / 4;
                            var ints = MemoryMarshal.Cast<byte, int>(data.AsSpan(0, cnt * 4));
                            for (int k = 0; k < ints.Length; k++)
                            {
                                if (ints[k] != cfg) continue;
                                int off = k * 4;
                                if (off < 4) continue;
                                if (BitConverter.ToUInt32(data, off - 4) == vt)
                                {
                                    uint ptr = (uint)(start + off - 4);
                                    lock (_gate) _ptrMap[cfg] = ptr;
                                    return ptr;
                                }
                            }
                        }
                    }
                }
                addr = regEnd;
            }
            return 0;
        }

        public void BuildMap()
        {
            lock (_gate) { _mapReady = false; _mapProgress = 0; }

            var targets = new HashSet<int>(SkillDb.CfgSet);
            var found = new Dictionary<int, uint>();
            long addr = 0;
            long scanned = 0;
            IntPtr h;
            lock (_gate) h = _h;
            if (h == IntPtr.Zero) return;

            while (addr < 0x7FFF0000L)
            {
                Native.MEMORY_BASIC_INFORMATION mbi;
                if ((long)Native.VirtualQueryEx(h, (IntPtr)addr, out mbi,
                        (nuint)Marshal.SizeOf(typeof(Native.MEMORY_BASIC_INFORMATION))) == 0) break;
                long baseAddr = (long)mbi.BaseAddress;
                long size = (long)mbi.RegionSize;
                if (size <= 0) break;

                if (mbi.State == Native.MEM_COMMIT && Native.IsReadable(mbi.Protect)
                    && (mbi.Protect & Native.PAGE_GUARD) == 0
                    && size >= 0x1000 && size <= 0x4000000)
                {
                    var data = Read((uint)baseAddr, (int)size);
                    if (data != null && data.Length >= 8)
                    {
                        int cnt = data.Length / 4;
                        var ints = MemoryMarshal.Cast<byte, int>(data.AsSpan(0, cnt * 4));
                        for (int k = 0; k < ints.Length; k++)
                        {
                            int cfg = ints[k];
                            if (!targets.Contains(cfg)) continue;
                            int off = k * 4;
                            if (off < 4) continue;
                            if (found.ContainsKey(cfg)) continue;
                            uint head = BitConverter.ToUInt32(data, off - 4);
                            if (head > 0x00400000 && head < 0x7FFF0000)
                                found[cfg] = (uint)(baseAddr + off - 4);
                        }
                        scanned += data.Length;
                        int prog = (int)(scanned / 9000000);
                        lock (_gate) _mapProgress = Math.Min(99, prog);
                    }
                }
                addr = baseAddr + size;
            }

            lock (_gate)
            {
                _ptrMap = found;
                _mapReady = true;
                _mapProgress = 100;
            }
            Log("技能索引完成：" + found.Count + " / " + SkillDb.Skills.Count);
        }

        // ── 卡组 ──────────────────────────────────────────────────────
        public List<Dictionary<string, object>> Cards()
        {
            var outList = new List<Dictionary<string, object>>();
            if (!RefreshHero()) return outList;
            uint begin, end;
            lock (_gate) { begin = _vecBegin; end = _vecEnd; }
            int n = (int)((end - begin) / 16);
            for (int i = Math.Max(0, n - 3); i < n; i++)
            {
                uint e = begin + (uint)(i * 16);
                var raw = Read(e, 16);
                if (raw == null) continue;
                uint ptr = BitConverter.ToUInt32(raw, 0);
                int cfg = ptr != 0 ? (int)U32(ptr + 4) : 0;
                Skill sk = null;
                bool has = cfg != 0 && SkillDb.ByCfg.TryGetValue(cfg, out sk);
                outList.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "cfg", cfg },
                    { "slot", outList.Count },
                    { "icon", SkillDb.IconFor(Path.Combine(_rootDir, "icons"), cfg) },
                    { "name", has ? sk.Name : ("未知 " + cfg) },
                    { "id", has ? sk.Id : 0 },
                    { "cat", has ? sk.Cat : string.Empty },
                    { "lv", has ? sk.Lv : 0 },
                });
            }
            return outList;
        }

        public int Level()
        {
            if (!RefreshHero()) return 0;
            uint begin, end;
            lock (_gate) { begin = _vecBegin; end = _vecEnd; }
            return (int)((end - begin) / 16 / 3);
        }

        public bool Apply(int[] ids, double hold, out string msg)
        {
            if (!RefreshHero()) { msg = "角色未就绪（还没进对局）"; return false; }
            uint begin, end;
            lock (_gate) { begin = _vecBegin; end = _vecEnd; }
            int n = (int)((end - begin) / 16);
            if (n < 3) { msg = "当前没有三张卡"; return false; }

            var plan = new uint[3];
            var names = new List<string>();
            int slots = Math.Min(3, ids == null ? 0 : ids.Length);
            for (int i = 0; i < slots; i++)
            {
                if (ids[i] == 0) continue;
                Skill sk;
                if (!SkillDb.ById.TryGetValue(ids[i], out sk)) continue;
                uint ptr = FindCfg(sk.Cfg);
                if (ptr == 0) { msg = "找不到「" + sk.Name + "」的配置对象"; return false; }
                plan[i] = ptr;
                names.Add(sk.Name);
            }
            bool any = false;
            foreach (uint p in plan) if (p != 0) any = true;
            if (!any) { msg = "没有可写入的卡"; return false; }

            lock (_gate)
            {
                _armPlan = plan;
                _armUntil = Environment.TickCount64 + (long)(hold * 1000);
                _armCount = n;
            }
            WriteOnce();
            lock (_gate)
            {
                if (_armThread == null || !_armThread.IsAlive)
                {
                    _armThread = new Thread(ArmLoop) { IsBackground = true, Name = "wilds-arm" };
                    _armThread.Start();
                }
            }
            msg = "已装填：" + string.Join("、", names)
                + string.Format(CultureInfo.InvariantCulture, "（{0} 秒内点卡生效）", (int)hold);
            return true;
        }

        void WriteOnce()
        {
            uint[] plan; int count;
            lock (_gate)
            {
                plan = _armPlan;
                count = _armCount;
            }
            if (plan == null) return;
            try
            {
                if (!RefreshHero()) return;
                uint begin, end;
                lock (_gate) { begin = _vecBegin; end = _vecEnd; }
                int n = (int)((end - begin) / 16);
                if (n < 3 || n != count)
                {
                    lock (_gate) { _armPlan = null; _armUntil = 0; }
                    return;
                }
                uint baseAddr = begin + (uint)((n - 3) * 16);
                for (int i = 0; i < 3; i++)
                {
                    uint ptr = plan[i];
                    if (ptr == 0) continue;
                    var cur = Read(baseAddr + (uint)(i * 16), 16);
                    if (cur == null) continue;
                    uint p8 = BitConverter.ToUInt32(cur, 8);
                    uint pc = BitConverter.ToUInt32(cur, 12);
                    var entry = new byte[16];
                    Buffer.BlockCopy(BitConverter.GetBytes(ptr), 0, entry, 0, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes((uint)60), 0, entry, 4, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(p8), 0, entry, 8, 4);
                    Buffer.BlockCopy(BitConverter.GetBytes(pc), 0, entry, 12, 4);
                    WriteRaw(baseAddr + (uint)(i * 16), entry);
                }
            }
            catch { }
        }

        void ArmLoop()
        {
            while (true)
            {
                long until;
                lock (_gate) until = _armUntil;
                if (until == 0 || Environment.TickCount64 > until)
                {
                    lock (_gate) { _armPlan = null; _armUntil = 0; }
                    return;
                }
                WriteOnce();
                Thread.Sleep(80);
            }
        }

        // ── 玩家控制 ──────────────────────────────────────────────────
        //
        // 实体表 BattleManager+0x14 是 vector<pair<playerKey, Entity*>>，元素 8 字节。
        // 里面混着场景格子、特效、宠物、召唤物、掉落的箱子 —— 一局能到 250 条，
        // 但真正的玩家角色只有 6~8 条。唯一靠得住的判据是模型路径前缀：
        //     character/babarian/xxx.c3b   → 玩家（含人机）
        //     character/effect/…  scene/…  all/pet_…  → 都不是
        // 阵营 +0x11C：1/2/3 = 三支队伍，101 = 中立物件。
        //
        // 分数字段 +0x13C 是客户端权威的（写完服务器不回滚）；
        // 血量 +0x258 / 上限 +0x254 / 坐标 +0x2C 不是 —— 服务器下一帧会拉回去，
        // 所以批量修改之外还要有「持续写」的模式，见 PlayerOp / PlayerLoop。

        const int OFF_CAMP = 0x11C;   // int  阵营
        const int OFF_HP = 0x258;     // int  当前血量
        const int OFF_HPM = 0x254;    // int  血量上限
        const int OFF_LVL = 0x120;    // int  等级
        const int OFF_MODEL = 0x28;   // char* 模型资源路径

        sealed class HeroModelName
        {
            public HeroModelName() { }
            public int HeroId { get; set; }
            public string HeroName { get; set; }
            public int SkinId { get; set; }
            public string SkinName { get; set; }
        }

        static readonly Dictionary<string, HeroModelName> PlayerModelNames = LoadPlayerModelNames();
        static readonly Encoding NicknameUtf8 = new UTF8Encoding(false, true);

        static Dictionary<string, HeroModelName> LoadPlayerModelNames()
        {
            using (var stream = typeof(GameMemory).Assembly.GetManifestResourceStream("KGrdzz.PlayerModelNames.json"))
            {
                if (stream == null) throw new InvalidOperationException("缺少玩家角色名称资源");
                var names = JsonSerializer.Deserialize<Dictionary<string, HeroModelName>>(stream);
                if (names == null || names.Count != 90)
                    throw new InvalidDataException("玩家角色名称资源条目数异常");
                return new Dictionary<string, HeroModelName>(names, StringComparer.Ordinal);
            }
        }

        internal sealed class PlayerInfo
        {
            public int Key;
            public uint Ent;
            public int Camp;
            public int Hp;
            public int HpMax;
            public int Score;
            public int Level;
            public bool? Alive;
            public float X;
            public float Y;
            public string Model = string.Empty;
            public string Nickname = string.Empty;
            public string Character = string.Empty;
            public string Skin = string.Empty;
            public bool Me;
            public int AiType;      // Hero::getAIType()：0=真人操控，非0=AI 接管
            public bool Bot;

            public Dictionary<string, object> ToMap()
            {
                return new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "key", Key },
                    { "ent", Ent },
                    { "camp", Camp },
                    { "hp", Hp },
                    { "hpMax", HpMax },
                    { "score", Score },
                    { "level", Level },
                    { "alive", Alive },
                    { "x", Math.Round((double)X, 2) },
                    { "y", Math.Round((double)Y, 2) },
                    { "model", Model },
                    { "nickname", Nickname },
                    { "character", Character },
                    { "skin", Skin },
                    { "me", Me },
                    { "aiType", AiType },
                    { "bot", Bot },
                };
            }
        }

        /// <summary>一个玩家身上挂着的持续写策略。按 playerKey 绑定，不按指针 ——
        /// 实体对象会被销毁重建，指针每局都变，key 才稳定。</summary>
        internal sealed class PlayerOp
        {
            public int Key;
            public uint EntityAddress;
            public bool HpOn;  public int HpVal;
            public bool MaxOn; public int MaxVal;
            public bool PullOn;
            public string PullLayout = "eight";
            public int PullDirection;
            public float PullDistance = 1.6f;
            public bool KillOn;
            public string KillError;
            public bool ReviveOn;
            public string ReviveError;
        }

        readonly object _pgGate = new object();
        readonly List<PlayerOp> _playerOps = new List<PlayerOp>();
        Thread _playerThread;
        uint _playerBattle;
        uint _playerFrame;

        string ReadCStr(uint addr, int max)
        {
            if (addr == 0) return string.Empty;
            var buf = Read(addr, max);
            if (buf == null) return string.Empty;
            int z = Array.IndexOf(buf, (byte)0);
            if (z < 0) z = max;
            try { return Encoding.UTF8.GetString(buf, 0, z); }
            catch { return string.Empty; }
        }

        static bool IsPlayerModel(string m)
        {
            return !string.IsNullOrEmpty(m)
                && m.StartsWith("character/babarian/", StringComparison.OrdinalIgnoreCase)
                && m.EndsWith(".c3b", StringComparison.OrdinalIgnoreCase);
        }

        static bool IsIdentityRange(uint addr, uint length)
        {
            return addr >= 0x10000 && length > 0 && (ulong)addr + length <= 0x7FFF0000UL;
        }

        Dictionary<int, string> ReadPlayerNicknames()
        {
            // PlayerInfoManager is embedded at this RVA, not a pointer slot.
            var names = new Dictionary<int, string>();
            uint logic;
            lock (_gate) logic = _logic;
            ulong manager = (ulong)logic + 0xF7238;
            if (logic == 0 || manager + 0x28 > 0x7FFF0000UL) return names;
            uint vector = (uint)manager + 0x20;
            var bounds = Read(vector, 8);
            if (bounds == null) return names;
            uint begin = BitConverter.ToUInt32(bounds, 0);
            uint end = BitConverter.ToUInt32(bounds, 4);
            if (end <= begin || (end - begin) % 4 != 0) return names;
            uint size = end - begin;
            if (size > 1024 * 4 || !IsIdentityRange(begin, size)) return names;
            var entries = Read(begin, (int)size);
            if (entries == null) return names;

            for (int offset = 0; offset < entries.Length; offset += 4)
            {
                uint pi = BitConverter.ToUInt32(entries, offset);
                if (!IsIdentityRange(pi, 0x20)) continue;
                var info = Read(pi, 0x20);
                if (info == null) continue;
                int key = BitConverter.ToInt32(info, 4);
                uint length = BitConverter.ToUInt32(info, 0x18);
                uint capacity = BitConverter.ToUInt32(info, 0x1C);
                if (length == 0 || length > 256 || length > capacity || capacity > 4096) continue;
                uint data = capacity < 16 ? pi + 8 : BitConverter.ToUInt32(info, 8);
                if (!IsIdentityRange(data, length + 1)) continue;
                var text = Read(data, (int)length + 1);
                if (text == null || text[(int)length] != 0 || Array.IndexOf(text, (byte)0) != (int)length) continue;
                // Discard records changed while their heap string was being read.
                var current = Read(pi, 0x20);
                if (current == null || !info.AsSpan().SequenceEqual(current)) continue;
                try { names[key] = NicknameUtf8.GetString(text, 0, (int)length); }
                catch (DecoderFallbackException) { }
            }

            var latest = Read(vector, 8);
            if (latest == null || !bounds.AsSpan().SequenceEqual(latest)) names.Clear();
            return names;
        }

        // GameLogic!Entity::getIsAlive (RVA 0xBFE0): state slot 8 at +0xF8,
        // state+4 == 0 means alive. HP alone does not determine engine state.
        bool? PlayerAlive(uint ent)
        {
            uint state = U32(ent + 0xF8);
            var flag = state == 0 ? null : Read(state + 4, 1);
            return flag == null ? (bool?)null : flag[0] == 0;
        }

        /// <summary>当前对局的全场玩家（含人机、含已阵亡的）。不在对局时返回空表。</summary>
        public List<PlayerInfo> Players()
        {
            var list = new List<PlayerInfo>();
            uint bm = BattleManager();
            if (bm == 0) return list;
            uint hero = Entity();
            uint begin = U32(bm + 0x14), end = U32(bm + 0x18);
            if (begin == 0 || end <= begin) return list;
            long n = (end - begin) / 8;
            if (n <= 0 || n > 8192) return list;
            var raw = Read(begin, (int)n * 8);
            if (raw == null) return list;
            // Rebuild for each poll so reused player keys never retain a previous match's nickname.
            var nicknames = ReadPlayerNicknames();

            for (int i = 0; i < (int)n; i++)
            {
                int key = BitConverter.ToInt32(raw, i * 8);
                uint ent = BitConverter.ToUInt32(raw, i * 8 + 4);
                if (ent == 0) continue;
                string model = ReadCStr(U32(ent + (uint)OFF_MODEL), 80);
                if (!IsPlayerModel(model)) continue;
                string nickname;
                nicknames.TryGetValue(key, out nickname);
                HeroModelName modelName;
                PlayerModelNames.TryGetValue(model, out modelName);

                var p = new PlayerInfo
                {
                    Key = key,
                    Ent = ent,
                    Camp = I32(ent + (uint)OFF_CAMP),
                    Hp = (int)U32(ent + (uint)OFF_HP),
                    HpMax = (int)U32(ent + (uint)OFF_HPM),
                    Score = I32(ent + (uint)OFF_SCORE),
                    Level = I32(ent + (uint)OFF_LVL),
                    Alive = PlayerAlive(ent),
                    Model = model,
                    Nickname = nickname ?? string.Empty,
                    Character = modelName?.HeroName ?? string.Empty,
                    Skin = modelName == null || string.Equals(modelName.HeroName, modelName.SkinName, StringComparison.Ordinal)
                        ? string.Empty : modelName.SkinName ?? string.Empty,
                    Me = ent == hero,
                    AiType = I32(ent + (uint)OFF_AI),
                };
                p.Bot = p.AiType != 0;
                uint node = U32(ent + (uint)OFF_POS);
                if (node != 0)
                {
                    var xy = Read(node + 0x2C, 8);
                    if (xy != null)
                    {
                        p.X = BitConverter.ToSingle(xy, 0);
                        p.Y = BitConverter.ToSingle(xy, 4);
                    }
                }
                list.Add(p);
            }
            list.Sort(delegate (PlayerInfo a, PlayerInfo b)
            {
                if (a.Me != b.Me) return a.Me ? -1 : 1;
                if (a.Camp != b.Camp) return a.Camp.CompareTo(b.Camp);
                return b.Score.CompareTo(a.Score);
            });
            return list;
        }

        uint EntOfKey(int key)
        {
            uint bm = BattleManager();
            if (bm == 0) return 0;
            uint begin = U32(bm + 0x14), end = U32(bm + 0x18);
            if (begin == 0 || end <= begin) return 0;
            long n = (end - begin) / 8;
            if (n <= 0 || n > 8192) return 0;
            var raw = Read(begin, (int)n * 8);
            if (raw == null) return 0;
            for (int i = 0; i < (int)n; i++)
                if (BitConverter.ToInt32(raw, i * 8) == key)
                {
                    uint ent = BitConverter.ToUInt32(raw, i * 8 + 4);
                    return ent != 0 && IsPlayerModel(ReadCStr(U32(ent + (uint)OFF_MODEL), 80)) ? ent : 0;
                }
            return 0;
        }

        bool WriteI32(uint addr, int v)
        {
            return WriteRaw(addr, BitConverter.GetBytes(v));
        }

        bool WriteF32Pair(uint addr, float x, float y)
        {
            var buf = new byte[8];
            Buffer.BlockCopy(BitConverter.GetBytes(x), 0, buf, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(y), 0, buf, 4, 4);
            return WriteRaw(addr, buf);
        }

        /// <summary>批量改血量 / 上限 / 分数 / 坐标。null 表示这一项不动。
        /// 坐标写的是 pos 节点（ent+0x10 → +0x2C/+0x30）。</summary>
        public bool ApplyPlayers(int[] keys, int? hp, int? hpMax, int? score,
                                 float? x, float? y, out string msg)
            => ApplyPlayers(keys, hp, hpMax, score, x, y, null, null, out msg);

        // 带「等级修改」的重载：level 写实体 +0x120（面板等级），scoreLv 写 +0x140
        // （技能等级，决定出卡档位）。两者都只是字段写入，游戏自己的升级判定才真正推进档位。
        public bool ApplyPlayers(int[] keys, int? hp, int? hpMax, int? score,
                                 float? x, float? y, int? level, int? scoreLv, out string msg)
        {
            if (keys == null || keys.Length == 0)
            {
                msg = "没有选中玩家";
                return false;
            }
            if (!hp.HasValue && !hpMax.HasValue && !score.HasValue && !x.HasValue && !y.HasValue
                && !level.HasValue && !scoreLv.HasValue)
            { msg = "至少填写一项数值"; return false; }
            if ((x.HasValue && !float.IsFinite(x.Value)) || (y.HasValue && !float.IsFinite(y.Value)))
            { msg = "坐标必须是有限数值"; return false; }
            lock (_pgGate)
            {
                uint bm = BattleManager();
                if (bm == 0 || I32(bm + (uint)OFF_STATE) != 2)
                { msg = "当前没有可控制的对局"; return false; }
                int complete = 0, partial = 0, failed = 0;
                var errors = new List<string>();
                foreach (int k in new HashSet<int>(keys))
                {
                    uint ent = EntOfKey(k);
                    if (ent == 0)
                    { failed++; errors.Add("#" + k + " 玩家已离场"); continue; }
                    int written = 0;
                    var bad = new List<string>();
                    void Record(string field, bool success)
                    { if (success) written++; else bad.Add(field); }
                    if (hpMax.HasValue) Record("上限", WriteI32(ent + (uint)OFF_HPM, Math.Max(0, hpMax.Value)));
                    if (hp.HasValue) Record("血量", WriteI32(ent + (uint)OFF_HP, Math.Max(0, hp.Value)));
                    if (score.HasValue) Record("分数", WriteI32(ent + (uint)OFF_SCORE, Math.Max(0, score.Value)));
                    if (level.HasValue) Record("等级", WriteI32(ent + (uint)OFF_LVL, Math.Max(1, level.Value)));
                    if (scoreLv.HasValue) Record("技能等级", WriteI32(ent + (uint)OFF_SCORELV, Math.Max(0, scoreLv.Value)));
                    if (x.HasValue || y.HasValue)
                    {
                        uint node = U32(ent + (uint)OFF_POS);
                        var old = node == 0 ? null : Read(node + 0x2C, 8);
                        Record("坐标", old != null && WriteF32Pair(node + 0x2C,
                            x ?? BitConverter.ToSingle(old, 0), y ?? BitConverter.ToSingle(old, 4)));
                    }
                    if (bad.Count == 0) complete++;
                    else
                    {
                        if (written > 0) partial++; else failed++;
                        errors.Add("#" + k + " 写入失败：" + string.Join("、", bad));
                    }
                }
                var parts = new List<string>();
                if (hp.HasValue) parts.Add("血量 " + Math.Max(0, hp.Value));
                if (hpMax.HasValue) parts.Add("上限 " + Math.Max(0, hpMax.Value));
                if (score.HasValue) parts.Add("分数 " + Math.Max(0, score.Value));
                if (level.HasValue) parts.Add("等级 " + Math.Max(1, level.Value));
                if (scoreLv.HasValue) parts.Add("技能等级 " + Math.Max(0, scoreLv.Value));
                if (x.HasValue) parts.Add("X " + x.Value.ToString("0.##", CultureInfo.InvariantCulture));
                if (y.HasValue) parts.Add("Y " + y.Value.ToString("0.##", CultureInfo.InvariantCulture));
                msg = string.Join(" / ", parts) + " → 完整成功 " + complete + " 名";
                if (partial > 0) msg += "，部分成功 " + partial + " 名";
                if (failed > 0) msg += "，失败 " + failed + " 名";
                if (errors.Count > 0) msg += "；" + string.Join("；", errors);
                return partial == 0 && failed == 0 && complete > 0;
            }
        }

        /// <summary>开关一类持续写。mode：
        ///   pull  —— 吸人（每 50ms 把目标坐标写成本地玩家周围一圈）
        ///   kill  —— 死亡保持（触发游戏死亡回调，持续延后复活阶段；轮询保持）
        ///   revive —— 死亡立即复活（清死亡标志 state+4，回满血，清两条复活计时）
        ///   hp    —— 锁血（持续写 value，服务器拉回来也压回去）
        ///   hpmax —— 锁上限
        /// </summary>
        public bool SetPlayerMode(int[] keys, string mode, bool on, int? value, out string msg,
                                  string pullLayout = "eight", int pullDirection = 0, float pullDistance = 1.6f)
        {
            if (keys == null || keys.Length == 0)
            {
                msg = "没有选中玩家";
                return false;
            }
            mode = (mode ?? string.Empty).Trim().ToLowerInvariant();
            bool pull = mode == "pull";
            bool kill = mode == "kill";
            bool revive = mode == "revive";
            bool hp = mode == "hp";
            bool hpm = mode == "hpmax";
            if (!pull && !kill && !revive && !hp && !hpm)
            {
                msg = "未知模式 " + mode;
                return false;
            }
            if ((hp || hpm) && on && !value.HasValue)
            {
                msg = "锁血/锁上限要先给个数值";
                return false;
            }
            pullLayout = (pullLayout ?? "eight").Trim().ToLowerInvariant();
            if (pull && on && (pullLayout != "eight" && pullLayout != "direction"
                || pullDirection < 0 || pullDirection > 7
                || !float.IsFinite(pullDistance) || pullDistance < 0 || pullDistance > 100))
            {
                msg = "吸人参数无效：布局、方向0–7、距离0–100";
                return false;
            }
            lock (_pgGate)
            {
                uint bm = BattleManager();
                if (on && (bm == 0 || I32(bm + (uint)OFF_STATE) != 2))
                {
                    msg = "当前没有可控制的对局";
                    return false;
                }
                if (on)
                {
                    uint frame = U32(bm + (uint)OFF_FRAME);
                    if (_playerBattle != bm || frame < _playerFrame) _playerOps.Clear();
                    _playerBattle = bm;
                    _playerFrame = frame;
                }
                int applied = 0;
                uint localHero = pull && on ? Entity() : 0;
                foreach (int k in new HashSet<int>(keys))
                {
                    if (pull && on && EntOfKey(k) == localHero) continue;
                    PlayerOp op = null;
                    foreach (var o in _playerOps) if (o.Key == k) { op = o; break; }
                    if (op == null)
                    {
                        if (!on) continue;
                        uint ent = EntOfKey(k);
                        if (ent == 0) continue;
                        op = new PlayerOp { Key = k, EntityAddress = ent };
                        _playerOps.Add(op);
                    }
                    if (pull)
                    {
                        op.PullOn = on;
                        if (on)
                        {
                            op.PullLayout = pullLayout;
                            op.PullDirection = pullDirection;
                            op.PullDistance = pullDistance;
                        }
                    }
                    else if (kill) { op.KillOn = on; op.KillError = null; }
                    else if (revive) { op.ReviveOn = on; op.ReviveError = null; }
                    else if (hp) { op.HpOn = on; if (on) op.HpVal = value.Value; }
                    else { op.MaxOn = on; if (on) op.MaxVal = value.Value; }

                    if (!op.PullOn && !op.KillOn && !op.ReviveOn && !op.HpOn && !op.MaxOn)
                        _playerOps.Remove(op);
                    applied++;
                }
                if (_playerOps.Count > 0) EnsurePlayerThread();
                string label = pull ? "吸人" : kill ? "死亡保持" : revive ? "立即复活" : hp ? "锁血" : "锁上限";
                msg = label + (on ? " 已开启 · " : " 已关闭 · ") + applied + " 名玩家";
                return applied > 0 || !on;
            }
        }

        /// <summary>停止全部持续写。等待当前 tick 结束后返回，避免停写后残留一次写入。</summary>
        public void ClearPlayerOps()
        {
            lock (_pgGate)
            {
                _playerOps.Clear();
                _playerBattle = 0;
                _playerFrame = 0;
            }
        }

        public int PlayerOpCount
        {
            get { lock (_pgGate) return _playerOps.Count; }
        }

        /// <summary>当前挂着的持续写，给前端标出哪几行正被吸人/秒死。</summary>
        public List<Dictionary<string, object>> PlayerOpMap()
        {
            var list = new List<Dictionary<string, object>>();
            lock (_pgGate)
            {
                foreach (var o in _playerOps)
                {
                    list.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        { "key", o.Key },
                        { "pull", o.PullOn },
                        { "pullLayout", o.PullLayout },
                        { "pullDirection", o.PullDirection },
                        { "pullDistance", o.PullDistance },
                        { "kill", o.KillOn },
                        { "killError", o.KillError }, 
                        { "revive", o.ReviveOn },
                        { "reviveError", o.ReviveError },
                    });
                }
            }
            return list;
        }

        void EnsurePlayerThread()
        {
            if (_playerThread != null && _playerThread.IsAlive) return;
            _playerThread = new Thread(PlayerLoop);
            _playerThread.IsBackground = true;
            _playerThread.Name = "player-ctl";
            _playerThread.Start();
        }

        void PlayerLoop()
        {
            while (true)
            {
                lock (_pgGate)
                {
                    if (_playerOps.Count == 0) { _playerThread = null; return; }
                    try
                    {
                        uint bm = BattleManager();
                        uint frame = bm == 0 ? 0 : U32(bm + (uint)OFF_FRAME);
                        if (bm == 0 || bm != _playerBattle || frame < _playerFrame
                            || I32(bm + (uint)OFF_STATE) != 2)
                        {
                            _playerOps.Clear();
                            _playerBattle = 0;
                            _playerFrame = 0;
                            _playerThread = null;
                            return;
                        }
                        _playerFrame = frame;
                        // tick 与停写共用锁：停写返回后，旧快照不会继续回写。
                        PlayerTick(_playerOps.ToArray());
                    }
                    catch (Exception ex) { Log("玩家控制写入异常：" + ex.Message); }
                }
                Thread.Sleep(50);
            }
        }

        // 0=右，逆时针每45°一个方向；距离为游戏坐标单位。
        internal static float[] PullOffset(int direction, float distance)
        {
            double angle = Math.PI * direction / 4;
            return new[] { (float)Math.Cos(angle) * distance, (float)Math.Sin(angle) * distance };
        }

        void PlayerTick(PlayerOp[] ops)
        {
            uint hero = Entity();
            float hx = 0, hy = 0;
            bool heroPositionValid = false;
            if (hero != 0)
            {
                uint hn = U32(hero + (uint)OFF_POS);
                var position = hn == 0 ? null : Read(hn + 0x2C, 8);
                if (position != null)
                {
                    hx = BitConverter.ToSingle(position, 0);
                    hy = BitConverter.ToSingle(position, 4);
                    heroPositionValid = float.IsFinite(hx) && float.IsFinite(hy);
                }
            }

            // 只让有效吸人对象占用方位，锁血/死亡保持不影响队形。
            var pullOps = new List<PlayerOp>();
            foreach (var op in ops)
                if (op.PullOn && op.PullLayout == "eight" && op.EntityAddress != hero
                    && EntOfKey(op.Key) == op.EntityAddress) pullOps.Add(op);
            pullOps.Sort((a, b) => a.Key.CompareTo(b.Key));
            foreach (var op in ops)
            {
                uint ent = EntOfKey(op.Key);
                if (ent == 0 || ent != op.EntityAddress)
                { _playerOps.Remove(op); continue; }

                if (op.KillOn)
                {
                    // Request the same deferred death callback as lethal damage; let
                    // the game perform its death events instead of forging state+4.
                    bool? alive = PlayerAlive(ent);
                    string error = null;
                    if (alive == true)
                    {
                        if (!WriteI32(ent + (uint)OFF_HP, 0)) error = "血量写入失败";
                        else if (!WriteRaw(ent + 0x15C, new byte[] { 1 })) error = "死亡触发写入失败";
                    }
                    else if (alive == false)
                    {
                        // Hero update tests -61/-301 before decrementing state+8.
                        // Keep those stages pending while enabled. This is polling,
                        // not an interception of every manual/skill revival path.
                        uint state = U32(ent + 0xF8);
                        bool countdown = state != 0 && WriteI32(state + 8, -1);
                        bool auto = WriteI32(ent + 0x444, -1);
                        if (!countdown || !auto) error = "复活计时写入失败";
                    }
                    else error = "死亡状态读取失败";
                    if (error != op.KillError && error != null)
                        Log("玩家 #" + op.Key + " 死亡保持：" + error);
                    op.KillError = error;
                }
                else if (op.ReviveOn)
                {
                    // state+8 是死亡倒计时，Hero::update 每帧 -1；恰好读到 -301 时
                    // 游戏在 GameLogic RVA 0x6949A 处走 GetReviveCount 配额检查后调用
                    // RVA 0x676E0 完成复活（重置动画/位置/血条/复活计时器）。
                    // 因此只把倒计时推到 -301 让下一帧判定命中，绝不伪造 state+4 ——
                    // 伪造会让逻辑层活、渲染层仍停在倒地，即"打得到但没血条"。
                    bool? alive = PlayerAlive(ent);
                    string error = null;
                    if (alive == false)
                    {
                        uint state = U32(ent + 0xF8);
                        int cd = state == 0 ? 0 : I32(state + 8);
                        // -302 是复活完成后的静止值，-301 是判定命中待处理值；
                        // 两者都不重写，避免同一次复活被重复触发。
                        if (state == 0) error = "复活状态槽读取失败";
                        else if (cd == -301 || cd == -302) { }
                        else if (!WriteI32(state + 8, -301)) error = "复活阈值写入失败";
                        // Hero+0x444 == -1 会让自动复活分支直接跳过，恢复成有效基准帧。
                        else if (I32(ent + 0x444) == -1) WriteI32(ent + 0x444, 0);
                    }
                    else if (alive == null) error = "死亡状态读取失败";
                    if (error != op.ReviveError && error != null)
                        Log("玩家 #" + op.Key + " 立即复活：" + error);
                    op.ReviveError = error;
                }
                else
                {
                    if (op.MaxOn) WriteI32(ent + (uint)OFF_HPM, Math.Max(0, op.MaxVal));
                    if (op.HpOn) WriteI32(ent + (uint)OFF_HP, Math.Max(0, op.HpVal));
                }

                if (op.PullOn && heroPositionValid && ent != hero)
                {
                    int direction = op.PullLayout == "direction"
                        ? op.PullDirection : pullOps.IndexOf(op) % 8;
                    if (direction < 0) continue;
                    var offset = PullOffset(direction, op.PullDistance);
                    float px = hx + offset[0];
                    float py = hy + offset[1];
                    uint node = U32(ent + (uint)OFF_POS);
                    if (node != 0) WriteF32Pair(node + 0x2C, px, py);
                }
            }
        }
    }
}
