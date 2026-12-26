// Program.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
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
static class Program
{
    public const string Version = "0.1.75";
    internal const string SingleInstanceMutexName = @"Local\quickHide_SingleInstance";
    internal const string ShowHomeEventName = @"Local\quickHide_ShowHome";
    internal static EventWaitHandle ShowHomeEvent;
    public const string ApiBase = "https://loveteemo.com";
    // 数据目录（ini/日志/状态文件统一放这里）
    public const string ReleasePageUrl = ApiBase + "/software/QuickHide";
    public const string UpdateApiUrl = ApiBase + "/web/software/latest?app=QuickHide";
    internal static string DataDir;
    [STAThread]
    static void Main(string[] args)
    {
        // 数据目录固定在 %APPDATA%\quickHide（与 exe 位置无关，dist 版本目录下配置/状态不丢失）
        DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "quickHide");
        try { if (!Directory.Exists(DataDir)) Directory.CreateDirectory(DataDir); } catch { }
        // 旧版配置迁移：exe 目录里有 ini 而 AppData 还没有 → 拷贝过去
        try
        {
            string exeIni = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "quickHide.ini");
            if (!File.Exists(Path.Combine(DataDir, "quickHide.ini")) && File.Exists(exeIni))
                File.Copy(exeIni, Path.Combine(DataDir, "quickHide.ini"));
        }
        catch { }
        string configPath = Path.Combine(DataDir, "quickHide.ini");
        string mode = "gui";
        foreach (string a in args)
        {
            string t = a.ToLowerInvariant();
            if (t.StartsWith("--config=") || t.StartsWith("/config=")) configPath = a.Substring(a.IndexOf('=') + 1).Trim('"');
            else if (t == "--hide" || t == "/hide") mode = "hide";
            else if (t == "--show" || t == "/show") mode = "show";
            else if (t == "--toggle" || t == "/toggle") mode = "toggle";
            else if (t == "--status" || t == "/status") mode = "status";
        }

        Config cfg = Config.Load(configPath);
        HideEngine engine = new HideEngine(cfg);

        if (mode != "gui")
        {
            RunCli(engine, mode);
            return;
        }

        // 同版本再次启动（任务栏固定图标等）只唤起已有主页，避免杀进程冷启动拖慢 2–3 秒。
        // 仅当本进程版本更新时才走下面的接管。
        if (TryActivateRunningGui()) return;

        // 升级即接管：先结束正在运行的旧实例（quickHide* 前缀匹配，含版本后缀命名），
        // WaitForExit 确保旧实例的热键/Mutex 已释放，再由本实例拿锁接管。
        KillOtherQuickHideInstances();

        // 单实例锁（旧实例已退出，正常必然拿到；拿不到说明有杀不掉的实例，直接退出不重复运行）
        bool mutexOwner;
        var instMutex = new Mutex(true, SingleInstanceMutexName, out mutexOwner);
        if (!mutexOwner)
        {
            TryActivateRunningGui();
            return;
        }

        ShowHomeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowHomeEventName);

        AudioMuter.ResumePendingSuspended();
        TrimLog(Path.Combine(DataDir, "ui_error.log")); // 收掉历史遗留的超大诊断日志

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (s, e) => LogUiError(e.Exception);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => LogUiError(e.ExceptionObject as Exception);

        Application.Run(new TrayContext(cfg, engine));
        GC.KeepAlive(instMutex); // 保持 Mutex 到进程退出
        GC.KeepAlive(ShowHomeEvent);
    }

    static void KillOtherQuickHideInstances()
    {
        try
        {
            int selfPid = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcesses())
            {
                string n = p.ProcessName;
                if (p.Id == selfPid) { p.Dispose(); continue; }
                if (!IsQuickHideProcessName(n)) { p.Dispose(); continue; }
                try
                {
                    p.Kill();
                    p.WaitForExit(1500);
                }
                catch { }
                p.Dispose();
            }
        }
        catch { }
    }

    static bool IsQuickHideProcessName(string name)
    {
        return name.Equals("quickHide", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("quickHide-", StringComparison.OrdinalIgnoreCase);
    }

    static bool SingleInstanceMutexExists()
    {
        try
        {
            using (Mutex.OpenExisting(SingleInstanceMutexName)) return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; }
        catch (UnauthorizedAccessException) { return true; }
        catch { return false; }
    }

    // 已有更新或同版本实例时返回 false，由调用方唤起；仅本进程版本更高才接管。
    internal static bool ShouldTakeOverRunningInstance()
    {
        string newest = null;
        bool any = false;
        int selfPid = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == selfPid) continue;
                if (!IsQuickHideProcessName(p.ProcessName)) continue;
                any = true;
                string ver = VersionFromProcess(p);
                if (ver != null && (newest == null || CompareVersion(ver, newest) > 0)) newest = ver;
            }
            catch { }
            finally { p.Dispose(); }
        }
        if (!any) return true;
        if (newest == null) return false;
        return CompareVersion(Version, newest) > 0;
    }

    static string VersionFromProcess(Process p)
    {
        string n = p.ProcessName ?? "";
        if (n.StartsWith("quickHide-", StringComparison.OrdinalIgnoreCase) && n.Length > 10)
            return n.Substring(10);
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(p.MainModule.FileName);
            if (!string.IsNullOrEmpty(vi.ProductVersion)) return vi.ProductVersion.Trim();
            if (!string.IsNullOrEmpty(vi.FileVersion)) return vi.FileVersion.Trim();
        }
        catch { }
        return null;
    }

    static int FindRunningQuickHidePid()
    {
        int selfPid = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcesses())
        {
            try
            {
                if (p.Id != selfPid && IsQuickHideProcessName(p.ProcessName)) return p.Id;
            }
            catch { }
            finally { p.Dispose(); }
        }
        return 0;
    }

    internal static bool TryActivateRunningGui()
    {
        if (!SingleInstanceMutexExists()) return false;
        if (ShouldTakeOverRunningInstance()) return false;
        int pid = FindRunningQuickHidePid();
        if (pid > 0) AllowSetForegroundWindow(pid);
        for (int i = 0; i < 40; i++)
        {
            try
            {
                using (var ev = EventWaitHandle.OpenExisting(ShowHomeEventName))
                {
                    ev.Set();
                    return true;
                }
            }
            catch { Thread.Sleep(50); }
        }
        return false; // 旧版没有唤起事件，交给接管逻辑
    }

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int dwProcessId);

    internal static void WriteRecoveryFile(string path, string text, Encoding encoding)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, encoding))
            {
                writer.Write(text);
                writer.Flush();
                stream.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void LogUiError(Exception ex)
    {
        LogText(ex == null ? "(unknown)" : ex.ToString());
    }

    public static void LogText(string msg)
    {
        try
        {
            string path = Path.Combine(DataDir, "ui_error.log");
            // 诊断日志会被缩放/静音轮询持续写入，必须封顶：
            // 旧版本没有上限，实测已经长到 111MB，既占盘又拖慢每次追加。
            if (++logWrites % 200 == 0) TrimLog(path);
            File.AppendAllText(path, DateTime.Now + "  " + msg + "\r\n\r\n");
        }
        catch { }
    }

    static int logWrites;

    // 超过阈值只保留最后 512KB；启动时也调用一次，把历史遗留的超大日志收掉。
    // 只读文件尾部字节：整文件读进内存会给启动瞬间造成几百 MB 峰值（实测 111MB 日志 → 375MB 工作集）。
    internal static void TrimLog(string path, long limitBytes = 4L * 1024 * 1024)
    {
        const int keep = 512 * 1024;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= limitBytes) return;

            byte[] tail = new byte[keep];
            int read;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                fs.Seek(-keep, SeekOrigin.End);
                read = 0;
                while (read < keep)
                {
                    int n = fs.Read(tail, read, keep - read);
                    if (n <= 0) break;
                    read += n;
                }
            }

            // 从完整的一行开始，避免把 UTF-8 字符切断成乱码
            int start = 0;
            for (int i = 0; i < read; i++) if (tail[i] == (byte)'\n') { start = i + 1; break; }

            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
            {
                byte[] head = Encoding.UTF8.GetBytes("（日志超限，旧内容已截断）\r\n");
                fs.Write(head, 0, head.Length);
                fs.Write(tail, start, read - start);
            }
        }
        catch { }
    }

    // ---------- 运行日志（run.log）：用户反馈问题时附上，用于定位环境/操作/热键问题 ----------
    internal static string RunLogPath { get { return Path.Combine(DataDir, "run.log"); } }

    internal static void LogRun(string msg)
    {
        try
        {
            File.AppendAllText(RunLogPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + msg + "\r\n");
        }
        catch { }
    }

    // 启动会话头：设备型号 / 系统版本 / 程序版本 / 配置摘要
    internal static void LogSessionStart(Config cfg)
    {
        try
        {
            string path = RunLogPath;
            // 与 ui_error.log 同一套尾读裁剪，避免整文件读入造成启动峰值
            TrimLog(path, 2L * 1024 * 1024);
            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("========== 启动 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " ==========");
            sb.AppendLine("程序版本：" + Version);
            sb.AppendLine("系统版本：" + OsName() + "  " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? "  64位" : "  32位"));
            sb.AppendLine("设备型号：" + DeviceModel());
            sb.AppendLine("CPU：" + CpuName());
            sb.AppendLine("内存：" + RamGB() + " GB");
            Rectangle vs = SystemInformation.VirtualScreen;
            Size pm = SystemInformation.PrimaryMonitorSize;
            sb.AppendLine("屏幕：" + pm.Width + "x" + pm.Height + "（虚拟桌面 " + vs.Width + "x" + vs.Height + "）");
            sb.AppendLine("管理员权限：" + (IsElevated() ? "是" : "否"));
            sb.AppendLine("隐藏清单：" + string.Join(",", cfg.Processes.ToArray()));
            sb.AppendLine("进程关键词：" + string.Join(",", cfg.ProcessKeywords.ToArray()) + "  不勾选：" + string.Join(",", cfg.ProcessExclusions.ToArray()));
            sb.AppendLine("热键：隐藏=" + cfg.HideHotkey + "  还原=" + cfg.ShowHotkey + "  缩放=" + cfg.ScaleHotkey + "  模式=" + cfg.ListMode);
            sb.AppendLine("选项：静音=" + (cfg.MuteOnHide ? 1 : 0) + "  暂停=" + (cfg.SuspendOnHide ? 1 : 0) + "  提醒=" + (cfg.RemindOnRebind ? 1 : 0) + "  退出还原=" + (cfg.RestoreOnExit ? 1 : 0));
            File.AppendAllText(path, sb.ToString());
        }
        catch { }
    }

    static string RegValue(string key, string name)
    {
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(key))
            {
                object v = k == null ? null : k.GetValue(name);
                return v == null ? "" : v.ToString().Trim();
            }
        }
        catch { return ""; }
    }

    static string OsName()
    {
        string name = RegValue(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName");
        string disp = RegValue(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
        return (name + " " + disp).Trim();
    }

    // 设备型号：BIOS 里的厂商 + 产品名（台式机/笔记本主板都写这两个键）
    static string DeviceModel()
    {
        string maker = RegValue(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer");
        string product = RegValue(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName");
        string s = (maker + " " + product).Trim();
        return s.Length > 0 ? s + "（" + Environment.MachineName + "）" : Environment.MachineName;
    }

    static string CpuName()
    {
        string c = RegValue(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
        return c.Length > 0 ? c : "未知";
    }

    [DllImport("kernel32.dll")]
    static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKb);

    static string RamGB()
    {
        try
        {
            ulong kb;
            if (GetPhysicallyInstalledSystemMemory(out kb) && kb > 0) return (kb / 1024 / 1024).ToString();
        }
        catch { }
        return "?";
    }

    static bool IsElevated()
    {
        try
        {
            using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    internal static string latestSha; // 最近一次检查更新拿到的官方安装包 SHA256
    internal static string latestFileUrl; // 最近一次检查更新拿到的安装包下载地址

    // 拉取发布服务上的最新版本；失败返回 null（error 为失败原因）
    internal static string FetchLatestVersion(out string date, out string notes, out string error)
    {
        string sha, fileUrl;
        string version = FetchLatestVersion(out date, out notes, out error, out sha, out fileUrl);
        latestSha = sha;
        latestFileUrl = fileUrl;
        return version;
    }

    internal static string FetchLatestVersion(out string date, out string notes, out string error, out string sha, out string fileUrl)
    {
        date = null;
        notes = null;
        error = null;
        sha = null;
        fileUrl = null;
        try
        {
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            using (var wc = new System.Net.WebClient())
            {
                wc.Encoding = Encoding.UTF8;
                wc.Headers[System.Net.HttpRequestHeader.UserAgent] = "quickHide-Client";
                string json = wc.DownloadString(UpdateApiUrl);
                var resp = new System.Web.Script.Serialization.JavaScriptSerializer()
                    .Deserialize<Dictionary<string, object>>(json);
                if (Convert.ToInt32(resp["code"]) == 0)
                {
                    var data = resp["data"] as Dictionary<string, object>;
                    if (data != null)
                    {
                        date = Convert.ToString(data["create_time"]);
                        notes = Convert.ToString(data["release_notes"]);
                        sha = Convert.ToString(data.ContainsKey("sha256") ? data["sha256"] : "");
                        fileUrl = Convert.ToString(data.ContainsKey("file_url") ? data["file_url"] : "");
                        return Convert.ToString(data["version"]);
                    }
                }
                else
                {
                    error = Convert.ToString(resp.ContainsKey("msg") ? resp["msg"] : resp["message"]);
                }
            }
        }
        catch
        {
            error = "检查失败：网络不可用或发布服务未部署";
        }
        return null;
    }

    internal static int CompareVersion(string a, string b)
    {
        string[] pa = (a ?? "").Split('.');
        string[] pb = (b ?? "").Split('.');
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = 0, y = 0;
            if (i < pa.Length) int.TryParse(pa[i], out x);
            if (i < pb.Length) int.TryParse(pb[i], out y);
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    static void RunCli(HideEngine engine, string mode)
    {
        switch (mode)
        {
            case "hide":
                {
                    int n = engine.HideAll();
                    Console.WriteLine("OK hidden=" + n);
                    break;
                }
            case "show":
                {
                    int n = engine.RestoreAll();
                    Console.WriteLine("OK restored=" + n);
                    break;
                }
            case "toggle":
                {
                    if (engine.HiddenCount > 0)
                    {
                        int n = engine.RestoreAll();
                        Console.WriteLine("OK restored=" + n);
                    }
                    else
                    {
                        int n = engine.HideAll();
                        Console.WriteLine("OK hidden=" + n);
                    }
                    break;
                }
            case "status":
                {
                    Console.WriteLine("hidden_count=" + engine.HiddenCount);
                    foreach (var e in engine.Entries) Console.WriteLine("hidden hwnd=0x{0:X} pid={1} class={2}", e.Hwnd.ToInt64(), e.Pid, e.Class);
                    break;
                }
        }
        // ShowWindowAsync 是异步的，给目标窗口线程一点时间
        Thread.Sleep(engine.LastActionWindowCount > 0 ? 600 : 0);
    }
}
}
