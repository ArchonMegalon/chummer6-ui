using Chummer.Contracts.Characters;
using Chummer.Contracts.Presentation;
using Chummer.Contracts.Rulesets;
using Chummer.Contracts.Workspaces;
using System.Diagnostics;
using Chummer.Presentation.Rulesets;

namespace Chummer.Presentation.Overview;

public sealed partial class CharacterOverviewPresenter
{
    public Task HandleUiControlAsync(string controlId, CancellationToken ct)
    {
        long opening = Interlocked.Increment(ref _dialogOpeningGeneration);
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
            BeginGearCatalogLoad(pending, opening);
            return Task.CompletedTask;
        }

        Publish(State with
        {
            Error = null,
            ActiveDialog = _dialogFactory.CreateUiControlDialog(controlId, State.Preferences)
        });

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

    // Gen55 item 1: trust-based owner resolution for every gear-plane call
    // (attach read, catalog query, preview, requote, confirm). OwnerScope
    // .IsLocalSingleUser is true ONLY for the authority-issued trusted local
    // single-user scope; a structurally valid stamp that merely carries the
    // reserved value (or a spaced/mixed-case variant) is untrusted and must
    // never gain the flat read or a catalog query. The unbound local posture
    // (no display stamp; legacy headless fakes) stays a separate route.
    private enum GearOwnerResolution { UnboundLocal, TrustedLocal, Claimed, Refused }

    private static GearOwnerResolution ResolveGearPlaneOwner(
        Chummer.Contracts.Owners.OwnerScope? displayOwner,
        out Chummer.Contracts.Owners.OwnerScope effectiveOwner)
    {
        if (displayOwner is null)
        {
            effectiveOwner = Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
            return GearOwnerResolution.UnboundLocal;
        }
        if (displayOwner.Value.IsLocalSingleUser)
        {
            // Only the authority-issued trusted static satisfies this flag.
            effectiveOwner = Chummer.Contracts.Owners.OwnerScope.LocalSingleUser;
            return GearOwnerResolution.TrustedLocal;
        }
        if (displayOwner.Value.UsesLocalSingleUserValue)
        {
            // Value matches the reserved literal but the scope was never issued
            // by a trusted authority: refuse before any read or query.
            effectiveOwner = displayOwner.Value;
            return GearOwnerResolution.Refused;
        }
        effectiveOwner = displayOwner.Value;
        return GearOwnerResolution.Claimed;
    }

