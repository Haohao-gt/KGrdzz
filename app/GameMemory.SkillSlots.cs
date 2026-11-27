using System;
using System.Collections.Generic;
using System.Threading;

namespace WildsBuff
{
    internal sealed partial class GameMemory
    {
        // ── 技能槽位数量 ─────────────────────────────────────────────────
        //
        // 反汇编事实（GameLogic.dll, 2022-05-19, 与 EXP 导出表一致）：
        //   RVA 0x47120  SMapInfo::GetMaxSkillNum()
        //       默认 4；IsPVELevelMode() 为真 → 8；地图配置里有 V_I_Value_MaxSkillsCap 就用它。
        //   RVA 0x25300  BattleManager 的开局初始化：for (i = 1; i <= GetMaxSkillNum(); i++)
        //       把 cfgId = i*0x2710 + baseCfg 查出来的阈值压进 BattleManager+0xC4 的 vector。
        //       查不到配置就跳过（cmp [ebp-0xC],0 → je），所以调大不会崩，只会少几档。
        //   RVA 0x4C980  CSkillRandom::SelectSkill()：index = selectedCount*3 + cardNo - 1，
        //       只对 canSel 做越界断言，没有槽位上限判断 —— 上限完全由
        //       「等级分数表长度 = GetMaxSkillNum()」决定。
        //
        // 所以改槽位数有两条路：
        //   1) 持久（下一局生效）：把 GetMaxSkillNum 改成 `mov eax, N; ret`（B8 imm32 C3）。
        //      这函数是 SEH 序言（push -1 + push handler），handler 地址随模块基址变，
        //      不能拿特征码扫，必须按 RVA 精确定位 + 校验前 6 字节，版本不符就明确报错不动手。
        //   2) 本局立即生效：等级分数表是 std::vector，容量内可以直接写值 + 挪 end 指针
        //      （旧 lvcap_test.py 的 grow 就是这套，验证过安全）。超容量要重开一局。
        //
        // 表被拉长后，档位分数按末尾步长线性外推，保证继续升级还能出卡。

        const int RVA_MAXSKILLNUM = 0x47120;
        const int RVA_SKILL_SEH = 0xC0AF8;   // 该函数的 SEH handler（模块内 RVA，ASLR 下跟着基址走）
        const int RVA_VEC_PUSHBACK = 0x118F0; // std::vector<int>::push_back（thiscall）
        const int SLOT_MIN = 2;
        const int SLOT_MAX = 40;

        // 真实函数头（capstone 核对 RVA 0x47120）：
        //   55           push ebp
        //   8B EC        mov  ebp, esp
        //   6A FF        push -1
        //   68 <RVA 0xC0AF8 的绝对地址>   push handler
        //   64 A1 00 00 00 00             mov eax, fs:[0]
        //   50                            push eax
        //   83 EC 24                      sub esp, 0x24
        // 前 6 字节在每次启动都一致；handler 那 4 字节带模块基址，不能当特征码。
        static readonly byte[] MaxSkillHead = { 0x55, 0x8B, 0xEC, 0x6A, 0xFF, 0x68 };

        int _slotWant;                       // 0 = 没启用补丁；>0 = 目标档位数
        readonly object _slotGate = new object();
        bool? _pushProbe;                     // null = 没测过；false = 这个进程里远程 push_back 不可用
        uint _pushProbeLb;

        /// <summary>
        /// 远程 push_back 通路探针：先在目标进程里拿一个临时空 vector 试一次，
        /// 通过才敢动对局里的等级表。结果按模块基址缓存，一个进程只试一次。
        /// </summary>
        bool EnsurePushWorks(out string why)
        {
            why = "";
            uint lb = LogicBase;
            if (_pushProbe.HasValue && _pushProbeLb == lb) return _pushProbe.Value;
            string d = SlotVectorSelfTest(3);
            bool ok = d.Contains("count=3") && d.Contains("1000,1001,1002");
            _pushProbe = ok;
            _pushProbeLb = lb;
            Log("远程 push_back 自检：" + d);
            if (!ok) why = "远程 push_back 自检未通过（" + d + "），没动等级表";
            return ok;
        }

        internal uint MaxSkillAddr()
        {
            uint lb = LogicBase;
            return lb == 0 ? 0 : lb + (uint)RVA_MAXSKILLNUM;
        }

