using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WildsBuff
{
    // 「真实选卡」：让点出来的卡真的落到英雄身上，并且突破「一局只有几格技能槽」的限制。
    //
    // 反汇编核对过的事实（GameLogic.dll 1.0.93.37）：
    //   1) 点卡链路：帧命令分发器 0x1007AC80 里
    //        push cardNo; ecx = Hero::getSkillRandom(); call SelectSkill(0x1004C980)
    //        → eax = cfgID；(eax != -1) 才会调 0x100565C0(entity, cfg, 0, 0) 真正建技能。
    //      ⇒ 「点了没反应」= SelectSkill 返回 -1，与 UI、网络都无关。
    //   2) SelectSkill(0x1004C980) 内部（逐条对着 hex 核过）：
    //        [this+0x0C] = selected.size()            ; 卡池级
    //        idx = 3 * [this+0x0C] + cardNo - 1       ; cardNo 从 [ebp+8] 取，1 起
    //        if (idx >= canSel.size()) → eax = -1 返回 ; 越界时不 push_back
    //        else selected.push_back(idx); plan = canSel[idx]; cfg = getConfigID(plan)
    //      ⇒ selected 是「点过几手」的记账，卡池级由它推出来，一旦两者不同步就永远越界。
    //   3) 发牌 ReFire(0x1004CCC0)：
    //        if ([this+0x0C] != scoreLv - 1) return   ; scoreLv = [entity+0x140]，见 0x1000BF20
    //        然后往 canSel 追加 3 条，界面取的是 canSel[canCount-3 .. canCount-1]（最后三条）。
    //      ⇒ **界面永远显示最后三条**，所以跳板按「最后三条」取，点哪张给哪张。
    //
    // 方案（零分配、零堆风险）：
    //   只改 0x1007B0D5 那一条 5 字节 call（E8 A6 18 FD FF）→ 跳本程序跳板。
    //   跳板自己算 idx = canCount - 3 + cardNo - 1（带边界钳制），直接取 canSel[idx] 的
    //   plan 指针调 getConfigID 返回 cfgID，然后 ret 4。
    //   **不往 selected 里 push** ⇒ 卡池级不再增长 ⇒ 发牌校验也能一直对上，每一手都真实落地。
    //   未启用（control[0] != 1）时跳板 jmp 回 0x1004C980，行为与原版完全一致。
    internal sealed partial class GameMemory
    {
        // 钩子挂在 SelectSkill 的函数入口，而不是某一条调用点：卡不管从哪条分支点下去都走这里。
        // 入口前 5 字节正好是 push ebp / mov ebp,esp / push -1（55 8B EC 6A FF），是干净的指令边界。
        const uint SpSiteRva = 0x4C980;
        static readonly byte[] SpOriginal = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF };
        const uint SpSelectSkillRva = 0x4C980;
        // getConfigID(plan) 的导入槽：反汇编里写作 [0x100C82E8]，那是按首选基址 0x10000000 算的
        // 绝对地址；游戏实际把 GameLogic 载到别的基址（本机 0x6AB10000），所以这里存 RVA，
        // 发跳板时必须写成 logic + RVA。
        const uint SpCfgGetterRva = 0xC82E8;
        // CSkillRandom（内嵌在 Hero+0x3D4）相对偏移
        const uint SpSelBegin = 0x28, SpSelEnd = 0x2C;
        const uint SpCanBegin = 0x1C, SpCanEnd = 0x20, SpPlanBegin = 0x10;
        const int SpPlanSize = 16;
        const int SpCardTextOff = 0x84;           // plan obj 里的 std::string
        const int SpControlSize = 0x40;
        // control 布局
        const int SpArmed = 0, SpCount = 4, SpLastCfg = 8, SpLastCard = 12, SpFail = 16, SpLastIdx = 20;
        // 诊断位：入口被调用了几次、最近一次看到的卡池条数与卡号，用来判断补丁有没有真的在路径上
        const int SpCalls = 24, SpLastCount = 28;

        ItemIntervalPatch _skillPick;

        public bool SkillPickOn
        {
            get
            {
                lock (_pgGate) lock (_gate)
                    return _skillPick != null && _skillPick.Enabled
                        && _skillPick.Handle == _h && _skillPick.Pid == _pid
                        && _skillPick.Logic == _logic
                        && U32(_skillPick.Control + SpArmed) == 1;
            }
        }

        // 认出「上次遗留的自家 E8 跳板」并接管；认不出返回 false（不覆盖别人的补丁）。
        bool SpAdoptSite(uint site, byte[] cur, uint bm, out string msg)
        {
            msg = string.Empty;
            if (cur == null || cur.Length != 5 || cur[0] != 0xE8)
            { msg = "选卡调用点已被其他程序改动，补丁未安装"; return false; }
            uint stub = (uint)((int)(site + 5) + BitConverter.ToInt32(cur, 1));
            uint control = stub + StubControlOffset;
            byte[] marker = Read(stub + StubMarkerOffset, 16);
            bool ours = marker != null && marker.Length == 16;
            for (int i = 0; ours && i < StubMarkerMagic.Length; i++)
                ours = marker[i] == StubMarkerMagic[i];
            ours = ours && BitConverter.ToUInt32(marker, 8) == site
                && BitConverter.ToUInt32(marker, 12) == control;
            if (!ours) { msg = "选卡调用点已被其他程序改动，补丁未安装"; return false; }
            _skillPick = new ItemIntervalPatch
            {
                Handle = _h, Pid = _pid, Logic = _logic, Site = site,
                Stub = stub, Control = control, Manager = bm,
                Jump = (byte[])cur.Clone(), Enabled = true,
            };
            WriteU32(control + SpCount, 0);
            WriteU32(control + SpFail, 0);
            WriteU32(control + SpArmed, 1);
            msg = "已接管上次遗留的选卡跳板（技能照旧无限落地）";
            return true;
        }

        static byte[] SpCallJump(uint site, uint stub)
        {
            uint rel = unchecked(stub - (site + 5));
            return new byte[]
            {
                0xE8, (byte)rel, (byte)(rel >> 8), (byte)(rel >> 16), (byte)(rel >> 24),
            };
        }

        public bool SetSkillPick(bool on, out string msg)
        {
            lock (_pgGate) lock (_gate)
            {
                if (!on) return ClearSkillPick(out msg);
                if (_h == IntPtr.Zero || _logic == 0) { msg = "请先连接游戏进程"; return false; }
                uint bm = BattleManager(), ent = Entity();
                if (bm == 0 || ent == 0 || I32(bm + OFF_STATE) != 2)
                { msg = "进入有效对局后再开启「无限选BUFF」"; return false; }
                if (!RefreshHero() || _hero == 0) { msg = "还没定位到英雄技能池，稍后再试"; return false; }
                if (!IiCheckModule(out msg)) return false;

                uint site = _logic + SpSiteRva;
                byte[] cur = Read(site, 5);
                if (cur == null || cur.Length != 5) { msg = "读不到选卡调用点"; return false; }

                if (_skillPick != null && _skillPick.Stub != 0
                    && _skillPick.Handle == _h && _skillPick.Pid == _pid
                    && IiEqual(cur, _skillPick.Jump))
                {
                    _skillPick.Manager = bm;
                    _skillPick.Enabled = true;
                    uint ctrl0 = _skillPick.Control;
                    WriteU32(ctrl0 + SpCount, 0);
                    WriteU32(ctrl0 + SpFail, 0);
                    WriteU32(ctrl0 + SpArmed, 1);
                    msg = "无限选BUFF已开启：技能槽位不再受等级限制，选中的卡全部真实生效";
                    Log(msg);
                    return true;
                }

                if (!IiEqual(cur, SpOriginal))
                {
                    // 上次没清理干净（崩溃/断线）：认得出来是自己的跳板就接管，别把用户挡在门外。
                    string adopt;
                    if (!SpAdoptSite(site, cur, bm, out adopt)) { msg = adopt; return false; }
                    msg = adopt;
                    Log(msg);
                    return true;
                }

                if (_skillPick != null)
                {
                    if (_skillPick.Handle != _h || _skillPick.Pid != _pid)
                    { msg = "旧进程的选卡补丁尚未清理，请先断开旧连接"; return false; }
                    if (!ClearSkillPick(out msg)) return false;
                }

                // 跳板页永不释放：入口还原后可能仍有线程在页内执行。
                IntPtr allocated = Native.VirtualAllocEx(_h, IntPtr.Zero, 4096,
                    0x1000 | 0x2000, Native.PAGE_EXECUTE_READWRITE);
                long address = allocated.ToInt64();
                if (address < 0x10000 || address > 0x7FFE0000)
                { msg = "选卡跳板分配失败或超出32位地址范围"; return false; }
                var patch = new ItemIntervalPatch
                {
                    Handle = _h, Pid = _pid, Logic = _logic, Site = site,
                    Stub = (uint)address, Control = (uint)address + StubControlOffset, Manager = bm,
                };
                patch.Jump = SpCallJump(site, patch.Stub);
                byte[] body = BuildSkillPickStub(patch.Stub, patch.Control, _logic);
                if (body.Length >= StubControlOffset - SpControlSize)
                { msg = "选卡跳板过长，补丁未安装"; return false; }
                if (!WriteRaw(patch.Control, new byte[SpControlSize])
                    || !WriteRaw(patch.Stub, body)
                    || !IiEqual(Read(patch.Stub, body.Length), body)
                    || !WriteStubMarker(patch.Stub, patch.Site)
                    || !Native.FlushInstructionCache(_h, P(patch.Stub), (nuint)body.Length))
                { msg = "选卡跳板写入或校验失败，调用点保持原样"; return false; }

                _skillPick = patch; // 先持有所有权，失败时也能回滚清理
                string detail;
                if (!StubReplaceRange(site, SpOriginal, patch.Jump, out detail))
                {
                    _skillPick = null;
                    msg = "选卡调用点写入失败：" + detail;
                    return false;
                }
                patch.Enabled = true;
                WriteU32(patch.Control + SpArmed, 1);
                msg = "无限选BUFF已开启：技能槽位不再受等级限制，选中的卡全部真实生效";
                Log(msg);
                return true;
            }
        }

        public bool ClearSkillPick(out string msg)
        {
            lock (_pgGate) lock (_gate)
            {
                var patch = _skillPick;
                if (patch == null)
                {
                    // 上次遗留的自家跳板也一并还原，别让它一直挂在调用点上。
                    if (_h != IntPtr.Zero && _logic != 0)
                    {
                        uint site0 = _logic + SpSiteRva;
                        byte[] cur0 = Read(site0, 5);
                        string adopt;
                        if (cur0 != null && cur0.Length == 5 && cur0[0] == 0xE8
                            && SpAdoptSite(site0, cur0, BattleManager(), out adopt))
                            return ClearSkillPick(out msg);
                    }
                    msg = "真实选卡未开启";
                    return true;
                }
                if (patch.Handle != _h || patch.Pid != _pid)
                { msg = "旧进程的选卡补丁需要断开后再清理"; return false; }
                if (patch.Stub != 0 && patch.Control != 0) WriteU32(patch.Control + SpArmed, 0);
                byte[] current = Read(patch.Site, 5);
                bool restored = true;
                if (current != null && current.Length == 5 && IiEqual(current, patch.Jump))
                    restored = StubReplaceRange(patch.Site, patch.Jump, SpOriginal, out msg);
                else msg = "选卡调用点已还原";
                if (restored)
                {
                    patch.Enabled = false;
                    _skillPick = null;
                    msg = "无限选BUFF已关闭（恢复原版选卡）";
                }
                return restored;
            }
        }

        // 跳板：cmp [control],1 ; 未启用则 jmp 原函数；启用则按「界面上那三张」直接解出 cfgID 后 ret 4。
        // 只用 eax/ecx/edx：ebx/esi/edi 调用方当保留寄存器，动了会崩。
        static byte[] BuildSkillPickStub(uint origin, uint control, uint logic)
        {
            var a = new IiEmitter(origin);
            a.B(0x83, 0x3D); a.U(control); a.B(1);       // cmp dword [control],1
            a.J(0x84, "armed");
            a.B(0x55, 0x8B, 0xEC, 0x6A, 0xFF);           // 未启用：补跑入口 5 字节
            a.Jump(logic + SpSelectSkillRva + 5);        // 再跳回函数体（ecx/栈参数原封不动）
            a.Label("armed");
            a.B(0xFF, 0x05); a.U(control + SpCalls);     // inc dword [control+24] 调用计数
            a.B(0x8B, 0x41, (byte)SpCanBegin);           // mov eax,[ecx+0x1C] canSel.begin
            a.B(0x8B, 0x51, (byte)SpCanEnd);             // mov edx,[ecx+0x20] canSel.end
            a.B(0x2B, 0xD0);                             // sub edx,eax
            a.B(0xC1, 0xEA, 0x04);                       // shr edx,4      edx = canCount
            a.B(0x89, 0x15); a.U(control + SpLastCount); // mov [control+28],edx
            a.B(0x83, 0xFA, 0x03); a.J(0x82, "empty");   // cmp edx,3 ; jb empty
            a.B(0x83, 0xEA, 0x03);                       // sub edx,3      edx = 最后一手窗口起点
            a.B(0x8B, 0x44, 0x24, 0x04);                 // mov eax,[esp+4] cardNo（1 起）
            a.B(0xA3); a.U(control + SpLastCard);        // mov [control+12],eax
            a.B(0x48);                                   // dec eax
            a.B(0x85, 0xC0); a.J(0x88, "empty");         // test eax,eax ; js empty
            a.B(0x83, 0xF8, 0x03); a.J(0x82, "cardok");  // cmp eax,3 ; jb cardok
            a.B(0xB8); a.U(2);                           // mov eax,2（卡号异常时钳到第三张）
            a.Label("cardok");
            a.B(0x03, 0xD0);                             // add edx,eax    idx
            a.B(0x89, 0x15); a.U(control + SpLastIdx);   // mov [control+20],edx
            a.B(0x8B, 0x41, (byte)SpCanBegin);           // mov eax,[ecx+0x1C] 重新取 begin
            a.B(0xC1, 0xE2, 0x04);                       // shl edx,4
            a.B(0x03, 0xC2);                             // add eax,edx    &canSel[idx]
            a.B(0x8B, 0x00);                             // mov eax,[eax]  plan 指针
            a.B(0x85, 0xC0); a.J(0x84, "empty");         // test eax,eax ; je empty
            a.B(0x8B, 0xC8);                             // mov ecx,eax
            a.B(0xFF, 0x15); a.U(logic + SpCfgGetterRva); // call [getConfigID] → cfgID
            a.B(0xA3); a.U(control + SpLastCfg);         // mov [control+8],eax
            a.B(0xFF, 0x05); a.U(control + SpCount);     // inc dword [control+4]
            a.B(0xC2, 0x04, 0x00);                       // ret 4
            a.Label("empty");
            a.B(0xFF, 0x05); a.U(control + SpFail);      // inc dword [control+16]
            a.B(0xB8); a.U(unchecked((uint)-1));          // mov eax,-1
            a.B(0xC2, 0x04, 0x00);                       // ret 4
            return a.Finish();
        }

        // ---- 卡面读写（不分配：只在既有 canSel / plans 向量里搬 16 字节元素）----

        bool SpVectors(out uint canBegin, out uint canEnd, out uint planBegin, out uint planEnd)
        {
            canBegin = canEnd = planBegin = planEnd = 0;
            if (!RefreshHero() || _hero == 0) return false;
            uint sr = _hero + 0x3D4;
            canBegin = U32(sr + SpCanBegin);
            canEnd = U32(sr + SpCanEnd);
            planBegin = U32(sr + SpPlanBegin);
            planEnd = U32(sr + SpPlanBegin + 4);
            return canBegin != 0 && canEnd > canBegin && planBegin != 0 && planEnd > planBegin;
        }

        static string SpReadPlanText(GameMemory gm, uint plan)
        {
            if (plan == 0) return string.Empty;
            try
            {
                uint data = gm.U32(plan + SpCardTextOff);
                uint size = gm.U32(plan + SpCardTextOff + 0x10);
                uint cap = gm.U32(plan + SpCardTextOff + 0x14);
                if (size == 0 || size > 0x80) return string.Empty;
                uint ptr = cap >= 0x10 ? data : plan + SpCardTextOff;
                byte[] raw = gm.Read(ptr, (int)size);
                if (raw == null || raw.Length != (int)size) return string.Empty;
                return Encoding.UTF8.GetString(raw);
            }
            catch { return string.Empty; }
        }

        public List<Dictionary<string, object>> SkillPlanList()
        {
            var list = new List<Dictionary<string, object>>();
            lock (_pgGate) lock (_gate)
            {
                uint canBegin, canEnd, planBegin, planEnd;
                if (!SpVectors(out canBegin, out canEnd, out planBegin, out planEnd)) return list;
                int count = (int)((planEnd - planBegin) / SpPlanSize);
                if (count > 400) count = 400;
                for (int i = 0; i < count; i++)
                {
                    uint plan = U32(planBegin + (uint)(i * SpPlanSize));
                    if (plan == 0) continue;
                    list.Add(new Dictionary<string, object>
                    {
                        { "index", i },
                        { "plan", plan },
                        { "text", SpReadPlanText(this, plan) },
                    });
                }
            }
            return list;
        }

        // 当前翻出来的三张卡（发牌用的是 canSel[3*selSize .. +2]）
        public List<Dictionary<string, object>> SkillCards()
        {
            var list = new List<Dictionary<string, object>>();
            lock (_pgGate) lock (_gate)
            {
                uint canBegin, canEnd, planBegin, planEnd;
                if (!SpVectors(out canBegin, out canEnd, out planBegin, out planEnd)) return list;
                int canCount = (int)((canEnd - canBegin) / SpPlanSize);
                int planCount = (int)((planEnd - planBegin) / SpPlanSize);
                int baseIdx = SpSelSizeRaw() * 3;
                if (baseIdx < 0) baseIdx = 0;
                if (baseIdx > canCount - 3) baseIdx = Math.Max(0, canCount - 3);
                for (int slot = 0; slot < 3; slot++)
                {
                    int idx = baseIdx + slot;
                    uint plan = idx < canCount ? U32(canBegin + (uint)(idx * SpPlanSize)) : 0;
                    list.Add(new Dictionary<string, object>
                    {
                        { "slot", slot + 1 },
                        { "index", idx },
                        { "plan", plan },
                        { "text", SpReadPlanText(this, plan) },
                        { "planIndex", SpFindPlan(planBegin, planCount, plan) },
                    });
                }
            }
            return list;
        }

        int SpFindPlan(uint planBegin, int planCount, uint plan)
        {
            if (plan == 0) return -1;
            for (int i = 0; i < planCount; i++)
                if (U32(planBegin + (uint)(i * SpPlanSize)) == plan) return i;
            return -1;
        }

        int SpSelSizeRaw()
        {
            uint sr = _hero + 0x3D4;
            uint b = U32(sr + SpSelBegin), e = U32(sr + SpSelEnd);
            if (e <= b) return 0;
            return (int)((e - b) / 4);
        }

        // 把翻出来的三张卡换成指定的 plan（按 plans 下标）。只搬 16 字节，不分配内存。
        public bool SetSkillCards(int[] planIndices, out string msg)
        {
            lock (_pgGate) lock (_gate)
            {
                uint canBegin, canEnd, planBegin, planEnd;
                if (!SpVectors(out canBegin, out canEnd, out planBegin, out planEnd))
                { msg = "还没定位到英雄技能池"; return false; }
                if (planIndices == null || planIndices.Length != 3)
                { msg = "需要正好三张卡"; return false; }
                int canCount = (int)((canEnd - canBegin) / SpPlanSize);
                int planCount = (int)((planEnd - planBegin) / SpPlanSize);
                if (canCount < 3) { msg = "卡池还没出满三张，等下一次出牌"; return false; }
                // 界面看的是 canSel 最后三条；原版 SelectSkill 按 3*卡池级 取。
                // 两个窗口不同时都写一遍，谁取都能拿到技能。
                int winA = canCount - 3;
                int winB = SpSelSizeRaw() * 3;
                if (winB > canCount - 3 || winB < 0) winB = winA;
                for (int slot = 0; slot < 3; slot++)
                {
                    int pi = planIndices[slot];
                    if (pi < 0 || pi >= planCount)
                    { msg = "第 " + (slot + 1) + " 张的卡号超出卡池范围"; return false; }
                    byte[] elem = Read(planBegin + (uint)(pi * SpPlanSize), SpPlanSize);
                    if (elem == null || elem.Length != SpPlanSize) { msg = "读卡池失败"; return false; }
                    if (!WriteRaw(canBegin + (uint)((winA + slot) * SpPlanSize), elem))
                    { msg = "写入发牌区失败"; return false; }
                    if (winB != winA
                        && !WriteRaw(canBegin + (uint)((winB + slot) * SpPlanSize), elem))
                    { msg = "写入发牌区失败"; return false; }
                }
                msg = "已换成新的三张卡（界面就是这三张）";
                return true;
            }
        }

        // 自检用：把跳板 / 入口跳转字节原样吐出来（纯代码生成，不碰游戏进程）
        public static byte[] SkillPickStubPreview(uint origin, uint control, uint logic)
        {
            return BuildSkillPickStub(origin, control, logic);
        }

        public static byte[] SkillPickJumpPreview(uint site, uint stub)
        {
            return SpCallJump(site, stub);
        }

        public Dictionary<string, object> SkillPickState()
        {
            var d = new Dictionary<string, object>();
            lock (_pgGate) lock (_gate)
            {
                var patch = _skillPick;
                bool armed = patch != null && patch.Enabled && patch.Handle == _h
                    && patch.Pid == _pid && patch.Control != 0 && U32(patch.Control + SpArmed) == 1;
                int count = 0, fails = 0, lastCfg = 0, calls = 0, lastCount = 0, lastCard = 0, lastIdx = 0;
                if (patch != null && patch.Control != 0 && patch.Handle == _h && patch.Pid == _pid)
                {
                    count = I32(patch.Control + SpCount);
                    fails = I32(patch.Control + SpFail);
                    lastCfg = I32(patch.Control + SpLastCfg);
                    calls = I32(patch.Control + SpCalls);
                    lastCount = I32(patch.Control + SpLastCount);
                    lastCard = I32(patch.Control + SpLastCard);
                    lastIdx = I32(patch.Control + SpLastIdx);
                }
                d["armed"] = armed;
                d["count"] = count;
                d["fails"] = fails;
                d["lastCfg"] = lastCfg;
                d["calls"] = calls;
                d["lastCount"] = lastCount;
                d["lastCard"] = lastCard;
                d["lastIdx"] = lastIdx;
                d["selSize"] = _hero != 0 ? SpSelSizeRaw() : 0;
                d["site"] = patch != null ? patch.Site : 0;
                d["stub"] = patch != null ? patch.Stub : 0;
            }
            return d;
        }
    }
}
