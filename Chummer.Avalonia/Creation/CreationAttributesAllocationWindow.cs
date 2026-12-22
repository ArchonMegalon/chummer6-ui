using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Chummer.Contracts.Characters;
using Chummer.Presentation.Overview;

namespace Chummer.Avalonia.Creation
{
    /// <summary>
    /// Modal attributes-allocation editor for the desktop creation wizard. Presents
    /// every authoritative attribute row with EXACTLY ONE visible rating slider per
    /// adjustable attribute (no plus/minus steppers) plus a page-level funding
    /// selector (Priority / Karma radio pair) that chooses which pool the single
    /// slider adjusts. The unfunded pool's allocation is preserved untouched and
    /// never charged implicitly; costs stay in the quiet footer. Re-previews through
    /// Core on every change
    /// (<see cref="CharacterCreationAttributesInteractionPresenter.Prepare"/>), and
    /// confirms only after an explicit click bound to the original character,
    /// account and revision. Core owns the resulting ratings and costs.
    /// Gen29 revision (controller comments 7949481261 + 7949167432): one visible
    /// slider per attribute, total; a single shared Priority/Karma selection for
    /// the page; keep the other pool intact when changing the selected one;
    /// honor Core min/max; preserve existing splits; never silently spend Karma.
    /// </summary>
    public sealed class CreationAttributesAllocationWindow : Window
    {
        public const string AllocateButtonAutomationId = "creation-attributes-allocate-confirm";
        public const string CancelButtonAutomationId = "creation-attributes-cancel";
        public const string RowAutomationIdPrefix = "creation-attributes-row-";
        public const string PriorityValueAutomationIdPrefix = "creation-attributes-priority-value-";
        public const string KarmaValueAutomationIdPrefix = "creation-attributes-karma-value-";
        public const string SliderAutomationIdPrefix = "creation-attributes-slider-";
        public const string FundingPriorityAutomationId = "creation-attributes-funding-priority";
        public const string FundingKarmaAutomationId = "creation-attributes-funding-karma";
        public const string FundingSelectionCaptionAutomationId = "creation-attributes-funding-selection";
        public const string ProjectionAutomationIdPrefix = "creation-attributes-projection-";

        private readonly CharacterCreationAttributesInteractionPresenter _presenter;
        private readonly Func<CharacterOverviewState> _overview;
        private readonly List<RowControls> _rows = new();
        private readonly Dictionary<string, int> _priority = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _karma = new(StringComparer.Ordinal);

        private readonly TextBlock _budgetSummary;
        private readonly TextBlock _previewCaption;
        private readonly TextBlock _statusCaption;
        private readonly Button _confirmButton;
        private CharacterCreationAttributesPreparedPreview? _prepared;
        private string _fundingPool = "priority";
        private TextBlock _fundingCaption = null!;
        private RadioButton _priorityPoolButton = null!;
        private RadioButton _karmaPoolButton = null!;

        /// <summary>True when Core accepted the final confirm.</summary>
        public bool Confirmed { get; private set; }

        /// <summary>Last interaction status, mirrored to the wizard status line.</summary>
        public string Status { get; private set; } = "Attributes loaded.";

        /// <summary>The refreshed interaction state after a confirmed apply.</summary>
        public CharacterCreationAttributesInteractionState? State { get; private set; }

        private sealed class RowControls
        {
            public RowControls(
                string attributeId,
                Slider slider,
                TextBlock priorityValue,
                TextBlock karmaValue,
                TextBlock projection)
            {
                AttributeId = attributeId;
                Slider = slider;
                PriorityValue = priorityValue;
                KarmaValue = karmaValue;
                Projection = projection;
            }

            public string AttributeId { get; }
            public Slider Slider { get; }
            public TextBlock PriorityValue { get; }
            public TextBlock KarmaValue { get; }
            public TextBlock Projection { get; }
        }

