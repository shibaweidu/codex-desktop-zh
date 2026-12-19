using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Threading;

namespace CodexZhLauncher
{
    internal static class PortableTests
    {
        private static int count;
        private static void Check(bool condition, string name)
        {
            if (!condition) throw new Exception(name);
            count++;
            Console.WriteLine("PASS portable_" + name);
        }

        private static void Reject(Action action, string name)
        {
            try { action(); }
            catch (InvalidDataException) { Check(true, name); return; }
            throw new Exception("Expected safe rejection: " + name);
        }

        public static void Run()
        {
            var root = Path.Combine(Path.GetTempPath(), "czh-portable-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var package = Path.Combine(root, "fixture.msix");
                CreatePackage(package, false, false, "26.1111.9664.0", System.Reflection.Assembly.GetExecutingAssembly().Location);
                var target = Path.Combine(root, "Codex");
                var installed = CodexPortableManager.Install(package, Plan("26.1111.9664.0", package), target, CancellationToken.None);
                Check(File.Exists(Path.Combine(target, "app", "ChatGPT.exe")), "extracts_manifest_entry_point");
                Check(File.Exists(Path.Combine(target, "app", "resources", "plugins", "@oai", "plugin.js")), "decodes_msix_percent_paths_once");
                Check(File.ReadAllBytes(Path.Combine(target, @"app\resources\node_modules\@worklouder\device-kit-oai\node_modules\@serialport\bindings.node"))
                    .SequenceEqual(new byte[] { 13, 14 }), "matches_encoded_zip_paths_to_plain_blockmap_names");
                Check(installed.ExecutablePath == Path.Combine(target, "app", "ChatGPT.exe"), "uses_manifest_application_id_entry_point");
                Check(CodexPortableManager.GetInstalledVersion(target) == "26.1111.9664.0", "records_package_version");
                var unpacked = Path.Combine(root, "UnpackedCodex");
                Directory.CreateDirectory(Path.Combine(unpacked, "app"));
                var desktop = Path.Combine(unpacked, "app", "ChatGPT.exe");
                File.Copy(installed.ExecutablePath, desktop);
                File.WriteAllText(Path.Combine(unpacked, "AppxManifest.xml"),
                    "<Package><Identity Name=\"OpenAI.Codex\" Version=\"26.1111.9666.0\" /></Package>");
                var found = CodexDiscovery.CommonPortableInstalls(new[] { unpacked, target }).ToArray();
                Check(found.Length == 2 && found[0].ExecutablePath == desktop && found[0].Version == "26.1111.9666.0",
                    "detects_unpacked_desktop_by_manifest");
                Check(CodexDownloads.NewestInstalled(found) == found[0], "newest_unpacked_copy_prevents_download");
                VerifyPortableLaunch(target, root);
                var shortcut = Path.Combine(root, "Codex 汉化增强工具.lnk");
                var toolExecutable = System.Reflection.Assembly.GetExecutingAssembly().Location;
                CodexPortableShortcut.CreateManagedPortable(toolExecutable, shortcut, "临时便携启动测试",
                    delegate { return new CodexInstall { ExecutablePath = toolExecutable }; });
                Check(File.Exists(shortcut), "creates_shortcut_in_test_directory");
                Check(String.Equals(CodexPortableShortcut.ReadTarget(shortcut), toolExecutable, StringComparison.OrdinalIgnoreCase), "shortcut_targets_launcher_not_store_package");
                Check(CodexPortableShortcut.ReadArguments(shortcut) == "--launch-managed-zh", "shortcut_forces_managed_portable_install");
                try
                {
                    CodexPortableShortcut.CreateManagedPortable(toolExecutable, Path.Combine(root, "missing.lnk"), "未安装测试", delegate { return null; });
                    throw new Exception("An absent managed install must not produce a misleading shortcut.");
                }
                catch (InvalidOperationException) { Check(true, "does_not_create_shortcut_without_managed_install"); }

                var tamperedPackage = Path.Combine(root, "tampered.msix");
                File.Copy(package, tamperedPackage);
                var tamperedPlan = Plan("26.1111.9664.0", tamperedPackage);
                using (var tamper = new FileStream(tamperedPackage, FileMode.Open, FileAccess.Write, FileShare.None))
                    tamper.WriteByte(0x51);
                Reject(delegate { CodexPortableManager.Install(tamperedPackage, tamperedPlan, target, CancellationToken.None); }, "rejects_package_changed_after_signature_check");
                Check(CodexPortableManager.GetInstalledVersion(target) == "26.1111.9664.0", "tampered_package_keeps_previous_install");

                var maliciousPackage = Path.Combine(root, "malicious.msix");
                CreatePackage(maliciousPackage, true, false, "26.1111.9665.0");
                Reject(delegate { CodexPortableManager.Install(maliciousPackage, Plan("26.1111.9665.0", maliciousPackage), target, CancellationToken.None); }, "rejects_zip_path_traversal");
                Check(File.Exists(Path.Combine(target, "app", "ChatGPT.exe")), "traversal_keeps_previous_install");
                Check(!File.Exists(Path.Combine(root, "escaped.txt")), "traversal_writes_nothing_outside_staging");

                var duplicate = Path.Combine(root, "duplicate.msix");
                CreatePackage(duplicate, false, false, "26.1111.9665.0");
                using (var stream = File.Open(duplicate, FileMode.Open, FileAccess.ReadWrite))
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Update))
                    archive.CreateEntry("app/resources/plugins/@OAI/plugin.js");
                Reject(delegate { CodexPortableManager.Install(duplicate, Plan("26.1111.9665.0", duplicate), target, CancellationToken.None); },
                    "rejects_unlisted_zip_alias_after_decoding_and_case_folding");

