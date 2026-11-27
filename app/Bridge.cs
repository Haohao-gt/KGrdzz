using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;

namespace WildsBuff
{
    /// <summary>
    /// 页面 <-> 宿主 的进程内通道。替掉了原来那条 HTTP 环：
    ///   —— 页面发 {id, path, body}，这里按 path 分发，回 {id, data}
    ///   —— 对局状态由宿主每 200ms 主动推一次 {push:"state", data:{...}}
    /// 好处是没有端口、没有 JSON over socket、没有 Python 中转，热键到内存是一次函数调用。
    /// </summary>
    internal sealed class Bridge
    {
        static Bridge _instance;
        public static Bridge Instance
        {
            get
            {
                if (_instance != null) return _instance;
                lock (typeof(Bridge))
                {
                    if (_instance == null) _instance = new Bridge();
                    return _instance;
                }
            }
        }

        static readonly JsonSerializerOptions JsonOpt = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals,
        };

        readonly GameMemory _game = GameMemory.Instance;

        Control _host;
        CoreWebView2 _core;
        System.Threading.Timer _pushTimer;
        int _pushBusy;
        string _lastStateJson;
        long _lastStateAt;
        readonly object _stateGate = new object();

        public void Attach(Control host, CoreWebView2 core)
        {
            _host = host;
            _core = core;
            lock (_stateGate) { _lastStateJson = null; _lastStateAt = 0; }
            if (_pushTimer == null)
                _pushTimer = new System.Threading.Timer(PushTick, null, 200, 200);
        }

        public void Detach()
        {
            _core = null;
            if (_pushTimer != null) { try { _pushTimer.Dispose(); } catch { } _pushTimer = null; }
        }

        /// <summary>主动作废状态缓存，让下一次 /api/state 重新采集。</summary>
        public void InvalidateState()
        {
            lock (_stateGate) _lastStateAt = 0;
        }

        void Post(string json)
        {
            CoreWebView2 core = _core;
            Control host = _host;
            if (core == null || host == null) return;
            try
            {
                if (host.IsHandleCreated && host.InvokeRequired)
                    host.BeginInvoke(new Action(delegate { try { core.PostWebMessageAsJson(json); } catch { } }));
                else core.PostWebMessageAsJson(json);
            }
            catch { }
        }

