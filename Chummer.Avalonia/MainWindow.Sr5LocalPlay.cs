using Avalonia.Controls;
using Avalonia.Interactivity;
using Chummer.Presentation.Overview;
using Microsoft.Extensions.DependencyInjection;

namespace Chummer.Avalonia;

public partial class MainWindow
{
    private void RefreshSr5LocalPlayEntry(CharacterOverviewState state)
    {
        Sr5LocalPlayEntry.IsVisible = ClassicModePolicy.ResolveCurrentMode() == DesktopUiMode.Classic;
        if (!Sr5LocalPlayEntry.IsVisible) return;
        var service = App.Services?.GetService<DesktopSr5LocalPlayService>();
        var admission = service?.EvaluateActive() ?? new DesktopSr5LocalPlayAdmission(false, "Local play is unavailable.", null);
        Sr5LocalPlayButton.IsEnabled = admission.IsAdmitted;
        Sr5LocalPlayReason.Text = admission.DisabledReason ?? string.Empty;
    }

    private void Sr5LocalPlay_OnClick(object? sender, RoutedEventArgs e)
    {
        var service = App.Services?.GetService<DesktopSr5LocalPlayService>();
        var admission = service?.EvaluateActive();
        if (service is null || admission is not { IsAdmitted: true, WorkspaceIdValue: { } id }) return;
        var captured = service.TryCapture(id);
        if (captured is null)
        {
            Sr5LocalPlayReason.Text = "Current owner or SR5 runtime is unavailable; refresh the runner and try again.";
            return;
        }
        // Retain the opening admission; a later switch back never authorizes this window again.
        var presenter = service.CreatePresenter(() => service.TryCapture(id) == captured ? captured : null);
        var workspace = _adapter.State.ActiveWorkspace!;
        string title = !string.IsNullOrWhiteSpace(workspace.Alias) ? workspace.Alias : workspace.Name;
        var window = new DesktopSr5LocalPlayWindow(presenter, title, captured.Owner, captured.RuntimeFingerprint);
        void RefreshWindow()
        {
            if (!window.IsVisible) return;
            if (service.TryCapture(id) != captured)
            {
                // Invalidate the entire view, including its runner name and draft.
                window.Close();
                return;
            }
            window.RefreshAdmission();
        }
        EventHandler refresh = (_, _) =>
        {
            if (global::Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) RefreshWindow();
            else global::Avalonia.Threading.Dispatcher.UIThread.Post(RefreshWindow);
        };
        _adapter.Updated += refresh;
        window.Closed += (_, _) => _adapter.Updated -= refresh;
        window.Show(this);
    }
}