                var badSizePackage = Path.Combine(root, "bad-size.msix");
                CreatePackage(badSizePackage, false, true, "26.1111.9665.0");
                Reject(delegate { CodexPortableManager.Install(badSizePackage, Plan("26.1111.9665.0", badSizePackage), target, CancellationToken.None); }, "rejects_blockmap_size_mismatch");

                var replacement = Path.Combine(root, "replacement.msix");
                CreatePackage(replacement, false, false, "26.1111.9665.0", null, true, false);
                var compressedInstall = Path.Combine(root, "CompressedCodex");
                var compressed = CodexPortableManager.Install(replacement, Plan("26.1111.9665.0", replacement), compressedInstall, CancellationToken.None);
                Check(File.Exists(compressed.ExecutablePath), "extracts_deflate_package_using_uncompressed_hash_blocks");

                var stored = Path.Combine(root, "stored.msix");
                CreatePackage(stored, false, false, "26.1111.9665.0", null, false, true);
                var storedInstall = Path.Combine(root, "StoredCodex");
                var storedResult = CodexPortableManager.Install(stored, Plan("26.1111.9665.0", stored), storedInstall, CancellationToken.None);
                Check(File.Exists(storedResult.ExecutablePath), "accepts_uncompressed_blocks_without_size_attribute");

                var badBlockHash = Path.Combine(root, "bad-block-hash.msix");
                CreatePackage(badBlockHash, false, false, "26.1111.9665.0", null, true, false, true);
                Reject(delegate { CodexPortableManager.Install(badBlockHash, Plan("26.1111.9665.0", badBlockHash), target, CancellationToken.None); }, "rejects_uncompressed_block_hash_mismatch");
                Check(CodexPortableManager.GetInstalledVersion(target) == "26.1111.9664.0", "bad_block_hash_keeps_previous_install");

                var unrelated = Path.Combine(root, "Unrelated");
                Directory.CreateDirectory(unrelated);
                File.WriteAllText(Path.Combine(unrelated, "keep.txt"), "user data");
                Reject(delegate { CodexPortableManager.Install(replacement, Plan("26.1111.9665.0", replacement), unrelated, CancellationToken.None); }, "refuses_to_replace_unmanaged_directory");
                Check(File.ReadAllText(Path.Combine(unrelated, "keep.txt")) == "user data", "unmanaged_directory_remains_untouched");

                var downgrade = Path.Combine(root, "downgrade.msix");
                CreatePackage(downgrade, false, false, "26.1111.9663.0");
                Reject(delegate { CodexPortableManager.Install(downgrade, Plan("26.1111.9663.0", downgrade), target, CancellationToken.None); }, "rejects_downgrade");
                Check(CodexPortableManager.GetInstalledVersion(target) == "26.1111.9664.0", "downgrade_keeps_current_version");

                var failedCommit = false;
                try
                {
                    CodexPortableManager.Install(replacement, Plan("26.1111.9665.0", replacement), target, CancellationToken.None,
                        delegate(string source, string destination)
                        {
                            if (!failedCommit && destination == target && source.IndexOf(".stage-", StringComparison.Ordinal) >= 0)
                            {
                                failedCommit = true;
                                throw new IOException("simulated directory move failure");
                            }
                            Directory.Move(source, destination);
                        });
                    throw new Exception("Expected injected replacement failure.");
                }
                catch (IOException)
                {
                    Check(File.Exists(Path.Combine(target, "app", "ChatGPT.exe")), "restores_old_install_after_commit_failure");
                    Check(CodexPortableManager.GetInstalledVersion(target) == "26.1111.9664.0", "restores_previous_version_marker");
                }
                Check(failedCommit, "injected_commit_failure_reached");
                CodexPortableManager.Install(replacement, Plan("26.1111.9665.0", replacement), target, CancellationToken.None);
                Check(CodexPortableManager.GetInstalledVersion(target) == "26.1111.9665.0" &&
                    File.ReadAllBytes(installed.ExecutablePath).SequenceEqual(new byte[] { 1, 2, 3 }), "upgrade_replaces_files_and_version");
                Check(Directory.GetDirectories(root, "Codex.stage-*").Length == 0 &&
                    Directory.GetDirectories(root, "Codex.backup-*").Length == 0, "upgrade_cleans_staging_and_backup");

