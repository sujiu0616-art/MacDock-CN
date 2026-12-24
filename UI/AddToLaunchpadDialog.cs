using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// 统一「添加应用到启动台」对话框：
///   · 本地应用：选择 .exe / .lnk，写入启动台手动条目（与 Explorer 右键「添加到启动台」同一套数据）；
///   · 网页应用：填名称 + 网址，也写入启动台；首次添加会联网抓一次网站图标并缓存，
///     点击时用 Chrome/Edge 的 --app=URL 独立窗口打开（没装时退回默认浏览器）。
/// 所有圆角统一走 <see cref="Squircle"/> / <see cref="SquircleSurface"/>。
/// </summary>
internal sealed class AddToLaunchpadDialog : Window
{
    readonly UiTheme _theme;
    readonly FontFamily _font = Typo.Ui;
    readonly TextBox _localPath;
    readonly TextBox _webName;
    readonly TextBox _webUrl;
    readonly StackPanel _localPanel;
    readonly StackPanel _webPanel;
    readonly TextBlock _status;
    readonly SquircleSurface _localTab;
    readonly SquircleSurface _webTab;
    readonly SquircleSurface _addButton;
    readonly SquircleSurface _cancelButton;
    readonly SquircleToggle _addToDock;
    readonly TextBlock _addLabel;
    bool _webMode;
    bool _busy;
    bool _loading = true;

    public AddToLaunchpadDialog()
    {
        _theme = new UiTheme(Theme.IsDark);
        Title = "添加应用到启动台";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = _font;
        Foreground = _theme.Text;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);

        var body = new StackPanel { Margin = new Thickness(20, 4, 20, 18) };

        // 本地/网页 分段切换
        var tabs = new Grid { Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Left };
        tabs.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tabs.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var tabHost = new SquircleSurface
        {
            Background = _theme.Field,
            Radius = 10,
            Padding = new Thickness(3),
        };
        var tabRow = new StackPanel { Orientation = Orientation.Horizontal };
        _localTab = TabButton("本地应用", true);
        _webTab = TabButton("网页应用", false);
        _localTab.MouseLeftButtonUp += (_, e) => { e.Handled = true; SetMode(false); };
        _webTab.MouseLeftButtonUp += (_, e) => { e.Handled = true; SetMode(true); };
        tabRow.Children.Add(_localTab);
        tabRow.Children.Add(_webTab);
        tabHost.Child = tabRow;
        tabs.Children.Add(tabHost);
        body.Children.Add(tabs);

