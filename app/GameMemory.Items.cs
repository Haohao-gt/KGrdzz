using System;
using System.Collections.Generic;
using System.Globalization;

namespace WildsBuff
{
    internal sealed partial class GameMemory
    {
        // HeroSkillConfig IDs. The first five are the 23010036 (通用使用道具) family; the
        // rest carry their own per-item use chain (252010020 更新技能-魔王锤→599790036,
        // 350130020 火箭→518870036, 201390020 定时炸弹→517730036,
        // 461340020 CY_鞭炮_描述→569690036, 201360020 传送卷轴→517670036,
        // 460240020/460250020/460260020 三色钥匙描述→756370036/756390036/756410036,
        // 460330020 CY_阵营小旗描述→754260036) and are gated by their own condition
        // buff, so they never appear in the 23010036 list even though they are the same
        // kind of held-item button: icon + name + description + one use chain. A kind is
        // only offered when the shipped config has a FunctionBuff add row for its state
        // buff (see IdItemBuffFrames). 9230020 圣水 is excluded: its type buff 4840060
        // appears in no FunctionBuff add row. 胶水 5310060 / 物资 8910060 have add rows
        // but no icon+description button row, and 菇霸儿子 4650060 only has a discard
        // row (360040020 道具丢弃*菇霸儿子), so none of them can render a usable button.
        static readonly Dictionary<uint, string> ItemKinds = new Dictionary<uint, string>
        {
            { 7010020, "炸弹" }, { 8010020, "闪电锤" }, { 9040020, "鸡腿" },
            { 9330020, "烈酒" }, { 26030020, "气泡" },
            { 252010020, "魔王锤" }, { 350130020, "火箭" }, { 201390020, "定时炸弹" },
            { 461340020, "鞭炮" },
            { 201360020, "传送卷轴" },
            { 460240020, "钥匙(银色)" }, { 460250020, "钥匙(金色)" }, { 460260020, "钥匙(紫色)" },
            { 460330020, "阵营小旗" },
        };

        static readonly Dictionary<uint, uint> ItemTypeBuffs = new Dictionary<uint, uint>
        {
            { 7010020, 180060 }, { 8010020, 170060 }, { 9040020, 220060 },
            { 9330020, 4850060 }, { 26030020, 3140060 },
            { 252010020, 11410060 }, { 350130020, 5380060 }, { 201390020, 20530060 },
            { 461340020, 17260060 },
            { 201360020, 20500060 },
            { 460240020, 10900060 }, { 460250020, 10920060 }, { 460260020, 10940060 },
            { 460330020, 11230060 },
        };

        // Legacy item-type state still recognised for retirement and verification even
        // though no selection offers it: 4840060 获得道具类型-震荡水 (旧圣水). Ignoring it
        // here would make a held legacy state invisible and allow two active types.
        static readonly HashSet<uint> RetiredItemTypeBuffs = new HashSet<uint> { 4840060 };

        // Entity+100 is a vector of {UID,value*} pairs, not a tree. Read exact
        // snapshots and recheck the pair storage before trusting a type match.
        bool TryReadItemType(uint ent, out uint activeType)
        {
            activeType = 0;
            byte[] identity = Read(ent + 0x14, 4), head = Read(ent + 0x100, 8);
            if (identity == null || head == null) return false;
            uint begin = BitConverter.ToUInt32(head, 0), end = BitConverter.ToUInt32(head, 4);
            if (begin < 0x10000 || end < begin || end - begin > 4096 * 8
                || ((end - begin) & 7) != 0) return false;
            byte[] pairs = end == begin ? Array.Empty<byte>() : Read(begin, (int)(end - begin));
            if (pairs == null) return false;
            for (int i = 0; i < pairs.Length; i += 8)
            {
                uint uid = BitConverter.ToUInt32(pairs, i);
                if (!ItemTypeBuffs.ContainsValue(uid) && !RetiredItemTypeBuffs.Contains(uid))
                    continue;
                uint ptr = BitConverter.ToUInt32(pairs, i + 4);
                byte[] value = ptr >= 0x10000 ? Read(ptr, 24) : null;
                if (value == null || BitConverter.ToUInt32(value, 0) != uid) return false;
                if (value[4] == 0) continue;
                if (activeType != 0 || BitConverter.ToUInt64(value, 16) != 0x4000) return false;
                activeType = uid;
            }
            return Entity() == ent && ItemBytesEqual(identity, Read(ent + 0x14, 4))
                && ItemBytesEqual(head, Read(ent + 0x100, 8))
                && (pairs.Length == 0 || ItemBytesEqual(pairs, Read(begin, pairs.Length)));
        }

