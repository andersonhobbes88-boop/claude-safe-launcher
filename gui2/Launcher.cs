// Claude 安全启动器 — 把 Windows/macOS 网络临时切到住宅 IP 后启动 Claude Desktop
// Copyright (C) 2026 Claude Safe Launcher contributors
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Runtime.CompilerServices;
using Microsoft.Web.WebView2.WinForms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("Claude 安全启动器")]
[assembly: System.Reflection.AssemblyDescription("把 Windows 网络临时切到住宅 IP，用来跑 Claude Desktop")]
[assembly: System.Reflection.AssemblyProduct("Claude 安全启动器")]
[assembly: System.Reflection.AssemblyCompany("")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("1.0.0")]

namespace ClaudeLauncher
{
    static class Program
    {
        static readonly string BS = ((char)92).ToString();
        internal const string VERSION = "1.0.0";
        internal const int PORT = 38191;
        internal static int ActivePort = PORT;   // 实际监听端口（端口冲突时会变）
        internal const string AppName = "Claude 安全启动器";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string AppRegName = "ClaudeResidentialChannel";

        static string BaseDir, ScriptsDir, WebDir, EdgePath, ClaudePath, ClaudeSource;
        static readonly List<string> LogBuf = new List<string>();
        static readonly object LogLock = new object();
        static string lastIp = "", lastTun = "";
        static NotifyIcon tray;
        static Mutex singleMutex;
        static UiForm form;
        internal const int WM_SHOWFORM = 0x0400 + 101;   // 自定义：让已有实例弹出窗口
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindowW(string cls, string title);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);   // 必须静态持有，否则被 GC 回收后锁就没了

