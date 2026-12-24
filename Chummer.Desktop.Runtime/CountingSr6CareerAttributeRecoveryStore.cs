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

        private static ISr6CareerAttributeRecoveryStore ResolveInner(ISr6CareerAttributeRecoveryStore real)
        {
            if (!DesktopMouseFirstJourneyRuntime.Sr6EqualControlActive)
            {
                return real;
            }

            string? isolated = Environment.GetEnvironmentVariable(
                DesktopMouseFirstJourneyRuntime.Sr6EqualControlStoreEnvironmentVariable);
            if (string.IsNullOrWhiteSpace(isolated))
            {
                return real;
            }

            if (_isolatedStore is null)
            {
                lock (_isolatedLock)
                {
                    _isolatedStore ??= new FileSr6CareerAttributeRecoveryStore(isolated);
                }
            }

            return _isolatedStore;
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
