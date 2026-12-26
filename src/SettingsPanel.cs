// SettingsPanel.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
// 布局：按"热键 / 隐藏与还原 / 列表 / 运行"分四组，行内左文字右控件，纵向可滚动，
// 低分辨率或高缩放下不会把最后几行挤到不可见区域。保存逻辑（防抖自动保存）未改动。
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
    class SettingsPanel : UserControl, IMessageFilter
    {
        readonly TrayContext owner;
        readonly HotkeyBox hkHide, hkShow, hkScale;
        readonly Label fbHide, fbShow, fbScale; // “设置完成”内联提示（提醒开关关闭时显示）
        readonly System.Windows.Forms.Timer fbTimer = new System.Windows.Forms.Timer { Interval = 2600 };
        readonly ProcessTagsEditor processTags;
        readonly NumericUpDown numWatch;
        readonly ToggleSwitch swRestore, swAutorun, swHideTaskbar, swShowBg, swMute, swSuspend, swListMode, swRemind, swAutoClean, swMemMonitor, swHideMemTray;
        readonly TextBox memoryGames;
        readonly ComboBox cbCleanPct;
        readonly Label lblSaved; // “已自动保存”轻提示：自动保存是隐式行为，需要可见回执
        readonly System.Windows.Forms.Timer savedTimer = new System.Windows.Forms.Timer { Interval = 1800 };
        // 列表模式切换并保存后触发（主页刷新列表用）
        public Action ModeChanged;
        readonly System.Windows.Forms.Timer autoSave = new System.Windows.Forms.Timer { Interval = 700 };
        // ReloadFromCfg 回填控件时抑制自动保存
        bool loading;
        // 构造期当前分组卡片（AddSection 创建）
        readonly TableLayoutPanel form;
        CardTable card;
        Panel scrollPanel; // 竖向滚动容器（原生滚动条被裁到可视区外，由 OverlayScrollBar 代替）
        ToolStripDropDown helpPopup;

        public SettingsPanel(TrayContext owner)
        {
            this.owner = owner;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = Theme.FontBody;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Theme.Bg,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));

            var scroll = new ScrollHostPanel
            {
                AutoScroll = true,
                BackColor = Theme.Bg,
                Padding = new Padding(0),
            };
            scrollPanel = scroll;
            var scrollClip = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, Margin = new Padding(0) };
            var thinBar = new OverlayScrollBar(scrollClip, scroll, p => scroll.AutoScrollPosition = new Point(0, p));
            scroll.ScrollMaybeChanged = thinBar.Sync;
            form = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                BackColor = Theme.Bg,
                Padding = new Padding(22, 12, 22, 4),
                Margin = new Padding(0),
            };
            form.SuspendLayout();
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            scroll.Controls.Add(form);
            // 内容铺满面板时面板自身几乎收不到 WM_PAINT；ScrollControlIntoView 等滚动只体现为内容位移
            form.LocationChanged += (s, e) => thinBar.Sync();
            form.SizeChanged += (s, e) => thinBar.Sync();

            // ---------- 热键 ----------
            AddSection(form, "热键", true,
                "点击热键框后直接按组合键录入，离开输入框即生效。支持 Ctrl / Alt / Shift / Win 组合键。");
            var hotkeyGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Card,
                Margin = new Padding(0, 8, 0, 6),
            };
            for (int i = 0; i < 3; i++) hotkeyGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
            hkHide = new HotkeyBox();
            hkShow = new HotkeyBox();
            hkScale = new HotkeyBox();
            fbHide = MkFeedback();
            fbShow = MkFeedback();
            fbScale = MkFeedback();
            hotkeyGrid.Controls.Add(MkHotkeyCell("隐藏热键", hkHide, fbHide, "一键隐藏：按进程/按勾选窗口隐藏"), 0, 0);
            hotkeyGrid.Controls.Add(MkHotkeyCell("还原热键", hkShow, fbShow, "一键还原：把隐藏的窗口放回原位"), 1, 0);
            hotkeyGrid.Controls.Add(MkHotkeyCell("缩放热键", hkScale, fbScale, "只缩放不隐藏，比例在进程页双击某行设置"), 2, 0);
            AddSpan(form, hotkeyGrid);

            // ---------- 隐藏与还原 ----------
            AddSection(form, "隐藏与还原", false);
            swRestore = AddSwitchRow(form, "退出时自动还原被隐藏的窗口",
                "退出 quickHide 时自动还原所有被隐藏的窗口，防止忘记还原");
            swMute = AddSwitchRow(form, "隐藏时自动静音目标进程",
                "隐藏目标进程时自动将其静音，还原时恢复原音量（个别系统音频组件异常时自动降级为暂停）");
            swSuspend = AddSwitchRow(form, "隐藏时暂停目标进程",
                "隐藏时挂起进程：声音/视频停、省 CPU；还原后恢复。网游（DNF/DNFC 等）会自动跳过挂起，避免冻心跳掉线；这类游戏请用「自动静音」或仅隐藏窗口");
            swHideTaskbar = AddSwitchRow(form, "缩放时隐藏任务栏按钮",
                "窗口缩放的同时隐藏它的任务栏按钮，还原时恢复");

            // ---------- 默认勾选进程 ----------
            AddSection(form, "默认勾选进程", false,
                "手动输入：填写进程名中的关键词，如 DNF；进程名包含关键词即匹配，软件尚未运行也可添加。\n\n从运行进程选择：先启动目标软件，再在下拉列表选择并点击添加；按完整进程名匹配。找不到时点击刷新。\n\n两种规则可以同时保留，均不区分大小写，.exe 后缀可省略。手动输入支持逗号或分号分隔；点击标签上的 × 移除。\n\n进程模式下自动勾选，重启后仍保留；按隐藏热键执行隐藏。主列表手动取消的匹配项会显示为“不勾选”标签，移除该标签即可恢复规则匹配。");
            processTags = new ProcessTagsEditor { Dock = DockStyle.Fill };
            AddSpan(form, processTags);

            // ---------- 列表 ----------
            AddSection(form, "列表", false);
            swListMode = AddSwitchRow(form, "窗口模式（可分别设置每个窗口）",
                "开启后列表按窗口逐个显示（如 Chrome 的多个窗口可分别隐藏/缩放）；关闭则按进程合并显示");
            swShowBg = AddSwitchRow(form, "进程列表同时显示后台/托盘进程",
                "列表同时显示没有可见窗口的后台/托盘程序（默认只显示有窗口的软件）");
            swRemind = AddSwitchRow(form, "操作成功后弹窗提醒",
                "开启：隐藏/还原/缩放/热键换绑成功后在屏幕右下角弹出提示（默认）。关闭：以上提示全部不再弹出，仅换绑时在热键框后短暂显示“设置完成”");

            // ---------- 内存清理 ----------
            AddSection(form, "内存清理", false,
                "清理方式与 Mem Reduct 相同：清空进程工作集、系统文件缓存、修改页列表、低优先级备用列表、注册表缓存，并合并相同内存页。\n\n不清理高优先级备用列表，避免游戏重新读盘卡顿。可随时从托盘菜单「清理内存」或主页底部「内存 xx% · 清理」手动清理。");
            swMemMonitor = AddSwitchRow(form, "开启内存监听",
                "每 3 秒读取一次物理内存占用，用于任务栏数字图标、主页底部百分比和自动清理。关闭后以上功能停止，仍可从托盘菜单手动清理");
            swHideMemTray = AddSwitchRow(form, "隐藏任务栏内存数字图标",
                "开启后不在任务栏显示内存百分比数字图标（内存监听和自动清理照常工作）");
            memoryGames = new TextBox { Width = 210, BackColor = Theme.Card, ForeColor = Theme.Fg, AccessibleName = "游戏进程名" };
            AddRow(form, "游戏进程名", memoryGames, "用逗号分隔完整进程名，如 DNF.exe,DNFC.exe。独立于隐藏名单，留空不监测游戏。仅统计工作集和私有提交，不读取游戏内容。");
            swAutoClean = AddSwitchRow(form, "高占用时仅整理隐藏游戏",
                "连续 10 次达标、游戏已被 quickHide 隐藏至少 30 秒且工作集不小于 512 MB 才尝试整理。前台不整理，单个游戏冷却 15 分钟，收益低延长到 1 小时。不会自动全局清理。");
            cbCleanPct = new FlatComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 100,
                AccessibleName = "自动清理阈值",
                Margin = new Padding(0, 3, 0, 3),
            };
            for (int p = 50; p <= 95; p += 5) cbCleanPct.Items.Add(p + "%");
            AddRow(form, "自动清理阈值", cbCleanPct, "连续 10 次达到该百分比才触发自动清理");

            // ---------- 运行 ----------
            AddSection(form, "运行", false);
            swAutorun = AddSwitchRow(form, "开机自启",
                "登录 Windows 后自动以管理员身份启动 quickHide（计划任务实现，不弹 UAC）");
            var watchRow = new TableLayoutPanel
            {
                ColumnCount = 4,
                RowCount = 1,
                Size = new Size(184, 34),
                Anchor = AnchorStyles.Right,
                BackColor = Theme.Panel,
                Padding = new Padding(3),
                Margin = new Padding(0, 3, 0, 3),
            };
            watchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
            watchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            watchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            watchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
            watchRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            numWatch = new FlatNumericUpDown
            {
                Minimum = 100,
                Maximum = 5000,
                Increment = 100,
                Dock = DockStyle.Fill,
                AccessibleName = "监视间隔（毫秒）",
                Margin = new Padding(2, 7, 0, 0),
            };
            var less = MakeStepButton("−", "减少监视间隔 100 毫秒");
            var more = MakeStepButton("+", "增加监视间隔 100 毫秒");
            less.Click += (s, e) => { numWatch.DownButton(); numWatch.Focus(); };
            more.Click += (s, e) => { numWatch.UpButton(); numWatch.Focus(); };
            less.Enabled = numWatch.Value > numWatch.Minimum;
            numWatch.ValueChanged += (s, e) =>
            {
                less.Enabled = numWatch.Value > numWatch.Minimum;
                more.Enabled = numWatch.Value < numWatch.Maximum;
            };
            numWatch.Enter += (s, e) =>
            {
                watchRow.Invalidate();
                BeginInvoke((Action)(delegate
                {
                    if (!IsDisposed) scroll.ScrollControlIntoView(watchRow);
                }));
            };
            numWatch.Leave += (s, e) => watchRow.Invalidate();
            watchRow.Paint += (s, e) => Theme.PaintField(e.Graphics, watchRow.ClientRectangle,
                watchRow.Parent != null ? watchRow.Parent.BackColor : Theme.Card, Theme.Panel, watchRow.ContainsFocus);
            var watchUnit = new Label
            {
                Text = "毫秒",
                AutoSize = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Margin = new Padding(5, 0, 8, 0),
            };
            watchRow.Controls.Add(less, 0, 0);
            watchRow.Controls.Add(numWatch, 1, 0);
            watchRow.Controls.Add(watchUnit, 2, 0);
            watchRow.Controls.Add(more, 3, 0);
            const string watchTip = "隐藏期间按该间隔检查是否出现新的目标窗口，并自动补藏。范围为 100–5000 毫秒，数值越小补藏越及时。";
            AddRow(form, "监视间隔", watchRow, watchTip);

            // ---------- 底部：自动保存回执 ----------
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Theme.Bg,
                Padding = new Padding(24, 0, 18, 0),
                Margin = new Padding(0),
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var footHint = new Label
            {
                Text = "修改后自动保存并即时生效，无需点保存",
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0),
            };
            lblSaved = new Label
            {
                Text = "✓ 已自动保存",
                AutoSize = true,
                ForeColor = Theme.Ok,
                Font = Theme.FontSmall,
                Anchor = AnchorStyles.Right,
                Visible = false,
                Margin = new Padding(0),
            };
            footer.Controls.Add(footHint, 0, 0);
            footer.Controls.Add(lblSaved, 1, 0);

            root.Controls.Add(scrollClip, 0, 0);
            root.Controls.Add(footer, 0, 1);
            Controls.Add(root);

            // 修改后自动保存（防抖）：开关/热键/监视间隔任一变化，0.7 秒后写盘并立即生效
            processTags.ProcessesChanged += (s, e) =>
            {
                if (loading) return;
                ReadProcessRules();
                QueueAutoSave();
                if (ModeChanged != null) ModeChanged();
            };
            VisibleChanged += (s, e) =>
            {
                if (Visible) ShowProcessRules();
            };
            swRestore.CheckedChanged += (s, e) => QueueAutoSave();
            swAutorun.CheckedChanged += (s, e) => QueueAutoSave();
            swHideTaskbar.CheckedChanged += (s, e) => QueueAutoSave();
            swShowBg.CheckedChanged += (s, e) => QueueAutoSave();
            swListMode.CheckedChanged += (s, e) =>
            {
                if (loading) return;
                // 立即写入内存配置（列表刷新需要读到新模式），持久化由防抖自动保存完成
                owner.cfg.ListMode = swListMode.Checked ? "window" : "process";
                QueueAutoSave();
                if (ModeChanged != null) ModeChanged();
            };
            swMute.CheckedChanged += (s, e) =>
            {
                if (loading) return;
                if (swMute.Checked && swSuspend.Checked)
                {
                    loading = true;
                    try { swSuspend.Checked = false; }
                    finally { loading = false; }
                }
                QueueAutoSave();
            };
            swSuspend.CheckedChanged += (s, e) =>
            {
                if (loading) return;
                if (swSuspend.Checked && swMute.Checked)
                {
                    loading = true;
                    try { swMute.Checked = false; }
                    finally { loading = false; }
                }
                QueueAutoSave();
            };
            swRemind.CheckedChanged += (s, e) => QueueAutoSave();
            swMemMonitor.CheckedChanged += (s, e) => { SyncMemoryControls(); QueueAutoSave(); };
            swHideMemTray.CheckedChanged += (s, e) => QueueAutoSave();
            memoryGames.TextChanged += (s, e) => QueueAutoSave();
            swAutoClean.CheckedChanged += (s, e) => QueueAutoSave();
            cbCleanPct.SelectedIndexChanged += (s, e) => QueueAutoSave();
            numWatch.ValueChanged += (s, e) => QueueAutoSave();
            fbTimer.Tick += (s, e) =>
            {
                fbTimer.Stop();
                fbHide.Visible = fbShow.Visible = fbScale.Visible = false;
            };
            savedTimer.Tick += (s, e) => { savedTimer.Stop(); lblSaved.Visible = false; };
            owner.HotkeysRebound = OnHotkeysRebound;
            hkHide.ComboChanged += (s, e) => QueueAutoSave();
            hkShow.ComboChanged += (s, e) => QueueAutoSave();
            hkScale.ComboChanged += (s, e) => QueueAutoSave();
            // 点击热键框录入期间挂起全局热键：按旧热键不再触发隐藏/还原，而是正常录入
            hkHide.RecordingChanged += (s, e) => OnRecordingChanged();
            hkShow.RecordingChanged += (s, e) => OnRecordingChanged();
            hkScale.RecordingChanged += (s, e) => OnRecordingChanged();
            autoSave.Tick += (s, e) => { autoSave.Stop(); SaveNow(); };
            Application.AddMessageFilter(this); // 录入热键时全局监听“点击了框外”

            ReloadFromCfg();
            FinishCard();
            form.ResumeLayout(false);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            // 父窗体从托盘恢复也会触发；批量处理子控件显隐，避免逐个重算整张表。
            if (form == null) { base.OnVisibleChanged(e); return; }
            form.SuspendLayout();
            try { base.OnVisibleChanged(e); }
            finally { form.ResumeLayout(Visible); }
        }

        void FinishCard()
        {
            if (card == null) return;
            card.ResumeLayout(false);
            card = null;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (scrollPanel != null) Win32.ApplyScrollbarTheme(scrollPanel.Handle);
        }

        // ---------- 布局小工具 ----------

        static int NextRow(TableLayoutPanel t)
        {
            int r = t.RowCount;
            t.RowCount = r + 1;
            t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return r;
        }

        // 行写入当前分组卡片（AddSection 之前写入外层表单）
        TableLayoutPanel Target(TableLayoutPanel form) { return card ?? form; }

        void AddSpan(TableLayoutPanel form, Control c)
        {
            var t = Target(form);
            int r = NextRow(t);
            t.Controls.Add(c, 0, r);
            t.SetColumnSpan(c, t.ColumnCount);
        }

        // 分组：卡片外的小号标题 + 一张磨砂卡片，之后的行都写进这张卡片
        void AddSection(TableLayoutPanel form, string title, bool first, string tip = null)
        {
            FinishCard();
            var head = Theme.MakeSectionLabel(title);
            head.Margin = new Padding(0);
            var caption = WithHelp(head, tip);
            caption.Margin = new Padding(14, first ? 4 : 0, 0, 6);
            form.Controls.Add(caption, 0, NextRow(form));
            card = new CardTable { Dock = DockStyle.Fill, ColumnCount = 2 };
            card.SuspendLayout();
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            card.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            form.Controls.Add(card, 0, NextRow(form));
        }

        Control WithHelp(Label label, string tip)
        {
            if (string.IsNullOrEmpty(tip)) return label;
            var caption = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0),
            };
            label.Anchor = AnchorStyles.Left;
            var help = new Button
            {
                Text = "",
                AccessibleName = label.Text + "说明",
                AccessibleDescription = "点击查看说明，按 Esc 或点击外部关闭",
                AutoSize = false,
                Size = new Size(18, 18),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Cursor = Cursors.Hand,
                Margin = new Padding(5, 0, 0, 0),
                Padding = new Padding(0),
                Anchor = AnchorStyles.Left,
                UseVisualStyleBackColor = false,
            };
            help.FlatAppearance.BorderSize = 0;
            help.FlatAppearance.MouseOverBackColor = Theme.Btn;
            help.FlatAppearance.MouseDownBackColor = Theme.Panel;
            help.Paint += DrawHelpGlyph;
            help.Click += (s, e) => ShowHelp(help, tip);
            caption.Controls.Add(label);
            caption.Controls.Add(help);
            return caption;
        }

        void DrawHelpGlyph(object sender, PaintEventArgs e)
        {
            var button = (Control)sender;
            float diameter = Math.Min(button.ClientSize.Width, button.ClientSize.Height) * 0.62f;
            float centerX = button.ClientSize.Width / 2f;
            float centerY = button.ClientSize.Height / 2f;
            float radius = diameter / 2f;
            float dot = diameter * 0.15f;
            var bounds = new RectangleF(centerX - radius, centerY - radius, diameter, diameter);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(Theme.FgDim, Math.Max(1f, diameter * 0.1f)))
            using (var brush = new SolidBrush(Theme.FgDim))
            {
                e.Graphics.DrawEllipse(pen, bounds);
                e.Graphics.FillEllipse(brush, centerX - dot / 2f, centerY - diameter * 0.22f - dot / 2f, dot, dot);
                e.Graphics.DrawLine(pen, centerX, centerY - diameter * 0.07f, centerX, centerY + diameter * 0.31f);
            }
        }

        // 普通说明不是菜单，不绘制 ToolStrip 默认的矩形边框。
        sealed class HelpRenderer : ToolStripRenderer { }

        void ShowHelp(Control anchor, string text)
        {
            if (helpPopup != null) helpPopup.Dispose();
            helpPopup = CreateHelpPopup(text);
            helpPopup.Show(anchor, new Point(0, anchor.Height + 6));
        }

        static ToolStripDropDown CreateHelpPopup(string text)
        {
            var surface = Color.FromArgb(49, 51, 59);
            int line = Theme.FontBody.Height;
            var content = new Label
            {
                Text = text,
                AutoSize = true,
                MaximumSize = new Size(14 * line, 0),
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                BackColor = surface,
                ForeColor = Color.White,
                Font = Theme.FontBody,
                UseMnemonic = false,
            };
            var host = new ToolStripControlHost(content)
            {
                AutoSize = true,
                Margin = new Padding(0),
                Padding = new Padding(0),
            };
            var popup = new ToolStripDropDown
            {
                Renderer = new HelpRenderer(),
                BackColor = surface,
                Padding = new Padding(line * 3 / 4, line / 2, line * 3 / 4, line / 2),
                DropShadowEnabled = true,
            };
            popup.SizeChanged += (s, e) => Theme.RoundTip((Control)s);
            popup.Items.Add(host);
            Theme.RoundTip(popup);
            return popup;
        }

        // 一行：设置名称与按需查看的说明，右侧控件对齐。
        void AddRow(TableLayoutPanel form, string text, Control right, string tip)
        {
            var lbl = new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = Theme.Fg,
                Margin = new Padding(0),
            };
            var caption = WithHelp(lbl, tip);
            caption.Margin = new Padding(0, 11, 14, 11);
            right.Anchor = AnchorStyles.Right;
            var t = Target(form);
            int r = NextRow(t);
            t.Controls.Add(caption, 0, r);
            t.Controls.Add(right, 1, r);
        }

        Button MakeStepButton(string text, string accessibleName)
        {
            var button = Theme.MakeButton(text, false);
            button.AutoSize = false;
            button.MinimumSize = Size.Empty;
            button.Dock = DockStyle.Fill;
            button.Padding = new Padding(0);
            button.Margin = new Padding(0);
            button.BackColor = Theme.Panel;
            button.FlatAppearance.BorderSize = 0;
            button.AccessibleName = accessibleName;
            button.TabStop = false;
            button.CausesValidation = false;
            return button;
        }

        ToggleSwitch AddSwitchRow(TableLayoutPanel form, string text, string tip)
        {
            var sw = new ToggleSwitch { AccessibleName = text, Margin = new Padding(0, 2, 0, 2) };
            AddRow(form, text, sw, tip);
            return sw;
        }

        // 热键列：标题 + 输入框 + “设置完成”内联提示
        Control MkHotkeyCell(string title, HotkeyBox box, Label feedback, string tip)
        {
            var col = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                BackColor = Theme.Card,
                Margin = new Padding(0, 0, 12, 0),
            };
            col.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            col.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            col.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            var lbl = new Label
            {
                Text = title,
                AutoSize = true,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Margin = new Padding(0),
            };
            var caption = WithHelp(lbl, tip);
            caption.Margin = new Padding(2, 0, 0, 5);
            var line = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Card,
                Margin = new Padding(0),
            };
            // 圆角输入框外壳：TextBox 本身画不了圆角，去掉原生边框后嵌进自绘外壳
            var field = new Panel
            {
                Size = new Size(140, 34),
                Padding = new Padding(8, 8, 8, 4),
                Margin = new Padding(0, 0, 8, 0),
                BackColor = Theme.Card,
            };
            box.BorderStyle = BorderStyle.None;
            box.Dock = DockStyle.Fill;
            box.Margin = new Padding(0);
            field.Controls.Add(box);
            field.Paint += (s, e) => Theme.PaintField(e.Graphics, field.ClientRectangle, Theme.Card, box.BackColor, box.Focused);
            box.BackColorChanged += (s, e) => field.Invalidate();
            box.GotFocus += (s, e) => field.Invalidate();
            box.LostFocus += (s, e) => field.Invalidate();
            field.Click += (s, e) => box.Focus();
            feedback.Margin = new Padding(0, 9, 0, 0);
            line.Controls.Add(field);
            line.Controls.Add(feedback);
            col.Controls.Add(caption, 0, 0);
            col.Controls.Add(line, 0, 1);
            return col;
        }

        Label MkFeedback()
        {
            return new Label
            {
                Text = "设置完成",
                AutoSize = true,
                ForeColor = Theme.Ok,
                Font = Theme.FontSmall,
                Visible = false,
                Margin = new Padding(0),
            };
        }

        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_RBUTTONDOWN = 0x0204;
        const int WM_MBUTTONDOWN = 0x0205;
        const int WM_NCLBUTTONDOWN = 0x00A1;

        // 录入热键期间，点击输入框以外的任何地方（本软件的标签/空白处/开关/标题栏…）
        // 都结束录入并提交换绑；点其他程序窗口由 HomeForm.Deactivate 兜底
        public bool PreFilterMessage(ref Message m)
        {
            try
            {
                if (IsDisposed || !AnyRecording()) return false;
                if (m.Msg != WM_LBUTTONDOWN && m.Msg != WM_RBUTTONDOWN && m.Msg != WM_MBUTTONDOWN && m.Msg != WM_NCLBUTTONDOWN) return false;
                Point p = Cursor.Position;
                if (InBounds(hkHide, p) || InBounds(hkShow, p) || InBounds(hkScale, p)) return false;
                EndAllRecording();
            }
            catch { }
            return false; // 只观察不吞消息，点击照常生效
        }

        bool InBounds(HotkeyBox hk, Point p)
        {
            return hk.RectangleToScreen(hk.ClientRectangle).Contains(p);
        }

        // 任意热键框获得焦点 → 挂起；全部失焦 → 恢复旧热键并立即保存换绑新热键
        void OnRecordingChanged()
        {
            if (AnyRecording()) { owner.SuspendHotkeys(); return; }
            // LostFocus 先于新框 GotFocus 触发：延迟到焦点尘埃落定再处理，避免“恢复又立刻挂起”抖动
            BeginInvoke((Action)(delegate
            {
                if (IsDisposed || AnyRecording()) return;
                autoSave.Stop();       // 取消防抖：离开输入框即刻生效，不再等 0.7 秒
                owner.ResumeHotkeys(); // 先恢复旧热键兜底，保存失败（校验/占用）时仍有热键可用
                SaveNow();
            }));
        }

        bool AnyRecording()
        {
            return hkHide.Recording || hkShow.Recording || hkScale.Recording;
        }

        // 主窗体失活（点击本程序以外的任何窗口）时统一结束录入：
        // LostFocus 在个别失活路径上不可靠，Deactivate 兜底保证取消高亮并提交
        public void EndAllRecording()
        {
            hkHide.EndRecording();
            hkShow.EndRecording();
            hkScale.EndRecording();
        }

        // 关窗前补交仍未失焦提交的热键改动（点 X 关窗不触发 LostFocus），并立即保存
        public void FlushPendingEdits()
        {
            if (IsDisposed) return;
            bool c1 = hkHide.CommitPending();
            bool c2 = hkShow.CommitPending();
            bool c3 = hkScale.CommitPending();
            if (c1 || c2 || c3 || autoSave.Enabled)
            {
                autoSave.Stop();
                SaveNow();
            }
        }

        // “提醒”开关关闭时：换绑成功在对应热键框后显示“设置完成”（开启则 TrayContext 已弹 toast）
        void OnHotkeysRebound(int[] ids)
        {
            if (IsDisposed || owner.cfg.RemindOnRebind) return;
            foreach (int id in ids)
            {
                Label fb = id == 1 ? fbHide : (id == 2 ? fbShow : fbScale); // 1/2/3 = TrayContext 热键槽位
                fb.Visible = true;
            }
            fbTimer.Stop();
            fbTimer.Start();
        }

        // 关窗/销毁时若仍在录入态，确保全局热键恢复
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Application.RemoveMessageFilter(this);
                fbTimer.Dispose();
                savedTimer.Dispose();
                autoSave.Dispose();
                if (helpPopup != null) helpPopup.Dispose();
                owner.ResumeHotkeys();
            }
            base.Dispose(disposing);
        }

        void QueueAutoSave()
        {
            if (loading) return;
            autoSave.Stop();
            autoSave.Start();
        }

        void ShowSavedReceipt()
        {
            if (IsDisposed) return;
            lblSaved.Visible = true;
            savedTimer.Stop();
            savedTimer.Start();
        }

        // 自动保存：写盘 + 重载生效；热键非法时弹窗并回滚显示
        void SaveNow()
        {
            if (loading) return;
            // 正在录入热键时不落盘：交换隐藏/还原热键的中间态（两框相同）不应触发校验回滚，
            // 推迟到录入结束（失焦提交）后再保存
            if (AnyRecording()) { QueueAutoSave(); return; }
            string err = ValidateHotkeys();
            if (err != null)
            {
                MessageBox.Show(this, err, "quickHide",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                ReloadFromCfg(); // 恢复为实际生效的配置显示
                return;
            }
            WriteToCfg();
            try
            {
                Config.WriteCurrent(owner.cfg, owner.cfg.Path);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败：" + ex.Message, "quickHide",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            owner.SyncCfgMTime();
            bool ok = owner.ApplyReload(null);
            if (!ok) ReloadFromCfg(); // 热键注册失败已回退，控件对齐实际生效值
            ShowSavedReceipt();
        }

        // 数字图标与自动清理依赖内存监听：监听关闭时置灰
        void SyncMemoryControls()
        {
            bool on = swMemMonitor.Checked;
            memoryGames.Enabled = swHideMemTray.Enabled = swAutoClean.Enabled = cbCleanPct.Enabled = on;
        }

        void ShowProcessRules()
        {
            var cfg = owner.cfg;
            processTags.SetProcesses(cfg.Processes, cfg.ProcessKeywords, cfg.ProcessExclusions, cfg.ProcessInputMode);
        }

        void ReadProcessRules()
        {
            var cfg = owner.cfg;
            cfg.Processes = processTags.Processes;
            cfg.ProcessKeywords = processTags.ProcessKeywords;
            cfg.ProcessExclusions = processTags.ProcessExclusions;
            cfg.ProcessInputMode = processTags.InputMode;
        }

        public void ReloadFromCfg()
        {
            loading = true;
            try
            {
                ShowProcessRules();
                hkHide.Combo = owner.cfg.HideHotkey;
                hkShow.Combo = owner.cfg.ShowHotkey;
                hkScale.Combo = owner.cfg.ScaleHotkey;
                numWatch.Value = owner.cfg.WatchIntervalMs;
                swRestore.Checked = owner.cfg.RestoreOnExit;
                swAutorun.Checked = TrayContext.AutorunEnabled();
                swHideTaskbar.Checked = owner.cfg.HideTaskbarWhenScaled;
                swShowBg.Checked = owner.cfg.ShowBackgroundProcs;
                swListMode.Checked = (owner.cfg.ListMode == "window");
                swMute.Checked = owner.cfg.MuteOnHide;
                swSuspend.Checked = owner.cfg.SuspendOnHide;
                swRemind.Checked = owner.cfg.RemindOnRebind;
                swMemMonitor.Checked = owner.cfg.MemMonitor;
                swHideMemTray.Checked = owner.cfg.HideMemTray;
                if (memoryGames.Text != owner.cfg.MemoryGames) memoryGames.Text = owner.cfg.MemoryGames;
                swAutoClean.Checked = owner.cfg.AutoCleanMem;
                cbCleanPct.SelectedIndex = (owner.cfg.AutoCleanMemPercent / 5 * 5 - 50) / 5;
                SyncMemoryControls();
            }
            finally
            {
                loading = false;
            }
        }

        // 校验；返回错误信息或 null
        public string ValidateHotkeys()
        {
            string h = hkHide.Combo, s = hkShow.Combo, c = hkScale.Combo;
            if (string.IsNullOrEmpty(h) || string.IsNullOrEmpty(s) || string.IsNullOrEmpty(c))
                return "隐藏、还原、缩放热键都不能为空";
            if (h == s) return "隐藏和还原的热键不能相同";
            if (c == h || c == s) return "缩放热键不能和隐藏/还原热键相同";
            return null;
        }

        public void WriteToCfg()
        {
            // 落盘前从标签编辑器再同步一遍，避免只改开关时沿用被列表刷新误清空的内存清单
            ReadProcessRules();
            owner.cfg.HideHotkey = hkHide.Combo;
            owner.cfg.ShowHotkey = hkShow.Combo;
            owner.cfg.ScaleHotkey = hkScale.Combo;
            owner.cfg.WatchIntervalMs = (int)numWatch.Value;
            owner.cfg.RestoreOnExit = swRestore.Checked;
            owner.cfg.HideTaskbarWhenScaled = swHideTaskbar.Checked;
            // 暂停与静音互斥：暂停优先
            owner.cfg.SuspendOnHide = swSuspend.Checked;
            owner.cfg.MuteOnHide = swSuspend.Checked ? false : swMute.Checked;
            owner.cfg.ShowBackgroundProcs = swShowBg.Checked;
            owner.cfg.ListMode = swListMode.Checked ? "window" : "process";
            owner.cfg.RemindOnRebind = swRemind.Checked;
            owner.cfg.MemMonitor = swMemMonitor.Checked;
            owner.cfg.HideMemTray = swHideMemTray.Checked;
            owner.cfg.MemoryGames = memoryGames.Text.Trim();
            owner.cfg.AutoCleanMem = swAutoClean.Checked;
            if (cbCleanPct.SelectedIndex >= 0) owner.cfg.AutoCleanMemPercent = 50 + cbCleanPct.SelectedIndex * 5;
            if (swAutorun.Checked != TrayContext.AutorunEnabled() &&
                !TrayContext.SetAutorunRegistry(swAutorun.Checked))
            {
                loading = true;
                try { swAutorun.Checked = TrayContext.AutorunEnabled(); }
                finally { loading = false; }
                MessageBox.Show(this, "开机自启设置失败，请重试。", "quickHide",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
