# SSRS report history

This provider captures the signed-in user's report history from Epicor Kinetic.
It reads that history through the native Report Monitor and System Task services.
It does not query a report-server database.
It needs no database login, external connector or report-server address.
Use it to see which reports ran, with their format, status and recorded start and end times.

The provider address is `FerrySsrs/FerryPlugin_Ssrs`.
The source contract is `ferry.epicor.report-history/1`.
It is one of the [optional evidence providers](EVIDENCE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Returns the provider descriptor and the effect of each operation. |
| `sources.list` | read | Lists the report-history source and its current source revision. |
| `capture.open` | ownedState | Captures the selected report history into an owned, immutable capture. |
| `capture.status` | read | Reports whether a capture is ready, closed or incomplete. |
| `capture.close` | ownedState | Deletes the owned capture content and keeps its closure receipt. |
| `query` | read | Returns a page of captured report records. |
| `details` | read | Returns one captured record by its exact ordinal. |
| `stat` | read | Returns the length and hash of a captured file. |
| `list` | read | Lists the files in a capture. |
| `read.begin` | ownedState | Copies a captured file into a separately owned, verified reader. |
| `read.status` | read | Reports the state of a reader. |
| `read` | read | Reads a byte range from a reader. |
| `read.acquire` | read | Gives a native caller typed access to a reader's verified copy. |
| `read.close` | ownedState | Closes a reader and deletes its owned copy. |

The provider does not publish, rename or delete source records.

## Identity

A capture location is `{ captureId, representation }`.
The captured file representation is `dataset-jsonl`.
A reader also needs its own `snapshotId`.
A captured record is identified by its capture and a one-based ordinal in exact decimal text.

- `capture.open` takes `profile: 'reportHistory'`, `sourceId`, `sourceRevision` and a positive `pageSize`.
- Optional filters are `taskNum`, `format`, `status`, an inclusive `from` and an exclusive `to`.
- `query` takes `profile: 'capturedReports'`, `captureId`, `startOrdinal` and `pageSize`.
- `details` takes `profile: 'capturedReport'`, `captureId` and `ordinal`.

Create the capture and reader IDs yourself, and save them before each call.
Repeating a capture ID with the same selection returns the original receipt.
A different selection under the same ID returns `CONFLICT`.
Pass task numbers and ordinals above the JavaScript safe integer range as decimal strings.

Date bounds use recorded calendar text such as `2026-01-01T08:00:00.123`, with no time zone.
The Epicor service compares them with three fraction digits.
A bound with more digits rounds up to the next millisecond.
So `from` stays inclusive and `to` stays exclusive at that precision.

Queries page the completed capture.
Follow `nextOrdinal` until it is null.
Records, Tables, Columns and Cells are separate typed tables, linked by the exact ordinal.
Missing fields, nulls and zero values stay distinct.
The exported JSONL holds each complete projected record.

## Lifetimes and recovery

- A capture has an immutable content hash and a checked ordinal index.
- An interrupted capture stays incomplete. Inspect and close it under its original ID.
- A reader owns its own bytes and can outlive its capture. Native authorization still applies to it.
- Close readers separately. Closing deletes the owned payload and keeps the ownership and closure receipts.
- Captures and readers are isolated by deployment and by the tenant, company and user session.
- A source revision is meaningful only inside its deployment. Do not treat it as a global server ID.

The full report-data GUID is provenance only.
It is neither permission nor a proven match to a report-server execution.

## Permissions

Only the signed-in user's reports in the current company are selected.
Administrator rights do not widen that selection.
The provider checks native Report Monitor access first.
It then reads each task and checks its company and submitting user.

Every later read of a capture checks the report and task again.
A report that is no longer accessible returns `ACCESS_DENIED`.
A report row that the Epicor service has purged returns `SOURCE_UNAVAILABLE`.
A task purged after capture does not block access, because the report row still carries the caller scope.
The owner can always close a capture.

The provider Function must be enabled and mapped to the company.
Keep its library unpublished, because the published Ferry host dispatches it.
Ferry calls services as the signed-in user and grants no rights.

## Installation and testing

Build it with `--include-evidence`, as described in [Installation](INSTALL.md).
It needs Ferry, Silica and Newtonsoft.Json, plus the Report Monitor and System Task service references.
Database access is none, and it has no table references.

- **Every supported release:** the package installs and its source reads back.
- **Administrator:** capture, query, read and cleanup work on every release.
- **Ordinary users:** discovery, their own captures and refusal of other users' captures work.
- **Not tested:** ordinary users in a cloud tenant.
- **Not offered:** individual report-server phase timings, on any release.

## Limits

- This is report history, not a report-server execution log.
- It has no separate data-fetch, processing or rendering times, and no output byte counts.
- `RecordedJobIntervalMsText` is the difference between recorded task timestamps. It is not rendering time.
- The time zone and daylight-saving meaning of recorded times are unknown.
- A purged task leaves its report row captured with association `task-record-unavailable` and no duration.
- The projection excludes recipients, business parameters and report bytes.
- A report row without a valid native row GUID stops the capture before any content is written.
- An empty result does not prove that no reports ran. History may have been purged.
- A status value does not prove printing, email delivery or business acceptance.

A capture visits live native pages, so it is not a transactional snapshot.
Capture holds one native page and one record in memory at a time.
A query holds the requested page.
Each later read rescans and rehashes the capture and rechecks every report, so cost grows with capture size.
Choose a useful date or task range to control that cost.
There is no total-row or time cap.
Page numbers and sizes are positive 32-bit integers, and file offsets and ordinals are 64-bit integers.
These are representation limits, not performance promises.

## Example

```javascript
const history = ferry.evidence.provider('FerrySsrs/FerryPlugin_Ssrs');
const found = await history.catalog();
if (!found.ok) throw Object.assign(new Error(found.error.message), found.error);
const source = found.value.sources.find(s => s.sourceId === 'epicor-own-report-history');

const captureId = crypto.randomUUID(); // Save this before the call.
const saved = await history.capture({ captureId, selection: {
  profile: 'reportHistory', sourceId: source.sourceId,
  sourceRevision: source.sourceRevision, pageSize: 100,
  from: '2026-01-01T00:00:00', to: '2026-02-01T00:00:00'
} });
if (!saved.ok) throw Object.assign(new Error(saved.error.message), saved.error);

const page = await history.query({ profile: 'capturedReports', captureId,
  startOrdinal: '1', pageSize: 100 });
// Follow nextOrdinal until it is null, then close the capture.
await history.close(captureId);
```

Read the [examples](EXAMPLES.md) for a complete report-history workflow.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
