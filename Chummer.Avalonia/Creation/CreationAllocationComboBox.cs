using System;
using System.Collections.ObjectModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Chummer.Avalonia.Creation;

/// <summary>
/// Chummer5a-style allocation picker: a value ComboBox (0..maximum) with an
/// optional paired exact-entry numeric field. Replaces the former creation
/// allocation sliders so values are chosen from discrete levels like the
/// Chummer5a character creation surface. Core stays the sole authority for
/// budgets, costs and confirmation; this helper only edits draft selections.
/// </summary>
internal static class CreationAllocationComboBox
{
    internal static ComboBox Create(string id, string name, int maximum, int value, bool enabled)
    {
        var picker = new ComboBox { MinWidth = 72, VerticalAlignment = VerticalAlignment.Center };
        var choices = new ObservableCollection<int>();
        for (int level = 0; level <= Math.Max(0, maximum); level++)
        {
            choices.Add(level);
        }

        picker.ItemsSource = choices;
        picker.SelectedIndex = Math.Clamp(value, 0, Math.Max(0, maximum));
        picker.IsEnabled = enabled && maximum > 0;
        AutomationProperties.SetAutomationId(picker, id);
        AutomationProperties.SetName(picker, name);
        DesktopShellTheme.ApplyShellComboBoxTheme(picker);
        return picker;
    }
    // Paired with the exact-entry numeric field (SR6 keyboard contract).
    internal static Control WithExactInput(NumericUpDown input, string id, string name)
    {
        AutomationProperties.SetName(input, name);
        var picker = Create(id, name, (int)input.Maximum, (int)(input.Value ?? 0), input.IsEnabled);
        bool syncing = false;
        picker.SelectionChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                input.Value = picker.SelectedIndex;
                picker.SelectedIndex = (int)(input.Value ?? 0);
            }
            finally
            {
                syncing = false;
            }
        };
        input.ValueChanged += (_, _) =>
        {
            if (syncing) return;
            syncing = true;
            try
            {
                picker.SelectedIndex = (int)(input.Value ?? 0);
            }
            finally
            {
                syncing = false;
            }
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(input, 1);
        row.Children.Add(picker);
        row.Children.Add(input);
        return row;
    }
}