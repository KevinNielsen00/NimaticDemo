# Unit ownership and salesperson responsibility

## Confirmed workflow

- Admin allocates new devices from Nimatic inventory to a dealer.
- A dealer manages only its own units, customers and salesperson accounts.
- Each unit has at most one responsible salesperson, who can be responsible
  for multiple units.
- A salesperson can access assigned units, view technical information,
  export measurements, edit unit name/location and assign those units to
  customers of the same dealer. A salesperson cannot allocate a device to
  another dealer or assign themselves additional units.
- Customers retain access to their own units independently of the responsible
  salesperson.
- Admin's unit overview should display dealer, customer and salesperson names.
  Devices belonging only to Nimatic are displayed as **In Inventory**.

## Ownership model

`Unit.DealerId` represents the owning organization. `Unit.CustomerId` is the
optional customer assignment within that organization.
`Unit.SalespersonAccountId` is optional responsibility, not ownership.
`AccountId` remains temporarily for backwards compatibility. Account deletion
now clears this legacy link rather than deleting the device and measurements.
Deleting a salesperson clears the responsibility link. An owning dealer cannot
be deleted while units still reference it.

The migration infers dealer ownership from consistent legacy account and
customer relations, without changing existing account/customer links or
assigning any salesperson. A conflict or missing organization is left
unresolved, not automatically treated as available inventory.

An unallocated unit with only a Nimatic admin account (or no account),
no dealer, no customer and no salesperson is inventory. A legacy customer
account link without a matching unit customer link requires explicit handling
when the authorization endpoints are transitioned; do not silently broaden
access to other accounts.

## Implementation sequence

1. Data model, migration and preservation checks.
2. Centralize scoped authorization rules and secure all allocation/claim
   endpoints, including checking existing and target ownership. Enforce
   salesperson role and same-dealer membership in the assignment operations.
3. Implement salesperson account creation and responsibility assignments.
4. Expose authorized owner/responsible names and inventory status in unit DTOs.
5. Add Admin, Dealer and Salesperson UI.
6. Complete integration and end-to-end authorization tests, including browser acceptance.

Step 2 centralizes authorization in `UnitAccess` and assignment in
`UnitAssignmentService`. Access uses the current database account and compares
its role against the token, rather than trusting a dealer ID from a token.
Unresolved or inconsistent ownership is accessible only to Admin. Legacy
account-only customer links remain accessible only to that original account
when dealer ownership is consistent. Admin transfers between dealers clear
customer and salesperson links; customer changes within the same dealer retain
valid salesperson responsibility. Returning a unit to inventory clears all
ownership links while preserving measurements. The old direct MAC claim and
public self-registration endpoints return HTTP 410; accounts and devices must
use the authorized administration workflow. Seller account creation and
responsibility management are added in step 3. SignalR authorization is not changed
by these steps and needs its own review.

## Step 3: salesperson administration API

All dealer operations use the current dealer account, not a caller-supplied
organization ID. The separate salesperson creation DTO accepts only name,
email and temporary password. The API assigns the Salesperson role, dealer
and no customer. Passwords are hashed and new sellers cannot use the unit or
customer-destination endpoints until a password change and new login. The
temporary-login JWT stays restricted after the password change; the seller UI
must require a fresh login on first password change (step 5).

| Method | Route | Purpose |
|---|---|---|
| POST | `/api/dealer/salespersons` | Create salesperson, response 201 |
| GET | `/api/dealer/salespersons` | Own salespersons with count of accessible assigned units |
| GET | `/api/dealer/salespersons/{salespersonId}/units` | Own salesperson's assigned units |
| PUT | `/api/dealer/units/{unitId}/salesperson` | Set or replace one salesperson, response 204 |
| GET | `/api/salesperson/customer-accounts` | Customer destination IDs and names from seller's own dealer |

The PUT request requires `salespersonAccountId` explicitly; null clears the
responsibility. Only this relationship changes. A different dealer's unit or
salesperson, unresolved ownership or invalid salesperson role is rejected.
The update rechecks ownership, prior responsibility and recipient eligibility,
so stale concurrent assignments cannot overwrite a transfer. Existing JWTs
lose device API access immediately when responsibility is removed.

The account creation endpoints now share a PostgreSQL transaction-level
advisory lock and case-insensitive email lookup to prevent duplicate accounts
from simultaneous API requests. This does not add a database uniqueness
constraint or repair existing duplicates; direct database writes and startup
seeding do not use this guard. Review legacy emails before adding a constraint.

