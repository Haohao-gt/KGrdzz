using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KGrdzz
{
    /// <summary>这份二进制的来源判定。</summary>
    internal enum BuildKind
    {
        /// <summary>integrity.json + integrity.sig 都验过：官方发布的那一份。</summary>
        Official,
        /// <summary>没有签名清单（开发构建 / 自行编译）：功能照常，界面挂“非官方构建”水印。</summary>
        Unsigned,
        /// <summary>有清单但验签或哈希对不上：文件被改过。</summary>
        Tampered
    }

    /// <summary>
    /// 防二改 / 防盗卖的三层校验，全部本地完成，不联网：
    ///   1. 签名清单：integrity.json 由发行私钥签名，宿主内置公钥验签，再逐个比对文件 SHA256
    ///   2. 反调试：调试器附加、常见逆向工具进程在跑，就不工作
    ///   3. 品牌水印：非官方构建强制在页面上挂水印，改前端删不掉（水印是从宿主动态注入的）
    /// 私钥只在发行机上，不进仓库。拿不到私钥就签不出“官方”状态，去掉清单又会掉成 Unsigned 带水印。
    /// </summary>
    internal static class Guard
    {
        const string ManifestFile = "integrity.json";
        const string SigFile = "integrity.sig";

        /// <summary>官方渠道信息：水印、日志、提示统一用这一份。</summary>
        public const string Channel = "官方免费版 · 群 982584509 · 作者 QQ 2937875788";

        // 进程名精确匹配（不含 .exe，小写）。只列逆向/调试/内存改写的代表工具，
        // 不碰系统的 procexp 之类的运维工具，避免误伤正常用户。
        static readonly string[] ToolNames =
        {
            "dnspy", "ilspycmd", "ilspy", "dotpeek", "justdecompile", "reflector",
            "x64dbg", "x32dbg", "ollydbg", "ida", "ida64", "ida32", "ida66", "ida77",
            "cheatengine", "cheatengine-x86_64", "scylla", "megadumper", "extremedumper",
            "hxd", "010editor", "frida-server", "frida-helper",
        };

        // 窗口标题包含这些字样（区分大小写，避免中文输入法误伤）
        static readonly string[] ToolTitles =
        {
            "dnSpy", "ILSpy", "x64dbg", "x32dbg", "OllyDbg", "IDA Pro", "IDA - ",
            "Cheat Engine", "Scylla", "MegaDumper", "Extreme Dumper", "010 Editor",
        };

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool IsDebuggerPresent();

        // ── 1. 签名清单 ────────────────────────────────────────────────

        /// <summary>检查 root 目录下这份发布包是不是官方的。</summary>
        public static BuildKind Inspect(string root, out string detail)
        {
            detail = "";
            string mf = Path.Combine(root, ManifestFile);
            string sf = Path.Combine(root, SigFile);
            if (!File.Exists(mf) || !File.Exists(sf))
            {
                detail = "未签名构建";
                return BuildKind.Unsigned;
            }

            byte[] manifest;
            byte[] sig;
            try
            {
                manifest = File.ReadAllBytes(mf);
                sig = Convert.FromBase64String(File.ReadAllText(sf).Trim());
            }
            catch (Exception ex)
            {
                detail = "清单读取失败：" + ex.Message;
                return BuildKind.Tampered;
            }

            if (!VerifySignature(manifest, sig))
            {
                detail = "签名校验失败（清单不是官方私钥签的）";
                return BuildKind.Tampered;
            }

            try
            {
                using (JsonDocument doc = JsonDocument.Parse(manifest))
                {
                    JsonElement files = doc.RootElement.GetProperty("files");
                    foreach (JsonProperty f in files.EnumerateObject())
                    {
                        string abs = Path.Combine(root, f.Name.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(abs))
                        {
                            detail = "缺少文件 " + f.Name;
                            return BuildKind.Tampered;
                        }
                        string h = Sha256(abs);
                        if (h == null || !string.Equals(h, f.Value.GetString(), StringComparison.OrdinalIgnoreCase))
                        {
                            detail = "文件被修改 " + f.Name;
                            return BuildKind.Tampered;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                detail = "清单解析失败：" + ex.Message;
                return BuildKind.Tampered;
            }

            detail = "官方签名已校验";
            return BuildKind.Official;
        }

        static bool VerifySignature(byte[] data, byte[] sig)
        {
            try
            {
                using (RSA rsa = LoadPublicKey())
                {
                    if (rsa == null) return false;
                    return rsa.VerifyData(data, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch (Exception ex)
            {
                GameMemory.Instance.Log("guard 验签异常：" + ex.Message);
                return false;
            }
        }

        static RSA LoadPublicKey()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream("KGrdzz.guard.pub.txt"))
            {
                if (s == null) return null;
                using (var r = new StreamReader(s, Encoding.ASCII))
                {
                    string modulus = r.ReadLine();
                    string exponent = r.ReadLine();
                    if (string.IsNullOrWhiteSpace(modulus) || string.IsNullOrWhiteSpace(exponent)) return null;
                    RSA rsa = RSA.Create();
                    rsa.ImportParameters(new RSAParameters
                    {
                        Modulus = Convert.FromBase64String(modulus.Trim()),
                        Exponent = Convert.FromBase64String(exponent.Trim()),
                    });
                    return rsa;
                }
            }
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

        // ── 2. 反调试 / 反逆向 ─────────────────────────────────────────

        /// <summary>有调试器或常见逆向工具在跑就返回 true，who 里是依据。</summary>
        public static bool ReverseToolPresent(out string who)
        {
            who = null;
            try
            {
                if (Debugger.IsAttached) { who = "调试器已附加"; return true; }
                if (IsDebuggerPresent()) { who = "调试器已附加（IsDebuggerPresent）"; return true; }
            }
            catch { }

            try
            {
                foreach (Process p in Process.GetProcesses())
                {
                    string name = null;
                    try { name = p.ProcessName.ToLowerInvariant(); } catch { continue; }
                    if (string.IsNullOrEmpty(name)) continue;
                    if (Array.IndexOf(ToolNames, name) >= 0)
                    {
                        who = "逆向工具进程 " + p.ProcessName;
                        return true;
                    }
                    string title = null;
                    try { title = p.MainWindowTitle; } catch { }
                    if (string.IsNullOrEmpty(title)) continue;
                    foreach (string t in ToolTitles)
                    {
                        if (title.IndexOf(t, StringComparison.Ordinal) >= 0)
                        {
                            who = "逆向工具窗口 " + p.ProcessName + " / " + title;
                            return true;
                        }
                    }
                }
            }
            catch { }
            return false;
        }

        // ── 3. 水印脚本 ────────────────────────────────────────────────

        /// <summary>
        /// 非官方构建的页面水印。从宿主注入，页面上没有对应 DOM，前端删不掉；
        /// pointer-events: none，不挡操作。
        /// </summary>
        public static string WatermarkScript()
        {
            return "(function(){try{"
                + "if(document.getElementById('wb-brand'))return;"
                + "var d=document.createElement('div');d.id='wb-brand';"
                + "d.textContent='" + Channel.Replace("'", "\\'") + " · 非官方构建';"
                + "d.style.cssText='position:fixed;right:8px;bottom:6px;z-index:2147483646;"
                + "font:11px/1.4 \"Microsoft YaHei\",sans-serif;color:rgba(255,120,90,.85);"
                + "background:rgba(20,10,8,.72);border:1px solid rgba(255,120,90,.35);"
                + "border-radius:6px;padding:3px 8px;pointer-events:none;letter-spacing:.2px';"
                + "document.body.appendChild(d);}catch(e){}})();";
        }
    }
}
