using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Collections.Generic;
namespace CodexZhLauncher {
internal static class WorkspaceTests {
    private static int count;
    private static string generatedInstallScript;
    private static void Check(bool condition, string name) { if(!condition)throw new Exception(name);count++;Console.WriteLine("PASS "+name); }
    private static void Reject(Action action,string name) {try{action();}catch(Exception){Check(true,name);return;}throw new Exception("Expected rejection: "+name);}
    public static int Main(string[] args) {try{
        if(args.Length==2&&args[0]=="--portable-lifetime-probe") { Thread.Sleep(Int32.Parse(args[1])); return 0; }
        if(args.Length==2&&args[0]=="--portable-launch-probe") { File.WriteAllLines(args[1],new[]{Environment.CurrentDirectory,Environment.GetEnvironmentVariable("CODEX_CLI_PATH")??"",Environment.GetEnvironmentVariable("CODEX_WINDOWS_REGISTERED_CORE")??""},new UTF8Encoding(false)); return 0; }
        if(args.Length==5&&(args[0]=="--write-verifier" || args[0]=="--write-installer" || args[0]=="--write-confirmed-installer" || args[0]=="--write-system-updater" || args[0]=="--write-first-installer")) {
            var package=args[2];string sha;
            using(var input=File.OpenRead(package))using(var algorithm=SHA256.Create())sha=BitConverter.ToString(algorithm.ComputeHash(input)).Replace("-","");
            var verificationPlan=new CodexDownloadPlan{Platform="windows",Architecture=args[4],PackageVersion=args[3],PackageFamilyName="OpenAI.Codex_2p2nqsd0c76g0",Length=new FileInfo(package).Length,Sha256=sha};
            var script=args[0]=="--write-verifier" ? CodexDownloads.BuildWindowsVerificationScript(verificationPlan,package) : CodexDownloads.BuildWindowsInstallScript(verificationPlan,package,args[0]=="--write-confirmed-installer",args[0]=="--write-system-updater",args[0]=="--write-first-installer");
            File.WriteAllText(args[1],script,new UTF8Encoding(true));return 0;
        }
        CodexImportTests.Run(Check);
        Run();
        RunServiceTransportTests();
        RunFirstInstallTests();
        RunStartupVerificationTests();
        RunStoreEntrypointTests();
        var rendererOnly=new LaunchReport{Started=true,LocaleApplied=true,MenuInterfaceUnavailable=true};
        Check(!rendererOnly.Complete && rendererOnly.StatusMessage("zh-CN").Contains("菜单接口不可用") &&
            rendererOnly.StatusMessage("zh-CN").Contains("中文界面已验证"),"renderer_localization_survives_missing_menu_interface");
        if(args.Length>0) {
            var live=File.ReadAllText(args[0]);
            foreach(var platform in new[]{"windows","macos"})foreach(var arch in new[]{"x64","arm64"}){
                var p=CodexDownloads.Parse(live,platform,arch);
                Check(p.Length>0,"live_manifest_"+platform+"_"+arch);Console.WriteLine(p.Version+" / "+p.PackageVersion+" / "+p.Sha256);
            }
        }var scriptPath=Environment.GetEnvironmentVariable("CODEX_ZH_TEST_SCRIPT");if(!String.IsNullOrWhiteSpace(scriptPath)&&!String.IsNullOrWhiteSpace(generatedInstallScript))File.WriteAllText(scriptPath,generatedInstallScript,new UTF8Encoding(false));Console.WriteLine("workspace_tests="+count+" passed");return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
    private static void RunStoreEntrypointTests() {
        var root=Path.Combine(Path.GetTempPath(),"CodexEntrypoint-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root,"app"));
        try {
            File.WriteAllText(Path.Combine(root,"app","ChatGPT.exe"),"fixture");
            File.WriteAllText(Path.Combine(root,"app","Codex.exe"),"fixture");
            File.WriteAllText(Path.Combine(root,"AppxManifest.xml"),
                "<Package><Applications><Application Id='Helper' Executable='app/helper.exe'/><Application Id='App' Executable='app/Codex.exe'/></Applications></Package>");
            var install=CodexDiscovery.BuildStoreInstall(root,"OpenAI.Codex_2p2nqsd0c76g0","1.2.3.0");
            Check(install.AppUserModelId=="OpenAI.Codex_2p2nqsd0c76g0!App" && install.ExecutablePath==Path.Combine(root,"app","Codex.exe"),
                "store_activation_and_verification_use_same_manifest_entrypoint");
            foreach(var invalid in new[]{"../ChatGPT.exe","app/missing/ChatGPT.exe","app/helper.exe"}) {
                File.WriteAllText(Path.Combine(root,"AppxManifest.xml"),"<Package><Applications><Application Id='App' Executable='"+invalid+"'/></Applications></Package>");
                Reject(()=>CodexDiscovery.BuildStoreInstall(root,"OpenAI.Codex_2p2nqsd0c76g0","1.2.3.0"),"invalid_store_entrypoint_never_guessed");
            }
        } finally {Directory.Delete(root,true);}
    }
    private static void RunStartupVerificationTests() {
        var install=new CodexInstall {ExecutablePath=@"C:\fixture\ChatGPT.exe"};
        var identity=new CodexProcessInfo {Id=123,ExecutablePath=install.ExecutablePath,StartTimeUtcTicks=100};
        long clock=0;var reads=0;var log=new List<string>();
        Func<int,Task> delay=ms=>{clock+=ms;return Task.FromResult(0);};
        Func<CodexProbeResult> delayed=()=>{reads++;return reads<4 ? new CodexProbeResult{Detail="not ready"} : new CodexProbeResult{Identity=identity};};
        var result=AppActivation.ConfirmStartedAsync(install,123,delayed,()=>clock,delay,log.Add).GetAwaiter().GetResult();
        Check(result==identity && clock>=1200 && clock<8000,"startup_waits_for_late_identity_then_stability");
        Check(log.Any(x=>x.Contains("等待")) && log.Last().Contains("已确认"),"startup_logs_wait_and_verified_states");
        clock=0;reads=0;
        Func<CodexProbeResult> interrupted=()=>{reads++;return reads==4 ? new CodexProbeResult{Detail="temporary access failure"} : new CodexProbeResult{Identity=identity};};
        result=AppActivation.ConfirmStartedAsync(install,123,interrupted,()=>clock,delay,null).GetAwaiter().GetResult();
        Check(result==identity && clock>=1350,"startup_requires_consecutive_stability_after_transient_failure");
        clock=0;
        var aliasInstall=new CodexInstall {ExecutablePath=@"C:/fixture/sub/../ChatGPT.exe"};
        result=AppActivation.ConfirmStartedAsync(aliasInstall,123,()=>new CodexProbeResult{Identity=identity},()=>clock,delay,null).GetAwaiter().GetResult();
        Check(result==identity,"startup_normalizes_equivalent_executable_paths");
        clock=0;
        try {
            AppActivation.ConfirmStartedAsync(install,123,()=>new CodexProbeResult{Detail="Win32=5"},()=>clock,delay,null).GetAwaiter().GetResult();
            throw new Exception("Expected startup timeout");
        } catch(InvalidOperationException ex) {Check(clock==8000 && ex.Message.Contains("可能仍在运行") && !ex.Message.Contains("请先退出其他"),"startup_access_timeout_is_not_reported_as_exit_or_conflict");}
        clock=0;
        try {
            AppActivation.ConfirmStartedAsync(install,123,()=>new CodexProbeResult{Exited=true},()=>clock,delay,null).GetAwaiter().GetResult();
            throw new Exception("Expected exited process rejection");
        } catch(InvalidOperationException ex) {Check(clock==0 && ex.Message.Contains("已退出"),"startup_confirmed_exit_fails_immediately");}
        clock=0;reads=0;
        Reject(()=>AppActivation.ConfirmStartedAsync(install,123,()=>new CodexProbeResult{Identity=++reads<3?identity:new CodexProcessInfo{Id=123,ExecutablePath=install.ExecutablePath,StartTimeUtcTicks=101}},()=>clock,delay,null).GetAwaiter().GetResult(),"startup_reused_pid_rejected");
        clock=0;
        Reject(()=>AppActivation.ConfirmStartedAsync(install,123,()=>new CodexProbeResult{Identity=new CodexProcessInfo{Id=123,ExecutablePath=@"C:\foreign\ChatGPT.exe",StartTimeUtcTicks=100}},()=>clock,delay,null).GetAwaiter().GetResult(),"startup_other_install_path_rejected");
        Reject(()=>AppActivation.ConfirmStartedAsync(install,123,()=>new CodexProbeResult{Identity=new CodexProcessInfo{Id=456,ExecutablePath=install.ExecutablePath,StartTimeUtcTicks=100}},()=>clock,delay,null).GetAwaiter().GetResult(),"startup_never_adopts_another_instance");
        using(var self=System.Diagnostics.Process.GetCurrentProcess())
        using(var probe=new CodexProcessProbe(self.Id)) {
            var snapshot=probe.Read();
            Check(snapshot.Identity!=null && !snapshot.Exited && snapshot.Identity.Id==self.Id,"native_probe_reads_actual_test_process");
            Check(snapshot.Identity.StartTimeUtcTicks==self.StartTime.ToUniversalTime().Ticks && String.Equals(snapshot.Identity.ExecutablePath,self.MainModule.FileName,StringComparison.OrdinalIgnoreCase),"native_probe_identity_matches_os_process");
        }
    }
    private static void RunServiceTransportTests() {
        var ok=CodexServiceUpdate.RunScriptAsync("Write-Output '服务传输测试'; Write-Output 'complete'",false,null).GetAwaiter().GetResult();
        Check(ok.Success && ok.Output.Contains("服务传输测试") && ok.Output.Contains("complete"),"service_transport_preserves_unicode_and_success");
        var failed=CodexServiceUpdate.RunScriptAsync("try {throw 'fixture failure'} finally {Write-Output 'restored'}",false,null).GetAwaiter().GetResult();
        Check(!failed.Success && failed.Output.Contains("fixture failure") && failed.Output.Contains("restored"),"service_transport_preserves_failure_and_finally_log");
        var plan=new CodexDownloadPlan {Platform="windows",Architecture="x64",PackageVersion="26.1.9.0",PackageFamilyName="OpenAI.Codex_2p2nqsd0c76g0",Length=3,Sha256=new string('a',64)};
        var script=CodexServiceUpdate.BuildScript(plan,"fixture.msix","S-1-5-18");
        var refused=CodexServiceUpdate.RunScriptAsync(script,false,null).GetAwaiter().GetResult();
        Check(!refused.Success && refused.Output.Contains("当前 Windows 账户"),"elevated_script_rejects_different_account_before_package_or_service_access");
        Check(CodexServiceUpdate.EncodeCommand(script).Length<30000,"service_command_fits_windows_argument_limit");
    }
    private static void RunFirstInstallTests() {
        var ready=new CodexInstall {AppUserModelId="OpenAI.Codex_2p2nqsd0c76g0!App",Version="26.1.9.0",ExecutablePath=@"C:\system\Codex.exe"};
        var plan=new CodexDownloadPlan {Platform="windows",Architecture="x64",PackageVersion="26.1.9.0",PackageFamilyName="OpenAI.Codex_2p2nqsd0c76g0",Length=3,Sha256=new string('a',64)};
        CodexInstall current=null;var calls=0;
        Func<Task<CodexInstall>> detect=()=>Task.FromResult(current);
        Func<string,Task<ProcessResult>> deploy=s=>{calls++;current=ready;return Task.FromResult(new ProcessResult{ExitCode=0});};
        var result=CodexDownloads.UpdateSystemAsync(null,plan,"fixture.msix",detect,x=>{throw new Exception("No existing target to scan");},deploy,true).GetAwaiter().GetResult();
        Check(result==ready && calls==1,"first_install_confirms_registered_system_version");
        Reject(()=>CodexDownloads.UpdateSystemAsync(null,plan,"fixture.msix",detect,x=>false,deploy,true).GetAwaiter().GetResult(),"concurrent_system_install_is_not_overwritten");
        Check(calls==1,"concurrent_install_never_redeploys");
        current=null;
        Reject(()=>CodexDownloads.UpdateSystemAsync(null,plan,"fixture.msix",detect,x=>false,s=>Task.FromResult(new ProcessResult{ExitCode=0}),true).GetAwaiter().GetResult(),"first_install_requires_registration_not_only_zero_exit");
        Reject(()=>CodexDownloads.UpdateSystemAsync(null,plan,"fixture.msix",detect,x=>false,s=>Task.FromResult(new ProcessResult{ExitCode=1223,Error="cancelled"}),true).GetAwaiter().GetResult(),"cancelled_authorization_is_not_success");
        Check(current==null,"cancelled_first_install_preserves_absent_state");
        Check(new CodexInstallPendingException(null,plan.PackageVersion,"cancelled").Message.Contains("继续安装"),"first_install_pending_has_retry_action");
        var directory=Path.Combine(Path.GetTempPath(),"CodexSystemShortcut-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(directory);
        try {
            var shortcut=CodexPortableShortcut.CreateSystem(System.Reflection.Assembly.GetExecutingAssembly().Location,Path.Combine(directory,"system.lnk"),()=>ready);
            Check(CodexPortableShortcut.ReadArguments(shortcut)=="--launch-system-zh","system_shortcut_never_launches_portable");
            Reject(()=>CodexPortableShortcut.CreateSystem(System.Reflection.Assembly.GetExecutingAssembly().Location,Path.Combine(directory,"missing.lnk"),()=>null),"system_shortcut_requires_registered_install");
        } finally {Directory.Delete(directory,true);}
    }
    private static void RunSystemUpdateTests() {
        var expected=new CodexInstall {AppUserModelId="OpenAI.Codex_2p2nqsd0c76g0!App",Version="26.1.8.0",ExecutablePath=@"C:\old\ChatGPT.exe"};
        var newer=new CodexInstall {AppUserModelId=expected.AppUserModelId,Version="26.1.9.0",ExecutablePath=@"C:\new\ChatGPT.exe"};
        var plan=new CodexDownloadPlan {Platform="windows",Architecture="x64",PackageVersion="26.1.9.0",PackageFamilyName="OpenAI.Codex_2p2nqsd0c76g0",Length=3,Sha256=new string('a',64)};
        CodexInstall current=expected;
        var deployments=0;
        Func<Task<CodexInstall>> detect=()=>Task.FromResult(current);
        Func<string,Task<ProcessResult>> deploy=script=>{deployments++;current=newer;return Task.FromResult(new ProcessResult{ExitCode=0,Output="ok",Error=""});};
        var updated=CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult();
        Check(updated==newer && deployments==1,"system_msix_update_verifies_registered_new_version");
        deployments=0;
        updated=CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>true,deploy).GetAwaiter().GetResult();
        Check(updated==newer && deployments==0,"system_current_version_skips_deploy_even_if_running");
        current=new CodexInstall{AppUserModelId=expected.AppUserModelId,Version="26.1.10.0"};
        CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult();
        Check(deployments==0,"system_newer_version_never_downgrades");
        current=expected;
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>true,deploy).GetAwaiter().GetResult(),"system_running_process_prevents_deployment");
        Check(deployments==0,"system_running_process_is_not_closed");
        try {
            CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>true,deploy).GetAwaiter().GetResult();
            throw new Exception("Expected pending install status");
        } catch(CodexInstallPendingException pending) {
            Check(pending.Message.Contains("26.1.8.0") && pending.Message.Contains("26.1.9.0"),"pending_install_preserves_both_versions");
            Check(pending.Message.Contains("等待安装") && pending.Message.Contains("无需重新下载") && !pending.Message.Contains("失败"),"running_install_is_pending_not_failed");
        }
        current=null;
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult(),"system_uninstalled_during_download_rejected");
        current=new CodexInstall{IsManagedPortable=true,Version="26.1.8.0"};
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult(),"system_update_cannot_target_portable");
        current=new CodexInstall{AppUserModelId="Other.App!App",Version="26.1.8.0"};
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult(),"system_wrong_package_family_rejected");
        current=expected;
        Func<string,Task<ProcessResult>> noRegistration=script=>Task.FromResult(new ProcessResult{ExitCode=0});
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,noRegistration).GetAwaiter().GetResult(),"system_exit_zero_without_new_registration_is_not_success");
        var errorCalls=0;
        Func<string,Task<ProcessResult>> refused=script=>{errorCalls++;return Task.FromResult(new ProcessResult{ExitCode=1,Error="MSIX_IN_USE: 0x80073D02",Output=""});};
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,refused).GetAwaiter().GetResult(),"system_in_use_error_is_not_success");
        Check(errorCalls==1,"system_in_use_never_retries_with_force");
        try {
            CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,refused).GetAwaiter().GetResult();
            throw new Exception("Expected pending on Windows package lock");
        } catch(CodexInstallPendingException pending) {
            Check(pending.Message.Contains("0x80073D02") && pending.Message.Contains("立即更新"),"windows_lock_has_actionable_pending_status");
        }
        Func<string,Task<ProcessResult>> admin=script=>Task.FromResult(new ProcessResult{ExitCode=1,Error="0x80073D28",Output=""});
        try{CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,admin).GetAwaiter().GetResult();throw new Exception("Expected admin failure");}
        catch(InvalidOperationException ex){Check(ex.Message.Contains("管理员权限"),"system_admin_requirement_is_explained");}
        current=new CodexInstall{AppUserModelId=expected.AppUserModelId,Version="unknown"};
        Reject(()=>CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult(),"system_unknown_version_stops_update");
        Check(deployments==0,"system_rejected_targets_never_deploy");
        current=expected;
        var retried=CodexDownloads.UpdateSystemAsync(expected,plan,"fixture.msix",detect,x=>false,deploy).GetAwaiter().GetResult();
        Check(retried==newer && deployments==1,"pending_install_can_resume_after_exit");
    }

    private static void RunConfirmedUpdateTests() {
        var expected=new CodexInstall{AppUserModelId="OpenAI.Codex_2p2nqsd0c76g0!App",Version="26.1.8.0",ExecutablePath=@"C:\system\ChatGPT.exe"};
        CodexInstall actual=expected;
        var running=new CodexProcessScan();running.Verified.Add(new CodexProcessInfo{Id=77,ExecutablePath=expected.ExecutablePath});
        var idle=new CodexProcessScan();
        CodexProcessScan processes=running;
        var closes=0;var prompts=0;var delays=0;
        Func<Task<CodexInstall>> detect=()=>Task.FromResult(actual);
        Func<CodexInstall,CodexProcessScan> scan=x=>processes;
        Func<CodexInstall,Task<CodexShutdownReport>> shutdown=x=>{
            Check(Object.ReferenceEquals(x,expected),"confirmed_update_shutdown_is_target_scoped");
            closes++;processes=idle;return Task.FromResult(new CodexShutdownReport());
        };
        Func<Task> delay=()=>{delays++;return Task.FromResult(0);};
        var cancelled=CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{prompts++;return false;},shutdown,delay).GetAwaiter().GetResult();
        Check(!cancelled && closes==0 && prompts==1 && processes==running && delays==0,"cancel_immediate_update_preserves_processes");
        var accepted=CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{prompts++;return true;},shutdown,delay).GetAwaiter().GetResult();
        Check(accepted && closes==1 && prompts==2 && delays==1,"confirmed_close_completes_before_install_continues");
        accepted=CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{prompts++;return true;},shutdown,delay).GetAwaiter().GetResult();
        Check(accepted && prompts==2 && closes==1,"idle_target_needs_no_force_confirmation");
        processes=new CodexProcessScan();processes.UnverifiedCandidateIds.Add(88);
        Reject(()=>CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{prompts++;return true;},shutdown,delay).GetAwaiter().GetResult(),"unknown_process_path_refuses_update_shutdown");
        Check(closes==1 && prompts==2,"unverified_process_is_not_closed");
        processes=running;
        var other=new CodexInstall{IsManagedPortable=true,ExecutablePath=@"C:\portable\ChatGPT.exe",Version="26.1.8.0"};
        Reject(()=>CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{actual=other;return true;},shutdown,delay).GetAwaiter().GetResult(),"target_change_during_confirmation_cancels_shutdown");
        Check(closes==1,"other_install_not_closed_after_selection_change");
        actual=expected;
        var failedCloses=0;
        Func<CodexInstall,Task<CodexShutdownReport>> fail=x=>{failedCloses++;return Task.FromResult(new CodexShutdownReport{RemainingCount=1});};
        Reject(()=>CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>true,fail,delay).GetAwaiter().GetResult(),"failed_shutdown_prevents_install");
        Check(failedCloses==1,"failed_shutdown_not_retried_automatically");
        Reject(()=>CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>true,shutdown,()=>{processes=running;return Task.FromResult(0);}).GetAwaiter().GetResult(),"respawn_after_confirmation_prevents_install");
        var before=closes;
        var natural=CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{processes=idle;return true;},shutdown,delay).GetAwaiter().GetResult();
        Check(natural && closes==before,"natural_exit_during_confirmation_needs_no_force");
        expected.Version="26.1.10.0";processes=running;
        CodexInstallPolicy.ConfirmCloseForUpdateAsync(expected,"26.1.9.0",detect,scan,x=>{prompts++;return true;},shutdown,delay).GetAwaiter().GetResult();
        Check(closes==before && prompts==2,"current_or_newer_version_is_never_closed_for_update");
    }

    private static void Run() {
        RunConfirmedUpdateTests();
        RunSystemUpdateTests();
        PortableTests.Run();
        var storeOnly = new CodexInstall { AppUserModelId = "OpenAI.Codex_2p2nqsd0c76g0!App", Version = "26.1.1.0" };
        Check(CodexInstallPolicy.UpdateRoute(storeOnly) == CodexUpdateRoute.Store,
            "store_only_routes_to_store_never_portable_download");
        Check(CodexInstallPolicy.SelectUpdateTarget(new CodexInstall[0],null,x=>new CodexProcessScan())==null, "missing_install_requires_first_system_install");
        Check(CodexInstallPolicy.UpdateRoute(new CodexInstall()) == CodexUpdateRoute.ExternalPortable, "external_portable_is_not_overwritten");
        var selectedPortable = new CodexInstall { ExecutablePath = @"C:\TestPortable\ChatGPT.exe", IsManagedPortable = true };
        storeOnly.ExecutablePath = @"C:\TestStore\ChatGPT.exe";
        Func<CodexInstall,CodexProcessScan> storeRunning = installation => {
            var scan = new CodexProcessScan();
            if(installation == storeOnly)scan.Verified.Add(new CodexProcessInfo { Id = 123, ExecutablePath = storeOnly.ExecutablePath, HasMainWindow = true });
            return scan;
        };
        Check(CodexInstallPolicy.Select(new[]{selectedPortable,storeOnly},selectedPortable,storeRunning) == storeOnly,
            "running_store_preferred_to_idle_newer_portable");
        Check(CodexInstallPolicy.SelectUpdateTarget(new[]{storeOnly,selectedPortable},selectedPortable,storeRunning)==storeOnly,
            "updates_target_system_even_when_portable_is_selected");
        Check(CodexInstallPolicy.SelectUpdateTarget(new[]{selectedPortable},selectedPortable,storeRunning)==null,
            "portable_only_does_not_become_update_target");
        Check(CodexInstallPolicy.LaunchConflict(selectedPortable,new[]{selectedPortable,storeOnly},storeRunning) != null,
            "running_store_blocks_portable_start_without_closing_it");
        Func<CodexInstall,CodexProcessScan> idle = installation => new CodexProcessScan();
        Check(CodexInstallPolicy.Select(new[]{storeOnly,selectedPortable},selectedPortable,idle) == selectedPortable, "idle_selection_keeps_existing_channel");
        Check(CodexInstallPolicy.LaunchConflict(selectedPortable,new[]{selectedPortable,storeOnly},idle) == null, "idle_installs_can_coexist");
        Check(CodexInstallPolicy.UpdateRoute(selectedPortable) == CodexUpdateRoute.ExternalPortable, "legacy_managed_portable_no_longer_updated");
        Check(!CodexInstallPolicy.CanDeployPortable(null,storeOnly), "store_installed_during_download_blocks_new_copy");
        var expectedSession = new CodexProcessInfo { Id = 123, StartTimeUtcTicks = 100, ExecutablePath = selectedPortable.ExecutablePath };
        Reject(()=>AppActivation.VerifySession(expectedSession,new CodexProcessScan()), "exited_startup_never_reported_as_success");
        var reused = new CodexProcessScan();
        reused.Verified.Add(new CodexProcessInfo { Id = 123, StartTimeUtcTicks = 101, ExecutablePath = selectedPortable.ExecutablePath });
        Reject(()=>AppActivation.VerifySession(expectedSession,reused), "reused_pid_never_treated_as_started_session");
        reused.Verified[0].StartTimeUtcTicks=100;
        reused.Verified[0].ExecutablePath=storeOnly.ExecutablePath;
        Reject(()=>AppActivation.VerifySession(expectedSession,reused), "other_version_never_treated_as_started_session");
        reused.Verified[0].ExecutablePath=selectedPortable.ExecutablePath;
        AppActivation.VerifySession(expectedSession,reused);
        Check(true,"matching_running_session_can_be_verified");
        var unknown = new CodexProcessScan();unknown.UnverifiedCandidateIds.Add(123);
        Check(CodexInstallPolicy.LaunchConflict(selectedPortable,new[]{storeOnly},x=>unknown)!=null, "unknown_path_blocks_cross_version_launch");
        Check(CodexInstallPolicy.LaunchConflict(storeOnly,new[]{storeOnly,selectedPortable},x=>x==selectedPortable?reused:new CodexProcessScan())!=null,
            "running_portable_blocks_store_start");
        Check(CodexInstallPolicy.Select(new[]{storeOnly,selectedPortable},null,x=>x==selectedPortable?reused:new CodexProcessScan())==selectedPortable,
            "running_portable_is_preferred");
        Check(CodexInstallPolicy.Select(new[]{storeOnly},null,idle)==storeOnly,"idle_store_is_selected_when_only_install");
        Check(CodexInstallPolicy.Select(new CodexInstall[0],null,idle)==null,"no_install_is_reported_as_missing");
        Check(!CodexInstallPolicy.CanDeployPortable(null,null),"fresh_portable_deployment_is_disabled");
        Check(!CodexInstallPolicy.CanDeployPortable(selectedPortable,selectedPortable),"legacy_portable_deployment_is_disabled");
        Check(!CodexInstallPolicy.CanDeployPortable(selectedPortable,storeOnly),"channel_switch_cancels_pending_portable_install");
        Check(!CodexInstallPolicy.CanDeployPortable(selectedPortable,new CodexInstall{ExecutablePath=@"C:\Other\ChatGPT.exe",IsManagedPortable=true}),
            "different_target_cancels_pending_portable_install");
        var calls=new List<bool>();
        var prompts=0;
        var busy=new ProcessResult { ExitCode=1, Error="MSIX_IN_USE: 0x80073D02", Output="MSIX_DEPLOY_START" };
        Func<bool,Task<ProcessResult>> deploy=force=>{calls.Add(force);return Task.FromResult(busy);};
        var cancelled=CodexDownloads.DeployWindowsAsync(deploy,()=>{prompts++;return false;},()=>false).GetAwaiter().GetResult();
        Check(cancelled==null && prompts==1 && calls.SequenceEqual(new[]{false}),"cancel_in_use_prompt_never_forces_shutdown");
        var adminFailure=CodexDownloads.DescribeDeploymentFailure("Deployment failed with HRESULT: 0x80073D28");
        Check(adminFailure.Contains("管理员权限")&&adminFailure.Contains("Windows App Installer"),"admin_required_failure_has_safe_recovery_guidance");
        Check(CodexDownloads.IsAdministratorDeploymentRequired(new ProcessResult{ExitCode=1,Error="HRESULT 0x80073D28"}),"admin_required_failure_selects_windows_installer_fallback");
        Check(!CodexDownloads.IsAdministratorDeploymentRequired(new ProcessResult{ExitCode=0,Error="0x80073D28"}),"successful_deployment_never_opens_fallback");
        Check(!CodexDownloads.IsAdministratorDeploymentRequired(new ProcessResult{ExitCode=1,Error="0x80073D02"}),"unrelated_deployment_failure_never_opens_fallback");
        Check(CodexDownloads.DescribeDeploymentFailure("Deployment failed with HRESULT: 0x80073D02")=="Deployment failed with HRESULT: 0x80073D02","unrelated_deployment_error_is_preserved");
        calls.Clear();prompts=0;
        var stillBusy=CodexDownloads.DeployWindowsAsync(deploy,()=>{prompts++;return true;},()=>false).GetAwaiter().GetResult();
        Check(stillBusy==busy && prompts==1 && calls.SequenceEqual(new[]{false,true}),"confirmed_in_use_retry_only_once");
        calls.Clear();
        var running=false;
        try {
            CodexDownloads.DeployWindowsAsync(deploy,()=>{running=true;return true;},()=>running).GetAwaiter().GetResult();
            throw new Exception("Reopened Codex should stop deployment");
        } catch(InvalidOperationException) {
            Check(running && calls.SequenceEqual(new[]{false}),"codex_reopened_during_confirmation_blocks_retry");
        }
        calls.Clear();prompts=0;
        try {
            CodexDownloads.DeployWindowsAsync(deploy,()=>{prompts++;return true;},()=>true).GetAwaiter().GetResult();
            throw new Exception("Running Codex should block shutdown prompt");
        } catch(InvalidOperationException) {
            Check(prompts==0 && calls.SequenceEqual(new[]{false}),"codex_reopened_during_deployment_skips_shutdown_prompt");
        }
        var serializer=new JavaScriptSerializer();
        var hash=Enumerable.Range(0,32).Select(x=>(byte)x).ToArray();
        var win=new Dictionary<string,object>{{"downloadable",true},{"appVersion","26.1.2"},{"version","26.1.9.0"},{"contentLength",3},{"catalog",new Dictionary<string,object>{{"hashAlgorithm","SHA256"},{"hash",Convert.ToBase64String(hash)},{"packageFamilyName","OpenAI.Codex_2p2nqsd0c76g0"}}}};
        var archive="Codex-darwin-arm64-26.3.4.zip";
        var mac=new Dictionary<string,object>{{"downloadable",true},{"currentForCodexVersion",true},{"bundleShortVersion","26.3.4"},{"bundleVersion","123"},{"contentLength",3},{"sha256",new string('a',64)},{"url","https://persistent.oaistatic.com/Codex.dmg"},{"sparkleArchiveFileName",archive},{"sparkleArchiveBundleShortVersion","26.3.4"},{"bundleIdentifier","com.openai.codex"},{"teamIdentifier","2DC432GLL2"},{"appcast",new Dictionary<string,object>{{"enclosureLength",3L}}}};
        var root=new {codexVersion="WRONG",derived=new {latestChecksums=new Dictionary<string,string>{{archive,new string('b',64)}}},sources=new {windows=new {architectures=new {x64=win,arm64=win}},macos=new {x64=mac,arm64=mac}}};
        Func<string> json=()=>serializer.Serialize(root);
        var plan=CodexDownloads.Parse(json(),"windows","x64");
        Check(plan.Version=="26.1.2" && plan.PackageVersion=="26.1.9.0","platform_version_not_top_level");
        Check(plan.Sha256==BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant(),"base64_sha256");
        Check(CodexDownloads.Parse(json(),"windows","arm64").Url.AbsoluteUri.EndsWith("win-arm64"),"windows_arm64");
        Check(!CodexDownloads.NeedsUpdate("26.1111.2228.0","26.1111.2228.0"),"windows_same_package_is_current");
        Check(!CodexDownloads.NeedsUpdate("26.1111.3000.0","26.1111.2228.0"),"windows_newer_package_never_downgraded");
        Check(CodexDownloads.NeedsUpdate("26.1111.1000.0","26.1111.2228.0"),"windows_older_package_needs_update");
        Check(CodexDownloads.NeedsUpdate(null,"26.1111.2228.0"),"windows_missing_package_needs_install");
        var store=new CodexInstall{Version="26.1.9.0",AppUserModelId="OpenAI.Codex!App"};
        var managed=new CodexInstall{Version="26.1.8.0"};
        var external=new CodexInstall{Version="26.1.10.0"};
        Check(CodexDownloads.NewestInstalled(new[]{managed,store})==store,"update_candidate_includes_store");
        Check(CodexDownloads.NewestInstalled(new[]{external,store,managed})==external,"update_candidate_includes_external");
        Check(CodexDownloads.NewestInstalled(new[]{store,new CodexInstall{Version="-"}})==store,"update_candidate_known_over_unknown");
        Check(CodexDownloads.NewestInstalled(new CodexInstall[0])==null,"update_candidate_missing");
        Reject(()=>CodexDownloads.NeedsUpdate(CodexDownloads.NewestInstalled(new[]{new CodexInstall{Version="-"}}).Version,plan.PackageVersion),"update_candidate_unknown_stops_download");
        Reject(()=>CodexDownloads.NeedsUpdate("-","26.1111.2228.0"),"windows_unknown_local_version_rejected");
        Check(CodexDownloads.Parse(json(),"windows","x64").FileName.Contains("26.1.9.0"),"windows_filename_uses_package_version");
        var installScript=CodexDownloads.BuildWindowsInstallScript(plan,"C:\\Downloads\\Codex.msix");
        generatedInstallScript=installScript;
        Check(installScript.Contains("OpenAI.Codex")&&installScript.Contains("ProcessorArchitecture")&&installScript.Contains("Add-AppxPackage"),"windows_install_identity_validation");
        Check(!installScript.Contains("ForceUpdateFromAnyVersion")&&installScript.Contains("already current or newer"),"windows_update_never_downgrades");
        Check(installScript.Contains("Get-AuthenticodeSignature")&&installScript.IndexOf("Get-AuthenticodeSignature")<installScript.IndexOf("Add-AppxPackage"),"windows_deployment_rechecks_signature");
        Reject(()=>CodexDownloads.BuildWindowsVerificationScript(new CodexDownloadPlan{Platform="windows",Architecture="x86"},"test.msix"),"invalid_verification_plan");
        var macPlan=CodexDownloads.Parse(json(),"macos","arm64");
        Check(macPlan.Version=="26.3.4","mac_platform_version");
        Check(macPlan.Url.Host=="codexapp.agentsmirror.com"&&macPlan.Url.AbsolutePath.Contains("mac-arm64"),"mac_community_mirror_only");
        Check(macPlan.Sha256==new string('a',64),"mac_dmg_hash_parsed");
        Reject(()=>CodexDownloads.Parse(json(),"linux","x64"),"unsupported_platform");
        Reject(()=>CodexDownloads.Parse(json(),"windows","x86"),"unsupported_architecture");
        win["downloadable"]=false;Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"unavailable");win["downloadable"]=true;
        win["appVersion"]="../bad";Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"invalid_filename_version");win["appVersion"]="26.1.2";
        win["contentLength"]=-1;Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"invalid_length");win["contentLength"]=3;
        var catalog=(Dictionary<string,object>)win["catalog"];catalog["hash"]="YQ==";Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"short_hash");catalog["hash"]=Convert.ToBase64String(hash);
        catalog["packageFullName"]="OpenAI.Codex_26.1.8.0_x64__2p2nqsd0c76g0";
        Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"stale_catalog_stops_before_download");
        var current=CodexDownloads.CheckUpdate(json(),"windows","x64","26.1.9.0");
        Check(current.LatestVersion=="26.1.9.0" && current.Download==null,"current_skips_stale_catalog");
        Check(CodexDownloads.CheckUpdate(json(),"windows","x64","26.1.10.0").Download==null,"newer_skips_stale_catalog");
        var moniker="OpenAI.Codex_26.1.9.0_x64__2p2nqsd0c76g0";
        win["packageMoniker"]=moniker;
        catalog["contentLength"]=2;
        var sums=root.derived.latestChecksums;
        sums[moniker.Replace("_x64_","_arm64_")+".Msix"]=new string('d',64);
        Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"other_arch_hash_cannot_replace_stale_catalog");
        sums[moniker+".Msix"]=new string('e',64);
        var fresh=CodexDownloads.Parse(json(),"windows","x64");
        Check(CodexDownloads.CheckUpdate(json(),"windows","x64","26.1.8.0").Download.Sha256==fresh.Sha256,"older_auto_updates_using_exact_checksum");
        Check(fresh.Sha256==new string('e',64) && fresh.Length==3,"exact_msix_hash_replaces_stale_catalog");
        win["packageMoniker"]=catalog["packageFullName"];
        Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"mismatched_moniker_rejected");
        win["packageMoniker"]=moniker;
        sums[moniker+".Msix"]=plan.Sha256;
        Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"repeated_old_catalog_hash_rejected");
        sums[moniker+".Msix"]="invalid";
        Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"invalid_exact_hash_rejected");
        sums[moniker+".Msix"]=new string('e',64);
        catalog["packageFullName"]="OpenAI.Codex_26.1.9.0_x64__2p2nqsd0c76g0";
        catalog["contentLength"]=3;
        Reject(()=>CodexDownloads.Parse(json(),"windows","x64"),"conflicting_hashes_same_version_rejected");
        sums[moniker+".Msix"]=plan.Sha256;
        Check(CodexDownloads.Parse(json(),"windows","x64").PackageVersion=="26.1.9.0","matching_catalog_can_update");
        mac["url"]="https://example.org/Codex.dmg";Reject(()=>CodexDownloads.Parse(json(),"macos","arm64"),"wrong_official_host");
        mac["url"]="http://persistent.oaistatic.com/Codex.dmg";Reject(()=>CodexDownloads.Parse(json(),"macos","arm64"),"http_official_url");
        Reject(()=>CodexDownloads.Parse("{}","windows","x64"),"missing_manifest_fields");
        var bytes=Encoding.UTF8.GetBytes("test package");string expected;
        using(var sha=SHA256.Create())expected=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        using(var input=new MemoryStream(bytes))using(var output=new MemoryStream()) {
            CodexDownloads.CopyVerifiedAsync(input,output,bytes.Length,expected,null,CancellationToken.None).GetAwaiter().GetResult();
            Check(output.ToArray().SequenceEqual(bytes),"stream_copy_and_checksum");
        }
        Reject(()=>CodexDownloads.CopyVerifiedAsync(new MemoryStream(bytes),new MemoryStream(),bytes.Length,new string('0',64),null,CancellationToken.None).GetAwaiter().GetResult(),"hash_mismatch");
        Reject(()=>CodexDownloads.CopyVerifiedAsync(new MemoryStream(bytes),new MemoryStream(),bytes.Length-1,expected,null,CancellationToken.None).GetAwaiter().GetResult(),"oversize_stream");
        Reject(()=>CodexDownloads.CopyVerifiedAsync(new MemoryStream(bytes),new MemoryStream(),bytes.Length+1,expected,null,CancellationToken.None).GetAwaiter().GetResult(),"truncated_stream");
        var cancel=new CancellationTokenSource();cancel.Cancel();
        Reject(()=>CodexDownloads.CopyVerifiedAsync(new MemoryStream(bytes),new MemoryStream(),bytes.Length,expected,null,cancel.Token).GetAwaiter().GetResult(),"cancel_stream");
        var normalized=WorkspaceSettings.Normalize(new WorkspaceSettings{ToolTheme="bad",CodexTheme="bad",FontSize=80});
        Check(normalized.ToolTheme=="violet"&&normalized.CodexTheme=="default"&&normalized.FontSize==18,"normalize_settings");
        Check(WorkspaceSettings.Normalize(new WorkspaceSettings{FontSize=0}).FontSize==12,"font_minimum");
        var folder=Path.Combine(Path.GetTempPath(),"CodexWorkspaceTests-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        try {
            var file=Path.Combine(folder,"settings.json");normalized.Save(file);
            normalized.ToolTheme="forest";normalized.AutoCheck=false;normalized.Save(file);
            var reloaded=WorkspaceSettings.Load(file);
            Check(reloaded.ToolTheme=="forest"&&!reloaded.AutoCheck,"atomic_settings_replace");
            File.WriteAllText(file,"{bad");Check(WorkspaceSettings.Load(file).ToolTheme=="violet","corrupt_settings_fallback");
            Check(Directory.GetFiles(folder,"*.tmp").Length==0,"settings_no_partial_files");
            Reject(()=>normalized.Save(folder),"settings_write_failure");
        }finally{Directory.Delete(folder,true);}
        foreach(var preset in ThemePreset.All)Check(!ThemePreset.BuildScript(preset.Id,14).Contains("__THEME_JSON__"),"theme_resource_"+preset.Id);
        Reject(()=>ThemePreset.BuildScript("bad",14),"invalid_theme_id");
        Reject(()=>ThemePreset.BuildScript("violet",30),"invalid_theme_font");
        DownloadResumeTests.Run(Check);
    }
}}
