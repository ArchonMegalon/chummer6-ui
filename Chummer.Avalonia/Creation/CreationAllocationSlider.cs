using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;

namespace Chummer.Avalonia.Creation;

internal static class CreationAllocationSlider
{
    internal static Slider Create(string id, string name, int maximum, int value, bool enabled)
    {
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = maximum,
            Value = value,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            SmallChange = 1,
            LargeChange = 1,
            MinWidth = 72,
            IsEnabled = enabled && maximum > 0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetAutomationId(slider, id);
        AutomationProperties.SetName(slider, name);
        return slider;
    }

    // Keep the exact-entry field and its existing draft validation in the same row.
    internal static Control WithExactInput(NumericUpDown input, string id, string name)
    {
        AutomationProperties.SetName(input, name);
        var slider = Create(id, name, (int)input.Maximum, (int)(input.Value ?? 0), input.IsEnabled);
        slider.ValueChanged += (_, _) =>
        {
            input.Value = (decimal)Math.Round(slider.Value);
            slider.Value = (double)(input.Value ?? 0);
        };
        input.ValueChanged += (_, _) => slider.Value = (double)(input.Value ?? 0);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(input, 1);
        row.Children.Add(slider);
        row.Children.Add(input);
        return row;
    }
}
