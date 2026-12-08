// ShortcutService.cs —— 桌面快捷方式（生成 / 图标校验 / 图标缓存刷新）
// 说明：快捷方式图标的三个失效根因都收在这一个文件里集中处理：
//   1) 程序 exe 里没有图标资源 —— Windows 无法为快捷方式取到图标，只能画成空白文件；
//      由 build.bat 的 /win32icon:app.ico 解决，这里用 ExtractIconEx 复核并给出可读提示。
//   2) 快捷方式没有显式 IconLocation —— 一旦目标路径被移动/替换就会退化成通用图标；
//      这里始终写入 "<exe>,0"。
//   3) Explorer 图标缓存按路径缓存 —— 同名 exe 换了图标后仍显示旧图（或空白）；
//      创建后调用 SHChangeNotify 让资源管理器丢弃旧缓存重新取图。
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace quickHide
{
    internal static class ShortcutService
    {
        internal const string LinkName = "quickHide.lnk";
        const string Description = "quickHide — 一键隐藏 / 还原窗口";

        // 当前用户桌面（程序以管理员令牌运行，通常仍是同一用户，快捷方式落在本用户桌面）
        internal static string DesktopPath
        {
            get
            {
                try
                {
                    string p = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                }
                catch { }
                try { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop"); }
                catch { return null; }
            }
        }

        internal static string LinkPath
        {
            get
            {
                string desktop = DesktopPath;
                return string.IsNullOrEmpty(desktop) ? null : Path.Combine(desktop, LinkName);
            }
        }

        internal static bool Exists()
        {
            try
            {
                string p = LinkPath;
                return p != null && File.Exists(p);
            }
            catch { return false; }
        }

        // 目标 exe（快捷方式指向运行中的这个文件，而不是可能被升级替换的旧副本）
        internal static string TargetExe
        {
            get
            {
                try
                {
                    string p = Application.ExecutablePath;
                    if (!string.IsNullOrEmpty(p)) return p;
                }
                catch { }
                try { return Assembly.GetExecutingAssembly().Location; }
                catch { return null; }
            }
        }

        // exe 是否带图标资源：0 = 没有图标（快捷方式必然显示空白图标）
        internal static int CountIconResources(string exePath)
        {
            try
            {
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) return 0;
                uint n = ExtractIconEx(exePath, -1, null, null, 0);
                return n > int.MaxValue ? 0 : (int)n;
            }
            catch { return 0; }
        }

        // 生成（或覆盖）桌面快捷方式。成功返回 true 且 error 为 null；
        // 失败返回 false，error 为可直接展示给用户的中文原因。
        internal static bool Create(out string error, out string linkPath)
        {
            error = null;
            linkPath = null;
            string exe = TargetExe;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe))
            {
                error = "找不到当前程序文件";
                return false;
            }
            string desktop = DesktopPath;
            if (string.IsNullOrEmpty(desktop))
            {
                error = "找不到当前用户的桌面目录";
                return false;
            }
            string path = Path.Combine(desktop, LinkName);
            try { if (!Directory.Exists(desktop)) Directory.CreateDirectory(desktop); }
            catch (Exception ex)
            {
                error = "桌面目录不可写：" + ex.Message;
                return false;
            }

            object shell = null, link = null;
            try
            {
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) throw new InvalidOperationException("系统缺少 WScript.Shell 组件");
                shell = Activator.CreateInstance(shellType);
                link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null,
                    shell, new object[] { path });
                Type linkType = link.GetType();
                SetProperty(linkType, link, "TargetPath", exe);
                SetProperty(linkType, link, "Arguments", "");
                SetProperty(linkType, link, "WorkingDirectory", Path.GetDirectoryName(exe));
                // 显式指定图标来源：<exe>,0 = exe 内嵌的第 1 个图标（build.bat /win32icon 写入）
                SetProperty(linkType, link, "IconLocation", exe + ",0");
                SetProperty(linkType, link, "Description", Description);
                SetProperty(linkType, link, "WindowStyle", 1);
                linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            catch (Exception ex)
            {
                error = Shorten(ex);
                return false;
            }
            finally
            {
                ReleaseCom(link);
                ReleaseCom(shell);
            }

            if (!File.Exists(path))
            {
                error = "快捷方式文件未生成（桌面目录可能被安全软件拦截）";
                return false;
            }
            if (CountIconResources(exe) == 0)
            {
                // 不是致命错误（快捷方式仍可用），但必须让用户知道为什么图标是空白的
                error = "程序文件不含图标资源，快捷方式只能显示系统默认图标（请使用官方版本）";
            }
            RefreshShellIcons(path);
            linkPath = path;
            Program.LogRun("桌面快捷方式：" + path + " → " + exe + "（图标资源 " + CountIconResources(exe) + " 个）");
            return error == null;
        }

        static void SetProperty(Type type, object target, string name, object value)
        {
            type.InvokeMember(name, BindingFlags.SetProperty, null, target, new object[] { value });
        }

        static void ReleaseCom(object o)
        {
            try { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
            catch { }
        }

        static string Shorten(Exception ex)
        {
            Exception e = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
            string msg = e.Message == null ? e.GetType().Name : e.Message.Trim();
            return msg.Length > 160 ? msg.Substring(0, 160) + "…" : msg;
        }

        // 让资源管理器丢弃该快捷方式/程序的旧图标缓存，立即按新图标重绘
        static void RefreshShellIcons(string linkPath)
        {
            try
            {
                if (!string.IsNullOrEmpty(linkPath))
                    SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, linkPath, null);
                SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        const uint SHCNE_UPDATEITEM = 0x00002000;
        const uint SHCNE_ASSOCCHANGED = 0x08000000;
        const uint SHCNF_PATHW = 0x0005;
        const uint SHCNF_IDLIST = 0x0000;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern void SHChangeNotify(uint eventId, uint flags, string item1, string item2);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconEx(string file, int index, IntPtr[] large, IntPtr[] small, uint count);
    }
}
