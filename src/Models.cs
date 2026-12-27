using System;

namespace CodexZhLauncher
{
    internal sealed class CodexInstall
    {
        public string Kind;
        public string DisplayName;
        public string Version;
        public string InstallLocation;
        public string ExecutablePath;
        public string AppUserModelId;
        public bool IsManagedPortable;

        public bool IsStorePackage
        {
            get { return !String.IsNullOrWhiteSpace(AppUserModelId); }
        }

        public bool IsValid
        {
            get
            {
                return IsStorePackage ||
                    (!String.IsNullOrWhiteSpace(ExecutablePath) && System.IO.File.Exists(ExecutablePath));
            }
        }
    }

    internal sealed class LaunchReport
    {
        public bool Started;
        public bool LocaleApplied;
        public bool MenuApplied;
        public bool MenuInterfaceUnavailable;
        public uint ProcessId;
        public int RendererPort;
        public int InspectorPort;
        public string Message;
        public string LocaleDetail;
        public string MenuDetail;
        public CodexProcessInfo SessionProcess;
        public CodexInstall SessionInstall;

        public bool Complete
        {
            get { return Started && LocaleApplied && MenuApplied; }
        }

        internal string StatusMessage(string locale)
        {
            if (Complete) return locale == "zh-CN"
                ? "汉化完成：中文界面和当前全部原生菜单已生效。"
                : "英文版已启动，语言设置已恢复。";
            if (LocaleApplied) return MenuInterfaceUnavailable
                ? "中文界面已验证；当前客户端菜单接口不可用，原生菜单未验证。无需重复下载客户端。"
                : "中文界面已验证，菜单尚未通过完整验证；请查看菜单详情。";
            if (MenuInterfaceUnavailable) return "界面语言尚未确认；当前客户端菜单接口不可用。请分别查看语言与菜单日志，不代表整个客户端不支持汉化。";
            if (MenuApplied && locale == "zh-CN") return "原生菜单已汉化，但中文界面状态未能确认；详情请查看运行日志。";
            return "中文界面和菜单尚未通过完整验证；请查看运行日志。";
        }
    }

    internal sealed class ProcessResult
    {
        public int ExitCode;
        public string Output;
        public string Error;

        public bool Success
        {
            get { return ExitCode == 0; }
        }
    }
}

