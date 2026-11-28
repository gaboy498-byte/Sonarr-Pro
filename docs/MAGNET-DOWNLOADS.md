# Magnet submission and security boundaries

## Current behavior

Sonarr parses a magnet's identity, applies the existing hash/blocklist and applicable release-title checks, and sends the original validated URI to the configured download client. qBittorrent owns metadata discovery, tracker announces, peer connections and downloading. This change does not alter qBittorrent settings.

| Response route             | Handling                                                                                                      |
| -------------------------- | ------------------------------------------------------------------------------------------------------------- |
| Direct magnet              | Parse and submit without Sonarr metadata discovery.                                                           |
| HTTP redirect to magnet    | Validate each HTTP response/target, then parse and submit the magnet.                                         |
| HTTP-error fallback magnet | Retain the existing fallback only for eligible HTTP failures, without bypassing transport security rejection. |
| Torrent-file response      | Retain torrent parsing, hash checks and applicable file-list inspection before submission.                    |

Automatic HTTP redirects remain disabled. Manual redirects are bounded to five, HTTP targets require HTTP/HTTPS, and known executable URL paths, filename headers, MIME types and executable payload signatures are rejected. Rejected executable responses cannot fall back to a magnet. These checks are not comprehensive malware detection.

Configured categories (including `tv-sonarr`), download IDs, grabbed history, queue state and completed-download handling remain. No Sonarr tracker/peer discovery occurs in the shared grab path. The MonoTorrent package remains for parsing and dormant legacy resolver code; removing unused internals is outside this change.

## Security tradeoff

Sonarr no longer obtains a magnet's file list before submission. It therefore cannot perform its former magnet content checks for executable or disguised executable files, scripts, password/archive bait or lack of usable media. A well-formed magnet or valid redirect does not establish that its payload is safe. qBittorrent's exclusions are not equivalent protection against every malicious payload, and must not be treated as authorization to execute downloaded content.

Existing title and torrent-content protection settings remain applicable. Existing `.torrent` file-list parse fail-open behavior is unchanged. Interactive grabs can bypass Release Profile decision rejections; that does not disable the retained transport checks.

## Diagnostics and uncertain submissions

Correlated `TorrentGrab` events retain a generated attempt ID, origin, numeric indexer ID, response route, inspection category, submission result and completion result. Magnet submission records `Inspection=DelegatedToDownloadClient` and `ResolutionId=None`; it does not claim verified-clean contents. Correlated events exclude titles, URLs, magnets, infohashes, credentials and private tracker hostnames.

For the tested qBittorrent path, an ambiguous magnet-add exception stops same-route and cross-client automatic fallback. It publishes no successful grabbed event and does not record an indexer failure. The client may already have accepted the add before losing its acknowledgement: check the client before manually retrying. No global exactly-once or orphan-free guarantee is claimed. Existing torrent-file submission ambiguity remains unchanged. The existing pre-submission `NotSupportedException` capability fallback is retained. A known inherited TorrentBlackhole edge case can swallow an add error when fake-release protection is disabled and an HTTP-only release redirects to a magnet; it can return without a download ID and still produce grab history. This publication preserves the working application source and documents that limitation rather than claiming all clients have equivalent failure handling.

## Working-image provenance and recorded validation

- Base revision: `9663e7d6edb9eff8cafa34d5d2751b62f5fb7f1b`.
- Local working image: `sonarr-pro-matt:client-magnet-discovery-20261127-8bca803eba-7323`.
- Immutable local image ID: `sha256:cb9e501f810dde2287e34b0863a7b2f05ca01d2f92a2acbd89616e1071accc1e`.
- Build patch SHA-256: `cfd28f392b1102db416bf6bffe55ee05b05c12065f5bc10697c70684d07cbef2`.
- [Ordered source-input manifest and committed blob checksums](validation/2026-11-27-client-magnet-source.json). Git may normalize text line endings; build-input and committed-blob checksums are recorded separately.
- Patch-hash recipe: SHA-256 of the exact `git diff --binary HEAD` bytes at that base followed by the untracked source file bytes in the ordered build-source manifest. It is not the hash of the final Git commit or a newly generated text diff after committing.

The publication preserves the working application's source bytes. It also retains the two diagnostic/UI prerequisite commits between GitHub main's `6372e6678` and the working base above, plus the previously uncommitted diagnostic/failover implementation. Legacy resolver code remains dormant in the grab path. Documentation updates do not imply a byte-identical rebuild of the existing image.

Recorded local validation before source publication: 644 Core regressions and five HTTP redirect/privacy cases passed; 17 packaged Linux/amd64 synthetic cases passed with mocked qBittorrent, no outbound network and zero resolver calls. Packaged fixtures exercised submission/rejection, client timeout/cancellation, category/ID handling, actual history-event handling, queue states and ambiguous-add duplicate prevention. Fresh disposable startup, authenticated API, frontend, both database integrity checks and schema-235 reopen passed. ImageSharp 4.1.3, the pinned hardened MonoTorrent and .NET runtime 10.0.13 were preserved.

The maintainer reports successful Windows and HPE deployments of this image. That is an operational observation, not a universal download-reliability or malware-safety claim. Source publication updates inherited redirect-diagnostic tests to assert delegation instead of the removed metadata-rejection policy; application source remains identical to the working build.

[PR #6](https://github.com/gaboy498-byte/Sonarr-Pro/pull/6) merged this source on
November 27. Its publication validation recorded **829 focused tests passed,
0 failed, 0 skipped**, a Windows Release build with no warnings/errors, and
[successful GitHub CI](https://github.com/gaboy498-byte/Sonarr-Pro/actions/runs/46087771785).
The [compatibility matrix](COMPATIBILITY.md) separates those results from
unverified configurations. This source is included in the published
[v2026.11 release](releases/v2026.11.md). The release did not deploy anything or
publish a registry image.
