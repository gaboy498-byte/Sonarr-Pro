# Sonarr-Pro — Matt's fork

An independent, self-hosted television library manager built on [Sonarr](https://github.com/Sonarr/Sonarr) and [upstream Sonarr-Pro](https://github.com/KakarottoCake/Sonarr-Pro). This fork extends their metadata and download-management features with security hardening, queue reliability corrections, and multi-season import improvements.

**This is not official Sonarr.** It is not affiliated with or supported by the Sonarr project. Report this fork's issues [in this repository](https://github.com/gaboy498-byte/Sonarr-Pro/issues), rather than asking upstream volunteers to support custom code.

**Latest release: [v2026.11](https://github.com/gaboy498-byte/Sonarr-Pro/releases/tag/v2026.11)** · [Changelog](CHANGELOG.md) · [Installation](docs/INSTALLATION.md) · [Compatibility](docs/COMPATIBILITY.md) · [Building](docs/BUILDING.md) · [Security](SECURITY.md)

Published November 27, 2026, **v2026.11** includes client-side magnet discovery,
scoped rename and folder-move safety corrections. Exact source:
[`4abb949200cdcc42ad55ef77bddece3d6a7dc3ec`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/4abb949200cdcc42ad55ef77bddece3d6a7dc3ec).
Read the [release notes](docs/releases/v2026.11.md) and
[upgrade and rollback guidance](docs/UPGRADING.md) before changing an installation.
The previous [v2026.10 release](https://github.com/gaboy498-byte/Sonarr-Pro/releases/tag/v2026.10)
remains available in the [changelog](CHANGELOG.md#v202610--2026-10-27).

The release is **source-only**: there are no attached application binaries or verified public GHCR images for this fork. The upstream image is a different distribution and does not install these custom changes. See [Docker publishing readiness](docs/DOCKER-PUBLISHING.md) before considering a registry publication.

## What's in v2026.11

The release includes the earlier security, queue and multi-season improvements,
plus the magnet, rename and folder-safety corrections below. The
[changelog](CHANGELOG.md) identifies their commits and origins.

| Area                  | Released behavior                                                                                                                                                                                                        |
| --------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| Magnet handling       | Delegate valid direct, HTTP-redirected and eligible fallback magnets to the download client; qBittorrent performs metadata discovery and peer connections ([PR #6](https://github.com/gaboy498-byte/Sonarr-Pro/pull/6)). |
| Transport security    | Retain URL validation, bounded manual HTTP redirects, executable HTTP-response blocking and applicable torrent-file inspection.                                                                                          |
| Rename scope          | Rename extras only for episode files successfully renamed ([PR #2](https://github.com/gaboy498-byte/Sonarr-Pro/pull/2)).                                                                                                 |
| Folder safety         | Preserve the explicit move-files choice when editing a series root/path ([PR #3](https://github.com/gaboy498-byte/Sonarr-Pro/pull/3)).                                                                                   |
| Queue reliability     | Refresh pending-release state after removal, guard overlapping selections, honor download-client removal options and retain useful errors/retry selections.                                                              |
| Multi-season handling | Explicit season-range parsing, episode mapping, safer automatic imports, legacy grab-membership reconciliation and size-decision regression coverage.                                                                    |
| Import visibility     | Per-episode import progress reporting.                                                                                                                                                                                   |
| Release Profiles      | Show **`(Any)`** for an empty Indexer selection while retaining search, checkboxes and multi-select behavior.                                                                                                            |
| Diagnostics           | Sanitized grab-route, resolver lifecycle and interactive-search timing; keep technical progress details out of sidebar messages.                                                                                         |
| Dependencies          | ImageSharp **4.1.3**, hardened MonoTorrent **3.0.2-sonarrsecurity.1.rev0002** and recorded .NET runtime/security dependency validation at **10.0.13**.                                                                   |

`(Any)` is only a display label. The API still stores `indexerIds: []`, meaning all
indexers, including newly added ones, subject to the profile's other settings.
Existing empty profiles need no edit or resave.

### Magnet handling and security boundary

In v2026.11, valid magnets no longer wait for Sonarr's metadata resolver before
submission. HTTP URL/redirect checks, executable-response rejection and applicable
`.torrent` file inspection remain. For the tested qBittorrent route, uncertain
magnet adds stop automatic resubmission; inspect the client before manually
retrying because it may already have accepted the download.

**Security tradeoff:** Sonarr cannot inspect a magnet's file list before
submission. qBittorrent's executable exclusions are not equivalent protection
against every malicious payload. The correlated diagnostic reports
`Inspection=DelegatedToDownloadClient`, not `VerifiedClean`.

See [magnet submission and security boundaries](docs/MAGNET-DOWNLOADS.md) for
failure behavior, client limitations and exact working-image source provenance.
The maintainer reports the November 27 client-discovery image working on Windows
Docker Desktop and HPE. [Compatibility evidence](docs/COMPATIBILITY.md) separates
those observations and focused tests from unverified clients/platforms. No
universal download-reliability claim is made.

## Development after v2026.11

[PR #9](https://github.com/gaboy498-byte/Sonarr-Pro/pull/9), merged November 28,
improves test/CI reliability on `main`. Routine SkyHook search and detail tests
use deterministic responses through a mocked HTTP transport, while exercising
the real request-building and JSON-parsing code. Live-service contracts remain
available for explicit execution. Database logging tests use bounded NLog flush
synchronization instead of fixed sleeps.

**These are post-release test/CI changes, not additions to the immutable v2026.11
tag.** They do not change production search, logging or magnet-handling behavior.
See [testing and CI evidence](#recorded-validation-and-limitations) and
[test execution instructions](docs/TESTING.md).

## Feature origins

**Official Sonarr** provides the core library management, monitoring, quality selection, download-client integration and Release Profiles. Must Contain / Must Not Contain restrictions are inherited. Reject Unaired Releases, Air Date Grace Period and season-pack air-date controls are inherited from official Sonarr **v5 development**; this does not imply availability in every older Sonarr release.

**Upstream Sonarr-Pro** adds metadata sources including TMDB, AniList and MyAnimeList/Jikan, selectable episode orderings, absolute-number matching, initial multi-season support, optional unmonitored pack trimming, anime-aware matching and initial torrent-content filtering. These are not original work of this custom fork. [FORK.md](FORK.md) preserves upstream's design notes; its first-person statements and original defaults describe that inherited work, not a maintenance promise from this fork.

**This fork** extends that foundation with the released changes above. September history is preserved in the [September source baseline](https://github.com/gaboy498-byte/Sonarr-Pro/tree/sonarr-pro-matt-2026.09); the October release adds dependency provisioning, licensing integration, security dependency corrections and queue fixes. The [changelog](CHANGELOG.md) traces subsequent corrections to actual commits and PRs. Upstream synchronization is a separate, reviewed activity, not an automatic update policy.

## Security scope

Release Profile title restrictions and torrent-content inspection serve different purposes. A Must Not Contain restriction such as `.exe` checks the **release title**, not every downloaded file's contents. In v2026.11 and current development, magnet contents are delegated to the download client and are not inspected by Sonarr before submission. HTTP transport and redirect validation remain separate from payload file-list inspection. Applicable `.torrent` content checks retain their existing settings and compatibility behavior; see [the current magnet policy](docs/MAGNET-DOWNLOADS.md).

Explicit interactive grabs may proceed despite Release Profile rejection decisions. Applicable torrent-submission security checks still operate on those routes. These protections are not complete malware protection and do not establish that a download is safe. Usenet client support is inherited; torrent-content inspection does not inspect NZB payloads, and custom pack behavior has primarily been tested with torrents.

The hardened MonoTorrent package is pinned to an exact archive and SHA-256. Its complete patched source/build recipe has not been recovered, so **verified provisioning is not source reproducibility**. See the [dependency provenance](https://github.com/gaboy498-byte/Sonarr-Pro-Dependencies/blob/53a58c56d3bf847b97f4b577d9b575c642369188/PROVENANCE.md). Do not substitute standard MonoTorrent.

ImageSharp's approved, assembly-scoped Community build license is included for **`Sonarr.Core`**, with exact capitalization. It is a build input, not a private deployment secret. Its scope and renewal requirements are documented in [licenses/SixLabors](licenses/SixLabors/README.md); other dependencies retain their own licensing terms.

## Installation and compatibility

Start with [installation guidance](docs/INSTALLATION.md), the
[source-build instructions](docs/BUILDING.md) and the
[platform/client matrix](docs/COMPATIBILITY.md). A source archive is not an
installer. The verified dependency/context preparation requires a Git checkout;
a bare `docker build .` is not the supported build path for this fork.

Select `v2026.11` for the released source. Select a reviewed `main` commit if you
need the later test/CI changes. A new build can differ from an older local image
because base-image tags and package feeds are floating; retain the source/image
identity and validate the resulting image before deployment.

### Linux/amd64 with Docker

Build the selected source using the controlled-context procedure in
[BUILDING.md](docs/BUILDING.md#build-a-local-image), then adapt the
[new-instance Compose example](docs/INSTALLATION.md#example-for-an-independently-built-local-image).
Its `sonarr-pro-local:client-discovery` image name is a local build tag, not a
registry download. No public fork image is advertised here.

Persist `/config`, map completed downloads and media consistently, and set
`PUID`/`PGID` to a Linux account with the required access. The image defaults to
**8989** internally and UID/GID **1000/1000**. The example maps host **8990** to
container **8989**; existing configuration may use another internal port. A
common parent mount permits hardlinks only when the underlying filesystem does.

### Windows with Docker Desktop

Use Docker Desktop's **Linux containers** with the same Linux/amd64 image. The
build guide's shell examples use Linux/WSL Bash; they are not a native PowerShell
build recipe. Adapt bind mounts to existing Windows paths and verify Docker
Desktop access and effective permissions; Linux UID/GID settings alone do not
grant Windows or SMB access.

For a Windows-hosted qBittorrent, verify that its configured host endpoint is
reachable from Sonarr's container. Preserve reviewed network, DNS and host
mapping settings rather than copying another installation's private settings.
Shared Docker services need appropriate network membership and path mappings.

### Native Windows builds and other platforms

Windows source builds and regression tests have passed, but that is separate from
native service/installer validation. No new Windows installer is distributed with
this release. Linux/amd64 containers have recorded runtime validation; arm64 has a
build path without equivalent runtime validation. See the
[compatibility matrix](docs/COMPATIBILITY.md#platforms) for the precise evidence.

### Existing installations and upgrades

Follow the [backup-first upgrade and rollback checklist](docs/UPGRADING.md).
Preserve a fresh SQLite-consistent, recovery-verified backup and the old image,
render the complete configuration, and test in isolation before replacement.
Never share a live configuration database between two instances. Database
compatibility with an older image must be checked before rollback.

For a new instance, persist configuration, supply consistent download/media paths,
and review authentication before exposing the UI. For an existing instance, do
not copy a quick-start Compose example over production. Preserve updater
exclusion, client categories and existing settings.

The root [docker-compose.yml](docker-compose.yml) still references
**`ghcr.io/kakarottocake/sonarr-pro:latest`**, the upstream distribution. It does
not install this fork's custom changes. Neither a published release nor a passing
PR Docker build establishes public GHCR image availability. Docker publication
remains [manual-only and separately gated](docs/DOCKER-PUBLISHING.md).

qBittorrent is the validated magnet-client route. Other inherited torrent/Usenet
integrations have different validation and failure-handling limits; see the
[client matrix](docs/COMPATIBILITY.md#download-clients).

### Build toolchain

- Backend: .NET 10; `global.json` requests SDK **10.0.402**. Recorded Linux builds selected **10.0.403** under the existing patch roll-forward policy. SDK and bundled runtime versions are separate.
- Frontend: Node.js **20**, Yarn Classic and the committed lockfile, matching CI/Docker configuration. This records the toolchain, not a promise about ongoing vendor support.
- Keep hardened MonoTorrent provisioning, NuGet auditing and the official ImageSharp license validator enabled. [BUILDING.md](docs/BUILDING.md) describes those inputs and limitations.

## Recorded validation and limitations

### Current development: PR #9

[PR #9's reviewed head](https://github.com/gaboy498-byte/Sonarr-Pro/commit/b1cc3480cfa6e4a27b34ba7e91395575eab1863f)
passed [GitHub CI](https://github.com/gaboy498-byte/Sonarr-Pro/actions/runs/46118856394):
backend audited restore/license validation/build/tests, frontend lint and
production build, and the existing **non-publishing** Linux/amd64 Docker build.
The PR was subsequently merged; these results describe its validated head.

| Check                                         | Recorded result                                                                                                     |
| --------------------------------------------- | ------------------------------------------------------------------------------------------------------------------- |
| Full Linux Debug Core in CI                   | **5,570 passed, 0 failed, 27 console skips**.                                                                       |
| Full Windows Debug Core                       | **5,576 passed, 0 failed, 17 console skips**.                                                                       |
| Additional Common HTTP/security and API tests | **106** and **91** passed, respectively; no failures/skips.                                                         |
| Metadata/logging coverage within Core         | All **37** routine SkyHook cases and **6** logging cases passed on both platforms, with no live-fixture executions. |

TRX retains **31 Linux** and **25 Windows** individual `NotExecuted` records;
the adapter's console summaries count skips differently. PR #9 preserves the
details and earlier failure evidence. No new ignored/explicit attributes were
added to obtain a green build.

Routine CI excludes only `ExternalNetwork`, not the general integration category:
local database/migration and security tests remain included. **32 Core external
cases** are separately discoverable and were not executed in this validation.
After a matching Debug restore/build, the command for a checkout containing PR #9
is:

```bash
dotnet test src/NzbDrone.Core.Test/Sonarr.Core.Test.csproj -c Debug --no-build --no-restore --filter 'TestCategory!=ExternalNetwork'
```

[TESTING.md](docs/TESTING.md) explains deterministic fixtures and manual execution
of live-service tests. Those contracts can still fail when a service is unavailable
or changes its API. They are kept separate from routine regression results.

### v2026.11 release evidence

PR #6 recorded **829 focused tests passed, 0 failed, 0 skipped**, a Windows Release
build with no warnings/errors, and
[passing CI](https://github.com/gaboy498-byte/Sonarr-Pro/actions/runs/46087771785).
Retained packaged testing covered **17 isolated Linux/amd64 cases**. The
[compatibility page](docs/COMPATIBILITY.md#toolchain-and-recorded-tests) records
scope and limitations, including earlier disconnected Linux network failures.
PR #9's later test improvements and counts do not retroactively change this release.

The linked results predate this README edit; its pull-request checks are separate.
Queue success/failure cases used isolated fixtures; **real production torrent
deletion was not tested**. Broader ImageSharp format, concurrency and resource-stress
coverage remains incomplete. Past NuGet audits do not cover later advisories or
establish npm/container-OS security. No fresh vulnerability audit is claimed here.

## Previous releases

[v2026.10](https://github.com/gaboy498-byte/Sonarr-Pro/releases/tag/v2026.10) remains
available as a source-only release. It included the earlier queue, multi-season,
import-progress, Release Profile and dependency improvements. Its pre-submission
magnet metadata inspection was superseded by v2026.11's client-side discovery.
See the [release history](CHANGELOG.md) for full details and the September source
baseline.

Historical v2026.10 validation:

Release source: [`80a719a169ba2251d8a5d7a27106ce1dc2274ae7`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/80a719a169ba2251d8a5d7a27106ce1dc2274ae7).

| Check                                                                             | Recorded result for the release                                                                                                                            |
| --------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [GitHub CI](https://github.com/gaboy498-byte/Sonarr-Pro/actions/runs/40403507415) | Core: **5,425 passed, 0 failed, 28 skipped**; frontend lint and production build passed.                                                                   |
| Focused Windows Release regressions                                               | **187 passed**; Windows Release solution build passed.                                                                                                     |
| Frontend tests                                                                    | **48 passed**.                                                                                                                                             |
| Docker validation                                                                 | Local Linux/amd64 build, isolated startup, runtime/dependency checks and rendered-browser checks passed; controlled deployment completed October 27, 2026. |

## Support and contributing

Support is best-effort, with no guaranteed response time or monthly upstream-merge schedule. Include the source commit, platform and sanitized reproduction details in [bug reports](https://github.com/gaboy498-byte/Sonarr-Pro/issues). Do not attach configuration databases, license material, API keys or credential-bearing URLs. See [SECURITY.md](SECURITY.md) before reporting a vulnerability.

Contributors should read [CONTRIBUTING.md](CONTRIBUTING.md). Release notes and
version selection are reviewed independently of deployment and Docker publication.

## Acknowledgments and licensing

Credit for official Sonarr belongs to the Sonarr contributors. Credit for upstream Sonarr-Pro's metadata, ordering, pack and initial filtering features belongs to KakarottoCake and upstream contributors. This repository preserves their history, [copyright notices](COPYRIGHT.md) and [GPL license](LICENSE.md). No ownership of inherited features is claimed.

Sonarr Pro is a derivative work of [Sonarr](https://github.com/Sonarr/Sonarr), copyright the Sonarr contributors, whose copyright notices are retained. Credit for the several hundred thousand lines this is built on belongs to them; the changes listed above are the only part that's new here.

The application uses the GPL terms in [LICENSE.md](LICENSE.md) and [COPYRIGHT.md](COPYRIGHT.md). Third-party components are not all GPL: MonoTorrent retains its MIT notice, and ImageSharp uses Six Labors' license terms. The included assembly-scoped build grant is not a blanket license for other assemblies or uses. Redistributors must review the applicable component terms and corresponding-source obligations; see [Docker publishing readiness](docs/DOCKER-PUBLISHING.md).
