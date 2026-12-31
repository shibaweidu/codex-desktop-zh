using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Microsoft.Win32;

namespace CodexZhLauncher
{
    internal sealed partial class MainWindow
    {
        private readonly WorkspaceSettings preferences = WorkspaceSettings.Load();
        private readonly Dictionary<string, UIElement> pages = new Dictionary<string, UIElement>();
        private readonly Dictionary<string, Button> navigation = new Dictionary<string, Button>();
        private readonly List<Tuple<string,string,Brush>> workspaceLogs = new List<Tuple<string,string,Brush>>();
        private ContentControl pageHost;
        private TextBlock breadcrumb, footerStatus, installInfo, recentLog, downloadStatus, themeStatus, themePreview;
        private TextBox logSearch;
        private ComboBox logFilter, themeTarget, themeChoice;
        private List<CodexInstall> knownInstalls = new List<CodexInstall>();
        private Slider fontSlider;
        private StackPanel workspaceActions, downloadOptions;
        private FrameworkElement launchOptions, themeOptions;
        private Button cancelDownload, openDownload, updateCodexButton, storeUpdateButton;
        private CancellationTokenSource downloadCancellation;
        private string downloadedFile;
        private CodexDownloadPlan downloadedPlan;
        private CodexInstall downloadedTarget;
        private bool codexInstallRequired;
        private bool closeAfterDownload;
        private readonly DownloadPageCheck downloadCheck = new DownloadPageCheck();
        private string activePage = "概览";

