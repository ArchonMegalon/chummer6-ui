using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Chummer.Avalonia.Creation;
using Chummer.Application.Characters;
using Chummer.Contracts.Characters;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia.Controls;

/// <summary>
/// Native SR6 creation wizard: classic Windows-desktop chrome (left step
/// navigation pane, content area, footer with &lt; Back / Next &gt; / Finish).
/// Bound to the Core SR6 creation foundation service through
/// <see cref="ISr6CreationFoundationInteractionPresenter"/>; the service remains
/// the sole read, preview, confirmation, and persistence authority.
/// </summary>
public partial class Sr6CreationWizardWindow : Window
{
    private readonly ISr6CreationFoundationInteractionPresenter _presenter;
    private readonly CharacterOverviewState _overview;
    private readonly Func<bool> _contextIsCurrent;
    private bool _closed;
    private bool _confirmationDispatched;

    private Sr6CreationFoundationInteractionState? _state;
    private Sr6CreationFoundationPreparedPreview? _preparedPreview;
    private string _lastOutcome = CharacterCreationFoundationOutcomes.Success;

    private int _activeStepIndex;
    private Guid _operationId = Guid.NewGuid();

    public Sr6CreationWizardWindow(
        ISr6CreationFoundationInteractionPresenter presenter,
        CharacterOverviewState overview, Func<bool>? contextIsCurrent = null)
    {
        _presenter = presenter ?? throw new ArgumentNullException(nameof(presenter));
        _overview = overview ?? throw new ArgumentNullException(nameof(overview));
        _contextIsCurrent = contextIsCurrent ?? (() => true);
        Closed += (_, _) => _closed = true;
        InitializeComponent();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _ = LoadFromAuthorityAsync();
    }

    // A fresh wizard can open while the draft workspace is still being
    // published (file not yet durable or operation lease held). Those loads
    // surface as workspace-unavailable and are safe to retry briefly.
    private static bool IsTransientWorkspaceLoad(Sr6CreationFoundationInteractionLoadResult result)
        => (result.Outcome != CharacterCreationFoundationOutcomes.Success || result.State is null)
            && result.Blockers.Any(b =>
                b.Contains("workspace-unavailable", StringComparison.Ordinal));

    private bool RequireCurrentContext()
    {
        if (!_closed && _contextIsCurrent())
            return true;
        if (!_closed)
            Close();
        return false;
    }