        void PushTick(object _)
        {
            if (Interlocked.CompareExchange(ref _pushBusy, 1, 0) != 0) return;
            try
            {
                if (_core == null) return;
                var payload = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "push", "state" },
                    { "data", CollectState() },
                };
                Post(JsonSerializer.Serialize(payload, JsonOpt));
            }
            catch { }
            finally { Interlocked.Exchange(ref _pushBusy, 0); }
        }

        // ── 消息入口 ──────────────────────────────────────────────────
        /// <summary>处理页面发来的 JSON 请求。返回 false 表示不是请求帧（交给窗口命令处理）。</summary>
        public void HandleJson(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            long id = -1;
            string path = null;
            JsonElement body = default;
            try
            {
                using (var doc = JsonDocument.Parse(json))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) return;
                    JsonElement el;
                    if (root.TryGetProperty("id", out el)) id = el.GetInt64();
                    if (root.TryGetProperty("path", out el)) path = el.GetString();
                    if (root.TryGetProperty("body", out el)) body = el.Clone();
                }
            }
            catch { return; }

            if (string.IsNullOrEmpty(path)) return;

            // 请求体先复制出来，JsonDocument 释放后元素就失效了
            string bodyJson = body.ValueKind == JsonValueKind.Undefined ? "{}" : body.GetRawText();

            Task.Run(delegate
            {
                object data;
                try { data = Dispatch(path, bodyJson); }
                catch (Exception ex) { data = Fail("内部错误：" + ex.Message); }
                if (id < 0) return;
                var resp = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    { "id", id },
                    { "data", data },
                };
                try { Post(JsonSerializer.Serialize(resp, JsonOpt)); } catch { }
            });
        }

        static Dictionary<string, object> Fail(string msg)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "ok", false }, { "msg", msg },
            };
        }

        static Dictionary<string, object> Done(bool ok, string msg)
        {
            return new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "ok", ok }, { "msg", msg },
            };
        }

        // ── 路由 ──────────────────────────────────────────────────────
        object Dispatch(string path, string bodyJson)
        {
            JsonElement b = default;
            try
            {
                using (var doc = JsonDocument.Parse(string.IsNullOrEmpty(bodyJson) ? "{}" : bodyJson))
                    b = doc.RootElement.Clone();
            }
            catch { b = default; }

            switch (path)
            {
                case "/api/skills":
                    {
                        var list = new List<Dictionary<string, object>>();
                        foreach (var s in SkillDb.Skills)
                        {
                            list.Add(new Dictionary<string, object>(StringComparer.Ordinal)
                            {
                                { "id", s.Id }, { "cfg", s.Cfg }, { "name", s.Name },
                                { "cat", s.Cat }, { "lv", s.Lv }, { "icon", s.Icon },
                            });
                        }
                        return new Dictionary<string, object>(StringComparer.Ordinal) { { "skills", list } };
                    }

                case "/api/state":
                    {
                        lock (_stateGate)
                        {
                            if (_lastStateJson != null
                                && Environment.TickCount64 - _lastStateAt < 240)
                                return ParseCached(_lastStateJson);
                        }
                        return CollectState();
                    }

                case "/api/connect":
                    {
                        string msg;
                        bool ok = _game.Connect(out msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/apply":
                    {
                        var ids = new List<int>();
                        JsonElement el;
                        if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("slots", out el)
                            && el.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var it in el.EnumerateArray())
                                ids.Add(it.ValueKind == JsonValueKind.Number ? it.GetInt32() : 0);
                        }
                        double hold = 120;
                        if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("hold", out el)
                            && el.ValueKind == JsonValueKind.Number) hold = el.GetDouble();

                        string msg;
                        bool ok = _game.Apply(ids.ToArray(), hold, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/rebuild":
                    Task.Run(delegate { try { _game.BuildMap(); } catch { } });
                    return Done(true, "开始重建索引");

                case "/api/settle":
                    {
                        string msg;
                        bool ok = _game.Settle(out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/score":
                    {
                        long score = 0;
                        JsonElement el;
                        if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("score", out el))
                        {
                            if (el.ValueKind == JsonValueKind.Number) score = (long)el.GetDouble();
                            else if (el.ValueKind == JsonValueKind.String)
                                long.TryParse(el.GetString(), out score);
                        }
                        string msg;
                        bool ok = _game.SetScore(score, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/items":
                    return new Dictionary<string, object> { { "ok", true }, { "items", GameMemory.ItemChoices() } };

                case "/api/items/add":
                    {
                        JsonElement el;
                        double kind, amount;
                        if (b.ValueKind != JsonValueKind.Object
                            || !b.TryGetProperty("kind", out el) || !ToDouble(el, out kind)
                            || !b.TryGetProperty("amount", out el) || !ToDouble(el, out amount))
                            return Fail("道具种类或数量无效");
                        string msg;
                        bool ok = _game.AddItem(kind, amount, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/cheat/write":
                    {
                        string key = Str(b, "key");
                        JsonElement el;
                        if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("value", out el))
                            return Fail("数值无效");
                        double val;
                        if (!ToDouble(el, out val)) return Fail("数值无效");
                        string msg;
                        bool ok = _game.WriteVal(key, val, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/cheat/lock":
                    {
                        string key = Str(b, "key");
                        bool on = Bool(b, "on");
                        double? val = null;
                        JsonElement el;
                        if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("value", out el))
                        {
                            if (el.ValueKind == JsonValueKind.Number) val = el.GetDouble();
                            else if (el.ValueKind == JsonValueKind.String)
                            {
                                double d;
                                if (double.TryParse(el.GetString(), NumberStyles.Float,
                                        CultureInfo.InvariantCulture, out d)) val = d;
                            }
                        }
                        string msg;
                        bool ok = _game.SetLock(key, on, val, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/cheat/switch":
                    {
                        string key = Str(b, "key");
                        string msg;
                        bool ok = _game.SetSwitch(key, Bool(b, "on"), out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/cheat/scan":
                    {
                        if (!_game.Connected) return Fail("未连接游戏进程");
                        var hits = _game.VerifyPatches();
                        var parts = new List<string>();
                        foreach (var kv in hits)
                            parts.Add(kv.Key + " 原样" + kv.Value["orig"] + "处/已改" + kv.Value["patched"] + "处");
                        var o = Done(true, string.Join("；", parts));
                        o["hits"] = hits;
                        return o;
                    }

                case "/api/cheat/pos":
                    {
                        JsonElement el;
                        double x, y;
                        if (b.ValueKind != JsonValueKind.Object
                            || !b.TryGetProperty("x", out el) || !ToDouble(el, out x))
                            return Fail("坐标数值无效");
                        if (!b.TryGetProperty("y", out el) || !ToDouble(el, out y))
                            return Fail("坐标数值无效");

                        string mx, my;
                        bool okx = _game.WriteVal("posx", x, out mx);
                        bool oky = _game.WriteVal("posy", y, out my);
                        bool ok = okx && oky;
                        string msg = ok
                            ? string.Format(CultureInfo.InvariantCulture, "坐标写入成功 X={0:0.0} Y={1:0.0}", x, y)
                            : (okx ? my : mx);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/cheat/warp":
                    {
                        double grids;
                        JsonElement el;
                        if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("value", out el)
                            && ToDouble(el, out grids)) _game.SetWarpValueRaw(grids);
                        else grids = _game.WarpValue;
                        string msg;
                        bool ok = _game.Warp(grids, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/cheat/warp/pref":
                    {
                        double v = _game.WarpValue;
                        JsonElement el;
                        if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty("value", out el)
                            && ToDouble(el, out v)) _game.SetWarpValueRaw(v);
                        var o = Done(true, v.ToString("0.000", CultureInfo.InvariantCulture));
                        o["value"] = _game.WarpValue;
                        return o;
                    }

                case "/api/cheat/hot/warp":
                    {
                        if (!_game.SwitchOn("warp")) return Fail("V键瞬移未勾选");
                        string msg;
                        bool ok = _game.Warp(_game.WarpValue, out msg);
                        _game.Log("热键V  " + msg);
                        InvalidateState();
                        var o = Done(ok, msg);
                        o["value"] = _game.WarpValue;
                        return o;
                    }

                // ── 玩家控制 ──────────────────────────────────────────
                case "/api/players":
                    {
                        var ps = _game.Players();
                        var arr = new List<Dictionary<string, object>>(ps.Count);
                        foreach (var p in ps) arr.Add(p.ToMap());
                        var o = Done(true, ps.Count == 0 ? "不在对局（或本局没有玩家实体）" : ps.Count + " 名玩家");
                        o["players"] = arr;
                        o["ops"] = _game.PlayerOpMap();
                        return o;
                    }

                case "/api/players/apply":
                    {
                        var keys = Ints(b, "keys");
                        int? hp = IntOrNull(b, "hp");
                        int? hpMax = IntOrNull(b, "hpMax");
                        int? score = IntOrNull(b, "score");
                        float? px = FloatOrNull(b, "x");
                        float? py = FloatOrNull(b, "y");
                        int? level = IntOrNull(b, "level");
                        int? scoreLv = IntOrNull(b, "scoreLv");
                        string msg;
                        bool ok = _game.ApplyPlayers(keys, hp, hpMax, score, px, py,
                            level, scoreLv, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/skill/cards":
                    {
                        var cards = _game.SkillCards();
                        var plans = _game.SkillPlanList();
                        var o = Done(true, cards.Count == 0
                            ? "还没定位到技能池（进对局后再看）"
                            : "当前翻出来的三张卡");
                        o["cards"] = cards;
                        o["plans"] = plans;
                        o["pick"] = _game.SkillPickState();
                        return o;
                    }

                case "/api/skill/cards/set":
                    {
                        var slots = Ints(b, "slots");
                        string msg;
                        bool ok = _game.SetSkillCards(slots, out msg);
                        _game.Log(msg);
                        InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/skill/pick":
                    {
                        var o = Done(true, "真实选卡状态");
                        o["pick"] = _game.SkillPickState();
                        return o;
                    }

                case "/api/skill/slots":
                    {
                        var o = Done(true, "技能槽位状态");
                        o["slots"] = _game.SkillSlotState();
                        return o;
                    }

                case "/api/skill/slots/apply":
                    {
                        int? want = IntOrNull(b, "slots");
                        if (!want.HasValue) return Fail("要给一个槽位数量（slots）");
                        string msg;
                        bool ok = _game.SetSkillSlotCap(want.Value, out msg);
                        if (ok) InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/skill/slots/off":
                    {
                        string msg;
                        bool ok = _game.ClearSkillSlotCap(out msg);
                        if (ok) InvalidateState();
                        return Done(ok, msg);
                    }

                case "/api/players/mode":
                    {
                        string mode = Str(b, "mode");
                        bool on = Bool(b, "on");
                        var keys = Ints(b, "keys");
                        int? val = IntOrNull(b, "value");
                        string msg;
                        JsonElement pullField;
                        string layout = Str(b, "pullLayout");
                        if (string.IsNullOrEmpty(layout)) layout = "eight";
                        int direction = 0;
                        if (b.TryGetProperty("pullDirection", out pullField))
                        {
                            double rawDirection;
                            direction = ToDouble(pullField, out rawDirection)
                                && double.IsFinite(rawDirection) && rawDirection >= 0 && rawDirection <= 7
                                && rawDirection == Math.Truncate(rawDirection) ? (int)rawDirection : -1;
                        }
                        float distance = b.TryGetProperty("pullDistance", out pullField)
                            ? FloatOrNull(b, "pullDistance") ?? float.NaN : 1.6f;
                        bool ok = _game.SetPlayerMode(keys, mode, on, val, out msg,
                            layout, direction, distance);
                        _game.Log(msg);
                        InvalidateState();
                        var o = Done(ok, msg);
                        o["ops"] = _game.PlayerOpMap();
                        return o;
                    }

                case "/api/players/clear":
                    {
                        _game.ClearPlayerOps();
                        _game.Log("玩家控制：已停止全部持续写入");
                        var o = Done(true, "已停止全部持续写入");
                        o["ops"] = _game.PlayerOpMap();
                        return o;
                    }
            }
            return Fail("unknown");
        }

        /// <summary>热键回调（跑在装钩子的消息循环线程上）异步转进来，别阻塞输入。</summary>
        public void HotWarpAsync()
        {
            Task.Run(delegate
            {
                try
                {
                    if (!_game.SwitchOn("warp")) return;
                    string msg;
                    _game.Warp(_game.WarpValue, out msg);
                    _game.Log("热键V  " + msg);
                    InvalidateState();
                }
                catch { }
            });
        }

        // ── 状态采集 ──────────────────────────────────────────────────
        Dictionary<string, object> CollectState()
        {
            bool connected = _game.Connected && _game.RefreshHero();
            var bt = _game.Battle();

            uint hero = _game.Hero;
            var logs = _game.Logs;
            if (logs.Count > 120) logs = logs.GetRange(logs.Count - 120, 120);

            var o = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "connected", connected },
                { "pid", _game.Pid },
                { "hero", hero != 0 ? hero.ToString("X8", CultureInfo.InvariantCulture) : string.Empty },
                { "level", _game.Level() },
                { "cards", connected ? (object)_game.Cards() : new List<Dictionary<string, object>>() },
                { "mapReady", _game.MapReady },
                { "mapProgress", _game.MapProgress },
                { "armed", _game.ArmedSeconds },
                { "logs", logs },
                { "battle", bt.ToMap() },
                { "slots", _game.SkillSlotState() },
                { "cheat", _game.CheatState() },
            };

            string json = JsonSerializer.Serialize(o, JsonOpt);
            lock (_stateGate) { _lastStateJson = json; _lastStateAt = Environment.TickCount64; }
            return o;
        }

        static Dictionary<string, object> ParseCached(string json)
        {
            try
            {
                var node = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
                if (node == null) return new Dictionary<string, object>();
                var o = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in node) o[kv.Key] = kv.Value;
                return o;
            }
            catch { return new Dictionary<string, object>(); }
        }

        // ── JSON 取值小工具 ───────────────────────────────────────────
        static string Str(JsonElement b, string name)
        {
            JsonElement el;
            if (b.ValueKind == JsonValueKind.Object && b.TryGetProperty(name, out el))
            {
                if (el.ValueKind == JsonValueKind.String) return el.GetString();
                if (el.ValueKind == JsonValueKind.Number) return el.ToString();
            }
            return string.Empty;
        }

        static bool Bool(JsonElement b, string name)
        {
            JsonElement el;
            if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty(name, out el)) return false;
            if (el.ValueKind == JsonValueKind.True) return true;
            if (el.ValueKind == JsonValueKind.False) return false;
            if (el.ValueKind == JsonValueKind.Number) return el.GetDouble() != 0;
            if (el.ValueKind == JsonValueKind.String) return el.GetString() == "1" || el.GetString() == "true";
            return false;
        }

        static bool ToDouble(JsonElement el, out double v)
        {
            v = 0;
            if (el.ValueKind == JsonValueKind.Number) { v = el.GetDouble(); return true; }
            if (el.ValueKind == JsonValueKind.String)
                return double.TryParse(el.GetString(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out v);
            return false;
        }

        /// <summary>{"keys":[3,7,9]} → int[]；缺字段或空数组给空表。</summary>
        static int[] Ints(JsonElement b, string name)
        {
            JsonElement el;
            if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty(name, out el)
                || el.ValueKind != JsonValueKind.Array) return new int[0];
            var list = new List<int>();
            foreach (var e in el.EnumerateArray())
            {
                double d;
                if (ToDouble(e, out d)) list.Add((int)Math.Round(d));
            }
            return list.ToArray();
        }

        /// <summary>字段没给（或给了空串）返回 null，表示「这一项不要动」。</summary>
        static int? IntOrNull(JsonElement b, string name)
        {
            JsonElement el;
            if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty(name, out el)) return null;
            double d;
            if (!ToDouble(el, out d)) return null;
            if (double.IsNaN(d) || double.IsInfinity(d)) return null;
            if (d < int.MinValue) d = int.MinValue;
            if (d > int.MaxValue) d = int.MaxValue;
            return (int)Math.Round(d);
        }

        static float? FloatOrNull(JsonElement b, string name)
        {
            JsonElement el;
            if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty(name, out el)) return null;
            double d;
            if (!ToDouble(el, out d)) return null;
            if (double.IsNaN(d) || double.IsInfinity(d)) return null;
            return (float)d;
        }
    }
}
