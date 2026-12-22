using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Chummer.Application.Owners;
using Chummer.Contracts.Session;
using Chummer.Contracts.Trackers;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

/// <summary>
///     Local SR5 Play surface for the classic workspace (issue #644 comment 7671773703 item 2): a
///     presenter-driven window that plays against the open saved runner in-process. The play journal
///     is durable across restarts; the window is recreated fresh on each launch and re-hydrates from
///     the presenter journal plus the current overlay projection. The view adds no rule math, never
///     touches the journal directly and never edits character XML: every action goes through the
///     production <see cref="Sr5LocalPlayPresenter"/>.
/// </summary>
public sealed class DesktopSr5LocalPlayWindow : Window
{
    private readonly Sr5LocalPlayPresenter _presenter;
    private readonly string _characterId;
    private readonly OwnerContextStamp _owner;
    private readonly string _runtimeFingerprint;
    private readonly TextBlock _titleText;
    private readonly TextBlock _statusText;
    private readonly TextBlock _conditionText;
    private readonly TextBlock _actionReason;
    private readonly ComboBox _actionCombo;
    private readonly ScrollViewer _logScroll;
    private readonly StackPanel _logPanel;
    private readonly TextBox _noteBox;
    private readonly Button _noteAddButton;
    private readonly Button _runButton;
    private readonly Button _edgeConfirmButton;
    private readonly Button _edgeCancelButton;
    private readonly StackPanel _edgeActionsRow;
    private readonly Button _closeButton;
    private Sr5LocalPlayFrame? _frame;
    private Sr5LocalPlayScreen? _screen;
    private Sr5LocalPlayFrame? _edgeReviewFrame;
    private string _lastActionSignature = "\u0001initial";
    private readonly CancellationTokenSource _lifetime = new();

    private const string PlayWindowAutomationId = "desktop-sr5-local-play-window";
    private const string EdgeSpendActionId = "edge-spend";
    private const int MaxRenderedHistory = 200;

