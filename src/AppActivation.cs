using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CodexZhLauncher
{
    [Flags]
    internal enum ActivateOptions
    {
        None = 0x00000000,
        DesignMode = 0x00000001,
        NoErrorUi = 0x00000002,
        NoSplashScreen = 0x00000004
    }

    [ComImport]
    [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string arguments,
            ActivateOptions options,
            out uint processId);
    }

    [ComImport]
    [Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    internal class ApplicationActivationManager
    {
    }

    internal static class AppActivation
    {
        internal static void VerifySession(CodexProcessInfo expected, CodexProcessScan current)
        {
            if (expected == null || !current.Verified.Any(p => p.Id == expected.Id &&
                p.StartTimeUtcTicks == expected.StartTimeUtcTicks &&
                String.Equals(p.ExecutablePath, expected.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(expected!=null && current.UnverifiedCandidateIds.Contains(expected.Id)
                    ? "暂时无法读取目标 Codex 的进程身份，未确认汉化状态。无需重新下载，请查看日志。"
                    : "原 Codex 会话已结束或身份发生变化，未确认汉化状态。无需重新下载，请查看日志。");
        }

        internal static async Task<CodexProcessInfo> ConfirmStartedAsync(CodexInstall install, uint processId, Action<string> progress=null)
        {
            if(processId==0 || processId>Int32.MaxValue)throw new InvalidOperationException("Windows 未返回有效的 Codex 进程编号。");
            using(var probe=new CodexProcessProbe((int)processId))
            {
                var clock=Stopwatch.StartNew();
                return await ConfirmStartedAsync(install,(int)processId,probe.Read,()=>clock.ElapsedMilliseconds,
                    milliseconds=>Task.Delay(milliseconds),message=>{
                        AppLog.Write("launch.verify pid="+processId+" elapsed_ms="+clock.ElapsedMilliseconds+" "+message);
                        if(progress!=null)progress(message);
                    });
            }
        }

        internal static async Task<CodexProcessInfo> ConfirmStartedAsync(CodexInstall install,int processId,
            Func<CodexProbeResult> read,Func<long> elapsed,Func<int,Task> delay,Action<string> log)
        {
            const int timeout=8000,stability=750,interval=150;
            if(install==null || String.IsNullOrWhiteSpace(install.ExecutablePath))
                throw new InvalidOperationException("Codex 可执行路径无效，未确认启动。");
            CodexProcessInfo session=null;
            long stableSince=-1;
            string lastState=null;
            while(true)
            {
                var probe=read();var now=elapsed();
                if(probe.Exited)
                {
                    if(log!=null)log("目标进程已退出。"+probe.Detail);
                    throw new InvalidOperationException("Codex 启动进程已退出，未继续汉化。请查看日志；无需重新下载。");
                }
                if(probe.Identity!=null)
                {
                    var candidate=probe.Identity;
                    if(candidate.Id!=processId || candidate.StartTimeUtcTicks<=0 ||
                        !SameExecutablePath(candidate.ExecutablePath,install.ExecutablePath) ||
                        (session!=null && session.StartTimeUtcTicks!=candidate.StartTimeUtcTicks))
                    {
                        var reason=candidate.Id!=processId ? "PID 不一致" : candidate.StartTimeUtcTicks<=0 ? "启动时间无效" :
                            session!=null && session.StartTimeUtcTicks!=candidate.StartTimeUtcTicks ? "启动时间改变" : "可执行文件路径不一致";
                        if(log!=null)log("进程身份不符："+reason+"；expected_pid="+processId+" actual_pid="+candidate.Id+
                            " expected_path="+install.ExecutablePath+" actual_path="+candidate.ExecutablePath+
                            " expected_start="+(session==null?"first-read":session.StartTimeUtcTicks.ToString())+" actual_start="+candidate.StartTimeUtcTicks);
                        throw new InvalidOperationException("Codex 进程身份验证失败（"+reason+"），已停止汉化。此检查与菜单 inspector 端口无关；请反馈日志中的 expected/actual 记录。");
                    }
                    if(session==null)session=candidate;
                    if(stableSince<0)stableSince=now;
                    if(now-stableSince>=stability && now<=timeout)
                    {
                        if(log!=null)log("启动进程身份与持续运行状态已确认。");
                        return session;
                    }
                }
                else stableSince=-1;
                var state=probe.Identity==null?"等待进程身份可读取："+probe.Detail:"已读取目标进程身份，正在确认稳定运行…";
                if(state!=lastState){lastState=state;if(log!=null)log(state);}
                if(now>=timeout)
                    throw new InvalidOperationException("等待 8 秒仍无法稳定确认 Codex 进程身份。应用可能仍在运行，未继续汉化；无需重新下载，请查看日志。");
                await delay((int)Math.Min(interval,timeout-now));
            }
        }

        private static bool SameExecutablePath(string actual,string expected)
        {
            if(String.IsNullOrWhiteSpace(actual) || String.IsNullOrWhiteSpace(expected))return false;
            try
            {
                if(!Path.IsPathRooted(actual) || !Path.IsPathRooted(expected))return false;
                return String.Equals(Path.GetFullPath(actual),Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase);
            }
            catch(ArgumentException){return false;}
            catch(NotSupportedException){return false;}
            catch(PathTooLongException){return false;}
        }

        public static uint Launch(CodexInstall install, string arguments)
        {
            if (install == null || !install.IsValid)
                throw new InvalidOperationException("未检测到可用的 Codex Desktop。 ");

            if (install.IsStorePackage)
            {
                var manager = (IApplicationActivationManager)new ApplicationActivationManager();
                uint processId;
                var result = manager.ActivateApplication(
                    install.AppUserModelId,
                    arguments,
                    ActivateOptions.NoErrorUi,
                    out processId);
                if (result < 0) Marshal.ThrowExceptionForHR(result);
                return processId;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = install.ExecutablePath,
                Arguments = arguments,
                UseShellExecute = false,
                WorkingDirectory = install.InstallLocation
            };
            ConfigurePortableEnvironment(startInfo, install.ExecutablePath);
            var process = Process.Start(startInfo);
            if (process == null) throw new InvalidOperationException("Codex Desktop 启动失败。");
            return unchecked((uint)process.Id);
        }

        internal static void ConfigurePortableEnvironment(ProcessStartInfo startInfo, string executablePath)
        {
            var resources = Path.Combine(Path.GetDirectoryName(executablePath) ?? String.Empty, "resources");
            var cliCandidates = new[]
            {
                Path.Combine(resources, "codex.exe"),
                Path.Combine(resources, "bin", "codex.exe")
            };
            var cli = cliCandidates.FirstOrDefault(File.Exists);
            if (String.IsNullOrWhiteSpace(cli)) return;

            startInfo.EnvironmentVariables.Remove("CODEX_WINDOWS_REGISTERED_CORE");
            if (String.IsNullOrWhiteSpace(startInfo.EnvironmentVariables["CODEX_CLI_PATH"]))
                startInfo.EnvironmentVariables["CODEX_CLI_PATH"] = cli;
        }

        public static int ReserveLoopbackPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        public static string BuildArguments(int rendererPort, int inspectorPort, string locale)
        {
            return String.Join(" ", new[]
            {
                "--remote-debugging-address=127.0.0.1",
                "--remote-debugging-port=" + rendererPort,
                "--inspect=127.0.0.1:" + inspectorPort,
                "--lang=" + locale
            });
        }
    }
}

