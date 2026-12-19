using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace CodexZhLauncher
{
    internal static class CodexPortableShortcut
    {
        internal static string CreateSystem(string targetPath,string shortcutPath,Func<CodexInstall> resolve)
        {
            var install=resolve();
            if(!CodexInstallPolicy.CanUpdateSystem(install,install))throw new InvalidOperationException("请先安装 Codex 官方客户端。");
            return Create(targetPath,shortcutPath,"启动 Codex 官方客户端 并汉化","--launch-system-zh");
        }
        internal static string CreateManagedPortable(string targetPath, string shortcutPath, string description,
            Func<CodexInstall> resolveManagedInstall)
        {
            if (resolveManagedInstall == null) throw new ArgumentNullException("resolveManagedInstall");
            var managedInstall = resolveManagedInstall();
            if (managedInstall == null || String.IsNullOrWhiteSpace(managedInstall.ExecutablePath) || !File.Exists(managedInstall.ExecutablePath))
                throw new InvalidOperationException("尚未安装工具托管的 Codex 便携版，请先完成下载与部署。");
            return Create(targetPath,shortcutPath,description,"--launch-managed-zh");
        }
        private static string Create(string targetPath,string shortcutPath,string description,string arguments)
        {
            if (String.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
                throw new FileNotFoundException("找不到要创建快捷方式的程序。", targetPath);
            if (String.IsNullOrWhiteSpace(shortcutPath) || !Path.GetExtension(shortcutPath).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("快捷方式路径必须以 .lnk 结尾。", "shortcutPath");
            var fullShortcut = Path.GetFullPath(shortcutPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullShortcut));
            // Use the Unicode Shell API. WScript's shortcut persistence can turn
            // Chinese file names into question marks on English Windows.
            var link = (IShellLinkW)new ShellLink();
            try
            {
                link.SetPath(Path.GetFullPath(targetPath));
                link.SetArguments(arguments);
                link.SetWorkingDirectory(Path.GetDirectoryName(Path.GetFullPath(targetPath)));
                link.SetDescription(String.IsNullOrWhiteSpace(description) ? "Codex 汉化增强工具" : description);
                link.SetIconLocation(Path.GetFullPath(targetPath), 0);
                ((IPersistFile)link).Save(fullShortcut, true);
                return fullShortcut;
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
            }
        }

        internal static string ReadTarget(string shortcutPath)
        {
            return ReadProperty(shortcutPath, "TargetPath");
        }

        internal static string ReadArguments(string shortcutPath)
        {
            return ReadProperty(shortcutPath, "Arguments");
        }

        private static string ReadProperty(string shortcutPath, string propertyName)
        {
            var link = (IShellLinkW)new ShellLink();
            try
            {
                ((IPersistFile)link).Load(Path.GetFullPath(shortcutPath), 0);
                var value = new StringBuilder(32768);
                if (propertyName == "TargetPath") link.GetPath(value, value.Capacity, IntPtr.Zero, 4);
                else link.GetArguments(value, value.Capacity);
                return value.ToString();
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
            }
        }

        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, IntPtr findData, uint flags);
            void GetIDList(out IntPtr item);
            void SetIDList(IntPtr item);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int count);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int count);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
            void GetHotkey(out short hotkey);
            void SetHotkey(short hotkey);
            void GetShowCmd(out int command);
            void SetShowCmd(int command);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int count, out int index);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
            void Resolve(IntPtr window, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }
    }
}
