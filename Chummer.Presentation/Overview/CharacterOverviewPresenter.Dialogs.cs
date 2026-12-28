using Chummer.Contracts.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Rulesets;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public Task HandleUiControlAsync(string controlId, CancellationToken ct)
    {
        Interlocked.Increment(ref _dialogOpeningGeneration);
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(controlId))
        {
            Publish(State with { Error = "UI control id is required." });
            return Task.CompletedTask;
        }

        if (string.Equals(controlId, "gear_add", StringComparison.Ordinal)
            && IsGearCatalogSourceWired())
        {
            // Gen39 item 2: the FIRST publish on a career path is already the
            // pending empty picker - the legacy default catalog never appears,
            // not even briefly. The parity-pin literal below still covers every
            // other open path verbatim (service-absent quick-add posture).
            DesktopDialogState factoryDialog = _dialogFactory.CreateUiControlDialog(controlId, State.Preferences);
            DesktopDialogState pending = DesktopDialogFactory.PrepareGearCatalogPending(factoryDialog);
            Publish(State with
            {
                Error = null,
                ActiveDialog = pending
            });
            BeginGearCatalogLoadAsync(State.ActiveDialog);
            return Task.CompletedTask;
        }

        Publish(State with
        {
            Error = null,
            ActiveDialog = _dialogFactory.CreateUiControlDialog(controlId, State.Preferences)
        });

        if (string.Equals(controlId, "gear_add", StringComparison.Ordinal))
        {
            BeginGearCatalogLoadAsync(State.ActiveDialog);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Gen39 item 2: the career-path discriminator. The owner-bound purchase
    /// service plus the workspace store plus an open workspace mean the
    /// resolver-priced picker must never offer the legacy sample catalog.
    /// </summary>
    private bool IsGearCatalogSourceWired()
    {
        return _gearCatalogSource is not null && _workspaceStore is not null && State.WorkspaceId is not null;
    }

    /// <summary>
    /// Gen39 item 2: async owner-bound gear catalog load for the gear_add dialog.
    /// The first published dialog is the pending empty picker (status field, no
    /// legacy rows, no add actions); rows load off the UI thread through the
    /// governed Core input, and results publish only if the same dialog on the
    /// same workspace at the same content revision is still displayed (CAS via
    /// TryPublishDisplayTransition with a publish-time generation capture), so
    /// stale or switched-workspace results are rejected. Unrelated section
    /// loads bump the display generation while a load is in flight; the
    /// publish-time capture keeps the catalog attach alive through those
    /// bumps (the dialog-identity and revision checks carry staleness).
    /// </summary>
    private void BeginGearCatalogLoadAsync(DesktopDialogState? dialog)
    {
        if (dialog is null
            || !(string.Equals(dialog.Id, "gear_add", StringComparison.Ordinal)
                 || string.Equals(dialog.Id, "dialog.ui.gear_add", StringComparison.Ordinal)))
        {
            return;
        }
        string? catalogStatus = DesktopDialogFieldValueParser.GetValue(dialog, DesktopDialogFactory.GearCatalogStatusFieldId);
        if (catalogStatus is not null
            && !(string.Equals(catalogStatus, DesktopDialogFactory.GearCatalogStatusLoading, StringComparison.Ordinal)
                 || catalogStatus.StartsWith("loading:", StringComparison.Ordinal)))
        {
            return; // rows already attached / load already completed
        }
        Chummer.Application.Characters.ICharacterCareerGearPurchaseService? purchaseService = _gearCatalogSource;
        if (purchaseService is null) return; // no owner-bound source wired: legacy posture
        Chummer.Application.Workspaces.IWorkspaceStore? store = _workspaceStore;
        if (store is null) return;
        CharacterWorkspaceId? wsIdMaybe = State.WorkspaceId;
        if (wsIdMaybe is null) return;
        CharacterWorkspaceId wsId = wsIdMaybe.Value;
        CharacterOverviewState original = State;

        // The call site published the pending empty picker before this call;
        // rows load against that pending dialog instance (CAS-checked on
        // publish, so a replaced dialog is rejected as stale).
        DesktopDialogState? pendingDialog = State.ActiveDialog;

        PresenterOperationLease? operation = null;
        try
        {
            operation = EnterPresenterOperation(CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        _ = Task.Run(async () =>
        {
            // Stage breadcrumbs publish into the picker's status field so a
            // hung or silently-dead load is OBSERVABLE from the automation
            // snapshot (each stage is an identity-CAS publish with a fresh
            // generation capture; a superseded dialog just skips the stage).
            void PublishStage(string stageText)
            {
                CharacterOverviewState nowState = State;
                DesktopDialogState? nowActive = nowState.ActiveDialog;
                if (nowActive is null
                    || !string.Equals(nowActive.Id, pendingDialog.Id, StringComparison.Ordinal)) return;
                var fields = nowActive.Fields.ToArray();
                int statusIdx = -1;
                for (int i = 0; i < fields.Length; i++)
                {
                    if (string.Equals(fields[i].Id, DesktopDialogFactory.GearCatalogStatusFieldId, StringComparison.Ordinal))
                    {
                        statusIdx = i;
                        break;
                    }
                }
                if (statusIdx < 0) return;
                string currentStatus = fields[statusIdx].Value ?? string.Empty;
                if (!currentStatus.StartsWith("loading", StringComparison.Ordinal)
                    && !string.Equals(currentStatus, DesktopDialogFactory.GearCatalogStatusLoading,
                        StringComparison.Ordinal))
                {
                    return; // terminal status (ready/unavailable) is never overwritten
                }
                fields[statusIdx] = fields[statusIdx] with { Value = stageText };
                var staged = nowActive with { Fields = fields };
                TryPublishDisplayTransition(CaptureDisplayGeneration(), nowState with { ActiveDialog = staged }, null);
            }

            try
            {
                PublishStage("loading:entered");
                string? error = null;
                DesktopDialogFactory.GearCatalogPayloadRow[]? rows = null;
                try
                {
                    var storeRead = store.Get(wsId);
                    PublishStage("loading:store-read-done");
                    if (!storeRead.Success || storeRead.Value is null)
                    {
                        error = "Gear catalog attach: workspace read failed: " + storeRead.Error;
                    }
                    else
                    {
                        var owner = Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
                        var query = new CharacterCareerGearPurchaseCatalogQuery(wsId, storeRead.Value.ContentRevision);
                        PublishStage("loading:query-start");
                        CharacterCareerGearPurchaseCatalogResult result = purchaseService.QueryCatalog(owner, query);
                        PublishStage("loading:query-outcome=" + result.Outcome);
                        if (result.Outcome != CharacterCareerGearPurchaseOutcome.Available || result.Catalog is null)
                        {
                            error = "Gear catalog attach: catalog unavailable: " + result.Outcome;
                        }
                        else
                        {
                            var payloadRows = new List<DesktopDialogFactory.GearCatalogPayloadRow>();
                            int previewedRows = 0;
                            int totalRows = result.Catalog.Rows.Count;
                            foreach (CharacterCareerGearPurchaseCatalogRow row in result.Catalog.Rows)
                            {
                                previewedRows++;
                                if (previewedRows % 25 == 0)
                                {
                                    PublishStage("loading:previews " + previewedRows.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                        + "/" + totalRows.ToString(System.Globalization.CultureInfo.InvariantCulture));
                                }
                                var request = new CharacterCareerGearPurchaseRequest(
                                    wsId,
                                    Guid.NewGuid(),
                                    row.SourceId,
                                    row.Ratings?.Minimum ?? 0,
                                    1m,
                                    // IsValidRequest requires Kind == Unspecified.
                                    new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Unspecified));
                                CharacterCareerGearPurchasePreviewResult preview = purchaseService.Preview(owner, request);
                                if (preview.Outcome != CharacterCareerGearPurchaseOutcome.Available || preview.Preview is null)
                                    continue;
                                var quote = preview.Preview.Quote;
                                string availability = quote.Availability.ToString(System.Globalization.CultureInfo.InvariantCulture) + quote.Legality;
                                payloadRows.Add(new DesktopDialogFactory.GearCatalogPayloadRow(
                                    quote.Source.Name,
                                    "General",
                                    "General",
                                    quote.Source.SourceBook,
                                    quote.Source.SourceBook,
                                    availability,
                                    quote.UnitCost,
                                    true,
                                    row.SourceId));
                            }
                            PublishStage("loading:previews-done rows=" + payloadRows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            rows = payloadRows.ToArray();
                        }
                    }
                }
                catch (Exception ex)
                {
                    error = "Gear catalog attach failed: " + ex.Message;
                    PublishStage("loading:attach-fault=" + ex.GetType().Name);
                }

                // Publish directly from the worker thread (the roster watcher
                // precedent): the CAS transition rejects stale results - dialog
                // replaced, workspace switched, revision moved, presenter disposed.
                CharacterOverviewState current = State;
                DesktopDialogState? active = current.ActiveDialog;
                if (active is null
                    || !string.Equals(active.Id, pendingDialog.Id, StringComparison.Ordinal)
                    || current.WorkspaceId is null
                    || current.WorkspaceId.Value != wsId
                    || current.ContentRevision != original.ContentRevision)
                {
                    return; // stale: dialog changed / workspace switched / revision moved
                }
                if (rows is not null && rows.Length > 0)
                {
                    string payload = DesktopDialogFactory.EncodeGearCatalogPayload(rows);
                    var payloadField = new DesktopDialogField(
                        DesktopDialogFactory.GearCatalogPayloadFieldId,
                        "GearCatalog",
                        payload,
                        string.Empty,
                        IsReadOnly: true,
                        InputType: "hidden",
                        LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);
                    DesktopDialogState loaded = active with
                    {
                        Fields = active.Fields.Append(payloadField).ToArray()
                    };
                    loaded = DesktopDialogFactory.MarkGearCatalogReady(loaded);
                    // Re-render via the dynamic rebuild so uiGearCandidateList
                    // (and every other control binding) sees the new payload.
                    loaded = DesktopDialogFactory.RebuildDynamicDialog(loaded, State.Preferences)
                        with { CreationAuthority = active.CreationAuthority }; 
                    TryPublishDisplayTransition(CaptureDisplayGeneration(), State with { ActiveDialog = loaded });
                    return;
                }
                // Empty or unavailable: keep the picker empty and mark unavailable
                // (the rebuild then renders the close-only empty state).
                DesktopDialogState unavailable = DesktopDialogFactory.MarkGearCatalogUnavailable(active);
                CharacterOverviewState failureState = error is null
                    ? State with { ActiveDialog = unavailable }
                    : State with { ActiveDialog = unavailable, Error = error };
                TryPublishDisplayTransition(CaptureDisplayGeneration(), failureState);
            }
            catch
            {
                // Observer lane: a faulting catalog load must never crash the
                // presenter; the picker simply stays in its last state.
            }
        }, operation.Token).ContinueWith(
            _ => operation.Dispose(),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task ExecuteGearPurchaseActionAsync(string actionId, CancellationToken ct)
    {
        DesktopDialogState? active = State.ActiveDialog;
        if (active is null) return;
        bool isReview = string.Equals(active.Id, "dialog.ui.gear_purchase_review", StringComparison.Ordinal);
        bool isPicker = string.Equals(active.Id, "dialog.ui.gear_add", StringComparison.Ordinal)
            || string.Equals(active.Id, "gear_add", StringComparison.Ordinal);
        if (isReview && string.Equals(actionId, "confirm_purchase", StringComparison.Ordinal))
        {
            _gearPurchaseReviewReturnPicker = null;
            await ConfirmGearPurchaseAsync(active, ct).ConfigureAwait(true);
            return;
        }
        if (isReview && string.Equals(actionId, "cancel", StringComparison.Ordinal))
        {
            // No debit has happened (Preview is read-only); return to the
            // picker when one is staged, otherwise close.
            DesktopDialogState? returnPicker = _gearPurchaseReviewReturnPicker;
            _gearPurchaseReviewReturnPicker = null;
            Publish(State with { ActiveDialog = returnPicker, Error = null });
            return;
        }
        if (isPicker
            && (string.Equals(actionId, "add", StringComparison.Ordinal)
                || string.Equals(actionId, "add_more", StringComparison.Ordinal)))
        {
            await BeginGearPurchasePreviewAsync(active, ct).ConfigureAwait(true);
            return;
        }
    }
    /// <summary>
    /// Gen39 item 1: stage 1 of the governed purchase flow. Reads the selected
    /// row from the picker, builds the governed request from the frozen picker
    /// fields, runs the owner-bound Preview, and publishes the review dialog
    /// carrying the quote read-only plus the frozen request identity (digest).
    /// Confirm re-previews and asserts the digest before committing (stateless).
    /// </summary>
    private async Task BeginGearPurchasePreviewAsync(DesktopDialogState picker, CancellationToken ct)
    {
        Chummer.Application.Characters.ICharacterCareerGearPurchaseService? purchaseService = _gearCatalogSource;
        if (purchaseService is null) return;
        Chummer.Application.Workspaces.IWorkspaceStore? store = _workspaceStore;
        if (store is null) return;
        CharacterWorkspaceId? wsIdMaybe = State.WorkspaceId;
        if (wsIdMaybe is null) return;
        CharacterWorkspaceId wsId = wsIdMaybe.Value;
        string? selectedName = DesktopDialogFieldValueParser.GetValue(picker, "uiGearName");
        if (string.IsNullOrWhiteSpace(selectedName))
        {
            Publish(State with { Error = "Gear purchase: select a catalog row first." });
            return;
        }
        string? payloadText = DesktopDialogFieldValueParser.GetValue(picker, DesktopDialogFactory.GearCatalogPayloadFieldId);
        var payloadRows = DesktopDialogFactory.DecodeGearCatalogPayload(payloadText);
        var matchingRows = payloadRows.Where(item => string.Equals(item.Name, selectedName, StringComparison.Ordinal)).ToArray();
        if (matchingRows.Length > 1)
        {
            Publish(State with { Error = "Gear purchase: the selected name is ambiguous; no purchase was started." });
            return;
        }
        DesktopDialogFactory.GearCatalogPayloadRow? selectedRow = matchingRows.SingleOrDefault();
        if (selectedRow is null || selectedRow.SourceId is null || selectedRow.SourceId == Guid.Empty)
        {
            Publish(State with { Error = "Gear purchase: the selected row is not in the loaded catalog." });
            return;
        }
        int rating = DesktopDialogFieldValueParser.ParseInt(picker, "uiGearRating", 0);
        decimal quantity = DesktopDialogFactory.ParseDecimalFieldPublic(picker, "uiGearQuantity", 1m);
        long generation = CaptureDisplayGeneration();
        CharacterOverviewState current = State;
        var owner = Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
        var request = new CharacterCareerGearPurchaseRequest(
            wsId,
            Guid.NewGuid(),
            selectedRow.SourceId ?? Guid.Empty,
            rating,
            quantity,
            // IsValidRequest requires Kind == Unspecified.
            DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified));
        CharacterCareerGearPurchasePreviewResult preview;
        try
        {
            preview = purchaseService.Preview(owner, request);
        }
        catch (Exception ex)
        {
            Publish(State with { Error = "Gear purchase preview failed: " + ex.Message });
            return;
        }
        if (preview.Outcome != CharacterCareerGearPurchaseOutcome.Available || preview.Preview is null)
        {
            Publish(State with { Error = "Gear purchase preview unavailable: " + preview.Outcome });
            return;
        }
        if (!IsDisplayGenerationCurrent(generation)) return;
        CharacterOverviewState republished = State;
        if (republished.ActiveDialog is null || !ReferenceEquals(republished.ActiveDialog, picker)
            || republished.WorkspaceId is null || republished.WorkspaceId.Value != wsId
            || republished.ContentRevision != current.ContentRevision)
        {
            return; // stale: dialog/workspace/revision moved during preview
        }
        var quote = preview.Preview.Quote;
        string digestText = preview.Preview.PreviewDigest;
        var fields = new List<DesktopDialogField>
        {
            new DesktopDialogField("uiPurchaseGearName", "Gear", quote.Source.Name, string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseGearRating", "Rating", rating.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseGearQuantity", "Quantity", quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseUnitCost", "Unit cost", DesktopDialogFactory.FormatNuyenPublic(quote.UnitCost), string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseTotalCost", "Total cost", DesktopDialogFactory.FormatNuyenPublic(quote.TotalCost), string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseNuyenAfter", "Nuyen after", DesktopDialogFactory.FormatNuyenPublic(quote.NuyenAfter), string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseDigest", "Digest", digestText, string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseSourceId", "Source", (selectedRow.SourceId ?? Guid.Empty).ToString("D", System.Globalization.CultureInfo.InvariantCulture), string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden),
            new DesktopDialogField("uiPurchaseOperationId", "Operation", request.OperationId.ToString("D", System.Globalization.CultureInfo.InvariantCulture), string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden),
            new DesktopDialogField("uiPurchaseExpenseDateTicks", "Expense date", request.ExpenseDateLocal.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden),
        };
        var actions = new List<DesktopDialogAction>
        {
            new DesktopDialogAction("confirm_purchase", "Confirm purchase", IsPrimary: true),
            new DesktopDialogAction("cancel", "Back to picker"),
        };
        var review = new DesktopDialogState(
            "dialog.ui.gear_purchase_review",
            "Review gear purchase",
            "Confirm the purchase before it is committed.",
            fields,
            actions);
        // Gen40 item 2: remember the picker so review-cancel can return to it.
        _gearPurchaseReviewReturnPicker = picker;
        Publish(State with { ActiveDialog = review, Error = null });
    }
    private async Task ConfirmGearPurchaseAsync(DesktopDialogState review, CancellationToken ct)
    {
        Chummer.Application.Characters.ICharacterCareerGearPurchaseService? purchaseService = _gearCatalogSource;
        if (purchaseService is null) return;
        CharacterWorkspaceId? wsIdMaybe = State.WorkspaceId;
        if (wsIdMaybe is null) return;
        CharacterWorkspaceId wsId = wsIdMaybe.Value;
        string? sourceIdText = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSourceId");
        if (!Guid.TryParse(sourceIdText, out Guid sourceId))
        {
            Publish(State with { Error = "Gear purchase: the review dialog lost its row identity; reopen the picker." });
            return;
        }
        string? operationIdText = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseOperationId");
        if (!Guid.TryParse(operationIdText, out Guid operationId))
        {
            Publish(State with { Error = "Gear purchase: the review dialog lost its operation identity; reopen the picker." });
            return;
        }
        string? dateText = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseExpenseDateTicks");
        if (!long.TryParse(dateText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long expenseTicks)
            || expenseTicks < DateTime.MinValue.Ticks || expenseTicks > DateTime.MaxValue.Ticks)
        {
            Publish(State with { Error = "Gear purchase: the review dialog lost its expense date; reopen the picker." });
            return;
        }
        int rating = DesktopDialogFieldValueParser.ParseInt(review, "uiPurchaseGearRating", 0);
        decimal quantity = DesktopDialogFactory.ParseDecimalFieldPublic(review, "uiPurchaseGearQuantity", 1m);
        // Gen39: dispatch only under the displayed owner's CURRENT authority.
        // The displayed stamp is the identity; its old authority is never reused.
        // Non-owner-bound clients (headless fakes) keep the legacy LocalSingleUser
        // posture: the governed custody path requires a real owner authority.
        Chummer.Application.Owners.OwnerContextStamp ownerStamp = default;
        if (_client is IOwnerBoundWorkspaceMutationClient
            && State.DisplayOwnerContext is { IsValid: true } displayStamp
            && IsOriginalPersistenceOwnerCurrent(displayStamp))
        {
            ownerStamp = displayStamp;
        }
        else if (_client is IOwnerBoundWorkspaceMutationClient)
        {
            Publish(State with { Error = "Gear purchase: the owner authority changed; reopen the workspace." });
            return;
        }
        var owner = ownerStamp.IsValid ? ownerStamp.Owner : Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
        var request = new CharacterCareerGearPurchaseRequest(
            wsId,
            operationId,
            sourceId,
            rating,
            quantity,
            new DateTime(expenseTicks, DateTimeKind.Unspecified));
        CharacterCareerGearPurchasePreviewResult recheck;
        try
        {
            recheck = purchaseService.Preview(owner, request);
        }
        catch (Exception ex)
        {
            Publish(State with { Error = "Gear purchase recheck failed: " + ex.Message });
            return;
        }
        if (recheck.Outcome != CharacterCareerGearPurchaseOutcome.Available || recheck.Preview is null)
        {
            Publish(State with { Error = "Gear purchase recheck unavailable: " + recheck.Outcome });
            return;
        }
        string? digestText = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseDigest");
        if (string.IsNullOrWhiteSpace(digestText))
        {
            Publish(State with { Error = "Gear purchase: the review dialog lost its quote; reopen the picker." });
            return;
        }
        if (!string.Equals(recheck.Preview.PreviewDigest, digestText, StringComparison.Ordinal))
        {
            Publish(State with { Error = "Gear purchase: the quote changed; reopen the picker and try again." });
            return;
        }
        var command = recheck.Preview.Command with
        {
            ExplicitlyConfirmed = true,
            ExpectedPreviewDigest = recheck.Preview.PreviewDigest
        };
        CharacterCareerGearPurchaseResult result;
        // Gen43 item 1: custody token for proven pre-dispatch cancellation.
        // Declared here so the failure branch below can consult it for both
        // coordinator postures (direct dispatch never sets it).
        CareerGearPurchasePendingRecovery? createdIntent = null;
        if (_gearPurchaseCoordinator is { } coordinator && ownerStamp.IsValid)
        {
            // Gen39 governed custody: the exact confirmed command is persisted
            // before dispatch, dispatch runs under the owner's actual lease via
            // the Core scoped wrapper, and the ledger is cleared only by a
            // receipt that binds to the stored digest. All non-receipt outcomes
            // (including refusals) remain durable: none proves no commit happened
            // before an interrupted response.
            try
            {
                result = coordinator.Commit(ownerStamp, command, ct, out createdIntent);
            }
            catch (Exception ex)
            {
                Publish(State with { Error = "Gear purchase custody error: " + ex.Message });
                return;
            }
            if (result.Outcome is CharacterCareerGearPurchaseOutcome.UnknownOutcome)
            {
                CharacterCareerGearPurchaseResult reconciled;
                try
                {
                    reconciled = coordinator.Recover(ownerStamp, wsId);
                }
                catch (Exception ex)
                {
                    Publish(State with { Error = "Gear purchase reconcile failed: " + ex.Message });
                    return;
                }
                if (reconciled.Outcome is not (CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed)
                    || reconciled.Receipt is null)
                {
                    Publish(State with { Error = "Gear purchase outcome unknown; it stays durable for recovery on reopen. Error: " + (reconciled.Error ?? "none") });
                    return;
                }
                result = reconciled;
            }
        }
        else
        {
            // No coordinator wired (legacy test posture): direct dispatch with no
            // durable intent. The native runtime always registers the coordinator.
            try
            {
                result = purchaseService.Commit(owner, command, ct);
            }
            catch (Exception ex)
            {
                Publish(State with { Error = "Gear purchase commit failed: " + ex.Message });
                return;
            }
        }
        if (result.Outcome is not (CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed) || result.Receipt is null)
        {
            // Gen43 item 1: proven pre-dispatch cancellation is bound to
            // attempt custody. Only the attempt that CREATED the durable entry
            // (createdIntent non-null, set by Commit on successful admission)
            // may prove-and-clear it on a first-hand refusal the service itself
            // declared. A duplicate admission (gear_intent_unavailable) holds
            // no custody - the stored intent belongs to another attempt,
            // possibly paused after dispatch or UnknownOutcome - and a missing
            // receipt alone cannot establish that the first writer never
            // dispatched. Its intent stays durable for the on-open recovery
            // probe (receipt-bound resolution) or review; the notice below
            // distinguishes the two postures read-only.
            string custodyNote = string.Empty;
            if (_gearPurchaseCoordinator is { } clearCoordinator && ownerStamp.IsValid
                && result.Outcome is not CharacterCareerGearPurchaseOutcome.UnknownOutcome)
            {
                if (createdIntent is not null)
                {
                    if (clearCoordinator.TryClearIfPreDispatchCancelled(ownerStamp, wsId, command, createdIntent, result.Outcome))
                    {
                        Publish(State with { Error = "Gear purchase was refused before dispatch ("
                            + result.Outcome + (result.Error is null ? string.Empty : ": " + result.Error)
                            + "); the pending intent was cleared after proving no commit exists." });
                        return;
                    }
                    custodyNote = " The purchase intent stays durable for review on reopen.";
                }
                else if (clearCoordinator.TryPeekPendingIntent(ownerStamp, wsId, out var blockedBy))
                {
                    // No custody: this attempt's admission was refused because a
                    // durable intent already exists. Read-only peek decides the
                    // notice; the store is never mutated from this branch.
                    custodyNote = blockedBy is not null
                        ? " An earlier purchase attempt stays pending; resolve or review it before buying again."
                        : " The purchase intent stays durable for review on reopen.";
                }
            }
            Publish(State with { Error = "Gear purchase commit unavailable: " + result.Outcome + (result.Error is null ? string.Empty : ": " + result.Error) + custodyNote });
            return;
        }
        await CompleteGearPurchasePostCommitAsync(result, wsId, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// Gen39 item 1: post-commit refresh, mirroring the SR6 advancement
    /// precedent: bounded lifecycle reload, then PublishPostCommitState so the
    /// visible balance/revision match the committed dossier.
    /// </summary>
    private async Task CompleteGearPurchasePostCommitAsync(CharacterCareerGearPurchaseResult result, CharacterWorkspaceId wsId, CancellationToken ct)
    {
        long generation = CaptureDisplayGeneration();
        string notice = "Purchased " + result.Receipt!.Quote.Source.Name
            + " for " + DesktopDialogFactory.FormatNuyenPublic(result.Receipt.Quote.TotalCost) + " nuyen.";
        using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
        WorkspaceOverviewLifecycleResult? reloaded = null;
        try
        {
            reloaded = await _workspaceOverviewLifecycleCoordinator.LoadAsync(State, wsId, postCommitBudget.Token).ConfigureAwait(false);
        }
        catch
        {
            // The durable commit and its receipt are retained; a bounded refresh
            // failure is review-gated below rather than failing the purchase.
        }
        if (reloaded is null || !reloaded.CanPublish)
        {
            Publish(State with
            {
                ActiveDialog = null,
                IsBusy = false,
                Error = null,
                Notice = notice + " The refreshed view needs review; keep this runner open.",
            });
            return;
        }
        PublishPostCommitState(reloaded.State with { Notice = notice }, generation);
    }

    public Task UpdateDialogFieldAsync(string fieldId, string? value, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ct.ThrowIfCancellationRequested();
        DesktopDialogState? dialog = State.ActiveDialog;
        if (dialog is null)
            return Task.CompletedTask;

        if (string.IsNullOrWhiteSpace(fieldId))
        {
            Publish(State with { Error = "Dialog field id is required." });
            return Task.CompletedTask;
        }

        bool isCharacterSettingsDialog = string.Equals(
            dialog.Id,
            Chummer5CharacterSettingsProfiles.DialogId,
            StringComparison.Ordinal);
        if (isCharacterSettingsDialog)
        {
            DesktopDialogField[] requestedFields = dialog.Fields
                .Where(field => string.Equals(field.Id, fieldId, StringComparison.Ordinal))
                .ToArray();
            if (requestedFields.Length != 1 || requestedFields[0].IsReadOnly)
            {
                Publish(State with { Error = "Character settings field is not editable." });
                return Task.CompletedTask;
            }
        }

        bool trackCharacterSettingsField = isCharacterSettingsDialog
            && Chummer5CharacterSettingsProfiles.IsValueFieldId(fieldId);
        string editedCharacterSettingsFields = trackCharacterSettingsField
            ? Chummer5CharacterSettingsProfiles.RecordEditedFieldId(
                DesktopDialogFieldValueParser.GetValue(
                    dialog,
                    Chummer5CharacterSettingsProfiles.EditedFieldIdsFieldId),
                fieldId)
            : string.Empty;
        DesktopDialogField[] updatedFields = dialog.Fields
            .Select(field => string.Equals(field.Id, fieldId, StringComparison.Ordinal)
                ? field with { Value = DesktopDialogFieldValueParser.Normalize(field, value) }
                : trackCharacterSettingsField
                    && string.Equals(
                        field.Id,
                        Chummer5CharacterSettingsProfiles.EditedFieldIdsFieldId,
                        StringComparison.Ordinal)
                ? field with { Value = editedCharacterSettingsFields }
                : string.Equals(dialog.Id, "dialog.new_character.priority_workflow", StringComparison.Ordinal)
                    && string.Equals(field.Id, "newCharacterPriorityLastChangedFieldId", StringComparison.Ordinal)
                ? field with
                {
                    Value = fieldId,
                    Placeholder = fieldId
                }
                : field)
            .ToArray();
        DesktopDialogState updatedDialog = dialog with { Fields = updatedFields };
        updatedDialog = DesktopDialogFactory.RebuildDynamicDialog(updatedDialog, State.Preferences)
            with { CreationAuthority = dialog.CreationAuthority };

        Publish(State with
        {
            ActiveDialog = updatedDialog,
            Error = null
        });
        return Task.CompletedTask;
    }

    public async Task ExecuteDialogActionAsync(string actionId, CancellationToken ct)
    {
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        CreationDialogAuthority? creationAuthority = State.ActiveDialog?.CreationAuthority;
        bool isCreation = State.ActiveDialog?.Id == "dialog.new_character";
        if (isCreation && (creationAuthority is null || !IsCreationOwnerCurrent(creationAuthority)))
        {
            Publish(State with { ActiveDialog = null, Error = "The creation account changed. Reopen New Runner before creating a character." });
            return;
        }
        // Gen39 item 1: the governed career purchase flow. When the owner-bound
        // purchase service is wired, gear picker Add actions and the review
        // dialog actions run through Preview -> explicit Confirm -> Commit
        // under the Core-governed ownership plane; the legacy quick-add XML
        // mutation stays only for the service-absent (creation quick-add)
        // posture.
        DesktopDialogState? gearActionDialog = State.ActiveDialog;
        bool gearPickerAction = gearActionDialog is not null
            && (string.Equals(gearActionDialog.Id, "dialog.ui.gear_add", StringComparison.Ordinal)
                || string.Equals(gearActionDialog.Id, "gear_add", StringComparison.Ordinal))
            && (string.Equals(actionId, "add", StringComparison.Ordinal)
                || string.Equals(actionId, "add_more", StringComparison.Ordinal))
            && !isCreation
            && IsGearCatalogSourceWired();
        bool gearReviewAction = gearActionDialog is not null
            && string.Equals(gearActionDialog.Id, "dialog.ui.gear_purchase_review", StringComparison.Ordinal)
            && (string.Equals(actionId, "confirm_purchase", StringComparison.Ordinal)
                || string.Equals(actionId, "cancel", StringComparison.Ordinal))
            && IsGearCatalogSourceWired();
        if (gearPickerAction || gearReviewAction)
        {
            await ExecuteGearPurchaseActionAsync(actionId, ct).ConfigureAwait(true);
            return;
        }
        DialogCoordinationContext context = new(
            State: State,
            Publish: state =>
            {
                if (!isCreation || IsCreationDialogCurrent(creationAuthority)) Publish(state);
            },
            ImportAsync: ImportAsync,
            ExportAsync: ExportAsync,
            PrintAsync: PrintAsync,
            UpdateMetadataAsync: UpdateMetadataAsync,
            GetState: () => State,
            SetPreferredRulesetAsync: SetPreferredRulesetAsync,
            ApplyQuickAddAsync: ApplyQuickAddAsync,
            ExecuteCommandAsync: ExecuteCommandAsync,
            CreateCharacterBootstrapAsync: (request, token) => CreateCharacterBootstrapAsync(request, token, creationAuthority),
            LoadWorkspaceAsync: (id, token) => isCreation
                ? LoadCreatedWorkspaceAsync(id, creationAuthority, token)
                : LoadAsync(id, token),
            CreateCharacterBootstrapActivationAsync:
                _characterCreationBootstrapActivationService is null && _ownerBoundCharacterCreationBootstrapService is null
                    ? null
                    : (request, token) => CreateCharacterBootstrapActivationAsync(request, token, creationAuthority),
            ActivateCharacterBootstrapAsync:
                _characterCreationBootstrapActivationService is null && _ownerBoundCharacterCreationBootstrapService is null
                    ? null
                    : (activation, token) => ActivateCharacterBootstrapAsync(activation, token, creationAuthority));

        try
        {
            await _dialogCoordinator.CoordinateAsync(actionId, context, ct);
        }
        finally
        {
            // A completed Core create is never converted into a fresh-create
            // retry merely because activation, refresh or cancellation failed.
            if (creationAuthority?.Receipt is { } receipt
                && ReferenceEquals(State.ActiveDialog?.CreationAuthority, creationAuthority))
            {
                if (!IsCreationOwnerCurrent(creationAuthority))
                {
                    Publish(State with
                    {
                        ActiveDialog = null, IsBusy = false,
                        Error = "The account changed after character creation. Reopen the original account to find the created runner."
                    });
                }
                else
                {
                    string message = $"Character created and saved ({receipt.WorkspaceId.Value}). Reload the runner to continue; do not create it again.";
                    Publish(State with
                    {
                        IsBusy = false, Error = null, Notice = message,
                        ActiveDialog = new DesktopDialogState("dialog.character_created", "Character created",
                            message, [], [new DesktopDialogAction("close", "Close", true)])
                    });
                }
            }
        }
    }

    public Task CloseDialogAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref _dialogOpeningGeneration);
        using PresenterOperationLease operation = EnterPresenterOperation(ct);
        ct = operation.Token;
        ct.ThrowIfCancellationRequested();
        Publish(State with
        {
            ActiveDialog = null,
            Error = null
        });
        return Task.CompletedTask;
    }

    private async Task SetPreferredRulesetAsync(string rulesetId, CancellationToken ct)
    {
        if (_shellPresenter is null)
            return;

        string? normalizedRulesetId = RulesetDefaults.NormalizeOptional(rulesetId);
        if (normalizedRulesetId is null)
        {
            Publish(State with { Error = "Ruleset id is required." });
            return;
        }

        await _shellPresenter.SetPreferredRulesetAsync(normalizedRulesetId, ct);
        IReadOnlyList<NavigationTabDefinition> navigationTabs = _shellPresenter.State.NavigationTabs;
        string? activeTabId = _shellPresenter.State.ActiveTabId;
        CharacterWorkspaceId? currentWorkspaceId = ResolveCurrentWorkspaceId();
        if (currentWorkspaceId is not null
            && !RulesetUiDirectiveCatalog.IsLoadedRunnerVisibleNavigationTab(activeTabId))
        {
            activeTabId = ResolveDefaultWorkspaceTabId(navigationTabs, State.LastCommandId)
                ?? navigationTabs.FirstOrDefault(tab => RulesetUiDirectiveCatalog.IsLoadedRunnerVisibleNavigationTab(tab.Id))?.Id
                ?? State.ActiveTabId;
        }

        CharacterOverviewState nextState = State with
        {
            Error = _shellPresenter.State.Error,
            Notice = _shellPresenter.State.Notice,
            Commands = _shellPresenter.State.Commands,
            NavigationTabs = navigationTabs,
            ActiveTabId = activeTabId
        };

        bool shouldReloadWorkspaceSurface = currentWorkspaceId is not null
            && string.IsNullOrWhiteSpace(_shellPresenter.State.Error)
            && !string.IsNullOrWhiteSpace(activeTabId)
            && !string.Equals(State.ActiveTabId, activeTabId, StringComparison.Ordinal);
        if (!shouldReloadWorkspaceSurface)
        {
            Publish(nextState);
            return;
        }

        Publish(nextState);
        await SelectTabAsync(activeTabId!, ct);
    }
}
