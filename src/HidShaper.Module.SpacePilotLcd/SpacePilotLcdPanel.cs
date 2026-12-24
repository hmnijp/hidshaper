using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using HidShaper.Module.SpacePilotLcd.Modules;
using HidShaper.Core.Profiles;

namespace HidShaper.Module.SpacePilotLcd;

/// <summary>LCD tab: module selector, module settings, live preview and status.</summary>
internal sealed class SpacePilotLcdPanel : ScrollViewer
{
    private readonly SpacePilotLcdService _service = new();
    private readonly SpacePilotLcdSettings _settings;
    private readonly List<ISpacePilotLcdModule> _modules = [];
    private readonly List<SpacePilotLcdClockModule> _clockModules = [];
    private Action<string>? _log;

    private readonly ComboBox _moduleBox = new()
    {
        Width = 300,
        HorizontalAlignment = HorizontalAlignment.Left,
        DisplayMemberPath = nameof(ISpacePilotLcdModule.Name),
    };

    private readonly StackPanel _clockPanel = new();
    private readonly CheckBox _enabledCheck = new()
    {
        Content = "Enabled",
        IsChecked = true,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(12, 0, 0, 0),
    };

    private readonly DispatcherTimer _settingsDebounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly ComboBox _fontBox = new()
    {
        Width = 300,
        HorizontalAlignment = HorizontalAlignment.Left,
    };

    private readonly CheckBox _boldCheck = new() { Content = "Bold", Margin = new Thickness(0, 4, 16, 4) };
    private readonly CheckBox _italicCheck = new() { Content = "Italic", Margin = new Thickness(0, 4, 0, 4) };
    private readonly TextBox _dateHeightBox = new()
    {
        Width = 50,
        VerticalAlignment = VerticalAlignment.Center,
    };

    private readonly CheckBox _dateBelowCheck = new()
    {
        Content = "Date line below time (unchecked = above)",
        Margin = new Thickness(0, 8, 0, 0),
    };

    private readonly CheckBox _showWeekdayCheck = new()
    {
        Content = "Show day of week (system language)",
        Margin = new Thickness(0, 8, 0, 0),
    };

    private readonly Button _showNowButton = new() { Content = "Show now (full redraw)" };
    private readonly Image _preview = new() { Width = 480, Height = 128 };
    private readonly byte[] _previewPixels = new byte[SpacePilotLcdFrame.Width * SpacePilotLcdFrame.Height * 4];
    private readonly WriteableBitmap _previewBitmap =
        new(SpacePilotLcdFrame.Width, SpacePilotLcdFrame.Height, 96, 96, PixelFormats.Bgr32, null);
    private readonly TextBlock _statusText = new()
    {
        Margin = new Thickness(0, 8, 0, 0),
        Foreground = Brushes.DimGray,
        TextWrapping = TextWrapping.Wrap,
    };

    private bool _suppress = true;
    private bool _activated;
    private bool _hasLcd;
    private bool _updatingDateText;
    private bool _settingsDirty;
    private bool _previewDirty;

    public SpacePilotLcdPanel(Func<IReadOnlyList<string>> summaryLines)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Padding = new Thickness(12);

        _settings = SpacePilotLcdSettings.Load();
        foreach (SpacePilotLcdClockPreset preset in Enum.GetValues(typeof(SpacePilotLcdClockPreset)))
        {
            var module = new SpacePilotLcdClockModule(preset);
            _clockModules.Add(module);
            _modules.Add(module);
        }

        _modules.Add(new SpacePilotLcdSettingsModule(summaryLines));
        _modules.Add(new SpacePilotLcdBlankModule());

        var families = SpacePilotLcdGlyphFactory.GetAvailableFamilies();
        var font = !string.IsNullOrWhiteSpace(_settings.FontFamily) &&
                   families.Contains(_settings.FontFamily, StringComparer.OrdinalIgnoreCase)
            ? families.First(f => string.Equals(f, _settings.FontFamily, StringComparison.OrdinalIgnoreCase))
            : SpacePilotLcdGlyphFactory.PickDefaultClockFont();
        var dateHeight = Math.Clamp(_settings.DateHeight, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax);
        foreach (var clock in _clockModules)
        {
            clock.FontFamily = font;
            clock.Bold = _settings.FontBold;
            clock.Italic = _settings.FontItalic;
            clock.DateHeight = dateHeight;
            clock.DateAtBottom = _settings.DateAtBottom;
            clock.ShowWeekday = _settings.ShowWeekday;
        }

