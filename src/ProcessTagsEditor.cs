using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace quickHide
{
    // 手动关键词与运行进程分别保存，标签随容器宽度自动换行。
    class ProcessTagsEditor : UserControl
    {
        readonly TextBox input;
        readonly TableLayoutPanel root, entry;
        readonly Panel inputFrame;
        readonly FlowLayoutPanel tags;
        readonly Label feedback;
        readonly RadioButton manualMode, runningMode;
        readonly ComboBox runningProcesses;
        readonly Button refresh, add;
        readonly List<string> processes = new List<string>();
        readonly List<string> keywords = new List<string>();
        readonly List<string> exclusions = new List<string>();
        bool loading, refreshing;
        public event EventHandler ProcessesChanged;

        public List<string> Processes { get { return new List<string>(processes); } }
        public List<string> ProcessKeywords { get { return new List<string>(keywords); } }
        public List<string> ProcessExclusions { get { return new List<string>(exclusions); } }
        public string InputMode { get { return runningMode.Checked ? "running" : "manual"; } }

        public ProcessTagsEditor()
        {
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = Theme.Bg;
            ForeColor = Theme.Fg;
            Font = Theme.FontBody;
            Margin = new Padding(2, 2, 0, 8);

            root = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(0),
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            for (int i = 0; i < 4; i++) root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var modes = new FlowLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 8),
            };
            manualMode = new RadioButton
            {
                Text = "手动输入（模糊匹配）",
                AutoSize = true,
                Checked = true,
                Margin = new Padding(0, 0, 20, 0),
            };
            runningMode = new RadioButton
            {
                Text = "从运行进程选择",
                AutoSize = true,
                Margin = new Padding(0),
            };
            modes.Controls.Add(manualMode);
            modes.Controls.Add(runningMode);
            entry = new TableLayoutPanel
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0),
            };
            entry.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            entry.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0F));
            entry.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72F));
            entry.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            var entryHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 8, 0) };
            inputFrame = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Panel,
                Padding = new Padding(10, 8, 10, 8),
                Margin = new Padding(0),
            };
            input = new TextBox
            {
                Dock = DockStyle.Fill,
                BackColor = Theme.Panel,
                ForeColor = Theme.Fg,
                BorderStyle = BorderStyle.None,
                MaxLength = 1000,
                AccessibleName = "默认勾选进程关键词",
                AccessibleDescription = "进程名包含关键词时默认勾选；多个关键词可用逗号或分号分隔，按回车添加",
                Margin = new Padding(0),
            };
            input.HandleCreated += (s, e) => SendMessage(input.Handle, 0x1501, IntPtr.Zero, "关键词，如 DNF（匹配包含它的进程名）");
            input.Enter += (s, e) => inputFrame.Invalidate();
            input.Leave += (s, e) => inputFrame.Invalidate();
            input.TextChanged += (s, e) => { feedback.Text = ""; feedback.Visible = false; };
            inputFrame.Paint += (s, e) => ControlPaint.DrawBorder(e.Graphics, inputFrame.ClientRectangle,
                input.Focused ? Theme.Accent : Theme.Border, ButtonBorderStyle.Solid);
            inputFrame.Controls.Add(input);
            runningProcesses = new FlatComboBox
            {
                Dock = DockStyle.Fill,
                DropDownHeight = 260,
                DropDownWidth = 500,
                AutoCompleteSource = AutoCompleteSource.ListItems,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend,
                AccessibleName = "选择正在运行的进程",
                Visible = false,
            };
            entryHost.Controls.Add(inputFrame);
            entryHost.Controls.Add(runningProcesses);
            refresh = Theme.MakeButton("刷新", false);
            refresh.AutoSize = false;
            refresh.Dock = DockStyle.Fill;
            refresh.Margin = new Padding(0, 0, 12, 0);
            refresh.Padding = new Padding(0);
            refresh.Visible = false;
            refresh.AccessibleName = "刷新运行进程列表";
            refresh.Click += (s, e) => RefreshRunningProcesses();
            add = Theme.MakeButton("添加", true);
            add.AutoSize = false;
            add.Dock = DockStyle.Fill;
            add.Margin = new Padding(0);
            add.Padding = new Padding(0);
            add.Click += (s, e) => AddInput();
            input.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter) return;
                e.Handled = e.SuppressKeyPress = true;
                AddInput();
            };
            entry.Controls.Add(entryHost, 0, 0);
            entry.Controls.Add(refresh, 1, 0);
            entry.Controls.Add(add, 2, 0);
            tags = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Margin = new Padding(0, 10, 0, 0),
            };
            tags.SizeChanged += (s, e) =>
            {
                foreach (Control tag in tags.Controls)
                    tag.MaximumSize = new Size(Math.Max(100, tags.ClientSize.Width - 8), 0);
            };
            feedback = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                ForeColor = Theme.FgDim,
                Font = Theme.FontSmall,
                Margin = new Padding(0, 4, 0, 0),
            };
            manualMode.CheckedChanged += (s, e) => { if (manualMode.Checked) ChangeMode(); };
            runningMode.CheckedChanged += (s, e) => { if (runningMode.Checked) ChangeMode(); };
            VisibleChanged += (s, e) => { if (Visible && runningMode.Checked) RefreshRunningProcesses(); };
            root.Controls.Add(modes, 0, 0);
            root.Controls.Add(entry, 0, 1);
            root.Controls.Add(tags, 0, 2);
            root.Controls.Add(feedback, 0, 3);
            Controls.Add(root);
            RenderTags();
        }

        // 按实际可用宽度测量标签换行，避免容器重复预留高度。
        public override Size GetPreferredSize(Size proposedSize)
        {
            if (root == null) return base.GetPreferredSize(proposedSize);
            int width = proposedSize.Width > 0 ? proposedSize.Width : Width;
            return root.GetPreferredSize(new Size(Math.Max(1, width), 0));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (runningMode.Checked) RefreshRunningProcesses();
        }

        public void SetProcesses(IEnumerable<string> names, IEnumerable<string> terms, IEnumerable<string> excludedNames, string mode)
        {
            loading = true;
            try
            {
                var oldProcesses = new List<string>(processes);
                var oldKeywords = new List<string>(keywords);
                var oldExclusions = new List<string>(exclusions);
                processes.Clear();
                keywords.Clear();
                exclusions.Clear();
                foreach (string name in excludedNames)
                {
                    string normalized = Config.NormProc(name);
                    if (normalized.Length != 0 && !exclusions.Contains(normalized)) exclusions.Add(normalized);
                }
                foreach (string name in names)
                {
                    string normalized = Config.NormProc(name);
                    if (normalized.Length != 0 && !processes.Contains(normalized)) processes.Add(normalized);
                }
                foreach (string term in terms)
                {
                    string normalized = Config.NormProc(term);
                    if (normalized.Length != 0 && !keywords.Contains(normalized)) keywords.Add(normalized);
                }
                runningMode.Checked = mode == "running";
                manualMode.Checked = !runningMode.Checked;
                // 每次切到设置页都会回填；内容没变就别销毁重建标签按钮（重建会闪浅色底）
                if (!processes.SequenceEqual(oldProcesses) || !keywords.SequenceEqual(oldKeywords)
                    || !exclusions.SequenceEqual(oldExclusions) || tags.Controls.Count == 0 && processes.Count + keywords.Count + exclusions.Count > 0)
                    RenderTags();
            }
            finally { loading = false; }
        }

        void ChangeMode()
        {
            bool running = runningMode.Checked;
            inputFrame.Visible = !running;
            runningProcesses.Visible = refresh.Visible = running;
            entry.ColumnStyles[1].Width = running ? 84F : 0F;
            add.Enabled = !running || !refreshing;
            ShowFeedback(running ? "先启动目标软件，再下拉选择；找不到时点击刷新。" : "进程名包含任一关键词时默认勾选，支持逗号或分号分隔。", false);
            if (running) RefreshRunningProcesses();
            if (!loading) OnProcessesChanged();
        }

        class RunningProcess
        {
            public string Name, Title;
            public override string ToString()
            {
                return Name + ".exe" + (string.IsNullOrEmpty(Title) ? "" : " — " + Title);
            }
        }

        void RefreshRunningProcesses()
        {
            if (refreshing || !IsHandleCreated || IsDisposed) return;
            refreshing = true;
            refresh.Enabled = runningProcesses.Enabled = false;
            if (runningMode.Checked) add.Enabled = false;
            refresh.Text = "扫描中";
            int self;
            using (var p = Process.GetCurrentProcess()) self = p.Id;
            System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                var found = new Dictionary<string, RunningProcess>(StringComparer.OrdinalIgnoreCase);
                bool failed = false;
                try
                {
                    foreach (var p in Process.GetProcesses())
                    using (p)
                    {
                        try
                        {
                            if (p.Id == self || p.Id <= 4) continue;
                            string name = Config.NormProc(p.ProcessName);
                            if (name.Length == 0 || HideEngine.KnownNonSoftwareNames.Contains(name)) continue;
                            string title = "";
                            try { title = p.MainWindowTitle; } catch { }
                            RunningProcess previous;
                            if (!found.TryGetValue(name, out previous) || string.IsNullOrEmpty(previous.Title))
                                found[name] = new RunningProcess { Name = name, Title = title };
                        }
                        catch { } // 进程可能在扫描期间退出或拒绝访问。
                    }
                }
                catch (Exception ex) { failed = true; Program.LogUiError(ex); }
                var items = new List<RunningProcess>(found.Values);
                items.Sort((a, b) =>
                {
                    int byWindow = string.IsNullOrEmpty(a.Title).CompareTo(string.IsNullOrEmpty(b.Title));
                    return byWindow != 0 ? byWindow : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                });
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        if (IsDisposed) return;
                        var selected = runningProcesses.SelectedItem as RunningProcess;
                        runningProcesses.BeginUpdate();
                        try
                        {
                            runningProcesses.Items.Clear();
                            foreach (var item in items)
                            {
                                int index = runningProcesses.Items.Add(item);
                                if (selected != null && selected.Name == item.Name) runningProcesses.SelectedIndex = index;
                            }
                        }
                        finally { runningProcesses.EndUpdate(); }
                        refreshing = false;
                        refresh.Enabled = runningProcesses.Enabled = add.Enabled = true;
                        refresh.Text = "刷新";
                        if (runningMode.Checked)
                            ShowFeedback(failed ? "扫描进程失败，请点击刷新重试。" : items.Count == 0
                                ? "暂未发现可选择的进程，请先启动目标软件后点击刷新。"
                                : "先启动目标软件，下拉选择后点击添加；按完整进程名匹配。", failed);
                    });
                }
                catch (InvalidOperationException) { } // 设置页已关闭，丢弃扫描结果。
            });
        }

        void AddInput()
        {
            if (runningMode.Checked)
            {
                var selected = runningProcesses.SelectedItem as RunningProcess;
                if (selected == null) { ShowFeedback("先从下拉列表选择一个运行中的进程。", true); return; }
                bool wasExcluded = exclusions.Remove(selected.Name);
                if (processes.Contains(selected.Name) && !wasExcluded) { ShowFeedback("这个进程已经在标签中，无需重复添加。", false); return; }
                if (!processes.Contains(selected.Name)) processes.Add(selected.Name);
            }
            else
            {
                string[] names = input.Text.Split(new char[] { ',', '，', ';', '；', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var added = new List<string>();
                foreach (string name in names)
                {
                    string normalized = Config.NormProc(name);
                    if (normalized.Length == 0 || normalized.Length > 200 || normalized.IndexOfAny(new char[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '=' }) >= 0)
                    {
                        ShowFeedback("请输入进程名中的关键词，如 DNF，不要填写路径或通配符。", true);
                        return;
                    }
                    if (!keywords.Contains(normalized) && !added.Contains(normalized)) added.Add(normalized);
                }
                if (names.Length == 0) { ShowFeedback("先输入进程关键词，再点击添加或按回车。", true); return; }
                input.Clear();
                if (added.Count == 0) { ShowFeedback("这个关键词已经在标签中，无需重复添加。", false); return; }
                keywords.AddRange(added);
            }
            RenderTags();
            OnProcessesChanged();
        }

        void ShowFeedback(string text, bool warning)
        {
            feedback.ForeColor = warning ? Theme.Warn : Theme.FgDim;
            feedback.Text = text;
            feedback.Visible = true;
        }

        void RenderTags()
        {
            tags.SuspendLayout();
            while (tags.Controls.Count > 0) tags.Controls[0].Dispose();
            foreach (string name in processes) AddTag(name, processes, "进程：");
            foreach (string keyword in keywords) AddTag(keyword, keywords, "模糊：");
            foreach (string name in exclusions) AddTag(name, exclusions, "不勾选：");
            tags.Visible = processes.Count + keywords.Count + exclusions.Count > 0;
            tags.ResumeLayout();
            feedback.Text = "";
            feedback.Visible = false;
        }

        void AddTag(string name, List<string> source, string prefix)
        {
            string label = prefix + name;
            var tag = Theme.MakeButton(label + "  ×", false);
            tag.AccessibleName = "删除" + label;
            tag.Font = Theme.FontSmall;
            tag.MinimumSize = new Size(0, 28);
            tag.Padding = new Padding(8, 2, 8, 2);
            tag.BackColor = Theme.Panel;
            tag.FlatAppearance.MouseOverBackColor = Theme.Btn;
            tag.FlatAppearance.MouseDownBackColor = Theme.Darken(Theme.Panel, 4);
            tag.AutoEllipsis = true;
            tag.Margin = new Padding(0, 0, 8, 6);
            tag.MaximumSize = new Size(Math.Max(100, ClientSize.Width - 8), 0);
            tag.Click += (s, e) =>
            {
                source.Remove(name);
                RenderTags();
                OnProcessesChanged();
            };
            tags.Controls.Add(tag);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        void OnProcessesChanged()
        {
            if (ProcessesChanged != null) ProcessesChanged(this, EventArgs.Empty);
        }
    }
}
