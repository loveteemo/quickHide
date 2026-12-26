// HomeForm.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
// 主页只负责"摆放"：顶部页签（进程 / 设置）、底部状态条（当前状态 + 热键 + 关于入口）。
// 布局全部用 Dock/TableLayout，窗口可调整大小，高 DPI 下不会被绝对坐标挤坏。
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace quickHide
{
    class HomeForm : Form
    {
        readonly TrayContext owner;
        readonly Panel pageHost;
        readonly HeaderTabButton btnProcesses, btnSettings;
        readonly PictureBox headerIcon;
        readonly ProcessPanel processPanel;
        SettingsPanel settingsPanel;
        readonly Label lblDot, lblState, lblHints;
        readonly ToolTip memoryTip = Theme.MemoryTip();
        readonly LinkLabel lblMem;

        public HomeForm(TrayContext owner)
        {
            this.owner = owner;

            SuspendLayout();
            Text = "quickHide 主页";
            Icon = Theme.AppIconLarge;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            MinimizeBox = true;
            ClientSize = new Size(860, 580);
            MinimumSize = new Size(780, 520);
            BackColor = Theme.Border;
            ForeColor = Theme.Fg;
            Padding = new Padding(1);
            Font = Theme.FontBody;
            DoubleBuffered = true;
            ResizeRedraw = true;

            // ---- 合并标题栏与页签：品牌、页面切换和窗口按钮共用一条工具栏 ----
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 44,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = Theme.Bg,
                Padding = new Padding(0),
                Margin = new Padding(0),
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            var brand = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Theme.Bg,
                Padding = new Padding(12, 0, 12, 0),
                Margin = new Padding(0),
            };
            headerIcon = new PictureBox
            {
                Image = Theme.AppIcon.ToBitmap(),
                Size = new Size(20, 20),
                SizeMode = PictureBoxSizeMode.Zoom,
                Margin = new Padding(4, 12, 8, 0),
            };
            var brandName = new Label
            {
                Text = "quickHide",
                Width = 78,
                Height = 44,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.Fg,
                Font = Theme.FontStrong,
                Margin = new Padding(0),
            };
            brand.Controls.Add(headerIcon);
            brand.Controls.Add(brandName);
            brand.MouseDown += BeginWindowDrag;
            brandName.MouseDown += BeginWindowDrag;
            headerIcon.MouseDown += BeginWindowDrag;

            var navigation = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                BackColor = Theme.Bg,
                Margin = new Padding(0),
            };
            btnProcesses = new HeaderTabButton("进程");
            btnSettings = new HeaderTabButton("设置");
            navigation.Controls.Add(btnProcesses);
            navigation.Controls.Add(btnSettings);

            var spacer = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0) };
            spacer.MouseDown += BeginWindowDrag;

            var windowButtons = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = Theme.Bg,
                Margin = new Padding(0),
            };
            var btnClose = MakeWindowButton("×", "关闭", 48, true);
            var btnMinimize = MakeWindowButton("—", "最小化", 46, false);
            btnClose.Click += (s, e) => Close();
            btnMinimize.Click += (s, e) => WindowState = FormWindowState.Minimized;
            windowButtons.Controls.Add(btnClose);
            windowButtons.Controls.Add(btnMinimize);

            header.Controls.Add(brand, 0, 0);
            header.Controls.Add(navigation, 1, 0);
            header.Controls.Add(spacer, 2, 0);
            header.Controls.Add(windowButtons, 3, 0);

            // ---- 底部状态条：左侧当前状态，右侧热键提示 + 关于入口 ----
            var bottom = new TableLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 38,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = Theme.Bg,
                Padding = new Padding(18, 0, 12, 0),
                Margin = new Padding(0),
            };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var stateRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Anchor = AnchorStyles.Left,
                BackColor = Theme.Bg,
                Margin = new Padding(0),
            };
            lblDot = new Label
            {
                Text = "●",
                AutoSize = true,
                ForeColor = Theme.Ok,
                Font = Theme.FontSmall,
                Margin = new Padding(0, 4, 6, 0),
            };
            lblState = new Label
            {
                Text = "未隐藏",
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Margin = new Padding(0, 2, 0, 0),
            };
            stateRow.Controls.Add(lblDot);
            stateRow.Controls.Add(lblState);
            lblMem = Theme.MakeLink("");
            lblMem.LinkColor = Theme.FgDim;
            lblMem.Margin = new Padding(14, 2, 0, 0);
            lblMem.LinkClicked += (s, e) => owner.CleanMemory();
            stateRow.Controls.Add(lblMem);
            int memLoad; ulong memAvail;
            UpdateMemory(owner.cfg.MemMonitor && MemoryCleaner.TryGetUsage(out memLoad, out memAvail) ? memLoad : -1);

            lblHints = new Label
            {
                Text = "",
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleRight,
                Dock = DockStyle.Fill,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Margin = new Padding(12, 0, 10, 0),
            };

            var lblAbout = Theme.MakeLink("关于 quickHide v" + Program.Version);
            lblAbout.LinkColor = Theme.FgDim;
            lblAbout.Anchor = AnchorStyles.Right;
            lblAbout.Margin = new Padding(0, 2, 4, 0);
            lblAbout.LinkClicked += (s, e) =>
            {
                using (var d = new AboutDialog(owner)) d.ShowDialog(this);
            };

            bottom.Controls.Add(stateRow, 0, 0);
            bottom.Controls.Add(lblHints, 1, 0);
            bottom.Controls.Add(lblAbout, 2, 0);

            // 状态条上沿分隔线，避免状态与页签内容糊成一片
            var line = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Border };

            // ---- 内容页由顶部导航切换，避免标题栏下再出现一层独立页签 ----
            pageHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0) };
            processPanel = new ProcessPanel(owner) { Dock = DockStyle.Fill };
            // 关窗时补交仍在录入框里未失焦的热键改动（点 X 关窗不会触发 LostFocus）
            // 点 X 只隐藏到托盘，再次从任务栏/托盘打开时不必重建整个主页。
            FormClosing += (s, e) =>
            {
                if (settingsPanel != null) settingsPanel.FlushPendingEdits();
                if (!owner.Exiting && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    Hide();
                }
            };
            // 点击本程序以外的窗口 → 结束热键录入态（取消高亮 + 提交换绑）
            Deactivate += (s, e) => { if (settingsPanel != null) settingsPanel.EndAllRecording(); };

            pageHost.Controls.Add(processPanel);
            btnProcesses.Click += (s, e) => SelectPage(false);
            btnSettings.Click += (s, e) => SelectPage(true);
            SelectPage(false);

            Controls.Add(pageHost);
            Controls.Add(header);
            Controls.Add(line);
            Controls.Add(bottom);

            owner.engine.StateChanged += OnEngineStateChanged;
            RefreshStatus();
            ResumeLayout(true);
        }

        bool nativeRounded;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowIcons();
            // Win11：DWM 负责圆角与 1px 边框，自绘边框会在圆角处被裁出缺口，故撤掉
            nativeRounded = Win32.TryRoundCorners(Handle);
            if (nativeRounded)
            {
                Padding = new Padding(0);
                BackColor = Theme.Bg;
            }
        }

        // 无边框窗口默认没有阴影；CS_DROPSHADOW 在 Win11 圆角下会跟随圆角
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x00020000;
                return cp;
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 首次显示后再同步，避免任务栏保留消息循环启动前查询到的默认图标。
            BeginInvoke((Action)delegate
            {
                if (!IsDisposed && IsHandleCreated) ApplyWindowIcons();
            });
            Application.Idle += OnFirstIdle;
        }

        void OnFirstIdle(object sender, EventArgs e)
        {
            Application.Idle -= OnFirstIdle;
            if (!IsDisposed && !Disposing) EnsureSettings();
        }

        void EnsureSettings()
        {
            if (settingsPanel != null) return;
            settingsPanel = new SettingsPanel(owner) { Dock = DockStyle.Fill, Visible = false, Size = pageHost.ClientSize };
            settingsPanel.ModeChanged = processPanel.ReloadView;
            pageHost.Controls.Add(settingsPanel);
            CreateHandlesDeep(settingsPanel);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Application.Idle -= OnFirstIdle; memoryTip.Dispose(); }
            base.Dispose(disposing);
        }

        void ApplyWindowIcons()
        {
            SendMessage(Handle, 0x0080, IntPtr.Zero, Theme.AppIcon.Handle);
            SendMessage(Handle, 0x0080, (IntPtr)1, Theme.AppIconLarge.Handle);
        }

        const int HTCAPTION = 2;
        const int WM_NCLBUTTONDOWN = 0x00A1;

        void BeginWindowDrag(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }

        void SelectPage(bool showSettings)
        {
            if (showSettings ? btnSettings.Selected : btnProcesses.Selected) return;
            if (showSettings) EnsureSettings();
            pageHost.SuspendLayout();
            // 切页时只显示一页，不必再调整控件层级。
            bool freeze = pageHost.IsHandleCreated;
            if (freeze) SendMessage(pageHost.Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
            try
            {
                processPanel.Visible = !showSettings;
                if (settingsPanel != null) settingsPanel.Visible = showSettings;
            }
            finally
            {
                pageHost.ResumeLayout(true);
                if (freeze)
                {
                    SendMessage(pageHost.Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
                    pageHost.Invalidate(true);
                }
            }
            btnProcesses.Selected = !showSettings;
            btnSettings.Selected = showSettings;
        }

        // 隐藏页的子控件窗口默认要等首次显示才创建，系统按钮/输入框创建瞬间会先刷一层浅色底；
        // 主页显示后空闲时提前建好，首次切到设置页就不再现场创建几十个窗口
        static void CreateHandlesDeep(Control c)
        {
            if (!c.IsHandleCreated) { IntPtr unused = c.Handle; }
            foreach (Control child in c.Controls) CreateHandlesDeep(child);
        }

        const int WM_SETREDRAW = 0x000B;

        static Button MakeWindowButton(string text, string name, int width, bool close)
        {
            var button = new Button
            {
                Text = text,
                AccessibleName = name,
                Size = new Size(width, 44),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Bg,
                ForeColor = Theme.FgDim,
                Font = close ? Theme.FontTitle : Theme.FontTab,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                Margin = new Padding(0),
                TabStop = false,
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = close
                ? Color.FromArgb(196, 43, 28)
                : Theme.Blend(Theme.Bg, Color.Black, 0.05f);
            button.FlatAppearance.MouseDownBackColor = close
                ? Color.FromArgb(160, 35, 24)
                : Theme.Blend(Theme.Bg, Color.Black, 0.09f);
            if (close)
            {
                button.MouseEnter += (s, e) => button.ForeColor = Color.White;
                button.MouseLeave += (s, e) => button.ForeColor = Theme.FgDim;
            }
            return button;
        }

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (nativeRounded || ClientSize.Width < 1 || ClientSize.Height < 1) return;
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        void OnEngineStateChanged()
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (InvokeRequired) BeginInvoke((Action)RefreshStatus);
                else RefreshStatus();
            }
            catch { }
        }

        // 底部状态条：隐藏数量 / 列表模式 / 当前热键，一处看到"现在是什么状态、按什么键"
        internal void RefreshStatus()
        {
            if (IsDisposed) return;
            try
            {
                int hidden = owner.engine.HiddenCount;
                string mode = owner.cfg.ListMode == "window" ? "窗口模式" : "进程模式";
                lblDot.ForeColor = hidden > 0 ? Theme.Warn : Theme.Ok;
                lblState.ForeColor = hidden > 0 ? Theme.Warn : Theme.FgDim;
                lblState.Text = hidden > 0
                    ? string.Format("已隐藏 {0} 个窗口 · {1}", hidden, mode)
                    : "未隐藏 · " + mode;
                lblHints.Text = string.Format("隐藏 {0}    还原 {1}    缩放 {2}",
                    owner.cfg.HideHotkey, owner.cfg.ShowHotkey, owner.cfg.ScaleHotkey);
            }
            catch { }
        }

        internal void UpdateMemory(int loadPct)
        {
            if (IsDisposed) return;
            string game = string.IsNullOrEmpty(owner.GameSummary) ? "" : " · " + owner.GameSummary;
            lblMem.Text = loadPct < 0 ? "全局清理" : "内存 " + loadPct + "%" + game + " · 全局清理";
            string tip = (loadPct < 0 ? "" : owner.GameDetails) + "点击执行全局深度清理，可能引起短暂卡顿。";
            if (memoryTip.GetToolTip(lblMem) != tip) memoryTip.SetToolTip(lblMem, tip);
            lblMem.LinkColor = loadPct >= owner.cfg.AutoCleanMemPercent ? Theme.Warn : Theme.FgDim;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            try { owner.engine.StateChanged -= OnEngineStateChanged; } catch { }
            try { if (headerIcon.Image != null) headerIcon.Image.Dispose(); } catch { }
            base.OnFormClosed(e);
        }

        // 供托盘热键动作在执行前取当前勾选（勾选立即生效，不必先点保存）
        internal List<string> CollectCheckedProcesses()
        {
            return processPanel.GetCheckedProcesses();
        }

        // 窗口模式：取勾选的目标窗口句柄；非窗口模式返回 null（DoHide 走进程清单）
        internal List<IntPtr> CollectWindowTargets()
        {
            return processPanel.GetCheckedWindowHandles();
        }

        // 窗口模式动作后的列表刷新与失效目标清理（TrayContext 经 BeginInvoke 在 UI 线程调用）
        internal void RefreshWindowList()
        {
            processPanel.ReloadView();
        }

        internal void RefreshSettings()
        {
            if (settingsPanel != null) settingsPanel.ReloadFromCfg();
            RefreshStatus();
        }

        internal void ForgetWindowTargets(List<long> deadKeys)
        {
            processPanel.RemoveWindowTargets(deadKeys);
        }

        // 胶囊页签：选中 = --lg-selection rgb(0 0 0 / .1)，悬停 = --lg-hover rgb(0 0 0 / .05)
        sealed class HeaderTabButton : Button
        {
            bool selected;
            bool hovering;

            public bool Selected
            {
                get { return selected; }
                set
                {
                    if (selected == value) return;
                    selected = value;
                    Invalidate();
                }
            }

            public HeaderTabButton(string text)
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                Text = text;
                Size = new Size(68, 44);
                FlatStyle = FlatStyle.Flat;
                BackColor = Theme.Bg;
                Font = Theme.FontTab;
                Cursor = Cursors.Hand;
                UseVisualStyleBackColor = false;
                Margin = new Padding(2, 0, 2, 0);
                FlatAppearance.BorderSize = 0;
                TabStop = true;
            }

            protected override void OnMouseEnter(EventArgs e) { hovering = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { hovering = false; Invalidate(); base.OnMouseLeave(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Theme.Bg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var pill = new RectangleF(0.5f, 8.5f, Width - 1.5f, Height - 17.5f);
                if (selected || hovering)
                {
                    using (var path = Theme.RoundRect(pill, pill.Height / 2))
                    using (var brush = new SolidBrush(Theme.Blend(Theme.Bg, Color.Black, selected ? 0.08f : 0.04f)))
                        g.FillPath(brush, path);
                }
                TextRenderer.DrawText(g, Text, selected ? Theme.FontTabSelected : Theme.FontTab, ClientRectangle,
                    selected ? Theme.Fg : Theme.FgDim, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }
}
