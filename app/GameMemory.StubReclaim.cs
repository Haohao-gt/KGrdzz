using System;
using System.Runtime.InteropServices;

namespace WildsBuff
{
    internal sealed partial class GameMemory
    {
        // ── 遗留跳板接管 ───────────────────────────────────────────────
        // 宿主被强杀（任务管理器 / Stop-Process / 崩溃）时走不到还原路径，入口的 5 字节
        // JMP 和它指向的跳板页会留在游戏进程里。旧版本把这种残留当成“外部补丁占用”，
        // 于是「道具无间隔」和「自定义添加道具」在新宿主里都装不上。
        //
        // 现在给自家跳板打标记，并在安装前把遗留的自家跳板接管回来：
        //   1) 跳板页 +0xF80 处写 8 字节魔数 + 站点地址 + 控制块地址；
        //   2) 判定占用时先看标记；没有标记的旧跳板按生成器写死在页首的序言识别；
        //   3) 认出来是自家跳板 → 用和安装相同的挂起/校验/写回流程还原入口，再装新跳板。
        // 识别不了的占用仍然原样保留，不覆盖别人的补丁。
        const int StubMarkerOffset = 0xF80;
        const int StubControlOffset = 0xF00;
        const int StubPageSize = 0x1000;
        static readonly byte[] StubMarkerMagic = { 0x57, 0x42, 0x53, 0x54, 0x42, 0x30, 0x31 }; // "WBSTB01"
        // pushad; mov ebp,esp; sub esp,0x480; and esp,-16; mov [ebp-4],esp
        // 道具判定的跳板前面多一个 pushfd(0x9C)，两种都认。
        static readonly byte[] StubPrologue =
            { 0x60, 0x8B, 0xEC, 0x81, 0xEC, 0x80, 0x04, 0x00, 0x00, 0x83, 0xE4, 0xF0, 0x89, 0x65, 0xFC };

        static byte[] StubMarker(uint site, uint control)
        {
            var marker = new byte[16];
            Array.Copy(StubMarkerMagic, marker, StubMarkerMagic.Length);
            Array.Copy(BitConverter.GetBytes(site), 0, marker, 8, 4);
            Array.Copy(BitConverter.GetBytes(control), 0, marker, 12, 4);
            return marker;
        }

        // 跳板页里写标记。stub 代码长度必须小于 0xF00（调用方已校验）。
        bool WriteStubMarker(uint stub, uint site)
        {
            byte[] marker = StubMarker(site, stub + StubControlOffset);
            return WriteRaw(stub + StubMarkerOffset, marker)
                && IiEqual(Read(stub + StubMarkerOffset, marker.Length), marker);
        }

        // 目标页是否为本程序分配的跳板页：私有可执行页、同页内、标记匹配，或者
        // 没有标记（旧版本）但页首是生成器的固定序言且控制块是已知状态值。
        bool StubPageIsOurs(uint target, uint site, out bool marked)
        {
            marked = false;
            if (target < 0x10000 || target > 0x7FFE0000) return false;
            Native.MEMORY_BASIC_INFORMATION info;
            if (Native.VirtualQueryEx(_h, P(target), out info,
                (nuint)Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>()) == 0) return false;
            if (info.State != Native.MEM_COMMIT || info.Type != 0x20000) return false;
            if ((info.Protect & (0x10u | 0x20u | 0x40u | 0x80u)) == 0) return false;
            long baseAddress = info.BaseAddress.ToInt64();
            if (baseAddress <= 0 || target < baseAddress
                || (long)target - baseAddress > StubPageSize - StubMarkerOffset - 16) return false;

            byte[] marker = Read(target + StubMarkerOffset, 16);
            if (marker != null && marker.Length == 16)
            {
                bool magic = true;
                for (int i = 0; i < StubMarkerMagic.Length; i++)
                    if (marker[i] != StubMarkerMagic[i]) { magic = false; break; }
                if (magic && BitConverter.ToUInt32(marker, 8) == site)
                { marked = true; return true; }
            }

            byte[] head = Read(target, StubPrologue.Length + 1);
            if (head == null || head.Length < StubPrologue.Length + 1) return false;
            int skip = head[0] == 0x9C ? 1 : 0;
            for (int i = 0; i < StubPrologue.Length; i++)
                if (head[skip + i] != StubPrologue[i]) return false;
            byte[] control = Read(target + StubControlOffset, 4);
            return control != null && control.Length == 4 && BitConverter.ToUInt32(control, 0) <= 4;
        }

