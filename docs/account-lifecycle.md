# Account lifecycle — user administration V1

## Approved scope

- Admin manages users across organizations; dealers manage only salesperson
  and customer accounts in their own organization. Role and organization
  reassignment are not part of this feature.
- Edit name/email, reset temporary passwords, deactivate/reactivate accounts.
- Deactivation does not delete units, ownership, measurements or account history.
  Existing seller responsibility is retained until a dealer transfers it.
- No permanent account deletion. Protect the current account and the last
  active administrator from deactivation.

## Step 1 — persisted account lifecycle and token version

Migration `20261228010910_AddAccountLifecycle` adds two non-null fields to
`Accounts` without changing account IDs, role, organization or ownership links:

| Field | Default | Meaning |
|---|---|---|
| `IsActive` | `true` | Whether the account should be allowed to authenticate |
| `TokenVersion` | `1` | Positive, monotonically increasing security version |

Existing and newly created users start active. The database enforces a positive
version; EF treats the version as a concurrency token to reject a tracked stale
write after a security version change. Bulk updates must explicitly compare and
increment the version. The JWT issuer includes the integer `tokenVersion` claim.

Step 1 only established persistence and issuance; a signed JWT with a version
claim is not itself revocable. Enforcement is implemented in step 2 below.

Rolling back the migration after lifecycle enforcement has been used would lose
status and version information; do not roll it back as a routine deployment
recovery action. No production database was migrated for this step.

The ownership integration suite upgrades a synthetic database through the
previous schema, checks all four roles and preserves existing relationships,
measurements, telemetry and temporary-password flags. It also checks default
and explicit inactive accounts, the JWT claim, version changes, EF stale update
rejection and the positive-version constraint. All tests are isolated from the
application's database and broker configuration.

## Step 2 — enforcing active account sessions

`AccountSessionMiddleware` runs after authentication and before authorization
for protected HTTP endpoints. The signed JWT must identify an existing active
account with the current role and positive matching token version. Missing
versions (including JWTs issued before this upgrade) and stale versions return
401. `UnitAccess` and the hub also check the session independently. Login with
an inactive account fails with the same generic message as invalid credentials.

For all four roles, a pending temporary-password session can only access the
password-change endpoint. A password change advances the version in the same
tracked database write as the password hash and reset flag. EF concurrency
checks reject a conflicting security change. New passwords are validated for
the bcrypt UTF-8 byte limit. The current frontend already logs the user out
after a successful password change and requires a new login.

SignalR account groups include the role **and version**. MQTT fan-out resolves
only currently active, non-reset accounts and their current versions for each
measurement. A revoked connection may remain open until it disconnects or
expires; it is no longer selected for notifications, even after reactivation.
An event selected before revocation or a request already authorized before the
change may still be in flight. Data already displayed in a browser is not erased.
The ingestion inventory account remains a device-ownership anchor independent
of login status. A new assignment cannot target an inactive account; previously
assigned units and salesperson responsibility remain unchanged.

Step 2 tests simulated status changes directly in the disposable database.
No new migration is needed for step 2. On deployment, users with
pre-version tokens must log in again. No deployment has been performed.

## Step 3 — administration API

Both route prefixes `/api/admin` and `/api/dealer` support these endpoints:

| Method | Path (after prefix) | Body / response |
|---|---|---|
| GET | `/accounts` | Existing account DTO plus `isActive`, `passwordResetRequired`, `version`, `canManage`, `canDeactivate` |
| PUT | `/accounts/{id}` | `name`, `email`, `expectedVersion` |
| PUT | `/accounts/{id}/status` | Explicit `isActive`, `expectedVersion` |
| PUT | `/accounts/{id}/password-reset` | `tempPassword`, `expectedVersion` |
| GET | `/accounts/{id}/assigned-units` | Read-only scoped ownership DTOs, including inactive accounts |

Mutations return 204. Invalid input or extra fields (including role, dealer,
customer or a caller-provided version to set) return 400. A foreign or
non-manageable target returns 404; missing/stale authentication returns 401 or
403. A stale expected version, duplicate email or forbidden self-deactivation
returns 409. Refresh the account list after each mutation; it provides the
current version for the next operation. `version` is a concurrency value, not
a credential. Account listings include no password hash or temporary password.

Dealer peer accounts are read-only; only their own salesperson and consistently
linked customer accounts are manageable. The dedicated assignment preview uses
the target's ownership relationships, including those of inactive or pending
accounts, intersected with the manager's actual access. For an Admin target it
shows directly linked units, not all system units. The existing Admin
`/accounts/{id}/units` allocation/removal workflow remains unchanged.

Every changed identity, status transition and temporary-password reset advances
the token version; unchanged identity/status requests are idempotent. Resetting
an inactive account does not activate it. All these operations share the existing
PostgreSQL advisory lock used by account creation; manager eligibility is rechecked
inside the lock. The EF concurrency token handles password changes racing with
administrative mutations. Self-deactivation and disabling the last active admin
are explicitly rejected. The advisory lock protects these API operations, not
manual database edits or startup seeding; the deferred database-level unique
email constraint still requires a legacy duplicate review.

Existing creation endpoints now validate names, email and bcrypt-compatible
temporary passwords consistently. No schema change or deployment is required
for step 3. The next steps integrate the new DTOs and endpoints into the frontend.

## Step 4 — Admin account management frontend

`AdminPage` now hosts `AccountManagementPanel`, using the existing account,
dealer and customer lists. The shared component has local search by name, email
or organization, role and activity filters, and ten users per page. Selection
shows editable identity, password reset and status actions plus the dedicated
read-only assigned-unit preview. Inactive users remain visible; self-deactivation
is not offered. Reset and status changes require explicit confirmation. The
temporary password is never returned by the API or retained in the editor after
submission. The UI sends only the target's current account version and allowed
fields, refreshes the parent lists after mutation, and on 409 refreshes rather
than retrying the stale write. Updating or resetting the signed-in Admin's own
account logs the administrator out for fresh authentication. Admin unit allocation
excludes inactive destinations while retaining the existing ownership workflow.

The reusable panel is also mounted in the Dealer route in step 5 below.
It respects the backend `canManage` and `canDeactivate` flags and
never treats them as authorization boundaries. Component rendering, filtering,
field validation and HTTP contract tests cover this step. Interactive browser
acceptance remains a separate final step; no live deployment was performed.

## Step 5 — Dealer account management frontend

`DealerPage` uses the same component and only scoped dealer account APIs. Dealer
peer accounts remain read-only; the current dealer cannot edit its own account
through the administration panel. The account list includes verified organization
display names so seller rows have meaningful dealership names even before any
units are allocated. The account management panel and unit management panel
share refreshed account/customer data; creation, edits and lifecycle changes
refresh the list, salesperson roster and assignment menus. Their mutation busy
states are coordinated to avoid conflicting form operations. An expired/revoked
dealer or salesperson session discovered by the panel returns to login.

Inactive accounts remain visible in management and seller filters. Only active
customers and active salespersons appear as new assignment choices. An inactive
seller already responsible for a unit is shown as a disabled current option;
the dealer can clear responsibility or select an active replacement. No existing
unit, customer association or measurement is deleted by this workflow.

Automated checks cover scoped account rendering and versioned API payloads,
read-only peers, roster refresh callbacks and inactive assignment controls.
Manual browser acceptance with the isolated test environment is step 6.
