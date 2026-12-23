// MemoryCleaner.cs —— 内存清理（思路同 Mem Reduct：清工作集 / 系统文件缓存 / 修改页 / 低优先级备用页 / 注册表缓存 / 合并内存页）
// 需要管理员权限（本程序 manifest 已 requireAdministrator）。不清高优先级备用列表，避免游戏重新读盘卡顿。
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace quickHide
{
static class MemoryCleaner
{
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
            ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_COMBINE_INFORMATION_EX
    {
        public IntPtr Handle;
        public UIntPtr PagesCombined;
        public uint Flags;
    }

    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
    [DllImport("kernel32.dll")] static extern bool SetSystemFileCacheSize(IntPtr min, IntPtr max, int flags);
    [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, ref int info, int len);
    [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, ref MEMORY_COMBINE_INFORMATION_EX info, int len);
    [DllImport("ntdll.dll")] static extern int NtSetSystemInformation(int cls, IntPtr info, int len);
    [DllImport("ntdll.dll")] static extern int RtlAdjustPrivilege(int privilege, bool enable, bool currentThread, out bool wasEnabled);

    const int SE_INCREASE_QUOTA_PRIVILEGE = 5;
    const int SE_PROF_SINGLE_PROCESS_PRIVILEGE = 13;
    const int SystemMemoryListInformation = 80;
    const int SystemCombinePhysicalMemoryInformation = 130;
    const int SystemRegistryReconciliationInformation = 155;
    const int MemoryEmptyWorkingSets = 2;
    const int MemoryFlushModifiedList = 3;
    const int MemoryPurgeLowPriorityStandbyList = 5;

    static int busy;

    public static bool TryGetUsage(out int loadPct, out ulong availBytes)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
        bool ok = GlobalMemoryStatusEx(ref m);
        loadPct = ok ? (int)m.dwMemoryLoad : 0;
        availBytes = ok ? m.ullAvailPhys : 0;
        return ok;
    }

    // 返回释放的字节数（按可用物理内存前后差估算）；已有清理在进行返回 -1；全部步骤失败返回 -2
    public static long Clean()
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return -1;
        try
        {
            int load; ulong before, after;
            TryGetUsage(out load, out before);
            bool was;
            RtlAdjustPrivilege(SE_INCREASE_QUOTA_PRIVILEGE, true, false, out was);
            RtlAdjustPrivilege(SE_PROF_SINGLE_PROCESS_PRIVILEGE, true, false, out was);

            int ok = 0;
            if (Command(MemoryEmptyWorkingSets)) ok++;
            if (SetSystemFileCacheSize(new IntPtr(-1), new IntPtr(-1), 0)) ok++;
            if (Command(MemoryFlushModifiedList)) ok++;
            if (Command(MemoryPurgeLowPriorityStandbyList)) ok++;
            if (NtSetSystemInformation(SystemRegistryReconciliationInformation, IntPtr.Zero, 0) >= 0) ok++;
            try
            {
                var combine = new MEMORY_COMBINE_INFORMATION_EX();
                if (NtSetSystemInformation(SystemCombinePhysicalMemoryInformation, ref combine,
                    Marshal.SizeOf(typeof(MEMORY_COMBINE_INFORMATION_EX))) >= 0) ok++;
            }
            catch { } // Win8.1 及更早不支持合并内存页
            if (ok == 0) return -2;

            TryGetUsage(out load, out after);
            return after > before ? (long)(after - before) : 0;
        }
        finally { Interlocked.Exchange(ref busy, 0); }
    }

    static bool Command(int command)
    {
        return NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int)) >= 0;
    }
}
}
