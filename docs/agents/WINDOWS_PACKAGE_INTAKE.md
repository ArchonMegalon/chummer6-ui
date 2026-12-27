# Portable Windows package setup and desktop build

Use a controller-assigned Windows checkout and user-started Friday Code with its
existing provider. Git for Windows, Python 3.10+ (`python` or `py`) and the exact
Windows .NET SDK **10.0.103** are prerequisites. PowerShell entrypoints support
Windows PowerShell 5.1 and PowerShell 7. No agent/model is launched by these scripts.
See [WINDOWS_REMOTE.md](WINDOWS_REMOTE.md) for the feature-branch clone command,
nonsecret Teable binding and assignment handoff.

## Exact inputs

`config/package-plane.lock.json` fixes the IDs, versions, sizes and SHA-256 bytes
of 14 Chummer packages: eight Core, two UI-owner and four canonical-owner packages.
The lock selects the Core archive in `config/windows-package-downloads.json`.
That archive and the other pinned release
supply 13 packages. The fourteenth, `Chummer.Campaign.Contracts.0.1.0-preview.nupkg`,
can come from the assigned onboarding bundle or the pinned Linux source build
below. Always use the Campaign digest from the same lock as the Core archive.
Rebuilding against a new Core can change the bytes without changing the filename
or the NuGet version. Setup selects a NuGet cache keyed by the package digests.

`config/agent-workspace.windows.json` records the SDK, MSBuild settings and
previous lock digest. During a transition, the previous seal remains available
for inspection. Building against the new defaults requires the two updated
locks. Fetch the marker, its recipe parent and the seal in the assigned Git checkout
so setup can check their history. Intake verifies every package against the lock.

## Prepare a feed from public inputs on Linux

The controller can prepare a clean feed with Git, Python 3.11+ and the trusted
Linux .NET SDK 10.0.103. Use an empty task directory outside the checkout.
From the UI repository root, run

```sh
python3 -IB scripts/fetch-windows-package-feed.py --download \
  --owner-sdk "$DOTNET_ROOT" --cache "$TASK/downloads" --output "$TASK/ApprovedPackages"
```

Both options are intentional. The two public archives alone supply 13 packages.
The additional step fetches the exact UI recipe, Hub and UI Kit commits using
anonymous HTTPS. It checks the fixed lock, producer lock and recipe hash before
running the historical recipe. That recipe verifies the source trees and packs
both owner projects against the isolated local feed. Intake compares both
packages and their production records with the lock, adds the missing Campaign
package and validates all 14 files before installing the new directory.
The owner step uses no signing keys or private feeds and grants no publication
approval. Supply only the verified `ApprovedPackages` directory to the assigned
Windows checkout. Windows setup still works offline with that directory.

## Setup, check and build

Extract the assigned Windows bundle outside Git. Set `$inputDir` to the
extracted `ApprovedPackages` folder. The full bundle supplies all 14 Chummer
packages offline. From the assigned checkout in Windows PowerShell, run

```powershell
$cache = Join-Path $env:LOCALAPPDATA 'Chummer\friday\tasks\windows-desktop-001'
$inputDir = 'D:\Chummer\Assigned\ApprovedPackages'
.\scripts\start-windows-worker.ps1 -Mode setup -CacheRoot $cache -InputDir $inputDir
if ($LASTEXITCODE -ne 0) { throw 'Package setup failed; do not build from an incomplete feed.' }
.\scripts\start-windows-worker.ps1 -Mode check -CacheRoot $cache
.\scripts\start-windows-worker.ps1 -Mode next -CacheRoot $cache

# Only when a build is assigned: restore/build the primary Avalonia desktop head.
.\scripts\build-windows-desktop.ps1 -CacheRoot $cache
if ($LASTEXITCODE -ne 0) { throw 'Restore/build failed; inspect the reported local log.' }
```

`prepare`, `check` and `next` retain their previous roles. They do not fetch
packages or build. Assignment handoff works before build readiness. `setup` is
also usable without an installed SDK, so package preparation can precede SDK
installation. No SDK is installed automatically and no global settings change.
The native build requires Windows and confirms both installed and selected SDK
10.0.103 before starting restore. `-RepoRoot` supports another checkout location.

If the input directory contains only the approved Campaign package, add
`-Download` to fetch the other 13 from the pinned archives. Using `-Download`
alone on a fresh machine leaves Campaign missing.

```powershell
.\scripts\start-windows-worker.ps1 -Mode setup -CacheRoot $cache -InputDir $inputDir -Download
```

`-PackageFeed` selects an existing or new flat feed outside Git;
pass the same cache/feed to subsequent check, next and build calls. The default
cache is per checkout under `%LOCALAPPDATA%\Chummer\friday\workspaces\<checkout-hash>`.
Setup refuses repository-local caches/outputs and never clears an existing cache.
Use a fresh cache for a new source policy; do not share it with unrelated tasks.

