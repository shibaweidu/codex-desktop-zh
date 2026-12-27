using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml.Linq;

namespace CodexZhLauncher
{
    internal static class CodexDiscovery
    {
        private const string PackageName = "OpenAI.Codex";
        private static readonly string StateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CodexZhLauncher");
        private static readonly string PortablePathFile = Path.Combine(StateDirectory, "portable-path.txt");

        public static async Task<CodexInstall> DetectAsync()
        {
            return CodexInstallPolicy.Select(await FindInstallsAsync(), null, CodexProcessManager.Scan);
        }

        internal static async Task<List<CodexInstall>> FindInstallsAsync()
        {
            var store = await DetectStorePackageAsync();
            var managed = GetManagedPortableInstall();
            var installs = new List<CodexInstall>();
            foreach (var item in new[] { LoadPortableInstall(), store, managed }.Concat(CommonPortableInstalls()))
            {
                if (item == null) continue;
                var canonical = CodexInstallPolicy.SameInstall(item, store) ? store :
                    CodexInstallPolicy.SameInstall(item, managed) ? managed : item;
                if (!installs.Any(x => CodexInstallPolicy.SameInstall(x, canonical))) installs.Add(canonical);
            }
            return installs;
        }

        internal static async Task<CodexInstall> DetectUpdateTargetAsync(CodexInstall preferred)
        {
            return CodexInstallPolicy.SelectUpdateTarget(await FindInstallsAsync(), preferred, CodexProcessManager.Scan);
        }

        internal static async Task<string> GetLaunchConflictAsync(CodexInstall target)
        {
            return CodexInstallPolicy.LaunchConflict(target, await FindInstallsAsync(), CodexProcessManager.Scan);
        }

        internal static async Task<CodexInstall> DetectNewestForUpdateAsync()
        {
            var installs = new List<CodexInstall> { GetManagedPortableInstall(), await DetectStorePackageAsync(true) };
            var custom = LoadPortableInstall();
            if (custom != null) installs.Add(custom);
            installs.AddRange(CommonPortableInstalls());
            return CodexDownloads.NewestInstalled(installs);
        }

        public static CodexInstall UsePortableExecutable(string executablePath)
        {
            if (String.IsNullOrWhiteSpace(executablePath))
                throw new ArgumentException("请选择 Codex 可执行文件。", "executablePath");

            var fullPath = Path.GetFullPath(executablePath);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("找不到所选文件。", fullPath);

            var fileName = Path.GetFileName(fullPath);
            if (!fileName.Equals("Codex.exe", StringComparison.OrdinalIgnoreCase) &&
                !fileName.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("请选择 Codex.exe 或 Codex 应用目录中的 ChatGPT.exe。");
            }

            Directory.CreateDirectory(StateDirectory);
            File.WriteAllText(PortablePathFile, fullPath, System.Text.Encoding.UTF8);
            return BuildPortableInstall(fullPath, "手动选择");
        }

        public static async Task<CodexInstall> LocateExecutableAsync(string executablePath)
        {
            // Resolve registered/managed identity before saving a manual path. Selecting
            // a packaged executable must not change its activation or update channel.
            var installs = await FindInstallsAsync();
            var selected = UsePortableExecutable(executablePath);
            return installs.FirstOrDefault(x => CodexInstallPolicy.SameInstall(x, selected)) ?? selected;
        }

        public static void ClearPortableOverride()
        {
            if (File.Exists(PortablePathFile)) File.Delete(PortablePathFile);
        }

        public static int CountRunningCodexProcesses(CodexInstall install)
        {
            return CodexProcessManager.Scan(install).TotalPotentialCount;
        }

        public static CodexInstall GetManagedPortableInstall()
        {
            return GetManagedPortableInstall(CodexPortableManager.ManagedInstallDirectory);
        }

        internal static CodexInstall GetManagedPortableInstall(string installDirectory)
        {
            var managed = CodexPortableManager.GetInstalled(installDirectory);
            if (managed == null) return null;
            var install = BuildPortableInstall(managed.ExecutablePath, "工具管理的便携版", managed.Version);
            install.IsManagedPortable = true;
            return install;
        }

        public static async Task<CodexInstall> DetectStorePackageAsync(bool requireHealthy = false)
        {
            var command =
                "$ErrorActionPreference='Stop'; $p = Get-AppxPackage -Name '" + PackageName +
                "' | Where-Object { $_.PackageFamilyName -eq 'OpenAI.Codex_2p2nqsd0c76g0'" +
                (requireHealthy ? " -and $_.Status -eq 'Ok'" : "") +
                " } | Sort-Object Version -Descending | Select-Object -First 1; " +
                "if ($null -ne $p) { [pscustomobject]@{ Version=$p.Version.ToString(); PackageFamilyName=$p.PackageFamilyName; InstallLocation=$p.InstallLocation } | ConvertTo-Json -Compress }";
            var result = await ProcessRunner.RunAsync(
                "powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command " + ProcessRunner.QuoteArgument(command));

            if (!result.Success) throw new InvalidOperationException("无法读取已安装的 Codex 包：" + result.Error);
            if (String.IsNullOrWhiteSpace(result.Output)) return null;

            var serializer = new JavaScriptSerializer();
            var values = serializer.Deserialize<Dictionary<string, object>>(result.Output.Trim());
            if (values == null) return null;

            var installLocation = GetString(values, "InstallLocation");
            var familyName = GetString(values, "PackageFamilyName");
            if (String.IsNullOrWhiteSpace(installLocation) || String.IsNullOrWhiteSpace(familyName)) return null;
            return BuildStoreInstall(installLocation, familyName, GetString(values, "Version"));
        }

