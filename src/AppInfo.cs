using System.Diagnostics;

namespace CodexZhLauncher
{
    internal static class AppInfo
    {
        public const string Version = "0.9.1";
        public const string RepositoryUrl = "https://github.com/shibaweidu/codex-desktop-zh";
        public const string FeedbackUrl = RepositoryUrl + "/issues/new/choose";
        public const string LatestReleaseUrl = RepositoryUrl + "/releases/latest";
        public const string SponsorName = "GPTZR API";
        public const string SponsorUrl = "https://gpt.zhangrui.xyz";
        public const string SponsorDescription = "一站式顶级大模型调用平台";

        public static void OpenUrl(string url)
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
    }
}