        /// <summary>自检用：GetMaxSkillNum 开头的 10 个字节。</summary>
        internal string SlotHeadHex()
        {
            uint a = MaxSkillAddr();
            if (a == 0) return "(未连接)";
            var cur = Read(a, 10);
            return cur == null ? "(读不到 0x" + a.ToString("X8") + ")" : Hex(cur);
        }

        static byte[] SlotPatch(int want)
        {
            var b = new byte[6];
            b[0] = 0xB8;                                   // mov eax, imm32
            b[1] = (byte)(want & 0xFF);
            b[2] = (byte)((want >> 8) & 0xFF);
            b[3] = (byte)((want >> 16) & 0xFF);
            b[4] = (byte)((want >> 24) & 0xFF);
            b[5] = 0xC3;                                   // ret
            return b;
        }

        /// <summary>补丁是否在位（读回来前 6 字节是 mov eax,N; ret）。</summary>
        bool SlotPatchOn(out int want)
        {
            want = 0;
            uint a = MaxSkillAddr();
            if (a == 0) return false;
            var cur = Read(a, 6);
            if (cur == null || cur.Length < 6 || cur[0] != 0xB8 || cur[5] != 0xC3) return false;
            want = cur[1] | (cur[2] << 8) | (cur[3] << 16) | (cur[4] << 24);
            return true;
        }

