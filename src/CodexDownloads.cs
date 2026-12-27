using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexZhLauncher
{
    internal sealed class CodexInstallPendingException : InvalidOperationException
    {
        public CodexInstallPendingException(CodexInstall current, string targetVersion, string reason)
            : base((current == null ? "本机尚未安装 Codex 官方客户端" : "本机 " + current.DisplayName + " " + current.Version) +
                "\n镜像 MSIX " + targetVersion +
                "\n新版安装包已准备好，等待安装。\n" + reason +
                "\n点击“继续安装”或“立即更新”并按提示确认。安装包已保留，无需重新下载。") { }
    }

    internal sealed class CodexDownloadPlan
    {
        public string Platform, Architecture, Version, PackageVersion, PackageFamilyName, Sha256, FileName;
        public Uri Url;
        public long Length;
    }

    internal sealed class CodexUpdateCheck
    {
        public string LatestVersion;
        public CodexDownloadPlan Download;
    }

    internal static class CodexDownloads
    {
        internal const string WindowsPublisher = "CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B";
        public const string ManifestUrl = "https://codexapp.agentsmirror.com/latest/manifest";
        public static async Task<CodexUpdateCheck> ResolveAsync(string platform, string architecture, string installedVersion, CancellationToken token)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }))
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using (var response = await GetMirrorResponseAsync(client, new Uri(ManifestUrl), 0, timeout.Token).ConfigureAwait(false))
                {
                    response.EnsureSuccessStatusCode();
                    using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var output = new MemoryStream())
                    {
                        var buffer = new byte[8192]; int count;
                        while ((count = await ReadWithDeadlineAsync(input, buffer, timeout.Token).ConfigureAwait(false)) > 0)
                        {
                            if (output.Length + count > 4 * 1024 * 1024) throw new InvalidDataException("下载清单过大。");
                            output.Write(buffer, 0, count);
                        }
                        timeout.Token.ThrowIfCancellationRequested();
                        return CheckUpdate(System.Text.Encoding.UTF8.GetString(output.ToArray()), platform, architecture, installedVersion);
                    }
                }
            }
        }
        public static CodexDownloadPlan Parse(string json, string platform, string architecture)
        {
            return CheckUpdate(json, platform, architecture, null).Download;
        }

        internal static CodexUpdateCheck CheckUpdate(string json, string platform, string architecture, string installedVersion)
        {
            if ((platform != "windows" && platform != "macos") || (architecture != "x64" && architecture != "arm64"))
                throw new ArgumentException("不支持的平台或架构。");
            var root = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(json);
            var sources = Object(root, "sources");
            var os = Object(sources, platform);
            var entry = Object(platform == "windows" ? Object(os, "architectures") : os, architecture);
            var latest = Text(entry, platform == "windows" ? "version" : "bundleVersion");
            var check = new CodexUpdateCheck { LatestVersion = latest };
            if (platform == "windows" && !NeedsUpdate(installedVersion, latest)) return check;
            object available;
            if (!entry.TryGetValue("downloadable", out available) || !(available is bool) || !(bool)available)
                throw new InvalidOperationException("该平台/架构当前没有可下载的安装包。");
            var plan = new CodexDownloadPlan { Platform=platform, Architecture=architecture };
            plan.Version = Text(entry, platform == "windows" ? "appVersion" : "bundleShortVersion");
            plan.PackageVersion = latest;
            plan.Length = Convert.ToInt64(entry["contentLength"]);
            if (platform == "windows")
            {
                var catalog = Object(entry, "catalog");
                plan.PackageFamilyName = Text(catalog,"packageFamilyName");
                if(!String.Equals(plan.PackageFamilyName,"OpenAI.Codex_2p2nqsd0c76g0",StringComparison.Ordinal))
                    throw new InvalidDataException("社区镜像 MSIX 包身份不属于 Codex Store 应用。");
                var fullName = Text(catalog, "packageFullName");
                var expectedName = "OpenAI.Codex_" + plan.PackageVersion + "_" + architecture + "__2p2nqsd0c76g0";
                var moniker = Text(entry, "packageMoniker");
                if (entry.ContainsKey("packageMoniker") && !String.Equals(moniker, expectedName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("镜像安装包名称与目标版本或架构不符，已停止下载。");
                if (!String.Equals(Text(catalog, "hashAlgorithm"), "SHA256", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包缺少 SHA-256 校验信息。");
                var hash = Convert.FromBase64String(Text(catalog, "hash"));
                if (hash.Length != 32) throw new InvalidDataException("SHA-256 长度不正确。");
                var catalogHash = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                var exactHash = WindowsChecksum(root, expectedName);
                if (catalog.ContainsKey("packageFullName") && !String.Equals(fullName, expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    // The Store catalog may lag the mirrored MSIX. Only accept a digest for this exact release.
                    if (String.IsNullOrEmpty(moniker) || exactHash == null || exactHash == catalogHash)
                        throw new InvalidDataException("发现新版 " + plan.PackageVersion + "，镜像尚未提供匹配的校验值。已保留当前版本，请稍后重新检查。");
                    plan.Sha256 = exactHash;
                }
                else
                {
                    if ((exactHash != null && exactHash != catalogHash) ||
                        (catalog.ContainsKey("contentLength") && Convert.ToInt64(catalog["contentLength"]) != plan.Length))
                        throw new InvalidDataException("镜像对同一版本提供了不同的校验信息，已停止下载。请稍后重新检查。");
                    plan.Sha256 = catalogHash;
                }
                plan.Url = new Uri("https://codexapp.agentsmirror.com/latest/win-" + architecture);
            }
            else
            {
                plan.Sha256 = Text(entry, "sha256").ToLowerInvariant();
                var official = new Uri(Text(entry, "url"));
                if (official.Scheme != "https" || official.Host != "persistent.oaistatic.com" || !official.AbsolutePath.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("macOS 下载地址不是预期的官方 DMG。");
                plan.Url = new Uri("https://codexapp.agentsmirror.com/latest/" + (architecture == "arm64" ? "mac-arm64" : "mac-intel"));
            }
            if (plan.Length <= 0 || plan.Length > 4L * 1024 * 1024 * 1024 || !IsHash(plan.Sha256) ||
                String.IsNullOrWhiteSpace(plan.Version) || plan.Version.Length > 80 || !System.Text.RegularExpressions.Regex.IsMatch(plan.Version, @"^[0-9A-Za-z.\-]+$"))
                throw new InvalidDataException("下载清单的版本、大小或校验信息无效。");
            plan.FileName = "Codex-" + (platform == "windows" ? plan.PackageVersion : plan.Version) + "-" + platform + "-" + architecture + (platform == "windows" ? ".msix" : ".dmg");
            check.Download = plan;
            return check;
        }
        private static string WindowsChecksum(Dictionary<string,object> root, string expectedName)
        {
            if (!root.ContainsKey("derived")) return null;
            var derived = Object(root, "derived");
            if (!derived.ContainsKey("latestChecksums")) return null;
            string digest = null;
            foreach (var pair in Object(derived, "latestChecksums"))
            {
                if (!String.Equals(pair.Key, expectedName + ".msix", StringComparison.OrdinalIgnoreCase)) continue;
                var value = pair.Value as string;
                if (digest != null || !IsHash(value) || value.Length != 64)
                    throw new InvalidDataException("镜像中该版本的 SHA-256 无效或重复。");
                digest = value.ToLowerInvariant();
            }
            return digest;
        }

        public static string NativeArchitecture
        {
            get { return String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432") ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"), "ARM64", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64"; }
        }
        internal static CodexInstall NewestInstalled(IEnumerable<CodexInstall> installs)
        {
            CodexInstall best = null;
            Version highest = null;
            foreach (var install in installs)
            {
                if (install == null) continue;
                Version version;
                if (!TryNumericVersion(install.Version, out version))
                {
                    if (best == null) best = install;
                    continue;
                }
                if (highest == null || version > highest)
                {
                    best = install;
                    highest = version;
                }
            }
            return best;
        }

        // Compare package versions, never Windows appVersion against an MSIX version.
        public static bool NeedsUpdate(string installed, string latest)
        {
            Version target;
            if (!TryNumericVersion(latest, out target)) throw new InvalidDataException("镜像安装版本无效，已停止自动更新。");
            if (installed == null) return true;
            Version current;
            if (!TryNumericVersion(installed, out current)) throw new InvalidDataException("无法确认本机版本，已停止自动更新。请重新检测安装。");
            return current.CompareTo(target) < 0;
        }
        private static bool TryNumericVersion(string text, out Version result)
        {
            result = null;
            if (String.IsNullOrWhiteSpace(text) || !System.Text.RegularExpressions.Regex.IsMatch(text, @"^\d+(\.\d+){0,3}$")) return false;
            var parts = text.Split('.');
            return Version.TryParse(text + String.Concat(System.Linq.Enumerable.Repeat(".0", 4-parts.Length)), out result);
        }
        internal static async Task VerifyFileAsync(string file, CodexDownloadPlan plan, CancellationToken token)
        {
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
                await CopyVerifiedAsync(input, Stream.Null, plan.Length, plan.Sha256, null, token).ConfigureAwait(false);
        }
        internal static string BuildWindowsVerificationScript(CodexDownloadPlan plan, string file)
        {
            Version version;
            if(plan==null||plan.Platform!="windows"||plan.PackageFamilyName!="OpenAI.Codex_2p2nqsd0c76g0"||
                (plan.Architecture!="arm64"&&plan.Architecture!="x64")||!TryNumericVersion(plan.PackageVersion,out version)||
                plan.Length<=0||!IsHash(plan.Sha256)||String.IsNullOrWhiteSpace(file))
                throw new InvalidDataException("缺少有效的 Windows 包身份或校验信息。");
            // Store certificates identify the app publisher, not Microsoft, in Subject.
            // Require Windows trust validation AND the exact Codex publisher identity.
            return "$ErrorActionPreference='Stop'; $file="+PowerShellLiteral(file)+"; "+
                "if((Get-Item -LiteralPath $file).Length -ne "+plan.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)+"){throw 'MSIX size mismatch'}; "+
                "if((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne "+PowerShellLiteral(plan.Sha256)+"){throw 'MSIX SHA-256 mismatch'}; "+
                "$s=Get-AuthenticodeSignature -LiteralPath $file; "+
                "if($s.Status -ne 'Valid'){throw ('MSIX signature invalid: status='+$s.Status+'; '+$s.StatusMessage)}; "+
                "if($null -eq $s.SignerCertificate -or $s.SignerCertificate.Subject -cne "+PowerShellLiteral(WindowsPublisher)+"){throw 'MSIX signer publisher mismatch'}; "+
                "Add-Type -AssemblyName System.IO.Compression.FileSystem; $z=[IO.Compression.ZipFile]::OpenRead($file); "+
                "try {$e=$z.GetEntry('AppxManifest.xml'); if($null -eq $e){throw 'Missing MSIX manifest'}; "+
                "$r=New-Object IO.StreamReader($e.Open()); try{[xml]$x=$r.ReadToEnd()}finally{$r.Dispose()}; "+
                "$i=$x.Package.Identity; if($i.Name -cne 'OpenAI.Codex' -or $i.Publisher -cne "+PowerShellLiteral(WindowsPublisher)+
                " -or $i.Version -ne "+PowerShellLiteral(plan.PackageVersion)+" -or $i.ProcessorArchitecture -ne "+PowerShellLiteral(plan.Architecture)+
                "){throw 'MSIX identity mismatch'} } finally {$z.Dispose()}; "+
                "Write-Output ('MSIX verified; signature='+$s.Status+'; publisher='+$s.SignerCertificate.Subject+'; issuer='+$s.SignerCertificate.Issuer); ";
        }
        internal static bool IsPackageInUse(ProcessResult result)
        {
            return !result.Success && (result.Error ?? "").StartsWith("MSIX_IN_USE:",StringComparison.Ordinal);
        }

        internal static string DescribeDeploymentFailure(string details)
        {
            if (!String.IsNullOrEmpty(details) && details.IndexOf("0x80073D28",StringComparison.OrdinalIgnoreCase) >= 0)
                return "Codex 安装包包含需要管理员权限的 Windows 打包服务（0x80073D28）。可通过 Windows App Installer 打开已校验的离线安装包，并按系统提示完成安装。";
            return details ?? String.Empty;
        }

        internal static bool IsAdministratorDeploymentRequired(ProcessResult result)
        {
            if (result == null || result.Success) return false;
            var details=(result.Error ?? String.Empty)+"\n"+(result.Output ?? String.Empty);
            return details.IndexOf("0x80073D28",StringComparison.OrdinalIgnoreCase)>=0;
        }

        // A null result means the user declined the second, target-only deployment.
        internal static async Task<ProcessResult> DeployWindowsAsync(Func<bool,Task<ProcessResult>> deploy,
            Func<bool> confirmShutdown, Func<bool> isRunning)
        {
            var result=await deploy(false);
            if(!IsPackageInUse(result))return result;
            if(isRunning())throw new InvalidOperationException("Codex 正在运行，请保存工作并退出后重试安装。");
            if(!confirmShutdown())return null;
            if(isRunning())throw new InvalidOperationException("检测到 Codex 已重新启动，未执行强制关闭。请保存工作并退出后重试。");
            return await deploy(true);
        }

        internal static async Task<CodexInstall> UpdateSystemAsync(CodexInstall expected, CodexDownloadPlan plan,
            string file, Func<Task<CodexInstall>> detect, Func<CodexInstall,bool> isRunning,
            Func<string,Task<ProcessResult>> deploy, bool firstInstall = false)
        {
            // Validate the complete plan even if another updater has already finished.
            if(firstInstall && expected!=null)throw new InvalidOperationException("首次安装目标必须为空。");
            var script = BuildWindowsInstallScript(plan, file, false, !firstInstall, firstInstall);
            var current = await detect();
            if(firstInstall)
            {
                if(current!=null)throw new InvalidOperationException("已检测到官方客户端，请重新检查更新，避免重复安装。");
            }
            else
            {
                if (!CodexInstallPolicy.CanUpdateSystem(expected,current))
                    throw new InvalidOperationException("官方客户端已移除或安装身份发生变化，已停止本次更新。请重新检测。");
                if (!NeedsUpdate(current.Version,plan.PackageVersion)) return current;
                if (isRunning(current))
                    throw new CodexInstallPendingException(current,plan.PackageVersion,"官方客户端仍在运行，或有进程状态无法确认；检查和下载已完成，不会自动关闭应用。");
            }
            var result = await deploy(script);
            if (!result.Success)
            {
                if (IsPackageInUse(result))
                    throw new CodexInstallPendingException(current,plan.PackageVersion,"Windows 报告安装文件被占用（0x80073D02）；不会强制关闭应用。");
                throw new InvalidOperationException(DescribeDeploymentFailure(result.Error + "\n" + result.Output));
            }
            var installed = await detect();
            if (!CodexInstallPolicy.CanUpdateSystem(firstInstall?installed:expected,installed) || NeedsUpdate(installed.Version,plan.PackageVersion))
                throw new InvalidOperationException("安装命令已结束，但尚未检测到目标版本的有效系统安装。请重新检测或使用 Microsoft Store 更新。");
            return installed;
        }

        internal static string BuildWindowsInstallScript(CodexDownloadPlan plan, string file, bool forceTargetShutdown=false, bool requireInstalled=false, bool requireAbsent=false)
        {
            return BuildWindowsVerificationScript(plan,file)+
                "$family="+PowerShellLiteral(plan.PackageFamilyName)+"; $target=[version]"+PowerShellLiteral(plan.PackageVersion)+"; "+
                "function Get-CurrentCodex { Get-AppxPackage -Name 'OpenAI.Codex' | Where-Object {$_.PackageFamilyName -eq $family} | Sort-Object Version -Descending | Select-Object -First 1 }; "+
                "$cur=Get-CurrentCodex; "+
                (requireAbsent ? "if($null -ne $cur){throw 'System installation appeared; recheck updates'}; " : "")+
                (requireAbsent ? "if(@(Get-Process -Name Codex,ChatGPT -ErrorAction SilentlyContinue).Count -gt 0){throw 'Codex is running; close existing copies before first system install'}; " : "")+
                (requireInstalled ? "if($null -eq $cur){throw 'System installation disappeared; update cancelled'}; " : "")+
                "if($cur -and [version]$cur.Version -ge $target -and $cur.Status -eq 'Ok'){Write-Output 'Codex is already current or newer'; exit 0}; "+
                "$cmd=Get-Command Add-AppxPackage; $deploy=@{}; "+
                "if($cmd.Parameters.ContainsKey('LiteralPath')){$deploy['LiteralPath']=$file}else{$deploy['Path']=$file}; "+
                (forceTargetShutdown ?
                    "if(!$cmd.Parameters.ContainsKey('ForceTargetApplicationShutdown')){throw '当前系统不支持仅关闭目标包，请保存工作并重启电脑后再安装。'}; "+
                    "$deploy['ForceTargetApplicationShutdown']=$true; " : "")+
                "Write-Output 'MSIX_DEPLOY_START'; try { Add-AppxPackage @deploy } catch { "+
                "if($_.Exception.HResult -eq 0x80073D02 -or $_.Exception.Message -match '\\b0x80073D02\\b' -or $_.FullyQualifiedErrorId -match '\\b0x80073D02\\b'){"+
                "throw ('MSIX_IN_USE: '+$_.Exception.Message)}; throw }; "+
                "$p=Get-CurrentCodex; if($null -eq $p -or [version]$p.Version -lt $target -or $p.Status -ne 'Ok'){throw 'Windows has not registered a healthy target package'}; "+
                "Write-Output ('MSIX_DEPLOY_REGISTERED '+$p.PackageFullName)";
        }
        private static string PowerShellLiteral(string value){return "'"+(value??String.Empty).Replace("'","''")+"'";}
        internal static string CacheFileName(CodexDownloadPlan plan)
        {
            if (plan == null || !IsHash(plan.Sha256) || String.IsNullOrEmpty(plan.FileName) ||
                !System.Text.RegularExpressions.Regex.IsMatch(plan.FileName, @"^Codex-[0-9A-Za-z.\-]+\.msix$"))
                throw new InvalidDataException("无效的下载任务。");
            return plan.Sha256.ToLowerInvariant() + "-" + plan.FileName;
        }

        internal static bool IsMirrorAddress(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
                String.IsNullOrEmpty(uri.UserInfo) && (uri.Host == "codexapp.agentsmirror.com" ||
                uri.Host == "codexapp-r2.agentsmirror.com" || uri.Host == "codexapp-s3.agentsmirror.com");
        }

        internal static bool IsDownloadAddress(Uri uri)
        {
            if (IsMirrorAddress(uri)) return true;
            // The community router now signs URLs for this bucket. Do not trust
            // other buckets on the same shared storage host or log signed queries.
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort &&
                String.IsNullOrEmpty(uri.UserInfo) && uri.Host == "fgws3-ocloud.ihep.ac.cn" &&
                uri.AbsolutePath.StartsWith("/20830-codex/", StringComparison.Ordinal) &&
                uri.OriginalString.Split('?', '#')[0].IndexOf('%') < 0 && uri.AbsolutePath.IndexOf('\\') < 0;
        }

        private static async Task<HttpResponseMessage> GetMirrorResponseAsync(HttpClient client, Uri uri, long offset, CancellationToken token)
        {
            for (var redirects = 0; redirects <= 4; redirects++)
            {
                if (!IsDownloadAddress(uri)) throw new InvalidDataException("拒绝未许可的镜像地址（" + uri.Host + "），请更新工具或反馈日志。");
                using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                {
                    request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
                    if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
                    var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    var status = (int)response.StatusCode;
                    if (status != 301 && status != 302 && status != 303 && status != 307 && status != 308)
                        return response;
                    var location = response.Headers.Location;
                    response.Dispose();
                    if (location == null) throw new InvalidDataException("镜像未提供重定向地址。");
                    uri = new Uri(uri, location);
                }
            }
            throw new InvalidDataException("镜像重定向次数过多。");
        }

        private static async Task<int> ReadWithDeadlineAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(45));
                using (timeout.Token.Register(() => { try { stream.Dispose(); } catch (IOException) {} }))
                {
                    try
                    {
                        var count = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        return count;
                    }
                    catch (Exception)
                    {
                        if (!timeout.IsCancellationRequested) throw;
                        token.ThrowIfCancellationRequested();
                        throw new IOException("45 秒未收到下载数据。");
                    }
                }
            }
        }

        public static async Task<string> DownloadAsync(CodexDownloadPlan plan, string directory, IProgress<string> progress, CancellationToken token, bool automatic)
        {
            using (var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan })
                return await DownloadAsync(plan, directory, progress, token, client, AppLog.Write, automatic).ConfigureAwait(false);
        }

        internal static async Task<string> DownloadAsync(CodexDownloadPlan plan, string directory, IProgress<string> progress, CancellationToken token, HttpClient client, Action<string> log = null, bool automatic = false)
        {
            var target = Path.Combine(directory, CacheFileName(plan));
            if (!IsMirrorAddress(plan.Url) || plan.Length <= 0 || plan.Length > 4L * 1024 * 1024 * 1024)
                throw new InvalidDataException("无效的下载任务。");
            Directory.CreateDirectory(directory);
            var temp = target + ".partial";
            using (new FileStream(Path.Combine(directory, ".codex-download.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                if (File.Exists(target))
                {
                    try
                    {
                        if (progress != null) progress.Report("正在复核已缓存的安装包…");
                        await VerifyFileAsync(target, plan, token).ConfigureAwait(false);
                        return target;
                    }
                    catch (InvalidDataException) { File.Delete(target); }
                }

                // v0.8.1 and earlier stored completed packages with a random prefix.
                foreach (var existing in Directory.EnumerateFiles(directory, "*-" + plan.FileName))
                {
                    var name = Path.GetFileName(existing);
                    Guid oldDownloadId;
                    if (name.Length != 33 + plan.FileName.Length || !Guid.TryParseExact(name.Substring(0, 32), "N", out oldDownloadId) ||
                        new FileInfo(existing).Length != plan.Length) continue;
                    if (progress != null) progress.Report("正在复核之前下载的同版本安装包…");
                    try { await VerifyFileAsync(existing, plan, token).ConfigureAwait(false); }
                    catch (InvalidDataException) { continue; }
                    catch (IOException) { continue; }
                    token.ThrowIfCancellationRequested();
                    File.Move(existing, target);
                    return target;
                }

                var failedCheck = target + ".checksum-failed";
                if (automatic && File.Exists(failedCheck))
                    throw new InvalidDataException("上次安装包校验失败，镜像校验值尚未变化。已暂停自动下载，可稍后手动检查。");

                // Some mirror manifests omit packageFullName but reuse the previous release's hash.
                if (plan.Architecture == "x64" || plan.Architecture == "arm64")
                {
                    var pattern = plan.Sha256.ToLowerInvariant() + "-Codex-*-windows-" + plan.Architecture + ".msix";
                    foreach (var other in Directory.EnumerateFiles(directory, pattern))
                    {
                        if (progress != null) progress.Report("正在核对其他版本的缓存…");
                        try
                        {
                            using (var input = new FileStream(other, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
                                await CopyVerifiedAsync(input, Stream.Null, input.Length, plan.Sha256, null, token).ConfigureAwait(false);
                        }
                        catch (InvalidDataException) { continue; }
                        throw new InvalidDataException("镜像校验值与本机缓存的其他版本相同，已停止下载。请稍后重新检查。");
                    }
                }

                // Prefer the direct R2 mirror. Try the public mirror router on failure.
                var direct = new UriBuilder(plan.Url) { Host = "codexapp-r2.agentsmirror.com" }.Uri;
                var sources = new[] { direct, plan.Url, direct };
                var failures = new List<string>();
                foreach (var source in sources)
                {
                    token.ThrowIfCancellationRequested();
                    var length = File.Exists(temp) ? new FileInfo(temp).Length : 0;
                    if (length > plan.Length) { File.Delete(temp); length = 0; }
                    bool resumed = length == plan.Length;
                    try
                    {
                        if (length != plan.Length)
                            resumed = await FetchPartialAsync(client, source, temp, length, plan.Length, progress, token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        if (!(ex is HttpRequestException || ex is IOException || ex is InvalidDataException || ex is OperationCanceledException)) throw;
                        token.ThrowIfCancellationRequested();
                        var detail = ex is OperationCanceledException ? "连接超时" :
                            ex is HttpRequestException && !(ex is MirrorHttpException) ? "网络连接失败" : ex.Message;
                        failures.Add(source.Host + "：" + detail);
                        if (log != null) log("codex.download.retry " + failures[failures.Count - 1]);
                        continue;
                    }
                    if (progress != null) progress.Report("正在校验下载大小和 SHA-256…");
                    try { await VerifyFileAsync(temp, plan, token).ConfigureAwait(false); }
                    catch (InvalidDataException ex)
                    {
                        File.Delete(temp);
                        // A partial file may have a corrupt prefix. A complete fresh transfer is conclusive.
                        if (resumed)
                        {
                            failures.Add("续传文件校验失败，已清除损坏的断点。");
                            continue;
                        }
                        if (!File.Exists(failedCheck))
                            using (File.Open(failedCheck, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                        throw new InvalidDataException("安装包 SHA-256 与镜像清单不一致，已停止自动下载。请稍后重新检查。", ex);
                    }
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, target);
                    if (File.Exists(failedCheck)) File.Delete(failedCheck);
                    return target;
                }
                throw new IOException("镜像下载未完成，重新检查可继续下载。 " + String.Join(" / ", failures));
            }
        }

        private sealed class MirrorHttpException : HttpRequestException
        {
            internal MirrorHttpException(int status) : base("HTTP " + status) {}
        }

        internal static long GetDownloadOffset(HttpResponseMessage response, long offset, long total)
        {
            if (response.StatusCode == HttpStatusCode.OK)
            {
                if (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != total)
                    throw new InvalidDataException("镜像包大小与选定版本不同。");
                return 0;
            }
            if (response.StatusCode != HttpStatusCode.PartialContent) throw new MirrorHttpException((int)response.StatusCode);
            var range = response.Content.Headers.ContentRange;
            if (offset <= 0 || range == null || range.Unit != "bytes" || range.From != offset ||
                range.To != total - 1 || range.Length != total ||
                (response.Content.Headers.ContentLength.HasValue && response.Content.Headers.ContentLength.Value != total - offset))
                throw new InvalidDataException("镜像返回的续传位置或文件大小不匹配。");
            return offset;
        }

        private static async Task<bool> FetchPartialAsync(HttpClient client, Uri url, string file, long offset, long total, IProgress<string> progress, CancellationToken token)
        {
            HttpResponseMessage response;
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(25));
                if (progress != null) progress.Report(offset > 0 ? "正在连接镜像并准备续传…" : "正在连接镜像…");
                response = await GetMirrorResponseAsync(client, url, offset, connect.Token).ConfigureAwait(false);
            }
            using (response)
            {
                if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                    throw new MirrorHttpException((int)response.StatusCode);
                if (response.Content == null) throw new InvalidDataException("镜像未返回安装包内容。");
                if (response.Content.Headers.ContentEncoding.Count > 0 &&
                    !System.Linq.Enumerable.All(response.Content.Headers.ContentEncoding, value => value == "identity"))
                    throw new InvalidDataException("镜像返回了未经请求的内容编码。");
                var start = GetDownloadOffset(response, offset, total);
                using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                using (var output = new FileStream(file, start == 0 ? FileMode.Create : FileMode.Append, FileAccess.Write, FileShare.None, 262144, true))
                {
                    var buffer = new byte[262144];
                    var position = start;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    long lastUpdate = -1000;
                    int count;
                    while ((count = await ReadWithDeadlineAsync(input, buffer, token).ConfigureAwait(false)) > 0)
                    {
                        if (count > total - position) throw new InvalidDataException("镜像返回的数据超过安装包大小。");
                        await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                        position += count;
                        if (watch.ElapsedMilliseconds - lastUpdate < 1000) continue;
                        lastUpdate = watch.ElapsedMilliseconds;
                        var rate = (position - start) / Math.Max(0.1, watch.Elapsed.TotalSeconds) / 1048576;
                        if (progress != null)
                            progress.Report(String.Format("正在下载 {0}%（{1:F0}/{2:F0} MiB，{3:F2} MiB/s）",
                                position * 100 / total, position / 1048576.0, total / 1048576.0, rate));
                    }
                    if (position != total) throw new IOException("镜像提前断开连接，已保留下载进度。");
                    return start > 0;
                }
            }
        }
        internal static async Task CopyVerifiedAsync(Stream input, Stream output, long expectedLength, string expectedHash, IProgress<int> progress, CancellationToken token)
        {
            if(expectedLength <= 0 || expectedLength > 4L*1024*1024*1024 || !IsHash(expectedHash)) throw new InvalidDataException("无效的下载校验信息。");
            using(var hash=SHA256.Create())
            {
                var buffer=new byte[81920]; long total=0; int count; int last=-1;
                while((count=await input.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))>0)
                {
                    total+=count;
                    if(total>expectedLength)throw new InvalidDataException("下载超过清单规定大小。");
                    await output.WriteAsync(buffer,0,count,token).ConfigureAwait(false);
                    hash.TransformBlock(buffer,0,count,null,0);
                    var percent=(int)(total*100/expectedLength);
                    if(percent!=last && progress!=null){progress.Report(percent);last=percent;}
                }
                token.ThrowIfCancellationRequested();
                hash.TransformFinalBlock(new byte[0],0,0);
                var actual=BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                if(total!=expectedLength || !String.Equals(actual,expectedHash,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包大小或 SHA-256 校验失败，未保留下载文件。");
            }
        }
        private static bool IsHash(string hash) { return hash != null && System.Text.RegularExpressions.Regex.IsMatch(hash, "^[0-9a-fA-F]{64}$"); }
        private static Dictionary<string,object> Object(Dictionary<string,object> parent,string key)
        { object value; if(parent==null || !parent.TryGetValue(key,out value) || !(value is Dictionary<string,object>)) throw new InvalidDataException("下载清单缺少 " + key); return (Dictionary<string,object>)value; }
        private static string Text(Dictionary<string,object> obj,string key) { object value; return obj.TryGetValue(key,out value) ? Convert.ToString(value) : ""; }
    }
}