        private UIElement BuildWorkspace()
        {
            Resources["WorkspaceAccent"] = Brush(ThemePreset.Find(preferences.ToolTheme).Accent);
            var root = new Grid();
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(222) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var side = new Grid { Margin = new Thickness(17,24,17,17) };
            side.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            side.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            side.RowDefinitions.Add(new RowDefinition { Height=new GridLength(1,GridUnitType.Star) });
            side.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            var brand = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(7,0,0,28) };
            logoImage = new Image { Width=46, Height=46, Margin=new Thickness(0,0,12,0) };
            brand.Children.Add(logoImage);
            var brandText = new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            brandText.Children.Add(Label("Codex",22,true)); brandText.Children.Add(Label("汉化增强工具",11,false,true)); brand.Children.Add(brandText);
            side.Children.Add(brand);
            var nav = new StackPanel();
            var names = new[] { "概览", "下载 Codex", "界面汉化", "导入 Codex", "主题外观", "日志诊断" };
            for (var i=0;i<names.Length;i++)
            {
                var name = names[i];
                var button = ActionButton(name, delegate { ShowPage(name); });
                button.HorizontalContentAlignment=HorizontalAlignment.Left;
                button.Margin=new Thickness(0,0,0,8); button.Height=44;
                AutomationProperties.SetAutomationId(button, "nav-"+i);
                navigation[name]=button; nav.Children.Add(button);
            }
            Grid.SetRow(nav,1); side.Children.Add(nav);
            var bottom = new StackPanel();
            var sponsor = ActionButton(
                AppInfo.SponsorName + "  ↗\n" + AppInfo.SponsorDescription + "\n" + new Uri(AppInfo.SponsorUrl).Host,
                delegate { OpenExternal(AppInfo.SponsorUrl); });
            sponsor.Height=86; sponsor.Margin=new Thickness(0,0,0,18);
            sponsor.ToolTip = AppInfo.SponsorUrl;
            AutomationProperties.SetName(sponsor, AppInfo.SponsorName + "，" + AppInfo.SponsorDescription);
            bottom.Children.Add(sponsor);
            workspaceActions = new StackPanel();
            workspaceActions.Children.Add(ActionButton("设置与关于", delegate { new AboutWindow(this, preferences).ShowDialog(); }));
            bottom.Children.Add(workspaceActions);
            bottom.Children.Add(Label("本地运行     v"+AppInfo.Version,10,false,true));
            Grid.SetRow(bottom,3); side.Children.Add(bottom);
            var sideBorder = new Border { Child=side, Background=Material("#303039","#25252D"), BorderBrush=Brush("#393941"), BorderThickness=new Thickness(0,0,1,0) };
            root.Children.Add(sideBorder);
            var main = new Grid(); Grid.SetColumn(main,1); root.Children.Add(main);
            main.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height=new GridLength(1,GridUnitType.Star) });
            main.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            breadcrumb=Label("工作台 / 概览",11,false,true); breadcrumb.Margin=new Thickness(32,20,32,5); main.Children.Add(breadcrumb);
            pageHost=new ContentControl { HorizontalContentAlignment=HorizontalAlignment.Stretch };
            var scroll=new ScrollViewer { Content=pageHost, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled, Padding=new Thickness(32,12,32,24) };
            Grid.SetRow(scroll,1); main.Children.Add(scroll);
            var foot = new StackPanel();
            progress=new ProgressBar { Height=3, IsIndeterminate=true, Foreground=Restart, Opacity=0, BorderThickness=new Thickness(0), Background=LogColor }; foot.Children.Add(progress);
            footerStatus=Label("正在检测本机安装",11,false,true); footerStatus.Margin=new Thickness(25,10,20,10); foot.Children.Add(footerStatus);
            Grid.SetRow(foot,2); main.Children.Add(foot);
            pages["概览"]=BuildOverviewPage(); pages["下载 Codex"]=BuildDownloadsPage(); pages["界面汉化"]=BuildLocalizationPage();
            pages["导入 Codex"]=BuildCodexImportPage();
            pages["主题外观"]=BuildThemesPage(); pages["日志诊断"]=BuildDiagnosticsPage();
            ShowPage("概览"); return root;
        }

        private UIElement BuildOverviewPage()
        {
            var page=Page("一切就绪，开始创造。","中文启动与个性化，一处管理。");
            var hero=new StackPanel();
            var heading=Label("Codex Desktop",24,true); hero.Children.Add(heading);
            installInfo=Label("正在读取安装信息",12,false,true); installInfo.Margin=new Thickness(0,6,0,13); hero.Children.Add(installInfo);
            hero.Children.Add(BuildStatus()); hero.Children.Add(BuildAction());
            var options=new WrapPanel { Margin=new Thickness(0,12,0,0) };
            launchOptions=options;
            options.Children.Add(ActionButton("以英文启动", async delegate { await LaunchEnglishWorkspaceAsync(); }));
            options.Children.Add(ActionButton("重新检测", async delegate { await DetectInstallAsync(); })); hero.Children.Add(options);
            options.Children.Add(ActionButton("修复并验证（不重启）", async delegate { await VerifyRunningChineseAsync(); }));
            page.Children.Add(Card(hero));
            var quick = new UniformGridCompat();
            quick.Children.Add(ActionButton("下载与安装  →",delegate {ShowPage("下载 Codex");}));
            quick.Children.Add(ActionButton("换个外观  →",delegate {ShowPage("主题外观");})); page.Children.Add(quick);
            page.Children.Add(Label("最近操作",14,true)); recentLog=Label("等待操作记录",12,false,true); recentLog.LineHeight=25; page.Children.Add(Card(recentLog));
            return page;
        }
        private UIElement BuildLocalizationPage()
        {
            var page=Page("界面汉化","保留现有语言、原生菜单和安全关闭流程。");
            var stack=new StackPanel();
            foreach(var text in new[]{"1   确认安装与进程路径", "2   设置简体中文并加载官方资源", "3   验证页面实际语言", "4   检查原生菜单与未覆盖标签"})
            { var item=Label(text,14); item.Margin=new Thickness(0,10,0,14); stack.Children.Add(item); }
            stack.Children.Add(Label("验证结果写入日志。页面与菜单分别确认，不把请求成功当成全部汉化完成。",12,false,true));
            stack.Children.Add(ActionButton("转到启动控制",delegate {ShowPage("概览");}));
            stack.Children.Add(ActionButton("修复并验证当前会话（不重启）",async delegate {await VerifyRunningChineseAsync();}));
            stack.Children.Add(ActionButton("查看运行日志",delegate {ShowPage("日志诊断");})); page.Children.Add(Card(stack)); return page;
        }
        private UIElement BuildDownloadsPage()
        {
            var page=Page("Codex 安装与更新","仅管理官方客户端（Microsoft Store / MSIX）。");
            downloadOptions=new StackPanel();
            downloadStatus=Label("自动比较官方客户端与镜像 MSIX 版本，相同或更新版本无需下载。",15,true);downloadOptions.Children.Add(downloadStatus);
            var detail=Label("镜像提供官方签名 MSIX；安装可能需要授权。旧便携文件不会被删除。",12,false,true);detail.Margin=new Thickness(0,6,0,14);downloadOptions.Children.Add(detail);
            updateCodexButton=ActionButton("重新检查更新",async delegate {await CheckAndUpdateCodexAsync(false);});updateCodexButton.MinWidth=230;downloadOptions.Children.Add(updateCodexButton);
            openDownload=ActionButton("立即更新",async delegate {await InstallVerifiedCodexAsync(true);});openDownload.IsEnabled=false;openDownload.Visibility=Visibility.Collapsed;downloadOptions.Children.Add(openDownload);
            storeUpdateButton=ActionButton("通过 Microsoft Store 安装 / 更新",delegate {OpenExternal("ms-windows-store://search/?query=OpenAI%20Codex");});
            storeUpdateButton.Visibility=Visibility.Visible;downloadOptions.Children.Add(storeUpdateButton);
            page.Children.Add(Card(downloadOptions));
            var result=new StackPanel();cancelDownload=ActionButton("暂停下载",delegate {if(downloadCancellation!=null) downloadCancellation.Cancel();});cancelDownload.IsEnabled=false;result.Children.Add(cancelDownload);
            result.Children.Add(ActionButton("创建桌面汉化快捷方式",CreateSystemDesktopShortcut));
            result.Children.Add(ActionButton("打开社区镜像项目",delegate {OpenExternal("https://github.com/Wangnov/codex-app-mirror");})); page.Children.Add(Card(result)); return page;
        }
        private async Task VerifyRunningChineseAsync()
        {
            if(busy || currentInstall==null) return;
            lastOperationError=null;
            lastLaunchLocale="zh-CN";
            SetBusy(true,"正在修复并验证当前会话","不会关闭或刷新 Codex 窗口");
            try
            {
                var report=await LocalizationRuntime.LocalizeRunningAsync(currentInstall,
                    message=>AppendLog(message,TextSecondary));
                lastLaunchReport=report;
                AppendLog("语言详情："+report.LocaleDetail,TextSecondary);
                AppendLog("菜单详情："+report.MenuDetail,TextSecondary);
                AppendLog(report.Message,report.Complete?Accent:Warning);
            }
            catch(Exception ex)
            {
                lastOperationError=ex.Message;
                AppendLog("当前会话验证未完成："+ex.Message,Warning);
            }
            finally {SetBusy(false,null,null);UpdatePresentation();}
        }
        private UIElement BuildThemesPage()
        {
            var page=Page("让工作台，有你的样子。","项目自有纯色预设，不下载第三方素材和脚本。");
            var stack=new StackPanel();
            themeOptions=stack;
            themeTarget=Select(new[]{"Codex 运行时配色", "工具强调色"},"应用对象"); stack.Children.Add(themeTarget);
            themeChoice=Select(ThemePreset.All.Select(t=>t.Name).ToArray(),"配色预设");
            themeChoice.SelectedIndex=Math.Max(0,Array.FindIndex(ThemePreset.All,t=>t.Id==preferences.CodexTheme));
            themeTarget.SelectionChanged+=delegate { themeChoice.SelectedIndex=Math.Max(0,Array.FindIndex(ThemePreset.All,t=>t.Id==(themeTarget.SelectedIndex==1?preferences.ToolTheme:preferences.CodexTheme))); UpdateThemePreview(); };
            themeChoice.SelectionChanged+=delegate { UpdateThemePreview(); }; stack.Children.Add(themeChoice);
            themePreview=Label("今天，想构建什么？",21,true); themePreview.Padding=new Thickness(22); themePreview.MinHeight=100; stack.Children.Add(themePreview);
            stack.Children.Add(Label("预览字号（12–18）",12,false,true));
            fontSlider=new Slider { Minimum=12, Maximum=18, TickFrequency=1, IsSnapToTickEnabled=true, Value=preferences.FontSize, Margin=new Thickness(0,12,0,15) };
            fontSlider.ValueChanged+=delegate { UpdateThemePreview(); }; stack.Children.Add(fontSlider);
            themeStatus=Label("Codex 配色仅在本工具启动的会话中生效；不修改原生设置或代码语法颜色。",12,false,true); stack.Children.Add(themeStatus);
            stack.Children.Add(ActionButton("应用所选配色",async delegate {await ApplyWorkspaceThemeAsync(false);}));
            stack.Children.Add(ActionButton("恢复默认",async delegate {await ApplyWorkspaceThemeAsync(true);}));
            page.Children.Add(Card(stack)); UpdateThemePreview(); return page;
        }
        private UIElement BuildDiagnosticsPage()
        {
            var page=Page("每一步，都看得见。","本机日志、汉化结果和失败原因。");
            var tools=new WrapPanel();
            tools.Children.Add(ActionButton("打开日志目录",delegate {OpenExternal(AppLog.DirectoryPath);}));
            tools.Children.Add(ActionButton("复制日志",delegate { try {Clipboard.SetText(String.Join(Environment.NewLine,workspaceLogs.Select(x=>x.Item1+" "+x.Item2)));} catch(Exception ex){AppendLog(ex.Message,Danger);} }));
            tools.Children.Add(ActionButton("导出日志",delegate {ExportWorkspaceLog();})); page.Children.Add(tools);
            logSearch=new TextBox { Height=35, Padding=new Thickness(8), Margin=new Thickness(0,14,0,8), Background=LogColor, Foreground=TextPrimary, BorderBrush=BorderColor };
            AutomationProperties.SetName(logSearch,"搜索日志"); logSearch.TextChanged+=delegate {RenderWorkspaceLogs();}; page.Children.Add(logSearch);
            logFilter=Select(new[]{"全部日志", "提示与错误"},"日志级别"); logFilter.SelectionChanged+=delegate {RenderWorkspaceLogs();}; page.Children.Add(logFilter);
            var log=BuildLogPanel(); ((FrameworkElement)log).Height=330; page.Children.Add(log); return page;
        }
        private async Task CheckAndUpdateCodexAsync(bool automatic)
        {
            if(!downloadCheck.TryStart(automatic, busy, IsLoaded && !closeAfterDownload && activePage=="下载 Codex")) return;
            downloadedFile=null;downloadedPlan=null;downloadedTarget=null;codexInstallRequired=false;openDownload.IsEnabled=false;cancelDownload.IsEnabled=false;
            openDownload.Visibility=Visibility.Collapsed;
            SetInstallButtonLabel("立即更新");
            storeUpdateButton.Visibility=Visibility.Visible;
            downloadCancellation=new CancellationTokenSource(); var token=downloadCancellation.Token;
            var localStatus=String.Empty;
            downloadStatus.Text="正在检测本机官方客户端…";
            SetBusy(true,"正在检查 Codex 版本","正在识别当前安装渠道和版本");updateCodexButton.IsEnabled=false;
            try
            {
                var arch=CodexDownloads.NativeArchitecture;
                var local=await CodexDiscovery.DetectStorePackageAsync();
                localStatus=local==null ? "未检测到 Codex 官方客户端\n" : "本机 "+local.DisplayName+" "+local.Version+"\n";
                AppendLog(localStatus.TrimEnd(),TextSecondary);
                token.ThrowIfCancellationRequested();
                if(local==null)
                {
                    updateCodexButton.Content="下载并安装";
                    var legacy=(await CodexDiscovery.FindInstallsAsync()).Where(x=>!x.IsStorePackage).ToList();
                    if(legacy.Count>0)
                    {
                        localStatus="检测到旧便携版；下载与更新现仅支持官方客户端。旧文件和数据不会删除。\n";
                        if(automatic){downloadStatus.Text=localStatus+"如需改用官方客户端，请点击下载并安装。";return;}
                        if(MessageBox.Show(this,"检测到旧便携版。是否下载官方客户端安装包？\n\n安装前仍需确认，旧便携文件和数据不会删除。","下载官方客户端",MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK)return;
                    }
                    else if(automatic){downloadStatus.Text="尚未安装 Codex 官方客户端，请点击下载并安装。";return;}
                }
                else updateCodexButton.Content="检查 / 更新 Codex";
                downloadedTarget=local;
                downloadStatus.Text=localStatus+"正在检查社区镜像…";
                var check=await CodexDownloads.ResolveAsync("windows",arch,local==null?null:local.Version,token);
                var versions=localStatus+"镜像 MSIX "+check.LatestVersion+"（"+arch+"，不代表商店推送状态）";
                var plan=check.Download;
                if(plan==null)
                {
                    updateCodexButton.Content="已是最新版本 · 重新检查";
                    downloadStatus.Text=versions+(local.Version==check.LatestVersion?"\n与镜像版本一致，无需更新。":"\n本机版本不低于镜像版本，无需更新。");
                    AppendLog(downloadStatus.Text,Accent);return;
                }
                codexInstallRequired=true;
                versions+=local==null?" · 准备安装官方客户端":" · 准备官方客户端原位更新";
                downloadStatus.Text=versions+"\n正在准备安装包…";
                AppendLog("社区镜像下载计划："+plan.PackageVersion+" "+arch+" SHA-256="+plan.Sha256,TextSecondary);
                var downloadProgress=new Progress<string>(message=>{if(IsLoaded && downloadCancellation!=null && downloadCancellation.Token==token && !token.IsCancellationRequested) downloadStatus.Text=versions+"\n"+message;});
                cancelDownload.IsEnabled=true;
                var file=await CodexDownloads.DownloadAsync(plan,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads","Codex"),downloadProgress,token,automatic);
                cancelDownload.IsEnabled=false;
                token.ThrowIfCancellationRequested();
                downloadedFile=file;
                downloadedPlan=plan;
                AppendLog("已校验的安装包："+file,TextSecondary);
                AppendLog("官方客户端安装包已就绪，将复查版本并通过 Windows 部署。",TextSecondary);
            }
            catch(OperationCanceledException) {downloadStatus.Text=localStatus+(token.IsCancellationRequested ? "下载已暂停，重新检查可继续下载。" : "连接镜像超时，请重试。"); AppendLog(downloadStatus.Text,TextSecondary);}
            catch(Exception ex) {downloadStatus.Text=localStatus+"更新失败："+ex.Message; AppendLog(downloadStatus.Text,Danger);}
            finally {cancelDownload.IsEnabled=false;downloadCancellation.Dispose();downloadCancellation=null;SetBusy(false,null,null);if(updateCodexButton!=null)updateCodexButton.IsEnabled=true;UpdatePresentation();if(closeAfterDownload)Close();}
            if(downloadedPlan!=null && !closeAfterDownload)await InstallVerifiedCodexAsync();
        }
        private async Task InstallVerifiedCodexAsync(bool allowConfirmedClose = false)
        {
            if(busy || downloadedPlan==null || !File.Exists(downloadedFile))return;
            var firstInstall=downloadedTarget==null;
            SetBusy(true,firstInstall?"正在安装 Codex 官方客户端":"正在更新 Codex 官方客户端","复核版本、安装包和授权");
            openDownload.IsEnabled=false;
            try
            {
                using(new FileStream(downloadedFile,FileMode.Open,FileAccess.Read,FileShare.Read))
                {
                    var installed=await CodexDiscovery.DetectStorePackageAsync();
                    if(firstInstall && installed!=null)
                        throw new InvalidOperationException("检测到新出现的官方客户端，请重新检查更新。未重复安装。");
                    if(!firstInstall && !CodexInstallPolicy.CanUpdateSystem(downloadedTarget,installed))
                        throw new InvalidOperationException("系统安装已移除或身份已改变，请重新检查更新。");
                    if(downloadedPlan.Architecture!=CodexDownloads.NativeArchitecture)
                        throw new InvalidOperationException("安装包架构与本机不匹配。");
                    if(installed!=null && !CodexDownloads.NeedsUpdate(installed.Version,downloadedPlan.PackageVersion))
                    {
                        downloadStatus.Text="已是镜像最新版本或更新版本，无需安装。";
                        downloadedFile=null;downloadedPlan=null;downloadedTarget=null;codexInstallRequired=false;
                        return;
                    }
                    var verification=await RunCodexDeploymentScriptAsync(CodexDownloads.BuildWindowsVerificationScript(downloadedPlan,downloadedFile));
                    if(!verification.Success)throw new InvalidDataException("MSIX 校验失败，未进行安装。"+DeploymentDetails(verification));
                    if(firstInstall && !allowConfirmedClose)
                        throw new CodexInstallPendingException(null,downloadedPlan.PackageVersion,"请点击继续安装并确认 Windows 管理员授权。");
                    if(firstInstall)
                    {
                        var legacy=(await CodexDiscovery.FindInstallsAsync()).Where(x=>!x.IsStorePackage).ToList();
                        if(legacy.Count>0)
                        {
                            if(MessageBox.Show(this,"检测到旧便携版。继续将新增官方客户端，但不会迁移、删除便携文件或用户数据。\n\n以后下载和更新只管理官方客户端。是否继续？",
                                "确认改用官方客户端",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)
                                throw new CodexInstallPendingException(null,downloadedPlan.PackageVersion,"已取消改用官方客户端，未安装或删除任何文件。");
                            if(legacy.Any(x=>CodexDiscovery.CountRunningCodexProcesses(x)>0))
                                throw new CodexInstallPendingException(null,downloadedPlan.PackageVersion,"请先自行退出旧便携版，再继续安装；不会自动关闭旧便携进程。");
                        }
                    }
                    if(!firstInstall && allowConfirmedClose)
                    {
                        var proceed=await CodexInstallPolicy.ConfirmCloseForUpdateAsync(downloadedTarget,downloadedPlan.PackageVersion,
                            ()=>CodexDiscovery.DetectStorePackageAsync(),CodexProcessManager.Scan,
                            target=>MessageBox.Show(this,"更新官方客户端："+target.Version+"\n"+target.InstallLocation+
                                "\n\n是否关闭此安装并立即更新？先正常退出，5 秒后强制关闭剩余目标进程。任务和未保存输入可能丢失。不会关闭另一份安装。",
                                "确认关闭并立即更新",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes,
                            async target=>{
                                var report=await CodexProcessManager.ShutdownAsync(target,TimeSpan.FromSeconds(5),TimeSpan.FromSeconds(8),
                                    message=>{downloadStatus.Text=message;AppendLog(message,TextSecondary);});
                                AppendLog("更新前关闭：正常退出 "+report.GracefulExited+"，强制终止 "+report.ForceTerminated+"，剩余 "+report.RemainingCount,report.Success?TextSecondary:Danger);
                                foreach(var error in report.Errors)AppendLog(error,Danger);
                                return report;
                            },()=>Task.Delay(750));
                        if(!proceed)throw new CodexInstallPendingException(installed,downloadedPlan.PackageVersion,"已取消关闭。");
                        installed=await CodexDiscovery.DetectStorePackageAsync();
                    }
                    var ready=await CodexDownloads.UpdateSystemAsync(downloadedTarget,downloadedPlan,downloadedFile,
                        ()=>CodexDiscovery.DetectStorePackageAsync(),
                        target=>CodexDiscovery.CountRunningCodexProcesses(target)>0,
                        async script=>{
                            var needsAdmin=firstInstall || CodexServiceUpdate.RequiresServiceHandling(installed);
                            ProcessResult deployment;
                            if(needsAdmin)
                            {
                                if(!allowConfirmedClose)
                                    throw new CodexInstallPendingException(installed,downloadedPlan.PackageVersion,"需要处理 Codex 后台服务，请点击立即更新并授权。");
                                if(MessageBox.Show(this,firstInstall?
                                    "将通过 Windows 安装已验证的官方客户端 MSIX，并请求管理员授权。不会创建便携副本。\n\n请使用当前 Windows 账户授权；若需要另一位管理员的凭据，请取消并改用 Microsoft Store。":
                                    "将请求管理员授权，仅暂停经验证的 Codex 沙箱服务，更新后检查并恢复服务。\n\n请使用当前 Windows 账户授权。不会停止其他服务。",
                                    firstInstall?"确认安装官方客户端":"授权更新官方客户端",MessageBoxButton.OKCancel,MessageBoxImage.Warning,MessageBoxResult.Cancel)!=MessageBoxResult.OK)
                                    throw new CodexInstallPendingException(installed,downloadedPlan.PackageVersion,"已取消授权，安装包保留。");
                                AppendLog("正在申请系统安装授权。",Warning);
                                deployment=await CodexServiceUpdate.RunAsync(downloadedPlan,downloadedFile,
                                    new Progress<string>(message=>{downloadStatus.Text=message;AppendLog(message,TextSecondary);}),firstInstall);
                                if(deployment.ExitCode==1223)throw new CodexInstallPendingException(installed,downloadedPlan.PackageVersion,deployment.Error);
                            }
                            else deployment=await RunCodexDeploymentScriptAsync(script);
                            AppendLog(DeploymentDetails(deployment),deployment.Success?TextSecondary:Warning);
                            return deployment;
                        },firstInstall);
                    currentInstall=ready;
                    knownInstalls=await CodexDiscovery.FindInstallsAsync();
                    lastLaunchReport=null;lastOperationError=null;shutdownFailureDetail=null;
                    downloadStatus.Text="官方客户端已"+(firstInstall?"安装":"更新")+"至 "+ready.Version+"。请回到概览汉化启动。";
                    AppendLog(downloadStatus.Text,Accent);
                    downloadedFile=null;downloadedPlan=null;downloadedTarget=null;codexInstallRequired=false;
                }
            }
            catch(CodexInstallPendingException ex){downloadStatus.Text=ex.Message;AppendLog(ex.Message,Warning);}
            catch(Exception ex){downloadStatus.Text="官方客户端"+(firstInstall?"安装":"更新")+"未完成："+ex.Message;AppendLog(downloadStatus.Text,Danger);}
            finally
            {
                var prepared=codexInstallRequired && downloadedPlan!=null && File.Exists(downloadedFile);
                SetInstallButtonLabel(firstInstall?"继续安装":"立即更新");
                openDownload.Visibility=prepared?Visibility.Visible:Visibility.Collapsed;
                openDownload.IsEnabled=prepared;
                storeUpdateButton.Visibility=Visibility.Visible;
                SetBusy(false,null,null);
                UpdatePresentation();
            }
        }

        private void SetInstallButtonLabel(string label)
        {
            openDownload.Content=label;
            AutomationProperties.SetName(openDownload,label);
        }

        private async void CreateSystemDesktopShortcut()
        {
            try
            {
                var install=await CodexDiscovery.DetectStorePackageAsync(true);
                var target=System.Reflection.Assembly.GetEntryAssembly().Location;
                var desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                var shortcut=CodexPortableShortcut.CreateSystem(target,Path.Combine(desktop,"Codex 汉化增强工具.lnk"),()=>install);
                downloadStatus.Text="桌面汉化快捷方式已创建，将启动官方客户端。请勿移动本工具 EXE。";
                AppendLog("已创建桌面快捷方式 "+shortcut,Accent);
            }
            catch(Exception ex){downloadStatus.Text="创建快捷方式失败："+ex.Message;AppendLog(downloadStatus.Text,Warning);}
        }
        private static Task<ProcessResult> RunCodexDeploymentScriptAsync(string script)
        {
            var wrapped="[Console]::OutputEncoding=[Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; try {"+
                script+"; exit 0 } catch { [Console]::Error.WriteLine((($_.Exception.Message, $_.FullyQualifiedErrorId) -join [Environment]::NewLine)); exit 1 }";
            var executable=Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe");
            return ProcessRunner.RunAsync(executable,"-NoProfile -NonInteractive -EncodedCommand "+
                Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(wrapped)));
        }
        private static string DeploymentDetails(ProcessResult result)
        {
            var details=String.IsNullOrWhiteSpace(result.Error)?result.Output.Trim():result.Error.Trim();
            return "Windows 退出码 "+result.ExitCode+(details.Length>0?" · "+details:"");
        }
        private async Task ApplyWorkspaceThemeAsync(bool reset)
        {
            if(busy) return;
            var preset=ThemePreset.All[Math.Max(0,themeChoice.SelectedIndex)]; var font=(int)fontSlider.Value;
            if(themeTarget.SelectedIndex==1)
            {
                var old=preferences.ToolTheme; preferences.ToolTheme=reset?"violet":preset.Id;
                if(!SaveWorkspacePreferences()) {preferences.ToolTheme=old;return;}
                ApplyToolAccent();
                themeStatus.Text="工具强调色已保存。工具继续使用深色材质。"; return;
            }
            var selected=reset?"default":preset.Id;
            if(lastLaunchReport==null || currentInstall==null || CodexDiscovery.CountRunningCodexProcesses(currentInstall)==0)
            {
                var oldTheme=preferences.CodexTheme;var oldFont=preferences.FontSize;
                preferences.CodexTheme=selected; preferences.FontSize=font;
                if(SaveWorkspacePreferences()) themeStatus.Text="偏好已保存，尚未应用到 Codex；请通过本工具汉化启动后再应用。";
                else {preferences.CodexTheme=oldTheme;preferences.FontSize=oldFont;}
                return;
            }
            SetBusy(true,"正在应用运行时配色","不会修改安装文件");
            try
            {
                var result=await LocalizationRuntime.ApplyThemeAsync(lastLaunchReport,selected,font);
                var values=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(result);
                object status;
                var ok=values!=null && values.TryGetValue("status",out status) && Convert.ToString(status)=="ok";
                themeStatus.Text=ok ? (reset?"已移除工具注入的样式，恢复应用原有外观。":"根界面配色已验证；原生菜单和代码语法颜色未修改。") : "当前版本配色未通过验证，未保留新样式。";
                if(ok) {var oldTheme=preferences.CodexTheme;var oldFont=preferences.FontSize;preferences.CodexTheme=selected;preferences.FontSize=font;if(!SaveWorkspacePreferences()){preferences.CodexTheme=oldTheme;preferences.FontSize=oldFont;}}
                AppendLog("配色结果："+result,ok?Accent:Warning);
            }
            catch(Exception ex){themeStatus.Text="配色未完成："+ex.Message;AppendLog(themeStatus.Text,Warning);}
            finally{SetBusy(false,null,null);UpdatePresentation();}
        }
        private bool SaveWorkspacePreferences()
        {try{preferences.Save();return true;}catch(Exception ex){themeStatus.Text="设置未保存："+ex.Message;AppendLog(themeStatus.Text,Danger);return false;}}
        private void UpdateThemePreview()
        {
            if(themePreview==null || themeChoice==null) return;
            var preset=ThemePreset.All[Math.Max(0,themeChoice.SelectedIndex)];themePreview.Background=Brush(preset.Background);themePreview.Foreground=Brush(preset.Foreground);
            themePreview.FontSize=fontSlider==null?preferences.FontSize:fontSlider.Value;
        }
        private async Task LaunchEnglishWorkspaceAsync()
        {
            if(busy || currentInstall==null) return;
            if(CodexDiscovery.CountRunningCodexProcesses(currentInstall)>0){AppendLog("请先完全退出 Codex 再使用英文启动。",Warning);return;}
            lastLaunchLocale="en-US";lastOperationError=null;
            SetBusy(true,"正在英文启动","请查看运行日志");
            try{lastLaunchReport=await LocalizationRuntime.LaunchAsync(currentInstall,"en-US",m=>AppendLog(m,TextSecondary));AppendLog(lastLaunchReport.Message,Accent);}
            catch(Exception ex){lastOperationError=ex.Message;AppendLog("英文启动失败："+ex.Message,Danger);}
            finally{SetBusy(false,null,null);UpdatePresentation();}
        }
        private void ShowPage(string name)
        {
            if (activePage == "导入 Codex" && name != activePage) ClearImportSecret();
            activePage=name;
            pageHost.Content=pages[name];
            breadcrumb.Text="工作台 / "+name;
            foreach(var item in navigation)
            {
                item.Value.Background=item.Key==name?Brush("#3C354E"):Brush("#292A32");
                item.Value.Foreground=item.Key==name?(Brush)Resources["WorkspaceAccent"]:TextSecondary;
            }
            if(name=="下载 Codex") StartCodexMirrorCheck();
            if(name=="导入 Codex") RefreshImportProtocol();
        }
        private async void StartCodexMirrorCheck(){await CheckAndUpdateCodexAsync(true);}
        private void ApplyToolAccent()
        {
            // Keep readable contrast on dark chrome even when the selected Codex preset is light.
            var selected=Brush(ThemePreset.Find(preferences.ToolTheme).Accent);
            var c=selected.Color;
            if(Math.Max(c.R,Math.Max(c.G,c.B))<170) selected=Brush("#C4B5FD");
            Resources["WorkspaceAccent"]=selected;
            UpdatePrimaryAccent();
            if(progress!=null)progress.Foreground=selected;
            ShowPage(activePage);
        }
        private void UpdatePrimaryAccent()
        {
            if(primaryButton==null)return;
            var selected=(SolidColorBrush)Resources["WorkspaceAccent"];var c=selected.Color;
            primaryButton.Background=selected;
            primaryButton.Template=CreatePrimaryButtonTemplate(new SolidColorBrush(Color.FromRgb((byte)(c.R+(255-c.R)*.2),(byte)(c.G+(255-c.G)*.2),(byte)(c.B+(255-c.B)*.2))),new SolidColorBrush(Color.FromRgb((byte)(c.R*.85),(byte)(c.G*.85),(byte)(c.B*.85))));
        }
        private void RefreshWorkspaceStatus(string title)
        {if(footerStatus!=null)footerStatus.Text=title+" · "+(busy?"处理中":"本地运行");if(installInfo!=null){installInfo.Text=currentInstall==null?"尚未发现客户端，可手动定位 Codex 或前往下载。":currentInstall.DisplayName+" · "+currentInstall.Version;installInfo.ToolTip=currentInstall==null?null:currentInstall.ExecutablePath;}}
        private void RecordWorkspaceLog(string message,Brush color)
        {
            AppLog.Write("ui "+message);
            workspaceLogs.Add(Tuple.Create(DateTime.Now.ToString("HH:mm:ss"),message.Length>6000?message.Substring(0,6000)+"…":message,color));
            if(workspaceLogs.Count>300)workspaceLogs.RemoveAt(0);
            if(recentLog!=null)recentLog.Text=String.Join(Environment.NewLine,workspaceLogs.Skip(Math.Max(0,workspaceLogs.Count-3)).Select(x=>x.Item1+"  "+(x.Item2.Length>110?x.Item2.Substring(0,110)+"…":x.Item2)));
            RenderWorkspaceLogs();
        }
        private void RenderWorkspaceLogs()
        {
            if(logBox==null)return;logBox.Document.Blocks.Clear();var query=logSearch==null?"":logSearch.Text;
            foreach(var entry in workspaceLogs)
            {
                if(query.Length>0 && entry.Item2.IndexOf(query,StringComparison.OrdinalIgnoreCase)<0)continue;
                if(logFilter!=null&&logFilter.SelectedIndex==1&&entry.Item3!=Danger&&entry.Item3!=Warning)continue;
                var p=new Paragraph{Margin=new Thickness(0,0,0,7)};p.Inlines.Add(new Run(entry.Item1+"  "){Foreground=TextSecondary});p.Inlines.Add(new Run(entry.Item2){Foreground=entry.Item3});logBox.Document.Blocks.Add(p);
            }
            if(logBox.Document.Blocks.Count==0)logBox.Document.Blocks.Add(new Paragraph(new Run("没有匹配的日志") {Foreground=TextSecondary}));
            logBox.ScrollToEnd();
        }
        private void ExportWorkspaceLog()
        {
            var dialog=new SaveFileDialog{Filter="文本日志|*.txt",FileName="codex-launcher-log.txt"};if(dialog.ShowDialog(this)!=true)return;
            try{File.WriteAllLines(dialog.FileName,workspaceLogs.Select(x=>x.Item1+" "+x.Item2),System.Text.Encoding.UTF8);}catch(Exception ex){AppendLog("导出失败："+ex.Message,Danger);}
        }
        private void OpenExternal(string path)
        {try{if(path==AppLog.DirectoryPath)Directory.CreateDirectory(path);AppInfo.OpenUrl(path);}catch(Exception ex){AppendLog("打开失败："+ex.Message,Danger);}}
        private void OnWorkspaceClosing(object sender,CancelEventArgs e)
        {
            if(allowsUpdateExit)return;
            if(busy && downloadCancellation==null){e.Cancel=true;MessageBox.Show(this,"当前操作正在执行，请完成后关闭工具。","正在处理",MessageBoxButton.OK,MessageBoxImage.Information);return;}
            if(downloadCancellation!=null){e.Cancel=true;closeAfterDownload=true;downloadCancellation.Cancel();}
        }
        private StackPanel Page(string title,string detail)
        {var p=new StackPanel();p.Children.Add(Label(title,25,true));var sub=Label(detail,12,false,true);sub.Margin=new Thickness(0,7,0,24);p.Children.Add(sub);return p;}
        private TextBlock Label(string text,double size=13,bool bold=false,bool muted=false)
        {return new TextBlock{Text=text,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=muted?TextSecondary:TextPrimary,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,3)};}
        private Border Card(UIElement child)
        {return new Border{Child=child,Padding=new Thickness(24),Margin=new Thickness(0,0,0,22),Background=Material("#34353F","#292A32"),BorderBrush=BorderColor,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(18),Effect=new DropShadowEffect{BlurRadius=15,ShadowDepth=4,Opacity=.18,Color=Colors.Black}};}
        private static Brush Material(string top,string bottom)
        {return new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top),(Color)ColorConverter.ConvertFromString(bottom),90);}
        private Button ActionButton(string label,Action action)
        {
            var b=new Button{Content=label,Padding=new Thickness(14,9,14,9),MinHeight=38,Margin=new Thickness(0,7,10,3),Foreground=TextPrimary,Background=Brush("#393A44"),BorderBrush=BorderColor,Cursor=Cursors.Hand,Template=CreateButtonTemplate(10)};
            AutomationProperties.SetName(b,label);b.Click+=delegate{action();};return b;
        }
        private ComboBox Select(string[] choices,string label)
        {
            var box=new ComboBox{ItemsSource=choices,SelectedIndex=0,MinHeight=38,Margin=new Thickness(0,10,0,18),MaxWidth=520,HorizontalAlignment=HorizontalAlignment.Left,MinWidth=280,Foreground=TextPrimary,Background=LogColor};
            AutomationProperties.SetName(box,label);
            box.Template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ComboBox}'>
              <Grid>
                <ToggleButton Focusable='False' ClickMode='Press' IsChecked='{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}'>
                  <ToggleButton.Template><ControlTemplate TargetType='ToggleButton'><Border Background='#25262E' BorderBrush='#51515E' BorderThickness='1' CornerRadius='8'/></ControlTemplate></ToggleButton.Template>
                </ToggleButton>
                <ContentPresenter Margin='12,8,30,8' VerticalAlignment='Center' IsHitTestVisible='False' Content='{TemplateBinding SelectionBoxItem}'/>
                <TextBlock Text='⌄' Margin='0,0,12,0' HorizontalAlignment='Right' VerticalAlignment='Center' IsHitTestVisible='False' Foreground='#C4B5FD'/>
                <Popup x:Name='PART_Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}' AllowsTransparency='True' Focusable='False' PopupAnimation='None'>
                  <Border MinWidth='{TemplateBinding ActualWidth}' Background='#30313B' BorderBrush='#595967' BorderThickness='1' CornerRadius='8' Padding='5'>
                    <ScrollViewer MaxHeight='270' CanContentScroll='True'><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer>
                  </Border>
                </Popup>
              </Grid>
              <ControlTemplate.Triggers><Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger></ControlTemplate.Triggers>
            </ControlTemplate>");
            var itemStyle=new Style(typeof(ComboBoxItem));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty,TextPrimary));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(10,8,10,8)));
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty,(ControlTemplate)System.Windows.Markup.XamlReader.Parse(@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ComboBoxItem}'>
              <Border x:Name='Item' Background='Transparent' CornerRadius='5' Padding='{TemplateBinding Padding}'><ContentPresenter/></Border>
              <ControlTemplate.Triggers><Trigger Property='IsHighlighted' Value='True'><Setter TargetName='Item' Property='Background' Value='#4A425E'/></Trigger><Trigger Property='IsSelected' Value='True'><Setter Property='Foreground' Value='#DFD5FF'/></Trigger></ControlTemplate.Triggers>
            </ControlTemplate>")));
            box.ItemContainerStyle=itemStyle;return box;
        }
        private sealed class UniformGridCompat : System.Windows.Controls.Primitives.UniformGrid
        {public UniformGridCompat(){Columns=2;Margin=new Thickness(0,0,0,18);}}
    }
}
