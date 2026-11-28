# Interactive search performance diagnostics

## Intent and constraints

Measure the inherited complete-response search pipeline at commit
`78a4c4b64cb8466deed159baaac4b5e984d0bb9f`, without changing results, scheduling,
timeouts, rate limiting, lazy pagination, database writes, or download/security paths.
The existing scheduler awaits all indexers in each sequential mapping group. Alias
deduplication operates within a group; it is not cross-group request coalescing.

## Approaches

Chosen implementation: an operation-local `AsyncLocal` diagnostic scope in Core,
plus a small opt-in timing callback scope in Common's HTTP layer. An MVC resource
and result filter brackets both API versions, including serialization. This captures
the existing awaits without replacing indexers, enumerating pages early, or adding
dependencies. Instrumentation records observations only; failures are rethrown or
handled exactly where they were before.

Controller-only timing cannot distinguish HTTP waits or sequential aliases.
Replacing indexers/HTTP clients with diagnostic decorators would churn dependency
registration and obscure inherited behavior. Neither approach is used.

## Events and timing semantics

All new events use a dedicated `SearchPerformance` logger and structured properties,
never the special `Status` property. Debug emits operation, mapping and indexer
completion summaries. Trace optionally emits request detail. Operations use GUIDs;
mapping/indexer executions and query identities use operation-local numbers.
Total duration is wall time, not the sum of overlapping indexer durations. Phase
times are measured boundaries: release aggregation, eligibility, prioritization,
resource mapping/cache preparation, and MVC response writing/serialization. The API
duration does not claim to measure browser receipt/rendering or middleware outside MVC.

The existing sidebar target enables all NLog levels. The API filter therefore also
checks the existing application `LogLevel`: Info disables scopes, Debug permits
summaries/counters, Trace permits request detail. Console/syslog thresholds may filter
these events further; they do not independently enable this feature. No new setting
is introduced. The normal database log target starts at Info, so these events do not
add normal log-database writes.

HTTP time brackets dispatcher execution, including failed attempts; rate-limit time
brackets the actual limiter await. It excludes no waits by subtraction guesses.
HTTP attempts can exceed logical page requests because of redirects. Indexer
elapsed includes generation, waits, parsing and cleanup. Failure classifications
use fixed categories, not exception text. HTTP failures caught by HttpIndexerBase
must still appear in its enclosing indexer summary.

Generated query families are counted from the request chain without enumerating
lazy pages. Execution counts start on the first yielded page; fetched pages are
counted independently. Newznab/Torznab title/ID plans carry diagnostic-only labels
for main/alternate-title counts, including skipped fallback plans. Unannotated
providers explicitly report unknown query classification rather than invented zero
alternate-title coverage. No URI parsing heuristic changes query generation.

Duplicate means the same indexer ID, HTTP method, effective URL and request body
within one operation, ignoring mapping identity. HMAC-SHA256 with a random per-search
key retains only opaque digests in memory. Logs expose only ordinal query IDs and
repeat counts, never digests, URLs, headers, titles, credentials, magnets or raw
exceptions. Provider display names are conservatively allowlisted; suspicious names
are replaced wholesale. Storage is bounded; capacity overflow is reported explicitly
and does not change requests. No cross-operation state or persistence.

## Validation and review boundary

Tests use synthetic indexers and strict network mocks. Pin concurrent wall time,
slowest indexer selection, sequential groups, generated/executed aliases and fallback
pagination, repeat detection without suppression, response/eligibility equivalence,
exception classifications, scope isolation, sanitization, logger failures and absence
of sidebar messages. API filter tests include response writing and errors. Common
tests distinguish limiter and dispatcher time. Assess synthetic overhead with logging
off/on and document limits. Run solution build and relevant backend regressions;
frontend checks only if frontend files change.

No commit, push, production Docker build, deployment, configuration change or service
restart is authorized. Leave the patch uncommitted for review in this existing
isolated development checkout.