        /// <summary>当前本局档位（等级分数表长度）与补丁状态，供 UI 显示。</summary>
        public Dictionary<string, object> SkillSlotState()
        {
            int want;
            lock (_slotGate) want = _slotWant;
            int inMem;
            bool on = SlotPatchOn(out inMem);
            uint bm = BattleManager();
            int cap = ThrCount(bm);
            int capMax = 0;
            if (bm != 0)
            {
                uint b = U32(bm + (uint)OFF_THR), c = U32(bm + (uint)OFF_THR_CAP);
                if (b != 0 && c > b) capMax = (int)((c - b) / 4);
            }
            // 自愈：设置过目标但补丁被游戏重载抹掉了，重新打上。
            if (want > 0 && !on && Connected)
            {
                string m;
                ApplySlotPatch(want, out m);
            }
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "cap", cap },              // 本局档位数（表长度）
                { "capMax", capMax },        // 本局表的容量上限（能就地加到这里）
                { "want", want },            // 用户设置的槽位数（0 = 未设置）
                { "patched", on },           // GetMaxSkillNum 是否已被改写
                { "inMem", inMem },          // 内存里当前生效的 N
                { "min", SLOT_MIN },
                { "max", SLOT_MAX },
            };
        }

        /// <summary>只打补丁，不碰本局数据。调用方负责加锁外的事务。</summary>
        bool ApplySlotPatch(int want, out string msg)
        {
            uint a = MaxSkillAddr();
            if (a == 0) { msg = "游戏未连接（GameLogic.dll 基址为空）"; return false; }
            var cur = Read(a, 10);
            if (cur == null || cur.Length < 10) { msg = "读不到 GetMaxSkillNum 函数头"; return false; }
            bool already = cur[0] == 0xB8 && cur[5] == 0xC3;
            if (!already)
            {
                for (int i = 0; i < MaxSkillHead.Length; i++)
                {
                    if (cur[i] != MaxSkillHead[i])
                    {
                        msg = "GameLogic.dll 函数头对不上（读到 " + Hex(cur) + "，期望 55 8B EC 6A FF 68）：版本不同，没动";
                        return false;
                    }
                }
            }
            var patch = SlotPatch(want);
            if (!WriteRaw(a, patch)) { msg = "补丁写入被拒（0x" + a.ToString("X8") + "）"; return false; }
            var back = Read(a, 6);
            bool ok = back != null && back.Length == 6;
            if (ok) for (int i = 0; i < 6; i++) if (back[i] != patch[i]) { ok = false; break; }
            if (!ok) { msg = "补丁写入后回读不一致"; return false; }
            msg = already ? "GetMaxSkillNum 已是 " + want : "已改写 GetMaxSkillNum() → " + want;
            return true;
        }

        /// <summary>设置技能槽位数量。补丁下一局开局生效；若本局能就地加长，顺手把本局也加长。</summary>
        public bool SetSkillSlotCap(int want, out string msg)
        {
            if (!Connected) { msg = "尚未连接游戏"; return false; }
            if (want < SLOT_MIN || want > SLOT_MAX)
            {
                msg = "槽位数要在 " + SLOT_MIN + "~" + SLOT_MAX + " 之间";
                return false;
            }
            lock (_slotGate)
            {
                string m1;
                if (!ApplySlotPatch(want, out m1)) { msg = m1; return false; }
                _slotWant = want;
                Log("技能槽位：" + m1);

                string m2;
                bool live = TryGrowNow(want, out m2);
                Log("技能槽位（本局）：" + m2);
                msg = m1 + "；" + m2 + (live ? "" : "（下一局开局起才是 " + want + " 档）");
                return true;
            }
        }

        /// <summary>还原 GetMaxSkillNum 原始字节。</summary>
        public bool ClearSkillSlotCap(out string msg)
        {
            lock (_slotGate)
            {
                _slotWant = 0;
                uint a = MaxSkillAddr();
                if (a == 0) { msg = "游戏未连接"; return false; }
                var cur = Read(a, 10);
                if (cur == null || cur.Length < 10) { msg = "读不到 GetMaxSkillNum 函数头"; return false; }
                if (cur[0] != 0xB8 || cur[5] != 0xC3) { msg = "本来就没打补丁，无需还原"; return false; }
                if (!WriteRaw(a, MaxSkillHead)) { msg = "还原写入被拒"; return false; }
                var back = Read(a, 6);
                bool ok = back != null;
                if (ok) for (int i = 0; i < 6; i++) if (back[i] != MaxSkillHead[i]) { ok = false; break; }
                msg = ok ? "已还原 GetMaxSkillNum()（下一局按地图默认值）" : "还原后回读不一致，重开游戏最稳";
                Log(msg);
                return ok;
            }
        }

        /// <summary>末尾两档的分差，拿不到就退回 500。</summary>
        int SlotStep(uint en)
        {
            var last = Read(en - 8, 8);
            if (last == null) return 500;
            int t0 = BitConverter.ToInt32(last, 0), t1 = BitConverter.ToInt32(last, 4);
            int step = t1 - t0;
            return step > 0 ? step : 500;
        }

        /// <summary>本局就地加长等级分数表：容量内直接写，超容量用游戏自己的 push_back 远程扩容。</summary>
        bool TryGrowNow(int want, out string msg)
        {
            uint bm = BattleManager();
            if (bm == 0) { msg = "还在大厅，没有可加长的对局"; return false; }
            uint b = U32(bm + (uint)OFF_THR), en = U32(bm + (uint)OFF_THR_END), cap = U32(bm + (uint)OFF_THR_CAP);
            if (b == 0 || en <= b) { msg = "等级分数表还没建起来"; return false; }
            int count = (int)((en - b) / 4);
            int capCount = cap > b ? (int)((cap - b) / 4) : 0;
            if (want <= count) { msg = "本局已是 " + count + " 档"; return true; }

            int step = SlotStep(en);

            if (want > capCount)
            {
                string why;
                if (!EnsurePushWorks(out why)) { msg = "本局表容量只有 " + capCount + " 档；" + why; return false; }
                // 超容量：不能自己挪 end（后面没分配内存），调游戏自己的 push_back 让它扩容。
                var vals = new int[want - count];
                for (int i = 0; i < vals.Length; i++) vals[i] = Extrapolate(en, step, i + 1);
                string m;
                if (!RemotePushThresholds(bm + (uint)OFF_THR, vals, out m))
                {
                    msg = "本局表容量只有 " + capCount + " 档，" + m;
                    return false;
                }
                uint nb = U32(bm + (uint)OFF_THR), nen = U32(bm + (uint)OFF_THR_END);
                int now = nb != 0 && nen > nb ? (int)((nen - nb) / 4) : 0;
                msg = now == want
                    ? "本局等级表已从 " + count + " 档扩到 " + now + " 档（游戏内 push_back 扩容，末尾步长 " + step + "）"
                    : "本局表长度现在是 " + now + "，与目标 " + want + " 不符";
                return now == want;
            }

            for (int i = count; i < want; i++)
            {
                int v = Extrapolate(en, step, i - count + 1);
                if (!WriteU32(b + (uint)(i * 4), (uint)v)) { msg = "第 " + (i + 1) + " 档写入失败"; return false; }
            }
            if (!WriteU32(bm + (uint)OFF_THR_END, b + (uint)(want * 4)))
            {
                msg = "表尾指针写入失败";
                return false;
            }
            Thread.Sleep(30);
            int now2 = ThrCount(bm);
            msg = now2 == want
                ? "本局等级表已从 " + count + " 档加长到 " + now2 + " 档（末尾步长 " + step + "）"
                : "本局表长度现在是 " + now2 + "，与目标 " + want + " 不符";
            return now2 == want;
        }

        /// <summary>按末尾步长外推第 k 档（k 从 1 起，接在现有最后一档后面）。</summary>
        int Extrapolate(uint en, int step, int k)
        {
            var tb = Read(en - 4, 4);
            if (tb == null || tb.Length < 4) return 0;
            long v = (long)BitConverter.ToInt32(tb, 0) + (long)step * k;
            if (v > int.MaxValue - 1) v = int.MaxValue - 1;
            return (int)v;
        }

        /// <summary>
        /// 自检：在目标进程里造一个空的 std::vector&lt;int&gt;，用游戏自己的 push_back 追加 n 个值，
        /// 回读验证。只为验证远程调用通路，不动对局数据（堆上会留一个几十字节的小块，仅测试用）。
        /// </summary>
        internal string SlotVectorSelfTest(int n)
        {
            if (_h == IntPtr.Zero || LogicBase == 0) return "未连接游戏";
            if (n < 1 || n > 64) n = 3;
            IntPtr alloc = Native.VirtualAllocEx(_h, IntPtr.Zero, 4096,
                Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
            long pageL = alloc.ToInt64();
            if (pageL < 0x10000 || pageL > 0x7FFE0000) return "远程页分配失败";
            uint page = (uint)pageL, vecAddr = page + 0x200;
            try
            {
                if (!WriteRaw(page, new byte[0x300])) return "远程页清零失败";
                var vals = new int[n];
                for (int i = 0; i < n; i++) vals[i] = 1000 + i;
                uint valsAddr;
                byte[] code = BuildPushStub(page, vecAddr, LogicBase + (uint)RVA_VEC_PUSHBACK, n, out valsAddr);
                if (code == null) return "stub 生成失败";
                var vbytes = new byte[n * 4];
                Buffer.BlockCopy(vals, 0, vbytes, 0, vbytes.Length);
                if (!WriteRaw(valsAddr, vbytes) || !WriteRaw(page, code)) return "远程页写入失败";
                Native.FlushInstructionCache(_h, (IntPtr)page, (nuint)code.Length);
                uint tid;
                IntPtr th = Native.CreateRemoteThread(_h, IntPtr.Zero, 0, (IntPtr)page, IntPtr.Zero, 0, out tid);
                if (th == IntPtr.Zero)
                    return "远程线程创建被拒（err=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + "）";
                uint waited = Native.WaitForSingleObject(th, 3000);
                uint exit;
                Native.GetExitCodeThread(th, out exit);
                Native.CloseHandle(th);
                if (waited != 0) return "远程线程超时";
                uint b = U32(vecAddr), e = U32(vecAddr + 4), c = U32(vecAddr + 8);
                int count = b != 0 && e > b ? (int)((e - b) / 4) : 0;
                int capv = b != 0 && c > b ? (int)((c - b) / 4) : 0;
                var got = Read(b, count * 4);
                string head = "vec begin=0x" + b.ToString("X8") + " count=" + count + " cap=" + capv
                    + " exit=" + exit;
                if (got == null || got.Length < count * 4) return head + " 回读失败";
                var sb = new System.Text.StringBuilder(head).Append(" 值=[");
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(BitConverter.ToInt32(got, i * 4));
                }
                return sb.Append(']').ToString();
            }
            finally { FreePage(alloc); }
        }

        /// <summary>自检用：打印远程扩容 stub 的字节（不执行）。</summary>
        internal string SlotStubHex(int count)
        {
            uint vals;
            uint push = (LogicBase == 0 ? 0x10000000u : LogicBase) + (uint)RVA_VEC_PUSHBACK;
            byte[] b = BuildPushStub(0x0A000000, 0x2A00E3A4, push, count, out vals);
            return b == null ? "(stub 生成失败)" : Hex(b) + "  vals@0x" + vals.ToString("X8");
        }

        /// <summary>
        /// 生成远程 push_back 循环 stub。page = 代码页基址，valsAddr = page + 0x100。
        /// 版式：BE vals / BF count / loop: B9 vec, 56, E8 push_back, 83 C4 04, 83 C6 04, 4F, 75 loop
        ///        / 31 C0 / 5F 5E 5D C3
        /// </summary>
        internal static byte[] BuildPushStub(uint page, uint vecAddr, uint pushTarget, int count, out uint valsAddr)
        {
            valsAddr = page + 0x100;
            var code = new List<byte>(48);
            code.Add(0xBE); AddU32(code, valsAddr);                     // mov  esi, vals
            code.Add(0xBF); AddU32(code, (uint)count);                   // mov  edi, count
            int loopTop = code.Count;
            code.Add(0xB9); AddU32(code, vecAddr);                       // mov  ecx, vector
            code.Add(0x56);                                              // push esi
            code.Add(0xE8); int relAt = code.Count; AddU32(code, 0);      // call push_back
            code.Add(0x83); code.Add(0xC4); code.Add(0x04);              // add  esp, 4
            code.Add(0x83); code.Add(0xC6); code.Add(0x04);              // add  esi, 4
            code.Add(0x4F);                                              // dec  edi
            code.Add(0x75); int dispAt = code.Count; code.Add(0x00);      // jnz  loopTop
            code.Add(0x31); code.Add(0xC0);                              // xor  eax, eax
            code.Add(0xC3);                                              // ret（栈平衡：入口没压东西）

            int disp = loopTop - (dispAt + 1);
            if (disp < -128 || disp > 127) return null;
            int rel = (int)(pushTarget - (page + (uint)relAt + 4));
            for (int i = 0; i < 4; i++) code[relAt + i] = (byte)((rel >> (i * 8)) & 0xFF);
            code[dispAt] = (byte)(disp & 0xFF);
            return code.ToArray();
        }

        /// <summary>
        /// 在目标进程里远程调用 std::vector&lt;int&gt;::push_back 追加阈值。
        /// GameLogic 的 push_back 是 thiscall：(ecx = vector 对象地址, [esp+4] = int 常量地址)。
        /// 远程页版式：+0x000 代码，+0x100 待压入的 int 数组。
        /// </summary>
        bool RemotePushThresholds(uint vecAddr, int[] vals, out string msg)
        {
            uint lb = LogicBase;
            if (lb == 0) { msg = "GameLogic.dll 基址为空"; return false; }
            uint push = lb + (uint)RVA_VEC_PUSHBACK;

            IntPtr alloc = Native.VirtualAllocEx(_h, IntPtr.Zero, 4096,
                Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_EXECUTE_READWRITE);
            long pageL = alloc.ToInt64();
            if (pageL < 0x10000 || pageL > 0x7FFE0000) { msg = "远程扩容页分配失败或超出 32 位范围"; return false; }
            uint page = (uint)pageL, valsAddr = page + 0x100;
            var vbytes = new byte[vals.Length * 4];
            Buffer.BlockCopy(vals, 0, vbytes, 0, vbytes.Length);
            byte[] codeArr = BuildPushStub(page, vecAddr, push, vals.Length, out valsAddr);
            if (codeArr == null) { FreePage(alloc); msg = "远程跳转越界，未执行"; return false; }
            if (!WriteRaw(valsAddr, vbytes) || !WriteRaw(page, codeArr))
            { FreePage(alloc); msg = "远程页写入失败"; return false; }
            Native.FlushInstructionCache(_h, (IntPtr)page, (nuint)codeArr.Length);

            uint tid;
            IntPtr th = Native.CreateRemoteThread(_h, IntPtr.Zero, 0, (IntPtr)page, IntPtr.Zero, 0, out tid);
            if (th == IntPtr.Zero)
            {
                FreePage(alloc);
                msg = "远程线程创建被拒（err=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + "）";
                return false;
            }
            uint waited = Native.WaitForSingleObject(th, 3000);
            uint exit;
            bool got = Native.GetExitCodeThread(th, out exit);
            Native.CloseHandle(th);
            FreePage(alloc);
            if (waited != 0) { msg = "push_back 远程调用超时，未确认是否写入"; return false; }
            if (!got || exit != 0) { msg = "push_back 返回异常（exit=" + exit + "）"; return false; }
            msg = "已用 push_back 追加 " + vals.Length + " 档";
            return true;
        }

        void FreePage(IntPtr page)
        {
            try { Native.VirtualFreeEx(_h, page, 0, Native.MEM_RELEASE); } catch { }
        }

        static void AddU32(List<byte> b, uint v)
        {
            b.Add((byte)(v & 0xFF)); b.Add((byte)((v >> 8) & 0xFF));
            b.Add((byte)((v >> 16) & 0xFF)); b.Add((byte)((v >> 24) & 0xFF));
        }
    }
}
