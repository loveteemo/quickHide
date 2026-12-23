// Run with run-tests.ps1. C# 5, no test framework or NuGet dependencies.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using quickHide;

internal static class RegressionTests
{
    static string scratch;
    static int passed, failed;
    const int TimeoutMs = 3000;

    static int Main(string[] args)
    {
        if (args.Length != 1 || !Directory.Exists(args[0]))
        {
            Console.Error.WriteLine("Expected an existing scratch directory argument.");
            return 2;
        }
        scratch = Path.GetFullPath(args[0]);
        Run("hide serializes restore; busy watcher skips", HideBlocksRestore);
        Run("restore serializes hide; busy watcher skips", RestoreBlocksHide);
        Run("failed restore retains recovery record; retry removes it", RestoreFailureRetry);
        Run("failed restore survives engine reload", RestoreFailureReload);
        Run("placement return true still requires visible window", RestoreRequiresVisibility);
        Run("mixed restore removes only successful records", MixedRestore);
        Run("failed placement falls back to show", RestoreShowFallback);
        Run("unscaled restore preserves saved normal bounds", RestoreNormalBounds);
        Run("maximized on secondary restores to secondary", RestoreMaximizedStaysOnSecondary);
        Run("borderless fullscreen on secondary restores to secondary", RestoreBorderlessFullscreenOnSecondary);
        Run("single-window failed restore retains record", SingleWindowRestoreRetry);
        Run("reused HWND with new PID is not rehidden", delegate { ReplacedWindow(false); });
        Run("reused HWND with new class is not rehidden", delegate { ReplacedWindow(true); });
        Run("reused HWND in process session is not rehidden for unrelated PID", ProcessSessionReplacement);
        Run("zero-window HideAll watches later window; restore cancels", EmptySessionWatches);
        Run("restore cancels zero-window session before first window", EmptySessionCancelled);
        Run("failed restore does not let watcher rehide or expand session", FailedRestoreCancelsWatcher);
        Run("taskbar failed show retained until successful retry", TaskbarRetry);
        Run("taskbar return to 100 percent retains failed show", TaskbarScaleRetry);
        Run("failed taskbar hide is not tracked for restore", TaskbarHideFailure);
        Run("taskbar restore does not touch replacement HWND", TaskbarReplacement);
        Run("scale base survives pid change and engine reload", ScaleBaseSurvivesReload);
        Run("scale base round trips non-ASCII window class", ScaleBaseNonAsciiClass);
        Run("scale follows window size changed by user", ScaleFollowsUserResize);
        Run("legacy base without applied uses current size", LegacyBaseWithoutAppliedUsesCurrentSize);
        Run("scale follows resize made while window is shrunk", ScaleAfterUserResizeWhileShrunk);
        Run("scale rolls back when window vanishes after resize", ScaleRollsBackWhenWindowVanishes);
        Run("Stop(true) rejects already queued hide and restores", delegate { StopRejectsQueuedHide(true); });
        Run("Stop(false) rejects already queued hide and retains recovery", delegate { StopRejectsQueuedHide(false); });
        Run("pending suspension keeps session active", PendingSuspension);
        Run("recovery round trip preserves escaped identity and placement", RecoveryRoundTrip);
        Run("config process normalization preserves order and removes duplicates", ConfigNormalization);
        Run("exact process names do not become substring rules", ProcessExactMatch);
        Run("process keywords normalize and combine with exact names", ProcessKeywordMatch);
        Run("exact process exclusions override names and keywords without excluding similar names", ProcessExclusionMatch);
        Run("empty process keywords never match all processes", ProcessEmptyKeywords);
        Run("process rules and input modes parse and round trip", ConfigProcessRulesRoundTrip);
        Run("legacy process config retains exact matching after save", ConfigLegacyProcessRules);
        Run("HideAll applies exact names and keyword rules without unrelated windows", HideAllProcessRules);
        Run("DNFC hide also covers DnfcChatWindow companion process", DnfcCompanionChatHide);
        Run("keyword-only session watches newly started processes and later windows", KeywordSessionWatches);
        Run("config parsing validates scale and clamps watcher interval", ConfigParsing);
        Run("config save/load preserves options and scales", ConfigRoundTrip);
        Run("config current and legacy reminder keys round trip", ConfigReminderKeys);
        Run("window selections survive repeated hide/restore and refresh snapshots", WindowSelectionCycles);
        Run("window selections reject closed and replaced handles", WindowSelectionReplacement);
        Run("window defaults auto-select and respect manual opt-out", WindowDefaultProcessOptOut);
        Run("partial window hide mutes software family without suspending visible siblings", PartialWindowAudio);
        Run("window mode watcher includes audio child processes", WindowAudioWatcher);
        Run("missing config writes usable defaults", ConfigDefaults);
        Console.WriteLine("RESULT: " + passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action test)
    {
        string dir = Path.Combine(scratch, (passed + failed + 1).ToString("D2"));
        Directory.CreateDirectory(dir);
        Process.Reset(); Win32.Reset(); TaskbarList.Reset(); AudioMuter.Reset();
        Program.DataRoot = dir; Program.Logs.Clear(); Program.RecoveryWrites = 0;
        try
        {
            test(); passed++;
            Console.WriteLine("PASS " + name);
        }
        catch (Exception ex)
        {
            failed++;
            Console.Error.WriteLine("FAIL " + name + Environment.NewLine + ex);
            foreach (string log in Program.Logs) Console.Error.WriteLine("  mock log: " + log);
        }
    }

    static void WindowSelectionCycles()
    {
        var w = Win32.Add(1, 101, "Main");
        var selected = new WindowTargetSelection();
        selected.SetChecked(w.Hwnd, true);
        var engine = new HideEngine(NewConfig());
        for (int i = 0; i < 12; i++)
        {
            var targets = selected.Snapshot();
            Equal(1, targets.Count, "Selection before hide " + i);
            engine.HideWindow(targets[0]);
            Equal(1, selected.Snapshot().Count, "Selection during hidden refresh " + i);
            engine.RestoreAll();
            Equal(1, selected.Snapshot().Count, "Selection after restore " + i);
            Check(selected.Contains(w.Hwnd), "Checkbox remains selected");
        }
        selected.SetChecked(w.Hwnd, false);
        Equal(0, selected.Snapshot().Count, "Explicit uncheck removes target");
    }

    static void WindowSelectionReplacement()
    {
        var w = Win32.Add(1, 101, "Main");
        var selected = new WindowTargetSelection();
        selected.SetChecked(w.Hwnd, true);
        Win32.Windows.Remove(w.Hwnd);
        Equal(0, selected.Snapshot().Count, "Closed window removed");
        w = Win32.Add(1, 101, "Main");
        selected.SetChecked(w.Hwnd, true);
        Win32.Add(1, 202, "Main");
        Equal(0, selected.Snapshot().Count, "Recycled handle not inherited");
    }

    // 默认进程应能 EnsureDefault 勾选窗口；用户取消后刷新不得再次勾上
    static void WindowDefaultProcessOptOut()
    {
        var w = Win32.Add(1, 101, "Main");
        var selected = new WindowTargetSelection();
        selected.EnsureDefault(w.Hwnd);
        Check(selected.Contains(w.Hwnd), "EnsureDefault selects window");
        Equal(1, selected.Snapshot().Count, "Default window is actionable");
        selected.SetChecked(w.Hwnd, false);
        Check(!selected.Contains(w.Hwnd), "Manual uncheck clears selection");
        selected.EnsureDefault(w.Hwnd);
        Check(!selected.Contains(w.Hwnd), "Opt-out blocks default re-select");
        selected.SetChecked(w.Hwnd, true);
        Check(selected.Contains(w.Hwnd), "Manual check clears opt-out");
    }

    static void PartialWindowAudio()
    {
        Process.Add(303, "target"); // Simulated Chrome audio utility process.
        var hidden = Win32.Add(1, 101, "Browser");
        var visible = Win32.Add(2, 101, "Browser");
        var cfg = NewConfig();
        cfg.ListMode = "window";
        cfg.MuteOnHide = false;
        cfg.SuspendOnHide = true;
        var engine = new HideEngine(cfg);
        engine.HideWindow(hidden.Hwnd);
        Check(AudioMuter.Muted.Contains(101) && AudioMuter.Muted.Contains(303), "Mute includes browser and audio process");
        Equal(0, AudioMuter.Suspended.Count, "Visible sibling prevents family suspension");
        Check(visible.Visible, "Other browser window remains visible");
        engine.RestoreAll();
        Equal(0, AudioMuter.Muted.Count, "Restore removes muting");
        cfg.SuspendOnHide = false;
        engine.HideWindow(hidden.Hwnd);
        Equal(0, AudioMuter.Muted.Count, "Both audio options off cause no muting");
    }

    static void WindowAudioWatcher()
    {
        var hidden = Win32.Add(1, 101, "Browser");
        var cfg = NewConfig();
        cfg.ListMode = "window";
        cfg.Processes.Clear();
        cfg.Processes.Add("other"); // Old process-mode config must not affect window-mode audio.
        var engine = new HideEngine(cfg);
        engine.HideWindow(hidden.Hwnd);
        Process.Add(303, "target");
        engine.WatchStep();
        Check(AudioMuter.Muted.Contains(303), "New audio child included by watcher without process targets");
        Check(!AudioMuter.Muted.Contains(202), "Old process-mode target must not be muted");
    }

    static Config NewConfig()
    {
        var c = new Config { Path = Path.Combine(Program.DataRoot, "config.ini") };
        c.Processes.Add("target");
        return c;
    }
    static string StatePath { get { return Path.Combine(Program.DataRoot, "state.txt"); } }
    static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception(message + ": expected " + expected + ", got " + actual);
    }
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
    static void HasState(int expected)
    {
        Check(File.Exists(StatePath), "Recovery file must exist");
        Equal(expected, File.ReadAllLines(StatePath).Length, "Persisted recovery record count");
    }
    static void NoState() { Check(!File.Exists(StatePath), "Recovery file must be removed"); }

