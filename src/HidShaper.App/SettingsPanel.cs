using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using HidShaper.Core.Profiles;

namespace HidShaper.App;

/// <summary>
/// Settings tab rendered entirely from the <c>settings</c> array of the selected profile.
/// Supports checkbox, range (slider) and number controls, optional "Override driver"
/// checkboxes and a "Reset to defaults" action.
/// </summary>
internal sealed class SettingsPanel : ScrollViewer
{
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly Brush LineBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD7, 0xE0));
    private static readonly Brush CardBrush = Brushes.White;
    private static readonly Brush HeaderBrush = new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF5));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x80, 0x88, 0x94));

    private readonly DispatcherTimer _applyTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private Action? _pendingApply;

    public SettingsPanel()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Padding = new Thickness(12);
        _applyTimer.Tick += (_, _) =>
        {
            _applyTimer.Stop();
            var apply = _pendingApply;
            _pendingApply = null;
            apply?.Invoke();
        };
    }

    public void Load(
        ResolvedProfile? profile,
        Func<ResolvedSetting, bool> isOverrideOn,
        Func<ResolvedSetting, JsonElement> getValue,
        Action<ResolvedSetting, bool> onOverrideChanged,
        Action<ResolvedSetting, JsonElement> onValueChanged,
        Action onReset)
    {
        _applyTimer.Stop();
        _pendingApply = null;

        if (profile is null)
        {
            Content = Message("No profile selected.");
            return;
        }

        if (profile.Settings.Count == 0)
        {
            Content = Message("No settings declared for this profile.");
            return;
        }

        var root = new StackPanel();
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var title = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(profile.Label) ? profile.Id : profile.Label,
            FontFamily = UiFont,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        DockPanel.SetDock(title, Dock.Left);
        top.Children.Add(title);
        var reset = new Button
        {
            Content = "Reset to defaults",
            HorizontalAlignment = HorizontalAlignment.Right,
            Padding = new Thickness(12, 4, 12, 4),
        };
        AutomationProperties.SetName(reset, "Reset settings to defaults");
        reset.Click += (_, _) => onReset();
        DockPanel.SetDock(reset, Dock.Right);
        top.Children.Add(reset);
        root.Children.Add(top);

        foreach (var section in GroupSections(profile.Settings))
        {
            root.Children.Add(new TextBlock
            {
                Text = section.Title,
                FontFamily = UiFont,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 10, 0, 5),
            });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
            AddHeaderRow(grid);
            foreach (var setting in section.Settings)
                AddRow(grid, setting, isOverrideOn, getValue, onOverrideChanged, onValueChanged);

            root.Children.Add(new Border
            {
                Child = grid,
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(1),
                Background = CardBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            });
        }

        Content = root;
    }

    private static TextBlock Message(string text) => new()
    {
        Text = text,
        Foreground = MutedBrush,
        FontFamily = UiFont,
        FontSize = 13,
    };

    private static IEnumerable<(string Title, List<ResolvedSetting> Settings)> GroupSections(
        IReadOnlyList<ResolvedSetting> settings)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<ResolvedSetting>>(StringComparer.Ordinal);
        foreach (var setting in settings)
        {
            var title = string.IsNullOrWhiteSpace(setting.Definition.Section)
                ? "Profile"
                : setting.Definition.Section!;
            if (!groups.TryGetValue(title, out var list))
            {
                list = [];
                groups[title] = list;
                order.Add(title);
            }

            list.Add(setting);
        }

        return order.Select(title => (title, groups[title]));
    }

    private void AddRow(
        Grid grid,
        ResolvedSetting setting,
        Func<ResolvedSetting, bool> isOverrideOn,
        Func<ResolvedSetting, JsonElement> getValue,
        Action<ResolvedSetting, bool> onOverrideChanged,
        Action<ResolvedSetting, JsonElement> onValueChanged)
    {
        var def = setting.Definition;
        var row = AddRowDefinition(grid);
        var uiValue = getValue(setting);

        var label = new TextBlock
        {
            Text = def.Label,
            FontFamily = UiFont,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = Brushes.Black,
        };
        var tooltip = def.Id + (def.Targets.Length > 0 ? "\n" + string.Join("\n", def.Targets) : "");
        label.ToolTip = tooltip;
        AutomationProperties.SetName(label, def.Label);

        CheckBox? overrideCheck = null;
        UIElement valueControl;
        Action<bool> setEnabled;

        if (def.Type == "checkbox")
        {
            var isChecked = uiValue.ValueKind == JsonValueKind.True ||
                            (uiValue.ValueKind == JsonValueKind.Number && uiValue.TryGetInt32(out var b) && b != 0);
            var check = new CheckBox
            {
                IsChecked = isChecked,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(check, def.Label + " value");
            check.Checked += (_, _) => onValueChanged(setting, JsonSerializer.SerializeToElement(true));
            check.Unchecked += (_, _) => onValueChanged(setting, JsonSerializer.SerializeToElement(false));
            valueControl = check;
            setEnabled = enabled => check.IsEnabled = enabled;
        }
        else if (def.Type == "range")
        {
            var min = def.Min ?? 0;
            var max = def.Max ?? 100;
            var step = def.Step > 0 ? def.Step : 1;
            var value = uiValue.ValueKind == JsonValueKind.Number && uiValue.TryGetDouble(out var d) ? d : min;
            value = Math.Clamp(value, min, max);
            value = min + Math.Round((value - min) / step, MidpointRounding.AwayFromZero) * step;
            value = Math.Clamp(value, min, max);

            var slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                Value = value,
                SmallChange = step,
                LargeChange = step * 5,
                TickFrequency = step,
                IsSnapToTickEnabled = true,
                Width = 220,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var valueText = new TextBlock
            {
                Text = FormatValue(value, def),
                FontFamily = MonoFont,
                FontSize = 12,
                MinWidth = 54,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Foreground = Brushes.Black,
            };
            var unitText = new TextBlock
            {
                Text = def.Unit ?? "",
                FontFamily = UiFont,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 0, 0),
                Foreground = MutedBrush,
            };
            AutomationProperties.SetName(slider, def.Label + " value");
            var current = value;
            slider.ValueChanged += (_, e) =>
            {
                var next = min + Math.Round((e.NewValue - min) / step, MidpointRounding.AwayFromZero) * step;
                next = Math.Clamp(next, min, max);
                if (Math.Abs(next - current) < 1e-9)
                    return;
                current = next;
                valueText.Text = FormatValue(next, def);
                var captured = next;
                ScheduleApply(() => onValueChanged(setting, JsonSerializer.SerializeToElement(captured)));
            };
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            panel.Children.Add(slider);
            panel.Children.Add(valueText);
            panel.Children.Add(unitText);
            valueControl = panel;
            setEnabled = enabled =>
            {
                slider.IsEnabled = enabled;
                valueText.Foreground = enabled ? Brushes.Black : MutedBrush;
                unitText.Foreground = enabled ? MutedBrush : MutedBrush;
            };
        }
        else
        {
            var min = def.Min ?? double.NegativeInfinity;
            var max = def.Max ?? double.PositiveInfinity;
            var step = def.Step > 0 ? def.Step : 1;
            var value = uiValue.ValueKind == JsonValueKind.Number && uiValue.TryGetDouble(out var d) ? d : 0;
            value = Math.Clamp(value, min, max);

            var box = new TextBox
            {
                Text = FormatNumber(value),
                Width = 80,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var unitText = new TextBlock
            {
                Text = def.Unit ?? "",
                FontFamily = UiFont,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Foreground = MutedBrush,
            };
            AutomationProperties.SetName(box, def.Label + " value");
            var current = value;
            var committing = false;
            void Commit()
            {
                if (committing)
                    return;
                committing = true;
                try
                {
                    var text = box.Text.Trim();
                    var parsed = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)
                        ? p
                        : double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out p) ? p : current;
                    if (double.IsNaN(parsed) || double.IsInfinity(parsed))
                        parsed = current;
                    parsed = Math.Clamp(parsed, min, max);
                    if (step > 0 && def.Min is not null && def.Max is not null)
                        parsed = Math.Clamp(def.Min.Value + Math.Round((parsed - def.Min.Value) / step) * step, min, max);
                    box.Text = FormatNumber(parsed);
                    if (Math.Abs(parsed - current) < 1e-9)
                        return;
                    current = parsed;
                    onValueChanged(setting, JsonSerializer.SerializeToElement(parsed));
                }
                finally
                {
                    committing = false;
                }
            }

            box.LostFocus += (_, _) => Commit();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    e.Handled = true;
                    Commit();
                }
                else if (e.Key == System.Windows.Input.Key.Escape)
                {
                    box.Text = FormatNumber(current);
                    e.Handled = true;
                }
            };
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
            };
            panel.Children.Add(box);
            panel.Children.Add(unitText);
            valueControl = panel;
            setEnabled = enabled =>
            {
                box.IsEnabled = enabled;
                box.Foreground = enabled ? Brushes.Black : MutedBrush;
                unitText.Foreground = enabled ? MutedBrush : MutedBrush;
            };
        }

        if (def.Override)
        {
            var overrideOn = isOverrideOn(setting);
            overrideCheck = new CheckBox
            {
                IsChecked = overrideOn,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = string.IsNullOrWhiteSpace(def.OverrideLabel)
                    ? "Use this value instead of the profile default or the driver/device value"
                    : def.OverrideLabel,
            };
            AutomationProperties.SetName(overrideCheck, def.Label + " override");
            overrideCheck.Checked += (_, _) =>
            {
                UpdateVisual();
                onOverrideChanged(setting, true);
            };
            overrideCheck.Unchecked += (_, _) =>
            {
                UpdateVisual();
                onOverrideChanged(setting, false);
            };
        }

        void UpdateVisual()
        {
            var enabled = overrideCheck is null || overrideCheck.IsChecked == true;
            label.Foreground = enabled ? Brushes.Black : MutedBrush;
            setEnabled(enabled);
        }

        UpdateVisual();

        var overrideCell = Cell(overrideCheck is null ? new TextBlock { Text = "" } : overrideCheck, alignCenter: true);
        Grid.SetRow(overrideCell, row);
        Grid.SetColumn(overrideCell, 0);
        grid.Children.Add(overrideCell);

        var labelCell = Cell(label);
        Grid.SetRow(labelCell, row);
        Grid.SetColumn(labelCell, 1);
        grid.Children.Add(labelCell);

        var valueCell = Cell(valueControl);
        Grid.SetRow(valueCell, row);
        Grid.SetColumn(valueCell, 2);
        grid.Children.Add(valueCell);
    }

    private void AddHeaderRow(Grid grid)
    {
        var row = AddRowDefinition(grid);
        AddHeaderCell(grid, row, 0, "Override");
        AddHeaderCell(grid, row, 1, "Setting");
        AddHeaderCell(grid, row, 2, "Value");
    }

    private static void AddHeaderCell(Grid grid, int row, int column, string text)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var cell = new Border
        {
            Child = block,
            Background = HeaderBrush,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 5, 10, 5),
        };
        Grid.SetRow(cell, row);
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
    }

    private static Border Cell(UIElement element, bool alignCenter = false)
    {
        if (element is FrameworkElement fe)
        {
            fe.VerticalAlignment = VerticalAlignment.Center;
            if (alignCenter)
                fe.HorizontalAlignment = HorizontalAlignment.Center;
        }
        return new Border
        {
            Child = element,
            Background = CardBrush,
            BorderBrush = LineBrush,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(10, 6, 10, 6),
        };
    }

    private static int AddRowDefinition(Grid grid)
    {
        var index = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        return index;
    }

    private void ScheduleApply(Action apply)
    {
        _pendingApply = apply;
        if (!_applyTimer.IsEnabled)
            _applyTimer.Start();
    }

    private static string FormatNumber(double value)
    {
        var rounded = Math.Round(value);
        if (Math.Abs(value - rounded) < 1e-9)
            return ((long)rounded).ToString(CultureInfo.InvariantCulture);
        return value.ToString("0.##", CultureInfo.InvariantCulture);
    }

    private static string FormatValue(double value, MappingSettingDefinition def)
    {
        var text = FormatNumber(value);
        return def.Unit is null ? text : text;
    }
}