        // ── 窗口位置记忆：Edge 的 --app 窗口自己记不住，只能我们记 ──
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct WINRECT { public int Left, Top, Right, Bottom; }
        delegate bool EnumWinProc(IntPtr hWnd, IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(EnumWinProc cb, IntPtr p);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder sb, int max);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out WINRECT r);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hAfter, int x, int y, int cx, int cy, uint flags);
        const uint SWP_SHOWWINDOW = 0x0040;
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        static bool running = true;

        // ═════════════ 内嵌资源解压 ═════════════
        // 全部前端 + 文档 + 后端脚本都编译进 exe，运行时解压到 LocalAppData，
        // 这样分发只需要一个 exe（脚本内容变了随 exe 一起更新）
        static void ExtractAll()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClaudeSafeLauncher");
            string web = Path.Combine(root, "web");
            string docs = Path.Combine(web, "docs");
            string scripts = Path.Combine(root, "scripts");
            try
            {
                Directory.CreateDirectory(docs);
                Directory.CreateDirectory(scripts);

                Save("web_index.html", Path.Combine(web, "index.html"));
                Save("web_app.css", Path.Combine(web, "app.css"));
                Save("web_app.js", Path.Combine(web, "app.js"));
                Save("web_favicon.ico", Path.Combine(web, "favicon.ico"));
                Save("web_favicon.png", Path.Combine(web, "favicon.png"));
                Save("doc_install.md", Path.Combine(docs, "install.md"));
                Save("doc_usage.md", Path.Combine(docs, "usage.md"));
                Save("doc_win.md", Path.Combine(docs, "win-config.md"));
                Save("doc_mac.md", Path.Combine(docs, "mac-config.md"));
                Save("doc_ai.md", Path.Combine(docs, "ai-prompt.md"));
                Save("script_switch.ps1", Path.Combine(scripts, "switch-tun.ps1"));
                Save("script_recover.ps1", Path.Combine(scripts, "recover-network.ps1"));
                Save("script_provision.py", Path.Combine(scripts, "provision.py"));
                Save("script_setrules.py", Path.Combine(scripts, "set-rules.py"));
                Save("script_mergeverify.py", Path.Combine(scripts, "merge-verify.py"));
                Save("app_ico.ico", Path.Combine(root, "app.ico"));

                WebDir = web;
                ScriptsDir = scripts;
            }
            catch (Exception ex)
            {
                // 解压失败就退回 exe 同级目录（兼容旧布局）
                WebDir = Path.Combine(BaseDir, "web");
                ScriptsDir = BaseDir;
                Log("解压内置文件失败，改用同级目录: " + ex.Message);
            }
        }

        static void Save(string resName, string path)
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(resName))
                {
                    if (s == null) { Log("缺少内置资源: " + resName); return; }
                    using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
                        s.CopyTo(fs);
                }
            }
            catch (Exception ex)
            {
                // DLL 正被本进程/另一个实例使用 → 说明已经解压过，用现有的即可，不算错误
                if (File.Exists(path) && ex.Message.IndexOf("正由另一进程使用", StringComparison.Ordinal) >= 0)
                    Log("跳过 " + Path.GetFileName(path) + "（已被占用，沿用现有文件）");
                else
                    Log("写入失败 " + Path.GetFileName(path) + ": " + ex.Message);
            }
        }

        internal static void Log(string msg)
        {
            lock (LogLock)
            {
                LogBuf.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
                if (LogBuf.Count > 400) LogBuf.RemoveRange(0, LogBuf.Count - 400);
            }
            WriteLogFile(msg);
        }

        // ═════════════ 日志持久化 ═════════════
        // 按天一个文件；单文件超 4MB 轮转成 .1；启动时清理 7 天前的
        static readonly object LogFileLock = new object();
        const int LOG_MAX_BYTES = 4 * 1024 * 1024;
        const int LOG_KEEP_DAYS = 7;

        internal static string LogDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClaudeSafeLauncher", "logs");
        }

        // 当前要写的文件（按日期）
        internal static string LogFilePath()
        {
            return Path.Combine(LogDir(), "launcher-" + DateTime.Now.ToString("yyyy-MM-dd") + ".log");
        }

        static void WriteLogFile(string msg)
        {
            try
            {
                lock (LogFileLock)
                {
                    Directory.CreateDirectory(LogDir());
                    string f = LogFilePath();

                    // 超过上限就轮转（保留一份上一次的）
                    try
                    {
                        var fi = new FileInfo(f);
                        if (fi.Exists && fi.Length > LOG_MAX_BYTES)
                        {
                            string bak = f + ".1";
                            if (File.Exists(bak)) File.Delete(bak);
                            File.Move(f, bak);
                        }
                    }
                    catch { }

                    // 每条立即追加（日志量小，不用常驻句柄，也不会锁住文件）
                    File.AppendAllText(f,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + msg + Environment.NewLine,
                        new UTF8Encoding(false));
                }
            }
            catch { /* 日志写不进去绝不能影响主流程 */ }
        }

        // 启动时清理过期日志
        static void CleanOldLogs()
        {
            try
            {
                string dir = LogDir();
                if (!Directory.Exists(dir)) return;
                DateTime limit = DateTime.Now.AddDays(-LOG_KEEP_DAYS);
                int removed = 0;
                foreach (string f in Directory.GetFiles(dir, "*.log*"))
                {
                    try
                    {
                        if (File.GetLastWriteTime(f) < limit) { File.Delete(f); removed++; }
                    }
                    catch { }
                }
                if (removed > 0) Log("已清理 " + removed + " 个超过 " + LOG_KEEP_DAYS + " 天的日志文件");
            }
            catch { }
        }

        [STAThread]
        static void Main(string[] args)
        {
            // WebView2 的托管 DLL 内嵌在 exe 里，运行时从资源加载（保持单文件分发）
            AppDomain.CurrentDomain.AssemblyResolve += ResolveWv2;
            BaseDir = Path.GetDirectoryName(Application.ExecutablePath);
            ExtractAll();
            PrepareWv2Loader();
            StartApp(args);
        }

        // 解析内嵌的 WebView2 托管 DLL
        static Assembly ResolveWv2(object sender, ResolveEventArgs e)
        {
            string name = new AssemblyName(e.Name).Name;
            string res = null;
            if (name == "Microsoft.Web.WebView2.Core") res = "wv2core.dll";
            else if (name == "Microsoft.Web.WebView2.WinForms") res = "wv2winforms.dll";
            if (res == null) return null;
            try
            {
                using (Stream st = typeof(Program).Assembly.GetManifestResourceStream(res))
                {
                    if (st == null) return null;
                    var buf = new byte[st.Length];
                    st.Read(buf, 0, buf.Length);
                    return Assembly.Load(buf);
                }
            }
            catch (Exception ex) { Log("加载 " + name + " 失败: " + ex.Message); return null; }
        }

        // 原生 loader 必须在磁盘上，解压到 LocalAppData 再指给系统
        static void PrepareWv2Loader()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ClaudeSafeLauncher", "wv2");
                Directory.CreateDirectory(dir);
                string loader = Path.Combine(dir, "WebView2Loader.dll");
                Save("wv2loader.dll", loader);
                SetDllDirectory(dir);
                // 同时把 exe 目录也加进去（兜底）
                SetDllDirectory(dir);
            }
            catch (Exception ex) { Log("准备 WebView2 loader 失败: " + ex.Message); }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool SetDllDirectory(string lpPathName);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void StartApp(string[] args)
        {

            CleanOldLogs();
            Log("═══ 启动 v" + VERSION + " · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ═══");
            Log("日志文件: " + LogFilePath());

            ResolvePython(false);
            ResolveClash(false);
            RefreshClaudePath();

            bool noOpen = Array.IndexOf(args, "--no-open") >= 0;
            bool startHidden = Array.IndexOf(args, "--tray") >= 0;

            // 单实例：已经有一个在跑就直接开窗口，不起第二个服务
            bool isFirst;
            singleMutex = new Mutex(true, "ClaudeSafeLauncher_SingleInstance", out isFirst);
            if (!isFirst)
            {
                // 已经有一个在跑：把它的窗口叫到前台，本进程直接退出（不允许多开）
                IntPtr h = FindAppWindow();
                if (h != IntPtr.Zero) { ShowWindow(h, 9); SetForegroundWindow(h); }
                else
                {
                    // 窗口被关到托盘了：通过 WM_SHOWFORM 让已有实例把窗口弹出来
                    IntPtr wp = FindWindowW(null, AppName);
                    if (wp != IntPtr.Zero) PostMessage(wp, WM_SHOWFORM, IntPtr.Zero, IntPtr.Zero);
                }
                return;
            }

            Log("启动服务，端口 " + PORT);
            var serverTask = Task.Run(() => Serve());

            MakeTray();
            Task.Run(() => PollStatusLoop());

            // WebView2 原生窗口：任务栏图标走 exe 的多尺寸 ICO，清晰不糊
            form = new UiForm();
            Application.Run(form);
            Program.Log("[窗口] Application.Run 返回 —— 进程即将退出");
            running = false;
            try { tray.Visible = false; tray.Dispose(); } catch { }
        }

        // 这个矩形在任意一块屏幕上是否还看得到（多显示器、负坐标都要正确处理）
        internal static bool RectVisibleOnAnyScreen(Rectangle r)
        {
            try
            {
                foreach (Screen sc in Screen.AllScreens)
                {
                    Rectangle wa = sc.WorkingArea;
                    Rectangle inter = Rectangle.Intersect(r, wa);
                    // 露出一块足够大的区域才算"看得见"（防止只露 1px 在屏幕边缘）
                    if (inter.Width >= 140 && inter.Height >= 90) return true;
                }
            }
            catch { }
            return false;
        }

        internal static string WinStatePath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClaudeSafeLauncher", "window.json");
        }

        // 上次的窗口位置/大小（读不到就用默认值）
        internal static int[] LoadWinRect()
        {
            try
            {
                string p = WinStatePath();
                if (!File.Exists(p)) return new int[] { 0, 0, 1040, 780 };
                var js = new JavaScriptSerializer();
                var d = js.Deserialize<Dictionary<string, object>>(File.ReadAllText(p));
                if (d == null) return new int[] { 0, 0, 1040, 780 };
                int w = Convert.ToInt32(d["w"]), h = Convert.ToInt32(d["h"]);
                int x = Convert.ToInt32(d["x"]), y = Convert.ToInt32(d["y"]);
                if (w < 600 || h < 400) return new int[] { 0, 0, 1040, 780 };
                // 只要在「任意一块」屏幕上还能看见，就保留原位置（多显示器支持）
                if (!RectVisibleOnAnyScreen(new Rectangle(x, y, w, h)))
                {
                    // 完全看不见（拔了副屏 / 换了分辨率）→ 挪回主屏居中
                    Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                    w = Math.Min(w, wa.Width - 100);
                    h = Math.Min(h, wa.Height - 100);
                    x = wa.Left + (wa.Width - w) / 2;
                    y = wa.Top + (wa.Height - h) / 2;
                }
                return new int[] { x, y, w, h };
            }
            catch { return new int[] { 0, 0, 1040, 780 }; }
        }

        // 用 Win32 读窗口真实矩形再保存（Form.Left/Top 在外部 SetWindowPos 后可能不刷新）
        internal static void SaveWinRectFromWindow(IntPtr hwnd, int fbX, int fbY, int fbW, int fbH)
        {
            try
            {
                WINRECT r;
                if (GetWindowRect(hwnd, out r) && (r.Right - r.Left) > 200)
                {
                    SaveWinRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                    return;
                }
            }
            catch { }
            SaveWinRect(fbX, fbY, fbW, fbH);
        }

        internal static void SaveWinRect(int x, int y, int w, int h)
        {
            try
            {
                if (w < 600 || h < 400) return;
                var js = new JavaScriptSerializer();
                File.WriteAllText(WinStatePath(),
                    js.Serialize(new Dictionary<string, object> {
                        { "x", x }, { "y", y }, { "w", w }, { "h", h } }), Encoding.UTF8);
            }
            catch { }
        }

        // 找到界面对应的 Edge 窗口（按标题）
        static IntPtr FindAppWindow()
        {
            IntPtr found = IntPtr.Zero;
            try
            {
                EnumWindows(delegate (IntPtr hwnd, IntPtr lp)
                {
                    if (!IsWindowVisible(hwnd)) return true;
                    var sb = new StringBuilder(256);
                    GetWindowTextW(hwnd, sb, 256);
                    if (sb.ToString() == AppName)
                    {
                        var r = new WINRECT();
                        if (GetWindowRect(hwnd, out r) && (r.Right - r.Left) > 300)
                        { found = hwnd; return false; }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
            return found;
        }

        static void ShowForm()
        {
            try
            {
                if (form == null) return;
                if (!form.Visible) form.Show();
                if (form.WindowState == FormWindowState.Minimized)
                    form.WindowState = FormWindowState.Normal;
                form.ShowInTaskbar = true;
                form.Activate();
                form.BringToFront();
            }
            catch (Exception ex) { Log("显示窗口失败: " + ex.Message); }
        }

        // ═════════════ 托盘 ═════════════
        static void MakeTray()
        {
            tray = new NotifyIcon();
            try
            {
                string ico = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ClaudeSafeLauncher", "app.ico");
                tray.Icon = File.Exists(ico) ? new Icon(ico) : SystemIcons.Application;
            }
            catch { tray.Icon = SystemIcons.Application; }
            tray.Text = AppName;
            tray.Visible = true;
            tray.DoubleClick += delegate { ShowForm(); };

            var menu = new ContextMenuStrip();
            var miOpen = new ToolStripMenuItem("打开界面");
            miOpen.Click += delegate { ShowForm(); };
            menu.Items.Add(miOpen);

            var miAuto = new ToolStripMenuItem("开机自启（后台运行）");
            miAuto.Checked = IsAutoStart();
            miAuto.Click += delegate
            {
                bool on = !IsAutoStart();
                SetAutoStart(on);
                miAuto.Checked = on;
                Log(on ? "已开启开机自启" : "已关闭开机自启");
            };
            menu.Items.Add(miAuto);

            menu.Items.Add(new ToolStripSeparator());
            var miExit = new ToolStripMenuItem("退出");
            miExit.Click += delegate
            {
                try
                {
                    if (Process.GetProcessesByName("Claude").Length > 0)
                        if (MessageBox.Show("Claude 还在运行。\n\n退出不会动 Claude，也不会改网络 ——\n网络继续停在住宅出口。\n\n确定退出？",
                            "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                catch { }
                Application.Exit();
            };
            menu.Items.Add(miExit);
            tray.ContextMenuStrip = menu;
        }

        static bool IsAutoStart()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(AppRegName) != null;
            }
            catch { return false; }
        }

        static void SetAutoStart(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k == null) return;
                    if (on) k.SetValue(AppRegName, "\"" + Application.ExecutablePath + "\" --tray --no-open");
                    else k.DeleteValue(AppRegName, false);
                }
            }
            catch { }
        }

        // ═════════════ 状态轮询 ═════════════
        static void PollStatusLoop()
        {
            while (running)
            {
                try
                {
                    lastTun = (ReadTunConfigured() && ClashRunning() && PortOpen(7897) && TunAdapterUp())
                        ? "true" : "false";
                    string ip = CurlIp();
                    if (ip.Length > 0) lastIp = ip;
                    CheckClaudeStateChange();
                }
                catch { }
                Thread.Sleep(6000);
            }
        }

        // ═════════════ 实际运行状态探测 ═════════════
        // 只读 verge.yaml 是错的：Clash 进程挂了配置还是 true，界面会骗人。
        // 必须同时确认：配置要开 + 界面进程在 + 内核进程在 + 端口监听 + TUN 网卡 Up

        static bool TunAdapterUp()
        {
            try
            {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in
                         System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                        continue;
                    string d = (ni.Description ?? "") + " " + (ni.Name ?? "");
                    if (d.IndexOf("TUN", StringComparison.OrdinalIgnoreCase) >= 0
                        || d.IndexOf("Mihomo", StringComparison.OrdinalIgnoreCase) >= 0
                        || d.IndexOf("WinTun", StringComparison.OrdinalIgnoreCase) >= 0
                        || d.IndexOf("Wintun", StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }
            catch { }
            return false;
        }

        // 有没有公网 IPv6（有 = Clash 挂掉时会走 IPv6 直连，暴露真实地址）
        static bool HasPublicIPv6()
        {
            try
            {
                foreach (System.Net.NetworkInformation.NetworkInterface ni in
                         System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up)
                        continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        var a = ua.Address;
                        if (a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
                            continue;
                        if (System.Net.IPAddress.IsLoopback(a)) continue;
                        if (a.IsIPv6LinkLocal) continue;
                        if (a.IsIPv6SiteLocal) continue;
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        static bool ClashRunning()
        {
            try
            {
                return Process.GetProcessesByName("clash-verge").Length > 0
                    || Process.GetProcessesByName("verge-mihomo").Length > 0;
            }
            catch { return false; }
        }

        // 配置里写的值（只作参考，不用于界面显示）
        static bool ReadTunConfigured()
        {
            try
            {
                string p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"io.github.clash-verge-rev.clash-verge-rev\verge.yaml");
                foreach (string line in File.ReadAllLines(p))
                    if (line.StartsWith("enable_tun_mode:"))
                        return line.Contains("true");
            }
            catch { }
            return false;
        }

        static string ReadTunMode()
        {
            try
            {
                string p = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"io.github.clash-verge-rev.clash-verge-rev\verge.yaml");
                foreach (string line in File.ReadAllLines(p))
                    if (line.StartsWith("enable_tun_mode:"))
                        return line.Substring(line.IndexOf(':') + 1).Trim();
            }
            catch { }
            return "?";
        }

        static string CurlIp()
        {
            string o = RunExe(Path.Combine(Environment.SystemDirectory, "curl.exe"),
                "-s --max-time 15 https://www.cloudflare.com/cdn-cgi/trace", 20);
            foreach (string line in (o ?? "").Split('\n'))
                if (line.StartsWith("ip=")) return line.Substring(3).Trim();
            return "";
        }

        // ═════════════ 进程执行 ═════════════
        static string RunExe(string exe, string args, int timeoutSec)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    var sb = new StringBuilder();
                    var t = Task.Run(() => { sb.Append(p.StandardOutput.ReadToEnd()); });
                    string err = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(timeoutSec * 1000)) { try { p.Kill(); } catch { } return ""; }
                    t.Wait(1500);
                    if (!string.IsNullOrWhiteSpace(err)) Log(err.Trim());
                    return sb.ToString();
                }
            }
            catch (Exception ex) { Log("执行失败 " + Path.GetFileName(exe) + ": " + ex.Message); return ""; }
        }

        static string RunPs(string script, int timeoutSec)
        {
            return RunExe("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File \"" + Path.Combine(ScriptsDir, script) + "\" -Force", timeoutSec);
        }

        static string RunPy(string args, int timeoutSec)
        {
            string py = PythonPath;
            if (string.IsNullOrEmpty(py)) py = ResolvePython(false);
            if (string.IsNullOrEmpty(py))
                return "{\"error\":\"未找到 Python\"}";
            return RunExe(py, "-X utf8 \"" + Path.Combine(ScriptsDir, "provision.py") + "\" " + args, timeoutSec);
        }

        // ═════════════ HTTP 服务 ═════════════
        static void Serve()
        {
            var listener = new HttpListener();
            listener.Prefixes.Add("http://127.0.0.1:" + PORT + "/");
            try { listener.Start(); }
            catch (Exception ex)
            {
                Log("端口 " + PORT + " 被占用: " + ex.Message);
                // 换个端口继续，否则界面会白屏，用户完全不知道发生了什么
                bool bound = false;
                for (int p2 = PORT + 1; p2 <= PORT + 9; p2++)
                {
                    try
                    {
                        var l2 = new HttpListener();
                        l2.Prefixes.Add("http://127.0.0.1:" + p2 + "/");
                        l2.Start();
                        listener = l2;
                        ActivePort = p2;
                        bound = true;
                        Log("已改用端口 " + p2);
                        break;
                    }
                    catch { }
                }
                if (!bound)
                {
                    Log("38191~38200 全部被占用，界面无法启动。请关掉占用这些端口的程序。");
                    return;
                }
            }

            while (running)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(delegate { Handle(ctx); });
            }
        }

        static void Handle(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url.AbsolutePath;
            try
            {
                if (path == "/api/status") { Status(ctx); return; }
                if (path == "/api/log") { Json(ctx, new Dictionary<string, object> { { "log", SnapshotLog() }, { "file", LogFilePath() }, { "dir", LogDir() } }); return; }
                if (path == "/api/log/note") { LogNote(ctx); return; }
                if (path == "/api/log/open") { OpenLogDir(ctx); return; }
                if (path == "/api/log/clear") { ClearLogFile(ctx); return; }

                if (path == "/api/import") { Import(ctx); return; }
                if (path == "/api/provision") { Provision(ctx); return; }
                if (path == "/api/test-resi") { TestResi(ctx); return; }
                if (path == "/api/switch") { Switch(ctx); return; }
                if (path == "/api/recover") { Recover(ctx); return; }
                if (path == "/api/claude/start") { StartClaude(ctx); return; }
                if (path == "/api/claude/stop") { StopClaude(ctx); return; }
                if (path == "/api/claude/alive") { Json(ctx, new Dictionary<string, object> { { "alive", ClaudeAlive() } }); return; }
                if (path == "/api/diag") { Diag(ctx); return; }
                if (path == "/api/env") { EnvCheck(ctx); return; }
                if (path == "/api/env/rescan") { EnvRescan(ctx); return; }
                if (path == "/api/env/pick") { EnvPick(ctx); return; }
                if (path == "/api/claude/find") { ClaudeFind(ctx); return; }
                if (path == "/api/claude/pick") { ClaudePick(ctx); return; }
                if (path == "/api/dpi") { Json(ctx, new Dictionary<string, object> { { "ok", true } }); return; }

                // 静态文件
                string file = path == "/" ? "index.html" : path.TrimStart('/').Replace('/', '\\');
                string full = Path.Combine(WebDir, file);
                if (File.Exists(full)) { Bytes(ctx, File.ReadAllBytes(full), Mime(full)); return; }

                ctx.Response.StatusCode = 404;
                Bytes(ctx, Encoding.UTF8.GetBytes("not found"), "text/plain");
            }
            catch (Exception ex)
            {
                Log("请求异常 " + path + ": " + ex.Message);
                try { Json(ctx, new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } }); } catch { }
            }
        }

        static string Mime(string f)
        {
            string e = Path.GetExtension(f).ToLowerInvariant();
            if (e == ".html") return "text/html; charset=utf-8";
            if (e == ".css") return "text/css; charset=utf-8";
            if (e == ".js") return "application/javascript; charset=utf-8";
            if (e == ".ico") return "image/x-icon";
            if (e == ".png") return "image/png";
            if (e == ".md") return "text/markdown; charset=utf-8";
            return "application/octet-stream";
        }

        static void Bytes(HttpListenerContext ctx, byte[] data, string mime)
        {
            ctx.Response.ContentType = mime;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = data.Length;
            ctx.Response.OutputStream.Write(data, 0, data.Length);
            ctx.Response.Close();
        }

        static void Json(HttpListenerContext ctx, object obj)
        {
            var js = new JavaScriptSerializer();
            Bytes(ctx, Encoding.UTF8.GetBytes(js.Serialize(obj)), "application/json; charset=utf-8");
        }

        static Dictionary<string, object> Body(HttpListenerContext ctx)
        {
            try
            {
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                {
                    var js = new JavaScriptSerializer();
                    var d = js.Deserialize<Dictionary<string, object>>(sr.ReadToEnd());
                    return d ?? new Dictionary<string, object>();
                }
            }
            catch { return new Dictionary<string, object>(); }
        }

        static string Get(Dictionary<string, object> d, string k, string def = "")
        {
            return d.ContainsKey(k) && d[k] != null ? Convert.ToString(d[k]) : def;
        }

        static string SnapshotLog()
        {
            lock (LogLock) return string.Join("\n", LogBuf.ToArray());
        }

        // ═════════════ 各 API ═════════════
        static void Status(HttpListenerContext ctx)
        {
            string conf = RunPy("check", 40).Trim();
            // 从配置里取住宅 IP，用于"是否在住宅出口"的判断
            try
            {
                var cd = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(conf);
                object ro;
                if (cd != null && cd.TryGetValue("residential", out ro) && ro is Dictionary<string, object>)
                {
                    object sv;
                    if (((Dictionary<string, object>)ro).TryGetValue("server", out sv) && sv != null)
                        ResiIp = Convert.ToString(sv);
                }
            }
            catch { }
            // 实际是否在 TUN 全局：配置要开 + 进程在 + 端口通 + 网卡 Up
            bool cfgTun = ReadTunConfigured();
            bool clashOn = ClashRunning();
            bool portOk = PortOpen(7897);
            bool tunUp = TunAdapterUp();
            bool tunEffective = cfgTun && clashOn && portOk && tunUp;

            Json(ctx, new Dictionary<string, object>
            {
                { "ok", true },
                { "version", VERSION },
                { "tun", tunEffective ? "true" : "false" },
                { "tunConfigured", cfgTun ? "true" : "false" },
                { "clashRunning", clashOn },
                { "portOk", portOk },
                { "tunUp", tunUp },
                { "ipFamily", (lastIp ?? "").Contains(":") ? "ipv6" : "ipv4" },
                { "hasPublicIPv6", HasPublicIPv6() },
                { "ip", lastIp },
                { "profile", conf },
                { "claudeAlive", ClaudeAlive() },
                { "claudeFound", !string.IsNullOrEmpty(ClaudePath) },
                { "claudePath", ClaudePath ?? "" },
                { "claudeSource", ClaudeSource ?? "" },
                { "autostart", IsAutoStart() },
                { "pythonOk", !string.IsNullOrEmpty(PythonPath) || ResolvePython(false).Length > 0 },
                { "pythonPath", PythonPath ?? "" }
            });
        }


        // ═════════════ 自动重启 Clash Verge ═════════════
        // 改完配置后 Clash 不会自己重读，必须重启进程。
        // 以前要靠用户去界面点「重启内核」，现在直接杀掉再拉起来。
        static bool PortOpen(int port)
        {
            try
            {
                using (var c = new System.Net.Sockets.TcpClient())
                {
                    var t = c.ConnectAsync("127.0.0.1", port);
                    return t.Wait(1500) && c.Connected;
                }
            }
            catch { return false; }
        }

        static void RestartClash(string reason)
        {
            try
            {
                Log("重启 Clash Verge（" + reason + "）...");

                foreach (string name in new string[] { "clash-verge", "verge-mihomo", "Clash Verge" })
                {
                    foreach (Process pr in Process.GetProcessesByName(name))
                    {
                        try { pr.Kill(); } catch { }
                        finally { try { pr.Dispose(); } catch { } }
                    }
                }

                // 等进程真正退掉，否则新实例会被单实例锁挡住
                for (int i = 0; i < 10; i++)
                {
                    Thread.Sleep(600);
                    bool alive = Process.GetProcessesByName("clash-verge").Length > 0
                              || Process.GetProcessesByName("verge-mihomo").Length > 0;
                    if (!alive) break;
                }

                string exe = ClashPath;
                if (string.IsNullOrEmpty(exe)) exe = ResolveClash(false);
                if (string.IsNullOrEmpty(exe))
                {
                    Log("重启失败：找不到 clash-verge.exe");
                    return;
                }

                Process.Start(exe);
                Log("已重新启动 Clash Verge，等待内核就绪 ...");

                // 等混合端口起来
                for (int i = 1; i <= 25; i++)
                {
                    Thread.Sleep(1200);
                    if (PortOpen(7897)) { Log("Clash 已就绪（端口 7897，" + i + " 次探测）"); return; }
                }
                Log("警告：等了 30 秒端口 7897 还没起来，请检查 Clash Verge 是否正常");
            }
            catch (Exception ex) { Log("重启 Clash 异常: " + ex.Message); }
        }


        // ═════════════ 一键通信自检 ═════════════
        // 把「网络是否真的通、走的是哪条出口」拆成 8 项，每项都写进日志
        static void Diag(HttpListenerContext ctx)
        {
            var items = new List<object>();
            Log("═══════ 通信自检 开始 ═══════");

            Action<string, bool, string, string> add = delegate (string name, bool ok, string detail, string extra)
            {
                items.Add(new Dictionary<string, object> {
                    { "name", name }, { "ok", ok }, { "detail", detail }, { "extra", extra ?? "" } });
                Log(string.Format("  [{0}] {1}：{2}{3}",
                    ok ? "OK" : "!!", name, detail,
                    string.IsNullOrEmpty(extra) ? "" : "  →  " + extra));
            };

            // 1 Clash Verge 进程
            bool cv = Process.GetProcessesByName("clash-verge").Length > 0;
            bool mh = Process.GetProcessesByName("verge-mihomo").Length > 0;
            add("Clash 界面进程", cv, cv ? "运行中" : "未运行", "");
            add("Clash 内核进程", mh, mh ? "运行中" : "未运行", "");

            // 2 混合端口
            bool p7897 = PortOpen(7897);
            add("混合端口 7897", p7897, p7897 ? "监听中" : "未监听", p7897 ? "" : "Clash 没起来或端口被改");

            // 3 TUN 网卡
            string tunName = "";
            try
            {
                string o = RunExe("powershell.exe",
                    "-NoProfile -Command \"(Get-NetAdapter | Where-Object { $_.InterfaceDescription -match 'TUN|Mihomo|WinTun|Wintun' -and $_.Status -eq 'Up' } | Select-Object -First 1 -ExpandProperty Name)\"", 20);
                tunName = (o ?? "").Trim();
            }
            catch { }
            add("TUN 虚拟网卡", tunName.Length > 0, tunName.Length > 0 ? "已建立（" + tunName + "）" : "未建立", tunName.Length > 0 ? "" : "全局模式需要 TUN；日常模式不需要");

            // 4 系统代理设置
            bool sysProxy = false; string proxyAddr = "";
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings"))
                {
                    if (k != null)
                    {
                        object en = k.GetValue("ProxyEnable");
                        sysProxy = en != null && Convert.ToInt32(en) == 1;
                        proxyAddr = (k.GetValue("ProxyServer") as string) ?? "";
                    }
                }
            }
            catch { }
            add("系统代理", sysProxy, sysProxy ? "已开启" : "已关闭",
                sysProxy ? proxyAddr : "日常模式依赖系统代理");

            // 5 直连出口
            string direct = CurlIpDirect();
            add("直连出口 IP", direct.Length > 0, direct.Length > 0 ? direct : "(取不到)", "");

            // 6 经 Clash 的出口
            string viaProxy = "";
            if (p7897)
            {
                string o = RunExe(Path.Combine(Environment.SystemDirectory, "curl.exe"),
                    "-x http://127.0.0.1:7897 -s --max-time 20 https://www.cloudflare.com/cdn-cgi/trace", 30);
                foreach (string line in (o ?? "").Split('\n'))
                    if (line.StartsWith("ip=")) viaProxy = line.Substring(3).Trim();
            }
            add("经 Clash 出口 IP", viaProxy.Length > 0, viaProxy.Length > 0 ? viaProxy : "(不通)", viaProxy.Length > 0 ? "" : "代理通道没通");

            // 7 claude.ai 可达性（经代理）
            bool claudeOk = false; int claudeCode = 0;
            if (p7897)
            {
                string o = RunExe(Path.Combine(Environment.SystemDirectory, "curl.exe"),
                    "-x http://127.0.0.1:7897 -s -o NUL -w \"%{http_code}\" --max-time 25 https://claude.ai/", 35);
                int.TryParse((o ?? "").Trim(), out claudeCode);
                claudeOk = claudeCode > 0 && claudeCode < 500;
            }
            add("claude.ai 可达", claudeOk,
                claudeOk ? ("HTTP " + claudeCode) : (claudeCode > 0 ? ("HTTP " + claudeCode) : "无响应"),
                claudeOk ? "" : "经代理打不开 claude.ai");

            // 8 住宅节点出口对比
            bool isResi = ResiIp.Length > 0 && viaProxy == ResiIp;
            add("出口是否住宅 IP", isResi,
                viaProxy.Length > 0
                    ? (isResi ? "是（" + viaProxy + "）" : "否（" + viaProxy + "）")
                    : "未知",
                isResi ? "" : (ResiIp.Length == 0 ? "还没配置住宅节点" : "全局模式应显示住宅 IP；日常模式显示机场 IP 属正常"));

            Log("═══════ 通信自检 结束 ═══════");
            Json(ctx, new Dictionary<string, object> { { "ok", true }, { "items", items } });
        }

        // 直连取 IP（不走代理）
        static string CurlIpDirect()
        {
            try
            {
                string o = RunExe(Path.Combine(Environment.SystemDirectory, "curl.exe"),
                    "-s --noproxy * --max-time 12 https://www.cloudflare.com/cdn-cgi/trace", 20);
                foreach (string line in (o ?? "").Split(new char[] { (char)10 }))
                    if (line.StartsWith("ip=")) return line.Substring(3).Trim();
                return "";
            }
            catch { return ""; }
        }


        // 前端在关键决策点补记日志（例如"检测到 Claude 退出，开始恢复"）
        static void LogNote(HttpListenerContext ctx)
        {
            Dictionary<string, object> b = Body(ctx);
            string msg = Get(b, "msg");
            if (msg.Length > 0) Log("[UI] " + msg);
            Json(ctx, new Dictionary<string, object> { { "ok", true } });
        }


        // Python 输出是 {"ok": false, "error": "..."}，直接塞给前端会显示成一串 JSON
        static string PyError(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            try
            {
                var js = new JavaScriptSerializer();
                var d = js.Deserialize<Dictionary<string, object>>(raw);
                if (d != null && d.ContainsKey("error"))
                {
                    string e = Convert.ToString(d["error"]);
                    if (!string.IsNullOrEmpty(e)) return e;
                }
            }
            catch { }
            return raw.Trim();
        }

        static void Import(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            string url = Get(b, "url");
            if (url.Length == 0) { Json(ctx, new Dictionary<string, object> { { "ok", false }, { "error", "订阅链接为空" } }); return; }
            Log("导入订阅: " + url);
            string outStr = RunPy("import --url \"" + url.Replace("\"", "") + "\"", 150).Trim();
            Log("import → " + outStr);
            bool ok = outStr.IndexOf("\"ok\": true") >= 0;
            bool reused = outStr.IndexOf("\"reused\": true") >= 0;
            if (ok) RestartClash("导入订阅后");
            Json(ctx, new Dictionary<string, object>
            {
                { "ok", ok }, { "reused", reused }, { "raw", outStr }, { "restarted", ok },
                { "error", ok ? "" : PyError(outStr) }
            });
        }

        static void Provision(HttpListenerContext ctx)
        {
            var b = Body(ctx);
            string ip = Get(b, "ip"), port = Get(b, "port", "443");
            string user = Get(b, "user"), pass = Get(b, "pass"), dns = Get(b, "dns", "8.8.8.8,1.1.1.1");
            if (ip.Length == 0 || user.Length == 0 || pass.Length == 0)
            { Json(ctx, new Dictionary<string, object> { { "ok", false }, { "error", "IP / 账号 / 密码 必填" } }); return; }

            Log("写入配置: 住宅 " + ip + ":" + port + " / DNS " + dns);
            string args = string.Format("apply --ip \"{0}\" --port \"{1}\" --user \"{2}\" --pass \"{3}\" --dns \"{4}\"",
                ip, port, user, pass, dns);
            string outStr = RunPy(args, 150).Trim();
            Log("apply → " + outStr);
            bool ok = outStr.IndexOf("\"ok\": true") >= 0;
            if (ok) RestartClash("保存配置后");
            Json(ctx, new Dictionary<string, object>
            { { "ok", ok }, { "raw", outStr }, { "restarted", ok }, { "error", ok ? "" : PyError(outStr) } });
        }


        // ═════════════ 带日志的脚本执行 ═════════════
        // 脚本的完整输出（每一步 [OK]/[FAIL]/[WARN]）必须落到日志里，
        // 否则出问题时只能看到"失败"两个字，无法定位。
        static string RunPsLogged(string script, int timeoutSec, string title)
        {
            Log("───── " + title + " 开始 ─────");
            string outp = RunPs(script, timeoutSec);
            int n = 0;
            foreach (string raw in (outp ?? "").Split(new char[] { '\n' }))
            {
                string t = raw.TrimEnd('\r', ' ', '\t');
                if (t.Trim().Length == 0) continue;
                Log("  " + t);
                n++;
            }
            Log("───── " + title + " 结束（" + n + " 行输出）─────");
            return outp;
        }

        // 单条外部命令 + 结果入日志
        static string RunExeLogged(string exe, string args, int timeoutSec, string title)
        {
            string outp = RunExe(exe, args, timeoutSec);
            string one = (outp ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (one.Length > 220) one = one.Substring(0, 220) + "…";
            Log("  " + title + " → " + (one.Length > 0 ? one : "(无输出)"));
            return outp;
        }

        static void TestResi(HttpListenerContext ctx)
        {
            Log("───── 住宅链路测试 开始 ─────");
            bool portOk = PortOpen(7897);
            Log("  Clash 混合端口 7897: " + (portOk ? "监听中" : "未监听（Clash 可能没起）"));

            string o = RunExe(Path.Combine(Environment.SystemDirectory, "curl.exe"),
                "-x http://127.0.0.1:7897 -s --max-time 30 https://claude.ai/cdn-cgi/trace", 40);
            string ip = "", loc = "";
            foreach (string line in (o ?? "").Split('\n'))
            {
                if (line.StartsWith("ip=")) ip = line.Substring(3).Trim();
                if (line.StartsWith("loc=")) loc = line.Substring(4).Trim();
            }

            if (ip.Length == 0)
                Log("  经代理访问 claude.ai: 失败（无响应）");
            else
                Log("  经代理访问 claude.ai: 成功，出口 " + ip + (loc.Length > 0 ? "（" + loc + "）" : ""));

            string reason = "";
            if (!portOk) reason = "Clash 端口 7897 未监听";
            else if (ip.Length == 0) reason = "住宅链路不通（无响应）";
            else if (ResiIp.Length > 0 && ip != ResiIp) { reason = ""; }
            Log("───── 住宅链路测试 结束 ─────");

            Json(ctx, new Dictionary<string, object>
            {
                { "ok", ip.Length > 0 }, { "ip", ip }, { "loc", loc },
                { "portOk", portOk }, { "error", reason }
            });
        }

        static void Switch(HttpListenerContext ctx)
        {
            Log("切换全局住宅 ...");
            RunPsLogged("switch-tun.ps1", 240, "switch-tun.ps1");
            lastTun = ReadTunMode();
            lastIp = CurlIp();
            string r = "";
            try
            {
                string rf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".guardian", "switch-result.txt");
                if (File.Exists(rf)) r = File.ReadAllText(rf).Replace("\ufeff", "").Trim();
            }
            catch { }
            Log("switch 结果: " + r + " | 出口 " + lastIp);
            bool ok = ResiIp.Length > 0 && lastIp == ResiIp;
            Json(ctx, new Dictionary<string, object>
            { { "ok", ok }, { "ip", lastIp }, { "raw", r }, { "error", ok ? "" : "出口不是住宅 IP" } });
        }

        static void Recover(HttpListenerContext ctx)
        {
            Log("恢复日常网络 ...");
            RunPsLogged("recover-network.ps1", 240, "recover-network.ps1");
            lastTun = ReadTunMode();
            lastIp = CurlIp();
            Log("已恢复，当前出口 " + lastIp);
            Json(ctx, new Dictionary<string, object> { { "ok", true }, { "ip", lastIp }, { "tun", lastTun } });
        }


        // ═════════════ 应用配置（launcher-config.json）═════════════
        static Dictionary<string, object> appCfg;

        internal static string CfgPath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ClaudeSafeLauncher", "launcher-config.json");
        }

        static Dictionary<string, object> Cfg()
        {
            if (appCfg != null) return appCfg;
            try
            {
                string p = CfgPath();
                if (File.Exists(p))
                {
                    var js0 = new JavaScriptSerializer();
                    appCfg = js0.Deserialize<Dictionary<string, object>>(File.ReadAllText(p));
                }
            }
            catch { }
            if (appCfg == null) appCfg = new Dictionary<string, object>();
            return appCfg;
        }

        internal static string CfgGet(string key)
        {
            object v;
            return Cfg().TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        internal static void CfgSet(string key, string val)
        {
            Cfg()[key] = val;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(CfgPath()));
                var js0 = new JavaScriptSerializer();
                File.WriteAllText(CfgPath(), js0.Serialize(Cfg()), Encoding.UTF8);
            }
            catch (Exception ex) { Log("保存配置失败: " + ex.Message); }
        }


        // ═════════════ 依赖解析：缓存优先，失效才重搜 ═════════════
        // 用户要求：第一次找到就记住，之后不用每次全量搜（只要路径还在）
        // 所以每个依赖都是「先看配置里存的路径是否还存在」→ 存在即用，不存在才搜

        internal static string PythonPath = "";
        internal static string ClashPath = "";
        // 住宅 IP 从当前配置读（不在源码里写死真实 IP）
        internal static string ResiIp = "";

        // 缓存是否可信：配置里有 + 文件还在
        static bool CacheOk(string key, out string path)
        {
            path = CfgGet(key);
            return !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        // ── Python ──
        static string ResolvePython(bool force)
        {
            string p;
            if (!force && CacheOk("pythonPath", out p)) { PythonPath = p; return p; }

            var cands = new List<string>();

            // ① PATH 里的 python / python3 / py
            foreach (string name in new string[] { "python.exe", "python3.exe" })
            {
                string w = WhereIs(name);
                if (w.Length > 0) cands.Add(w);
            }

            // ② Python Launcher（py.exe）→ 通过它问真实解释器路径
            string py = WhereIs("py.exe");
            if (py.Length > 0)
            {
                string real = RunExe(py, "-3 -c \"import sys;print(sys.executable)\"", 12).Trim();
                if (real.Length > 0 && File.Exists(real)) cands.Add(real);
            }

            // ③ 注册表 PythonCore
            foreach (RegistryKey root in new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (RegistryKey k = root.OpenSubKey(@"SOFTWARE\Python\PythonCore"))
                    {
                        if (k == null) continue;
                        foreach (string ver in k.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey ip = k.OpenSubKey(ver + @"\InstallPath"))
                                {
                                    if (ip == null) continue;
                                    string dir = (ip.GetValue("ExecutablePath") as string) ?? (ip.GetValue(null) as string);
                                    if (string.IsNullOrEmpty(dir)) continue;
                                    string exe = Directory.Exists(dir) ? Path.Combine(dir, "python.exe") : dir;
                                    if (File.Exists(exe)) cands.Add(exe);
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            // ④ 常见目录
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            foreach (string root in new string[] {
                Path.Combine(local, "Programs" + BS + "Python"),
                @"C:\",
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.GetDirectories(root, "Python3*"))
                    {
                        string exe = Path.Combine(d, "python.exe");
                        if (File.Exists(exe)) cands.Add(exe);
                        string exe2 = Path.Combine(d, "python3.exe");
                        if (File.Exists(exe2)) cands.Add(exe2);
                    }
                }
                catch { }
            }

            // ⑤ WindowsApps（Microsoft Store 版 Python）
            try
            {
                string wa = Path.Combine(local, "Microsoft" + BS + "WindowsApps");
                if (Directory.Exists(wa))
                    foreach (string f in Directory.GetFiles(wa, "python*.exe"))
                        cands.Add(f);
            }
            catch { }

            // 逐个验证版本（要求 3.9+）
            foreach (string c in cands)
            {
                if (!File.Exists(c)) continue;
                string ver = RunExe(c, "-c \"import sys;print('%d.%d'%sys.version_info[:2])\"", 12).Trim();
                if (ver.Length == 0) continue;
                // 版本号必须按 major.minor 整数比较，不能当小数（3.14 < 3.9 是错的）
                string[] vp = ver.Split('.');
                int vMajor = 0, vMinor = 0;
                if (vp.Length < 2 ||
                    !int.TryParse(vp[0], out vMajor) || !int.TryParse(vp[1], out vMinor)) continue;
                if (vMajor < 3 || (vMajor == 3 && vMinor < 9))
                { Log("跳过 Python " + ver + "（需要 3.9+）: " + c); continue; }
                PythonPath = c;
                CfgSet("pythonPath", c);
                CfgSet("pythonVersion", ver);
                Log("Python 定位成功 " + ver + ": " + c);
                return c;
            }

            PythonPath = "";
            Log("未找到可用的 Python（需要 3.9+）");
            return "";
        }

        // ── Clash Verge ──
        static string ResolveClash(bool force)
        {
            string p;
            if (!force && CacheOk("clashPath", out p)) { ClashPath = p; return p; }

            var cands = new List<string>();

            // ① 运行中的进程（最准）
            foreach (string name in new string[] { "clash-verge", "verge-mihomo", "Clash Verge" })
            {
                try
                {
                    foreach (Process pr in Process.GetProcessesByName(name))
                    {
                        try
                        {
                            string path = pr.MainModule.FileName;
                            if (path.EndsWith("clash-verge.exe", StringComparison.OrdinalIgnoreCase))
                                cands.Add(path);
                        }
                        catch { }
                        finally { try { pr.Dispose(); } catch { } }
                    }
                }
                catch { }
            }

            // ② 常见安装目录
            foreach (string root in new string[] {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                @"D:\Program Files", @"D:\Program Files (x86)", @"E:\Program Files", @"D:\", @"E:\" })
            {
                if (string.IsNullOrEmpty(root)) continue;
                foreach (string sub in new string[] { "Clash Verge", "Clash Verge Rev", "ClashVerge" })
                {
                    try
                    {
                        string exe = Path.Combine(Path.Combine(root, sub), "clash-verge.exe");
                        if (File.Exists(exe)) cands.Add(exe);
                    }
                    catch { }
                }
            }

            // ③ 注册表卸载信息
            foreach (RegistryKey root in new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                foreach (string sub in new string[] {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                {
                    try
                    {
                        using (RegistryKey k = root.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            foreach (string name in k.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey c = k.OpenSubKey(name))
                                    {
                                        if (c == null) continue;
                                        string disp = (c.GetValue("DisplayName") as string) ?? "";
                                        if (disp.IndexOf("Clash", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                        string loc = (c.GetValue("InstallLocation") as string) ?? "";
                                        if (loc.Length == 0) continue;
                                        string exe = Path.Combine(loc, "clash-verge.exe");
                                        if (File.Exists(exe)) cands.Add(exe);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }

            foreach (string c in cands)
            {
                if (!File.Exists(c)) continue;
                ClashPath = c;
                CfgSet("clashPath", c);
                Log("Clash Verge 定位成功: " + c);
                return c;
            }

            ClashPath = "";
            Log("未找到 Clash Verge");
            return "";
        }

        // ── 汇总环境状态 ──
        static List<object> EnvStatus()
        {
            var list = new List<object>();

            // Python
            string py = ResolvePython(false);
            list.Add(new Dictionary<string, object> {
                { "key", "python" }, { "name", "Python" },
                { "ok", py.Length > 0 },
                { "detail", py.Length > 0 ? ("Python " + CfgGet("pythonVersion")) : "未找到（需要 3.9+）" },
                { "path", py },
                { "required", true },
                { "download", "https://www.python.org/downloads/" },
                { "tip", "安装时务必勾选 Add python.exe to PATH" } });

            // Clash Verge
            string cl = ResolveClash(false);
            list.Add(new Dictionary<string, object> {
                { "key", "clash" }, { "name", "Clash Verge" },
                { "ok", cl.Length > 0 },
                { "detail", cl.Length > 0 ? "已找到" : "未找到" },
                { "path", cl },
                { "required", true },
                { "download", "https://github.com/clash-verge-rev/clash-verge-rev/releases" },
                { "tip", "装完要在「设置 → 服务模式」里安装一次，否则 TUN 用不了" } });

            // Clash 内核
            bool kernel = cl.Length > 0 && File.Exists(Path.Combine(Path.GetDirectoryName(cl), "verge-mihomo.exe"));
            list.Add(new Dictionary<string, object> {
                { "key", "kernel" }, { "name", "Clash 内核" },
                { "ok", kernel },
                { "detail", kernel ? "verge-mihomo.exe 就位" : "与 Clash Verge 同目录未找到内核" },
                { "path", kernel ? Path.Combine(Path.GetDirectoryName(cl), "verge-mihomo.exe") : "" },
                { "required", true },
                { "download", "" },
                { "tip", "正常安装 Clash Verge 会自带；缺了说明安装不完整" } });

            // Clash 配置目录
            string cfgDir = "";
            try
            {
                var dirs = new List<string>();
                string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                string loc2 = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                foreach (string root in new string[] { roaming, loc2 })
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string d in Directory.GetDirectories(root, "*clash*verge*"))
                        if (File.Exists(Path.Combine(d, "profiles.yaml"))) dirs.Add(d);
                }
                if (dirs.Count > 0) cfgDir = dirs[0];
            }
            catch { }
            list.Add(new Dictionary<string, object> {
                { "key", "clashcfg" }, { "name", "Clash 配置目录" },
                { "ok", cfgDir.Length > 0 },
                { "detail", cfgDir.Length > 0 ? "已找到" : "未找到 profiles.yaml（先启动一次 Clash Verge）" },
                { "path", cfgDir },
                { "required", true },
                { "download", "" },
                { "tip", "首次使用 Clash Verge 并导入订阅后才会生成" } });

            // Claude Desktop
            Dictionary<string, object> cf = FindClaude();
            bool cfOk = (bool)cf["found"];
            list.Add(new Dictionary<string, object> {
                { "key", "claude" }, { "name", "Claude Desktop" },
                { "ok", cfOk },
                { "detail", cfOk ? ("已找到（" + cf["source"] + "）") : "未找到" },
                { "path", cf["path"] },
                { "required", true },
                { "download", "https://claude.ai/download" },
                { "tip", "" } });

            return list;
        }


        static void OpenLogDir(HttpListenerContext ctx)
        {
            try
            {
                Directory.CreateDirectory(LogDir());
                Process.Start("explorer.exe", "\"" + LogDir() + "\"");
                Json(ctx, new Dictionary<string, object> { { "ok", true } });
            }
            catch (Exception ex)
            {
                Json(ctx, new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } });
            }
        }

        // 清空日志文件（内存里保留最近内容，方便对照）
        static void ClearLogFile(HttpListenerContext ctx)
        {
            try
            {
                lock (LogFileLock)
                {
                    string f = LogFilePath();
                    if (File.Exists(f)) File.Delete(f);
                    string bak = f + ".1";
                    if (File.Exists(bak)) File.Delete(bak);
                }
                Log("日志文件已清空");
                Json(ctx, new Dictionary<string, object> { { "ok", true } });
            }
            catch (Exception ex)
            {
                Json(ctx, new Dictionary<string, object> { { "ok", false }, { "error", ex.Message } });
            }
        }

        static void EnvCheck(HttpListenerContext ctx)
        {
            Json(ctx, new Dictionary<string, object> { { "ok", true }, { "items", EnvStatus() } });
        }

        // force=true 时清掉缓存重新全量搜索
        static void EnvRescan(HttpListenerContext ctx)
        {
            try
            {
                CfgSet("pythonPath", "");
                CfgSet("clashPath", "");
                CfgSet("claudePath", "");
                appCfg = null;
                PythonPath = ""; ClashPath = ""; ClaudePath = "";
                ResolvePython(true);
                ResolveClash(true);
                RefreshClaudePath();
            }
            catch (Exception ex) { Log("重新扫描失败: " + ex.Message); }
            Json(ctx, new Dictionary<string, object> { { "ok", true }, { "items", EnvStatus() } });
        }

        // 让用户在对话框里指定某个依赖的 exe
        static void EnvPick(HttpListenerContext ctx)
        {
            Dictionary<string, object> b = Body(ctx);
            string key = Get(b, "key");
            string title = key == "python" ? "选择 python.exe"
                         : key == "clash" ? "选择 clash-verge.exe"
                         : key == "claude" ? "选择 Claude.exe" : "选择程序";
            string filter = key == "python" ? "Python (python.exe)|python.exe|所有程序 (*.exe)|*.exe"
                          : key == "clash" ? "Clash Verge (clash-verge.exe)|clash-verge.exe|所有程序 (*.exe)|*.exe"
                          : "Claude Desktop (Claude.exe)|Claude.exe|所有程序 (*.exe)|*.exe";

            string picked = null;
            try
            {
                if (form != null && form.InvokeRequired)
                    form.Invoke(new Action(delegate { picked = PickExe(title, filter); }));
                else
                    picked = PickExe(title, filter);
            }
            catch (Exception ex) { Log("选择失败: " + ex.Message); }

            if (!string.IsNullOrEmpty(picked))
            {
                string cfgKey = key == "python" ? "pythonPath" : key == "clash" ? "clashPath" : "claudePath";
                CfgSet(cfgKey, picked);
                if (key == "python") { PythonPath = picked; }
                else if (key == "clash") { ClashPath = picked; }
                else { ClaudePath = picked; ClaudeSource = "手动指定"; }
                Log("已手动指定 " + key + ": " + picked);
            }
            Json(ctx, new Dictionary<string, object> {
                { "ok", !string.IsNullOrEmpty(picked) },
                { "path", picked ?? "" },
                { "items", EnvStatus() } });
        }

        static string PickExe(string title, string filter)
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = title;
                dlg.Filter = filter;
                dlg.CheckFileExists = true;
                return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
            }
        }

        // where.exe 查 PATH
        static string WhereIs(string name)
        {
            try
            {
                string outp = RunExe("where.exe", name, 8).Trim();
                if (outp.Length == 0) return "";
                string first = outp.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                return File.Exists(first) ? first : "";
            }
            catch { return ""; }
        }

        // ═════════════ 查找 Claude Desktop ═════════════
        // 别人的安装位置可能完全不同，所以按可靠性从高到低多路搜索
        static Dictionary<string, object> FindClaude()
        {
            var tried = new List<string>();
            Action<string> mark = delegate (string what) { tried.Add(what); };

            // ① 用户上次手动指定的（最高优先，信任用户的判断）
            string saved = CfgGet("claudePath");
            mark("上次指定的路径");
            if (!string.IsNullOrEmpty(saved) && File.Exists(saved))
                return Found(saved, "上次指定的路径", tried);
            if (!string.IsNullOrEmpty(saved))
                Log("上次指定的 Claude 路径已失效: " + saved);

            // ② 注册表 App Paths
            mark("注册表 App Paths");
            foreach (RegistryKey hive in new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser })
            {
                try
                {
                    using (RegistryKey k = hive.OpenSubKey(
                        @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\Claude.exe"))
                    {
                        if (k != null)
                        {
                            string v = k.GetValue(null) as string;
                            if (!string.IsNullOrEmpty(v) && File.Exists(v))
                                return Found(v, "注册表 App Paths", tried);
                        }
                    }
                }
                catch { }
            }

            // ③ 正在运行的 Claude 进程（最准）
            mark("运行中的 Claude 进程");
            try
            {
                foreach (Process pr in Process.GetProcessesByName("Claude"))
                {
                    try
                    {
                        string path = pr.MainModule.FileName;
                        if (!string.IsNullOrEmpty(path) && File.Exists(path))
                            return Found(path, "运行中的 Claude 进程", tried);
                    }
                    catch { }
                    finally { try { pr.Dispose(); } catch { } }
                }
            }
            catch { }

            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string prog = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string BS = ((char)92).ToString();

            // ④ 注册表卸载项里的 InstallLocation
            mark("注册表卸载信息");
            foreach (RegistryKey root in new RegistryKey[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                foreach (string sub in new string[] {
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                    @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                {
                    try
                    {
                        using (RegistryKey k = root.OpenSubKey(sub))
                        {
                            if (k == null) continue;
                            foreach (string name in k.GetSubKeyNames())
                            {
                                try
                                {
                                    using (RegistryKey c = k.OpenSubKey(name))
                                    {
                                        if (c == null) continue;
                                        string disp = (c.GetValue("DisplayName") as string) ?? "";
                                        if (disp.IndexOf("Claude", StringComparison.OrdinalIgnoreCase) < 0) continue;
                                        string loc = (c.GetValue("InstallLocation") as string) ?? "";
                                        if (loc.Length == 0) continue;
                                        foreach (string exe in new string[] { "Claude.exe", "claude.exe" })
                                        {
                                            string cand = Path.Combine(loc, exe);
                                            if (File.Exists(cand))
                                                return Found(cand, "注册表卸载信息", tried);
                                        }
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }

            // ⑤ 常见固定路径
            mark("常见安装目录");
            string[] fixedPaths = new string[] {
                Path.Combine(local, "AnthropicClaude" + BS + "Claude.exe"),
                Path.Combine(local, "AnthropicClaude" + BS + "claude.exe"),
                Path.Combine(local, "Programs" + BS + "Claude" + BS + "Claude.exe"),
                Path.Combine(local, "Programs" + BS + "AnthropicClaude" + BS + "Claude.exe"),
                Path.Combine(local, "Programs" + BS + "claude" + BS + "Claude.exe"),
                Path.Combine(local, "Claude" + BS + "Claude.exe"),
                Path.Combine(prog, "Claude" + BS + "Claude.exe"),
                Path.Combine(progX86, "Claude" + BS + "Claude.exe"),
                Path.Combine(prog, "AnthropicClaude" + BS + "Claude.exe"),
                Path.Combine(progX86, "AnthropicClaude" + BS + "Claude.exe"),
            };
            foreach (string f in fixedPaths)
                if (File.Exists(f)) return Found(f, "常见安装目录", tried);

            // ⑥ 版本目录（Electron 常见 app-x.y.z 结构，取最新版本）
            mark("版本目录 app-*");
            try
            {
                foreach (string parent in new string[] {
                    Path.Combine(local, "AnthropicClaude"),
                    Path.Combine(local, "Programs") })
                {
                    if (!Directory.Exists(parent)) continue;
                    var dirs = new List<string>(Directory.GetDirectories(parent, "app-*"));
                    dirs.Sort(delegate (string a, string b) { return string.CompareOrdinal(b, a); });
                    foreach (string d in dirs)
                        foreach (string exe in new string[] { "Claude.exe", "claude.exe" })
                        {
                            string cand = Path.Combine(d, exe);
                            if (File.Exists(cand)) return Found(cand, "版本目录", tried);
                        }
                }
            }
            catch { }

            // ⑦ WindowsApps 别名（官方安装器会建，但它是重解析点，放后面）
            mark("WindowsApps 别名");
            string alias = Path.Combine(local, "Microsoft" + BS + "WindowsApps" + BS + "claude-desktop.exe");
            if (File.Exists(alias)) return Found(alias, "WindowsApps 别名", tried);

            // ⑧ 开始菜单快捷方式
            mark("开始菜单快捷方式");
            try
            {
                string[] menus = new string[] {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                };
                foreach (string m in menus)
                {
                    if (!Directory.Exists(m)) continue;
                    foreach (string lnk in Directory.GetFiles(m, "*.lnk", SearchOption.AllDirectories))
                    {
                        if (Path.GetFileNameWithoutExtension(lnk).IndexOf("Claude", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        string target = ResolveLnk(lnk);
                        if (!string.IsNullOrEmpty(target) && File.Exists(target) &&
                            target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            return Found(target, "开始菜单快捷方式", tried);
                    }
                }
            }
            catch { }

            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["found"] = false;
            res["path"] = "";
            res["source"] = "";
            res["tried"] = tried;
            return res;
        }

        static Dictionary<string, object> Found(string path, string source, List<string> tried)
        {
            var res = new Dictionary<string, object>();
            res["ok"] = true;
            res["found"] = true;
            res["path"] = path;
            res["source"] = source;
            res["tried"] = tried;
            return res;
        }

        // 解析 .lnk 的目标路径
        static string ResolveLnk(string lnk)
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                if (t == null) return "";
                object sh = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { lnk });
                string target = (string)sc.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, sc, null);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sh);
                return target ?? "";
            }
            catch { return ""; }
        }

        static void RefreshClaudePath()
        {
            Dictionary<string, object> r = FindClaude();
            ClaudePath = (string)r["path"];
            ClaudeSource = (string)r["source"];
            if (!string.IsNullOrEmpty(ClaudePath))
                Log("Claude 定位成功（" + ClaudeSource + "）: " + ClaudePath);
            else
                Log("未找到 Claude Desktop，请手动指定路径");
        }

        static void ClaudeFind(HttpListenerContext ctx)
        {
            RefreshClaudePath();
            Json(ctx, FindClaude());
        }

        // 弹文件选择框（必须在 UI 线程）
        static void ClaudePick(HttpListenerContext ctx)
        {
            string picked = null;
            try
            {
                if (form != null && form.InvokeRequired)
                    form.Invoke(new Action(delegate { picked = ShowPickDialog(); }));
                else
                    picked = ShowPickDialog();
            }
            catch (Exception ex) { Log("选择 Claude 路径失败: " + ex.Message); }

            if (!string.IsNullOrEmpty(picked))
            {
                CfgSet("claudePath", picked);
                ClaudePath = picked;
                ClaudeSource = "手动指定";
                Log("已手动指定 Claude: " + picked);
                Json(ctx, new Dictionary<string, object> {
                    { "ok", true }, { "path", picked }, { "source", "手动指定" } });
            }
            else
            {
                Json(ctx, new Dictionary<string, object> { { "ok", false }, { "error", "已取消" } });
            }
        }

        static string ShowPickDialog()
        {
            using (var dlg = new OpenFileDialog())
            {
                dlg.Title = "选择 Claude Desktop 程序（Claude.exe）";
                dlg.Filter = "Claude Desktop (Claude.exe)|Claude.exe|所有程序 (*.exe)|*.exe";
                dlg.CheckFileExists = true;
                string cur = ClaudePath;
                if (!string.IsNullOrEmpty(cur) && File.Exists(cur))
                {
                    try { dlg.InitialDirectory = Path.GetDirectoryName(cur); } catch { }
                }
                return dlg.ShowDialog() == DialogResult.OK ? dlg.FileName : null;
            }
        }

        static bool ClaudeAlive()
        {
            try { return Process.GetProcessesByName("Claude").Length > 0; } catch { return false; }
        }

        // 当前有几个 Claude 进程（用于日志里写清楚"关掉了几个"）
        static int ClaudeCount()
        {
            try { return Process.GetProcessesByName("Claude").Length; } catch { return 0; }
        }

        static bool lastClaudeState = false;
        static bool claudeStateInited = false;

        // 后台轮询：Claude 进程状态一变就写一条日志（不管是程序启的还是用户手动开的）
        static void CheckClaudeStateChange()
        {
            try
            {
                bool now = ClaudeAlive();
                if (!claudeStateInited) { lastClaudeState = now; claudeStateInited = true; return; }
                if (now != lastClaudeState)
                {
                    lastClaudeState = now;
                    if (now) Log("[Claude] 检测到 Claude Desktop 已启动（" + ClaudeCount() + " 个进程）");
                    else Log("[Claude] 检测到 Claude Desktop 已退出（进程全部结束）");
                }
            }
            catch { }
        }

        static void StartClaude(HttpListenerContext ctx)
        {
            // 每次启动前重新定位（用户可能刚装好 / 刚移动过）
            RefreshClaudePath();

            if (string.IsNullOrEmpty(ClaudePath))
            {
                Log("启动失败：没有找到 Claude Desktop");
                Json(ctx, new Dictionary<string, object> {
                    { "ok", false },
                    { "reason", "notfound" },
                    { "error", "没有找到 Claude Desktop。请点「手动选择」指定 Claude.exe 的位置，或先安装。" } });
                return;
            }

            Log("启动 Claude Desktop（" + ClaudeSource + "）: " + ClaudePath);
            bool started = false;
            string err = "";

            try
            {
                Process.Start(ClaudePath);
                started = true;
            }
            catch (Exception ex)
            {
                err = ex.Message;
                Log("直接启动失败: " + ex.Message);
                // 退路 1：通过 shell 打开（UWP 别名等重解析点可能需要）
                try { Process.Start("explorer.exe", Quote(ClaudePath)); started = true; }
                catch (Exception ex2) { Log("explorer 启动失败: " + ex2.Message); }
                // 退路 2：Microsoft Store 包
                if (!started)
                {
                    try { Process.Start("explorer.exe", "shell:AppsFolder\\Claude_pzs8sxrjxfjjc!App"); started = true; }
                    catch (Exception ex3) { Log("AppsFolder 启动失败: " + ex3.Message); }
                }
            }

            if (started)
            {
                // 等进程真正出现，日志里写清楚起了几个
                int cnt = 0;
                for (int i = 1; i <= 20; i++)
                {
                    Thread.Sleep(500);
                    cnt = ClaudeCount();
                    if (cnt > 0) { Log("[Claude] 启动成功，已检测到 " + cnt + " 个进程（" + (i * 0.5) + " 秒）"); break; }
                    if (i == 20) Log("[Claude] 已下达启动命令，但 10 秒内没检测到进程，可能启动较慢或失败");
                }
                Json(ctx, new Dictionary<string, object>
                    { { "ok", true }, { "path", ClaudePath }, { "procs", cnt } });
            }
            else
                Json(ctx, new Dictionary<string, object> {
                    { "ok", false }, { "reason", "launchfail" },
                    { "error", "找到了 Claude 但启动失败：" + err + "\n请点「手动选择」换一个路径。" } });
        }

        static string Quote(string p) { return "\"" + p + "\""; }

        static void StopClaude(HttpListenerContext ctx)
        {
            int before = ClaudeCount();
            Log("[Claude] 请求关闭 Claude Desktop（当前 " + before + " 个进程）");
            if (before == 0)
            {
                Log("[Claude] 没有在运行的 Claude 进程，无需关闭");
                Json(ctx, new Dictionary<string, object> { { "ok", true }, { "alive", false }, { "killed", 0 } });
                return;
            }

            int killed = 0, failed = 0;
            try
            {
                foreach (Process p in Process.GetProcessesByName("Claude"))
                {
                    int pid = -1;
                    try { pid = p.Id; } catch { }
                    try
                    {
                        p.Kill();
                        killed++;
                        Log("[Claude] 已结束进程 PID " + pid);
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        Log("[Claude] 结束进程 PID " + pid + " 失败：" + ex.Message);
                    }
                    finally { try { p.Dispose(); } catch { } }
                }
            }
            catch (Exception ex) { Log("[Claude] 遍历进程异常：" + ex.Message); }

            // 等它真正退出
            bool gone = false;
            for (int i = 1; i <= 10; i++)
            {
                Thread.Sleep(500);
                if (!ClaudeAlive()) { gone = true; Log("[Claude] 全部退出（等待 " + (i * 0.5) + " 秒）"); break; }
                if (i == 10) Log("[Claude] 等了 5 秒仍有进程存活：" + ClaudeCount() + " 个");
            }

            Log("[Claude] 关闭结果：" + killed + " 个已结束" +
                (failed > 0 ? "，" + failed + " 个失败" : "") +
                "，" + (gone ? "已完全退出" : "仍有残留"));
            Json(ctx, new Dictionary<string, object>
            {
                { "ok", gone }, { "alive", ClaudeAlive() }, { "killed", killed }, { "failed", failed }
            });
        }
    }

    // ═════════════ 原生窗口（WebView2）═════════════
    // 用真正的 WinForms 窗口承载网页，而不是 msedge --app：
    //   ① 任务栏图标直接用 exe 的多尺寸 ICO → 清晰、不变形
    //   ② 窗口位置/大小由我们自己保存，不受 Edge 复用窗口影响
    //   ③ 不依赖机器上装没装 Edge（只要 WebView2 Runtime）
    class UiForm : Form
    {
        public WebView2 Web;
        bool ready = false;
        System.Windows.Forms.Timer _saveTimer;
        System.Windows.Forms.Timer _zoomTimer;

        // 缩放变化后停 700ms 再存，避免 Ctrl+滚轮 连续触发写盘
        void RestartZoomTimer()
        {
            if (_zoomTimer == null)
            {
                _zoomTimer = new System.Windows.Forms.Timer();
                _zoomTimer.Interval = 700;
                _zoomTimer.Tick += delegate
                {
                    _zoomTimer.Stop();
                    try
                    {
                        double z = Web.ZoomFactor;
                        Program.CfgSet("zoomFactor",
                            z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                        Program.Log("页面缩放已记住 ×" + z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                    }
                    catch { }
                };
            }
            _zoomTimer.Stop();
            _zoomTimer.Start();
        }

        void RestartSaveTimer()
        {
            if (_saveTimer == null) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        public UiForm()
        {
            Text = Program.AppName;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(760, 560);
            BackColor = Color.FromArgb(250, 249, 245);
            ShowInTaskbar = true;

            // 图标：优先用内嵌 ICO（多尺寸，系统按 DPI 精确选取）
            try
            {
                string ico = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ClaudeSafeLauncher", "app.ico");
                if (File.Exists(ico)) Icon = new Icon(ico);
            }
            catch { }

            // 恢复上次位置/大小
            int[] r = Program.LoadWinRect();
            Size = new Size(r[2], r[3]);
            Location = new Point(r[0], r[1]);
            try
            {
                // 多屏：位置已在 LoadWinRect 里校验过，这里只兜底"尺寸超出当前屏幕"
                Screen sc = Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2));
                if (sc == null) sc = Screen.PrimaryScreen;
                if (Width > sc.WorkingArea.Width || Height > sc.WorkingArea.Height)
                {
                    Size = new Size(
                        Math.Min(1040, sc.WorkingArea.Width - 80),
                        Math.Min(780, sc.WorkingArea.Height - 80));
                }
            }
            catch { }

            Web = new WebView2();
            Web.Dock = DockStyle.Fill;
            Web.DefaultBackgroundColor = Color.FromArgb(250, 249, 245);
            Controls.Add(Web);

            Load += delegate { InitWeb(); };
            FormClosing += OnClosing;

            // 移动/缩放后停 1.2 秒自动存一次 —— 不依赖"必须正常关窗"
            _saveTimer = new System.Windows.Forms.Timer();
            _saveTimer.Interval = 1200;
            _saveTimer.Tick += delegate
            {
                _saveTimer.Stop();
                if (Visible && WindowState == FormWindowState.Normal)
                    Program.SaveWinRectFromWindow(Handle, Left, Top, Width, Height);
            };
            Move += delegate { RestartSaveTimer(); };
            Resize += delegate { RestartSaveTimer(); };
        }

        async void InitWeb()
        {
            try
            {
                // 用户数据（主题偏好等）放 LocalAppData，不要污染 exe 所在目录
                string dataDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ClaudeSafeLauncher", "wv2data");
                Directory.CreateDirectory(dataDir);
                var env = await CoreWebView2Environment.CreateAsync(null, dataDir, null);
                await Web.EnsureCoreWebView2Async(env);
                if (Web.CoreWebView2 == null) return;
                // 允许本地 http 访问；关闭右键菜单里的"查看源代码"等无关项
                Web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                Web.CoreWebView2.Settings.IsStatusBarEnabled = false;
                Web.CoreWebView2.Settings.AreDevToolsEnabled = false;

                // 恢复上次用 Ctrl+滚轮 调过的缩放
                try
                {
                    string zs = Program.CfgGet("zoomFactor");
                    double z;
                    if (!string.IsNullOrEmpty(zs) &&
                        double.TryParse(zs, System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out z) &&
                        z >= 0.4 && z <= 3.0 && Math.Abs(z - 1.0) > 0.01)
                    {
                        Web.ZoomFactor = z;
                        Program.Log("恢复页面缩放 ×" + z.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
                catch { }

                // 缩放一变就记住（节流，避免连滚时反复写盘）
                Web.ZoomFactorChanged += delegate { RestartZoomTimer(); };

                Web.CoreWebView2.Navigate("http://127.0.0.1:" + Program.ActivePort + "/");
                ready = true;
                Program.Log("界面已加载（WebView2）");
            }
            catch (Exception ex)
            {
                Program.Log("WebView2 初始化失败: " + ex.Message);
                MessageBox.Show(
                    "界面组件初始化失败：\n\n" + ex.Message +
                    "\n\n请确认已安装 Microsoft Edge WebView2 Runtime。",
                    "Claude 安全启动器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 关闭 = 收进托盘（程序继续跑，Claude 监控不能断）
        void OnClosing(object sender, FormClosingEventArgs e)
        {
            Program.Log("[窗口] FormClosing 触发，CloseReason=" + e.CloseReason);
            if (e.CloseReason == CloseReason.WindowsShutDown ||
                e.CloseReason == CloseReason.TaskManagerClosing) return;
            e.Cancel = true;
            Program.Log("[窗口] 已取消关闭，收进托盘（进程应继续）");
            Program.SaveWinRectFromWindow(Handle, Left, Top, Width, Height);
            try { if (_zoomTimer != null) { _zoomTimer.Stop(); _zoomTimer.Dispose(); } } catch { }
            Hide();
            ShowInTaskbar = false;
        }

        protected override void WndProc(ref Message m)
        {
            // 第二个实例发消息过来 → 把窗口弹出来
            if (m.Msg == Program.WM_SHOWFORM)
            {
                BeginInvoke(new Action(delegate
                {
                    if (!Visible) { Show(); ShowInTaskbar = true; }
                    if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    Activate(); BringToFront();
                }));
                return;
            }
            base.WndProc(ref m);
        }
    }

}
