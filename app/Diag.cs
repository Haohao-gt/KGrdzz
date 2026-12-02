using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace KGrdzz
{
    /// <summary>
    /// 运行诊断。三件事：
    ///   1. 统一日志：默认写 &lt;root&gt;\logs\KGrdzz.log（程序目录内，用户找得到、能直接发出来）；
    ///      目录不可写（装在 Program Files 之类）才回退 %TEMP%\KGrdzz-logs。
    ///   2. 全局异常兜底：UI 线程 / 后台线程 / 未观察任务，全部落日志并弹一句人话。
    ///   3. `--diag`：不开窗口，把环境、文件完整性、WebView2、写权限、日志尾部汇总成
    ///      logs\diag-report.txt，用户点「诊断.bat」就能生成。
    /// 目的只有一个：用户说“双击没反应”时，能拿到能定位原因的文件，而不是靠猜。
    /// </summary>
    internal static class Diag
    {
        const long MaxBytes = 2L * 1024 * 1024;  // 单文件 2MB
        const int KeepFiles = 3;                 // KGrdzz.log / .1 / .2

        static readonly object Gate = new object();
        static string _dir;
        static string _file;
        static bool _tempFallback;
        static bool _hooked;
        static bool _ready;
        static int _fatalShowing;
        static long _lastHotkeyTick;

        public static string LogDir { get { return _dir; } }
        public static string LogFile { get { return _file; } }
        public static bool TempFallback { get { return _tempFallback; } }

        public static string Version
        {
            get
            {
                try
                {
                    Version v = Assembly.GetExecutingAssembly().GetName().Version;
                    return v == null ? "?" : v.ToString();
                }
                catch { return "?"; }
            }
        }

        // ── 初始化 ────────────────────────────────────────────────────

        public static void Init()
        {
            if (_ready) return;
            lock (Gate)
            {
                if (_ready) return;
                string root = SafeRoot();
                string dir = Path.Combine(root, "logs");
                if (!Probe(dir))
                {
                    _tempFallback = true;
                    dir = Path.Combine(Path.GetTempPath(), "KGrdzz-logs");
                    Probe(dir);
                }
                _dir = dir;
                _file = Path.Combine(dir, "KGrdzz.log");
                _ready = true;
            }
        }

        /// <summary>建目录 + 写一个探针文件再删掉，确认真能落盘（只读目录、ACL 拒绝都能探出来）。</summary>
        static bool Probe(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                string p = Path.Combine(dir, ".probe-" + Environment.ProcessId);
                File.WriteAllText(p, "1", Encoding.ASCII);
                File.Delete(p);
                return true;
            }
            catch { return false; }
        }

        static string SafeRoot()
        {
            try
            {
                string r = Host.RootDir;
                if (!string.IsNullOrEmpty(r)) return r;
            }
            catch { }
            try { return AppContext.BaseDirectory; } catch { }
            return Environment.CurrentDirectory;
        }

        public static string ExePath()
        {
            try { return Process.GetCurrentProcess().MainModule.FileName; }
            catch
            {
                try { return Assembly.GetExecutingAssembly().Location; }
                catch { return "(未知)"; }
            }
        }

        // ── 写日志 ────────────────────────────────────────────────────

        public static void Info(string msg) { Write("INFO", msg); }
        public static void Warn(string msg) { Write("WARN", msg); }
        public static void Error(string msg) { Write("ERR ", msg); }

        public static void Write(string level, string msg)
        {
            Init();
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] " + msg;
            lock (Gate)
            {
                try
                {
                    Rotate();
                    File.AppendAllText(_file, line + Environment.NewLine, new UTF8Encoding(false));
                }
                catch { }
            }
            try { Debug.WriteLine(line); } catch { }
        }

        static void Rotate()
        {
            try
            {
                var fi = new FileInfo(_file);
                if (!fi.Exists || fi.Length < MaxBytes) return;
                for (int i = KeepFiles - 1; i >= 1; i--)
                {
                    string a = i == 1 ? _file : _file + "." + (i - 1);
                    string b = _file + "." + i;
                    if (File.Exists(a)) File.Move(a, b, true);
                }
            }
            catch { }
        }

        /// <summary>启动横幅：一次写清这份进程的全部外部条件。</summary>
        public static void Banner(string[] args)
        {
            Info("──────────────────────────────────────────");
            Info("KGrdzz " + Version + " 启动  pid=" + Environment.ProcessId);
            Info("exe    " + ExePath());
            Info("root   " + SafeRoot());
            Info("cwd    " + Environment.CurrentDirectory);
            Info("args   " + (args == null || args.Length == 0 ? "(无)" : string.Join(" ", args)));
            Info("os     " + OsDesc());
            Info("clr    " + RuntimeInformation.FrameworkDescription + " / " + RuntimeInformation.ProcessArchitecture);
            Info("admin  " + (IsAdmin() ? "是" : "否") + "   交互会话 " + (Environment.UserInteractive ? "是" : "否"));
            Info("dev    KGRDZZ_DEV=" + (Environment.GetEnvironmentVariable("KGRDZZ_DEV") ?? "(未设置)"));
            Info("logdir " + _dir + (_tempFallback ? "  ← 程序目录不可写，已回退 TEMP" : ""));
            if (LooksLikeArchive()) Warn("疑似在压缩包内直接运行，依赖文件不会展开，必然启动失败");
            Info("──────────────────────────────────────────");
        }

        // ── 全局异常 ──────────────────────────────────────────────────

        public static void Hook()
        {
            if (_hooked) return;
            _hooked = true;

            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                Exception ex = e.ExceptionObject as Exception;
                Error("未处理异常（" + (e.IsTerminating ? "进程将退出" : "进程继续") + "）：" + Describe(ex));
                if (e.IsTerminating) ShowFatal(ex, "程序遇到未处理的错误");
            };

            Application.ThreadException += delegate (object s, System.Threading.ThreadExceptionEventArgs e)
            {
                Error("UI 线程异常：" + Describe(e.Exception));
                ShowFatal(e.Exception, "界面线程出错");
            };

            TaskScheduler.UnobservedTaskException += delegate (object s, UnobservedTaskExceptionEventArgs e)
            {
                Warn("未观察的后台任务异常：" + Describe(e.Exception));
                try { e.SetObserved(); } catch { }
            };
        }

        public static string Describe(Exception ex)
        {
            if (ex == null) return "(null)";
            var sb = new StringBuilder();
            int depth = 0;
            for (Exception e = ex; e != null && depth < 4; e = e.InnerException, depth++)
            {
                if (depth > 0) sb.Append("  ── InnerException ──").Append(Environment.NewLine);
                sb.Append(e.GetType().FullName).Append(": ").Append(e.Message).Append(Environment.NewLine);
                try
                {
                    string st = e.StackTrace;
                    if (!string.IsNullOrEmpty(st))
                    {
                        if (st.Length > 4000) st = st.Substring(0, 4000) + "…";
                        sb.Append(st).Append(Environment.NewLine);
                    }
                }
                catch { }
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>致命错误提示：带日志路径，一键打开日志目录。</summary>
        public static void ShowFatal(Exception ex, string title)
        {
            if (System.Threading.Interlocked.Exchange(ref _fatalShowing, 1) == 1) return;
            try
            {
                string msg = (ex == null ? "" : ex.GetType().Name + ": " + ex.Message + "\n\n")
                    + "诊断日志：" + _file + "\n"
                    + "点「是」打开日志文件夹，把 KGrdzz.log 发给作者即可定位。";
                DialogResult r = MessageBox.Show(msg, "KGrdzz · " + title,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Error, MessageBoxDefaultButton.Button1);
                if (r == DialogResult.Yes) OpenLogDir();
            }
            catch { }
            finally { System.Threading.Interlocked.Exchange(ref _fatalShowing, 0); }
        }

        public static void OpenLogDir()
        {
            try
            {
                Directory.CreateDirectory(_dir);
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _dir + "\"") { UseShellExecute = true });
            }
            catch { }
        }

        /// <summary>热键 V 这类每帧都可能触发的日志，落盘限流（UI 列表不受影响）。</summary>
        public static bool HotkeyThrottle()
        {
            long now = Environment.TickCount64;
            if (now - _lastHotkeyTick < 2000) return false;
            _lastHotkeyTick = now;
            return true;
        }

        // ── 环境信息 ──────────────────────────────────────────────────

        static string Str(RegistryKey k, string name)
        {
            try
            {
                object v = k.GetValue(name);
                return v == null ? "" : v.ToString();
            }
            catch { return ""; }
        }

        public static string OsDesc()
        {
            string name = "Windows", ver = "", build = "", ubr = "", edition = "";
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        name = Str(k, "ProductName");
                        ver = Str(k, "DisplayVersion");
                        build = Str(k, "CurrentBuildNumber");
                        ubr = Str(k, "UBR");
                        edition = Str(k, "EditionID");
                    }
                }
            }
            catch { }
            string arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
            string b = string.IsNullOrEmpty(build) ? "" : " build " + build + (string.IsNullOrEmpty(ubr) ? "" : "." + ubr);
            string e = string.IsNullOrEmpty(edition) ? "" : " [" + edition + "]";
            return name + (string.IsNullOrEmpty(ver) ? "" : " " + ver) + b + " " + arch + e;
        }

        public static bool IsAdmin()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        /// <summary>在 %TEMP% 下、路径里带 Rar$/7z 临时目录，基本就是在压缩包里双击了。</summary>
        public static bool LooksLikeArchive()
        {
            try
            {
                string p = ExePath().ToLowerInvariant();
                if (p.IndexOf(@"\temp\rar$", StringComparison.Ordinal) >= 0) return true;
                if (p.IndexOf(@"\temp\7z", StringComparison.Ordinal) >= 0) return true;
                if (p.IndexOf(@"\temp\wz", StringComparison.Ordinal) >= 0) return true;
                if (p.IndexOf(@"\appdata\local\temp\", StringComparison.Ordinal) >= 0
                    && p.IndexOf(@"\kgrdzz", StringComparison.Ordinal) >= 0) return true;
            }
            catch { }
            return false;
        }

        static string Sha256(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sha = SHA256.Create())
                    return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "").ToLowerInvariant();
            }
            catch { return null; }
        }

        // ── --diag 报告 ───────────────────────────────────────────────

        public static int RunReport()
        {
            Init();
            string root = SafeRoot();
            var sb = new StringBuilder();

            sb.AppendLine("KGrdzz 诊断报告");
            sb.AppendLine("生成时间 : " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("程序版本 : " + Version);
            sb.AppendLine();

            sb.AppendLine("【1】运行环境");
            sb.AppendLine("  exe        : " + ExePath());
            sb.AppendLine("  程序根目录 : " + root);
            sb.AppendLine("  工作目录   : " + Environment.CurrentDirectory);
            sb.AppendLine("  系统       : " + OsDesc());
            sb.AppendLine("  运行时     : " + RuntimeInformation.FrameworkDescription
                + " / " + RuntimeInformation.ProcessArchitecture + " / OS " + RuntimeInformation.OSArchitecture);
            sb.AppendLine("  管理员权限 : " + (IsAdmin() ? "是" : "否"));
            sb.AppendLine("  交互会话   : " + (Environment.UserInteractive ? "是" : "否"));
            sb.AppendLine("  用户名     : " + Environment.UserName);
            sb.AppendLine("  KGRDZZ_DEV : " + (Environment.GetEnvironmentVariable("KGRDZZ_DEV") ?? "(未设置)"));
            sb.AppendLine("  日志目录   : " + _dir + (_tempFallback ? "   ← 程序目录不可写，已回退 TEMP" : ""));
            sb.AppendLine("  压缩包内运行: " + (LooksLikeArchive() ? "是 —— 必须先把整个压缩包解压再运行" : "否"));
            sb.AppendLine();

            sb.AppendLine("【2】文件完整性");
            int ok = 0, missing = 0, changed = 0, unreadable = 0;
            string mf = Path.Combine(root, "integrity.json");
            if (!File.Exists(mf))
            {
                sb.AppendLine("  integrity.json 不存在：这是开发构建或非官方包（功能不受影响，界面会挂水印）");
            }
            else
            {
                try
                {
                    using (JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(mf)))
                    {
                        JsonElement files = doc.RootElement.GetProperty("files");
                        int total = 0;
                        foreach (JsonProperty _ in files.EnumerateObject()) total++;
                        sb.AppendLine("  清单条目 : " + total);
                        foreach (JsonProperty f in files.EnumerateObject())
                        {
                            string abs = Path.Combine(root, f.Name.Replace('/', Path.DirectorySeparatorChar));
                            if (!File.Exists(abs)) { sb.AppendLine("  [缺失] " + f.Name); missing++; continue; }
                            string h = Sha256(abs);
                            if (h == null) { sb.AppendLine("  [读不了] " + f.Name); unreadable++; continue; }
                            if (!string.Equals(h, f.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                            {
                                sb.AppendLine("  [被改] " + f.Name); changed++;
                            }
                            else ok++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("  清单解析失败 : " + ex.Message);
                }
                sb.AppendLine("  汇总     : 正常 " + ok + " / 缺失 " + missing + " / 被改 " + changed + " / 读不了 " + unreadable);
                if (missing > 0) sb.AppendLine("  → 有文件缺失。最常见原因是杀毒软件隔离了 dll，或解压不完整。");
            }

            string gd;
            BuildKind kind;
            try
            {
                kind = Guard.Inspect(root, out gd);
                sb.AppendLine("  Guard 判定 : " + kind + "（" + gd + "）");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  Guard 判定 : 异常 " + ex.Message);
            }
            sb.AppendLine();

            sb.AppendLine("【3】WebView2 运行时");
            sb.AppendLine("  注册表版本 : " + (WebView2RegVersion() ?? "(未安装)"));
            try
            {
                string v = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
                sb.AppendLine("  可用版本   : " + (string.IsNullOrEmpty(v) ? "(空)" : v));
            }
            catch (Exception ex)
            {
                sb.AppendLine("  可用版本   : 检测失败 —— " + ex.Message);
            }
            if (string.IsNullOrEmpty(WebView2RegVersion()))
                sb.AppendLine("  → 没装 WebView2 Evergreen Runtime，界面无法显示。装完再启动。");
            sb.AppendLine();

            sb.AppendLine("【4】写入权限");
            string probe = Path.Combine(root, ".write-probe-" + Environment.ProcessId);
            try
            {
                File.WriteAllText(probe, "1", Encoding.ASCII);
                File.Delete(probe);
                sb.AppendLine("  程序目录可写 : 是");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  程序目录可写 : 否 —— " + ex.Message + "（日志会写进 " + _dir + "）");
            }
            sb.AppendLine();

            sb.AppendLine("【5】进程状态");
            try
            {
                Process[] ps = Process.GetProcessesByName("KGrdzz");
                int self = Environment.ProcessId, others = 0;
                var rows = new List<string>();
                foreach (Process p in ps)
                {
                    if (p.Id == self) continue;
                    others++;
                    try { rows.Add("    pid " + p.Id + "  内存 " + (p.WorkingSet64 / 1048576) + " MB  标题 " + p.MainWindowTitle); }
                    catch { }
                }
                sb.AppendLine("  除本进程外还在运行的 KGrdzz : " + others + " 个");
                foreach (string r in rows) sb.AppendLine(r);
                if (others > 0)
                    sb.AppendLine("  → 已经有一个实例在跑时，再双击可能没有任何新窗口。先到任务管理器结束旧进程。");
            }
            catch (Exception ex)
            {
                sb.AppendLine("  进程枚举失败 : " + ex.Message);
            }
            sb.AppendLine();

            sb.AppendLine("【6】最近日志（最多 200 行）");
            try
            {
                if (File.Exists(_file))
                {
                    string[] lines = File.ReadAllLines(_file, Encoding.UTF8);
                    int from = Math.Max(0, lines.Length - 200);
                    for (int i = from; i < lines.Length; i++) sb.AppendLine("  " + lines[i]);
                }
                else sb.AppendLine("  (还没有日志文件：之前从未成功启动过，或程序目录一直不可写)");
            }
            catch (Exception ex) { sb.AppendLine("  读日志失败 : " + ex.Message); }
            sb.AppendLine();
            sb.AppendLine("报告结束。把本文件（diag-report.txt）整个发给作者。");

            string outPath = Path.Combine(_dir, "diag-report.txt");
            try
            {
                File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
            }
            catch
            {
                try
                {
                    outPath = Path.Combine(Path.GetTempPath(), "KGrdzz-diag-report.txt");
                    File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
                }
                catch { return 1; }
            }

            // 无窗口模式：控制台可能不存在，能写就写一行，方便 bat 直接显示路径
            try { Console.WriteLine(outPath); } catch { }
            return 0;
        }

        static string WebView2RegVersion()
        {
            string[] keys =
            {
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
            };
            foreach (string k in keys)
            {
                try
                {
                    using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(k))
                    {
                        if (rk == null) continue;
                        string pv = Str(rk, "pv");
                        if (!string.IsNullOrEmpty(pv) && pv != "0.0.0.0") return pv;
                    }
                }
                catch { }
            }
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"))
                {
                    if (rk != null)
                    {
                        string pv = Str(rk, "pv");
                        if (!string.IsNullOrEmpty(pv) && pv != "0.0.0.0") return pv;
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
