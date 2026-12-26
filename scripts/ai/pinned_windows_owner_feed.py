"""Reproduce the two sealed UI-owner packages in the intake tool's private directory.

This is the Linux controller's opt-in source path for the .219 Windows feed.
The existing pack recipe checks commits, trees, projects, restore and outputs.
It must only be loaded after authenticating the built-in lock and recipe bytes.
"""
import hashlib
import json
from pathlib import Path
import runpy
import subprocess
import sys
from xml.sax.saxutils import quoteattr


ROOT = Path(__file__).resolve().parents[2]
LOCK_DIGEST = "afd25fa7104d2f9125aa61d48a9ed544106d335750122761922e15d84038cca8"
RECIPE = "scripts/ai/verify_fresh_checkout_package_plane.py"


def verify(data, expected, label):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError(f"{label} differs from the reviewed input")


def load_lock():
    lock = json.loads((ROOT / "config/package-plane.lock.json").read_bytes())
    verify(json.dumps(lock, sort_keys=True, separators=(",", ":")).encode(), LOCK_DIGEST, "lock")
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
