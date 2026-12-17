using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MailPolishDesktop
{
    public class SettingsWindow : Window
    {
        private readonly AppSettings _settings;
        private readonly ThemeColors _theme;
        private readonly string _exePath;

        private PasswordBox _apiKeyBox;
        private TextBox _apiKeyPlain;
        private Button _btnShowKey;
        private TextBlock _testResult;
        private ComboBox _modelCombo;
        private TextBox _customModelBox;
        private TextBox _baseUrlBox;
        private CheckBox _thinkCheck;
        private TextBox _aboutBox;
        private TextBox _termsBox;
        private ComboBox _variantCombo;
        private ComboBox _pauseCombo;
        private ComboBox _themeCombo;
        private TextBox _capBox;
        private CheckBox _liveCheck;
        private CheckBox _autoPrePolishCheck;
        private CheckBox _selBarCheck;
        private CheckBox _selHoverCheck;
        private CheckBox _doubleCopyCheck;
        private CheckBox _alwaysOrbCheck;
        private CheckBox _autoStartCheck;

        public event Action<AppSettings> SettingsSaved;

        public SettingsWindow(AppSettings settings, ThemeColors theme, string exePath)
        {
            _settings = settings;
            _theme = theme;
            _exePath = exePath;

            Title = "MailPolish 桌面悬浮助手 · 设置";
            Width = 480;
            Height = 650;
            MinWidth = 420;
            MinHeight = 520;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = theme.Bg;
            Foreground = theme.Text;
            FontFamily = new FontFamily("Segoe UI Variable, Segoe UI, Microsoft YaHei UI");
            FontSize = 13;

            BuildUi();
            LoadValues();
        }

        private void BuildUi()
        {
            var outer = new Grid();
            outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(18, 16, 18, 12) };
            var stack = new StackPanel();

            // 标题
            stack.Children.Add(new TextBlock
            {
                Text = "MailPolish 桌面悬浮助手设置",
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = _theme.Text,
                Margin = new Thickness(0, 0, 0, 4)
            });
            var usage = SettingsStore.LoadUsage();
            stack.Children.Add(new TextBlock
            {
                Text = string.Format("今日已调用 {0} 次（约 ${1:F4}） · 本月 {2} 次（约 ${3:F2}）", usage.Calls, usage.Cost, usage.MonthCalls, usage.MonthCost),
                FontSize = 12,
                Foreground = _theme.Muted,
                Margin = new Thickness(0, 0, 0, 14)
            });

            // 卡片 1：DeepSeek Flash & API
            var g1 = MakeGroup("DEEPSEEK FLASH 与 API 配置");
            g1.Children.Add(MakeLabel("DeepSeek API Key"));
            var keyRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _apiKeyBox = new PasswordBox { Padding = new Thickness(8, 6, 8, 6), Background = _theme.Bg, Foreground = _theme.Text, BorderBrush = _theme.BorderStrong };
            _apiKeyPlain = new TextBox { Padding = new Thickness(8, 6, 8, 6), Background = _theme.Bg, Foreground = _theme.Text, BorderBrush = _theme.BorderStrong, Visibility = Visibility.Collapsed };
            Grid.SetColumn(_apiKeyBox, 0);
            Grid.SetColumn(_apiKeyPlain, 0);
            _btnShowKey = MakeButton("显示", false);
            _btnShowKey.Margin = new Thickness(8, 0, 0, 0);
            _btnShowKey.Click += (s, e) => ToggleShowKey();
            Grid.SetColumn(_btnShowKey, 1);
            keyRow.Children.Add(_apiKeyBox);
            keyRow.Children.Add(_apiKeyPlain);
            keyRow.Children.Add(_btnShowKey);
            g1.Children.Add(keyRow);

            var testRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            var btnTest = MakeButton("测试连接", false);
            btnTest.Click += OnTestConnection;
            _testResult = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12, Foreground = _theme.Muted };
            testRow.Children.Add(btnTest);
            testRow.Children.Add(_testResult);
            g1.Children.Add(testRow);

            g1.Children.Add(MakeLabel("模型"));
            _modelCombo = new ComboBox { Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(8, 5, 8, 5) };
            ThemeColors.ApplyModernComboStyle(_modelCombo, _theme);
            _modelCombo.Items.Add(new ComboBoxItem { Tag = "deepseek-flash", Content = "deepseek-flash（V4.1 Flash · 推荐）" });
            _modelCombo.Items.Add(new ComboBoxItem { Tag = "deepseek-v4-pro", Content = "deepseek-v4-pro（更重 · 约贵 4 倍）" });
            g1.Children.Add(_modelCombo);

            _thinkCheck = new CheckBox
            {
                Content = "改写时开启轻思考（更严谨但耗时 3–5 秒；关闭为「⚡ 极速直出」，约 0.5–1.2 秒，可在浮窗右下角随时一键切换）",
                Foreground = _theme.Text,
                Margin = new Thickness(0, 2, 0, 10)
            };
            g1.Children.Add(_thinkCheck);

            var advExp = new Expander { Header = "高级：自定义 API 地址或模型名", Foreground = _theme.Muted, Margin = new Thickness(0, 2, 0, 0) };
            var advStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            advStack.Children.Add(MakeLabel("API 地址（默认 https://api.deepseek.com）"));
            _baseUrlBox = MakeInput();
            advStack.Children.Add(_baseUrlBox);
            advStack.Children.Add(MakeLabel("自定义模型名（留空则使用上方选择）"));
            _customModelBox = MakeInput();
            advStack.Children.Add(_customModelBox);
            advExp.Content = advStack;
            g1.Children.Add(advExp);
            stack.Children.Add(WrapGroup(g1));

            // 卡片 2：外贸/供应链人设与术语
            var g2 = MakeGroup("外贸 / 供应链人设与专业术语保护");
            g2.Children.Add(MakeLabel("关于你的岗位（让 AI 用词更贴合你的日常业务）"));
            _aboutBox = MakeInput(true, 56);
            g2.Children.Add(_aboutBox);
            g2.Children.Add(MakeLabel("专业术语 / 不改动的词（逗号分隔）"));
            _termsBox = MakeInput(true, 56);
            g2.Children.Add(_termsBox);
            stack.Children.Add(WrapGroup(g2));

            // 卡片 3：悬浮与习惯
            var g3 = MakeGroup("悬浮助手与使用习惯");
            _autoPrePolishCheck = new CheckBox { Content = "写完停顿后静默预润色整段回复（按 Alt+Enter 零点击替换，支持中/英文）", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6) };
            _selHoverCheck = new CheckBox { Content = "纯鼠标模式：鼠标悬停在选中文字上满 0.6 秒自动弹出修改建议卡", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6) };
            _doubleCopyCheck = new CheckBox { Content = "DeepL 风格：选中文字后 0.5 秒内连按两下 Ctrl+C+C 直接弹出改写", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6) };
            _selBarCheck = new CheckBox { Content = "划词选中邮件文字后，在选区正上方弹出快捷改写条", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6) };
            _liveCheck = new CheckBox { Content = "关闭自动预润色时，仅在右上角徽标静默提示语法建议", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6) };
            _alwaysOrbCheck = new CheckBox { Content = "未打开 Outlook 时也保留角落助手（方便随时唤出改写/中文直写）", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 6) };
            _autoStartCheck = new CheckBox { Content = "随 Windows 开机自动启动", Foreground = _theme.Text, Margin = new Thickness(0, 0, 0, 10) };
            g3.Children.Add(_autoPrePolishCheck);
            g3.Children.Add(_selHoverCheck);
            g3.Children.Add(_doubleCopyCheck);
            g3.Children.Add(_selBarCheck);
            g3.Children.Add(_liveCheck);
            g3.Children.Add(_alwaysOrbCheck);
            g3.Children.Add(_autoStartCheck);

            var rowGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var leftCol = new StackPanel();
            leftCol.Children.Add(MakeLabel("英语习惯"));
            _variantCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
            ThemeColors.ApplyModernComboStyle(_variantCombo, _theme);
            _variantCombo.Items.Add(new ComboBoxItem { Tag = "US", Content = "美式英语 (US)" });
            _variantCombo.Items.Add(new ComboBoxItem { Tag = "UK", Content = "英式英语 (UK)" });
            leftCol.Children.Add(_variantCombo);
            Grid.SetColumn(leftCol, 0);

            var rightCol = new StackPanel();
            rightCol.Children.Add(MakeLabel("外观主题"));
            _themeCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
            ThemeColors.ApplyModernComboStyle(_themeCombo, _theme);
            _themeCombo.Items.Add(new ComboBoxItem { Tag = "light", Content = "浅色模式（推荐）" });
            _themeCombo.Items.Add(new ComboBoxItem { Tag = "dark", Content = "深色模式" });
            rightCol.Children.Add(_themeCombo);
            Grid.SetColumn(rightCol, 2);

            rowGrid.Children.Add(leftCol);
            rowGrid.Children.Add(rightCol);
            g3.Children.Add(rowGrid);

            var rowGrid2 = new Grid();
            rowGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            rowGrid2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var l2 = new StackPanel();
            l2.Children.Add(MakeLabel("停顿自动预润色间隔"));
            _pauseCombo = new ComboBox { Padding = new Thickness(8, 5, 8, 5) };
            ThemeColors.ApplyModernComboStyle(_pauseCombo, _theme);
            _pauseCombo.Items.Add(new ComboBoxItem { Tag = 1500, Content = "1.5 秒" });
            _pauseCombo.Items.Add(new ComboBoxItem { Tag = 1800, Content = "1.8 秒（推荐）" });
            _pauseCombo.Items.Add(new ComboBoxItem { Tag = 2500, Content = "2.5 秒" });
            _pauseCombo.Items.Add(new ComboBoxItem { Tag = 4000, Content = "4 秒" });
            l2.Children.Add(_pauseCombo);
            Grid.SetColumn(l2, 0);

            var r2 = new StackPanel();
            r2.Children.Add(MakeLabel("每日最多调用次数"));
            _capBox = MakeInput();
            r2.Children.Add(_capBox);
            Grid.SetColumn(r2, 2);

            rowGrid2.Children.Add(l2);
            rowGrid2.Children.Add(r2);
            g3.Children.Add(rowGrid2);
            stack.Children.Add(WrapGroup(g3));

            scroll.Content = stack;
            Grid.SetRow(scroll, 0);
            outer.Children.Add(scroll);

            // 底部保存栏
            var footer = new Border
            {
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Background = _theme.Surface,
                Padding = new Thickness(18, 10, 18, 10)
            };
            var footRow = new DockPanel();
            var hint = new TextBlock { Text = "快捷键：Alt+` 选中直出 · Ctrl+C+C · Ctrl+Shift+M", FontSize = 11.2, Foreground = _theme.Muted, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(hint, Dock.Left);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = MakeButton("取消", false);
            btnCancel.Margin = new Thickness(0, 0, 8, 0);
            btnCancel.Click += (s, e) => Close();
            var btnSave = MakeButton("保存设置", true);
            btnSave.Click += OnSave;
            btns.Children.Add(btnCancel);
            btns.Children.Add(btnSave);
            footRow.Children.Add(hint);
            footRow.Children.Add(btns);
            footer.Child = footRow;
            Grid.SetRow(footer, 1);
            outer.Children.Add(footer);

            Content = outer;
        }

        private StackPanel MakeGroup(string title)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = _theme.Primary,
                Margin = new Thickness(0, 0, 0, 8)
            });
            return sp;
        }

        private Border WrapGroup(StackPanel sp)
        {
            return new Border
            {
                Background = _theme.Surface,
                BorderBrush = _theme.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 11, 12, 12),
                Margin = new Thickness(0, 0, 0, 12),
                Child = sp
            };
        }

        private TextBlock MakeLabel(string text)
        {
            return new TextBlock
            {
                Text = text,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = _theme.TextSoft,
                Margin = new Thickness(0, 0, 0, 4)
            };
        }

        private TextBox MakeInput(bool multiline = false, double height = 0)
        {
            var tb = new TextBox
            {
                Padding = new Thickness(8, 6, 8, 6),
                Background = _theme.Bg,
                Foreground = _theme.Text,
                BorderBrush = _theme.BorderStrong,
                Margin = new Thickness(0, 0, 0, 8),
                AcceptsReturn = multiline,
                TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled
            };
            if (height > 0) tb.Height = height;
            return tb;
        }

        private Button MakeButton(string label, bool primary)
        {
            return new Button
            {
                Content = label,
                Padding = new Thickness(14, 6, 14, 6),
                Background = primary ? _theme.Primary : _theme.Bg,
                Foreground = primary ? Brushes.White : _theme.Text,
                BorderBrush = primary ? _theme.Primary : _theme.BorderStrong,
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
                Cursor = System.Windows.Input.Cursors.Hand
            };
        }

        private void ToggleShowKey()
        {
            if (_apiKeyPlain.Visibility == Visibility.Collapsed)
            {
                _apiKeyPlain.Text = _apiKeyBox.Password;
                _apiKeyBox.Visibility = Visibility.Collapsed;
                _apiKeyPlain.Visibility = Visibility.Visible;
                _btnShowKey.Content = "隐藏";
            }
            else
            {
                _apiKeyBox.Password = _apiKeyPlain.Text;
                _apiKeyPlain.Visibility = Visibility.Collapsed;
                _apiKeyBox.Visibility = Visibility.Visible;
                _btnShowKey.Content = "显示";
            }
        }

        private string CurrentApiKey()
        {
            return (_apiKeyPlain.Visibility == Visibility.Visible ? _apiKeyPlain.Text : _apiKeyBox.Password).Trim();
        }

        private void LoadValues()
        {
            _apiKeyBox.Password = _settings.ApiKey ?? "";
            _apiKeyPlain.Text = _settings.ApiKey ?? "";
            _baseUrlBox.Text = _settings.BaseUrl ?? "https://api.deepseek.com";
            bool known = _settings.Model == "deepseek-flash" || _settings.Model == "deepseek-v4-pro";
            SelectByTag(_modelCombo, known ? _settings.Model : "deepseek-flash");
            _customModelBox.Text = known ? "" : (_settings.Model ?? "");
            _thinkCheck.IsChecked = _settings.RewriteThinking;
            _aboutBox.Text = _settings.About ?? "";
            _termsBox.Text = _settings.Terms ?? "";
            SelectByTag(_variantCombo, _settings.Variant == "UK" ? "UK" : "US");
            SelectByTag(_themeCombo, _settings.Theme == "dark" ? "dark" : "light");
            SelectByTag(_pauseCombo, _settings.PauseMs);
            _capBox.Text = _settings.DailyCap.ToString();
            _autoPrePolishCheck.IsChecked = _settings.AutoPrePolish;
            _selHoverCheck.IsChecked = _settings.SelectionHoverAutoPolish;
            _doubleCopyCheck.IsChecked = _settings.DoubleCopyTrigger;
            _selBarCheck.IsChecked = _settings.SelectionBarEnabled;
            _liveCheck.IsChecked = _settings.LiveEnabled;
            _alwaysOrbCheck.IsChecked = _settings.AlwaysShowOrb;
            _autoStartCheck.IsChecked = SettingsStore.IsAutoStartEnabled();
        }

        private static void SelectByTag(ComboBox cb, object tag)
        {
            foreach (ComboBoxItem item in cb.Items)
            {
                if (item.Tag != null && item.Tag.ToString() == tag.ToString())
                {
                    cb.SelectedItem = item;
                    return;
                }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        private AppSettings CollectForm()
        {
            var s = new AppSettings
            {
                ApiKey = CurrentApiKey(),
                BaseUrl = string.IsNullOrWhiteSpace(_baseUrlBox.Text) ? "https://api.deepseek.com" : _baseUrlBox.Text.Trim(),
                Model = !string.IsNullOrWhiteSpace(_customModelBox.Text)
                    ? _customModelBox.Text.Trim()
                    : (((ComboBoxItem)_modelCombo.SelectedItem).Tag ?? "deepseek-flash").ToString(),
                RewriteThinking = _thinkCheck.IsChecked == true,
                PerfSchemaVersion = Math.Max(1, _settings.PerfSchemaVersion),
                About = _aboutBox.Text.Trim(),
                Terms = _termsBox.Text.Trim(),
                Variant = (((ComboBoxItem)_variantCombo.SelectedItem).Tag ?? "US").ToString(),
                Theme = (((ComboBoxItem)_themeCombo.SelectedItem).Tag ?? "light").ToString(),
                PauseMs = int.Parse((((ComboBoxItem)_pauseCombo.SelectedItem).Tag ?? 1800).ToString()),
                AutoPrePolish = _autoPrePolishCheck.IsChecked == true,
                SelectionHoverAutoPolish = _selHoverCheck.IsChecked == true,
                DoubleCopyTrigger = _doubleCopyCheck.IsChecked == true,
                SelectionBarEnabled = _selBarCheck.IsChecked == true,
                LiveEnabled = _liveCheck.IsChecked == true,
                AlwaysShowOrb = _alwaysOrbCheck.IsChecked == true,
                LastDirection = _settings.LastDirection,
                LastScenario = _settings.LastScenario,
                LastStrength = _settings.LastStrength,
                DockAnchor = _settings.DockAnchor,
                DockOffsetX = _settings.DockOffsetX,
                DockOffsetY = _settings.DockOffsetY
            };
            int cap;
            if (!int.TryParse(_capBox.Text.Trim(), out cap)) cap = 500;
            s.DailyCap = Math.Max(10, Math.Min(10000, cap));
            return s;
        }

        private async void OnTestConnection(object sender, RoutedEventArgs e)
        {
            var probe = CollectForm();
            if (string.IsNullOrWhiteSpace(probe.ApiKey))
            {
                _testResult.Foreground = _theme.Err;
                _testResult.Text = "请先填写 API Key";
                return;
            }
            _testResult.Foreground = _theme.Muted;
            _testResult.Text = "正在测试 " + probe.Model + "…";
            try
            {
                await AiClient.TestConnectionAsync(probe, CancellationToken.None);
                _testResult.Foreground = _theme.Ok;
                _testResult.Text = "✓ 连接成功（" + probe.Model + "）";
            }
            catch (Exception ex)
            {
                _testResult.Foreground = _theme.Err;
                _testResult.Text = "✗ " + ex.Message;
            }
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            var s = CollectForm();
            if (!s.BaseUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show("API 地址必须以 https:// 开头。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            SettingsStore.Save(s);
            SettingsStore.SetAutoStart(_autoStartCheck.IsChecked == true, _exePath);
            if (SettingsSaved != null) SettingsSaved(s);
            Close();
        }
    }
}
