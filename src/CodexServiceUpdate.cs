using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace CodexZhLauncher
{
    internal static class CodexServiceUpdate
    {
        internal static bool RequiresServiceHandling(CodexInstall install)
        {
            if(install==null || !install.IsStorePackage)return false;
            var settings=new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null };
            using(var reader=XmlReader.Create(Path.Combine(install.InstallLocation,"AppxManifest.xml"),settings))
                return XDocument.Load(reader).Descendants().Any(x=>x.Name.LocalName=="Extension" && (string)x.Attribute("Category")=="windows.service");
        }

        internal static string BuildScript(CodexDownloadPlan plan,string file,string sid,bool firstInstall=false)
        {
            // Validate SID and plan before requesting elevation. All commands are embedded,
            // passed by value, and revalidated by the elevated process.
            new SecurityIdentifier(sid);
            var verify=CodexDownloads.BuildWindowsVerificationScript(plan,file);
            var deploy=CodexDownloads.BuildWindowsInstallScript(plan,file,false,!firstInstall,firstInstall).Replace("exit 0", "return");
            string functions;
            using(var stream=typeof(CodexServiceUpdate).Assembly.GetManifestResourceStream("CodexZhLauncher.Shared.windows-service-update.ps1"))
            using(var reader=new StreamReader(stream))functions=reader.ReadToEnd();
            return "$ErrorActionPreference='Stop'; $ProgressPreference='SilentlyContinue'; "+
                "if([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne '"+sid+"'){throw '请使用当前 Windows 账户授权；不能用另一个管理员账户更新当前用户的应用。'}; "+
                "if(!(New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Administrator approval required'}; "+
                functions+"\n$packageLock=[IO.File]::Open('"+Path.GetFullPath(file).Replace("'","''")+"','Open','Read','Read'); try {"+
                verify+(firstInstall ? "; "+deploy : "; $current=Get-CodexSystemPackage; if([version]$current.Version -ge [version]'"+plan.PackageVersion+"'){Write-Output 'Codex 已是目标版本或更新版本。'} else { Invoke-CodexServiceUpdate { "+deploy+" } }")+" } finally {$packageLock.Dispose()}";
        }

        internal static string EncodeCommand(string script)
        {
            // Compression avoids Windows' command-line length limit; no elevated script file.
            string payload;
            using(var memory=new MemoryStream())
            {
                using(var gzip=new GZipStream(memory,CompressionMode.Compress,true))
                {var bytes=Encoding.UTF8.GetBytes(script);gzip.Write(bytes,0,bytes.Length);}
                payload=Convert.ToBase64String(memory.ToArray());
            }
            var loader="$m=New-Object IO.MemoryStream(,[Convert]::FromBase64String('"+payload+"')); "+
                "$g=New-Object IO.Compression.GZipStream($m,[IO.Compression.CompressionMode]::Decompress); "+
                "$r=New-Object IO.StreamReader($g,[Text.Encoding]::UTF8); try { & ([scriptblock]::Create($r.ReadToEnd())) } finally {$r.Dispose();$m.Dispose()}";
            return "-NoProfile -NonInteractive -EncodedCommand "+Convert.ToBase64String(Encoding.Unicode.GetBytes(loader));
        }

        internal static Task<ProcessResult> RunAsync(CodexDownloadPlan plan,string file,IProgress<string> progress,bool firstInstall=false)
        {
            var sid=WindowsIdentity.GetCurrent().User;
            var script=BuildScript(plan,file,sid.Value,firstInstall);
            return RunScriptAsync(script,true,progress);
        }

        // The non-elevated seam is only used by fixture tests of the transport.
        internal static async Task<ProcessResult> RunScriptAsync(string script,bool elevate,IProgress<string> progress)
        {
            var sid=WindowsIdentity.GetCurrent().User;
            var name="CodexZhServiceUpdate-"+Guid.NewGuid().ToString("N");
            var security=new PipeSecurity();
            security.SetAccessRuleProtection(true,false);
            security.AddAccessRule(new PipeAccessRule(sid,PipeAccessRights.FullControl,AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),PipeAccessRights.ReadWrite,AccessControlType.Allow));
            using(var pipe=new NamedPipeServerStream(name,PipeDirection.In,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,security))
            {
                var connected=Task.Factory.FromAsync(pipe.BeginWaitForConnection,pipe.EndWaitForConnection,null);
                var wrapped="$code=1; $pipe=New-Object IO.Pipes.NamedPipeClientStream('.','"+name+"',[IO.Pipes.PipeDirection]::Out); "+
                    "try {$pipe.Connect(15000); $writer=New-Object IO.StreamWriter($pipe,[Text.Encoding]::UTF8); $writer.AutoFlush=$true; "+
                    "try { & { "+script+" } | ForEach-Object {try {$writer.WriteLine([string]$_)} catch {}}; $code=0 } "+
                    "catch {try {$writer.WriteLine('更新失败：'+$_.Exception.Message)} catch {}} } finally {if($writer){$writer.Dispose()};$pipe.Dispose()}; exit $code";
                var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe"),EncodeCommand(wrapped))
                    { UseShellExecute=true,Verb=elevate?"runas":"",WindowStyle=ProcessWindowStyle.Hidden };
                if(start.Arguments.Length>30000)throw new InvalidOperationException("更新参数过长，未申请管理员权限。");
                Process child;
                try {child=Process.Start(start);}
                catch(Win32Exception ex)
                {
                    if(ex.NativeErrorCode!=1223)throw;
                    return new ProcessResult {ExitCode=1223,Output="",Error="已取消管理员授权，未停止服务或安装更新。安装包已保留，可再次点击立即更新。"};
                }
                using(child)
                {
                    var exited=Task.Run(()=>child.WaitForExit());
                    var output=new StringBuilder();
                    var read=ReadLogAsync(pipe,connected,output,progress);
                    await exited.ConfigureAwait(false);
                    if(await Task.WhenAny(read,Task.Delay(2000)).ConfigureAwait(false)!=read)pipe.Dispose();
                    try {await read.ConfigureAwait(false);} catch(IOException){} catch(ObjectDisposedException){}
                    return new ProcessResult {ExitCode=child.ExitCode,Output=output.ToString(),Error=child.ExitCode==0?"":output.Length==0?"管理员更新进程未完成，请重试并检查 Windows 日志。":output.ToString()};
                }
            }
        }
        private static async Task ReadLogAsync(Stream pipe,Task connected,StringBuilder output,IProgress<string> progress)
        {
            await connected.ConfigureAwait(false);
            using(var reader=new StreamReader(pipe,Encoding.UTF8))
            {
                string line;
                while((line=await reader.ReadLineAsync().ConfigureAwait(false))!=null)
                {output.AppendLine(line);if(progress!=null)progress.Report(line);}
            }
        }
    }
}