    private async Task LoadFromAuthorityAsync()
    {
        if (!RequireCurrentContext()) return;
        Sr6CreationFoundationInteractionLoadResult result;
        try
        {
            result = _presenter.Load(_overview);
            // The draft publication event can precede the durable workspace
            // write, or the writer can still hold the workspace operation
            // lease when the wizard opens. Readiness is waited out ASYNC: the
            // UI thread yields between attempts (no Thread.Sleep), every
            // attempt re-fences on the original owner/close/cancel fences
            // (RequireCurrentContext), and the ladder stays bounded before
            // the transient blocker is surfaced to the user.
            for (int attempt = 0; attempt < 12 && IsTransientWorkspaceLoad(result); attempt++)
            {
                await Task.Delay(attempt < 4 ? 250 : 500).ConfigureAwait(true);
                if (!RequireCurrentContext()) return;
                result = _presenter.Load(_overview);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _activeStepIndex = 0;
            ShowBlockers(
                ["sr6-creation-foundation-store-read-failed"],
                CharacterCreationFoundationOutcomes.Invalid);
            RenderSteps();
            RenderActiveStep();
            return;
        }
        _lastOutcome = result.Outcome;
        _state = result.State;
        if (result.Outcome != CharacterCreationFoundationOutcomes.Success || _state is null)
        {
            _activeStepIndex = 0;
            ShowBlockers(result.Blockers, result.Outcome);
            RenderSteps();
            RenderActiveStep();
            return;
        }

        if (_state.Foundation.Selection is { } saved)
        {
            CurrentMetatypeId = saved.Selection.MetatypeId;
            CurrentTalentId = saved.Selection.TalentId;
            foreach (var choice in saved.Selection.Assignments)
                SetPriorityRank(choice.CategoryId, choice.Rank);
            if (saved.Selection.PointBuy is { } pointBuy)
            {
                _pointBuyAmounts["attributes"] = pointBuy.AdditionalAttributePoints;
                _pointBuyAmounts["skills"] = pointBuy.AdditionalSkillPoints;
                _pointBuyAmounts["adjustment"] = pointBuy.AdditionalAdjustmentPoints;
                _pointBuyAmounts["resources"] = pointBuy.ResourceUnits;
            }
        }
        RenderSteps();
        _activeStepIndex = Math.Min(_activeStepIndex, StepIds.Count - 1);
        RenderActiveStep();
    }

    // The build-method step comes first: priority ranks (or Point Buy pools)
    // are the budget source the foundation and attribute steps consume.
    // "finalize" is the one-way career-transition gate behind the explicit
    // confirmation step.
    private static readonly IReadOnlyList<string> StepIds = ["method", "foundation", "attributes", "confirm", "finalize"];

    private string ActiveStepId
        => StepIds[Math.Clamp(_activeStepIndex, 0, StepIds.Count - 1)];

    private void RenderSteps()
    {
        StepList.Children.Clear();
        string[] titles = ["Build Method", "Foundation", "Attributes", "Review & Confirm", "Finalize"];
        for (int i = 0; i < StepIds.Count; i++)
        {
            bool isActive = i == _activeStepIndex;
            var stepButton = new Button
            {
                Content = titles[i],
                Classes = { isActive ? "shell-step-active" : "shell-step" },
                HorizontalContentAlignment = global::Avalonia.Layout.HorizontalAlignment.Left,
                IsEnabled = i <= _activeStepIndex,
                Tag = i,
            };
            stepButton.Click += (_, _) =>
            {
                if ((int)stepButton.Tag! <= _activeStepIndex)
                {
                    _activeStepIndex = (int)stepButton.Tag;
                    RenderActiveStep();
                }
            };
            StepList.Children.Add(stepButton);
        }

        WizardStepCounter.Text = $"Step {_activeStepIndex + 1} of {StepIds.Count}";
    }

    private void RenderActiveStep()
    {
        if (!RequireCurrentContext()) return;
        BackButton.IsEnabled = _activeStepIndex > 0;
        NextButton.IsEnabled = _activeStepIndex < 3;
        FinishButton.IsVisible = false;
        FinishButton.IsEnabled = false;
        if (_state is null)
        {
            ActiveStepTitle.Text = "Character creation unavailable";
            StepStatusText.Text = FooterStatusText.Text = AuthorityStatusText.Text;
            StepContentHost.Content = null;
            BackButton.IsEnabled = NextButton.IsEnabled = FinishButton.IsVisible = false;
            return;
        }

        switch (ActiveStepId)
        {
            case "method":
                RenderMethodStep();
                break;
            case "finalize":
                RenderFinalizeStep();
                break;
            case "foundation":
                RenderFoundationStep();
                break;
            case "attributes":
                RenderAttributesStep();
                break;
            case "confirm":
                RenderConfirmStep();
                break;
        }

        RenderSteps();
    }

    private void RenderMethodStep()
    {
        ActiveStepTitle.Text = "Build Method";
        Sr6CreationFoundationState foundation = _state!.Foundation;
        var panel = new StackPanel { Spacing = 10 };

        if (IsPointBuy(foundation.BuildMethod))
        {
            RenderPointBuyStep(panel, foundation);
        }
        else
        {
            RenderPriorityStep(panel, foundation);
        }

        StepContentHost.Content = panel;
        UpdateFooterForDirtySelection();
    }

    private static bool IsPointBuy(string buildMethod)
        => string.Equals(buildMethod, Sr6CharacterCreationBuildMethods.PointBuy, StringComparison.Ordinal);

    private void RenderPriorityStep(StackPanel panel, Sr6CreationFoundationState foundation)
    {
        bool sumToTen = string.Equals(
            foundation.BuildMethod, Sr6CharacterCreationBuildMethods.SumToTen, StringComparison.Ordinal);
        panel.Children.Add(new TextBlock
        {
            Classes = { "shell-caption" },
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
            Text = sumToTen
                ? "Sum to Ten: assign a rank A-E to every category so the values sum to exactly ten (e.g. A+C+C+C+C)."
                : "Priority: assign the ranks A-E to the five categories; every rank is used exactly once.",
        });

        var combos = new List<(string CategoryId, ComboBox Box)>();
        foreach (string categoryId in PriorityCategoryIds)
        {
            var row = new Grid { ColumnDefinitions = new global::Avalonia.Controls.ColumnDefinitions("180,*"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = CategoryLabel(categoryId),
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            });
            var box = new ComboBox
            {
                MinWidth = 120,
            };
            DesktopShellTheme.ApplyShellComboBoxTheme(box);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(box, $"sr6-priority-{categoryId}");
            foreach (string rank in PriorityRanks)
            {
                box.Items.Add(rank);
            }

            box.SelectedItem = CurrentPriorityRank(categoryId);
            box.SelectionChanged += (_, _) =>
            {
                SetPriorityRank(categoryId, box.SelectedItem as string);
                _preparedPreview = null;
                _confirmedPreviewDigest = null;
                UpdateFooterForDirtySelection();
            };
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            combos.Add((categoryId, box));
            panel.Children.Add(row);
        }

        _priorityComboBoxes = combos;
        GuidanceText.Text = sumToTen
            ? "Sum to Ten requires companion availability; the authority rejects the assignment when the draft does not carry the companion anchor."
            : "The heritage rank must be allowed for the metatype, and the talent rank must be allowed for the chosen talent. The preview validates both against the Core tables.";
    }

    private void RenderPointBuyStep(StackPanel panel, Sr6CreationFoundationState foundation)
    {
        if (foundation.PointBuyLimits is not { } limits)
        {
            panel.Children.Add(new TextBlock
            {
                Classes = { "shell-caption" },
                TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                Text = "The rules authority has not published Point Buy limits for this draft yet.",
            });
            _pointBuyInputs = null;
            return;
        }

        panel.Children.Add(new TextBlock
        {
            Classes = { "shell-caption" },
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
            Text = $"Point Buy: you have {limits.CharacterPoints} character points. Free pools: {limits.FreeAttributePoints} attribute, {limits.FreeSkillPoints} skill, {limits.FreeAdjustmentPoints} adjustment. Buy additional pools with character points; resource units convert to nuyen.",
        });

        var inputs = new List<(string PoolId, NumericUpDown Amount)>();
        foreach (var pool in new (string Id, string Label, int Max)[]
        {
            ("attributes", "Additional attribute points", limits.MaximumAdditionalAttributePoints),
            ("skills", "Additional skill points", limits.MaximumAdditionalSkillPoints),
            ("adjustment", "Additional adjustment points", limits.MaximumAdditionalAdjustmentPoints),
            ("resources", "Resource units", limits.MaximumResourceUnits),
        })
        {
            var row = new Grid { ColumnDefinitions = new global::Avalonia.Controls.ColumnDefinitions("260,120"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = pool.Label,
                VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
            });
            var input = new NumericUpDown
            {
                Minimum = 0,
                Maximum = pool.Max,
                Value = CurrentPointBuyAmount(pool.Id),
                Increment = 1,
                MinWidth = 100,
            };
            DesktopShellTheme.ApplyShellNumericUpDownTheme(input);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(input, $"sr6-pointbuy-{pool.Id}");
            input.ValueChanged += (_, _) =>
            {
                _pointBuyAmounts[pool.Id] = (int)(input.Value ?? 0);
                _preparedPreview = null;
                _confirmedPreviewDigest = null;
                UpdateFooterForDirtySelection();
            };
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            inputs.Add((pool.Id, input));
            panel.Children.Add(row);
        }

        _pointBuyInputs = inputs;
        GuidanceText.Text = "Point Buy buys additional pools instead of assigning priority ranks; the preview checks the character-point budget on every call.";
    }

    private List<(string CategoryId, ComboBox Box)>? _priorityComboBoxes;
    private List<(string PoolId, NumericUpDown Amount)>? _pointBuyInputs;
    private Dictionary<string, string?> _priorityRanks = new();
    private Dictionary<string, int> _pointBuyAmounts = new();

    private static readonly IReadOnlyList<string> PriorityCategoryIds =
    [
        "heritage", "talent", "attributes", "skills", "resources",
    ];

    private static readonly IReadOnlyList<string> PriorityRanks = ["A", "B", "C", "D", "E"];

    private static string CategoryLabel(string categoryId)
        => categoryId switch
        {
            "heritage" => "Heritage (metatype)",
            "talent" => "Talent (magic or resonance)",
            "attributes" => "Attributes",
            "skills" => "Skills",
            "resources" => "Resources",
            _ => categoryId,
        };

    private string? CurrentPriorityRank(string categoryId)
        => _priorityRanks.TryGetValue(categoryId, out string? rank) ? rank : null;

    private void SetPriorityRank(string categoryId, string? rank)
    {
        if (rank is null)
        {
            _priorityRanks.Remove(categoryId);
            return;
        }

        _priorityRanks[categoryId] = rank;
    }

    private int CurrentPointBuyAmount(string poolId)
        => _pointBuyAmounts.TryGetValue(poolId, out int amount) ? amount : 0;

    private IReadOnlyList<Sr6CreationPriorityChoice> BuildPriorityAssignments()
        => _priorityRanks.Count == PriorityCategoryIds.Count
            ? PriorityCategoryIds.Select(id => new Sr6CreationPriorityChoice(id, _priorityRanks[id]!)).ToList()
            : [];

    private Sr6CreationPointBuySelection? BuildPointBuySelection()
        => _pointBuyInputs is not { } inputs ? null : new Sr6CreationPointBuySelection(
            (int)(inputs.FirstOrDefault(i => i.PoolId == "attributes").Amount.Value ?? 0),
            (int)(inputs.FirstOrDefault(i => i.PoolId == "skills").Amount.Value ?? 0),
            (int)(inputs.FirstOrDefault(i => i.PoolId == "adjustment").Amount.Value ?? 0),
            (int)(inputs.FirstOrDefault(i => i.PoolId == "resources").Amount.Value ?? 0));

    // ------------------------------------------------------------------
    // Finalize step: the one-way career-transition gate. The review comes
    // from the Core store (no client XML), losses must be acknowledged, and
    // the confirm carries an explicit confirmation + operation id.
    // ------------------------------------------------------------------
    private Sr6CreationFinalizationReview? _finalizationReview;
    private CheckBox? _lossAcknowledgement;
    private bool _finalizeBusy;

    // Talent-matching domain for the current talent (null = domain not applicable).
    // Catalog options for the talent domain from the state the Core authority
    // published (null = domain options not published for this draft).
    private IEnumerable<(string Id, string Label)> DomainOptions(string domain)
    {
        Sr6CreationFoundationState foundation = _state!.Foundation;
        switch (domain)
        {
            case "spells":
                foreach (Sr6CreationSpellOption o in foundation.SpellOptions ?? [])
                {
                    yield return (o.Id, $"{o.SourceName} ({o.Kind})");
                }
                break;
            case "complex-forms":
                foreach (Sr6CreationComplexFormOption o in foundation.ComplexFormOptions ?? [])
                {
                    yield return (o.Id, o.SourceName);
                }
                break;
            case "adept-powers":
                foreach (Sr6CreationAdeptPowerOption o in foundation.AdeptPowerOptions ?? [])
                {
                    yield return (o.Id, o.SourceName);
                }
                break;
        }
    }

    private static string? TalentDomainFor(string? talentId) => TalentDomainsFor(talentId).FirstOrDefault();

    // Every talent domain the talent can exercise: mystic-adept carries BOTH
    // spells and adept powers; other talents map to their single domain as
    // before. Order is stable (spells first) so confirm-step rendering is
    // deterministic for tests and users.
    private static IReadOnlyList<string> TalentDomainsFor(string? talentId) => talentId switch
    {
        "technomancer" => ["complex-forms"],
        "adept" => ["adept-powers"],
        "mystic-adept" => ["spells", "adept-powers"],
        "magician" or "aspected-magician" => ["spells"],
        _ => [],
    };

    // Catalog ids currently saved in the foundation selection for a talent domain.
    private IReadOnlyList<string> SavedTalentDomainIds(string domain)
    {
        var saved = _state?.Foundation.Selection?.Selection;
        if (saved is null)
        {
            return [];
        }
        return domain switch
        {
            "spells" => saved.Spells?.CatalogIds ?? [],
            "complex-forms" => saved.ComplexForms?.Choices.Select(c => c.CatalogId).ToList() ?? [],
            "adept-powers" => saved.AdeptPowers?.Choices.Select(c => c.CatalogId).ToList() ?? [],
            "tradition" => saved.Tradition is { } t ? [t.TraditionId] : [],
            _ => [],
        };
    }

    // Replace the saved talent-domain ids and invalidate the held preview. The
    // next EnsurePreviewHeld rebuilds the whole selection (current domain ids
    // are seeded from the saved selection) and Core validates it through the
    // ordinary Prepare seam.
    private void StoreTalentDomainIds(string domain, IReadOnlyList<string> ids)
    {
        // Guard the edit handler against a stale owner/workspace: the context check
        // closes the window and refuses the write when the character moved on.
        if (!RequireCurrentContext())
        {
            return;
        }
        var saved = _state?.Foundation.Selection?.Selection;
        if (saved is null)
        {
            return;
        }
        Sr6CreationFoundationSelection updated = domain switch
        {
            "spells" => saved with { Spells = new Sr6CreationSpellSelection(ids) },
            "complex-forms" => saved with { ComplexForms = new Sr6CreationComplexFormSelection(
                ids.Select(id => new Sr6CreationComplexFormChoice(id)).ToList()) },
            // Rating preservation: an unchanged catalog id keeps its saved choice
            // (including a previously raised rating); only newly picked ids enter at
            // rating 1. The preview rejects ratings beyond the option maximum
            // through Core. Ratings for dropped ids are discarded with the pick.
            "adept-powers" => saved with { AdeptPowers = new Sr6CreationAdeptPowerSelection(
                ids.Select(id => saved.AdeptPowers?.Choices.FirstOrDefault(c => c.CatalogId == id)
                    ?? new Sr6CreationAdeptPowerChoice(id, 1)).ToList()) },
            "tradition" => ids.Count == 1 ? saved with { Tradition = new Sr6CreationTraditionSelection(ids[0]) } : saved,
            _ => saved,
        };
        if (ReferenceEquals(updated, saved))
        {
            return;
        }
        _state = _state! with { Foundation = _state.Foundation with { Selection = _state.Foundation.Selection with { Selection = updated } } };
        _preparedPreview = null;
        _confirmedPreviewDigest = null;
        UpdateFooterForDirtySelection();
    }

    // WIN-010 skill domain: store an allocation row for one skill. A zero rating
    // drops the row (the honest zero-spend shape Core's freeze accepts); a positive
    // rating adds or updates it. Rows stay keyed by SkillId; the option catalog
    // bounds each rating at the Core published maximum and the prepare seam enforces
    // budget, max-at-cap and aspect gating before confirmation. Availability is
    // enforced at the editor surface: an unavailable option cannot be added or
    // raised here (the row input is disabled or capped at its legacy rating), so
    // rows for unavailable skills only ever move toward zero.
    private void StoreSkillRating(string skillId, int rating)
    {
        if (!RequireCurrentContext() || _state?.Foundation.Selection is not { } decision) return;
        var saved = decision.Selection.Skills;
        var rows = (saved?.Allocations ?? []).Where(r => r.SkillId != skillId).ToArray();
        if (rating > 0)
        {
            rows = rows.Append(new Sr6CreationSkillSpend(skillId, rating, saved?.Allocations
                .FirstOrDefault(r => r.SkillId == skillId)?.Specializations ?? [])).ToArray();
        }
        var updated = decision.Selection with
        {
            Skills = new Sr6CreationSkillSelection(rows, saved?.AspectedSkillId)
        };
        _state = _state with { Foundation = _state.Foundation with { Selection = decision with { Selection = updated } } };
        _preparedPreview = null;
        _confirmedPreviewDigest = null;
        UpdateFooterForDirtySelection();
    }

    private void StoreAdeptPowerRating(string catalogId, int rating)
    {
        if (!RequireCurrentContext() || _state?.Foundation.Selection is not { } decision) return;
        var option = _state.Foundation.AdeptPowerOptions?.SingleOrDefault(p => p.Id == catalogId);
        if (option is null || rating < 1 || rating > option.MaximumRating) return;
        var choices = decision.Selection.AdeptPowers?.Choices;
        if (choices is null || !choices.Any(p => p.CatalogId == catalogId)) return;
        var updated = decision.Selection with
        {
            AdeptPowers = new Sr6CreationAdeptPowerSelection(choices.Select(p =>
                p.CatalogId == catalogId ? p with { Rating = rating } : p).ToArray())
        };
        _state = _state with { Foundation = _state.Foundation with { Selection = decision with { Selection = updated } } };
        _preparedPreview = null;
        _confirmedPreviewDigest = null;
        UpdateFooterForDirtySelection();
    }

    private void RenderTalentDomainEditor(StackPanel panel)
    {
        IReadOnlyList<string> domains = TalentDomainsFor(CurrentTalentId);
        if (domains.Count == 0)
        {
            return; // mundane talents have no talent domain
        }
        if (CurrentTalentId is "mystic-adept" or "adept"
            && _state?.Foundation.TalentOptions is { MaximumSelectedPowerPoints: > 0 } talentOptions)
        {
            var allocation = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var label = new TextBlock();
            var decrease = new Button { Content = "−" };
            var increase = new Button { Content = "+" };
            AutomationProperties.SetAutomationId(increase, "sr6-power-points-increase");
            AutomationProperties.SetAutomationId(decrease, "sr6-power-points-decrease");
            AutomationProperties.SetAutomationId(label, "sr6-power-points-value");
            void RefreshAllocation()
            {
                int value = _state?.Foundation.Selection?.Selection.TalentAllocation?.SelectedPowerPoints ?? 0;
                label.Text = $"Power points reserved: {value}";
                decrease.IsEnabled = value > 0;
                increase.IsEnabled = value < talentOptions.MaximumSelectedPowerPoints;
            }
            void ChangeAllocation(int delta)
            {
                if (!RequireCurrentContext() || _state?.Foundation.Selection is not { } decision) return;
                int value = decision.Selection.TalentAllocation?.SelectedPowerPoints ?? 0;
                int next = value + delta;
                if (next < 0 || next > talentOptions.MaximumSelectedPowerPoints) return;
                var updated = decision.Selection with { TalentAllocation = new Sr6CreationTalentSelection(next) };
                _state = _state with { Foundation = _state.Foundation with { Selection = decision with { Selection = updated } } };
                _preparedPreview = null;
                _confirmedPreviewDigest = null;
                UpdateFooterForDirtySelection();
                RefreshAllocation();
            }
            decrease.Click += (_, _) => ChangeAllocation(-1);
            increase.Click += (_, _) => ChangeAllocation(1);
            RefreshAllocation();
            allocation.Children.Add(label);
            allocation.Children.Add(decrease);
            allocation.Children.Add(increase);
            panel.Children.Add(allocation);
        }
        bool multiDomain = domains.Count > 1;
        foreach (string domain in domains)
        {
            if (multiDomain)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = domain == "spells" ? "Spell options"
                        : domain == "tradition" ? "Tradition"
                        : "Adept power options",
                });
            }
            else
            {
                panel.Children.Add(new TextBlock
                {
                    Classes = { "shell-caption" },
                    TextWrapping = TextWrapping.Wrap,
                    Text = "Talent domain: choose the known formulas for the draft. Free slots apply first; extra picks cost character points on the confirm preview.",
                });
            }
            IReadOnlyList<string> savedIds = SavedTalentDomainIds(domain);
            int rendered = 0;
            foreach ((string optionIdSeed, string optionLabel) in DomainOptions(domain))
            {
                var row = new CheckBox
                {
                    Content = optionLabel,
                    Tag = domain,
                    IsChecked = savedIds.Contains(optionIdSeed),
                };
                global::Avalonia.Automation.AutomationProperties.SetAutomationId(row, $"sr6-talent-domain-{optionIdSeed}");
                string optionId = optionIdSeed;
                string rowDomain = domain;
                row.IsCheckedChanged += (_, _) =>
                {
                    var current = SavedTalentDomainIds(rowDomain).ToList();
                    bool has = current.Contains(optionId);
                    if (row.IsChecked == true && !has)
                    {
                        current.Add(optionId);
                    }
                    else if (row.IsChecked != true && has)
                    {
                        current.Remove(optionId);
                    }
                    else
                    {
                        return; // no change
                    }
                    StoreTalentDomainIds(rowDomain, current);
                };
                if (domain == "adept-powers"
                    && _state?.Foundation.AdeptPowerOptions?.SingleOrDefault(p => p.Id == optionIdSeed) is { } powerOption)
                {
                    var ratingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
                    var ratingLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                    var lower = new Button { Content = "−" };
                    var higher = new Button { Content = "+" };
                    AutomationProperties.SetAutomationId(lower, "sr6-power-rating-decrease-" + optionIdSeed);
                    AutomationProperties.SetAutomationId(higher, "sr6-power-rating-increase-" + optionIdSeed);
                    AutomationProperties.SetAutomationId(ratingLabel, "sr6-power-rating-value-" + optionIdSeed);
                    int CurrentRating() => _state?.Foundation.Selection?.Selection.AdeptPowers?.Choices
                        .FirstOrDefault(p => p.CatalogId == optionIdSeed)?.Rating ?? 1;
                    void RefreshRating()
                    {
                        int rating = CurrentRating();
                        ratingLabel.Text = $"Rating {rating} / {powerOption.MaximumRating}";
                        lower.IsEnabled = row.IsChecked == true && rating > 1;
                        higher.IsEnabled = row.IsChecked == true && rating < powerOption.MaximumRating;
                    }
                    lower.Click += (_, _) => { StoreAdeptPowerRating(optionIdSeed, CurrentRating() - 1); RefreshRating(); };
                    higher.Click += (_, _) => { StoreAdeptPowerRating(optionIdSeed, CurrentRating() + 1); RefreshRating(); };
                    row.IsCheckedChanged += (_, _) => RefreshRating();
                    RefreshRating();
                    ratingRow.Children.Add(row);
                    ratingRow.Children.Add(lower);
                    ratingRow.Children.Add(ratingLabel);
                    ratingRow.Children.Add(higher);
                    panel.Children.Add(ratingRow);
                }
                else
                {
                    panel.Children.Add(row);
                }
                rendered++;
            }
            if (rendered == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Classes = { "shell-caption" },
                    TextWrapping = TextWrapping.Wrap,
                    Text = "The rules authority has not published catalog options for this talent domain yet; the draft keeps its saved selections.",
                });
            }
        }
    }

    // T888 magical-tradition domain: the confirm step renders the tradition
    // catalog the Core authority publishes (foundation.TraditionOptions, gated
    // to magician/mystic-adept/aspected-magician) as single-select radio rows.
    // Choosing a tradition edits the saved foundation selection and invalidates
    // the held preview exactly like the talent-domain picks, so the ordinary
    // Prepare seam validates the tradition through Core before any confirm.
    private void RenderTraditionEditor(StackPanel panel)
    {
        Sr6CreationFoundationState foundation = _state!.Foundation;
        if ((foundation.TraditionOptions ?? []).Count == 0)
        {
            if (DraftNeedsCatalogUnlock(foundation) && TalentDomainsFor(CurrentTalentId).Contains("spells"))
            {
                var traditionUnlockNote = new TextBlock
                {
                    Classes = { "shell-caption" },
                    TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                    Text = "After you confirm, you can choose a tradition.",
                };
                global::Avalonia.Automation.AutomationProperties.SetAutomationId(traditionUnlockNote, "sr6-tradition-unlock-note");
                panel.Children.Add(traditionUnlockNote);
            }
            return;
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Tradition",
        });
        string savedId = SavedTalentDomainIds("tradition").FirstOrDefault() ?? "";
        foreach (Sr6CreationTraditionOption option in foundation.TraditionOptions ?? [])
        {
            var row = new RadioButton
            {
                Content = option.Name,
                GroupName = "sr6-tradition",
                IsChecked = string.Equals(option.Id, savedId, StringComparison.Ordinal),
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(row, $"sr6-tradition-{option.Id}");
            string optionId = option.Id;
            row.IsCheckedChanged += (_, _) =>
            {
                if (row.IsChecked != true)
                {
                    return; // deselection of a radio group is not a store path
    
                }
                var current = SavedTalentDomainIds("tradition").ToList();
                if (current.Count == 1 && current[0] == optionId)
                {
                    return; // no change
                }
                StoreTalentDomainIds("tradition", [optionId]);
            };
            panel.Children.Add(row);
        }
    }

    // WIN-010 skill domain editor: the confirm step renders the Core-published
    // skill catalog (foundation.SkillOptions, gated per talent by the rules
    // authority) with a bounded rating input per row, seeded from the saved
    // allocation. Editing a rating rewrites the saved skill allocation and
    // invalidates the held preview exactly like the talent-domain picks, so the
    // ordinary Prepare seam (Core Sr6CreationSkillRules) validates ratings,
    // maximum-at-cap counts, aspect gating and the point budget before any
    // confirmation. Specializations are contract free-text and stay unwritten
    // here; unsupported-aspect rows surface the Core blocker on prepare.
    private void RenderSkillAllocationEditor(StackPanel panel)
    {
        Sr6CreationFoundationState foundation = _state!.Foundation;
        if ((foundation.SkillOptions ?? []).Count == 0)
        {
            // T1107: no published catalog yet. For a fresh draft the
            // Core-sanctioned unlock is the first (zero-spend) confirm;
            // the unlock banner above explains it. Keep the section
            // actionable instead of returning silently.
            var skillUnlockNote = new TextBlock
            {
                Classes = { "shell-caption" },
                TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                Text = (DraftNeedsCatalogUnlock(foundation)
                    ? "Confirm your current choices to open the skill editor."
                    : "Skill choices are unavailable in the current catalog.")
                    + $" Saved skill allocations: {foundation.Selection?.Selection.Skills?.Allocations.Count ?? 0}.",
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(skillUnlockNote, "sr6-skill-unlock-note");
            panel.Children.Add(skillUnlockNote);
            return;
        }
        panel.Children.Add(new TextBlock
        {
            Text = "Skill allocation",
        });
        panel.Children.Add(new TextBlock
        {
            Classes = { "shell-caption" },
            TextWrapping = TextWrapping.Wrap,
            Text = "Assign skill points within the published maximum per skill. At most one skill may sit at its maximum; the preview rejects over-budget allocations before anything is confirmed.",
        });
        var skillPanel = new StackPanel { Spacing = 8 };
        var skillStyleToggle = new ToggleSwitch
        {
            Content = "Sliders",
            IsChecked = _skillUseSliderTracks,
        };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(skillStyleToggle, "sr6-skill-input-style-slider");
        skillStyleToggle.IsCheckedChanged += (_, _) =>
        {
            _skillUseSliderTracks = skillStyleToggle.IsChecked == true;
            // Rebuild only the skill rows: the held preview may already be voided
            // by a rating edit, and the rest of the confirm step must stay put.
            skillPanel.Children.Clear();
            RenderSkillEditorRows(skillPanel);
        };
        panel.Children.Add(skillStyleToggle);
        RenderSkillEditorRows(skillPanel);
        panel.Children.Add(skillPanel);
    }

    // Gen7: skill rating rows render into their own subsection so the input-style
    // toggle can rebuild the rows in place without re-running the confirm step.
    private void RenderSkillEditorRows(StackPanel skillPanel)
    {
        Sr6CreationFoundationState foundation = _state!.Foundation;
        var savedSkills = foundation.Selection?.Selection.Skills;
        foreach (Sr6CreationSkillOption option in foundation.SkillOptions ?? [])
        {
            var row = new StackPanel { Orientation = Orientation.Vertical, Spacing = 2 };
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            line.Children.Add(new TextBlock
            {
                Text = option.SkillId,
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 140,
            });
            // Core availability: an unavailable skill must never gain or raise a
            // rating through this editor. With no draft row the input is disabled
            // (no add); with a legacy positive row the ceiling is the existing
            // rating (no raise) so clearing to zero stays reachable.
            int unavailableCeiling = 0;
            if (!option.Available)
            {
                unavailableCeiling = savedSkills?.Allocations
                    .FirstOrDefault(r => r.SkillId == option.SkillId)?.Rating ?? 0;
            }
            var input = new NumericUpDown
            {
                Minimum = 0,
                Maximum = option.Available ? option.Maximum : Math.Max(unavailableCeiling, 0),
                Increment = 1,
                MinWidth = 80,
                IsEnabled = option.Available || unavailableCeiling > 0,
                Value = savedSkills?.Allocations.FirstOrDefault(r => r.SkillId == option.SkillId)?.Rating ?? 0,
            };
            DesktopShellTheme.ApplyShellNumericUpDownTheme(input);
            AutomationProperties.SetAutomationId(input, $"sr6-skill-{option.SkillId}-rating");
            string skillId = option.SkillId;
            input.ValueChanged += (_, _) =>
            {
                int value = (int)(input.Value ?? 0);
                if (value < 0 || value > option.Maximum) return;
                // Compare against the LIVE draft, not the render-time snapshot:
                // a raise-then-lower edit must store the lowered value too, or the
                // draft silently keeps a rating the UI no longer shows.
                int draftRating = _state?.Foundation.Selection?.Selection.Skills?.Allocations
                    .FirstOrDefault(r => r.SkillId == skillId)?.Rating ?? 0;
                if (value == draftRating)
                {
                    return; // spinner echo of the current draft value, not a user edit
                }
                // Defence in depth against the Core availability gate: an
                // unavailable skill can never gain or raise a rating, no matter
                // how the value reaches this handler (spinner, keyboard, or a
                // programmatic store). Clearing to zero stays permitted - that
                // is the only direction Core accepts for these rows.
                if (!option.Available && value > 0)
                {
                    input.Value = draftRating;
                    return;
                }
                StoreSkillRating(skillId, value);
            };
            Control skillTrack = _skillUseSliderTracks
                ? CreationAllocationSlider.WithExactInput(input,
                    $"sr6-skill-{skillId}-rating-slider", skillId + " rating")
                : CreationAllocationComboBox.WithExactInput(input,
                    $"sr6-skill-{skillId}-rating-picker", skillId + " rating");
            skillTrack.MinWidth = 210;
            line.Children.Add(skillTrack);
            if (!option.Available && option.UnavailableReason is { } reason)
            {
                line.Children.Add(new TextBlock
                {
                    Classes = { "shell-caption" },
                    Text = reason,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
            row.Children.Add(line);
            skillPanel.Children.Add(row);
        }
    }

    private void RenderFinalizeStep()
    {
        if (!RequireCurrentContext()) return;
        ActiveStepTitle.Text = "Finalize";
        var panel = new StackPanel { Spacing = 12 };

        Sr6CreationFoundationBinding? binding = _state?.Foundation.Binding;
        if (binding is null || _overview.DisplayOwnerContext is not { } owner)
        {
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "The finalization review needs the bound draft and an owner context.",
            });
            StepContentHost.Content = panel;
            NextButton.IsEnabled = false;
            FinishButton.IsEnabled = false;
            FinishButton.IsVisible = false;
            return;
        }

        Sr6CreationFinalizationInteractionReviewResult reviewResult;
        try
        {
            reviewResult = _presenter.ReviewFinalization(_overview, binding);
        }
        catch (IOException)
        {
            // The store could not produce the review; treat as blockers below.
            reviewResult = new Sr6CreationFinalizationInteractionReviewResult(
                CharacterCreationFoundationOutcomes.Invalid,
                null,
                []);
        }

        if (reviewResult.Review is not { } review)
        {
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"The Core store could not produce the finalization review ({reviewResult.Outcome}).",
            });
            StepContentHost.Content = panel;
            NextButton.IsEnabled = false;
            FinishButton.IsEnabled = false;
            FinishButton.IsVisible = false;
            return;
        }

        _finalizationReview = review;
        panel.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = "Finalize converts the creation draft into a career character. This is one-way; the draft archive is retained by the Core store.",
        });

        foreach (Sr6CreationFinalizationLoss loss in review.Losses)
        {
            panel.Children.Add(new TextBlock { Text = $"· {loss.DomainId}/{loss.PoolId}: {loss.Amount}" });
        }

        foreach (string blocker in review.Blockers)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"· {blocker}",
                Classes = { "shell-caption" },
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (review.Losses.Count > 0)
        {
            var ack = new CheckBox { Content = "I accept the loss of the listed unspent balances." };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(ack, "sr6-finalize-accept-loss");
            ack.IsCheckedChanged += (_, _) =>
                FinishButton.IsEnabled = !_finalizeBusy && !_confirmationDispatched && review.CanFinalize && ack.IsChecked == true;
            _lossAcknowledgement = ack;
            panel.Children.Add(ack);
        }
        else
        {
            _lossAcknowledgement = null;
        }

        StepContentHost.Content = panel;
        GuidanceText.Text = review.CanFinalize
            ? "Confirming finalizes the draft and transitions the workspace to the career view."
            : "The Core authority lists blockers above; every one must clear before the career transition can run.";
        FinishButton.IsVisible = true;
        FinishButton.IsEnabled = review.CanFinalize && (review.Losses.Count == 0 || _lossAcknowledgement?.IsChecked == true);
        NextButton.IsEnabled = false;
        UpdateFooterForDirtySelection();
    }

    private void RenderFoundationStep()
    {
        ActiveStepTitle.Text = "Foundation - metatype and talent";
        Sr6CreationFoundationState foundation = _state!.Foundation;
        var panel = new StackPanel { Spacing = 10 };

        panel.Children.Add(new TextBlock
        {
            Classes = { "shell-caption" },
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
            Text = $"Build method: {foundation.BuildMethod}. Choose a metatype and a talent; the rules authority previews budgets before anything is applied.",
            // automation id set after construction
        });

        panel.Children.Add(new TextBlock { Text = "Metatype" });
        var metatypeList = new ListBox
        {
            ItemsSource = foundation.Metatypes.Select(m => m.Id).ToList(),
            SelectedItem = CurrentMetatypeId,
            // automation id set after construction
            MaxHeight = 160,
        };
        DesktopShellTheme.ApplyShellListBoxTheme(metatypeList);
        metatypeList.SelectionChanged += (_, _) =>
        {
            CurrentMetatypeId = metatypeList.SelectedItem as string;
            _preparedPreview = null;
            _confirmedPreviewDigest = null;
            UpdateFooterForDirtySelection();
        };
        panel.Children.Add(metatypeList);

        panel.Children.Add(new TextBlock { Text = "Talent" });
        var talentList = new ListBox
        {
            ItemsSource = foundation.Talents.Select(t => t.Id).ToList(),
            SelectedItem = CurrentTalentId,
            // automation id set after construction
            MaxHeight = 160,
        };
        DesktopShellTheme.ApplyShellListBoxTheme(talentList);
        talentList.SelectionChanged += (_, _) =>
        {
            CurrentTalentId = talentList.SelectedItem as string;
            _preparedPreview = null;
            _confirmedPreviewDigest = null;
            UpdateFooterForDirtySelection();
        };
        panel.Children.Add(talentList);

        StepContentHost.Content = panel;
        GuidanceText.Text = "Foundation choices set the metatype and talent. The preview applies the priority budget from the Core rules authority; nothing is written until you confirm on the final step.";
        UpdateFooterForDirtySelection();
    }

    private void RenderAttributesStep()
    {
        ActiveStepTitle.Text = "Attributes";
        Sr6CreationFoundationState foundation = _state!.Foundation;
        var panel = new StackPanel { Spacing = 10 };

        if (foundation.AttributeOptions is not { } options || options.Count == 0)
        {
            panel.Children.Add(new TextBlock
            {
                Classes = { "shell-caption" },
                TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                Text = "The rules authority has not published attribute options for this foundation yet. Review the foundation choices first. Attribute allocation requires a saved foundation; reopen the wizard after confirming it.",
            });
            StepContentHost.Content = panel;
            NextButton.IsEnabled = true;
            FinishButton.IsVisible = false;
            return;
        }

        panel.Children.Add(new TextBlock
        {
            Classes = { "shell-caption" },
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
            Text = "Distribute attribute points and adjustment points. The preview validates limits and the remaining budget on every call.",
        });

        var headings = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,*,Auto"), ColumnSpacing = 8 };
        var pointsHeading = new TextBlock { Text = "Attribute points" };
        var adjustmentHeading = new TextBlock { Text = "Adjustment points" };
        Grid.SetColumn(pointsHeading, 1);
        Grid.SetColumn(adjustmentHeading, 2);
        headings.Children.Add(pointsHeading);
        headings.Children.Add(adjustmentHeading);
        // Gen7: per-editor input style. The controller restored slider access for
        // SR6 attribute points/adjustments, so sliders are the default here; the
        // Chummer5a pickers stay one toggle away. Both tracks bind the SAME
        // NumericUpDown, so a style switch keeps the draft value by construction.
        var attributeStyleToggle = new ToggleSwitch
        {
            Content = "Sliders",
            IsChecked = _attributeUseSliderTracks,
            VerticalAlignment = global::Avalonia.Layout.VerticalAlignment.Center,
        };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(attributeStyleToggle, "sr6-attribute-input-style-slider");
        Grid.SetColumn(attributeStyleToggle, 3);
        headings.Children.Add(attributeStyleToggle);
        panel.Children.Add(headings);
        attributeStyleToggle.IsCheckedChanged += (_, _) =>
        {
            _attributeUseSliderTracks = attributeStyleToggle.IsChecked == true;
            // Re-render re-seeds every track from CurrentSpendFor, which reads the
            // live inputs first, so the draft value crosses the style switch.
            RenderAttributesStep();
        };

        var spends = new List<(string AttributeId, NumericUpDown Points, NumericUpDown Adjustment)>();
        foreach (Sr6CreationAttributeOption option in options)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*,*"), ColumnSpacing = 8 };
            row.Children.Add(new TextBlock
            {
                Text = option.AttributeId,
                VerticalAlignment = VerticalAlignment.Center,
            });
            var pointsInput = new NumericUpDown
            {
                Minimum = 0,
                Maximum = option.Maximum,
                Value = CurrentSpendFor(option.AttributeId).AttributePoints,
                Increment = 1,
                MinWidth = 80,
            };
            DesktopShellTheme.ApplyShellNumericUpDownTheme(pointsInput);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(pointsInput, $"sr6-attribute-{option.AttributeId}-points");
            var adjustmentInput = new NumericUpDown
            {
                Minimum = 0,
                Maximum = option.Maximum,
                Value = CurrentSpendFor(option.AttributeId).AdjustmentPoints,
                Increment = 1,
                IsEnabled = option.AllowsAdjustmentPoints,
                MinWidth = 80,
            };
            DesktopShellTheme.ApplyShellNumericUpDownTheme(adjustmentInput);
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(adjustmentInput, $"sr6-attribute-{option.AttributeId}-adjustment");
            pointsInput.ValueChanged += (_, _) =>
            {
                _preparedPreview = null;
                _confirmedPreviewDigest = null;
                UpdateFooterForDirtySelection();
            };
            adjustmentInput.ValueChanged += (_, _) =>
            {
                _preparedPreview = null;
                _confirmedPreviewDigest = null;
                UpdateFooterForDirtySelection();
            };
            Control pointsTrack = _attributeUseSliderTracks
                ? CreationAllocationSlider.WithExactInput(pointsInput,
                    $"sr6-attribute-{option.AttributeId}-points-slider", option.AttributeId + " attribute points")
                : CreationAllocationComboBox.WithExactInput(pointsInput,
                    $"sr6-attribute-{option.AttributeId}-points-picker", option.AttributeId + " attribute points");
            Control adjustmentTrack = _attributeUseSliderTracks
                ? CreationAllocationSlider.WithExactInput(adjustmentInput,
                    $"sr6-attribute-{option.AttributeId}-adjustment-slider", option.AttributeId + " adjustment points")
                : CreationAllocationComboBox.WithExactInput(adjustmentInput,
                    $"sr6-attribute-{option.AttributeId}-adjustment-picker", option.AttributeId + " adjustment points");
            Grid.SetColumn(pointsTrack, 1);
            Grid.SetColumn(adjustmentTrack, 2);
            row.Children.Add(pointsTrack);
            row.Children.Add(adjustmentTrack);
            spends.Add((option.AttributeId, pointsInput, adjustmentInput));
            panel.Children.Add(row);
        }

        _attributeInputs = spends;
        StepContentHost.Content = panel;
        GuidanceText.Text = "Attribute points raise the base value; adjustment points move the final value within the metatype range. The preview rejects over-budget combinations without writing anything.";
        UpdateFooterForDirtySelection();
    }

    // Gen7: SR6 attribute editor input style. Sliders are the default (restored
    // per controller review 7444904525); the Chummer5a pickers remain available.
    private bool _attributeUseSliderTracks = true;

    // Gen7: SR6 skill editor input style. Pickers stay the default (Chummer5a
    // layout); sliders remain one toggle away.
    private bool _skillUseSliderTracks;

    private List<(string AttributeId, NumericUpDown Points, NumericUpDown Adjustment)>? _attributeInputs;

    private void RenderConfirmStep()
    {
        ActiveStepTitle.Text = "Review & Confirm";
        var panel = new StackPanel { Spacing = 10 };

        if (_preparedPreview is not { } preview)
        {
            var noPreviewNote = new TextBlock
            {
            Classes = { "shell-caption" },
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
            Text = "No preview is held. Go back and let the rules authority build a preview from your selections before confirming.",
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(noPreviewNote, "sr6-confirm-no-preview");
        panel.Children.Add(noPreviewNote);
            StepContentHost.Content = panel;
            FinishButton.IsVisible = false;
            NextButton.IsEnabled = false;
            return;
        }

        var confirmSummary = new TextBlock
        {
            Text = "The preview below was minted by the rules authority. Confirming applies it to the draft as a committed decision.",
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
        };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(confirmSummary, "sr6-confirm-summary");
        panel.Children.Add(confirmSummary);
        var confirmDigest = new TextBlock
        {
            Classes = { "shell-caption" },
            Text = $"Metatype: {preview.Preview.Selection.MetatypeId}\nTalent: {preview.Preview.Selection.TalentId}\n"
                + $"Attribute points: {preview.Preview.Budget.AttributePoints}\nSkill points: {preview.Preview.Budget.SkillPoints}\n"
                + $"Resources: {preview.Preview.Budget.ResourcesNuyen:N0} nuyen\nAdjustment points: {preview.Preview.Budget.MetatypeAdjustmentPoints}\n"
                + string.Join("\n", preview.Preview.Selection.Attributes?.Allocations.Select(
                    a => $"{a.AttributeId}: {a.AttributePoints} attribute + {a.AdjustmentPoints} adjustment") ?? []),
            TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
        };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(confirmDigest, "sr6-confirm-digest");
        panel.Children.Add(confirmDigest);

        // T877 SR6 increment: the talent-matching domain (spells for magician/
        // mystic-adept/aspected-magician, complex forms for technomancer, adept
        // powers for adept/mystic-adept) gets real catalog inputs here instead of
        // silently committing the zero-spend shape. Choices edit the saved
        // foundation selection and invalidate the held preview; the ordinary
        // Prepare seam (Core Sr6CreationSpellRules / complex-form / power rules)
        // validates limits, slots and blockers exactly as before.
        // T1107 guided unlock: with no committed foundation decision the
        // Core authority has not published the domain/skill catalogs yet;
        // the zero-spend confirm is the Core-sanctioned step that mints
        // the first decision and publishes them. Say so instead of
        // rendering silent empty editors.
        if (DraftNeedsCatalogUnlock(_state!.Foundation))
        {
            var unlockBanner = new TextBlock
            {
                Classes = { "shell-caption" },
                TextWrapping = global::Avalonia.Media.TextWrapping.Wrap,
                Text = "Confirm your current choices to open the skill editor and the options available for your talent.",
            };
            global::Avalonia.Automation.AutomationProperties.SetAutomationId(unlockBanner, "sr6-confirm-unlock-banner");
            panel.Children.Add(unlockBanner);
        }
        RenderTalentDomainEditor(panel);
        RenderTraditionEditor(panel);
        RenderSkillAllocationEditor(panel);
        var confirmCheck = new CheckBox
        {
            Content = "I confirm this preview should be applied to the character draft.",
            IsChecked = string.Equals(_confirmedPreviewDigest, preview.PreviewDigest, StringComparison.Ordinal),
        };
        global::Avalonia.Automation.AutomationProperties.SetAutomationId(confirmCheck, "sr6-confirm-checkbox");
        confirmCheck.IsCheckedChanged += (_, _) =>
        {
            _confirmedPreviewDigest = confirmCheck.IsChecked == true ? preview.PreviewDigest : null;
            FinishButton.IsEnabled = _confirmedPreviewDigest is not null;
        };
        panel.Children.Add(confirmCheck);

        StepContentHost.Content = panel;
        GuidanceText.Text = "Confirm these choices once. If saving is interrupted, reopen the character to inspect the saved result.";
        FinishButton.IsVisible = true;
        FinishButton.IsEnabled = _confirmedPreviewDigest is not null;
        NextButton.IsEnabled = false;
    }

    // T1106/T1107: the Core SR6 foundation service publishes the option
    // catalogs (spells, adept powers, complex forms, tradition, skills)
    // only from the last COMMITTED foundation decision
    // (Sr6CreationFoundationRules.Load reads
    // Sr6CreationFoundationDecisions.LastOrDefault().Preview). A genuinely
    // fresh pending draft therefore carries no catalogs at all, and the
    // zero-spend confirm is the Core-sanctioned unlock that mints the
    // first decision. Detection mirrors what the editors render: nothing
    // published anywhere means the unlock is still pending.
    private static bool DraftNeedsCatalogUnlock(Sr6CreationFoundationState foundation)
        => (foundation.SpellOptions ?? []).Count == 0
            && (foundation.AdeptPowerOptions ?? []).Count == 0
            && (foundation.ComplexFormOptions ?? []).Count == 0
            && (foundation.TraditionOptions ?? []).Count == 0
            && (foundation.SkillOptions ?? []).Count == 0;

    // The acknowledgement is bound to the exact prepared preview digest the
    // user saw. Any selection change mints a new digest and voids the ack,
    // so a stale confirmation can never dispatch a preview it never saw.
    private string? _confirmedPreviewDigest;

    private string? CurrentMetatypeId { get; set; }
    private string? CurrentTalentId { get; set; }

    private Sr6CreationAttributeSpend CurrentSpendFor(string attributeId)
        => _attributeInputs?.FirstOrDefault(a => a.AttributeId == attributeId) is { } entry
            ? new Sr6CreationAttributeSpend(attributeId, (int)entry.Points.Value, (int)entry.Adjustment.Value)
            : _state?.Foundation.Selection?.Selection.Attributes?.Allocations
                .FirstOrDefault(a => a.AttributeId == attributeId)
                ?? new Sr6CreationAttributeSpend(attributeId, 0, 0);

    private void UpdateFooterForDirtySelection()
    {
        FooterStatusText.Text = _preparedPreview is null
            ? "Selections changed - the wizard will request a fresh preview from the rules authority before you can confirm."
            : "Preview held for the current selection.";
        // Any selection mutation voids the held acknowledgement digest; the Finish
        // gate binds to the same invariant so a stale ack can never stay enabled.
        if (_confirmedPreviewDigest is null)
        {
            FinishButton.IsEnabled = false;
        }
    }

    private void ShowBlockers(IReadOnlyList<string> blockers, string outcome)
    {
        string detail = blockers.Count == 0
            ? outcome
            : string.Join(", ", blockers);
        AuthorityStatusText.Text = $"The rules authority returned '{outcome}' ({detail}).";
        FooterStatusText.Text = "Character creation is blocked until the authority reports success.";
    }

    private void BackButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeStepIndex > 0)
        {
            _activeStepIndex--;
            RenderActiveStep();
        }
    }

    private void NextButton_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeStepIndex >= StepIds.Count - 1)
        {
            return;
        }

        // Collect all pages before asking Core to validate the complete selection.
        if (!RequireCurrentContext() || (_activeStepIndex == 2 && !EnsurePreviewHeld()))
            return;

        _activeStepIndex++;
        RenderActiveStep();
    }

    private void FinishButton_Click(object? sender, RoutedEventArgs e)
    {
        bool ctx = RequireCurrentContext();
        if (!ctx || _confirmationDispatched) return;
        if (ActiveStepId == "finalize")
        {
            RunFinalization();
            return;
        }

        if (_preparedPreview is null
            || !string.Equals(_confirmedPreviewDigest, _preparedPreview.PreviewDigest, StringComparison.Ordinal))
        {
            return;
        }

        _confirmationDispatched = true;
        FinishButton.IsEnabled = false;
        Sr6CreationFoundationInteractionConfirmResult result;
        try
        {
            result = _presenter.Confirm(
            _overview,
            new Sr6CreationFoundationInteractionConfirmation(
                _preparedPreview,
                _preparedPreview.PreviewDigest,
                _operationId,
                ExplicitlyConfirmed: true));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AuthorityStatusText.Text = "The save outcome could not be verified. Close this window and reopen the character to inspect the saved result before making another change.";
            BackButton.IsEnabled = NextButton.IsEnabled = FinishButton.IsEnabled = false;
            return;
        }
        _lastOutcome = result.Outcome;
        if (result.Outcome != CharacterCreationFoundationOutcomes.Success
            || result.Commit is null)
        {
            // A dispatched mutation must be inspected, not resent under a new identity.
            _confirmedPreviewDigest = null;
            if (result.Commit is not null
                && result.Blockers.Contains(Sr6CreationFoundationInteractionBlockers.RefreshAuthorityRequired))
            {
                // The commit IS durable (receipt verified against the operation
                // identity); only the post-commit refresh failed. Preserve the
                // saved outcome instead of reporting a total save failure.
                _state = result.RefreshedState ?? _state;
                ShowBlockers(result.Blockers, CharacterCreationFoundationOutcomes.Success);
                BackButton.IsEnabled = NextButton.IsEnabled = FinishButton.IsEnabled = false;
                FooterStatusText.Text = "Saved; the post-save refresh failed. Close and reopen the character to load the saved result before another change.";
                return;
            }
            ShowBlockers(result.Blockers, result.Outcome);
            if (result.Commit is not null
                && (result.Blockers.Contains(Sr6CreationFoundationInteractionBlockers.ReceiptMismatch)
                    || result.Blockers.Contains(Sr6CreationFoundationInteractionBlockers.RefreshAuthorityRequired)))
            {
            }
            if (result.RefreshedState is not null)
            {
                _state = result.RefreshedState;
            }
            BackButton.IsEnabled = NextButton.IsEnabled = FinishButton.IsEnabled = false;
            FooterStatusText.Text = "Close and reopen the character to check the saved result before another change.";
            return;
        }

        if (result.RefreshedState is not null)
        {
            _state = result.RefreshedState;
        }

        _preparedPreview = null;
        _confirmedPreviewDigest = null;
        _operationId = Guid.NewGuid();
        _confirmationDispatched = false;
        FooterStatusText.Text = "Foundation committed. The final step reviews the whole draft and performs the one-way career transition.";
        _activeStepIndex = StepIds.ToList().IndexOf("finalize");
        RenderActiveStep();
    }

    private void RunFinalization()
    {
        if (!RequireCurrentContext() || _confirmationDispatched || _finalizeBusy || _finalizationReview is not { } review)
        {
            Console.Error.WriteLine($"[T505FIN] guard1: ctx={!RequireCurrentContext()} dispatched={_confirmationDispatched} busy={_finalizeBusy} review={(_finalizationReview is null ? "null" : "set")}");
            return;
        }

        if (!review.CanFinalize
            || (review.Losses.Count > 0 && _lossAcknowledgement?.IsChecked != true))
        {
            Console.Error.WriteLine($"[T505FIN] guard2: canFinalize={review.CanFinalize} losses={review.Losses.Count} ackChecked={_lossAcknowledgement?.IsChecked.ToString() ?? "null"}");
            return;
        }

        _finalizeBusy = true;
        _confirmationDispatched = true;
        FinishButton.IsEnabled = false;
        try
        {
            Sr6CreationFinalizationInteractionConfirmResult result =
                _presenter.ConfirmFinalization(_overview, review, acceptUnspentLoss: review.Losses.Count > 0);
            if (result.Outcome != CharacterCreationFoundationOutcomes.Success || result.Commit is null)
            {
                ShowBlockers(result.Blockers, result.Outcome);
                FooterStatusText.Text = "Reopen the character to check the saved result before another finalization.";
                return;
            }

            FooterStatusText.Text = "Finalized. The workspace transitions to the career view.";
            Finalized = true;
            Close(true);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            AuthorityStatusText.Text = "The finalization outcome could not be verified. Reopen the character to inspect the saved result.";
        }
        finally
        {
            _finalizeBusy = false;
            if (!Finalized)
            {
                BackButton.IsEnabled = NextButton.IsEnabled = FinishButton.IsEnabled = false;
            }
        }
    }

    public bool Finalized { get; private set; }

    private bool EnsurePreviewHeld()
    {
        if (!RequireCurrentContext()) return false;
        if (_state is null)
        {
            return false;
        }

        if (_preparedPreview is not null)
        {
            return true;
        }

        // Core's finalization review requires every draft domain to be saved, so a fresh
        // draft must commit valid empty shapes for the domains this bounded editor does
        // not surface: zero spends are the honest "declined to spend" state, and their
        // remainder is acknowledged as an unspent loss at the finalize step.
        var savedSelection = _state.Foundation.Selection?.Selection;
        var selection = (savedSelection
            ?? new Sr6CreationFoundationSelection(string.Empty, string.Empty, [])) with
        {
            MetatypeId = CurrentMetatypeId ?? string.Empty,
            TalentId = CurrentTalentId ?? string.Empty,
            Assignments = BuildPriorityAssignments(),
            Attributes = BuildAttributeSelection() ?? savedSelection?.Attributes ?? DefaultAttributeSelection(),
            Skills = savedSelection?.Skills ?? DefaultSkillSelection(),
            Knowledge = savedSelection?.Knowledge ?? DefaultKnowledgeSelection(),
            Karma = savedSelection?.Karma ?? DefaultKarmaSelection(),
            Contacts = savedSelection?.Contacts ?? new Sr6CreationContactSelection([]),
            Gear = savedSelection?.Gear ?? new Sr6CreationGearSelection([]),
            Lifestyle = savedSelection?.Lifestyle ?? new Sr6CreationLifestyleSelection("street", 1),
            // The talent-dependent domains must also be saved for Core's finalization
            // review (Sr6CreationDraftSummaryRules marks missing talent/spells/forms
            // steps as incomplete). A zero power-point budget and empty catalog lists
            // are the honest "declined to spend" shapes; their remainders surface as
            // acknowledged unspent losses at the finalize step. Only the domain that
            // matches the chosen talent is committed: Core's preview evaluation
            // rejects a domain that requires a different talent class.
            TalentAllocation = savedSelection?.TalentAllocation ?? new Sr6CreationTalentSelection(0),
            AdeptPowers = savedSelection?.AdeptPowers ?? (CurrentTalentId is "adept" or "mystic-adept"
                ? new Sr6CreationAdeptPowerSelection([]) : null),
            Spells = savedSelection?.Spells ?? (CurrentTalentId is "magician" or "mystic-adept" or "aspected-magician"
                ? new Sr6CreationSpellSelection([]) : null),
            ComplexForms = savedSelection?.ComplexForms ?? (CurrentTalentId == "technomancer"
                ? new Sr6CreationComplexFormSelection([]) : null),
            PointBuy = IsPointBuy(_state!.Foundation.BuildMethod) ? BuildPointBuySelection() : null,
        };

        Sr6CreationFoundationInteractionPrepareResult result;
        try
        {
            result = _presenter.Prepare(_overview, selection);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _lastOutcome = CharacterCreationFoundationOutcomes.Invalid;
            ShowBlockers(
                ["sr6-creation-foundation-store-read-failed"],
                CharacterCreationFoundationOutcomes.Invalid);
            return false;
        }
        _lastOutcome = result.Outcome;
        if (result.Outcome != CharacterCreationFoundationOutcomes.Success
            || result.PreparedPreview is null)
        {
            ShowBlockers(result.Blockers, result.Outcome);
            return false;
        }

        _preparedPreview = result.PreparedPreview;
        _operationId = Guid.NewGuid();
        UpdateFooterForDirtySelection();
        return true;
    }

    private Sr6CreationAttributeSelection? BuildAttributeSelection()
    {
        if (_attributeInputs is not { } inputs || inputs.Count == 0)
        {
            return null;
        }

        return new Sr6CreationAttributeSelection(
            inputs.Select(a => new Sr6CreationAttributeSpend(
                a.AttributeId,
                (int)a.Points.Value,
                (int)a.Adjustment.Value)).ToList());
    }

    // Zero-cost defaults that satisfy Core's complete-set freeze validators
    // (Sr6CreationFoundationIntegrity): every domain saved, nothing spent.
    private static Sr6CreationAttributeSelection DefaultAttributeSelection()
        => new(Sr6CreationAttributeIds.Ordered
            .Select(id => new Sr6CreationAttributeSpend(id, 0, 0)).ToList());

    private static Sr6CreationSkillSelection DefaultSkillSelection() => new([]);

    private static Sr6CreationKnowledgeSelection DefaultKnowledgeSelection() => new("English", [], []);

    private static Sr6CreationKarmaSelection DefaultKarmaSelection() => new([], [], 0);

    public bool Committed { get; private set; }

    private void Close(bool committed)
    {
        Committed = committed;
        Close();
    }
}
