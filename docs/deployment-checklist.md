# Development deployment checklist

This release combines the R8.1.9 MQTT, ownership, account management,
measurement history/CSV, and tank content features. It is not a production
security sign-off. The backend and frontend must be deployed together.

## Before pushing to main

- Confirm the old hard-coded demo passwords have been changed or the affected
  accounts are inactive. Login and password mutations now reject those retired
  passwords. Existing account rows, hashes, IDs, organizations and relationships
  are not rewritten by startup. Ensure at least one active admin can log in
  with a non-default password. Keep the existing `AdminAccountId` configuration
  pointing to the intended admin for MQTT auto-registration.
- Pause automatic deployment if enabled, until the backup and CI checks are
  complete. Record the currently deployed commit and images. Check that the
  existing PostgreSQL volume is preserved. Do not remove volumes or recreate
  the database to apply the new migrations.
- Back up the current database from the Linux server, using the existing
  PostgreSQL container environment without printing secrets. For example:

  ```sh
  umask 077
  mkdir -p "$HOME/nimatic-backups"
  backup="$HOME/nimatic-backups/nimatic-before-release-$(date -u +%Y%m%dT%H%M%SZ).dump"
  docker exec nimatic-postgres sh -c 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc' > "$backup" &&
    test -s "$backup" &&
    docker exec -i nimatic-postgres pg_restore -l < "$backup" > /dev/null &&
    ls -lh "$backup"
  ```

  A successful archive listing checks that the archive has a readable table
  of contents; it is not a complete restore test. Store the backup securely
  and test restoration separately before relying on it for disaster recovery.
- Commit the reviewed local changes, fetch the remote and fast-forward merge
  only if the remote branch has not diverged. Do not force-push. Wait for the
  .NET 10 CI workflow (including isolated PostgreSQL/MQTT tests and Docker
  image builds) before deploying through Dokploy.

## Bootstrap on a completely empty account database only

Existing deployments with accounts do not require new bootstrap variables.
No default dealer or customer accounts are created on any startup. A new
installation without accounts requires the following environment configuration:

| Variable | Value |
| --- | --- |
| `AdminAccountId` | A new non-empty GUID for the initial admin and MQTT inventory owner |
| `BootstrapAdmin__Email` | Intended administrator's email |
| `BootstrapAdmin__Password` | Unique randomly generated temporary password, at least 16 characters, at most 72 UTF-8 bytes |

Set these locally or as deployment secrets, never in the repository. Startup
fails without valid bootstrap values on an empty account table. The first
admin must change the temporary password before using the protected APIs;
remove the bootstrap email/password settings after successful provisioning.
An existing account table is never used as an opportunity to silently create
an additional admin or overwrite a password.

## After deployment

1. Verify both containers are healthy and backend logs show migrations
   completed without errors. Existing JWTs from before account lifecycle
   support are rejected; sign in again.
2. Verify active Admin/Dealer/Customer and Salesperson accounts, existing
   ownership, historical measurements, and MQTT ingestion of the next message.
   Ambiguous legacy ownership can appear as `Needs review`; resolve only
   after confirming the rightful customer/dealer. Tank content starts blank
   on existing units until supplied by authorized staff.
3. Check both CSV exports, pagination, user lifecycle and tank-content
   assignment/edit. Check that customers cannot edit content or access other
   customers' devices. Do not publish synthetic telemetry to actual device
   topics on the live broker.
4. If migration or verification fails, stop and inspect logs before further
   deployments. Rolling back application code alone may be incompatible with
   the migrated database. Do not restore or roll back the database blindly;
   assess post-backup writes and plan recovery first.

The current deployment remains a development environment. The existing
network exposure, lack of a public HTTPS domain, package vulnerability
warnings and production hardening are separate outstanding tasks. Avoid
using real customer/sensitive data until they are addressed.
