using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Chummer.Presentation.Shell;
using Chummer.Application.Owners;
using Chummer.Contracts.Characters;
using Chummer.Contracts.Content;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Workspaces;
using Chummer.Desktop.Runtime;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

internal sealed class DesktopRuleEnvironmentStudioWindow : Window
{
    private readonly DesktopInstallLinkingState _installState;
    private readonly OwnerContextStamp? _displayOwner;
    private readonly long? _displayRevision;
    private readonly IChummerClient _client;
    private readonly WorkspacePortabilityActivity? _portabilityActivity;
    private readonly RuleEnvironmentStudioProjection _projection;

    private DesktopRuleEnvironmentStudioWindow(
        Window owner,
        DesktopInstallLinkingState installState,
        IChummerClient client,
        OwnerContextStamp? displayOwner,
        long? displayRevision,
        WorkspacePortabilityActivity? portabilityActivity,
        RuleEnvironmentStudioProjection projection)
    {
        _installState = installState;
        _client = client;
        _displayOwner = displayOwner;
        _displayRevision = displayRevision;
        _portabilityActivity = portabilityActivity;
        _projection = projection;
        _activeWorkspaceId = projection.WorkspaceId;

        Title = "Rules Setup";
        Width = 860;
        Height = 660;
        MinWidth = 720;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        Content = new ScrollViewer
        {
            Content = new Border
            {
                Padding = new Thickness(16),
                Child = new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        CreateReviewSection("Rules package changes", BuildLifecycleBody()),
                        CreateReviewSection("Changes", BuildDiffBody()),
                        CreateReviewSection("Notes", BuildReceiptBody()),
                        DesktopShellTheme.CreateSection(
                            "Portable amend round trip",
                            BuildAmendSection(),
                            actionContent: null,
                            padding: 8,
                            cornerRadius: 4,
                            includeHeading: true,
                            spacing: 0),
                        CreateActionRow(CreatePrimaryActions(owner)),
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 8,
                            Children =
                            {
                                CreateButton("Close", static () => Task.CompletedTask, closeWindow: true)
                            }
                        }
                    }
                }
            }
        };
    }

    public static async Task ShowAsync(Window owner, string headId, WorkspacePortabilityActivity? portabilityActivity = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);

        await ShowAsync(owner, headId, portabilityActivity, activeWorkspaceId: null).ConfigureAwait(true);
    }

    public static async Task<bool> ShowAsync(
        Window owner,
        string headId,
        WorkspacePortabilityActivity? portabilityActivity,
        string? activeWorkspaceId)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(headId);

        // The selection is captured before the first await so a runner switch during loading
        // cannot re-bind the projection reads; they stay bound to the runner opened from.
        string? selectedWorkspaceId = activeWorkspaceId;
        DesktopRuleEnvironmentStudioWindow dialog = await CreateAsync(
            owner, headId, portabilityActivity, selectedWorkspaceId).ConfigureAwait(true);
        var shell = App.Services?.GetService(typeof(IShellPresenter)) as IShellPresenter;
        void CloseOnOwnerChange(object? sender, EventArgs args)
        {
            void Check()
            {
                if (dialog.IsVisible && !dialog.IsDisplayedOwnerCurrent()) dialog.Close();
            }

            if (Dispatcher.UIThread.CheckAccess()) Check();
            else Dispatcher.UIThread.Post(Check);
        }

        if (shell is not null) shell.StateChanged += CloseOnOwnerChange;
        try
        {
            return await ShowForCurrentOwnerAsync(dialog.IsDisplayedOwnerCurrent, () => dialog.ShowDialog(owner));
        }
        finally
        {
            if (shell is not null) shell.StateChanged -= CloseOnOwnerChange;
        }
    }

    internal static async Task<bool> ShowForCurrentOwnerAsync(Func<bool> isCurrent, Func<Task> show)
    {
        if (!isCurrent()) return false;
        await show();
        // An account change can also close the dialog while it is open.
        return isCurrent();
    }

    private static async Task<DesktopRuleEnvironmentStudioWindow> CreateAsync(
        Window owner,
        string headId,
        WorkspacePortabilityActivity? portabilityActivity,
        string? activeWorkspaceId)
    {
        IChummerClient client = (IChummerClient)(App.Services?.GetService(typeof(IChummerClient))
            ?? throw new InvalidOperationException("Desktop rule environment studio requires an IChummerClient instance."));

        DesktopInstallLinkingState installState = DesktopInstallLinkingRuntime.LoadOrCreateState(headId);
        var bound = client as IOwnerBoundWorkspaceMutationClient;
        OwnerContextStamp? displayOwner = bound?.CaptureOwnerContext();
        IReadOnlyList<WorkspaceListItem> workspaces = await ReadWorkspacesAsync(client).ConfigureAwait(true);
        var selected = ResolveLeadWorkspace(workspaces, activeWorkspaceId);
        RuleEnvironmentStudioProjection projection = await ReadBuildExplainProjectionAsync(client, workspaces, activeWorkspaceId).ConfigureAwait(true);
        if (bound is not null && displayOwner != bound.CaptureOwnerContext())
        {
            projection = await ReadBuildExplainProjectionAsync(client, Array.Empty<WorkspaceListItem>(), null).ConfigureAwait(true);
            displayOwner = null;
            selected = null;
            portabilityActivity = null;
        }
        return new DesktopRuleEnvironmentStudioWindow(owner, installState, client, displayOwner,
            selected?.ContentRevision, portabilityActivity, projection);
    }

    private static async Task<IReadOnlyList<WorkspaceListItem>> ReadWorkspacesAsync(IChummerClient client)
    {
        try
        {
            IReadOnlyList<WorkspaceListItem> workspaces = await client.ListWorkspacesAsync(CancellationToken.None).ConfigureAwait(false);
            return workspaces
                .OrderByDescending(static workspace => workspace.LastUpdatedUtc)
                .ToArray();
        }
        catch
        {
            return Array.Empty<WorkspaceListItem>();
        }
    }

    internal static WorkspaceListItem? ResolveLeadWorkspace(
        IReadOnlyList<WorkspaceListItem> workspaces,
        string? activeWorkspaceId)
    {
        if (string.IsNullOrWhiteSpace(activeWorkspaceId))
        {
            return workspaces.FirstOrDefault();
        }

        return workspaces.FirstOrDefault(workspace =>
            string.Equals(workspace.Id.Value, activeWorkspaceId, StringComparison.Ordinal));
    }

    internal static async Task<RuleEnvironmentStudioProjection> ReadBuildExplainProjectionAsync(
        IChummerClient client,
        IReadOnlyList<WorkspaceListItem> workspaces,
        string? activeWorkspaceId)
    {
        WorkspaceListItem? leadWorkspace = ResolveLeadWorkspace(workspaces, activeWorkspaceId);
        string? rulesetId = leadWorkspace?.RulesetId;
        string effectiveRulesetId = rulesetId ?? "unresolved";
        string lifecycleSummary = "Rules setup is waiting for a workspace before it can match packages to a concrete ruleset.";
        string diffSummary = "No workspace change summary is available yet.";
        string receiptSummary = "Explanations will appear after the active runtime and build path can be read.";
        bool readNeedsRecovery = false;
        ActiveRuntimeStatusProjection? activeRuntime = null;
        RuntimeInspectorProjection? runtimeInspector = null;
        IReadOnlyList<DesktopBuildPathSuggestion> suggestions = [];
        DesktopBuildPathPreview? preview = null;

        try
        {
            ShellBootstrapSnapshot bootstrap = await client.GetShellBootstrapAsync(rulesetId, CancellationToken.None).ConfigureAwait(false);
            activeRuntime = bootstrap.ActiveRuntime;
            // Gen25 item-1: the runner the window was opened FROM owns the projection's ruleset
            // identity. bootstrap.ActiveRulesetId is session-derived and follows the CURRENT
            // session focus, so binding to it would let a runner switch mid-load re-point the
            // suggestions/preview at the other runner while build/rules reads stay on the
            // captured one. Only fill from the session when no selection was captured (or the
            // captured draft carries no stored ruleset id).
            string? sessionRulesetId = string.IsNullOrWhiteSpace(bootstrap.ActiveRulesetId)
                ? bootstrap.RulesetId
                : bootstrap.ActiveRulesetId;
            effectiveRulesetId = rulesetId ?? sessionRulesetId;
            if (activeRuntime is not null)
            {
                runtimeInspector = await client.GetRuntimeInspectorProfileAsync(
                    activeRuntime.ProfileId,
                    rulesetId ?? activeRuntime.RulesetId,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            activeRuntime = null;
            runtimeInspector = null;
        }

        try
        {
            suggestions = await client.GetBuildPathSuggestionsAsync(effectiveRulesetId, CancellationToken.None).ConfigureAwait(false);
            DesktopBuildPathSuggestion? suggestion = suggestions.FirstOrDefault();
            WorkspaceListItem? workspace = leadWorkspace;
            if (suggestion is not null && workspace is not null)
            {
                preview = await client.GetBuildPathPreviewAsync(
                    suggestion.BuildKitId,
                    workspace.Id,
                    effectiveRulesetId,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
            suggestions = [];
            preview = null;
        }

        if (leadWorkspace is not null)
        {
            try
            {
                Task<CharacterBuildSection> buildTask = client.GetBuildAsync(leadWorkspace.Id, CancellationToken.None);
                Task<CharacterRulesSection> rulesTask = client.GetRulesAsync(leadWorkspace.Id, CancellationToken.None);
                await Task.WhenAll(buildTask, rulesTask).ConfigureAwait(false);
                lifecycleSummary = $"Rules setup is using {leadWorkspace.Summary.Name} with the {buildTask.Result.BuildMethod} build method.";
                diffSummary = $"Changes compare {rulesTask.Result.GameEdition} rules with {preview?.RuntimeCompatibilitySummary ?? "the current runtime"}.";
                receiptSummary = $"Explanations connect {activeRuntime?.RuntimeFingerprint ?? leadWorkspace.RulesetId} to {preview?.SupportClosureSummary ?? "workspace support reuse"}.";
            }
            catch
            {
                readNeedsRecovery = true;
                lifecycleSummary = $"Rules setup loaded {leadWorkspace.Summary.Name}, but build and rules sections need a refresh before package changes. Use 'Retry rules read' to try again after the package problem is fixed.";
            }
        }

        string runtimeSummary = runtimeInspector is null
            ? "Runtime inspector profile is not attached."
            : $"Runtime inspector profile {runtimeInspector.TargetId} is attached.";
        string suggestionSummary = suggestions.Count == 0
            ? "No build-path suggestion is published."
            : $"Recommended build-path suggestion: {suggestions[0].Title}.";

        return new RuleEnvironmentStudioProjection(
            effectiveRulesetId,
            leadWorkspace?.Id.Value,
            lifecycleSummary,
            diffSummary,
            receiptSummary,
            runtimeSummary,
            suggestionSummary,
            readNeedsRecovery);
    }

    private string BuildLifecycleBody()
    {
        List<string> lines =
        [
            "Rules setup",
            $"Ruleset: {_projection.RulesetId}",
            $"Package changes: {_projection.LifecycleSummary}",
            _projection.RuntimeSummary,
            _projection.SuggestionSummary
        ];
        if (_projection.ReadNeedsRecovery)
        {
            lines.Add("Recovery: use 'Retry rules read' to reload this runner's build and rules after the package problem is fixed.");
        }

        return string.Join("\n", lines);
    }

    private string BuildDiffBody()
        => string.Join(
            "\n",
            [
                $"Changes: {_projection.DiffSummary}",
                _portabilityActivity is null
                    ? "No recent portable import or export record is attached."
                    : $"Import environment before: {DesktopTrustReceiptText.BuildImportDiffBefore(_portabilityActivity.Receipt)}",
                _portabilityActivity is null
                    ? "No after-state record is attached."
                    : $"Import environment after: {DesktopTrustReceiptText.BuildImportDiffAfter(_portabilityActivity.Receipt)}"
            ]);

    private string BuildReceiptBody()
    {
        if (_portabilityActivity is null)
        {
            return string.Join(
                "\n",
                [
                    $"Explanations: {_projection.ReceiptSummary}",
                    "Rules setup: no recent import details are attached.",
                    "Support: runtime, build-path, and workspace summaries can be reused after the next portable import or export."
                ]);
        }

        WorkspacePortabilityReceipt receipt = _portabilityActivity.Receipt;
        return string.Join(
            "\n",
            [
                $"Explanations: {_projection.ReceiptSummary}",
                $"Rules setup: {DesktopTrustReceiptText.BuildImportRuleEnvironment(receipt)}",
                "Explanation: " + DesktopTrustReceiptText.BuildImportExplainReceipt(receipt),
                $"Support: {DesktopTrustReceiptText.BuildImportSupportReuse(receipt)}"
            ]);
    }

    private IReadOnlyList<Button> CreatePrimaryActions(Window owner)
    {
        List<Button> actions =
        [
            CreateButton("Desktop Home", () => OpenHomeAsync(owner), isPrimary: true),
            CreateButton("Campaign Workspace", () => OpenCampaignWorkspaceAsync(owner)),
            CreateButton("Support", () => OpenSupportAsync(owner))
        ];

        if (_projection.ReadNeedsRecovery)
        {
            actions.Add(CreateButton("Retry rules read", () => RetryRulesReadAsync(owner)));
        }

        if (!string.IsNullOrWhiteSpace(_projection.WorkspaceId))
        {
            actions.Add(CreateButton("Open current workspace", () => OpenWorkspaceInDesktopShellAsync(owner, _projection.WorkspaceId!)));
            Button? holder = null;
            Button amendButton = CreateButton("Amend from portable export", () => RunAmendRoundTripAsync(owner, holder!));
            amendButton.Name = "AmendRoundTripButton";
            amendButton.IsEnabled = CanAmendDisplayedRunner();
            holder = amendButton;
            actions.Add(amendButton);
        }

        return actions;
    }

    private Task OpenHomeAsync(Window owner)
        => DesktopHomeWindow.ShowAsync(owner, _installState.HeadId);

    private Task OpenSupportAsync(Window owner)
        => DesktopSupportWindow.ShowAsync(owner, _installState.HeadId);

    private Task OpenCampaignWorkspaceAsync(Window owner)
        => DesktopCampaignWorkspaceWindow.ShowAsync(owner, _installState.HeadId);

    private async Task OpenWorkspaceInDesktopShellAsync(Window owner, string workspaceId)
    {
        if (owner is MainWindow mainWindow)
        {
            await mainWindow.OpenWorkspaceFromDesktopSurfaceAsync(workspaceId).ConfigureAwait(true);
            Close();
            return;
        }

        DesktopInstallLinkingRuntime.TryOpenWorkspacePortal(workspaceId, fragment: "portable-exchange");
    }

    private async Task RetryRulesReadAsync(Window owner)
    {
        // Actionable missing-package recovery: close this window and re-run the
        // SAME captured binding (head id, portability activity, selected runner)
        // so the projection reads bind to the same runner again.
        var stillCurrent = IsDisplayedOwnerCurrent();
        Close();
        if (stillCurrent) await ShowAsync(owner, _installState.HeadId, _portabilityActivity, _activeWorkspaceId).ConfigureAwait(true);
    }

    private WorkspaceAmendRoundTripRecord? _lastAmendRoundTrip;
    private StackPanel? _amendBody;
    private readonly string? _activeWorkspaceId;

    private bool IsDisplayedOwnerCurrent()
    {
        if (_client is not IOwnerBoundWorkspaceMutationClient bound) return _displayOwner is null;
        try { return _displayOwner is { IsValid: true } owner && bound.CaptureOwnerContext() == owner; }
        catch (InvalidOperationException) { return false; }
    }

    private bool CanAmendDisplayedRunner()
        => _displayOwner is { IsValid: true } && _displayRevision is > 0
            && _client is IOwnerBoundPortableAmendClient && IsDisplayedOwnerCurrent();

    private async Task RunAmendRoundTripAsync(Window owner, Button amendButton)
    {
        amendButton.IsEnabled = false;
        try
        {
            if (!CanAmendDisplayedRunner() || _displayOwner is not { } originalOwner
                || _displayRevision is not { } revision || string.IsNullOrWhiteSpace(_projection.WorkspaceId)
                || _client is not IOwnerBoundPortableAmendClient amend)
            {
                _lastAmendRoundTrip = WorkspaceAmendRoundTripRecord.Failure("Reopen Rules Setup for the current runner.");
            }
            else
            {
                var result = await amend.AmendFromPortableExportAsync(originalOwner,
                    new CharacterWorkspaceId(_projection.WorkspaceId), revision, CancellationToken.None).ConfigureAwait(true);
                if (!CanAmendDisplayedRunner()) { Close(); return; }
                _lastAmendRoundTrip = WorkspaceAmendRoundTripRecord.CreateSuccess(result.Export, result.Import);
            }
        }
        catch (Exception ex)
        {
            if (!CanAmendDisplayedRunner()) { Close(); return; }
            _lastAmendRoundTrip = WorkspaceAmendRoundTripRecord.Failure(ex.Message);
        }
        RefreshAmendBody();
        amendButton.IsEnabled = CanAmendDisplayedRunner();
    }

    private void RefreshAmendBody()
    {
        StackPanel? body = _amendBody;
        if (body is null || _lastAmendRoundTrip is null)
        {
            return;
        }

        body.Children.Clear();
        foreach (TextBlock line in BuildAmendBodyLines(_lastAmendRoundTrip))
        {
            body.Children.Add(line);
        }
    }

    private static IReadOnlyList<TextBlock> BuildAmendBodyLines(WorkspaceAmendRoundTripRecord roundTrip)
    {
        if (!roundTrip.Success)
        {
            return
            [
                new TextBlock
                {
                    Text = $"Amend round trip failed: {roundTrip.Summary}",
                    TextWrapping = TextWrapping.Wrap
                }
            ];
        }

        var lines = new List<TextBlock>
        {
            new TextBlock
            {
                Text = $"Amend completed: portable export re-imported as workspace {roundTrip.ImportedWorkspaceId}.",
                TextWrapping = TextWrapping.Wrap
            }
        };

        if (roundTrip.ExportReceipt?.Portability is { } portability)
        {
            lines.Add(new TextBlock
            {
                Text = $"Export receipt: {portability.ReceiptSummary} ({roundTrip.ExportReceipt.Format})",
                TextWrapping = TextWrapping.Wrap
            });
            lines.Add(new TextBlock
            {
                Text = $"Portability: {portability.CompatibilityState}; next safe action: {portability.NextSafeAction}",
                TextWrapping = TextWrapping.Wrap
            });
            foreach (string mode in portability.SupportedExchangeModes)
            {
                lines.Add(new TextBlock
                {
                    Text = $"Supported exchange mode: {mode}",
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        if (roundTrip.ImportResult is not null)
        {
            lines.Add(new TextBlock
            {
                Text = $"Import receipt: {roundTrip.ImportResult.ImportReceiptId}",
                TextWrapping = TextWrapping.Wrap
            });
        }

        return lines;
    }

    private sealed record WorkspaceAmendRoundTripRecord(
        bool Success,
        string Summary,
        WorkspaceExportReceipt? ExportReceipt = null,
        WorkspaceImportResult? ImportResult = null,
        string? ImportedWorkspaceId = null)
    {
        public static WorkspaceAmendRoundTripRecord CreateSuccess(
            WorkspaceExportReceipt exportReceipt,
            WorkspaceImportResult importResult)
            => new(
                Success: true,
                Summary: importResult.ImportReceiptId,
                ExportReceipt: exportReceipt,
                ImportResult: importResult,
                ImportedWorkspaceId: importResult.Id.Value);

        public static WorkspaceAmendRoundTripRecord Failure(string summary)
            => new(Success: false, Summary: summary);
    }

    private StackPanel BuildAmendSection()
    {
        var body = new StackPanel { Spacing = 4 };
        body.Name = "AmendBody";
        _amendBody = body;
        body.Children.Add(new TextBlock
        {
            Text = "Run a governed amend: export the current workspace as a portable dossier, re-import it, and record both receipts.",
            TextWrapping = TextWrapping.Wrap
        });
        if (_lastAmendRoundTrip is not null)
        {
            foreach (TextBlock line in BuildAmendBodyLines(_lastAmendRoundTrip))
            {
                body.Children.Add(line);
            }
        }

        return body;
    }

    internal static Border CreateReviewSection(string title, string body)
    {
        TextBlock bodyText = new()
        {
            Text = body,
            TextWrapping = TextWrapping.Wrap
        };
        return DesktopShellTheme.CreateSection(
            title,
            bodyText,
            actionContent: null,
            padding: 8,
            cornerRadius: 4,
            includeHeading: true,
            spacing: 4);
    }

    private static StackPanel CreateActionRow(IReadOnlyList<Button> actions)
        => DesktopShellTheme.CreateStackActionRow(actions, spacing: 8);

    private static Button CreateButton(string label, Func<Task> action, bool closeWindow = false, bool isPrimary = false)
        => DesktopShellTheme.CreateButton(label, action, closeWindow, isPrimary, minWidth: 104);

    internal sealed record RuleEnvironmentStudioProjection(
        string RulesetId,
        string? WorkspaceId,
        string LifecycleSummary,
        string DiffSummary,
        string ReceiptSummary,
        string RuntimeSummary,
        string SuggestionSummary,
        bool ReadNeedsRecovery);
}