For an explicitly assigned compatibility build only:

```powershell
.\scripts\build-windows-desktop.ps1 -CacheRoot $cache -Project compatibility
```

That selects `Chummer.Blazor.Desktop` instead of the default `Chummer.Avalonia`.
No solution-wide build runs. If script execution policy prevents a PowerShell
entrypoint, use the Python helper with the same extracted package folder and
task cache. Stop if setup or the workspace check fails.

```powershell
python scripts/prepare-agent-workspace.py --mode setup --cache-root "$cache" --input-dir "$inputDir"
if ($LASTEXITCODE -ne 0) { throw 'Package setup failed.' }
python scripts/prepare-agent-workspace.py --mode check --cache-root "$cache"
if ($LASTEXITCODE -ne 0) { throw 'Workspace check failed.' }
python scripts/prepare-agent-workspace.py --mode build --cache-root "$cache"
```

When supplying only the Campaign package locally, add `--download` to setup
and keep `--input-dir` pointing to the folder containing that package.

## Restore isolation and execution evidence

Setup writes only the selected task feed, downloads, `NuGet.Config` and isolated
`nuget-packages`, `nuget-http`, `nuget-plugins` and `dotnet-home` directories.
The config clears inherited sources and fallback folders. Source mapping directs
`Chummer.*` only to the verified local feed; `*` uses official nuget.org.
The more specific Chummer prefix takes precedence over the wildcard.
Build children receive task-local NuGet/DOTNET caches, no Teable API key and no
inherited restore-source/fallback overrides. Conflicting Chummer package/version
or sibling-source overrides fail onboarding. Arguments contain no credentials.

The native commands are equivalent to the following, with all manifest package
version properties and `ChummerUseLocalCompatibilityTree=false` passed to both:

```powershell
dotnet restore Chummer.Avalonia/Chummer.Avalonia.csproj --configfile TASK_NUGET_CONFIG --packages TASK_NUGET_PACKAGES --runtime win-x64 --disable-parallel
dotnet build Chummer.Avalonia/Chummer.Avalonia.csproj --no-restore --configuration Debug --runtime win-x64 --disable-build-servers -m:1
```

Restore failure prevents build. Each stage has a 15-minute timeout. Output is
captured into task-local `restore.log` / `build.log` after each stage and the
configured coordination token is redacted. JSON reports expose log paths,
selected project/RID, readiness blockers and per-invocation
`restore_executed`, `restore_succeeded`, `build_executed`, `build_succeeded`.
Timeout/launch errors report the failed stage without claiming success. A timeout
or keyboard interruption retains the build lock: the parent exiting does not
prove every MSBuild child has stopped. Check those processes before clearing the
task's lock and starting another build.
`build_ready` / `prerequisites_ready` mean local prerequisites were verified;
`native_runtime_validated` remains false until separate user/Friday acceptance.
A later check does not carry forward success from a prior build invocation.

The feed contains only the 14 Chummer packages, not the full third-party closure.
The modern projects have no NuGet `packages.lock.json` at this baseline; official
nuget.org third-party restore is not byte-locked or proven offline. Successful
intake does not certify package-delivered runtime data, native compilation,
startup, installation or character save/reopen. Report actual Windows commands,
OS/runtime and launch/open/import/save/close/reopen evidence separately.

## Preservation and interruption recovery

The reviewed `scripts/fetch-windows-package-feed.py` is stdlib-only. It checks
outer and nested sizes/SHA-256, nuspec identity/version, ZIP paths, duplicate and
special members, decompression bounds and local reparse points. Only selected
flat nupkg files are staged and renamed into a new complete output. Existing
incomplete, corrupt or extra output is rejected without repair. Corrupt cached
assets are preserved; choose a fresh path after diagnosis. Public downloads
require opt-in, use exact credential-free HTTPS assets and restrict redirects.

Setup/build share an exclusive per-checkout `build.lock` in the default local
workspace state, even when selecting another cache. Intake also has its own
sibling `.feed.intake-lock`. These are Windows-local locks, independent of Linux.
After interruption, first confirm no setup/build is still active, preserve its
logs/output, and reconcile surviving locks or staging directories before retry.
No stale lock is removed automatically. Nothing here changes assignments,
publishes artifacts or changes Friday Code routing/authentication.

## Validation limits

Focused workspace and intake tests use disposable repositories, synthetic pinned
archives and mocked dotnet invocations. They exercise setup/readiness and stage
failure behavior without SDK/product builds or live APIs. PowerShell execution
and native Windows restore/build/runtime acceptance remain the Windows host's
verification work; the controller's public-download check does not prove them.
