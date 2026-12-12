using System;
using System.Windows;
using System.Windows.Controls;
using Hermes.Core;

namespace Hermes.Desktop;

public sealed partial class SettingsWindow
{
    private UIElement LocalAiSetup()
    {
        var panel = new StackPanel { Margin = new Thickness(4, 6, 4, 10) };
        panel.Children.Add(new TextBlock { Text = "로컬 AI 연결", FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "실행 중인 로컬 서버의 모델을 찾아 이 채팅에서 사용합니다.", TextWrapping = TextWrapping.Wrap });
        var tools = new WrapPanel();
        var ollama = new Button { Content = "Ollama 주소" };
        var studio = new Button { Content = "LM Studio 주소" };
        var custom = new Button { Content = "직접 입력" };
        var discover = new Button { Content = "모델 목록 불러오기" };
        foreach (var button in new[] { ollama, studio, custom, discover }) tools.Children.Add(button);
        panel.Children.Add(tools);
        var models = new ComboBox { Visibility = Visibility.Collapsed, MaxDropDownHeight = 260 };
        panel.Children.Add(models);
        void SetLocalAddress(string address)
        {
            BeginNewModel();
            manual.IsChecked = true;
            mode.SelectedItem = ConnectionMode.CompanyApi;
            protocol.SelectedItem = ProviderProtocol.GatewayChatCompletions;
            authentication.SelectedItem = ProviderAuth.None;
            endpoint.Text = address;
            endpoint.Focus();
            status.Text = "서버 주소를 확인하고 모델 목록을 불러오세요. 서버는 자동으로 시작하지 않습니다.";
            models.ItemsSource = null;
            models.Visibility = Visibility.Collapsed;
        }
        ollama.Click += (_, _) => SetLocalAddress("http://127.0.0.1:11434/v1");
        studio.Click += (_, _) => SetLocalAddress("http://127.0.0.1:1234/v1");
        custom.Click += (_, _) => SetLocalAddress("");
        models.SelectionChanged += (_, _) =>
        {
            if (models.SelectedItem is string selected) deployment.Text = selected;
        };
        discover.Click += async (_, _) =>
        {
            discover.IsEnabled = false;
            var oldAddress = endpoint.Text;
            var oldToken = key.Password;
            var oldEditingId = editingId;
            try
            {
                var modelsUri = LocalAiCatalog.ModelsUri(oldAddress);
                var ids = await LocalAiCatalog.ReadModelsAsync(oldAddress, oldToken);
                if (oldAddress != endpoint.Text || oldToken != key.Password || oldEditingId != editingId) return;
                endpoint.Text = new UriBuilder(modelsUri) { Path = "/v1" }.Uri.AbsoluteUri;
                manual.IsChecked = true;
                mode.SelectedItem = ConnectionMode.CompanyApi;
                protocol.SelectedItem = ProviderProtocol.GatewayChatCompletions;
                authentication.SelectedItem = oldToken.Length == 0 ? ProviderAuth.None : ProviderAuth.BearerKey;
                models.ItemsSource = ids;
                models.Visibility = ids.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                models.SelectedIndex = ids.Count == 1 ? 0 : -1;
                status.Text = ids.Count == 0 ? "서버는 연결됐지만 응답에 모델이 없습니다." : $"모델 {ids.Count}개를 찾았습니다. 하나를 고른 뒤 저장하세요.";
            }
            catch (Exception ex) { status.Text = ConnectionErrors.Describe(ex); }
            finally { discover.IsEnabled = true; }
        };
        return panel;
    }
}
