#!/usr/bin/env bash
set -euo pipefail

repo_root_physical="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd -P)"
repo_root_alias_candidate="${CHUMMER_UI_REPO_ROOT_ALIAS:-$repo_root_physical}"
repo_root="$repo_root_physical"
if [[ -n "$repo_root_alias_candidate" && -d "$repo_root_alias_candidate" ]]; then
  alias_physical="$(cd "$repo_root_alias_candidate" && pwd -P)"
  if [[ "$alias_physical" == "$repo_root_physical" ]]; then
    repo_root="$(cd -L "$repo_root_alias_candidate" && pwd -L)"
  fi
fi
proof_file="$repo_root/.codex-studio/generated/rule-environment-studio-proof.json"
manifest_target="${1:-${CHUMMER_PORTAL_DOWNLOADS_VERIFY_URL:-}}"
verify_mode="${CHUMMER_VERIFY_MODE:-slice}"
verify_report_output="${CHUMMER_VERIFY_REPORT_OUTPUT:-$repo_root/.codex-studio/generated/UI_VERIFY_REPORT.generated.json}"
verify_report_status="failed"

case "$verify_mode" in
  scaffold|slice|integration|release)
    ;;
  *)
    echo "verify.sh: CHUMMER_VERIFY_MODE must be scaffold, slice, integration, or release" >&2
    exit 2
    ;;
esac

python3 "$repo_root/scripts/ai/verify_mode_contract.py" start \
  --output "$verify_report_output" --mode "$verify_mode"

finish_verify_report() {
  local exit_code=$?
  local final_status="failed"
  trap - EXIT
  if [[ "$verify_report_status" == "passed" && "$exit_code" -eq 0 ]]; then
    final_status="passed"
  elif [[ "$exit_code" -eq 0 ]]; then
    exit_code=1
  fi
  if ! python3 "$repo_root/scripts/ai/verify_mode_contract.py" finish \
      --output "$verify_report_output" --mode "$verify_mode" \
      --status "$final_status" --exit-code "$exit_code"; then
    echo "verify.sh: failed to finalize verification report $verify_report_output" >&2
    [[ "$exit_code" -ne 0 ]] || exit_code=2
  fi
  exit "$exit_code"
}
trap finish_verify_report EXIT

skip_or_fail() {
  local code="$1"
  local detail="$2"
  python3 "$repo_root/scripts/ai/verify_mode_contract.py" skip \
    --output "$verify_report_output" --mode "$verify_mode" \
    --code "$code" --detail "$detail"
  if [[ "$verify_mode" == "release" ]]; then
    echo "verify.sh: release verification cannot skip: $detail" >&2
    exit 190
  fi
  echo "[verify] SKIP ($code): $detail" >&2
}

echo "[verify] mode=$verify_mode report=$verify_report_output"

