using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace KGrdzz
{
    public class Host : Form
    {
        // 页面直接从磁盘加载（SetVirtualHostNameToFolderMapping），不再起本地 HTTP 服务，
        // 也不再拉起 Python。宿主自己就是后端。
        const string VHost = "wilds.local";
        // 惰性求值。原来写成 static readonly 字段，是在静态构造器里跑的；
        // 一旦那里抛异常就变成 TypeInitializationException，进程以 0xC0000602 结束、
        // 而且 logs 里一个字都没有（有用户就是这么崩的）。改成属性后异常落到 Boot() 的 try 里。
        static string s_rootDir;
        internal static string RootDir { get { return s_rootDir ?? (s_rootDir = FindRoot()); } }
        // 窗口固定为 800×600 实际像素，不随系统 DPI 放大。
        // WebView 保留系统 DPI，设置页仅调整内部组件和文字倍率。
        const int BaseW = 800;
        const int BaseH = 600;
        const int MinW = BaseW;
        const int MinH = BaseH;
        const int GripDip = 6;

        const int WM_NCHITTEST = 0x0084;
        const int HTCLIENT = 1;
        const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTBOTTOM = 15;
        const int HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        WebView2 web;
        bool pinned = false;
        float zoom = 1f;

        /// <summary>
        /// 官方签名校验通过才为 true。false（开发构建 / 自编译 / 删了签名清单）时，
        /// 页面会从宿主这边注入一条去不掉的水印，提醒使用者这不是官方发布版。
        /// </summary>
        internal static bool OfficialBuild = true;

        // 界面底色（= style.css 的 --bg）。窗体、WebView2 底板、页面三者同色，
        // 启动/关闭过程里就不会出现蓝→白→深色的跳色。
        // 同理：静态构造器里只留最不可能失败的赋值，取色改成按需求值。
        static Color Canvas { get { return Color.FromArgb(0x0E, 0x11, 0x14); } }
        bool closing;

        // ── 启动层 ────────────────────────────────────────────────────
        // WebView2 冷启动要 2~3 秒（建环境 + 起子进程 + 加载页面），这段时间
        // 窗体上什么都没有。与其让用户盯着一块死色，不如自己画一条进度条：
        // 全程 linear，没有缓动、没有回弹，走完正好接上页面。
        System.Windows.Forms.Timer bootTimer;
        System.Windows.Forms.Timer revealTimer;   // 必须留字段：局部 Timer 会被 GC 回收，Tick 就不来了
        Bitmap bootLogo;
        DateTime bootT0;
        bool navDone;                 // NavigationCompleted 到了
        double fullAt = -1;           // 开始补满的时刻（秒，相对 bootT0）
        double fadeAt = -1;           // 开始淡出的时刻
        float bootProg;               // 0..100
        float bootAlpha = 1f;
        float progAtFull;
        bool booted;

        /// <summary>固定内容缩放，兼容旧版缩放消息。</summary>
        void SetZoom(float z)
        {
            if (float.IsNaN(z) || float.IsInfinity(z)) return;
            zoom = Math.Clamp(z, 0.75f, 1.5f);
            ApplyDpi(DeviceDpi, false);
        }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, int w, int l);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        // ── 全局热键 V：游戏在前台时按 V 向前瞬移 ────────────────────
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYDOWN = 0x0100;
        const int WM_SYSKEYDOWN = 0x0104;
        const int VK_V = 0x56;

        delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr GetModuleHandle(string lpModuleName);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
        static extern IntPtr SetClassLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
        [DllImport("gdi32.dll")] static extern IntPtr CreateSolidBrush(uint crColor);
        const int GCLP_HBRBACKGROUND = -10;

        IntPtr kbHook;
        HookProc kbProc;          // 必须留引用，否则委托被 GC 回收钩子就掉了
        int hotBusy;
        long lastWarpTick;
        static int gamePid;
        static long gamePidAt;

        void InstallHotkey()
        {
            if (kbHook != IntPtr.Zero) return;
            kbProc = KbHook;
            kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, GetModuleHandle(null), 0);
            if (kbHook == IntPtr.Zero) Log("hotkey hook failed err=" + Marshal.GetLastWin32Error());
            else Log("hotkey on");
        }

        void RemoveHotkey()
        {
            if (kbHook == IntPtr.Zero) return;
            try { UnhookWindowsHookEx(kbHook); } catch { }
            kbHook = IntPtr.Zero;
            Log("hotkey off");
        }

        IntPtr KbHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)WM_KEYDOWN || wParam == (IntPtr)WM_SYSKEYDOWN))
            {
                KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                if (k.vkCode == VK_V) TryHotWarp();            }
            return CallNextHookEx(kbHook, nCode, wParam, lParam);
        }

        /// <summary>只观察不拦截：V 照样传进游戏；只有游戏在前台才发瞬移。</summary>
        void TryHotWarp()
        {
            if (Interlocked.CompareExchange(ref hotBusy, 1, 0) != 0) return;
            try
            {
                bool fg = GameForeground();
                if (!fg) return;
                long now = Environment.TickCount64;
                if (now - Interlocked.Read(ref lastWarpTick) < 120) return;
                Interlocked.Exchange(ref lastWarpTick, now);
                // 直接扔进内存层，中间不再有一次 HTTP 往返
                Bridge.Instance.HotWarpAsync();
            }
            finally
            {
                Interlocked.Exchange(ref hotBusy, 0);
            }
        }

        static bool GameForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            if (pid == 0) return false;
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref gamePidAt) > 3000)
            {
                Interlocked.Exchange(ref gamePidAt, now);
                int found = 0;
                try
                {
                    Process[] ps = Process.GetProcessesByName("Wilds");
                    if (ps.Length > 0) found = ps[0].Id;
                }
                catch { }
                Interlocked.Exchange(ref gamePid, found);
            }
            return gamePid != 0 && pid == (uint)gamePid;
        }

        public Host()
        {
            Text = "KGrdzz";
            try
            {
                string icoPath = Path.Combine(AppContext.BaseDirectory, "app.ico");
                if (File.Exists(icoPath)) Icon = new Icon(icoPath, 32, 32);
                else Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch { }

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            // 尺寸锁死：关掉最大化，再把 MaximumSize 压到与 MinimumSize 相等，
            // 这样双击标题栏、Aero Snap、程序内部任何 SetBounds 都不会把窗口撑大。
            MaximizeBox = false;
            MinimizeBox = true;
            BackColor = Canvas;
            DoubleBuffered = true;
            // WinForms 窗体的窗口类背景刷默认是 COLOR_WINDOW（白）。窗口刚被
            // ShowWindow 出来、WM_PAINT 还没处理的那一帧，系统会用这个刷子擦背景，
            // 于是"白闪"其实出现在任何自绘代码之前。把类背景刷换成界面底色，
            // 系统自己擦出来的就是深色，后面所有层级都只是锦上添花。
            try
            {
                IntPtr brush = CreateSolidBrush(0x0014110E);   // COLORREF: 0x00BBGGRR
                if (brush != IntPtr.Zero) SetClassLongPtr(Handle, GCLP_HBRBACKGROUND, brush);
            }
            catch { }
            try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { }

            web = new WebView2();
            web.Dock = DockStyle.Fill;
            // WebView2 在页面还没画出来时露出的是它自己的底板（默认纯白，就是那道白闪）。
            // SDK 1.0.774 起有 DefaultBackgroundColor，把它设成界面底色，
            // 这样从控制器建出来的第一帧就和窗体、页面同色。
            try { web.DefaultBackgroundColor = Canvas; } catch { }
            // 页面就绪之前不显示它：底下由窗体自绘的启动层顶着，同色同布局，
            // 切过去的时候看不出接缝。
            web.Visible = false;
            Controls.Add(web);

            // 启动层：logo + 一条线性进度条，16ms 刷一次
            try
            {
                string lp = Path.Combine(AppContext.BaseDirectory, "logo.png");
                if (File.Exists(lp)) bootLogo = new Bitmap(lp);
            }
            catch { }
            bootT0 = DateTime.UtcNow;
            bootTimer = new System.Windows.Forms.Timer { Interval = 16 };
            bootTimer.Tick += delegate { BootTick(); };
            bootTimer.Start();
            // 计时从"窗口真正出现在屏幕上"那一刻算起：这样用户看到的是
            // 进度条从 0 开始走，而不是一上来就半格。
            Shown += delegate { bootT0 = DateTime.UtcNow; Invalidate(); };

            Resize += delegate
            {
                if (web != null) web.Bounds = new Rectangle(0, 0, ClientSize.Width, ClientSize.Height);
            };

            // 跨屏 DPI 变化仅调整渲染比例，窗口始终保持实际像素尺寸。
            DpiChanged += delegate (object s, DpiChangedEventArgs e)
            {
                e.Cancel = true;
                ApplyDpi(e.DeviceDpiNew, false);
                BeginInvoke(new Action(() => ApplyDpi(DeviceDpi, false)));
            };

            Load += async delegate { await Init(); };
        }

        /// <summary>锁定实际像素尺寸；reset=true 时在当前屏幕居中。</summary>
        void ApplyDpi(int dpi, bool reset)
        {
            Size target = new Size(BaseW, BaseH);
            Point center = new Point(Left + Width / 2, Top + Height / 2);
            // 先释放旧约束再设置新尺寸，支持滑动条向大、向小两个方向调整。
            MinimumSize = Size.Empty;
            MaximumSize = Size.Empty;
            ClientSize = target;
            MinimumSize = target;
            MaximumSize = target;
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            int x = reset ? wa.X + (wa.Width - Width) / 2 : center.X - Width / 2;
            int y = reset ? wa.Y + (wa.Height - Height) / 2 : center.Y - Height / 2;
            // 大比例或贴边放大时保留标题栏；小屏幕允许底部超出，但入口保持可达。
            Location = new Point(Math.Clamp(x, wa.Left, Math.Max(wa.Left, wa.Right - Width)),
                Math.Clamp(y, wa.Top, Math.Max(wa.Top, wa.Bottom - Height)));
            // 系统 DPI 决定基础组件大小，滑条只在内容上叠加用户倍率。
            try { if (web != null) web.ZoomFactor = zoom; } catch { }
        }

        protected override void OnLoad(EventArgs e)
        {
            ApplyDpi(DeviceDpi, true);
            base.OnLoad(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 关闭时不能直接销毁窗体：WebView2 的合成层还在，父窗口先没掉的话
            // DWM 会拿一张没归位的空白帧补位，肉眼就是窗口闪到屏幕左上角。
            // 所以第一趟先撤热键 + 关控制器 + 把窗口藏起来，回到消息循环再真正关闭。
            if (!closing)
            {
                string cleanup;
                bool ready;
                try { ready = GameMemory.Instance.PrepareShutdown(out cleanup); }
                catch (Exception ex) { ready = false; cleanup = "退出清理异常：" + ex.Message; }
                if (!ready)
                {
                    e.Cancel = true;
                    GameMemory.Instance.Log(cleanup);
                    MessageBox.Show(this, cleanup + "\n窗口与游戏连接已保留，请处理后重试关闭。",
                        "退出清理尚未完成", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                closing = true;
                e.Cancel = true;
                RemoveHotkey();
                StopBoot();
                Hide();                                        // 整窗先撤下屏幕，一帧就没了
                try { if (web != null) web.Visible = false; } catch { }
                BeginInvoke(new Action(delegate { try { Close(); } catch { } }));
                return;
            }
            RemoveHotkey();
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopBoot();
            try { if (bootLogo != null) { bootLogo.Dispose(); bootLogo = null; } } catch { }
            try { if (web != null) { web.Dispose(); web = null; } } catch { }
            base.OnFormClosed(e);
        }

        // ── 启动层绘制 ────────────────────────────────────────────────

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (booted || bootAlpha <= 0f) return;
            DrawBoot(e.Graphics);
        }

        void DrawBoot(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            float k = DeviceDpi / 96f;
            float cx = ClientSize.Width / 2f;
            float cy = ClientSize.Height / 2f;
            int a = (int)(Math.Max(0f, Math.Min(1f, bootAlpha)) * 255);
            if (a <= 0) return;

            // 布局和页面里的启动底一致：logo 34 → 间隔 15 → 进度条 2，整体垂直居中
            const float logoDip = 34f, gapDip = 15f, barWDip = 104f, barHDip = 2f;
            float logo = logoDip * k, gap = gapDip * k;
            float barW = barWDip * k, barH = Math.Max(1f, barHDip * k);
            float top = cy - (logo + gap + barH) / 2f;

            if (bootLogo != null)
            {
                var dest = new RectangleF(cx - logo / 2f, top, logo, logo);
                var cm = new ColorMatrix();
                cm.Matrix33 = a / 255f;
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    g.DrawImage(bootLogo,
                        new Rectangle((int)dest.X, (int)dest.Y, (int)logo, (int)logo),
                        0, 0, bootLogo.Width, bootLogo.Height,
                        GraphicsUnit.Pixel, ia);
                }
            }

            float by = top + logo + gap;
            float bx = cx - barW / 2f;
            using (var track = new SolidBrush(Color.FromArgb(a, 0x1b, 0x20, 0x25)))
                g.FillRectangle(track, bx, by, barW, barH);

            float fill = barW * (Math.Max(0f, Math.Min(100f, bootProg)) / 100f);
            if (fill >= 1f)
            {
                using (var lg = new LinearGradientBrush(
                    new RectangleF(bx, by, barW, barH),
                    Color.FromArgb(a, 0x3b, 0x78, 0xb4),
                    Color.FromArgb(a, 0x86, 0xb7, 0xe9),
                    LinearGradientMode.Horizontal))
                {
                    g.FillRectangle(lg, bx, by, fill, barH);
                }
            }
        }

        /// <summary>
        /// 启动层的心跳。三段全部线性：
        ///   0 → 85%      1.5s 固定速度推进（这段时间 WebView2 在建控制器）
        ///   85 → 99%     每秒 3.5% 匀速爬，肉眼能看出还在动，不像卡死
        ///   补到 100%    页面就绪后 160ms 走完，再 220ms 线性淡出
        /// </summary>
        void BootTick()
        {
            if (booted) return;
            double now = (DateTime.UtcNow - bootT0).TotalSeconds;

            if (!navDone && now > 12) navDone = true;         // 硬兜底：12s 还没导航完也放行

            if (navDone && fullAt < 0)
            {
                fullAt = now;
                progAtFull = bootProg;
            }

            if (fullAt >= 0)
            {
                float f = (float)Math.Min(1.0, (now - fullAt) / 0.16);
                bootProg = progAtFull + (100f - progAtFull) * f;
                if (f >= 1f && fadeAt < 0) fadeAt = now;
            }
            else if (now < 1.5)
            {
                bootProg = 85f * (float)(now / 1.5);
            }
            else
            {
                bootProg = 85f + 14f * (float)Math.Min(1.0, (now - 1.5) / 4.0);
            }

            if (fadeAt >= 0)
            {
                bootAlpha = (float)Math.Max(0.0, 1.0 - (now - fadeAt) / 0.22);
                if (bootAlpha <= 0f) { FinishBoot(); return; }
            }

            Invalidate();
        }

        /// <summary>启动层交棒：露出已经同色的 WebView2，再让页面撤掉它的启动底。</summary>
        void FinishBoot()
        {
            if (booted) return;
            booted = true;
            bootAlpha = 0f;
            StopBoot();
            try
            {
                if (web != null)
                {
                    web.Visible = true;
                    Invalidate();
                    // WebView2 的 Visible 只管 Win32 那一层，页面内部的 rAF 在不可见时
                    // 照常跑，所以页面里任何动画都会"提前跑完"，等窗口真出来时只剩终态。
                    // 想让淡出被人看见，就得等窗口先稳定提交几帧，再让页面开始淡出。
                    if (web.CoreWebView2 != null)
                    {
                        if (revealTimer != null) { try { revealTimer.Dispose(); } catch { } }
                        revealTimer = new System.Windows.Forms.Timer { Interval = 280 };
                        revealTimer.Tick += delegate
                        {
                            if (revealTimer != null) { revealTimer.Stop(); revealTimer.Dispose(); revealTimer = null; }
                            try
                            {
                                if (web != null && web.CoreWebView2 != null)
                                    web.CoreWebView2.ExecuteScriptAsync(
                                        "try{window.__bootReveal&&window.__bootReveal()}catch(e){}");
                            }
                            catch { }
                        };
                        revealTimer.Start();
                    }
                }
            }
            catch { }
            Log("boot done");
        }

        void StopBoot()
        {
            if (bootTimer == null) return;
            try { bootTimer.Stop(); bootTimer.Dispose(); } catch { }
            bootTimer = null;
        }

        /// <summary>
        /// 窗口尺寸锁定在 800×600：不再把边缘命中改写成 HTLEFT / HTBOTTOMLEFT 之类，
        /// 否则无边框窗口仍然能被拖拽边缘改变大小。标题栏拖动（drag 消息）不受影响。
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
        }

        /// <summary>宿主启动阶段的日志，统一走 Diag（写程序目录 logs\KGrdzz.log）。</summary>
        static void Log(string s)
        {
            Diag.Info(s);
        }

        async Task Init()
        {
            // 全局 V 热键不在这里挂：面板勾选「V键瞬移」时才由页面发 hot_on 装上，
            // 取消勾选发 hot_off 卸掉，V 键回到游戏原本行为。
            try
            {
                Log("init start dpi=" + DeviceDpi);
                // 数据目录放到 LocalAppData：临时目录会被清理工具扫掉，
                // profile 一重建，Chromium 冷启动就要多花好几秒。
                string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string data = Path.Combine(local, "KGrdzz", "wv2");
                // 老版本（还叫 WildsBuff 的时候）把 BUFF 方案和设置存在旧目录里，
                // 首次跑到新名字就把整个 profile 搬过来，别让用户的方案白丢。
                string legacy = Path.Combine(local, "WildsBuff", "wv2");
                if (!Directory.Exists(data) && Directory.Exists(legacy))
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(data));
                        Directory.Move(legacy, data);
                        Log("已把旧配置目录迁移到 " + data);
                    }
                    catch (Exception ex)
                    {
                        Log("配置目录迁移失败，继续用旧目录：" + ex.Message);
                        data = legacy;
                    }
                }
                try { Directory.CreateDirectory(data); } catch { }

                // 只留渲染要用的东西：组件更新、后台联网、扩展、崩溃上报、
                // 第一跑引导全都关掉，Chromium 起进程能快一大截。
                var opts = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions(
                    "--disable-features=msWebOOUI,msPdfOOUI,msSmartScreenProtection,CalculateNativeWinOcclusion "
                    + "--disable-background-networking --disable-component-update --disable-component-extensions-with-background-pages "
                    + "--disable-sync --disable-extensions --disable-default-apps --no-first-run --no-default-browser-check "
                    + "--disable-breakpad --disable-crash-reporter --disable-domain-reliability "
                    + "--disable-client-side-phishing-detection --disable-notifications");

                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, data, opts);
                Log("env ready");
                await web.EnsureCoreWebView2Async(env);
                Log("controller ready");
                web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                web.CoreWebView2.Settings.IsZoomControlEnabled = false;
                web.CoreWebView2.Settings.AreDevToolsEnabled = false;
                // 首屏用不到这些，能省一次合成
                try { web.CoreWebView2.Settings.IsSwipeNavigationEnabled = false; } catch { }
                try { web.CoreWebView2.Settings.IsPinchZoomEnabled = false; } catch { }
                try { web.CoreWebView2.Settings.IsGeneralAutofillEnabled = false; } catch { }

                web.CoreWebView2.NavigationCompleted += async delegate (object s2, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs ev)
                {
                    navDone = true;
                    Log("nav done ok=" + ev.IsSuccess + " status=" + ev.WebErrorStatus);
                    if (!ev.IsSuccess) return;
                    // 非官方构建：从宿主注入水印，页面里没有对应 DOM，改前端也删不掉
                    // 自测时置 KGRDZZ_NOWM=1 可跳过，免得盯着水印调界面
                    if (!OfficialBuild && Environment.GetEnvironmentVariable("KGRDZZ_NOWM") != "1")
                    {
                        try { await web.CoreWebView2.ExecuteScriptAsync(Guard.WatermarkScript()); }
                        catch { }
                    }
                    try
                    {
                        string info = await web.CoreWebView2.ExecuteScriptAsync(
                            "(function(){" +
                            "var a=document.getElementById('app');" +
                            "var b=document.getElementById('boot');" +
                            "return JSON.stringify({" +
                            "href:location.href," +
                            "ready:document.readyState," +
                            "kids:a?a.childElementCount:-1," +
                            "boot:b?getComputedStyle(b).opacity:'gone'," +
                            "bg:getComputedStyle(document.body).backgroundColor," +
                            "err:(window.__err||[]).join('|')," +
                            "txt:(document.body.innerText||'').slice(0,100)" +
                            "});})()");
                        Log("dom " + info);
                    }
                    catch (Exception dex) { Log("dom EX " + dex.Message); }
                };
                web.CoreWebView2.WebMessageReceived += OnWebMessage;
                // 根目录映射成一个虚拟 https 主机：页面从磁盘直读，不再需要本地 HTTP 服务。
                // 好处是没有端口可被占、没有 127.0.0.1 依赖、启动少一次 TCP 握手。
                try
                {
                    web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                        VHost, RootDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
                }
                catch (Exception vex) { Log("vhost fail " + vex.Message); }
                Bridge.Instance.Attach(this, web.CoreWebView2);
                // 文档一创建就把根元素刷成界面底色：比任何 HTML/CSS 都早，
                // 覆盖掉浏览器默认的白色画布，外部样式表还没到也不会露白。
                try
                {
                    await web.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(
                        "try{document.documentElement.style.backgroundColor='#0e1114';" +
                        "document.documentElement.style.colorScheme='dark';}catch(e){}" +
                        "window.__err=[];" +
                        "window.addEventListener('error',function(e){window.__err.push(String(e.message||e));});" +
                        "window.addEventListener('unhandledrejection',function(e){window.__err.push('rej:'+String(e.reason));});");
                }
                catch { }
                // 初始 100% 为 800×600 实际像素；页面挂载后恢复用户保存的缩放比例。
                zoom = 1f;
                SetZoom(1f);
                // 带时间戳导航，避免 WebView2 命中 index.html 的旧缓存
                web.CoreWebView2.Navigate("https://" + VHost + "/web/index.html?v=" + DateTime.Now.Ticks);
                Log("navigate");
            }
            catch (Exception ex)
            {
                Log("EX " + ex);
                navDone = true;                  // 别再让启动层干等
                MessageBox.Show("WebView2 初始化失败：" + ex.Message);
            }
        }

        void OnWebMessage(object sender, Microsoft.Web.WebView2.Core.CoreWebView2WebMessageReceivedEventArgs e)
        {
            // 两类消息走同一条通道：
            //   纯字符串  = 窗口命令（drag / min / close / pin / hot_on …）
            //   JSON 对象 = 后端请求 {id, path, body}，由 Bridge 分发，按 id 回包
            string cmd = null;
            try { cmd = e.TryGetWebMessageAsString(); } catch { }
            if (!string.IsNullOrEmpty(cmd))
            {
                OnWindowCommand(cmd);
                return;
            }
            string json = null;
            try { json = e.WebMessageAsJson; } catch { }
            if (!string.IsNullOrEmpty(json)) Bridge.Instance.HandleJson(json);
        }

        void OnWindowCommand(string cmd)
        {
            if (cmd.StartsWith("zoom:", StringComparison.Ordinal))
            {
                if (float.TryParse(cmd.Substring(5), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out float requestedZoom))
                    SetZoom(requestedZoom);
                return;
            }
            // clip:文本 → 写系统剪贴板（设置页复制 QQ / 群号，不依赖 navigator.clipboard）
            if (cmd.StartsWith("clip:", StringComparison.Ordinal))
            {
                try
                {
                    string text = cmd.Substring(5);
                    if (text.Length > 0) Clipboard.SetText(text);
                }
                catch (Exception cex) { Log("clip EX " + cex.Message); }
                return;
            }
            // open:URL → 用默认浏览器打开。只放行加群链接所在主机，别的 URL 一律不执行
            if (cmd.StartsWith("open:", StringComparison.Ordinal))
            {
                try
                {
                    string url = cmd.Substring(5);
                    Uri u;
                    if (Uri.TryCreate(url, UriKind.Absolute, out u) &&
                        u.Scheme == Uri.UriSchemeHttps &&
                        (u.Host.Equals("qm.qq.com", StringComparison.OrdinalIgnoreCase) ||
                         u.Host.Equals("jq.qq.com", StringComparison.OrdinalIgnoreCase)))
                        Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
                }
                catch (Exception oex) { Log("open EX " + oex.Message); }
                return;
            }
            switch (cmd)
            {
                case "drag":
                    StartDrag();
                    break;
                case "min":
                    WindowState = FormWindowState.Minimized;
                    break;
                case "close":
                    Close();
                    break;
                case "pin":
                    pinned = !pinned;
                    TopMost = pinned;
                    break;
                case "max":
                    ToggleMax();
                    break;
                case "zoom+":
                    SetZoom(zoom + 0.1f);
                    break;
                case "zoom-":
                    SetZoom(zoom - 0.1f);
                    break;
                case "zoom0":
                    SetZoom(1f);
                    break;
                case "hot_on":
                    InstallHotkey();
                    break;
                case "hot_off":
                    RemoveHotkey();
                    break;
            }
        }

        /// <summary>无边框窗口最大化：夹到工作区，别盖住任务栏。</summary>
        void ToggleMax()
        {
            if (WindowState == FormWindowState.Maximized)
            {
                WindowState = FormWindowState.Normal;
                return;
            }
            MaximizedBounds = Screen.FromControl(this).WorkingArea;
            WindowState = FormWindowState.Maximized;
        }

        // ── 标题栏拖动 ────────────────────────────────────────────────
        // WebView2 的子窗口持有鼠标捕获，WM_NCLBUTTONDOWN 的系统拖动循环收不到
        // 移动消息，窗口不会动。这里改成自己跟随光标，兼容所有 DPI。
        bool dragging;
        Point dragCursor, dragWindow;
        System.Windows.Forms.Timer dragTimer;

        void StartDrag()
        {
            if (WindowState == FormWindowState.Maximized) return;
            dragCursor = Cursor.Position;
            dragWindow = Location;
            dragging = true;
            if (dragTimer == null)
            {
                dragTimer = new System.Windows.Forms.Timer { Interval = 12 };
                dragTimer.Tick += delegate
                {
                    if (!dragging) return;
                    if ((Control.MouseButtons & MouseButtons.Left) == 0)
                    {
                        dragging = false;
                        dragTimer.Stop();
                        // 拖到屏幕顶端松手 = 最大化（补回 Aero Snap 的手感）
                        if (Cursor.Position.Y <= Screen.FromControl(this).WorkingArea.Top + 2) ToggleMax();
                        return;
                    }
                    Point c = Cursor.Position;
                    Location = new Point(dragWindow.X + (c.X - dragCursor.X), dragWindow.Y + (c.Y - dragCursor.Y));
                };
            }
            dragTimer.Start();
        }

        /// <summary>项目根：分发版就是 exe 所在目录，开发时往上一层层找到含 web/index.html 的那层。</summary>
        static string FindRoot()
        {
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            for (int i = 0; i < 7 && dir != null; i++)
            {
                if (File.Exists(Path.Combine(dir, "web", "index.html"))) return dir;
                DirectoryInfo up = Directory.GetParent(dir.TrimEnd(Path.DirectorySeparatorChar));
                dir = up == null ? null : up.FullName + Path.DirectorySeparatorChar;
            }
            return AppDomain.CurrentDomain.BaseDirectory;
        }

        /// <summary>
        /// 运行期数据文件：优先 data\（新分发布局，随仓库提交），退回 work\（老便携包与开发目录）。
        /// 都找不到时返回 data\ 下的标准路径，报错信息里露出的就是该放哪儿。
        /// </summary>
        static string DataFile(string name)
        {
            string a = Path.Combine(RootDir, "data", name);
            if (File.Exists(a)) return a;
            string b = Path.Combine(RootDir, "work", name);
            if (File.Exists(b)) return b;
            string c = Path.Combine(RootDir, "work", "data", name);
            if (File.Exists(c)) return c;
            return a;
        }

        /// <summary>
        /// 便携包自检：缺界面资源或 WebView2 运行时，就给一句人话，而不是让用户对着白窗口猜。
        /// 返回 false = 环境不满足（已经提示过），调用方直接退出。
        /// </summary>
        static bool Preflight()
        {
            try
            {
                if (!File.Exists(Path.Combine(RootDir, "web", "index.html")))
                {
                    Diag.Error("预检失败：缺少 web\\index.html，root=" + RootDir);
                    MessageBox.Show(
                        "没有找到界面资源 web\\index.html。\n\n"
                        + "请把整个文件夹一起解压后再运行 KGrdzz.exe，不要把 exe 单独拷出来。\n\n"
                        + "当前目录：" + RootDir + "\n"
                        + "诊断日志：" + Diag.LogFile,
                        "KGrdzz · 文件不完整", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }
            }
            catch { }

            try
            {
                string ver = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
                if (!string.IsNullOrEmpty(ver)) return true;
            }
            catch (Exception ex)
            {
                GameMemory.Instance.Log("WebView2 运行时检测失败：" + ex.Message);
            }

            Diag.Error("预检失败：找不到 WebView2 运行时");
            DialogResult r = MessageBox.Show(
                "系统里没有找到 WebView2 运行时，界面无法显示。\n\n"
                + "点「确定」用浏览器打开微软官方下载页，安装 Evergreen Runtime 后重新启动本工具。\n"
                + "（Windows 11 与较新的 Windows 10 一般已自带，无需安装。）\n\n"
                + "诊断日志：" + Diag.LogFile,
                "KGrdzz · 缺少 WebView2", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
            if (r == DialogResult.OK)
            {
                try
                {
                    Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/")
                    { UseShellExecute = true });
                }
                catch { }
            }
            return false;
        }

        [STAThread]
        public static void Main(string[] args)
        {
            // 走到这一步说明 Host 的类型初始化已经过了（没崩在 cctor），补一笔痕迹。
            BootProbe.ReachedMain(args);

            // Headless self-test path: no window, no bridge, writes work/04_logs/selftest.log.
            if (args != null && args.Length > 0
                && string.Equals(args[0], "--selftest", StringComparison.OrdinalIgnoreCase))
            {
                Environment.ExitCode = Headless.Run(args);
                return;
            }

            // 诊断模式：不开窗口，把环境/完整性/WebView2/日志汇总成 logs\diag-report.txt。
            // 必须放在 Preflight 之前 —— 环境不满足时也要能出报告。
            if (args != null && args.Length > 0
                && string.Equals(args[0], "--diag", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    // 先把日志通道打开：报告第 6 段才有东西可看，也顺带验证一次目录可写。
                    Diag.Init();
                    Diag.Banner(args);
                    Environment.ExitCode = Diag.RunReport();
                }
                catch (Exception ex)
                {
                    // 报告生成失败也要留痕，否则又是"双击没反应"。
                    try { Diag.Error("诊断模式异常：" + Diag.Describe(ex)); } catch { }
                    try
                    {
                        File.WriteAllText(
                            Path.Combine(Path.GetTempPath(), "KGrdzz-diag-crash.txt"),
                            DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + ex,
                            new UTF8Encoding(false));
                    }
                    catch { }
                    Environment.ExitCode = 2;
                }
                return;
            }

            Diag.Init();
            Diag.Banner(args);
            Diag.Hook();

            try
            {
                Boot();
            }
            catch (Exception ex)
            {
                Diag.Error("启动失败：" + Diag.Describe(ex));
                Diag.ShowFatal(ex, "启动失败");
                Environment.ExitCode = 1;
            }
        }

        static void Boot()
        {
            try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 便携分发第一道门：资源缺了、WebView2 没装，都在这里拦住
            if (!Preflight()) return;

            // 第二道门：这份文件还是不是官方发布的那一份（签名清单 + 反调试）
            bool devMode = Environment.GetEnvironmentVariable("KGRDZZ_DEV") == "1";
            if (!devMode)
            {
                string guardDetail;
                BuildKind kind = Guard.Inspect(RootDir, out guardDetail);
                GameMemory.Instance.Log("guard=" + kind + "  " + guardDetail);
                if (kind == BuildKind.Tampered)
                {
                    Diag.Error("Guard 拒绝启动：文件被改 —— " + guardDetail);
                    MessageBox.Show(
                        "程序文件被修改过：" + guardDetail + "\n\n"
                        + "这类改动可能被塞了后门。请删掉整个文件夹，从官方渠道重新下载。\n\n"
                        + "诊断日志：" + Diag.LogFile + "\n\n"
                        + Guard.Channel,
                        "KGrdzz · 文件校验失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
                OfficialBuild = kind == BuildKind.Official;

                string tool;
                if (Guard.ReverseToolPresent(out tool))
                {
                    Diag.Warn("Guard 拒绝启动：反调试命中 " + tool);
                    MessageBox.Show(
                        "检测到调试 / 逆向工具在运行：" + tool + "\n\n"
                        + "为了防改动，本工具在此环境下不启动。关掉相关工具后再打开即可。\n\n"
                        + "诊断日志：" + Diag.LogFile + "\n\n"
                        + Guard.Channel,
                        "KGrdzz · 已停止", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            else
            {
                GameMemory.Instance.Log("guard=开发模式（KGRDZZ_DEV=1），跳过校验");
            }

            // 技能表在这里读好：页面一挂上去就会要 /api/skills，
            // 这时已经就绪，不用等第一帧回包再去摸磁盘。
            try
            {
                SkillDb.Load(DataFile("buff_catalog.csv"), Path.Combine(RootDir, "icons"));
            }
            catch (Exception ex)
            {
                GameMemory.Instance.Log("技能表加载失败：" + ex.Message);
            }

            // 对局类型字典（MatchType → 模式名/人数/是否允许 AI），查不到不影响旧的人机判断。
            try
            {
                ModeDb.Load(DataFile("modes.json"));
            }
            catch (Exception ex)
            {
                GameMemory.Instance.Log("对局类型表加载失败：" + ex.Message);
            }

            GameMemory.Instance.RootDir = RootDir;
            GameMemory.Instance.Log("宿主启动  root=" + RootDir + "  skills=" + SkillDb.Skills.Count
                + "  modes=" + ModeDb.Count);

            Application.Run(new Host());
        }
    }
}