    // A close and reopen can have the same dialog ID, workspace and revision.
    // Bind every stage to the opening, while allowing unrelated section updates.
    private void BeginGearCatalogLoad(DesktopDialogState pending, long opening)
    {
        CharacterOverviewState original = State;
        if (!ReferenceEquals(original.ActiveDialog, pending)
            || original.WorkspaceId is not { } wsId
            || _gearCatalogSource is not { } service || _workspaceStore is not { } store)
            return;

        bool IsCurrent() => opening == Volatile.Read(ref _dialogOpeningGeneration)
            && State.ActiveDialog?.Id == pending.Id
            && State.WorkspaceId == wsId && State.ContentRevision == original.ContentRevision
            && State.DisplayOwnerContext == original.DisplayOwnerContext
            && !_disposeRequested && !_disposed;

        // T106: streaming publishes REPLACE the payload field so repeated
        // partial publications never stack duplicate payloads.
        static DesktopDialogField[] WithGearPayload(System.Collections.Generic.IReadOnlyList<DesktopDialogField> fields, DesktopDialogField payload)
        {
            return fields.Any(f => f.Id == DesktopDialogFactory.GearCatalogPayloadFieldId)
                ? fields.Select(f => f.Id == DesktopDialogFactory.GearCatalogPayloadFieldId ? payload : f).ToArray()
                : fields.Append(payload).ToArray();
        }

        void UpdatePicker(Func<DesktopDialogState, DesktopDialogState> change, string? error = null)
        {
            if (!IsOriginalPersistenceOwnerCurrent(original.DisplayOwnerContext)) return;
            CharacterOverviewState updated;
            lock (_lifecycleSync)
            {
                if (!IsCurrent() || State.ActiveDialog is not { } active) return;
                string? status = DesktopDialogFieldValueParser.GetValue(active, DesktopDialogFactory.GearCatalogStatusFieldId);
                if (status != DesktopDialogFactory.GearCatalogStatusLoading
                    && status?.StartsWith("loading:", StringComparison.Ordinal) != true) return;
                updated = State with { ActiveDialog = change(active), Error = error };
                State = updated;
            }
            NotifyStatePublished(updated);
        }

        PresenterOperationLease operation;
        try { operation = EnterPresenterOperation(CancellationToken.None); }
        catch (ObjectDisposedException) { return; }
        operation.DetachCallerContextForAsyncTransfer();
        _ = Task.Run(() =>
        {
            using (operation)
            {
                bool CanRead() => !operation.Token.IsCancellationRequested && IsCurrent()
                    && IsOriginalPersistenceOwnerCurrent(original.DisplayOwnerContext);
                try
                {
                    if (!CanRead()) return;
                    // T114 repair (gen53): Core's 2-arg store read refuses any owner whose
                    // value is local-single-user (FileWorkspaceStore.IsInvalidScopedOwner),
                    // so the previous `?? LocalSingleUser` fallback could NEVER attach the
                    // catalog on local single-user (guest) custody. Core's own gear service
                    // routes the identical decision as
                    //   owner.IsLocalSingleUser ? _store.Get(id) : _store.Get(owner, id)
                    // (CharacterCareerGearPurchaseService.ReadStore); mirror that routing:
                    // local single-user custody keeps the sanctioned 1-arg flat read
                    // (GetCore(LocalSingleUser, ...)), claimed accounts keep the owner-scoped
                    // 2-arg read. Revision gate unchanged.
                    var displayOwner = original.DisplayOwnerContext?.Owner;
                    // Gen55 item 1: route by owner TRUST, not by value. Core's
                    // 2-arg store read refuses any owner whose VALUE is the reserved
                    // local-single-user literal (IsInvalidScopedOwner is value-based),
                    // but promoting an untrusted stamp that merely carries that
                    // string to the trusted static would hand a forged scope the flat
                    // read. Mirror Core's own service routing
                    // (CharacterCareerGearPurchaseService.ReadStore):
                    //   owner.IsLocalSingleUser ? _store.Get(id) : _store.Get(owner, id)
                    // Untrusted reserved values are refused before any read or
                    // catalog query.
                    var resolution = ResolveGearPlaneOwner(
                        displayOwner, out var owner);
                    if (resolution == GearOwnerResolution.Refused)
                    {
                        UpdatePicker(DesktopDialogFactory.MarkGearCatalogUnavailable,
                            "The gear catalog is unavailable for the current owner.");
                        return;
                    }
                    var read = owner.IsLocalSingleUser
                        ? store.Get(wsId)
                        : store.Get(owner, wsId);
                    if (!read.Success || read.Value is null || read.Value.ContentRevision != original.ContentRevision)
                    {
                        UpdatePicker(DesktopDialogFactory.MarkGearCatalogUnavailable, "Reopen the runner to load the gear catalog.");
                        return;
                    }
                    if (!CanRead()) return;
                    var query = new CharacterCareerGearPurchaseCatalogQuery(wsId, read.Value.ContentRevision);
                    var result = service.QueryCatalog(owner, query);
                    if (!CanRead()) return;
                    if (result.Outcome != CharacterCareerGearPurchaseOutcome.Available || result.Catalog is null)
                    {
                        UpdatePicker(DesktopDialogFactory.MarkGearCatalogUnavailable, "The gear catalog is unavailable.");
                        return;
                    }

                    var rows = new List<DesktopDialogFactory.GearCatalogPayloadRow>();
                    // T114: rows that fail to price are censused and disclosed in the
                    // ready note instead of silently disappearing from the catalog.
                    var skipped = new List<string>();
                    int count = 0;
                    long started = Stopwatch.GetTimestamp();
                    var today = DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified);
                    foreach (var row in result.Catalog.Rows)
                    {
                        if (!CanRead()) return;
                        // T114: quote at the row's admitted default rating (its minimum when
                        // a rating range exists; rating 0 for rating-less rows), and bind the
                        // EXACT QueryCatalog selection through the 3-arg preview overload for
                        // selection-carrying rows so the initial quote is bound to the same
                        // binding the purchase will confirm under. Rating-less rows keep the
                        // 2-arg path (async-load lane rows carry no selection).
                        int admittedRating = row.Ratings?.Minimum is int m and > 0 ? m : 0;
                        var request = new CharacterCareerGearPurchaseRequest(
                            wsId, Guid.NewGuid(), row.SourceId, admittedRating, 1m, today);
                        // T114: one hoisted selection binding feeds BOTH the
                        // 3-arg preview and the payload attestation (no
                        // duplicate local).
                        CharacterCareerGearPurchaseCatalogSelection? sel = row.Selection;
                        CharacterCareerGearPurchasePreviewResult preview;
                        if (sel is not null)
                        {
                            preview = service.Preview(owner, request, sel);
                        }
                        else
                        {
                            preview = service.Preview(owner, request);
                        }
                        if (++count % 25 == 0)
                        {
                            string progress = FormattableString.Invariant($"loading:previews {count}/{result.Catalog.Rows.Count}");
                            UpdatePicker(active => active with
                            {
                                Fields = active.Fields.Select(field => field.Id == DesktopDialogFactory.GearCatalogStatusFieldId
                                    ? field with { Value = progress } : field).ToArray()
                            });
                        }
                        // T114: a row that fails to price is CENSUSED, not silently dropped:
                        // the skip count is carried to the ready note so partial catalogs
                        // disclose what did not price instead of silently disappearing.
                        if (preview.Outcome != CharacterCareerGearPurchaseOutcome.Available || preview.Preview is null)
                        {
                            skipped.Add(row.Name);
                            continue;
                        }
                        var quote = preview.Preview.Quote;
                        string availability = quote.Availability.ToString(System.Globalization.CultureInfo.InvariantCulture) + quote.Legality;
                        // T105: rows carry the real Core quote for their default
                        // inputs plus the row's option attestation so the picker
                        // can bind prices, gate inputs, and disable unsupported
                        // toggles without local math.
                        var bind = sel?.Binding;
                        rows.Add(new DesktopDialogFactory.GearCatalogPayloadRow(
                            quote.Source.Name, "General", "General", quote.Source.SourceBook, quote.Source.SourceBook,
                            availability, quote.UnitCost, true, row.SourceId,
                            QuotedUnitCost: quote.UnitCost,
                            // T114: attestation MUST name the inputs actually quoted. The
                            // admitted default is the row minimum when a rating range exists
                            // (rating 0 is not admitted for minimum-rated rows); rating 0 for
                            // rating-less rows. The picker displays this default below, so the
                            // row arrives quote-current without a forced refresh.
                            QuotedRating: admittedRating.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            QuotedQuantity: 1m.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            QuotedMarkupPercent: 0m.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            QuotedBlackMarketDiscount: false,
                            QuotedPreviewDigest: preview.Preview.PreviewDigest,
                            MarkupMinimum: row.Options?.MarkupPercent?.Minimum,
                            MarkupMaximum: row.Options?.MarkupPercent?.Maximum,
                            BlackMarketSupported: row.Options?.BlackMarketDiscount?.Supported,
                            RatingMinimum: row.Ratings?.Minimum,
                            RatingMaximum: row.Ratings?.Maximum,
                            QuantityMinimum: row.Quantity?.Minimum,
                            QuantityMaximum: row.Quantity?.Maximum,
                            QuantityDefault: row.Quantity?.DefaultValue,
                            StackSupported: row.Options?.StackPurchase?.Supported,
                            ParentGearSupported: row.Options?.ParentGear?.Supported,
                            SelectionOwnerId: bind?.OwnerId,
                            SelectionRevision: bind?.WorkspaceRevision,
                            SelectionSourceDigest: bind?.SourceDigest,
                            SelectionAuxiliaryDigest: bind?.AuxiliaryStateDigest,
                            SelectionRuleDigest: bind?.RuleStateDigest,
                            SelectionRuntimeDigest: bind?.RuntimeDigest));
                        // T106: first usable rows arrive while the rest of the
                        // catalog is still pricing. Publish a partial priced
                        // payload every 25 rows under loading:rows N/M; the
                        // picker stays close-only until the ready rebuild.
                        if (rows.Count % 25 == 0)
                        {
                            int total = result.Catalog.Rows.Count;
                            string progress = FormattableString.Invariant($"loading:rows {rows.Count}/{total}");
                            long ms = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
                            UpdatePicker(active =>
                            {
                                var partialPayload = new DesktopDialogField(DesktopDialogFactory.GearCatalogPayloadFieldId,
                                    "GearCatalog", DesktopDialogFactory.EncodeGearCatalogPayload(rows), string.Empty,
                                    IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);
                                string profile = FormattableString.Invariant(
                                    $"Catalog loading | {rows.Count} of {total} entries priced in {ms} ms; listed rows are usable now, the rest keep loading.");
                                var withPartial = active with { Fields = WithGearPayload(active.Fields, partialPayload) };
                                return DesktopDialogFactory.BuildStreamingGearPicker(withPartial, progress, profile);
                            });
                        }
                    }
                    if (!CanRead()) return;
                    if (rows.Count == 0)
                    {
                        UpdatePicker(DesktopDialogFactory.MarkGearCatalogUnavailable);
                        return;
                    }
                    var payload = new DesktopDialogField(DesktopDialogFactory.GearCatalogPayloadFieldId,
                        "GearCatalog", DesktopDialogFactory.EncodeGearCatalogPayload(rows), string.Empty,
                        IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);
                    // T114: catalog pricing disclosure — skip census + elapsed
                    // load timing — travels as a hidden field so the ready
                    // rebuild can surface it in the filter summary. A partially
                    // priced catalog discloses what did not price.
                    long elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000 / Stopwatch.Frequency;
                    string disclosure = skipped.Count == 0
                        ? FormattableString.Invariant($"Catalog pricing complete | {rows.Count} rows priced in {elapsedMs} ms")
                        : FormattableString.Invariant($"Catalog pricing complete | {rows.Count} rows priced, {skipped.Count} not priced in {elapsedMs} ms: {string.Join(", ", skipped.Take(8))}{(skipped.Count > 8 ? ", ..." : string.Empty)}");
                    var disclosureField = new DesktopDialogField("uiGearCatalogDisclosure",
                        "Catalog Disclosure", disclosure, string.Empty,
                        IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden);
                    UpdatePicker(active =>
                    {
                        var loaded = DesktopDialogFactory.MarkGearCatalogReady(active with
                        {
                            Fields = WithGearPayload(WithGearPayload(active.Fields, disclosureField), payload)
                        });
                        return DesktopDialogFactory.RebuildDynamicDialog(loaded, State.Preferences)
                            with { CreationAuthority = active.CreationAuthority };
                    });
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    UpdatePicker(DesktopDialogFactory.MarkGearCatalogUnavailable, "The gear catalog could not be loaded.");
                }
            }
        });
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
            // Gen55 addendum item 3: the picker's Add label IS the quote
            // freshness signal - the factory labels the action "Refresh
            // Core quote" when the quoted inputs no longer match the
            // current inputs. In that state the action becomes a
            // PREVIEW-ONLY refresh: requote the current row/inputs and
            // republish the picker (no review dialog, no commit). The
            // factory restores the Add label only when the fresh quote
            // matches (quoteCurrent=true).
            // Gen55 addendum item 1: dispatch on the TYPED quote state
            // (hidden uiGearQuoteState field), not the English label. The
            // label equality below stays only as a fallback for dialogs
            // built without the typed field (hand-built dialogs).
            string quoteState = DesktopDialogFieldValueParser.GetValue(active, DesktopDialogFactory.GearAddQuoteStateFieldId)
                ?? string.Empty;
            string addLabel = active.Actions.FirstOrDefault(a =>
                string.Equals(a.Id, "add", StringComparison.Ordinal))?.Label
                ?? string.Empty;
            bool refreshRequested = string.Equals(quoteState, DesktopDialogFactory.GearAddQuoteStateStale, StringComparison.Ordinal)
                || (quoteState.Length == 0 && string.Equals(addLabel, "Refresh Core quote", StringComparison.Ordinal));
            if (refreshRequested)
            {
                await RequoteGearSelectionAsync(active, "uiGearQuantity").ConfigureAwait(true);
                return;
            }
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
        decimal markupPercent = DesktopDialogFactory.ParseDecimalFieldPublic(picker, "uiGearMarkup", 0m);
        bool blackMarket = DesktopDialogFieldValueParser.ParseBool(picker, "uiGearBlackMarketDiscount", false);
        // T105: free and stacking options are explicitly unsupported on the
        // career path (the picker forces the toggles off); refuse them here so
        // no request can smuggle them in.
        if (DesktopDialogFieldValueParser.ParseBool(picker, "uiGearFreeItem", false))
        {
            Publish(State with { Error = "Gear purchase: free items are not supported by Core pricing." });
            return;
        }
        if (DesktopDialogFieldValueParser.ParseBool(picker, "uiGearStack", false))
        {
            Publish(State with { Error = "Gear purchase: stacking purchases are not supported by Core pricing." });
            return;
        }
        // T105: the visible price must already be a Core quote for exactly
        // these inputs before Add opens a review; otherwise refresh first -
        // never a locally computed price.
        if (!selectedRow.MatchesQuotedInputs(rating, quantity, markupPercent, blackMarket))
        {
            Publish(State with { Error = "Gear purchase: the displayed inputs changed; refresh the Core quote before purchasing." });
            return;
        }
        long generation = CaptureDisplayGeneration();
        CharacterOverviewState current = State;
        if (!IsOriginalPersistenceOwnerCurrent(current.DisplayOwnerContext)) return;
        // Gen55 item 1: same-owner enforcement at preview. An untrusted
        // reserved value (or its spaced/mixed-case spelling) is refused
        // before any service call; the unbound local route stays separate.
        var resolution = ResolveGearPlaneOwner(
            current.DisplayOwnerContext?.Owner, out var owner);
        if (resolution == GearOwnerResolution.Refused)
        {
            Publish(State with { Error = "Gear purchase: unavailable for the current owner." });
            return;
        }
        var request = new CharacterCareerGearPurchaseRequest(
            wsId,
            Guid.NewGuid(),
            selectedRow.SourceId ?? Guid.Empty,
            rating,
            quantity,
            // IsValidRequest requires Kind == Unspecified.
            DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified),
            markupPercent,
            blackMarket);
        CharacterCareerGearPurchasePreviewResult preview;
        try
        {
            // T105: pass the row's immutable QueryCatalog selection so Core
            // rebinds the exact loaded selection; a stale binding refuses with
            // gear_catalog_selection_stale instead of silently re-quoting.
            preview = selectedRow.HasSelection
                ? purchaseService.Preview(owner, request, new CharacterCareerGearPurchaseCatalogSelection(
                    selectedRow.SourceId ?? Guid.Empty,
                    new CharacterCareerGearPurchaseBinding(
                        selectedRow.SelectionOwnerId!,
                        wsId,
                        selectedRow.SelectionRevision!.Value,
                        selectedRow.SelectionSourceDigest!,
                        selectedRow.SelectionAuxiliaryDigest!,
                        selectedRow.SelectionRuleDigest!,
                        selectedRow.SelectionRuntimeDigest!)))
                : purchaseService.Preview(owner, request);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Publish(State with { Error = "Gear purchase preview failed." });
            return;
        }
        if (preview.Outcome != CharacterCareerGearPurchaseOutcome.Available || preview.Preview is null)
        {
            Publish(State with { Error = "Gear purchase preview unavailable: " + preview.Outcome });
            return;
        }
        if (!IsDisplayGenerationCurrent(generation) || !IsOriginalPersistenceOwnerCurrent(current.DisplayOwnerContext)) return;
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
            // Gen55 addendum item 1: every priced input is disclosed on the
            // review - markup and black-market discount render as visible
            // read-only fields instead of hidden attestation copies.
            new DesktopDialogField("uiPurchaseMarkupPercent", "Markup %", markupPercent.ToString(System.Globalization.CultureInfo.InvariantCulture), string.Empty, IsReadOnly: true),
            new DesktopDialogField("uiPurchaseBlackMarketDiscount", "Black market discount", blackMarket ? "true" : "false", string.Empty, IsReadOnly: true),
        };
        // T114: the immutable QueryCatalog selection travels with the review
        // dialog so the confirm recheck prices under the SAME binding the
        // initial quote was issued under (digest gate stays exact).
        if (selectedRow.HasSelection)
        {
            fields.Add(new DesktopDialogField("uiPurchaseSelOwnerId", "SelOwner", selectedRow.SelectionOwnerId ?? string.Empty, string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden));
            fields.Add(new DesktopDialogField("uiPurchaseSelRevision", "SelRev", selectedRow.SelectionRevision?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty, string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden));
            fields.Add(new DesktopDialogField("uiPurchaseSelSourceDigest", "SelSrc", selectedRow.SelectionSourceDigest ?? string.Empty, string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden));
            fields.Add(new DesktopDialogField("uiPurchaseSelAuxDigest", "SelAux", selectedRow.SelectionAuxiliaryDigest ?? string.Empty, string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden));
            fields.Add(new DesktopDialogField("uiPurchaseSelRuleDigest", "SelRule", selectedRow.SelectionRuleDigest ?? string.Empty, string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden));
            fields.Add(new DesktopDialogField("uiPurchaseSelRuntimeDigest", "SelRun", selectedRow.SelectionRuntimeDigest ?? string.Empty, string.Empty, IsReadOnly: true, InputType: "hidden", LayoutSlot: DesktopDialogFieldLayoutSlots.Hidden));
        }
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
        // Gen55 item 1: same-owner enforcement at confirm. The confirm runs
        // under the CAPTURED ownerStamp (authority revalidated above); an
        // untrusted reserved value never reaches recheck or commit. The
        // non-owner-bound headless posture (no valid stamp) stays the
        // separate unbound-local route.
        var resolution = ResolveGearPlaneOwner(
            ownerStamp.IsValid ? ownerStamp.Owner : null, out var owner);
        if (resolution == GearOwnerResolution.Refused)
        {
            Publish(State with { Error = "Gear purchase: unavailable for the current owner." });
            return;
        }
        // T105: the quote inputs travel with the review dialog so the confirm
        // recheck prices EXACTLY the quoted request (digest gate stays exact).
        decimal confirmMarkup = DesktopDialogFactory.ParseDecimalFieldPublic(review, "uiPurchaseMarkupPercent", 0m);
        bool confirmBlackMarket = DesktopDialogFieldValueParser.ParseBool(review, "uiPurchaseBlackMarketDiscount", false);
        var request = new CharacterCareerGearPurchaseRequest(
            wsId,
            operationId,
            sourceId,
            rating,
            quantity,
            new DateTime(expenseTicks, DateTimeKind.Unspecified),
            confirmMarkup,
            confirmBlackMarket);
        CharacterCareerGearPurchasePreviewResult recheck;
        try
        {
            // T114: recheck prices under the SAME immutable QueryCatalog
            // selection the initial quote was issued under; a stale binding
            // refuses with gear_catalog_selection_stale instead of silently
            // re-quoting under a different binding.
            var selBinding = BuildReviewSelectionBinding(review, wsId, sourceId);
            recheck = selBinding is { } binding
                ? purchaseService.Preview(owner, request, binding)
                : purchaseService.Preview(owner, request);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            Publish(State with { Error = "Gear purchase recheck failed." });
            return;
        }
        if (recheck.Outcome != CharacterCareerGearPurchaseOutcome.Available || recheck.Preview is null)
        {
            // Gen55 diagnostics: surface the Core refusal code and which
            // recheck route ran (binding vs anonymous) so a native failure
            // pinpoints the exact gate instead of a bare outcome enum.
            string detail = string.IsNullOrEmpty(recheck.Error) ? string.Empty : " [" + recheck.Error + "]";
            string route = BuildReviewSelectionBinding(review, wsId, sourceId) is { } ? " (bound)" : " (anon)";
            Publish(State with { Error = "Gear purchase recheck unavailable: " + recheck.Outcome + detail + route });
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
        if (!ReferenceEquals(State.ActiveDialog, review) || State.WorkspaceId != wsId
            || !IsOriginalPersistenceOwnerCurrent(State.DisplayOwnerContext)) return;
        if (ownerStamp.IsValid && _gearPurchaseCoordinator is null)
        {
            Publish(State with { Error = "Gear purchase recovery storage is unavailable." });
            return;
        }
        CharacterOverviewState purchaseDisplay = State;
        long purchaseGeneration = CaptureDisplayGeneration();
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
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                Publish(State with { Error = "Gear purchase could not be verified. Reopen the runner to check its status." });
                return;
            }
            if (result.Outcome is CharacterCareerGearPurchaseOutcome.UnknownOutcome)
            {
                CharacterCareerGearPurchaseResult reconciled;
                try
                {
                    reconciled = coordinator.Recover(ownerStamp, wsId);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    Publish(State with { Error = "Gear purchase reconcile failed." });
                    return;
                }
                if (reconciled.Outcome is not (CharacterCareerGearPurchaseOutcome.Applied or CharacterCareerGearPurchaseOutcome.Replayed)
                    || reconciled.Receipt is null)
                {
                    Publish(State with { Error = "Gear purchase outcome unknown. Reopen the runner to check the original purchase." });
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
            catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
            {
                Publish(State with { Error = "Gear purchase commit failed." });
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
                        Publish(State with { Error = "Gear purchase was refused ("
                            + result.Outcome
                            + "). No purchase was recorded." });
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
                        : " The purchase intent is no longer pending; reopen the runner to verify the outcome.";
                }
            }
            Publish(State with { Error = "Gear purchase commit unavailable: " + result.Outcome + custodyNote });
            return;
        }
        await CompleteGearPurchasePostCommitAsync(result, wsId, purchaseDisplay, purchaseGeneration, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// T114: rebuilds the immutable QueryCatalog selection from the review
    /// dialog's hidden binding fields. Gen55: the selection names the ROW
    /// identity (Core's recheck refuses a selection whose SourceId differs
    /// from the priced row with gear_catalog_selection_stale). Returns null
    /// when the review dialog
    /// carries no selection (rating-less rows keep the 2-arg preview path);
    /// a PARTIAL binding set refuses with an explicit error instead of
    /// silently re-quoting under a different binding.
    /// </summary>
    private static CharacterCareerGearPurchaseCatalogSelection? BuildReviewSelectionBinding(DesktopDialogState review, CharacterWorkspaceId wsId, Guid sourceId)
    {
        // Gen55: the reconstructed selection must name the SAME row the
        // request prices. The review's hidden row identity is the
        // authoritative id; callers without it parse it back here.
        if (sourceId == Guid.Empty)
        {
            Guid.TryParse(DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSourceId"), out sourceId);
        }
        if (sourceId == Guid.Empty)
        {
            return null;
        }
        string? ownerId = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSelOwnerId");
        if (string.IsNullOrEmpty(ownerId))
        {
            return null;
        }
        string? revText = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSelRevision");
        if (!long.TryParse(revText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long revision))
        {
            return null;
        }
        string? srcDigest = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSelSourceDigest");
        string? auxDigest = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSelAuxDigest");
        string? ruleDigest = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSelRuleDigest");
        string? runDigest = DesktopDialogFieldValueParser.GetValue(review, "uiPurchaseSelRuntimeDigest");
        if (string.IsNullOrEmpty(srcDigest) || string.IsNullOrEmpty(auxDigest)
            || string.IsNullOrEmpty(ruleDigest) || string.IsNullOrEmpty(runDigest))
        {
            return null;
        }
        return new CharacterCareerGearPurchaseCatalogSelection(
            sourceId,
            new CharacterCareerGearPurchaseBinding(
                ownerId,
                wsId,
                revision,
                srcDigest,
                auxDigest,
                ruleDigest,
                runDigest));
    }

    /// <summary>
    /// Gen39 item 1: post-commit refresh, mirroring the SR6 advancement
    /// precedent: bounded lifecycle reload, then PublishPostCommitState so the
    /// visible balance/revision match the committed dossier.
    /// </summary>
    private async Task CompleteGearPurchasePostCommitAsync(
        CharacterCareerGearPurchaseResult result, CharacterWorkspaceId wsId,
        CharacterOverviewState originalDisplay, long generation, CancellationToken ct)
    {
        if (result.Receipt is null) return;
        var originalOwner = originalDisplay.DisplayOwnerContext;
        string notice = "Purchased " + result.Receipt.Quote.Source.Name
            + " for " + DesktopDialogFactory.FormatNuyenPublic(result.Receipt.Quote.TotalCost) + " nuyen.";

        bool IsOriginalDisplayCurrent()
            => State.WorkspaceId == wsId
                && State.DisplayOwnerContext == originalOwner
                && ReferenceEquals(State.ActiveDialog, originalDisplay.ActiveDialog)
                && IsOriginalPersistenceOwnerCurrent(originalOwner);

        if (!IsDisplayGenerationCurrent(generation) || !IsOriginalDisplayCurrent()) return;
        using var postCommitBudget = new CancellationTokenSource(PostCommitRecoveryBudget);
        WorkspaceOverviewLifecycleResult? reloaded = null;
        try
        {
            if (originalOwner is { IsValid: true } owner)
            {
                if (_workspaceOverviewLifecycleCoordinator is IOwnerBoundWorkspaceOverviewLifecycleCoordinator bound)
                    reloaded = await bound.LoadAsync(originalDisplay, owner, wsId, postCommitBudget.Token).ConfigureAwait(false);
            }
            else if (_client is not IOwnerBoundWorkspaceMutationClient)
            {
                // Legacy ownerless clients cannot cross an owner boundary.
                reloaded = await _workspaceOverviewLifecycleCoordinator.LoadAsync(originalDisplay, wsId, postCommitBudget.Token).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        {
            // A durable receipt is not rolled back by an unsuccessful refresh.
        }
        if (reloaded is null || !reloaded.CanPublish)
        {
            TryPublishDisplayTransition(generation, originalDisplay with
            {
                ActiveDialog = null, IsBusy = false, Error = null,
                Notice = notice + " The refreshed view needs review; keep this runner open."
            }, originalDisplay, additionalGuard: IsOriginalDisplayCurrent);
            return;
        }
        TryPublishDisplayTransition(generation, reloaded.State with { Error = null, Notice = notice },
            originalDisplay, additionalGuard: IsOriginalDisplayCurrent);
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
        // T105: on the governed gear picker, an input change re-quotes the
        // selected row through Core so the visible price stays a real Core
        // quote for exactly the displayed inputs (never local math).
        _ = RequoteGearSelectionAsync(updatedDialog, fieldId);
        return Task.CompletedTask;
    }

    /// <summary>
    /// T105: re-quotes the selected gear row through Core when a governed
    /// picker's price inputs change. Fire-and-forget: the field update returns
    /// immediately; the fresh Core quote rewrites the payload row and the
    /// rebuild publishes the new price when it lands.
    /// </summary>
    private async Task RequoteGearSelectionAsync(DesktopDialogState dialog, string fieldId)
    {
        if (!string.Equals(dialog.Id, "dialog.ui.gear_add", StringComparison.Ordinal))
            return;
        if (!string.Equals(fieldId, "uiGearRating", StringComparison.Ordinal)
            && !string.Equals(fieldId, "uiGearQuantity", StringComparison.Ordinal)
            && !string.Equals(fieldId, "uiGearMarkup", StringComparison.Ordinal)
            && !string.Equals(fieldId, "uiGearBlackMarketDiscount", StringComparison.Ordinal))
            return;
        if (_gearCatalogSource is not { } service || _workspaceStore is not { } store)
            return;
        // Gen55 addendum item 3: late-result bounding for the refresh
        // path. The Core quote may take an arbitrary time; the publish is
        // dropped when the display generation or the persistence owner
        // moved while quoting (mirrors the begin-preview completion gate).
        long requoteDisplayGeneration = CaptureDisplayGeneration();
        CharacterOverviewState requoteEntryState = State;
        // T114: round-trip timer starts at entry so the fresh-quote note
        // measures the full field-change -> published-quote latency.
        long requoteStarted = Stopwatch.GetTimestamp();
        string? payload = DesktopDialogFieldValueParser.GetValue(dialog, DesktopDialogFactory.GearCatalogPayloadFieldId);
        if (string.IsNullOrWhiteSpace(payload))
            return;
        List<DesktopDialogFactory.GearCatalogPayloadRow> rows;
        try
        {
            rows = new List<DesktopDialogFactory.GearCatalogPayloadRow>(DesktopDialogFactory.DecodeGearCatalogPayload(payload));
        }
        catch (Exception ex)
        {
            Publish(State with { Error = "Gear quote refresh failed: unreadable catalog payload. " + ex.Message });
            return;
        }
        string? status = DesktopDialogFieldValueParser.GetValue(dialog, DesktopDialogFactory.GearCatalogStatusFieldId);
        if (!string.Equals(status, DesktopDialogFactory.GearCatalogStatusReady, StringComparison.Ordinal))
            return;
        // T114: resolve the row by immutable source identity (SourceId),
        // falling back to EXACT ordinal name only when no id is available.
        // Case-insensitive name matching can bind the wrong duplicate row;
        // ambiguous exact-name matches refuse rather than guess.
        string? requestedSourceIdText = DesktopDialogFieldValueParser.GetValue(dialog, "uiGearSourceId");
        Guid requestedSourceId = Guid.TryParseExact(requestedSourceIdText, "N", out var sid) ? sid : Guid.Empty;
        // T114: the displayed name stays the fallback identity when no id is
        // available (legacy rows); exact ordinal, never case-insensitive.
        string requestedName = DesktopDialogFieldValueParser.GetValue(dialog, "uiGearName") ?? string.Empty;
        List<DesktopDialogFactory.GearCatalogPayloadRow> candidates;
        if (requestedSourceId != Guid.Empty)
        {
            candidates = rows.Where(row => row.SourceId == requestedSourceId).ToList();
        }
        else
        {
            candidates = requestedName.Length == 0
                ? new List<DesktopDialogFactory.GearCatalogPayloadRow>()
                : rows.Where(row => string.Equals(row.Name, requestedName, StringComparison.Ordinal)).ToList();
        }
        if (candidates.Count > 1)
        {
            Publish(State with { Error = "Gear quote refresh: catalog has multiple entries for this selection; reopen the picker." });
            return;
        }
        var selected = candidates.FirstOrDefault();
        if (selected is null || !selected.HasCoreQuote || !selected.HasSelection)
            return;
        int rating = DesktopDialogFieldValueParser.ParseInt(dialog, "uiGearRating", 0);
        decimal quantity = DesktopDialogFactory.ParseDecimalFieldPublic(dialog, "uiGearQuantity", 1m);
        decimal markup = DesktopDialogFactory.ParseDecimalFieldPublic(dialog, "uiGearMarkup", 0m);
        bool blackMarket = DesktopDialogFieldValueParser.ParseBool(dialog, "uiGearBlackMarketDiscount", false);
        if (State.WorkspaceId is not { } wsId)
            return;
        // Gen55 item 1: same-owner enforcement at requote.
        var resolution = ResolveGearPlaneOwner(
            State.DisplayOwnerContext?.Owner, out var owner);
        if (resolution == GearOwnerResolution.Refused)
        {
            Publish(State with { Error = "Gear quote refresh: unavailable for the current owner." });
            return;
        }
        var request = new CharacterCareerGearPurchaseRequest(
            wsId,
            Guid.NewGuid(),
            selected.SourceId ?? Guid.Empty,
            rating,
            quantity,
            DateTime.SpecifyKind(DateTime.Today, DateTimeKind.Unspecified),
            markup,
            blackMarket);
        CharacterCareerGearPurchasePreviewResult quote;
        try
        {
            quote = service.Preview(owner, request, new CharacterCareerGearPurchaseCatalogSelection(
                selected.SourceId ?? Guid.Empty,
                new CharacterCareerGearPurchaseBinding(
                    selected.SelectionOwnerId!,
                    wsId,
                    selected.SelectionRevision!.Value,
                    selected.SelectionSourceDigest!,
                    selected.SelectionAuxiliaryDigest!,
                    selected.SelectionRuleDigest!,
                    selected.SelectionRuntimeDigest!)));
        }
        catch (Exception ex)
        {
            Publish(State with { Error = "Gear quote refresh failed: " + ex.Message });
            return;
        }
        if (quote.Outcome != CharacterCareerGearPurchaseOutcome.Available || quote.Preview is null)
        {
            Publish(State with { Error = "Gear quote refresh: " + (quote.Error ?? quote.Outcome.ToString()) });
            return;
        }
        // T114: stale-work bounding. Requote runs fire-and-forget, so two
        // quick input changes race: the generation counter tags this attempt
        // at entry and the publish is DROPPED when a later input change has
        // superseded it (only the newest quote ever lands). The quote+publish
        // ordering inside this attempt stays deterministic, and the
        // round-trip is measured for the fresh-quote timing trail.
        int generation = System.Threading.Interlocked.Increment(ref _gearRequoteGeneration);
        if (State.ActiveDialog is not { } post || !string.Equals(post.Id, dialog.Id, StringComparison.Ordinal))
        {
            return; // picker closed or replaced while quoting
        }
        long ms = (Stopwatch.GetTimestamp() - requoteStarted) * 1000 / Stopwatch.Frequency;
        var freshNote = FormattableString.Invariant($"Core quote refreshed in {ms} ms.");
        var fresh = selected with
        {
            QuotedUnitCost = quote.Preview.Quote.UnitCost,
            QuotedRating = rating.ToString(System.Globalization.CultureInfo.InvariantCulture),
            QuotedQuantity = quantity.ToString(System.Globalization.CultureInfo.InvariantCulture),
            QuotedMarkupPercent = markup.ToString(System.Globalization.CultureInfo.InvariantCulture),
            QuotedBlackMarketDiscount = blackMarket,
            QuotedPreviewDigest = quote.Preview.PreviewDigest,
        };
        int index = requestedSourceId != Guid.Empty ? rows.FindIndex(row => row.SourceId == requestedSourceId) : rows.FindIndex(row => string.Equals(row.Name, requestedName, StringComparison.Ordinal));
        if (index < 0)
        {
            return; // row replaced while quoting; nothing to publish
        }
        rows[index] = fresh;
        string encoded = DesktopDialogFactory.EncodeGearCatalogPayload(rows);
        if (System.Threading.Volatile.Read(ref _gearRequoteGeneration) != generation)
        {
            return; // superseded by a newer input change while quoting
        }
        // Gen55 addendum item 3: drop late refresh results - nothing is
        // published when the display generation advanced or the
        // persistence owner changed while the quote was in flight.
        if (!IsDisplayGenerationCurrent(requoteDisplayGeneration)
            || !IsOriginalPersistenceOwnerCurrent(requoteEntryState.DisplayOwnerContext))
        {
            return;
        }
        Publish(State with { ActiveDialog = BuildRefreshedDialog(State, dialog, encoded, freshNote), Error = null });
    }

    /// <summary>T114: rebuilds the picker around a fresh encoded payload, preserving the dialog authority.</summary>
    private static DesktopDialogState BuildRefreshedDialog(
        CharacterOverviewState entryState, DesktopDialogState entryDialog, string encodedPayload, string freshNote)
    {
        DesktopDialogState refreshed = entryDialog with
        {
            Fields = entryDialog.Fields.Select(field => string.Equals(field.Id, DesktopDialogFactory.GearCatalogPayloadFieldId, StringComparison.Ordinal)
                ? field with { Value = encodedPayload }
                : field).ToArray(),
        };
        refreshed = DesktopDialogFactory.RebuildDynamicDialog(refreshed, entryState.Preferences) with { CreationAuthority = entryDialog.CreationAuthority };
        return refreshed;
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
