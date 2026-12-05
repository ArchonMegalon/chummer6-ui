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
    /// Modal skills-allocation editor for the desktop creation wizard. Presents
    /// every authoritative skill and skill-group row with Chummer5a-style
    /// rating combo-box value pickers, re-previews through Core on every change
    /// (<see cref="CharacterCreationSkillsInteractionPresenter.Prepare"/>), and
    /// confirms only after an explicit click; the fresh overview is re-captured
    /// at confirm time so a stale binding cannot be confirmed (Chain-B discipline).
    /// </summary>
    public sealed class CreationSkillsAllocationWindow : Window
    {
        public const string ConfirmButtonAutomationId = "creation-skills-allocate-confirm";
        public const string CancelButtonAutomationId = "creation-skills-cancel";
        public const string SkillRowAutomationIdPrefix = "creation-skills-row-";
        public const string StyleToggleAutomationId = "creation-skills-input-style-slider";
        public const string SkillUpAutomationIdPrefix = "creation-skills-up-";
        public const string SkillDownAutomationIdPrefix = "creation-skills-down-";
        public const string GroupUpAutomationIdPrefix = "creation-skills-group-up-";
        public const string GroupDownAutomationIdPrefix = "creation-skills-group-down-";

        private readonly CharacterCreationSkillsInteractionPresenter _presenter;
        private readonly Func<CharacterOverviewState> _overview;
        private readonly List<SkillRowControls> _skillRows = new();
        private readonly List<GroupRowControls> _groupRows = new();
        private readonly Dictionary<string, int> _skillRatings = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _groupRatings = new(StringComparer.Ordinal);

        private readonly TextBlock _budgetSummary;
        private readonly TextBlock _previewCaption;
        private readonly TextBlock _statusCaption;
        private readonly Button _confirmButton;
        private CharacterCreationSkillsInteractionPreparedPreview? _prepared;
        private readonly Dictionary<string, CharacterCreationSkillAllocation> _selections = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CharacterCreationSkillGroupAllocation> _groups = new(StringComparer.Ordinal);
        private CharacterCreationSkillsAuthority _authority = null!;
        private bool _useSliderTracks;

        /// <summary>True when Core accepted the final confirm.</summary>
        public bool Confirmed { get; private set; }

        internal CharacterCreationSkillsReceipt? ConfirmationReceipt { get; private set; }

        /// <summary>Last interaction status, mirrored to the wizard status line.</summary>
        public string Status { get; private set; } = "Skills loaded.";

        private sealed class SkillRowControls
        {
            public SkillRowControls(
                string skillId,
                string kind,
                bool isNativeLanguage,
                int maxRating,
                TextBlock value, TextBlock projection)
            {
                SkillId = skillId;
                Kind = kind;
                IsNativeLanguage = isNativeLanguage;
                MaxRating = maxRating;
                Value = value;
                Projection = projection;
            }

            public string SkillId { get; }
            public string Kind { get; }
            public bool IsNativeLanguage { get; }
            public int MaxRating { get; }
            public TextBlock Value { get; }
            public TextBlock Projection { get; }
        }

        private sealed class GroupRowControls
        {
            public GroupRowControls(string groupId, int maxRating, TextBlock value)
            {
                GroupId = groupId;
                MaxRating = maxRating;
                Value = value;
            }

            public string GroupId { get; }
            public int MaxRating { get; }
            public TextBlock Value { get; }
        }

        public CreationSkillsAllocationWindow(
            CharacterCreationSkillsInteractionPresenter presenter,
            CharacterCreationSkillsInteractionState state,
            Func<CharacterOverviewState> overview)
        {
            _presenter = presenter;
            _overview = overview;
            if (!presenter.IsCurrentContext(overview()))
                throw new InvalidOperationException("The character changed while skills were loading.");
            Title = "Allocate Skills";
            Width = 720;
            Height = 640;
            CanResize = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var scroll = new ScrollViewer { Padding = new Thickness(16) };
            var panel = new StackPanel { Spacing = 10 };
            scroll.Content = panel;
            Content = scroll;

            panel.Children.Add(Caption(
                "Adjust skills, specializations and native languages below. Review the resulting ratings and budgets before confirming."));
            _budgetSummary = Caption(string.Empty);
            _previewCaption = Caption(string.Empty);
            panel.Children.Add(_budgetSummary);
            panel.Children.Add(_previewCaption);
            // Gen7: per-editor input style for skill ratings. Chummer5a pickers
            // stay the default; sliders remain one toggle away. The style only
            // changes which track control renders - drafts live in _skillRatings /
            // _groups and the +/- buttons drive either track, so switching never
            // touches the saved allocation (Cancel leaves it intact either way).
            var styleToggle = new ToggleSwitch { Content = "Sliders", IsChecked = _useSliderTracks };
            AutomationProperties.SetAutomationId(styleToggle, StyleToggleAutomationId);
            panel.Children.Add(styleToggle);
            panel.Children.Add(new Separator());
            var rowsHost = new StackPanel { Spacing = 10 }; // rows live here; the style switch clears ONLY this container
            panel.Children.Add(rowsHost);

            CharacterCreationSkillsState core = state.State;
            CharacterCreationSkillsDraft? draft = core.PendingDraft;
            _authority = core.Authority;
            if (draft is not null)
            {
                foreach (var allocation in draft.Allocations) _selections.Add(allocation.SourceSkillId, allocation);
                foreach (var group in draft.GroupAllocations) _groups.Add(group.GroupId, group);
            }

            var active = new List<CharacterCreationSkillProjection>();
            var knowledge = new List<CharacterCreationSkillProjection>();
            foreach (CharacterCreationSkillProjection skill in core.Skills)
            {
                if (string.Equals(skill.Kind, "knowledge", StringComparison.OrdinalIgnoreCase))
                {
                    knowledge.Add(skill);
                }
                else
                {
                    active.Add(skill);
                }
            }

            // First-open catalog backfill: Core projects skill rows only for skills
            // that already carry an allocation, so a fresh draft rendered an empty
            // modal with no way to make the first allocation. Backfill zero-rating
            // rows from the authoritative catalog so every catalogued skill stays
            // reachable; Core's preview remains the sole authority for costs,
            // blockers and confirmation.
            var knownSkillIds = new HashSet<string>(
                core.Skills.Select(row => row.SourceSkillId), StringComparer.Ordinal);
            foreach (CharacterCreationSkillCatalogEntry entry in core.Authority.ActiveSkills)
            {
                if (knownSkillIds.Add(entry.SourceSkillId))
                {
                    active.Add(new CharacterCreationSkillProjection(
                        entry.SourceSkillId,
                        CharacterCreationSkillKinds.Active,
                        entry.Name,
                        entry.Category,
                        entry.DefaultAttribute,
                        entry.SkillGroup,
                        null,
                        null,
                        0,
                        null,
                        null,
                        false,
                        true,
                        Array.Empty<string>(),
                        entry.SourceAnchorIds));
                }
            }
            foreach (CharacterCreationSkillCatalogEntry entry in core.Authority.KnowledgeSkills)
            {
                if (knownSkillIds.Add(entry.SourceSkillId))
                {
                    knowledge.Add(new CharacterCreationSkillProjection(
                        entry.SourceSkillId,
                        CharacterCreationSkillKinds.Knowledge,
                        entry.Name,
                        entry.Category,
                        entry.DefaultAttribute,
                        entry.SkillGroup,
                        null,
                        null,
                        0,
                        null,
                        null,
                        false,
                        true,
                        Array.Empty<string>(),
                        entry.SourceAnchorIds));
                }
            }

            var groupRows = new List<CharacterCreationSkillGroupProjection>(core.SkillGroups);
            var knownGroupIds = new HashSet<string>(
                core.SkillGroups.Select(row => row.GroupId), StringComparer.Ordinal);
            foreach (CharacterCreationSkillGroupCatalogEntry entry in core.Authority.SkillGroups)
            {
                if (knownGroupIds.Add(entry.GroupId))
                {
                    groupRows.Add(new CharacterCreationSkillGroupProjection(
                        entry.GroupId,
                        entry.Name,
                        0,
                        0,
                        entry.MemberSkillSourceIds,
                        true,
                        Array.Empty<string>(),
                        entry.SourceAnchorIds));
                }
            }

            int activeMax = Math.Max(1, core.Authority.MaxActiveSkillRatingCreate);
            int knowledgeMax = Math.Max(1, core.Authority.MaxKnowledgeSkillRatingCreate);
            int groupMax = Math.Max(1, core.Authority.MaxSkillGroupRatingCreate);

            // Gen7: the three section loops run in a local function so the style
            // toggle can rebuild rows in place; row state (_skillRows/_groupRows)
            // is reset first because Build*Row registers fresh control refs.
            void BuildRows()
            {
                _skillRows.Clear();
                _groupRows.Clear();
                rowsHost.Children.Add(SectionHeader("Active skills"));
                rowsHost.Children.Add(RatingColumnHeader());
                if (active.Count == 0)
                {
                    rowsHost.Children.Add(Caption("No authoritative active-skill rows are available for this workspace."));
                }
                foreach (CharacterCreationSkillProjection row in active)
                {
                    rowsHost.Children.Add(BuildSkillRow(row, activeMax, draft));
                }

                rowsHost.Children.Add(SectionHeader("Knowledge skills"));
                rowsHost.Children.Add(RatingColumnHeader());
                if (knowledge.Count == 0)
                {
                    rowsHost.Children.Add(Caption("No authoritative knowledge-skill rows are available for this workspace."));
                }
                foreach (CharacterCreationSkillProjection row in knowledge)
                {
                    rowsHost.Children.Add(BuildSkillRow(row, knowledgeMax, draft));
                }

                rowsHost.Children.Add(SectionHeader("Skill groups"));
                rowsHost.Children.Add(RatingColumnHeader());
                if (groupRows.Count == 0)
                {
                    rowsHost.Children.Add(Caption("No authoritative skill-group rows are available for this workspace."));
                }
                foreach (CharacterCreationSkillGroupProjection row in groupRows)
                {
                    rowsHost.Children.Add(BuildGroupRow(row, groupMax, draft));
                }
            }

            BuildRows();
            styleToggle.IsCheckedChanged += (_, _) =>
            {
                _useSliderTracks = styleToggle.IsChecked == true;
                // Clear ONLY the rows container and rebuild with the other
                // track style; _skillRatings/_groups persist, so the draft
                // value crosses the switch. The trailing separator, status
                // caption and Confirm/Cancel buttons are panel children
                // outside rowsHost and must stay put.
                rowsHost.Children.Clear();
                BuildRows();
                Reprepare();
            };

            panel.Children.Add(new Separator());
            _statusCaption = Caption(string.Empty);
            panel.Children.Add(_statusCaption);
            _confirmButton = new Button
            {
                Content = "Confirm allocation",
                IsEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            AutomationProperties.SetAutomationId(_confirmButton, ConfirmButtonAutomationId);
            _confirmButton.Click += OnConfirmClicked;
            panel.Children.Add(_confirmButton);
            var cancelButton = new Button { Content = "Cancel", HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetAutomationId(cancelButton, CancelButtonAutomationId);
            cancelButton.Click += (_, _) => Close();
            panel.Children.Add(cancelButton);

            SetStatus(string.Empty);
            Reprepare();
        }

        private static TextBlock SectionHeader(string text) => new()
        {
            Text = text,
            FontWeight = FontWeight.Bold,
            Margin = new Thickness(0, 6, 0, 0),
        };

        // Chummer5a layout: a single Rating header labels the picker column
        // for every row in the section.
        private static Control RatingColumnHeader()
        {
            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("200,Auto,*,30,Auto"), ColumnSpacing = 5 };
            var rating = new TextBlock { Text = "Rating", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(rating, 2);
            grid.Children.Add(rating);
            return grid;
        }

        // Gen7: rating track for the current per-editor input style. The +/- buttons
        // drive whichever track is visible through the accessor delegates; slider
        // and picker edits both funnel through AdjustSkill/AdjustGroup, so the Core
        // preview path is identical for both styles.
        // Gen7: style-agnostic rating accessors. The +/- buttons must drive the
        // visible track whatever style is active: SelectedIndex for the picker,
        // Value for the slider. Setting the value re-fires the track's own change
        // handler, which funnels through AdjustSkill/AdjustGroup exactly like a
        // direct user edit.
        private static int RatingOf(Control track)
            => track is ComboBox p ? Math.Max(0, p.SelectedIndex) : Math.Max(0, (int)Math.Round(((Slider)track).Value));

        private static int GroupRatingOf(Control track)
            => RatingOf(track);

        private static void StepRating(int target, Control track)
        {
            if (track is ComboBox p) p.SelectedIndex = target;
            else ((Slider)track).Value = target;
        }

        private static void StepGroupRating(int target, Control track) => StepRating(target, track);

        private Control BuildSkillTrack(string skillId, string name, int maxRating, bool enabled)
        {
            if (_useSliderTracks)
            {
                var slider = CreationAllocationSlider.Create(
                    "creation-skills-slider-" + skillId, name, maxRating, _skillRatings[skillId], enabled);
                slider.ValueChanged += (_, _) => AdjustSkill(skillId, (int)Math.Round(slider.Value) - _skillRatings[skillId], maxRating);
                return slider;
            }
            var picker = CreationAllocationComboBox.Create(
                "creation-skills-picker-" + skillId, name, maxRating, _skillRatings[skillId], enabled);
            picker.SelectionChanged += (_, _) => AdjustSkill(skillId, picker.SelectedIndex - _skillRatings[skillId], maxRating);
            return picker;
        }

        private Control BuildGroupTrack(string groupId, string name, int maxRating, bool enabled)
        {
            if (_useSliderTracks)
            {
                var slider = CreationAllocationSlider.Create(
                    "creation-skills-group-slider-" + groupId, name, maxRating, _groupRatings[groupId], enabled);
                slider.ValueChanged += (_, _) => AdjustGroup(groupId, (int)Math.Round(slider.Value) - _groupRatings[groupId], maxRating);
                return slider;
            }
            var picker = CreationAllocationComboBox.Create(
                "creation-skills-group-picker-" + groupId, name, maxRating, _groupRatings[groupId], enabled);
            picker.SelectionChanged += (_, _) => AdjustGroup(groupId, picker.SelectedIndex - _groupRatings[groupId], maxRating);
            return picker;
        }

        private Control BuildSkillRow(
            CharacterCreationSkillProjection row,
            int maxRating,
            CharacterCreationSkillsDraft? draft)
        {
            if (draft is { } d)
            {
                CharacterCreationSkillAllocation? existing = d.Allocations
                    .FirstOrDefault(a => string.Equals(a.SourceSkillId, row.SourceSkillId, StringComparison.Ordinal));
                if (existing?.Rating is { } seeded)
                {
                    _skillRatings[row.SourceSkillId] = seeded;
                }
            }
            _skillRatings.TryAdd(row.SourceSkillId, 0);

            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("200,Auto,*,30,Auto"), ColumnSpacing = 5 };
            var name = new TextBlock
            {
                Text = row.Name + (row.IsNativeLanguage ? " (native language)" : string.Empty),
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(name, 0);

            var track = BuildSkillTrack(row.SourceSkillId, row.Name + " rating", maxRating, row.IsEnabled);
            var down = new Button { Content = "\u2212", Width = 32, IsEnabled = row.IsEnabled };
            AutomationProperties.SetAutomationId(down, SkillDownAutomationIdPrefix + row.SourceSkillId);
            down.Click += (_, _) => StepRating(Math.Max(0, RatingOf(track) - 1), track);
            Grid.SetColumn(down, 1);

            var value = new TextBlock
            {
                Text = _skillRatings[row.SourceSkillId].ToString(CultureInfo.InvariantCulture),
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 24,
                TextAlignment = TextAlignment.Center,
            };
            Grid.SetColumn(value, 3);

            var up = new Button { Content = "+", Width = 32, IsEnabled = row.IsEnabled };
            AutomationProperties.SetAutomationId(up, SkillUpAutomationIdPrefix + row.SourceSkillId);
            up.Click += (_, _) => StepRating(Math.Min(maxRating, RatingOf(track) + 1), track);
            Grid.SetColumn(up, 4);

            grid.Children.Add(name);
            grid.Children.Add(down);
            Grid.SetColumn(track, 2);
            grid.Children.Add(track);
            grid.Children.Add(value);
            grid.Children.Add(up);

            var wrapper = new StackPanel { Spacing = 2 };
            AutomationProperties.SetAutomationId(wrapper, SkillRowAutomationIdPrefix + row.SourceSkillId);
            wrapper.Children.Add(grid);
            var projection = Caption(string.Empty);
            AutomationProperties.SetAutomationId(projection, "creation-skills-projection-" + row.SourceSkillId);
            wrapper.Children.Add(projection);
            var catalog = _authority.ActiveSkills.Concat(_authority.KnowledgeSkills)
                .FirstOrDefault(x => x.SourceSkillId == row.SourceSkillId);
            var selected = _selections.GetValueOrDefault(row.SourceSkillId);
            if (catalog is not null && catalog.Specializations.Count > 0)
            {
                var choices = catalog.Specializations.Select(x => new SpecializationChoice(x.OptionId, x.Name)).ToList();
                choices.Insert(0, new(null, "No specialization"));
                if (selected?.SpecializationOptionId is { } existingId && !choices.Any(x => x.Id == existingId))
                    choices.Add(new(existingId, row.SpecializationName ?? "Retained specialization"));
                var specializations = new ComboBox { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(x => x.Id == selected?.SpecializationOptionId), IsEnabled = row.IsEnabled };
                AutomationProperties.SetAutomationId(specializations, "creation-skills-specialization-" + row.SourceSkillId);
                specializations.SelectionChanged += (_, _) =>
                {
                    if (specializations.SelectedItem is not SpecializationChoice choice || InvalidateIfContextChanged()) return;
                    var current = Selection(row.SourceSkillId, row.Kind);
                    _selections[row.SourceSkillId] = current with { SpecializationOptionId = choice.Id };
                    Reprepare();
                };
                DesktopShellTheme.ApplyShellComboBoxTheme(specializations);
                wrapper.Children.Add(specializations);
            }
            if (catalog?.CanBeNativeLanguage == true || selected?.IsNativeLanguage == true)
            {
                var native = new CheckBox { Content = "Native language", IsChecked = selected?.IsNativeLanguage == true, IsEnabled = row.IsEnabled };
                AutomationProperties.SetAutomationId(native, "creation-skills-native-" + row.SourceSkillId);
                native.IsCheckedChanged += (_, _) =>
                {
                    if (InvalidateIfContextChanged()) return;
                    var current = Selection(row.SourceSkillId, row.Kind);
                    _selections[row.SourceSkillId] = current with { IsNativeLanguage = native.IsChecked == true, Rating = native.IsChecked == true ? null : _skillRatings[row.SourceSkillId] };
                    Reprepare();
                };
                wrapper.Children.Add(native);
            }
            if (!row.IsEnabled && row.Blockers.Count > 0)
                wrapper.Children.Add(Caption("Disabled: " + string.Join(", ", row.Blockers)));
            _skillRows.Add(new SkillRowControls(row.SourceSkillId, row.Kind, row.IsNativeLanguage, maxRating, value, projection));
            return wrapper;
        }

        private Control BuildGroupRow(
            CharacterCreationSkillGroupProjection row,
            int maxRating,
            CharacterCreationSkillsDraft? draft)
        {
            if (draft is { } d)
            {
                CharacterCreationSkillGroupAllocation? existing = d.GroupAllocations
                    .FirstOrDefault(a => string.Equals(a.GroupId, row.GroupId, StringComparison.Ordinal));
                if (existing is not null)
                {
                    _groupRatings[row.GroupId] = existing.Rating;
                }
            }
            _groupRatings.TryAdd(row.GroupId, 0);

            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("200,Auto,*,30,Auto"), ColumnSpacing = 5 };
            var name = new TextBlock
            {
                Text = row.Name,
                FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
            };
            Grid.SetColumn(name, 0);

            var track = BuildGroupTrack(row.GroupId, row.Name + " rating", maxRating, row.IsEnabled);
            var down = new Button { Content = "\u2212", Width = 32, IsEnabled = row.IsEnabled };
            AutomationProperties.SetAutomationId(down, GroupDownAutomationIdPrefix + row.GroupId);
            down.Click += (_, _) => StepGroupRating(Math.Max(0, GroupRatingOf(track) - 1), track);
            Grid.SetColumn(down, 1);

            var value = new TextBlock
            {
                Text = _groupRatings[row.GroupId].ToString(CultureInfo.InvariantCulture),
                VerticalAlignment = VerticalAlignment.Center,
                MinWidth = 24,
                TextAlignment = TextAlignment.Center,
            };
            Grid.SetColumn(value, 3);

            var up = new Button { Content = "+", Width = 32, IsEnabled = row.IsEnabled };
            AutomationProperties.SetAutomationId(up, GroupUpAutomationIdPrefix + row.GroupId);
            up.Click += (_, _) => StepGroupRating(Math.Min(maxRating, GroupRatingOf(track) + 1), track);
            Grid.SetColumn(up, 4);

            grid.Children.Add(name);
            grid.Children.Add(down);
            Grid.SetColumn(track, 2);
            grid.Children.Add(track);
            grid.Children.Add(value);
            grid.Children.Add(up);

            var wrapper = new StackPanel { Spacing = 2 };
            wrapper.Children.Add(grid);
            wrapper.Children.Add(Caption(string.Format(
                CultureInfo.InvariantCulture,
                "current {0} · point cost {1} · members {2}",
                row.Rating,
                row.PointCost,
                row.MemberSkillSourceIds.Count)));
            if (!row.IsEnabled && row.Blockers.Count > 0)
                wrapper.Children.Add(Caption("Disabled: " + string.Join(", ", row.Blockers)));
            _groupRows.Add(new GroupRowControls(row.GroupId, maxRating, value));
            return wrapper;
        }

        private void AdjustSkill(string skillId, int delta, int maxRating)
        {
            if (InvalidateIfContextChanged()) return;
            int next = Math.Clamp(_skillRatings[skillId] + delta, 0, maxRating);
            if (next == _skillRatings[skillId])
                return;
            _skillRatings[skillId] = next;
            var row = _skillRows.Single(x => x.SkillId == skillId);
            var current = Selection(skillId, row.Kind);
            if (next == 0 && !current.IsNativeLanguage && current.SpecializationOptionId is null)
                _selections.Remove(skillId);
            else
                _selections[skillId] = current with { Rating = current.IsNativeLanguage ? null : next };
            Reprepare();
        }

        private void AdjustGroup(string groupId, int delta, int maxRating)
        {
            if (InvalidateIfContextChanged()) return;
            int next = Math.Clamp(_groupRatings[groupId] + delta, 0, maxRating);
            if (next == _groupRatings[groupId])
                return;
            _groupRatings[groupId] = next;
            if (next == 0) _groups.Remove(groupId); else _groups[groupId] = new(groupId, next);
            Reprepare();
        }

        /// <summary>Previews the current allocation through Core and refreshes the summary.</summary>
        private void Reprepare()
        {
            if (InvalidateIfContextChanged()) return;
            foreach (SkillRowControls row in _skillRows)
            {
                row.Value.Text = _skillRatings[row.SkillId].ToString(CultureInfo.InvariantCulture);
            }
            foreach (GroupRowControls row in _groupRows)
            {
                row.Value.Text = _groupRatings[row.GroupId].ToString(CultureInfo.InvariantCulture);
            }

            CharacterOverviewState overview = _overview();
            CharacterCreationSkillsInteractionPrepareResult prepared =
                _presenter.Prepare(overview, BuildSkillAllocations(), BuildGroupAllocations());
            if (prepared is not { Outcome: "ok", Preview: { } wrapper })
            {
                _prepared = null;
                _confirmButton.IsEnabled = false;
                _budgetSummary.Text = string.Empty;
                _previewCaption.Text = string.Empty;
                SetStatus("Preview failed: " + (prepared.Error ?? prepared.Outcome));
                return;
            }

            CharacterCreationSkillsPreview preview = wrapper.Preview;
            _prepared = wrapper;
            foreach (var row in _skillRows)
            {
                var result = preview.Skills.FirstOrDefault(x => x.SourceSkillId == row.SkillId);
                row.Projection.Text = result is null ? "No current result available" :
                    $"Result {(result.IsNativeLanguage ? "native" : result.Rating?.ToString(CultureInfo.InvariantCulture) ?? "–")} · point cost {result.PointCost} · specialization {result.SpecializationName ?? "none"}";
            }
            _budgetSummary.Text = string.Format(
                CultureInfo.InvariantCulture,
                "Active points {0}/{1} (left {2}) · group points {3}/{4} (left {5}) · knowledge points {6}/{7} (left {8})",
                preview.ActiveSkillPointBudget.Used, preview.ActiveSkillPointBudget.Total, preview.ActiveSkillPointBudget.Remaining,
                preview.SkillGroupPointBudget.Used, preview.SkillGroupPointBudget.Total, preview.SkillGroupPointBudget.Remaining,
                preview.KnowledgeSkillPointBudget.Used, preview.KnowledgeSkillPointBudget.Total, preview.KnowledgeSkillPointBudget.Remaining);
            _previewCaption.Text = (preview.KnowledgePointOverflowToActive > 0
                ? "knowledge overflow to active: " + preview.KnowledgePointOverflowToActive.ToString(CultureInfo.InvariantCulture) + " · "
                : string.Empty)
                + (preview.Blockers.Count > 0
                    ? "Preview blockers: " + string.Join(", ", preview.Blockers)
                    : "Preview " + preview.PreviewDigest[..Math.Min(12, preview.PreviewDigest.Length)]
                        + (preview.RequiresExplicitConfirmation ? " · explicit confirmation required" : string.Empty));
            _confirmButton.IsEnabled = preview.CanConfirm;
            SetStatus(preview.CanConfirm
                ? "Preview accepted. Confirm to apply this allocation."
                : "Blocked: " + string.Join(", ", preview.Blockers));
        }

        private sealed record SpecializationChoice(string? Id, string Label)
        {
            public override string ToString() => Label;
        }

        private CharacterCreationSkillAllocation Selection(string id, string kind)
            => _selections.TryGetValue(id, out var current) ? current : new(id, kind, _skillRatings[id], null, false);

        // Keep the complete saved intent, including native languages with a null/zero
        // rating and entries not shown by this catalog. Only explicit edits change it.
        private List<CharacterCreationSkillAllocation> BuildSkillAllocations()
            => _selections.Values.ToList();

        private List<CharacterCreationSkillGroupAllocation> BuildGroupAllocations()
            => _groups.Values.ToList();

        public bool InvalidateIfContextChanged()
        {
            if (_presenter.IsCurrentContext(_overview())) return false;
            _prepared = null;
            _confirmButton.IsEnabled = false;
            Status = "The character or account changed. Reopen Skills for the current character.";
            Content = null;
            Close();
            return true;
        }

        private void OnConfirmClicked(object? sender, EventArgs e)
        {
            if (InvalidateIfContextChanged()) return;
            if (_prepared is not { } prepared || !prepared.Preview.CanConfirm)
                return; // wrapper.Preview.CanConfirm — unchanged semantics.

            CharacterCreationSkillsInteractionState interactionState = prepared.State;
            var confirmation = new CharacterCreationSkillsInteractionConfirmation(
                interactionState,
                BuildSkillAllocations(),
                BuildGroupAllocations(),
                prepared.Preview.PreviewDigest,
                prepared.IdempotencyKey,
                ExplicitlyConfirmed: true);
            CharacterOverviewState overview = _overview();
            CharacterCreationSkillsInteractionConfirmResult result = _presenter.Confirm(overview, confirmation);
            if (result is { Outcome: "ok", Receipt: { } receipt })
            {
                ConfirmationReceipt = receipt;
                Confirmed = true;
                Status = "Skills confirmed (revision " + receipt.ContentRevision.ToString(CultureInfo.InvariantCulture) + ").";
                Close();
                return;
            }

            _confirmButton.IsEnabled = false;
            SetStatus("Confirm failed: " + (result.Error ?? result.Outcome));
        }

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
