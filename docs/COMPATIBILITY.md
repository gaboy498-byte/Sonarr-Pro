# Compatibility and validation scope

This records evidence available on November 27, 2026. Support inherited from
Sonarr is not equivalent to validation of this fork on every platform or client.
The source merged through [PR #6](https://github.com/gaboy498-byte/Sonarr-Pro/pull/6)
is the current magnet policy; `v2026.10` predates it.

## Platforms

| Configuration                                                  | Evidence                                                                                                                           | Limits                                                                                                                                             |
| -------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| Windows host, Docker Desktop/WSL2, Linux/amd64 container       | Maintainer reports the client-discovery image working; isolated image/API/frontend/schema checks and mocked client cases recorded. | This is a Linux container on Windows, not a native Windows service certification. Mount permissions, host routing and DNS are deployment-specific. |
| Windows native build                                           | PR #6 Windows Release solution build and focused tests passed.                                                                     | Build/test evidence does not establish equivalent native service installation or production operation. No new installer is distributed.            |
| Linux/amd64 container                                          | Packaged synthetic tests, disposable startup and schema-235 reopen passed; maintainer reports the HPE installation working.        | No guarantee for every host, filesystem, SMB configuration or client version. HPE hardware alone is not a platform certification.                  |
| Linux/arm64                                                    | Dockerfile/workflow have a build path.                                                                                             | Equivalent runtime, client and migration validation is not established. Do not advertise parity with amd64.                                        |
| Other native Linux distributions, macOS or other architectures | Inherited code paths may exist.                                                                                                    | Current fork installation/runtime validation is not established.                                                                                   |

The working image is
`sonarr-pro-matt:client-magnet-discovery-20261127-8bca803eba-7323`, local image ID
`sha256:cb9e501f810dde2287e34b0863a7b2f05ca01d2f92a2acbd89616e1071accc1e`.
That daemon-local ID is not a registry manifest digest or public pull address.
See [source provenance](MAGNET-DOWNLOADS.md#working-image-provenance-and-recorded-validation).

## Download clients

| Client/route                                        | Status for this change                                                                                                                                                                                      | Important qualifications                                                                                                                                                                                                                                         |
| --------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| qBittorrent, Web API                                | Primary validated route. Mocked packaged tests cover direct/redirect/fallback magnets, `tv-sonarr`, IDs/history/queue, rejection, timeout and ambiguous adds; maintainer reports successful real operation. | Native Windows qBittorrent is an observed deployment. Exact client version bounds are not established here; no universal version matrix is claimed. Sonarr does not change qBittorrent settings.                                                                 |
| Other torrent clients using the shared torrent base | Shared parsing/transport/delegation logic is present in source.                                                                                                                                             | Per-client metadata discovery, category semantics, acknowledgements and failure handling need isolated validation. The qBittorrent guarantees must not be generalized.                                                                                           |
| TorrentBlackhole                                    | Existing adapter remains.                                                                                                                                                                                   | Known inherited `PreferTorrentFile` catch edge: with fake-release protection disabled and an HTTP-only release redirected to a magnet, an add error can be swallowed and grab history can be produced without a download ID. Not certified by qBittorrent tests. |
| Usenet clients                                      | Inherited NZB/client integration remains.                                                                                                                                                                   | Magnet changes do not inspect NZB payloads. No new end-to-end Usenet validation is claimed.                                                                                                                                                                      |

qBittorrent performs magnet discovery and downloading. Sonarr still performs
completed-download handling and imports. Existing categories, client credentials
and path mappings must be preserved. `tv-sonarr` is the tested category, not a new
hardcoded requirement for every installation.

For uncertain qBittorrent magnet adds, Sonarr stops automatic resubmission and
does not report successful grabbed history. The client may already have accepted
the add: inspect it before retrying. This is not an exactly-once guarantee.

## Networking and storage

- Sonarr must reach the configured indexer and download-client APIs. The client,
  rather than Sonarr's grab path, needs tracker/peer access for magnets.
- Windows-host clients require a reachable host endpoint; Docker service aliases
  work only on appropriate shared networks. Do not copy a maintainer's router,
  DNS, VPN or gateway settings into another deployment.
- Mount completed downloads and media with consistent paths and permissions.
  Cross-filesystem hardlinks are not possible; remote path mappings do not mount
  storage. Docker Desktop and native Linux permissions differ.
- Successful operation on one SMB share does not prove that incomplete or stale
  directory listings are safe. Unmerged storage-scan experiments are not included
  merely because this documentation mentions HPE.

## Toolchain and recorded tests

`global.json` requests SDK 10.0.402; recorded Linux builds selected 10.0.403 under
the existing patch roll-forward policy. The recorded image carries .NET 10.0.13.
ImageSharp 4.1.3 and hardened MonoTorrent
3.0.2-sonarrsecurity.1.rev0002 remain pinned. SDK, runtime, application build
number and release version are separate identifiers.

Current CI/Docker frontend tooling uses Node 20 and Yarn Classic. PR #6's local
frontend run used Node 24.18.0. Neither observation certifies every Node version
or establishes present vendor support. See [build instructions](BUILDING.md).

Recorded PR #6 validation: **829 passed, 0 failed, 0 skipped** across focused
Windows tests (745 Core, 10 Common, 8 API, 66 frontend); Release build passed
without warnings/errors. Retained packaged validation covered 17 isolated cases.
[GitHub CI passed](https://github.com/gaboy498-byte/Sonarr-Pro/actions/runs/46087771785).
These are prior results, not tests rerun by this documentation change or a claim
that the entire suite passed. Earlier disconnected Linux Core testing recorded
20 network-dependent failures; those limitations are not erased by focused or
later CI results. No fresh dependency, npm or OS vulnerability audit is claimed.
