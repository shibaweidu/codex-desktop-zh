using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

[assembly: System.Reflection.AssemblyTitle("Codex 汉化增强工具")]
[assembly: System.Reflection.AssemblyDescription("Codex Desktop 中文界面与原生菜单运行时增强工具")]
[assembly: System.Reflection.AssemblyCompany("Codex Localization Enhancer Community")]
[assembly: System.Reflection.AssemblyProduct("Codex 汉化增强工具")]
[assembly: System.Reflection.AssemblyCopyright("Copyright 2026")]
[assembly: System.Reflection.AssemblyVersion("0.9.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.9.1.0")]

namespace CodexZhLauncher
{
    internal static class Program
    {
        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int processId);

        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Length > 0 && String.Equals(args[0], "--apply-update-windows", StringComparison.Ordinal))
            {
                Environment.ExitCode = UpdateInstaller.ApplyWindowsUpdate(args);
                return;
            }

            string importId = null;
            if (args.Length > 0 && args[0] == "--import-codex")
            {
                importId = args.Length == 2 ? CodexImport.GetImportId(args[1]) : null;
                if (importId == null)
                {
                    Environment.ExitCode = 2;
                    return;
                }
            }
            else if (args.Length > 0)
            {
                AttachConsole(AttachParentProcess);
                Console.OutputEncoding = Encoding.UTF8;
                try
                {
                    RunCommand(args);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("error: " + ex.Message);
                    AppLog.Write("command.failed " + ex);
                    Environment.ExitCode = 1;
                }
                return;
            }

            System.Windows.Media.RenderOptions.ProcessRenderMode =
                System.Windows.Interop.RenderMode.SoftwareOnly;
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            UpdateInstaller.ScheduleCleanup();
            var window = new MainWindow();
            if (importId != null) window.OpenCodexImport(importId);
            app.Run(window);
        }

        private static void RunCommand(string[] args)
        {
            var command = args[0].ToLowerInvariant();
            if (command == "--self-test")
            {
                Output(LocalizationScripts.SelfTest());
                Output(UpdateChecker.SelfTest());
                Output(UpdateInstaller.SelfTest());
                if(ThemePreset.BuildScript("default",14).Contains("__THEME_JSON__"))throw new InvalidOperationException("主题资源自检失败。");
                Output("theme-script=ok");
                return;
            }

            var managedOnly = command == "--launch-managed-zh";
            var systemOnly = command == "--launch-system-zh";
            var install = systemOnly ? CodexDiscovery.DetectStorePackageAsync(true).GetAwaiter().GetResult() : managedOnly ? CodexDiscovery.GetManagedPortableInstall() : CodexDiscovery.DetectAsync().GetAwaiter().GetResult();
            if(systemOnly && install==null)throw new InvalidOperationException("未找到 Codex 官方客户端，请先完成安装。");
            if (managedOnly && install == null)
                throw new InvalidOperationException("旧便携版已不存在，请通过下载页安装官方客户端并重新创建快捷方式。");
            if (command == "--diagnostics")
            {
                PrintDiagnostics(install);
                return;
            }

            if (command == "--localize-running")
            {
                var report = LocalizationRuntime.LocalizeRunningAsync(install).GetAwaiter().GetResult();
                Output(report.Message);
                Output("locale=" + report.LocaleApplied + "; menu=" + report.MenuApplied);
                Output("locale.detail " + report.LocaleDetail);
                Output("menu.detail " + report.MenuDetail);
                Environment.ExitCode = report.Complete ? 0 : 2;
                return;
            }

            if (systemOnly || managedOnly || command == "--launch-zh" || command == "--launch-en")
            {
                var locale = command == "--launch-en" ? "en-US" : "zh-CN";
                var report = LocalizationRuntime.LaunchAsync(install, locale).GetAwaiter().GetResult();
                Output(report.Message);
                Output(String.Format("pid={0}; renderer_port={1}; inspector_port={2}",
                    report.ProcessId, report.RendererPort, report.InspectorPort));
                Output(String.Format("locale={0}; menu={1}", report.LocaleApplied, report.MenuApplied));
                Environment.ExitCode = report.Complete ? 0 : 2;
                return;
            }

            throw new ArgumentException("未知参数。可用参数：--diagnostics、--self-test、--launch-zh、--launch-en、--launch-system-zh、--localize-running（旧便携快捷方式仍兼容）");
        }

        private static void PrintDiagnostics(CodexInstall install)
        {
            Output("Codex Localization Enhancer " + AppInfo.Version);
            Output("os=" + Environment.OSVersion.VersionString);
            Output("64bit=" + Environment.Is64BitOperatingSystem);
            if (install == null)
            {
                Output("codex=not-found");
                Environment.ExitCode = 2;
                return;
            }
            Output("codex=found");
            Output("kind=" + install.Kind);
            Output("version=" + install.Version);
            Output("location=" + install.InstallLocation);
            Output("aumid=" + (install.AppUserModelId ?? "-"));
            Output("running_processes=" + CodexDiscovery.CountRunningCodexProcesses(install));
            Output("log=" + AppLog.FilePath);
        }

        private static void Output(string value)
        {
            Console.WriteLine(value);
            AppLog.Write("cli " + value);
        }
    }
}
