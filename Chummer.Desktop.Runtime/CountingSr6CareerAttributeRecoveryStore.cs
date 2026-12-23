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
            return _inner.TryRead(owner, workspaceId, out pending);
        }

        public bool TryAdd(Sr6CareerAttributePendingRecovery pending)
        {
            Count(ref _tryAdd);
            return _inner.TryAdd(pending);
        }

        public bool TryClear(Sr6CareerAttributePendingRecovery expected)
        {
            Count(ref _tryClear);
            return _inner.TryClear(expected);
        }
    }
}