No additional migration is needed. Account lifecycle operations
(deactivation/deletion) and SignalR authorization are not part of step 3.

## Step 4: ownership display

The scoped unit list and detail endpoints, admin account-unit list, dealer
seller-unit list, and successful create/assignment responses use the common
`UnitOwnershipProjection`. It selects only the necessary ownership values in
one database query, not account credentials or email addresses. All four roles
see verified dealer, customer and salesperson display names for units they
are authorized to access. Invalid cross-organization names/IDs are suppressed;
the admin keeps legacy account/customer IDs for diagnostics. A verified legacy
account-only customer assignment displays that customer's name without
changing the stored link or expanding its access scope.

| API status | Dashboard display |
|---|---|
| `InInventory` | In Inventory (only Nimatic admin or unassigned; no dealer/customer/seller) |
| `DealerStock` | Dealer Stock, dealer name and any responsible salesperson; customer unassigned |
| `CustomerAssigned` | Dealer, salesperson and customer names; unassigned responsibility if applicable |
| `ReviewRequired` | Ownership needs review; only verified relations displayed |

Unknown or missing statuses are displayed as unavailable, never as inventory.
The dashboard cards, Unit Details and admin deletion preview reuse the same
ownership summary. Dashboard Refresh reloads the authorized list; measurement
events for already-visible units re-fetch ownership and measurements through
authorized REST endpoints. A rejected unit is removed from the dashboard.
Pure ownership changes without a measurement event (including newly assigned
units) become visible on manual refresh, page reload or hub reconnection.
No new ownership event or database migration was introduced. The general
SignalR broadcast access issue is still separate from this UI work.

## Step 5: management UI

- `/dealer`: create customer organizations and customer accounts, create
  salesperson accounts, view salesperson counts and filter units by salesperson
  or unassigned responsibility. Manage a scoped unit to change its name,
  location, customer account and responsible salesperson (including explicit
  removal). A successful change reloads scoped units and the roster.
- `/salesperson` (My Units): only responsible units, minimal customer choices
  from the salesperson API, metadata changes and customer assignment. No dealer
  roster, role creation, responsibility changes or measurement deletion control.
- `/admin`: create dealer/customer organizations and their accounts using actual
  organization IDs. Account role choices exclude Salesperson (dealer workflow).
  Select existing units from the authorized listing; inventory can only be
  allocated to dealer accounts, while customer destinations are limited to the
  current dealer. Returning a unit clears its assignment without deleting data;
  permanent deletion and returns require confirmation. Legacy units lacking an
  AccountId must be allocated first to use the existing return-to-inventory API.
- `UnitDetails` links dealers and sellers to the selected management editor;
  a deep link is resolved only against the scoped API list. Dashboard ownership
  cards remain available for all four roles.
- Temporary-password sessions are routed to Change Password and restricted in
  navigation. After a successful password change the UI removes the old token
  and sends the user back to Login (all roles). The salesperson API enforces
  the reset and renewed JWT independently; frontend navigation is not an
  authorization boundary. The dealer customer-account endpoint now returns
  a string role compatible with the existing frontend account response DTO.

Component tests render the dealer and salesperson management panels against
mocked HTTP data and check route, method, payload and role-specific controls.
Browser interaction with the actual isolated frontend/backend is the remaining
step 6 acceptance test. No further schema changes are required.

## Step 6: scoped live updates and acceptance

`MeasurementHub` requires a valid JWT and verifies the current account and role
against the database on connection. A client cannot choose its notification
group. `MqttBackgroundService` resolves recipients from current unit ownership
for each saved measurement, then publishes to account/role-specific groups.
Admin receives inventory notifications; dealer, seller and customer receive
only notifications within their current REST scope. A temporary seller token
cannot subscribe. The connection is closed at JWT expiration.

The API tests compare the recipient query to REST scope across the existing
two-dealer and legacy fixtures. The E2E suite tests authenticated SignalR
connections, inventory, assigned devices, outsider isolation and removal of a
seller while connected. A notification selected immediately before a transfer
may still be in flight; authorized REST remains the source of truth.

Ownership changes do not currently send an independent real-time event. An
already visible card is reloaded when a permitted measurement arrives; refresh
the dashboard to see assignments or removals without a permitted event.

The optional loopback browser preview is documented in `tests/README.md`.
Automated checks do not replace manual browser acceptance or a production
security review. The schema alone does not enforce all role and tenant rules.
The old claim path must not be used as evidence of ownership.