        static bool ItemBytesEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        public static List<Dictionary<string, object>> ItemChoices()
        {
            var result = new List<Dictionary<string, object>>();
            foreach (var item in ItemKinds)
            {
                bool mapped = ItemTypeBuffs.TryGetValue(item.Key, out uint buff);
                bool ready = IdVerifiedFrames(item.Key, out int frames);
                // Two different gaps: no type-state mapping at all, versus a known
                // mapping whose native add row is absent from the shipped config.
                string note = ready ? ""
                    : mapped
                        ? "配置内没有该道具的类型状态添加行（授予后不会生效），暂不可添加"
                        : "配置中缺少该道具的类型状态映射，暂不可添加";
                result.Add(new Dictionary<string, object>
                {
                    { "id", item.Key }, { "name", item.Value }, { "ready", ready },
                    { "frames", ready ? frames : 0 }, { "buff", mapped ? buff : 0 },
                    { "note", note },
                });
            }
            return result;
        }

        public bool AddItem(double skillId, double amount, out string msg)
        {
            if (double.IsNaN(skillId) || double.IsInfinity(skillId) || skillId < 0
                || skillId > uint.MaxValue || skillId != Math.Truncate(skillId)
                || !ItemKinds.ContainsKey((uint)skillId))
            { msg = "请选择列表中的道具"; return false; }
            if (double.IsNaN(amount) || double.IsInfinity(amount) || amount < 1
                || amount > int.MaxValue || amount != Math.Truncate(amount))
            { msg = "添加数量须为1至2147483647的整数"; return false; }

            // Dispatch owns both lifecycle locks and releases them while awaiting a frame.
            bool ok = DispatchItemAdd((uint)skillId, (int)amount, out msg);
            if (!ok) return false;

            // 数量按「替换」处理：原生调度走的是拾取语义，会在原有数量上累加
            // （59 锤子 + 20 火箭 → 79），这里在落地之后把数量直接压成目标值。
            lock (_pgGate) lock (_gate)
            {
                uint ent = Entity(), bm = BattleManager();
                if (ent != 0 && bm != 0 && I32(bm + OFF_STATE) == 2
                    && WriteU32(ent + 0x1DC, (uint)amount))
                {
                    byte[] chk = Read(ent + 0x1DC, 4);
                    uint now = chk == null ? uint.MaxValue : BitConverter.ToUInt32(chk, 0);
                    msg = now == (uint)amount
                        ? "已设为" + ItemKinds[(uint)skillId] + " × " + ((long)amount)
                        : "道具已落地，但数量没能压成 " + ((long)amount)
                          + "（当前 " + now.ToString(CultureInfo.InvariantCulture) + "）";
                }
            }
            return true;
        }

