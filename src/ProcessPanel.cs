// ProcessPanel.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
// 布局：顶部工具栏（状态文案 + 刷新）、中间列表（空态/扫描态都有明确提示）、底部操作说明。
// 列表行为（勾选即生效、双击缩放、窗口模式句柄选择）与原实现保持一致。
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
    class ProcessPanel : UserControl
    {
        readonly TrayContext owner;
        readonly BufferedListView lvProcs;
        const string WindowSelectionHint = "窗口模式：默认进程的窗口会自动勾选；也可手动勾选。取消勾选不会还原窗口。右键可添加默认进程或缩放";

        // 列表行身份：进程模式只有 ProcName；窗口模式带 Hwnd，便于右键与默认进程联动
        sealed class ListRow
        {
            public readonly bool IsWindow;
            public readonly IntPtr Hwnd;
            public readonly string ProcName;
            public ListRow(string procName) { IsWindow = false; Hwnd = IntPtr.Zero; ProcName = procName ?? ""; }
            public ListRow(IntPtr hwnd, string procName) { IsWindow = true; Hwnd = hwnd; ProcName = procName ?? ""; }
        }

        static ListRow RowOf(ListViewItem it)
        {
            return it == null ? null : it.Tag as ListRow;
        }
        readonly ImageList iconList = new ImageList { ImageSize = new Size(18, 24), ColorDepth = ColorDepth.Depth32Bit };
        readonly Dictionary<string, int> iconCache = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly System.Windows.Forms.Timer autoSave;
        readonly System.Windows.Forms.Timer targetWatch = new System.Windows.Forms.Timer { Interval = 1000 };
        bool checkingTargets;
        string targetSnapshot;
        // 程序化渲染时不处理勾选事件。
        bool suppressItemAction;
        // 用户选择由托盘宿主持有，刷新或重新打开主页时仍保留。
        WindowTargetSelection WindowTargets { get { return owner.windowTargets; } }
        readonly Label lblTip, lblEmpty, lblFoot;
        readonly Button btnRefresh;
        bool scanning;
        int scanSeq;
        int suppressGen; // 列表刷新代数：推迟解除 ItemChecked 抑制时丢弃过期回调
        List<string> pendingProcesses;
        // 不在列表里的配置目标仍保留（例如未运行或不符合当前显示筛选）。
        readonly HashSet<string> preservedProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public ProcessPanel(TrayContext owner)
        {
            this.owner = owner;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = Theme.FontBody;

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Theme.Bg,
                Padding = new Padding(20, 14, 20, 10),
                Margin = new Padding(0),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 工具栏
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F)); // 列表
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));      // 说明

            // ---- 工具栏：左侧状态文案（可换行），右侧刷新按钮 ----
            var bar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Theme.Bg,
                Margin = new Padding(0, 0, 0, 10),
            };
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            lblTip = new Label
            {
                Text = "",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Theme.FgDim,
                Font = Theme.FontBody,
                Margin = new Padding(0, 0, 12, 0),
            };
            btnRefresh = Theme.MakeButton("刷新", false);
            btnRefresh.MinimumSize = new Size(76, 28);
            btnRefresh.Margin = new Padding(0, 0, 0, 0);
            btnRefresh.Anchor = AnchorStyles.Right;
            btnRefresh.Click += (s, e) => { if (!scanning) ReloadView(); };
            bar.Controls.Add(lblTip, 0, 0);
            bar.Controls.Add(btnRefresh, 1, 0);

            var listHost = new GlassCard
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(6, 4, 4, 8),
            };
            var listClip = new Panel { Dock = DockStyle.Fill, BackColor = Theme.ListBg, Margin = new Padding(0) };
            listHost.Controls.Add(listClip);
            lvProcs = new BufferedListView
            {
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                BackColor = Theme.ListBg,
                ForeColor = Theme.Fg,
                BorderStyle = BorderStyle.None,
                Font = Theme.FontBody,
                HideSelection = false,
                Margin = new Padding(0),
            };
            var listBar = new OverlayScrollBar(listClip, lvProcs, p => OverlayScrollBar.ScrollListView(lvProcs, p))
            {
                TopInset = lvProcs.HeaderHeight,
            };
            lvProcs.ScrollMaybeChanged = listBar.Sync;
            lvProcs.SmallImageList = iconList;
            lvProcs.Columns.Add("软件名称", 190); // 图标显示在名称文本左侧；勾选目标仍按内部进程名
            lvProcs.Columns.Add("窗口标题", 300);
            lvProcs.Columns.Add("软件地址", 230);
            lvProcs.Columns.Add("大小%", 64, HorizontalAlignment.Right);
            // 列宽按控件实际宽度重算：标题列吃掉剩余宽度，杜绝"右侧留白 + 横向滚动条"
            lvProcs.Resize += (s, e) => FitColumns();
            lvProcs.DoubleClick += (s, e) =>
            {
                if (scanning || lvProcs.SelectedItems.Count == 0) return;
                OpenScaleDialog(lvProcs.SelectedItems[0]);
            };
            lvProcs.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                ListViewHitTestInfo hit = lvProcs.HitTest(e.Location);
                if (hit.Item == null) return;
                lvProcs.SelectedItems.Clear();
                hit.Item.Selected = true;
                hit.Item.Focused = true;
            };
            var ctx = new ContextMenuStrip();
            ctx.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
            ctx.ShowImageMargin = false;
            ctx.Font = Theme.FontBody;
            var miAddDefault = new ToolStripMenuItem("添加到默认进程");
            miAddDefault.ForeColor = Theme.Fg;
            miAddDefault.Click += (s, e) => AddSelectedToDefaultProcess();
            var miScale = new ToolStripMenuItem("缩放…");
            miScale.ForeColor = Theme.Fg;
            miScale.Click += (s, e) =>
            {
                if (scanning || lvProcs.SelectedItems.Count == 0) return;
                OpenScaleDialog(lvProcs.SelectedItems[0]);
            };
            ctx.Items.Add(miAddDefault);
            ctx.Items.Add(miScale);
            ctx.Opening += (s, e) =>
            {
                if (scanning || lvProcs.SelectedItems.Count == 0) { e.Cancel = true; return; }
                var row = RowOf(lvProcs.SelectedItems[0]);
                miAddDefault.Enabled = row != null && row.ProcName.Length > 0;
                miScale.Enabled = row != null;
            };
            lvProcs.ContextMenuStrip = ctx;
            // 扫描时保留列表的深色外观，只阻止修改旧快照的勾选。
            lvProcs.ItemCheck += (s, e) =>
            {
                if (scanning && !suppressItemAction) e.NewValue = e.CurrentValue;
            };
            lvProcs.ItemChecked += (s, e) =>
            {
                if (suppressItemAction || scanning) return;
                var row = RowOf(e.Item);
                if (row == null) return;
                if (owner.cfg.ListMode == "window")
                {
                    // 窗口模式：勾选记录句柄；取消勾选会 opt-out，避免被默认进程规则再次勾上
                    WindowTargets.SetChecked(row.Hwnd, e.Item.Checked);
                    return;
                }
                string name = row.ProcName;
                var exclusions = new List<string>(owner.cfg.ProcessExclusions);
                exclusions.Remove(name);
                if (!e.Item.Checked && owner.cfg.MatchesProcessKeyword(name)) exclusions.Add(name);
                owner.cfg.ProcessExclusions = exclusions;
                owner.cfg.Processes = CollectProcessChecks();
                pendingProcesses = owner.cfg.Processes;
                autoSave.Stop();
                autoSave.Start();
            };

            // 空态提示叠放在列表容器内，避免 TableLayoutPanel 把同格控件挤到下一行。
            lblEmpty = new Label
            {
                Text = "暂无可显示的软件\r\n启动目标软件后点击右上角「刷新」",
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = Theme.FgDim,
                BackColor = Theme.ListBg,
                Font = Theme.FontBody,
                Visible = false,
            };
            listClip.Controls.Add(lblEmpty);
            lblEmpty.BringToFront();
            listClip.Layout += (s, e) =>
            {
                // 让出列头，空态始终在列表内容区内居中。
                lblEmpty.SetBounds(0, lvProcs.HeaderHeight, listClip.ClientSize.Width,
                    Math.Max(0, listClip.ClientSize.Height - lvProcs.HeaderHeight));
            };

            lblFoot = new Label
            {
                Text = "勾选即时生效并自动保存 · 右键可添加默认进程或缩放 · 双击也可缩放 · 隐藏期间会自动补藏新窗口",
                AutoSize = true,
                Dock = DockStyle.Fill,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Margin = new Padding(2, 8, 0, 0),
            };

            root.Controls.Add(bar, 0, 0);
            root.Controls.Add(listHost, 0, 1);
            root.Controls.Add(lblFoot, 0, 2);
            Controls.Add(root);

            autoSave = new System.Windows.Forms.Timer { Interval = 700 };
            autoSave.Tick += (s, e) =>
            {
                autoSave.Stop();
                PersistChecks();
            };

            targetWatch.Tick += (s, e) => CheckTargetProcesses();
            targetWatch.Start();
            OnHandleReady();
        }

        // 只探测已配置目标的进程身份/主窗口变化；发生变化才重新提取路径和图标。
        void CheckTargetProcesses()
        {
            if (!Visible || !IsHandleCreated || IsDisposed || scanning || checkingTargets || owner.cfg.ListMode == "window") return;
            var configured = owner.cfg.Processes;
            var keywords = owner.cfg.ProcessKeywords;
            var exclusions = owner.cfg.ProcessExclusions;
            var targets = new Config { Processes = configured, ProcessKeywords = keywords, ProcessExclusions = exclusions };
            if (configured.Count == 0 && keywords.Count == 0) { targetSnapshot = null; return; }
            checkingTargets = true;
            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                string snapshot = null;
                try
                {
                    var identities = new List<string>();
                    foreach (var p in Process.GetProcesses())
                    using (p)
                    {
                        try
                        {
                            string name = p.ProcessName;
                            if (targets.MatchesProcess(name))
                                identities.Add(name.ToLowerInvariant() + ":" + p.Id + ":" + p.MainWindowHandle.ToInt64());
                        }
                        catch { }
                    }
                    identities.Sort(StringComparer.Ordinal);
                    snapshot = string.Join(";", identities.ToArray());
                }
                catch (Exception ex) { Program.LogUiError(ex); }
                PostScanResult(() =>
                {
                    checkingTargets = false;
                    if (IsDisposed || !Visible || owner.cfg.ListMode == "window" || !ReferenceEquals(configured, owner.cfg.Processes)
                        || !ReferenceEquals(keywords, owner.cfg.ProcessKeywords) || !ReferenceEquals(exclusions, owner.cfg.ProcessExclusions) || snapshot == null) return;
                    if (scanning || snapshot == targetSnapshot) return;
                    targetSnapshot = snapshot;
                    ReloadView();
                });
            });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                autoSave.Stop();
                if (pendingProcesses != null) PersistChecks();
                targetWatch.Dispose();
                autoSave.Dispose();
                iconList.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            OnHandleReady();
        }

        void OnHandleReady()
        {
            if (lvProcs != null && autoSave != null && IsHandleCreated)
            {
                FitColumns();
                ReloadView();
            }
        }

        // 名称/地址/大小列固定，标题列吃掉剩余宽度；窗口变宽变窄都不会留白或出现横向滚动条
        void FitColumns()
        {
            if (lvProcs == null || lvProcs.Columns.Count < 4) return;
            int total = lvProcs.ClientSize.Width - 6; // 减去边框与列间余量，避免刚好等于客户区而触发横向滚动条
            if (total <= 0) return;
            int title = total - (190 + 230 + 64);
            lvProcs.Columns[1].Width = Math.Max(120, title);
        }

        // 按配置的列表粒度刷新面板，并同步顶部提示文案
        public void ReloadView()
        {
            if (!IsHandleCreated || IsDisposed || Disposing) return;
            if (owner.cfg.ListMode == "window") LoadWindowList();
            else ReloadFromCfg();
        }

        public int CheckedCount { get { return lvProcs.CheckedItems.Count; } }

        // 窗口模式：勾选行的窗口句柄；非窗口模式返回 null
        public List<IntPtr> GetCheckedWindowHandles()
        {
            if (owner.cfg.ListMode != "window") return null;
            return WindowTargets.Snapshot();
        }

        // 清掉失效的勾选目标（窗口已关闭/重建，句柄不再有效）
        public void RemoveWindowTargets(List<long> keys)
        {
            if (keys == null) return;
            foreach (long k in keys) WindowTargets.Remove(k);
        }

        public Dictionary<string, int> GetScaleMap()
        {
            // 保留配置里已有、但当前未出现在列表中的进程比例
            var map = new Dictionary<string, int>(owner.cfg.Scale, StringComparer.OrdinalIgnoreCase);
            foreach (ListViewItem it in lvProcs.Items)
            {
                var row = RowOf(it);
                if (row == null || row.ProcName.Length == 0) continue;
                string n = Config.NormProc(row.ProcName);
                int v;
                if (!int.TryParse(it.SubItems[3].Text, out v)) continue;
                if (v >= 25 && v < 100) map[n] = v;
                else map.Remove(n);
            }
            return map;
        }

        void AddSelectedToDefaultProcess()
        {
            if (scanning || lvProcs.SelectedItems.Count == 0) return;
            var row = RowOf(lvProcs.SelectedItems[0]);
            if (row == null || row.ProcName.Length == 0) return;
            owner.AddDefaultProcess(row.ProcName);
        }

        void OpenScaleDialog(ListViewItem it)
        {
            var row = RowOf(it);
            if (row == null) return;
            if (row.IsWindow)
            {
                IntPtr hwnd = row.Hwnd;
                int curW = owner.engine.GetWindowScalePct(hwnd);
                Size baseSize;
                if (!owner.engine.TryGetScaleBase(hwnd, out baseSize)) baseSize = Size.Empty;
                using (var dlg = new ScaleDialog(it.Text, curW, baseSize))
                {
                    if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                    int pct = dlg.Percent;
                    owner.engine.ScaleWindowEntry(hwnd, pct);
                    it.SubItems[3].Text = pct.ToString();
                    owner.ShowTip(pct >= 100
                        ? string.Format("已恢复 \"{0}\" 的原始大小", it.Text)
                        : string.Format("已把 \"{0}\" 缩放为 {1}%", it.Text, pct), false);
                }
                return;
            }
            string name = row.ProcName;
            int cur;
            if (!int.TryParse(it.SubItems[3].Text, out cur)) cur = 100;
            using (var dlg = new ScaleDialog(name, cur))
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.OK) return;
                int pct = dlg.Percent;
                int n = owner.ApplyScaleImmediate(name, pct);
                it.SubItems[3].Text = pct.ToString();
                if (pct >= 100)
                    owner.ShowTip(n > 0
                        ? string.Format("已恢复 {0} 的 {1} 个窗口原始大小", name, n)
                        : string.Format("{0} 当前没有可见窗口，已清除缩放设置", name), false);
                else
                    owner.ShowTip(n > 0
                        ? string.Format("已把 {0} 的 {1} 个窗口缩放为 {2}%", name, n, pct)
                        : string.Format("{0} 当前没有可见窗口；隐藏的窗口会在还原时按 {1}% 显示", name, pct), false);
            }
        }

        public List<string> GetCheckedProcesses()
        {
            return owner.cfg.Processes;
        }

        List<string> CollectProcessChecks()
        {
            var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ListViewItem it in lvProcs.Items)
            {
                var row = RowOf(it);
                if (row != null && row.ProcName.Length > 0) listed.Add(row.ProcName);
            }
            var list = new List<string>();
            foreach (ListViewItem it in lvProcs.CheckedItems)
            {
                var row = RowOf(it);
                if (row == null) continue;
                string name = row.ProcName;
                // 关键词自动命中的行不固化为完整名称，否则删除关键词后仍会继续勾选。
                if (owner.cfg.Processes.Contains(name) || !owner.cfg.MatchesProcessKeyword(name)) list.Add(name);
            }
            foreach (string n in preservedProcs)
                if (!list.Contains(n)) list.Add(n);
            // 列表里暂时没有的已配置完整进程名（重启后未启动/无窗口）必须保留，
            // 否则刷新时的 ItemChecked 会把默认进程写成空并落盘，导致隐藏失效。
            foreach (string n in owner.cfg.Processes)
                if (!listed.Contains(n) && !list.Contains(n)) list.Add(n);
            return list;
        }

        int BeginScan(string message)
        {
            scanning = true;
            lvProcs.UseWaitCursor = true;
            lblTip.Text = message;
            lblTip.ForeColor = Theme.Accent;
            btnRefresh.Enabled = false;
            btnRefresh.Text = "刷新中…";
            return ++scanSeq;
        }

        void EndScan()
        {
            scanning = false;
            lvProcs.UseWaitCursor = false;
            lblTip.ForeColor = Theme.FgDim;
            btnRefresh.Enabled = true;
            btnRefresh.Text = "刷新";
            UpdateEmptyState();
        }

        // 空列表时给出一句"接下来该做什么"，而不是留一片空白
        void UpdateEmptyState()
        {
            bool empty = lvProcs.Items.Count == 0;
            lblEmpty.Visible = empty;
            if (empty) lblEmpty.BringToFront();
        }

        void PostScanResult(Action render)
        {
            try { BeginInvoke(render); }
            catch (InvalidOperationException) { } // 窗口已关闭，丢弃扫描结果
        }

        void ReloadFromCfg()
        {
            int seq = BeginScan("正在扫描进程，请稍候…");
            bool showBackground = owner.cfg.ShowBackgroundProcs;
            string winDir = Path.GetDirectoryName(Environment.SystemDirectory) ?? "C:\\WINDOWS";
            int self;
            using (var p = Process.GetCurrentProcess()) self = p.Id;

            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                var rows = new Dictionary<string, ProcRow>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var p in Process.GetProcesses())
                    using (p)
                    {
                        string name, title = null, path = null;
                        bool hasWindow = false;
                        try
                        {
                            if (p.Id == self) continue;
                            name = p.ProcessName.ToLowerInvariant();
                        }
                        catch (InvalidOperationException) { continue; }
                        if (HideEngine.KnownNonSoftwareNames.Contains(name)) continue;
                        try
                        {
                            title = p.MainWindowTitle;
                            hasWindow = p.MainWindowHandle != IntPtr.Zero || !string.IsNullOrEmpty(title);
                        }
                        catch { }
                        if (!hasWindow && !showBackground) continue;
                        ProcRow previous;
                        if (rows.TryGetValue(name, out previous) && (previous.HasWindow || !hasWindow)) continue;
                        // 受保护进程（带反作弊的网游等）MainModule 不可读，由 ProcessPath 兜底
                        path = ProcessPath.Get((uint)p.Id);
                        if (!string.IsNullOrEmpty(path) && IsSystemProcessPath(path, winDir)) continue;
                        if (!hasWindow) title = "(后台/托盘进程)";
                        else if (string.IsNullOrEmpty(title)) title = "(无标题窗口)";
                        string displayName = HideEngine.GetDisplayName(name, hasWindow ? title : null, path);
                        if (previous != null && previous.Icon != null) previous.Icon.Dispose();
                        rows[name] = new ProcRow(name, displayName, title, path, hasWindow, ExtractIconCopy(path));
                    }
                }
                catch (Exception ex) { Program.LogUiError(ex); }
                var sortedRows = new List<ProcRow>(rows.Values);
                sortedRows.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));

                PostScanResult(() =>
                {
                    if (seq != scanSeq || owner.cfg.ListMode == "window") return;
                    RenderProcList(sortedRows);
                });
            });
        }

        // UI 线程：渲染进程模式列表，以当前配置为准（避免扫描覆盖刚重载的目标）。
        void RenderProcList(List<ProcRow> rows)
        {
            suppressItemAction = true;
            lvProcs.BeginUpdate();
            try
            {
                preservedProcs.Clear();
                preservedProcs.UnionWith(owner.cfg.Processes);
                lvProcs.Items.Clear();
                foreach (var row in rows)
                {
                    preservedProcs.Remove(row.Name);
                    bool check = owner.cfg.MatchesProcess(row.Name);
                    var item = new ListViewItem(row.DisplayName) { Tag = new ListRow(row.Name), Checked = check };
                    item.ImageIndex = IconIndexFor(row.Path, row.Icon);
                    item.SubItems.Add(row.Title);
                    item.SubItems.Add(row.Path ?? "");
                    item.SubItems.Add(owner.cfg.GetScale(row.Name).ToString());
                    lvProcs.Items.Add(item);
                }
                // 已配置但当前扫不到的完整进程名（开机后尚未启动 / 仅托盘无窗口）：仍显示为已勾选
                foreach (string name in new List<string>(preservedProcs))
                {
                    preservedProcs.Remove(name);
                    var item = new ListViewItem(name) { Tag = new ListRow(name), Checked = true, ForeColor = Theme.FgDim };
                    item.SubItems.Add("(未运行或无可见窗口)");
                    item.SubItems.Add("");
                    item.SubItems.Add(owner.cfg.GetScale(name).ToString());
                    lvProcs.Items.Add(item);
                }
                int offline = 0;
                foreach (ListViewItem it in lvProcs.Items)
                    if (it.SubItems.Count > 1 && it.SubItems[1].Text.StartsWith("(未运行", StringComparison.Ordinal)) offline++;
                lblTip.Text = offline > 0
                    ? string.Format("已发现 {0} 个软件（含 {1} 个已配置但未出现在前台的目标）：勾选后按隐藏热键执行", lvProcs.Items.Count, offline)
                    : string.Format("已发现 {0} 个软件：勾选选择目标，按隐藏热键执行；双击某行设置缩放", lvProcs.Items.Count);
                FitColumns(); // 竖向滚动条出现后客户区变窄，重新分配标题列宽度
            }
            finally
            {
                lvProcs.EndUpdate();
                // Clear/Add 可能在 EndUpdate 之后才投递 ItemChecked；推迟解除抑制，避免把默认进程写成空清单
                int gen = ++suppressGen;
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || gen != suppressGen) return;
                    suppressItemAction = false;
                    EndScan();
                });
            }
        }

        // 扫描结果行（工作线程产出 → UI 线程渲染）
        class WindowItem
        {
            public IntPtr Hwnd;
            public string ProcName;
            public string DisplayName, Title, Path;
            public int Scale = 100;
            public bool Hidden;
            public Bitmap Icon; // 工作线程预提取的图标副本
        }

        // 窗口模式数据源（异步）：枚举/MainModule/图标提取都可能被杀软或受保护进程拖慢，绝不能在 UI 线程做
        void LoadWindowList()
        {
            int seq = BeginScan("正在扫描窗口，请稍候…");

            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                var items = new List<WindowItem>();
                try
                {
                    foreach (var w in owner.engine.EnumWindowRows())
                    {
                        items.Add(new WindowItem
                        {
                            Hwnd = w.Hwnd,
                            ProcName = w.ProcName,
                            DisplayName = w.DisplayName,
                            Title = w.Title,
                            Path = w.Path,
                            Hidden = w.Hidden,
                            Scale = owner.engine.GetWindowScalePct(w.Hwnd),
                            Icon = ExtractIconCopy(w.Path),
                        });
                    }
                }
                catch (Exception ex) { Program.LogUiError(ex); }

                PostScanResult(() => RenderWindowList(seq, items));
            });
        }

        // UI 线程：渲染扫描结果
        void RenderWindowList(int seq, List<WindowItem> items)
        {
            if (seq != scanSeq || owner.cfg.ListMode != "window") return;
            WindowTargets.Snapshot(); // 只清理确认失效的身份，不以扫描中缺席作为取消勾选。
            suppressItemAction = true;
            lvProcs.BeginUpdate();
            try
            {
                lvProcs.Items.Clear();
                int autoChecked = 0;
                lblTip.Text = items.Count == 0
                    ? "暂未发现可操作的软件窗口，请先启动目标软件后点击刷新"
                    : WindowSelectionHint;
                foreach (var w in items)
                {
                    // 设置中的默认进程/关键词 → 自动勾选对应窗口（用户手动取消的除外）
                    if (owner.cfg.MatchesProcess(w.ProcName))
                    {
                        WindowTargets.EnsureDefault(w.Hwnd);
                        autoChecked++;
                    }
                    var it = new ListViewItem(w.DisplayName); // 图标显示在软件名文本左侧
                    it.ImageIndex = IconIndexFor(w.Path, w.Icon);
                    it.SubItems.Add(w.Title);
                    it.SubItems.Add(w.Path ?? "");
                    it.SubItems.Add(w.Scale.ToString());
                    it.Tag = new ListRow(w.Hwnd, w.ProcName);
                    it.Checked = WindowTargets.Contains(w.Hwnd);
                    lvProcs.Items.Add(it);
                }
                if (items.Count > 0 && autoChecked > 0)
                    lblTip.Text = WindowSelectionHint + " · 已按默认进程自动勾选匹配窗口";
            }
            finally
            {
                lvProcs.EndUpdate();
                int gen = ++suppressGen;
                BeginInvoke((Action)delegate
                {
                    if (IsDisposed || gen != suppressGen) return;
                    suppressItemAction = false;
                    EndScan();
                });
                FitColumns();
            }
        }

        class ProcRow
        {
            public readonly string Name, Title, Path;
            public readonly string DisplayName;
            public readonly Bitmap Icon;
            public readonly bool HasWindow;
            public ProcRow(string name, string displayName, string title, string path, bool hasWindow, Bitmap icon)
            {
                Name = name; DisplayName = displayName; Title = title; Path = path; HasWindow = hasWindow; Icon = icon;
            }
        }

        static bool IsSystemProcessPath(string path, string winDir)
        {
            return HideEngine.IsSystemProcessPath(path, winDir);
        }

        // 工作线程：提取图标副本（ExtractAssociatedIcon 可能对网络路径/被占文件挂起，绝不能在 UI 线程调）
        Bitmap ExtractIconCopy(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return SystemIcons.Application.ToBitmap();
                using (var ic = Icon.ExtractAssociatedIcon(path))
                {
                    if (ic != null) return ic.ToBitmap();
                }
                return SystemIcons.Application.ToBitmap();
            }
            catch { return SystemIcons.Application.ToBitmap(); }
        }

        // 取进程图标索引（按 exe 路径缓存；读不到的用通用图标）
        // 图标按列表行高居中留白，行距更松、更好扫读（直接塞 16px 会被拉伸变形）
        int IconIndexFor(string path, Bitmap preExtracted = null)
        {
            string key = string.IsNullOrEmpty(path) ? "" : path.ToLowerInvariant();
            int idx;
            if (iconCache.TryGetValue(key, out idx))
            {
                if (preExtracted != null) preExtracted.Dispose();
                return idx;
            }
            Image img = preExtracted;
            bool owned = preExtracted == null;
            if (img == null)
            {
                try
                {
                    if (string.IsNullOrEmpty(path)) img = SystemIcons.Application.ToBitmap();
                    else img = Icon.ExtractAssociatedIcon(path).ToBitmap();
                }
                catch { img = SystemIcons.Application.ToBitmap(); }
            }
            using (Bitmap cell = FitCell(img))
            {
                iconList.Images.Add(key, cell);
            }
            if (preExtracted != null) preExtracted.Dispose();
            else if (owned && img != null) img.Dispose();
            idx = iconList.Images.Count - 1;
            iconCache[key] = idx;
            return idx;
        }

        Bitmap FitCell(Image src)
        {
            var cell = new Bitmap(iconList.ImageSize.Width, iconList.ImageSize.Height);
            using (var g = Graphics.FromImage(cell))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                float scale = Math.Min(1F, Math.Min(
                    (float)cell.Width / Math.Max(1, src.Width),
                    (float)cell.Height / Math.Max(1, src.Height)));
                int w = Math.Max(1, (int)Math.Round(src.Width * scale));
                int h = Math.Max(1, (int)Math.Round(src.Height * scale));
                g.DrawImage(src, (cell.Width - w) / 2, (cell.Height - h) / 2, w, h);
            }
            return cell;
        }

        // 勾选变化（防抖后）：写回内存配置并持久化到 ini（勾选立即生效）
        void PersistChecks()
        {
            var pending = pendingProcesses;
            pendingProcesses = null;
            if (!ReferenceEquals(pending, owner.cfg.Processes)) return;
            try
            {
                Config.WriteCurrent(owner.cfg, owner.cfg.Path);
                owner.SyncCfgMTime();
            }
            catch { }
        }
    }

    // ---------- 窗口缩放弹窗 ----------
}
