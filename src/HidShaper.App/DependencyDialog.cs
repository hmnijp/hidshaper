using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using HidShaper.Core.Dependencies;

namespace HidShaper.App;

/// <summary>Common dependency dialog: checks usbip-win2 and HidHide and offers installation.</summary>
internal sealed class DependencyDialog : Window
{
    private sealed record Row(DependencyKind Kind, CheckBox Install);

    private readonly StackPanel _rows = new();
    private readonly TextBlock _progress = new()
    {
        Text = "",
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brushes.DimGray,
        Margin = new Thickness(0, 8, 0, 8),
    };
    private readonly Button _installButton = new() { Content = "Install selected", Padding = new Thickness(12, 4, 12, 4) };
    private readonly Button _recheckButton = new() { Content = "Recheck", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _closeButton = new() { Content = "Close", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
    private readonly List<Row> _allRows = [];
    private bool _busy;

    public DependencyDialog()
    {
        Title = "HidShaper dependencies";
        Width = 640;
        MinWidth = 560;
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

        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(new TextBlock
        {
            Text = "HidShaper needs these external tools. You can install missing or outdated ones here.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });
        _rows.Margin = new Thickness(0, 0, 0, 4);
        root.Children.Add(_rows);
        root.Children.Add(_progress);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _installButton.Click += async (_, _) => await InstallSelectedAsync();
        _recheckButton.Click += (_, _) => RefreshRows();
        _closeButton.Click += (_, _) => Close();
        buttons.Children.Add(_installButton);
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
        var statuses = DependencyChecker.CheckRuntimeDependencies();
        _rows.Children.Clear();
        _allRows.Clear();
        foreach (var status in statuses)
            AddRow(status);
        _installButton.IsEnabled = !_busy && _allRows.Any(r => r.Install.IsEnabled);
    }

    private void AddRow(DependencyStatus status)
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
        var check = new CheckBox
        {
            Content = status.Outdated ? "Update" : "Install",
            IsChecked = status.NeedsAttention,
            IsEnabled = status.NeedsAttention,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        top.Children.Add(check);
        top.Children.Add(new TextBlock
        {
            Text = status.Name,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        });
        top.Children.Add(new TextBlock
        {
            Text = status.Summary,
            VerticalAlignment = VerticalAlignment.Center,
        });
        panel.Children.Add(top);

        var details = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        details.Children.Add(new TextBlock
        {
            Text = $"Minimum {DependencyChecker.Format(status.MinimumVersion)}" +
                   (status.TestedVersion is { } tested ? $" (tested {DependencyChecker.Format(tested)})" : "") + " · ",
            Foreground = Brushes.DimGray,
        });
        var linkText = new TextBlock();
        var link = new Hyperlink(new Run("Download / releases")) { NavigateUri = new Uri(status.ReleaseUrl) };
        link.RequestNavigate += (_, e) =>
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception)
            {
            }
            e.Handled = true;
        };
        linkText.Inlines.Add(link);
        details.Children.Add(linkText);
        panel.Children.Add(details);
        border.Child = panel;
        _rows.Children.Add(border);
        _allRows.Add(new Row(status.Kind, check));
    }

    private async System.Threading.Tasks.Task InstallSelectedAsync()
    {
        if (_busy)
            return;
        var selected = _allRows.Where(r => r.Install.IsChecked == true && r.Install.IsEnabled).Select(r => r.Kind).ToList();
        if (selected.Count == 0)
        {
            _progress.Text = "Nothing selected.";
            return;
        }

        _busy = true;
        _installButton.IsEnabled = false;
        _recheckButton.IsEnabled = false;
        _closeButton.IsEnabled = false;
        var messages = new List<string>();
        try
        {
            foreach (var kind in selected)
            {
                var name = kind == DependencyKind.UsbIpWin2 ? "usbip-win2" : "HidHide";
                _progress.Text = $"Installing {name}...";
                var result = await DependencyInstaller.InstallAsync(kind, message =>
                    Dispatcher.Invoke(() => _progress.Text = message));
                messages.Add($"{name}: {result.Message}");
            }
        }
        finally
        {
            _busy = false;
            _recheckButton.IsEnabled = true;
            _closeButton.IsEnabled = true;
            RefreshRows();
            _progress.Text = string.Join("  ", messages);
        }
    }
}
