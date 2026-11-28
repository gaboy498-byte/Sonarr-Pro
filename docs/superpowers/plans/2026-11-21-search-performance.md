# Search Performance Diagnostics Implementation Plan

**Goal:** Correlate and measure interactive searches without changing behavior.
**Architecture:** Core operation-local scopes; opt-in Common HTTP timing callbacks;
MVC resource/result filter wraps API preparation and serialization.
**Tech stack:** Existing C#, .NET 10, NLog, NUnit/Moq; no new dependencies.
**Spec:** `docs/superpowers/specs/2026-11-21-search-performance-design.md`.

## Constraints and review focus

- No commits or production actions. Preserve all existing awaits and handlers.
- Concurrent operations must not share scopes or duplicate identities.
- Lazy pages and unused fallback plans must not be fetched for diagnostics.
- Caught failures and zero-result successes must remain distinguishable.
- Untrusted names/URLs/exceptions must not enter diagnostic fields.
- Total wall time includes MVC response writing, not summed indexer work.

## Tasks

1. Add failing tests for operation/request observations, concurrent isolation,
   sanitization, slowest selection, phase counts, and sidebar isolation.
   Implement `IndexerSearch/SearchDiagnostics.cs` and Common HTTP timing context.
2. Add mocked HTTP timing tests. Instrument the limiter/dispatcher boundaries in
   Common `HttpClient.cs`; preserve cancellation, exceptions and interceptors.
3. Add generator/fetch integration tests. Label query families in pageable chains
   and Newznab generator, observe plans/pages and caught failures in HttpIndexerBase.
   Add mapping/indexer and aggregation/eligibility scopes to ReleaseSearchService.
4. Add API scope/filter tests. Instrument V3/V5 search, prioritization and mapping;
   add shared MVC filter to measure writing and total request duration.
5. Run solution build, focused tests and relevant regressions; assess overhead;
   review complete diff, document sanitized output and deployment/rollback needs.

Implement inline using test-first cycles. No frontend behavior or file changes are
planned. Completion is tests passing, not a claim of real-library runtime validation.

## Validation record — November 22, 2026

Tasks 1–5 completed. Whole solution Release/Windows build: zero warnings/errors.
New diagnostics tests: 34 passed. Broader suites: Core 5,472 passed, HTTP/rate-limit
22 passed, API 91 passed. Core runner reports 17 skips; its TRX records 25
NotExecuted results (existing ignored/explicit/platform cases). No failures.
Actual MVC JSON serialization, concurrent HTTP attribution, lazy fallback/page
guards, sanitization and sidebar isolation are covered. No frontend files changed.

Fresh review found one newline sanitization edge, corrected with absolute regex
anchors and five malicious-name cases. Follow-up review found no concrete issues.
Debug/Trace scopes-only overhead was measured separately from application/network/IO
costs; evidence and the detailed report live outside the repository in the task's
`outputs/search-diagnostics-20261122` directory. No live-library validation claimed.
All work remains uncommitted as requested; no production or image-build actions.
