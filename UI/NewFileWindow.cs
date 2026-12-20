using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>
/// Standalone companion launched by the Start-menu shortcut: `MacDock.exe --new-file`.
/// It is intentionally independent from Dock lifetime so creating a file works whether Dock is running or not.
/// </summary>
internal sealed class NewFileWindow : Window
{
    readonly bool _dark;
    readonly Brush _fg, _muted, _fieldBg, _fieldBorder;
    readonly TextBox _path;
    readonly TextBox _name;
    readonly ComboBox _types;
    readonly CheckBox _openAfter;
    readonly TextBlock _extension;
    readonly TextBlock _error;
    readonly TextBlock _heading, _subtitle;
    readonly StackPanel _typeSection;
    readonly Button _modeFile, _modeFolder, _create;
    bool _folderMode;

    public static int RunStandalone()
    {
        using var mutex = new Mutex(true, @"Local\MacDock.NewFile", out bool first);
        if (!first) return 0;
        Theme.Refresh();
        Theme.SetMode(DockConfig.LoadOrCreate().Settings.Theme);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        return app.Run(new NewFileWindow());
    }

    public NewFileWindow()
    {
        _dark = Theme.IsDark;
        _fg = Solid(_dark ? "#F5F5F7" : "#17181B");
        _muted = Solid(_dark ? "#A6AAB4" : "#666C78");
        _fieldBg = Solid(_dark ? "#FF30323A" : "#FFFFFFFF");
        _fieldBorder = Solid(_dark ? "#FF4A4D59" : "#FFD5D9E2");
        var surface = Solid(_dark ? "#FF222329" : "#FFF9F9FC");
        var line = Solid(_dark ? "#33FFFFFF" : "#1F000000");

        Title = "新建文件 · MacDock";
        try { Icon = BitmapFrame.Create(new Uri(Path.Combine(AppContext.BaseDirectory, "MacDockNewFile.ico"), UriKind.Absolute), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); } catch { /* icon is cosmetic; installer shortcut still carries it */ }
        Width = 590;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;
        ShowInTaskbar = true;
        FontFamily = Typo.Ui;
        Foreground = _fg;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var root = new SquircleSurface
        {
            Margin = new Thickness(20),
            Padding = new Thickness(28, 24, 28, 26),
            Radius = 22,
            Background = surface,
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 5, Direction = 270, Opacity = _dark ? 0.5 : 0.24, Color = Colors.Black },
        };
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

        var body = new StackPanel();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel();
        _heading = new TextBlock { Text = "新建文件", FontSize = 25, FontWeight = FontWeights.SemiBold, Foreground = _fg };
        _subtitle = new TextBlock { Text = "选择位置、文件名和类型，由 MacDock 立即创建。", FontSize = 13, Foreground = _muted, Margin = new Thickness(0, 5, 0, 0) };
        titles.Children.Add(_heading);
        titles.Children.Add(_subtitle);
        header.Children.Add(titles);
        var close = new Button
        {
            Content = "\uE8BB", FontFamily = Typo.Icons, FontSize = 12, Width = 34, Height = 34,
            Background = Brushes.Transparent, Foreground = _muted, BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand, ToolTip = "关闭 (Esc)", VerticalAlignment = VerticalAlignment.Top,
        };
        Grid.SetColumn(close, 1);
        close.Click += (_, _) => Close();
        header.Children.Add(close);
        body.Children.Add(header);

        var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        _modeFile = SmallButton("文件", false);
        _modeFile.MinWidth = 92;
        _modeFile.Margin = new Thickness(0, 0, 8, 0);
        _modeFile.Click += (_, _) => SetMode(false);
        _modeFolder = SmallButton("文件夹", false);
        _modeFolder.MinWidth = 92;
        _modeFolder.Click += (_, _) => SetMode(true);
        modes.Children.Add(_modeFile);
        modes.Children.Add(_modeFolder);
        body.Children.Add(modes);