        // 本地应用面板
        _localPanel = new StackPanel();
        _localPanel.Children.Add(Caption("应用文件"));
        _localPath = Field(null);
        var browse = SmallButton("选择文件…", accent: false);
        browse.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            BrowseLocal();
        };
        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var pathBox = FieldHost(_localPath, new Thickness(10, 0, 8, 0));
        pathRow.Children.Add(pathBox);
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        _localPanel.Children.Add(pathRow);
        _localPanel.Children.Add(Hint("支持 .exe 或 .lnk；添加后会出现在启动台，右键可「从启动台移除」。"));
        body.Children.Add(_localPanel);

        // 网页应用面板
        _webPanel = new StackPanel { Visibility = Visibility.Collapsed };
        _webPanel.Children.Add(Caption("名称"));
        _webName = Field("例如：哔哩哔哩");
        _webPanel.Children.Add(FieldHost(_webName, new Thickness(10, 0, 10, 0)));
        _webPanel.Children.Add(Caption("网址", top: 12));
        _webUrl = Field("https://");
        _webPanel.Children.Add(FieldHost(_webUrl, new Thickness(10, 0, 10, 0)));
        _webPanel.Children.Add(Hint("首次添加会联网获取一次网站图标并缓存到本地；点击时用 Chrome/Edge 以独立应用窗口打开（没有时用默认浏览器）。"));
        body.Children.Add(_webPanel);

        // 同时加入顶部 Dock（默认不勾选，由用户自己决定）
        _addToDock = new SquircleToggle(_theme, false)
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };
        var dockText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var dockTitle = new TextBlock
        {
            Text = "同时添加到拓展坞",
            FontFamily = _font,
            FontSize = 12.5,
            Foreground = _theme.Text,
        };
        Typo.Crisp(dockTitle);
        var dockHint = new TextBlock
        {
            Text = "勾选后应用也会固定到顶部 Dock",
            FontFamily = _font,
            FontSize = 11.5,
            Foreground = _theme.Muted,
            Margin = new Thickness(0, 2, 0, 0),
        };
        Typo.Crisp(dockHint);
        dockText.Children.Add(dockTitle);
        dockText.Children.Add(dockHint);
        var dockRow = new Grid { Margin = new Thickness(2, 14, 2, 0) };
        dockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dockRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dockRow.Children.Add(dockText);
        Grid.SetColumn(_addToDock, 1);
        dockRow.Children.Add(_addToDock);
        dockRow.Cursor = Cursors.Hand;
        dockRow.MouseLeftButtonUp += (_, e) => { e.Handled = true; _addToDock.IsChecked = !_addToDock.IsChecked; };
        body.Children.Add(dockRow);

        _status = new TextBlock
        {
            FontFamily = _font,
            FontSize = 12,
            Foreground = _theme.Muted,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 18,
            Margin = new Thickness(2, 10, 2, 4),
        };
        Typo.Crisp(_status);
        body.Children.Add(_status);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 6, 0, 0),
        };
        _cancelButton = SmallButton("取消", accent: false);
        _cancelButton.Margin = new Thickness(0, 0, 8, 0);
        _cancelButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_busy) Close(); };
        _addButton = SmallButton("添加", accent: true);
        _addLabel = (TextBlock)_addButton.Child!;
        _addButton.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_busy) _ = SubmitAsync(); };
        actions.Children.Add(_cancelButton);
        actions.Children.Add(_addButton);
        body.Children.Add(actions);

        var inner = new Grid();
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        inner.Children.Add(TitleBar());
        var divider = new Border { Height = 1, Background = _theme.Divider };
        Grid.SetRow(divider, 1);
        inner.Children.Add(divider);
        Grid.SetRow(body, 2);
        inner.Children.Add(body);

        var frame = new SquircleSurface
        {
            Background = _theme.Window,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 16,
            Margin = new Thickness(18),
            Effect = new DropShadowEffect
            {
                BlurRadius = 28,
                ShadowDepth = 6,
                Direction = 270,
                Opacity = _theme.IsDark ? 0.5 : 0.24,
                Color = Colors.Black,
            },
            Child = inner,
        };
        Content = frame;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { if (!_busy) Close(); e.Handled = true; }
            else if (e.Key == Key.Enter) { if (!_busy) { _ = SubmitAsync(); e.Handled = true; } }
        };
        Loaded += (_, _) =>
        {
            _loading = false;
            _localPath.Focus();
        };
        SetMode(false);
    }

    UIElement TitleBar()
    {
        var bar = new Grid { Background = Brushes.Transparent, Height = 46 };
        bar.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock
        {
            Text = "添加应用到启动台",
            FontFamily = _font,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = _theme.Text,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(20, 0, 0, 0),
        };
        Typo.Crisp(title);
        bar.Children.Add(title);
        var close = new SquircleSurface
        {
            Width = 28,
            Height = 28,
            Radius = 14,
            Background = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
            Cursor = Cursors.Hand,
            Child = new TextBlock
            {
                Text = "\uE8BB",
                FontFamily = Typo.Icons,
                FontSize = 11,
                Foreground = _theme.Muted,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        close.MouseEnter += (_, _) => close.Background = _theme.CloseHover;
        close.MouseLeave += (_, _) => close.Background = Brushes.Transparent;
        // 标题栏 DragMove 在冒泡阶段接手 MouseDown，先拦住它否则点叉会被拖动吞掉。
        close.MouseLeftButtonDown += (_, e) => { e.Handled = true; };
        close.MouseLeftButtonUp += (_, e) => { e.Handled = true; if (!_busy) Close(); };
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);
        return bar;
    }

    SquircleSurface TabButton(string text, bool selected)
    {
        var label = new TextBlock
        {
            Text = text,
            FontFamily = _font,
            FontSize = 12.5,
            Foreground = selected ? _theme.Text : _theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typo.Crisp(label);
        return new SquircleSurface
        {
            Child = label,
            Radius = 8,
            Padding = new Thickness(14, 6, 14, 6),
            Background = selected ? _theme.Card : Brushes.Transparent,
            Cursor = Cursors.Hand,
        };
    }

    void SetMode(bool web)
    {
        _webMode = web;
        _localPanel.Visibility = web ? Visibility.Collapsed : Visibility.Visible;
        _webPanel.Visibility = web ? Visibility.Visible : Visibility.Collapsed;
        _localTab.Background = web ? Brushes.Transparent : _theme.Card;
        _webTab.Background = web ? _theme.Card : Brushes.Transparent;
        ((TextBlock)_localTab.Child!).Foreground = web ? _theme.Muted : _theme.Text;
        ((TextBlock)_webTab.Child!).Foreground = web ? _theme.Text : _theme.Muted;
        _status.Text = "";
        if (!_loading)
        {
            if (web) _webName.Focus();
            else _localPath.Focus();
        }
    }

    TextBlock Caption(string text, double top = 0) => new()
    {
        Text = text,
        FontFamily = _font,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = _theme.Muted,
        Margin = new Thickness(2, top == 0 ? 0 : top, 0, 6),
    };

    TextBlock Hint(string text) => new()
    {
        Text = text,
        FontFamily = _font,
        FontSize = 11.5,
        Foreground = _theme.Muted,
        TextWrapping = TextWrapping.Wrap,
        LineHeight = 17,
        Margin = new Thickness(2, 8, 2, 0),
    };

    TextBox Field(string? placeholder)
    {
        var box = new TextBox
        {
            Height = 36,
            Padding = new Thickness(0),
            Margin = new Thickness(0),
            BorderThickness = new Thickness(0),
            BorderBrush = Brushes.Transparent,
            Background = Brushes.Transparent,
            Foreground = _theme.Text,
            CaretBrush = _theme.Text,
            SelectionBrush = _theme.Accent,
            FontFamily = _font,
            FontSize = 13,
            VerticalContentAlignment = VerticalAlignment.Center,
            FocusVisualStyle = null,
        };
        if (!string.IsNullOrEmpty(placeholder)) box.Tag = placeholder;
        return box;
    }

    UIElement FieldHost(TextBox box, Thickness padding)
    {
        var content = new Grid();
        TextBlock? tip = null;
        if (box.Tag is string placeholder && placeholder.Length > 0)
        {
            tip = new TextBlock
            {
                Text = placeholder,
                FontFamily = _font,
                FontSize = 12.5,
                Foreground = _theme.Muted,
                Opacity = 0.65,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(10, 0, 0, 0),
                IsHitTestVisible = false,
                Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed,
            };
            Typo.Crisp(tip);
            content.Children.Add(tip);
            var hint = tip;
            box.TextChanged += (_, _) => hint.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
            box.GotKeyboardFocus += (_, _) => hint.Visibility = Visibility.Collapsed;
            box.LostKeyboardFocus += (_, _) => hint.Visibility = string.IsNullOrEmpty(box.Text) ? Visibility.Visible : Visibility.Collapsed;
        }
        content.Children.Add(box);
        var host = new SquircleSurface
        {
            Background = _theme.Field,
            BorderBrush = _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 9,
            Padding = padding,
            Child = content,
        };
        box.GotKeyboardFocus += (_, _) => host.BorderBrush = _theme.Accent;
        box.LostKeyboardFocus += (_, _) => host.BorderBrush = _theme.Border;
        return host;
    }

    SquircleSurface SmallButton(string text, bool accent)
    {
        Brush background = accent ? _theme.Accent : _theme.Field;
        Brush hover = accent ? _theme.Accent : _theme.FieldHover;
        Brush foreground = accent ? Brushes.White : _theme.Text;
        var label = new TextBlock
        {
            Text = text,
            FontFamily = _font,
            FontSize = 12.5,
            FontWeight = accent ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = foreground,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typo.Crisp(label);
        var button = new SquircleSurface
        {
            Background = background,
            BorderBrush = accent ? Brushes.Transparent : _theme.Border,
            BorderThickness = new Thickness(1),
            Radius = 9,
            Padding = new Thickness(14, 7, 14, 7),
            MinWidth = 72,
            Cursor = Cursors.Hand,
            Child = label,
        };
        button.MouseEnter += (_, _) => { if (button.IsEnabled) button.Background = hover; };
        button.MouseLeave += (_, _) => { if (button.IsEnabled) button.Background = background; };
        return button;
    }

    void BrowseLocal()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择应用",
            Filter = "应用或快捷方式|*.exe;*.lnk|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dlg.ShowDialog(this) == true)
        {
            _localPath.Text = dlg.FileName;
            _status.Text = "";
        }
    }

    async Task SubmitAsync()
    {
        if (_busy) return;
        _status.Text = "";
        bool alsoDock = _addToDock.IsChecked;
        if (!_webMode)
        {
            string path = Environment.ExpandEnvironmentVariables(_localPath.Text.Trim().Trim('"'));
            if (path.Length == 0)
            {
                _status.Text = "请选择 .exe 或 .lnk 应用文件";
                return;
            }
            bool allowed = path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                           || path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
            if (!allowed || !System.IO.File.Exists(path))
            {
                _status.Text = "请选择有效的 .exe 或 .lnk 文件";
                return;
            }
            _busy = true;
            _addButton.IsEnabled = false;
            _addButton.Opacity = 0.5;
            _status.Text = "正在添加到启动台…";
            try
            {
                var result = await Task.Run(() =>
                {
                    int n = LaunchpadPins.Pin([path], out int existing);
                    bool dockFailed = false;
                    if (alsoDock && (n > 0 || existing > 0))
                        dockFailed = PinnedEntries.Pin([path]) < 0;
                    return (Added: n, Existing: existing, DockFailed: dockFailed);
                });
                if (result.DockFailed)
                {
                    _status.Text = "已加入启动台，但固定到程序坞时保存配置失败";
                    return;
                }
                if (result.Added > 0 || (result.Added == 0 && result.Existing > 0 && alsoDock))
                {
                    DialogResult = true;
                    Close();
                    return;
                }
                _status.Text = result.Added == 0 ? "该应用已在启动台中" : result.Added == -1 ? "保存配置失败" : "请选择有效的 .exe 或 .lnk 文件";
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Adding local app to Launchpad");
                _status.Text = "添加失败，详情见日志";
            }
            finally
            {
                _busy = false;
                _addButton.IsEnabled = true;
                _addButton.Opacity = 1;
            }
            return;
        }

        string name = _webName.Text.Trim();
        if (name.Length == 0)
        {
            _status.Text = "请输入应用名称";
            _webName.Focus();
            return;
        }
        if (!WebApps.TryNormalizeUrl(_webUrl.Text, out string url))
        {
            _status.Text = "请输入有效的网址（例如 https://www.example.com）";
            _webUrl.Focus();
            return;
        }
        if (LaunchpadPins.WebAppExists(url))
        {
            if (alsoDock)
            {
                await Task.Run(() => LaunchpadPins.PinWebAppToDock(name, url, WebApps.IconPathFor(url)));
                DialogResult = true;
                Close();
                return;
            }
            _status.Text = "该网址已在启动台中";
            return;
        }

        _busy = true;
        _addButton.IsEnabled = false;
        _addButton.Opacity = 0.5;
        _addLabel.Text = "添加中…";
        _status.Text = "正在联网获取网站图标并缓存到本地…";
        try
        {
            string iconPath = await Task.Run(() => WebApps.EnsureIcon(name, url));
            int added = LaunchpadPins.AddWebApp(name, url, iconPath, out bool duplicated);
            if (added > 0 || (duplicated && alsoDock))
            {
                if (alsoDock) await Task.Run(() => LaunchpadPins.PinWebAppToDock(name, url, iconPath));
                DialogResult = true;
                Close();
                return;
            }
            _status.Text = duplicated ? "该网址已在启动台中" : added == -1 ? "保存配置失败" : "网址无效";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Adding web app to Launchpad");
            _status.Text = "添加失败，详情见日志";
        }
        finally
        {
            _busy = false;
            _addButton.IsEnabled = true;
            _addButton.Opacity = 1;
            _addLabel.Text = "添加";
        }
    }

    /// <summary>弹出对话框；添加成功返回 true。</summary>
    public static bool Ask(Window? owner)
    {
        var dialog = new AddToLaunchpadDialog();
        if (owner is not null && owner.IsVisible) dialog.Owner = owner;
        return dialog.ShowDialog() == true;
    }
}
