using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MacDock.Core;

namespace MacDock.UI;

/// <summary>设置页「关于」分区：版本信息 / 软件更新 / 自动检查更新 / GitHub 仓库。</summary>
internal sealed partial class SettingsWindow
{
    TextBlock _updateStatus = null!;
    TextBlock _updateNotes = null!;
    SquircleSurface _updateButton = null!;
    TextBlock _updateLabel = null!;
    CancellationTokenSource? _updateCts;
    UpdateInfo? _availableUpdate;
    bool _busyUpdate;

    UIElement AboutSection() => Section(Loc.T("About"),
        BuildVersionRow(),
        BuildUpdateRow(),
        BuildToggleRow(Loc.T("Check for updates automatically"),
            Loc.T("Check in the background when the app opens, and only notify when a new version is available"),
            _settings.AutoCheckUpdates, v => _settings.AutoCheckUpdates = v),
        BuildRepoRow());

    static ImageSource? LoadAppIcon()
    {
        try
        {
            string path = System.IO.Path.Combine(AppContext.BaseDirectory, "MacDock.ico");
            if (!System.IO.File.Exists(path)) return null;
            using var stream = System.IO.File.OpenRead(path);
            var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
        }
        catch (Exception)
        {
            return null;
        }
    }

    UIElement BuildVersionRow()
    {
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var iconImage = new Image { Source = LoadAppIcon(), Stretch = Stretch.Uniform, Width = 26, Height = 26 };
        var iconBox = new SquircleSurface
        {
            Width = 40,
            Height = 40,
            Radius = 10,
            Background = _theme.Field,
            Padding = new Thickness(7),
            Margin = new Thickness(0, 0, 12, 0),
            Child = iconImage,
            VerticalAlignment = VerticalAlignment.Center,
        };
        left.Children.Add(iconBox);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = AppInfo.Name, FontFamily = _font, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = _theme.Text };
        Typo.Crisp(name);
        var version = new TextBlock
        {
            Text = Loc.T("Version {0}", AppInfo.Version) + " · .NET 10 · WPF",
            FontFamily = _font,
            FontSize = 11.5,
            Foreground = _subtle,
            Margin = new Thickness(0, 2, 0, 0),
        };
        Typo.Crisp(version);
        text.Children.Add(name);
        text.Children.Add(version);
        left.Children.Add(text);

        var copyGlyph = new TextBlock
        {
            Text = "\uE8C8",
            FontFamily = Typo.Icons,
            FontSize = 13,
            Foreground = _theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var copy = new SquircleSurface
        {
            Width = 30,
            Height = 30,
            Radius = 8,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = Loc.T("Copy version information"),
            Child = copyGlyph,
        };
        copy.MouseEnter += (_, _) => copy.Background = _theme.CloseHover;
        copy.MouseLeave += (_, _) => copy.Background = Brushes.Transparent;
        copy.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try { Clipboard.SetText($"{AppInfo.Name} {AppInfo.Version} · .NET 10 · WPF"); }
            catch (Exception ex) { Log.Error(ex, "Copying version information"); }
        };