if [[ "$verify_mode" == "integration" || "$verify_mode" == "release" ]]; then
  if [[ "${CHUMMER_ALLOW_STUB_PACKAGES:-0}" != "0" ]]; then
    echo "verify.sh: $verify_mode mode forbids stub packages" >&2
    exit 191
  fi
  export CHUMMER_ALLOW_STUB_PACKAGES=0
  if [[ "${CHUMMER_USE_LOCAL_COMPATIBILITY_TREE:-0}" != "0" ]]; then
    echo "verify.sh: $verify_mode mode requires package-plane inputs, not sibling project references" >&2
    exit 192
  fi
  published_feed_root="${CHUMMER_PUBLISHED_FEED_ROOT:-}"
  published_nuget_config="${CHUMMER_PUBLISHED_NUGET_CONFIG:-}"
  published_nuget_config_sha256="${CHUMMER_PUBLISHED_NUGET_CONFIG_SHA256:-}"
  published_feed_sha256="${CHUMMER_PUBLISHED_FEED_SHA256:-}"
  if [[ -z "$published_feed_root" || -z "$published_nuget_config" || -z "$published_nuget_config_sha256" || -z "$published_feed_sha256" ]]; then
    echo "verify.sh: $verify_mode mode requires an exact NuGet.Config, feed root, and both authority digests" >&2
    exit 193
  fi
  python3 "$repo_root/scripts/ai/verify_mode_contract.py" validate-feed-authority \
    --config "$published_nuget_config" \
    --feed-root "$published_feed_root" \
    --config-sha256 "$published_nuget_config_sha256" \
    --feed-sha256 "$published_feed_sha256"
  if [[ -n "${CHUMMER_PUBLISHED_FEED_SOURCES:-}" && "${CHUMMER_PUBLISHED_FEED_SOURCES}" != "$published_feed_root" ]]; then
    echo "verify.sh: $verify_mode mode rejects a published source that differs from the validated feed root" >&2
    exit 193
  fi
  export CHUMMER_PUBLISHED_FEED_SOURCES="$published_feed_root"
  isolated_cache_root="${CHUMMER_VERIFY_ISOLATED_CACHE_ROOT:-}"
  if [[ -z "$isolated_cache_root" || "$isolated_cache_root" != /* || -e "$isolated_cache_root" ]]; then
    echo "verify.sh: $verify_mode mode requires a new absolute CHUMMER_VERIFY_ISOLATED_CACHE_ROOT" >&2
    exit 194
  fi
  mkdir -m 700 "$isolated_cache_root"
  export NUGET_PACKAGES="$isolated_cache_root/nuget-packages"
  export CHUMMER_STRICT_PACKAGE_CACHE_PARENT="$isolated_cache_root/package-plane-invocations"
  export DOTNET_CLI_HOME="$isolated_cache_root/dotnet-home"
  export XDG_CACHE_HOME="$isolated_cache_root/xdg-cache"
  export XDG_DATA_HOME="$isolated_cache_root/xdg-data"
  mkdir -m 700 \
    "$NUGET_PACKAGES" \
    "$CHUMMER_STRICT_PACKAGE_CACHE_PARENT" \
    "$DOTNET_CLI_HOME" \
    "$XDG_CACHE_HOME" \
    "$XDG_DATA_HOME"
elif [[ "${CHUMMER_USE_LOCAL_COMPATIBILITY_TREE:-0}" == "1" ]]; then
  skip_or_fail "package_plane.local_tree" "scaffold/slice verification is using the explicitly selected local compatibility tree"
elif [[ -z "${CHUMMER_PUBLISHED_FEED_SOURCES:-}" ]]; then
  export CHUMMER_USE_LOCAL_COMPATIBILITY_TREE=1
  skip_or_fail "package_plane.local_tree" "scaffold/slice verification selected the local compatibility tree because no package feed was configured"
fi

if [[ "$verify_mode" == "scaffold" || "$verify_mode" == "slice" ]]; then
  if [[ "${CHUMMER_ALLOW_STUB_PACKAGES:-0}" != "0" ]]; then
    skip_or_fail "package_plane.stub_packages" "scaffold/slice verification allows generated stub packages"
  fi
fi

case "${CHUMMER_VERIFY_AVALONIA_PRIMARY_ROUTE_PROOF:-1}" in
  1)
    ;;
  0)
    skip_or_fail "proof.avalonia_primary_route_disabled" "Avalonia primary-route proof was explicitly disabled"
    ;;
  *)
    echo "verify.sh: CHUMMER_VERIFY_AVALONIA_PRIMARY_ROUTE_PROOF must be exactly 0 or 1" >&2
    exit 195
    ;;
esac

if [[ -f "$proof_file" ]]; then
  python3 "$repo_root/scripts/ai/verify_mode_contract.py" inspect-proof --proof "$proof_file"
else
  skip_or_fail "proof.rule_environment_missing" "rule-environment studio proof is not present at $proof_file"
fi

if [[ -n "$manifest_target" ]]; then
  bash "$repo_root/scripts/verify-releases-manifest.sh" "$manifest_target"
else
  skip_or_fail "proof.release_manifest_missing" "no explicit portal release manifest target is configured"
fi

if [[ "$verify_mode" == "release" ]]; then
  python3 "$repo_root/scripts/ai/verify_mode_contract.py" validate-release-inputs \
    --proof "$proof_file" --manifest-target "$manifest_target" \
    --max-age-seconds "${CHUMMER_VERIFY_MAX_PROOF_AGE_SECONDS:-86400}"
fi
cd "$repo_root"

test -f docs/COMPATIBILITY_CARGO.md
test -f docs/WORKBENCH_RELEASE_SIGNOFF.md

echo "[verify] checking codex-studio tracked artifact guard..."
bash scripts/ai/milestones/codex-studio-tracking-check.sh

if [ "${CHUMMER_VERIFY_CROSS_REPO_BUILDS:-0}" = "1" ]; then
  echo "[verify] running opt-in cross-repo contract builds..."

  if [ -f "$repo_root/../chummer-hub-registry/Chummer.Hub.Registry.Contracts/Chummer.Hub.Registry.Contracts.csproj" ]; then
    bash "$repo_root/scripts/ai/with-package-plane.sh" build "$repo_root/../chummer-hub-registry/Chummer.Hub.Registry.Contracts/Chummer.Hub.Registry.Contracts.csproj" --nologo -m:1 >/dev/null
  else
    skip_or_fail "owner.hub_registry_missing" "hub-registry owner project is not present for the requested cross-repo build"
  fi

  if [ -f "$repo_root/../chummer.run-services/Chummer.Run.Contracts/Chummer.Run.Contracts.csproj" ]; then
    bash "$repo_root/scripts/ai/with-package-plane.sh" build "$repo_root/../chummer.run-services/Chummer.Run.Contracts/Chummer.Run.Contracts.csproj" --nologo -m:1 >/dev/null
  else
    skip_or_fail "owner.run_services_missing" "run-services owner project is not present for the requested cross-repo build"
  fi
fi

echo "[verify] checking contract package consumption..."
bash scripts/ai/milestones/p5-contract-package-boundary-check.sh

echo "[verify] checking desktop runtime resilience regression guard..."
desktop_runtime_test_filter='FullyQualifiedName~DesktopCrashRuntimeTests|FullyQualifiedName~DesktopPreferenceRuntimeTests|FullyQualifiedName~DesktopStartupSmokeRuntimeTests|FullyQualifiedName~DesktopUpdateRuntimeTests|FullyQualifiedName~DesktopInstallLinkingRuntimeTests'
if [[ "$verify_mode" == "integration" || "$verify_mode" == "release" ]]; then
  core_projection_root="${CHUMMER_CORE_PROJECTION_CONTENT_ROOT:?explicit pinned Core content root required for Product.UnitTests}"
  core_projection_before="$(python3 scripts/ai/verify_creation_projection_content.py --core-root "$core_projection_root")"
  bash scripts/ai/with-package-plane.sh build \
    Chummer.Product.UnitTests/Chummer.Product.UnitTests.csproj \
    -c Release -v minimal --nologo --disable-build-servers -m:1 \
    -p:BuildInParallel=false -p:UseSharedCompilation=false
  # Microsoft.Testing.Platform must not receive MSBuild switches such as -m:1.
  dotnet "$repo_root/Chummer.Product.UnitTests/bin/Release/net10.0/Chummer.Product.UnitTests.dll" \
    --minimum-expected-tests 1021 --no-progress \
    --test-parameter "ChummerCoreContentRoot=$core_projection_root"
  core_projection_after="$(python3 scripts/ai/verify_creation_projection_content.py --core-root "$core_projection_root")"
  if [[ "$core_projection_before" != "$core_projection_after" ]]; then
    echo "verify.sh: Core projection content changed during Product.UnitTests" >&2
    exit 195
  fi
else
  bash scripts/ai/test.sh Chummer.Tests/Chummer.Tests.csproj --no-restore -v minimal -p:RunDesktopUpdateTestsOnly=true --filter "$desktop_runtime_test_filter"
fi

echo "[verify] checking windows installer payload gate syntax and regression tests..."
bash -n scripts/publish-download-bundle.sh
bash -n scripts/publish-download-bundle-http.sh
bash -n scripts/publish-download-bundle-s3.sh
python3 -m pytest -q \
  tests/test_desktop_release_matrix_gate.py \
  tests/test_public_windows_payload_metadata.py \
  tests/test_windows_bootstrap_payload_gate_support.py \
  tests/test_windows_installer_payload_gate.py \
  tests/test_windows_installer_update_handoff_gate.py

if ! rg -n '<ChummerUseLocalCompatibilityTree Condition="'\''\$\(ChummerUseLocalCompatibilityTree\)'\'' == '\'''\''">false</ChummerUseLocalCompatibilityTree>' \
  Directory.Build.props >/dev/null; then
  echo "[verify] FAIL: the local compatibility tree must be opt-in instead of the ambient default."
  exit 20
fi

if ! rg -n 'ChummerRunContractsPackageId|ChummerRunContractsPackageVersion|ChummerHubRegistryContractsPackageId|ChummerHubRegistryContractsPackageVersion|ChummerLocalHubRegistryContractsProject' \
  Directory.Build.props >/dev/null; then
  echo "[verify] FAIL: run-service and hub-registry contract package-plane properties are missing from Directory.Build.props."
  exit 21
fi

if ! rg -n 'with-package-plane\.sh' \
  scripts/ai/build.sh scripts/ai/test.sh scripts/ai/restore.sh \
  scripts/ai/milestones/b13-accessibility-signoff-check.sh \
  scripts/test-blazor-components.sh scripts/build-desktop-installer.sh >/dev/null; then
  echo "[verify] FAIL: repo-local build, test, restore, and installer flows must route through the package-plane helper."
  exit 22
fi

if ! rg -n 'PackageReference Include="\$\(ChummerHubRegistryContractsPackageId\)" Version="\$\(ChummerHubRegistryContractsPackageVersion\)"' \
  Chummer.Desktop.Runtime/Chummer.Desktop.Runtime.csproj >/dev/null; then
  echo "[verify] FAIL: desktop runtime must consume hub-registry contracts through the package plane fallback."
  exit 23
fi

if ! rg -n 'PackageReference Include="\$\(ChummerRunContractsPackageId\)" Version="\$\(ChummerRunContractsPackageVersion\)"' \
  Chummer.Presentation/Chummer.Presentation.csproj \
  Chummer.Blazor/Chummer.Blazor.csproj \
  Chummer.Blazor.Desktop/Chummer.Blazor.Desktop.csproj \
  Chummer.Avalonia/Chummer.Avalonia.csproj \
  Chummer.Tests/Chummer.Tests.csproj >/dev/null; then
  echo "[verify] FAIL: workbench projects must consume run contracts through the package plane fallback."
  exit 25
fi

if rg -n 'HintPath>.*chummer-hub-registry' Chummer.Desktop.Runtime/Chummer.Desktop.Runtime.csproj >/dev/null; then
  echo "[verify] FAIL: desktop runtime must not depend on sibling hub-registry build artifacts."
  exit 24
fi

if [ -d Chummer.Session.Web ] || [ -d Chummer.Coach.Web ]; then
  echo "[verify] FAIL: play/mobile heads still exist in the presentation repo."
  exit 7
fi

if rg -n 'Chummer\.Session\.Web|Chummer\.Coach\.Web' Chummer.sln Chummer.Presentation.sln Docker/Dockerfile.tests docker-compose.yml scripts/ai/day1-p1-setup.sh >/dev/null; then
  echo "[verify] FAIL: repo build wiring still references removed play/mobile heads."
  exit 8
fi

echo "[verify] checking post-split ownership guard..."
bash scripts/ai/milestones/b11-post-split-ownership-check.sh

echo "[verify] checking NPC Persona Studio backlog mapping guard..."
bash scripts/ai/milestones/b11-npc-persona-studio-check.sh

echo "[verify] checking UI milestone coverage registry guard..."
bash scripts/ai/milestones/ui-milestone-coverage-check.sh

echo "[verify] syncing canonical UI design mirror subset..."
bash scripts/ai/sync-ui-design-mirror.sh >/dev/null

echo "[verify] checking UI design mirror hygiene guard..."
bash scripts/ai/milestones/ui-design-mirror-hygiene-check.sh

echo "[verify] checking flagship design mirror completeness guard..."
bash scripts/ai/milestones/design-mirror-completeness-check.sh

echo "[verify] checking ruleset-specific workbench adaptation guard..."
bash scripts/ai/milestones/ruleset-ui-adaptation-check.sh

echo "[verify] checking Chummer5a layout hard gate..."
bash scripts/ai/milestones/chummer5a-layout-hard-gate.sh

echo "[verify] checking UI gold proof-depth hardening gate..."
bash scripts/ai/milestones/ui-gold-proof-depth-gate.sh

echo "[verify] checking delegate and command-route parity guard..."
bash scripts/ai/milestones/delegate-command-route-parity-check.sh

echo "[verify] checking generated dialog element parity guard..."
bash scripts/ai/milestones/generated-dialog-element-parity-check.sh

echo "[verify] checking section host and ruleset parity guard..."
bash scripts/ai/milestones/section-host-ruleset-parity-check.sh

echo "[verify] checking standalone interactive control inventory guard..."
bash scripts/ai/milestones/interactive-control-inventory-check.sh

echo "[verify] checking recursive UI event exit gate..."
bash scripts/ai/milestones/recursive-ui-event-exit-gate.sh

echo "[verify] checking startup workbench survival guard..."
bash scripts/ai/milestones/startup-workbench-survival-check.sh

echo "[verify] checking Chummer5a legacy UI element parity guard..."
bash scripts/ai/milestones/chummer5a-legacy-ui-element-parity-check.sh

echo "[verify] checking Chummer4 legacy UI element parity guard..."
bash scripts/ai/milestones/chummer4-legacy-ui-element-parity-check.sh

echo "[verify] checking direct SR5/SR6 UI parity audit..."
bash scripts/ai/milestones/sr5-sr6-ui-parity-audit-check.sh

echo "[verify] checking ui-kit shell chrome guard..."
bash scripts/ai/milestones/p5-ui-kit-shell-chrome-check.sh

echo "[verify] checking ui-kit design token/theme queue guard..."
bash scripts/ai/milestones/p5-ui-kit-design-token-check.sh

echo "[verify] checking ui-kit accessibility/state guard..."
bash scripts/ai/milestones/p5-ui-kit-accessibility-state-check.sh

echo "[verify] checking ui-kit package-only boundary guard..."
if ! rg -n 'PackageReference Include="\$\(ChummerUiKitPackageId\)" Version="\$\(ChummerUiKitPackageVersion\)"' \
  Chummer.Presentation/Chummer.Presentation.csproj >/dev/null; then
  echo "[verify] FAIL: Chummer.Presentation must consume Chummer.Ui.Kit as a package reference."
  exit 9
fi

echo "[verify] checking MIG-095 workspace benchmark ownership guard..."
bash scripts/ai/milestones/mig-095-benchmark-ownership-check.sh

if ! rg -n 'ChummerCampaignContractsPackageId|ChummerCampaignContractsPackageVersion|ChummerLocalCampaignContractsProject' \
  Directory.Build.props >/dev/null; then
  echo "[verify] FAIL: campaign-contract package plane properties are missing from Directory.Build.props."
  exit 14
fi

if ! rg -n 'PackageReference Include="\$\(ChummerCampaignContractsPackageId\)" Version="\$\(ChummerCampaignContractsPackageVersion\)"' \
  Chummer.Blazor/Chummer.Blazor.csproj Chummer.Tests/Chummer.Tests.csproj >/dev/null; then
  echo "[verify] FAIL: Blazor and test projects must consume Chummer.Campaign.Contracts through the package plane fallback."
  exit 15
fi

if rg -n 'namespace Chummer\.Campaign\.Contracts' \
  Chummer.Blazor Chummer.Presentation Chummer.Avalonia Chummer.Tests -g '*.cs' >/dev/null; then
  echo "[verify] FAIL: campaign contract shadows were reintroduced in the UI repo."
  exit 16
fi

if rg -n '\b(class|record)\s+(TokenCanon|ThemeCompiler|ShellChrome|AccessibilityState|Banner|StaleStateBadge|ApprovalChip|OfflineBanner|DenseTableHeader|DenseRowMetadata|ExplainChip|SpiderStatusCard|ArtifactStatusCard)\b|\b(static\s+)?UiAdapterPayload\s+Adapt(ShellChrome|AccessibilityState|Banner|StaleStateBadge|ApprovalChip|OfflineBanner|DenseTableHeader|DenseRowMetadata|ExplainChip|SpiderStatusCard|ArtifactStatusCard)\s*\(' \
  Chummer.Presentation Chummer.Blazor Chummer.Avalonia Chummer.Tests -g '*.cs' >/dev/null; then
  echo "[verify] FAIL: source-copied ui-kit token/theme/shell/accessibility primitives were reintroduced."
  exit 10
fi

if ! rg -n '^# Compatibility Cargo$|`Chummer/`|`ChummerDataViewer/`|`TextblockConverter/`|`Translator/`' \
  docs/COMPATIBILITY_CARGO.md >/dev/null; then
  echo "[verify] FAIL: compatibility cargo inventory must explicitly document retained legacy roots." >&2
  exit 12
fi

if ! rg -n 'b3-build-lab-check\.sh|b10-contact-network-check\.sh|b9-campaign-journal-check\.sh|b8-runtime-inspector-check\.sh|b12-generated-asset-dispatch-check\.sh|b11-npc-persona-studio-check\.sh|b4-gm-board-spider-feed-check\.sh|b13-accessibility-signoff-check\.sh|b14-flagship-ui-release-gate\.sh|chummer5a-screenshot-review-gate\.sh|classic-dense-workbench-posture-gate\.sh|materialize-desktop-executable-exit-gate\.sh|b7-browser-isolation-check\.sh|b2-browse-virtualization-check\.sh|RulesetExplainRenderer\.cs' \
  docs/WORKBENCH_RELEASE_SIGNOFF.md >/dev/null; then
  echo "[verify] FAIL: workbench release signoff must keep E0/F0 evidence explicit." >&2
  exit 13
fi

if ! rg -n 'b15-localization-release-gate\.sh' docs/WORKBENCH_RELEASE_SIGNOFF.md >/dev/null; then
  echo "[verify] FAIL: workbench release signoff must keep localization release evidence explicit." >&2
  exit 26
fi

echo "[verify] checking B13 accessibility signoff guard..."
export CHUMMER_B13_TESTS_REQUIRED=1
bash scripts/ai/milestones/b13-accessibility-signoff-check.sh
unset CHUMMER_B13_TESTS_REQUIRED

echo "[verify] checking B14 flagship UI release gate..."
bash scripts/ai/milestones/b14-flagship-ui-release-gate.sh

echo "[verify] checking hosted public-edge Blazor route-entry proof receipt guard..."
bash scripts/ai/milestones/blazor-public-edge-workbench-proof-check.sh

echo "[verify] checking hosted public-edge Blazor execution-proof receipt guard..."
bash scripts/ai/milestones/blazor-public-edge-execution-proof-check.sh

echo "[verify] checking aggregate Blazor browser-lane proof-set receipt guard..."
bash scripts/ai/milestones/blazor-browser-lane-proof-set-check.sh

echo "[verify] checking public browser/PWA play-surface horizon guard..."
bash scripts/ai/milestones/blazor-play-surface-horizon-check.sh

echo "[verify] checking classic dense workbench posture gate..."
bash scripts/ai/milestones/classic-dense-workbench-posture-gate.sh

echo "[verify] checking veteran task-time evidence gate..."
bash scripts/ai/milestones/veteran-task-time-evidence-gate.sh

echo "[verify] checking Chummer5a legacy-equivalent chrome gate..."
bash scripts/ai/milestones/chummer5a-legacy-equivalent-chrome-gate.sh

echo "[verify] checking Chummer5a muscle-memory parity gate..."
bash scripts/ai/milestones/chummer5a-muscle-memory-parity-gate.sh

echo "[verify] checking Chummer4/SR4 muscle-memory parity gate..."
bash scripts/ai/milestones/chummer4-sr4-muscle-memory-parity-gate.sh

echo "[verify] checking SR6 shared muscle-memory parity gate..."
bash scripts/ai/milestones/sr6-shared-muscle-memory-gate.sh

echo "[verify] checking SR6 ruleset UI sophistication gate..."
bash scripts/ai/milestones/sr6-ruleset-ui-sophistication-gate.sh

echo "[verify] checking design-authorized parity softening gate..."
bash scripts/ai/milestones/design-authorized-parity-softening-check.sh

echo "[verify] checking shared legacy-equivalent chrome gate..."
bash scripts/ai/milestones/chummer-shared-legacy-equivalent-chrome-gate.sh

echo "[verify] checking Chummer5a screenshot review gate..."
bash scripts/ai/milestones/chummer5a-screenshot-review-gate.sh

echo "[verify] materializing Chummer5a effective UI element parity audit..."
python3 scripts/ai/materialize_chummer5a_ui_element_parity_effective_audit.py

echo "[verify] checking Pixefy Chummer5a screenshot comparison gate..."
bash scripts/ai/milestones/pixefy-chummer5a-screenshot-comparison-gate.sh

echo "[verify] checking next-90 M141 direct import-route proof guard..."
bash scripts/ai/milestones/next90-m141-ui-direct-import-route-proof-check.sh

echo "[verify] checking next-90 M142 direct workflow proof guard..."
bash scripts/ai/milestones/next90-m142-ui-direct-workflow-proof-check.sh

echo "[verify] checking next-90 M143 direct output proof guard..."
bash scripts/ai/milestones/next90-m143-ui-direct-output-proof-check.sh

echo "[verify] checking dense workbench recovery gate..."
bash scripts/ai/milestones/dense-workbench-recovery-gate.sh

echo "[verify] checking W1 desktop executable exit gate..."
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_ALLOW_VERIFY_RELEASE_CHANNEL_OVERRIDE=1 \
CHUMMER_LINUX_DESKTOP_EXIT_GATE_SKIP_DESIGN_SUPERVISOR_REFRESH=1 \
  bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh

echo "[verify] checking W1 desktop executable gate blocking findings aliases..."
python3 - <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

receipt_path = Path(".codex-studio/published/DESKTOP_EXECUTABLE_EXIT_GATE.generated.json")
payload = json.loads(receipt_path.read_text(encoding="utf-8-sig"))

reasons = payload.get("reasons")
blocking_findings = payload.get("blockingFindings")
blocking_findings_alias = payload.get("blocking_findings")
blocking_findings_count = payload.get("blockingFindingsCount")
blocking_findings_count_alias = payload.get("blocking_findings_count")
blocked_by_external_constraints_only = payload.get("blockedByExternalConstraintsOnly")
blocked_by_external_constraints_only_alias = payload.get("blocked_by_external_constraints_only")
blocking_mode = payload.get("blockingMode")
blocking_mode_alias = payload.get("blocking_mode")

if not isinstance(reasons, list):
    raise SystemExit("verify gate failed: desktop executable gate payload is missing reasons list.")
if not isinstance(blocking_findings, list):
    raise SystemExit("verify gate failed: desktop executable gate payload is missing blockingFindings list.")
if not isinstance(blocking_findings_alias, list):
    raise SystemExit("verify gate failed: desktop executable gate payload is missing blocking_findings list.")
if blocking_findings != reasons or blocking_findings_alias != reasons:
    raise SystemExit(
        "verify gate failed: desktop executable gate payload carries blocking-findings alias drift between reasons/blockingFindings/blocking_findings."
    )
if not isinstance(blocking_findings_count, int) or blocking_findings_count != len(reasons):
    raise SystemExit("verify gate failed: desktop executable gate payload blockingFindingsCount does not match reasons count.")
if not isinstance(blocking_findings_count_alias, int) or blocking_findings_count_alias != len(reasons):
    raise SystemExit("verify gate failed: desktop executable gate payload blocking_findings_count does not match reasons count.")
if not isinstance(blocked_by_external_constraints_only, bool):
    raise SystemExit("verify gate failed: desktop executable gate payload is missing blockedByExternalConstraintsOnly bool.")
if not isinstance(blocked_by_external_constraints_only_alias, bool):
    raise SystemExit("verify gate failed: desktop executable gate payload is missing blocked_by_external_constraints_only bool.")
if blocked_by_external_constraints_only != blocked_by_external_constraints_only_alias:
    raise SystemExit(
        "verify gate failed: desktop executable gate payload carries blocked-by-external alias drift between blockedByExternalConstraintsOnly and blocked_by_external_constraints_only."
    )
if blocking_mode not in {"none", "external_only", "mixed_or_local"}:
    raise SystemExit("verify gate failed: desktop executable gate payload blockingMode is invalid.")
if blocking_mode_alias != blocking_mode:
    raise SystemExit("verify gate failed: desktop executable gate payload carries blockingMode/blocking_mode alias drift.")
PY

restore_desktop_executable_exit_gate_receipt() {
  CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
    bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >/dev/null 2>&1 || true
}
trap restore_desktop_executable_exit_gate_receipt EXIT

echo "[verify] checking W1 desktop executable gate fail-close mutation for unexpected desktopTupleCoverage keys..."
hub_registry_root="${CHUMMER_HUB_REGISTRY_ROOT:-$("$repo_root/scripts/resolve-hub-registry-root.sh" 2>/dev/null || true)}"
canonical_release_channel_path="${hub_registry_root:+$hub_registry_root/.codex-studio/published/RELEASE_CHANNEL.generated.json}"
default_release_channel_path="$repo_root/Docker/Downloads/RELEASE_CHANNEL.generated.json"
if [[ -n "$canonical_release_channel_path" && -f "$canonical_release_channel_path" ]]; then
  release_channel_path_default="$canonical_release_channel_path"
else
  release_channel_path_default="$default_release_channel_path"
fi
verified_release_channel_path="$repo_root/.tmp/verify-release-channel/RELEASE_CHANNEL.generated.json"

echo "[verify] refreshing verified release-channel mirror..."
python3 scripts/materialize-verified-release-channel-mirror.py >/dev/null

if [[ ! -f "$canonical_release_channel_path" && -f "$verified_release_channel_path" && ( ! -f "$release_channel_path_default" || "$verified_release_channel_path" -nt "$release_channel_path_default" ) ]]; then
  release_channel_path_default="$verified_release_channel_path"
fi

if [ "${CHUMMER_VERIFY_AVALONIA_PRIMARY_ROUTE_PROOF:-1}" = "1" ]; then
  echo "[verify] checking next90 Avalonia primary route proof guard..."
  avalonia_primary_route_proof_output="${CHUMMER_AVALONIA_PRIMARY_ROUTE_PROOF_OUTPUT:-$repo_root/.codex-studio/published/NEXT90_M101_AVALONIA_PRIMARY_ROUTE_PROOF.generated.json}"
  default_avalonia_primary_route_receipt_dir="$repo_root/Docker/Downloads/startup-smoke"
  canonical_avalonia_primary_route_receipt_dir="${hub_registry_root:+$hub_registry_root/.codex-studio/published/startup-smoke}"
  if [[ -n "$canonical_avalonia_primary_route_receipt_dir" && -d "$canonical_avalonia_primary_route_receipt_dir" ]]; then
    avalonia_primary_route_receipt_dir_default="$canonical_avalonia_primary_route_receipt_dir"
  else
    avalonia_primary_route_receipt_dir_default="$default_avalonia_primary_route_receipt_dir"
  fi
  avalonia_primary_route_receipt_dir="${CHUMMER_AVALONIA_PRIMARY_ROUTE_STARTUP_SMOKE_DIR:-$avalonia_primary_route_receipt_dir_default}"
  if [ "${CHUMMER_AVALONIA_PRIMARY_ROUTE_PROOF_ALLOW_MISSING_RECEIPTS:-0}" = "1" ] && [ ! -d "$avalonia_primary_route_receipt_dir" ]; then
    skip_or_fail "proof.avalonia_startup_smoke_missing" "Avalonia primary-route proof cannot run because startup-smoke receipts are unavailable"
  else
    python3 scripts/verify-avalonia-primary-route-proof.py \
      --manifest "$release_channel_path_default" \
      --startup-smoke-dir "$avalonia_primary_route_receipt_dir" \
      --output "$avalonia_primary_route_proof_output"
  fi
fi

desktop_tuple_mutation_release_channel="$(mktemp)"
desktop_tuple_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$desktop_tuple_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    desktop_tuple_coverage = {}
payload["desktopTupleCoverage"] = desktop_tuple_coverage
desktop_tuple_coverage["bonus_noncanonical_tuple_coverage_key"] = "unexpected"
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$desktop_tuple_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$desktop_tuple_mutation_output" 2>&1
desktop_tuple_mutation_exit=$?
set -e

if [[ "$desktop_tuple_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject unexpected desktopTupleCoverage keys."
  cat "$desktop_tuple_mutation_output"
  rm -f "$desktop_tuple_mutation_release_channel" "$desktop_tuple_mutation_output"
  exit 27
fi

if ! rg -F "Release channel desktopTupleCoverage has unexpected keys:" "$desktop_tuple_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit unexpected desktopTupleCoverage key marker."
  cat "$desktop_tuple_mutation_output"
  rm -f "$desktop_tuple_mutation_release_channel" "$desktop_tuple_mutation_output"
  exit 28
fi

rm -f "$desktop_tuple_mutation_release_channel" "$desktop_tuple_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for unexpected desktop install artifact keys..."
desktop_artifact_key_mutation_release_channel="$(mktemp)"
desktop_artifact_key_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$desktop_artifact_key_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
artifacts = payload.get("artifacts")
if not isinstance(artifacts, list):
    artifacts = []
    payload["artifacts"] = artifacts

desktop_artifact = None
for artifact in artifacts:
    if not isinstance(artifact, dict):
        continue
    platform = str(artifact.get("platform") or "").strip().lower()
    kind = str(artifact.get("kind") or "").strip().lower()
    if platform not in {"windows", "macos", "linux"}:
        continue
    if platform == "macos":
        if kind not in {"installer", "dmg", "pkg"}:
            continue
    elif kind != "installer":
        continue
    desktop_artifact = artifact
    break

if desktop_artifact is None:
    desktop_artifact = {
        "artifactId": "mutation-desktop-artifact",
        "platform": "linux",
        "kind": "installer",
        "head": "avalonia",
        "rid": "linux-x64",
        "fileName": "mutation-desktop-artifact.deb",
        "channelId": str(payload.get("channelId") or payload.get("channel") or "").strip(),
        "version": str(payload.get("version") or payload.get("releaseVersion") or "").strip(),
        "generated_at": str(payload.get("generated_at") or payload.get("generatedAt") or "").strip(),
    }
    artifacts.append(desktop_artifact)

desktop_artifact["bonus_noncanonical_install_artifact_key"] = "unexpected"
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$desktop_artifact_key_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$desktop_artifact_key_mutation_output" 2>&1
desktop_artifact_key_mutation_exit=$?
set -e

if [[ "$desktop_artifact_key_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject unexpected desktop install artifact keys."
  cat "$desktop_artifact_key_mutation_output"
  rm -f "$desktop_artifact_key_mutation_release_channel" "$desktop_artifact_key_mutation_output"
  exit 29
fi

if ! rg -F "Release channel desktop install artifact(s) have unexpected keys:" "$desktop_artifact_key_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit unexpected desktop install artifact key marker."
  cat "$desktop_artifact_key_mutation_output"
  rm -f "$desktop_artifact_key_mutation_release_channel" "$desktop_artifact_key_mutation_output"
  exit 30
fi

rm -f "$desktop_artifact_key_mutation_release_channel" "$desktop_artifact_key_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for promotedInstallerTuples artifact metadata drift..."
promoted_tuple_row_mutation_release_channel="$(mktemp)"
promoted_tuple_row_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$promoted_tuple_row_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("promotedInstallerTuples")
if not isinstance(rows, list) or not rows:
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.promotedInstallerTuples rows in release channel fixture.")
first_row = rows[0]
if not isinstance(first_row, dict):
    raise SystemExit("verify gate failed: expected promotedInstallerTuples rows to be object values.")
first_row["artifactId"] = "tampered-promoted-installer-artifact-id"
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$promoted_tuple_row_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$promoted_tuple_row_mutation_output" 2>&1
promoted_tuple_row_mutation_exit=$?
set -e

if [[ "$promoted_tuple_row_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject promotedInstallerTuples artifact metadata drift."
  cat "$promoted_tuple_row_mutation_output"
  rm -f "$promoted_tuple_row_mutation_release_channel" "$promoted_tuple_row_mutation_output"
  exit 31
fi

if ! rg -F "Release channel desktopTupleCoverage.promotedInstallerTuples object rows do not match promoted installer artifact metadata." "$promoted_tuple_row_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit promotedInstallerTuples metadata drift marker."
  cat "$promoted_tuple_row_mutation_output"
  rm -f "$promoted_tuple_row_mutation_release_channel" "$promoted_tuple_row_mutation_output"
  exit 32
fi

rm -f "$promoted_tuple_row_mutation_release_channel" "$promoted_tuple_row_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for promotedPlatformHeadRidTuples inventory drift..."
promoted_platform_head_rid_tuple_mutation_release_channel="$(mktemp)"
promoted_platform_head_rid_tuple_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$promoted_platform_head_rid_tuple_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("promotedPlatformHeadRidTuples")
if not isinstance(rows, list) or not rows:
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.promotedPlatformHeadRidTuples rows in release channel fixture.")
rows[0] = "tampered-head:tampered-rid:windows"
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$promoted_platform_head_rid_tuple_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$promoted_platform_head_rid_tuple_mutation_output" 2>&1
promoted_platform_head_rid_tuple_mutation_exit=$?
set -e

if [[ "$promoted_platform_head_rid_tuple_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject promotedPlatformHeadRidTuples inventory drift."
  cat "$promoted_platform_head_rid_tuple_mutation_output"
  rm -f "$promoted_platform_head_rid_tuple_mutation_release_channel" "$promoted_platform_head_rid_tuple_mutation_output"
  exit 33
fi

if ! rg -F "Release channel desktopTupleCoverage promotedPlatformHeadRidTuples inventory does not match promoted installer tuples." "$promoted_platform_head_rid_tuple_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit promotedPlatformHeadRidTuples inventory drift marker."
  cat "$promoted_platform_head_rid_tuple_mutation_output"
  rm -f "$promoted_platform_head_rid_tuple_mutation_release_channel" "$promoted_platform_head_rid_tuple_mutation_output"
  exit 34
fi

rm -f "$promoted_platform_head_rid_tuple_mutation_release_channel" "$promoted_platform_head_rid_tuple_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missingRequiredPlatformHeadRidTuples inventory drift..."
missing_required_platform_head_rid_tuple_mutation_release_channel="$(mktemp)"
missing_required_platform_head_rid_tuple_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$missing_required_platform_head_rid_tuple_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("missingRequiredPlatformHeadRidTuples")
if not isinstance(rows, list):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.missingRequiredPlatformHeadRidTuples list in release channel fixture.")
rows.append("tampered-head:tampered-rid:windows")
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$missing_required_platform_head_rid_tuple_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$missing_required_platform_head_rid_tuple_mutation_output" 2>&1
missing_required_platform_head_rid_tuple_mutation_exit=$?
set -e

if [[ "$missing_required_platform_head_rid_tuple_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missingRequiredPlatformHeadRidTuples inventory drift."
  cat "$missing_required_platform_head_rid_tuple_mutation_output"
  rm -f "$missing_required_platform_head_rid_tuple_mutation_release_channel" "$missing_required_platform_head_rid_tuple_mutation_output"
  exit 35
fi

if ! rg -F "Release channel desktopTupleCoverage missingRequiredPlatformHeadRidTuples inventory does not match promoted installer tuples." "$missing_required_platform_head_rid_tuple_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missingRequiredPlatformHeadRidTuples inventory drift marker."
  cat "$missing_required_platform_head_rid_tuple_mutation_output"
  rm -f "$missing_required_platform_head_rid_tuple_mutation_release_channel" "$missing_required_platform_head_rid_tuple_mutation_output"
  exit 36
fi

rm -f "$missing_required_platform_head_rid_tuple_mutation_release_channel" "$missing_required_platform_head_rid_tuple_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missingRequiredPlatformHeadPairs inventory drift..."
missing_required_platform_head_pairs_mutation_release_channel="$(mktemp)"
missing_required_platform_head_pairs_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$missing_required_platform_head_pairs_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("missingRequiredPlatformHeadPairs")
if not isinstance(rows, list):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.missingRequiredPlatformHeadPairs list in release channel fixture.")
rows.append("tampered-head:tampered-platform")
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$missing_required_platform_head_pairs_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$missing_required_platform_head_pairs_mutation_output" 2>&1
missing_required_platform_head_pairs_mutation_exit=$?
set -e

if [[ "$missing_required_platform_head_pairs_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missingRequiredPlatformHeadPairs inventory drift."
  cat "$missing_required_platform_head_pairs_mutation_output"
  rm -f "$missing_required_platform_head_pairs_mutation_release_channel" "$missing_required_platform_head_pairs_mutation_output"
  exit 37
fi

if ! rg -F "Release channel desktopTupleCoverage missingRequiredPlatformHeadPairs inventory does not match promoted installer tuples." "$missing_required_platform_head_pairs_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missingRequiredPlatformHeadPairs inventory drift marker."
  cat "$missing_required_platform_head_pairs_mutation_output"
  rm -f "$missing_required_platform_head_pairs_mutation_release_channel" "$missing_required_platform_head_pairs_mutation_output"
  exit 38
fi

rm -f "$missing_required_platform_head_pairs_mutation_release_channel" "$missing_required_platform_head_pairs_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missingRequiredPlatforms inventory drift..."
missing_required_platforms_mutation_release_channel="$(mktemp)"
missing_required_platforms_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$missing_required_platforms_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("missingRequiredPlatforms")
if not isinstance(rows, list):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.missingRequiredPlatforms list in release channel fixture.")
rows.append("tampered-platform")
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$missing_required_platforms_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$missing_required_platforms_mutation_output" 2>&1
missing_required_platforms_mutation_exit=$?
set -e

if [[ "$missing_required_platforms_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missingRequiredPlatforms inventory drift."
  cat "$missing_required_platforms_mutation_output"
  rm -f "$missing_required_platforms_mutation_release_channel" "$missing_required_platforms_mutation_output"
  exit 39
fi

if ! rg -F "Release channel desktopTupleCoverage missingRequiredPlatforms inventory does not match promoted installer tuples." "$missing_required_platforms_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missingRequiredPlatforms inventory drift marker."
  cat "$missing_required_platforms_mutation_output"
  rm -f "$missing_required_platforms_mutation_release_channel" "$missing_required_platforms_mutation_output"
  exit 40
fi

rm -f "$missing_required_platforms_mutation_release_channel" "$missing_required_platforms_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missingRequiredHeads inventory drift..."
missing_required_heads_mutation_release_channel="$(mktemp)"
missing_required_heads_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$missing_required_heads_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("missingRequiredHeads")
if not isinstance(rows, list):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.missingRequiredHeads list in release channel fixture.")
rows.append("tampered-head")
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$missing_required_heads_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$missing_required_heads_mutation_output" 2>&1
missing_required_heads_mutation_exit=$?
set -e

if [[ "$missing_required_heads_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missingRequiredHeads inventory drift."
  cat "$missing_required_heads_mutation_output"
  rm -f "$missing_required_heads_mutation_release_channel" "$missing_required_heads_mutation_output"
  exit 41
fi

if ! rg -F "Release channel desktopTupleCoverage missingRequiredHeads inventory does not match promoted installer tuples." "$missing_required_heads_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missingRequiredHeads inventory drift marker."
  cat "$missing_required_heads_mutation_output"
  rm -f "$missing_required_heads_mutation_release_channel" "$missing_required_heads_mutation_output"
  exit 42
fi

rm -f "$missing_required_heads_mutation_release_channel" "$missing_required_heads_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for requiredDesktopPlatformHeadRidTuples missing required platform/head pair coverage..."
required_platform_head_rid_tuples_pair_coverage_mutation_release_channel="$(mktemp)"
required_platform_head_rid_tuples_pair_coverage_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$required_platform_head_rid_tuples_pair_coverage_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("requiredDesktopPlatformHeadRidTuples")
if not isinstance(rows, list) or not rows:
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.requiredDesktopPlatformHeadRidTuples list in release channel fixture.")
desktop_tuple_coverage["requiredDesktopPlatformHeadRidTuples"] = rows[1:]
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$required_platform_head_rid_tuples_pair_coverage_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$required_platform_head_rid_tuples_pair_coverage_mutation_output" 2>&1
required_platform_head_rid_tuples_pair_coverage_mutation_exit=$?
set -e

if [[ "$required_platform_head_rid_tuples_pair_coverage_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject requiredDesktopPlatformHeadRidTuples missing required desktop platform/head pair coverage."
  cat "$required_platform_head_rid_tuples_pair_coverage_mutation_output"
  rm -f "$required_platform_head_rid_tuples_pair_coverage_mutation_release_channel" "$required_platform_head_rid_tuples_pair_coverage_mutation_output"
  exit 43
fi

if ! rg -F "Release channel desktopTupleCoverage requiredDesktopPlatformHeadRidTuples is missing required desktop platform/head pair coverage:" "$required_platform_head_rid_tuples_pair_coverage_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit requiredDesktopPlatformHeadRidTuples missing required desktop platform/head pair coverage marker."
  cat "$required_platform_head_rid_tuples_pair_coverage_mutation_output"
  rm -f "$required_platform_head_rid_tuples_pair_coverage_mutation_release_channel" "$required_platform_head_rid_tuples_pair_coverage_mutation_output"
  exit 44
fi

rm -f "$required_platform_head_rid_tuples_pair_coverage_mutation_release_channel" "$required_platform_head_rid_tuples_pair_coverage_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missing requiredDesktopPlatforms coverage..."
# desktop executable gate should reject requiredDesktopPlatforms missing required policy platform coverage
# desktop executable gate mutation did not emit requiredDesktopPlatforms missing required policy platform coverage marker
required_desktop_platforms_mutation_release_channel="$(mktemp)"
required_desktop_platforms_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$required_desktop_platforms_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("requiredDesktopPlatforms")
if not isinstance(rows, list) or not rows:
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.requiredDesktopPlatforms list in release channel fixture.")
desktop_tuple_coverage["requiredDesktopPlatforms"] = rows[1:]
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$required_desktop_platforms_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$required_desktop_platforms_mutation_output" 2>&1
required_desktop_platforms_mutation_exit=$?
set -e

if [[ "$required_desktop_platforms_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missing requiredDesktopPlatforms coverage."
  cat "$required_desktop_platforms_mutation_output"
  rm -f "$required_desktop_platforms_mutation_release_channel" "$required_desktop_platforms_mutation_output"
  exit 45
fi

if ! rg -F "Release channel desktopTupleCoverage is missing requiredDesktopPlatforms for desktop install media." "$required_desktop_platforms_mutation_output" >/dev/null \
  && ! rg -F "Release channel desktopTupleCoverage requiredDesktopPlatforms is missing required policy platform(s):" "$required_desktop_platforms_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missing requiredDesktopPlatforms coverage marker."
  cat "$required_desktop_platforms_mutation_output"
  rm -f "$required_desktop_platforms_mutation_release_channel" "$required_desktop_platforms_mutation_output"
  exit 46
fi

rm -f "$required_desktop_platforms_mutation_release_channel" "$required_desktop_platforms_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missing requiredDesktopHeads coverage..."
# desktop executable gate should reject requiredDesktopHeads missing required policy head coverage
# desktop executable gate mutation did not emit requiredDesktopHeads missing required policy head coverage marker
required_desktop_heads_policy_mutation_release_channel="$(mktemp)"
required_desktop_heads_policy_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$required_desktop_heads_policy_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("requiredDesktopHeads")
if not isinstance(rows, list) or not rows:
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.requiredDesktopHeads list in release channel fixture.")
desktop_tuple_coverage["requiredDesktopHeads"] = rows[1:]
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$required_desktop_heads_policy_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$required_desktop_heads_policy_mutation_output" 2>&1
required_desktop_heads_policy_mutation_exit=$?
set -e

if [[ "$required_desktop_heads_policy_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missing requiredDesktopHeads coverage."
  cat "$required_desktop_heads_policy_mutation_output"
  rm -f "$required_desktop_heads_policy_mutation_release_channel" "$required_desktop_heads_policy_mutation_output"
  exit 47
fi

if ! rg -F "Release channel desktopTupleCoverage is missing requiredDesktopHeads for desktop install media." "$required_desktop_heads_policy_mutation_output" >/dev/null \
  && ! rg -F "Release channel desktopTupleCoverage requiredDesktopHeads is missing required policy head(s):" "$required_desktop_heads_policy_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missing requiredDesktopHeads coverage marker."
  cat "$required_desktop_heads_policy_mutation_output"
  rm -f "$required_desktop_heads_policy_mutation_release_channel" "$required_desktop_heads_policy_mutation_output"
  exit 48
fi

rm -f "$required_desktop_heads_policy_mutation_release_channel" "$required_desktop_heads_policy_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for requiredDesktopHeads missing canonical required head coverage..."
required_desktop_heads_canonical_mutation_release_channel="$(mktemp)"
required_desktop_heads_canonical_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$required_desktop_heads_canonical_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
rows = desktop_tuple_coverage.get("requiredDesktopHeads")
if not isinstance(rows, list) or not rows:
    raise SystemExit("verify gate failed: expected desktopTupleCoverage.requiredDesktopHeads list in release channel fixture.")
desktop_tuple_coverage["requiredDesktopHeads"] = [row for row in rows if str(row).strip().lower() != "avalonia"]
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$required_desktop_heads_canonical_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$required_desktop_heads_canonical_mutation_output" 2>&1
required_desktop_heads_canonical_mutation_exit=$?
set -e

if [[ "$required_desktop_heads_canonical_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject requiredDesktopHeads missing canonical required head coverage."
  cat "$required_desktop_heads_canonical_mutation_output"
  rm -f "$required_desktop_heads_canonical_mutation_release_channel" "$required_desktop_heads_canonical_mutation_output"
  exit 49
fi

if ! rg -F "Release channel desktopTupleCoverage requiredDesktopHeads is missing canonical required head(s):" "$required_desktop_heads_canonical_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit requiredDesktopHeads missing canonical required head coverage marker."
  cat "$required_desktop_heads_canonical_mutation_output"
  rm -f "$required_desktop_heads_canonical_mutation_release_channel" "$required_desktop_heads_canonical_mutation_output"
  exit 50
fi

rm -f "$required_desktop_heads_canonical_mutation_release_channel" "$required_desktop_heads_canonical_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missing desktopTupleCoverage metadata..."
missing_desktop_tuple_coverage_mutation_release_channel="$(mktemp)"
missing_desktop_tuple_coverage_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$missing_desktop_tuple_coverage_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
payload.pop("desktopTupleCoverage", None)
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$missing_desktop_tuple_coverage_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$missing_desktop_tuple_coverage_mutation_output" 2>&1
missing_desktop_tuple_coverage_mutation_exit=$?
set -e

if [[ "$missing_desktop_tuple_coverage_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missing desktopTupleCoverage metadata."
  cat "$missing_desktop_tuple_coverage_mutation_output"
  rm -f "$missing_desktop_tuple_coverage_mutation_release_channel" "$missing_desktop_tuple_coverage_mutation_output"
  exit 51
fi

if ! rg -F "Release channel is missing desktopTupleCoverage metadata for promoted desktop install artifacts." "$missing_desktop_tuple_coverage_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missing desktopTupleCoverage metadata marker."
  cat "$missing_desktop_tuple_coverage_mutation_output"
  rm -f "$missing_desktop_tuple_coverage_mutation_release_channel" "$missing_desktop_tuple_coverage_mutation_output"
  exit 52
fi

rm -f "$missing_desktop_tuple_coverage_mutation_release_channel" "$missing_desktop_tuple_coverage_mutation_output"

echo "[verify] checking W1 desktop executable gate fail-close mutation for missing promotedPlatformHeads mapping..."
missing_promoted_platform_heads_mutation_release_channel="$(mktemp)"
missing_promoted_platform_heads_mutation_output="$(mktemp)"
python3 - "$release_channel_path_default" "$missing_promoted_platform_heads_mutation_release_channel" <<'PY'
from __future__ import annotations

import json
import sys
from pathlib import Path

source_path = Path(sys.argv[1])
output_path = Path(sys.argv[2])

payload = json.loads(source_path.read_text(encoding="utf-8-sig"))
desktop_tuple_coverage = payload.get("desktopTupleCoverage")
if not isinstance(desktop_tuple_coverage, dict):
    raise SystemExit("verify gate failed: expected desktopTupleCoverage object in release channel fixture.")
desktop_tuple_coverage.pop("promotedPlatformHeads", None)
output_path.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
PY

set +e
CHUMMER_DESKTOP_EXECUTABLE_SKIP_DEPENDENCY_MATERIALIZE=1 \
CHUMMER_DESKTOP_EXECUTABLE_RELEASE_CHANNEL_PATH="$missing_promoted_platform_heads_mutation_release_channel" \
bash scripts/ai/milestones/materialize-desktop-executable-exit-gate.sh >"$missing_promoted_platform_heads_mutation_output" 2>&1
missing_promoted_platform_heads_mutation_exit=$?
set -e

if [[ "$missing_promoted_platform_heads_mutation_exit" -eq 0 ]]; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate should reject missing promotedPlatformHeads mapping."
  cat "$missing_promoted_platform_heads_mutation_output"
  rm -f "$missing_promoted_platform_heads_mutation_release_channel" "$missing_promoted_platform_heads_mutation_output"
  exit 53
fi

if ! rg -F "Release channel desktopTupleCoverage is missing promotedPlatformHeads mapping for desktop install media." "$missing_promoted_platform_heads_mutation_output" >/dev/null; then
  echo "[verify] FAIL: verify gate failed: desktop executable gate mutation did not emit missing promotedPlatformHeads mapping marker."
  cat "$missing_promoted_platform_heads_mutation_output"
  rm -f "$missing_promoted_platform_heads_mutation_release_channel" "$missing_promoted_platform_heads_mutation_output"
  exit 54
fi

rm -f "$missing_promoted_platform_heads_mutation_release_channel" "$missing_promoted_platform_heads_mutation_output"

restore_desktop_executable_exit_gate_receipt
trap - EXIT

echo "[verify] checking adversarial Linux user-journey tester audit..."
bash scripts/ai/milestones/user-journey-tester-audit.sh

echo "[verify] checking next-90 M101 independent Avalonia release-train guard..."
bash scripts/ai/milestones/next90-m101-ui-release-train-check.sh

echo "[verify] checking next-90 M103 Chummer5a veteran certification guard..."
bash scripts/ai/milestones/next90-m103-ui-veteran-certification-check.sh

echo "[verify] checking next-90 M104 desktop explain receipt guard..."
bash scripts/ai/milestones/next90-m104-ui-explain-receipts-check.sh

echo "[verify] checking next-90 M105 restore-continuity and conflict-safe desktop UX guard..."
bash scripts/ai/milestones/next90-m105-ui-restore-continuity-check.sh

echo "[verify] checking next-90 M109 build explain artifact companion closure guard..."
bash scripts/ai/milestones/next90-m109-ui-build-explain-artifacts-check.sh

echo "[verify] checking next-90 M115 portable dossier desktop actions guard..."
bash scripts/ai/milestones/next90-m115-ui-portable-dossier-check.sh

echo "[verify] checking next-90 M116 creator publication and moderation desktop actions guard..."
bash scripts/ai/milestones/next90-m116-ui-creator-publication-check.sh

echo "[verify] checking next-90 M117 desktop artifact shelf entrypoint guard..."
bash scripts/ai/milestones/next90-m117-ui-artifact-shelf-check.sh

echo "[verify] checking next-90 M118 organizer desktop operations guard..."
bash scripts/ai/milestones/next90-m118-ui-organizer-ops-check.sh

echo "[verify] checking next-90 M119 first playable session desktop flow guard..."
bash scripts/ai/milestones/next90-m119-ui-first-session-flow-check.sh

echo "[verify] checking next-90 M121 desktop GM Runboard route guard..."
bash scripts/ai/milestones/next90-m121-ui-gm-runboard-route-check.sh

echo "[verify] checking next-90 M122 desktop campaign closeout guard..."
bash scripts/ai/milestones/next90-m122-ui-desktop-campaign-closeout-check.sh

echo "[verify] checking next-90 M112 campaign memory and return-loop desktop guard..."
bash scripts/ai/milestones/next90-m112-ui-campaign-memory-check.sh

echo "[verify] checking next-90 M113 GM prep and roster movement desktop surface guard..."
bash scripts/ai/milestones/next90-m113-ui-gm-prep-roster-surface-check.sh

echo "[verify] checking CharacterRosterStructureParityGuardTests..."
if ! rg -n "CharacterRosterStructureParityGuardTests|Chummer6_roster" Chummer.Tests/Compliance/CharacterRosterStructureParityGuardTests.cs Chummer.Tests/Presentation/CharacterRosterStructureParityGuardTests.cs >/dev/null; then
  echo "[verify] FAIL: CharacterRosterStructureParityGuardTests must exist and contain roster structure tests."
  exit 170
fi

echo "[verify] checking next-90 M114 rule-environment studio desktop surface guard..."
bash scripts/ai/milestones/next90-m114-ui-rule-studio-check.sh

echo "[verify] checking next-90 M145 desktop explain drawer and bounded follow-up guard..."
bash scripts/ai/milestones/next90-m145-ui-desktop-explain-drawer-and-follow-up-check.sh

echo "[verify] checking next-90 M135 desktop surface coverage closure guard..."
bash scripts/ai/milestones/next90-m135-ui-desktop-surface-coverage-check.sh

echo "[verify] checking B15 localization release gate..."
bash scripts/ai/milestones/b15-localization-release-gate.sh

echo "[verify] checking B7 browser deployment signoff guard..."
CHUMMER_B7_RUNTIME_REQUIRED=1 CHUMMER_B7_ALLOW_RUNTIME_SKIP=0 \
bash scripts/ai/milestones/b7-browser-isolation-check.sh

echo "[verify] checking B12 generated-asset dispatch/review guard..."
bash scripts/ai/milestones/b12-generated-asset-dispatch-check.sh

echo "[verify] checking B9 campaign journal planner/calendar guard..."
bash scripts/ai/milestones/b9-campaign-journal-check.sh

echo "[verify] materializing full Chummer5A human-parity closeout artifacts..."
python3 scripts/materialize_chummer5a_full_ui_parity_artifacts.py

echo "[verify] checking Chummer5A human-parity acceptance matrix..."
python3 scripts/verify_chummer5a_human_parity_matrix.py

echo "[verify] checking Chummer5A no-noise shell gate..."
python3 scripts/verify_chummer5a_no_noise_shell.py

echo "[verify] checking Chummer5A Chummer6-only control justification..."
python3 scripts/verify_chummer5a_chummer6_only_control_reasons.py

echo "[verify] checking Chummer5A screenshot matrix..."
python3 scripts/verify_chummer5a_human_parity_screenshot_matrix.py

echo "[verify] checking Chummer5A side-by-side contact sheets..."
python3 scripts/verify_chummer5a_side_by_side_contact_sheets.py

echo "[verify] checking Chummer5A veteran task-time budgets..."
python3 scripts/verify_chummer5a_veteran_task_time_budgets.py

echo "[verify] checking Chummer5A legacy UI element mapping appendix..."
python3 scripts/verify_legacy_ui_element_mapping_appendix.py

echo "[verify] checking full Chummer5A UI parity verdict..."
python3 scripts/verify_chummer5a_ui_parity_verdict.py

if ! rg -n 'BuildLabHandoffPanel|RulesNavigatorPanel|CreatorPublicationPanel' \
  Chummer.Blazor/Components/Pages/Showcase.razor >/dev/null; then
  echo "[verify] FAIL: showcase surface must compose the Build Lab handoff, Rules Navigator, and creator publication panels."
  exit 17
fi

if ! rg -n 'data-build-lab-handoff-showcase|data-rules-navigator-showcase|data-creator-publication-showcase' \
  Chummer.Blazor/Components/Shared/BuildLabHandoffPanel.razor \
  Chummer.Blazor/Components/Shared/RulesNavigatorPanel.razor \
  Chummer.Blazor/Components/Shared/CreatorPublicationPanel.razor >/dev/null; then
  echo "[verify] FAIL: campaign spine showcase panels must keep stable rendered evidence hooks."
  exit 18
fi

if ! rg -n 'CampaignSpineShowcaseComponentTests|BuildLabHandoffPanel_renders_dossier_and_campaign_outputs|RulesNavigatorPanel_renders_grounded_answer_and_reuse_hints|CreatorPublicationPanel_renders_trusted_publication_posture|Home_renders_build_lab_rules_and_creator_showcase_panels|Showcase_renders_build_lab_rules_and_creator_showcase_panels' \
  Chummer.Tests/Presentation/CampaignSpineShowcaseComponentTests.cs >/dev/null; then
  echo "[verify] FAIL: campaign spine showcase component tests are missing."
  exit 19
fi

verify_report_status="passed"
echo "[verify] PASS mode=$verify_mode report=$verify_report_output"