    sealed class Worker
    {
        internal readonly Thread Thread;
        readonly ManualResetEvent started = new ManualResetEvent(false);
        readonly ManualResetEvent done = new ManualResetEvent(false);
        Exception error;
        internal int Result;
        internal Worker(Func<int> action)
        {
            Thread = new Thread(delegate()
            {
                started.Set();
                try { Result = action(); }
                catch (Exception ex) { error = ex; }
                finally { done.Set(); }
            });
            Thread.IsBackground = true;
            Thread.Start();
            Check(started.WaitOne(TimeoutMs), "Worker did not start");
        }
        internal void WaitQueued()
        {
            // The worker goes directly from started.Set() into the engine method.
            // WaitSleepJoin establishes that it actually blocked, rather than
            // merely not having been scheduled during an arbitrary short sleep.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < TimeoutMs)
            {
                Check(!done.WaitOne(0), "Queued engine operation completed before gate was released");
                if ((Thread.ThreadState & ThreadState.WaitSleepJoin) != 0) return;
                Thread.Yield();
            }
            throw new Exception("Worker did not block at engine operation gate");
        }
        internal void Join()
        {
            Check(Thread.Join(TimeoutMs), "Worker did not finish after mock release");
            if (error != null) throw new Exception("Worker failed", error);
        }
    }

    static void AssertBusyWatcher(HideEngine e)
    {
        int enums = Win32.EnumCalls, hides = Win32.HideCalls, audio = AudioMuter.ApplyCalls;
        var watcher = new Worker(e.WatchStep);
        watcher.Join();
        Equal(0, watcher.Result, "Busy watcher result");
        Equal(enums, Win32.EnumCalls, "Busy watcher must skip enumeration");
        Equal(hides, Win32.HideCalls, "Busy watcher must skip window mutations");
        Equal(audio, AudioMuter.ApplyCalls, "Busy watcher must skip audio");
    }

