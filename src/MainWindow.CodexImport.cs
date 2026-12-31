using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace CodexZhLauncher
{
    internal sealed partial class MainWindow
    {
        private TextBox importName, importEndpoint, importModel;
        private PasswordBox importSecret;
        private ComboBox importTransport;
        private Button importProtocolButton;
        private TextBlock importStatus;
        private uint importClipboardSequence;

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        private UIElement BuildCodexImportPage()
        {
            var page = Page("导入 Codex", "从 Sub2API 的「API 密钥」页导入，或在下方手动填写。");
            var form = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
            var paste = ActionButton("从剪贴板填入", delegate { ReadCodexImport(null); });
            paste.Margin = new Thickness(0);
            DockPanel.SetDock(paste, Dock.Right);
            head.Children.Add(paste);
            var title = Label("API 服务商", 17, true);
            title.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(title);
            form.Children.Add(head);

            importName = ImportText(AppInfo.SponsorName);
            importEndpoint = ImportText(AppInfo.SponsorUrl + "/v1");
            importModel = ImportText(CodexImport.DefaultModel);
            importSecret = new PasswordBox { Background = Brushes.Transparent, Foreground = TextPrimary, CaretBrush = TextPrimary,
                BorderThickness = new Thickness(0), Padding = new Thickness(8, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center };
            importTransport = Select(new[] { "HTTP / SSE", "WebSocket" }, "传输方式");
            importTransport.MinWidth = 0;
            importTransport.Margin = new Thickness(0);
            importTransport.HorizontalAlignment = HorizontalAlignment.Stretch;
            form.Children.Add(ImportPair(ImportField("服务商名称", importName), ImportField("传输方式", importTransport)));
            form.Children.Add(ImportField("API 地址", importEndpoint));
            form.Children.Add(ImportPair(ImportField("模型", importModel), ImportField("API 密钥", importSecret)));

            var target = Label("", 12, false, true);
            var write = ActionButton("写入 Codex 配置", ConfirmCodexImport);
            write.SetResourceReference(Control.BackgroundProperty, "WorkspaceAccent");
            write.Foreground = CanvasColor;
            write.FontWeight = FontWeights.SemiBold;
            write.Template = CreatePrimaryButtonTemplate();
            try { target.Text = "写入位置  " + CodexConfigFile.ResolvePath(); }
            catch (Exception) { target.Text = "请检查 CODEX_HOME 路径。"; write.IsEnabled = false; }
            form.Children.Add(target);
            form.Children.Add(Label("密钥会以明文保存。已有配置会先备份，保留原有登录文件。", 12, false, true));
            var actions = new WrapPanel { Margin = new Thickness(0, 7, 0, 0) };
            actions.Children.Add(write);
            actions.Children.Add(ActionButton("清除密钥", ClearImportSecret));
            form.Children.Add(actions);
            importStatus = Label("", 13, false, true);
            importStatus.Visibility = Visibility.Collapsed;
            AutomationProperties.SetLiveSetting(importStatus, AutomationLiveSetting.Polite);
            form.Children.Add(importStatus);
            page.Children.Add(Card(form));

            var protocol = new DockPanel();
            importProtocolButton = ActionButton("启用网页唤起", ToggleImportProtocol);
            importProtocolButton.Margin = new Thickness(18, 0, 0, 0);
            importProtocolButton.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(importProtocolButton, Dock.Right);
            protocol.Children.Add(importProtocolButton);
            var details = new StackPanel();
            details.Children.Add(Label("网页唤起", 14, true));
            details.Children.Add(Label("启用后，Sub2API 可打开此工具并预填配置。移动 EXE 后请重新启用。", 12, false, true));
            protocol.Children.Add(details);
            page.Children.Add(Card(protocol));
            return page;
        }

        private TextBox ImportText(string value)
        {
            return new TextBox { Text = value, Background = Brushes.Transparent, Foreground = TextPrimary, CaretBrush = TextPrimary,
                BorderThickness = new Thickness(0), Padding = new Thickness(8, 0, 8, 0),
                VerticalContentAlignment = VerticalAlignment.Center, IsUndoEnabled = false };
        }

        private StackPanel ImportField(string label, Control control)
        {
            var field = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
            field.Children.Add(Label(label, 12, true));
            AutomationProperties.SetName(control, label);
            control.Height = 38;
            if (control is ComboBox) field.Children.Add(control);
            else field.Children.Add(new Border { Child = control, Background = LogColor, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), Padding = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(8) });
            return field;
        }

        private static UniformGrid ImportPair(FrameworkElement left, FrameworkElement right)
        {
            var pair = new UniformGrid { Columns = 2 };
            left.Margin = new Thickness(0, 0, 9, 14);
            right.Margin = new Thickness(9, 0, 0, 14);
            pair.Children.Add(left);
            pair.Children.Add(right);
            return pair;
        }

        private void SetImportStatus(string message, bool error = false)
        {
            importStatus.Text = message;
            importStatus.Foreground = error ? Danger : Accent;
            importStatus.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshImportProtocol()
        {
            try
            {
                var label = CodexImportProtocol.Enabled ? "关闭网页唤起" : "启用网页唤起";
                importProtocolButton.Content = label;
                AutomationProperties.SetName(importProtocolButton, label);
            }
            catch { importProtocolButton.IsEnabled = false; }
        }

        private void ToggleImportProtocol()
        {
            try
            {
                if (CodexImportProtocol.Enabled) CodexImportProtocol.Disable();
                else CodexImportProtocol.Enable();
                RefreshImportProtocol();
            }
            catch (InvalidDataException ex) { SetImportStatus(ex.Message, true); }
            catch { SetImportStatus("无法更改当前用户的链接设置，仍可从剪贴板填入。", true); }
        }

        internal void OpenCodexImport(string id)
        {
            ShowPage("导入 Codex");
            ReadCodexImport(id);
        }

        private void ReadCodexImport(string id)
        {
            ClearImportSecret();
            try
            {
                var sequence = GetClipboardSequenceNumber();
                var source = CodexImport.FromClipboard(Clipboard.GetText(), id);
                importName.Text = source.Name;
                importEndpoint.Text = source.Endpoint;
                importModel.Text = source.Model;
                importTransport.SelectedIndex = source.WebSocket ? 1 : 0;
                importSecret.Password = source.ApiKey;
                importClipboardSequence = sequence;
                SetImportStatus("已填入，尚未写入。请核对服务商和 API 地址。");
            }
            catch (InvalidDataException ex) { SetImportStatus(ex.Message, true); }
            catch { SetImportStatus("剪贴板暂时不可用，请重试或手动填写。", true); }
        }

        private void ClearImportSecret()
        {
            importSecret.Clear();
            importClipboardSequence = 0;
            SetImportStatus("");
        }

        private void ConfirmCodexImport()
        {
            try
            {
                var input = new CodexImport(importName.Text, importEndpoint.Text, importModel.Text, importSecret.Password,
                    importTransport.SelectedIndex == 1 ? "websocket" : "http");
                var path = CodexConfigFile.ResolvePath();
                var message = "新会话会将请求和 API 密钥发往以下地址，请确认你信任它。\n\n" +
                    input.Endpoint + "\n" + input.Model + "  ·  " + (input.WebSocket ? "WebSocket" : "HTTP / SSE") +
                    "\n\n将切换默认服务商和模型，密钥以明文写入\n" + path +
                    "\n\n已有配置会在同一目录备份，备份也可能含有密钥。是否继续？";
                if (MessageBox.Show(this, message, "确认导入 Codex", MessageBoxButton.OKCancel,
                    MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
                var backup = CodexConfigFile.Write(path, input);
                var sequence = importClipboardSequence;
                ClearImportSecret();
                var result = "已写入。请完全退出并重开 Codex，再新建会话。";
                if (backup != null) result += "\n原配置已备份到 " + backup;
                try { if (sequence != 0 && sequence == GetClipboardSequenceNumber()) Clipboard.Clear(); }
                catch { result += "\n请手动清除剪贴板中的密钥。"; }
                SetImportStatus(result);
            }
            catch (InvalidDataException ex) { SetImportStatus(ex.Message, true); }
            catch { SetImportStatus("未能写入。请检查配置文件的编码、权限和占用情况。", true); }
        }
    }
}