        // 验收读数：道具槽当前数量、绑定技能与实体报出的类型状态。
        // 换种类时只要旧类型没被退场，这里就会同时看到两个类型的痕迹（数量照涨、
        // 类型仍是旧的），所以这一行是「切换后旧类型是否清掉」的判据。
        public string ItemStateLine()
        {
            lock (_pgGate)
            lock (_gate)
            {
                uint bm = BattleManager(), ent = Entity();
                if (!Connected || bm == 0 || ent == 0)
                    return "道具状态：未连接或还没进对局";
                byte[] count = Read(ent + 0x1DC, 4), binding = Read(ent + 0x30C, 4);
                uint activeType;
                bool haveType = TryReadItemType(ent, out activeType);
                string kindName = "未知";
                uint bindingId = binding == null ? 0 : BitConverter.ToUInt32(binding, 0);
                if (!ItemKinds.TryGetValue(bindingId, out kindName)) kindName = "未知";
                string typeName = "未知";
                if (haveType)
                {
                    foreach (var kv in ItemTypeBuffs)
                        if (kv.Value == activeType) { typeName = ItemKinds[kv.Key]; break; }
                    if (typeName == "未知" && RetiredItemTypeBuffs.Contains(activeType))
                        typeName = "已退役类型";
                }
                return string.Format(CultureInfo.InvariantCulture,
                    "ent={0:X8} 状态(0x90)={1} 数量(0x1DC)={2} 绑定(0x30C)={3}({4}) 类型状态={5}({6})",
                    ent, I32(bm + OFF_STATE),
                    count == null ? "读取失败" : BitConverter.ToInt32(count, 0).ToString(CultureInfo.InvariantCulture),
                    bindingId, kindName,
                    haveType ? activeType.ToString(CultureInfo.InvariantCulture) : "读取失败", typeName);
            }
        }

        // Retained only as an explicit existing-kind replenishment path; adding a
        // selected kind uses the native lifecycle dispatcher above.
        bool ReplenishExistingItem(uint skillId, int amount, out string msg)
        {
            // Serialize with entity control and reconnect/disconnect. Read exact bytes:
            // U32 returns zero on a failed read and is unsuitable for a read-modify-write.
            lock (_pgGate)
            lock (_gate)
            {
                uint bm = BattleManager(), ent = Entity();
                if (!Connected || bm == 0 || ent == 0 || I32(bm + OFF_STATE) != 2)
                { msg = "进入对局后再添加道具"; return false; }
                byte[] oldCount = Read(ent + 0x1DC, 4), oldBinding = Read(ent + 0x30C, 4);
                if (oldCount == null || oldBinding == null)
                { msg = "读取道具状态失败"; return false; }
                // All six display bindings share a dispatcher. Item-kind buffs select
                // the actual effect; until that lifecycle is integrated, do not claim a
                // different binding changes the inventory kind.
                if (BitConverter.ToUInt32(oldBinding, 0) != (uint)skillId)
                { msg = "道具种类切换仍在接入中，当前仅可补充已有道具"; return false; }
                uint activeType;
                if (!TryReadItemType(ent, out activeType)
                    || activeType != ItemTypeBuffs[(uint)skillId])
                { msg = "道具类型状态尚未确认，请在拾取道具后重试"; return false; }
                int count = BitConverter.ToInt32(oldCount, 0);
                if (count < 0 || amount > int.MaxValue - (long)count)
                { msg = "道具总量超出整数范围"; return false; }
                uint total = (uint)(count + (long)amount), selected = (uint)skillId;
                if (Entity() != ent || BattleManager() != bm)
                { msg = "玩家实体已切换，请重试"; return false; }
                bool countWritten = WriteU32(ent + 0x1DC, total);
                byte[] actualCount = Read(ent + 0x1DC, 4), actualBinding = Read(ent + 0x30C, 4);
                if (!countWritten || actualCount == null || actualBinding == null
                    || BitConverter.ToUInt32(actualCount, 0) != total
                    || BitConverter.ToUInt32(actualBinding, 0) != selected || Entity() != ent)
                {
                    // Only restore values still equal to our attempted write.
                    if (Entity() == ent)
                    {
                        if (actualCount != null && BitConverter.ToUInt32(actualCount, 0) == total)
                            WriteRaw(ent + 0x1DC, oldCount);
                        if (actualBinding != null && BitConverter.ToUInt32(actualBinding, 0) == selected)
                            WriteRaw(ent + 0x30C, oldBinding);
                    }
                    msg = "道具添加未通过读回校验，请刷新状态后重试";
                    return false;
                }
                msg = "已添加" + ItemKinds[selected] + " × " + ((long)amount)
                    + "，当前数量 " + total;
                return true;
            }
        }
    }
}
