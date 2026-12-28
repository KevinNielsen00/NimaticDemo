# Measurement history pagination

## Backend (step 1)

Authenticated `GET /api/units/{unitId}/measurements/page?page=1&pageSize=25`
returns `items`, `page`, `pageSize`, `totalCount` and `totalPages`.
Pages are one-based; allowed sizes are 10, 25, 50 and 100. Invalid values
and offsets exceeding the supported integer range return HTTP 400. An
accessible unit with no measurements returns zero totals and empty items;
a page beyond the last page returns empty items with the actual totals.
Unknown or inaccessible units return 404. Customer telemetry redaction
and current account/ownership checks are the same as the legacy endpoint.

The count and row selection use one repeatable-read PostgreSQL snapshot
per request. Rows are ordered by `MeasuredAt DESC, Id DESC`, with only the
requested page projected into DTOs. The migration replaces the existing
measurement index with `(UnitId, MeasuredAt DESC, Id DESC)` and does not
modify measurement rows. The old array endpoint remains capped at 100
rows for compatibility, and the latest endpoint uses the same tie-breaker.

Numbered pages use offset pagination to support arbitrary page navigation.
Separate requests do not share a snapshot: new/deleted measurements can
shift offsets. Exact counts and very deep offsets may cost more on large
histories; benchmark realistic data volumes before production. Building
the replacement index can block writes during migration, so schedule it
appropriately for populated databases.

## Frontend (step 2)

Unit Details requests 25 rows initially. Numbered navigation and page-size
selection request only the chosen page, not the unit or configuration again.
The latest measurement remains separate from older pages; a full refresh
gets the newest value independently when viewing an older page. Page changes
preserve the chosen page size and changing size starts at page 1. If rows
were deleted elsewhere, a page beyond the new history length is retried at
the last available page (page 1 for an empty history). The current-page CSV
button operates on the displayed rows; the deletion dialog explicitly warns
that this is not a full backup. Navigation is disabled during requests and
live refreshes received while a request is running are deferred.

## Timestamp and live refresh optimization (step 3)

History rows and the latest timestamp are deduplicated and formatted in one
Blazor JavaScript interop call, using a single `Intl.DateTimeFormat` with the
browser's selected time zone. Status and configuration timestamps are also
batched separately (no request for empty timestamp groups). This preserves
the existing Danish date format and daylight-saving behavior.

Ordinary SignalR measurement notifications refresh the first history page
only when it is selected. On an older page, only the separately scoped latest
measurement is fetched; the older rows, their counts and current-page export
snapshot remain unchanged. A visible notice offers an explicit history
refresh. Device status and technical configuration still refresh, since
the same MQTT message may update them. Unit metadata is refreshed on manual
refresh or reconnection; live measurement REST calls independently revalidate
authorization. A missing latest measurement is disambiguated by a scoped
first-page request, which either returns empty history or fails access.
Access failures clear displayed data, transient live errors allow manual retry.
Events arriving during another operation coalesce into one pending refresh.

This reduces request/interop counts, not a measured browser latency claim.
Manual browser acceptance and a realistic-volume performance benchmark
remain outstanding. A reconnect performs a full catch-up refresh.

## CSV exports (step 4)

- **Export Current Page (CSV)** formats only the rendered page, including a
  paused older page. **Export All Data (CSV)** calls the separate authorized
  `GET /api/units/{unitId}/measurements/export?timeZone=Europe%2FCopenhagen`
  endpoint. Full export is independent of page size and number.
- The backend validates the current account and unit scope; customers never
  receive the network registration column. It reads an ordered PostgreSQL
  snapshot (`MeasuredAt DESC, Id DESC`) asynchronously and writes CSV rows
  with a bounded writer, without materializing the history into a list.
  Both exports use the selected Settings time zone, comma decimals,
  semicolon separators, CRLF and UTF-8 BOM for Danish Excel compatibility.
- The native download goes through the existing frontend origin. The
  interactive circuit holds the JWT and registers a cryptographically random
  single-use ticket, valid for 30 seconds to initiate the download. The
  browser submits only that ticket in a POST body, never JWTs in URLs. The
  frontend uses `ResponseHeadersRead` and copies the backend stream into the
  browser response; neither server buffers the complete file. Transfer
  cancellation and a ten-minute time limit terminate the request. The
  ticket registry is per frontend instance; multiple replicas would need
  sticky routing or shared coordination. The backend checks authorization
  when the export starts, not continuously during an already-started stream.
- The delete workflow offers the full export first, waits for successful
  server transfer and requires the user to confirm the file was saved.
  Cancelled/failed exports stop deletion. It is not an atomic export/delete
  transaction: a later measurement may arrive between the export snapshot
  and deletion; the confirmation explicitly warns about this. The browser
  cannot guarantee that the user actually saved a file to disk.
- The small CSV formatter is mirrored in each project's source tree to
  preserve their independent Docker build contexts. Keep both versions
  byte-identical; regression fixtures verify the same format in both.

## Acceptance and performance check (step 5, 2026-12-28)

An isolated PostgreSQL 17 fixture with 100,000 synthetic readings in one
customer-owned unit was tested via authenticated loopback HTTP. Each
variant was warmed once and then sampled nine times in alternating order.
The legacy endpoint returns 100 rows; paginated variants return 25 rows
plus exact count metadata. Timing includes response body transfer, not
browser rendering. Payload sizes are uncompressed JSON byte counts.

| Route | Median (ms) | Min–max (ms) | JSON bytes |
|---|---:|---:|---:|
| Legacy 100 | 22.05 | 20.31–31.90 | 23,703 |
| Page 1 (25) | 22.23 | 20.00–26.37 | 5,997 |
| Page 2,000 (25) | 28.65 | 27.27–33.20 | 5,990 |
| Page 4,000 (25) | 35.58 | 33.50–37.00 | 5,990 |

First-page payload fell by approximately 74.7%; median local API latency
was effectively unchanged (the new endpoint also computes an exact count).
Deep offsets cost more as expected. A separate limited timestamp/id SQL
probe confirmed PostgreSQL used the new composite index; this plan is not
a measurement of the entire API query. Browser performance remains to be
measured manually; the reduced payload and timestamp interop count are
not a claim of a particular browser speedup.

The direct CSV export and replay through the actual frontend download
service streamed 100,000 rows plus the header, 5,137,591 bytes, with equal
SHA-256 digests (about 333 ms direct and 301 ms via proxy in this one local
run; no claim that proxying improves speed). Disconnecting the reader left
all rows intact. Real JWT regression checks cover scoped history, customer
redaction, salesperson removal, and a pre-issued download ticket after
account revocation. An interrupted synthetic upstream also tests the
frontend's failure path rather than reporting a successful export.

## Remaining step

- Manual browser acceptance with 137 readings on the primary synthetic unit;
  verify the page controls, latest/history separation on MQTT events, both
  CSV downloads, time zone and the export-before-delete confirmation.
