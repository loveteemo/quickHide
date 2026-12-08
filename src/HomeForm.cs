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
        readonly SettingsPanel settingsPanel;
        readonly Label lblDot, lblState, lblHints;

        public HomeForm(TrayContext owner)
        {
            this.owner = owner;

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
                Height = 38,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = Theme.Border,
                Padding = new Padding(0, 0, 0, 1),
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
                Margin = new Padding(0, 8, 8, 0),
            };
            var brandName = new Label
            {
                Text = "quickHide",
                Width = 78,
                Height = 37,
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
            var btnClose = MakeWindowButton("×", "关闭", 52, true);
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
            settingsPanel = new SettingsPanel(owner) { Dock = DockStyle.Fill };
            settingsPanel.ModeChanged = () => processPanel.ReloadView();
            // 关窗时补交仍在录入框里未失焦的热键改动（点 X 关窗不会触发 LostFocus）
            FormClosing += (s, e) => settingsPanel.FlushPendingEdits();
            // 点击本程序以外的窗口 → 结束热键录入态（取消高亮 + 提交换绑）
            Deactivate += (s, e) => settingsPanel.EndAllRecording();

            pageHost.Controls.Add(settingsPanel);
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
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWindowIcons();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            // 首次显示后再同步，避免任务栏保留消息循环启动前查询到的默认图标。
            BeginInvoke((Action)delegate
            {
                if (!IsDisposed && IsHandleCreated) ApplyWindowIcons();
            });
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
            processPanel.Visible = !showSettings;
            settingsPanel.Visible = showSettings;
            if (showSettings) settingsPanel.BringToFront();
            else processPanel.BringToFront();
            btnProcesses.Selected = !showSettings;
            btnSettings.Selected = showSettings;
        }

        static Button MakeWindowButton(string text, string name, int width, bool close)
        {
            var button = new Button
            {
                Text = text,
                AccessibleName = name,
                Size = new Size(width, 37),
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Bg,
                ForeColor = Theme.Fg,
                Font = close ? Theme.FontTitle : Theme.FontTab,
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
                Margin = new Padding(0),
                TabStop = false,
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = close
                ? Color.FromArgb(196, 43, 28)
                : Theme.Lighten(Theme.Bg, 12);
            button.FlatAppearance.MouseDownBackColor = close
                ? Color.FromArgb(160, 35, 24)
                : Theme.Lighten(Theme.Bg, 18);
            return button;
        }

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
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
            settingsPanel.ReloadFromCfg();
            RefreshStatus();
        }

        internal void ForgetWindowTargets(List<long> deadKeys)
        {
            processPanel.RemoveWindowTargets(deadKeys);
        }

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
                    UpdateAppearance();
                }
            }

            public HeaderTabButton(string text)
            {
                Text = text;
                Size = new Size(76, 37);
                FlatStyle = FlatStyle.Flat;
                BackColor = Theme.Bg;
                ForeColor = Theme.FgDim;
                Font = Theme.FontTab;
                Cursor = Cursors.Hand;
                UseVisualStyleBackColor = false;
                Margin = new Padding(0);
                FlatAppearance.BorderSize = 0;
                FlatAppearance.MouseOverBackColor = Theme.Lighten(Theme.Bg, 8);
                TabStop = true;
            }

            void UpdateAppearance()
            {
                BackColor = selected ? Theme.Panel : (hovering ? Theme.Lighten(Theme.Bg, 8) : Theme.Bg);
                ForeColor = selected ? Theme.Fg : Theme.FgDim;
                Invalidate();
            }

            protected override void OnMouseEnter(EventArgs e)
            {
                hovering = true;
                UpdateAppearance();
                base.OnMouseEnter(e);
            }

            protected override void OnMouseLeave(EventArgs e)
            {
                hovering = false;
                UpdateAppearance();
                base.OnMouseLeave(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (!selected) return;
                using (var brush = new SolidBrush(Theme.Accent))
                    e.Graphics.FillRectangle(brush, 22, Height - 3, Width - 44, 2);
            }
        }
    }
}
