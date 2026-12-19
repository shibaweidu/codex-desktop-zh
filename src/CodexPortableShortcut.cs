using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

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
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new InvalidOperationException("Windows Script Host 不可用，无法创建快捷方式。");
            object shell = null;
            object link = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { fullShortcut });
                SetProperty(link, "TargetPath", Path.GetFullPath(targetPath));
                SetProperty(link, "Arguments", arguments);
                SetProperty(link, "WorkingDirectory", Path.GetDirectoryName(Path.GetFullPath(targetPath)));
                SetProperty(link, "Description", String.IsNullOrWhiteSpace(description) ? "Codex 汉化增强工具" : description);
                SetProperty(link, "IconLocation", Path.GetFullPath(targetPath) + ",0");
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                return fullShortcut;
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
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
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) throw new InvalidOperationException("Windows Script Host 不可用，无法读取快捷方式。");
            object shell = null;
            object link = null;
            try
            {
                shell = Activator.CreateInstance(shellType);
                link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { Path.GetFullPath(shortcutPath) });
                return Convert.ToString(link.GetType().InvokeMember(propertyName, BindingFlags.GetProperty, null, link, null));
            }
            finally
            {
                if (link != null && Marshal.IsComObject(link)) Marshal.FinalReleaseComObject(link);
                if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
            }
        }

        private static void SetProperty(object target, string propertyName, object value)
        {
            target.GetType().InvokeMember(propertyName, BindingFlags.SetProperty, null, target, new[] { value });
        }
    }
}
