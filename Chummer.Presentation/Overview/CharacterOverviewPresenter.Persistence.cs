using System.Text;
using System.Text.Json.Nodes;
using Chummer.Contracts.Workspaces;
using Chummer.Application.Owners;
using Chummer.Application.Characters;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public Task UpdateMetadataAsync(UpdateWorkspaceMetadata command, CancellationToken ct)
        => UpdateMetadataCoreAsync(State, command, ct);

    private async Task UpdateMetadataCoreAsync(CharacterOverviewState originalState,
        UpdateWorkspaceMetadata command, CancellationToken ct,
        Action<CommandResult<WorkspaceMetadataResult>?>? observeCanonical = null)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        OwnerContextStamp? originalOwner = originalState.DisplayOwnerContext;
        long displayGeneration = CaptureDisplayGeneration();
        CharacterWorkspaceId? currentWorkspace = originalState.WorkspaceId;
        if (currentWorkspace is null)
        {
            Publish(State with
            {
                Error = "No dossier loaded."
            });
            return;
        }

        if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: false);
            return;
        }

        Publish(State with
        {
            IsBusy = true,
            Error = null,
            PendingDownload = null,
            PendingExport = null,
            PendingPrint = null
        });

        IWorkspaceRecoveryCaptureIntent? postCommitCaptureIntent = null;
        try
        {
            long expectedContentRevision = originalState.ContentRevision;
            if (expectedContentRevision <= 0)
            {
                Publish(State with { IsBusy = false, Error = "Dossier revision is unavailable. Reload before editing." });
                return;
            }

            if (HasAuthoritativeRecoveryLoader)
            {
                long anticipatedContentRevision = checked(expectedContentRevision + 1);
                RecoveryPayloads(originalOwner).TryBeginCaptureIntent(
                    currentWorkspace.Value,
                    anticipatedContentRevision,
                    out postCommitCaptureIntent);
            }

            WorkspaceOperationExecution<WorkspaceMetadataUpdateResult> execution = await _workspaceOperationCoordinator
                .RunCurrentAsync(
                    currentWorkspace.Value,
                    async token =>
                    {
                        WorkspaceMetadataUpdateResult persisted = originalOwner is { } original
                        ? await _workspacePersistenceService.UpdateMetadataAsync(
                            _client, original, currentWorkspace.Value, expectedContentRevision,
                            command, originalState.Preferences, token)
                        : await _workspacePersistenceService.UpdateMetadataAsync(
                        _client,
                        currentWorkspace.Value,
                        expectedContentRevision,
                        command,
                        originalState.Preferences,
                        token);
                        observeCanonical?.Invoke(persisted.CanonicalResult);
                        return persisted;
                    },
                    ct)
                .ConfigureAwait(false);
            if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
            {
                postCommitCaptureIntent?.Dispose();
                AbandonOriginalPersistenceView(displayGeneration, originalState,
                    execution.HasValue && execution.Value.Success);
                return;
            }
            if (!execution.CanPublish || !IsDisplayGenerationCurrent(displayGeneration))
            {
                if (execution.HasValue
                    && execution.Value is { Success: true, Profile: not null } staleResult
                    && HasAuthoritativeRecoveryLoader)
                {
                    long staleContentRevision = staleResult.ContentRevision > 0
                        ? staleResult.ContentRevision
                        : expectedContentRevision + 1;
                    using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
                    bool staleRecoveryCaptured = await TryCaptureRecoveryPayloadAsync(
                        currentWorkspace.Value,
                        staleContentRevision,
                        postCommitBudget.Token,
                        postCommitCaptureIntent, originalOwner: originalOwner).ConfigureAwait(false);
                    if (!staleRecoveryCaptured)
                    {
                        GateStalePostCommitRecovery(
                            originalOwner,
                            currentWorkspace.Value,
                            staleContentRevision,
                            "stale postcommit metadata recovery",
                            "The metadata committed after its view was superseded, but exact recovery validation failed. Review this runner before closing it.");
                    }
                    postCommitCaptureIntent = null;
                }

                postCommitCaptureIntent?.Dispose();
                postCommitCaptureIntent = null;
                return;
            }

            WorkspaceMetadataUpdateResult result = execution.Value;
            if (!result.Success || result.Profile is null)
            {
                postCommitCaptureIntent?.Dispose();
                postCommitCaptureIntent = null;
                WorkspaceSessionState failedSession = result.Outcome == WorkspaceOperationOutcome.Conflict
                    ? SetOriginalSessionConflict(
                        originalOwner,
                        currentWorkspace.Value,
                        new WorkspaceConflictState(
                            "metadata update",
                            expectedContentRevision,
                            result.ContentRevision > 0 ? result.ContentRevision : null,
                            result.Error ?? "The dossier changed before metadata could be updated."))
                    : _workspaceSessionPresenter.State;
                if (result.Outcome == WorkspaceOperationOutcome.Conflict)
                {
                    RecoveryPayloads(originalOwner).SetProtected(
                        currentWorkspace.Value,
                        expectedContentRevision,
                        protectedFromEviction: true);
                }
                Publish(State with
                {
                    IsBusy = false,
                    Error = result.Error,
                    Notice = result.Outcome == WorkspaceOperationOutcome.Conflict
                        ? "Metadata update stopped because a newer dossier revision won. No overwrite was attempted."
                        : State.Notice,
                    Session = failedSession,
                    OpenWorkspaces = failedSession.OpenWorkspaces
                });
                return;
            }

            long contentRevision = result.ContentRevision > 0
                ? result.ContentRevision
                : expectedContentRevision + 1;
            long savedRevision = result.SavedRevision > 0 || State.SavedRevision == 0
                ? result.SavedRevision
                : State.SavedRevision;
            bool recoveryCaptured = !HasAuthoritativeRecoveryLoader;
            if (!recoveryCaptured)
            {
                using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
                recoveryCaptured = await TryCaptureRecoveryPayloadAsync(
                    currentWorkspace.Value,
                    contentRevision,
                    postCommitBudget.Token,
                    postCommitCaptureIntent, originalOwner: originalOwner).ConfigureAwait(false);
                postCommitCaptureIntent = null;
            }
            if (!IsOriginalPersistenceOwnerCurrent(originalOwner) || !IsDisplayGenerationCurrent(displayGeneration))
            {
                AbandonOriginalPersistenceView(displayGeneration, originalState, committed: true);
                return;
            }
            WorkspaceSessionState session = SetOriginalSessionRevisions(
                originalOwner,
                currentWorkspace.Value,
                contentRevision,
                savedRevision);
            string? notice = State.Notice;
            if (!recoveryCaptured)
            {
                session = SetOriginalSessionConflict(
                    originalOwner,
                    currentWorkspace.Value,
                    new WorkspaceConflictState(
                        "postcommit metadata recovery",
                        contentRevision,
                        contentRevision,
                        "The metadata committed, but exact postcommit recovery could not be secured within its bounded verification window."));
                RecoveryPayloads(originalOwner).SetProtected(
                    currentWorkspace.Value,
                    contentRevision,
                    protectedFromEviction: true);
                notice = "Metadata committed, but exact postcommit recovery is review-gated. Keep this runner open.";
            }
            PublishPostCommitState(State with
            {
                IsBusy = false,
                Error = null,
                Session = session,
                OpenWorkspaces = session.OpenWorkspaces,
                WorkspaceId = currentWorkspace,
                Profile = result.Profile,
                Preferences = result.Preferences,
                Notice = notice
            }, displayGeneration);
            TryCapturePostCommitWorkspaceView(
                "Metadata committed, but the local workspace view could not be retained; it will refresh on the next interaction.");
        }
        catch (Exception ex)
        {
            postCommitCaptureIntent?.Dispose();
            TryPublishDisplayTransition(displayGeneration, State with
            {
                IsBusy = false,
                Error = ex.Message
            }, originalState);
        }
    }

    public Task SaveAsync(CancellationToken ct)
        => SaveCoreAsync(State, ct);

    private async Task SaveCoreAsync(CharacterOverviewState originalState, CancellationToken ct,
        Action<CommandResult<WorkspaceSaveReceipt>?>? observeCanonical = null)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        OwnerContextStamp? originalOwner = originalState.DisplayOwnerContext;
        long displayGeneration = CaptureDisplayGeneration();
        CharacterWorkspaceId? currentWorkspace = originalState.WorkspaceId;
        if (currentWorkspace is null)
        {
            Publish(State with
            {
                Error = "No dossier loaded."
            });
            return;
        }

        if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: false);
            return;
        }

        Publish(State with
        {
            IsBusy = true,
            Error = null,
            PendingDownload = null,
            PendingExport = null,
            PendingPrint = null
        });

        IWorkspaceRecoveryCaptureIntent? postCommitCaptureIntent = null;
        try
        {
            long expectedContentRevision = originalState.ContentRevision;
            if (expectedContentRevision <= 0)
            {
                Publish(State with { IsBusy = false, Error = "Dossier revision is unavailable. Reload before saving." });
                return;
            }

            if (HasAuthoritativeRecoveryLoader)
            {
                RecoveryPayloads(originalOwner).TryBeginCaptureIntent(
                    currentWorkspace.Value,
                    expectedContentRevision,
                    out postCommitCaptureIntent);
            }

            WorkspaceOperationExecution<WorkspaceSaveResult> execution = await _workspaceOperationCoordinator
                .RunCurrentAsync(
                    currentWorkspace.Value,
                    async token =>
                    {
                        WorkspaceSaveResult persisted = originalOwner is { } original
                        ? await _workspacePersistenceService.SaveAsync(
                            _client, original, currentWorkspace.Value, expectedContentRevision, token)
                        : await _workspacePersistenceService.SaveAsync(
                        _client,
                        currentWorkspace.Value,
                        expectedContentRevision,
                        token);
                        observeCanonical?.Invoke(persisted.CanonicalResult);
                        return persisted;
                    },
                    ct)
                .ConfigureAwait(false);
            if (!IsOriginalPersistenceOwnerCurrent(originalOwner))
            {
                postCommitCaptureIntent?.Dispose();
                AbandonOriginalPersistenceView(displayGeneration, originalState,
                    execution.HasValue && execution.Value.Success);
                return;
            }
            if (!execution.CanPublish || !IsDisplayGenerationCurrent(displayGeneration))
            {
                if (execution.HasValue
                    && execution.Value is { Success: true } staleResult
                    && HasAuthoritativeRecoveryLoader)
                {
                    long staleContentRevision = staleResult.Receipt?.ContentRevision > 0
                        ? staleResult.Receipt.ContentRevision
                        : expectedContentRevision;
                    using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
                    bool staleRecoveryCaptured = await TryCaptureRecoveryPayloadAsync(
                        currentWorkspace.Value,
                        staleContentRevision,
                        postCommitBudget.Token,
                        postCommitCaptureIntent, originalOwner: originalOwner).ConfigureAwait(false);
                    if (!staleRecoveryCaptured)
                    {
                        GateStalePostCommitRecovery(
                            originalOwner,
                            currentWorkspace.Value,
                            staleContentRevision,
                            "stale postcommit save recovery",
                            "The save committed after its view was superseded, but exact recovery validation failed. Review this runner before closing it.");
                    }
                    postCommitCaptureIntent = null;
                }

                postCommitCaptureIntent?.Dispose();
                postCommitCaptureIntent = null;
                return;
            }

            WorkspaceSaveResult result = execution.Value;
            if (!result.Success)
            {
                postCommitCaptureIntent?.Dispose();
                postCommitCaptureIntent = null;
                WorkspaceSessionState failedSession = result.Outcome == WorkspaceOperationOutcome.Conflict
                    ? SetOriginalSessionConflict(
                        originalOwner,
                        currentWorkspace.Value,
                        new WorkspaceConflictState(
                            "save",
                            expectedContentRevision,
                            result.Receipt?.ContentRevision > 0 ? result.Receipt.ContentRevision : null,
                            result.Error ?? "The dossier changed before it could be saved."))
                    : _workspaceSessionPresenter.State;
                if (result.Outcome == WorkspaceOperationOutcome.Conflict)
                {
                    RecoveryPayloads(originalOwner).SetProtected(
                        currentWorkspace.Value,
                        expectedContentRevision,
                        protectedFromEviction: true);
                }
                Publish(State with
                {
                    IsBusy = false,
                    Error = result.Error,
                    Notice = result.Outcome == WorkspaceOperationOutcome.Conflict
                        ? "Save stopped because a newer dossier revision won. Reload or resolve the conflict; no overwrite was attempted."
                        : State.Notice,
                    Session = failedSession,
                    OpenWorkspaces = failedSession.OpenWorkspaces
                });
                return;
            }

            long contentRevision = result.Receipt?.ContentRevision > 0
                ? result.Receipt.ContentRevision
                : expectedContentRevision;
            long savedRevision = result.Receipt?.SavedRevision > 0
                ? result.Receipt.SavedRevision
                : contentRevision;
            bool recoveryCaptured = !HasAuthoritativeRecoveryLoader;
            if (!recoveryCaptured)
            {
                using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
                recoveryCaptured = await TryCaptureRecoveryPayloadAsync(
                    currentWorkspace.Value,
                    contentRevision,
                    postCommitBudget.Token,
                    postCommitCaptureIntent, originalOwner: originalOwner).ConfigureAwait(false);
                postCommitCaptureIntent = null;
            }
            if (!IsOriginalPersistenceOwnerCurrent(originalOwner) || !IsDisplayGenerationCurrent(displayGeneration))
            {
                AbandonOriginalPersistenceView(displayGeneration, originalState, committed: true);
                return;
            }
            WorkspaceSessionState session = SetOriginalSessionRevisions(
                originalOwner,
                currentWorkspace.Value,
                contentRevision,
                savedRevision);
            string notice;
            if (recoveryCaptured)
            {
                RecoveryPayloads(originalOwner).SetProtected(
                    currentWorkspace.Value,
                    contentRevision,
                    protectedFromEviction: false);
                notice = "Dossier saved.";
            }
            else
            {
                session = SetOriginalSessionConflict(
                    originalOwner,
                    currentWorkspace.Value,
                    new WorkspaceConflictState(
                        "postcommit save recovery",
                        contentRevision,
                        contentRevision,
                        "The save committed, but exact postcommit recovery could not be secured within its bounded verification window."));
                RecoveryPayloads(originalOwner).SetProtected(
                    currentWorkspace.Value,
                    contentRevision,
                    protectedFromEviction: true);
                notice = "Save committed, but exact postcommit recovery is review-gated. Keep this runner open.";
            }
            PublishPostCommitState(State with
            {
                IsBusy = false,
                Error = null,
                Session = session,
                OpenWorkspaces = session.OpenWorkspaces,
                WorkspaceId = currentWorkspace,
                Notice = notice,
                PendingDownload = null,
                PendingExport = null,
                PendingPrint = null
            }, displayGeneration);
            TryCapturePostCommitWorkspaceView(
                "Save committed, but the local workspace view could not be retained; it will refresh on the next interaction.");
        }
        catch (Exception ex)
        {
            postCommitCaptureIntent?.Dispose();
            TryPublishDisplayTransition(displayGeneration, State with
            {
                IsBusy = false,
                Error = ex.Message
            }, originalState);
        }
    }

    public Task<CommandResult<WorkspaceSaveReceipt>> SaveAsync(OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision, CancellationToken ct)
        => RunOriginalPersistenceGestureAsync<WorkspaceSaveReceipt>(originalOwner, workspaceId,
            expectedContentRevision, (state, observe) => SaveCoreAsync(state, ct, observe));

    public Task<CommandResult<WorkspaceMetadataResult>> UpdateMetadataAsync(OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision, UpdateWorkspaceMetadata command, CancellationToken ct)
        => RunOriginalPersistenceGestureAsync<WorkspaceMetadataResult>(originalOwner, workspaceId,
            expectedContentRevision, (state, observe) => UpdateMetadataCoreAsync(state, command, ct, observe));

    private async Task<CommandResult<T>> RunOriginalPersistenceGestureAsync<T>(OwnerContextStamp originalOwner,
        CharacterWorkspaceId workspaceId, long expectedContentRevision,
        Func<CharacterOverviewState, Action<CommandResult<T>?>, Task> operation) where T : class
    {
        CharacterOverviewState originalState = State;
        if (!originalOwner.IsValid || originalState.DisplayOwnerContext != originalOwner
            || originalState.WorkspaceId != workspaceId || expectedContentRevision <= 0
            || originalState.ContentRevision != expectedContentRevision
            || !IsOriginalPersistenceOwnerCurrent(originalOwner))
            return new(false, null, "The original account or runner changed. Reopen before saving.", WorkspaceOperationOutcome.Conflict);

        CommandResult<T>? observed = null;
        try { await operation(originalState, result => observed = result).ConfigureAwait(false); }
        catch (Exception error) when (observed is not null && error is not OutOfMemoryException)
        {
            // A joined canonical result survives optional view/recovery follow-up failures.
        }
        return observed ?? new(false, null,
            "No canonical persistence result is available. Reload to review the runner.", WorkspaceOperationOutcome.Unavailable);
    }

    private bool IsOriginalPersistenceOwnerCurrent(OwnerContextStamp? originalOwner)
    {
        if (_client is not IOwnerBoundWorkspaceMutationClient bound)
            return originalOwner is null;
        try
        {
            return originalOwner is { IsValid: true } original
                && State.DisplayOwnerContext == original
                && bound.CaptureOwnerContext() == original;
        }
        catch (Exception error) when (error is InvalidOperationException
            or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void AbandonOriginalPersistenceView(long generation, CharacterOverviewState originalState, bool committed)
        => TryPublishDisplayTransition(generation, CharacterOverviewState.Empty with
        {
            Preferences = originalState.Preferences,
            Commands = originalState.Commands,
            NavigationTabs = originalState.NavigationTabs,
            Notice = committed
                ? "The change was committed for the original account. Reopen that account to review it."
                : "The account or runner view changed. Reload before saving or editing."
        }, originalState);

    public async Task DownloadAsync(CancellationToken ct)
    {
        CancellationToken outputCancellation = ct;
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        long displayGeneration = BeginDisplayTransition();
        if (!IsOriginalPersistenceOwnerCurrent(originalState.DisplayOwnerContext))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: false);
            return;
        }
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        if (currentWorkspace is null)
        {
            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                Error = "No dossier loaded."
            });
            return;
        }

        PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
        {
            IsBusy = true,
            Error = null,
            PendingDownload = null,
            PendingExport = null,
            PendingPrint = null
        });

        try
        {
            WorkspaceDownloadResult result = originalState.DisplayOwnerContext is { } original
                ? await _workspacePersistenceService.DownloadAsync(_client, original, currentWorkspace.Value, originalState.ContentRevision, ct)
                : await _workspacePersistenceService.DownloadAsync(_client, currentWorkspace.Value, ct);
            if (!result.Success || result.Receipt is null)
            {
                PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
                {
                    IsBusy = false,
                    Error = result.Error,
                    PendingDownload = null,
                    PendingExport = null,
                    PendingPrint = null
                });
                return;
            }

            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                IsBusy = false,
                Error = null,
                Notice = $"Download prepared: {result.Receipt.FileName} ({result.Receipt.DocumentLength} bytes).",
                PendingDownload = result.Receipt,
                PendingDownloadVersion = State.PendingDownloadVersion + 1,
                PendingExport = null,
                PendingPrint = null
            });
        }
        catch (Exception ex)
        {
            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                IsBusy = false,
                Error = ex.Message,
                PendingDownload = null,
                PendingExport = null,
                PendingPrint = null
            });
        }
    }

    public async Task ExportAsync(CancellationToken ct)
    {
        CancellationToken outputCancellation = ct;
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        long displayGeneration = BeginDisplayTransition();
        if (!IsOriginalPersistenceOwnerCurrent(originalState.DisplayOwnerContext))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: false);
            return;
        }
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        if (currentWorkspace is null)
        {
            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                Error = "No dossier loaded."
            });
            return;
        }

        PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
        {
            IsBusy = true,
            Error = null,
            PendingDownload = null,
            PendingExport = null,
            PendingPrint = null
        });

        try
        {
            WorkspaceExportResult result = originalState.DisplayOwnerContext is { } original
                ? await _workspacePersistenceService.ExportAsync(_client, original, currentWorkspace.Value, originalState.ContentRevision, ct)
                : await _workspacePersistenceService.ExportAsync(_client, currentWorkspace.Value, ct);
            if (!result.Success || result.Receipt is null)
            {
                PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
                {
                    ActiveDialog = null,
                    IsBusy = false,
                    Error = result.Error,
                    PendingDownload = null,
                    PendingExport = null,
                    PendingPrint = null
                });
                return;
            }

            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                ActiveDialog = null,
                IsBusy = false,
                Error = null,
                LatestPortabilityActivity = result.Receipt.Portability is null
                    ? null
                    : new WorkspacePortabilityActivity("Last portable export", result.Receipt.Portability),
                Notice = BuildExportNotice(result.Receipt),
                PendingDownload = null,
                PendingExport = result.Receipt,
                PendingExportVersion = State.PendingExportVersion + 1,
                PendingPrint = null
            });
        }
        catch (Exception ex)
        {
            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                IsBusy = false,
                Error = ex.Message,
                PendingDownload = null,
                PendingExport = null,
                PendingPrint = null
            });
        }
    }

    private static string BuildExportNotice(WorkspaceExportReceipt receipt)
    {
        if (receipt.Portability is { } portability)
        {
            return $"Portable export ready: {receipt.FileName} ({receipt.DocumentLength} bytes). {portability.ReceiptSummary}";
        }

        return $"Export prepared: {receipt.FileName} ({receipt.DocumentLength} bytes).";
    }

    public async Task PrintAsync(CancellationToken ct)
    {
        CancellationToken outputCancellation = ct;
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CharacterOverviewState originalState = State;
        long displayGeneration = BeginDisplayTransition();
        if (!IsOriginalPersistenceOwnerCurrent(originalState.DisplayOwnerContext))
        {
            AbandonOriginalPersistenceView(displayGeneration, originalState, committed: false);
            return;
        }
        CharacterWorkspaceId? currentWorkspace = ResolveCurrentWorkspaceId();
        if (currentWorkspace is null)
        {
            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                Error = "No dossier loaded."
            });
            return;
        }

        PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
        {
            IsBusy = true,
            Error = null,
            PendingDownload = null,
            PendingExport = null,
            PendingPrint = null
        });

        try
        {
            WorkspacePrintResult result = originalState.DisplayOwnerContext is { } original
                ? await _workspacePersistenceService.PrintAsync(_client, original, currentWorkspace.Value, originalState.ContentRevision, ct)
                : await _workspacePersistenceService.PrintAsync(_client, currentWorkspace.Value, ct);
            if (!result.Success || result.Receipt is null)
            {
                PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
                {
                    ActiveDialog = null,
                    IsBusy = false,
                    Error = result.Error,
                    PendingDownload = null,
                    PendingExport = null,
                    PendingPrint = null
                });
                return;
            }

            // WIN-008 gen2 input mapping: Core's print receipt HTML carries only
            // section counts. Fetch the authoritative attribute/skill/quality
            // sections through the same client and append real value rows to
            // the print HTML so the PDF composer renders actual values. The
            // enrichment never masks a print failure: if any section fetch or
            // parse fails the original count-only receipt is delivered
            // unchanged (recorded in the notice).
            WorkspacePrintReceipt receipt = result.Receipt;
            string valueNotice = string.Empty;
            try
            {
                WorkspacePrintReceipt? enriched = await EnrichPrintReceiptWithValuesAsync(
                    currentWorkspace.Value, receipt, ct);
                if (enriched is not null)
                {
                    receipt = enriched;
                    valueNotice = " (with attribute, skill and quality values)";
                }
                else
                {
                    valueNotice = " (values unavailable: count-only print body)";
                }
            }
            catch (Exception enrichmentError) when (enrichmentError is InvalidOperationException
                or System.Text.Json.JsonException or NotSupportedException)
            {
                valueNotice = " (values unavailable: count-only print body)";
            }

            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                ActiveDialog = null,
                IsBusy = false,
                Error = null,
                Notice = $"Print preview prepared: {receipt.Title}.{valueNotice}",
                PendingDownload = null,
                PendingExport = null,
                PendingPrint = receipt,
                PendingPrintVersion = State.PendingPrintVersion + 1
            });
        }
        catch (Exception ex)
        {
            PublishOutputTransition(displayGeneration, originalState, outputCancellation, State with
            {
                IsBusy = false,
                Error = ex.Message,
                PendingDownload = null,
                PendingExport = null,
                PendingPrint = null
            });
        }
    }

    /// <summary>
    /// WIN-008 gen2 input mapping: Core's print receipt HTML carries only section
    /// counts. Fetch the authoritative attribute/skill/quality sections through the
    /// same client and append real value cards to the print HTML so the PDF composer
    /// renders actual values. Returns null (and never throws for data-shape issues)
    /// when no value card could be produced, in which case the original receipt is
    /// delivered unchanged. The receipt identity (Id, Title, RulesetId, ReceiptId)
    /// is preserved; only the HTML payload and its length are updated.
    /// </summary>
    private async Task<WorkspacePrintReceipt?> EnrichPrintReceiptWithValuesAsync(
        CharacterWorkspaceId workspaceId, WorkspacePrintReceipt receipt, CancellationToken ct)
    {
        byte[] htmlBytes = Convert.FromBase64String(receipt.ContentBase64);
        string html = Encoding.UTF8.GetString(htmlBytes);
        int bodyClose = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (bodyClose < 0)
        {
            return null;
        }

        Task<JsonNode> attributesTask = _client.GetSectionAsync(workspaceId, "attributes", ct);
        Task<JsonNode> skillsTask = _client.GetSectionAsync(workspaceId, "skills", ct);
        Task<JsonNode> qualitiesTask = _client.GetSectionAsync(workspaceId, "qualities", ct);
        await Task.WhenAll(attributesTask, skillsTask, qualitiesTask).ConfigureAwait(false);

        // T118 (gen47 ask item 5): ONE source-context owner for the whole enrichment.
        // Core's base HTML carries <th scope="row"> headings printed from the same suid
        // that fills unnamed skills' name fields, so the heading rewrite and the value
        // cards must resolve labels through the SAME edition+source authority.
        JsonArray? skillsSection = skillsTask.Result["skills"] as JsonArray;
        ICharacterSourceDataContext? sourceData = await TryCreatePrintSkillSourceContextAsync(
            skillsSection, workspaceId, ct).ConfigureAwait(false);

        StringBuilder cards = new();
        AppendAttributeValueCards(cards, attributesTask.Result);
        if (skillsSection is not null && skillsSection.Count > 0)
        {
            AppendSkillValueCards(cards, skillsSection, sourceData);
        }

        AppendQualityValueCards(cards, qualitiesTask.Result);

        string rewrittenHtml = RewriteGuidRowHeadings(html, skillsSection, sourceData);
        bool headingsRewritten = !string.Equals(rewrittenHtml, html, StringComparison.Ordinal);
        if (cards.Length == 0 && !headingsRewritten)
        {
            return null;
        }

        // The rewrite may change heading text lengths: recompute the body close on the
        // rewritten payload instead of reusing the original html's index.
        int enrichedBodyClose = rewrittenHtml.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
        if (enrichedBodyClose < 0)
        {
            return null;
        }

        string enrichedHtml = string.Concat(rewrittenHtml[..enrichedBodyClose], cards.ToString(), rewrittenHtml[enrichedBodyClose..]);
        byte[] enrichedBytes = Encoding.UTF8.GetBytes(enrichedHtml);
        return receipt with
        {
            ContentBase64 = Convert.ToBase64String(enrichedBytes),
            DocumentLength = enrichedBytes.Length
        };
    }

    private static string EncodeHtml(string value)
        => System.Net.WebUtility.HtmlEncode(value ?? string.Empty);

    private static void AppendAttributeValueCards(StringBuilder cards, JsonNode? section)
    {
        if (section?["attributes"] is not JsonArray attributes || attributes.Count == 0)
        {
            return;
        }

        cards.Append("<div class=\"card\"><h2>Attributes</h2><dl class=\"grid\">");
        foreach (JsonNode? item in attributes)
        {
            string name = (string?)item?["name"] ?? string.Empty;
            if (name.Length == 0)
            {
                continue;
            }

            int baseValue = item?["baseValue"]?.GetValue<int>() ?? 0;
            int karmaValue = item?["karmaValue"]?.GetValue<int>() ?? 0;
            int totalValue = item?["totalValue"]?.GetValue<int>() ?? 0;
            string detail = karmaValue > 0
                ? $"base {baseValue} + karma {karmaValue} = total {totalValue}"
                : $"base {baseValue}, total {totalValue}";
            cards.Append($"<dt>{EncodeHtml(name)}</dt><dd>{EncodeHtml(detail)}</dd>");
        }

        cards.Append("</dl></div>");
    }

    /// <summary>
    /// WIN-008 gen4 (T729): the sections API fills a skill's name with its source id
    /// (suid) when the saved skill has no name element, so the enrichment previously
    /// printed GUID-shaped ids as if they were display names. Active-skill labels are
    /// now resolved through the character's exact source-data context (the same
    /// authority career editors use): the saved name wins when it is a real label,
    /// a genuine custom name wins next, then the catalog display name, and only a
    /// skill that cannot be resolved at all receives an explicit "unresolved skill"
    /// disclosure instead of an id pretending to be a name.
    /// </summary>

    /// <summary>
    /// T118 (gen47 ask item 5): Core's sheet formatter prints the skill source id
    /// (suid) as the row heading for any skill whose saved name is empty, so the
    /// portable PDF shows GUID-shaped strings. Rewrite only those GUID-shaped
    /// <c>th scope="row"</c> headings through the character's exact source-data
    /// context (the same authority the value cards use). A resolved label replaces
    /// the GUID; an unresolvable suid keeps its original value verbatim so the
    /// source identity is preserved in the printed document.
    /// </summary>
    private static string RewriteGuidRowHeadings(string html, JsonArray? skills, ICharacterSourceDataContext? sourceData)
    {
        if (skills is null || skills.Count == 0)
        {
            return html;
        }

        // suid -> display label, only for skills whose saved name is not displayable.
        Dictionary<string, string> replacements = new(StringComparer.Ordinal);
        foreach (JsonNode? node in skills)
        {
            if (node is not JsonObject skill)
            {
                continue;
            }

            string savedName = (string?)skill["name"] ?? string.Empty;
            string customName = (string?)skill["customName"] ?? string.Empty;
            string suid = (string?)skill["suid"] ?? string.Empty;
            if (string.IsNullOrWhiteSpace(suid) || !IsGuidShaped(suid))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(savedName) && IsDisplayableSkillLabel(savedName))
            {
                // Real display name already saved: the heading prints it as-is.
                continue;
            }

            string label = ResolvePrintSkillLabel(savedName, customName, suid, sourceData);
            if (string.Equals(label, suid, StringComparison.Ordinal))
            {
                // Nothing better than the identity to print: preserve it verbatim.
                continue;
            }

            replacements[suid] = label;
        }

        if (replacements.Count == 0)
        {
            return html;
        }

        string result = html;
        foreach ((string suid, string label) in replacements)
        {
            // Core emits exactly: <tr><th scope="row" class="text">NAME</th>
            string needle = "<th scope=\"row\" class=\"text\">" + suid + "</th>";
            string replace = "<th scope=\"row\" class=\"text\">" + EncodeHtml(label) + "</th>";
            result = result.Replace(needle, replace, StringComparison.Ordinal);
        }

        return result;
    }

    private static bool IsGuidShaped(string value)
    {
        return Guid.TryParseExact(value, "D", out _);
    }


    private async Task<ICharacterSourceDataContext?> TryCreatePrintSkillSourceContextAsync(
        JsonArray? skills, CharacterWorkspaceId workspaceId, CancellationToken ct)
    {
        if (skills is null)
        {
            return null;
        }

        bool needsCatalogResolution = false;
        foreach (JsonNode? item in skills)
        {
            if (item is null || (item["isKnowledge"]?.GetValue<bool>() ?? false))
            {
                continue;
            }

            string savedName = (string?)item["name"] ?? string.Empty;
            string customName = (string?)item["customName"] ?? string.Empty;
            if (!IsDisplayableSkillLabel(savedName) && !IsDisplayableSkillLabel(customName))
            {
                needsCatalogResolution = true;
                break;
            }
        }

        if (!needsCatalogResolution || _characterSourceDataResolver is null)
        {
            return null;
        }

        // The context is built from the exact saved dossier bytes. Any failure here
        // degrades to unresolved-label disclosure; it must never fail the enrichment.
        try
        {
            CommandResult<WorkspaceDocumentSnapshot> read = await _client.GetWorkspaceAsync(workspaceId, ct)
                .ConfigureAwait(false);
            if (!read.Success || read.Value is null
                || read.Value.Document.Format != WorkspaceDocumentFormat.NativeXml)
            {
                return null;
            }

            return _characterSourceDataResolver.TryCreateContext(read.Value.Document.Content);
        }
        catch (Exception contextError) when (contextError is InvalidOperationException
            or System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>A label is displayable only when it is non-blank and not a GUID-shaped id.</summary>
    private static bool IsDisplayableSkillLabel(string value)
        => !string.IsNullOrWhiteSpace(value)
            && !(Guid.TryParseExact(value, "D", out Guid parsed) && parsed != Guid.Empty);

    private static string ResolvePrintSkillLabel(
        string savedName, string customName, string suid, ICharacterSourceDataContext? sourceData)
    {
        if (IsDisplayableSkillLabel(savedName))
        {
            return savedName;
        }

        if (IsDisplayableSkillLabel(customName))
        {
            return customName;
        }

        if (sourceData is not null
            && Guid.TryParseExact(suid, "D", out Guid sourceId) && sourceId != Guid.Empty
            && sourceData.TryResolveActiveSkillSource(suid, out CharacterActiveSkillSource source)
            && !string.IsNullOrWhiteSpace(source.Name))
        {
            return source.Name;
        }

        return suid.Length >= 8 ? $"unresolved skill ({suid[..8]})" : "unresolved skill";
    }

    private static void AppendSkillValueCards(StringBuilder cards, JsonArray skills, ICharacterSourceDataContext? sourceData)
    {
        cards.Append("<div class=\"card\"><h2>Skills</h2><dl class=\"grid\">");
        int knowledgeCount = 0;
        foreach (JsonNode? item in skills)
        {
            bool isKnowledge = item?["isKnowledge"]?.GetValue<bool>() ?? false;
            if (isKnowledge)
            {
                knowledgeCount++;
                continue;
            }

            string savedName = (string?)item?["name"] ?? string.Empty;
            string customName = (string?)item?["customName"] ?? string.Empty;
            string suid = (string?)item?["suid"] ?? string.Empty;
            string name = ResolvePrintSkillLabel(savedName, customName, suid, sourceData);

            int baseValue = item?["baseValue"]?.GetValue<int>() ?? 0;
            int karmaValue = item?["karmaValue"]?.GetValue<int>() ?? 0;
            string detail = $"rating {baseValue + karmaValue} (base {baseValue}, karma {karmaValue})";
            if (item?["specializations"] is JsonArray specializations && specializations.Count > 0)
            {
                List<string> names = [];
                foreach (JsonNode? specialization in specializations)
                {
                    string? text = (string?)specialization;
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        names.Add(text);
                    }
                }

                if (names.Count > 0)
                {
                    detail += "; specializations: " + string.Join(", ", names);
                }
            }

            cards.Append($"<dt>{EncodeHtml(name)}</dt><dd>{EncodeHtml(detail)}</dd>");
        }

        if (knowledgeCount > 0)
        {
            cards.Append($"<dt>Knowledge skills</dt><dd>{knowledgeCount} (counted, not listed)</dd>");
        }

        cards.Append("</dl></div>");
    }

    private static void AppendQualityValueCards(StringBuilder cards, JsonNode? section)
    {
        if (section?["qualities"] is not JsonArray qualities || qualities.Count == 0)
        {
            return;
        }

        cards.Append("<div class=\"card\"><h2>Qualities</h2><dl class=\"grid\">");
        foreach (JsonNode? item in qualities)
        {
            string name = (string?)item?["name"] ?? string.Empty;
            if (name.Length == 0)
            {
                continue;
            }

            string source = (string?)item?["source"] ?? string.Empty;
            int bp = item?["bp"]?.GetValue<int>() ?? 0;
            string detail = string.Concat(
                source.Length > 0 ? source : "unspecified source",
                $" ({bp.ToString(System.Globalization.CultureInfo.InvariantCulture)} BP)");
            cards.Append($"<dt>{EncodeHtml(name)}</dt><dd>{EncodeHtml(detail)}</dd>");
        }

        cards.Append("</dl></div>");
    }

    private bool PublishOutputTransition(long generation, CharacterOverviewState original, CancellationToken outputCancellation, CharacterOverviewState next)
    {
        if (!IsDisplayGenerationCurrent(generation)) return false;
        if (!IsOriginalPersistenceOwnerCurrent(original.DisplayOwnerContext))
        {
            AbandonOriginalPersistenceView(generation, original, committed: false);
            return false;
        }
        object? receipt = (object?)next.PendingDownload ?? (object?)next.PendingExport ?? next.PendingPrint;
        CharacterWorkspaceId? id = original.WorkspaceId ?? original.Session.ActiveWorkspaceId;
        CharacterWorkspaceId? receiptId = receipt switch
        {
            WorkspaceDownloadReceipt download => download.Id,
            WorkspaceExportReceipt export => export.Id,
            WorkspacePrintReceipt print => print.Id,
            _ => null
        };
        if (receipt is not null && (id is null || receiptId != id))
            next = next with
            {
                IsBusy = false, Error = "The prepared output does not match the original runner.",
                PendingDownload = null, PendingExport = null, PendingPrint = null, PendingOutputBinding = null
            };
        else next = next with
        {
            PendingOutputBinding = receipt is null || id is null ? null
                : new WorkspaceOutputBinding(original.DisplayOwnerContext, id.Value, original.ContentRevision, receipt, outputCancellation)
        };
        return TryPublishDisplayTransition(generation, next, original);
    }
}
