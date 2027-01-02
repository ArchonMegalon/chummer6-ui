#!/usr/bin/env python3
"""Validate the non-authoritative split-preseal publication transaction.

The preseal lane exists only to publish package-recipe and verification code
through protected pull requests.  It never validates package
consumers and never grants release or publication authority.

Topology:

    base -> recipe -> marker

The marker commit changes only this contract file.  A later seal commit is a
direct child of the marker commit and changes exactly the two canonical lock
files.  The marker binds the recipe tree rather than the recipe commit so that
GitHub's protected rebase merge may rewrite commit identities without changing
the reviewed bytes.

A merge publication may wrap the exact base/marker pair without changing its
tree. The original marker/recipe identity remains authoritative; arbitrary
content-equal ancestry is not sufficient.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import secrets
import stat
import subprocess
import sys
from datetime import UTC, datetime
from contextvars import ContextVar
from functools import wraps
from pathlib import Path, PurePosixPath
from types import GeneratorType
from typing import Any


CONTRACT_NAME = "chummer6-ui.split-preseal-publication/v2"
RECEIPT_CONTRACT = "chummer6-ui.split-preseal-validation/v2"
MARKER_PATH = "config/ui-preseal-publication.json"
ORACLE_FIXTURE_PATH = "config/ui-next-authority-oracle-v10.json"
CANONICAL_LOCK_PATHS = (
    "config/package-plane.lock.json",
    "config/ui-owner-package-plane.lock.json",
)
# Exact reviewed owner-context integration inputs; no directory/glob authority.
# Source membership authenticates bytes, not test execution or package publication.
OWNER_CONTEXT_RECIPE_PATHS = frozenset(
    {
        "Chummer.Desktop.Runtime/InProcessChummerClient.LocalRoster.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.DisplayObservation6178.cs",
        "Chummer.Tests/InProcessLocalRosterTests.cs",
        "Chummer.Desktop.Runtime/WorkspaceOwnerLeaseAdmission.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceDisplayObservationClient.cs",
        "Chummer.Presentation/WorkspaceRuleEnvironmentReader.cs",
        "Chummer.Presentation/WorkspaceTransferHttpRetry.cs",
        "Chummer.Tests/WorkspaceTransferCompatibilityTests.cs",
        "Chummer.Desktop.Runtime/WorkspaceRuleEnvironmentClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceRuleEnvironmentClient.cs",
        "Chummer.Tests/WorkspaceRuleEnvironmentStartupTests.cs",
        "Chummer.Tests/Chummer.Tests.csproj",
        "Chummer.Desktop.Runtime/InProcessSessionClient.Ammunition5706.cs",
        "Chummer.Presentation/ISessionClient.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayJournal.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayModels.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Ammunition5706.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Casting.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.DroneAttack.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.ElementalFollowups.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Melee.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.SustainingEffects.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Threading.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayProjectionFailure.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlayConsumerTests.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlayJournalCapacityTests.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlayPresenterIsolationTests.cs",
        "Chummer.Desktop.Runtime/DesktopInstallLinkingRuntime.cs",
        "Chummer.Desktop.Runtime/DesktopInstallOwnerContextAccessor.cs",
        "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/IDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.OutputOwnerContext.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.CareerQuality.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.PersistenceOwnerContext.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.ShellOwnerContext.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.cs",
        "Chummer.Desktop.Runtime/InProcessSessionClient.cs",
        "Chummer.Desktop.Runtime/ServiceCollectionDesktopRuntimeExtensions.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceMutationClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceOutputClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspacePersistenceClient.cs",
        "Chummer.Presentation/Overview/CareerReputationEditRequest.cs",
        "Chummer.Presentation/Overview/CharacterCreationContactsInteractionPresenter.cs",
        "Chummer.Presentation/Overview/CharacterCreationLifestylesInteractionPresenter.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Commands.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Persistence.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.StoredDeletion.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Workspace.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceMutations.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceRendering.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.cs",
        "Chummer.Presentation/Overview/DesktopDialogModels.cs",
        "Chummer.Presentation/Overview/IOwnerBoundWorkspaceCleanupPresenter.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewLifecycleCoordinator.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewLoader.cs",
        "Chummer.Presentation/Overview/IWorkspacePersistenceService.cs",
        "Chummer.Presentation/Overview/IWorkspaceRemoteCloseService.cs",
        "Chummer.Presentation/Overview/IWorkspaceSectionRenderer.cs",
        "Chummer.Presentation/Overview/IWorkspaceSessionActivationService.cs",
        "Chummer.Presentation/Overview/IWorkspaceSessionPresenter.cs",
        "Chummer.Presentation/Overview/IWorkspaceViewStateStore.cs",
        "Chummer.Presentation/Overview/OverviewFeedbackProvenance.cs",
        "Chummer.Presentation/Overview/WorkspaceOutputBinding.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewLifecycleCoordinator.StoredDeletion.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewLoader.cs",
        "Chummer.Presentation/Overview/WorkspacePersistenceService.cs",
        "Chummer.Presentation/Overview/WorkspaceRecoveryComposition.cs",
        "Chummer.Presentation/Overview/WorkspaceRecoveryPayloadStore.OwnerContext.cs",
        "Chummer.Presentation/Overview/WorkspaceRecoveryPayloadStore.cs",
        "Chummer.Presentation/Overview/WorkspaceRemoteCloseService.cs",
        "Chummer.Presentation/Overview/WorkspaceSectionRenderer.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionActivationService.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionPresenter.OwnerContext.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionPresenter.cs",
        "Chummer.Presentation/Overview/WorkspaceSessionState.cs",
        "Chummer.Presentation/Overview/WorkspaceViewStateStore.cs",
        "Chummer.Presentation/Shell/IOwnerBoundShellStateClient.cs",
        "Chummer.Presentation/Shell/IShellBootstrapDataProvider.cs",
        "Chummer.Presentation/Shell/IShellPresenter.cs",
        "Chummer.Presentation/Shell/ShellBootstrapDataProvider.cs",
        "Chummer.Presentation/Shell/ShellOverviewFeedback.cs",
        "Chummer.Presentation/Shell/ShellPresenter.cs",
        "Chummer.Presentation/Shell/ShellState.cs",
        "Chummer.Presentation/Shell/ShellWorkspaceContextSynchronization.cs",
        "Chummer.Tests/InProcessChummerClientRulesetPluginTests.cs",
        "Chummer.Tests/InProcessCareerQualityTests.cs",
        "Chummer.Tests/ServiceCollectionDesktopRuntimeExtensionsTests.cs",
        "Chummer.Tests/InProcessShellOwnerContextTests.cs",
        "Chummer.Tests/Presentation/ShellBootstrapDataProviderTests.cs",
        "Chummer.Tests/Presentation/ShellPresenterTests.cs",
        "Chummer.Tests/Presentation/WorkspaceOverviewLoaderTests.cs",
        "Chummer.Tests/Presentation/WorkspaceRecoveryOwnerTests.cs",
        "Chummer.Tests/Presentation/WorkspaceSessionActivationServiceTests.cs",
        "Chummer.Tests/Presentation/WorkspaceSessionPresenterTests.cs",
        "Chummer.Tests/Presentation/WorkspaceViewStateStoreTests.cs",
        "Chummer.Tests/RestartSafeWorkspacePersistenceTests.cs",
        "Chummer.Tests/WorkspaceRevisionHttpBoundaryTests.cs",
        "Chummer.Presentation/Creation/CompletionAnalysisProgress.cs",
        "Chummer.Presentation/Creation/CompletionAssistantModels.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Equipment.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Qualities.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Search.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Loadout.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Magic.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.ResourceAdvice.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Resources.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.cs",
        "Chummer.Presentation/Overview/CharacterCreationLoadoutInteractionPresenter.cs",
    }
)
# Exact shared wizard source and portable observation fixtures.
# Membership authenticates bytes; it does not claim compiled/native acceptance.
WIZARD_SOURCE_FILES = frozenset(
    {
        "Chummer.Desktop.Runtime/InProcessChummerClient.WizardMutation.cs",
        "Chummer.Presentation/IOwnerBoundWorkspacePersistenceClient.cs",
        "Chummer.Presentation/IWorkspaceWizardMutationClient.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.ConditionMonitor.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.SaveObservation.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WizardMutation.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceMutations.cs",
        "Chummer.Presentation/Overview/ConditionMonitorEditorState.cs",
        "Chummer.Presentation/Overview/WorkspaceXmlMutationCatalog.cs",
        "tests/Chummer.CommonWizard.ObservationTests/Chummer.CommonWizard.ObservationTests.csproj",
        "tests/Chummer.CommonWizard.ObservationTests/Program.cs",
        "tests/Chummer.CommonWizard.ObservationTests/README.md",
        "tests/Chummer.ConditionWizard.ObservationTests/Chummer.ConditionWizard.ObservationTests.csproj",
        "tests/Chummer.ConditionWizard.ObservationTests/Program.cs",
        "tests/Chummer.ConditionWizard.ObservationTests/README.md",
    }
)

ALLOWED_RECIPE_PATHS = frozenset(
    {
        *WIZARD_SOURCE_FILES,
        "Chummer.Tests/DesktopPreferenceRuntimeTests.cs",
        # UI #609: exact online visibility and settings integration sources.
        "Chummer.Avalonia/DesktopAnarchyWindow.cs",
        "Chummer.Avalonia/DesktopBlackLedgerWindow.cs",
        "Chummer.Avalonia/DesktopDialogWindow.axaml.cs",
        "Chummer.Avalonia/DesktopGhostwireWindow.cs",
        "Chummer.Avalonia/DesktopHomeWindow.cs",
        "Chummer.Avalonia/DesktopHorizonWorkbenchLauncher.cs",
        "Chummer.Avalonia/DesktopHorizonsWindow.cs",
        "Chummer.Avalonia/DesktopRunControlWindow.cs",
        "Chummer.Avalonia/DesktopRunsiteWindow.cs",
        "Chummer.Avalonia/DesktopTablePulseWindow.cs",
        "Chummer.Presentation/Overview/DesktopPreferenceState.cs",
        "Chummer.Presentation/Overview/OverviewCommandPolicy.cs",
        "Chummer.Tests/Presentation/DesktopHorizonsWindowTests.cs",
        "Chummer.Tests/Presentation/OverviewCommandPolicyTests.cs",

        "Chummer.Avalonia/CharacterOverviewViewModelAdapter.cs",
        "Chummer.Avalonia/Controls/RunnerSummaryPaneControl.axaml",
        "Chummer.Avalonia/Controls/RunnerSummaryPaneControl.axaml.cs",
        "Chummer.Avalonia/Controls/RunnerSummaryPaneState.cs",
        "Chummer.Avalonia/DesktopCharacterFileReader.cs",
        "Chummer.Avalonia/MainWindow.StateRefresh.cs",
        "Chummer.Avalonia/RunnerSummaryPaneProjector.cs",
        "Chummer.Tests/Presentation/AvaloniaFlagshipUiGateTests.cs",
        "Chummer.Tests/Presentation/CharacterOverviewViewModelAdapterTests.cs",
        # Controller 8055: reviewed TypeUI desktop tokens/geometry and retained
        # provider guidance. Exact membership only; native gameplay stays Core-owned.
        ".agents/skills/typeui-design-system/.typeui-design-system.json",
        ".agents/skills/typeui-design-system/SKILL.md",
        ".agents/skills/typeui-fundamentals/SKILL.md",
        ".agents/skills/typeui-fundamentals/accessibility.md",
        ".agents/skills/typeui-fundamentals/spacing-principles.md",
        ".agents/skills/typeui-fundamentals/typography-principles.md",
        ".agents/skills/typeui-fundamentals/ui-principles.md",
        ".agents/skills/typeui-fundamentals/ux-principles.md",
        "Chummer.Tests/Presentation/RunnerSummaryPaneProjectorTests.cs",
        "Chummer.Tests/Presentation/StreetGearGroupingTests.cs",
        "Chummer.Tests/Presentation/Win012Gen2PolishTests.cs",
        "Chummer.Tests/Presentation/Win012Gen3ClassicTabsTests.cs",
        "skills-lock.json",
        "Chummer.Avalonia/App.axaml",
        "Chummer.Avalonia/Controls/CharacterRosterControl.axaml",
        "Chummer.Avalonia/Controls/ClassicFormPorts/ClassicFormPortSurfaceControl.cs",
        "Chummer.Avalonia/DesktopBlackLedgerWindow.cs",
        "Chummer.Avalonia/DesktopCreatorOsWindow.cs",
        "Chummer.Avalonia/DesktopDialogWindow.axaml.cs",
        "Chummer.Avalonia/DesktopExplainCompanionLauncher.cs",
        "Chummer.Avalonia/DesktopHorizonWindowScaffold.cs",
        "Chummer.Avalonia/DesktopKarmaForgeWindow.cs",
        "Chummer.Avalonia/DesktopNexusPanWindow.cs",
        "Chummer.Avalonia/DesktopRunControlWindow.cs",
        "Chummer.Avalonia/DesktopRunbookPressWindow.cs",
        "Chummer.Avalonia/DesktopRunsiteWindow.cs",
        "Chummer.Avalonia/DesktopShellTheme.cs",
        "Chummer.Avalonia/DesktopTrustPanelFactory.cs",
        "Chummer.Tests/Presentation/DesktopWindowContrastTests.cs",
        "Chummer.Desktop.Runtime/FileSr6CareerAttributeRecoveryStore.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Sr6Recovery.cs",
        "Chummer.Tests/Presentation/Sr6CareerAttributeRecoveryStoreTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationWizardDesktopSessionTests.cs",
        "Chummer.Tests/Presentation/AvaloniaHeadlessSmokeTests.cs",
        "Chummer.Avalonia/Chummer.Avalonia.csproj",
        "docs/WINDOWS_CORE_CONTENT.md",
        "tests/test_core_content_bundle_build.py",
        "scripts/build-core-content-bundle.py",
        "Chummer.Avalonia/CoreContentBundle.targets",
        "docs/WINDOWS_AI_RECOVERY.md",
        "Chummer.Avalonia/Creation/CreationAiFinishRunStore.cs",
        # R9 2026-10-10: pipeline-main residual ports (owner-authorized R26 merge).
        "Chummer.Avalonia/MainWindow.EventHandlers.cs",
        "Chummer.Avalonia/DesktopHomeWindow.cs",
        "Chummer.Tests/UnavailableDesktopWorkspaceRoamingSyncTests.cs",
        "Chummer.Avalonia/MainWindow.PostRefreshCoordinators.cs",
        "Chummer.Avalonia/MainWindow.ActionExecutionCoordinator.cs",  # R111: T496 shell/overview tab re-alignment after presenter reload
        "Chummer.Avalonia/MainWindow.Downloads.cs",  # R111: UX-02 cancellation notices carry the refusal reason
        "Chummer.Avalonia/MainWindow.FeedbackCoordinator.cs",  # R111: UX-02 cancelled-notice reason propagation
        # R108 2026-11-11: consolidated gen-8 recipe (R105 closeout + R106
        # adoption + restored R104 ledger sync (C1-C7) + SR6/presentation
        # repairs D1-D8/E1-E5) on base 33764033a; owner oracle rotated to
        # 0751145891d84e124825c59a968c499eb22d2875.
        "Chummer.Avalonia/Controls/SectionHostControl.axaml.cs",
        "Chummer.Avalonia/Controls/Sr6CareerAttributeAdvanceWindow.cs",
        "Chummer.Avalonia/Creation/CreationQualitiesReviewWindow.cs",
        "Chummer.Avalonia/DesktopMouseFirstJourneyRunner.cs",
        "Chummer.Avalonia/MainWindow.CareerEdit.cs",
        "Chummer.Avalonia/MainWindow.InteractionCoordinator.cs",
        "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/GrantBoundRoamingSyncLedger.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.Sr6CareerAttribute.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.cs",
        "Chummer.Desktop.Runtime/ServiceCollectionDesktopRuntimeExtensions.cs",
        "Chummer.Presentation/IChummerClient.cs",

        # R114 (2026-11-14): controller work order 7803 - reward restart recovery
# repair: production wiring via ReconcileCareerRewardAsync durable fallback,
# durable-until-acknowledged resolved state, pre-dispatch replacement
# persistence gate, execution fence on unchanged revisions, supplied-owner
# binding, and the store/lane test membership for the recovery contract.
        "Chummer.Desktop.Runtime/FileCareerRewardRecoveryStore.cs",
        "Chummer.Presentation/Overview/CareerRewardRecoverySurface.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.CareerRewardRecovery.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.cs",
        "Chummer.Tests/Presentation/CareerRewardRecoveryStoreTests.cs",
        "Chummer.Tests/ServiceCollectionDesktopRuntimeExtensionsTests.cs",        # Controller PR591 review: typed reward outcome and owner-bound, single-flight
        # same-session reconciliation. Exact paths only; no publication authority.
        "Chummer.Presentation/Overview/CareerManualKarmaEditRequest.cs",
        "Chummer.Presentation/Overview/CareerManualNuyenEditRequest.cs",
        "Chummer.Presentation/Overview/CareerRewardApplyResult.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.CareerRewards.cs",
        # Controller7488: reviewed browser-return activation and its labels.
        # Exact source membership only; this grants no native/release claim.
        "Chummer.Avalonia/Program.cs",
        "Chummer.Avalonia/DesktopInstallLinkActivation.cs",
        "Chummer.Tests/Presentation/DesktopLocalizationCatalogTests.cs",
        "Chummer.Presentation/Overview/CharacterCreationWizardProjector.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.WorkspaceMutations.cs",
        "Chummer.Presentation/Overview/ICharacterOverviewPresenter.cs",
        "Chummer.Presentation/Overview/Sr6CareerAttributeAdvanceSurface.cs",
        "Chummer.Tests/Chummer.Tests.csproj",
        "Chummer.Tests/GrantBoundDesktopWorkspaceRoamingSyncTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationWizardProjectorAuthorityFixtures.cs",
        "Chummer.Tests/Presentation/DesktopMouseFirstJourneyManualModeTests.cs",
        # R117 (2026-11-15): Root PR601 review corrections - starter-attribute
        # read bound to the created workspace + SR5 edition identity with
        # post-await owner/workspace transition rejection and exactly-8
        # natural-attribute validation; focused binding-test lane added.
        "Chummer.Tests/Presentation/DesktopMouseFirstJourneyStarterAttributeBindingTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationWizardPriorityReflowTests.cs",  # R112 2026-11-13: UX-04 priority reflow coverage (gen-9)
        "Chummer.Tests/Presentation/CreationQualitiesReviewBlockersTests.cs",  # R112 2026-11-13: UX-05 quality blocker-reason coverage (gen-9)
        "Chummer.Tests/Presentation/Sr6CareerAttributeAdvanceFlowTests.cs",
        "Directory.Build.props",
        "config/ui-next-authority-oracle-v10.json",
        "docs/agents/WINDOWS_SCOPE.md",
        "scripts/ai/verify_fresh_checkout_package_plane.py",
        "scripts/ai/verify_split_preseal_publication.py",
        "scripts/ai/with-package-plane.sh",
        "tests/test_fresh_package_plane_controls.py",
        *OWNER_CONTEXT_RECIPE_PATHS,
        ".github/workflows/current-main-package-plane.yml",
        ".github/workflows/pull-request-ci.yml",
        ".github/workflows/unsigned-macos-native-build.yml",
        "Chummer.Avalonia/App.WorkspaceOrigin.cs",
        "Chummer.Avalonia/App.axaml.cs",
        "tests/test_workspace_origin_preview.py",
        "Chummer.Blazor/Program.cs",
        "Chummer.CreationWizard.CoreProjection.Tests/Chummer.CreationWizard.CoreProjection.Tests.csproj",
        "Chummer.CreationWizard.CoreProjection.Tests/CoreCreationProjectionScenario.cs",
        "Chummer.CreationWizard.CoreProjection.Tests/Program.cs",
        "Chummer.CreationWizard.CoreProjection.Tests/README.md",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationContactsInteractionPresenterTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationCoreContentBundleTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationGearInteractionPresenterTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationMagicResonanceTestFixture.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationMagicResonanceWorkflowTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationWizardPresentationTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/WorkspaceOverviewFinalizationOwnerTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/WorkspaceOverviewPreparationTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/NewRunnerBuildMethodTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/OriginStoryDecisionTextTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/OwnerBoundWorkspaceRefreshContractTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/Sr6BuildMethodSelectionTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/Sr6CreationFoundationInteractionPresenterTests.cs",
        # R58 2026-11-06: SR6 creation wizard foundation binding (owner-authorized
        # integration of the SR6 wizard onto ISr6CreationFoundationService).
        "Chummer.Avalonia/Creation/Sr6CreationWizardGatePolicy.cs",
        "Chummer.Tests/Presentation/Sr6CreationWizardWindowTests.cs",
        "Chummer.Avalonia/Controls/Sr6CreationWizardWindow.axaml",
        "Chummer.Avalonia/Controls/Sr6CreationWizardWindow.axaml.cs",
        "Chummer.Presentation/Overview/Sr6CreationFoundationInteractionPresenter.cs",
        "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/IDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.Continuation.cs",
        "Chummer.Desktop.Runtime.Tests/Chummer.Desktop.Runtime.Tests.csproj",
        "Chummer.Presentation/Chummer.Presentation.csproj",
        "Chummer.Presentation/Content/CoreContentBundle.cs",
        "Chummer.Presentation/Content/CoreContentRootDiscovery.cs",
        "Chummer.Presentation/OriginBooks/OriginBookAuthoringSource.cs",
        "Chummer.Presentation/OriginBooks/OriginBookChapterText.cs",
        "Chummer.Presentation/OriginBooks/OriginBookProseDraft.cs",
        "Chummer.Presentation/OriginBooks/OriginDossierLifeModuleInteraction.cs",
        "Chummer.Presentation/OriginBooks/OriginStoryDecisionText.cs",
        "Chummer.Presentation/Overview/DesktopDialogFactory.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceContinuationClient.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Continuation.cs",
        "Chummer.Presentation/Overview/IOwnerBoundWorkspaceContinuationPresenter.cs",
        "Chummer.Presentation/Overview/CharacterCreationMagicResonanceWorkflow.cs",
        "Chummer.Presentation/Overview/CharacterCreationWizardProjector.cs",
        "Chummer.Presentation/Overview/CharacterOverviewState.cs",
        "Chummer.Presentation/Overview/IWorkspaceOverviewPreparationFactory.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewLifecycleCoordinator.cs",
        "Chummer.Presentation/Overview/WorkspaceOverviewStateFactory.cs",
        "Chummer.Presentation/Overview/WorkspaceLinkedCharacterMutationPreview.cs",
        "Chummer.Presentation/Overview/CareerSettingsProfileResolver.cs",
        "Chummer.Presentation/Overview/CareerSkillRatingSourceProjection.cs",
        "Chummer.Presentation/Overview/CareerActiveSkillAdvanceEditRequest.cs",
        "Chummer.Presentation/Overview/CareerActiveSkillAdvanceMutation.cs",
        "Chummer.Presentation/Overview/CareerAttributeAdvanceEditRequest.cs",
        "Chummer.Presentation/Overview/CareerAttributeAdvanceMutation.cs",
        "Chummer.Presentation/Overview/CareerKnowledgeSkillAdvanceEditRequest.cs",
        "Chummer.Presentation/Overview/CareerKnowledgeSkillAdvanceMutation.cs",
        "Chummer.Presentation/Overview/CareerSkillGroupAdvanceEditRequest.cs",
        "Chummer.Presentation/Overview/CareerSkillGroupAdvanceMutation.cs",
        "Chummer.Presentation/Overview/CareerSkillSpecializationEditRequest.cs",
        "Chummer.Presentation/Overview/CareerSkillSpecializationMutation.cs",
        "Chummer.Presentation/Overview/WorkspaceXmlMutationCatalog.cs",
        "Chummer.Tests/Chummer.CareerKnowledge.Presentation.Tests.csproj",
        "Chummer.Tests/Presentation/CareerActiveSkillAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerFreeSkillRatingTests.cs",
        "Chummer.Tests/Presentation/CareerAttributeAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerKnowledgeSkillAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerSkillGroupAdvanceParityTests.cs",
        "Chummer.Tests/Presentation/CareerSkillSpecializationParityTests.cs",
        "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj",
        "Chummer.Product.UnitTests/CreationWizardCoreProjectionTests.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Dialogs.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.CreationBootstrap.cs",
        "Chummer.Presentation/Overview/Chummer5CharacterSettingsProfiles.cs",
        "Chummer.Presentation/Overview/CharacterCreationResourcesInteractionPresenter.cs",
        "Chummer.Presentation/Overview/CharacterCreationGearInteractionPresenter.cs",
        "Chummer.Presentation/Overview/DesktopDialogFactory.CharacterSettings.cs",
        "Chummer.Presentation/Overview/DialogCoordinator.cs",
        "Chummer.Tests/InProcessChummerClientRulesetPluginTests.cs",
        "Chummer.Tests/InProcessWorkspaceContinuationTests.cs",
        "Chummer.Tests/DesktopInstallLinkingRuntimeTests.cs",
        "Chummer.Tests/Presentation/CharacterOverviewPresenterTests.cs",
        "Chummer.Desktop.Runtime/CareerGearPurchaseOwnerScope.cs",
        "Chummer.Desktop.Runtime/FileCareerGearPurchaseRecoveryStore.cs",
        "Chummer.Presentation/Overview/CareerGearPurchaseCoordinator.cs",
        "Chummer.Presentation/Overview/CareerGearPurchaseRecovery.cs",
        "Chummer.Tests/Presentation/CareerGearPurchaseRecoveryStoreTests.cs",
        "Chummer.Tests/Presentation/CareerGearPurchaseRestartVisibilityTests.cs",
        "Chummer.Tests/Presentation/GearCatalogAsyncLoadPresenterTests.cs",
        "Chummer.Avalonia/DesktopSr5LocalPlayService.cs",
        "Chummer.Avalonia/MainWindow.Sr5LocalPlay.cs",
        "Chummer.Desktop.Runtime.Tests/Sr6EqualControlStoreGateTests.cs",
        "Chummer.Desktop.Runtime/CountingSr6CareerAttributeRecoveryStore.cs",
        "Chummer.Tests/Presentation/DesktopFileCoordinatorFailureLegsTests.cs",
        "Chummer.Tests/Presentation/DesktopSr5LocalPlayTests.cs",
        "Chummer.Tests/Presentation/GearCatalogStreamingHygieneTests.cs",
        "Chummer.Tests/Presentation/GearQuoteGovernanceMatrixTests.cs",
        "Chummer.Tests/Presentation/GearQuoteGovernanceTests.cs",
        "Chummer.Tests/Presentation/Sr6LocalPlayAdmissionTests.cs",
        "Chummer.Tests/Presentation/Sr6RecoveryVerificationTests.cs",
        "Chummer.Tests/Presentation/GearPurchaseDialogFeedSeamTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationLifestylesOwnerTests.cs",
        "Chummer.Tests/Chummer.Tests.csproj",
        "Chummer.Tests/Presentation/DesktopDialogFactoryTests.cs",
        "Chummer.Tests/Presentation/DialogCoordinatorTests.cs",
        "Chummer.Tests/Presentation/WorkflowParityGateTests.cs",
        "Chummer.Tests/Presentation/WorkspaceOverviewStateFactoryTests.cs",
        "Chummer.Tests/Presentation/WorkspaceXmlMutationCatalogTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationResourcesInteractionPresenterTests.cs",
        "Chummer.Tests/Presentation/Chummer5CharacterSettingsProfilesTests.cs",
        "Chummer.Tests/Presentation/Chummer.Presentation.Signoff.Tests.csproj",
        ORACLE_FIXTURE_PATH,
        "config/ui663-hub-renewal.json",
        "scripts/ai/renew_ui663_authority.py",
        "tests/test_ui663_hub_renewal.py",
        "docs/UI663_HUB_RENEWAL.md",
        "Directory.Build.props",
        "README.md",
        "docs/COMPATIBILITY_CARGO.md",
        "docs/SR6_CREATION_METHODS_20260921.md",
        "scripts/ai/verify_fresh_checkout_package_plane.py",
        "scripts/ai/verify_pull_request_controls.py",
        "scripts/ai/verify.sh",
        "scripts/ai/verify_creation_projection_content.py",
        "scripts/ai/verify_split_preseal_publication.py",
        "scripts/ai/with-package-plane.sh",
        "scripts/generate-releases-manifest.sh",
        "scripts/build-unsigned-macos-native.sh",
        "scripts/Chummer.KeyLockerSigner/Chummer.KeyLockerSigner.csproj",
        "scripts/Chummer.KeyLockerSigner/packages.lock.json",
        "tests/Chummer.KeyLockerSigner.FixtureTests/packages.lock.json",
        "tests/Chummer.KeyLockerSigner.FixtureTests/Program.cs",
        "tests/test_current_owner_contract_feed.py",
        "tests/test_creation_projection_content.py",
        "tests/test_presentation_explicit_core_root.py",
        "tests/test_verify_mode_controls.py",
        "tests/test_desktop_downloads_local_release_policy.py",
        "tests/test_fresh_package_plane_controls.py",
        "tests/test_creation_lifestyles_presentation_source_contract.py",
        "tests/test_keylocker_fixture_intake.py",
        "tests/test_preview_nightly_candidate_export.py",
        "tests/test_unsigned_windows_preview_native_evidence_workflows.py",
        "tests/test_split_preseal_publication.py",
        "tests/test_windows_installer_payload_gate.py",
        "tests/test_source_link_portability.py",
        "tests/test_portal_release_shelf_runtime.py",
        "tests/fixtures/keylocker-signer-v1/MANIFEST.json",
        "tests/test_unsigned_macos_native_build.py",
    # R7 (2026-10-09): owner-approved Windows client deliverables (R18 menu-click
    # guard, R20 roster context menu, theme tests, dragon icon) are explicit preseal
    # recipe paths for the pipeline-app-source round.
    "Chummer.Avalonia/Controls/CharacterRosterControl.axaml.cs",
    "Chummer.Avalonia/Controls/ClassicMenuBar.axaml.cs",
    "Chummer.Avalonia/Controls/ShellMenuBarControl.axaml.cs",
    "Chummer.Tests/Presentation/DesktopThemeManagerTests.cs",
    "Chummer/chummer.ico",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationLoadoutInteractionPresenterTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionKarmaRecommendationBuilderTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionKarmaRecommendationBuilderTests.Qualities.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionKarmaRecommendationBuilderTests.Skills.cs",
        "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Skills.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionLoadoutRecommendationBuilderTests.Equipment.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionLoadoutRecommendationBuilderTests.SavedLoadout.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionLoadoutRecommendationBuilderTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionMagicRecommendationBuilderTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionRecommendationBuilderTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionRecommendationPlanningReuseTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionRecommendationTestFixture.cs",
        "Chummer.CreationWizard.Presentation.Tests/CompletionResourceRecommendationBuilderTests.cs",
        "AGENTS.md",
        "Chummer.Avalonia/Controls/CharacterCreationWizardControl.axaml",
        "Chummer.Avalonia/Controls/CharacterCreationWizardControl.axaml.cs",
        "Chummer.Avalonia/Controls/SummaryHeaderControl.axaml",
        "Chummer.Avalonia/DesktopCoreContentRootResolver.cs",
        "Chummer.Avalonia/DesktopMouseFirstJourneyRunner.cs",
        "Chummer.Avalonia/DesktopPersistenceProbe.cs",
        "Chummer.Avalonia/MainWindow.CreationWizard.cs",
        "Chummer.Avalonia/Creation/CreationQualitiesReviewWindow.cs",
        "Chummer.Avalonia/Creation/CreationAllocationComboBox.cs",
        "Chummer.Avalonia/Creation/CreationAttributesAllocationWindow.cs",
        "Chummer.Avalonia/Creation/CreationSkillsAllocationWindow.cs",
        "Chummer.Presentation/Overview/CharacterCreationSkillsInteractionPresenter.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationSkillsInteractionPresenterTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationSkillsAllocationAvaloniaTests.cs",
        "Chummer.Presentation/Overview/CharacterCreationAttributesInteractionPresenter.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationAttributesInteractionPresenterTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationAttributesAllocationAvaloniaTests.cs",
        "Chummer.Presentation/Overview/CharacterCreationQualitiesInteraction.cs",
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationQualitiesInteractionTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationQualitiesAvaloniaTests.cs",
        "Chummer.Avalonia/MainWindow.axaml",
        "Chummer.Avalonia/MainWindow.axaml.cs",
        "Chummer.Desktop.Runtime.Tests/DesktopOriginWizardDialogSourceTests.cs",
        "Chummer.Desktop.Runtime/DesktopMouseFirstJourneyRuntime.cs",
        "config/agent-coordination.schema.json",
        "config/agent-workspace.windows.json",
        "config/product-requirements.reference.json",
        ".codex-design/product/ARCHITECTURE.md",
        ".codex-design/product/.architecture-source.json",
        "config/windows-package-downloads.json",
        "docs/WIN-002-PHASE2-NATIVE-VERIFICATION.md",
        "docs/WIN-003-output-portability-evidence.md",
        "docs/WIN-004-installer-update-recovery-evidence.md",
        "docs/agents/COORDINATION.md",
        "docs/agents/WIN-001-WINDOWS-EVIDENCE.md",
        "docs/agents/WIN-002-PHASE1-CREATION-SOURCE-CONTEXT.md",
        "docs/agents/WIN-005-PACKAGE-INTAKE.md",
        "docs/agents/WINDOWS_PACKAGE_INTAKE.md",
        "docs/agents/WINDOWS_REMOTE.md",
        "docs/agents/WINDOWS_SCOPE.md",
        "scripts/agent-coordination.py",
        "scripts/build-windows-desktop.ps1",
        "scripts/fetch-windows-package-feed.py",
        "scripts/ai/pinned_windows_owner_feed.py",
        "scripts/prepare-agent-workspace.py",
        "scripts/start-windows-worker.ps1",
        "scripts/test-windows-persistence.ps1",
        "scripts/win004-installer-update-recovery-journey.ps1",
        "tests/test_agent_coordination.py",
        "tests/test_desktop_core_content_root.py",
        "tests/test_prepare_agent_workspace.py",
        "tests/test_windows_package_feed.py",

        # R9 2026-11-01: WIN-006 desktop hardening (owner-authorized sole-authority closeout):
        # probe env isolation, installer relaunch crash, creation/PDF/amend parity gaps.
        "Chummer.Avalonia/DesktopRuleEnvironmentStudioWindow.cs",
        "Chummer.Avalonia/MainWindow.DesktopFileCoordinator.cs",
        "Chummer.Desktop.Installer/Program.cs",
        "Chummer.Desktop.Runtime/DesktopProbeEnvironmentGuard.cs",
        "Chummer.Presentation/Printing/WorkspacePrintPdfComposer.cs",
        "Chummer.Tests/DesktopProbeEnvironmentGuardTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationWizardProjectorAuthorityFixtures.cs",
        "Chummer.Tests/Presentation/CharacterCreationWizardProjectorAuthorityTests.cs",
        "Chummer.Tests/Presentation/DesktopFileCoordinatorTests.cs",
        "Chummer.Tests/Presentation/WorkspacePrintPdfComposerTests.cs",
        "Chummer.Presentation/Overview/CharacterCreationWizardDesktopSession.cs",
        "Chummer.Tests/Presentation/CharacterCreationAiFinishGateAvaloniaTests.cs",
        "Chummer.Tests/Presentation/CharacterCreationManualWorkflowSourceTests.cs",
        "Chummer.Tests/Presentation/FakeCharacterOverviewPresenter.cs",
        "Chummer.Tests/Presentation/CharacterCreationContactsAvaloniaTests.cs",
        "docs/agents/WIN-006-CONTROLLER-FOLLOWUP-EVIDENCE.md",
        # R99 2026-11-10: byte-custody attribute for docs/agents/evidence/**
        # (mirrors the existing release-evidence/** rule; receipts must stay
        # byte-identical to on-host artifacts so the SHA-256 index holds).
        ".gitattributes",
        # R99 2026-11-10: WIN-006 gen-6 item 1 — authenticated R94 evidence handoff
        # (four verbatim qualification receipts + index, no claims extended).
        "docs/agents/evidence/WIN-006-R94-EVIDENCE-HANDOFF.md",
        "docs/agents/evidence/win094-qual-receipt.json",
        "docs/agents/evidence/journey_receipt.json",
        "docs/agents/evidence/win094-moved-portable-receipt.json",
        "docs/agents/evidence/corrupt_proof.json",
        # R107 2026-11-11: WIN-006 gen-8 windows_unsigned_preview_v1 - native
        # qualification of draft release 6940 (installer-bound startup receipt,
        # four-leg qualification, curated installer UI visuals + hash index).
        "docs/agents/evidence/WIN-006-6940-EVIDENCE-HANDOFF.md",
        "docs/agents/evidence/win106-6940-qual-receipt.json",
        "docs/agents/evidence/win106-6940-startup-smoke-receipt.json",
        "docs/agents/evidence/win106-6940-legA.log",
        "docs/agents/evidence/win106-6940-legA-installer-progress.log",
        "docs/agents/evidence/win106-6940-legB-install-verify.json",
        "docs/agents/evidence/win106-6940-legB-launch-observe.json",
        "docs/agents/evidence/win106-6940-legC-persistence-receipt.json",
        "docs/agents/evidence/win106-6940-legC-save.json",
        "docs/agents/evidence/win106-6940-legC-reopen.json",
        "docs/agents/evidence/win106-6940-legD-journey-receipt.json",
        "docs/agents/evidence/win106-6940-legD-disclosure-observe.json",
        "docs/agents/evidence/win106-6940-legD-disclosure-home.png",
        "docs/agents/evidence/win106-6940-installer-ui-01.png",
        "docs/agents/evidence/win106-6940-installer-ui-06.png",
        "docs/agents/evidence/win106-6940-installer-ui-100.png",
        "docs/agents/evidence/win106-6940-installer-completed-window.png",
        "docs/agents/evidence/win106-6940-installer-ui-meta.json",
        "scripts/win004-start-failure-diagnostics.ps1",
        "tests/test_win004_start_failure_diag_privacy.py",
        "scripts/win004-acceptance.ps1",

        "Chummer.Avalonia/Controls/CareerAttributeAdvanceWindow.cs",
        "Chummer.Avalonia/Controls/CareerRewardsWindow.cs",
        "Chummer.Avalonia/Controls/CreationAiFinishReviewWindow.cs",
        "Chummer.Avalonia/Controls/CreationAiFinishResumeWindow.cs",
        "Chummer.Avalonia/Controls/CareerSkillAdvanceWindow.cs",
        "Chummer.Presentation/Overview/ICharacterOverviewPresenter.cs",
        "Chummer.Avalonia/Controls/SectionHostControl.axaml",
        "Chummer.Avalonia/Controls/SectionHostControl.axaml.cs",
        "Chummer.Avalonia/Creation/CreationAiFinishService.cs",
        "Chummer.Avalonia/MainWindow.CareerEdit.cs",
        "Chummer.Avalonia/MainWindow.ControlBinding.cs",
        "Chummer.Avalonia/MainWindow.InteractionCoordinator.cs",
        "Chummer.Avalonia/MainWindow.ShellFrameProjector.cs",
        "Chummer.Tests/Presentation/CareerAttributeAdvanceUiTests.cs",
        "Chummer.Tests/Presentation/CareerRewardsUiTests.cs",
        "Chummer.Tests/Presentation/CareerManualKarmaSr6OrdinaryRouteTests.cs",
        "Chummer.Tests/TestFiles/Soma (Career).chum5",
        # 2026-11-02 (WIN-006 followup, re-audit item 2): PDF-composer
        # regression-test landing repairs pre-existing raw-string-literal rot
        # in three parity test files so the curated compile lane builds again.
        "Chummer.Tests/Presentation/GearSleazeSwapParityTests.cs",
        "Chummer.Tests/Presentation/GearAttackSwapParityTests.cs",
        "Chummer.Tests/Presentation/PrototypeTranshumanParityTests.cs",
        "docs/creation-ai-finish-evidence-artifacts/receipt.json",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/01-new-character-dialog.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/02-creation-wizard-open.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/02a-priority-confirmed.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/03-priority-graph-evidence.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/03b-review-step.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/03f-ai-finish-review.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/03g-ai-finish-applied.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/04-finalized-editor-unlocked.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/04-workspace-opened.png",
        "docs/creation-ai-finish-evidence-artifacts/screenshots/05-workspace-saved.png",
        "docs/creation-ai-finish-evidence-artifacts/trace.json",
        "docs/creation-ai-finish-evidence.md",

        # R67 (2026-11-07): life-modules journey stages 2-5 wiring in the SR6
        # creation wizard plus the read-only Alice origin-book bridge.
        "Chummer.Avalonia/DesktopAliceWindow.cs",
        "Chummer.Presentation/Overview/CharacterCreationLifeModuleJourneyInteractionPresenter.cs",
        "Chummer.Presentation/OriginBooks/AliceOriginBookChapterBridge.cs",
        "Chummer.Tests/Presentation/CharacterCreationLifeModuleJourneyInteractionPresenterTests.cs",
        "Chummer.Tests/Presentation/AliceOriginBookChapterBridgeTests.cs",

        # R68 (2026-11-07): re-audit P2 closeout - desktop retry binding,
        # attempt-history boundary, life-module follow-up drafts, SR6
        # post-commit reload boundary, and the matrix-uplink dialog rename.
        "Chummer.Avalonia/Controls/CharacterCreationWizardControl.axaml.cs",
        "Chummer.Avalonia/DesktopInstallLinkingWindow.cs",
        "Chummer.Blazor/Components/App.razor",
        "Chummer.Blazor/Components/Pages/Preview.razor",
        "Chummer.CreationWizard.Presentation.Tests/Sr6CreationFoundationInteractionPresenterTests.cs",
        "Chummer.Desktop.Runtime/DesktopInstallLinkingRuntime.cs",
        "Chummer.Presentation/Overview/DesktopDialogFactory.cs",
        "Chummer.Presentation/Overview/OverviewCommandDispatcher.cs",
        "Chummer.Presentation/Overview/Sr6CreationFoundationInteractionPresenter.cs",
        "Chummer.Presentation/UiKit/ShellChromeBoundary.cs",
        "Chummer.Tests/DesktopInstallLinkingRuntimeTests.cs",
        "Chummer.Tests/Presentation/AppRouteSurfaceTests.cs",
        "Chummer.Tests/Presentation/CommandAvailabilityEvaluatorTests.cs",
        "Chummer.Tests/Presentation/DesktopInstallLinkingShellChromeTests.cs",
        "Chummer.Tests/Presentation/PublicPreviewSurfaceTests.cs",

        # R74 (2026-11-08): state-specific linking messages that accompany real
        # recovery actions - retained-approval recovery branch in the install
        # linking window, recovery-aware devices-access entry label, and the
        # localization keys for the recovery copy in all shipping languages.
        "Chummer.Avalonia/DesktopDevicesAccessWindow.cs",
        "Chummer.Presentation/Overview/DesktopLocalizationCatalog.cs",

        # R76 (2026-11-08): re-audit P2 closeout - usable manual fallback on
        # browser-launch failure, operation-lifetime observation with explicit
        # refresh affordance, and the behavioral outcome-matrix tests (§4)
        # covering both entry points and the observation lifetime.
        "Chummer.Tests/Presentation/DesktopInstallLinkingOutcomeMatrixTests.cs",
        "Chummer.Tests/Chummer.Tests.csproj",

        # R83 (2026-11-09): SR6 dialog-contract parity drift closeout - SR6-native
        # audit assertions per the 2026-09-21 core contract, explicit
        # combat_damage_track branch plus catalog-level ruleset-aware fallback in
        # the coordinator, oracle rotation for the pinned coordinator, and the
        # release-signoff lane reference.
        "Chummer.Presentation/Overview/DialogCoordinator.cs",
        # R95 (2026-11-09): controller CHANGES_REQUESTED closeout on PR #581 -
        # honest damage-track apply with a real typed condition-monitor mutation
        # route, unsupported-action fallback honesty, and parity-vs-unavailable
        # separation in the SR5/SR6 UI parity materializer plus its compliance
        # lane and the interface file the typed delegate lands on.
        "Chummer.Presentation/Overview/IDialogCoordinator.cs",
        "Chummer.Tests/Compliance/Sr5Sr6UiParityAuditComplianceTests.cs",
        "scripts/materialize_sr5_sr6_ui_parity_audit.py",
        "Chummer.Tests/Presentation/Sr5Sr6RulesetParityAuditTests.cs",
        "docs/WORKBENCH_RELEASE_SIGNOFF.md",
        # R106 (2026-11-11): gen-8 item 4 - Core172 package-plane adoption and
        # SR6 career attribute advancement (Quote/Advance/Lookup via Core's
        # owner-bound service): new client surface, in-process partial, DI
        # registration, presenter route, coordinator forwards, and the
        # dedicated Avalonia window.
        "Chummer.Avalonia/Controls/Sr6CareerAttributeAdvanceWindow.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.Sr6CareerAttribute.cs",
        "Chummer.Presentation/Overview/Sr6CareerAttributeAdvanceSurface.cs",
        "Chummer.Presentation/IChummerClient.cs",
        # R232 (2026-12-07): WIN-012 gen11 controller ask 7469922790 item 3 -
        # amended-runner export verifier hardening (marker tri-state, portable
        # CM comparison, mandatory condition expectations): the export check and
        # its runtime test enter the publication plane as recipe consumers.
        "Chummer.Avalonia/AmendedRunnerExportCheck.cs",
        "Chummer.Tests/Presentation/DesktopMouseFirstJourneyRuntimeTests.cs",
    }
)
# Retirement authority is separate from recipe A/M membership: only these
# original link objects may be deleted, never replaced or silently normalized.
# Friday's Windows integration includes previously unlisted application and verification
# files. Authenticate their exact Git blobs only on the integration's original base.
WINDOWS_INTEGRATION_BASE = "aad1e82e58d49f7df7c2ce53be0d4c48b7e61d07"
WINDOWS_INTEGRATION_BLOBS = {
    "Chummer.Avalonia/Controls/ClassicStatusStrip.axaml": "0fd4347eeba3e084467cc1186ac4e244b0155af2",
    "Chummer.Avalonia/Controls/ClassicStatusStrip.axaml.cs": "f8fd8b690af1e65317ea29e00fbb6834946a5c29",
    "Chummer.Avalonia/Controls/CommandDialogPaneControl.axaml.cs": "f20838159e49c67a82e220790a532ea3f6306b74",
    "Chummer.Avalonia/Controls/OwnedWizardChrome.axaml": "63855fdc401e304c04c75e5c3d33b12a1b36c5fd",
    "Chummer.Avalonia/Controls/OwnedWizardChrome.axaml.cs": "2beb1aff7449249462da548f7826308c26ff22bd",
    "Chummer.Avalonia/Controls/OwnedWizardWindow.axaml": "3636247dffa0335ede42dc8fe42bc310a1416637",
    "Chummer.Avalonia/Controls/OwnedWizardWindow.axaml.cs": "1e0e3346c78636a8a4b35a2d63b346620751e40b",
    "Chummer.Avalonia/Controls/StatusStripControl.axaml": "aa4ecf417d67aaa042f7c21189597315acf43378",
    "Chummer.Avalonia/Controls/StatusStripControl.axaml.cs": "7cd430a71b160989f7153baa31a450b973826fb9",
    "Chummer.Avalonia/Controls/StatusStripDisplayText.cs": "f5ef4fd14696e651b276c0f9d9cb0fc0e48d867d",
    "Chummer.Avalonia/Controls/WorkspaceStripControl.axaml.cs": "e7328da8ce042aec4db8db8fddc8577de29f8f4c",
    "Chummer.Avalonia/Creation/CreationMagicResonanceWindow.cs": "61f305530784b3f88be8ce2a65437b2f43c258b6",
    "Chummer.Avalonia/Creation/OwnedCreationWizardGate.cs": "8dc3145776cf1a8168774fe2199549bd0d19ef3b",
    "Chummer.Avalonia/DesktopAppearance.cs": "d67e9592702e258d8102b694ee2b9c006c88be08",
    "Chummer.Avalonia/DesktopStartupUpdateWindow.cs": "cd92f8d0ac8ffd1491d76fcd3f13e897286f09c3",
    "Chummer.Avalonia/DesktopUpdateWindow.cs": "796368e35979c82b2f9c135d7e242853942786ba",
    "Chummer.Avalonia/MainWindow.PreferenceState.cs": "bf85f77304c83ae45370d3630ba4af762bf4ab30",
    "Chummer.Avalonia/MainWindow.StateRefresh.cs": "9ec135e68c2df3a31ba4a2f10577d1147f8d3575",
    "Chummer.Avalonia/Themes/EssentialControls.axaml": "fd22b0359122c2bab225daa5bb52c7e6e5a3befa",
    "Chummer.CreationWizard.Presentation.Tests/CharacterCreationMagicResonanceInteractionPresenterTests.cs": "7c84633f377f82aa1b91ad08fe2fd22ce881d252",
    "Chummer.Desktop.Runtime/DesktopInstallLinkingRuntime.WorkspaceOriginAuthority.cs": "8d5238b87046c0ffc58c5c6a7342435f5126befa",
    "Chummer.Desktop.Runtime/DesktopUpdateClientStatus.cs": "d3c61546bb36d4a9665d01623970c837df4f6304",
    "Chummer.Desktop.Runtime/DesktopUpdateRuntime.cs": "f8c4314282e6af6fec80074b23f71101e165798c",
    "Chummer.Desktop.Runtime/DesktopWorkspaceOriginBridge.cs": "04a1428a9a54a99a15b39338cc8de0f52b1a3ebb",
    "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceContinuationExporter.cs": "677834e9986b2f1bf25ca685d5795268c6a08dec",
    "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.RetainedSource.cs": "0726e3828a3f4d1a5bbab10ad7cb4378af1858fc",
    "Chummer.Presentation/Overview/CharacterCreationMagicResonanceInteractionPresenter.cs": "90e114e499a0acc5209c4e24cc5285b29c2780ee",
    "Chummer.Presentation/WorkspaceSyncFeedback.cs": "f865c70a820ef4d2d0327b6c93ca95788da4f6a5",
    "Chummer.Tests/DesktopUpdateRuntimeTests.cs": "db85779fe6e86e90edea69328161859be623b95a",
    "Chummer.Tests/GrantBoundRoamingSignedInRoundTripTests.cs": "aee794b4c2f3e4c015592252c261899e2bd394d6",
    "Chummer.Tests/Presentation/CreationMagicResonanceWindowTests.cs": "72ceb4f95a48531b45618b261d5f7d0a8383d2ca",
    "Chummer.Tests/Presentation/DesktopAppearanceTests.cs": "62ed14bb846a8d1908b851d7316e13d8e1301fcc",
    "Chummer.Tests/Presentation/DesktopClaimPresentationTests.cs": "77428b6b63d1a3fc191a6d7bd3c4cb0b9bfe7395",
    "Chummer.Tests/Presentation/DesktopDialogEscapeTests.cs": "761b0eb247953b85f0bef164a3e06f54be671930",
    "Chummer.Tests/Presentation/DesktopMouseFirstJourneyRuntimeTests.cs": "aefb8008e9d491c04f6ad66315fd4a4c8ab28ca9",
    "Chummer.Tests/Presentation/DesktopStatusStripTests.cs": "08af7fd18e20f9dcdb33a918e2e3c2a049f7c5af",
    "Chummer.Tests/Presentation/DriverContainmentProbeTests.cs": "e333f02fc5c02e3b42726dfaaf7ce65004319848",
    "docs/WINDOWS_ESSENTIAL_ADAPTATION.md": "1858d605a3a1d9e62d8b58a520bc3757edf3e6d2",
    "docs/WINDOWS_UI_REDESIGN.md": "e65fd078a383b57fb86af958463b79436aeeb647",
    "scripts/capture_unsigned_windows_preview_startup_visual.ps1": "460f46cc09674bd2475501a22148c29d07165b5f",
    "scripts/live_windows_preview_native_smoke.py": "7bad37a36711e4d975562ac016fc1712561aaf47",
    "scripts/run-desktop-startup-smoke.sh": "e42a4be320a13e20e6c5f588ac4e5accd88626ad",
    "scripts/verify-windows-installer-completion-trace.py": "4c65698912064a5aa92765de6adb62e7d324aeb2",
    "tests/test_windows_bootstrap_download_smoke_contract.py": "bb60311587f0e4d14322f7d1c1e1f971bc5a1631",
    "tests/test_windows_installer_completion_trace.py": "ef7c19732a7b648d4f1f6a9c536317a41c2ac6e6",
}


WINDOWS_EXPORT_BASE = "6e0d6fb85200ab0471a84522644b7a767f625bad"
WINDOWS_EXPORT_BLOBS = {
    "Chummer.Avalonia/AmendedRunnerExportCheck.cs": "deff241b52d15d8b269b88a9dc5e7d390db10d82",
    "Chummer.Tests/Presentation/DesktopMouseFirstJourneyRuntimeTests.cs": "ddb9e318b57ce8157d09336061064aa98d91c89a",
}


# About shows the version of the installed desktop build. Scope this entry
# to the reviewed dialog on the exact publication base.
ABOUT_VERSION_BASE = "d4f017dd1786a9370c508c0f180642ddd4ecc400"
ABOUT_VERSION_BLOBS = {
    "Chummer.Avalonia/DesktopAboutWindow.cs": "f0af6b8443ccff075759361667fb4dc85b51a07c",
}

# Friday Origin, ALICE handoff and amended transfer checks from PRs 672–674.
# Ready for Tonight, reviewed on the exact ALICE handoff base.
READY_ROUTES_BASE = "4adc3cb82ed18993aadd4750177a5c4c134077dd"
READY_ROUTES_BLOBS = {
    "Chummer.Avalonia/DesktopReadyForTonightWindow.cs": "6f3cc0b45924ec2f4d36fe3cb3f7ed2e4fe96f38",
    "Chummer.Tests/Presentation/DesktopReadyForTonightAdmissionTests.cs": "3085f69725167180a7b132c4ad2048b9900ac9cf",
    "Chummer.Tests/Presentation/DesktopReadyForTonightWindowTests.cs": "100147d4c7cb6627eb9fe8267033ced38b7a094f"
}

# ALICE authored notes and explicit recommendation tests on the reviewed UI base.
ALICE_NOTES_BASE = "e858af0c9e0cac121b79e9bb2346babcf265e6e9"
ALICE_NOTES_BLOBS = {
    "Chummer.Presentation/Overview/DesktopAliceAssistant.cs": "ebed709950acbfa49c8f08812155a6b1cfac6e2b",
    "Chummer.Tests/Presentation/DesktopAliceAssistantPresetInterpretationTests.cs": "d1996a9b680563a4c4277fd608e05a612c9703ce"
}

ALICE_REVIEW_BASE = "ea8270c01df9414a257b7e207869dd3b8439cb81"
ALICE_REVIEW_BLOBS = {
    "Chummer.Presentation/Overview/DesktopAliceAssistant.cs": "3dc1810b3aa1d2686d736a0a3b0cac8f4172ee67",
    "Chummer.Tests/Presentation/OriginDossierGmConstraintHandoffTests.cs": "eefdb3d05da7a7f9e275ea1b31da6f981a37c770"
}

FRIDAY_ORIGIN_BASE = "89ae8cd71ddd9ed139591a5f4596bf8bcfde46f1"
FRIDAY_ORIGIN_BLOBS = {
    "Chummer.Avalonia/Controls/ClassicToolStrip.axaml.cs": "0faeeec11b274a237152e9ae24b532e8ccd9313a",
    "Chummer.Avalonia/Controls/ToolStripControl.axaml.cs": "29d1dab759952264b919c2095eae80c6e15dc0c7",
    "Chummer.Presentation/OriginBooks/OriginBookStudioModels.cs": "0d6684465e995047225bc37896f6ace9b46277c5",
    "Chummer.Presentation/Overview/DesktopAliceAssistant.cs": "26fcc8994d1681def8cf6c4cfd68470ffea707c5",
    "Chummer.Presentation/Shell/CommandAvailabilityEvaluator.cs": "10c534b1ad6a6ad30516245bd392ef464d365112",
    "Chummer.Tests/GrantBoundRoamingSignedInRoundTripTests.cs": "59d39763d894462e33ac521cfb9d5b06ae2b4f8e",
    "Chummer.Tests/Presentation/DesktopAliceAssistantPresetInterpretationTests.cs": "072d9826c499823f7d26cbaf096f4925228019b8",
    "Chummer.Tests/Presentation/DesktopAliceWindowTests.cs": "932d7fff9d655effe586eb37a800687dfa40d6c4",
    "Chummer.Tests/Presentation/OriginBookStudioModelTests.cs": "45dcea6e9fdb5f2b1a064814a9d5b0743a387946",
    "Chummer.Tests/Presentation/OriginDossierGmConstraintHandoffTests.cs": "534510819ae05788a86c4572dfda270b4704dd1c"
}

API_PACKAGE_MODE_BASE = "eebbcf6d7e2fb54a2fec952aa5f3edd7bd9ac28a"
API_PACKAGE_MODE_BLOBS = {
    "Chummer.Api/Chummer.Api.csproj": "470549300f75d83fa35a7e509c12265b328478e3",
}
LIFE_METHOD_BASE = "b40a482aecc75d7206adcb0bc52bbaaf20e4f9b4"
LIFE_METHOD_BLOBS = {
    "Chummer.Tests/Presentation/DesktopMouseFirstJourneyRuntimeTests.cs": "17e8b10ea6ca337fc05bcfb9e7111990f9ffbac6",
}

ALLOCATION_SLIDERS_BASE = "3daff73c46b8fe1816cc61cdbaa2bce1263f2ba1"
ALLOCATION_SLIDERS_BLOBS = {
    "Chummer.Avalonia/Controls/Sr6CreationWizardWindow.axaml.cs": "5e28750d324ad39f604922525347f2462931be9d",
    "Chummer.Avalonia/Creation/CreationAllocationSlider.cs": "c9bd488b04f790f9e79a055c2f28ea085d36f909",
    "Chummer.Avalonia/Creation/CreationAttributesAllocationWindow.cs": "e7d49cd366fec1927d06ed74414a1a3021dcdac7",
    "Chummer.Avalonia/Creation/CreationSkillsAllocationWindow.cs": "94e559d0f644b701902497f341d14c2838ce7185",
    "Chummer.Tests/Presentation/CharacterCreationAttributesAllocationAvaloniaTests.cs": "3534ea996e4ba2a4915e17dbbb39f0fc0ee05478",
    "Chummer.Tests/Presentation/CharacterCreationSkillsAllocationAvaloniaTests.cs": "3ed66188a9adf97ca2bdc6e095416279c760b6c1",
    "Chummer.Tests/Presentation/Sr6CreationWizardWindowTests.cs": "7fefd72b31a370928dccbec06021a733adea9657",
}

LINKED_TRANSFER_BASE = "88abe6f464fc9cc96bcd21139110518dee747a87"
LINKED_TRANSFER_BLOBS = {
    "Chummer.Desktop.Runtime/DesktopWorkspaceOriginBridge.cs": "0da8039bc51b42e20bbdcfb9bf0d08bb38f0dbfc",
    "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.RetainedSource.cs": "f6fa3a46f6dcf787ee5c7e4c9bacd1a006fa514b",
    "Chummer.Presentation/WorkspaceTransferHttpRetry.cs": "e83786bc03e75f96673101a75f0a95b453918650",
    "Chummer.Tests/WorkspaceTransferHttpRetryTests.cs": "d0a48426ec17e8b265f5c46dede517a313500cd5",
}

ROAMING_REVIEW_BASE = "132db6a81a5151b7b6e78b5895de9964560426eb"
ROAMING_REVIEW_BLOBS = {
    "Chummer.Desktop.Runtime.Tests/GrantBoundRoamingSyncLedgerTests.cs": "fd2d8358382736f4178d23ea7ed585d9050f3931",
    "Chummer.Desktop.Runtime/Chummer.Desktop.Runtime.csproj": "211e76e243c612d1e30d4f100f53241e922fb1c0",
}


ATTRIBUTE_TRACK_BASE = "28c533df0535379b5a74f64c3f0af59930311eca"
ATTRIBUTE_TRACK_BLOBS = {
    "Chummer.Avalonia/Creation/CreationAllocationSlider.cs": "6a091ed570428deeb8ef8e80a8f1b1a7b9abe883",
}
EXTENSIONS_SERVICE_BASE = "ebf7723988236f51dedc4c2326494b2a620bc8ad"
EXTENSIONS_SERVICE_BLOBS = {
    "Chummer.Blazor.Desktop/Chummer.Blazor.Desktop.csproj": "bcb9b0d065769e0faffeb104e5adab7dc3344d76",
    "Chummer.Hub.Web/Chummer.Hub.Web.csproj": "b038782377acd046142ab8e5fe423512e27a365f"
}
LOCAL_PLAY_LOAD_WAIT_BASE = "abab5368f213a8ecc72c332d31890235b52c9c6d"
LOCAL_PLAY_LOAD_WAIT_BLOBS = {
    "Chummer.Tests/Presentation/Sr5LocalPlayRecoveryPickerTests.cs": "0b36dede6781eeebed03e2cb3fa07d682606b517",
}
LOCAL_PLAY_RECOVERY_BASE = "48c24bf4cb5a61ece86724cda4ba3144f1b82db8"
LOCAL_PLAY_RECOVERY_BLOBS = {
    "Chummer.Avalonia/DesktopSr5LocalPlayWindow.cs": "4eead513dc5d3ab600c4be201cdfe5790ea4bdcd",
    "Chummer.Tests/Presentation/Sr5LocalPlayRecoveryPickerTests.cs": "7ae9f75c210edf066fa487f55f5b16973d1a3150",
    "Chummer.Tests/Presentation/Sr5LocalPlayRestartRecoveryIsolationTests.cs": "a4432961a1b02c91a48ededd5a1e18f45169eca9"
}
CREATION_FOOTER_BASE = "9d6b939e9162f1acbf06926713ad6a572b71537d"
CREATION_FOOTER_BLOBS = {
    "Chummer.Avalonia/Controls/OwnedWizardWindow.axaml": "c15f6f06fc41a2474b37650164f455b29ef48b47",
    "Chummer.Avalonia/Controls/OwnedWizardWindow.axaml.cs": "53f2ff486d5014f42b93271084e9521108e735f9",
}
HTTP_PLAY_BASE = "e1755ca17d7c67724e9899607584dccf38747099"
HTTP_PLAY_BLOBS = {
    "Chummer.Tests/Presentation/DesktopSr5LocalPlayTests.cs": "23fc5ae9b56ffa267e6738098ba6380ef81d05de",
}

COMPACT_PLAY_BASE = "a3bf67e520260b0be959233c793ef15badeeca70"
COMPACT_PLAY_BLOBS = {
    "Chummer.Avalonia/Controls/ClassicToolStrip.axaml.cs": "3c6de01acdbcb41efb974dee9159c7edf0445aff",
    "Chummer.Avalonia/Controls/ToolStripControl.axaml.cs": "28442d7953e7317fb4dff075f9b09276ea157779",
    "Chummer.Avalonia/DesktopSr5LocalPlayWindow.cs": "4be5642aea1689b8579ef86d49f0506ecc7f2142",
    "Chummer.Tests/Presentation/ClassicToolStripOriginAvailabilityTests.cs": "4bdc7dbb8b50237d1ce31281a9400b8b61910483"
}

DESKTOP_LOCAL_PLAY_BASE = "7e51c6dc7681277ee3ba71d60547ce091b8f6f3c"
DESKTOP_LOCAL_PLAY_BLOBS = {
    "Chummer.Avalonia/DesktopSr5LocalPlayService.cs": "f2825efea5833e1ee3f7bffd2bfda1e26dd65c9a",
    "Chummer.Avalonia/DesktopSr5LocalPlayWindow.cs": "70c18ae9c898988f6374a17830b2376391664824",
    "Chummer.Avalonia/MainWindow.Sr5LocalPlay.cs": "d958644e17b7905c197deb8d858606b89280fd65",
    "Chummer.Tests/GrantBoundRoamingSignedInRoundTripTests.cs": "e2e991f15eefdde209d9c9fdda998bd2ab422ed2",
    "Chummer.Tests/Presentation/DesktopSr5LocalPlayTests.cs": "319d0e68a3d6427180e4ba4bf7407a057397da49",
}

RULES_DISPLAY_BASE = "3a63f3bac1cebdb62b7a42f80b9b9a8281880e5b"
RULES_DISPLAY_BLOBS = {
    "Chummer.Avalonia/MainWindow.SelectionHandlers.cs": "331084050e6d7011a766b19a6f3856a0b9141603",
    "Chummer.Tests/Compliance/Win012Gen25RulesSetupSelectedRunnerTests.cs": "a963b025cbad35fb848816c69f20e459e09bdc50",
}

RULES_SETUP_BASE = "dd4c2fc9c6b2a224e83f14aaa53dd9b9c1e3470d"
RULES_SETUP_BLOBS = {
    "Chummer.Avalonia/MainWindow.SelectionHandlers.cs": "caa11749d55a4e74381d0ba702ef5bc0b3dd7318",
    "Chummer.Tests/Compliance/Next90M114RuleEnvironmentStudioGuardTests.cs": "cc3ef058652444569ca75cdc7d4a7c5c22f02469",
    "Chummer.Tests/Compliance/Win012Gen25RulesSetupSelectedRunnerTests.cs": "e7d719b818c6e5c9e439c219ff598dc81d990d76",
    "scripts/ai/milestones/next90-m114-ui-rule-studio-check.sh": "463c64a324e53ed1e21b7e585c01286f66cc79d2",
}

ALICE_GM_CONSTRAINTS_BASE = "fe65a3f635b8565283c8789ca8699254a70eef7d"
ALICE_GM_CONSTRAINTS_BLOBS = {
    "Chummer.Presentation/Overview/DesktopAliceAssistant.cs": "e4c89dc414294bd870424e52ce3d5c8d1a6df866",
}

# Exact reviewed shared SR5 Technomancer/Sprites projector and regression bytes.
# This admits only this base/recipe pair, without widening presentation paths.
TECHNOMANCER_SPRITES_BASE = "c471aa7333e89b76f181d249739d552f7150d636"
TECHNOMANCER_SPRITES_BLOBS = {
    "Chummer.Presentation/Overview/WorkspaceCollectionEditorProjector.cs": "0ddfa1ab3001ee6c58a20dd87de7dcca5c67d386",
    "Chummer.Tests/Presentation/WorkspaceCollectionEditorProjectorTests.cs": "5d5d6909576f381f1d195533b382be9441688924",
}
RETIRED_SOURCE_LINKS = {
    "chummer-core-engine": ("120000", "780339eb049c48b4f26334592892e8c2e85545c7"),
    "chummer-hub-registry": ("120000", "10e92acd7d2551101980a99ae442344a429c54f9"),
    "chummer-ui-kit": ("120000", "9cdb25636c7dc984d5913881b85f8c6cdf709535"),
    "chummer.run-services": ("120000", "dcd9bc2375fc03ee724b2d64f376cbe210ae2f96"),
}
# Only the reviewed retirement commit may delete these obsolete root files.
# Neither adding a replacement nor deleting a changed file is authorized.
ROOT_CLEANUP_BASE = "ad43bff32e6354f974629c655dd5dfbf5209e840"
ROOT_CLEANUP_BLOBS = {
    "build-blazor-ui.sh": ("100755", "1e3231977776f0f5929c95a33f8beb26c6411add"),
    "run-final-audit.sh": ("100755", "17539c4bf539bbed86c7bc08ff079eba299ee00c"),
    "mklicese.sh": ("100644", "caab6a79d6d270a798e12654bb01830cad2a3b22"),
    "implementation_file.cpp": ("100644", "868cbb146032c5dbc8da930869bc771ed5dc6885"),
    "implementation_notes.txt": ("100644", "b4747d4be5c6811e120664dc1091598b2cd1e490"),
    "status.txt": ("100644", "ca248b9926a0ff10de1589fdba56da6ab96215f1"),
}
COMMIT_RE = re.compile(r"^[0-9a-f]{40}$")
TREE_RE = COMMIT_RE
SHA256_RE = re.compile(r"^[0-9a-f]{64}$")
TRUSTED_GIT = Path("/usr/bin/git")
# Rolling recipe/marker integrations can legitimately exceed sixteen entries.
# Keep traversal bounded; every historical recipe, marker, parent and lock is
# still authenticated. This is not a package-consumer or release qualification.
# Main has 65 authenticated source-only integrations since the last package
# seal. Permit the next bounded rolling-release window while still checking
# every retained transaction; this never grants package/publication authority.
MAX_UNSEALED_RECOVERY_DEPTH = 128
NEXT_AUTHORITY_ORACLE = {'canonicalLock': {'blob': '49a83abae584bb0469fef445c26ff51d3a536948',
                   'commit': '6dd2a24ea58d838a56356db4f6ef1bd693ba477d',
                   'path': 'config/package-plane.lock.json',
                   'fixturePath': 'config/ui-next-authority-oracle-v10.json',
                   'rawSha256': '6dd5fa1413bfdcc5e74b1994426c240e8de1d722c299c47a5de2f9bef53ad5d3',
                   'rawSizeBytes': 85622,
                   'semanticCanonicalSha256': '6dd5fa1413bfdcc5e74b1994426c240e8de1d722c299c47a5de2f9bef53ad5d3',
                   'semanticCanonicalSizeBytes': 85622,
                   'tree': 'f8a1cc81e5fa3d36a3922ed7ef9a8012db6b7536'},
 'producerLock': {'absentAtCommit': True,
                  'path': 'config/ui-owner-package-plane.lock.json'}}


class PresealError(RuntimeError):
    """Raised when the preseal transaction is not exact."""


def canonical_json_bytes(value: Any) -> bytes:
    return (json.dumps(value, indent=2, sort_keys=True) + "\n").encode("utf-8")


def sha256_bytes(value: bytes) -> str:
    return hashlib.sha256(value).hexdigest()


def git(
    repo_root: Path,
    *arguments: str,
    text: bool = True,
    allow_exit_one: bool = False,
) -> str | bytes:
    completed = subprocess.run(
        [str(TRUSTED_GIT), "--no-replace-objects", *arguments],
        cwd=repo_root,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=text,
        check=False,
    )
    allowed = {0, 1} if allow_exit_one else {0}
    if completed.returncode not in allowed:
        raise PresealError(
            f"git {' '.join(arguments)} failed with exit {completed.returncode}"
        )
    if text:
        return completed.stdout.strip()
    return completed.stdout


def require_commit(value: str, label: str) -> str:
    if not COMMIT_RE.fullmatch(value):
        raise PresealError(f"{label} is not an exact commit")
    return value


def parents(repo_root: Path, commit: str) -> list[str]:
    exact = require_commit(commit, "commit")
    row = str(git(repo_root, "rev-list", "--parents", "-n", "1", exact)).split()
    if not row or row[0] != exact or any(not COMMIT_RE.fullmatch(item) for item in row):
        raise PresealError("commit topology is malformed")
    return row[1:]


def tree(repo_root: Path, commit: str) -> str:
    value = str(git(repo_root, "rev-parse", f"{require_commit(commit, 'commit')}^{{tree}}"))
    if not TREE_RE.fullmatch(value):
        raise PresealError("commit tree is malformed")
    return value


def commit_path_exists(repo_root: Path, commit: str, relative: str) -> bool:
    completed = subprocess.run(
        [
            str(TRUSTED_GIT),
            "--no-replace-objects",
            "cat-file",
            "-e",
            f"{require_commit(commit, 'commit')}:{relative}",
        ],
        cwd=repo_root,
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        check=False,
    )
    if completed.returncode not in (0, 1, 128):
        raise PresealError("marker existence could not be determined")
    return completed.returncode == 0


def commit_bytes(repo_root: Path, commit: str, relative: str) -> bytes:
    return bytes(git(repo_root, "show", f"{require_commit(commit, 'commit')}:{relative}", text=False))


def commit_blob(repo_root: Path, commit: str, relative: str) -> str:
    value = str(git(repo_root, "rev-parse", f"{require_commit(commit, 'commit')}:{relative}"))
    if not COMMIT_RE.fullmatch(value):
        raise PresealError(f"{relative} is not an exact blob")
    return value


def secure_worktree_bytes(path: Path) -> bytes:
    metadata = path.lstat()
    if not stat.S_ISREG(metadata.st_mode) or metadata.st_nlink != 1:
        raise PresealError(f"{path} is not a single-link regular file")
    # O_BINARY is REQUIRED on Windows: without it the CRT opens in text mode
    # and silently translates CRLF to LF, corrupting byte-custody reads
    # (-text attribute files hash differently than their committed blobs).
    # No-op on POSIX. Same defect class as the 2026-11-02 PNG truncation.
    descriptor = os.open(path, os.O_RDONLY | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_BINARY", 0))
    try:
        opened = os.fstat(descriptor)
        if (metadata.st_dev, metadata.st_ino) != (opened.st_dev, opened.st_ino):
            raise PresealError(f"{path} changed before read")
        chunks: list[bytes] = []
        while chunk := os.read(descriptor, 1024 * 1024):
            chunks.append(chunk)
        after = os.fstat(descriptor)
        if (
            opened.st_dev,
            opened.st_ino,
            opened.st_size,
            opened.st_mtime_ns,
        ) != (
            after.st_dev,
            after.st_ino,
            after.st_size,
            after.st_mtime_ns,
        ):
            raise PresealError(f"{path} changed during read")
        return b"".join(chunks)
    finally:
        os.close(descriptor)


def worktree_blob(repo_root: Path, relative: str) -> str:
    payload = secure_worktree_bytes(repo_root / relative)
    completed = subprocess.run(
        [
            str(TRUSTED_GIT),
            "--no-replace-objects",
            "hash-object",
            f"--path={relative}",
            "--stdin",
        ],
        cwd=repo_root,
        input=payload,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=False,
    )
    value = completed.stdout.decode("ascii", errors="strict").strip()
    if completed.returncode != 0 or not COMMIT_RE.fullmatch(value):
        raise PresealError(f"worktree blob could not be derived: {relative}")
    return value


def require_clean_checkout(repo_root: Path, expected_head: str) -> None:
    if str(git(repo_root, "rev-parse", "HEAD")) != require_commit(
        expected_head, "checkout head"
    ):
        raise PresealError("checkout HEAD differs from validated topology")
    if str(git(repo_root, "status", "--porcelain")):
        raise PresealError("preseal checkout is dirty")
    tracked = bytes(git(repo_root, "ls-files", "-v", "-z", text=False))
    flagged = [
        row.decode("utf-8", errors="replace")
        for row in tracked.split(b"\0")
        if row and not row.startswith(b"H ")
    ]
    if flagged:
        raise PresealError(
            "preseal checkout uses hidden index flags: " + ", ".join(flagged)
        )


def diff_rows(repo_root: Path, base: str, target: str) -> list[dict[str, Any]]:
    output = str(
        git(
            repo_root,
            "diff-tree",
            "--no-commit-id",
            "--name-status",
            "--find-renames",
            "-r",
            require_commit(base, "diff base"),
            require_commit(target, "diff target"),
        )
    )
    rows: list[dict[str, Any]] = []
    for line in output.splitlines() if output else []:
        fields = line.split("\t")
        if len(fields) != 2 or fields[0] not in {"A", "M", "D"}:
            raise PresealError("preseal recipe contains a rename, type change, or malformed row")
        status_value, relative = fields
        content_commit = target
        if status_value == "D":
            binding = RETIRED_SOURCE_LINKS.get(relative)
            if binding is None and base == ROOT_CLEANUP_BASE:
                binding = ROOT_CLEANUP_BLOBS.get(relative)
            if binding is None:
                raise PresealError(f"preseal recipe deletion is not allowed: {relative}")
            mode, blob = binding
            entry = str(git(repo_root, "ls-tree", base, "--", relative))
            if entry != f"{mode} blob {blob}\t{relative}" or commit_path_exists(repo_root, target, relative):
                raise PresealError(f"retired source link differs from exact base or remains in target: {relative}")
            content_commit = base
        elif relative not in ALLOWED_RECIPE_PATHS:
            reviewed_sources = {
                WINDOWS_INTEGRATION_BASE: WINDOWS_INTEGRATION_BLOBS,
                WINDOWS_EXPORT_BASE: WINDOWS_EXPORT_BLOBS,
                RULES_SETUP_BASE: RULES_SETUP_BLOBS,
                RULES_DISPLAY_BASE: RULES_DISPLAY_BLOBS,
                DESKTOP_LOCAL_PLAY_BASE: DESKTOP_LOCAL_PLAY_BLOBS,
                COMPACT_PLAY_BASE: COMPACT_PLAY_BLOBS,
                HTTP_PLAY_BASE: HTTP_PLAY_BLOBS,
                CREATION_FOOTER_BASE: CREATION_FOOTER_BLOBS,
                ATTRIBUTE_TRACK_BASE: ATTRIBUTE_TRACK_BLOBS,
                EXTENSIONS_SERVICE_BASE: EXTENSIONS_SERVICE_BLOBS,
                LOCAL_PLAY_LOAD_WAIT_BASE: LOCAL_PLAY_LOAD_WAIT_BLOBS,
                LOCAL_PLAY_RECOVERY_BASE: LOCAL_PLAY_RECOVERY_BLOBS,
                ALICE_GM_CONSTRAINTS_BASE: ALICE_GM_CONSTRAINTS_BLOBS,
                TECHNOMANCER_SPRITES_BASE: TECHNOMANCER_SPRITES_BLOBS,
                ROAMING_REVIEW_BASE: ROAMING_REVIEW_BLOBS,
                LINKED_TRANSFER_BASE: LINKED_TRANSFER_BLOBS,
                ALLOCATION_SLIDERS_BASE: ALLOCATION_SLIDERS_BLOBS,
                API_PACKAGE_MODE_BASE: API_PACKAGE_MODE_BLOBS,
                LIFE_METHOD_BASE: LIFE_METHOD_BLOBS,
                FRIDAY_ORIGIN_BASE: FRIDAY_ORIGIN_BLOBS,
                ALICE_REVIEW_BASE: ALICE_REVIEW_BLOBS,
                ALICE_NOTES_BASE: ALICE_NOTES_BLOBS,
                ABOUT_VERSION_BASE: ABOUT_VERSION_BLOBS,
                READY_ROUTES_BASE: READY_ROUTES_BLOBS,
            }.get(base, {})
            if (relative not in reviewed_sources
                    or commit_blob(repo_root, target, relative) != reviewed_sources[relative]):
                raise PresealError(f"preseal recipe path is not allowed: {relative}")
        payload = commit_bytes(repo_root, content_commit, relative)
        rows.append(
            {
                "blob": commit_blob(repo_root, content_commit, relative),
                "path": relative,
                "sha256": sha256_bytes(payload),
                "sizeBytes": len(payload),
                "status": status_value,
            }
        )
    rows.sort(key=lambda row: row["path"])
    if not rows:
        raise PresealError("preseal recipe change inventory is empty")
    return rows


def lock_rows(repo_root: Path, base: str) -> list[dict[str, Any]]:
    rows: list[dict[str, Any]] = []
    for relative in CANONICAL_LOCK_PATHS:
        payload = commit_bytes(repo_root, base, relative)
        rows.append(
            {
                "blob": commit_blob(repo_root, base, relative),
                "path": relative,
                "sha256": sha256_bytes(payload),
                "sizeBytes": len(payload),
            }
        )
    return rows


def load_commit_json(repo_root: Path, commit: str, relative: str) -> dict[str, Any]:
    try:
        value = json.loads(commit_bytes(repo_root, commit, relative))
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise PresealError(f"{relative} is not valid JSON") from exc
    if not isinstance(value, dict):
        raise PresealError(f"{relative} is not a JSON object")
    return value


def validate_oracle_at_recipe(
    repo_root: Path, recipe_commit: str, oracle: object
) -> dict[str, Any]:
    """Validate an oracle against the exact recipe that published it.

    Retained markers must remain verifiable after a later recipe rotates the
    next-authority fixture.  The marker carries its historical oracle, while
    the new recipe carries NEXT_AUTHORITY_ORACLE.  Both are accepted only when
    their fixture bytes, blob identity, canonical semantics, and closed shape
    agree at their respective recipe commits.
    """

    if not isinstance(oracle, dict) or set(oracle) != {
        "canonicalLock",
        "producerLock",
    }:
        raise PresealError("preseal authority oracle shape is invalid")
    canonical = oracle.get("canonicalLock")
    producer = oracle.get("producerLock")
    if not isinstance(canonical, dict) or set(canonical) != {
        "blob",
        "commit",
        "fixturePath",
        "path",
        "rawSha256",
        "rawSizeBytes",
        "semanticCanonicalSha256",
        "semanticCanonicalSizeBytes",
        "tree",
    }:
        raise PresealError("preseal canonical-lock oracle shape is invalid")
    if producer != {
        "absentAtCommit": True,
        "path": "config/ui-owner-package-plane.lock.json",
    }:
        raise PresealError("preseal producer-lock oracle shape is invalid")
    if (
        canonical.get("fixturePath") != ORACLE_FIXTURE_PATH
        or canonical.get("path") != "config/package-plane.lock.json"
        or not COMMIT_RE.fullmatch(str(canonical.get("blob", "")))
        or not COMMIT_RE.fullmatch(str(canonical.get("commit", "")))
        or not TREE_RE.fullmatch(str(canonical.get("tree", "")))
        or not re.fullmatch(r"^[0-9a-f]{64}$", str(canonical.get("rawSha256", "")))
        or not re.fullmatch(
            r"^[0-9a-f]{64}$", str(canonical.get("semanticCanonicalSha256", ""))
        )
        or not isinstance(canonical.get("rawSizeBytes"), int)
        or not isinstance(canonical.get("semanticCanonicalSizeBytes"), int)
    ):
        raise PresealError("preseal canonical-lock oracle metadata is invalid")

    recipe = require_commit(recipe_commit, "oracle recipe")
    payload = commit_bytes(repo_root, recipe, ORACLE_FIXTURE_PATH)
    if (
        commit_blob(repo_root, recipe, ORACLE_FIXTURE_PATH) != canonical["blob"]
        or len(payload) != canonical["rawSizeBytes"]
        or sha256_bytes(payload) != canonical["rawSha256"]
    ):
        raise PresealError("preseal recipe oracle fixture differs from fixed bytes")
    try:
        value = json.loads(payload)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise PresealError("preseal recipe oracle fixture is not JSON") from exc
    canonical_payload = canonical_json_bytes(value)
    if (
        not isinstance(value, dict)
        or len(canonical_payload) != canonical["semanticCanonicalSizeBytes"]
        or sha256_bytes(canonical_payload) != canonical["semanticCanonicalSha256"]
        or value.get("contractVersion") != 10
        or "uiOwnerFeed" in value
        or not isinstance(value.get("consumer"), dict)
    ):
        raise PresealError("preseal recipe oracle fixture semantics differ")
    # The exact fixture bytes bind membership to this historical recipe.
    # Do not apply today's member count to an older, already sealed marker.
    # Actual package consumption additionally enforces that recipe's exact
    # EXPECTED_CONSUMER_SOURCE_FILES set; preseal grants no consumer authority.
    source_files = value["consumer"].get("sourceFiles")
    if (
        not isinstance(source_files, dict)
        or not source_files
        or producer["path"] in source_files
    ):
        raise PresealError("preseal recipe oracle source-file map is invalid")
    for relative, digest in source_files.items():
        if (
            not isinstance(relative, str)
            or not relative
            or "\\" in relative
            or "\x00" in relative
            or PurePosixPath(relative).is_absolute()
            or any(part in {"", ".", ".."} for part in relative.split("/"))
            or not isinstance(digest, str)
            or not SHA256_RE.fullmatch(digest)
        ):
            raise PresealError("preseal recipe oracle source-file map is invalid")
    return json.loads(json.dumps(oracle))


_history_results: ContextVar[dict[tuple, str] | None] = ContextVar(
    "preseal_history_results", default=None
)


def _run_history_steps(initial):
    """Evaluate dependent checks without putting history on the Python stack.

    Each yielded generator is one dependency. Send its result (or throw its
    failure) back into its caller so the sealed/recovery fallback and all
    checks after a dependency retain their ordinary call semantics.
    """
    pending = [initial]
    result = None
    error = None
    try:
        while pending:
            try:
                if error is None:
                    dependency = pending[-1].send(result)
                else:
                    failure, error = error, None
                    dependency = pending[-1].throw(failure)
            except StopIteration as finished:
                pending.pop()
                result = finished.value
            except Exception as failure:
                pending.pop()
                result, error = None, failure
            else:
                pending.append(dependency)
                result = None
        if error is not None:
            raise error
        return result
    finally:
        for step in reversed(pending):
            step.close()


def _history_validation(validate, *, memoize=False):
    def steps(repo_root: Path, *args, **kwargs):
        results = _history_results.get()
        assert results is not None
        key = None
        if memoize:
            key = (validate.__name__, repo_root.resolve(), *args, tuple(sorted(kwargs.items())))
            if key in results:
                return results[key]
        result = validate(repo_root, *args, **kwargs)
        if isinstance(result, GeneratorType):
            result = yield result
        if key is not None:
            results[key] = result
        return result

    @wraps(validate)
    def checked(repo_root: Path, *args, **kwargs):
        token = None
        if _history_results.get() is None:
            token = _history_results.set({})
        try:
            return _run_history_steps(steps(repo_root, *args, **kwargs))
        finally:
            if token is not None:
                _history_results.reset(token)

    checked._history_steps = steps
    return checked


def _memoize_history_validation(validate):
    """Cache only successful exact repository/commit/arguments in this traversal.

    Recovery depth remains part of the key. Neither failures nor mutable
    checkout checks are cached, and no result survives the top-level call,
    including exceptional exits.
    """
    return _history_validation(validate, memoize=True)


def unwrap_published_marker(repo_root: Path, marker_commit: str) -> str:
    """Unwrap only an unchanged merge of the marker onto its exact recipe base.

    This proves the wrapper shape only. Callers still authenticate the marker,
    recipe diff, prior history and unchanged locks below.
    """

    published = require_commit(marker_commit, "published preseal marker")
    published_parents = parents(repo_root, published)
    if len(published_parents) == 1:
        return published
    if len(published_parents) != 2:
        raise PresealError("published preseal marker has unexpected parents")
    base, marker = published_parents
    if tree(repo_root, published) != tree(repo_root, marker):
        raise PresealError("published preseal merge tree differs from marker")
    marker_parents = parents(repo_root, marker)
    if len(marker_parents) != 1 or parents(repo_root, marker_parents[0]) != [base]:
        raise PresealError("published preseal merge does not bind the exact recipe base")
    retained = load_marker_bytes(commit_bytes(repo_root, marker, MARKER_PATH))
    if retained.get("baseCommit") != base:
        raise PresealError("published preseal merge base differs from retained marker")
    return marker


@_history_validation
def unwrap_seal_commit(repo_root: Path, sealed_commit: str) -> str:
    sealed = require_commit(sealed_commit, "sealed commit")
    sealed_parents = parents(repo_root, sealed)
    if len(sealed_parents) == 2:
        base_parent, candidate = sealed_parents
        if tree(repo_root, sealed) != tree(repo_root, candidate):
            raise PresealError("sealed pull-request merge tree differs from seal")
        candidate_parents = parents(repo_root, candidate)
        if candidate_parents != [base_parent]:
            if (
                len(candidate_parents) != 1
                or unwrap_published_marker(repo_root, base_parent) != candidate_parents[0]
            ):
                raise PresealError("sealed pull-request merge parents are not exact")
            yield validate_existing_unsealed_marker._history_steps(repo_root, base_parent)
        return candidate
    if len(sealed_parents) != 1:
        raise PresealError("sealed preseal topology has unexpected parents")
    return sealed


@_memoize_history_validation
def validate_existing_sealed_marker(repo_root: Path, sealed_commit: str) -> str:
    """Validate one retained marker transaction and return its published Q commit."""

    sealed = require_commit(sealed_commit, "sealed base")
    if not commit_path_exists(repo_root, sealed, MARKER_PATH):
        raise PresealError("sealed base does not retain a preseal marker")
    seal = yield unwrap_seal_commit._history_steps(repo_root, sealed)
    marker_parents = parents(repo_root, seal)
    if len(marker_parents) != 1:
        raise PresealError("seal is not the sole child of its marker commit")
    marker_commit = marker_parents[0]
    if len(parents(repo_root, marker_commit)) == 2:
        # Strict protected branches require the seal to descend from current
        # main. Authenticate its exact published marker without rewriting the
        # original recipe identity recorded by the package producer.
        marker_commit = yield validate_existing_unsealed_marker._history_steps(
            repo_root, marker_commit
        )
    recipe_parents = parents(repo_root, marker_commit)
    if len(recipe_parents) != 1:
        raise PresealError("retained marker commit has unexpected parents")
    recipe = recipe_parents[0]
    marker = load_marker_bytes(commit_bytes(repo_root, marker_commit, MARKER_PATH))
    marker_base = require_commit(str(marker.get("baseCommit", "")), "retained marker base")
    historical_oracle = validate_oracle_at_recipe(
        repo_root, recipe, marker.get("nextAuthorityOracle")
    )
    expected = yield expected_marker._history_steps(
        repo_root,
        marker_base,
        recipe,
        next_authority_oracle=historical_oracle,
    )
    if marker != expected:
        raise PresealError("retained marker is not its exact prior transaction")
    if commit_blob(repo_root, seal, MARKER_PATH) != commit_blob(
        repo_root, marker_commit, MARKER_PATH
    ):
        raise PresealError("seal changed the retained preseal marker")
    output = str(
        git(
            repo_root,
            "diff-tree",
            "--no-commit-id",
            "--name-only",
            "-r",
            marker_commit,
            seal,
        )
    )
    if sorted(output.splitlines()) != sorted(CANONICAL_LOCK_PATHS):
        raise PresealError("seal did not change exactly the two canonical locks")
    consumer_lock = load_commit_json(
        repo_root, seal, "config/package-plane.lock.json"
    )
    owner_lock = load_commit_json(
        repo_root, seal, "config/ui-owner-package-plane.lock.json"
    )
    ui_owner_feed = consumer_lock.get("uiOwnerFeed")
    if (
        not isinstance(ui_owner_feed, dict)
        or ui_owner_feed.get("packageRecipeCommit") != marker_commit
        or owner_lock.get("packageRecipeCommit") != marker_commit
    ):
        raise PresealError("sealed locks do not bind the retained recipe commit")
    return marker_commit


@_memoize_history_validation
def validate_existing_unsealed_marker(
    repo_root: Path, marker_commit: str, *, _depth: int = 0
) -> str:
    """Authenticate every recovery transaction back to its prior sealed base."""

    if _depth >= MAX_UNSEALED_RECOVERY_DEPTH:
        raise PresealError("unsealed preseal recovery history exceeds its bounded depth")
    published = unwrap_published_marker(repo_root, marker_commit)
    if not commit_path_exists(repo_root, published, MARKER_PATH):
        raise PresealError("unsealed preseal base does not retain a marker")
    marker_parents = parents(repo_root, published)
    if len(marker_parents) != 1:
        raise PresealError("unsealed preseal marker has unexpected parents")
    recipe = marker_parents[0]
    recipe_parents = parents(repo_root, recipe)
    if len(recipe_parents) != 1:
        raise PresealError("unsealed preseal recipe has unexpected parents")
    original_base = recipe_parents[0]
    base_has_marker = commit_path_exists(repo_root, original_base, MARKER_PATH)
    recipe_has_marker = commit_path_exists(repo_root, recipe, MARKER_PATH)
    if base_has_marker != recipe_has_marker or (
        base_has_marker
        and commit_blob(repo_root, original_base, MARKER_PATH)
        != commit_blob(repo_root, recipe, MARKER_PATH)
    ):
        raise PresealError("unsealed preseal recipe changed the retained marker")
    marker_diff = str(
        git(
            repo_root,
            "diff-tree",
            "--no-commit-id",
            "--name-status",
            "-r",
            recipe,
            published,
        )
    )
    expected_marker_status = "M" if base_has_marker else "A"
    if marker_diff != f"{expected_marker_status}\t{MARKER_PATH}":
        raise PresealError("unsealed preseal base is not an exact marker-only commit")
    marker = load_marker_bytes(commit_bytes(repo_root, published, MARKER_PATH))
    historical_oracle = validate_oracle_at_recipe(
        repo_root, recipe, marker.get("nextAuthorityOracle")
    )
    expected = yield expected_marker._history_steps(
        repo_root,
        original_base,
        recipe,
        next_authority_oracle=historical_oracle,
        _unsealed_depth=_depth + 1,
    )
    if marker != expected:
        raise PresealError("unsealed preseal base marker differs from its exact transaction")
    for relative in CANONICAL_LOCK_PATHS:
        if commit_blob(repo_root, published, relative) != commit_blob(
            repo_root, recipe, relative
        ):
            raise PresealError("unsealed preseal base changed a canonical sealed lock")
    return published


@_history_validation
def expected_marker(
    repo_root: Path,
    base: str,
    recipe: str,
    *,
    next_authority_oracle: object | None = None,
    _unsealed_depth: int = 0,
) -> dict[str, Any]:
    base_exact = require_commit(base, "preseal base")
    recipe_exact = require_commit(recipe, "preseal recipe")
    if parents(repo_root, recipe_exact) != [base_exact]:
        raise PresealError("recipe commit is not the sole direct child of base")
    base_has_marker = commit_path_exists(repo_root, base_exact, MARKER_PATH)
    if base_has_marker:
        try:
            yield validate_existing_sealed_marker._history_steps(repo_root, base_exact)
        except PresealError:
            try:
                yield validate_existing_unsealed_marker._history_steps(
                    repo_root, base_exact, _depth=_unsealed_depth
                )
            except PresealError as unsealed_error:
                raise PresealError(
                    "preseal base is neither an exact seal nor an authenticated recovery history"
                ) from unsealed_error
    recipe_has_marker = commit_path_exists(repo_root, recipe_exact, MARKER_PATH)
    if base_has_marker != recipe_has_marker or (
        base_has_marker
        and commit_blob(repo_root, base_exact, MARKER_PATH)
        != commit_blob(repo_root, recipe_exact, MARKER_PATH)
    ):
        raise PresealError("recipe commit changed the retained preseal marker")
    for relative in CANONICAL_LOCK_PATHS:
        if commit_blob(repo_root, recipe_exact, relative) != commit_blob(
            repo_root, base_exact, relative
        ):
            raise PresealError("preseal recipe changed a canonical sealed lock")
    oracle = validate_oracle_at_recipe(
        repo_root,
        recipe_exact,
        NEXT_AUTHORITY_ORACLE
        if next_authority_oracle is None
        else next_authority_oracle,
    )
    return {
        "allowedSealChanges": list(CANONICAL_LOCK_PATHS),
        "authority": False,
        "baseCommit": base_exact,
        "baseTree": tree(repo_root, base_exact),
        "canonicalSealedLocks": lock_rows(repo_root, base_exact),
        "contractName": CONTRACT_NAME,
        "contractVersion": 2,
        "markerPath": MARKER_PATH,
        "nextAuthorityOracle": oracle,
        "packageConsumerClaim": False,
        "publicationAuthorized": False,
        "recipeChanges": diff_rows(repo_root, base_exact, recipe_exact),
        "recipeTree": tree(repo_root, recipe_exact),
        "releaseClaim": False,
    }


def load_marker_bytes(payload: bytes) -> dict[str, Any]:
    try:
        value = json.loads(payload)
    except (UnicodeDecodeError, json.JSONDecodeError) as exc:
        raise PresealError("preseal marker is not canonical JSON") from exc
    if not isinstance(value, dict) or canonical_json_bytes(value) != payload:
        raise PresealError("preseal marker bytes are not canonical")
    return value


def unwrap_checkout(
    repo_root: Path, *, base: str, head: str, checkout: str
) -> bool:
    base_exact = require_commit(base, "event base")
    head_exact = require_commit(head, "event head")
    checkout_exact = require_commit(checkout, "checkout commit")
    if checkout_exact == head_exact:
        return False
    checkout_parents = parents(repo_root, checkout_exact)
    if checkout_parents != [base_exact, head_exact]:
        raise PresealError("checkout is not the exact pull-request merge topology")
    if tree(repo_root, checkout_exact) != tree(repo_root, head_exact):
        raise PresealError("pull-request merge tree differs from exact head")
    return True


def validate_preseal(
    repo_root: Path, *, base: str, head: str, checkout: str | None = None
) -> dict[str, Any]:
    root = repo_root.resolve()
    head_exact = require_commit(head, "preseal head")
    checkout_exact = checkout or str(git(root, "rev-parse", "HEAD"))
    synthetic = unwrap_checkout(root, base=base, head=head_exact, checkout=checkout_exact)
    require_clean_checkout(root, checkout_exact)
    base_has_marker = commit_path_exists(root, base, MARKER_PATH)
    if not commit_path_exists(root, head_exact, MARKER_PATH) or (
        base_has_marker
        and commit_blob(root, base, MARKER_PATH)
        == commit_blob(root, head_exact, MARKER_PATH)
    ):
        raise PresealError("preseal marker must be added or refreshed exactly once")
    head_parents = parents(root, head_exact)
    if len(head_parents) != 1:
        raise PresealError("preseal marker commit must have one recipe parent")
    recipe = head_parents[0]
    if parents(root, recipe) != [require_commit(base, "preseal base")]:
        raise PresealError("preseal recipe topology is not exact")
    marker_diff = str(
        git(root, "diff-tree", "--no-commit-id", "--name-status", "-r", recipe, head_exact)
    )
    expected_marker_status = "M" if base_has_marker else "A"
    if marker_diff != f"{expected_marker_status}\t{MARKER_PATH}":
        raise PresealError("preseal head is not a marker-only commit")
    payload = commit_bytes(root, head_exact, MARKER_PATH)
    marker = load_marker_bytes(payload)
    expected = expected_marker(root, base, recipe)
    if marker != expected:
        raise PresealError("preseal marker differs from exact recipe authority")
    for row in [*marker["recipeChanges"], *marker["canonicalSealedLocks"]]:
        relative = row["path"]
        if row.get("status") == "D":
            try:
                (root / relative).lstat()
            except FileNotFoundError:
                pass
            except OSError:
                raise PresealError(f"retired source link absence cannot be checked: {relative}") from None
            else:
                raise PresealError(f"retired source link path was resurrected: {relative}")
        elif worktree_blob(root, relative) != row["blob"]:
            raise PresealError(f"worktree bytes differ from reviewed preseal input: {relative}")
    if worktree_blob(root, MARKER_PATH) != commit_blob(root, head_exact, MARKER_PATH):
        raise PresealError("worktree marker differs from exact head")
    return {
        "authority": False,
        "baseCommit": require_commit(base, "preseal base"),
        "baseTree": marker["baseTree"],
        "canonicalSealedLocks": marker["canonicalSealedLocks"],
        "consumerVerification": {
            "performed": False,
            "reason": "split-preseal-does-not-authorize-package-consumption",
            "status": "not_run_preseal",
        },
        "contractName": RECEIPT_CONTRACT,
        "contractVersion": 2,
        "generatedAt": datetime.now(UTC)
        .replace(microsecond=0)
        .isoformat()
        .replace("+00:00", "Z"),
        "packageConsumerClaim": False,
        "nextAuthorityOracle": marker["nextAuthorityOracle"],
        "presealHeadCommit": head_exact,
        "presealHeadTree": tree(root, head_exact),
        "presealMarker": {
            "blob": commit_blob(root, head_exact, MARKER_PATH),
            "path": MARKER_PATH,
            "sha256": sha256_bytes(payload),
            "sizeBytes": len(payload),
        },
        "publicationAuthorized": False,
        "recipeCommitObserved": recipe,
        "recipeTree": marker["recipeTree"],
        "releaseClaim": False,
        "reviewedChanges": marker["recipeChanges"],
        "status": "preseal_validated",
        "syntheticPullRequestMerge": synthetic,
    }


def detect_mode(repo_root: Path, *, base: str, head: str) -> str:
    base_has = commit_path_exists(repo_root, base, MARKER_PATH)
    head_has = commit_path_exists(repo_root, head, MARKER_PATH)
    if base_has and not head_has:
        raise PresealError("retained preseal marker was deleted")
    marker_changed = head_has and (
        not base_has
        or commit_blob(repo_root, base, MARKER_PATH)
        != commit_blob(repo_root, head, MARKER_PATH)
    )
    return "preseal" if marker_changed else "sealed"


def resolve_dispatch_base(repo_root: Path, *, head: str) -> str:
    """Resolve the exact event base for a manual run at a linear main HEAD."""

    head_exact = require_commit(head, "dispatch head")
    head_parents = parents(repo_root, head_exact)
    if len(head_parents) != 1:
        raise PresealError("dispatch head is not on exact linear history")
    parent = head_parents[0]
    marker_diff = str(
        git(
            repo_root,
            "diff-tree",
            "--no-commit-id",
            "--name-status",
            "-r",
            parent,
            head_exact,
        )
    )
    if marker_diff in {f"A\t{MARKER_PATH}", f"M\t{MARKER_PATH}"}:
        marker = load_marker_bytes(commit_bytes(repo_root, head_exact, MARKER_PATH))
        return require_commit(str(marker.get("baseCommit", "")), "dispatch marker base")
    return parent


def validate_marker_seal_topology(
    repo_root: Path, *, sealed_commit: str, locked_recipe_commit: str
) -> None:
    """Apply extra strict topology when a retained preseal marker is present."""

    root = repo_root.resolve()
    sealed = require_commit(sealed_commit, "sealed commit")
    if not commit_path_exists(root, sealed, MARKER_PATH):
        if any(commit_path_exists(root, parent, MARKER_PATH) for parent in parents(root, sealed)):
            raise PresealError("sealed commit deleted the retained preseal marker")
        return
    recipe = validate_existing_sealed_marker(root, sealed)
    if recipe != require_commit(locked_recipe_commit, "locked recipe commit"):
        raise PresealError("sealed lock is not bound to the retained preseal recipe")


def write_absent(path: Path, payload: bytes) -> None:
    if path.exists() or path.is_symlink():
        raise PresealError(f"output already exists: {path}")
    path.parent.mkdir(parents=True, exist_ok=True)
    descriptor = os.open(
        path,
        os.O_WRONLY | os.O_CREAT | os.O_EXCL | getattr(os, "O_NOFOLLOW", 0),
        0o600,
    )
    try:
        offset = 0
        while offset < len(payload):
            written = os.write(descriptor, payload[offset:])
            if written <= 0:
                raise PresealError("output write was partial")
            offset += written
        os.fsync(descriptor)
    finally:
        os.close(descriptor)


def write_or_refresh_marker(
    repo_root: Path, *, recipe_commit: str, output: Path, payload: bytes
) -> None:
    root = repo_root.resolve()
    target = output.absolute()
    canonical_target = root / MARKER_PATH
    if target != canonical_target:
        raise PresealError("marker output must be the canonical in-repo marker path")
    recipe = require_commit(recipe_commit, "marker recipe")
    recipe_has_marker = commit_path_exists(root, recipe, MARKER_PATH)
    if not recipe_has_marker:
        write_absent(target, payload)
        return
    if worktree_blob(root, MARKER_PATH) != commit_blob(root, recipe, MARKER_PATH):
        raise PresealError("retained marker worktree bytes differ from recipe")
    temporary = target.with_name(
        f".{target.name}.{os.getpid()}.{secrets.token_hex(8)}.tmp"
    )
    try:
        write_absent(temporary, payload)
        os.replace(temporary, target)
        directory = os.open(target.parent, os.O_RDONLY | getattr(os, "O_DIRECTORY", 0))
        try:
            os.fsync(directory)
        finally:
            os.close(directory)
    finally:
        try:
            temporary.unlink()
        except FileNotFoundError:
            pass


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo-root", type=Path, default=Path(__file__).resolve().parents[2])
    parser.add_argument("--base")
    parser.add_argument("--head", required=True)
    parser.add_argument("--checkout")
    parser.add_argument("--receipt-output", type=Path)
    parser.add_argument("--write-marker", type=Path)
    parser.add_argument("--detect", action="store_true")
    parser.add_argument("--resolve-dispatch-base", action="store_true")
    return parser.parse_args()


def main() -> int:
    args = parse_args()
    root = args.repo_root.resolve()
    try:
        if sum(
            (
                args.detect,
                args.resolve_dispatch_base,
                args.write_marker is not None,
                args.receipt_output is not None,
            )
        ) != 1:
            raise PresealError(
                "choose exactly one of --detect, --resolve-dispatch-base, "
                "--write-marker, or --receipt-output"
            )
        if args.resolve_dispatch_base:
            print(resolve_dispatch_base(root, head=args.head))
            return 0
        if args.base is None:
            raise PresealError("--base is required for this operation")
        if args.detect:
            print(detect_mode(root, base=args.base, head=args.head))
            return 0
        if args.write_marker is not None:
            if str(git(root, "rev-parse", "HEAD")) != require_commit(args.head, "recipe head"):
                raise PresealError("marker must be generated from the exact recipe checkout")
            require_clean_checkout(root, args.head)
            marker = expected_marker(root, args.base, args.head)
            write_or_refresh_marker(
                root,
                recipe_commit=args.head,
                output=args.write_marker,
                payload=canonical_json_bytes(marker),
            )
            print(f"split-preseal:marker={args.write_marker.absolute()}")
            return 0
        assert args.receipt_output is not None
        if not args.receipt_output.is_absolute():
            raise PresealError("receipt output must be absolute")
        receipt = validate_preseal(
            root,
            base=args.base,
            head=args.head,
            checkout=args.checkout,
        )
        write_absent(args.receipt_output, canonical_json_bytes(receipt))
        print(f"split-preseal:receipt={args.receipt_output}")
        return 0
    except (PresealError, OSError, subprocess.SubprocessError) as exc:
        print(f"split-preseal:error: {exc}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
