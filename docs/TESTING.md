# Backend tests: deterministic CI and live services

## Routine regression suite

Run the full Core regression suite after the audited restore/build described in
[BUILDING.md](BUILDING.md):

```bash
dotnet build src/Sonarr.sln -c Debug --no-restore
dotnet test src/NzbDrone.Core.Test/Sonarr.Core.Test.csproj \
  -c Debug --no-build --no-restore --filter 'TestCategory!=ExternalNetwork' \
  --logger 'trx;LogFileName=core.trx' --results-directory TestResults
```

This is the GitHub backend CI selection, not a two-test workaround. It includes
local database/migration, filesystem, search, download-client, redirect/executable
security and magnet regressions. It does **not** exclude the general
`IntegrationTest` category: local integration tests remain meaningful and run.
Existing platform, explicit and ignored cases still report their own status.
CI preserves the TRX report even when a test fails.

Database logging tests wait for a bounded NLog flush instead of guessing when an
asynchronous batch will finish. They also flush before removing the test target.
A delayed-batch case preserves the same database/message/exception assertions
without relying on a one-second sleep. Production logging is unchanged.

The Common suite can also run without its live HTTP diagnostic fixture:

```bash
dotnet test src/NzbDrone.Common.Test/Sonarr.Common.Test.csproj \
  -c Debug --no-build --no-restore --filter 'TestCategory!=ExternalNetwork'
```

Use the platform-appropriate test environment. Common/Windows tests include
host-service and permission checks; do not run host-mutating service tests on a
production machine. Isolated GitHub/Linux runners and disposable development
environments are preferred. API/Host/Mono/Update test projects are separate from
the Core CI selection; their setup/platform requirements still apply.

## Controlled metadata responses

SkyHook search and detail tests retain the original title/IMDb/TVDB assertions,
but use Sonarr's **real HTTP client and JSON deserialization** with a mocked
dispatcher. The test transport has no socket implementation, rejects unexpected
requests and never falls back to the public service. Tests verify request routing,
query normalization/escaping, provider identity, detail/episode mapping, existing
series reuse, invalid/empty searches, HTTP errors, transport failures and malformed
JSON. HTTP 500 responses are intentional regression inputs, not CI outages.

`Files/Metadata/skyhook-shows.json` and `skyhook-search.json` are small, synthetic
SkyHook-shaped contracts authored for tests, not live captures or current catalog
truth. Titles/IDs cover the inherited assertions; other fields are deliberately
synthetic. Do not refresh them from the network during tests. Change fixtures
only when reviewing an intentional API/model contract change. No credentials,
private media paths or production database data are included.

Episode-refresh tests now use stable synthetic episodes instead of downloading
Game of Thrones in fixture setup. XEM proxy cases use existing checked-in XEM
responses plus a partial-mapping case; scene/daily-series proxies use synthetic
JSON through the same transport boundary. Their real parsing/mapping code runs.

## Opt-in live-service contracts

`ExternalNetwork` marks tests that genuinely require public services. They are
retained, not deleted or turned into ignored cases. Run them separately, from an
isolated development environment with internet access:

```bash
# Live SkyHook only (search, IMDb lookup, details and unavailable IDs).
dotnet test src/NzbDrone.Core.Test/Sonarr.Core.Test.csproj \
  -c Debug --no-build --no-restore \
  --filter 'TestCategory=ExternalNetwork&FullyQualifiedName~SkyHook'

# All non-explicit Core live-service contracts.
dotnet test src/NzbDrone.Core.Test/Sonarr.Core.Test.csproj \
  -c Debug --no-build --no-restore --filter 'TestCategory=ExternalNetwork'

# Common HTTP/TLS/redirect/compression/cookie diagnostic contracts.
dotnet test src/NzbDrone.Common.Test/Sonarr.Common.Test.csproj \
  -c Debug --no-build --no-restore --filter 'TestCategory=ExternalNetwork'
```

| Location                                                          | External dependency                                                | Routine replacement or scope                                                                                    |
| ----------------------------------------------------------------- | ------------------------------------------------------------------ | --------------------------------------------------------------------------------------------------------------- |
| `MetadataSource/SkyHook/Live`                                     | `skyhook.sonarr.tv`                                                | Original live assertions retained; deterministic SkyHook fixtures cover behavior in CI.                         |
| `Providers/Live/XemProxyLiveFixture`                              | `thexem.info`                                                      | Recorded XEM response parsing in routine proxy tests.                                                           |
| `DataAugmentation/Scene/SceneMappingProxyFixture`                 | Legacy `services.sonarr.tv` scene-mapping URL                      | Synthetic transport only. Repository policy prohibits live calls to this service; no live counterpart is added. |
| `DataAugmentation/DailySeries/DailySeriesDataProxyFixture`        | Legacy `services.sonarr.tv` daily-series URL                       | Synthetic transport only, for the same policy reason.                                                           |
| `Common.Test/Http/HttpClientFixture`                              | Servarr httpbin hosts, badssl and Sonarr download/static endpoints | Live transport/TLS contract checks. Mock-dispatcher HTTP, redirect privacy and timing tests remain routine.     |
| `IndexerTests/IntegrationTests`                                   | Configured external indexers                                       | Existing integration base is categorized; no new live indexer requests are required by routine CI.              |
| `UpdateServiceFixture.Should_download_and_extract_to_temp_folder` | Sonarr download service                                            | Existing ignored/TODO case remains unchanged apart from the network category; not certified by this change.     |

Live service tests can fail on HTTP 500, DNS/TLS/connection problems, catalog
changes or service retirement. Report their outcome separately from regression
results. Do not retry routine CI until a live service happens to recover; exercise
the controlled failure contracts instead. `CoreTest.UseRealHttp` requires an
explicit `ExternalNetwork` classification to prevent accidental public HTTP setup.

The separately hosted `NzbDrone.Integration.Test` application/API tests and browser
automation suites are not routine Core tests. They start or connect to a test
application and need their own isolated database/configuration. Existing manual
notification/service/share tests require separate review and are not made safe by
selecting this category. Never provide production clients, API keys, mounts or
media to any test suite.

## Security and workflow boundaries

This separation changes tests and CI selection only. It does not add application
retries, suppress errors, change metadata search behavior, loosen magnet/redirect
validation or alter download-client submission. Dependency auditing and official
license validation remain enabled. Frontend and non-publishing PR Docker checks
remain unchanged; Docker image publication stays manual-only. Existing release
tags and deployed images are independent of this test-only improvement.