                var marker = Path.Combine(target, ".codex-zh-portable.xml");
                File.WriteAllText(marker, File.ReadAllText(marker).Replace("app/ChatGPT.exe", "app/resources/codex.exe"));
                Check(CodexDiscovery.GetManagedPortableInstall(target) == null, "rejects_cli_as_desktop_entry_point");
                Reject(delegate { CodexPortableManager.Install(replacement, Plan("26.1111.9665.0", replacement), target, CancellationToken.None); },
                    "refuses_to_replace_copy_with_invalid_marker");

                var check = new DownloadPageCheck();
                Check(!check.TryStart(true, true, true), "defers_first_check_while_detecting");
                Check(!check.TryStart(true, false, false), "no_automatic_check_after_leaving_downloads");
                Check(check.TryStart(true, false, true), "starts_deferred_check_when_idle_on_downloads");
                Check(!check.TryStart(true, false, true), "no_duplicate_automatic_download");
                Check(check.TryStart(false, false, true), "allows_manual_recheck");
                var manual = new DownloadPageCheck();
                Check(manual.TryStart(false, false, true) && !manual.TryStart(true, false, true),
                    "manual_check_supersedes_queued_automatic_check");
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            Console.WriteLine("portable_tests=" + count + " passed");
        }

        private static CodexDownloadPlan Plan(string version, string packagePath)
        {
            byte[] hash;
            using (var input = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = SHA256.Create()) hash = sha.ComputeHash(input);
            return new CodexDownloadPlan { Platform = "windows", Architecture = "x64", PackageVersion = version,
                PackageFamilyName = "OpenAI.Codex_2p2nqsd0c76g0", Length = new FileInfo(packagePath).Length,
                Sha256 = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant() };
        }

        private static void VerifyPortableLaunch(string installDirectory, string tempRoot)
        {
            var executable = Path.Combine(installDirectory, "app", "ChatGPT.exe");
            var probe = Path.Combine(tempRoot, "launch-probe.txt");
            var oldCli = Environment.GetEnvironmentVariable("CODEX_CLI_PATH");
            var oldRegistered = Environment.GetEnvironmentVariable("CODEX_WINDOWS_REGISTERED_CORE");
            try
            {
                Environment.SetEnvironmentVariable("CODEX_CLI_PATH", "custom-test-cli");
                Environment.SetEnvironmentVariable("CODEX_WINDOWS_REGISTERED_CORE", "store-test-core");
                var install = CodexDiscovery.GetManagedPortableInstall(installDirectory);
                Check(install != null && install.Version == "26.1111.9664.0" && install.ExecutablePath == executable,
                    "launch_target_reports_msix_version_not_exe_version");
                Check(install.IsManagedPortable && CodexInstallPolicy.UpdateRoute(install)==CodexUpdateRoute.ExternalPortable,
                    "detected_legacy_install_keeps_localization_only");
                var pid = AppActivation.Launch(install, "--portable-launch-probe \"" + probe + "\"");
                WaitForProbe(pid, probe);
                var values = File.ReadAllLines(probe);
                Check(values[0].Equals(install.InstallLocation, StringComparison.OrdinalIgnoreCase), "starts_from_portable_app_directory");
                Check(values[1] == "custom-test-cli", "preserves_explicit_cli_override");
                Check(values[2] == "", "clears_store_registered_core_for_portable_child_only");

                Environment.SetEnvironmentVariable("CODEX_CLI_PATH", null);
                File.Delete(probe);
                pid = AppActivation.Launch(install, "--portable-launch-probe \"" + probe + "\"");
                WaitForProbe(pid, probe);
                values = File.ReadAllLines(probe);
                Check(values[1] == Path.Combine(install.InstallLocation, "resources", "codex.exe"), "selects_bundled_portable_codex_cli");
                pid = AppActivation.Launch(install, "--portable-lifetime-probe 1800");
                var session = AppActivation.ConfirmStartedAsync(install,pid).GetAwaiter().GetResult();
                Check(session.Id==(int)pid,"confirms_actual_temporary_running_process");
                using(var child=System.Diagnostics.Process.GetProcessById((int)pid))
                    if(!child.WaitForExit(5000))throw new Exception("Temporary startup probe did not exit.");
                try
                {
                    AppActivation.VerifySession(session,CodexProcessManager.Scan(install));
                    throw new Exception("Exited test process accepted as running.");
                }
                catch(InvalidOperationException) {Check(true,"actual_early_exit_is_not_reported_as_success");}
                pid=AppActivation.Launch(install,"--portable-lifetime-probe 0");
                try
                {
                    AppActivation.ConfirmStartedAsync(install,pid).GetAwaiter().GetResult();
                    throw new Exception("Immediately exited process accepted as started.");
                }
                catch(InvalidOperationException) {Check(true,"immediate_exit_fails_before_localization");}
            }
            finally
            {
                Environment.SetEnvironmentVariable("CODEX_CLI_PATH", oldCli);
                Environment.SetEnvironmentVariable("CODEX_WINDOWS_REGISTERED_CORE", oldRegistered);
            }
        }