        // 与 IiReplaceSite 相同的挂起/线程检查/写入/读回/回滚流程，但长度可变（5 或 6 字节）。
        bool StubReplaceRange(uint site, byte[] expected, byte[] desired, out string msg)
        {
            if (expected == null || desired == null || expected.Length != desired.Length
                || desired.Length < 5 || desired.Length > 8)
            { msg = "调用点替换参数无效"; return false; }
            int length = desired.Length;
            if (IiNtSuspendProcess(_h) < 0) { msg = "暂停游戏线程失败，调用点未修改"; return false; }
            bool instructionsValid = true, resumed = false;
            bool result = false;
            string detail = "调用点还原失败";
            try
            {
                if (!IiThreadsOutsideSite(_h, _pid, site)
                    || (length > 5 && !IiThreadsOutsideSite(_h, _pid, site + 1)))
                    detail = "游戏线程正经过调用点，请稍后重试";
                else if (!IiEqual(Read(site, length), expected))
                    detail = "调用点与预期不一致，保留现状";
                else
                {
                    instructionsValid = false;
                    bool wrote = WriteRaw(site, desired);
                    bool flushed = Native.FlushInstructionCache(_h, P(site), (nuint)length);
                    result = wrote && flushed && IiEqual(Read(site, length), desired);
                    if (!result)
                    {
                        byte[] observed = Read(site, length);
                        bool ours = observed != null && observed.Length == length;
                        for (int i = 0; ours && i < length; i++)
                            ours = observed[i] == expected[i] || observed[i] == desired[i];
                        bool rollback = ours && WriteRaw(site, expected)
                            && Native.FlushInstructionCache(_h, P(site), (nuint)length)
                            && IiEqual(Read(site, length), expected);
                        instructionsValid = rollback;
                        detail = rollback ? "调用点还原失败，已恢复原字节"
                            : "调用点还原及回滚校验失败，游戏保持暂停，须先修复字节再恢复进程";
                    }
                    else { instructionsValid = true; detail = "调用点已还原"; }
                }
            }
            catch (Exception e) { detail = "调用点还原异常：" + e.Message; }
            finally
            {
                if (instructionsValid)
                {
                    resumed = IiNtResumeProcess(_h) >= 0;
                }
            }
            msg = resumed ? detail : detail + "；游戏进程仍处于暂停状态，请重试还原";
            return result && resumed;
        }

        // 入口被写成了 JMP 且目标是本程序遗留的跳板：还原入口并停用旧控制块。
        // 已经等于原字节、或占用者不是本程序时返回 false，由调用方给出现有提示。
        bool ReclaimOwnStub(uint site, byte[] original, out string msg)
        {
            msg = "";
            byte[] current = Read(site, original.Length);
            if (current == null || current.Length != original.Length)
            { msg = "调用点读取失败"; return false; }
            if (IiEqual(current, original)) return false;
            if (current[0] != 0xE9) { msg = "调用点不是跳转，占用者未知"; return false; }
            long target = (long)(site + 5) + BitConverter.ToInt32(current, 1);
            if (target < 0x10000 || target > 0x7FFE0000)
            { msg = "调用点跳转目标越界，占用者未知"; return false; }
            bool marked;
            if (!StubPageIsOurs((uint)target, site, out marked))
            { msg = "调用点跳转目标不是本程序的跳板"; return false; }
            if (!StubReplaceRange(site, current, original, out string detail))
            { msg = "上一次运行遗留的跳板还原失败：" + detail; return false; }
            // 停用旧控制块；跳板页本身不释放，可能有挂起中的调用还在里面。
            WriteU32((uint)target + StubControlOffset, 0);
            msg = "已接管上一次运行遗留的自家跳板（跳转 " + ((uint)target).ToString("X8")
                + (marked ? "，标记匹配" : "，按生成器序言识别") + "）并还原调用点";
            Log(msg);
            return true;
        }

