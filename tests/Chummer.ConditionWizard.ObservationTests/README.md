# SR5 condition correction tests

Run `dotnet run --project tests/Chummer.ConditionWizard.ObservationTests` with the repository’s Core dependencies restored. The checks exercise the shared presenter and the Core transaction against isolated in-memory fixtures. They cover Physical and Stun, editable limits, stale reviews, owner changes, duplicate or uncertain writes, and read-only reconciliation.
