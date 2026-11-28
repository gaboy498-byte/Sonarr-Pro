# Changelog

This changelog covers this custom fork, not all of official Sonarr or upstream
Sonarr-Pro. Entries are reconstructed from the repository's commits and tags.
Dates below use the maintainer's America/New_York calendar. Release versions are
calendar identifiers; they are separate from generated application build numbers.

## v2026.11 — 2026-11-27

[Published source-only release](https://github.com/gaboy498-byte/Sonarr-Pro/releases/tag/v2026.11)
at [`4abb94920`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/4abb949200cdcc42ad55ef77bddece3d6a7dc3ec).
No application binaries or Docker images were published. See the
[release notes](docs/releases/v2026.11.md) and
[upgrade procedure](docs/UPGRADING.md).

Changes since [v2026.10](https://github.com/gaboy498-byte/Sonarr-Pro/releases/tag/v2026.10):

### Fixed

- Delegate valid direct, redirected and eligible HTTP-error fallback magnets to
  the download client instead of waiting for Sonarr's metadata resolver. Preserve
  bounded HTTP redirect validation, executable HTTP-response blocking and
  applicable torrent-file inspection. Include privacy-safe correlated grab
  diagnostics and qBittorrent uncertain-submission handling.
  [PR #6](https://github.com/gaboy498-byte/Sonarr-Pro/pull/6),
  [`6054b0bbc`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/6054b0bbc4f8ed8c437010d1fcbee7c904b69201).
- Limit extra-file renaming to episode files actually renamed successfully.
  [PR #2](https://github.com/gaboy498-byte/Sonarr-Pro/pull/2),
  [`92a00a545`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/92a00a545655ee2eee311b8c24acfb9a7a8d25a4).
- Honor the explicit move-files confirmation when changing a series folder;
  preserve an explicit false choice through the frontend mutation pipeline.
  [PR #3](https://github.com/gaboy498-byte/Sonarr-Pro/pull/3),
  [`63f30cbc0`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/63f30cbc0794433aa87ab85b89c765c8c0593220).

### Diagnostics and documentation

- Sanitized redirect/metadata failure diagnostics:
  [PR #4](https://github.com/gaboy498-byte/Sonarr-Pro/pull/4), commit `6806b25fe`.
- Resolver lifecycle timing:
  [PR #5](https://github.com/gaboy498-byte/Sonarr-Pro/pull/5), commit `6372e6678`.
  Resolver failover/deadline code remains in source, but the shared magnet grab
  path now delegates discovery and does not invoke it.
- PR #6 also retains sidebar progress-message privacy (`78a4c4b64`) and
  sanitized interactive-search timing (`9663e7d6e`).
- Clarified fork origins, source-only installation, licensing and Docker
  publication limitations in [PR #1](https://github.com/gaboy498-byte/Sonarr-Pro/pull/1),
  commit `8962ce1d7`.

### Security boundary change

Magnet file lists are no longer inspected before submission. Executable or
disguised payload filenames, scripts, password/archive bait and unusable contents
cannot be ruled out from a magnet URI. Download-client exclusions are not
equivalent malware protection. See [the full policy](docs/MAGNET-DOWNLOADS.md).

## v2026.10 — 2026-10-27

[Source-only release](https://github.com/gaboy498-byte/Sonarr-Pro/releases/tag/v2026.10)
at [`80a719a16`](https://github.com/gaboy498-byte/Sonarr-Pro/commit/80a719a169ba2251d8a5d7a27106ce1dc2274ae7).
No application binaries were attached.

- Release Profile Indexer field displays `(Any)` for an empty selection without
  changing API serialization or multi-select behavior (`5d727ab11`).
- .NET 10 runtime/security dependency corrections (`973a07afb`).
- Public assembly-scoped Six Labors build grant integration (`7b64a3551`).
- Verified hardened MonoTorrent provisioning for CI/Docker (`f1e29f704`).
- Queue removal cache/selection corrections (`7a4a8fd2d`) and preservation of
  removal options, errors and retry selections (`80a719a16`).
- Includes the September improvements and ImageSharp 4.1.3 below.

## September source baseline — tagged 2026-10-13

[`sonarr-pro-matt-2026.09`](https://github.com/gaboy498-byte/Sonarr-Pro/tree/sonarr-pro-matt-2026.09)
points to `f33ce343a`. This is a source baseline, not a binary release.

- Explicit multi-season range expansion (`9cd27f4b9`), safer automatic import
  (`29c1872dc`), legacy grab-membership reconciliation (`9dc787449`) and size
  regression coverage (`0d48e2eef`).
- Per-episode import progress (`e37d5a2fe`).
- Fake-release submission hardening (`79ef6d2b1`), magnet metadata inspection
  (`872d7cf97`) and HTTP-to-magnet redirect protection (`14eaaebf6`).
  Pre-submission magnet inspection was subsequently superseded by PR #6;
  transport protections remain.
- ImageSharp 4.1.3 and Windows NU1510 correction (`39f919970`).
- Docker publication restricted to explicit manual dispatch (`f33ce343a`).

## Inherited foundation

Core library management, quality selection, monitoring and download-client
integrations come from official Sonarr. Metadata/ordering extensions and initial
pack/filtering support come from upstream Sonarr-Pro. See
[feature origins](README.md#feature-origins) and [upstream design notes](FORK.md).
This changelog does not attribute those features to this fork.