        // 连接新进程后先把两处入口的自家残留清掉，避免用户看到“被外部占用”的假告警。
        void ReclaimOwnStubsBestEffort()
        {
            if (_h == IntPtr.Zero || _logic == 0) return;
            TryReclaimSite(_logic + IiSiteRva, IiOriginal, "道具判定");
            TryReclaimSite(_logic + 0x692E0, IdOriginal, "Hero帧入口");
        }

        void TryReclaimSite(uint site, byte[] original, string label)
        {
            try
            {
                string detail;
                if (ReclaimOwnStub(site, original, out detail)) return;
                byte[] current = Read(site, original.Length);
                bool pristine = IiEqual(current, original);
                if (!pristine) Log("遗留跳板清理（" + label + "）：" + detail);
            }
            catch (Exception e) { Log("遗留跳板清理（" + label + "）异常：" + e.Message); }
        }

        // 自检用：手动触发一次接管（连接时已自动跑过一次），便于在日志里核对结果。
        public void ReclaimOwnStubsForTest()
        {
            ReclaimOwnStubsBestEffort();
            foreach (var line in DiagnoseStubs().Split('\n'))
                Log(line.TrimEnd('\r'));
        }

        // 自检用：把两处入口的字节、跳转目标、目标页属性、标记/序言识别结果一次打出来。
        public string DiagnoseStubs()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "GameLogic={0:X8} pid={1}{2}", _logic, _pid, Environment.NewLine);
            DiagnoseSite(sb, "道具判定(708DF)", _logic + IiSiteRva, IiOriginal);
            DiagnoseSite(sb, "Hero帧入口(692E0)", _logic + 0x692E0, IdOriginal);
            return sb.ToString();
        }

        void DiagnoseSite(System.Text.StringBuilder sb, string label, uint site, byte[] original)
        {
            byte[] bytes = Read(site, original.Length);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "{0}: site={1:X8} bytes={2} original={3}{4}", label, site,
                bytes == null ? "(读失败)" : BitConverter.ToString(bytes),
                BitConverter.ToString(original), Environment.NewLine);
            if (bytes == null || bytes.Length < 5 || bytes[0] != 0xE9)
            { sb.AppendLine("  不是跳转，走原字节路径"); return; }
            long target = (long)(site + 5) + BitConverter.ToInt32(bytes, 1);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "  target={0:X8}{1}", (uint)target, Environment.NewLine);
            Native.MEMORY_BASIC_INFORMATION info;
            if (Native.VirtualQueryEx(_h, P((uint)target), out info,
                (nuint)Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>()) == 0)
            { sb.AppendLine("  VirtualQueryEx 失败"); return; }
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "  base={0:X8} size={1:X} state={2:X} type={3:X} prot={4:X}{5}",
                info.BaseAddress.ToInt64(), (long)info.RegionSize, info.State, info.Type,
                info.Protect, Environment.NewLine);
            bool marked;
            bool ours = StubPageIsOurs((uint)target, site, out marked);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "  ours={0} marked={1}{2}", ours, marked, Environment.NewLine);
            byte[] control = Read((uint)target + StubControlOffset, 4);
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                "  control={0}{1}",
                control == null ? "(读失败)" : BitConverter.ToUInt32(control, 0).ToString(),
                Environment.NewLine);
        }
    }
}
