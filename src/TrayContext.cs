// TrayContext.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace quickHide
{
// ---------- 托盘宿主 ----------

public class TrayContext : ApplicationContext
{
    internal readonly Config cfg;
    internal readonly HideEngine engine;
    internal readonly WindowTargetSelection windowTargets = new WindowTargetSelection();
    readonly HotkeyWindow hotwin;
    readonly NotifyIcon tray;
    readonly NotifyIcon memTray;
    Icon memTrayIcon;
    int lastMemTrayKey = -1;
    readonly System.Windows.Forms.Timer watcher;
    readonly System.Windows.Forms.Timer memTimer;
    readonly AutoCleanPolicy autoClean = new AutoCleanPolicy();
    GameMemoryMonitor games = new GameMemoryMonitor();
    internal string GameSummary, GameDetails;
    volatile int memoryVersion;
    bool sampling;
    TimeSpan nextSample;
    readonly Stopwatch memoryClock = Stopwatch.StartNew();
    ToolStripMenuItem miHide, miShow, miAutorun;
    HomeForm home;
    volatile bool exiting;
    internal bool Exiting { get { return exiting; } }
    System.Threading.Tasks.Task actionTail;
    int watcherQueued;
    // 热键槽位当前实际生效的组合（注册失败回退时用）
    readonly Dictionary<int, string> activeHotkeys = new Dictionary<int, string>();
    bool hotkeysSuspended; // 设置页录入热键期间挂起全部全局热键
    // 热键换绑成功后回调（参数=变化的槽位 id：1隐藏/2还原/3缩放）；设置页据此在框后显示“设置完成”
    internal Action<int[]> HotkeysRebound;
    bool appliedHideTaskbarWhenScaled;
    bool appliedShowBackgroundProcs;
    string appliedListMode;
    string pendingUpdateVersion; // 气泡提示的版本号，点击气泡直接打开关于

    const int HOTKEY_ID_HIDE = 1;
    const int HOTKEY_ID_SHOW = 2;
    const int HOTKEY_ID_SCALE = 3;

    public TrayContext(Config cfg, HideEngine engine)
    {
        this.cfg = cfg;
        this.engine = engine;
        appliedHideTaskbarWhenScaled = cfg.HideTaskbarWhenScaled;
        appliedShowBackgroundProcs = cfg.ShowBackgroundProcs;
        appliedListMode = cfg.ListMode;

        hotwin = new HotkeyWindow();
        hotwin.Show();
        hotwin.Hide();
        hotwin.HotkeyPressed += id =>
        {
            if (hotkeysSuspended) return; // 录入态保险（热键已注销，正常不会走到这里）
            if (id == HOTKEY_ID_HIDE) DoHide();
            else if (id == HOTKEY_ID_SHOW) DoShow();
            else if (id == HOTKEY_ID_SCALE) DoScale();
        };
        RegisterHotkeys();
        Program.LogSessionStart(cfg); // 会话头（设备/系统/版本/配置）写运行日志

        engine.ActionDone += (count, isHide) =>
        {
            string msg = isHide
                ? string.Format("已隐藏 {0} 个窗口（{1}）", count, string.Join(", ", cfg.Processes.Concat(cfg.ProcessKeywords.Select(k => "包含 " + k))))
                : string.Format("已还原 {0} 个窗口", count);
            Program.LogRun((isHide ? "隐藏成功：" : "还原成功：") + count + " 个窗口");
            ShowActionTip(msg);
            UpdateMenuState();
        };

        var menu = BuildMenu();
        tray = new NotifyIcon
        {
            Icon = Theme.AppIcon,
            Text = "quickHide - 未隐藏",
            ContextMenuStrip = menu,
            Visible = true,
        };
        // 托盘左键 = 打开主页（Click 事件左右键都会触发，必须用 MouseClick 过滤，否则右键会抢掉菜单）
        tray.MouseClick += (s, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowHome();
        };
        tray.BalloonTipClicked += (s, e) =>
        {
            if (string.IsNullOrEmpty(pendingUpdateVersion)) return;
            pendingUpdateVersion = null;
            ShowAbout();
        };

        // 盾牌旁的内存占用百分比图标（风格对齐 Mem Reduct：绿/琥珀/红数字方块，双击或中键立即清理）
        memTray = new NotifyIcon
        {
            Text = "quickHide 内存",
            ContextMenuStrip = menu,
        };
        memTray.Icon = Theme.AppIcon;
        memTray.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) CleanMemory(); };
        memTray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Middle) CleanMemory(); };
        PromoteTrayIconsAsync();

        engine.StateChanged += UpdateMenuState;

        // 上次异常退出留下的隐藏状态 → 先还原
        if (engine.HiddenCount > 0) DoShow();

        watcher = new System.Windows.Forms.Timer { Interval = Math.Max(100, cfg.WatchIntervalMs) };
        watcher.Tick += (s, e) =>
        {
            if (Interlocked.CompareExchange(ref watcherQueued, 1, 0) == 0
                && !ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        if (!exiting) engine.WatchStep();
                    }
                    catch (Exception ex) { Program.LogUiError(ex); }
                    finally { Interlocked.Exchange(ref watcherQueued, 0); }
                }))
                Interlocked.Exchange(ref watcherQueued, 0);

            // 配置文件被修改后自动重载（无需手动点“重载配置”）
            try
            {
                if (File.GetLastWriteTimeUtc(cfg.Path) != cfg.MTime)
                    ApplyReload("检测到配置修改，已自动重载");
            }
            catch { }
        };
        watcher.Start();

        memTimer = new System.Windows.Forms.Timer { Interval = 3000 };
        memTimer.Tick += (s, e) => RefreshMemory(true);
        ApplyMemorySettings();

        StartUpdateCheck();
        StartShowHomeListener();

        // 等消息循环启动后显示主页，让任务栏查询图标时 UI 线程能够及时响应。
        // 自启路径同步放到主页弹出之后，避免计划任务 COM 查询挡住首屏。
        hotwin.BeginInvoke((Action)ShowHome);
        hotwin.BeginInvoke((Action)RefreshAutorunPath);
    }

    void ApplyMemorySettings()
    {
        if (exiting) return;
        memoryVersion++;
        if (!cfg.MemMonitor)
        {
            games = new GameMemoryMonitor();
            GameSummary = GameDetails = null;
        }
        memTimer.Enabled = cfg.MemMonitor;
        autoClean.ResetSamples();
        if (cfg.MemMonitor) RefreshMemory(false);
        else if (home != null && !home.IsDisposed) home.UpdateMemory(-1);
        memTray.Visible = cfg.MemMonitor && !cfg.HideMemTray;
    }

    // 启动、重载配置只更新显示，不参与自动清理判断。
    void RefreshMemory(bool timerTick, bool manualGame = false)
    {
        int load; ulong avail;
        if (exiting || !cfg.MemMonitor || !MemoryCleaner.TryGetUsage(out load, out avail))
        {
            autoClean.ResetSamples();
            return;
        }
        if (!cfg.HideMemTray) UpdateMemTray(load, avail);
        if (home != null && !home.IsDisposed && home.Visible) home.UpdateMemory(load);
        if (!timerTick && !manualGame) return;
        var now = memoryClock.Elapsed;
        bool pressure = manualGame || (cfg.AutoCleanMem && autoClean.ShouldClean(load, cfg.AutoCleanMemPercent, now));
        if (sampling || (!manualGame && now < nextSample))
        {
            if (manualGame) ShowTip("正在采样，请稍后再试", true);
            return;
        }
        nextSample = now + TimeSpan.FromSeconds(6);
        sampling = true;
        var monitor = games;
        var names = cfg.MemoryGames;
        int version = memoryVersion;
        System.Threading.Tasks.Task.Factory.StartNew(() =>
            monitor.Sample(names, engine, pressure, () => !exiting && version == memoryVersion))
            .ContinueWith(task => {
                sampling = false;
                if (task.IsFaulted) { Program.LogRun("游戏采样失败：" + task.Exception.GetBaseException().Message); return; }
                if (exiting || version != memoryVersion) return;
                if (monitor.Trimmed) autoClean.OnClean(memoryClock.Elapsed);
                GameSummary = monitor.Summary;
                GameDetails = monitor.Details;
                if (home != null && !home.IsDisposed && home.Visible) home.UpdateMemory(load);
                if (monitor.Warning != null) ShowWarn(monitor.Warning);
                else if (manualGame) ShowTip(monitor.Trimmed ? "已整理一个隐藏游戏的工作集" : "未整理：请检查游戏名单、隐藏时长、工作集大小、冷却或访问权限", true);
            }, System.Threading.Tasks.TaskScheduler.FromCurrentSynchronizationContext());
    }

    internal void CleanMemory()
    {
        // 只有用户明确触发时才执行全局深度清理。
        memoryVersion++;
        autoClean.OnClean(memoryClock.Elapsed);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            long freed = MemoryCleaner.Clean();
            if (freed == -1 || exiting) return;
            int load; ulong avail;
            MemoryCleaner.TryGetUsage(out load, out avail);
            string msg = freed == -2
                ? "内存清理失败：需要以管理员身份运行"
                : string.Format("全局清理后可用内存增加 {0} MB，当前占用 {1}%", freed / (1024 * 1024), load);
            Program.LogRun(msg);
            try
            {
                hotwin.BeginInvoke((Action)delegate
                {
                    if (exiting) return;
                    if (cfg.MemMonitor)
                    {
                        if (!cfg.HideMemTray) UpdateMemTray(load, avail);
                        if (home != null && !home.IsDisposed) home.UpdateMemory(load);
                    }
                    if (freed == -2) ShowWarn(msg);
                    else ShowTip(msg, false);
                });
            }
            catch { }
        });
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    void UpdateMemTray(int load, ulong avail)
    {
        int clamped = Math.Min(99, Math.Max(0, load));
        int level = load >= cfg.AutoCleanMemPercent || load >= 90 ? 2 : (load >= 70 ? 1 : 0);
        int key = (clamped << 2) | level;
        if (key != lastMemTrayKey)
        {
            Icon next = BuildMemIcon(clamped, level);
            Icon prev = memTrayIcon;
            memTray.Icon = next;
            memTrayIcon = next;
            lastMemTrayKey = key;
            if (prev != null) prev.Dispose();
        }
        string tip = string.Format("quickHide 内存 {0}%（可用 {1:0.0} GB）\n双击或中键执行全局清理",
            load, avail / (1024.0 * 1024 * 1024));
        if (tip.Length >= 63) tip = tip.Substring(0, 62);
        if (memTray.Text != tip) memTray.Text = tip;
    }

    static Icon BuildMemIcon(int pct, int level)
    {
        Size sz = SystemInformation.SmallIconSize;
        int w = Math.Max(16, sz.Width), h = Math.Max(16, sz.Height);
        Color bg = level == 2 ? Color.FromArgb(186, 48, 48)
            : (level == 1 ? Color.FromArgb(196, 124, 24) : Color.FromArgb(34, 134, 74));
        string txt = pct.ToString();
        float fontPx = (float)Math.Round(h * (txt.Length >= 2 ? 0.66 : 0.72));
        using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(bmp))
        using (var font = new Font("Segoe UI", fontPx, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
        })
        {
            g.Clear(bg);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.DrawString(txt, font, Brushes.White, new RectangleF(-0.5f, 0, w + 1f, h), sf);
            IntPtr hIcon = bmp.GetHicon();
            try { return (Icon)Icon.FromHandle(hIcon).Clone(); }
            finally { DestroyIcon(hIcon); }
        }
    }

    // Win11 新注册的托盘图标默认藏在 ^ 折叠区；仅对尚未设置过的本进程条目开启常驻任务栏，尊重用户后续手动关闭。
    void PromoteTrayIconsAsync()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            int[] delays = { 500, 1800 };
            string exe = Application.ExecutablePath;
            string fileSuffix = "\\" + Path.GetFileName(exe);
            foreach (int ms in delays)
            {
                Thread.Sleep(ms);
                if (exiting) return;
                try
                {
                    using (var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", true))
                    {
                        if (root == null) return;
                        foreach (string name in root.GetSubKeyNames())
                        using (var sub = root.OpenSubKey(name, true))
                        {
                            if (sub == null) continue;
                            string p = sub.GetValue("ExecutablePath") as string;
                            if (p == null) continue;
                            bool match = string.Equals(p, exe, StringComparison.OrdinalIgnoreCase)
                                || (p.StartsWith("{", StringComparison.Ordinal) && p.EndsWith(fileSuffix, StringComparison.OrdinalIgnoreCase));
                            if (match && sub.GetValue("IsPromoted") == null)
                                sub.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                        }
                    }
                }
                catch { }
            }
        });
    }

    void RefreshAutorunPath()
    {
        if (exiting) return;
        if (!Autorun.Refresh(Application.ExecutablePath))
            MessageBox.Show("开机自启路径更新失败。请在设置中关闭后重新开启开机自启，避免重启后运行旧版本。",
                "quickHide", MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    void StartShowHomeListener()
    {
        var ev = Program.ShowHomeEvent;
        if (ev == null) return;
        var thread = new Thread(() =>
        {
            while (!exiting)
            {
                try
                {
                    if (!ev.WaitOne(400)) continue;
                    if (exiting) break;
                    hotwin.BeginInvoke((Action)ShowHome);
                }
                catch { break; }
            }
        });
        thread.IsBackground = true;
        thread.Name = "quickHide-ShowHome";
        thread.Start();
    }

    // 启动后静默检查更新：旧版本才提示，网络失败不打扰
    void StartUpdateCheck()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(8000);
            string date, notes, error;
            string latest = Program.FetchLatestVersion(out date, out notes, out error);
            if (latest == null || Program.CompareVersion(latest, Program.Version) <= 0) return;
            try
            {
                hotwin.BeginInvoke((Action)(() => NotifyUpdate(latest)));
            }
            catch { }
        });
    }

    void NotifyUpdate(string ver)
    {
        pendingUpdateVersion = ver;
        // 更新提醒保留系统气泡（点击气泡直达关于页）；气泡可能被系统吞，toast 点击兜底
        try
        {
            tray.BalloonTipTitle = "quickHide";
            tray.BalloonTipText = "发现新版本 v" + ver + "，单击查看更新内容";
            tray.ShowBalloonTip(4000);
        }
        catch { }
        ShowToast("发现新版本 v" + ver + "，单击本条通知查看更新内容", delegate
        {
            pendingUpdateVersion = null;
            ShowAbout();
        });
    }

    void ShowAbout()
    {
        ShowHome();
        using (var d = new AboutDialog(this)) d.ShowDialog(home);
    }

    ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        menu.ShowImageMargin = false;
        menu.Font = Theme.FontBody;

        AddMenuItem(menu, "主页... (&M)", (s, e) => ShowHome());
        miHide = AddMenuItem(menu, "一键隐藏 (&H)", (s, e) => DoHide());
        miShow = AddMenuItem(menu, "一键还原 (&S)", (s, e) => DoShow());
        miShow.Enabled = engine.HasActiveSession;
        AddMenuItem(menu, "定向整理隐藏游戏", (s, e) => {
            if (cfg.MemMonitor) RefreshMemory(false, true);
            else ShowTip("请先开启内存监听", true);
        });
        AddMenuItem(menu, "全局深度清理内存 (&C)", (s, e) => CleanMemory());
        AddMenuItem(menu, "-", null);
        miAutorun = AddMenuItem(menu, "开机自启", AutorunToggled);
        miAutorun.CheckOnClick = true;
        miAutorun.Checked = AutorunEnabled();
        AddMenuItem(menu, "发送桌面快捷方式", (s, e) => SendDesktopShortcut());
        AddMenuItem(menu, "-", null);
        AddMenuItem(menu, "关于 quickHide", (s, e) => ShowAbout());
        AddMenuItem(menu, "退出", (s, e) => ExitApp());
        return menu;
    }

    // 发送桌面快捷方式：图标由 exe 内嵌的 app.ico 提供，这里显式写 IconLocation 并刷新图标缓存
    void SendDesktopShortcut()
    {
        string error, linkPath;
        bool ok = ShortcutService.Create(out error, out linkPath);
        if (ok)
            ShowTip("已在桌面创建快捷方式：quickHide", true);
        else if (!string.IsNullOrEmpty(linkPath))
            ShowWarn("快捷方式已创建，但" + error); // 快捷方式可用，只是图标不是官方图标
        else
        {
            Program.LogRun("创建桌面快捷方式失败：" + (error ?? "未知原因"));
            ShowWarn("创建桌面快捷方式失败：" + (error ?? "未知原因"));
        }
    }

    ToolStripMenuItem AddMenuItem(ContextMenuStrip menu, string text, EventHandler onClick)
    {
        if (text == "-") { menu.Items.Add(new ToolStripSeparator()); return null; }
        var it = new ToolStripMenuItem(text);
        if (onClick != null) it.Click += onClick;
        it.ForeColor = Theme.Fg;
        menu.Items.Add(it);
        return it;
    }

    void UpdateMenuState()
    {
        try
        {
            if (exiting) return;
            if (hotwin.InvokeRequired)
            {
                hotwin.BeginInvoke((Action)UpdateMenuState);
                return;
            }
            bool has = engine.HiddenCount > 0;
            miShow.Enabled = engine.HasActiveSession;
            tray.Text = has
                ? string.Format("quickHide - 已隐藏 {0} 个窗口", engine.HiddenCount)
                : "quickHide - 未隐藏";
        }
        catch { } // 退出中控件可能已经销毁。
    }

    // UI 线程按收到的顺序排队，避免后台线程的调度顺序颠倒隐藏/还原。
    void QueueAction(Action action)
    {
        if (exiting) return;
        Action run = delegate
        {
            if (exiting) return;
            try { action(); }
            catch (Exception ex) { Program.LogUiError(ex); }
        };
        if (actionTail == null) actionTail = System.Threading.Tasks.Task.Factory.StartNew(run);
        else actionTail = actionTail.ContinueWith(_ => run(), System.Threading.Tasks.TaskScheduler.Default);
    }

    void DoHide()
    {
        if (exiting) return;
        SyncCheckedProcesses();
        // 窗口模式：只隐藏勾选的目标窗口（Chrome 多开可只藏其一），绝不回退进程清单——
        // 否则主页关闭/未勾选时会按进程清单隐藏，还弹误导性的"未找到目标进程"提示
        if (cfg.ListMode == "window")
        {
            // 设置里的默认进程应自动成为窗口目标（主页未开/未手动勾选时也能隐藏）
            EnsureWindowTargetsFromConfig();
            var winTargets = windowTargets.Snapshot();
            if (winTargets == null || winTargets.Count == 0)
            {
                Program.LogRun("隐藏（窗口模式）：无可执行目标（未勾选窗口且默认进程无匹配窗口）");
                ShowWarn("窗口模式：请勾选窗口，或在设置中添加默认进程");
                return;
            }
            QueueAction(() =>
            {
                try
                {
                    int n = 0, stale = 0;
                    var dead = new List<long>();
                    foreach (IntPtr h in winTargets)
                    {
                        // 勾选来自上次扫描的快照：窗口可能已被关闭/重建（句柄失效），跳过并计数
                        if (!Win32.IsWindow(h)) { stale++; dead.Add(h.ToInt64()); continue; }
                        n += engine.HideWindow(h);
                    }
                    Program.LogRun("隐藏（窗口模式）：目标 " + winTargets.Count + " 个窗口，成功 " + n
                        + (stale > 0 ? "，失效 " + stale + " 个（窗口已关闭，列表未刷新）" : ""));
                    if (stale > 0 && home != null && !home.IsDisposed)
                        home.BeginInvoke((Action)(() => home.ForgetWindowTargets(dead)));
                    if (n == 0 && stale == winTargets.Count)
                        ShowWarn("勾选的窗口已关闭或失效，请刷新列表后重新勾选");
                    else if (n == 0 && engine.HiddenCount == 0)
                    {
                        Program.LogRun("隐藏结果：目标窗口当前均不可见（可能已退出或被其他程序隐藏）");
                        ShowWarn("目标窗口当前不可见，未能隐藏");
                    }
                    RefreshWindowListUi();
                }
                catch (Exception ex) { Program.LogUiError(ex); }
            });
            return;
        }
        // 进程模式：按清单 HideAll
        QueueAction(() =>
        {
            try
            {
                int n = engine.HideAll();
                Program.LogRun("隐藏（进程模式）：完整名称 " + cfg.Processes.Count + " 项，关键词 " + cfg.ProcessKeywords.Count + " 项，成功 " + n);
                if (n == 0 && engine.HiddenCount == 0)
                {
                    Program.LogRun("隐藏结果：未找到目标进程的可见窗口");
                    ShowWarn("未找到目标进程的可见窗口");
                }
            }
            catch (Exception ex) { Program.LogUiError(ex); }
        });
    }

    void DoShow()
    {
        if (exiting) return;
        SyncCheckedProcesses();
        QueueAction(() =>
        {
            try
            {
                int n = engine.RestoreAll();
                int remaining = engine.HiddenCount;
                Program.LogRun("还原：成功 " + n + " 个窗口，待重试 " + remaining + " 个");
                if (remaining > 0 || AudioMuter.PendingSuspendCount > 0)
                    ShowWarn("部分窗口或进程尚未恢复，请再次还原；失败记录已保留");
                if (cfg.ListMode == "window" && home != null && !home.IsDisposed)
                {
                    // 还原不改变用户选定的目标，允许重复隐藏/显示。
                    RefreshWindowListUi();
                }
            }
            catch (Exception ex) { Program.LogUiError(ex); }
        });
    }

    // 窗口模式动作后刷新列表（UI 线程）：已隐藏窗口保持勾选、已关闭的失效行消失
    void RefreshWindowListUi()
    {
        try
        {
            if (home == null || home.IsDisposed) return;
            home.BeginInvoke((Action)(() => home.RefreshWindowList()));
        }
        catch { }
    }

    void DoScale()
    {
        if (exiting) return;
        SyncCheckedProcesses();
        QueueAction(() =>
        {
            int n = engine.ApplyConfiguredScales();
            if (n > 0) ShowActionTip(string.Format("已缩放 {0} 个窗口", n));
            else if (cfg.Scale.Count == 0) ShowWarn("还没有配置缩放比例（双击进程行设置）");
            else ShowWarn("没有找到可缩放的可见窗口");
        });
    }

    // 主页开着时，把进程面板的当前勾选同步进内存配置：勾选立即生效，无需先点"保存并应用"
    // （是否持久化仍由"保存并应用"决定）
    void SyncCheckedProcesses()
    {
        try
        {
            if (home == null || home.IsDisposed) return;
            var list = home.CollectCheckedProcesses();
            if (list != null) cfg.Processes = list;
        }
        catch { }
    }

    void ShowHome()
    {
        bool fresh = home == null || home.IsDisposed;
        if (fresh) home = new HomeForm(this);
        if (home.WindowState == FormWindowState.Minimized) home.WindowState = FormWindowState.Normal;
        home.Show();
        home.Activate();
        home.BringToFront();
        home.RefreshStatus();
        if (!fresh) home.RefreshWindowList();
    }

    // 让 mtime 监视器忽略刚才那次程序自己写的 ini（避免无意义的重载气泡）
    internal void SyncCfgMTime()
    {
        try { cfg.MTime = File.GetLastWriteTimeUtc(cfg.Path); } catch { }
    }

    // 成功确认类提示（已隐藏/已还原/已缩放/配置重载/热键已生效）：受“操作成功后弹窗提醒”开关控制；
    // 失败/引导类提示（未找到窗口、未配置缩放等）不走这里，始终弹
    void ShowActionTip(string text)
    {
        if (!cfg.RemindOnRebind) return;
        ShowToast(text, null, ToastKind.Ok);
    }

    internal void ShowTip(string text, bool info)
    {
        pendingUpdateVersion = null; // 普通提示会顶掉更新提醒
        // 系统气泡可能被 Win11 勿扰/通知设置静默吞掉，改用应用内浮层保证可见
        ShowToast(text, null, ToastKind.Info);
    }

    // 失败/受阻类提示：琥珀色强调，和"操作成功"的绿色回执区分开
    internal void ShowWarn(string text)
    {
        pendingUpdateVersion = null;
        ShowToast(text, null, ToastKind.Warn);
    }

    // 右下角应用内 toast；ShowTip 可能被工作线程调用（隐藏动作/引擎事件），转发到 UI 线程
    void ShowToast(string text, Action click)
    {
        ShowToast(text, click, ToastKind.Info);
    }

    void ShowToast(string text, Action click, ToastKind kind)
    {
        try
        {
            if (exiting) return;
            if (hotwin.InvokeRequired)
                hotwin.BeginInvoke((Action)delegate { if (!exiting) ToastWindow.Show(text, click, kind); });
            else
                ToastWindow.Show(text, click, kind);
        }
        catch { } // 退出中热键窗口已销毁，静默
    }

    // 设置页进入热键录入时调用：注销全部全局热键（RegisterHotKey 会全局吞键，
    // 不注销的话按旧热键会直接触发隐藏/还原，输入框根本收不到按键）
    internal void SuspendHotkeys()
    {
        if (hotkeysSuspended || hotwin == null || hotwin.Handle == IntPtr.Zero) return;
        hotkeysSuspended = true;
        Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_HIDE);
        Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_SHOW);
        Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_SCALE);
    }

    // 录入结束（失焦/关窗）后恢复注册当前生效的组合；
    // 录入后提交的新热键由 SaveNow → ApplyReload 再换绑
    internal void ResumeHotkeys()
    {
        if (!hotkeysSuspended) return;
        hotkeysSuspended = false;
        try
        {
            if (hotwin.IsDisposed || hotwin.Handle == IntPtr.Zero) return; // 退出中，进程结束系统自动回收热键
        }
        catch { return; }
        RegisterHotkeys(true); // 挂起时已全部注销，组合没变也要重新注册回来
    }

    // 三个槽位的目标组合与当前生效组合是否完全一致（一致则无需重注册）
    bool AllSlotsMatch()
    {
        lock (activeHotkeys)
        {
            string a1, a2, a3;
            return activeHotkeys.TryGetValue(HOTKEY_ID_HIDE, out a1) && a1 == cfg.HideHotkey
                && activeHotkeys.TryGetValue(HOTKEY_ID_SHOW, out a2) && a2 == cfg.ShowHotkey
                && activeHotkeys.TryGetValue(HOTKEY_ID_SCALE, out a3) && a3 == cfg.ScaleHotkey;
        }
    }

    bool RegisterHotkeys(bool force = false)
    {
        try
        {
        // 挂起期间保持注销（别在录入到一半时把热键注册回去吞按键），恢复时统一重注册
        if (!force && hotkeysSuspended) return true;
        // 目标组合与当前生效组合完全一致 → 无需动注册
        if (!force && AllSlotsMatch()) return true;

        // 先整体注销再统一注册：交换两个热键（如 F6↔F7）时，同一组合不能同时挂在两个槽位上，
        // 逐槽位“只腾自己”会让新键撞上另一槽位还占着的旧组合 → 注册失败触发回退，
        // 把整个交换打回原形（ini 显示新键、实际生效的还是旧键）
        var prevActive = new Dictionary<int, string>();
        lock (activeHotkeys)
        {
            foreach (var kv in activeHotkeys) prevActive[kv.Key] = kv.Value;
            activeHotkeys.Clear();
        }
        if (hotwin.Handle != IntPtr.Zero)
        {
            Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_HIDE);
            Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_SHOW);
            Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_SCALE);
        }

        // 先把三个槽位都尝试一遍再统一提示，避免一个冲突弹窗中断后续热键注册
        var fails = new List<string>();
        RegisterOne(HOTKEY_ID_HIDE, "隐藏热键", cfg.HideHotkey, v => cfg.HideHotkey = v, fails, prevActive);
        RegisterOne(HOTKEY_ID_SHOW, "还原热键", cfg.ShowHotkey, v => cfg.ShowHotkey = v, fails, prevActive);
        RegisterOne(HOTKEY_ID_SCALE, "缩放热键", cfg.ScaleHotkey, v => cfg.ScaleHotkey = v, fails, prevActive);
        if (fails.Count == 0)
        {
            // 换绑成功后提示：与注册前实际生效的组合对比（prevActive 是注销前快照）。
            // 不能拿 cfg 比对——SaveNow 里 WriteToCfg 已先把它覆盖成新值；启动时 prevActive 为空不提示
            var ids = new List<int>();
            var texts = new List<string>();
            string before;
            if (prevActive.TryGetValue(HOTKEY_ID_HIDE, out before) && before != cfg.HideHotkey) { ids.Add(HOTKEY_ID_HIDE); texts.Add("隐藏 " + cfg.HideHotkey); }
            if (prevActive.TryGetValue(HOTKEY_ID_SHOW, out before) && before != cfg.ShowHotkey) { ids.Add(HOTKEY_ID_SHOW); texts.Add("还原 " + cfg.ShowHotkey); }
            if (prevActive.TryGetValue(HOTKEY_ID_SCALE, out before) && before != cfg.ScaleHotkey) { ids.Add(HOTKEY_ID_SCALE); texts.Add("缩放 " + cfg.ScaleHotkey); }
            if (ids.Count > 0)
            {
                ShowActionTip("热键已生效：" + string.Join("，", texts.ToArray()));
                // 提醒关闭时设置页在热键框后显示“设置完成”（面板未打开则静默）
                if (HotkeysRebound != null) HotkeysRebound(ids.ToArray());
            }
            return true;
        }

        string msg = string.Join("\r\n\r\n", fails.ToArray());
        Program.LogText(msg);
        MessageBox.Show(msg, "quickHide 热键冲突", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false; // 让调用方把回退后的 cfg 写回盘/刷新控件，保持“显示=实际生效”一致
        }
        catch (Exception ex)
        {
            Program.LogText("RegisterHotkeys 异常：" + ex.Message);
            return false;
        }
    }

    // 注册热键；被占用时保留上一次生效的组合，绝不把旧键也弄丢
    bool RegisterOne(int id, string slot, string combo, Action<string> keepCfg, List<string> fails, Dictionary<int, string> prevActive)
    {
        string active;
        prevActive.TryGetValue(id, out active);

        uint mods, vk;
        if (!ParseHotkey(combo, out mods, out vk))
        {
            HotkeyFail(id, slot, combo, false, active, keepCfg, fails);
            return false;
        }
        if (Win32.RegisterHotKey(hotwin.Handle, id, mods | 0x4000u /*MOD_NOREPEAT*/, vk))
        {
            lock (activeHotkeys) activeHotkeys[id] = combo;
            Program.LogRun("热键[" + slot + "] " + combo + " 注册成功");
            return true;
        }
        HotkeyFail(id, slot, combo, true, active, keepCfg, fails);
        return false;
    }

    void HotkeyFail(int id, string slot, string combo, bool occupied, string prev, Action<string> keepCfg, List<string> fails)
    {
        bool restored = false;
        if (!string.IsNullOrEmpty(prev))
        {
            uint pm, pv;
            if (ParseHotkey(prev, out pm, out pv) && Win32.RegisterHotKey(hotwin.Handle, id, pm | 0x4000u, pv))
            {
                lock (activeHotkeys) activeHotkeys[id] = prev;
                keepCfg(prev); // 配置同步回仍生效的旧热键
                restored = true;
            }
        }
        if (!restored) lock (activeHotkeys) activeHotkeys.Remove(id);
        Program.LogRun("热键[" + slot + "] " + combo + " 注册失败（" + (occupied ? "被其他程序占用" : "格式无效") + "）" + (restored ? "，已回退保留 " + prev : "，旧热键也未能恢复"));

        string msg;
        if (occupied)
            msg = "新热键已被占用，请重新设置。\r\n\r\n" + slot + "：" + combo + "\r\n占用程序：" + DetectHotkeyOwner();
        else
            msg = "热键格式无效，请重新设置。\r\n\r\n" + slot + "：" + combo + "\r\n请使用 Ctrl/Alt/Shift/Win + A-Z、0-9 或 F1-F24。";

        if (restored)
            msg += prev == combo ? "\r\n\r\n原热键仍可用：" + prev : "\r\n\r\n已保留原热键：" + prev;
        else if (!string.IsNullOrEmpty(prev))
            msg += "\r\n\r\n原热键 " + prev + " 也已无法恢复，请重新设置。";

        fails.Add(msg);
    }

    // Windows 公共 API 查不到外部热键的真正拥有者，只能用已知程序进程名做启发式识别；
    // 识别不到时明确回报“其他程序”，不臆测具体软件。
    static string DetectHotkeyOwner()
    {
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                string n;
                try { n = p.ProcessName.ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", ""); }
                catch { continue; }
                if (n.Contains("taskbarhide") || n == "taskbar") return "Taskbar Hide";
                if (n.Contains("autohotkey")) return "AutoHotkey";
                if (n.Contains("powertoys")) return "PowerToys";
            }
        }
        catch { }
        return "其他程序（Windows 无法查询具体软件）";
    }

    void UnregisterHotkeys()
    {
        if (hotwin.Handle != IntPtr.Zero)
        {
            Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_HIDE);
            Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_SHOW);
            Win32.UnregisterHotKey(hotwin.Handle, HOTKEY_ID_SCALE);
        }
    }

    void ReloadConfig()
    {
        ApplyReload("配置已重载");
    }

    // 返回热键是否全部注册成功；失败时旧热键已回退，弹窗也已提示
    internal bool ApplyReload(string tip)
    {
        Config newCfg = Config.Load(cfg.Path);
        // SettingsPanel can write directly to cfg before requesting a reload.
        bool processRulesChanged = !cfg.Processes.SequenceEqual(newCfg.Processes)
            || !cfg.ProcessKeywords.SequenceEqual(newCfg.ProcessKeywords)
            || !cfg.ProcessExclusions.SequenceEqual(newCfg.ProcessExclusions);
        bool refreshList = appliedListMode != newCfg.ListMode
            || appliedShowBackgroundProcs != newCfg.ShowBackgroundProcs
            || processRulesChanged
            || (newCfg.ListMode == "process" && (cfg.Scale.Count != newCfg.Scale.Count
                || newCfg.Scale.Any(kv => !cfg.Scale.ContainsKey(kv.Key) || cfg.Scale[kv.Key] != kv.Value)));
        cfg.Processes = newCfg.Processes;
        cfg.ProcessKeywords = newCfg.ProcessKeywords;
        cfg.ProcessExclusions = newCfg.ProcessExclusions;
        cfg.ProcessInputMode = newCfg.ProcessInputMode;
        cfg.ExtraClasses = newCfg.ExtraClasses;
        cfg.HideHotkey = newCfg.HideHotkey;
        cfg.ShowHotkey = newCfg.ShowHotkey;
        cfg.ScaleHotkey = newCfg.ScaleHotkey;
        cfg.Scale = newCfg.Scale;
        cfg.WatchIntervalMs = newCfg.WatchIntervalMs;
        cfg.RestoreOnExit = newCfg.RestoreOnExit;
        cfg.HideTaskbarWhenScaled = newCfg.HideTaskbarWhenScaled;
        cfg.MuteOnHide = newCfg.MuteOnHide;
        cfg.ShowBackgroundProcs = newCfg.ShowBackgroundProcs;
        cfg.SuspendOnHide = newCfg.SuspendOnHide;
        cfg.ListMode = newCfg.ListMode;
        cfg.RemindOnRebind = newCfg.RemindOnRebind;
        cfg.MemoryGames = newCfg.MemoryGames;
        cfg.AutoCleanMem = newCfg.AutoCleanMem;
        cfg.AutoCleanMemPercent = newCfg.AutoCleanMemPercent;
        cfg.MemMonitor = newCfg.MemMonitor;
        cfg.HideMemTray = newCfg.HideMemTray;
        ApplyMemorySettings();
        cfg.MTime = newCfg.MTime;
        cfg.Path = newCfg.Path;
        watcher.Interval = Math.Max(100, cfg.WatchIntervalMs);
        appliedListMode = cfg.ListMode;
        appliedShowBackgroundProcs = cfg.ShowBackgroundProcs;
        if (refreshList && home != null && !home.IsDisposed) home.RefreshWindowList();

        bool hotkeysOk = RegisterHotkeys();
        if (!hotkeysOk)
        {
            // 被占用的新热键已回退成旧键，把旧键写回文件，避免下次启动继续撞墙
            try
            {
                Config.WriteCurrent(cfg, cfg.Path);
                SyncCfgMTime();
            }
            catch { }
        }
        if (appliedHideTaskbarWhenScaled != cfg.HideTaskbarWhenScaled)
        {
            engine.ApplyTaskbarOption();
            appliedHideTaskbarWhenScaled = cfg.HideTaskbarWhenScaled;
        }
        if (home != null && !home.IsDisposed)
        {
            // 外部重载（配置文件被改）才回填设置页控件；本页刚保存时只刷新底部状态条，
            // 避免把用户正在编辑的输入框值覆盖掉
            if (tip != null) home.RefreshSettings();
            else home.RefreshStatus();
        }
        if (hotkeysOk && tip != null) ShowActionTip(tip); // 失败提示已单独弹窗；重载提示受提醒开关控制
        UpdateMenuState();
        return hotkeysOk;
    }

    // 按设置中的默认进程/关键词，把匹配窗口补进窗口模式勾选（尊重用户手动取消）
    internal void EnsureWindowTargetsFromConfig()
    {
        if (cfg.ListMode != "window") return;
        if (cfg.Processes.Count == 0 && cfg.ProcessKeywords.Count == 0) return;
        try
        {
            foreach (var w in engine.EnumWindowRows())
            {
                if (cfg.MatchesProcess(w.ProcName))
                    windowTargets.EnsureDefault(w.Hwnd);
            }
        }
        catch (Exception ex) { Program.LogUiError(ex); }
    }

    // 进程页右键：把当前行进程加入默认完整进程名并落盘
    internal void AddDefaultProcess(string procName)
    {
        string n = Config.NormProc(procName);
        if (n.Length == 0) return;
        if (!cfg.Processes.Contains(n)) cfg.Processes.Add(n);
        var kept = new List<string>();
        foreach (string x in cfg.ProcessExclusions)
            if (Config.NormProc(x) != n) kept.Add(x);
        cfg.ProcessExclusions = kept;
        try
        {
            Config.WriteCurrent(cfg, cfg.Path);
            SyncCfgMTime();
        }
        catch (Exception ex)
        {
            ShowWarn("保存默认进程失败：" + ex.Message);
            return;
        }
        EnsureWindowTargetsFromConfig();
        if (home != null && !home.IsDisposed)
        {
            home.RefreshSettings();
            home.RefreshWindowList();
        }
        ShowTip("已添加到默认进程：" + n, false);
    }

    // 双击进程行确认后立即缩放，并把比例写回配置
    internal int ApplyScaleImmediate(string procName, int pct)
    {
        string n = Config.NormProc(procName);
        pct = HideEngine.ClampScale(pct);
        if (pct >= 100) cfg.Scale.Remove(n);
        else cfg.Scale[n] = pct;
        try
        {
            Config.WriteCurrent(cfg, cfg.Path);
            SyncCfgMTime();
        }
        catch { }
        return engine.ScaleProcess(n, pct);
    }

    static bool ParseHotkey(string combo, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        if (string.IsNullOrEmpty(combo)) return false;
        foreach (string raw in combo.Split('+'))
        {
            string t = raw.Trim().ToLowerInvariant();
            if (t.Length == 0) continue;
            switch (t)
            {
                case "ctrl": case "control": mods |= 0x2; continue;
                case "alt": mods |= 0x1; continue;
                case "shift": mods |= 0x4; continue;
                case "win": case "windows": mods |= 0x8; continue;
            }
            if (t.Length == 1 && char.IsLetterOrDigit(t[0]))
            {
                // 'A'-'Z'、'0'-'9' 的 VK 码与 ASCII 码相同
                vk = (uint)char.ToUpperInvariant(t[0]);
                continue;
            }
            if (t[0] == 'f' && t.Length <= 3)
            {
                int n;
                if (int.TryParse(t.Substring(1), out n) && n >= 1 && n <= 24) { vk = (uint)(0x70 + n - 1); continue; }
            }
            return false; // 未识别的键
        }
        return vk != 0;
    }

    internal static bool AutorunEnabled()
    {
        return Autorun.IsEnabled();
    }

    internal static bool SetAutorunRegistry(bool on)
    {
        return Autorun.SetEnabled(on, Application.ExecutablePath);
    }

    void AutorunToggled(object s, EventArgs e)
    {
        if (!SetAutorunRegistry(miAutorun.Checked))
        {
            miAutorun.Checked = AutorunEnabled();
            ShowTip("开机自启设置失败，请重试", true);
            return;
        }
        ShowTip(miAutorun.Checked ? "已开启开机自启" : "已关闭开机自启", false);
    }

    void ExitApp()
    {
        Program.LogRun("退出程序（当前隐藏 " + engine.HiddenCount + " 个窗口，退出还原=" + (cfg.RestoreOnExit ? "开" : "关") + "）");
        exiting = true;
        try { if (Program.ShowHomeEvent != null) Program.ShowHomeEvent.Set(); } catch { }
        watcher.Stop();
        memTimer.Stop();
        engine.Stop(cfg.RestoreOnExit);
        UnregisterHotkeys();
        tray.Visible = false;
        tray.Dispose();
        memTray.Visible = false;
        memTray.Dispose();
        if (memTrayIcon != null) { memTrayIcon.Dispose(); memTrayIcon = null; }
        hotwin.Close();
        Application.Exit();
    }

    // 承载全局热键的隐藏窗口
    }
}
