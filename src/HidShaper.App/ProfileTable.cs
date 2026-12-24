using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HidShaper.Core.Profiles;

namespace HidShaper.App;

/// <summary>Builds the Profile tab from the shared <see cref="ProfileDescriber"/> description.</summary>
internal static class ProfileTable
{
    private static readonly FontFamily UiFont = new("Segoe UI");
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly Brush LineBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD7, 0xE0));
    private static readonly Brush HeaderBrush = new SolidColorBrush(Color.FromRgb(0xEC, 0xF0, 0xF5));
    private static readonly Brush SubheaderBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xE4, 0xEE));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(0x70, 0x78, 0x85));

    public static UIElement Build(ResolvedProfile? profile)
    {
        var panel = new StackPanel();
        if (profile is null)
        {
            panel.Children.Add(new TextBlock { Text = "No profile selected.", Foreground = MutedBrush });
            return panel;
        }

        var description = ProfileDescriber.Describe(profile);
        panel.Children.Add(new TextBlock
        {
            Text = profile.Id,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        });

        panel.Children.Add(BuildDevices(description));
        foreach (var section in description.Sections)
        {
            panel.Children.Add(SectionTitle(section.Title));
            panel.Children.Add(BuildSection(section));
        }

        panel.Children.Add(SectionTitle("Timing and options"));
        panel.Children.Add(BuildKeyValueTable(description.Options));
        panel.Children.Add(SectionTitle("Settings"));
        panel.Children.Add(BuildSettings(profile));
        return panel;
    }

    private static Border BuildDevices(ProfileDescription description)
    {
        var grid = CreateGrid(2);
        AddRow(grid, 0, HeaderBrush, true, "Source", description.SourceName, description.SourceHid);
        AddRow(grid, 1, Brushes.White, false, "Target", description.TargetName, description.TargetHid);
        return Wrap(grid);
    }

    private static Border BuildSection(ProfileSection section)
    {
        var grid = CreateGrid(section.Columns.Count);
        for (var i = 0; i < section.Rows.Count; i++)
            AddRow(grid, i, i % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFC)),
                false, section.Rows[i]);
        var border = Wrap(grid);
        var header = new Grid { Background = HeaderBrush, Margin = new Thickness(0, 0, 0, 2) };
        for (var c = 0; c < section.Columns.Count; c++)
        {
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var text = new TextBlock
            {
                Text = section.Columns[c],
                FontFamily = UiFont,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Margin = new Thickness(5, 3, 5, 3),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(text, c);
            header.Children.Add(text);
        }

        var panel = new StackPanel();
        panel.Children.Add(header);
        panel.Children.Add(border);
        return new Border { Child = panel, BorderBrush = LineBrush, BorderThickness = new Thickness(1) };
    }

    private static Border BuildKeyValueTable(IReadOnlyList<(string Name, string Value)> rows)
    {
        var grid = CreateGrid(2);
        for (var i = 0; i < rows.Count; i++)
            AddRow(grid, i, Brushes.White, false, rows[i].Name, rows[i].Value);
        return Wrap(grid);
    }

    private static Border BuildSettings(ResolvedProfile profile)
    {
        if (profile.Settings.Count == 0)
        {
            return new Border
            {
                Child = new TextBlock { Text = "(none)", Foreground = MutedBrush, Margin = new Thickness(5) },
                BorderBrush = LineBrush,
                BorderThickness = new Thickness(1),
            };
        }

        var grid = CreateGrid(5);
        AddRow(grid, 0, HeaderBrush, true, "Id", "Label", "Type", "Default", "Override");
        var row = 1;
        foreach (var setting in profile.Settings)
        {
            var def = setting.Definition;
            var type = def.Binding is not null ? $"binding {def.Binding}" : def.Type;
            if (def.Type == "range" && def.Min is { } min && def.Max is { } max)
                type += $" {FormatNumber(min)}..{FormatNumber(max)}";
            if (def.Type != "checkbox" && Math.Abs(def.Step - 1) > 1e-9)
                type += $", step {FormatNumber(def.Step)}";
            if (!string.IsNullOrEmpty(def.Unit))
                type += $", {def.Unit}";
            if (def.Symmetric)
                type += ", symmetric";

            string defaultValue;
            if (def.Binding is not null)
                defaultValue = "off";
            else if (setting.DefaultValue.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False)
                defaultValue = setting.DefaultValue.GetBoolean() ? "on" : "off";
            else if (setting.DefaultValue.ValueKind == System.Text.Json.JsonValueKind.Number &&
                     setting.DefaultValue.TryGetDouble(out var number))
                defaultValue = FormatNumber(number) + (string.IsNullOrEmpty(def.Unit) ? "" : " " + def.Unit);
            else
                defaultValue = setting.DefaultValue.ToString();
            var overrideText = def.Override
                ? string.IsNullOrWhiteSpace(def.OverrideLabel) ? "Override" : def.OverrideLabel!
                : "always";
            AddRow(grid, row++, row % 2 == 0 ? Brushes.White : new SolidColorBrush(Color.FromRgb(0xF7, 0xF9, 0xFC)),
                false, def.Id, def.Label, type, defaultValue, overrideText);
        }

        return Wrap(grid);
    }

    private static Grid CreateGrid(int columns)
    {
        var grid = new Grid();
        for (var i = 0; i < columns; i++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private static void AddRow(Grid grid, int rowIndex, Brush background, bool header, params string[] cells)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var c = 0; c < cells.Length && c < grid.ColumnDefinitions.Count; c++)
        {
            var text = new TextBlock
            {
                Text = cells[c],
                FontFamily = UiFont,
                FontSize = 11,
                FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal,
                Margin = new Thickness(5, 2, 5, 2),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var cell = new Border { Background = background, Child = text };
            Grid.SetRow(cell, rowIndex);
            Grid.SetColumn(cell, c);
            grid.Children.Add(cell);
        }
    }

    private static Border Wrap(Grid grid) =>
        new() { Child = grid, BorderBrush = LineBrush, BorderThickness = new Thickness(1, 0, 1, 1) };

    private static TextBlock SectionTitle(string title) => new()
    {
        Text = title,
        FontFamily = UiFont,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Background = SubheaderBrush,
        Padding = new Thickness(5, 3, 5, 3),
        Margin = new Thickness(0, 8, 0, 0),
    };

    private static string FormatNumber(double value)
    {
        var rounded = Math.Round(value);
        return Math.Abs(value - rounded) < 1e-9
            ? ((long)rounded).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.###", CultureInfo.InvariantCulture);
    }
}