        public CreationAttributesAllocationWindow(
            CharacterCreationAttributesInteractionPresenter presenter,
            CharacterCreationAttributesInteractionState state,
            Func<CharacterOverviewState> overview)
        {
            _presenter = presenter;
            _overview = overview;
            if (!presenter.IsCurrentContext(overview()))
                throw new InvalidOperationException("The character or account changed. Reload before opening Attributes.");
            Title = "Allocate Attributes";
            Width = 660;
            Height = 560;
            CanResize = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var scroll = new ScrollViewer { Padding = new Thickness(16) };
            var panel = new StackPanel { Spacing = 10 };
            scroll.Content = panel;
            Content = scroll;

            panel.Children.Add(Caption(
                "One rating slider per attribute. The funding selector chooses which pool the slider adjusts; the unfunded pool's allocation is preserved and never charged implicitly."));
            _budgetSummary = Caption(string.Empty);
            _previewCaption = Caption(string.Empty);
            panel.Children.Add(_budgetSummary);
            panel.Children.Add(_previewCaption);

            // Page-level funding selector (gen29 revision): one shared Priority/Karma
            // selection for the page. Switching pools never writes to the other pool.
            var fundingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            _fundingCaption = new TextBlock
            {
                Text = "Funding pool: Priority points",
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAutomationId(_fundingCaption, FundingSelectionCaptionAutomationId);
            _priorityPoolButton = new RadioButton { Content = "Priority points", GroupName = "creation-attributes-funding" };
            AutomationProperties.SetAutomationId(_priorityPoolButton, FundingPriorityAutomationId);
            AutomationProperties.SetName(_priorityPoolButton, "Fund with priority points");
            _karmaPoolButton = new RadioButton { Content = "Karma levels", GroupName = "creation-attributes-funding" };
            AutomationProperties.SetAutomationId(_karmaPoolButton, FundingKarmaAutomationId);
            AutomationProperties.SetName(_karmaPoolButton, "Fund with Karma levels");
            _priorityPoolButton.IsChecked = true;
            _priorityPoolButton.Click += (_, _) => SelectFundingPool("priority");
            _karmaPoolButton.Click += (_, _) => SelectFundingPool("karma");
            fundingRow.Children.Add(_fundingCaption);
            fundingRow.Children.Add(_priorityPoolButton);
            fundingRow.Children.Add(_karmaPoolButton);
            panel.Children.Add(fundingRow);
            panel.Children.Add(new Separator());

            // Chummer5a layout: the column labels live in a single header row
            // above the allocation rows instead of per-row captions.
            var columnHeader = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("96,*,34,34"), ColumnSpacing = 4 };
            var sliderHeader = new TextBlock { Text = "Rating (selected pool)", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(sliderHeader, 1);
            var priorityHeader = new TextBlock { Text = "Priority", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(priorityHeader, 2);
            var karmaHeader = new TextBlock { Text = "Karma", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(karmaHeader, 3);
            columnHeader.Children.Add(sliderHeader);
            columnHeader.Children.Add(priorityHeader);
            columnHeader.Children.Add(karmaHeader);
            panel.Children.Add(columnHeader);

            if (state.Attributes.Count == 0)
            {
                panel.Children.Add(Caption("No authoritative attribute rows are available for this workspace."));
            }

            foreach (CharacterCreationAttributeProjection row in state.Attributes)
            {
                if (state.PendingDraft is { } draft)
                {
                    CharacterCreationAttributeAllocation? existing = draft.Allocations
                        .FirstOrDefault(a => string.Equals(a.AttributeId, row.AttributeId, StringComparison.Ordinal));
                    if (existing is not null)
                    {
                        _priority[row.AttributeId] = existing.PriorityPoints;
                        _karma[row.AttributeId] = existing.KarmaLevels;
                    }
                }

                _priority.TryAdd(row.AttributeId, 0);
                _karma.TryAdd(row.AttributeId, 0);
                panel.Children.Add(BuildRow(row, state));
            }

            panel.Children.Add(new Separator());
            _statusCaption = Caption(string.Empty);
            panel.Children.Add(_statusCaption);
            _confirmButton = new Button
            {
                Content = "Confirm allocation",
                IsEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(_confirmButton, AllocateButtonAutomationId);
            _confirmButton.Click += OnConfirmClicked;
            panel.Children.Add(_confirmButton);
            var cancelButton = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetAutomationId(cancelButton, CancelButtonAutomationId);
            cancelButton.Click += (_, _) => Close();
            panel.Children.Add(cancelButton);

            SetStatus(string.Empty);
            Reprepare();
        }

        private Control BuildRow(CharacterCreationAttributeProjection row, CharacterCreationAttributesInteractionState state)
        {
            _ = state;
            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("96,*,34,34"), ColumnSpacing = 4 };
            var name = new TextBlock
            {
                Text = row.AttributeId,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(name, 0);

            // ONE visible rating slider per row (gen29 revision): it adjusts the
            // currently selected funding pool only.
            int maxLevels = Math.Max(0, row.Maximum - row.Minimum);
            var slider = CreationAllocationSlider.Create(
                SliderAutomationIdPrefix + row.AttributeId,
                row.AttributeId + " priority points",
                maxLevels,
                SelectedAllocation(row.AttributeId),
                row.IsEnabled);
            slider.ValueChanged += (_, _) => Adjust(row, (int)Math.Round(slider.Value) - SelectedAllocation(row.AttributeId));

            var priorityValue = new TextBlock
            {
                Text = _priority[row.AttributeId].ToString(CultureInfo.InvariantCulture),
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 34,
                TextAlignment = TextAlignment.Center,
            };
            AutomationProperties.SetAutomationId(priorityValue, PriorityValueAutomationIdPrefix + row.AttributeId);
            AutomationProperties.SetName(priorityValue, row.AttributeId + " priority points");
            Grid.SetColumn(priorityValue, 2);

            var karmaValue = new TextBlock
            {
                Text = _karma[row.AttributeId].ToString(CultureInfo.InvariantCulture),
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 34,
                TextAlignment = TextAlignment.Center,
            };
            AutomationProperties.SetAutomationId(karmaValue, KarmaValueAutomationIdPrefix + row.AttributeId);
            AutomationProperties.SetName(karmaValue, row.AttributeId + " Karma levels");
            Grid.SetColumn(karmaValue, 3);

            grid.Children.Add(name);
            Grid.SetColumn(slider, 1);
            grid.Children.Add(slider);
            grid.Children.Add(priorityValue);
            grid.Children.Add(karmaValue);

            var wrapper = new StackPanel { Spacing = 2 };
            wrapper.Children.Add(grid);
            var projection = Caption(DescribeProjection(row));
            AutomationProperties.SetAutomationId(projection, ProjectionAutomationIdPrefix + row.AttributeId);
            wrapper.Children.Add(projection);
            if (!row.IsEnabled && row.DisableReasons.Count > 0)
                wrapper.Children.Add(Caption("Disabled: " + string.Join(", ", row.DisableReasons)));
            _rows.Add(new RowControls(row.AttributeId, slider, priorityValue, karmaValue, projection));
            return wrapper;
        }

        private void Adjust(CharacterCreationAttributeProjection row, int delta)
        {
            if (delta == 0)
                return;
            var pool = _fundingPool == "priority" ? _priority : _karma;
            int maxLevels = Math.Max(0, row.Maximum - row.Minimum);
            int next = Math.Clamp(pool[row.AttributeId] + delta, 0, maxLevels);
            if (next == pool[row.AttributeId])
                return;
            pool[row.AttributeId] = next;
            Reprepare();
        }

        private int SelectedAllocation(string attributeId)
            => _fundingPool == "priority" ? _priority[attributeId] : _karma[attributeId];

        private void SelectFundingPool(string pool)
        {
            if (_fundingPool == pool)
                return;
            // Switching pools must never write to the other pool: the unfunded
            // pool's allocation is preserved untouched (no implicit Karma charge).
            _fundingPool = pool;
            _priorityPoolButton.IsChecked = pool == "priority";
            _karmaPoolButton.IsChecked = pool == "karma";
            _fundingCaption.Text = pool == "priority"
                ? "Funding pool: Priority points"
                : "Funding pool: Karma levels";
            foreach (RowControls row in _rows)
            {
                AutomationProperties.SetName(
                    row.Slider, row.AttributeId + (pool == "priority" ? " priority points" : " Karma levels"));
            }
            SetStatus(pool == "karma"
                ? "Funding with Karma levels. Priority allocations are preserved; Karma is charged only by explicit slider moves."
                : "Funding with priority points. Karma allocations are preserved.");
            Reprepare();
        }

        /// <summary>Previews the current allocation through Core and refreshes the summary.</summary>
        private void Reprepare()
        {
            if (!RequireCurrentContext())
                return;
            foreach (RowControls row in _rows)
            {
                row.PriorityValue.Text = _priority[row.AttributeId].ToString(CultureInfo.InvariantCulture);
                row.KarmaValue.Text = _karma[row.AttributeId].ToString(CultureInfo.InvariantCulture);
                int selected = SelectedAllocation(row.AttributeId);
                if (Math.Round(row.Slider.Value) != selected)
                {
                    row.Slider.Value = selected;
                }
            }

            CharacterOverviewState overview = _overview();
            List<CharacterCreationAttributeAllocation> allocations = BuildAllocations();
            CharacterCreationAttributesInteractionPrepareResult prepared = _presenter.Prepare(overview, allocations);
            if (prepared is not { Outcome: "ok", PreparedPreview: { } preview })
            {
                _prepared = null;
                _confirmButton.IsEnabled = false;
                _budgetSummary.Text = string.Empty;
                _previewCaption.Text = string.Empty;
                SetStatus("Preview failed: " + (prepared.Error ?? prepared.Outcome));
                return;
            }

            _prepared = preview;
            foreach (RowControls row in _rows)
            {
                CharacterCreationAttributeProjection? projected = preview.Attributes
                    .SingleOrDefault(value => value.AttributeId == row.AttributeId);
                row.Projection.Text = projected is null ? "No current preview is available." : DescribeProjection(projected);
            }
            _budgetSummary.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Priority points {0}/{1} (left {2}) · special points {3}/{4} (left {5}) · karma {6}/{7} (left {8})",
                preview.NormalPointBudget.Used, preview.NormalPointBudget.Total, preview.NormalPointBudget.Remaining,
                preview.SpecialPointBudget.Used, preview.SpecialPointBudget.Total, preview.SpecialPointBudget.Remaining,
                preview.CreationKarmaBudget.Used, preview.CreationKarmaBudget.Total, preview.CreationKarmaBudget.Remaining);
            _previewCaption.Text = preview.Blockers.Count > 0
                ? "Preview blockers: " + string.Join(", ", preview.Blockers)
                : "Preview " + preview.PreviewDigest[..Math.Min(12, preview.PreviewDigest.Length)]
                    + (preview.RequiresExplicitConfirmation ? " · explicit confirmation required" : string.Empty);
            _confirmButton.IsEnabled = preview.CanConfirm;
            SetStatus(preview.CanConfirm
                ? "Preview accepted. Confirm to apply this allocation."
                : "Blocked: " + string.Join(", ", preview.Blockers));
        }

        private List<CharacterCreationAttributeAllocation> BuildAllocations()
        {
            return _priority
                .Select(kv => new CharacterCreationAttributeAllocation(
                    kv.Key, kv.Value, _karma.GetValueOrDefault(kv.Key)))
                .ToList();
        }

        private void OnConfirmClicked(object? sender, EventArgs e)
        {
            if (!RequireCurrentContext() || _prepared is not { } prepared || !prepared.CanConfirm)
                return;

            var confirmation = new CharacterCreationAttributesConfirmation(
                BuildAllocations(), prepared.PreviewDigest, ExplicitlyConfirmed: true);
            CharacterOverviewState overview = _overview();
            CharacterCreationAttributesInteractionConfirmResult result = _presenter.Confirm(overview, confirmation);
            if (result is { Outcome: "ok", State: { } state })
            {
                Confirmed = true;
                State = state;
                Status = "Attributes confirmed.";
                Close();
                return;
            }

            SetStatus("Confirm failed: " + (result.Error ?? result.Outcome));
            _prepared = null;
            _confirmButton.IsEnabled = false;
        }

        private bool RequireCurrentContext()
        {
            if (_presenter.IsCurrentContext(_overview()))
                return true;
            _prepared = null;
            _confirmButton.IsEnabled = false;
            Status = "The character or account changed. Reload before editing Attributes.";
            Content = Caption(Status);
            Close();
            return false;
        }

        public void InvalidateIfContextChanged() => RequireCurrentContext();

        private static string DescribeProjection(CharacterCreationAttributeProjection row)
            => string.Format(CultureInfo.InvariantCulture,
                "Result {0} · range {1}-{2} · priority cost {3} · karma cost {4}",
                row.Current, row.Minimum, row.Maximum, row.PriorityPointCost, row.KarmaCost);

        private void SetStatus(string message)
        {
            Status = string.IsNullOrWhiteSpace(message) ? Status : message;
            _statusCaption.Text = Status;
        }

        private static TextBlock Caption(string text) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.85,
        };
    }
}
