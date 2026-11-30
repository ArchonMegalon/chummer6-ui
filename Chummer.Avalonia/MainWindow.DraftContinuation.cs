using Chummer.Application.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia;

public partial class MainWindow
{
    private const string DraftContinuationFilePattern = "*.chummer-draft";
    private const string DraftContinuationFileDescription = "Chummer Draft Continuation Files";

    /// <summary>
    /// File > Save Character As (draft continuation): export the CURRENT
    /// unfinished workspace as a full Core-owned continuation candidate and
    /// write the exact codec bytes through the native save picker.
    /// </summary>
    private async Task SaveAsDraftContinuationAsync()
    {
        await RunUiActionAsync(
            async () =>
            {
                CharacterWorkspaceId? workspaceId = _adapter.State.ActiveWorkspace?.Id;
                OwnerContextStamp? owner = _adapter.State.DisplayOwnerContext;
                if (workspaceId is null || owner is null || !owner.Value.IsValid)
                {
                    MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "no continuation-capable workspace");
                    return;
                }

                byte[]? candidate = await _interactionCoordinator.SaveContinuationCandidateAsync(
                    owner.Value, workspaceId.Value, CancellationToken.None);
                if (candidate is null)
                {
                    MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "continuation export unavailable");
                    return;
                }

                DesktopDownloadSaveResult save = await MainWindowDesktopFileCoordinator.SaveDraftContinuationFileAsync(
                    StorageProvider,
                    candidate,
                    "draft-continuation-" + workspaceId.Value.Value,
                    CancellationToken.None);
                if (save.Outcome == DesktopFileOperationOutcome.Cancelled)
                {
                    MainWindowFeedbackCoordinator.ShowImportFileCancelled(_controls.ToolStrip, "Save Draft Continuation As");
                    return;
                }
                if (save.Outcome != DesktopFileOperationOutcome.Completed)
                {
                    MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "save picker unavailable");
                    return;
                }

                MainWindowFeedbackCoordinator.ShowDraftContinuationSaved(_controls.ToolStrip, save.Notice ?? "draft continuation");
            },
            "save draft continuation as");
    }

    /// <summary>WIN-009 gen19 T1109 diagnostic: append draft-continuation transition to a file under the state root.</summary>
    private static void TryLogDcTransition(string stage, string detail)
    {
        try
        {
            string? root = Environment.GetEnvironmentVariable("CHUMMER_DESKTOP_STATE_ROOT");
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            string dir = Path.Combine(root, "Chummer6", "state", "diagnostics");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "draft-continuation.log");
            string line = DateTimeOffset.UtcNow.ToString("o") + " | " + stage + " | " + detail;
            File.AppendAllText(path, line + Environment.NewLine);
        }
        catch
        {
            // diagnostics must never break the real path
        }
    }

    /// <summary>
    /// File > Open (draft continuation): pick a .chummer-draft file, run the
    /// Core admission review, show the review dialog, and on EXPLICIT confirmation
    /// commit the restore and activate the restored workspace. Cancellation,
    /// conflict, and rejected reviews never mutate the current state.
    /// </summary>
    private async Task OpenDraftContinuationAsync()
    {
        DesktopImportFileResult importFile = await MainWindowDesktopFileCoordinator.OpenDraftContinuationFileAsync(
            StorageProvider, CancellationToken.None);
        if (importFile.Outcome == DesktopFileOperationOutcome.Unavailable)
        {
            MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "open picker unavailable");
            return;
        }
        const string pickerTitle = "Open Draft Continuation";
        if (importFile.Outcome == DesktopFileOperationOutcome.Cancelled)
        {
            MainWindowFeedbackCoordinator.ShowImportFileCancelled(_controls.ToolStrip, pickerTitle);
            return;
        }
        if (importFile.Outcome != DesktopFileOperationOutcome.Completed || importFile.Payload is null)
        {
            return;
        }

        TryLogDcTransition("picked", "bytes=" + importFile.Payload.Length + " label=" + importFile.SourceLabel);

        await RunUiActionAsync(
            async () =>
            {
                OwnerContextStamp? owner = _adapter.State.DisplayOwnerContext;
                TryLogDcTransition("owner", "null=" + (owner is null).ToString() + " valid=" + (owner is { IsValid: true }).ToString());
                if (owner is null || !owner.Value.IsValid)
                {
                    MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "owner context unavailable");
                    return;
                }

                IWorkspaceContinuationReview? review = await _interactionCoordinator.ReviewDraftContinuationAsync(
                    owner.Value, importFile.Payload, CancellationToken.None);
                TryLogDcTransition("review", (review is null) ? "NULL" : review.Result.ToString());
                if (review is null)
                {
                    MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "continuation review unavailable");
                    return;
                }

                using (review)
                {
                    DesktopDraftContinuationReviewOutcome dialogOutcome =
                        await MainWindowFeedbackCoordinator.ShowDraftContinuationReviewDialogAsync(
                            this, review, importFile.SourceLabel);
                    TryLogDcTransition("dialog", dialogOutcome.ToString());
                    if (dialogOutcome != DesktopDraftContinuationReviewOutcome.Confirmed)
                    {
                        // Cancel path: review disposed, nothing mutated.
                        MainWindowFeedbackCoordinator.ShowDraftContinuationCancelled(_controls.ToolStrip);
                        return;
                    }

                    WorkspaceContinuationRestoreResult restore = await _interactionCoordinator.ConfirmDraftContinuationAsync(
                        owner.Value, review, explicitlyConfirmed: true, CancellationToken.None);
                    TryLogDcTransition("confirm", restore.Outcome
                        + " blockers=" + (restore.Blockers is { Count: > 0 } rb ? string.Join(";", rb) : "(none)")
                        + " receipt=" + (restore.Receipt is null ? "null" : "present"));
                    if (restore.Outcome is not (WorkspaceContinuationRestoreOutcome.Applied
                        or WorkspaceContinuationRestoreOutcome.Recovered
                        or WorkspaceContinuationRestoreOutcome.AlreadyCurrent))
                    {
                        MainWindowFeedbackCoordinator.ShowDraftContinuationBlocked(_controls.ToolStrip, restore);
                        return;
                    }

                    await ActivateRestoredDraftContinuationAsync(owner.Value, importFile.Payload, restore);
                    MainWindowFeedbackCoordinator.ShowDraftContinuationRestored(_controls.ToolStrip);
                }
            },
            "open draft continuation");
    }

    /// <summary>Post-confirm activation through the presenter's continuation path.</summary>
    private async Task ActivateRestoredDraftContinuationAsync(
        OwnerContextStamp owner, byte[] candidateBytes, WorkspaceContinuationRestoreResult restore)
    {
        if (restore.Receipt is null || restore.Target?.WorkspaceId is null)
        {
            return;
        }

        if (!CharacterOverviewPresenter.TryDecodeContinuationCandidate(candidateBytes, out WorkspaceContinuationExport expected))
        {
            MainWindowFeedbackCoordinator.ShowDraftContinuationBlocked(_controls.ToolStrip, restore);
            return;
        }

        bool activated = await _interactionCoordinator.ActivateDraftContinuationAsync(
            owner, expected, restore.Receipt, CancellationToken.None);
        TryLogDcTransition("activate", "result=" + activated);
    }
}

internal enum DesktopDraftContinuationReviewOutcome
{
    Confirmed,
    Cancelled
}
