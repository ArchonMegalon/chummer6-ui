#!/usr/bin/env python3
"""Existing Hub audit, Core .219 validation and UI lock helpers for the continuation.

No network, publication, worker launch or compiler is used by this command.
The generated continuation uses the existing producer and package consumer.
"""
from __future__ import annotations

import ast
import copy
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import pprint
import re
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parents[2]
VERIFIER = "scripts/ai/verify_fresh_checkout_package_plane.py"
PRESEAL = "scripts/ai/verify_split_preseal_publication.py"
CONFIG = "config/ui663-hub-renewal.json"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def load_module(path):
    spec = importlib.util.spec_from_file_location(path.stem, path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def git(root, *args, data=None, env=None):
    return subprocess.check_output(
        ["git", "--no-replace-objects", *args], cwd=root, input=data, env=env
    ).decode().strip()


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def regular(v, path):
    return v.secure_regular_file_bytes(path, label=str(path))


def audit_hub(v, policy, *, hub_repo, receipt, test_results, hub_feed):
    """Consume original evidence; never repair or normalize producer bytes."""
    authority = v.EXPECTED_HUB_CANONICAL_FEED
    require(authority["receiptSha256"] == policy["receiptSha256"], "renewal pin differs")
    require(git(hub_repo, "rev-parse", "HEAD") == policy["hubCommit"], "Hub checkout differs")
    for relative, expected in (
        (authority["lockPath"], authority["lockSha256"]),
        (authority["producerPath"], authority["producerSha256"]),
        (policy["hubVerifierPath"], policy["hubVerifierSha256"]),
    ):
        raw = regular(v, hub_repo / relative)
        committed = subprocess.check_output(
            ["git", "--no-replace-objects", "show", f"{policy['hubCommit']}:{relative}"], cwd=hub_repo
        )
        require(raw == committed and digest(raw) == expected, f"Hub source differs: {relative}")
    lock = {"canonicalOwnerFeed": authority}
    captured, raw = v.validate_cold_hub_receipt(lock, receipt)
    report = json.loads(raw)
    require(report["generated_at_utc"] == policy["generatedAtUtc"], "Hub timestamp differs")
    require(all(report.get(k) is True for k in (
        "no_sibling_directories", "isolated_package_cache", "locked_mode_restore"
    )), "Hub isolation/restore claim differs")
    require(report["api_build"] == report["contract_pack_license_gate"] == "pass", "Hub build failed")
    require(report["release_control_python_tests"]["status"] == "pass", "Hub Python suite failed")
    expected_external = [{
        "id": p["packageId"], "version": p["version"],
        "sha256": p["sha256"], "size_bytes": p["sizeBytes"],
    } for p in authority["packages"]]
    require(report["external_packages"] == expected_external, "Hub external packages differ")
    suites = {
        "package-plane.trx": ("api_tests", 2219),
        "build-ghost-tough-tongue-package-plane.trx": ("build_ghost_tough_tongue_tests", 167),
        "postgres-package-plane.trx": ("postgres_tests", 107),
    }
    require(set(report["test_evidence"]) == set(suites), "Hub TRX members differ")
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    for name, (key, total) in suites.items():
        trx = regular(v, test_results / name)
        require(report["test_evidence"][name] == {
            "sha256": digest(trx), "size_bytes": len(trx)
        }, f"TRX bytes differ: {name}")
        document = ET.fromstring(trx)
        counters = document.find("t:ResultSummary/t:Counters", ns)
        results = document.findall("t:Results/t:UnitTestResult", ns)
        expected = dict(total=total, executed=total, passed=total, failed=0, error=0, timeout=0, aborted=0)
        require(report[key] == expected, f"receipt counters differ: {name}")
        require(counters is not None and all(int(counters.get(k, "-1")) == n for k, n in expected.items()),
                f"TRX counters differ: {name}")
        require(len(results) == total and all(r.get("outcome") == "Passed" for r in results),
                f"TRX outcomes differ: {name}")
        times = document.find("t:Times", ns)
        timestamps = list(times.attrib.values()) if times is not None else []
        timestamps += [r.get(k, "") for r in results for k in ("startTime", "endTime")]
        require(timestamps and all(t.startswith("2026-12-12T") for t in timestamps),
                f"TRX date differs: {name}")
    packages = v.cold_hub_contract_feed_inventory(lock, hub_feed)
    # Execute the pinned producer's genuine validation/import path, with no .NET.
    subprocess.run([
        sys.executable, "-B", str(hub_repo / authority["producerPath"]),
        "--repo-root", str(hub_repo), "--lock", str(hub_repo / authority["lockPath"]),
        "--feed", str(hub_feed), "--validate-only",
    ], check=True, stdout=subprocess.PIPE)
    require(v.cold_hub_contract_feed_inventory(lock, hub_feed) == packages, "Hub feed changed")
    require(v.validate_cold_hub_receipt(lock, receipt)[0] == captured, "Hub receipt changed")
    return {"status": "pass", "receipt": captured, "generatedAtUtc": report["generated_at_utc"],
            "hubCommit": policy["hubCommit"], "producerTestCount": 2493,
            "testEvidence": report["test_evidence"], "packages": packages,
            "producerRerunByThisCommand": False, "packageConsumerClaim": False}




def replace_assignments(path, values):
    source = path.read_text()
    lines = source.splitlines(keepends=True)
    replacements = []
    for node in ast.parse(source).body:
        if isinstance(node, ast.Assign) and len(node.targets) == 1 and isinstance(node.targets[0], ast.Name):
            name = node.targets[0].id
            if name in values:
                replacements.append((node.lineno - 1, node.end_lineno,
                                     f"{name} = {pprint.pformat(values[name], sort_dicts=False)}\n"))
    require(len(replacements) == len(values), "assignment set differs")
    for start, end, text in reversed(replacements):
        lines[start:end] = [text]
    path.write_text("".join(lines))


def refresh_oracle(root, v):
    """Create a real local oracle object; leave both sealed worktree locks intact."""
    value = v.load_json(root / v.SEALED_NEXT_AUTHORITY_ORACLE_PATH)
    value["canonicalOwnerFeed"] = copy.deepcopy(v.EXPECTED_HUB_CANONICAL_FEED)
    core = copy.deepcopy(v.EXPECTED_CORE_RUNTIME_FEED_METADATA)
    core["packages"] = [{
        "commit": core["runtimeSourceCommit"], "fileName": row[1], "packageId": package_id,
        "project": row[0], "repository": core["repository"], "sha256": row[2],
        "sizeBytes": row[3], "version": core["packageVersion"],
    } for package_id, row in v.EXPECTED_CORE_RUNTIME_PACKAGES.items()]
    value["coreRuntimeFeed"] = core
    value["owners"] = [{"directory": name, "repository": row[0], "commit": row[1]}
                       for name, row in v.EXPECTED_OWNERS.items()]
    value["consumer"]["sourceFiles"] = {
        name: v.source_digest(root / name)
        for name in sorted(v.EXPECTED_CONSUMER_SOURCE_FILES - {v.UI_OWNER_PRODUCER_LOCK_PATH})
    }
    v.validate_lock(value, allow_unsealed_ui_owner=True)
    raw = v.encoded_json(value)
    blob = git(root, "hash-object", "-w", "--stdin", data=raw)
    with tempfile.TemporaryDirectory(prefix="ui663-oracle-") as temporary:
        env = dict(os.environ, GIT_INDEX_FILE=str(Path(temporary) / "index"))
        git(root, "read-tree", "HEAD", env=env)
        # Source defaults may have changed for Core .219. Capture those exact bytes.
        for name in sorted(value["consumer"]["sourceFiles"]):
            source_blob = git(root, "hash-object", "-w", "--", name)
            mode = git(root, "ls-tree", "HEAD", "--", name).split()[0]
            git(root, "update-index", "--add", "--cacheinfo", f"{mode},{source_blob},{name}", env=env)
        git(root, "update-index", "--add", "--cacheinfo", f"100644,{blob},config/package-plane.lock.json", env=env)
        git(root, "update-index", "--force-remove", v.UI_OWNER_PRODUCER_LOCK_PATH, env=env)
        tree = git(root, "write-tree", env=env)
        commit = git(root, "commit-tree", tree, "-p", "HEAD", data=b"UI 663 reviewed next authority oracle\n")
    git(root, "update-ref", f"refs/heads/controller/ui663-oracle-{digest(raw)[:12]}", commit)
    oracle = {"canonicalLock": {
        "blob": blob, "commit": commit, "path": "config/package-plane.lock.json",
        "fixturePath": v.SEALED_NEXT_AUTHORITY_ORACLE_PATH, "rawSha256": digest(raw),
        "rawSizeBytes": len(raw), "semanticCanonicalSha256": digest(raw),
        "semanticCanonicalSizeBytes": len(raw), "tree": tree,
    }, "producerLock": {"absentAtCommit": True, "path": v.UI_OWNER_PRODUCER_LOCK_PATH}}
    (root / v.SEALED_NEXT_AUTHORITY_ORACLE_PATH).write_bytes(raw)
    replace_assignments(root / VERIFIER, {"SEALED_NEXT_AUTHORITY_ORACLE": oracle})
    replace_assignments(root / PRESEAL, {"NEXT_AUTHORITY_ORACLE": oracle})
    return oracle


def refresh_pin_tests(root, previous, current):
    """Update current release and transition assertions. Keep historical fixtures intact."""
    updates = {}
    if previous.CORE_RUNTIME_RECIPE_COMMIT != current.CORE_RUNTIME_RECIPE_COMMIT:
        # The unsigned build pins Core independently of the generated locks.
        # Verify all three copies before writing any of them.
        for relative in (
            ".github/workflows/unsigned-macos-native-build.yml",
            "scripts/build-unsigned-macos-native.sh",
            "tests/test_unsigned_macos_native_build.py",
        ):
            target = root / relative
            existing = target.read_bytes()
            old = previous.CORE_RUNTIME_RECIPE_COMMIT.encode("ascii")
            new = current.CORE_RUNTIME_RECIPE_COMMIT.encode("ascii")
            require(existing.count(old) == 1 and new not in existing,
                    f"unexpected Core recipe in {relative}")
            updates[target] = existing.replace(old, new)
    replacements = {}
    for name in ("CORE_RUNTIME_SOURCE_COMMIT", "CORE_RUNTIME_RECIPE_COMMIT",
                 "CORE_RUNTIME_PACKAGE_VERSION", "CORE_RUNTIME_PUBLIC_BUNDLE_SHA256",
                 "CORE_RUNTIME_PUBLIC_BUNDLE_SIZE_BYTES"):
        replacements[str(getattr(previous, name))] = str(getattr(current, name))
    for key in ("inventorySha256", "lockSha256", "receiptSha256"):
        replacements[previous.EXPECTED_CORE_RUNTIME_FEED_METADATA[key]] = current.EXPECTED_CORE_RUNTIME_FEED_METADATA[key]
    for key, value in previous.SEALED_NEXT_AUTHORITY_ORACLE["canonicalLock"].items():
        replacements[str(value)] = str(current.SEALED_NEXT_AUTHORITY_ORACLE["canonicalLock"][key])
    path = root / "tests/test_fresh_package_plane_controls.py"
    source = path.read_text()
    lines = source.splitlines(keepends=True)
    names = {"test_current_core_public_release_pins_bind_content_and_consumer_defaults",
             "test_public_core_bundle_uses_exact_anonymous_recipe_and_digest",
             "test_canonical_and_ui_package_planes_are_exact_atomic_and_disjoint",
             "test_sealed_next_transition_derives_exact_unsealed_upstream_without_mutation"}
    for node in reversed(ast.parse(source).body):
        if isinstance(node, ast.FunctionDef) and node.name in names:
            text = "".join(lines[node.lineno - 1:node.end_lineno])
            # One substitution pass prevents a new value being replaced again.
            pattern = "|".join(re.escape(key) for key in sorted(replacements, key=len, reverse=True))
            text = re.sub(pattern, lambda match: replacements[match[0]], text)
            lines[node.lineno - 1:node.end_lineno] = [text]
            names.remove(node.name)
    require(not names, "active pin tests missing")
    path.write_text("".join(lines))
    for target, content in updates.items():
        target.write_bytes(content)


def validate_core(v, policy, args):
    selected = policy["core219"]
    validator_bytes = regular(v, args.public_validator)
    require(digest(validator_bytes) == selected["publicValidatorSha256"], "public validator differs")
    # Run an immutable private copy of the exact reviewed validator.
    with tempfile.TemporaryDirectory(prefix="ui663-core-intake-") as temporary:
        validator_path = Path(temporary) / "public-runtime-package-handoff.py"
        validator_path.write_bytes(validator_bytes)
        public = load_module(validator_path)
        public.verify_public_release(
            release_metadata_path=args.release_metadata, tag_metadata_path=args.tag_metadata,
            receipt_path=args.public_receipt, downloaded_bundle_path=args.core_bundle,
            downloaded_receipt_path=args.public_receipt,
        )
        public_receipt = v.load_json(args.public_receipt)
        merge = public_receipt["commit"]
        require(v.COMMIT_RE.fullmatch(merge), "Core producer is not an exact commit")
        require(git(args.core_repo, "rev-parse", f"{merge}^{{tree}}") == selected["recipeTree"],
                "Core producer tree differs from selected .219")
        require(merge == selected["mergeCommit"],
                "Core producer differs from the observed merged PR #205 commit")
        for ancestor in (selected["recipe"], selected["source"]):
            subprocess.run(["git", "--no-replace-objects", "merge-base", "--is-ancestor", ancestor,
                            merge], cwd=args.core_repo, check=True)
        require(git(args.core_repo, "rev-parse", selected["source"] + "^{tree}") == selected["sourceTree"],
                "Original Core source tree differs")
        subprocess.run(["git", "--no-replace-objects", "merge-base", "--is-ancestor", merge,
                        "refs/remotes/origin/main"], cwd=args.core_repo, check=True)
        previous = v.load_json(ROOT / v.SEALED_NEXT_AUTHORITY_ORACLE_PATH)["currentOwnerContractFeed"]
        for key in ("lock", "producer"):
            content = subprocess.check_output([
                "git", "--no-replace-objects", "show", f"{merge}:{previous[key + 'Path']}"
            ], cwd=args.core_repo)
            require(digest(content) == previous[key + "Sha256"], "Core legacy contract recipe changed")
        raw = regular(v, args.core_bundle)
        # Reuse the reviewed producer's bounded, exact 11-file ZIP reader.
        snapshot = public._snapshot_actions_archive(raw)
        bundle = Path(temporary) / "bundle"
        bundle.mkdir()
        for name, content in snapshot.items():
            destination = bundle / name
            destination.parent.mkdir(parents=True, exist_ok=True)
            destination.write_bytes(content)
        # This validates all eight packages, the original v3 receipt, and exact
        # producer lock bytes against the selected commit, including Actions inputs.
        expected_lock = subprocess.check_output([
            "git", "--no-replace-objects", "show", f"{merge}:eng/runtime-package-plane.lock.json"
        ], cwd=args.core_repo)
        checked = Path(temporary) / "checked" / "eng"
        checked.mkdir(parents=True)
        (checked / "runtime-package-plane.lock.json").write_bytes(expected_lock)
        members, inventory = public._validate_bundle(checked.parent, bundle, merge)
        require(inventory["runtime_source_commit"] == selected["source"] and
                inventory["package_version"] == selected["version"], "Core .219 identity differs")
        require(digest(regular(v, args.core_bundle)) == digest(raw), "Core bundle changed during intake")
    return merge, raw, members, inventory


def authenticate_ui_base(root, v, policy, base):
    """Find the reviewed #663 transaction in authenticated publication history.

    Protected rebase merges preserve P/Q trees, not their commit identities.
    Authenticate both histories before matching the whole reviewed marker tree;
    ancestry of the original Q alone would reject GitHub's rewritten Q.
    """
    split = v.load_split_preseal_verifier()
    reviewed = split.validate_existing_unsealed_marker(root, policy["uiBase"])
    published = split.validate_existing_unsealed_marker(root, base)
    reviewed_tree = split.tree(root, reviewed)
    cursor = published
    while True:
        if split.tree(root, cursor) == reviewed_tree:
            return cursor
        recipe = split.parents(root, cursor)[0]
        prior = split.parents(root, recipe)[0]
        if not split.commit_path_exists(root, prior, split.MARKER_PATH):
            break
        try:
            cursor = split.validate_existing_sealed_marker(root, prior)
        except split.PresealError:
            cursor = split.unwrap_published_marker(root, prior)
    raise ValueError("UI base does not retain the authenticated reviewed #663 transaction")
