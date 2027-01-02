"""Reproduce the two sealed UI-owner packages in the intake tool's private directory.

This is the Linux controller's opt-in source path for the Windows feed.
The existing pack recipe checks commits, trees, projects, restore and outputs.
It must only be loaded after authenticating the built-in lock and recipe bytes.
"""
import copy
import hashlib
import json
from pathlib import Path
import re
import runpy
import subprocess
import sys
from xml.sax.saxutils import quoteattr


ROOT = Path(__file__).resolve().parents[2]
LOCK_DIGEST = "cd16421837effd2cdf7d1338afa33549f5d3755ccca28df7777d649a7b981af2"
REVIEWED_INPUTS = "42b4cddd9e822a62e3373f57c3281291a28da310ccbe34e0000f60c4eed060ed"
RECIPE = "scripts/ai/verify_fresh_checkout_package_plane.py"
PLANE = "config/package-plane.lock.json"
PRODUCER = "config/ui-owner-package-plane.lock.json"
MARKER = "config/ui-preseal-publication.json"


def verify(data, expected, label):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"{label} differs from the reviewed input")


def canonical(lock):
    return json.dumps(lock, sort_keys=True, separators=(",", ":")).encode()


def reviewed_inputs(lock, producer):
    # GitHub assigns the marker ID on rebase. These five derived values are
    # checked against the exact lock-only commit and its parent below.
    plane = copy.deepcopy(lock)
    owner = plane["uiOwnerFeed"]
    for key in ("inventorySha256", "receiptSha256", "producerLockSha256", "packageRecipeCommit"):
        del owner[key]
    del plane["consumer"]["sourceFiles"][PRODUCER]
    template = dict(producer)
    del template["packageRecipeCommit"]
    return canonical([plane, template])


def verify_seal(root, lock, expected):
    owner = lock["uiOwnerFeed"]
    marker = owner["packageRecipeCommit"]
    if not re.fullmatch(r"[a-f0-9]{40}", marker) or marker == "0" * 40:
        raise ValueError("lock has no recipe commit")
    data = (root / PRODUCER).read_bytes().replace(b"\r\n", b"\n")
    verify(data, owner["producerLockSha256"], "producer lock")
    producer = json.loads(data)
    verify(reviewed_inputs(lock, producer), expected, "lock inputs")
    if producer["packageRecipeCommit"] != marker or (
            lock["consumer"]["sourceFiles"][PRODUCER] != owner["producerLockSha256"]):
        raise ValueError("lock and producer disagree")

    def git(*args):
        return subprocess.run(
            ["git" if sys.platform == "win32" else "/usr/bin/git", "--no-replace-objects", *args],
            cwd=root, stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=True, timeout=45,
        ).stdout

    # The PR checkout may be a synthetic merge. Find the actual seal, never
    # infer its parent from the checkout or accept a proposed lock on disk.
    seal = git("rev-list", "--no-merges", "-1", "HEAD", "--", PLANE).decode().strip()
    if not re.fullmatch(r"[a-f0-9]{40}", seal) or (
            git("rev-list", "--parents", "-1", seal).decode().split() != [seal, marker]
            or git("diff-tree", "--no-commit-id", "--name-only", "-r", seal).decode().splitlines()
            != sorted([PLANE, PRODUCER])
            or canonical(json.loads(git("show", f"{seal}:{PLANE}"))) != canonical(lock)
            or git("show", f"{seal}:{PRODUCER}") != data):
        raise ValueError("lock does not match the reviewed two-file seal")
    # S must be based on the published marker-only Q, not on the recipe
    # itself or a merge that happens to contain the same files.
    parents = git("rev-list", "--parents", "-1", marker).decode().split()
    if len(parents) != 2 or (
            git("diff-tree", "--no-commit-id", "--name-only", "-r", marker).decode().splitlines()
            != [MARKER]):
        raise ValueError("seal parent is not a marker-only commit")
    record = json.loads(git("show", f"{marker}:{MARKER}"))
    if (record.get("contractName") != "chummer6-ui.split-preseal-publication/v2"
            or record.get("markerPath") != MARKER
            or record.get("recipeTree") != git("rev-parse", parents[1] + "^{tree}").decode().strip()
            or record.get("allowedSealChanges") != sorted([PLANE, PRODUCER])
            or any(record.get(field) is not False for field in
                   ("authority", "packageConsumerClaim", "publicationAuthorized", "releaseClaim"))):
        raise ValueError("marker does not bind the reviewed recipe")
    verify(git("show", f"{marker}:{RECIPE}"), owner["packageRecipeSha256"], "owner recipe")


def load_lock():
    lock = json.loads((ROOT / PLANE).read_bytes())
    if hashlib.sha256(canonical(lock)).hexdigest() != LOCK_DIGEST:
        verify_seal(ROOT, lock, REVIEWED_INPUTS)
        return lock
    owner = lock["uiOwnerFeed"]
    verify((ROOT / owner["producerLockPath"]).read_bytes(), owner["producerLockSha256"], "producer lock")
    return lock