        private static void WaitForProbe(uint processId, string outputFile)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(outputFile)) return;
                try { using (var process = System.Diagnostics.Process.GetProcessById((int)processId)) { if (process.HasExited) break; } }
                catch (ArgumentException) { break; }
                System.Threading.Thread.Sleep(50);
            }
            if (!File.Exists(outputFile)) throw new Exception("Temporary portable startup probe did not run.");
        }

        private static void CreatePackage(string file, bool traversal, bool wrongSize, string version = "26.1111.9664.0", string executableFixture = null,
            bool compressedBlockSizes = false, bool omitBlockSizes = false, bool wrongBlockHash = false)
        {
            var manifest = Encoding.UTF8.GetBytes(
                "<Package><Identity Name=\"OpenAI.Codex\" Publisher=\"CN=50BDFD77-8903-4850-9FFE-6E8522F64D5B\" Version=\"" + version + "\" ProcessorArchitecture=\"x64\" /><Applications><Application Id=\"App\" Executable=\"app/ChatGPT.exe\" /></Applications></Package>");
            var largeAsar = new byte[150000];
            for (var index = 0; index < largeAsar.Length; index++) largeAsar[index] = (byte)((index * 31 + index / 17) % 251);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                { "app/ChatGPT.exe", String.IsNullOrWhiteSpace(executableFixture) ? new byte[] { 1, 2, 3 } : File.ReadAllBytes(executableFixture) },
                { "app/resources/app.asar", largeAsar },
                { "app/resources/codex.exe", new byte[] { 8, 9 } },
                { "app/resources/plugins/%40oai/plugin.js", new byte[] { 10, 11, 12 } },
                { "app/resources/node_modules/%40worklouder/device-kit-oai/node_modules/%40serialport/bindings.node", new byte[] { 13, 14 } },
                { "AppxManifest.xml", manifest }
            };
            if (traversal) files.Add("app/%2e%2e/%2e%2e/escaped.txt", new byte[] { 99 });

            using (var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(output, ZipArchiveMode.Create))
            {
                foreach (var item in files)
                {
                    var entry = archive.CreateEntry(item.Key, omitBlockSizes ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    using (var stream = entry.Open()) stream.Write(item.Value, 0, item.Value.Length);
                }
                var blockMap = new StringBuilder("<BlockMap HashMethod=\"http://www.w3.org/2001/04/xmlenc#sha256\">");
                foreach (var item in files)
                {
                    var zipName = item.Key.Replace("/", "\\");
                    if (item.Key.EndsWith("/bindings.node", StringComparison.Ordinal)) zipName = zipName.Replace("%40", "@");
                    var size = item.Value.Length + (wrongSize && zipName == @"app\ChatGPT.exe" ? 1 : 0);
                    blockMap.Append("<File Name=\"").Append(zipName).Append("\" Size=\"").Append(size)
                        .Append("\">");
                    for (var offset = 0; offset < item.Value.Length; offset += 65536)
                    {
                        var blockLength = Math.Min(65536, item.Value.Length - offset);
                        var block = new byte[blockLength];
                        Buffer.BlockCopy(item.Value, offset, block, 0, blockLength);
                        byte[] hash;
                        using (var sha = SHA256.Create()) hash = sha.ComputeHash(block);
                        if (wrongBlockHash && item.Key == "app/resources/app.asar" && offset == 0) hash[0] ^= 0xFF;
                        blockMap.Append("<Block Hash=\"").Append(Convert.ToBase64String(hash)).Append("\"");
                        if (!omitBlockSizes)
                            blockMap.Append(" Size=\"").Append(compressedBlockSizes ? 1 : blockLength).Append("\"");
                        blockMap.Append(" />");
                    }
                    blockMap.Append("</File>");
                }
                blockMap.Append("</BlockMap>");
                var blockMapEntry = archive.CreateEntry("AppxBlockMap.xml", CompressionLevel.Optimal);
                using (var writer = new StreamWriter(blockMapEntry.Open(), new UTF8Encoding(false))) writer.Write(blockMap.ToString());
            }
        }
    }
}