        body.Children.Add(Caption("保存位置"));
        var pathRow = new Grid();
        pathRow.ColumnDefinitions.Add(new ColumnDefinition());
        pathRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _path = new TextBox { Text = DefaultDirectory(), FontSize = 13.5, Foreground = _fg, Background = Brushes.Transparent, BorderThickness = new Thickness(0), CaretBrush = _fg, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0), Height = 27 };
        pathRow.Children.Add(WrapField(_path));
        var browse = SmallButton("浏览…", false);
        browse.Margin = new Thickness(8, 0, 0, 0);
        browse.Click += (_, _) => BrowseFolder();
        Grid.SetColumn(browse, 1);
        pathRow.Children.Add(browse);
        body.Children.Add(pathRow);

        var quick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 18) };
        quick.Children.Add(QuickButton("桌面", Environment.SpecialFolder.DesktopDirectory));
        quick.Children.Add(QuickButton("文档", Environment.SpecialFolder.MyDocuments));
        quick.Children.Add(QuickButton("下载", Environment.SpecialFolder.UserProfile, "Downloads"));
        body.Children.Add(quick);

        body.Children.Add(Caption("文件名"));
        var nameRow = new Grid();
        nameRow.ColumnDefinitions.Add(new ColumnDefinition());
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _name = new TextBox { Text = "未命名", FontSize = 15, FontWeight = FontWeights.Medium, Foreground = _fg, Background = Brushes.Transparent, BorderThickness = new Thickness(0), CaretBrush = _fg, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0), Height = 29 };
        _name.TextChanged += (_, _) => HideError();
        nameRow.Children.Add(WrapField(_name));
        _extension = new TextBlock { FontSize = 14, Foreground = _muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 2, 0) };
        Grid.SetColumn(_extension, 1);
        nameRow.Children.Add(_extension);
        body.Children.Add(nameRow);

        _types = new ComboBox
        {
            ItemsSource = NewFileService.Presets, DisplayMemberPath = nameof(NewFilePreset.Label), SelectedIndex = 0,
            FontSize = 13.5, Foreground = _fg, Background = _fieldBg, BorderBrush = _fieldBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(9, 7, 9, 7), Height = 40, VerticalContentAlignment = VerticalAlignment.Center,
        };
        _types.SelectionChanged += (_, _) =>
        {
            _extension.Text = _types.SelectedItem is NewFilePreset p ? p.Extension : "";
            HideError();
        };
        _extension.Text = NewFileService.Presets[0].Extension;
        _typeSection = new StackPanel();
        _typeSection.Children.Add(Caption("文件类型"));
        _typeSection.Children.Add(_types);
        body.Children.Add(_typeSection);

        _openAfter = new CheckBox { Content = "创建后用默认程序打开", IsChecked = true, Foreground = _fg, FontSize = 13.5, Margin = new Thickness(0, 17, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        body.Children.Add(_openAfter);

        _error = new TextBlock { Foreground = Solid(_dark ? "#FF8A8F" : "#C42B36"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 11, 0, 0), Visibility = Visibility.Collapsed };
        body.Children.Add(_error);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancel = SmallButton("取消", false);
        cancel.Margin = new Thickness(0, 0, 10, 0);
        cancel.Click += (_, _) => Close();
        _create = SmallButton("创建文件", true);
        _create.IsDefault = true;
        _create.Click += (_, _) => TryCreate();
        actions.Children.Add(cancel);
        actions.Children.Add(_create);
        body.Children.Add(actions);

        root.Child = body;
        Content = root;
        SetMode(false);
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { _name.Focus(); _name.SelectAll(); }));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    static Brush Solid(string hex) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    TextBlock Caption(string text) => new() { Text = text, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = _muted, Margin = new Thickness(0, 0, 0, 6) };

    SquircleSurface WrapField(UIElement child) => new()
    {
        Background = _fieldBg, BorderBrush = _fieldBorder, BorderThickness = new Thickness(1), Radius = 8,
        Padding = new Thickness(11, 5, 11, 5), Child = child,
    };

    Button SmallButton(string text, bool primary)
    {
        var b = new Button
        {
            Content = text, FontSize = 13.5, FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Padding = new Thickness(16, 8, 16, 8), MinWidth = 82, Cursor = Cursors.Hand,
            Background = primary ? Solid("#007AFF") : _fieldBg,
            Foreground = primary ? Brushes.White : _fg,
            BorderBrush = primary ? Solid("#007AFF") : _fieldBorder,
            BorderThickness = new Thickness(1),
        };
        return b;
    }

    Button QuickButton(string text, Environment.SpecialFolder folder, string? child = null)
    {
        string path = Environment.GetFolderPath(folder);
        if (!string.IsNullOrEmpty(child)) path = Path.Combine(path, child);
        var b = SmallButton(text, false);
        b.Padding = new Thickness(12, 4, 12, 4);
        b.MinWidth = 0;
        b.FontSize = 12.5;
        b.Margin = new Thickness(0, 0, 7, 0);
        b.Click += (_, _) => { _path.Text = path; HideError(); };
        return b;
    }

    static string DefaultDirectory()
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (Directory.Exists(desktop)) return desktop;
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(docs) ? docs : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    void BrowseFolder()
    {
        string current = _path.Text.Trim().Trim('"');
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "选择保存位置", InitialDirectory = Directory.Exists(current) ? current : DefaultDirectory() };
        if (dlg.ShowDialog(this) == true)
        {
            _path.Text = dlg.FolderName;
            HideError();
        }
    }

    void SetMode(bool folder)
    {
        _folderMode = folder;
        _heading.Text = folder ? "新建文件夹" : "新建文件";
        _subtitle.Text = folder ? "选择位置和名称，由 MacDock 创建空文件夹。" : "选择位置、文件名和类型，由 MacDock 立即创建。";
        Title = (folder ? "新建文件夹" : "新建文件") + " · MacDock";
        _typeSection.Visibility = folder ? Visibility.Collapsed : Visibility.Visible;
        _extension.Visibility = folder ? Visibility.Collapsed : Visibility.Visible;
        if (folder && _name.Text == "未命名") _name.Text = "新建文件夹";
        if (!folder && _name.Text == "新建文件夹") _name.Text = "未命名";
        _openAfter.Content = folder ? "创建后用资源管理器打开" : "创建后用默认程序打开";
        _create.Content = folder ? "创建文件夹" : "创建文件";
        StyleMode(_modeFile, !folder);
        StyleMode(_modeFolder, folder);
        HideError();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { _name.Focus(); _name.SelectAll(); }));
    }

    void StyleMode(Button button, bool selected)
    {
        button.Background = selected ? Solid("#007AFF") : _fieldBg;
        button.Foreground = selected ? Brushes.White : _fg;
        button.BorderBrush = selected ? Solid("#007AFF") : _fieldBorder;
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    void TryCreate()
    {
        try
        {
            string target;
            if (_folderMode) target = NewFileService.CreateFolder(_path.Text, _name.Text);
            else
            {
                string ext = _types.SelectedItem is NewFilePreset p ? p.Extension : "";
                target = NewFileService.Create(_path.Text, _name.Text, ext);
            }
            string noun = _folderMode ? "文件夹" : "文件";
            if (_openAfter.IsChecked == true)
            {
                try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
                catch (Exception ex)
                {
                    Log.Error(ex, "New item created but could not be opened");
                    MessageBox.Show(this, noun + "已创建，但无法自动打开：\n" + target + "\n\n" + ex.Message, "新建" + noun, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            Close();
        }
        catch (NewFileException ex) { ShowError(ex.Message); }
        catch (Exception ex)
        {
            Log.Error(ex, "New item creation failed");
            ShowError((_folderMode ? "无法创建文件夹：" : "无法创建文件：") + ex.Message);
        }
    }

    void ShowError(string message)
    {
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
    }

    void HideError() => _error.Visibility = Visibility.Collapsed;
}