    public DesktopSr5LocalPlayWindow(
        Sr5LocalPlayPresenter presenter,
        string characterId,
        OwnerContextStamp owner,
        string runtimeFingerprint)
    {
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _characterId = characterId ?? throw new ArgumentNullException(nameof(characterId));
        _owner = owner;
        _runtimeFingerprint = runtimeFingerprint;

        Title = "Local Play \u2014 " + _characterId;
        Width = 470;
        Height = 440;
        CanResize = true;
        ShowInTaskbar = true;
        SetValue(AutomationProperties.AutomationIdProperty, PlayWindowAutomationId);
        SetValue(AutomationProperties.NameProperty, "Local Play");

        _titleText = new TextBlock { FontWeight = FontWeight.SemiBold, FontSize = 14 };
        _titleText.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-title");
        _statusText = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85, FontSize = 12 };
        _statusText.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-status");
        _statusText.Text = "Preparing local play\u2026";
        _conditionText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Loading saved condition and Edge\u2026",
            FontSize = 11.5,
            Opacity = 0.8
        };
        _conditionText.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-condition");
        _actionReason = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Opacity = 0.8 };
        _actionReason.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-action-reason");

        _logPanel = new StackPanel();
        _logPanel.Children.Add(new TextBlock
        {
            Text = "No play events yet.",
            Opacity = 0.7,
            Margin = new Thickness(0, 4, 0, 4)
        });
        _logScroll = new ScrollViewer { Content = _logPanel, FontSize = 11.5 };
        _logScroll.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-log");

        _noteBox = new TextBox { Watermark = "Add a note to the play journal\u2026" };
        _noteBox.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-note-box");
        _noteBox.SetValue(AutomationProperties.NameProperty, "Play note");
        _noteAddButton = new Button { Content = "Add", MinWidth = 56, Padding = new Thickness(8, 2, 8, 2) };
        _noteAddButton.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-note-add");
        _noteAddButton.SetValue(AutomationProperties.NameProperty, "Add Note");

        _edgeConfirmButton = new Button { Content = "Confirm", MinWidth = 64, Padding = new Thickness(8, 2, 8, 2) };
        _edgeConfirmButton.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-edge-confirm");
        _edgeConfirmButton.SetValue(AutomationProperties.NameProperty, "Confirm Edge Spend");
        _edgeCancelButton = new Button { Content = "Cancel", MinWidth = 64, Padding = new Thickness(8, 2, 8, 2) };
        _edgeCancelButton.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-edge-cancel");
        _edgeCancelButton.SetValue(AutomationProperties.NameProperty, "Cancel Edge Spend");
        _closeButton = new Button { Content = "\u2715", MinWidth = 30, MinHeight = 24, Padding = new Thickness(4, 0, 4, 0) };
        _closeButton.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-close");
        _closeButton.SetValue(AutomationProperties.NameProperty, "Close Local Play");

        _actionCombo = new ComboBox { MinHeight = 28, HorizontalAlignment = HorizontalAlignment.Stretch };
        _actionCombo.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-action");
        _actionCombo.SetValue(AutomationProperties.NameProperty, "Play action");
        _runButton = new Button { Content = "Run", MinWidth = 64, Padding = new Thickness(8, 2, 8, 2) };
        _runButton.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-run");
        _runButton.SetValue(AutomationProperties.NameProperty, "Run selected play action");
        // The selection only mirrors into the run button label; the combo keeps
        // its stable sr5-play-action AutomationId (T1397 kept-contract list).
        _actionCombo.SelectionChanged += (_, _) => UpdateRunLabel();
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var headerText = new StackPanel { Spacing = 2 };
        headerText.Children.Add(_titleText);
        headerText.Children.Add(_statusText);
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(_closeButton, 1);
        header.Children.Add(headerText);
        header.Children.Add(_closeButton);

        _edgeActionsRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = false
        };
        _edgeActionsRow.Children.Add(_edgeConfirmButton);
        _edgeActionsRow.Children.Add(_edgeCancelButton);

        var noteRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_noteBox, 0);
        Grid.SetColumn(_noteAddButton, 1);
        noteRow.Children.Add(_noteBox);
        noteRow.Children.Add(_noteAddButton);

        var actionRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(_actionCombo, 0);
        Grid.SetColumn(_runButton, 1);
        actionRow.Children.Add(_actionCombo);
        actionRow.Children.Add(_runButton);

        var root = new Grid
        {
            Margin = new Thickness(10),
            RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto,Auto,Auto,Auto")
        };
        void AddRow(Control child, int row, bool gap = true)
        {
            Grid.SetRow(child, row);
            if (gap) child.Margin = new Thickness(0, 6, 0, 0);
            root.Children.Add(child);
        }
        AddRow(header, 0, gap: false);
        AddRow(_conditionText, 1);
        AddRow(_logScroll, 2);
        AddRow(_edgeActionsRow, 3);
        AddRow(noteRow, 4);
        AddRow(actionRow, 5);
        AddRow(_actionReason, 6);
        Content = root;

        _closeButton.Click += (_, _) => Close();
        _noteAddButton.Click += async (_, _) => await AddNoteAsync();
        _edgeConfirmButton.Click += async (_, _) => await ConfirmEdgeAsync();
        _edgeCancelButton.Click += async (_, _) => await CancelEdgeAsync();
        _runButton.Click += async (_, _) => await DispatchSelectedAsync();
        _runButton.IsEnabled = false;
        Opened += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync()
    {
        var token = _lifetime.Token;
        try
        {
            await _presenter.LoadAsync(token, stage => SetStage(token, stage)).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        if (!token.IsCancellationRequested) Render();
    }

    internal void RefreshAdmission()
    {
        if (!_lifetime.IsCancellationRequested) Render();
    }

    private void SetStage(CancellationToken token, Sr5LocalPlayLoadStage stage)
    {
        if (token.IsCancellationRequested) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetStage(token, stage));
            return;
        }
        string label = stage switch
        {
            Sr5LocalPlayLoadStage.PendingRequests => "Checking saved requests\u2026",
            Sr5LocalPlayLoadStage.RuntimeRefresh => "Refreshing runtime\u2026",
            Sr5LocalPlayLoadStage.Projection => "Projecting current play\u2026",
            Sr5LocalPlayLoadStage.RuntimeValidation => "Validating runtime\u2026",
            _ => "Preparing actions\u2026"
        };
        _statusText.Text = label;
    }

    private void Render()
    {
        Sr5LocalPlayScreen screen = _presenter.Screen;
        _screen = screen;
        _frame = screen.Frame;
        _titleText.Text = "Local Play \u2014 " + _characterId;
        _statusText.Text = screen.Message;
        RenderLog(screen);
        bool current = _frame is not null && _presenter.IsCurrent(_frame);
        bool canAct = current && screen.Pending is null && screen.ProjectionFailure is null && !_presenter.IsBusy;
        bool edgeReady = canAct && _frame!.Actions.Any(a => a.Id == EdgeSpendActionId);
        _noteAddButton.IsEnabled = canAct;
        _noteBox.IsEnabled = canAct;
        RebuildActions(screen, canAct, edgeReady);
        _conditionText.Text = _frame is null ? "Saved condition and Edge unavailable." : DescribeTrackers(_frame.Snapshot);
        _actionReason.Text = screen.Pending is not null ? "A saved request must be resolved before another action."
            : !current ? "The saved runner or its runtime is no longer current. Reopen Play to continue."
            : !edgeReady ? "Edge spend is not offered for this runner's current state." : string.Empty;
        bool edgeReview = _frame is not null
            && _edgeReviewFrame is not null
            && ReferenceEquals(_edgeReviewFrame, _frame)
            && _presenter.IsCurrent(_frame);
        if (_edgeReviewFrame is not null && !edgeReview)
        {
            _edgeReviewFrame = null;
            edgeReview = false;
        }
        _edgeConfirmButton.IsEnabled = edgeReview;
        _edgeCancelButton.IsEnabled = edgeReview;
        _edgeActionsRow.IsVisible = edgeReview;
    }

    private void RebuildActions(Sr5LocalPlayScreen screen, bool canAct, bool edgeReady)
    {
        var labels = new List<ComboBoxItem>();
        // After a verified recovery (or a bounded load failure) the screen has
        // no frame and no pending request; the status line says to reload.
        // Offer that reload as a first-class action instead of a dead picker.
        bool reloadReady = screen.Frame is null && screen.Pending is null
            && screen.ProjectionFailure is null && !_presenter.IsBusy
            && (screen.HasVerifiedReceipt || screen.CommittedActionSnapshot is not null || screen.LoadFailure is not null);
        if (reloadReady)
            AddAction(labels, "reload", "Reload current local play");
        if (screen.Pending is not null && !_presenter.IsBusy)
            AddAction(labels, "recover", "Recover saved request");
        if (screen.Pending is not null && screen.MayResumeOriginal && !_presenter.IsBusy)
            AddAction(labels, "resume", "Resume saved request");
        if (canAct)
            AddAction(labels, "add-note", "Add note");
        if (edgeReady)
            AddAction(labels, "edge-review", "Review Edge spend");
        string signature = string.Join("|", labels.Select(i => i.Tag as string));
        if (signature == _lastActionSignature) return;
        _lastActionSignature = signature;
        string? selected = SelectedActionKey();
        _actionCombo.ItemsSource = labels;
        if (labels.Count == 0)
        {
            _actionCombo.SelectedItem = null;
            _runButton.IsEnabled = false;
            _runButton.Content = "Run";
            return;
        }
        int index = selected is null ? -1 : labels.FindIndex(i => i.Tag as string == selected);
        _actionCombo.SelectedIndex = index >= 0 ? index : 0;
        _runButton.IsEnabled = true;
        UpdateRunLabel();
    }

    // T1397 contract: items are ComboBoxItems with Tag = action key and
    // AutomationId sr5-play-action-item-<label>; the combo itself keeps the
    // stable sr5-play-action id. The run button mirrors the selection verb.
    private static void AddAction(List<ComboBoxItem> labels, string key, string label)
    {
        var item = new ComboBoxItem { Tag = key, Content = label };
        item.SetValue(AutomationProperties.AutomationIdProperty, "sr5-play-action-item-" + label);
        item.SetValue(AutomationProperties.NameProperty, label);
        labels.Add(item);
    }

    private string? SelectedActionKey()
    {
        if (_actionCombo.SelectedItem is ComboBoxItem item && item.Tag is string key) return key;
        return null;
    }

    private void UpdateRunLabel()
    {
        _runButton.Content = SelectedActionKey() switch
        {
            "add-note" => "Add",
            "edge-review" => "Review",
            "recover" => "Recover",
            "resume" => "Resume",
            "reload" => "Reload",
            _ => "Run",
        };
    }

    private async Task DispatchSelectedAsync()
    {
        if (_actionCombo.SelectedItem is not ComboBoxItem choice || choice.Tag is not string key) return;
        switch (key)
        {
            case "add-note":
                await AddNoteAsync();
                break;
            case "edge-review":
                await ReviewEdgeAsync();
                break;
            case "recover":
                await RecoverPendingAsync();
                break;
            case "resume":
                await ResumeAsync();
                break;
            case "reload":
                await ReloadAsync();
                break;
        }
    }

    private void RenderLog(Sr5LocalPlayScreen screen)
    {
        _logPanel.Children.Clear();
        if (screen.Frame is not { } frame)
        {
            _logPanel.Children.Add(new TextBlock
            {
                Text = screen.CommittedActionSnapshot is { } committed
                    ? DescribeCommitted(committed)
                    : "No current play projection. See the status line above.",
                TextWrapping = TextWrapping.Wrap,
                Opacity = 0.75,
                Margin = new Thickness(0, 4, 0, 4)
            });
            return;
        }
        IReadOnlyList<SessionEventEnvelope> history = frame.Snapshot.Play?.History ?? [];
        if (history.Count == 0)
        {
            _logPanel.Children.Add(new TextBlock
            {
                Text = "No play events yet.",
                Opacity = 0.7,
                Margin = new Thickness(0, 4, 0, 4)
            });
            return;
        }
        int first = Math.Max(0, history.Count - MaxRenderedHistory);
        foreach (SessionEventEnvelope envelope in history.Skip(first))
        {
            _logPanel.Children.Add(new TextBlock
            {
                Text = DescribeEnvelope(envelope),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            });
        }
        _logScroll.ScrollToEnd();
    }

    private async Task AddNoteAsync()
    {
        if (_frame is not { } frame || _presenter.IsBusy || !_presenter.IsCurrent(frame)) return;
        string text = _noteBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            _statusText.Text = "Enter a note before adding it.";
            return;
        }
        int priorMatches = frame.Snapshot.Play?.History.Count(e =>
            e.EventType == SessionEventTypes.NoteAppend && e.Payload.TryGetValue("text", out var value)
            && value.StringValue == text) ?? 0;
        try
        {
            await _presenter.AddTextAsync(frame, text, annotation: false, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        // Keep the text unless the resulting frame confirms it was appended.
        if ((_presenter.Screen.Frame?.Snapshot.Play?.History.Count(e =>
            e.EventType == SessionEventTypes.NoteAppend && e.Payload.TryGetValue("text", out var value)
            && value.StringValue == text) ?? 0) > priorMatches)
            _noteBox.Text = string.Empty;
        if (!_lifetime.IsCancellationRequested) Render();
    }

    private async Task ReviewEdgeAsync()
    {
        if (_frame is not { } frame || _presenter.IsBusy || !_presenter.IsCurrent(frame)) return;
        var capture = frame.Context;
        if (!frame.Actions.Any(a => a.Id == EdgeSpendActionId)) return;
        Sr5LocalPlayFrame? review;
        try { review = await _presenter.ReviewEarlyEdgeAsync(capture, _lifetime.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { return; }
        if (_lifetime.IsCancellationRequested) return;
        if (review is null)
        {
            Render();
            return;
        }
        _edgeReviewFrame = review;
        if (_frame is { } current && _presenter.IsCurrent(current) && ReferenceEquals(current, review))
        {
            Render();
            var action = review.Actions.First(a => a.Id == EdgeSpendActionId);
            var edge = review.Snapshot.Trackers.First(t => t.Definition.TrackerId == "edge");
            long amount = action.Payload["amount"].IntegerValue ?? 0;
            _statusText.Text = $"Review: Edge {edge.CurrentValue} → {edge.CurrentValue - amount}. Confirm to spend {amount}.";
        }
        else Render();
    }

    private async Task ConfirmEdgeAsync()
    {
        if (_frame is not { } frame || _edgeReviewFrame is not { } reviewFrame
            || !ReferenceEquals(frame, reviewFrame) || !_presenter.IsCurrent(frame))
        {
            _edgeReviewFrame = null;
            Render();
            return;
        }
        Sr5LocalPlayAction? action = frame.Actions.FirstOrDefault(a => a.Id == EdgeSpendActionId);
        if (action is null)
        {
            _edgeReviewFrame = null;
            _statusText.Text = "Edge spend is not available right now.";
            Render();
            return;
        }
        try
        {
            await _presenter.ApplyAsync(frame, action, confirmed: true, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        _edgeReviewFrame = null;
        if (!_lifetime.IsCancellationRequested) Render();
    }

    private async Task CancelEdgeAsync()
    {
        _edgeReviewFrame = null;
        await Task.CompletedTask.ConfigureAwait(true);
        Render();
    }

    private async Task ResumeAsync()
    {
        if (!_presenter.Screen.MayResumeOriginal || _presenter.IsBusy) return;
        try { await _presenter.ResumeOriginalAsync(_lifetime.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        if (!_lifetime.IsCancellationRequested) Render();
    }

    private async Task RecoverPendingAsync()
    {
        if (_presenter.Screen.Pending is null || _presenter.IsBusy) return;
        try { await _presenter.RecoverAsync(_lifetime.Token).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        if (!_lifetime.IsCancellationRequested) Render();
    }

    // Same-view re-load only: reuses the presenter's own admission checks
    // (capture + SameView + runtime re-validation), then re-renders.
    private async Task ReloadAsync()
    {
        if (_presenter.IsBusy) return;
        try { await LoadAsync().ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        if (!_lifetime.IsCancellationRequested) Render();
    }

    private static string DescribeTrackers(SessionOverlaySnapshot snapshot)
    {
        string Display(string id, string label)
        {
            var tracker = snapshot.Trackers.FirstOrDefault(t => t.Definition.TrackerId == id);
            return tracker is null ? label + ": unavailable"
                : label + ": " + tracker.CurrentValue + "/" + (tracker.Definition.MaximumValue?.ToString(CultureInfo.InvariantCulture) ?? "?");
        }
        return "Saved runner condition · " + Display("physical", "Physical") + " · " + Display("stun", "Stun") + " · " + Display("edge", "Edge");
    }

    private static string DescribeEnvelope(SessionEventEnvelope envelope)
    {
        string at = envelope.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        string detail = envelope.EventType switch
        {
            SessionEventTypes.NoteAppend => envelope.Payload.TryGetValue("text", out var note)
                ? "Note: " + note.StringValue
                : "Note added.",
            SessionEventTypes.EffectAdd => envelope.Payload.TryGetValue("label", out var label)
                ? "Annotation: " + label.StringValue
                : "Annotation added.",
            SessionEventTypes.ResourceSpend => "Edge spent (resource.spend).",
            SessionEventTypes.ResourceRestore => "Edge restored (resource.restore).",
            SessionEventTypes.TrackerIncrement => DescribeTracker(envelope, 1),
            SessionEventTypes.TrackerDecrement => DescribeTracker(envelope, -1),
            _ => envelope.EventType
        };
        return at + "  " + detail;
    }

    private static string DescribeTracker(SessionEventEnvelope envelope, int direction)
    {
        string tracker = envelope.Payload.TryGetValue("trackerId", out var id) ? (id.StringValue ?? "?") : "?";
        long amount = envelope.Payload.TryGetValue("amount", out var value) ? value.IntegerValue ?? 0 : 0;
        return "Tracker " + tracker + " " + (amount * direction >= 0 ? "+" : "") + (amount * direction);
    }

    private static string DescribeCommitted(SessionOverlaySnapshot committed)
    {
        string edge = committed.Trackers.FirstOrDefault(t => t.Definition.TrackerId == "edge") is { } t
            ? t.CurrentValue + "/" + (t.Definition.MaximumValue?.ToString(CultureInfo.InvariantCulture) ?? "?")
            : "n/a";
        return "Last local action was recovered and applied. Current Edge: " + edge
            + ". Reload current play to continue.";
    }

    protected override void OnClosed(EventArgs e)
    {
        _lifetime.Cancel();
        base.OnClosed(e);
    }
}
