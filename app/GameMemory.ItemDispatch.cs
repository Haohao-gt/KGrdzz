using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace WildsBuff
{
    internal sealed partial class GameMemory
    {
        // effectFrames per item-type buff, proven from asset-config.skill.functionbuff.txt:
        // every item-type add row ends with `@ 1001 @ 1 4 -100 -`, i.e. an outer 1001
        // scaling of /100.0 times atoi("-100"), so the native duration is int32 -1
        // (work/06_recon/frames-closure-round30.md). No .text immediate exists for these
        // buff UIDs, so the value is purely data driven.
        // 11410060 (252010020 魔王锤) FunctionBuff 517190032「角色拾取道具-投掷类」
        // `1 11410060 @ 1001 @ 1 4 -100 -`; 5380060 (350130020 火箭) 517200032 同行式；
        // 20530060 (201390020 定时炸弹) 517110032；17260060 (461340020 鞭炮) 517140032。
        // All four are the same shape as the 23010036 kinds, so the native duration is
        // the same int32 -1. 4840060 (9230020 圣水) has no add row at all and is not
        // listed here, so it can never reach the trampoline.
        // All five new kinds are the same shape as the 23010036 kinds, so the native
        // duration is the same int32 -1: 20500060 (201360020 传送卷轴) add row
        // 517220032, 10900060/10920060/10940060 (三色钥匙) 517160032/517170032/517180032,
        // 11230060 (460330020 阵营小旗) 517150032 — each `1 <buff> @ 1001 @ 1 4 -100 -`.
        static readonly Dictionary<uint, int> IdItemBuffFrames = new Dictionary<uint, int>
        {
            { 180060, -1 }, { 170060, -1 }, { 220060, -1 },
            { 4850060, -1 }, { 3140060, -1 }, { 11410060, -1 },
            { 5380060, -1 }, { 20530060, -1 }, { 17260060, -1 },
            { 20500060, -1 }, { 10900060, -1 }, { 10920060, -1 }, { 10940060, -1 },
            { 11230060, -1 },
        };

        // Offline ABI evidence: work/06_recon/update-hook-findings-round29.md and
        // work/06_recon/frames-closure-round30.md. Durations come from IdItemBuffFrames,
        // which only lists kinds whose native add row is documented in the extracted
        // configuration, so an unproven kind can never reach the trampoline.
        static bool IdVerifiedFrames(uint selected, out int frames)
        {
            frames = 0;
            return ItemTypeBuffs.TryGetValue(selected, out uint buff)
                && IdItemBuffFrames.TryGetValue(buff, out frames);
        }

        static readonly byte[] IdOriginal = { 0x55, 0x8B, 0xEC, 0x83, 0xEC, 0x1C };
        ItemIntervalPatch _itemDispatch;
        bool _itemDispatchWaiting;
        // control (44 bytes): +0 status(0 idle/1 ready/2 running/3 done/4 rejected),
        // +4 BM, +8 ent, +12 key, +16 binding, +20 amount, +24 buff, +28 frames,
        // +32 resultCount, +36 reserved, +40 prevBuff. All u32 aligned.
        bool DispatchItemAdd(uint selected, int amount, out string msg)
        {
            ItemIntervalPatch patch;
            uint tick0 = 0;
            lock (_pgGate) lock (_gate)
            {
                if (_itemDispatchWaiting)
                { msg = "上一项道具请求仍在等待结果"; return false; }
                if (!ItemTypeBuffs.TryGetValue(selected, out uint buff) || amount <= 0)
                { msg = "道具或数量无效"; return false; }
                if (!IdVerifiedFrames(selected, out int frames))
                { msg = "该道具种类的持续帧数尚无配置证据，请先选择其他道具"; return false; }
                uint bm = BattleManager(), ent = Entity();
                byte[] key = ent == 0 ? null : Read(ent + 0x14, 4);
                if (_h == IntPtr.Zero || bm == 0 || ent == 0 || key == null
                    || I32(bm + OFF_STATE) != 2)
                { msg = "进入有效对局后再添加道具"; return false; }
                // Switching kinds must retire the previous type buff first: two active
                // type buffs would break native effect branch selection and make the
                // post-verification type read ambiguous.
                if (!TryReadItemType(ent, out uint previous))
                { msg = "当前道具类型状态无法确认，请刷新后重试"; return false; }
                if (previous == buff) previous = 0;
                if (_itemDispatch == null && !IdInstall(bm, out msg)) return false;
                patch = _itemDispatch;
                if (patch.Handle != _h || patch.Pid != _pid || patch.Logic != _logic
                    || patch.SuspendDebt || patch.RepairRequired)
                { msg = "道具调度身份或恢复状态待处理"; return false; }
                var request = new byte[40];
                uint[] fields = { bm, ent, BitConverter.ToUInt32(key, 0), selected,
                    (uint)amount, buff, unchecked((uint)frames), 0, 0, previous };
                for (int i = 0; i < fields.Length; i++)
                    Array.Copy(BitConverter.GetBytes(fields[i]), 0, request, i * 4, 4);
                if (!IdPublish(patch, request, out msg)) return false;
                byte[] tickStart = Read(patch.Control + 44, 4);
                tick0 = tickStart == null ? 0 : BitConverter.ToUInt32(tickStart, 0);
                _itemDispatchWaiting = true;
            }
            // Never hold _gate or _pgGate while waiting for the frame thread.
            // Lifecycle cleanup can cancel ready requests, or decline teardown while running.
            try
            {
                var timer = Stopwatch.StartNew();
                while (true)
                {
                    lock (_pgGate) lock (_gate)
                    {
                        if (_itemDispatch != patch || patch.Handle != _h || patch.Pid != _pid)
                        { msg = "道具请求已由连接清理流程结束"; return false; }
                        byte[] state = Read(patch.Control, 44);
                        if (state == null)
                        { msg = "道具执行状态读取失败，保留请求记录，勿重复添加"; return false; }
                        uint status = BitConverter.ToUInt32(state, 0);
                        if (status == 3)
                        {
                            return IdVerifyCompleted(patch, selected, out msg);
                        }
                        if (status == 4 || status == 0)
                        {
                            patch.DispatchUnconfirmed = false;
                            msg = "道具请求已取消或执行前身份/数量校验未通过"; return false;
                        }
                        if (status != 1 && status != 2)
                        { msg = "道具调度状态异常，保留恢复记录"; return false; }
                        if (timer.ElapsedMilliseconds >= 2500)
                        {
                            // Tick at control+44 proves whether the hooked function ran at
                            // all. Zero movement means the match logic is stopped, so naming
                            // that beats a generic "timeout" the user cannot act on.
                            byte[] tickBytes = Read(patch.Control + 44, 4);
                            uint tickNow = tickBytes == null ? 0 : BitConverter.ToUInt32(tickBytes, 0);
                            bool moved = tickNow != tick0;
                            if (!IdCancelReady(patch, out uint observed, out msg)) return false;
                            if (observed == 3) continue;
                            msg = observed == 2
                                ? "原生道具调用仍在执行，保留请求且禁止重发；结束后再检查状态"
                                : moved
                                    ? "等待战斗帧超时，请求已取消"
                                    : "对局逻辑处于暂停状态（入口一次都没被调用）：请切回游戏窗口、"
                                        + "确认不在暂停或结算界面，再添加道具";
                            return false;
                        }
                    }
                    Thread.Sleep(10);
                }
            }
            finally { lock (_gate) _itemDispatchWaiting = false; }
        }

        bool IdInstall(uint bm, out string msg)
        {
            // 只核对模块身份与文件版本：本钩子在 0x692E0，与「道具无间隔」的判定站点无关，
            // 那边被第三方脚本占用时，这一项仍然可以独立安装。
            if (!IiCheckModule(out msg)) return false;
            uint site = _logic + 0x692E0;
            byte[] siteBytes = Read(site, 6);
            if (!IiEqual(siteBytes, IdOriginal) && ReclaimOwnStub(site, IdOriginal, out string reclaimed))
                siteBytes = Read(site, 6);
            if (!IiEqual(siteBytes, IdOriginal))
            {
                // Name the occupant instead of a bare "原字节已变化". Our own leftover
                // trampoline is reclaimed above; anything left here was written by another
                // program, so point at it by address instead of guessing whose it is.
                long tgt = siteBytes != null && siteBytes.Length >= 5 && siteBytes[0] == 0xE9
                    ? (long)(site + 5) + BitConverter.ToInt32(siteBytes, 1) : 0;
                msg = tgt != 0
                    ? "Hero帧入口已被其他程序写入（跳转到 " + ((uint)tgt).ToString("X8")
                        + "，也没有本程序的跳板标记）——重启游戏后再点添加"
                    : "Hero帧入口原字节已变化";
                return false;
            }
            IntPtr memory = Native.VirtualAllocEx(_h, IntPtr.Zero, 4096,
                0x1000 | 0x2000, Native.PAGE_EXECUTE_READWRITE);
            long address = memory.ToInt64();
            if (address < 0x10000 || address > 0x7FFE0000)
            { msg = "道具调度跳板分配失败"; return false; }
            var patch = new ItemIntervalPatch { Handle = _h, Pid = _pid, Logic = _logic,
                Site = site, Stub = (uint)address, Control = (uint)address + 0xF00, Manager = bm };
            patch.Jump = new byte[6];
            Array.Copy(IiJump(site, patch.Stub), patch.Jump, 5); patch.Jump[5] = 0x90;
            if (!IsResolveCopy(out uint copy, out msg)) return false;
            byte[] stub = BuildItemDispatchStub(patch.Stub, _logic, _coco, patch.Control, copy);
            if (stub.Length >= 0xF00 || !WriteRaw(patch.Control, new byte[48])
                || !WriteRaw(patch.Stub, stub) || !IiEqual(Read(patch.Stub, stub.Length), stub)
                || !WriteStubMarker(patch.Stub, patch.Site)
                || !Native.FlushInstructionCache(_h, P(patch.Stub), (nuint)stub.Length))
            { msg = "道具调度跳板写入校验失败，入口保持原样"; return false; }
            _itemDispatch = patch;
            if (!IdReplace(patch, IdOriginal, patch.Jump, out msg)) return false;
            patch.Enabled = true;
            return true;
        }

        bool IdPublish(ItemIntervalPatch patch, byte[] request, out string msg)
        {
            if (patch.SuspendDebt || patch.RepairRequired || patch.DispatchUnconfirmed)
            { msg = "上一项道具请求或恢复记录尚待确认"; return false; }
            if (IiNtSuspendProcess(patch.Handle) < 0)
            { msg = "道具请求发布前暂停失败"; return false; }
            patch.SuspendDebt = true;
            bool ok = false;
            try
            {
                byte[] state = Read(patch.Control, 4);
                if (patch.DispatchUnconfirmed || state == null
                    || (BitConverter.ToUInt32(state, 0) != 0 && BitConverter.ToUInt32(state, 0) != 4)
                    || !IiEqual(Read(patch.Site, 6), patch.Jump))
                { msg = "道具队列忙或调度入口校验失败"; return false; }
                // Paused consumers: publish all fields, verify, then one aligned status write.
                ok = WriteU32(patch.Control, 0) && WriteRaw(patch.Control + 4, request)
                    && IiEqual(Read(patch.Control + 4, request.Length), request);
                if (ok)
                {
                    // The commit can succeed even when its readback fails. Retain
                    // ownership before attempting it; only an explicit ack releases it.
                    patch.DispatchUnconfirmed = true;
                    ok = WriteU32(patch.Control, 1)
                        && IiEqual(Read(patch.Control, 4), BitConverter.GetBytes(1u));
                }
                msg = ok ? "道具请求已排队" : "道具请求发布未通过校验";
            }
            finally { patch.SuspendDebt = IiNtResumeProcess(patch.Handle) < 0; }
            if (patch.SuspendDebt) { msg = "道具发布后进程恢复待重试"; return false; }
            return ok;
        }

        bool IdVerifyCompleted(ItemIntervalPatch patch, uint selected, out string msg)
        {
            if (IiNtSuspendProcess(patch.Handle) < 0)
            { msg = "道具结果核验前暂停失败，保留请求记录"; return false; }
            patch.SuspendDebt = true;
            bool verified = false;
            int actualCount = 0;
            try
            {
                byte[] state = Read(patch.Control, 44);
                if (state != null && BitConverter.ToUInt32(state, 0) == 3)
                {
                    uint bm = BitConverter.ToUInt32(state, 4), ent = BitConverter.ToUInt32(state, 8);
                    byte[] identity = Read(ent + 0x14, 4), count = Read(ent + 0x1DC, 4),
                        binding = Read(ent + 0x30C, 4);
                    actualCount = count == null ? -1 : BitConverter.ToInt32(count, 0);
                    verified = bm == BattleManager() && ent == Entity()
                        && I32(bm + OFF_STATE) == 2 && identity != null && binding != null
                        && BitConverter.ToUInt32(identity, 0) == BitConverter.ToUInt32(state, 12)
                        && BitConverter.ToUInt32(state, 16) == selected
                        && BitConverter.ToUInt32(binding, 0) == selected
                        && actualCount >= 0 && actualCount == BitConverter.ToInt32(state, 32)
                        && TryReadItemType(ent, out uint activeType)
                        && activeType == ItemTypeBuffs[selected];
                    if (verified)
                        verified = WriteU32(patch.Control, 0)
                            && IiEqual(Read(patch.Control, 4), BitConverter.GetBytes(0u));
                }
            }
            finally { patch.SuspendDebt = IiNtResumeProcess(patch.Handle) < 0; }
            if (patch.SuspendDebt)
            { msg = "道具结果核验后进程恢复待重试，保留请求记录"; return false; }
            if (verified) patch.DispatchUnconfirmed = false;
            msg = verified ? "已添加" + ItemKinds[selected] + "，当前数量 " + actualCount
                : "原生调用已返回，但道具类型、绑定或数量读回未通过；请检查实际状态，勿直接重发";
            return verified;
        }

        bool IdCancelReady(ItemIntervalPatch patch, out uint observed, out string msg)
        {
            observed = uint.MaxValue;
            // Reuse an owned suspension: resuming first would expose a ready request.
            if (!patch.SuspendDebt && IiNtSuspendProcess(patch.Handle) < 0)
            { msg = "道具请求取消前暂停失败，保留请求"; return false; }
            patch.SuspendDebt = true;
            bool ok = false;
            try
            {
                byte[] state = Read(patch.Control, 4);
                if (state != null)
                {
                    observed = BitConverter.ToUInt32(state, 0);
                    ok = observed <= 4;
                    if (observed == 1)
                    {
                        byte[] cancelled = BitConverter.GetBytes(4u);
                        ok = WriteRaw(patch.Control, cancelled)
                            && IiEqual(Read(patch.Control, 4), cancelled);
                    }
                }
            }
            finally
            {
                // Unverified cancellation retains the pause and ownership for retry.
                if (ok) patch.SuspendDebt = IiNtResumeProcess(patch.Handle) < 0;
            }
            msg = ok && !patch.SuspendDebt ? "道具请求状态已核对" : "道具取消或线程恢复待重试";
            return ok && !patch.SuspendDebt;
        }

        bool ClearItemDispatch(out string msg)
        {
            lock (_pgGate) lock (_gate)
            {
                var patch = _itemDispatch;
                if (patch == null) { msg = "道具调度已清理"; return true; }
                if (patch.Handle != _h || patch.Pid != _pid || patch.Logic != _logic)
                { msg = "旧调度进程身份待恢复，保留记录"; return false; }
                if (Native.GetExitCodeProcess(patch.Handle, out uint exit) && exit != 259)
                { _itemDispatch = null; msg = "原进程已退出，道具调度记录已清理"; return true; }
                if (patch.SuspendDebt)
                {
                    if (patch.RepairRequired && !IdRepairPaused(patch))
                    { msg = "Hero帧入口修复待重试，保留暂停记录"; return false; }
                    // IdCancelReady consumes this owned pause only after cancelling
                    // and verifying ready status. Never resume a pending request here.
                }
                if (!IdCancelReady(patch, out uint status, out msg)) return false;
                if (status == 2)
                { msg = "原生道具调用执行中，保留连接并等待明确结束"; return false; }
                if (!IiEqual(Read(patch.Site, 6), IdOriginal)
                    && !IdReplace(patch, patch.Jump, IdOriginal, out msg)) return false;
                _itemDispatch = null;
                // Executable storage intentionally retained for in-flight trampoline returns.
                msg = "道具调度入口已恢复"; return true;
            }
        }

        bool IdRepairPaused(ItemIntervalPatch patch)
        {
            byte[] current = Read(patch.Site, 6);
            bool attributable = current != null && current.Length == 6;
            for (int i = 0; attributable && i < 6; i++)
                attributable = current[i] == IdOriginal[i] || current[i] == patch.Jump[i];
            if (!attributable || !WriteRaw(patch.Site, IdOriginal)
                || !Native.FlushInstructionCache(patch.Handle, P(patch.Site), 6)
                || !IiEqual(Read(patch.Site, 6), IdOriginal)) return false;
            patch.RepairRequired = false; return true;
        }

        bool IdReplace(ItemIntervalPatch patch, byte[] expected, byte[] desired, out string msg)
        {
            if (IiNtSuspendProcess(patch.Handle) < 0)
            { msg = "Hero入口更新前暂停失败"; return false; }
            patch.SuspendDebt = true;
            bool ok = false, valid = true;
            try
            {
                // Union of two audited five-byte windows covers all six displaced bytes,
                // including EIP and possible pending return addresses on active stacks.
                if (!IiThreadsOutsideSite(patch.Handle, patch.Pid, patch.Site)
                    || !IiThreadsOutsideSite(patch.Handle, patch.Pid, patch.Site + 1)
                    || !IiEqual(Read(patch.Site, 6), expected))
                { msg = "Hero帧入口忙或原字节校验未通过"; return false; }
                valid = false;
                ok = WriteRaw(patch.Site, desired)
                    && Native.FlushInstructionCache(patch.Handle, P(patch.Site), 6)
                    && IiEqual(Read(patch.Site, 6), desired);
                valid = ok || IdRepairPaused(patch);
                msg = ok ? "Hero帧入口已更新" : "Hero帧入口更新失败，已尝试恢复";
            }
            finally
            {
                patch.RepairRequired = !valid;
                if (valid) patch.SuspendDebt = IiNtResumeProcess(patch.Handle) < 0;
            }
            if (patch.SuspendDebt) { msg = "Hero入口保留暂停/恢复记录，请先清理"; return false; }
            return ok;
        }

        // Diagnostics: distinguishes "the hooked function never ran" from
        // "it ran and a guard refused the request". Ticks live at control+44.
        public string ProbeDispatch()
        {
            lock (_pgGate) lock (_gate)
            {
                var patch = _itemDispatch;
                if (patch == null) return "道具调度未安装";
                byte[] s = Read(patch.Control, 48);
                if (s == null) return "道具调度控制块读取失败";
                byte[] site = Read(patch.Site, 6);
                return "status=" + BitConverter.ToUInt32(s, 0)
                    + " ticks=" + BitConverter.ToUInt32(s, 44)
                    + " stub=" + patch.Stub.ToString("X8")
                    + " site=" + (site == null ? "读取失败" : BitConverter.ToString(site));
            }
        }

        public bool InstallDispatchForTest(out string msg)
        {
            lock (_pgGate) lock (_gate) return IdInstall(BattleManager(), out msg);
        }

        static byte[] BuildItemDispatchStub(uint origin, uint logic, uint coco, uint control, uint copy)
        {
            var a = new IiEmitter(origin);
            IsBegin(a);
            // Entry tick: proves the hooked function still runs even when every
            // request is refused by a later guard. Lives past the 44-byte request.
            a.B(0xF0, 0xFF, 0x05); a.U(control + 44);
            a.B(0x83, 0x3D); a.U(control); a.B(1); a.J(0x85, "original");
            a.B(0xBE); a.U(coco + 0xAAAEEC);
            IsCopy(a, copy, 6, 0, 4, -32, "original"); IsLoad(a, 6, -32);
            foreach (int offset in new int[] { 0xB4, 0x2B8, 0x2B4, 0x2E4 })
            { IsCopy(a, copy, 6, offset, 4, -32, "original"); IsLoad(a, 6, -32); }
            a.B(0x3B, 0x75, 0x18); a.J(0x85, "original"); // entry ECX
            a.B(0xB8); a.U(1); a.B(0xBA); a.U(2);
            a.B(0xF0, 0x0F, 0xB1, 0x15); a.U(control); a.J(0x85, "original");
            a.B(0xBB); a.U(logic + 0xF7010);
            IsCopy(a, copy, 3, 0, 4, -36, "reject"); IsLoad(a, 3, -36);
            a.B(0x3B, 0x1D); a.U(control + 4); a.J(0x85, "reject");
            IsCopy(a, copy, 3, 0x90, 4, -40, "reject");
            a.B(0x83, 0x7D, 0xD8, 2); a.J(0x85, "reject");
            a.B(0x3B, 0x35); a.U(control + 8); a.J(0x85, "reject");
            IsCopy(a, copy, 6, 0x14, 4, -44, "reject"); IsLoad(a, 0, -44);
            a.B(0x3B, 0x05); a.U(control + 12); a.J(0x85, "reject");
            IsCopy(a, copy, 6, 0x1DC, 4, -48, "reject"); IsLoad(a, 0, -48);
            a.B(0x85, 0xC0); a.J(0x88, "reject");
            a.B(0x8B, 0x15); a.U(control + 20); a.B(0x85, 0xD2); a.J(0x8E, "reject");
            a.B(0x01, 0xD0); a.J(0x80, "reject");
            a.B(0xA3); a.U(control + 32);
            // Mutation starts here. No exception filter/SEH handler surrounds calls.
            // ECX is the currently executing Hero, not a snapshot-owned pointer.
            // Retire a previously held item-type buff through the native zero-frame
            // removal path so two active types can never coexist.
            a.B(0xA1); a.U(control + 40); a.B(0x85, 0xC0); a.J(0x84, "keepPrevious");
            a.B(0x6A, 0); a.B(0xFF, 0x35); a.U(control + 40);
            a.B(0x8B, 0xCE); IdCall(a, origin, logic + 0x53950);
            a.Label("keepPrevious");
            a.B(0xFF, 0x35); a.U(control + 28);
            a.B(0xFF, 0x35); a.U(control + 24);
            a.B(0x8B, 0xCE); IdCall(a, origin, logic + 0x53950);
            a.B(0xFF, 0x35); a.U(control + 16); a.B(0x6A, 3, 0x8B, 0xCE);
            IdCall(a, origin, logic + 0x67E60);
            a.B(0x6A, 0, 0xFF, 0x35); a.U(control + 32); a.B(0x8B, 0xCE);
            IdCall(a, origin, logic + 0x550B0);
            a.B(0xC7, 0x05); a.U(control); a.U(3);
            a.B(0x31, 0xC0); a.J(0x84, "original");
            a.Label("reject"); a.B(0xC7, 0x05); a.U(control); a.U(4);
            a.Label("original");
            IsEnd(a); a.B(IdOriginal); a.Jump(logic + 0x692E6);
            return a.Finish();
        }

        static void IdCall(IiEmitter a, uint origin, uint target)
        {
            // mov eax, imm32; call eax. Integer registers are restored at hook exit.
            a.B(0xB8); a.U(target); a.B(0xFF, 0xD0);
        }
    }
}
