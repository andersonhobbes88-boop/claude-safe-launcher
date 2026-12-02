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
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

// Claude 安全启动器 —— 安装程序
// 主程序和使用说明作为资源内嵌，所以分发只需要这一个 exe。
// 界面配色与主程序一致：米白底 / 橙色主色 / 圆角控件。
namespace ClaudeInstaller
{
    static class Program
    {
        const string AppName = "Claude 安全启动器";
        const string MainExeName = "Claude 安全启动器.exe";

        // 与主程序一致的配色
        internal static readonly Color C_BG      = Color.FromArgb(250, 249, 245);
        internal static readonly Color C_CARD    = Color.White;
        internal static readonly Color C_TEXT    = Color.FromArgb(20, 20, 19);
        internal static readonly Color C_TEXT2   = Color.FromArgb(110, 108, 102);
        internal static readonly Color C_TEXT3   = Color.FromArgb(150, 147, 140);
        internal static readonly Color C_ACCENT  = Color.FromArgb(217, 119, 87);
        internal static readonly Color C_ACCENT2 = Color.FromArgb(196, 100, 70);
        internal static readonly Color C_BORDER  = Color.FromArgb(232, 229, 222);
        internal static readonly Color C_OK      = Color.FromArgb(79, 157, 93);
        internal static readonly Color C_ERR     = Color.FromArgb(192, 57, 43);

