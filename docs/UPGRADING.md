# Upgrade and rollback procedure

Use this checklist for a separately approved upgrade. Reading these instructions
does not change an installation. The published `v2026.11` release is source-only;
do not assume a public container or installer exists.

## Before replacement

1. Identify the exact current source/image and intended candidate. Preserve the
   old immutable image locally and record the complete effective Compose chain,
   service name, environment, permissions, labels, ports, networks, DNS, host
   mappings and every mount. Never assume another installation's mount count.
2. Review the [changelog](../CHANGELOG.md), [compatibility](COMPATIBILITY.md) and
   [magnet security tradeoff](MAGNET-DOWNLOADS.md). The client now obtains magnet
   metadata; retained HTTP checks do not inspect the magnet's payload file list.
3. Build the approved commit using [BUILDING.md](BUILDING.md), or select an
   independently verified local image. Test startup, API/frontend, client handling
   and database compatibility with disposable data. Do not attach production
   clients or writable production media to a test instance.
4. At a safe idle point, make a **fresh SQLite-consistent backup** of configuration
   and both databases. Active WAL databases require the SQLite Online Backup API
   or an established equivalent consistent procedure; copying only the main
   `.db` file while the application is writing can lose committed WAL contents.
5. Restrict backup access and encrypt sensitive backups. Verify hashes, actual
   recovery/decryption, both database integrity checks, schema/migrations and
   protected associations in an isolated private location. Remove only verified
   task-owned plaintext copies. Preserve earlier backups. Windows DPAPI backups
   require the appropriate account/recovery environment; do not assume portable
   decryption on a Linux host.
6. Render and compare the **complete** candidate Compose configuration. For an
   image-only upgrade, all service settings except the image must match the
   approved baseline. Require effective Watchtower exclusion if Watchtower is
   present. Do not quietly change download clients, root folders, DNS or mounts.

## Separately authorized deployment

Gracefully stop the old Sonarr writer before starting a replacement. Never run
two instances against the same configuration database. Recreate only the intended
service using the reviewed image and full configuration. Do not enable automatic
image publication or automatic upgrades as part of a manual upgrade.

Verify image/source identity, `/ping`, authenticated status, frontend, database
integrity/schema, root-folder accessibility, integrations and protected episode
associations. Account for legitimate monitoring/history changes rather than
expecting a byte-identical live database. Do not test by renaming or deleting real
media. Preserve sanitized evidence and stop on an unexplained discrepancy.

## Rollback

Keep the previous immutable image, original complete Compose configuration and
recovery-verified matching backup. If rollback is separately authorized, stop the
new writer gracefully before changing images. Check schema compatibility first:
an older binary must not be assumed safe against a migrated database.

Restore a matching backup only through a separately reviewed recovery procedure
when needed; do not restore automatically or overwrite live state as a reflex.
Changes since backup creation may be lost during recovery. The client-discovery
candidate's disposable tests reopened schema 235, but that does not waive current
backup or schema checks for another build.

An image rollback does not remove downloads already accepted by qBittorrent.
After an ambiguous add, inspect the client before manually retrying; do not clear
or delete downloads as part of application rollback.
