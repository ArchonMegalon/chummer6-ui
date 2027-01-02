from __future__ import annotations

import importlib.util
import json
import subprocess
import sys
from pathlib import Path
from types import ModuleType

import pytest


REPO_ROOT = Path(__file__).resolve().parents[1]
SCRIPT = REPO_ROOT / "scripts" / "ai" / "verify_split_preseal_publication.py"
PULL_REQUEST_WORKFLOW = REPO_ROOT / ".github" / "workflows" / "pull-request-ci.yml"
MAIN_WORKFLOW = REPO_ROOT / ".github" / "workflows" / "current-main-package-plane.yml"


def load_module() -> ModuleType:
    spec = importlib.util.spec_from_file_location("split_preseal", SCRIPT)
    assert spec is not None and spec.loader is not None
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


preseal = load_module()


def test_installer_acceptance_helpers_have_exact_recipe_membership() -> None:
    assert {
        "scripts/win004-acceptance.ps1",
        "scripts/ai/pinned_windows_owner_feed.py",
        ".codex-design/product/ARCHITECTURE.md",
        ".codex-design/product/.architecture-source.json",
        "tests/test_win004_start_failure_diag_privacy.py",
    } <= preseal.ALLOWED_RECIPE_PATHS
    assert ".codex-design/product/OTHER.md" not in preseal.ALLOWED_RECIPE_PATHS
    assert "scripts/win004-unreviewed-helper.ps1" not in preseal.ALLOWED_RECIPE_PATHS
    assert preseal.MARKER_PATH not in preseal.ALLOWED_RECIPE_PATHS
    assert not set(preseal.CANONICAL_LOCK_PATHS) & preseal.ALLOWED_RECIPE_PATHS


def test_history_validation_reuses_success_only_inside_one_call_tree(tmp_path) -> None:
    calls = []

    @preseal._memoize_history_validation
    def history(root, commit, *, _depth=0):
        calls.append((root, commit, _depth))
        if commit != "0":
            prior = str(int(commit) - 1)
            assert (yield history._history_steps(root, prior, _depth=_depth)) == prior
            assert (yield history._history_steps(root, prior, _depth=_depth)) == prior
        return commit

    assert history(tmp_path, "8") == "8"
    assert len(calls) == 9  # A merge-shaped DAG must not replay 511 validations.
    assert preseal._history_results.get() is None
    assert history(tmp_path, "8") == "8"
    assert len(calls) == 18  # A later verification never trusts an earlier cache.


def test_history_cache_preserves_depth_repository_and_failures(tmp_path) -> None:
    calls = []

    @preseal._memoize_history_validation
    def history(root, commit, *, _depth=0):
        calls.append((root, commit, _depth))
        if commit == "bad" or _depth >= 1:
            raise preseal.PresealError("rejected exact history")
        return commit

    @preseal._memoize_history_validation
    def transaction(root, commit):
        assert (yield history._history_steps(root, commit)) == commit
        assert (yield history._history_steps(root, commit)) == commit
        assert (yield history._history_steps(root / "another-repository", commit)) == commit
        with pytest.raises(preseal.PresealError):
            yield history._history_steps(root, commit, _depth=1)
        for _ in range(2):
            with pytest.raises(preseal.PresealError):
                yield history._history_steps(root, "bad")
        raise preseal.PresealError("transaction failed")

    with pytest.raises(preseal.PresealError, match="transaction failed"):
        transaction(tmp_path, "same")
    assert len(calls) == 5
    assert preseal._history_results.get() is None
    assert history(tmp_path, "same") == "same"
    assert len(calls) == 6


@pytest.mark.parametrize("path", [
    "Chummer.Presentation/Creation/CompletionAnalysisProgress.cs",
    "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Qualities.cs",
    "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Search.cs",
    "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Skills.cs",
    "Chummer.CreationWizard.Presentation.Tests/CompletionKarmaRecommendationBuilderTests.Qualities.cs",
    "Chummer.CreationWizard.Presentation.Tests/CompletionKarmaRecommendationBuilderTests.Skills.cs",
])
@pytest.mark.parametrize("status", ["A", "M"])
def test_completion_karma_progress_has_exact_recipe_membership(tmp_path, monkeypatch, path, status) -> None:
    assert path in preseal.ALLOWED_RECIPE_PATHS
    assert path not in preseal.RETIRED_SOURCE_LINKS
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{path}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed completion Karma progress source")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for rejected_status, candidate in (
        ("D", path),
        ("A", "Chummer.Presentation/Creation/CompletionAnalysisProgress.Unreviewed.cs"),
        ("A", "Chummer.Presentation/Creation/CompletionRecommendationBuilder.Karma.Unreviewed.cs"),
        ("A", "Chummer.CreationWizard.Presentation.Tests/CompletionKarmaRecommendationBuilderTests.Unreviewed.cs"),
        ("M", preseal.MARKER_PATH),
        *(("M", name) for name in preseal.CANONICAL_LOCK_PATHS),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{rejected_status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_generate_releases_manifest_has_exact_recipe_membership(tmp_path, monkeypatch) -> None:
    path = "scripts/generate-releases-manifest.sh"
    assert path in preseal.ALLOWED_RECIPE_PATHS
    assert path not in preseal.RETIRED_SOURCE_LINKS
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"M\t{path}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"hub contract alignment")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "scripts/allowlist_unreviewed_genman.sh"),
        ("M", preseal.MARKER_PATH),
        *((("M", name) for name in preseal.CANONICAL_LOCK_PATHS)),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


@pytest.mark.parametrize("path", [
    "scripts/Chummer.KeyLockerSigner/Chummer.KeyLockerSigner.csproj",
    "scripts/Chummer.KeyLockerSigner/packages.lock.json",
    "tests/Chummer.KeyLockerSigner.FixtureTests/packages.lock.json",
    "tests/Chummer.KeyLockerSigner.FixtureTests/Program.cs",
])
def test_keylocker_dependency_fix_has_exact_recipe_membership(tmp_path, monkeypatch, path) -> None:
    assert path in preseal.ALLOWED_RECIPE_PATHS
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"M\t{path}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed signer dependency update")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "scripts/Chummer.KeyLockerSigner/Program.cs"),
        ("M", "scripts/Chummer.KeyLockerSigner/global.json"),
        ("M", "tests/Chummer.KeyLockerSigner.FixtureTests/UnreviewedFixture.cs"),
        ("M", preseal.MARKER_PATH),
        *(("M", name) for name in preseal.CANONICAL_LOCK_PATHS),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


@pytest.mark.parametrize("path", [
    "tests/test_preview_nightly_candidate_export.py",
    "tests/test_unsigned_windows_preview_native_evidence_workflows.py",
])
def test_preview_assertion_repair_has_exact_recipe_membership(tmp_path, monkeypatch, path) -> None:
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"M\t{path}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed existing CI assertion repair")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "tests/test_unreviewed_preview_override.py"),
        ("M", preseal.MARKER_PATH),
        *(("M", name) for name in preseal.CANONICAL_LOCK_PATHS),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_windows_installer_gate_test_has_exact_recipe_membership(tmp_path, monkeypatch) -> None:
    path = "tests/test_windows_installer_payload_gate.py"
    assert path in preseal.ALLOWED_RECIPE_PATHS
    assert path not in preseal.RETIRED_SOURCE_LINKS
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"M\t{path}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"hub contract alignment")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "tests/test_unreviewed_installer_gate.py"),
        ("M", preseal.MARKER_PATH),
        *((("M", name) for name in preseal.CANONICAL_LOCK_PATHS)),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_portal_lookup_correction_has_exact_recipe_membership(tmp_path, monkeypatch) -> None:
    path = "tests/test_portal_release_shelf_runtime.py"
    assert path in preseal.ALLOWED_RECIPE_PATHS
    assert path not in preseal.RETIRED_SOURCE_LINKS
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"M\t{path}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed portal lookup")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "tests/test_unreviewed_portal_lookup.py"),
        ("M", preseal.MARKER_PATH),
        *(("M", name) for name in preseal.CANONICAL_LOCK_PATHS),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_overview_restore_test_has_exact_recipe_membership(tmp_path, monkeypatch) -> None:
    path = "Chummer.Tests/Presentation/WorkspaceOverviewStateFactoryTests.cs"
    assert path in preseal.ALLOWED_RECIPE_PATHS
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed restore test")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    for status in ("A", "M"):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{path}")
        assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "Chummer.Tests/Presentation/UnreviewedRestoreTests.cs"),
        ("M", preseal.MARKER_PATH),
        *(("M", name) for name in preseal.CANONICAL_LOCK_PATHS),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_life_book_inputs_are_explicit_preseal_recipe_paths() -> None:
    assert {
        "Chummer.Presentation/OriginBooks/OriginBookAuthoringSource.cs",
        "Chummer.Presentation/OriginBooks/OriginBookChapterText.cs",
        "Chummer.Presentation/OriginBooks/OriginBookProseDraft.cs",
        "Chummer.Presentation/Overview/DesktopDialogFactory.cs",
        "Chummer.Tests/Presentation/DesktopDialogFactoryTests.cs",
        "Chummer.CreationWizard.Presentation.Tests/Sr6BuildMethodSelectionTests.cs",
    } <= preseal.ALLOWED_RECIPE_PATHS
    assert "Chummer.Presentation/OriginBooks/UnreviewedAuthoring.cs" not in preseal.ALLOWED_RECIPE_PATHS


