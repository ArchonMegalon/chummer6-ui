using Chummer.Contracts.Owners;
using Chummer.Contracts.Workspaces;
using Chummer.Presentation.Overview;

namespace Chummer.Desktop.Runtime
{
    /// <summary>
    /// Gen34 controller review (of bad422fc): QA-only counting decorator that
    /// wraps the real <see cref="FileSr6CareerAttributeRecoveryStore"/> and
    /// counts TryRead/TryAdd/TryClear at the real boundary. Counters are static
    /// so the runner snapshots them after the real recover leg runs, and they
    /// only count while the mismatch-QA mode is instrumented.
    /// </summary>
    internal sealed class CountingSr6CareerAttributeRecoveryStore : ISr6CareerAttributeRecoveryStore
    {
        private static int _tryRead;
        private static int _tryAdd;
        private static int _tryClear;
        private static int _enabled;

        private readonly ISr6CareerAttributeRecoveryStore _inner;

        // Gen36 (T68 review of 594bc6da): the equal-ID control must stop at an
        // ISOLATED EMPTY store. When the equal scenario is active and an
        // isolated directory is configured, reads and writes route through a
        // lazily built FileSr6CareerAttributeRecoveryStore backed by that
        // directory instead of the real one, so a matching pending intent from
        // the real hold can never be observed. Counting continues unchanged at
        // the real boundary.
        private static ISr6CareerAttributeRecoveryStore? _isolatedStore;
        private static readonly object _isolatedLock = new();

        // Gen37 (item 3): the equal-ID control is admitted ONLY against a FRESH
        // ISOLATED EMPTY test directory. Validation happens BEFORE any real
        // read/write and before any store construction; a refused path NEVER
        // falls back to the real store (the previous blank-path fallback is
        // exactly the hole this gate closes). The admitted path is pinned for
        // the process lifetime: a later call with a different path refuses
        // (no mid-run aliasing).
        internal static string? Sr6EqualControlAdmittedPath => _admittedPath;
        internal static string? Sr6EqualControlLastRefusal => _lastRefusal;
        private static string? _admittedPath;
        private static string? _lastRefusal;

        /// <summary>Gen37 (item 3): validate a candidate equal-control store
        /// directory. Returns the full path when admitted; throws with a
        /// specific reason when refused. Refusals: null/blank path, relative
        /// path, nonexistent directory, reparse point (junction/symlink alias),
        /// aliased ancestor (reparse-point parent), non-empty directory
        /// (previously used), or a second validation with a DIFFERENT path than
        /// the one already admitted this process.</summary>
        internal static string ValidateSr6EqualControlStoreDirectory(string? candidate)
        {
            _lastRefusal = null;
            string refusal;
            if (string.IsNullOrWhiteSpace(candidate))
            {
                refusal = "blank";
            }
            else
            {
                string full = Path.GetFullPath(candidate);
                if (!Path.IsPathRooted(candidate) || !string.Equals(full, candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                {
                    refusal = "relative-path";
                }
                else if (_admittedPath is { } pinned && !string.Equals(pinned, full, StringComparison.OrdinalIgnoreCase))
                {
                    refusal = "aliased-second-path";
                }
                else if (!Directory.Exists(full))
                {
                    refusal = "absent";
                }
                else if ((new DirectoryInfo(full).Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    refusal = "aliased-reparse";
                }
                else if (HasAliasedAncestor(full))
                {
                    refusal = "aliased-parent";
                }
                else if (Directory.EnumerateFileSystemEntries(full).Any())
                {
                    refusal = "previously-used";
                }
                else
                {
                    _admittedPath = full;
                    return full;
                }
            }
            _lastRefusal = refusal;
            throw new InvalidOperationException(
                "sr6 equal-ID control store refused (" + refusal + "): the equal scenario requires a fresh isolated EMPTY directory and must never fall back to the real store.");
        }

        /// <summary>Gen38 (item 3): TRUE when any ancestor of the candidate
        /// directory is a reparse point (junction/symlink parent). The leaf
        /// reparse check alone admits a real empty directory placed UNDER a
        /// junction parent, whose effective location is elsewhere; the
        /// equal-ID control must not run inside aliased storage.</summary>
        private static bool HasAliasedAncestor(string full)
        {
            for (DirectoryInfo? cursor = Directory.GetParent(full); cursor is not null; cursor = cursor.Parent)
            {
                if ((cursor.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static ISr6CareerAttributeRecoveryStore ResolveInner(ISr6CareerAttributeRecoveryStore real)
        {
            if (!DesktopMouseFirstJourneyRuntime.Sr6EqualControlActive)
            {
                return real;
            }

            // Gen37 (item 3): fail CLOSED. While the equal scenario is active a
            // blank/absent/aliased/previously-used isolated path REFUSES the
            // read/write outright - the real store is never touched and the
            // previous silent fallback cannot reintroduce real-store coupling.
            string? isolated = Environment.GetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6EqualControlStoreEnvironmentVariable);
            string full = ValidateSr6EqualControlStoreDirectory(isolated);

            if (_isolatedStore is null)
            {
                lock (_isolatedLock)
                {
                    _isolatedStore ??= new FileSr6CareerAttributeRecoveryStore(full);
                }
            }

            return _isolatedStore;
        }

        /// <summary>Gen37 (item 3): reset the process-pinned admission state
        /// (QA-only; lets the refusal sub-legs run before the admitted path is
        /// pinned and lets a lane test clear the pin between scenarios).</summary>
        internal static void ResetSr6EqualControlAdmissionForQa()
        {
            lock (_isolatedLock)
            {
                _admittedPath = null;
                _lastRefusal = null;
                _isolatedStore = null;
            }
        }

        public CountingSr6CareerAttributeRecoveryStore(ISr6CareerAttributeRecoveryStore inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        public static void Reset()
        {
            _tryRead = 0;
            _tryAdd = 0;
            _tryClear = 0;
        }

        public static void Enable()
        {
            _enabled = 1;
        }

        public static void Disable()
        {
            _enabled = 0;
        }

        public static (int TryRead, int TryAdd, int TryClear) Snapshot()
        {
            return (_tryRead, _tryAdd, _tryClear);
        }

        private static void Count(ref int field)
        {
            if (System.Threading.Volatile.Read(ref _enabled) == 1)
            {
                System.Threading.Interlocked.Increment(ref field);
            }
        }

        public bool TryRead(OwnerScope owner, CharacterWorkspaceId workspaceId, out Sr6CareerAttributePendingRecovery? pending)
        {
            Count(ref _tryRead);
            ISr6CareerAttributeRecoveryStore target = ResolveInner(_inner);
            return target.TryRead(owner, workspaceId, out pending);
        }

        public bool TryAdd(Sr6CareerAttributePendingRecovery pending)
        {
            Count(ref _tryAdd);
            ISr6CareerAttributeRecoveryStore target = ResolveInner(_inner);
            return target.TryAdd(pending);
        }

        public bool TryClear(Sr6CareerAttributePendingRecovery expected)
        {
            Count(ref _tryClear);
            ISr6CareerAttributeRecoveryStore target = ResolveInner(_inner);
            return target.TryClear(expected);
        }
    }
}
