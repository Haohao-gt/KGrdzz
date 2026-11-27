using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace WildsBuff
{
    internal sealed partial class GameMemory
    {
        // Fixed shipped build, offline evidence: buff-predicate-design-round26.md and
        // condition-context-round26.json. This changes only the precondition at 708DF.
        // It does not shorten effect delay, delete the action buff, or change quantities.
        const uint IiSiteRva = 0x708DF;
        const string IiFileHash = "710A7718586B10006D9AAF8B3BD7A02623B30CBFDCA841A817B0E03723905F49";
        // The surrounding loop is hashed as two ranges that stop at the five patched
        // site bytes (RVA 708DF..708E3). Hashing one continuous window made an entry
        // jump - our own, or a third party's - look like "the code changed", which
        // blocked both 道具无间隔 and 自定义添加道具 with a misleading message.
        const string IiHeadHash = "008325796C37A60944D7AD0F76F909F56757E5EA5E639B67AEC287F85AB633B6";
        const string IiTailHash = "8DD23F77A1E24F308DD13C5BABC1A15616AED15F7F3CDB7D1B1FA5AC5501ADC9";
        static readonly byte[] IiOriginal = { 0xFF, 0xD2, 0x0F, 0xB6, 0xC0 };
        ItemIntervalPatch _itemInterval;

        sealed class ItemIntervalPatch
        {
            public IntPtr Handle;
            public uint Pid, Logic, Site, Stub, Control, Manager;
            public byte[] Jump;
            public bool Enabled;
            public bool SuspendDebt, RepairRequired;
            public bool DispatchUnconfirmed;
        }

        // Captain must invoke ClearItemInterval(out msg) BEFORE replacing/closing _h,
        // both on reconnect and disconnect, and abort that lifecycle action on false.
        // Do not merely reset this record: an old process can still contain our jump.
        public bool ItemIntervalOn
        {
            get
            {
                lock (_pgGate) lock (_gate)
                    return _itemInterval != null && _itemInterval.Enabled
                        && !_itemInterval.SuspendDebt
                        && _itemInterval.Handle == _h && _itemInterval.Pid == _pid
                        && BattleManager() == _itemInterval.Manager
                        && I32(_itemInterval.Manager + OFF_STATE) == 2;
            }
        }

        public bool SetItemInterval(bool on, out string msg)
        {
            lock (_pgGate) lock (_gate)
            {
                if (!on) return ClearItemInterval(out msg);
                if (_h == IntPtr.Zero || _logic == 0 || _coco == 0)
                { msg = "请先连接游戏进程"; return false; }
                uint bm = BattleManager(), ent = Entity();
                if (bm == 0 || ent == 0 || I32(bm + OFF_STATE) != 2)
                { msg = "进入有效对局后再开启道具无间隔"; return false; }
                if (_itemInterval != null)
                {
                    if (_itemInterval.Handle != _h || _itemInterval.Pid != _pid
                        || _itemInterval.Logic != _logic)
                    { msg = "旧进程的道具补丁尚未清理，请先断开旧连接"; return false; }
                    if (_itemInterval.Enabled && _itemInterval.Manager == bm
                        && IiEqual(Read(_itemInterval.Site, 5), _itemInterval.Jump)
                        && U32(_itemInterval.Control) == 1)
                    { msg = "道具无间隔已开启"; return true; }
                    if (!ClearItemInterval(out msg)) return false;
                }
                if (!IiValidateBuild(out msg)) return false;
                uint site = _logic + IiSiteRva;
                if (!IiEqual(Read(site, 5), IiOriginal))
                { msg = "道具判定调用点已变化，未安装补丁"; return false; }

                // Never free executable storage: a suspended/in-flight invocation may
                // still be inside it after the entry jump has been restored.
                IntPtr allocated = Native.VirtualAllocEx(_h, IntPtr.Zero, 4096,
                    0x1000 | 0x2000, Native.PAGE_EXECUTE_READWRITE);
                long address = allocated.ToInt64();
                if (address < 0x10000 || address > 0x7FFE0000)
                { msg = "道具跳板分配失败或超出32位地址范围"; return false; }
                var patch = new ItemIntervalPatch
                {
                    Handle = _h, Pid = _pid, Logic = _logic, Site = site,
                    Stub = (uint)address, Control = (uint)address + 0xF00, Manager = bm,
                };
                patch.Jump = IiJump(site, patch.Stub);
                if (!IsResolveCopy(out uint copy, out msg)) return false;
                byte[] stub = BuildItemIntervalStub(patch.Stub, _logic, _coco,
                    patch.Control, bm, copy);
                if (stub.Length >= 0xF00 || !WriteRaw(patch.Control, new byte[8])
                    || !WriteRaw(patch.Stub, stub)
                    || !IiEqual(Read(patch.Stub, stub.Length), stub)
                    || !WriteStubMarker(patch.Stub, patch.Site)
                    || !Native.FlushInstructionCache(_h, P(patch.Stub), (nuint)stub.Length))
                { msg = "道具跳板写入或校验失败，调用点保持原样"; return false; }
                _itemInterval = patch; // Retain ownership even if publication fails.
                if (!IiReplaceSite(patch, IiOriginal, patch.Jump, out msg)) return false;
                if (BattleManager() != bm || Entity() == 0 || I32(bm + OFF_STATE) != 2
                    || !WriteU32(patch.Control, 1) || U32(patch.Control) != 1)
                {
                    string cleanup;
                    bool restored = ClearItemInterval(out cleanup);
                    msg = "对局已切换或启用校验失败；" + cleanup;
                    return false;
                }
                patch.Enabled = true;
                msg = "道具无间隔已开启（仅本地玩家的道具重复使用条件）";
                return true;
            }
        }

        bool ClearItemInterval(out string msg)
        {
            lock (_pgGate) lock (_gate)
            {
                var patch = _itemInterval;
                if (patch == null) { msg = "道具无间隔已关闭"; return true; }
                if (patch.Handle != _h || patch.Pid != _pid || patch.Logic != _logic)
                { msg = "补丁进程身份已变化，保留恢复记录"; return false; }
                uint exit;
                if (Native.GetExitCodeProcess(patch.Handle, out exit) && exit != 259)
                { _itemInterval = null; msg = "原游戏进程已退出，道具补丁记录已清理"; return true; }
                if (patch.SuspendDebt)
                {
                    if (patch.RepairRequired)
                    {
                        byte[] broken = Read(patch.Site, 5);
                        bool attributable = broken != null && broken.Length == 5;
                        for (int i = 0; attributable && i < 5; i++)
                            attributable = broken[i] == IiOriginal[i] || broken[i] == patch.Jump[i];
                        if (!attributable || !WriteRaw(patch.Site, IiOriginal)
                            || !Native.FlushInstructionCache(patch.Handle, P(patch.Site), 5)
                            || !IiEqual(Read(patch.Site, 5), IiOriginal))
                        { msg = "调用点修复尚未通过，保留暂停与恢复记录"; return false; }
                        patch.RepairRequired = false;
                    }
                    // Disable before settling the single outstanding suspend operation.
                    if (!WriteU32(patch.Control, 0) || U32(patch.Control) != 0
                        || IiNtResumeProcess(patch.Handle) < 0)
                    { msg = "游戏线程恢复尚未通过，保留暂停债务与连接"; return false; }
                    patch.SuspendDebt = false;
                }
                // First disable the predicate without modifying instructions. Failure
                // here must block teardown: the old process could otherwise stay active.
                if (!WriteU32(patch.Control, 0) || U32(patch.Control) != 0)
                { msg = "道具跳板停用校验失败，保留连接及恢复记录"; return false; }
                patch.Enabled = false;
                byte[] current = Read(patch.Site, 5);
                if (!IiEqual(current, IiOriginal)
                    && !IiReplaceSite(patch, patch.Jump, IiOriginal, out msg)) return false;
                _itemInterval = null;
                msg = "道具无间隔已关闭，原始判定已恢复";
                return true;
            }
        }

        // Build identity only: this GameLogic at this image base, and the module file
        // still being the one the hardcoded offsets were derived from. 自定义添加道具
        // needs nothing more - its hook sits at a different site and never touches the
        // item-interval jump.
        bool IiCheckModule(out string msg)
        {
            try
            {
                using (var process = Process.GetProcessById((int)_pid))
                {
                    ProcessModule module = null;
                    foreach (ProcessModule candidate in process.Modules)
                        if (string.Equals(candidate.ModuleName, "GameLogic.dll", StringComparison.OrdinalIgnoreCase))
                        { module = candidate; break; }
                    if (module == null || module.BaseAddress.ToInt64() != _logic)
                    { msg = "GameLogic模块身份不匹配"; return false; }
                    using (var file = System.IO.File.OpenRead(module.FileName))
                        if (Convert.ToHexString(SHA256.HashData(file)) != IiFileHash)
                        { msg = "GameLogic版本不匹配，未安装道具补丁"; return false; }
                    msg = "GameLogic版本已核对"; return true;
                }
            }
            catch (Exception e) { msg = "道具模块核对失败：" + e.Message; return false; }
        }

        bool IiValidateBuild(out string msg)
        {
            try
            {
                if (!IiCheckModule(out msg)) return false;
                using (var process = Process.GetProcessById((int)_pid))
                {
                    ProcessModule module = null;
                    foreach (ProcessModule candidate in process.Modules)
                        if (string.Equals(candidate.ModuleName, "GameLogic.dll", StringComparison.OrdinalIgnoreCase))
                        { module = candidate; break; }
                    byte[] head = Read(_logic + 0x70840, 0x9F);
                    byte[] tail = Read(_logic + 0x708E4, 0x10);
                    if (head == null || tail == null
                        || Convert.ToHexString(SHA256.HashData(head)) != IiHeadHash
                        || Convert.ToHexString(SHA256.HashData(tail)) != IiTailHash
                        || !IiEqual(Read(_logic + 0xCD68C, 4), BitConverter.GetBytes(_logic + 0x50400)))
                    { msg = "运行中的道具判定代码不匹配"; return false; }
                    if (!IiSiteAvailable(module == null ? 0 : module.ModuleMemorySize, out msg)) return false;
                }
                msg = "道具判定版本已核对"; return true;
            }
            catch (Exception e) { msg = "道具模块核对失败：" + e.Message; return false; }
        }

        // The five call-site bytes are validated separately from the surrounding code:
        // ours when 道具无间隔 already owns the jump, otherwise a foreign writer's — and
        // a foreign jump is never overwritten, it is named in the message instead.
        bool IiSiteAvailable(int moduleSize, out string msg)
        {
            byte[] site = Read(_logic + IiSiteRva, 5);
            if (site == null || site.Length != 5) { msg = "道具判定点读取失败"; return false; }
            if (IiEqual(site, IiOriginal)) { msg = "道具判定点已核对"; return true; }
            var own = _itemInterval;
            if (own != null && own.Enabled && own.Pid == _pid && own.Logic == _logic
                && IiEqual(site, own.Jump))
            { msg = "道具判定点由本程序占用"; return true; }
            // 上一次运行被强杀时留下的自家跳板：先接管还原，再当作可用站点。
            if (ReclaimOwnStub(_logic + IiSiteRva, IiOriginal, out string reclaimed))
            { msg = reclaimed; return true; }
            long target = site[0] == 0xE9
                ? (long)(_logic + IiSiteRva + 5) + BitConverter.ToInt32(site, 1) : 0;
            bool foreign = target != 0
                && (target < _logic || target >= _logic + (long)moduleSize);
            msg = foreign
                ? "道具判定点已被其他程序写入（跳转到 " + ((uint)target).ToString("X8")
                    + "，不在游戏模块内，也没有本程序的跳板标记）——重启游戏后再开本功能"
                : "道具判定点字节与发布版不一致，未安装道具补丁；请重启游戏后重试";
            return false;
        }

        // A five-byte JMP is not atomic. Suspend all game threads, reject EIPs within
        // the overwritten window, compare again, write/readback/flush, then resume.
        // This still requires runtime validation under the game's thread lifecycle.
        bool IiReplaceSite(ItemIntervalPatch patch, byte[] expected, byte[] desired, out string msg)
        {
            if (IiNtSuspendProcess(patch.Handle) < 0)
            { msg = "暂停游戏线程失败，调用点未修改"; return false; }
            patch.SuspendDebt = true;
            bool resumed = false;
            bool instructionsValid = true;
            bool result = false;
            string detail = "道具调用点更新失败";
            try
            {
                if (!IiThreadsOutsideSite(patch.Handle, patch.Pid, patch.Site))
                    detail = "游戏线程正经过道具调用点，请稍后重试";
                else if (!IiEqual(Read(patch.Site, 5), expected))
                    detail = "道具调用点与预期不一致，保留恢复记录";
                else
                {
                    instructionsValid = false;
                    bool wrote = WriteRaw(patch.Site, desired);
                    bool flushed = Native.FlushInstructionCache(patch.Handle, P(patch.Site), 5);
                    result = wrote && flushed && IiEqual(Read(patch.Site, 5), desired);
                    if (!result)
                    {
                        // All threads remain paused. Only repair bytes attributable to
                        // this attempted write, never overwrite a third party's patch.
                        byte[] observed = Read(patch.Site, 5);
                        bool ours = observed != null && observed.Length == 5;
                        for (int i = 0; ours && i < 5; i++)
                            ours = observed[i] == expected[i] || observed[i] == desired[i];
                        bool rollback = ours && WriteRaw(patch.Site, expected)
                            && Native.FlushInstructionCache(patch.Handle, P(patch.Site), 5)
                            && IiEqual(Read(patch.Site, 5), expected);
                        instructionsValid = rollback;
                        detail = rollback ? "调用点更新失败，已恢复更新前字节"
                            : "调用点更新及回滚校验失败，游戏保持暂停，须先修复字节再恢复进程";
                    }
                    else { instructionsValid = true; detail = "道具调用点已更新"; }
                }
            }
            catch (Exception e) { detail = "道具调用点处理异常：" + e.Message; }
            finally
            {
                patch.RepairRequired = !instructionsValid;
                if (instructionsValid)
                {
                    resumed = IiNtResumeProcess(patch.Handle) >= 0;
                    patch.SuspendDebt = !resumed;
                }
            }
            msg = resumed ? detail : detail + "；保留游戏暂停债务，清理重试将先修复并恢复线程";
            return result && resumed;
        }

        static bool IiThreadsOutsideSite(IntPtr processHandle, uint pid, uint site)
        {
            using (var process = Process.GetProcessById((int)pid))
            {
                int count = 0;
                foreach (ProcessThread thread in process.Threads)
                {
                    IntPtr handle = IiOpenThread(0x48, false, (uint)thread.Id);
                    if (handle == IntPtr.Zero) return false;
                    try
                    {
                        // WOW64_CONTEXT/CONTEXT_i386: Eip at 184, ContextFlags at 0.
                        var context = new byte[716];
                        Array.Copy(BitConverter.GetBytes(0x10001u), context, 4);
                        bool got = Environment.Is64BitProcess
                            ? IiWow64GetThreadContext(handle, context) : IiGetThreadContext(handle, context);
                        if (!got) return false;
                        uint ip = BitConverter.ToUInt32(context, 184);
                        if (ip >= site && ip < site + 5) return false;
                        // A thread inside the old virtual call can later RET to site+2.
                        // Scan committed active stack conservatively for any address in
                        // the window. False positives defer the operation, never widen it.
                        uint sp = BitConverter.ToUInt32(context, 196);
                        Native.MEMORY_BASIC_INFORMATION region;
                        if (Native.VirtualQueryEx(processHandle, P(sp), out region,
                            (nuint)Marshal.SizeOf<Native.MEMORY_BASIC_INFORMATION>()) == 0
                            || region.State != Native.MEM_COMMIT || !Native.IsReadable(region.Protect)
                            || (region.Protect & Native.PAGE_GUARD) != 0) return false;
                        ulong stackEnd = (ulong)region.BaseAddress.ToInt64() + (ulong)region.RegionSize;
                        if (stackEnd <= sp || stackEnd - sp > 1024 * 1024) return false;
                        byte[] stack = new byte[(int)(stackEnd - sp)];
                        nuint gotStack;
                        if (!Native.ReadProcessMemory(processHandle, P(sp), stack, (nuint)stack.Length,
                            out gotStack) || gotStack != (nuint)stack.Length) return false;
                        for (int i = 0; i + 4 <= stack.Length; i += 4)
                        {
                            uint candidate = BitConverter.ToUInt32(stack, i);
                            if (candidate >= site && candidate < site + 5) return false;
                        }
                        count++;
                    }
                    finally { Native.CloseHandle(handle); }
                }
                return count > 0;
            }
        }

        [DllImport("ntdll.dll", EntryPoint = "NtSuspendProcess")]
        static extern int IiNtSuspendProcess(IntPtr process);
        [DllImport("ntdll.dll", EntryPoint = "NtResumeProcess")]
        static extern int IiNtResumeProcess(IntPtr process);
        [DllImport("kernel32.dll", EntryPoint = "OpenThread", SetLastError = true)]
        static extern IntPtr IiOpenThread(uint access, bool inherit, uint id);
        [DllImport("kernel32.dll", EntryPoint = "Wow64GetThreadContext", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IiWow64GetThreadContext(IntPtr thread, [In, Out] byte[] context);
        [DllImport("kernel32.dll", EntryPoint = "GetThreadContext", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        static extern bool IiGetThreadContext(IntPtr thread, [In, Out] byte[] context);

        static bool IiEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            for (int i = 0; i < left.Length; i++) if (left[i] != right[i]) return false;
            return true;
        }
        static byte[] IiJump(uint source, uint target)
        {
            byte[] bytes = new byte[5]; bytes[0] = 0xE9;
            Array.Copy(BitConverter.GetBytes(unchecked(target - source - 5)), 0, bytes, 1, 4);
            return bytes;
        }

        // Only ReadProcessMemory consumes dynamic addresses in the filter.
        // No SEH record is installed; native predicate exceptions propagate normally.
        static byte[] BuildItemIntervalStub(uint origin, uint logic, uint coco, uint control, uint manager, uint copy)
        {
            var a = new IiEmitter(origin);
            IsBegin(a);
            a.B(0x83, 0x3D); a.U(control); a.B(1); a.J(0x85, "original");
            IsLoad(a, 3, 8); // caller EBP from pushad
            IsCopy(a, copy, 3, -16, 16, -224, "original");
            IsLoad(a, 6, -212); // [caller EBP-4] skill
            IsStore(a, 6, -192);
            IsCopy(a, copy, 6, 0, 0x38, -80, "original");
            a.B(0x81, 0x7D, 0xBC); a.U(712410020); a.J(0x85, "original"); // skill+C
            IsLoad(a, 0, -220); a.B(0x83, 0xF8, 4); a.J(0x85, "original");
            IsLoad(a, 0, -224); a.B(0x83, 0xF8, 5); a.J(0x85, "original");
            IsLoad(a, 7, -48); // skill+20 wrapper
            IsCopy(a, copy, 7, 0, 12, -128, "original");
            IsLoad(a, 6, -128); IsLoad(a, 3, -124);
            a.B(0x29, 0xF3, 0x83, 0xFB, 20); a.J(0x85, "original");
            IsLoad(a, 3, -120); a.B(0x3B, 0x9D); a.U(unchecked((uint)-124)); a.J(0x82, "original");
            a.B(0x29, 0xF3, 0x81, 0xFB); a.U(4096); a.J(0x87, "original");
            IsCopy(a, copy, 6, 0, 20, -160, "original");
            uint[] ids = { 10040, 80040, 180040, 260040, 4210040 };
            for (int i = 0; i < ids.Length; i++)
            { a.B(0x81, 0xBD); a.U(unchecked((uint)(-160 + i * 4))); a.U(ids[i]); a.J(0x85, "original"); }
            IsLoad(a, 1, 24); // original condition ECX
            IsCopy(a, copy, 1, 0, 16, -112, "original");
            a.B(0x81, 0x7D, 0x90); a.U(logic + 0xCD684); a.J(0x85, "original");
            IsLoad(a, 2, 20); a.B(0x81, 0xFA); a.U(logic + 0x50400); a.J(0x85, "original");
            a.B(0x83, 0x7D, 0x98, 2); a.J(0x85, "original");
            a.B(0x81, 0x7D, 0x9C); a.U(3490060); a.J(0x85, "original");
            a.B(0xBB); a.U(logic + 0xF7010);
            IsCopy(a, copy, 3, 0, 4, -176, "original"); IsLoad(a, 3, -176);
            a.B(0x81, 0xFB); a.U(manager); a.J(0x85, "original");
            IsCopy(a, copy, 3, 0x90, 4, -180, "original");
            a.B(0x83, 0xBD); a.U(unchecked((uint)-180)); a.B(2); a.J(0x85, "original");
            a.B(0xBE); a.U(coco + 0xAAAEEC);
            IsCopy(a, copy, 6, 0, 4, -184, "original"); IsLoad(a, 6, -184);
            foreach (int offset in new int[] { 0xB4, 0x2B8, 0x2B4, 0x2E4 })
            { IsCopy(a, copy, 6, offset, 4, -184, "original"); IsLoad(a, 6, -184); }
            IsCopy(a, copy, 6, 0x14, 4, -184, "original"); IsLoad(a, 7, -184);
            a.B(0x3B, 0x7D, 0xE0); a.J(0x85, "original"); // skill+30 key
            a.B(0x3B, 0x75, 0xE4); a.J(0x85, "original"); // skill+34 cached entity
            a.B(0xBB); a.U(logic + 0xF7010);
            IsCopy(a, copy, 3, 0, 4, -184, "original"); IsLoad(a, 3, -184);
            a.B(0x81, 0xFB); a.U(manager); a.J(0x85, "original");
            IsEnd(a); a.B(0xB8); a.U(1); a.Jump(logic + 0x708E4);
            a.Label("original");
            IsEnd(a); a.B(0xFF, 0xD2, 0x0F, 0xB6, 0xC0); a.Jump(logic + 0x708E4);
            return a.Finish();
        }

        sealed class IiEmitter
        {
            readonly uint _origin;
            readonly List<byte> _bytes = new List<byte>();
            readonly Dictionary<string, int> _labels = new Dictionary<string, int>();
            readonly List<KeyValuePair<int, string>> _fixups = new List<KeyValuePair<int, string>>();
            public IiEmitter(uint origin) { _origin = origin; }
            public void B(params byte[] values) { _bytes.AddRange(values); }
            public void U(uint value) { _bytes.AddRange(BitConverter.GetBytes(value)); }
            public void Label(string name) { _labels.Add(name, _bytes.Count); }
            public void J(byte condition, string label)
            { B(0x0F, condition); _fixups.Add(new KeyValuePair<int, string>(_bytes.Count, label)); U(0); }
            public void Jump(uint address)
            { B(0xE9); U(unchecked(address - _origin - (uint)_bytes.Count - 4)); }
            public void Pointer(int register)
            {
                // Reject null, kernel/out-of-model and misaligned pointers before use.
                B(0x81, (byte)(0xF8 + register)); U(0x10000); J(0x82, "original");
                B(0x81, (byte)(0xF8 + register)); U(0x7FFE0000); J(0x87, "original");
                B(0xF7, (byte)(0xC0 + register)); U(3); J(0x85, "original");
            }
            public byte[] Finish()
            {
                foreach (var fixup in _fixups)
                {
                    byte[] relative = BitConverter.GetBytes(_labels[fixup.Value] - fixup.Key - 4);
                    for (int i = 0; i < 4; i++) _bytes[fixup.Key + i] = relative[i];
                }
                return _bytes.ToArray();
            }
        }
    }
}
