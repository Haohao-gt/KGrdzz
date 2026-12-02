using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace KGrdzz
{
    /// <summary>
    /// 启动探针。存在的唯一理由：有人双击 exe 之后进程直接以 0xC0000602 死掉，
    /// 而 logs\KGrdzz.log 一个字都没写出来 —— 因为 Host 的静态构造器（RootDir / Canvas）
    /// 先于 Main 执行，cctor 一抛异常就成了 TypeInitializationException，此时 Diag 根本没初始化。
    ///
    /// [ModuleInitializer] 跑在模块加载时，早于 Main、也早于任何类型的静态构造器，
    /// 所以哪怕后面全崩了，这里写下的痕迹也在。本类只依赖 BCL，
    /// 不引用 System.Drawing / WinForms / WebView2，避免自己成为新的崩溃点。
    /// </summary>
    internal static class BootProbe
    {
        const long MaxProbeBytes = 256 * 1024;

        internal static string ProbeFile
        {
            get
            {
                try { return Path.Combine(Path.GetTempPath(), "KGrdzz-boot.log"); }
                catch { return null; }
            }
        }

        static void Append(string text)
        {
            try
            {
                string f = ProbeFile;
                if (string.IsNullOrEmpty(f)) return;
                FileInfo fi = new FileInfo(f);
                if (fi.Exists && fi.Length > MaxProbeBytes)
                    File.WriteAllText(f, "--- 探针日志超过 256KB，已重置 ---" + Environment.NewLine, new UTF8Encoding(false));
                File.AppendAllText(f, text, new UTF8Encoding(false));
            }
            catch { }
        }

        [ModuleInitializer]
        internal static void Init()
        {
            string head = "=== KGrdzz 启动探针 "
                        + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " ===\r\n";
            StringBuilder sb = new StringBuilder(head);

            try { sb.Append("进程路径   : ").Append(Environment.ProcessPath).Append("\r\n"); } catch { }
            try { sb.Append("程序目录   : ").Append(AppDomain.CurrentDomain.BaseDirectory).Append("\r\n"); } catch { }
            try { sb.Append("工作目录   : ").Append(Environment.CurrentDirectory).Append("\r\n"); } catch { }
            try { sb.Append("命令行     : ").Append(Environment.CommandLine).Append("\r\n"); } catch { }
            try { sb.Append("运行时     : ").Append(RuntimeInformation.FrameworkDescription)
                     .Append(" / ").Append(Environment.Version).Append("\r\n"); } catch { }
            try { sb.Append("系统       : ").Append(Environment.OSVersion.VersionString)
                     .Append("  x64=").Append(Environment.Is64BitOperatingSystem)
                     .Append("  cores=").Append(Environment.ProcessorCount).Append("\r\n"); } catch { }
            try { sb.Append("用户       : ").Append(Environment.UserName)
                     .Append("  交互会话=").Append(Environment.UserInteractive).Append("\r\n"); } catch { }
            sb.Append("阶段       : 模块初始化器已执行，接下来进 Main\r\n");
            Append(sb.ToString());

            // 托管异常兜底：cctor 崩溃走的就是这条路，能把异常原文和调用栈抠出来。
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (s, e) =>
                {
                    StringBuilder t = new StringBuilder();
                    t.Append("\r\n!!! 未捕获的托管异常 ")
                     .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
                     .Append("  终止进程=").Append(e.IsTerminating).Append("\r\n");
                    try
                    {
                        Exception ex = e.ExceptionObject as Exception;
                        t.Append(ex == null ? Convert.ToString(e.ExceptionObject) : ex.ToString())
                         .Append("\r\n");
                    }
                    catch { t.Append("(异常对象无法 ToString)\r\n"); }
                    Append(t.ToString());
                };
            }
            catch { }

            // 进程退出时补一行，用来区分"正常退出"和"被外部干掉"。
            try
            {
                AppDomain.CurrentDomain.ProcessExit += (s, e) =>
                {
                    Append("阶段       : 进程正常退出，exit code=" + Environment.ExitCode
                         + "  " + DateTime.Now.ToString("HH:mm:ss.fff") + "\r\n\r\n");
                };
            }
            catch { }
        }

        /// <summary>Main 已经开始跑了 —— 把这一笔补在探针里，用来把崩溃点夹在中间。</summary>
        internal static void ReachedMain(string[] args)
        {
            Append("阶段       : Main 已进入，args="
                 + (args == null || args.Length == 0 ? "(空)" : string.Join(" ", args))
                 + "\r\n");
        }
    }
}
