// AudioMuter.cs —— quickHide 工程拆分文件（v1.3.0 起由单文件拆分而来）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace quickHide
{
// ---------- 进程音频静音（WASAPI，按会话精确控制）----------

static class AudioMuter
{
    static readonly object gate = new object();
    // 会话实例 ID → 静音前的 Mute 状态（用 SetMute，不改用户音量）
    static readonly Dictionary<string, bool> savedMute = new Dictionary<string, bool>();
    static readonly List<Suspension> pending = new List<Suspension>();
    static readonly List<string> unrecognizedEntries = new List<string>();
    static bool suspendStateLoaded;
    static bool suspendStateDirty;

    struct Suspension
    {
        internal readonly uint Pid;
        internal readonly long CreationUtcTicks; // Zero is an unverified legacy PID.

        internal Suspension(uint pid, long creationUtcTicks)
        {
            Pid = pid;
            CreationUtcTicks = creationUtcTicks;
        }
    }

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr reserved, int coInit);
    [DllImport("ole32.dll")]
    static extern void CoUninitialize();

    [DllImport("ntdll.dll")]
    static extern int NtSuspendProcess(IntPtr processHandle);
    [DllImport("ntdll.dll")]
    static extern int NtResumeProcess(IntPtr processHandle);

    const uint PROCESS_SUSPEND_RESUME = 0x0800;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    const uint SYNCHRONIZE = 0x00100000;
    const int ERROR_INVALID_PARAMETER = 87;
    const uint WAIT_OBJECT_0 = 0;
    const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr h, uint milliseconds);
    [DllImport("kernel32.dll")]
    static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

    static string SuspendStateFile()
    {
        return Path.Combine(Program.DataDir, "suspend_state.txt");
    }

    static bool LoadSuspendState()
    {
        if (suspendStateLoaded) return true;
        string raw;
        try { raw = File.ReadAllText(SuspendStateFile(), Encoding.ASCII); }
        catch (FileNotFoundException) { raw = ""; }
        catch (DirectoryNotFoundException) { raw = ""; }
        catch (Exception ex)
        {
            Program.LogText("[AUDIO] 无法读取挂起状态：" + ex.Message);
            return false;
        }

        foreach (string part in raw.Split(','))
        {
            string entry = part.Trim();
            if (entry.Length == 0) continue;
            int separator = entry.IndexOf(':');
            uint pid;
            long ticks = 0;
            if (!uint.TryParse(separator < 0 ? entry : entry.Substring(0, separator),
                    NumberStyles.None, CultureInfo.InvariantCulture, out pid) || pid == 0 ||
                (separator >= 0 && (!long.TryParse(entry.Substring(separator + 1), NumberStyles.None,
                    CultureInfo.InvariantCulture, out ticks) || ticks <= 0 || ticks > DateTime.MaxValue.Ticks)))
            {
                unrecognizedEntries.Add(entry);
                Program.LogText("[AUDIO] 保留无法识别的挂起记录：" + entry);
                continue;
            }
            if (pending.Exists(p => p.Pid == pid && p.CreationUtcTicks == ticks)) continue;
            pending.Add(new Suspension(pid, ticks));
            if (ticks == 0) Program.LogText("[AUDIO] 旧版挂起记录缺少进程创建时间，不能自动恢复 pid=" + pid);
        }
        suspendStateLoaded = true;
        return true;
    }

    static bool SaveSuspendState()
    {
        if (!suspendStateDirty) return true;
        var entries = new List<string>(unrecognizedEntries);
        foreach (Suspension entry in pending)
        {
            string text = entry.Pid.ToString(CultureInfo.InvariantCulture);
            if (entry.CreationUtcTicks != 0)
                text += ":" + entry.CreationUtcTicks.ToString(CultureInfo.InvariantCulture);
            entries.Add(text);
        }
        try
        {
            Program.WriteRecoveryFile(SuspendStateFile(), string.Join(",", entries), Encoding.ASCII);
            suspendStateDirty = false;
            return true;
        }
        catch (Exception ex)
        {
            Program.LogText("[AUDIO] 无法保存挂起状态：" + ex.Message);
            return false;
        }
    }

    internal static int PendingSuspendCount
    {
        get { lock (gate) { LoadSuspendState(); return pending.Count; } }
    }

    static bool TryGetCreationUtcTicks(IntPtr h, out long ticks)
    {
        long creation, exit, kernel, user;
        ticks = 0;
        if (!GetProcessTimes(h, out creation, out exit, out kernel, out user)) return false;
        ticks = DateTime.FromFileTimeUtc(creation).Ticks;
        return true;
    }

    // 新实例启动时调用：恢复上一个实例留下并且能确认身份的进程。
    public static void ResumePendingSuspended()
    {
        lock (gate) ResumeMatching(null);
    }

    // 网游心跳/反作弊在进程挂起后会断线；这些进程只藏窗口，绝不 NtSuspendProcess
    static bool NeverSuspendPid(uint pid)
    {
        try
        {
            using (var p = Process.GetProcessById((int)pid))
            {
                string n = Config.NormProc(p.ProcessName);
                return n == "dnf" || n == "dnfc" || n == "dnfcchatwindow";
            }
        }
        catch { return false; }
    }

    internal static void SuspendTargets(HashSet<uint> pids)
    {
        lock (gate)
        {
            if (pids == null || !LoadSuspendState()) return;
            foreach (uint pid in pids)
            {
                if (pid == 0 || NeverSuspendPid(pid)) continue;
                IntPtr h = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) continue;
                try
                {
                    long ticks;
                    if (!TryGetCreationUtcTicks(h, out ticks) || pending.Exists(p => p.Pid == pid &&
                        (p.CreationUtcTicks == 0 || p.CreationUtcTicks == ticks))) continue;
                    // Journal the identity first so a crash cannot leave an untracked suspension.
                    pending.Add(new Suspension(pid, ticks));
                    suspendStateDirty = true;
                    if (!SaveSuspendState())
                    {
                        pending.RemoveAt(pending.Count - 1);
                        return;
                    }
                    if (NtSuspendProcess(h) < 0)
                    {
                        pending.RemoveAt(pending.Count - 1);
                        suspendStateDirty = true;
                        if (!SaveSuspendState()) return;
                    }
                }
                finally { CloseHandle(h); }
            }
            SaveSuspendState();
        }
    }

    internal static void ResumePid(uint pid)
    {
        lock (gate) ResumeMatching(pid);
    }

    static void ResumeMatching(uint? pid)
    {
        if (!LoadSuspendState()) return;
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            Suspension entry = pending[i];
            if (pid.HasValue && entry.Pid != pid.Value) continue;
            if (!TryResolveSuspension(entry)) continue;
            pending.RemoveAt(i);
            suspendStateDirty = true;
        }
        SaveSuspendState();
    }

    static bool TryResolveSuspension(Suspension entry)
    {
        const uint inspectAccess = PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE;
        bool canResume = entry.CreationUtcTicks != 0;
        IntPtr h = OpenProcess(canResume ? inspectAccess | PROCESS_SUSPEND_RESUME : inspectAccess, false, entry.Pid);
        if (h == IntPtr.Zero && canResume && Marshal.GetLastWin32Error() != ERROR_INVALID_PARAMETER)
        {
            // Resume permission may be denied even when we can prove the original is gone.
            canResume = false;
            h = OpenProcess(inspectAccess, false, entry.Pid);
        }
        if (h == IntPtr.Zero) return Marshal.GetLastWin32Error() == ERROR_INVALID_PARAMETER;
        try
        {
            if (WaitForSingleObject(h, 0) == WAIT_OBJECT_0) return true;
            if (entry.CreationUtcTicks == 0) return false;

            long ticks;
            if (TryGetCreationUtcTicks(h, out ticks))
            {
                if (ticks != entry.CreationUtcTicks) return true; // PID recycled; never resume the replacement.
                if (canResume)
                {
                    int status = NtResumeProcess(h);
                    if (status >= 0)
                    {
                        Program.LogText("[AUDIO] 已恢复进程运行 pid=" + entry.Pid);
                        return true;
                    }
                    Program.LogText("[AUDIO] 恢复进程失败 pid=" + entry.Pid + " NTSTATUS=0x" + status.ToString("X8"));
                }
            }
            return WaitForSingleObject(h, 0) == WAIT_OBJECT_0;
        }
        finally { CloseHandle(h); }
    }

    public static void MuteProcesses(HashSet<uint> pids, bool allowSuspendFallback = true)
    {
        lock (gate)
        {
            if (pids == null || pids.Count == 0) return;
            int hit = 0;
            bool comOk = ForEachSession((c2, vol) =>
            {
                uint spid;
                if (c2.GetProcessId(out spid) == 0 && pids.Contains(spid))
                {
                    string key;
                    if (!TryGetSessionKey(c2, out key) || vol == null) return false;
                    if (savedMute.ContainsKey(key))
                    {
                        if (vol.SetMute(true, IntPtr.Zero) >= 0) hit++;
                    }
                    else
                    {
                        bool wasMuted;
                        if (vol.GetMute(out wasMuted) >= 0 && vol.SetMute(true, IntPtr.Zero) >= 0)
                        {
                            savedMute[key] = wasMuted;
                            hit++;
                        }
                    }
                }
                return true;
            });
            if (comOk && hit > 0) return;
            // 仍有可见窗口的调用方禁止挂起（避免可见窗口假死）。
            if (allowSuspendFallback) SuspendTargets(pids);
        }
    }

    public static void RestoreAllMutes()
    {
        lock (gate)
        {
            if (savedMute.Count > 0)
            {
                var missing = new HashSet<string>(savedMute.Keys);
                bool complete = ForEachSession((c2, vol) =>
                {
                    string key;
                    if (!TryGetSessionKey(c2, out key)) return false;
                    missing.Remove(key);
                    bool original;
                    if (savedMute.TryGetValue(key, out original) && vol != null &&
                        vol.SetMute(original, IntPtr.Zero) >= 0) savedMute.Remove(key);
                    return true;
                });
                if (complete)
                    foreach (string key in missing) savedMute.Remove(key);
            }
            ResumeMatching(null);
        }
    }

    // 还原窗口前调用：先把挂起的目标进程恢复运行（再显示窗口，避免展示冻结画面）
    public static void ResumeAllSuspended()
    {
        lock (gate) ResumeMatching(null);
    }

    static bool TryGetSessionKey(IAudioSessionControl2 control, out string key)
    {
        IntPtr id = IntPtr.Zero;
        key = null;
        try
        {
            if (control.GetSessionInstanceIdentifier(out id) < 0) return false;
            key = Marshal.PtrToStringUni(id);
            return !string.IsNullOrEmpty(key);
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    static bool ForEachSession(Func<IAudioSessionControl2, ISimpleAudioVolume, bool> action)
    {
        bool uninitialize = false;
        MMDeviceEnumerator enumerator = null;
        IMMDevice device = null;
        object manager = null;
        IAudioSessionEnumerator sessions = null;
        try
        {
            int init = CoInitializeEx(IntPtr.Zero, 0);
            uninitialize = init >= 0; // S_OK and S_FALSE both require a matching CoUninitialize.
            if (!uninitialize && init != RPC_E_CHANGED_MODE) Marshal.ThrowExceptionForHR(init);

            enumerator = new MMDeviceEnumerator();
            Marshal.ThrowExceptionForHR(((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0, 1, out device));
            var iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, 0x17, IntPtr.Zero, out manager));
            Marshal.ThrowExceptionForHR(((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions));
            int count;
            Marshal.ThrowExceptionForHR(sessions.GetCount(out count));
            bool complete = true;
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl control = null;
                try
                {
                    if (sessions.GetSession(i, out control) < 0) { complete = false; continue; }
                    var c2 = control as IAudioSessionControl2;
                    if (c2 == null || !action(c2, control as ISimpleAudioVolume)) complete = false;
                }
                finally { ReleaseComObject(control); }
            }
            return complete;
        }
        catch (Exception ex)
        {
            Program.LogText("[AUDIO] 会话枚举失败：" + ex.Message);
            return false;
        }
        finally
        {
            ReleaseComObject(sessions);
            ReleaseComObject(manager);
            ReleaseComObject(device);
            ReleaseComObject(enumerator);
            if (uninitialize) CoUninitialize();
        }
    }

    static void ReleaseComObject(object value)
    {
        if (value == null) return;
        try { Marshal.ReleaseComObject(value); }
        catch { }
    }

    // 以下 COM 接口声明严格按 vtable 顺序（未用的方法也要占位），保留原始 HRESULT。
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumerator { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice(string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr cb);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr cb);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId(out IntPtr id);
        [PreserveSig] int GetState(out int state);
    }

    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, int flags, out IntPtr volume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification(IntPtr systemSound, IntPtr duckNotification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
    }

    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr displayName);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string displayName);
        [PreserveSig] int GetIconPath(out IntPtr iconPath);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string iconPath);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid groupingParam, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
    }

    [Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr displayName);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string displayName);
        [PreserveSig] int GetIconPath(out IntPtr iconPath);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string iconPath);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid groupingParam, IntPtr ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier(out IntPtr identifier);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr identifier);
        [PreserveSig] int GetProcessId(out uint processId);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, IntPtr ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute(bool mute, IntPtr ctx);
        [PreserveSig] int GetMute(out bool mute);
    }
}
}
