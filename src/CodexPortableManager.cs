using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;

namespace CodexZhLauncher
{
    internal sealed class CodexPortableInstall
    {
        public string InstallDirectory;
        public string ExecutablePath;
        public string Version;
        public string BackupCleanupWarning;
    }

    internal static class CodexPortableManager
    {
        private const string MetadataFileName = ".codex-zh-portable.xml";
        private static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexZhLauncher");

        internal static string ManagedInstallDirectory { get { return Path.Combine(Root, "CodexPortable"); } }

        internal static CodexPortableInstall Install(string packagePath, CodexDownloadPlan plan, string installDirectory,
            CancellationToken token, Action<string, string> moveDirectory = null)
        {
            ValidatePlan(plan);
            if (String.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
                throw new FileNotFoundException("找不到已校验的 Codex MSIX。", packagePath);
            if (String.IsNullOrWhiteSpace(installDirectory)) throw new ArgumentException("未指定便携安装目录。", "installDirectory");

            var destination = Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var parent = Path.GetDirectoryName(destination);
            if (String.IsNullOrWhiteSpace(parent) || destination.Equals(Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("拒绝将 Codex 安装到磁盘根目录。");
            Directory.CreateDirectory(parent);
            RejectReparsePoint(parent);
            if (Directory.Exists(destination)) RejectReparsePoint(destination);
            else if (File.Exists(destination)) throw new IOException("便携安装目标被同名文件占用。");

            var priorExists = Directory.Exists(destination);
            if (priorExists)
            {
                var prior = GetInstalled(destination);
                if (prior == null)
                    throw new InvalidDataException("目标目录不是有效的工具托管便携版，已拒绝覆盖。");
                Version current, offered;
                if (!IsPackageVersion(prior.Version, out current) || !IsPackageVersion(plan.PackageVersion, out offered))
                    throw new InvalidDataException("无法比较当前便携版与更新版本。");
                if (offered < current) throw new InvalidDataException("拒绝用较旧版本覆盖当前便携版。");
            }

            var suffix = Guid.NewGuid().ToString("N").Substring(0, 10);
            var staging = destination + ".stage-" + suffix;
            var backup = destination + ".backup-" + suffix;
            var move = moveDirectory ?? Directory.Move;
            var committed = false;
            try
            {
                var prepared = ExtractAndValidate(packagePath, plan, staging, token);
                token.ThrowIfCancellationRequested();
                if (priorExists) move(destination, backup);
                try
                {
                    move(staging, destination);
                    committed = true;
                    token.ThrowIfCancellationRequested();
                }
                catch
                {
                    if (committed && Directory.Exists(destination)) Directory.Delete(destination, true);
                    if (Directory.Exists(backup) && !Directory.Exists(destination)) move(backup, destination);
                    throw;
                }

                var result = new CodexPortableInstall
                {
                    InstallDirectory = destination,
                    ExecutablePath = Path.Combine(destination, prepared.ExecutableRelativePath.Replace('/', Path.DirectorySeparatorChar)),
                    Version = plan.PackageVersion
                };
                if (Directory.Exists(backup))
                {
                    try { Directory.Delete(backup, true); }
                    catch (Exception ex) { result.BackupCleanupWarning = "旧版备份暂未清理：" + ex.Message; }
                }
                return result;
            }
            catch
            {
                if (Directory.Exists(backup) && !Directory.Exists(destination)) move(backup, destination);
                throw;
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    try { Directory.Delete(staging, true); }
                    catch { }
                }
            }
        }

        internal static string GetInstalledVersion(string installDirectory)
        {
            var installed = GetInstalled(installDirectory);
            return installed == null ? null : installed.Version;
        }

        internal static CodexPortableInstall GetInstalled(string installDirectory)
        {
            try
            {
                var path = Path.Combine(installDirectory, MetadataFileName);
                if (!File.Exists(path)) return null;
                RejectReparsePoint(installDirectory);
                RejectReparsePoint(path);
                var document = XDocument.Load(path);
                if (document.Root == null || document.Root.Name != "CodexPortable") return null;
                var version = (string)document.Root.Attribute("version");
                var executable = (string)document.Root.Attribute("executable");
                Version parsed;
                if (!IsPackageVersion(version, out parsed) || String.IsNullOrWhiteSpace(executable)) return null;
                var safe = DesktopEntryPoint(executable);
                var fullPath = Path.GetFullPath(Path.Combine(installDirectory, safe.Replace('/', Path.DirectorySeparatorChar)));
                if (!File.Exists(fullPath)) return null;
                RejectReparsePoint(Path.GetDirectoryName(fullPath));
                RejectReparsePoint(fullPath);
                return new CodexPortableInstall { InstallDirectory = installDirectory, ExecutablePath = fullPath, Version = version };
            }
            catch { return null; }
        }

        private sealed class PackageFile
        {
            public ZipArchiveEntry Entry;
            public string RelativePath;
            public long Size;
            public List<byte[]> Blocks;
        }

        private sealed class PreparedPackage
        {
            public string ExecutableRelativePath;
        }

        private static PreparedPackage ExtractAndValidate(string packagePath, CodexDownloadPlan plan, string staging, CancellationToken token)
        {
            using (var file = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Read, false))
            {
                if (file.Length != plan.Length) throw new InvalidDataException("MSIX 长度在签名校验后发生变化。 ");
                file.Position = 0;
                byte[] packageHash;
                using (var sha = SHA256.Create()) packageHash = sha.ComputeHash(file);
                var packageHashHex = BitConverter.ToString(packageHash).Replace("-", "").ToLowerInvariant();
                if (!String.Equals(packageHashHex, plan.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("MSIX 在签名校验后发生变化，已拒绝解压。 ");
                file.Position = 0;

                var entries = IndexPackageFiles(archive);

                var manifestEntry = FindEntry(entries, "AppxManifest.xml");
                var blockMapEntry = FindEntry(entries, "AppxBlockMap.xml");
                if (manifestEntry == null || blockMapEntry == null) throw new InvalidDataException("MSIX 缺少应用清单或区块清单。");
                var manifest = XDocument.Load(manifestEntry.Open());
                ValidateIdentity(manifest, plan);
                var application = manifest.Descendants().FirstOrDefault(delegate(XElement element)
                {
                    return element.Name.LocalName == "Application" && (string)element.Attribute("Id") == "App";
                });
                if (application == null) throw new InvalidDataException("MSIX 清单未声明 Codex 主应用。");
                var executableRelativePath = DesktopEntryPoint((string)application.Attribute("Executable"));

                var blockMap = XDocument.Load(blockMapEntry.Open());
                if (blockMap.Root == null || blockMap.Root.Name.LocalName != "BlockMap" ||
                    (string)blockMap.Root.Attribute("HashMethod") != "http://www.w3.org/2001/04/xmlenc#sha256")
                    throw new InvalidDataException("MSIX 区块清单格式无效。");
                var files = ReadBlockMap(blockMap, entries);
                var executable = files.FirstOrDefault(delegate(PackageFile item)
                {
                    return String.Equals(item.RelativePath, executableRelativePath, StringComparison.OrdinalIgnoreCase);
                });
                if (executable == null) throw new InvalidDataException("Codex 主程序未包含在已校验的区块清单中。");
                RequirePackageResource(files, "app/resources/app.asar");
                RequirePackageResource(files, "app/resources/codex.exe", "app/resources/bin/codex.exe");
                var totalSize = files.Where(delegate(PackageFile item) { return item.RelativePath.StartsWith("app/", StringComparison.OrdinalIgnoreCase); })
                    .Sum(delegate(PackageFile item) { return item.Size; });
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Path.GetDirectoryName(staging))));
                if (drive.AvailableFreeSpace < totalSize) throw new IOException("目标磁盘可用空间不足，便携安装未开始。");

                Directory.CreateDirectory(staging);
                foreach (var item in files)
                {
                    token.ThrowIfCancellationRequested();
                    if (!item.RelativePath.StartsWith("app/", StringComparison.OrdinalIgnoreCase)) continue;
                    var destination = Path.GetFullPath(Path.Combine(staging, item.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
                    var stagePrefix = Path.GetFullPath(staging).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (!destination.StartsWith(stagePrefix, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("MSIX 文件路径逃逸临时安装目录。");
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    using (var source = item.Entry.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        CopyAndVerifyBlocks(source, output, item, token);
                }

                var metadata = new XElement("CodexPortable",
                    new XAttribute("version", plan.PackageVersion),
                    new XAttribute("executable", executableRelativePath));
                metadata.Save(Path.Combine(staging, MetadataFileName));
                return new PreparedPackage { ExecutableRelativePath = executableRelativePath };
            }
        }

        private static Dictionary<string, ZipArchiveEntry> IndexPackageFiles(ZipArchive archive)
        {
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith("/", StringComparison.Ordinal) && entry.Length == 0) continue;
                // ZIP part names are URI-escaped. BlockMap normally names the actual Windows files.
                var path = NormalizeRelativePath(entry.FullName, true);
                if (!destinations.Add(path)) throw new InvalidDataException("MSIX 存在重复 ZIP 路径：" + entry.FullName);
                entries.Add(path, entry);
            }
            return entries;
        }

        private static List<PackageFile> ReadBlockMap(XDocument document, IDictionary<string, ZipArchiveEntry> entries)
        {
            var result = new List<PackageFile>();
            var archiveNames = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (var element in document.Descendants().Where(delegate(XElement node) { return node.Name.LocalName == "File"; }))
            {
                if (result.Count >= 100000) throw new InvalidDataException("MSIX 文件数超出安全限制。");
                var rawName = (string)element.Attribute("Name");
                long size;
                if (String.IsNullOrWhiteSpace(rawName) || !Int64.TryParse((string)element.Attribute("Size"), out size) || size < 0)
                    throw new InvalidDataException("MSIX 区块清单含有无效文件记录。");
                var relative = NormalizeRelativePath(rawName, false);
                ZipArchiveEntry entry;
                // Some packages also escape the BlockMap name. Prefer a literal match to avoid double decoding.
                if (!entries.TryGetValue(relative, out entry) && rawName.Contains("%"))
                {
                    relative = NormalizeRelativePath(rawName, true);
                    entries.TryGetValue(relative, out entry);
                }
                if (entry == null || entry.Length != size)
                    throw new InvalidDataException("MSIX 区块清单与压缩包文件不匹配：" + rawName);
                if (!archiveNames.Add(relative)) throw new InvalidDataException("MSIX 区块清单含有重复文件路径。");
                var fileType = (entry.ExternalAttributes >> 16) & 0xF000;
                if (fileType != 0 && fileType != 0x8000) throw new InvalidDataException("拒绝提取 MSIX 中的链接或特殊文件。");
                var blocks = new List<byte[]>();
                foreach (var block in element.Elements().Where(delegate(XElement node) { return node.Name.LocalName == "Block"; }))
                {
                    byte[] hash;
                    var storedBlockSize = (string)block.Attribute("Size");
                    if (storedBlockSize != null)
                    {
                        int compressedBlockSize;
                        if (!Int32.TryParse(storedBlockSize, out compressedBlockSize) || compressedBlockSize <= 0)
                            throw new InvalidDataException("MSIX 压缩区块长度无效。");
                    }
                    try { hash = Convert.FromBase64String((string)block.Attribute("Hash")); }
                    catch (Exception ex) { throw new InvalidDataException("MSIX 区块哈希格式无效。", ex); }
                    if (hash.Length != 32) throw new InvalidDataException("MSIX 区块哈希长度无效。");
                    blocks.Add(hash);
                }
                if (size > 0 && blocks.Count == 0) throw new InvalidDataException("MSIX 文件缺少区块哈希。");
                var expectedBlocks = size == 0 ? 0 : checked((int)((size + 65535L) / 65536L));
                if (blocks.Count != expectedBlocks) throw new InvalidDataException("MSIX 区块数量与文件长度不匹配。");
                total = checked(total + size);
                if (total > 16L * 1024 * 1024 * 1024) throw new InvalidDataException("MSIX 解压体积超出安全限制。");
                result.Add(new PackageFile { Entry = entry, RelativePath = relative, Size = size, Blocks = blocks });
            }
            foreach (var path in entries.Keys)
            {
                if (path.StartsWith("app/", StringComparison.OrdinalIgnoreCase) && !archiveNames.Contains(path))
                    throw new InvalidDataException("MSIX 包含未由区块清单覆盖的应用文件：" + path);
            }
            return result;
        }

        private static void CopyAndVerifyBlocks(Stream input, Stream output, PackageFile file, CancellationToken token)
        {
            var buffer = new byte[65536];
            using (var sha = SHA256.Create())
            {
                long written = 0;
                foreach (var block in file.Blocks)
                {
                    token.ThrowIfCancellationRequested();
                    var uncompressedBlockLength = (int)Math.Min(65536L, file.Size - written);
                    var remaining = uncompressedBlockLength;
                    var offset = 0;
                    while (remaining > 0)
                    {
                        var read = input.Read(buffer, offset, remaining);
                        if (read <= 0) throw new InvalidDataException("MSIX 文件意外结束：" + file.RelativePath);
                        offset += read;
                        remaining -= read;
                    }
                    var actualHash = sha.ComputeHash(buffer, 0, uncompressedBlockLength);
                    if (!FixedTimeEquals(actualHash, block)) throw new InvalidDataException("MSIX 文件区块哈希不匹配：" + file.RelativePath);
                    output.Write(buffer, 0, uncompressedBlockLength);
                    written += uncompressedBlockLength;
                }
                if (written != file.Size || input.ReadByte() != -1) throw new InvalidDataException("MSIX 实际解压长度与区块清单不一致：" + file.RelativePath);
            }
        }

        private static void ValidateIdentity(XDocument manifest, CodexDownloadPlan plan)
        {
            var identity = manifest.Descendants().FirstOrDefault(delegate(XElement element) { return element.Name.LocalName == "Identity"; });
            if (identity == null || (string)identity.Attribute("Name") != "OpenAI.Codex" ||
                (string)identity.Attribute("Publisher") != CodexDownloads.WindowsPublisher ||
                (string)identity.Attribute("Version") != plan.PackageVersion ||
                !String.Equals((string)identity.Attribute("ProcessorArchitecture"), plan.Architecture, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("MSIX 清单身份、发布者、版本或架构与下载计划不一致。");
        }

        private static void RequirePackageResource(IEnumerable<PackageFile> files, params string[] paths)
        {
            foreach (var path in paths)
                if (files.Any(delegate(PackageFile item) { return String.Equals(item.RelativePath, path, StringComparison.OrdinalIgnoreCase); })) return;
            throw new InvalidDataException("Codex MSIX 缺少必要运行文件：" + String.Join(" 或 ", paths));
        }

        private static ZipArchiveEntry FindEntry(IDictionary<string, ZipArchiveEntry> entries, string name)
        {
            ZipArchiveEntry entry;
            return entries.TryGetValue(name, out entry) ? entry : null;
        }

        private static string DesktopEntryPoint(string path)
        {
            var relative = NormalizeRelativePath(path, false);
            if (!relative.Equals("app/Codex.exe", StringComparison.OrdinalIgnoreCase) &&
                !relative.Equals("app/ChatGPT.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("无法识别 Codex 桌面主程序，已停止便携安装。");
            return relative;
        }

        private static string NormalizeRelativePath(string path, bool decodeZipSegments)
        {
            if (String.IsNullOrWhiteSpace(path) || path.StartsWith("/", StringComparison.Ordinal) || path.StartsWith("\\", StringComparison.Ordinal) ||
                (path.Length > 1 && Char.IsLetter(path[0]) && path[1] == ':'))
                throw new InvalidDataException("MSIX 含有绝对或空文件路径。");
            var segments = path.Replace('\\', '/').Split('/');
            if (segments.Length == 0) throw new InvalidDataException("MSIX 文件路径为空。");
            var output = new List<string>();
            foreach (var raw in segments)
            {
                if (raw.Length == 0) throw new InvalidDataException("MSIX 文件路径含有空分段。");
                string segment;
                try { segment = decodeZipSegments ? Uri.UnescapeDataString(raw) : raw; }
                catch (Exception ex) { throw new InvalidDataException("MSIX 文件路径编码无效。", ex); }
                if (segment == "." || segment == ".." || segment.EndsWith(".", StringComparison.Ordinal) || segment.EndsWith(" ", StringComparison.Ordinal) ||
                    segment.IndexOfAny(new[] { '/', '\\', ':', '<', '>', '"', '|', '?', '*' }) >= 0 ||
                    segment.Any(delegate(char c) { return c < 32; }))
                    throw new InvalidDataException("拒绝不安全的 MSIX 文件路径分段。");
                var deviceStem = segment.Split('.')[0].TrimEnd(' ', '.');
                if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
                    .Contains(deviceStem, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("拒绝 Windows 保留设备名。");
                output.Add(segment);
            }
            return String.Join("/", output);
        }

        private static void ValidatePlan(CodexDownloadPlan plan)
        {
            Version version;
            if (plan == null || plan.Platform != "windows" || plan.PackageFamilyName != "OpenAI.Codex_2p2nqsd0c76g0" ||
                (plan.Architecture != "x64" && plan.Architecture != "arm64") || !IsPackageVersion(plan.PackageVersion, out version) ||
                plan.Length <= 0 || plan.Length > 4L * 1024 * 1024 * 1024 ||
                !System.Text.RegularExpressions.Regex.IsMatch(plan.Sha256 ?? String.Empty, "^[0-9a-fA-F]{64}$"))
                throw new InvalidDataException("便携安装计划不是有效的 Codex Windows 包。");
        }

        private static bool IsPackageVersion(string value, out Version version)
        {
            version = null;
            if (String.IsNullOrWhiteSpace(value) || !System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d+(\.\d+){0,3}$")) return false;
            var count = value.Count(delegate(char c) { return c == '.'; }) + 1;
            return Version.TryParse(value + String.Concat(Enumerable.Repeat(".0", 4 - count)), out version);
        }

        private static bool FixedTimeEquals(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            var difference = 0;
            for (var index = 0; index < left.Length; index++) difference |= left[index] ^ right[index];
            return difference == 0;
        }

        private static void RejectReparsePoint(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("拒绝在符号链接或重解析点中部署 Codex。");
        }
    }
}
