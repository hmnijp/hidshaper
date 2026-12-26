using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using HidShaper.Core.Dependencies;

namespace HidShaper.App;

/// <summary>
/// Common dependency dialog: checks usbip-win2 and HidHide, shows a colored status,
/// can install them via winget in a visible console window, and shows direct download links.
/// </summary>
internal sealed class DependencyDialog : Window
{
    private readonly TextBlock _intro = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 0, 0, 8),
    };
    private readonly TextBlock _wingetWarningText = new()
    {
        Text = "winget is not available on this PC. Use the direct download links below, install the tools manually, then press Recheck.",
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.DarkRed,
    };
    private readonly Border _wingetWarning;
    private readonly StackPanel _rows = new();
    private readonly TextBlock _progress = new()
    {
        Text = "",
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.DimGray,
        Margin = new Thickness(0, 8, 0, 8),
    };
    private readonly Button _recheckButton = new() { Content = "Recheck", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _closeButton = new() { Content = "Close", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
    private readonly List<Button> _wingetButtons = [];
    private bool _busy;

    public DependencyDialog()
    {
        Title = "HidShaper dependencies";
        Width = 700;
        MinWidth = 620;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanMinimize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Icon = AppIcon.LoadWindowIcon();
        try
        {
            SetResourceReference(BackgroundProperty, "AppBackgroundBrush");
            SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        }
        catch (Exception)
        {
        }

        _wingetWarning = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 244, 229)),
            BorderBrush = Brushes.DarkOrange,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 8),
            Child = _wingetWarningText,
        };

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(_intro);
        root.Children.Add(_wingetWarning);
        _rows.Margin = new Thickness(0, 0, 0, 4);
        root.Children.Add(_rows);
        root.Children.Add(_progress);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _recheckButton.Click += (_, _) => RefreshRows();
        _closeButton.Click += (_, _) => Close();
        buttons.Children.Add(_recheckButton);
        buttons.Children.Add(_closeButton);
        root.Children.Add(buttons);
        Content = root;

        RefreshRows();
    }

    public static void Show(Window owner)
    {
        var dialog = new DependencyDialog { Owner = owner };
        dialog.ShowDialog();
    }

    private void RefreshRows()
    {
        var wingetAvailable = DependencyInstaller.IsWingetAvailable();
        _intro.Text = wingetAvailable
            ? "HidShaper needs these external tools. Missing or outdated tools can be installed with winget; a visible console window will open."
            : "HidShaper needs these external tools. Missing or outdated tools can be downloaded and installed manually.";
        _wingetWarning.Visibility = wingetAvailable ? Visibility.Collapsed : Visibility.Visible;

        var statuses = DependencyChecker.CheckRuntimeDependencies();
        _rows.Children.Clear();
        _wingetButtons.Clear();
        foreach (var status in statuses)
            AddRow(status, wingetAvailable);
    }

    private void AddRow(DependencyStatus status, bool wingetAvailable)
    {
        var border = new Border
        {
            BorderBrush = Brushes.LightGray,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var panel = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal };

        var title = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        title.Inlines.Add(CreateLink(status.Name, status.HomepageUrl, bold: true));
        top.Children.Add(title);
        top.Children.Add(new TextBlock
        {
            Text = status.Summary,
            Foreground = status.Supported ? Brushes.ForestGreen : Brushes.Firebrick,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(top);

        var description = new TextBlock
        {
            Text = $"{status.Description} · Minimum {DependencyChecker.Format(status.MinimumVersion)}",
            Foreground = Brushes.DimGray,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0),
        };
        panel.Children.Add(description);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        var downloads = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        downloads.Inlines.Add(new Run("Download installer: "));
        downloads.Inlines.Add(CreateLink(FileNameFromUrl(status.DownloadUrl), status.DownloadUrl));
        downloads.Inlines.Add(new Run(" · "));
        downloads.Inlines.Add(CreateLink("All releases", status.ReleaseUrl));
        actions.Children.Add(downloads);

        var wingetButton = new Button
        {
            Content = WingetButtonText(status),
            Padding = new Thickness(10, 2, 10, 2),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !_busy && wingetAvailable && status.NeedsAttention,
            ToolTip = wingetAvailable
                ? "Runs winget in a visible console window."
                : "winget is not available on this PC.",
        };
        wingetButton.Click += async (_, _) => await InstallAsync(status.Kind);
        actions.Children.Add(wingetButton);
        _wingetButtons.Add(wingetButton);
        panel.Children.Add(actions);

        border.Child = panel;
        _rows.Children.Add(border);
    }

    private static string WingetButtonText(DependencyStatus status) =>
        status.Outdated ? "Update via winget" : status.Installed ? "Installed" : "Install via winget";

    private static string FileNameFromUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.AbsolutePath) : "Download";

    private static Hyperlink CreateLink(string text, string url, bool bold = false)
    {
        var link = new Hyperlink(new Run(text)) { NavigateUri = new Uri(url) };
        if (bold)
            link.FontWeight = FontWeights.SemiBold;
        link.RequestNavigate += (_, e) =>
        {
            OpenUrl(e.Uri.AbsoluteUri);
            e.Handled = true;
        };
        return link;
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
        }
    }

    private async Task InstallAsync(DependencyKind kind)
    {
        if (_busy)
            return;
        if (!DependencyInstaller.IsWingetAvailable())
        {
            RefreshRows();
            _progress.Text = "winget is not available. Use the direct download links above, then press Recheck.";
            return;
        }

        _busy = true;
        foreach (var button in _wingetButtons)
            button.IsEnabled = false;
        _recheckButton.IsEnabled = false;
        _closeButton.IsEnabled = false;

        var name = kind == DependencyKind.UsbIpWin2 ? "usbip-win2" : "HidHide";
        _progress.Text = $"Installing {name} with winget...";
        string message;
        try
        {
            var result = await DependencyInstaller.InstallAsync(kind, progress =>
                Dispatcher.Invoke(() => _progress.Text = progress));
            message = $"{name}: {result.Message}";
        }
        catch (Exception ex)
        {
            message = $"{name}: {ex.Message}";
        }
        finally
        {
            _busy = false;
            _recheckButton.IsEnabled = true;
            _closeButton.IsEnabled = true;
        }

        RefreshRows();
        _progress.Text = message;
    }
}