def isolated_environment(sdk, directory):
    return {
        "PATH": f"{sdk}:/usr/bin:/bin", "HOME": str(directory), "LANG": "C.UTF-8", "TZ": "UTC",
        "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": "/dev/null", "GIT_TERMINAL_PROMPT": "0",
        "GIT_ALLOW_PROTOCOL": "https", "GIT_OPTIONAL_LOCKS": "0",
        "DOTNET_ROOT": str(sdk), "DOTNET_CLI_HOME": str(directory), "DOTNET_NOLOGO": "1",
        "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
        "DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE": "1", "MSBUILDDISABLENODEREUSE": "1",
        "DOTNET_PROCESSOR_COUNT": "2", "NUGET_PACKAGES": str(directory / "nuget"),
    }


def fetch(directory, url, commit, env, *, project=None):
    directory.mkdir()

    def git(*args):
        return subprocess.run(
            ["/usr/bin/git", "-c", "credential.helper=", "-c", "http.followRedirects=false", *args],
            cwd=directory, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
            check=True, timeout=180,
        ).stdout

    git("init", "--quiet", "--template=")
    git("remote", "add", "origin", url)
    git("fetch", "--quiet", "--no-tags", "--depth=1", "--filter=blob:none", "origin", commit)
    if git("rev-parse", "FETCH_HEAD").decode().strip() != commit:
        raise ValueError("unexpected source revision")
    if project is None:
        return git("show", f"{commit}:{RECIPE}")
    git("sparse-checkout", "set", "--cone", str(Path(project).parent))
    git("checkout", "--quiet", "--detach", commit)


def prepare_feed(lock, stage, feed):
    feed.mkdir()
    for key in ("coreRuntimeFeed", "canonicalOwnerFeed"):
        for row in lock[key]["packages"]:
            name = row["fileName"]
            data = (stage / name).read_bytes()
            verify(data, row["sha256"], name)
            (feed / name).write_bytes(data)


def build(stage, sdk):
    directory = Path.cwd()
    if not sys.platform.startswith("linux") or not sdk.is_absolute() or any(directory.iterdir()):
        raise ValueError("use the Linux intake tool with an empty private working directory")
    lock = load_lock()
    owner = lock["uiOwnerFeed"]
    env = isolated_environment(sdk, directory)
    version = subprocess.run([str(sdk / "dotnet"), "--version"], env=env, check=True,
                             stdout=subprocess.PIPE, text=True, timeout=30)
    if version.stdout.strip() != owner["sdkVersion"]:
        raise ValueError("expected the pinned UI-owner SDK")
    feed = directory / "feed"
    prepare_feed(lock, stage, feed)
    config = directory / "NuGet.config"
    config.write_text(
        f'<configuration><packageSources><clear/><add key="pinned" value={quoteattr(str(feed))}/>'
        '</packageSources><packageSourceMapping><packageSource key="pinned">'
        '<package pattern="Chummer.*"/></packageSource></packageSourceMapping></configuration>',
        encoding="utf-8",
    )
    recipe = fetch(directory / "history", "https://github.com/ArchonMegalon/chummer6-ui.git",
                   owner["packageRecipeCommit"], env)
    verify(recipe, owner["packageRecipeSha256"], "owner recipe")
    path = directory / RECIPE
    path.parent.mkdir(parents=True)
    path.write_bytes(recipe)
    owners = {}
    for row in owner["packages"]:
        target = directory / row["ownerDirectory"]
        fetch(target, row["repository"], row["commit"], env, project=row["project"])
        owners[row["ownerDirectory"]] = target
    module = runpy.run_path(str(path))
    inventory, receipt, rows = module["produce_ui_owner_packages"](
        lock, repo_root=directory, owner_roots=owners, sdk_root=sdk, feed=feed,
        pack_config=config, environment=env, recipe_commit=owner["packageRecipeCommit"],
        producer_lock_sha256=owner["producerLockSha256"],
    )
    verify(module["encoded_json"](inventory), owner["inventorySha256"], "inventory")
    verify(module["encoded_json"](receipt), owner["receiptSha256"], "receipt")
    if (inventory != module["expected_ui_owner_inventory"](lock)
            or receipt != module["expected_ui_owner_receipt"](lock)
            or receipt.get("publicationAuthorized") is not False
            or rows != lock["packages"]):
        raise ValueError("UI-owner output differs from sealed provenance")
    for row in rows:
        verify((feed / row["fileName"]).read_bytes(), row["sha256"], row["fileName"])


if __name__ == "__main__":
    try:
        build(Path(sys.argv[1]), Path(sys.argv[2]))
    except (OSError, ValueError, subprocess.SubprocessError) as error:
        sys.exit(f"UI-owner preparation failed: {error}")