        internal static CodexInstall BuildStoreInstall(string installLocation, string familyName, string version)
        {
            // The AUMID and expected image must describe the same manifest entry.
            // Picking the first Application and guessing ChatGPT.exe can disagree
            // when a package contains multiple entry points or desktop executables.
            var document = XDocument.Load(Path.Combine(installLocation, "AppxManifest.xml"));
            var applications = document.Descendants().Where(x => x.Name.LocalName == "Application").ToList();
            var application = applications.FirstOrDefault(x => (string)x.Attribute("Id") == "App") ??
                applications.FirstOrDefault(x => IsDesktopExecutable((string)x.Attribute("Executable")));
            if (application == null) throw new InvalidOperationException("Codex 安装清单中没有可验证的桌面入口。");
            var applicationId = (string)application.Attribute("Id");
            var relative = (string)application.Attribute("Executable");
            if (String.IsNullOrWhiteSpace(applicationId) || !IsDesktopExecutable(relative) || Path.IsPathRooted(relative))
                throw new InvalidOperationException("Codex 安装清单的桌面入口无效，未猜测启动路径。");
            var root = Path.GetFullPath(installLocation).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            var executable = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!executable.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(executable))
                throw new InvalidOperationException("Codex 安装清单的桌面文件不存在或不属于当前安装目录。");
            return new CodexInstall
            {
                Kind = "官方客户端",
                DisplayName = "Codex Desktop（官方客户端）",
                Version = version ?? "-",
                InstallLocation = installLocation,
                ExecutablePath = executable,
                AppUserModelId = familyName + "!" + applicationId
            };
        }

        private static bool IsDesktopExecutable(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            var name = Path.GetFileName(path.Replace('/', Path.DirectorySeparatorChar));
            return name.Equals("Codex.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase);
        }

        private static CodexInstall LoadPortableInstall()
        {
            try
            {
                if (!File.Exists(PortablePathFile)) return null;
                var path = File.ReadAllText(PortablePathFile, System.Text.Encoding.UTF8).Trim();
                return File.Exists(path) ? BuildPortableInstall(path, "已保存路径") : null;
            }
            catch
            {
                return null;
            }
        }

        private static CodexInstall DetectCommonPortableInstall()
        {
            return CommonPortableInstalls().FirstOrDefault();
        }

        internal static IEnumerable<CodexInstall> CommonPortableInstalls(IEnumerable<string> roots = null)
        {
            var locations = roots ?? new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Codex"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Codex"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Codex")
            };

            foreach (var root in locations)
            {
                var candidate = FindPackagedExecutable(root);
                if (candidate != null) yield return BuildPortableInstall(candidate, "自动检测");
            }
        }

        private static CodexInstall BuildPortableInstall(string executablePath, string source, string packageVersion = null)
        {
            var version = packageVersion ?? PortableVersion(executablePath);
            return new CodexInstall
            {
                Kind = "便携版",
                DisplayName = "Codex Desktop（便携版）",
                Version = String.IsNullOrWhiteSpace(version) ? "-" : version,
                InstallLocation = Path.GetDirectoryName(executablePath),
                ExecutablePath = executablePath,
                AppUserModelId = null
            };
        }

        private static string PortableVersion(string executablePath)
        {
            var directory = Path.GetDirectoryName(executablePath);
            var root = String.Equals(Path.GetFileName(directory), "app", StringComparison.OrdinalIgnoreCase)
                ? Path.GetDirectoryName(directory) : directory;
            var managed = CodexPortableManager.GetInstalled(root);
            if (managed != null) return managed.Version;
            var manifest = Path.Combine(root, "AppxManifest.xml");
            if (File.Exists(manifest))
            {
                try
                {
                    var identity = XDocument.Load(manifest).Root.Elements().FirstOrDefault(x => x.Name.LocalName == "Identity");
                    if (identity != null && (string)identity.Attribute("Name") == "OpenAI.Codex")
                        return (string)identity.Attribute("Version");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (System.Xml.XmlException) { }
            }
            // Some desktop executables only report a Chromium runtime version.
            var file = FileVersionInfo.GetVersionInfo(executablePath);
            Version version;
            foreach (var value in new[] { file.ProductVersion, file.FileVersion })
                if (Version.TryParse(value, out version) && version.Major >= 20 && version.Major < 100)
                    return value;
            return null;
        }

        private static string FindPackagedExecutable(string installLocation)
        {
            var candidates = new[]
            {
                Path.Combine(installLocation, "app", "ChatGPT.exe"),
                Path.Combine(installLocation, "app", "Codex.exe"),
                Path.Combine(installLocation, "Codex.exe")
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private static string GetString(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : null;
        }
    }
}
