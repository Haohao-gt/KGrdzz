using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Yameno
{
    internal static class Native
    {
        public const uint PROCESS_QUERY_INFORMATION = 0x0400;
        public const uint PROCESS_VM_READ = 0x0010;
        public const uint PROCESS_VM_WRITE = 0x0020;
        public const uint PROCESS_VM_OPERATION = 0x0008;
        public const uint TH32CS_SNAPPROCESS = 0x00000002;
        public const uint TH32CS_SNAPMODULE = 0x00000008;
        public const uint TH32CS_SNAPMODULE32 = 0x00000010;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32W
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct MODULEENTRY32W
        {
            public uint dwSize;
            public uint th32ModuleID;
            public uint th32ProcessID;
            public uint GlblcntUsage;
            public uint ProccntUsage;
            public IntPtr modBaseAddr;
            public uint modBaseSize;
            public IntPtr hModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
        }

        [DllImport("kernel32", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W m);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W m);
        [DllImport("kernel32", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out IntPtr read);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool WriteProcessMemory(IntPtr h, IntPtr addr, byte[] buf, int size, out IntPtr written);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool VirtualProtectEx(IntPtr h, IntPtr addr, IntPtr size, uint newProtect, out uint oldProtect);
        [DllImport("kernel32", SetLastError = true)]
        public static extern bool FlushInstructionCache(IntPtr h, IntPtr addr, IntPtr size);

        public const uint PAGE_EXECUTE_READWRITE = 0x40;
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public const uint WM_COMMAND = 0x0111;
        public const uint WM_CLOSE = 0x0010;
        public const int IDNO = 7;

        public delegate bool EnumWindowsProc(IntPtr h, IntPtr p);

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr p);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")]
        public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    }

    /// <summary>
    /// 游戏自带的调试弹窗清理器。
    /// GameLogic!FUN_1004ccc0（CSkillRandom 升级重掷）在候选向量末 3 项存在 0 时
    /// 会 MessageBoxA(NULL, text, "Error", MB_YESNO|MB_ICONINFORMATION)，
    /// 返回值被丢弃 —— 是纯诊断弹窗，但它是模态的，会阻塞战斗逻辑线程
    /// （updateSingleFrame 停摆 → +0x34 curTime 与 +0x40 帧计数同时冻结），
    /// 拖久了会让客户端与服务端失步。这里把它当场关掉。
    /// </summary>
    internal static class GameDialogs
    {
        static readonly Native.EnumWindowsProc _cb = OnWindow;   // 必须保活，防止被 GC 回收
        static uint _pid;
        static List<string> _hit;

        public static List<string> Sweep(uint pid)
        {
            _pid = pid;
            _hit = new List<string>();
            if (pid != 0)
            {
                try { Native.EnumWindows(_cb, IntPtr.Zero); } catch { }
            }
            return _hit;
        }

        static bool OnWindow(IntPtr h, IntPtr p)
        {
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid != _pid) return true;

            var cls = new StringBuilder(64);
            Native.GetClassNameW(h, cls, 64);
            if (cls.ToString() != "#32770") return true;   // 只要标准对话框

            var cap = new StringBuilder(256);
            Native.GetWindowTextW(h, cap, 256);
            string title = cap.ToString();

            // 只清游戏自己的调试弹窗，避免误关正常界面
            if (!string.Equals(title, "Error", StringComparison.Ordinal))
                return true;

            Native.PostMessage(h, Native.WM_COMMAND, (IntPtr)Native.IDNO, IntPtr.Zero);
            Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            _hit.Add(title);
            return true;
        }
    }

    /// <summary>
    /// 弹窗补丁：直接让 CSkillRandom 的诊断弹窗根本不产生。
    ///
    /// GameLogic!FUN_1004ccc0 尾部有一次
    ///     call dword ptr [MessageBoxA]        ; 6 字节 FF 15 &lt;IAT&gt;
    /// 位于 GameLogic.dll + 0x4D02A（= 函数体 0x4CCC0 + 0x36A）。
    /// 改成 `add esp,0x10 ; nop×3` 后：参数照常入栈，返回值本就被丢弃，
    /// 逻辑继续执行 —— 既不会弹窗，也不会有模态阻塞。
    ///
    /// 这比 GameDialogs 的「事后关窗」更彻底：没有竞态，逻辑线程一次都不会停。
    /// 只改内存，重启游戏即恢复原状。
    /// </summary>
    internal static class PopupPatch
    {
        public const uint SITE_RVA = 0x4D02A;      // GameLogic.dll + 0x4D02A
        public const uint MSG_IAT_RVA = 0xC8194;   // 该 call 的 IAT 槽
        static readonly byte[] PATCH = { 0x83, 0xC4, 0x10, 0x90, 0x90, 0x90 };
        static readonly byte[] CALL_PREFIX = { 0xFF, 0x15 };

        /// <summary>确保补丁在位。返回 null 表示无动作，否则返回一句状态说明。</summary>
        public static string Ensure(GameMem mem)
        {
            if (mem == null || !mem.Attached) return null;
            uint site = mem.GameLogic + SITE_RVA;
            byte[] cur = mem.ReadBytes(site, 6);
            if (cur == null || cur.Length != 6) return null;

            if (BytesEqual(cur, PATCH)) return null;   // 已在位

            uint expect = mem.GameLogic + MSG_IAT_RVA;
            bool isCall = cur[0] == CALL_PREFIX[0] && cur[1] == CALL_PREFIX[1]
                          && BitConverter.ToUInt32(cur, 2) == expect;
            if (!isCall)
                return "弹窗补丁：字节不符（" + Hex(cur) + "），未修改";

            if (!mem.WriteCode(site, PATCH))
                return "弹窗补丁：写入失败";

            byte[] after = mem.ReadBytes(site, 6);
            return BytesEqual(after, PATCH)
                ? "已屏蔽游戏调试弹窗"
                : "弹窗补丁：写入后校验失败（" + Hex(after) + "）";
        }

        public static bool Applied(GameMem mem)
        {
            if (mem == null || !mem.Attached) return false;
            byte[] cur = mem.ReadBytes(mem.GameLogic + SITE_RVA, 6);
            return BytesEqual(cur, PATCH);
        }

        static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        static string Hex(byte[] b)
        {
            if (b == null) return "null";
            var sb = new StringBuilder();
            foreach (byte x in b) { if (sb.Length > 0) sb.Append(' '); sb.Append(x.ToString("x2")); }
            return sb.ToString();
        }
    }

    /// <summary>
    /// 纯进程外内存层：ReadProcessMemory / WriteProcessMemory，零注入。
    /// 所有偏移均来自 GameLogic.dll 反编译，见 docs/方案2-秒结算-已验证.md
    /// </summary>
    internal sealed class GameMem : IDisposable
    {
        public const uint BM_SLOT = 0xF7010;      // GameLogic.dll -> BattleManager* 单例槽
        public const uint ENT_SLOT = 0xAAAEEC;    // libcocos2d.dll -> 本地玩家实体链起点

        public const uint OFF_CURTIME = 0x034;    // float 对局已进行秒数
        public const uint OFF_FRAME = 0x040;      // int   帧计数 (30/s)
        public const uint OFF_LEADER = 0x074;     // int   当前榜首 key
        public const uint OFF_STATE = 0x090;      // int   MatchState
        public const uint OFF_END = 0x160;        // int   结算倒计时帧数 (-1=空闲)
        public const uint OFF_SCORE = 0x13C;      // int   Entity 当局分数

        static readonly uint[] ENT_CHAIN = { 0xB4, 0x2B8, 0x2B4, 0x2E4 };

        public uint Pid;
        public uint GameLogic;
        public uint LibCocos;
        public string Error;

        IntPtr _h;

        public bool Attached { get { return _h != IntPtr.Zero && GameLogic != 0; } }

        public void Detach()
        {
            if (_h != IntPtr.Zero) { Native.CloseHandle(_h); _h = IntPtr.Zero; }
            GameLogic = 0; LibCocos = 0;
        }

        public void Dispose() { Detach(); }

        public bool Attach()
        {
            Detach();
            uint pid = FindPid("Wilds.exe");
            if (pid == 0) { Error = "未找到 Wilds.exe，请先启动游戏"; return false; }

            IntPtr hp = Native.OpenProcess(
                Native.PROCESS_QUERY_INFORMATION | Native.PROCESS_VM_READ |
                Native.PROCESS_VM_WRITE | Native.PROCESS_VM_OPERATION, false, pid);
            if (hp == IntPtr.Zero) { Error = "OpenProcess 失败（权限不足）"; return false; }

            _h = hp; Pid = pid;
            GameLogic = ModuleBase(pid, "GameLogic.dll");
            LibCocos = ModuleBase(pid, "libcocos2d.dll");

            if (GameLogic == 0) { Error = "GameLogic.dll 未加载"; Detach(); return false; }
            Error = null;
            return true;
        }

        static uint FindPid(string exe)
        {
            IntPtr snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
            if (snap == IntPtr.Zero || snap == (IntPtr)(-1)) return 0;
            try
            {
                var e = new Native.PROCESSENTRY32W();
                e.dwSize = (uint)Marshal.SizeOf(typeof(Native.PROCESSENTRY32W));
                if (!Native.Process32FirstW(snap, ref e)) return 0;
                do
                {
                    if (string.Equals(e.szExeFile, exe, StringComparison.OrdinalIgnoreCase))
                        return e.th32ProcessID;
                } while (Native.Process32NextW(snap, ref e));
                return 0;
            }
            finally { Native.CloseHandle(snap); }
        }

        static uint ModuleBase(uint pid, string name)
        {
            IntPtr snap = Native.CreateToolhelp32Snapshot(
                Native.TH32CS_SNAPMODULE | Native.TH32CS_SNAPMODULE32, pid);
            if (snap == IntPtr.Zero || snap == (IntPtr)(-1)) return 0;
            try
            {
                var m = new Native.MODULEENTRY32W();
                m.dwSize = (uint)Marshal.SizeOf(typeof(Native.MODULEENTRY32W));
                if (!Native.Module32FirstW(snap, ref m)) return 0;
                do
                {
                    if (string.Equals(m.szModule, name, StringComparison.OrdinalIgnoreCase))
                        return (uint)m.modBaseAddr.ToInt64();
                } while (Native.Module32NextW(snap, ref m));
                return 0;
            }
            finally { Native.CloseHandle(snap); }
        }

        public uint ReadU32(uint addr)
        {
            if (_h == IntPtr.Zero || addr == 0) return 0;
            byte[] buf = new byte[4];
            IntPtr got;
            if (!Native.ReadProcessMemory(_h, (IntPtr)addr, buf, 4, out got) || got.ToInt64() != 4) return 0;
            return BitConverter.ToUInt32(buf, 0);
        }

        public float ReadF32(uint addr)
        {
            if (_h == IntPtr.Zero || addr == 0) return 0f;
            byte[] buf = new byte[4];
            IntPtr got;
            if (!Native.ReadProcessMemory(_h, (IntPtr)addr, buf, 4, out got) || got.ToInt64() != 4) return 0f;
            return BitConverter.ToSingle(buf, 0);
        }

        public bool WriteU32(uint addr, uint val)
        {
            if (_h == IntPtr.Zero || addr == 0) return false;
            byte[] buf = BitConverter.GetBytes(val);
            IntPtr put;
            return Native.WriteProcessMemory(_h, (IntPtr)addr, buf, 4, out put) && put.ToInt64() == 4;
        }

        public byte[] ReadBytes(uint addr, int n)
        {
            if (_h == IntPtr.Zero || addr == 0 || n <= 0) return null;
            byte[] buf = new byte[n];
            IntPtr got;
            if (!Native.ReadProcessMemory(_h, (IntPtr)addr, buf, n, out got) || got.ToInt64() != n) return null;
            return buf;
        }

        /// <summary>写代码段：临时放开 PAGE_EXECUTE_READWRITE，写完还原并刷新指令缓存。</summary>
        public bool WriteCode(uint addr, byte[] buf)
        {
            if (_h == IntPtr.Zero || addr == 0 || buf == null || buf.Length == 0) return false;
            uint old;
            if (!Native.VirtualProtectEx(_h, (IntPtr)addr, (IntPtr)buf.Length,
                                         Native.PAGE_EXECUTE_READWRITE, out old))
                return false;
            IntPtr put;
            bool ok = Native.WriteProcessMemory(_h, (IntPtr)addr, buf, buf.Length, out put)
                      && put.ToInt64() == buf.Length;
            uint back;
            Native.VirtualProtectEx(_h, (IntPtr)addr, (IntPtr)buf.Length, old, out back);
            Native.FlushInstructionCache(_h, (IntPtr)addr, (IntPtr)buf.Length);
            return ok;
        }

        public uint BM() { return GameLogic == 0 ? 0u : ReadU32(GameLogic + BM_SLOT); }

        /// <summary>本地玩家 Entity 指针：libcocos2d+0xAAAEEC → +0xB4 → +0x2B8 → +0x2B4 → +0x2E4</summary>
        public uint Entity()
        {
            if (LibCocos == 0) return 0;
            uint p = ReadU32(LibCocos + ENT_SLOT);
            if (p == 0) return 0;
            foreach (uint off in ENT_CHAIN)
            {
                p = ReadU32(p + off);
                if (p == 0) return 0;
            }
            return p;
        }

        public int Score()
        {
            uint e = Entity();
            return e == 0 ? -1 : (int)ReadU32(e + OFF_SCORE);
        }

        /// <summary>战斗是否在跑：帧计数在推进且 MatchState==2</summary>
        public bool IsLive(out uint frame, out int state, out string why)
        {
            frame = 0; state = -1; why = null;
            uint bm = BM();
            if (bm == 0) { why = "尚未进入对局（BattleManager 为空）"; return false; }
            uint f1 = ReadU32(bm + OFF_FRAME);
            Thread.Sleep(130);
            uint f2 = ReadU32(bm + OFF_FRAME);
            state = (int)ReadU32(bm + OFF_STATE);
            frame = f2;
            if (f1 == f2)
            {
                why = "战斗未运行（帧 " + f2 + " 冻结）。若游戏停在半途，"
                    + "通常是自带调试弹窗阻塞了逻辑线程，关闭弹窗或退出对局重进";
                return false;
            }
            if (state != 2) { why = "当前不在对战中（MatchState=" + state + "）"; return false; }
            return true;
        }

        /// <summary>秒结算：把结算倒计时帧数写成 0，下一帧游戏走原生结算。</summary>
        public string Settle()
        {
            uint bm = BM();
            if (bm == 0) return "尚未进入对局（BattleManager 为空）";

            int end = (int)ReadU32(bm + OFF_END);
            if (end >= 0) return "结算倒计时已在运行（剩 " + end + " 帧），无需重复触发";

            uint frame; int state; string why;
            if (!IsLive(out frame, out state, out why)) return why;

            if (!WriteU32(bm + OFF_END, 0)) return "写入失败（权限不足）";
            return null;
        }

        /// <summary>秒赢：先锁分把榜首改成自己，再触发结算。</summary>
        public string WinFirst(int score)
        {
            uint bm = BM();
            if (bm == 0) return "尚未进入对局（BattleManager 为空）";

            int end = (int)ReadU32(bm + OFF_END);
            if (end >= 0) return "结算倒计时已在运行（剩 " + end + " 帧），无需重复触发";

            uint frame; int state; string why;
            if (!IsLive(out frame, out state, out why)) return why;

            uint ent = Entity();
            if (ent == 0) return "未定位到本地玩家实体（实体链为空）";

            // 分数会被服务器下发覆盖，短时高频写入抢在下一帧重算之前生效
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 320)
            {
                WriteU32(ent + OFF_SCORE, (uint)score);
                Thread.Sleep(20);
            }
            Thread.Sleep(140);   // 等 updateSingleFrame 重算榜首

            if (!WriteU32(bm + OFF_END, 0)) return "写入失败（权限不足）";
            return null;
        }
    }

    public sealed class Status
    {
        public bool attached { get; set; }
        public bool live { get; set; }
        public int pid { get; set; }
        public string gl { get; set; }
        public string state { get; set; }
        public string clock { get; set; }
        public int score { get; set; }
        public int leader { get; set; }
        public long frame { get; set; }
        public int end { get; set; }
        public string error { get; set; }
        public string dialog { get; set; }
        public string popup { get; set; }
    }

    public class Host : Form
    {
        const int BaseW = 452;
        const int BaseH = 566;

        readonly GameMem mem = new GameMem();
        WebView2 web;
        System.Windows.Forms.Timer tick;
        bool ready;
        int sweepTick;
        DateTime lastDialog = DateTime.MinValue;
        string popupState;

        public Host()
        {
            Text = "Yameno";
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.FromArgb(15, 17, 21);
            DoubleBuffered = true;
            try { int pref = 2; Native.DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { }

            web = new WebView2();
            web.Dock = DockStyle.Fill;
            Controls.Add(web);

            Load += async delegate { LayoutByDpi(); await Init(); };
        }

        void LayoutByDpi()
        {
            float k = DeviceDpi / 96f;
            ClientSize = new Size((int)(BaseW * k), (int)(BaseH * k));
        }

        async System.Threading.Tasks.Task Init()
        {
            try
            {
                string data = Path.Combine(Path.GetTempPath(), "yameno_wv2");
                var env = await CoreWebView2Environment.CreateAsync(null, data, null);
                await web.EnsureCoreWebView2Async(env);

                var s = web.CoreWebView2.Settings;
                s.AreDefaultContextMenusEnabled = false;
                s.AreDevToolsEnabled = false;
                s.IsStatusBarEnabled = false;

                string htmlPath = Path.Combine(AppContext.BaseDirectory, "ui", "index.html");
                if (!File.Exists(htmlPath))
                {
                    MessageBox.Show("缺少界面文件：" + htmlPath, "Yameno",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                    Close();
                    return;
                }

                web.CoreWebView2.WebMessageReceived += OnWebMessage;
                web.CoreWebView2.NavigateToString(File.ReadAllText(htmlPath, Encoding.UTF8));

                tick = new System.Windows.Forms.Timer { Interval = 200 };
                tick.Tick += delegate { PushStatus(); };
                tick.Start();
            }
            catch (Exception ex)
            {
                MessageBox.Show("WebView2 初始化失败：" + ex.Message + "\n请确认已安装 WebView2 运行时。",
                    "Yameno", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        }

        void PushStatus()
        {
            if (!ready || web.CoreWebView2 == null) return;

            if (!mem.Attached)
            {
                mem.Attach();
            }

            // 每 5 拍（约 1 秒）清一次游戏自带的模态调试弹窗：
            // 它会阻塞战斗逻辑线程，拖久了会让客户端与服务端失步。
            if (mem.Attached && (++sweepTick % 5) == 0)
            {
                // 优先让弹窗根本不出现（改 call [MessageBoxA] 为 add esp,0x10;nop×3），
                // 事后关窗只作为兜底 —— 补丁生效时本就不会有窗口。
                string pr = PopupPatch.Ensure(mem);
                if (pr != null) popupState = pr;

                var closed = GameDialogs.Sweep(mem.Pid);
                if (closed.Count > 0) lastDialog = DateTime.Now;
            }

            var st = new Status
            {
                attached = mem.Attached,
                pid = (int)mem.Pid,
                gl = mem.GameLogic == 0 ? "-" : "0x" + mem.GameLogic.ToString("X8"),
                state = "—",
                clock = "—",
                score = -1,
                leader = -1,
                frame = 0,
                end = -1,
                error = mem.Error,
                dialog = lastDialog != DateTime.MinValue
                    ? "已自动关闭游戏调试弹窗"
                    : null,
                popup = popupState
            };

            if (mem.Attached)
            {
                uint bm = mem.BM();
                if (bm != 0)
                {
                    uint f1 = mem.ReadU32(bm + GameMem.OFF_FRAME);
                    Thread.Sleep(60);
                    uint f2 = mem.ReadU32(bm + GameMem.OFF_FRAME);
                    int ms = (int)mem.ReadU32(bm + GameMem.OFF_STATE);

                    st.frame = f2;
                    st.end = (int)mem.ReadU32(bm + GameMem.OFF_END);
                    st.live = (f1 != f2) && ms == 2;

                    float cur = mem.ReadF32(bm + GameMem.OFF_CURTIME);
                    int total = (int)cur;
                    st.clock = string.Format("{0}:{1:00}", total / 60, total % 60);

                    st.leader = (int)mem.ReadU32(bm + GameMem.OFF_LEADER);
                    st.score = mem.Score();

                    switch (ms)
                    {
                        case 0: st.state = "准备"; break;
                        case 1: st.state = "开局倒计时"; break;
                        case 2: st.state = st.live ? "对战中" : "已结束"; break;
                        case 3: st.state = "结算"; break;
                        default: st.state = "状态 " + ms; break;
                    }
                    if (st.end >= 0) st.state = "结算倒计时 " + st.end;
                }
                else
                {
                    st.state = "大厅";
                    st.clock = "—";
                }
            }

            string json = JsonSerializer.Serialize(st);
            try { web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
        }

        void OnWebMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string raw;
            try { raw = e.TryGetWebMessageAsString(); }
            catch { return; }

            string cmd = raw;
            int arg = 0;
            int bar = raw.IndexOf('|');
            if (bar > 0)
            {
                cmd = raw.Substring(0, bar);
                int.TryParse(raw.Substring(bar + 1), out arg);
            }

            switch (cmd)
            {
                case "ready":
                    ready = true;
                    PushStatus();
                    break;

                case "attach":
                    mem.Attach();
                    PushStatus();
                    break;

                case "settle":
                    {
                        string err = mem.Settle();
                        Reply(err == null ? "已触发结算，等待游戏结算界面…" : err, err == null);
                        break;
                    }

                case "win":
                    {
                        int sc = arg > 0 ? arg : 999999;
                        string err = mem.WinFirst(sc);
                        Reply(err == null ? "已置顶分数 " + sc + " 并触发结算…" : err, err == null);
                        break;
                    }

                case "drag":
                    Native.ReleaseCapture();
                    Native.SendMessage(Handle, 0xA1, 0x2, 0);
                    break;

                case "min":
                    WindowState = FormWindowState.Minimized;
                    break;

                case "close":
                    Close();
                    break;
            }
        }

        void Reply(string text, bool ok)
        {
            if (web.CoreWebView2 == null) return;
            string json = JsonSerializer.Serialize(new { kind = "log", text = text, ok = ok });
            try { web.CoreWebView2.PostWebMessageAsJson(json); } catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (tick != null) tick.Stop();
            mem.Dispose();
            base.OnFormClosing(e);
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Host());
        }
    }
}