        internal static string TargetDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Programs", "ClaudeSafeLauncher");
            }
        }

        internal static string DesktopLnk
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    AppName + ".lnk");
            }
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallForm());
        }

        // ── 安装动作 ──
        internal static void DoInstall(Action<string> report)
        {
            report("准备目录");
            Directory.CreateDirectory(TargetDir);

            report("释放主程序");
            Extract("main_exe", Path.Combine(TargetDir, MainExeName));

            report("释放使用说明");
            try { Extract("readme_txt", Path.Combine(TargetDir, "使用说明.txt")); } catch { }

            report("创建桌面快捷方式");
            MakeShortcut();

            report("写入卸载脚本");
            WriteUninstaller();

            report("完成");
        }

        // .NET Framework 的 Icon.ToBitmap() 解不了 PNG 压缩的 ico 条目（会出花屏），
        // 所以自己从 ico 里把最接近目标尺寸的那条 PNG 取出来。
        internal static Image LoadIcoImage(Stream stream, int wantSize)
        {
            try
            {
                byte[] d = new byte[stream.Length];
                stream.Read(d, 0, d.Length);
                int count = BitConverter.ToUInt16(d, 4);
                int bestOff = -1, bestLen = 0, bestScore = int.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    int off = 6 + i * 16;
                    if (off + 16 > d.Length) break;
                    int w = d[off] == 0 ? 256 : d[off];
                    int len = BitConverter.ToInt32(d, off + 8);
                    int dataOff = BitConverter.ToInt32(d, off + 12);
                    if (len <= 0 || dataOff + len > d.Length) continue;
                    int score = Math.Abs(w - wantSize);
                    if (score < bestScore) { bestScore = score; bestOff = dataOff; bestLen = len; }
                }
                if (bestOff < 0) return null;
                var ms = new MemoryStream(d, bestOff, bestLen);
                return Image.FromStream(ms);
            }
            catch { return null; }
        }

        static void Extract(string resName, string dest)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName))
            {
                if (s == null) throw new Exception("内置资源缺失：" + resName);
                if (File.Exists(dest))
                {
                    try { File.Delete(dest); }
                    catch
                    {
                        foreach (Process p in Process.GetProcessesByName("Claude 安全启动器"))
                        {
                            try { p.Kill(); } catch { }
                            finally { try { p.Dispose(); } catch { } }
                        }
                        System.Threading.Thread.Sleep(1200);
                        File.Delete(dest);
                    }
                }
                using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write))
                    s.CopyTo(fs);
            }
        }

        static void MakeShortcut()
        {
            try
            {
                Type t = Type.GetTypeFromProgID("WScript.Shell");
                object sh = Activator.CreateInstance(t);
                object sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh,
                                           new object[] { DesktopLnk });
                Type sct = sc.GetType();
                sct.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc,
                                 new object[] { Path.Combine(TargetDir, MainExeName) });
                sct.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, sc,
                                 new object[] { TargetDir });
                sct.InvokeMember("IconLocation", BindingFlags.SetProperty, null, sc,
                                 new object[] { Path.Combine(TargetDir, MainExeName) + ",0" });
                sct.InvokeMember("Description", BindingFlags.SetProperty, null, sc,
                                 new object[] { AppName });
                sct.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sc);
                System.Runtime.InteropServices.Marshal.ReleaseComObject(sh);
            }
            catch { }
        }

        // 卸载脚本必须是纯 ASCII（bat 在中文系统按 GBK 解析，写中文会乱码）
        static void WriteUninstaller()
        {
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("title Uninstall - Claude Safe Launcher");
            sb.AppendLine("echo.");
            sb.AppendLine("echo  Uninstalling Claude Safe Launcher ...");
            sb.AppendLine("taskkill /IM \"" + MainExeName + "\" /F >nul 2>nul");
            sb.AppendLine("timeout /t 2 /nobreak >nul");
            sb.AppendLine("del /F /Q \"" + Path.Combine(TargetDir, MainExeName) + "\" >nul 2>nul");
            sb.AppendLine("del /F /Q \"" + DesktopLnk + "\" >nul 2>nul");
            sb.AppendLine("echo.");
            sb.AppendLine("echo  Program and desktop shortcut removed.");
            sb.AppendLine("echo.");
            sb.AppendLine("echo  Your data (logs, remembered paths) is still here:");
            sb.AppendLine("echo    %LOCALAPPDATA%\\ClaudeSafeLauncher");
            sb.AppendLine("echo  Delete that folder to remove everything.");
            sb.AppendLine("echo.");
            sb.AppendLine("pause");
            File.WriteAllText(Path.Combine(TargetDir, "卸载.bat"), sb.ToString(), Encoding.ASCII);
        }

        internal static void LaunchAfterInstall()
        {
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(TargetDir, MainExeName))
                { UseShellExecute = true, WorkingDirectory = TargetDir });
            }
            catch { }
        }
    }

    // ── 圆角按钮 ──
    class RoundButton : Button
    {
        public int Radius = 9;
        public Color Fill = Program.C_ACCENT;
        public Color FillHover = Program.C_ACCENT2;
        public Color Line = Color.Transparent;
        public Color Fore = Color.White;
        bool hover, down;

        public RoundButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Microsoft YaHei UI", 9.5F);
            BackColor = Program.C_BG;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Program.C_BG);

            Color fill = !Enabled ? Color.FromArgb(215, 210, 202) : (hover ? FillHover : Fill);
            if (down && Enabled) fill = ControlPaint.Dark(fill, 0.08f);

            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Round(r, Radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (Line != Color.Transparent)
                    using (var p = new Pen(Line)) g.DrawPath(p, path);
            }

            Color fc = Enabled ? Fore : Color.White;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fc,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter
                | TextFormatFlags.NoPadding);
        }

        internal static GraphicsPath Round(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    // ── 细橙色进度条 ──
    class ThinProgress : Control
    {
        int _value;
        public int Value
        {
            get { return _value; }
            set { _value = Math.Max(0, Math.Min(100, value)); Invalidate(); }
        }

        public ThinProgress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                     | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 6;
            BackColor = Program.C_BG;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Program.C_BG);

            var track = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = RoundButton.Round(track, Height / 2))
            using (var b = new SolidBrush(Program.C_BORDER))
                g.FillPath(b, path);

            int w = (int)(Width * (_value / 100.0));
            if (w < Height) w = _value > 0 ? Height : 0;
            if (w > 0)
            {
                var fill = new Rectangle(0, 0, w, Height - 1);
                using (var path = RoundButton.Round(fill, Height / 2))
                using (var b = new SolidBrush(Program.C_ACCENT))
                    g.FillPath(b, path);
            }
        }
    }

    // ── 界面 ──
    class InstallForm : Form
    {
        readonly Label lblStatus;
        readonly ThinProgress bar;
        readonly RoundButton btnInstall;
        readonly RoundButton btnClose;
        readonly RoundButton btnLaunch;
        readonly TextBox txtLog;
        readonly Label lblIcon;

        public InstallForm()
        {
            Text = "安装 · " + "Claude 安全启动器";
            ClientSize = new Size(580, 470);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Program.C_BG;
            Font = new Font("Microsoft YaHei UI", 9F);
            DoubleBuffered = true;

            try
            {
                using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("app_ico"))
                    if (st != null) Icon = new Icon(st);
            }
            catch { }

            // 顶部：图标 + 标题 + 副标题
            lblIcon = new Label
            {
                Location = new Point(30, 26),
                Size = new Size(44, 44),
                ImageAlign = ContentAlignment.MiddleCenter
            };
            try
            {
                using (Stream st = Assembly.GetExecutingAssembly().GetManifestResourceStream("app_ico"))
                    if (st != null)
                        lblIcon.Image = Program.LoadIcoImage(st, 48);
            }
            catch { }
            Controls.Add(lblIcon);

            var title = new Label
            {
                Text = "Claude 安全启动器",
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold),
                ForeColor = Program.C_ACCENT,
                Location = new Point(88, 24),
                AutoSize = true
            };
            Controls.Add(title);

            var sub = new Label
            {
                Text = "把 Windows 网络临时切到住宅 IP，用来跑 Claude Desktop",
                ForeColor = Program.C_TEXT2,
                Location = new Point(90, 52),
                AutoSize = true
            };
            Controls.Add(sub);

            // 分隔线
            var line = new Panel
            {
                Location = new Point(30, 88),
                Size = new Size(520, 1),
                BackColor = Program.C_BORDER
            };
            Controls.Add(line);

            // 安装位置
            var lblPath = new Label
            {
                Text = "安装到",
                ForeColor = Program.C_TEXT3,
                Location = new Point(30, 104),
                AutoSize = true
            };
            Controls.Add(lblPath);

            var txtPath = new TextBox
            {
                Text = Program.TargetDir,
                ReadOnly = true,
                Location = new Point(30, 124),
                Width = 520,
                Height = 26,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Program.C_CARD,
                ForeColor = Program.C_TEXT,
                TabStop = false,
                ShortcutsEnabled = true
            };
            Controls.Add(txtPath);

            // 状态
            lblStatus = new Label
            {
                Text = "点「立即安装」。完成后会自动创建桌面快捷方式。",
                Location = new Point(30, 164),
                Size = new Size(520, 22),
                ForeColor = Program.C_TEXT,
                Font = new Font("Microsoft YaHei UI", 9.5F)
            };
            Controls.Add(lblStatus);

            bar = new ThinProgress
            {
                Location = new Point(30, 192),
                Width = 520,
                Value = 0
            };
            Controls.Add(bar);

            txtLog = new TextBox
            {
                Location = new Point(30, 212),
                Size = new Size(520, 140),
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Program.C_CARD,
                ForeColor = Program.C_TEXT2,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 9F),
                Text = "点「立即安装」后，每一步会显示在这里。" + Environment.NewLine
            };
            txtLog.ForeColor = Program.C_TEXT3;
            Controls.Add(txtLog);

            // 按钮
            btnInstall = new RoundButton
            {
                Text = "立即安装",
                Location = new Point(362, 374),
                Size = new Size(110, 38),
                Radius = 9
            };
            btnInstall.Click += delegate { RunInstall(); };
            Controls.Add(btnInstall);

            btnLaunch = new RoundButton
            {
                Text = "启动程序",
                Location = new Point(240, 374),
                Size = new Size(110, 38),
                Radius = 9,
                Fill = Program.C_CARD,
                FillHover = Color.FromArgb(245, 242, 236),
                Line = Program.C_BORDER,
                Fore = Program.C_TEXT,
                Visible = false
            };
            btnLaunch.Click += delegate { Program.LaunchAfterInstall(); Close(); };
            Controls.Add(btnLaunch);

            btnClose = new RoundButton
            {
                Text = "关 闭",
                Location = new Point(478, 374),
                Size = new Size(72, 38),
                Radius = 9,
                Fill = Program.C_CARD,
                FillHover = Color.FromArgb(245, 242, 236),
                Line = Program.C_BORDER,
                Fore = Program.C_TEXT
            };
            btnClose.Click += delegate { Close(); };
            Controls.Add(btnClose);

            AcceptButton = btnInstall;
            Shown += delegate { btnInstall.Focus(); };
        }

        void RunInstall()
        {
            btnInstall.Enabled = false;
            btnInstall.Text = "安装中…";
            btnClose.Enabled = false;
            Application.DoEvents();

            int step = 0;
            Action<string> report = delegate (string msg)
            {
                txtLog.AppendText("· " + msg + Environment.NewLine);
                step++;
                bar.Value = Math.Min(100, step * 18);
                Application.DoEvents();
            };

            try
            {
                Program.DoInstall(report);
                bar.Value = 100;
                lblStatus.Text = "安装完成 · 桌面已创建快捷方式";
                lblStatus.ForeColor = Program.C_OK;
                btnLaunch.Visible = true;
                btnInstall.Visible = false;
                btnClose.Text = "完 成";
                btnClose.Location = new Point(478, 374);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "安装失败：" + ex.Message;
                lblStatus.ForeColor = Program.C_ERR;
                txtLog.AppendText("× " + ex.Message + Environment.NewLine);
                btnInstall.Enabled = true;
                btnInstall.Text = "重 试";
            }
            btnClose.Enabled = true;
        }
    }
}
