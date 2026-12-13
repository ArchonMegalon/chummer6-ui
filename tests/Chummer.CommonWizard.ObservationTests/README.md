Run from the UI repository using its normal package feed or configured local
compatibility tree:

```sh
dotnet run --project tests/Chummer.CommonWizard.ObservationTests/Chummer.CommonWizard.ObservationTests.csproj -c Release
```

This focused console test follows the existing managed owner-worker checks. It
exercises the production public Calendar and original-owner save-observation
routes, including legacy fallback, typed dispatch, receipt binding, unknown
outcomes, reset/lookup recovery and local-refresh refusal. Seven malformed receipt
variants are included. Optional observers and view follow-ups cannot erase a
joined canonical result or cause another write.

All fixtures and client responses are in memory. The project references the
normal Presentation project and needs no developer paths, installed Android
assemblies, external fixture files, accounts or services. It does not validate
Core rules, durable Condition saves, process reopen or native UI acceptance.
