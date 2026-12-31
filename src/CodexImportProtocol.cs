using Microsoft.Win32;
using System;
using System.IO;
using System.Reflection;

namespace CodexZhLauncher
{
    // A portable launcher must be opted in at its final location. Don't take
    // over CC Switch's scheme or replace another application's registration.
    internal static class CodexImportProtocol
    {
        private const string PathKey = @"Software\Classes\codexzh";
        private const string CommandKey = @"shell\open\command";
        private const string Owner = "CodexZhLauncher";
        private static string Command
        {
            get { return "\"" + Assembly.GetExecutingAssembly().Location + "\" --import-codex \"%1\""; }
        }

        public static bool Enabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(PathKey))
                using (var command = key == null ? null : key.OpenSubKey(CommandKey))
                    return command != null && (key.GetValue("Owner") as string) == Owner &&
                        String.Equals(command.GetValue("") as string, Command, StringComparison.OrdinalIgnoreCase);
            }
        }

        public static void Enable()
        {
            using (var registered = Registry.ClassesRoot.OpenSubKey("codexzh"))
                if (registered != null && (registered.GetValue("Owner") as string) != Owner)
                    throw new InvalidDataException("其他应用已注册 codexzh 链接，请改用剪贴板导入。");
            using (var key = Registry.CurrentUser.CreateSubKey(PathKey))
            {
                key.SetValue("Owner", Owner);
                key.SetValue("", "URL:Codex Zh Import");
                key.SetValue("URL Protocol", "");
                using (var command = key.CreateSubKey(CommandKey)) command.SetValue("", Command);
            }
        }

        public static void Disable()
        {
            if (Enabled) Registry.CurrentUser.DeleteSubKeyTree(PathKey, false);
        }
    }
}
