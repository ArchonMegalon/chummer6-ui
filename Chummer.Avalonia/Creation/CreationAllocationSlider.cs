using System;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;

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
        // Routed track tap (gen29 revision): a press anywhere on the track moves
        // the rating to the tapped level through the real pointer path. Avalonia 11
        // sliders only step on thumb drag, so the tap route is wired here. The
        // handler tunnels because the template's thumb and repeat buttons mark the
        // press as handled, which would otherwise swallow a bubbling subscription.
        slider.AddHandler(
            InputElement.PointerPressedEvent,
            (_, e) =>
            {
                // T34 (gen30): only primary (left) mouse presses and touch taps
                // move the rating; secondary and middle presses never change
                // it (a right-click must open no allocation and spend nothing)
                // but are still swallowed so the template's repeat buttons
                // cannot step on a right/middle click either.
                var pressProps = e.GetCurrentPoint(slider).Properties;
                if (e.Pointer.Type == global::Avalonia.Input.PointerType.Mouse
                    && !pressProps.IsLeftButtonPressed)
                {
                    e.Handled = true;
                    return;
                }
                // Thumb presses stay with the thumb: the drag route needs the
                // thumb to capture the pointer, so the tap logic must not
                // consume (or mark handled) a press that starts on it.
                if (e.Source is global::Avalonia.Visual sourceVisual
                    && (sourceVisual is Thumb
                        || sourceVisual.GetVisualAncestors().OfType<Thumb>().Any()))
                    return;
                var track = slider.GetVisualDescendants().OfType<Track>().FirstOrDefault();
                if (track is null || track.Bounds.Width <= 0)
                    return;
                double ratio = Math.Clamp(e.GetPosition(track).X / track.Bounds.Width, 0d, 1d);
                double tapped = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
                slider.Value = Math.Round(tapped - slider.Minimum) + slider.Minimum;
                // Consume the press so the template's repeat buttons cannot add
                // another LargeChange step on top of the selected rating.
                e.Handled = true;
            },
            RoutingStrategies.Tunnel);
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