        BuildLayout();
        _preview.Source = _previewBitmap;

        _moduleBox.ItemsSource = _modules;
        _moduleBox.SelectedItem = _modules.FirstOrDefault(m => m.Id == _settings.ModuleId) ?? _modules[0];
        _fontBox.ItemsSource = families;
        _fontBox.SelectedItem = font;
        _boldCheck.IsChecked = _settings.FontBold;
        _italicCheck.IsChecked = _settings.FontItalic;
        _dateHeightBox.Text = dateHeight.ToString();
        _dateBelowCheck.IsChecked = _settings.DateAtBottom;
        _showWeekdayCheck.IsChecked = _settings.ShowWeekday;
        _enabledCheck.IsChecked = _settings.Enabled;
        _clockPanel.Visibility = _moduleBox.SelectedItem is SpacePilotLcdClockModule ? Visibility.Visible : Visibility.Collapsed;
        _suppress = false;

        _settingsDebounce.Tick += (_, _) =>
        {
            _settingsDebounce.Stop();
            FlushSettings();
            _service.RequestRender();
        };
        _service.FrameRendered += UpdatePreview;
        _service.StatusChanged += UpdateStatus;
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible && _previewDirty)
                UpdatePreview(_service.CurrentFrame);
        };
        _service.SetModule(_moduleBox.SelectedItem as ISpacePilotLcdModule);
        _statusText.Text = _service.LastStatus;
    }

    public void Configure(LcdBlock? lcd, Func<byte[], string?> send, Action<string>? log = null)
    {
        _log = log;
        _hasLcd = lcd is not null && SpacePilotLcdProtocol.Validate(lcd) is null;
        _service.Configure(lcd, send);
        if (_hasLcd && _activated && _enabledCheck.IsChecked == true)
            _service.SetActive(true);
        else if (_hasLcd)
            _service.SetActive(false);
        _statusText.Text = _service.LastStatus;
        if (!_hasLcd)
        {
            _preview.Source = null;
            _previewDirty = false;
        }
        else
        {
            _preview.Source = _previewBitmap;
            _previewDirty = true;
            if (IsVisible)
                UpdatePreview(_service.CurrentFrame);
        }
    }

    public void Activate()
    {
        _activated = true;
        if (_hasLcd && _enabledCheck.IsChecked == true)
            _service.SetActive(true);
        if (_hasLcd && IsVisible)
            UpdatePreview(_service.CurrentFrame);
    }

    public void Shutdown()
    {
        _settingsDebounce.Stop();
        FlushSettings();
        _service.Dispose();
    }

    private void RequestSettingsSave()
    {
        _settingsDirty = true;
        _settingsDebounce.Stop();
        _settingsDebounce.Start();
    }

    private void FlushSettings()
    {
        if (!_settingsDirty)
            return;
        _settingsDirty = false;
        _settings.Save(_log);
    }

    private void BuildLayout()
    {
        var panel = new StackPanel();

        var moduleRow = new StackPanel { Orientation = Orientation.Horizontal };
        moduleRow.Children.Add(new TextBlock { Text = "Module:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        moduleRow.Children.Add(_moduleBox);
        moduleRow.Children.Add(_enabledCheck);
        panel.Children.Add(moduleRow);

        _clockPanel.Margin = new Thickness(0, 4, 0, 0);
        _clockPanel.Children.Add(new TextBlock
        {
            Text = "Clock font (installed Windows fonts):",
            Margin = new Thickness(0, 10, 0, 4),
        });
        _clockPanel.Children.Add(_fontBox);

        var styleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        styleRow.Children.Add(_boldCheck);
        styleRow.Children.Add(_italicCheck);
        _clockPanel.Children.Add(styleRow);

        _clockPanel.Children.Add(new TextBlock
        {
            Text = "Date line height (pixel font, px):",
            Margin = new Thickness(0, 8, 0, 4),
        });
        var heightRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        heightRow.Children.Add(_dateHeightBox);
        var arrows = new StackPanel { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var upButton = new RepeatButton
        {
            Content = "\u25B2",
            Width = 28,
            Height = 14,
            Padding = new Thickness(0),
            FontSize = 8,
            Delay = 350,
            Interval = 60,
        };
        var downButton = new RepeatButton
        {
            Content = "\u25BC",
            Width = 28,
            Height = 14,
            Padding = new Thickness(0),
            FontSize = 8,
            Delay = 350,
            Interval = 60,
        };
        upButton.Click += (_, _) => NudgeDateHeight(1);
        downButton.Click += (_, _) => NudgeDateHeight(-1);
        arrows.Children.Add(upButton);
        arrows.Children.Add(downButton);
        heightRow.Children.Add(arrows);
        heightRow.Children.Add(new TextBlock
        {
            Text = "px (7..28)",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = Brushes.DimGray,
        });
        _clockPanel.Children.Add(heightRow);
        _clockPanel.Children.Add(_dateBelowCheck);
        _clockPanel.Children.Add(_showWeekdayCheck);
        panel.Children.Add(_clockPanel);

        var buttonRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        buttonRow.Children.Add(_showNowButton);
        panel.Children.Add(buttonRow);

        var previewBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0C, 0x14, 0x1C)),
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            Width = 482,
            Height = 130,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 12, 0, 0),
            Child = _preview,
        };
        RenderOptions.SetBitmapScalingMode(_preview, BitmapScalingMode.NearestNeighbor);
        RenderOptions.SetEdgeMode(_preview, EdgeMode.Aliased);
        panel.Children.Add(previewBorder);

        panel.Children.Add(_statusText);
        panel.Children.Add(new TextBlock
        {
            Text = "The SpacePilot LCD is driven directly over HID feature reports (0x0C/0x0D/0x0E/0x12) " +
                   "from the profile's lcd block. Whichever frame arrives last is shown.",
            Margin = new Thickness(0, 8, 0, 0),
            Foreground = Brushes.DimGray,
            TextWrapping = TextWrapping.Wrap,
        });

        Content = panel;

        _moduleBox.SelectionChanged += ModuleBox_SelectionChanged;
        _enabledCheck.Checked += Enabled_Changed;
        _enabledCheck.Unchecked += Enabled_Changed;
        _fontBox.SelectionChanged += FontBox_SelectionChanged;
        _boldCheck.Checked += FontStyle_Changed;
        _boldCheck.Unchecked += FontStyle_Changed;
        _italicCheck.Checked += FontStyle_Changed;
        _italicCheck.Unchecked += FontStyle_Changed;
        _dateHeightBox.TextChanged += DateHeight_TextChanged;
        _dateHeightBox.LostFocus += DateHeight_LostFocus;
        _dateBelowCheck.Checked += DateBelow_Changed;
        _dateBelowCheck.Unchecked += DateBelow_Changed;
        _showWeekdayCheck.Checked += ShowWeekday_Changed;
        _showWeekdayCheck.Unchecked += ShowWeekday_Changed;
        _showNowButton.Click += (_, _) => _service.RenderNow();
    }

    private void ModuleBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _moduleBox.SelectedItem is not ISpacePilotLcdModule module)
            return;

        _clockPanel.Visibility = module is SpacePilotLcdClockModule ? Visibility.Visible : Visibility.Collapsed;
        if (module is SpacePilotLcdClockModule)
            ApplyUiToClockModules();
        _settings.ModuleId = module.Id;
        RequestSettingsSave();
        _service.SetModule(module);
    }

    private void Enabled_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress)
            return;

        var enabled = _enabledCheck.IsChecked == true;
        _settings.Enabled = enabled;
        RequestSettingsSave();
        if (enabled)
        {
            if (_hasLcd)
                _service.SetActive(true);
        }
        else
        {
            _service.SetActive(false);
        }
    }

    private void RequestRenderSoon()
    {
        _settingsDebounce.Stop();
        _settingsDebounce.Start();
    }

    private void FontBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppress || _fontBox.SelectedItem is not string family)
            return;

        foreach (var clock in _clockModules)
            clock.FontFamily = family;
        _settings.FontFamily = family;
        RequestSettingsSave();
        if (_service.Module is SpacePilotLcdClockModule)
            RequestRenderSoon();
    }

    private void FontStyle_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress)
            return;

        var bold = _boldCheck.IsChecked == true;
        var italic = _italicCheck.IsChecked == true;
        foreach (var clock in _clockModules)
        {
            clock.Bold = bold;
            clock.Italic = italic;
        }

        _settings.FontBold = bold;
        _settings.FontItalic = italic;
        RequestSettingsSave();
        if (_service.Module is SpacePilotLcdClockModule)
            RequestRenderSoon();
    }

    private int GetDateHeightFromUi()
    {
        if (int.TryParse(_dateHeightBox.Text.Trim(), out var value))
            return Math.Clamp(value, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax);
        return Math.Clamp(_settings.DateHeight, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax);
    }

    private void ApplyDateHeight(int height, bool updateText)
    {
        height = Math.Clamp(height, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax);
        _settings.DateHeight = height;
        RequestSettingsSave();
        foreach (var clock in _clockModules)
            clock.DateHeight = height;
        if (updateText)
        {
            _updatingDateText = true;
            _dateHeightBox.Text = height.ToString();
            _updatingDateText = false;
        }

        if (_service.Module is SpacePilotLcdClockModule)
            RequestRenderSoon();
    }

    private void NudgeDateHeight(int delta)
    {
        if (_suppress)
            return;
        ApplyDateHeight(GetDateHeightFromUi() + delta, updateText: true);
    }

    private void DateHeight_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppress || _updatingDateText)
            return;
        if (!int.TryParse(_dateHeightBox.Text.Trim(), out var value))
            return;
        var height = Math.Clamp(value, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax);
        if (height == _settings.DateHeight)
            return;
        ApplyDateHeight(height, updateText: false);
    }

    private void DateHeight_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppress)
            return;
        var height = int.TryParse(_dateHeightBox.Text.Trim(), out var value)
            ? Math.Clamp(value, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax)
            : Math.Clamp(_settings.DateHeight, SpacePilotLcdClockModule.DateHeightMin, SpacePilotLcdClockModule.DateHeightMax);
        ApplyDateHeight(height, updateText: true);
    }

    private void DateBelow_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress)
            return;

        var bottom = _dateBelowCheck.IsChecked == true;
        foreach (var clock in _clockModules)
            clock.DateAtBottom = bottom;
        _settings.DateAtBottom = bottom;
        RequestSettingsSave();
        if (_service.Module is SpacePilotLcdClockModule)
            RequestRenderSoon();
    }

    private void ShowWeekday_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress)
            return;

        var show = _showWeekdayCheck.IsChecked == true;
        foreach (var clock in _clockModules)
            clock.ShowWeekday = show;
        _settings.ShowWeekday = show;
        RequestSettingsSave();
        if (_service.Module is SpacePilotLcdClockModule)
            RequestRenderSoon();
    }

    private void ApplyUiToClockModules()
    {
        var family = _fontBox.SelectedItem as string ?? SpacePilotLcdGlyphFactory.PickDefaultClockFont();
        var bold = _boldCheck.IsChecked == true;
        var italic = _italicCheck.IsChecked == true;
        var height = GetDateHeightFromUi();
        var bottom = _dateBelowCheck.IsChecked == true;
        var weekday = _showWeekdayCheck.IsChecked == true;
        foreach (var clock in _clockModules)
        {
            clock.FontFamily = family;
            clock.Bold = bold;
            clock.Italic = italic;
            clock.DateHeight = height;
            clock.DateAtBottom = bottom;
            clock.ShowWeekday = weekday;
        }
    }

    private void UpdateStatus()
    {
        if (Dispatcher.HasShutdownStarted)
            return;
        _statusText.Text = _service.LastStatus;
    }

    private void UpdatePreview(SpacePilotLcdFrame frame)
    {
        if (!IsVisible)
        {
            _previewDirty = true;
            return;
        }

        try
        {
            const int width = SpacePilotLcdFrame.Width;
            const int height = SpacePilotLcdFrame.Height;
            var pixels = _previewPixels;
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var index = (y * width + x) * 4;
                    if (frame.GetPixel(x, y))
                    {
                        pixels[index] = 255;     // B
                        pixels[index + 1] = 248; // G
                        pixels[index + 2] = 232; // R
                    }
                    else
                    {
                        pixels[index] = 28;
                        pixels[index + 1] = 20;
                        pixels[index + 2] = 12;
                    }

                    pixels[index + 3] = 255;
                }
            }

            _previewBitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
            _previewDirty = false;
        }
        catch
        {
            // preview is best-effort
        }
    }
}
