# Tank content V1

Tank content is manually maintained descriptive metadata for a unit, not an
MQTT field, measurement, product catalogue or historical record of liquids.

## Persistence and API

- `Units.TankContent` is a nullable PostgreSQL `varchar(120)` added by
  `20261228024156_AddUnitTankContent`. Existing units keep null; migration
  does not alter ownership or readings. Rolling back removes the column and
  any descriptions that have since been entered.
- All three assignment endpoints (`api/admin/units/assign`,
  `api/dealer/units/assign`, `api/salesperson/units/assign`) accept
  `tankContent`. Assigning to a customer account requires explicit nonblank
  content, normalized by trimming and limited to 120 UTF-16 code units with
  no embedded control characters. This also applies when switching accounts
  within a customer organization. Stock allocation clears content instead.
  Returning a unit to Nimatic inventory clears it as part of the ownership
  update. Changing seller responsibility or unrelated metadata preserves it.
- `PATCH /api/units/{unitId}/tank-content` accepts `{ "tankContent": "..." }`
  and returns 204 on success. A verified customer assignment is required;
  legacy assigned units can be filled in without reassigning them. Blank
  values cannot clear a customer-assigned unit. The update compares the
  server-read ownership and content snapshot before writing. It does not
  implement a client-side version/ETag across separate editing sessions.
- The existing unit list/detail and management projections include the field.
  Admin sees all units; dealer sees own scoped units; salesperson sees only
  responsible units; customer can read only units within their scope and has
  no edit access. Non-admin projections suppress content for unresolved
  ownership. No new access scope or MQTT notification topic is introduced.

## UI and deployment

Admin, dealer and salesperson use the existing management interfaces. The
assignment field starts empty and resets when the destination changes; the
separate edit field loads the saved content for the selected customer unit.
The dashboard and detail page use the same display component, rendering
`Not specified` if absent, including units with no measurements. Descriptions
are encoded as text. Another open page can refresh to retrieve changed
metadata; there is no dedicated metadata-change SignalR event.

Deploy the backend migration and corresponding frontend together: an older
frontend will not supply the now-required content on customer assignment.
Back up the database before deploying migrations. This change does not add
audit logging or historical tank contents.

## Acceptance

Automated coverage includes migration/rollback, maximum length, legacy nulls,
required assignment, scoped role writes, fresh content on customer transfer,
stock returns, actual JWT and MQTT ingestion, frontend payloads, form
rendering and encoded dashboard/detail presentation. Manual acceptance uses
the isolated loopback browser preview in `tests/README.md`.

1. As admin allocate an inventory unit to a dealer without a description.
2. As dealer select a customer; confirm the assign action requires valid
   content. Assign with a product name and verify it on the dashboard/detail.
3. Assign a salesperson; confirm content is unchanged. As that salesperson,
   edit the description and check the customer sees it after refresh.
4. As customer confirm the description is read-only. Reassign to another
   customer as a permitted manager and enter a fresh description; verify
   the old customer no longer has access.
5. As admin return the unit to stock or inventory; confirm `Not specified`
   and preserved measurements. A subsequent customer assignment requires
   new content.