    static void HideBlocksRestore()
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        using (var block = new BlockingCall())
        {
            Win32.BlockHide = block;
            Worker hide = null, restore = null;
            try
            {
                hide = new Worker(e.HideAll);
                block.WaitEntered();
                AssertBusyWatcher(e);
                restore = new Worker(e.RestoreAll);
                restore.WaitQueued();
                Equal(0, AudioMuter.ResumeCalls, "Restore must not start audio before hide finishes");
                Equal(0, Win32.PlacementCalls, "Restore must not run ahead of pending hide entry");
            }
            finally
            {
                block.Release();
                if (hide != null) hide.Join();
                if (restore != null) restore.Join();
                Win32.BlockHide = null;
            }
            Equal(1, hide.Result, "Hide count");
            Equal(1, restore.Result, "Serialized restore count");
        }
        Check(w.Visible, "Restore following hide must leave window visible");
        Equal(0, e.HiddenCount, "No lost recovery entry");
        Check(!e.HasActiveSession, "Restore ends session");
        NoState();
    }

    static void RestoreBlocksHide()
    {
        var first = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        Equal(1, e.HideWindow(first.Hwnd), "Initial hide");
        var later = Win32.Add(2, 202, "Later");
        using (var block = new BlockingCall())
        {
            AudioMuter.BlockResume = block;
            Worker restore = null, hide = null;
            try
            {
                restore = new Worker(e.RestoreAll);
                block.WaitEntered();
                AssertBusyWatcher(e);
                hide = new Worker(delegate { return e.HideWindow(later.Hwnd); });
                hide.WaitQueued();
                Equal(1, Win32.HideCalls, "New hide must wait for restore");
                Check(later.Visible, "Queued hide must not mutate later window");
            }
            finally
            {
                block.Release();
                if (restore != null) restore.Join();
                if (hide != null) hide.Join();
                AudioMuter.BlockResume = null;
            }
            Equal(1, restore.Result, "Restore count");
            Equal(1, hide.Result, "Queued hide count");
        }
        Check(first.Visible && !later.Visible, "Queued hide must execute after restore");
        Equal(1, e.HiddenCount, "Queued hide recovery entry retained");
        Equal(later.Hwnd, e.Entries[0].Hwnd, "Correct remaining entry");
        HasState(1);
    }

    static void RestoreFailureRetry()
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        Equal(1, e.HideAll(), "Initial hide");
        w.FailPlacement = w.FailShow = true;
        Equal(0, e.RestoreAll(), "Unconfirmed restore must not count success");
        Equal(1, e.HiddenCount, "Failed restore retained in memory");
        Check(e.HasActiveSession && !w.Visible, "Failed hidden record remains actionable");
        HasState(1);
        Check(Program.RecoveryWrites >= 2, "Recovery writer used for failed restore");
        w.FailPlacement = w.FailShow = false;
        Equal(1, e.RestoreAll(), "Retry success count");
        Equal(0, e.HiddenCount, "Retry removes successful record");
        Check(w.Visible && !e.HasActiveSession, "Retry restores window and clears session");
        NoState();
    }

    static void RestoreFailureReload()
    {
        var w = Win32.Add(1, 101, "Main");
        var c = NewConfig();
        var e = new HideEngine(c);
        e.HideAll(); w.FailPlacement = w.FailShow = true;
        Equal(0, e.RestoreAll(), "Failed restore");
        var reloaded = new HideEngine(c);
        Equal(1, reloaded.HiddenCount, "Failed record loaded from disk");
        w.FailPlacement = w.FailShow = false;
        Equal(1, reloaded.RestoreAll(), "Reloaded record can be retried");
        Check(w.Visible, "Reloaded retry restores window");
        NoState();
    }

    static void RestoreRequiresVisibility()
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        e.HideAll(); w.PlacementLeavesHidden = true;
        Equal(0, e.RestoreAll(), "Accepted placement is not confirmed restore");
        Equal(1, e.HiddenCount, "Invisible window still needs recovery");
        HasState(1);
        w.PlacementLeavesHidden = false;
        Equal(1, e.RestoreAll(), "Visible retry succeeds");
        NoState();
    }

    static void MixedRestore()
    {
        var good = Win32.Add(1, 101, "Good");
        var bad = Win32.Add(2, 101, "Bad");
        var e = new HideEngine(NewConfig());
        Equal(2, e.HideAll(), "Two initial records");
        bad.FailPlacement = bad.FailShow = true;
        Equal(1, e.RestoreAll(), "Only confirmed restore counts");
        Check(good.Visible && !bad.Visible, "Mixed window results");
        Equal(1, e.HiddenCount, "Only failed entry retained");
        Equal(bad.Hwnd, e.Entries[0].Hwnd, "Correct failed entry retained");
        HasState(1);
        Check(File.ReadAllText(StatePath).StartsWith("2|"), "Only failed HWND persisted");
        bad.FailPlacement = bad.FailShow = false;
        Equal(1, e.RestoreAll(), "Retry only remaining entry");
        NoState();
    }

    static void RestoreShowFallback()
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        e.HideAll(); w.FailPlacement = true;
        Equal(1, e.RestoreAll(), "Fallback show confirmed visible");
        Check(w.Visible, "Fallback must show window");
        Equal(0, e.HiddenCount, "Confirmed fallback removes entry");
        Check(Win32.Calls.Contains("show:1:" + Win32.SW_SHOW), "Fallback show must be attempted");
        NoState();
    }

    static void RestoreNormalBounds()
    {
        var w = Win32.Add(1, 101, "Main");
        var normal = w.Placement.rcNormalPosition;
        w.Rect = new RECT { left = 12, top = 16, right = 132, bottom = 56 };
        var e = new HideEngine(NewConfig());
        Equal(1, e.HideAll(), "Hide window with transient small bounds");
        Equal(1, e.RestoreAll(), "Restore window");
        Equal(normal.left, w.Rect.left, "Saved normal left");
        Equal(normal.top, w.Rect.top, "Saved normal top");
        Equal(normal.right, w.Rect.right, "Saved normal right");
        Equal(normal.bottom, w.Rect.bottom, "Saved normal bottom");
        NoState();
    }

    // 副屏最大化：rcNormalPosition 仍在主屏（拖过去再最大化的典型状态）→ 还原必须留在副屏
    static void RestoreMaximizedStaysOnSecondary()
    {
        var w = Win32.Add(1, 101, "Main");
        w.Rect = new RECT { left = 1920, top = 0, right = 3840, bottom = 1080 };
        w.Zoomed = true;
        w.Placement = new WINDOWPLACEMENT
        {
            length = System.Runtime.InteropServices.Marshal.SizeOf(typeof(WINDOWPLACEMENT)),
            showCmd = Win32.SW_SHOWMAXIMIZED,
            rcNormalPosition = new RECT { left = 100, top = 100, right = 900, bottom = 700 },
        };
        var e = new HideEngine(NewConfig());
        Equal(1, e.HideAll(), "Hide maximized on secondary");
        Equal(1, e.RestoreAll(), "Restore maximized");
        Check(w.Visible, "visible after restore");
        int cx = (w.Rect.left + w.Rect.right) / 2;
        Check(cx >= 1920, "maximized restore must stay on secondary, cx=" + cx);
        Equal(Win32.SW_SHOWMAXIMIZED, w.Placement.showCmd, "showCmd still maximized");
        NoState();
    }

    // 应用内无边框铺满副屏：Placement 仍记主屏普通窗 → 还原应按隐藏时的屏幕矩形铺回副屏
    static void RestoreBorderlessFullscreenOnSecondary()
    {
        var w = Win32.Add(1, 101, "Main");
        w.Rect = new RECT { left = 1920, top = 0, right = 3840, bottom = 1080 };
        w.Zoomed = false;
        w.Placement = new WINDOWPLACEMENT
        {
            length = System.Runtime.InteropServices.Marshal.SizeOf(typeof(WINDOWPLACEMENT)),
            showCmd = Win32.SW_SHOWNORMAL,
            rcNormalPosition = new RECT { left = 80, top = 60, right = 880, bottom = 660 },
        };
        var e = new HideEngine(NewConfig());
        Equal(1, e.HideAll(), "Hide borderless fullscreen on secondary");
        Equal(1, e.RestoreAll(), "Restore borderless");
        Check(w.Visible, "visible after restore");
        int cx = (w.Rect.left + w.Rect.right) / 2;
        Check(cx >= 1920, "borderless restore must stay on secondary, cx=" + cx);
        Check(w.Rect.right - w.Rect.left >= 1900, "covers secondary width");
        NoState();
    }

    static void SingleWindowRestoreRetry()
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        e.HideWindow(w.Hwnd); w.FailPlacement = w.FailShow = true;
        Equal(0, e.ShowWindowEntry(w.Hwnd), "Single restore failure");
        Equal(1, e.HiddenCount, "Single restore retains failed entry");
        HasState(1);
        w.FailPlacement = w.FailShow = false;
        Equal(1, e.ShowWindowEntry(w.Hwnd), "Single restore retry");
        Equal(0, e.HiddenCount, "Single restore removes entry after success");
        NoState();
    }

    static void ReplacedWindow(bool replaceClass)
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        e.HideWindow(w.Hwnd);
        var replacement = Win32.Add(1, replaceClass ? 101u : 202u, replaceClass ? "Replacement" : "Main");
        int hides = Win32.HideCalls;
        Equal(0, e.WatchStep(), "Replacement must not be counted as new hidden window");
        Equal(hides, Win32.HideCalls, "Watcher must not rehide recycled HWND");
        Equal(0, e.HiddenCount, "Stale entry pruned");
        Check(replacement.Visible, "Replacement window must stay visible");
        Equal(0, e.RestoreAll(), "Stale entry must not be restored");
        Equal(0, Win32.PlacementCalls, "Replacement placement must not be touched");
        NoState();
    }

    static void ProcessSessionReplacement()
    {
        Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        e.HideAll();
        var replacement = Win32.Add(1, 202, "Main");
        Equal(0, e.WatchStep(), "Unrelated replacement not targeted");
        Equal(1, Win32.HideCalls, "Only original hide issued");
        Check(replacement.Visible, "Process session must not inherit stale PID");
        Equal(0, e.HiddenCount, "Original entry pruned");
        NoState();
    }

    static void EmptySessionWatches()
    {
        var e = new HideEngine(NewConfig());
        Equal(0, e.HideAll(), "No windows initially");
        Check(e.HasActiveSession, "Zero-window HideAll must keep process watch active");
        Equal(0, AudioMuter.ApplyCalls, "No audio action without hidden windows");
        NoState();
        var w = Win32.Add(1, 101, "Late");
        Equal(1, e.WatchStep(), "Watch hides later target window");
        Check(!w.Visible, "Later window hidden");
        Equal(1, e.HiddenCount, "Later entry retained");
        HasState(1);
        Equal(1, e.RestoreAll(), "Restore later window");
        var next = Win32.Add(2, 101, "Next");
        Equal(0, e.WatchStep(), "Restore cancels process watch");
        Check(w.Visible && next.Visible, "Restored and new windows stay visible");
        Check(!e.HasActiveSession, "Session cancelled");
        NoState();
    }

    static void EmptySessionCancelled()
    {
        var e = new HideEngine(NewConfig());
        e.HideAll();
        Equal(0, e.RestoreAll(), "Empty restore count");
        var w = Win32.Add(1, 101, "Late");
        Equal(0, e.WatchStep(), "Empty restore cancels watch");
        Check(w.Visible && !e.HasActiveSession, "No delayed hide after cancellation");
        Equal(0, Win32.HideCalls, "No hide command issued");
    }

    static void FailedRestoreCancelsWatcher()
    {
        var w = Win32.Add(1, 101, "Main");
        var e = new HideEngine(NewConfig());
        e.HideAll(); w.FailPlacement = w.FailShow = true;
        e.RestoreAll();
        // A delayed app-side show must not be reversed while failed records remain.
        w.Visible = true;
        var later = Win32.Add(2, 101, "Later");
        int hides = Win32.HideCalls;
        Equal(0, e.WatchStep(), "Watcher disabled after restore attempt");
        Equal(hides, Win32.HideCalls, "Watcher cannot rehide restored window");
        Check(w.Visible && later.Visible, "Watcher cannot expand restored session");
        Equal(1, e.RestoreAll(), "Already visible entry confirmed on retry");
        NoState();
    }

    static void TaskbarRetry()
    {
        var w = Win32.Add(1, 101, "Main");
        var c = NewConfig(); c.HideTaskbarWhenScaled = true; c.Scale["target"] = 50;
        var e = new HideEngine(c);
        e.ApplyTaskbarOption();
        Equal(1, TaskbarList.HideCalls.Count, "Taskbar button hidden");
        Check(TaskbarList.Hidden.Contains(w.Hwnd), "Mock tracks hidden button");
        TaskbarList.FailShow = true;
        c.HideTaskbarWhenScaled = false;
        e.ApplyTaskbarOption();
        Equal(1, TaskbarList.ShowCalls.Count, "First failed taskbar restore");
        e.WatchStep();
        Equal(2, TaskbarList.ShowCalls.Count, "Watcher retries failed taskbar record");
        TaskbarList.FailShow = false;
        e.RestoreTaskbarButtons();
        Equal(3, TaskbarList.ShowCalls.Count, "Successful retry");
        Check(!TaskbarList.Hidden.Contains(w.Hwnd), "Taskbar restored");
        e.RestoreTaskbarButtons(); e.WatchStep();
        Equal(3, TaskbarList.ShowCalls.Count, "Success removes retry record");
    }

    static void TaskbarScaleRetry()
    {
        var w = Win32.Add(1, 101, "Main");
        var c = NewConfig(); c.HideTaskbarWhenScaled = true;
        var e = new HideEngine(c);
        Equal(1, e.ScaleWindowEntry(w.Hwnd, 50), "Scaled window");
        TaskbarList.FailShow = true;
        Equal(1, e.ScaleWindowEntry(w.Hwnd, 100), "Returned to original scale");
        Equal(1, TaskbarList.ShowCalls.Count, "Failed show at 100 percent");
        TaskbarList.FailShow = false;
        e.RestoreTaskbarButtons();
        Equal(2, TaskbarList.ShowCalls.Count, "Failed scale restore record retried");
        e.RestoreTaskbarButtons();
        Equal(2, TaskbarList.ShowCalls.Count, "Successful scale retry removed record");
    }

    // 缩放基准必须跨 pid、跨重启存活：否则游戏重开后"已缩小的尺寸"会被当成原始尺寸，
    // 按 100% 也放不回去（DNF 被卡在 534x300 就是这条）。
    static void ScaleBaseSurvivesReload()
    {
        var w = Win32.Add(1, 101, "Game");
        var e = new HideEngine(NewConfig());
        Equal(1, e.ScaleProcess("target", 50), "First scale");
        Equal(400, w.Rect.right - w.Rect.left, "Half width");
        Equal(300, w.Rect.bottom - w.Rect.top, "Half height");

        // 游戏重开：老窗口消失、新 pid 出现，按 pid 记的会话基准全部失效
        Win32.Windows.Clear();
        var w2 = Win32.Add(2, 202, "Game");
        w2.Rect = new RECT { left = 40, top = 50, right = 440, bottom = 350 }; // 仍是缩小后的尺寸
        Process.Add(202, "target");
        var e2 = new HideEngine(NewConfig()); // 程序重启：内存基准为空，只剩落盘的持久基准

        Equal(1, e2.ScaleProcess("target", 100), "Restore after pid change");
        Equal(800, w2.Rect.right - w2.Rect.left, "Original width recovered");
        Equal(600, w2.Rect.bottom - w2.Rect.top, "Original height recovered");
    }

    // DNF 主窗口类名是中文：旧版用 ASCII 落盘会写成 "??????"，键互相覆盖 → 基准丢失
    static void ScaleBaseNonAsciiClass()
    {
        var w = Win32.Add(1, 101, "地下城与勇士");
        var e = new HideEngine(NewConfig());
        Equal(1, e.ScaleProcess("target", 50), "First scale");
        Equal(1, e.ScaleProcess("target", 50), "Repeated scale");
        Equal(400, w.Rect.right - w.Rect.left, "Repeated scale does not accumulate");

        var e2 = new HideEngine(NewConfig());
        Equal(1, e2.ScaleProcess("target", 100), "Restore after reload");
        Equal(800, w.Rect.right - w.Rect.left, "Original width recovered");
    }

    // 可缩放的游戏窗口：用户在游戏里改了分辨率后，缩放必须按"当前窗口尺寸"算。
    // 反例（0.1.44 的 bug）：拿历史基准 1600x900 去乘比例，1067x600 的 50% 被算成 800x450。
    static void ScaleFollowsUserResize()
    {
        var w = Win32.Add(1, 101, "Game");
        var e = new HideEngine(NewConfig());
        Equal(1, e.ScaleWindowEntry(w.Hwnd, 50), "First scale");
        Equal(400, w.Rect.right - w.Rect.left, "Half of original width");

        // 用户把窗口改成 1200x720（等价于游戏内把 1067x600 改成 1280x720）
        w.Rect = new RECT { left = 40, top = 50, right = 1240, bottom = 770 };

        Equal(1, e.ScaleWindowEntry(w.Hwnd, 50), "Scale after user resize");
        Equal(600, w.Rect.right - w.Rect.left, "Half of the new width");
        Equal(360, w.Rect.bottom - w.Rect.top, "Half of the new height");

        // 还原必须回到用户改后的尺寸，而不是最初那个
        Equal(1, e.ScaleWindowEntry(w.Hwnd, 100), "Restore after user resize");
        Equal(1200, w.Rect.right - w.Rect.left, "Restored to user width");
        Equal(720, w.Rect.bottom - w.Rect.top, "Restored to user height");
    }

    // 旧版 scale_base.txt 只有基准、没有"上次设置的尺寸"：无法确认用户是否改过窗口，
    // 必须按当前尺寸算。否则 1067x600 会被按历史 1600x900 缩放（0.1.44 的实际故障）。
    static void LegacyBaseWithoutAppliedUsesCurrentSize()
    {
        var w = Win32.Add(1, 101, "Game");
        File.WriteAllText(Path.Combine(Program.DataRoot, "scale_base.txt"),
            "# 缩放基准\r\ntarget|Game@11,90,1611,990\r\n", new UTF8Encoding(false));
        var e = new HideEngine(NewConfig());
        Equal(1, e.ScaleWindowEntry(w.Hwnd, 50), "Scale with legacy base");
        Equal(400, w.Rect.right - w.Rect.left, "Current width used instead of legacy 1600");
        Equal(300, w.Rect.bottom - w.Rect.top, "Current height used instead of legacy 900");
    }

    // 已缩小着的状态下用户又改了分辨率：下一次缩放同样以新尺寸为准
    static void ScaleAfterUserResizeWhileShrunk()
    {
        var w = Win32.Add(1, 101, "Game");
        var e = new HideEngine(NewConfig());
        Equal(1, e.ScaleWindowEntry(w.Hwnd, 50), "First scale");
        Equal(400, w.Rect.right - w.Rect.left, "Shrunk to half");

        // 512x300 时游戏内改成 1280x720
        w.Rect = new RECT { left = 40, top = 50, right = 1320, bottom = 770 };

        Equal(1, e.ScaleWindowEntry(w.Hwnd, 50), "Scale after resize while shrunk");
        Equal(640, w.Rect.right - w.Rect.left, "Half of 1280");
        Equal(360, w.Rect.bottom - w.Rect.top, "Half of 720");

        Equal(1, e.ScaleWindowEntry(w.Hwnd, 100), "Restore after resize while shrunk");
        Equal(1280, w.Rect.right - w.Rect.left, "Back to 1280");
        Equal(720, w.Rect.bottom - w.Rect.top, "Back to 720");
    }

    // 缩放后窗口自己隐身（游戏被改尺寸后自缩/黑屏）：必须回滚，不能把窗口留在坏状态
    static void ScaleRollsBackWhenWindowVanishes()
    {
        var w = Win32.Add(1, 101, "Game");
        w.HideWhenResized = true; // 一旦改尺寸就隐身
        w.FailShow = true;        // 而且拉不回来
        var e = new HideEngine(NewConfig());
        Equal(0, e.ScaleWindowEntry(w.Hwnd, 50), "Scale must report failure");
        Equal(800, w.Rect.right - w.Rect.left, "Rolled back to pre-scale width");
        Equal(100, e.GetWindowScalePct(w.Hwnd), "Failed scale must not stick");
    }

    static void TaskbarHideFailure()
    {
        Win32.Add(1, 101, "Main");
        var c = NewConfig(); c.HideTaskbarWhenScaled = true; c.Scale["target"] = 50;
        var e = new HideEngine(c);
        TaskbarList.FailHide = true;
        e.ApplyTaskbarOption();
        Equal(1, TaskbarList.HideCalls.Count, "Hide attempted");
        e.RestoreTaskbarButtons();
        Equal(0, TaskbarList.ShowCalls.Count, "Failed hide must not create restore record");
    }

    static void TaskbarReplacement()
    {
        Win32.Add(1, 101, "Main");
        var c = NewConfig(); c.HideTaskbarWhenScaled = true; c.Scale["target"] = 50;
        var e = new HideEngine(c);
        e.ApplyTaskbarOption();
        Win32.Add(1, 202, "Replacement");
        e.RestoreTaskbarButtons(); e.RestoreTaskbarButtons();
        Equal(0, TaskbarList.ShowCalls.Count, "Stale taskbar record cannot affect replacement");
    }

    static void StopRejectsQueuedHide(bool restore)
    {
        var first = Win32.Add(1, 101, "First");
        var e = new HideEngine(NewConfig());
        e.HideWindow(first.Hwnd);
        var later = Win32.Add(2, 101, "Later");
        // Own the gate solely to establish an already queued HideWindow, then call
        // Stop reentrantly on this thread. This avoids relying on Monitor fairness
        // to decide which of two waiting operations wins. No engine state is changed.
        var field = typeof(HideEngine).GetField("operationGate", BindingFlags.Instance | BindingFlags.NonPublic);
        Check(field != null, "Operation gate required for deterministic queue setup");
        var gate = field.GetValue(e);
        Worker hide = null;
        try
        {
            lock (gate)
            {
                hide = new Worker(delegate { return e.HideWindow(later.Hwnd); });
                hide.WaitQueued();
                e.Stop(restore);
            }
        }
        finally { if (hide != null) hide.Join(); }
        Equal(0, hide.Result, "Stop rejects hide queued before shutdown");
        Equal(1, Win32.HideCalls, "Queued hide must issue no native command");
        Check(later.Visible, "Queued window stays visible");
        Equal(restore, first.Visible, "Stop restore option");
        Equal(restore ? 0 : 1, e.HiddenCount, "Stop recovery record count");
        if (restore) NoState(); else HasState(1);
        int enums = Win32.EnumCalls;
        Equal(0, e.HideAll(), "HideAll after Stop rejected");
        Equal(0, e.WatchStep(), "Watch after Stop rejected");
        Equal(0, e.ScaleWindowEntry(later.Hwnd, 50), "Scale after Stop rejected");
        Equal(enums, Win32.EnumCalls, "Stopped operations skip window enumeration");
    }

    static void PendingSuspension()
    {
        var e = new HideEngine(NewConfig());
        Check(!e.HasActiveSession, "Initial session inactive");
        AudioMuter.Suspended.Add(101);
        Check(e.HasActiveSession, "Pending audio suspension needs restore even without windows");
        Equal(0, e.RestoreAll(), "Audio-only restore has no windows");
        Equal(0, AudioMuter.PendingSuspendCount, "Restore resumes pending suspensions");
        Check(!e.HasActiveSession, "Audio-only session cleared");
    }

    static void RecoveryRoundTrip()
    {
        var w = Win32.Add(1, 101, "Main|percent%unicode\u7a97");
        w.Placement.flags = 2;
        w.Placement.ptMinPosition = new POINT { x = 11, y = 12 };
        w.Placement.ptMaxPosition = new POINT { x = 13, y = 14 };
        var c = NewConfig();
        var e = new HideEngine(c);
        e.HideWindow(w.Hwnd);
        HasState(1);
        var loaded = new HideEngine(c);
        Equal(1, loaded.HiddenCount, "Recovery loaded");
        var entry = loaded.Entries[0];
        Equal(w.Hwnd, entry.Hwnd, "Recovery HWND");
        Equal(w.Pid, entry.Pid, "Recovery PID");
        Equal(w.Class, entry.Class, "Escaped class round trip");
        Equal("target", entry.ProcName, "Process name round trip");
        Equal(Process.GetProcessById(101).StartTime.Ticks, entry.ProcessStartTicks, "Process identity round trip");
        Equal(2, entry.Placement.flags, "Placement flags");
        Equal(11, entry.Placement.ptMinPosition.x, "Min position");
        Equal(14, entry.Placement.ptMaxPosition.y, "Max position");
        Equal(840, entry.BaseRect.right, "Base size round trip");
        Equal(1, loaded.RestoreAll(), "Reloaded recovery usable");
        NoState();
    }

    static void ConfigNormalization()
    {
        Equal("game", Config.NormProc("  GAME.ExE  "), "Normalize executable suffix and casing");
        var names = Config.NormalizeProcs(Config.ParseList(" One.exe, TWO ; one ; two.EXE, Three.exe"));
        Equal("one,two,three", string.Join(",", names.ToArray()), "Normalized stable deduplication");
        Equal(25, HideEngine.ClampScale(-1), "Scale minimum");
        Equal(100, HideEngine.ClampScale(101), "Scale maximum");
        Equal(60, HideEngine.ClampScale(60), "Scale within range");
    }

    static void ProcessExactMatch()
    {
        var c = new Config();
        c.Processes.Add(" DNF.ExE ");
        Check(c.MatchesProcess("dnf"), "Exact name ignores configured casing and executable suffix");
        Check(c.MatchesProcess(" DNF.EXE "), "Exact candidate is normalized too");
        foreach (string name in new[] { "dnfhelper", "mydnf", "dn", "other" })
            Check(!c.MatchesProcess(name), "Exact rule must not match " + name);
    }

    static void ProcessKeywordMatch()
    {
        var c = new Config();
        c.Processes.Add("Exact.EXE");
        c.ProcessKeywords.Add(" GaMe.ExE ");
        c.ProcessKeywords.Add("地下城");
        foreach (string name in new[] { "game", "GAME.EXE", "myGAMEhelper.exe", "prefix-game-suffix", "地下城与勇士.exe", "启动地下城助手" })
            Check(c.MatchesProcess(name), "Any normalized keyword matches " + name);
        Check(c.MatchesProcess("EXACT.exe"), "Exact rules still match alongside keywords");
        foreach (string name in new[] { "exact-helper", "gam", "unrelated" })
            Check(!c.MatchesProcess(name), "Mixed rules must not match " + name);
    }

    static void ProcessExclusionMatch()
    {
        var c = new Config();
        c.Processes.Add("gameclient");
        c.ProcessKeywords.Add("game");
        c.ProcessExclusions.Add(" GAMECLIENT.ExE ");
        Check(!c.MatchesProcess("gameclient"), "Exclusion wins over both exact and keyword rules");
        Check(!c.MatchesProcess("GAMECLIENT.EXE"), "Exclusion normalizes candidate casing and suffix too");
        Check(c.MatchesProcess("gameclient-helper"), "Exclusion does not suppress a longer process name");
        Check(c.MatchesProcess("my-gameclient"), "Exclusion does not suppress a prefixed process name");
        Check(c.MatchesProcess("game"), "Other keyword matches remain enabled");
    }

    static void ProcessEmptyKeywords()
    {
        var c = new Config();
        Check(!c.MatchesProcess("target"), "No rules match no processes");
        c.ProcessKeywords.AddRange(new[] { "", " \t ", ".ExE", null });
        foreach (string name in new[] { "target", "unrelated", "", " \t ", ".exe", null })
            Check(!c.MatchesProcess(name), "Empty normalized keywords must not match " + (name ?? "<null>"));
        c.ProcessKeywords.Add("target");
        Check(c.MatchesProcess("my-target-helper"), "Empty entries do not disable a valid keyword");
        Check(!c.MatchesProcess("unrelated"), "Empty entries do not broaden a valid keyword");
    }

    static void ConfigProcessRulesRoundTrip()
    {
        Equal("manual", new Config().ProcessInputMode, "New configs default to manual input");
        string path = NewConfig().Path;
        File.WriteAllText(path,
            "[Targets]\r\nProcesses=Exact.EXE, TARGET\r\n" +
            "ProcessKeywords=GAME.ExE; 地下城\r\nProcessExclusions=GameClient.ExE\r\nProcessInputMode=running\r\n", Encoding.UTF8);
        var c = Config.Load(path);
        Equal("running", c.ProcessInputMode, "Input mode is read from Targets");
        Equal("game,地下城", string.Join(",", c.ProcessKeywords.ToArray()), "Keywords are parsed and normalized from Targets");
        Equal("gameclient", string.Join(",", c.ProcessExclusions.ToArray()), "Exclusions are parsed and normalized from Targets");
        foreach (string mode in new[] { "manual", "running" })
        {
            c.ProcessInputMode = mode;
            Config.WriteCurrent(c, path);
            var loaded = Config.Load(path);
            Equal(mode, loaded.ProcessInputMode, "Input mode round trip");
            Equal("exact,target", string.Join(",", loaded.Processes.ToArray()), "Exact names remain separate");
            Equal("game,地下城", string.Join(",", loaded.ProcessKeywords.ToArray()), "Keywords including Chinese survive save/load");
            Equal("gameclient", string.Join(",", loaded.ProcessExclusions.ToArray()), "Exact exclusions survive save/load");
            Check(!loaded.MatchesProcess("GAMECLIENT.exe") && loaded.MatchesProcess("gameclient-helper"),
                "Saved exclusion overrides a keyword without suppressing similar names");
            Check(loaded.MatchesProcess("EXACT.exe") && loaded.MatchesProcess("target"), "Multiple exact rules survive save/load");
            Check(loaded.MatchesProcess("myGAMEhelper.exe") && loaded.MatchesProcess("地下城与勇士"),
                "Both keyword rules remain active in " + mode + " input mode");
            Check(!loaded.MatchesProcess("exact-helper") && !loaded.MatchesProcess("unrelated"),
                "Save/load preserves the boundary between exact names and keywords");
        }
    }

    static void ConfigLegacyProcessRules()
    {
        string path = NewConfig().Path;
        File.WriteAllText(path, "[Targets]\r\nProcesses=DNF.EXE, TARGET\r\n", Encoding.UTF8);
        var legacy = Config.Load(path);
        Config.WriteCurrent(legacy, path);
        foreach (var c in new[] { legacy, Config.Load(path) })
        {
            Equal("manual", c.ProcessInputMode, "Missing legacy input mode defaults to manual");
            Equal(0, c.ProcessKeywords.Count, "Legacy exact names are not migrated into keywords");
            Equal(0, c.ProcessExclusions.Count, "Legacy config does not introduce exclusions");
            Check(c.MatchesProcess("dnf.exe") && c.MatchesProcess("TARGET"), "Legacy exact names still match");
            Check(!c.MatchesProcess("dnfhelper") && !c.MatchesProcess("my-target"),
                "Legacy config keeps exact matching before and after save");
        }
    }

    static void HideAllProcessRules()
    {
        var c = NewConfig();
        c.ProcessKeywords.Add(" GaMe.ExE ");
        c.ProcessKeywords.Add("地下城");
        Process.Add(303, "myGAMEhelper");
        Process.Add(404, "地下城与勇士");
        Process.Add(505, "target-helper");
        var exact = Win32.Add(1, 101, "Main");
        var keyword = Win32.Add(2, 303, "Main");
        var chinese = Win32.Add(3, 404, "Main");
        var nearExact = Win32.Add(4, 505, "Main");
        var unrelated = Win32.Add(5, 202, "Main");
        var e = new HideEngine(c);
        Equal(3, e.HideAll(), "HideAll combines exact names with both keyword rules");
        Check(!exact.Visible && !keyword.Visible && !chinese.Visible, "Matching windows are actually hidden");
        Check(nearExact.Visible && unrelated.Visible, "Exact-name substrings and unrelated windows stay visible");
        Equal(3, e.HiddenCount, "Only matching windows get recovery entries");
        Equal(3, e.RestoreAll(), "All exact and keyword windows can be restored");
        Check(exact.Visible && keyword.Visible && chinese.Visible, "Restore shows all matching windows");
        NoState();
    }

    // DNFC 外置聊天是独立进程 DnfcChatWindow，隐藏 dnfc 时应一并藏起
    static void DnfcCompanionChatHide()
    {
        var c = NewConfig();
        c.Processes.Clear();
        c.Processes.Add("dnfc");
        Process.Add(601, "dnfc");
        Process.Add(602, "DnfcChatWindow");
        Process.Add(603, "unrelated");
        var main = Win32.Add(10, 601, "UnityWndClass");
        var chat = Win32.Add(11, 602, "HwndWrapper[DnfcChatWindow.exe;;guid]");
        var other = Win32.Add(12, 603, "Main");
        var e = new HideEngine(c);
        Equal(2, e.HideAll(), "Hide dnfc also hides DnfcChatWindow");
        Check(!main.Visible && !chat.Visible, "Main and companion chat are hidden");
        Check(other.Visible, "Unrelated process stays visible");
        Equal(2, e.RestoreAll(), "Both dnfc windows restore");
        Check(main.Visible && chat.Visible, "Main and chat restored");
        NoState();
    }

    static void KeywordSessionWatches()
    {
        var c = NewConfig();
        c.Processes.Clear();
        c.ProcessKeywords.Add(" GaMe.ExE ");
        var unrelated = Win32.Add(1, 202, "Main");
        var e = new HideEngine(c);
        Equal(0, e.HideAll(), "No matching process is running when the keyword session starts");
        Check(e.HasActiveSession, "Keyword-only session remains active without initial matches");
        Process.Add(303, "myGAMEclient");
        var first = Win32.Add(2, 303, "Main");
        Process.Add(404, "unrelated-client");
        var otherNew = Win32.Add(3, 404, "Main");
        Equal(1, e.WatchStep(), "Watcher finds a newly started keyword-matching process");
        Check(!first.Visible && unrelated.Visible && otherNew.Visible, "Watcher hides only the matching new process");
        var laterWindow = Win32.Add(4, 303, "Later");
        Process.Add(505, "another-GAME-helper");
        var laterProcess = Win32.Add(5, 505, "Main");
        Equal(2, e.WatchStep(), "Later ticks discover both new windows and new matching PIDs");
        Check(!laterWindow.Visible && !laterProcess.Visible, "Both later matching windows are actually hidden");
        Equal(3, e.HiddenCount, "Watcher records each matching window once");
        Equal(3, e.RestoreAll(), "Keyword session restores every discovered window");
        Check(first.Visible && laterWindow.Visible && laterProcess.Visible, "All watched windows are restored");
        Process.Add(606, "game-after-restore");
        var afterRestore = Win32.Add(6, 606, "Main");
        Equal(0, e.WatchStep(), "Restore cancels keyword watching");
        Check(afterRestore.Visible, "New matching process stays visible after cancellation");
        NoState();
    }

    static void ConfigParsing()
    {
        string path = NewConfig().Path;
        File.WriteAllText(path,
            "; comment\r\n[TaRgEtS]\r\nProcesses = Target.EXE; target, Other\r\nExtraClasses= CHAT ; chat\r\n" +
            "[ProcessScale]\r\nTARGET.exe=25\r\nOther=100\r\nlow=24\r\nhigh=101\r\nbad=no\r\n" +
            "[Options]\r\nWatchIntervalMs=no\r\nListMode=invalid\r\nRemidonRebind=0\r\n" +
            "MuteOnHide=0\r\nSuspendOnHide=1\r\nHideTaskbarWhenScaled=1\r\n", Encoding.UTF8);
        var c = Config.Load(path);
        Equal("target,other", string.Join(",", c.Processes.ToArray()), "Parsed process names");
        Equal(25, c.GetScale("TARGET"), "Scale dictionary case insensitive");
        Equal(100, c.GetScale("unknown"), "Missing scale defaults to 100");
        Equal(2, c.Scale.Count, "Invalid scale values discarded");
        Equal(100, c.WatchIntervalMs, "Invalid interval clamped");
        Equal("process", c.ListMode, "Invalid mode fallback");
        Check(!c.RemindOnRebind, "Legacy reminder spelling accepted");
        Check(!c.MuteOnHide && c.SuspendOnHide && c.HideTaskbarWhenScaled, "Parsed audio/taskbar flags");
        Check(c.ExtraClasses.Contains("dnf_wnd_chat"), "Built-in extra class retained");
        Equal(File.GetLastWriteTimeUtc(path), c.MTime, "Config timestamp");
    }

    static void ConfigRoundTrip()
    {
        var c = NewConfig(); c.ExtraClasses.Add("custom");
        c.HideHotkey = "Ctrl+F1"; c.ShowHotkey = "Alt+F2"; c.ScaleHotkey = "Shift+F3";
        c.WatchIntervalMs = 750; c.RestoreOnExit = false; c.HideTaskbarWhenScaled = true;
        c.MuteOnHide = false; c.ShowBackgroundProcs = true; c.SuspendOnHide = true;
        c.ListMode = "window"; c.RemindOnRebind = false;
        c.AutoCleanMem = true; c.AutoCleanMemPercent = 70; c.MemMonitor = false; c.HideMemTray = true;
        c.Scale["target"] = 50; c.Scale["other"] = 100;
        Config.WriteCurrent(c, c.Path);
        var loaded = Config.Load(c.Path);
        Equal("target", string.Join(",", loaded.Processes.ToArray()), "Process list saved");
        Check(loaded.ExtraClasses.Contains("custom"), "Extra classes saved");
        Equal(c.HideHotkey, loaded.HideHotkey, "Hide hotkey saved");
        Equal(c.ShowHotkey, loaded.ShowHotkey, "Show hotkey saved");
        Equal(c.ScaleHotkey, loaded.ScaleHotkey, "Scale hotkey saved");
        Equal(750, loaded.WatchIntervalMs, "Watcher interval saved");
        Check(!loaded.RestoreOnExit && loaded.HideTaskbarWhenScaled && !loaded.MuteOnHide
            && loaded.ShowBackgroundProcs && loaded.SuspendOnHide && !loaded.RemindOnRebind,
            "All option flags survive save/load");
        Equal("window", loaded.ListMode, "Window mode saved");
        Check(loaded.AutoCleanMem, "Auto memory clean flag saved");
        Check(!loaded.MemMonitor && loaded.HideMemTray, "Memory monitor and tray icon flags saved");
        Equal(70, loaded.AutoCleanMemPercent, "Auto memory clean threshold saved");
        Equal(50, loaded.GetScale("target"), "Custom scale saved");
        Equal(100, loaded.GetScale("other"), "100 percent defaults after omitted entry");
        Check(!loaded.Scale.ContainsKey("other"), "100 percent need not be persisted");
    }

    static void ConfigReminderKeys()
    {
        string path = NewConfig().Path;
        foreach (string key in new[] { "RemindOnRebind", "RemidonRebind" })
        {
            foreach (bool value in new[] { false, true })
            {
                File.WriteAllText(path, "[Options]\r\n" + key + "=" + (value ? "1" : "0") + "\r\n");
                var loaded = Config.Load(path);
                Equal(value, loaded.RemindOnRebind, key + " parsed");
                Config.WriteCurrent(loaded, path);
                Check(File.ReadAllText(path).Contains("RemindOnRebind=" + (value ? "1" : "0")),
                    "Reminder saved with current spelling");
                Equal(value, Config.Load(path).RemindOnRebind, key + " save/load round trip");
            }
        }
    }

    static void ConfigDefaults()
    {
        string path = NewConfig().Path;
        Check(!File.Exists(path), "Fresh scratch config");
        var c = Config.Load(path);
        Check(File.Exists(path), "Missing config generated");
        Equal("dnf", c.Processes[0], "Default target normalized");
        Equal(0, c.ProcessKeywords.Count, "Default config has no keyword rules");
        Equal(0, c.ProcessExclusions.Count, "Default config has no exclusions");
        Equal("manual", c.ProcessInputMode, "Default process input mode");
        Equal(500, c.WatchIntervalMs, "Default interval");
        Equal("process", c.ListMode, "Default list mode");
        Check(c.RestoreOnExit && c.MuteOnHide && !c.SuspendOnHide && !c.HideTaskbarWhenScaled,
            "Default recovery/audio/taskbar options");
        Check(c.ExtraClasses.Contains("dnf_wnd_chat"), "Default extra class normalized");
    }
}
