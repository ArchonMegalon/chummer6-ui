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

        await RunUiActionAsync(
            async () =>
            {
                OwnerContextStamp? owner = _adapter.State.DisplayOwnerContext;
                if (owner is null || !owner.Value.IsValid)
                {
                    MainWindowFeedbackCoordinator.ShowDraftContinuationUnavailable(_controls.ToolStrip, "owner context unavailable");
                    return;
                }

                IWorkspaceContinuationReview? review = await _interactionCoordinator.ReviewDraftContinuationAsync(
                    owner.Value, importFile.Payload, CancellationToken.None);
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
                    if (dialogOutcome != DesktopDraftContinuationReviewOutcome.Confirmed)
                    {
                        // Cancel path: review disposed, nothing mutated.
                        MainWindowFeedbackCoordinator.ShowDraftContinuationCancelled(_controls.ToolStrip);
                        return;
                    }

                    WorkspaceContinuationRestoreResult restore = await _interactionCoordinator.ConfirmDraftContinuationAsync(
                        owner.Value, review, explicitlyConfirmed: true, CancellationToken.None);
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

        await _interactionCoordinator.ActivateDraftContinuationAsync(
            owner, expected, restore.Receipt, CancellationToken.None);
    }
}

internal enum DesktopDraftContinuationReviewOutcome
{
    Confirmed,
    Cancelled
}