def test_owner_refresh_contract_test_has_exact_recipe_membership(tmp_path, monkeypatch) -> None:
    path = "Chummer.CreationWizard.Presentation.Tests/OwnerBoundWorkspaceRefreshContractTests.cs"
    assert path in preseal.ALLOWED_RECIPE_PATHS
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"owner-bound refresh contract")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    for status in ("A", "M"):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{path}")
        assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)[0]["path"] == path
    for status, candidate in (
        ("D", path),
        ("M", "Chummer.CreationWizard.Presentation.Tests/UnreviewedRefreshTests.cs"),
        ("M", preseal.MARKER_PATH),
        *(("M", name) for name in preseal.CANONICAL_LOCK_PATHS),
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"{status}\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_linked_character_preview_inputs_are_explicit_preseal_recipe_paths() -> None:
    assert {
        "Chummer.Presentation/Overview/WorkspaceLinkedCharacterMutationPreview.cs",
        "Chummer.Tests/Presentation/WorkspaceXmlMutationCatalogTests.cs",
        "Chummer.Tests/Presentation/CharacterOverviewPresenterTests.cs",
        "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj",
    } <= preseal.ALLOWED_RECIPE_PATHS
    assert "Chummer.Presentation/Overview/UnreviewedMutation.cs" not in preseal.ALLOWED_RECIPE_PATHS


def test_android_import_responsiveness_inputs_are_explicit_preseal_recipe_paths() -> None:
    assert {
        "Chummer.Desktop.Runtime/GrantBoundDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/IDesktopWorkspaceRoamingSync.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.cs",
        "Chummer.Desktop.Runtime.Tests/Chummer.Desktop.Runtime.Tests.csproj",
        "Chummer.Tests/InProcessChummerClientRulesetPluginTests.cs",
    } <= preseal.ALLOWED_RECIPE_PATHS


def test_career_profile_recipe_membership_is_exact_and_non_authoritative(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch,
) -> None:
    members = {
        "Chummer.Presentation/Overview/CareerSettingsProfileResolver.cs",
        "Chummer.Presentation/Overview/CareerSkillRatingSourceProjection.cs",
        "Chummer.Tests/Presentation/CareerFreeSkillRatingTests.cs",
        "Chummer.Presentation/Overview/WorkspaceXmlMutationCatalog.cs",
        "Chummer.Tests/Chummer.CareerKnowledge.Presentation.Tests.csproj",
        *{
            f"Chummer.Presentation/Overview/Career{family}{suffix}.cs"
            for family in ("ActiveSkillAdvance", "AttributeAdvance", "KnowledgeSkillAdvance",
                           "SkillGroupAdvance", "SkillSpecialization")
            for suffix in ("EditRequest", "Mutation")
        },
        *{
            f"Chummer.Tests/Presentation/Career{family}ParityTests.cs"
            for family in ("ActiveSkillAdvance", "AttributeAdvance", "KnowledgeSkillAdvance",
                           "SkillGroupAdvance", "SkillSpecialization")
        },
    }
    assert members <= preseal.ALLOWED_RECIPE_PATHS
    assert not set(preseal.CANONICAL_LOCK_PATHS) & preseal.ALLOWED_RECIPE_PATHS
    assert preseal.MARKER_PATH not in preseal.ALLOWED_RECIPE_PATHS
    for candidate in (
        "Chummer.Presentation/Overview/CareerUnreviewedMutation.cs",
        "Chummer.Tests/Presentation/CareerUnreviewedParityTests.cs",
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"M\t{candidate}")
        with pytest.raises(preseal.PresealError, match="not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_native_character_settings_partial_save_inputs_are_explicit_preseal_recipe_paths() -> None:
    assert {
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Dialogs.cs",
        "Chummer.Presentation/Overview/Chummer5CharacterSettingsProfiles.cs",
        "Chummer.Presentation/Overview/DesktopDialogFactory.CharacterSettings.cs",
        "Chummer.Tests/Presentation/Chummer5CharacterSettingsProfilesTests.cs",
    } <= preseal.ALLOWED_RECIPE_PATHS


def test_continuation_recipe_membership_remains_explicit_and_seal_topology_unchanged() -> None:
    assert {
        "Chummer.Desktop.Runtime/InProcessChummerClient.Continuation.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceContinuationClient.cs",
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.Continuation.cs",
        "Chummer.Presentation/Overview/IOwnerBoundWorkspaceContinuationPresenter.cs",
        "Chummer.Tests/InProcessWorkspaceContinuationTests.cs",
        "Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj",
        "scripts/ai/verify_fresh_checkout_package_plane.py",
        "scripts/ai/verify.sh",
        "tests/test_fresh_package_plane_controls.py",
        "tests/test_verify_mode_controls.py",
    } <= preseal.ALLOWED_RECIPE_PATHS
    assert "Chummer.Tests/UnreviewedContinuationTests.cs" not in preseal.ALLOWED_RECIPE_PATHS
    assert preseal.MARKER_PATH not in preseal.ALLOWED_RECIPE_PATHS
    assert preseal.CANONICAL_LOCK_PATHS == (
        "config/package-plane.lock.json", "config/ui-owner-package-plane.lock.json"
    )
    assert not set(preseal.CANONICAL_LOCK_PATHS) & preseal.ALLOWED_RECIPE_PATHS


def test_bootstrap_source_anchor_fixtures_have_exact_recipe_membership() -> None:
    assert {
        "Chummer.Tests/Presentation/WorkspaceOverviewLoaderTests.cs",
        "Chummer.Tests/Presentation/DialogCoordinatorTests.cs",
        "Chummer.Tests/Presentation/WorkflowParityGateTests.cs",
    } <= preseal.ALLOWED_RECIPE_PATHS
    assert "Chummer.Tests/Presentation/UnreviewedBootstrapTests.cs" not in preseal.ALLOWED_RECIPE_PATHS
    assert not set(preseal.CANONICAL_LOCK_PATHS) & preseal.ALLOWED_RECIPE_PATHS


def test_owner_context_recipe_accepts_only_exact_reviewed_file_names(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    members = preseal.OWNER_CONTEXT_RECIPE_PATHS
    assert len(members) == 110
    assert {
        "Chummer.Desktop.Runtime/InProcessChummerClient.DisplayObservation6178.cs",
        "Chummer.Desktop.Runtime/InProcessChummerClient.LocalRoster.cs",
        "Chummer.Desktop.Runtime/WorkspaceOwnerLeaseAdmission.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceDisplayObservationClient.cs",
        "Chummer.Presentation/WorkspaceRuleEnvironmentReader.cs",
        "Chummer.Presentation/WorkspaceTransferHttpRetry.cs",
        "Chummer.Tests/WorkspaceTransferCompatibilityTests.cs",
        "Chummer.Desktop.Runtime/WorkspaceRuleEnvironmentClient.cs",
        "Chummer.Presentation/IOwnerBoundWorkspaceRuleEnvironmentClient.cs",
        "Chummer.Tests/InProcessLocalRosterTests.cs",
        "Chummer.Tests/WorkspaceRuleEnvironmentStartupTests.cs",
        "Chummer.Tests/Chummer.Tests.csproj",
    } <= members
    assert {
        "Chummer.CreationWizard.Presentation.Tests/CharacterCreationWizardDesktopSessionTests.cs",
        "Chummer.Tests/Presentation/AvaloniaHeadlessSmokeTests.cs",
    } <= preseal.ALLOWED_RECIPE_PATHS
    assert members <= preseal.ALLOWED_RECIPE_PATHS
    assert all(not any(token in name for token in ("*", "?", "..")) for name in members)
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs:
        "\n".join(f"M\t{name}" for name in sorted(members)))
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed-owner-source")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    rows = preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)
    assert {row["path"] for row in rows} == members
    for forbidden in (
        "Chummer.Desktop.Runtime/UnreviewedOwner.cs",
        "Chummer.Presentation/Shell/UnreviewedShell.cs",
        "Chummer.Tests/UnreviewedOwnerTests.cs",
        *preseal.CANONICAL_LOCK_PATHS, preseal.MARKER_PATH,
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, name=forbidden, **kwargs: f"M\t{name}")
        with pytest.raises(preseal.PresealError, match="path is not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def git(
    repository: Path, *arguments: str, input_text: str | None = None
) -> str:
    return subprocess.run(
        ["git", *arguments],
        cwd=repository,
        check=True,
        capture_output=True,
        text=True,
        input=input_text,
    ).stdout.strip()


def commit(repository: Path, message: str) -> str:
    git(repository, "add", "--all")
    git(repository, "commit", "--quiet", "-m", message)
    return git(repository, "rev-parse", "HEAD")


def synthetic_commit(repository: Path, tree: str, *parents: str) -> str:
    arguments = ["commit-tree", tree]
    for parent in parents:
        arguments.extend(("-p", parent))
    return git(repository, *arguments, input_text="synthetic checkout\n")


def checkout(repository: Path, revision: str) -> None:
    git(repository, "checkout", "--quiet", "--detach", revision)


def write_seal_locks(repository: Path, recipe: str, cycle: int = 1) -> None:
    (repository / "config" / "package-plane.lock.json").write_text(
        json.dumps(
            {
                "cycle": cycle,
                "uiOwnerFeed": {"packageRecipeCommit": recipe},
            }
        )
        + "\n",
        encoding="utf-8",
    )
    (repository / "config" / "ui-owner-package-plane.lock.json").write_text(
        json.dumps({"cycle": cycle, "packageRecipeCommit": recipe}) + "\n",
        encoding="utf-8",
    )


def fixture(tmp_path: Path) -> tuple[Path, str, str, str]:
    repository = tmp_path / "consumer"
    repository.mkdir(parents=True)
    git(repository, "init", "--quiet")
    git(repository, "config", "user.email", "tests@example.invalid")
    git(repository, "config", "user.name", "Tests")
    (repository / "config").mkdir()
    (repository / "config" / "package-plane.lock.json").write_text(
        '{"sealed":"base"}\n', encoding="utf-8"
    )
    (repository / "config" / "ui-owner-package-plane.lock.json").write_text(
        '{"sealed":"base"}\n', encoding="utf-8"
    )
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.parent.mkdir(parents=True)
    recipe_path.write_text("# base recipe\n", encoding="utf-8")
    product_path = repository / "Chummer.Presentation" / "Product.cs"
    product_path.parent.mkdir()
    product_path.write_text("// product\n", encoding="utf-8")
    base = commit(repository, "base")

    recipe_path.write_text("# reviewed recipe\n", encoding="utf-8")
    oracle_path = repository / preseal.ORACLE_FIXTURE_PATH
    oracle_path.write_bytes((REPO_ROOT / preseal.ORACLE_FIXTURE_PATH).read_bytes())
    recipe = commit(repository, "recipe")
    marker = preseal.expected_marker(repository, base, recipe)
    marker_path = repository / preseal.MARKER_PATH
    marker_path.write_bytes(preseal.canonical_json_bytes(marker))
    head = commit(repository, "marker")
    return repository, base, recipe, head


def unsealed_recovery(repository: Path, first_marker: str) -> tuple[str, str]:
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# recovered reviewed recipe\n", encoding="utf-8")
    second_recipe = commit(repository, "recovered recipe")
    second_marker = preseal.expected_marker(repository, first_marker, second_recipe)
    marker_path = repository / preseal.MARKER_PATH
    preseal.write_or_refresh_marker(
        repository,
        recipe_commit=second_recipe,
        output=marker_path,
        payload=preseal.canonical_json_bytes(second_marker),
    )
    second_head = commit(repository, "recovered marker")
    return second_recipe, second_head


def test_later_cycle_authenticates_recoveries_after_an_exact_prior_seal(tmp_path: Path) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    write_seal_locks(repository, first_marker)
    first_seal = commit(repository, "first exact seal")
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# next cycle recipe\n", encoding="utf-8")
    recipe = commit(repository, "next cycle recipe")
    marker = preseal.expected_marker(repository, first_seal, recipe)
    preseal.write_or_refresh_marker(
        repository, recipe_commit=recipe, output=repository / preseal.MARKER_PATH,
        payload=preseal.canonical_json_bytes(marker),
    )
    head = commit(repository, "next cycle marker")
    recovered_recipe, recovered_head = unsealed_recovery(repository, head)
    receipt = preseal.validate_preseal(repository, base=head, head=recovered_head)
    assert receipt["recipeCommitObserved"] == recovered_recipe
    assert receipt["authority"] is receipt["publicationAuthorized"] is receipt["packageConsumerClaim"] is False
    for relative in preseal.CANONICAL_LOCK_PATHS:
        assert preseal.commit_blob(repository, first_seal, relative) == preseal.commit_blob(repository, recovered_head, relative)
    recipe_path.write_text("# further reviewed recovery\n", encoding="utf-8")
    repeated = commit(repository, "further reviewed recovery")
    next_marker = preseal.expected_marker(repository, recovered_head, repeated)
    assert next_marker["canonicalSealedLocks"] == preseal.lock_rows(repository, first_seal)
    assert next_marker["authority"] is next_marker["publicationAuthorized"] is False
    checkout(repository, recovered_head)
    write_seal_locks(repository, recovered_head, cycle=2)
    sealed = commit(repository, "recovered exact two-lock seal")
    assert preseal.validate_existing_sealed_marker(repository, sealed) == recovered_head


def test_exact_direct_and_synthetic_preseal_emit_only_nonclaims(tmp_path: Path) -> None:
    repository, base, recipe, head = fixture(tmp_path)
    receipt = preseal.validate_preseal(repository, base=base, head=head)
    assert receipt["status"] == "preseal_validated"
    assert receipt["authority"] is False
    assert receipt["publicationAuthorized"] is False
    assert receipt["packageConsumerClaim"] is False
    assert receipt["releaseClaim"] is False
    assert receipt["consumerVerification"] == {
        "performed": False,
        "reason": "split-preseal-does-not-authorize-package-consumption",
        "status": "not_run_preseal",
    }
    assert receipt["recipeCommitObserved"] == recipe
    marker_bytes = preseal.commit_bytes(repository, head, preseal.MARKER_PATH)
    assert receipt["presealMarker"] == {
        "blob": preseal.commit_blob(repository, head, preseal.MARKER_PATH),
        "path": preseal.MARKER_PATH,
        "sha256": preseal.sha256_bytes(marker_bytes),
        "sizeBytes": len(marker_bytes),
    }
    assert receipt["syntheticPullRequestMerge"] is False
    assert preseal.detect_mode(repository, base=base, head=head) == "preseal"
    assert preseal.resolve_dispatch_base(repository, head=head) == base

    merge = synthetic_commit(repository, git(repository, "rev-parse", "HEAD^{tree}"), base, head)
    checkout(repository, merge)
    synthetic = preseal.validate_preseal(
        repository, base=base, head=head, checkout=merge
    )
    assert synthetic["syntheticPullRequestMerge"] is True


def test_marker_binds_exact_tree_diff_and_unchanged_sealed_locks(tmp_path: Path) -> None:
    repository, base, recipe, head = fixture(tmp_path)
    marker = json.loads((repository / preseal.MARKER_PATH).read_text(encoding="utf-8"))
    assert marker == preseal.expected_marker(repository, base, recipe)
    rows = {row["path"]: row for row in marker["recipeChanges"]}
    assert set(rows) == {
        preseal.ORACLE_FIXTURE_PATH,
        "scripts/ai/verify_fresh_checkout_package_plane.py",
    }
    assert rows["scripts/ai/verify_fresh_checkout_package_plane.py"] == {
        "blob": git(
            repository,
            "rev-parse",
            f"{recipe}:scripts/ai/verify_fresh_checkout_package_plane.py",
        ),
        "path": "scripts/ai/verify_fresh_checkout_package_plane.py",
        "sha256": preseal.sha256_bytes(b"# reviewed recipe\n"),
        "sizeBytes": len(b"# reviewed recipe\n"),
        "status": "M",
    }
    assert rows[preseal.ORACLE_FIXTURE_PATH]["blob"] == (
        preseal.NEXT_AUTHORITY_ORACLE["canonicalLock"]["blob"]
    )
    assert marker["allowedSealChanges"] == list(preseal.CANONICAL_LOCK_PATHS)
    assert marker["baseCommit"] == base
    assert marker["contractVersion"] == 2
    assert marker["nextAuthorityOracle"] == preseal.NEXT_AUTHORITY_ORACLE
    assert marker["recipeTree"] == git(repository, "rev-parse", f"{recipe}^{{tree}}")
    assert preseal.canonical_json_bytes(marker) == preseal.commit_bytes(
        repository, head, preseal.MARKER_PATH
    )


@pytest.mark.parametrize("topology", ("reversed", "unrelated", "extra", "wrong-tree"))
def test_synthetic_checkout_topology_fails_closed(
    tmp_path: Path, topology: str
) -> None:
    repository, base, _, head = fixture(tmp_path)
    head_tree = git(repository, "rev-parse", f"{head}^{{tree}}")
    unrelated_tree = git(repository, "rev-parse", f"{base}^{{tree}}")
    unrelated = synthetic_commit(repository, unrelated_tree)
    if topology == "reversed":
        candidate = synthetic_commit(repository, head_tree, head, base)
    elif topology == "unrelated":
        candidate = synthetic_commit(repository, head_tree, unrelated, head)
    elif topology == "extra":
        candidate = synthetic_commit(repository, head_tree, base, head, unrelated)
    else:
        candidate = synthetic_commit(repository, unrelated_tree, base, head)
    checkout(repository, candidate)
    with pytest.raises(preseal.PresealError):
        preseal.validate_preseal(
            repository, base=base, head=head, checkout=candidate
        )


def test_dirty_or_index_hidden_worktree_fails_closed(tmp_path: Path) -> None:
    repository, base, _, head = fixture(tmp_path)
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# dirty\n", encoding="utf-8")
    with pytest.raises(preseal.PresealError, match="dirty"):
        preseal.validate_preseal(repository, base=base, head=head)
    git(repository, "restore", "scripts/ai/verify_fresh_checkout_package_plane.py")

    product_path = repository / "Chummer.Presentation" / "Product.cs"
    git(
        repository,
        "update-index",
        "--skip-worktree",
        "Chummer.Presentation/Product.cs",
    )
    product_path.write_text("// masked dirty\n", encoding="utf-8")
    assert git(repository, "status", "--porcelain") == ""
    with pytest.raises(preseal.PresealError, match="hidden index flags"):
        preseal.validate_preseal(repository, base=base, head=head)
    git(
        repository,
        "update-index",
        "--no-skip-worktree",
        "Chummer.Presentation/Product.cs",
    )


def test_recipe_rejects_product_source_unrelated_or_canonical_lock_change(
    tmp_path: Path,
) -> None:
    for case in ("product", "unrelated", "lock"):
        repository = tmp_path / case
        repository.mkdir()
        git(repository, "init", "--quiet")
        git(repository, "config", "user.email", "tests@example.invalid")
        git(repository, "config", "user.name", "Tests")
        (repository / "config").mkdir()
        for relative in preseal.CANONICAL_LOCK_PATHS:
            (repository / relative).write_text('{"sealed":"base"}\n', encoding="utf-8")
        recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
        recipe_path.parent.mkdir(parents=True)
        recipe_path.write_text("# base recipe\n", encoding="utf-8")
        base = commit(repository, "base")
        if case == "product":
            product = repository / "Chummer.Presentation" / "Product.cs"
            product.parent.mkdir()
            product.write_text("product drift\n", encoding="utf-8")
        elif case == "unrelated":
            (repository / "UNRELATED.md").write_text(
                "unrelated drift\n", encoding="utf-8"
            )
        else:
            (repository / preseal.CANONICAL_LOCK_PATHS[0]).write_text(
                '{"sealed":"stale"}\n', encoding="utf-8"
            )
        recipe = commit(repository, "invalid recipe")
        with pytest.raises(preseal.PresealError):
            preseal.expected_marker(repository, base, recipe)


def test_marker_claim_tamper_or_non_marker_head_fails_closed(tmp_path: Path) -> None:
    repository, base, _, head = fixture(tmp_path)
    marker_path = repository / preseal.MARKER_PATH
    marker = json.loads(marker_path.read_text(encoding="utf-8"))
    marker["authority"] = True
    marker_path.write_bytes(preseal.canonical_json_bytes(marker))
    tampered = commit(repository, "claim authority")
    with pytest.raises(preseal.PresealError):
        preseal.validate_preseal(repository, base=base, head=tampered)

    checkout(repository, head)
    marker = json.loads(marker_path.read_text(encoding="utf-8"))
    marker["nextAuthorityOracle"]["canonicalLock"]["rawSha256"] = "a" * 64
    marker_path.write_bytes(preseal.canonical_json_bytes(marker))
    substituted_oracle = commit(repository, "substitute oracle")
    with pytest.raises(preseal.PresealError):
        preseal.validate_preseal(repository, base=base, head=substituted_oracle)

    checkout(repository, head)
    (repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py").write_text(
        "# extra marker commit change\n", encoding="utf-8"
    )
    extra = commit(repository, "not marker only")
    with pytest.raises(preseal.PresealError, match="topology"):
        preseal.validate_preseal(repository, base=base, head=extra)


def test_marker_cannot_be_reused_as_a_new_preseal(tmp_path: Path) -> None:
    repository, _, _, head = fixture(tmp_path)
    (repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py").write_text(
        "# later recipe\n", encoding="utf-8"
    )
    later = commit(repository, "later")
    assert preseal.detect_mode(repository, base=head, head=later) == "sealed"
    with pytest.raises(preseal.PresealError, match="added or refreshed exactly once"):
        preseal.validate_preseal(repository, base=head, head=later)


def test_exact_unsealed_marker_can_be_superseded_once(tmp_path: Path) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    second_recipe, second_head = unsealed_recovery(repository, first_marker)

    assert preseal.validate_existing_unsealed_marker(repository, first_marker) == (
        first_marker
    )
    assert preseal.commit_blob(repository, first_marker, preseal.MARKER_PATH) == (
        preseal.commit_blob(repository, second_recipe, preseal.MARKER_PATH)
    )
    for relative in preseal.CANONICAL_LOCK_PATHS:
        assert preseal.commit_blob(repository, first_marker, relative) == (
            preseal.commit_blob(repository, second_recipe, relative)
        )
    assert preseal.detect_mode(
        repository, base=first_marker, head=second_head
    ) == "preseal"
    receipt = preseal.validate_preseal(
        repository, base=first_marker, head=second_head
    )
    assert receipt["baseCommit"] == first_marker
    assert receipt["recipeCommitObserved"] == second_recipe
    assert receipt["authority"] is False
    assert receipt["publicationAuthorized"] is False
    assert receipt["packageConsumerClaim"] is False
    assert receipt["releaseClaim"] is False
    assert preseal.resolve_dispatch_base(repository, head=second_head) == first_marker

    write_seal_locks(repository, second_head, cycle=2)
    second_seal = commit(repository, "recovered seal")
    assert preseal.validate_existing_sealed_marker(repository, second_seal) == (
        second_head
    )
    preseal.validate_marker_seal_topology(
        repository,
        sealed_commit=second_seal,
        locked_recipe_commit=second_head,
    )


def test_layered_round_does_not_validate_against_original_pr_base(tmp_path: Path) -> None:
    repository, base, _, first_marker = fixture(tmp_path)
    _, second_marker = unsealed_recovery(repository, first_marker)
    assert preseal.validate_preseal(repository, base=first_marker, head=second_marker)["baseCommit"] == first_marker
    with pytest.raises(preseal.PresealError, match="preseal recipe topology is not exact"):
        preseal.validate_preseal(repository, base=base, head=second_marker)


@pytest.mark.parametrize("retained_base_marker", [False, True])
def test_consolidated_recipe_preserves_product_bytes_and_base_marker(tmp_path: Path, retained_base_marker: bool) -> None:
    repository, original_base, _, first_marker = fixture(tmp_path)
    base = first_marker if retained_base_marker else original_base
    _, layered_head = unsealed_recovery(repository, first_marker)
    paths = ("scripts/ai/verify_fresh_checkout_package_plane.py", preseal.ORACLE_FIXTURE_PATH)
    reviewed = {path: preseal.commit_bytes(repository, layered_head, path) for path in paths}
    checkout(repository, base)
    for path, data in reviewed.items():
        (repository / path).write_bytes(data)
    recipe = commit(repository, f"consolidate reviewed changes from {layered_head}")
    marker = preseal.expected_marker(repository, base, recipe)
    preseal.write_or_refresh_marker(repository, recipe_commit=recipe,
        output=repository / preseal.MARKER_PATH, payload=preseal.canonical_json_bytes(marker))
    head = commit(repository, "fresh marker only")
    receipt = preseal.validate_preseal(repository, base=base, head=head)
    assert receipt["recipeCommitObserved"] == recipe
    for key in ("authority", "publicationAuthorized", "packageConsumerClaim", "releaseClaim"):
        assert receipt[key] is False
    for path, data in reviewed.items():
        assert preseal.commit_bytes(repository, head, path) == data
    for path in preseal.CANONICAL_LOCK_PATHS:
        assert preseal.commit_blob(repository, base, path) == preseal.commit_blob(repository, head, path)
    assert preseal.parents(repository, head) == [recipe]
    assert preseal.parents(repository, recipe) == [base]
    assert git(repository, "diff", "--name-only", recipe, head) == preseal.MARKER_PATH


@pytest.mark.parametrize("case", ("changed-lock", "extra-change", "tampered-marker"))
def test_unsealed_supersession_rejects_malformed_first_marker(
    tmp_path: Path,
    case: str,
) -> None:
    repository, _, first_recipe, first_marker = fixture(tmp_path)
    marker_path = repository / preseal.MARKER_PATH
    marker_bytes = preseal.commit_bytes(repository, first_marker, preseal.MARKER_PATH)
    checkout(repository, first_recipe)
    if case == "tampered-marker":
        marker = json.loads(marker_bytes)
        marker["authority"] = True
        marker_bytes = preseal.canonical_json_bytes(marker)
    marker_path.write_bytes(marker_bytes)
    if case == "changed-lock":
        (repository / preseal.CANONICAL_LOCK_PATHS[0]).write_text(
            '{"sealed":"changed in marker"}\n', encoding="utf-8"
        )
    elif case == "extra-change":
        (repository / "README.md").write_text("extra marker change\n", encoding="utf-8")
    malformed_marker = commit(repository, f"malformed marker {case}")
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# attempted recovery\n", encoding="utf-8")
    recovery_recipe = commit(repository, "attempted recovery recipe")

    with pytest.raises(preseal.PresealError, match="neither an exact seal"):
        preseal.expected_marker(repository, malformed_marker, recovery_recipe)


@pytest.mark.parametrize("case", ("changed-lock", "changed-marker"))
def test_unsealed_supersession_requires_recipe_to_retain_marker_and_locks(
    tmp_path: Path,
    case: str,
) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# attempted recovery\n", encoding="utf-8")
    if case == "changed-lock":
        (repository / preseal.CANONICAL_LOCK_PATHS[1]).write_text(
            '{"sealed":"changed in recipe"}\n', encoding="utf-8"
        )
    else:
        marker_path = repository / preseal.MARKER_PATH
        marker = json.loads(marker_path.read_text(encoding="utf-8"))
        marker["releaseClaim"] = True
        marker_path.write_bytes(preseal.canonical_json_bytes(marker))
    recovery_recipe = commit(repository, f"invalid recovery recipe {case}")

    with pytest.raises(preseal.PresealError):
        preseal.expected_marker(repository, first_marker, recovery_recipe)


def test_unsealed_supersession_requires_marker_only_refresh(tmp_path: Path) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# recovered reviewed recipe\n", encoding="utf-8")
    second_recipe = commit(repository, "recovered recipe")
    marker = preseal.expected_marker(repository, first_marker, second_recipe)
    marker_path = repository / preseal.MARKER_PATH
    preseal.write_or_refresh_marker(
        repository,
        recipe_commit=second_recipe,
        output=marker_path,
        payload=preseal.canonical_json_bytes(marker),
    )
    (repository / "README.md").write_text("extra marker change\n", encoding="utf-8")
    invalid_head = commit(repository, "non-marker-only recovery")

    with pytest.raises(preseal.PresealError, match="marker-only"):
        preseal.validate_preseal(
            repository, base=first_marker, head=invalid_head
        )


def test_multiple_unsealed_recoveries_retain_exact_history_and_allow_final_seal(tmp_path: Path) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    _, second_head = unsealed_recovery(repository, first_marker)
    # Use a distinct recipe because the helper's fixed fixture would be a no-op.
    (repository / "README.md").write_text("next bounded recovery\n", encoding="utf-8")
    _, third_head = unsealed_recovery(repository, second_head)
    result = preseal.validate_preseal(repository, base=second_head, head=third_head)
    assert result["authority"] is False
    assert result["packageConsumerClaim"] is False
    assert result["publicationAuthorized"] is False
    write_seal_locks(repository, third_head, cycle=3)
    seal = commit(repository, "seal after authenticated recovery history")
    assert preseal.validate_existing_sealed_marker(repository, seal) == third_head


def test_unsealed_recovery_history_has_a_fail_closed_depth_bound(tmp_path: Path, monkeypatch) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    _, second_head = unsealed_recovery(repository, first_marker)
    monkeypatch.setattr(preseal, "MAX_UNSEALED_RECOVERY_DEPTH", 1)
    with pytest.raises(preseal.PresealError):
        preseal.validate_existing_unsealed_marker(repository, second_head)


def test_recovery_after_sixty_four_integrations_keeps_transaction_and_depth_checks(tmp_path: Path) -> None:
    repository, _, recipe, head = fixture(tmp_path)
    assert preseal.validate_existing_unsealed_marker(repository, head, _depth=64) == head
    with pytest.raises(preseal.PresealError, match="bounded depth"):
        preseal.validate_existing_unsealed_marker(repository, head, _depth=preseal.MAX_UNSEALED_RECOVERY_DEPTH)
    marker = json.loads((repository / preseal.MARKER_PATH).read_text())
    marker["authority"] = True
    checkout(repository, recipe)
    (repository / preseal.MARKER_PATH).write_bytes(preseal.canonical_json_bytes(marker))
    tampered = commit(repository, "invalid authority after long history")
    with pytest.raises(preseal.PresealError):
        preseal.validate_existing_unsealed_marker(repository, tampered, _depth=64)


@pytest.mark.parametrize("tamper_oldest", [False, True])
def test_full_recovery_depth_authenticates_every_transaction(tmp_path: Path, tamper_oldest: bool) -> None:
    recursion_limit = sys.getrecursionlimit()
    repository, _, first_recipe, head = fixture(tmp_path)
    marker_path = repository / preseal.MARKER_PATH
    template = json.loads(marker_path.read_text())
    if tamper_oldest:
        checkout(repository, first_recipe)
        invalid = dict(template, authority=True)
        marker_path.write_bytes(preseal.canonical_json_bytes(invalid))
        head = commit(repository, "invalid oldest transaction")

    recipe_path = repository / "scripts/ai/verify_fresh_checkout_package_plane.py"
    # Construct real immutable history without repeatedly validating each prefix.
    # Only the oldest marker is corrupted in the negative case; every later
    # marker has the correct trees, inventory, locks, oracle and exact parents.
    # Merge wrappers exercise the same publication topology as rolling PRs.
    for number in range(1, preseal.MAX_UNSEALED_RECOVERY_DEPTH + 1):
        base = head
        recipe_path.write_text(f"# reviewed boundary integration {number}\n", encoding="utf-8")
        recipe = commit(repository, f"boundary recipe {number}")
        marker = dict(
            template,
            baseCommit=base,
            baseTree=preseal.tree(repository, base),
            recipeTree=preseal.tree(repository, recipe),
            recipeChanges=preseal.diff_rows(repository, base, recipe),
        )
        marker_path.write_bytes(preseal.canonical_json_bytes(marker))
        marker_head = commit(repository, f"boundary marker {number}")
        head = synthetic_commit(repository, preseal.tree(repository, marker_head), base, marker_head)
        checkout(repository, head)
        if number == preseal.MAX_UNSEALED_RECOVERY_DEPTH - 1:
            if tamper_oldest:
                with pytest.raises(preseal.PresealError) as rejected:
                    preseal.validate_existing_unsealed_marker(repository, head)
                cause = rejected.value
                while cause.__cause__ is not None:
                    cause = cause.__cause__
                assert "marker differs from its exact transaction" in str(cause)
                assert preseal._history_results.get() is None
                assert sys.getrecursionlimit() == recursion_limit
                return
            assert preseal.validate_existing_unsealed_marker(repository, head) == marker_head
            assert preseal._history_results.get() is None

    # The next transaction still fails at the original 128-entry limit.
    with pytest.raises(preseal.PresealError) as rejected:
        preseal.validate_existing_unsealed_marker(repository, head)
    cause = rejected.value
    while cause.__cause__ is not None:
        cause = cause.__cause__
    assert "bounded depth" in str(cause)
    assert preseal._history_results.get() is None
    assert sys.getrecursionlimit() == recursion_limit


def test_seventeen_reviewed_integrations_keep_full_history_authentication(tmp_path: Path) -> None:
    repository, _, _, head = fixture(tmp_path)
    for number in range(17):
        recipe_path = repository / "scripts/ai/verify_fresh_checkout_package_plane.py"
        recipe_path.write_text(f"# reviewed integration {number}\n", encoding="utf-8")
        recipe = commit(repository, f"reviewed integration {number}")
        marker = preseal.expected_marker(repository, head, recipe)
        (repository / preseal.MARKER_PATH).write_bytes(preseal.canonical_json_bytes(marker))
        head = commit(repository, f"marker {number}")
    assert preseal.validate_existing_unsealed_marker(repository, head) == head
    # Extending the traversal budget must not bless a marker granting authority.
    marker["authority"] = True
    checkout(repository, recipe)
    (repository / preseal.MARKER_PATH).write_bytes(preseal.canonical_json_bytes(marker))
    tampered = commit(repository, "invalid authority marker")
    with pytest.raises(preseal.PresealError):
        preseal.validate_existing_unsealed_marker(repository, tampered)


def test_retained_marker_can_start_one_later_exact_preseal_cycle(tmp_path: Path) -> None:
    repository, _, first_recipe, first_marker = fixture(tmp_path)
    write_seal_locks(repository, first_marker)
    first_seal = commit(repository, "first seal")
    preseal.validate_marker_seal_topology(
        repository,
        sealed_commit=first_seal,
        locked_recipe_commit=first_marker,
    )

    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# second reviewed recipe\n", encoding="utf-8")
    second_recipe = commit(repository, "second recipe")
    second_marker = preseal.expected_marker(repository, first_seal, second_recipe)
    marker_path = repository / preseal.MARKER_PATH
    prior_inode = marker_path.stat().st_ino
    preseal.write_or_refresh_marker(
        repository,
        recipe_commit=second_recipe,
        output=marker_path,
        payload=preseal.canonical_json_bytes(second_marker),
    )
    assert marker_path.stat().st_ino != prior_inode
    second_head = commit(repository, "second marker")

    assert preseal.detect_mode(repository, base=first_seal, head=second_head) == "preseal"
    receipt = preseal.validate_preseal(
        repository, base=first_seal, head=second_head
    )
    assert receipt["recipeCommitObserved"] == second_recipe
    assert receipt["authority"] is False
    assert preseal.resolve_dispatch_base(repository, head=second_head) == first_seal


def test_retained_marker_remains_valid_when_next_oracle_rotates(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    repository, _, _, first_marker = fixture(tmp_path)
    write_seal_locks(repository, first_marker)
    first_seal = commit(repository, "first seal")

    oracle_path = repository / preseal.ORACLE_FIXTURE_PATH
    oracle_value = json.loads(oracle_path.read_text(encoding="utf-8"))
    source_files = oracle_value["consumer"]["sourceFiles"]
    source_files[next(iter(sorted(source_files)))] = "0" * 64
    # Different recipes may legitimately cover different exact source sets.
    # The historical marker must retain its own fixture digest and membership.
    source_files["Chummer.Presentation/Overview/NextReviewedWizard.cs"] = "1" * 64
    oracle_path.write_bytes(preseal.canonical_json_bytes(oracle_value))
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# rotated oracle recipe\n", encoding="utf-8")
    second_recipe = commit(repository, "rotate next authority oracle")

    oracle_bytes = preseal.commit_bytes(
        repository, second_recipe, preseal.ORACLE_FIXTURE_PATH
    )
    rotated = json.loads(json.dumps(preseal.NEXT_AUTHORITY_ORACLE))
    rotated_lock = rotated["canonicalLock"]
    rotated_lock["blob"] = preseal.commit_blob(
        repository, second_recipe, preseal.ORACLE_FIXTURE_PATH
    )
    rotated_lock["rawSha256"] = preseal.sha256_bytes(oracle_bytes)
    rotated_lock["rawSizeBytes"] = len(oracle_bytes)
    canonical = preseal.canonical_json_bytes(json.loads(oracle_bytes))
    rotated_lock["semanticCanonicalSha256"] = preseal.sha256_bytes(canonical)
    rotated_lock["semanticCanonicalSizeBytes"] = len(canonical)
    monkeypatch.setattr(preseal, "NEXT_AUTHORITY_ORACLE", rotated)

    assert preseal.validate_existing_sealed_marker(repository, first_seal) == first_marker
    second_marker = preseal.expected_marker(repository, first_seal, second_recipe)
    assert second_marker["nextAuthorityOracle"] == rotated


@pytest.mark.parametrize(
    ("relative", "digest"),
    [
        ("../escape.cs", "a" * 64),
        ("/absolute.cs", "a" * 64),
        ("Chummer.Presentation//Duplicate.cs", "a" * 64),
        ("Chummer.Presentation/./Dot.cs", "a" * 64),
        ("Chummer.Presentation/Invalid.cs", "A" * 64),
        ("Chummer.Presentation/Invalid.cs", ""),
    ],
)
def test_recipe_oracle_rejects_unsafe_source_map_even_when_exact_bytes_are_bound(
    tmp_path: Path, relative: str, digest: str
) -> None:
    repository, _, _, _ = fixture(tmp_path)
    path = repository / preseal.ORACLE_FIXTURE_PATH
    value = json.loads(path.read_text(encoding="utf-8"))
    value["consumer"]["sourceFiles"][relative] = digest
    payload = preseal.canonical_json_bytes(value)
    path.write_bytes(payload)
    recipe = commit(repository, "malformed source-map oracle")
    metadata = json.loads(json.dumps(preseal.NEXT_AUTHORITY_ORACLE))
    binding = metadata["canonicalLock"]
    binding["blob"] = preseal.commit_blob(repository, recipe, preseal.ORACLE_FIXTURE_PATH)
    for field in ("rawSha256", "semanticCanonicalSha256"):
        binding[field] = preseal.sha256_bytes(payload)
    for field in ("rawSizeBytes", "semanticCanonicalSizeBytes"):
        binding[field] = len(payload)
    with pytest.raises(preseal.PresealError, match="source-file map"):
        preseal.validate_oracle_at_recipe(repository, recipe, metadata)


def test_marker_refresh_rejects_dirty_prior_bytes_or_noncanonical_output(
    tmp_path: Path,
) -> None:
    repository, _, first_recipe, _ = fixture(tmp_path)
    first_marker = git(repository, "rev-parse", "HEAD")
    write_seal_locks(repository, first_marker)
    first_seal = commit(repository, "first seal")
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# second recipe\n", encoding="utf-8")
    second_recipe = commit(repository, "second recipe")
    marker = preseal.expected_marker(repository, first_seal, second_recipe)
    marker_path = repository / preseal.MARKER_PATH
    marker_path.write_text("dirty prior marker\n", encoding="utf-8")
    with pytest.raises(preseal.PresealError, match="worktree bytes differ"):
        preseal.write_or_refresh_marker(
            repository,
            recipe_commit=second_recipe,
            output=marker_path,
            payload=preseal.canonical_json_bytes(marker),
        )
    git(repository, "restore", preseal.MARKER_PATH)
    with pytest.raises(preseal.PresealError, match="canonical in-repo"):
        preseal.write_or_refresh_marker(
            repository,
            recipe_commit=second_recipe,
            output=repository / "config" / "other-marker.json",
            payload=preseal.canonical_json_bytes(marker),
        )


def test_arbitrary_retained_marker_or_wrong_prior_lock_binding_fails_closed(
    tmp_path: Path,
) -> None:
    repository, _, recipe, _ = fixture(tmp_path / "wrong-lock")
    write_seal_locks(repository, "f" * 40)
    wrong_lock_seal = commit(repository, "wrong lock binding")
    with pytest.raises(preseal.PresealError, match="do not bind"):
        preseal.validate_existing_sealed_marker(repository, wrong_lock_seal)

    repository, _, recipe, marker_head = fixture(tmp_path / "arbitrary-marker")
    write_seal_locks(repository, marker_head)
    seal = commit(repository, "valid seal")
    marker_path = repository / preseal.MARKER_PATH
    marker = json.loads(marker_path.read_text(encoding="utf-8"))
    marker["baseCommit"] = "e" * 40
    marker_path.write_bytes(preseal.canonical_json_bytes(marker))
    arbitrary_base = commit(repository, "arbitrary retained marker")
    recipe_path = repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py"
    recipe_path.write_text("# attempted next recipe\n", encoding="utf-8")
    next_recipe = commit(repository, "attempt next recipe")
    with pytest.raises(preseal.PresealError):
        preseal.expected_marker(repository, arbitrary_base, next_recipe)


def test_retained_marker_allows_only_exact_two_lock_seal(tmp_path: Path) -> None:
    repository, _, recipe, marker = fixture(tmp_path)
    write_seal_locks(repository, marker)
    seal = commit(repository, "seal")
    preseal.validate_marker_seal_topology(
        repository, sealed_commit=seal, locked_recipe_commit=marker
    )
    assert preseal.resolve_dispatch_base(repository, head=seal) == marker
    merge = synthetic_commit(
        repository, git(repository, "rev-parse", f"{seal}^{{tree}}"), marker, seal
    )
    preseal.validate_marker_seal_topology(
        repository, sealed_commit=merge, locked_recipe_commit=marker
    )
    with pytest.raises(preseal.PresealError, match="retained preseal recipe"):
        preseal.validate_marker_seal_topology(
            repository, sealed_commit=seal, locked_recipe_commit=recipe
        )


def test_merge_published_marker_keeps_original_seal_identity(tmp_path: Path) -> None:
    repository, base, _, marker = fixture(tmp_path)
    published = synthetic_commit(repository, preseal.tree(repository, marker), base, marker)
    write_seal_locks(repository, marker)
    seal = commit(repository, "exact original two-lock seal")
    merged = synthetic_commit(repository, preseal.tree(repository, seal), published, seal)

    assert preseal.validate_existing_unsealed_marker(repository, published) == marker
    preseal.validate_marker_seal_topology(
        repository, sealed_commit=merged, locked_recipe_commit=marker
    )

    # The actual consumer admission must accept the same authenticated shape,
    # not only the independent marker verifier.
    spec = importlib.util.spec_from_file_location(
        "fresh_package_plane_merge_regression",
        REPO_ROOT / "scripts/ai/verify_fresh_checkout_package_plane.py",
    )
    assert spec is not None and spec.loader is not None
    consumer = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(consumer)
    checkout(repository, merged)
    consumer.require_ui_owner_recipe_authority(
        repository,
        sealed_commit=merged,
        locked_recipe_commit=marker,
        producer_lock_recipe_commit=marker,
    )


def test_recovery_from_merge_published_marker_retains_exact_locks(tmp_path: Path) -> None:
    repository, base, _, marker = fixture(tmp_path)
    published = synthetic_commit(repository, preseal.tree(repository, marker), base, marker)
    checkout(repository, published)
    recipe, recovered = unsealed_recovery(repository, published)
    receipt = preseal.validate_preseal(repository, base=published, head=recovered)
    assert receipt["recipeCommitObserved"] == recipe
    assert receipt["authority"] is receipt["publicationAuthorized"] is False
    for path in preseal.CANONICAL_LOCK_PATHS:
        assert preseal.commit_blob(repository, recovered, path) == preseal.commit_blob(
            repository, marker, path
        )


@pytest.mark.parametrize("merge_result", (False, True))
def test_seal_on_current_published_main_preserves_recipe_identity(tmp_path: Path, merge_result: bool) -> None:
    repository, base, _, marker = fixture(tmp_path)
    published = synthetic_commit(repository, preseal.tree(repository, marker), base, marker)
    checkout(repository, published)
    write_seal_locks(repository, marker)
    seal = commit(repository, "two locks directly on protected main")
    assert preseal.parents(repository, seal) == [published]
    tested = synthetic_commit(repository, preseal.tree(repository, seal), published, seal) if merge_result else seal
    checkout(repository, tested)
    preseal.validate_marker_seal_topology(repository, sealed_commit=tested, locked_recipe_commit=marker)
    spec = importlib.util.spec_from_file_location(
        "fresh_package_plane_current_main_regression",
        REPO_ROOT / "scripts/ai/verify_fresh_checkout_package_plane.py",
    )
    assert spec is not None and spec.loader is not None
    consumer = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(consumer)
    consumer.require_ui_owner_recipe_authority(
        repository, sealed_commit=tested, locked_recipe_commit=marker,
        producer_lock_recipe_commit=marker,
    )


@pytest.mark.parametrize("case", ("wrong-base", "changed-tree", "wrong-lock", "extra-seal-change"))
def test_seal_on_published_main_rejects_unbound_inputs(tmp_path: Path, case: str) -> None:
    repository, base, recipe, marker = fixture(tmp_path)
    published_tree = preseal.tree(repository, marker)
    if case == "changed-tree":
        (repository / "scripts/ai/verify_fresh_checkout_package_plane.py").write_text("# changed publication\n")
        changed = commit(repository, "unreviewed publication bytes")
        published_tree = preseal.tree(repository, changed)
    published = synthetic_commit(repository, published_tree, recipe if case == "wrong-base" else base, marker)
    checkout(repository, published)
    write_seal_locks(repository, published if case == "wrong-lock" else marker)
    if case == "extra-seal-change":
        (repository / "scripts/ai/verify_fresh_checkout_package_plane.py").write_text("# unreviewed\n")
    seal = commit(repository, "hostile seal on published main")
    with pytest.raises(preseal.PresealError):
        preseal.validate_marker_seal_topology(repository, sealed_commit=seal, locked_recipe_commit=marker)
    spec = importlib.util.spec_from_file_location(
        "fresh_package_plane_hostile_current_main",
        REPO_ROOT / "scripts/ai/verify_fresh_checkout_package_plane.py",
    )
    assert spec is not None and spec.loader is not None
    consumer = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(consumer)
    actual_binding = published if case == "wrong-lock" else marker
    with pytest.raises(consumer.VerificationError):
        consumer.require_ui_owner_recipe_authority(
            repository, sealed_commit=seal, locked_recipe_commit=actual_binding,
            producer_lock_recipe_commit=actual_binding,
        )


def test_merge_published_marker_does_not_reset_recovery_depth(tmp_path: Path, monkeypatch) -> None:
    repository, base, _, marker = fixture(tmp_path)
    published = synthetic_commit(repository, preseal.tree(repository, marker), base, marker)
    checkout(repository, published)
    _, recovered = unsealed_recovery(repository, published)
    merged_recovery = synthetic_commit(
        repository, preseal.tree(repository, recovered), published, recovered
    )
    monkeypatch.setattr(preseal, "MAX_UNSEALED_RECOVERY_DEPTH", 1)
    with pytest.raises(preseal.PresealError):
        preseal.validate_existing_unsealed_marker(repository, merged_recovery)


@pytest.mark.parametrize("case", ("wrong-base", "reversed", "extra-parent", "changed-tree"))
def test_merge_published_marker_rejects_unbound_history(tmp_path: Path, case: str) -> None:
    repository, base, recipe, marker = fixture(tmp_path)
    marker_tree = preseal.tree(repository, marker)
    write_seal_locks(repository, marker)
    seal = commit(repository, "exact seal")
    if case == "wrong-base":
        published = synthetic_commit(repository, marker_tree, recipe, marker)
    elif case == "reversed":
        published = synthetic_commit(repository, marker_tree, marker, base)
    elif case == "extra-parent":
        published = synthetic_commit(repository, marker_tree, base, marker, recipe)
    else:
        published = synthetic_commit(repository, preseal.tree(repository, seal), base, marker)
    with pytest.raises(preseal.PresealError):
        preseal.validate_existing_unsealed_marker(repository, published)
    merged = synthetic_commit(repository, preseal.tree(repository, seal), published, seal)
    with pytest.raises(preseal.PresealError):
        preseal.validate_marker_seal_topology(
            repository, sealed_commit=merged, locked_recipe_commit=marker
        )


def test_retained_marker_rejects_incomplete_or_extra_seal(tmp_path: Path) -> None:
    for case in ("incomplete", "extra"):
        repository, _, recipe, marker = fixture(tmp_path / case)
        (repository / preseal.CANONICAL_LOCK_PATHS[0]).write_text(
            json.dumps({"uiOwnerFeed": {"packageRecipeCommit": marker}}) + "\n",
            encoding="utf-8",
        )
        if case == "extra":
            (repository / preseal.CANONICAL_LOCK_PATHS[1]).write_text(
                json.dumps({"packageRecipeCommit": marker}) + "\n",
                encoding="utf-8",
            )
            (repository / "scripts" / "ai" / "verify_fresh_checkout_package_plane.py").write_text(
                "# seal drift\n", encoding="utf-8"
            )
        seal = commit(repository, case)
        with pytest.raises(preseal.PresealError, match="exactly the two"):
            preseal.validate_marker_seal_topology(
                repository, sealed_commit=seal, locked_recipe_commit=marker
            )


def test_retained_marker_deletion_fails_before_or_during_sealed_verification(
    tmp_path: Path,
) -> None:
    repository, _, _, marker = fixture(tmp_path)
    (repository / preseal.MARKER_PATH).unlink()
    deleted = commit(repository, "delete retained marker")
    with pytest.raises(preseal.PresealError, match="deleted"):
        preseal.detect_mode(repository, base=marker, head=deleted)
    with pytest.raises(preseal.PresealError, match="deleted"):
        preseal.validate_marker_seal_topology(
            repository,
            sealed_commit=deleted,
            locked_recipe_commit="f" * 40,
        )


def test_regular_sealed_history_without_marker_keeps_existing_strict_lane(
    tmp_path: Path,
) -> None:
    repository = tmp_path / "regular"
    repository.mkdir()
    git(repository, "init", "--quiet")
    git(repository, "config", "user.email", "tests@example.invalid")
    git(repository, "config", "user.name", "Tests")
    (repository / "README.md").write_text("base\n", encoding="utf-8")
    base = commit(repository, "base")
    (repository / "README.md").write_text("sealed\n", encoding="utf-8")
    sealed = commit(repository, "sealed")
    assert preseal.detect_mode(repository, base=base, head=sealed) == "sealed"
    preseal.validate_marker_seal_topology(
        repository, sealed_commit=sealed, locked_recipe_commit="f" * 40
    )


def test_pull_request_workflow_separates_preseal_from_full_consumer_claim() -> None:
    source = PULL_REQUEST_WORKFLOW.read_text(encoding="utf-8")
    assert source.count("Resolve sealed or split-preseal validation mode") == 2
    assert "Split-preseal contract tests without consumer or release claims" in source
    assert "Validate split-preseal without package consumer or release claims" in source
    assert "Upload non-authoritative split-preseal receipt" in source
    assert "if: steps.package-plane-state.outputs.mode == 'sealed'" in source
    assert "if: steps.package-plane-state.outputs.mode == 'preseal'" in source
    assert "UI_SPLIT_PRESEAL.generated.json" in source
    assert "Required split-preseal topology and nonclaim receipt" in source
    assert "UI_REQUIRED_SPLIT_PRESEAL.generated.json" in source
    assert "Merge method: rebase only" in source


def test_current_main_workflow_emits_exact_sealed_or_nonclaim_receipt() -> None:
    source = MAIN_WORKFLOW.read_text(encoding="utf-8")
    assert "push:" in source and "workflow_dispatch:" in source
    assert "Verify exact sealed current main package consumer" in source
    assert "Validate current main split-preseal without consumer or release claims" in source
    assert "UI_CURRENT_MAIN_PACKAGE_PLANE.generated.json" in source
    assert "UI_CURRENT_MAIN_PRESEAL.generated.json" in source
    assert "--resolve-dispatch-base" in source
    assert 'test "$EVENT_REF" = "refs/heads/main"' in source
    assert 'test "$EVENT_REF_NAME" = "main"' in source
    assert 'test "$EVENT_REF_TYPE" = "branch"' in source
    assert "persist-credentials: false" in source


PORTABILITY_RECIPE_PATHS = {
    "scripts/ai/verify_pull_request_controls.py", "tests/test_source_link_portability.py", "docs/COMPATIBILITY_CARGO.md",
}
LEGACY_LINK_NAMES = {"chummer-core-engine", "chummer-hub-registry", "chummer-ui-kit", "chummer.run-services"}


def test_root_cleanup_is_one_exact_deletion_only_transaction(tmp_path, monkeypatch):
    repository, parent, _, _ = fixture(tmp_path)
    checkout(repository, parent)
    name = "build-blazor-ui.sh"
    assert name in preseal.ROOT_CLEANUP_BLOBS
    assert not set(preseal.ROOT_CLEANUP_BLOBS) & preseal.ALLOWED_RECIPE_PATHS
    path = repository / name
    path.write_text("# synthetic retired script\n")
    path.chmod(0o755)
    base = commit(repository, "root script")
    git(repository, "rm", "--", name)
    recipe = commit(repository, "remove root script")
    oid = preseal.commit_blob(repository, base, name)
    with pytest.raises(preseal.PresealError):
        preseal.diff_rows(repository, base, recipe)
    monkeypatch.setattr(preseal, "ROOT_CLEANUP_BASE", base)
    with pytest.raises(preseal.PresealError):
        preseal.diff_rows(repository, base, recipe)
    monkeypatch.setitem(preseal.ROOT_CLEANUP_BLOBS, name, ("100644", oid))
    with pytest.raises(preseal.PresealError):
        preseal.diff_rows(repository, base, recipe)
    monkeypatch.setitem(preseal.ROOT_CLEANUP_BLOBS, name, ("100755", oid))
    row, = preseal.diff_rows(repository, base, recipe)
    assert (row["path"], row["blob"], row["status"]) == (name, oid, "D")
    path.write_text("# replacement\n")
    replaced = commit(repository, "replace root script")
    for previous in (base, recipe):
        with pytest.raises(preseal.PresealError):
            preseal.diff_rows(repository, previous, replaced)


def legacy_link_base(tmp_path):
    repository, base, _, _ = fixture(tmp_path)
    checkout(repository, base)
    for name in LEGACY_LINK_NAMES:
        (repository / name).symlink_to("/docker/chummercomplete/" + name)
    (repository / "scripts/ai/verify_pull_request_controls.py").write_text("# old guard\n")
    return repository, commit(repository, "original legacy links")


def retired_link_transaction(tmp_path):
    repository, base = legacy_link_base(tmp_path)
    git(repository, "rm", "--", *sorted(LEGACY_LINK_NAMES))
    for name in PORTABILITY_RECIPE_PATHS:
        path = repository / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("# reviewed portability input\n")
    (repository / preseal.ORACLE_FIXTURE_PATH).write_bytes((REPO_ROOT / preseal.ORACLE_FIXTURE_PATH).read_bytes())
    recipe = commit(repository, "retire exact legacy links")
    marker = preseal.expected_marker(repository, base, recipe)
    (repository / preseal.MARKER_PATH).write_bytes(preseal.canonical_json_bytes(marker))
    return repository, base, recipe, commit(repository, "retirement marker")


def test_retirement_inventory_binds_exact_base_links_and_target_recipe_bytes(tmp_path):
    repository, base, recipe, head = retired_link_transaction(tmp_path)
    assert set(preseal.RETIRED_SOURCE_LINKS) == LEGACY_LINK_NAMES
    assert not LEGACY_LINK_NAMES & preseal.ALLOWED_RECIPE_PATHS
    assert PORTABILITY_RECIPE_PATHS <= preseal.ALLOWED_RECIPE_PATHS
    rows = {row["path"]: row for row in preseal.diff_rows(repository, base, recipe)}
    assert {name for name, row in rows.items() if row["status"] == "D"} == LEGACY_LINK_NAMES
    for name in LEGACY_LINK_NAMES:
        raw = ("/docker/chummercomplete/" + name).encode()
        mode, oid = preseal.RETIRED_SOURCE_LINKS[name]
        assert git(repository, "ls-tree", base, "--", name) == f"{mode} blob {oid}\t{name}"
        assert rows[name] == {"path": name, "status": "D", "blob": oid,
                              "sha256": preseal.sha256_bytes(raw), "sizeBytes": len(raw)}
        assert not preseal.commit_path_exists(repository, recipe, name)
    assert rows["scripts/ai/verify_pull_request_controls.py"]["status"] == "M"
    for name in PORTABILITY_RECIPE_PATHS:
        assert rows[name]["blob"] == preseal.commit_blob(repository, recipe, name)
    receipt = preseal.validate_preseal(repository, base=base, head=head)
    assert receipt["contractVersion"] == 2
    assert all(receipt[key] is False for key in ("authority", "packageConsumerClaim", "publicationAuthorized", "releaseClaim"))
    merge = synthetic_commit(repository, preseal.tree(repository, head), base, head)
    checkout(repository, merge)
    assert preseal.validate_preseal(repository, base=base, head=head, checkout=merge)["syntheticPullRequestMerge"]
    checkout(repository, head)
    write_seal_locks(repository, head)
    sealed = commit(repository, "exact two-lock retirement seal")
    assert preseal.validate_existing_sealed_marker(repository, sealed) == head
    synthetic_seal = synthetic_commit(repository, preseal.tree(repository, sealed), head, sealed)
    preseal.validate_marker_seal_topology(repository, sealed_commit=synthetic_seal, locked_recipe_commit=head)


@pytest.mark.parametrize("attack", ["wrong-blob", "wrong-mode", "unrelated-link", "regular-deletion",
                                   "rename", "type-change", "alias-modify", "alias-add", "replacement-directory"])
def test_retirement_does_not_grant_other_deletion_or_alias_mutation_authority(tmp_path, attack):
    repository, base = legacy_link_base(tmp_path)
    name = "chummer-core-engine"
    path = repository / name
    if attack in {"wrong-blob", "wrong-mode"}:
        path.unlink()
        if attack == "wrong-blob":
            path.symlink_to("/different/host/target")
        else:
            path.write_text("/docker/chummercomplete/" + name)  # Same blob, wrong mode.
        base = commit(repository, "different base authority")
        path.unlink()
    elif attack == "unrelated-link":
        path = repository / "unreviewed-link"
        path.symlink_to("/other/host")
        base = commit(repository, "unrelated base link")
        path.unlink()
    elif attack == "regular-deletion":
        (repository / "scripts/ai/verify_pull_request_controls.py").unlink()
    elif attack == "rename":
        path.rename(repository / "README.md")
    elif attack == "alias-add":
        path.unlink()
        base = commit(repository, "base without retired alias")
        path.symlink_to("/docker/chummercomplete/" + name)
    else:
        path.unlink()
        if attack == "type-change":
            path.write_text("replacement regular bytes")
        elif attack == "replacement-directory":
            path.mkdir()
            (path / "file").write_text("replacement")
        else:
            path.symlink_to("relative-replacement")
    recipe = commit(repository, "forbidden retirement change")
    with pytest.raises(preseal.PresealError):
        preseal.diff_rows(repository, base, recipe)


@pytest.mark.parametrize("kind", ["file", "directory", "broken-link"])
@pytest.mark.parametrize("ignored", [False, True])
def test_retired_path_must_be_absent_even_when_git_status_hides_resurrection(tmp_path, kind, ignored):
    repository, base, _, head = retired_link_transaction(tmp_path)
    name = "chummer-core-engine"
    if ignored:
        (repository / ".git/info/exclude").write_text(name + "\n")
    path = repository / name
    if kind == "file":
        path.write_text("resurrected")
    elif kind == "directory":
        path.mkdir()
    else:
        path.symlink_to("missing-host-target")
    hidden = ignored or kind == "directory"
    assert (git(repository, "status", "--porcelain") == "") == hidden
    with pytest.raises(preseal.PresealError, match="resurrected" if hidden else "dirty"):
        preseal.validate_preseal(repository, base=base, head=head)


@pytest.mark.parametrize("field,value", [("blob", "0" * 40), ("sha256", "0" * 64), ("sizeBytes", 1),
                                        ("status", "A"), ("path", "unrelated-file")])
def test_forged_deletion_marker_metadata_cannot_replace_exact_base_binding(tmp_path, field, value):
    repository, base, recipe, head = retired_link_transaction(tmp_path)
    marker = json.loads(preseal.commit_bytes(repository, head, preseal.MARKER_PATH))
    row = next(row for row in marker["recipeChanges"] if row["status"] == "D")
    row[field] = value
    checkout(repository, recipe)
    (repository / preseal.MARKER_PATH).write_bytes(preseal.canonical_json_bytes(marker))
    forged = commit(repository, "forged deletion marker")
    with pytest.raises(preseal.PresealError, match="differs from exact recipe authority"):
        preseal.validate_preseal(repository, base=base, head=forged)




@pytest.mark.parametrize("name", [
    "Sr5LocalPlayJournalCapacityTests.cs", "Sr5LocalPlayPresenterIsolationTests.cs",
])
def test_shared_play_regressions_have_exact_source_only_recipe_membership(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, name: str,
) -> None:
    member = f"Chummer.Tests/Presentation/{name}"
    assert member in preseal.OWNER_CONTEXT_RECIPE_PATHS
    assert member in preseal.ALLOWED_RECIPE_PATHS
    payload = (REPO_ROOT / member).read_bytes()
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs: f"A\t{member}")
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: payload)
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert preseal.diff_rows(tmp_path, "a" * 40, "b" * 40) == [{
        "path": member, "status": "A", "blob": "c" * 40,
        "sha256": preseal.sha256_bytes(payload), "sizeBytes": len(payload),
    }]
    for forbidden in (
        "Chummer.Tests/Presentation/Sr5LocalPlayUnreviewedTests.cs",
        "Chummer.Tests/Presentation/Sr5LocalPlay*.cs",
        "Chummer.Presentation/Overview/Sr5LocalPlayPresenter.Unreviewed.cs",
        *preseal.CANONICAL_LOCK_PATHS, preseal.MARKER_PATH,
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, name=forbidden, **kwargs: f"A\t{name}")
        with pytest.raises(preseal.PresealError, match="path is not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)


def test_pipeline_app_source_inputs_are_explicit_preseal_recipe_paths() -> None:
    """R7: owner-approved Windows client deliverables ride the explicit preseal recipe path set."""
    members = {
        "Chummer.Avalonia/Controls/CharacterRosterControl.axaml.cs",
        "Chummer.Avalonia/Controls/ClassicMenuBar.axaml.cs",
        "Chummer.Avalonia/Controls/ShellMenuBarControl.axaml.cs",
        "Chummer.Tests/Presentation/DesktopThemeManagerTests.cs",
        "Chummer/chummer.ico",
    }
    assert members <= preseal.ALLOWED_RECIPE_PATHS


def test_no_unreviewed_avalonia_paths_in_preseal_recipe_paths() -> None:
    """R7 guard: only the owner-approved Avalonia/ICO paths may be recipe-legal."""
    # The reviewed Blackout recipe changes only the roster control corner radius.
    assert "Chummer.Avalonia/Controls/CharacterRosterControl.axaml" in preseal.ALLOWED_RECIPE_PATHS
    forbidden = {
        "Chummer.Avalonia/Controls/ClassicMenuBar.axaml",
        "Chummer.Avalonia/Controls/ShellMenuBarControl.axaml",
        "Chummer.Avalonia/Controls/UnreviewedControl.axaml",
    }
    assert forbidden.isdisjoint(preseal.ALLOWED_RECIPE_PATHS)


def test_pipeline_r9_residual_ports_are_explicit_preseal_recipe_paths() -> None:
    """R9: pipeline-main residual ports ride the explicit preseal recipe path set."""
    members = {
        "Chummer.Avalonia/MainWindow.EventHandlers.cs",
        "Chummer.Avalonia/MainWindow.PostRefreshCoordinators.cs",
    }
    assert members <= preseal.ALLOWED_RECIPE_PATHS


def test_no_unreviewed_mainwindow_paths_in_preseal_recipe_paths() -> None:
    """R9 guard: only the owner-approved MainWindow paths may be recipe-legal."""
    forbidden = {
        # Chummer.Avalonia/MainWindow.axaml.cs: reviewed and owner-authorized via the
        # WIN-002..WIN-005 merge window (2026-10-31 "merge everything" authorization).
        "Chummer.Avalonia/MainWindow.SelectionHandlers.cs",
    }
    assert forbidden.isdisjoint(preseal.ALLOWED_RECIPE_PATHS)


def test_shared_wizard_recipe_membership_is_exact_and_closed(tmp_path, monkeypatch) -> None:
    expected = {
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
    assert preseal.WIZARD_SOURCE_FILES == expected
    assert expected <= preseal.ALLOWED_RECIPE_PATHS
    monkeypatch.setattr(preseal, "git", lambda *args, **kwargs:
        "\n".join(f"M\t{name}" for name in sorted(expected)))
    monkeypatch.setattr(preseal, "commit_bytes", lambda *args: b"reviewed-wizard-source")
    monkeypatch.setattr(preseal, "commit_blob", lambda *args: "c" * 40)
    assert {row["path"] for row in preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)} == expected
    for forbidden in (
        "Chummer.Presentation/Overview/CharacterOverviewPresenter.UnreviewedWizard.cs",
        "tests/Chummer.CommonWizard.ObservationTests/Unreviewed.cs",
        "tests/Chummer.ConditionWizard.ObservationTests/Unreviewed.cs",
        "tests/Unreviewed.ObservationTests/Program.cs",
        *preseal.CANONICAL_LOCK_PATHS, preseal.MARKER_PATH,
    ):
        monkeypatch.setattr(preseal, "git", lambda *args, name=forbidden, **kwargs: f"M\t{name}")
        with pytest.raises(preseal.PresealError, match="path is not allowed"):
            preseal.diff_rows(tmp_path, "a" * 40, "b" * 40)