        var grid = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(copy, 1);
        grid.Children.Add(copy);
        return grid;
    }

    UIElement BuildUpdateRow()
    {
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = Loc.T("Software Update"), FontFamily = _font, FontSize = 13.5, Foreground = _text };
        Typo.Crisp(title);
        _updateStatus = new TextBlock
        {
            Text = Loc.T("Check for and install new versions"),
            FontFamily = _font,
            FontSize = 11.5,
            Foreground = _subtle,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        };
        Typo.Crisp(_updateStatus);
        left.Children.Add(title);
        left.Children.Add(_updateStatus);

        _updateLabel = new TextBlock
        {
            Text = Loc.T("Check for updates"),
            FontFamily = _font,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typo.Crisp(_updateLabel);
        _updateButton = new SquircleSurface
        {
            Background = _theme.Accent,
            Radius = 9,
            Padding = new Thickness(13, 7, 13, 7),
            MinWidth = 76,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0),
            Cursor = Cursors.Hand,
            Child = _updateLabel,
        };
        _updateButton.MouseEnter += (_, _) => { if (_updateButton.IsEnabled) _updateButton.Opacity = 0.86; };
        _updateButton.MouseLeave += (_, _) => _updateButton.Opacity = _updateButton.IsEnabled ? 1 : 0.5;
        _updateButton.MouseLeftButtonUp += async (_, e) =>
        {
            e.Handled = true;
            await OnUpdateButtonAsync();
        };

        var grid = new Grid { Margin = new Thickness(0, 6, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(_updateButton, 1);
        grid.Children.Add(_updateButton);

        _updateNotes = new TextBlock
        {
            FontFamily = _font,
            FontSize = 11.5,
            Foreground = _subtle,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 16,
            Margin = new Thickness(0, 2, 0, 6),
            Visibility = Visibility.Collapsed,
        };
        Typo.Crisp(_updateNotes);
        var wrap = new StackPanel();
        wrap.Children.Add(grid);
        wrap.Children.Add(_updateNotes);

        if (UpdateChecker.Cached is { } cached) ApplyUpdateResult(cached);
        return wrap;
    }

    UIElement BuildRepoRow()
    {
        var left = LabelStack(Loc.T("GitHub Repository"), Loc.T("View source code"), _font, _text, _subtle);
        var glyph = new TextBlock
        {
            Text = "\uE8A7",
            FontFamily = Typo.Icons,
            FontSize = 13,
            Foreground = _theme.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var button = new SquircleSurface
        {
            Width = 30,
            Height = 30,
            Radius = 8,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = AppInfo.RepositoryUrl,
            Child = glyph,
        };
        button.MouseEnter += (_, _) => button.Background = _theme.CloseHover;
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppInfo.RepositoryUrl) { UseShellExecute = true })?.Dispose();
            }
            catch (Exception ex) { Log.Error(ex, "Opening the GitHub repository"); }
        };
        return ControlRow(left, button);
    }

    void SetUpdateButton(bool enabled, string text)
    {
        _updateButton.IsEnabled = enabled;
        _updateButton.Opacity = enabled ? 1 : 0.5;
        _updateButton.Cursor = enabled ? Cursors.Hand : Cursors.Arrow;
        _updateLabel.Text = text;
    }

    void ApplyUpdateResult(UpdateCheckResult result)
    {
        if (result.Status == UpdateStatus.Available && result.Update is { } info)
        {
            _availableUpdate = info;
            _updateStatus.Text = Loc.T("Update available: v{0}", info.Version);
            string notes = info.Notes?.Trim() ?? "";
            _updateNotes.Text = notes;
            _updateNotes.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            SetUpdateButton(true, Loc.T("Download and install"));
        }
        else if (result.Status == UpdateStatus.UpToDate)
        {
            _availableUpdate = null;
            _updateStatus.Text = Loc.T("Up to date");
            _updateNotes.Visibility = Visibility.Collapsed;
            SetUpdateButton(true, Loc.T("Check for updates"));
        }
        else
        {
            _availableUpdate = null;
            _updateStatus.Text = Loc.T("Update check failed: {0}", result.Error ?? "?");
            _updateNotes.Visibility = Visibility.Collapsed;
            SetUpdateButton(true, Loc.T("Retry"));
        }
    }

    async Task OnUpdateButtonAsync()
    {
        if (_busyUpdate) return;
        if (_availableUpdate is { } available)
        {
            await DownloadAndInstallAsync(available);
            return;
        }
        _busyUpdate = true;
        _updateCts?.Cancel();
        _updateCts = new CancellationTokenSource();
        var token = _updateCts.Token;
        try
        {
            _updateNotes.Visibility = Visibility.Collapsed;
            _updateStatus.Text = Loc.T("Checking for updates…");
            SetUpdateButton(false, Loc.T("Checking for updates…"));
            var result = await UpdateChecker.CheckAsync(force: true, token);
            if (!IsLoaded) return;
            ApplyUpdateResult(result);
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) SetUpdateButton(true, Loc.T("Check for updates"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Checking for updates from Settings");
            if (IsLoaded)
            {
                _updateStatus.Text = Loc.T("Update check failed: {0}", ex.Message);
                _updateNotes.Visibility = Visibility.Collapsed;
                SetUpdateButton(true, Loc.T("Retry"));
            }
        }
        finally
        {
            _busyUpdate = false;
        }
    }

    async Task DownloadAndInstallAsync(UpdateInfo info)
    {
        _busyUpdate = true;
        _updateCts?.Cancel();
        _updateCts = new CancellationTokenSource();
        var token = _updateCts.Token;
        try
        {
            _updateStatus.Text = Loc.T("Downloading update… {0}%", 0);
            SetUpdateButton(false, Loc.T("Downloading update… {0}%", 0));
            var progress = new Progress<double>(value =>
            {
                if (!IsLoaded) return;
                int pct = value >= 0 ? (int)Math.Round(value * 100) : 0;
                string text = Loc.T("Downloading update… {0}%", pct);
                _updateStatus.Text = text;
                _updateLabel.Text = text;
            });
            string setup = await UpdateChecker.DownloadAsync(info, progress, token);
            if (!IsLoaded) return;
            _updateStatus.Text = Loc.T("Starting installer…");
            SetUpdateButton(false, Loc.T("Starting installer…"));
            if (!UpdateChecker.TryStartInstaller(setup, out string error))
            {
                _updateStatus.Text = Loc.T("Update check failed: {0}", error);
                SetUpdateButton(true, Loc.T("Retry"));
                return;
            }
            // 安装包已启动：退出当前进程；安装器完成后经 /RELAUNCH=1 重新拉起 MacDock。
            Application.Current.Shutdown();
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) SetUpdateButton(true, Loc.T("Check for updates"));
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Downloading update");
            if (IsLoaded)
            {
                _updateStatus.Text = Loc.T("Update check failed: {0}", ex.Message);
                SetUpdateButton(true, Loc.T("Retry"));
            }
        }
        finally
        {
            _busyUpdate = false;
        }
    }
}
