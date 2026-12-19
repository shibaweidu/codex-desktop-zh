using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CodexZhLauncher
{
    internal enum CodexUpdateRoute { Store, ExternalPortable }

    internal static class CodexInstallPolicy
    {
        public static async Task<bool> ConfirmCloseForUpdateAsync(CodexInstall expected, string targetVersion,
            Func<Task<CodexInstall>> detect, Func<CodexInstall,CodexProcessScan> scan,
            Func<CodexInstall,bool> confirm, Func<CodexInstall,Task<CodexShutdownReport>> shutdown,
            Func<Task> releaseDelay)
        {
            var current = await detect();
            ValidateCloseTarget(expected,current);
            if(!CodexDownloads.NeedsUpdate(current.Version,targetVersion)) return true;
            var processes = scan(current);
            RejectUnverified(processes,current,targetVersion);
            if(processes.Verified.Count == 0) return true;
            if(!confirm(current)) return false;

            // Consent applies only to the displayed installation, never to a newly
            // selected path or a replacement installed while the dialog was open.
            current = await detect();
            ValidateCloseTarget(expected,current);
            if(!CodexDownloads.NeedsUpdate(current.Version,targetVersion)) return true;
            processes = scan(current);
            RejectUnverified(processes,current,targetVersion);
            if(processes.Verified.Count > 0)
            {
                var result = await shutdown(current);
                if(!result.Success) throw new InvalidOperationException("无法关闭全部目标 Codex 进程，已停止安装。安装包保留，可稍后重试。");
            }
            await releaseDelay();
            current = await detect();
            ValidateCloseTarget(expected,current);
            if(scan(current).TotalPotentialCount > 0)
                throw new CodexInstallPendingException(current,targetVersion,"目标 Codex 又已启动或仍有进程，已停止安装。请重新确认后再试。");
            return true;
        }

        private static void ValidateCloseTarget(CodexInstall expected, CodexInstall current)
        {
            if(expected == null || current == null || !SameInstall(expected,current) ||
                !CanUpdateSystem(expected,current))
                throw new InvalidOperationException("更新目标已改变或不属于可管理的安装，未关闭任何新目标。请重新检查更新。");
        }

        private static void RejectUnverified(CodexProcessScan scan, CodexInstall current, string version)
        {
            if(scan.UnverifiedCandidateIds.Count > 0)
                throw new CodexInstallPendingException(current,version,"有进程路径无法验证，已拒绝自动关闭。请手动退出后重试。");
        }

        public static bool SameInstall(CodexInstall left, CodexInstall right)
        {
            if (Object.ReferenceEquals(left, right)) return true;
            if (left == null || right == null) return left == right;
            return !String.IsNullOrWhiteSpace(left.ExecutablePath) &&
                String.Equals(left.ExecutablePath, right.ExecutablePath, StringComparison.OrdinalIgnoreCase);
        }

        public static CodexInstall Select(IEnumerable<CodexInstall> candidates, CodexInstall preferred,
            Func<CodexInstall, CodexProcessScan> scan)
        {
            var installs = candidates.Where(x => x != null).ToList();
            var running = installs.Where(x => scan(x).Verified.Any(p => p.HasMainWindow ||
                String.Equals(p.ExecutablePath, x.ExecutablePath, StringComparison.OrdinalIgnoreCase))).ToList();
            return running.FirstOrDefault(x => SameInstall(x, preferred)) ?? running.FirstOrDefault() ??
                installs.FirstOrDefault(x => SameInstall(x, preferred)) ?? installs.FirstOrDefault();
        }

        public static CodexUpdateRoute UpdateRoute(CodexInstall install)
        {
            if (install == null || install.IsStorePackage) return CodexUpdateRoute.Store;
            return CodexUpdateRoute.ExternalPortable;
        }

        public static CodexInstall SelectUpdateTarget(IEnumerable<CodexInstall> candidates, CodexInstall preferred,
            Func<CodexInstall, CodexProcessScan> scan)
        {
            return candidates.FirstOrDefault(x => x != null && x.IsStorePackage &&
                x.AppUserModelId.StartsWith("OpenAI.Codex_2p2nqsd0c76g0!",StringComparison.Ordinal));
        }

        public static bool CanDeployPortable(CodexInstall expected, CodexInstall current)
        {
            // Legacy installations may still be localized, but can no longer be deployed.
            return false;
        }

        public static bool CanUpdateSystem(CodexInstall expected, CodexInstall current)
        {
            const string family = "OpenAI.Codex_2p2nqsd0c76g0!";
            return expected != null && current != null && expected.IsStorePackage && current.IsStorePackage &&
                expected.AppUserModelId.StartsWith(family, StringComparison.Ordinal) &&
                current.AppUserModelId.StartsWith(family, StringComparison.Ordinal);
        }

        public static string LaunchConflict(CodexInstall target, IEnumerable<CodexInstall> candidates,
            Func<CodexInstall, CodexProcessScan> scan)
        {
            foreach (var install in candidates.Where(x => x != null && !SameInstall(x, target)))
            {
                var processes = scan(install);
                if (processes.Verified.Count > 0)
                    return "另一份 Codex 正在运行：" + install.DisplayName + " " + install.Version +
                        "。请保存工作并完全退出该版本后重试。无需卸载或重新下载。";
                if (processes.UnverifiedCandidateIds.Count > 0)
                    return "有 Codex 候选进程的路径无法确认。已停止启动和自动关闭，请确认退出后重试。";
            }
            return null;
        }
    }
}
