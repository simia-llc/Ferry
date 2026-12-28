# Baq

Baq gives Ferry read access to Business Activity Queries (BAQs) in Epicor Kinetic.
It lists queries and reads the definition of one query.
It exports native `.baq` archives, for one query or many in a ZIP.
It also runs a query on the server and captures its complete results as a CSV or JSON Lines file.
Captured files are downloaded through the normal verified, resumable Ferry reads.
The SDK entry point is `ferry.baq`.

The address is `FerryBaq/FerryPlugin_Baq`.
Baq is **read-only**.
It never saves, imports or deletes a query.

## When to use it

- **Backup and packaging:** export many BAQs into one ZIP with a manifest, each archive hashed.
- **Comparing environments or versions:** read definitions from two environments, or before and after an edit. Compare them with `ferry.baq.compareDefinitions`.
- **Full results:** capture the whole result of a BAQ on the server instead of one large REST reply. Then download it in verified pieces.

Designing and saving queries belongs in a query designer, such as the Kinetic BAQ Designer.
Use a designer for edits.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the provider and its operations |
| `queries.list` | read | One page of queries (`BAQDesignerSvc.GetList`), filtered by ID prefix, author, shared, system, updatable or external. `pageSize` is required, and `0` asks for the complete native list. Follow `nextCursor` for the next page |
| `query.get` | read | The designer tableset of one query (`GetByID`), unchanged, plus `sourceDigest` |
| `export.capture` | ownedState | Native export (`ExportBaq`) of one or more queries into an owned capture: `export.baq` for one query, `export.zip` for several |
| `results.capture` | ownedState | Runs a BAQ (`DynamicQuerySvc.ExecuteByID`) as the caller and writes every row to an owned `results.csv` or `results.jsonl` |
| `capture.status` | read | Reads a capture receipt |
| `capture.cancel` | ownedState | Asks a running results capture to stop before its next page |
| `capture.close` | ownedState | Releases a capture file |
| `list`, `stat` | read | Lists and describes file views of a live query or a capture |
| `read.begin` | ownedState | Freezes one file view as a snapshot |
| `read`, `read.acquire`, `read.status` | read | Reads snapshot ranges and snapshot state |
| `read.close` | ownedState | Releases a snapshot |

The native `ImportBaq`, `Update` and `DeleteByID` methods are excluded.

### Arguments

- `queries.list` takes `pageSize` (a whole number of 0 or more, required), `cursor`, `prefix`, `authorId`, `isShared`, `systemFlag`, `updatable` and `extQuery`. Flags must be JSON Booleans.
- `queries.list` returns `items`, `morePages`, `selectionDigest`, `nextCursor` and `consistency`. The cursor is bound to the selection.
- `query.get` takes `queryId`. It returns the designer tables, `sourceDigest` and `nativeSourceView`.
- `export.capture` takes `captureId` (a UUID) and `queryIds`, a nonempty list of unique IDs.
- `results.capture` takes `captureId`, `queryId`, `format` (`csv` or `jsonl`) and `pageSize`. Optional `parameters`, `maxRows` and `maxPages` follow below.
- `capture.cancel` takes `captureId`.

## How files are identified

A location names exactly one of these:

- `{ queryId, representation }` for a live query. `definition.json` is review JSON of the designer tableset. `query.baq` is a fresh native export.
- `{ captureId }` for a kept capture. The capture already knows whether it holds `export.baq`, `export.zip`, `results.csv` or `results.jsonl`.

An omitted representation means `definition.json` for a live query.
It means the same default for every view operation, `read.close` included.
`read.begin` needs a distinct `snapshotId`.
A live view is captured when `read.begin` runs, so `query.baq` runs the export then.

`queryId` is the exact ID.
A missing query, or one this user cannot read, is `NOT_FOUND`.

## Definitions and digests

`query.get` returns every designer table with the native column names.
`SysRevID` values stay exact, as decimal text.
`sourceDigest` identifies the definition.
The native service generates field-attribute rows on every read, with a new `SysRowID` and `SysRevID` 0.
Those row IDs are left out of the digest.
So two reads of an unchanged query give the same digest.

`compareDefinitions(left, right)` in the SDK compares two definitions by meaning.
It ignores stored-row IDs, revisions, company and audit stamps.
It matches subqueries by name.
By default it also ignores other generated GUIDs, such as criteria IDs.
It reports added, removed and changed rows for tables whose natural key is known.
Those are the header, subqueries, tables, fields, field attributes, criteria and parameters.
Other tables are compared as whole rows.
They report added and removed rows, but never "changed".

The result is `{same, tables:[{table, added, removed, changed:[{key, fields:[{field, left, right}]}]}]}`.
Pass `{ignoreGeneratedIds: false}` as the third argument to compare generated GUIDs too.

## Native exports

Ferry passes the `ExportBaq` bytes through unchanged.
It never opens, decrypts or rebuilds an archive.
Two exports of the same query produce different bytes.
So an archive hash identifies one export, not a query version.
Compare definitions to compare queries.

A bulk export continues past a query that fails, for example a query this user cannot see.
The receipt records the outcome, size, hash and native log of each query.
So does `manifest.json` inside the ZIP.
If no selected query exports, the capture fails with `EXPORT_FAILED`.
In a ZIP, each query is an entry named after its ID.
A clash of sanitized names adds a `~2` suffix.

## Results captures

- **Regular and updatable BAQs** both run. Running an updatable BAQ also runs its `GetList` BPM directives as the caller. That is what running it in Kinetic does. The receipt field `updatable` says which kind ran. Saving rows (`Update`, custom actions) is not part of this provider.
- **Parameters** are passed as `{ parameterId: value }`. Values travel as text, as native execution parameters do. An unknown parameter is refused before the capture starts.
- **Paging:** `pageSize: 0` runs the query once. A positive `pageSize` runs one execution per page and asks for the total.
- **Moving rows:** every page is a fresh execution, so rows can move between pages if data changes. The receipt then says `paged-executions` and reports `totalsChanged` when the native total moved.
- **Ignored paging:** if the server ignores the page size and returns everything, Ferry records `one-execution` and stops.
- **Repeated pages:** a full page that matches the page before it stops the capture with `INTEGRITY`. That is what a server that ignores the page number would return. A query whose consecutive pages really hold identical rows stops the same way. Capture it with `pageSize: 0`.
- **Row and page limits (optional):** `maxRows` stops writing once that many rows are in the file. `maxPages` stops after that many executions. Both are whole numbers from 1. There is no default, so leave them out to capture the whole result.
- **Stop reason:** every results receipt has `truncated` and `stopReason` (`complete`, `maxRows`, `maxPages` or `cancelled`). `truncated: true` means Ferry stopped before it knew the result was complete.
- **Limits that fit:** a limit that the whole result fits inside is not a cut. When paging, `reportedTotalRows` shows how many rows the server had.
- **Bounded server work:** `maxRows` with `pageSize: 0` still makes the server build the whole result once. Pair it with a positive `pageSize` to bound the server work too.
- **Request identity:** a limit is part of the request, so the same ID with a different limit is `CONFLICT`.
- **Cancel:** `capture.cancel` asks a running results capture to stop. The server cannot interrupt a query that is already running. So the capture finishes that page, stops before the next one, and keeps its rows (`stopReason: cancelled`, `truncated: true`).
- **Cancel phases:** the reply `phase` is `running` (cancel requested), or `complete` or `closed` (nothing to cancel). It is `incomplete` for an interrupted capture, which you should close. It is `not-admitted` when no capture has started under that ID yet. A capture reads its query first, so call again shortly.
- **Who can cancel:** only the caller who started a capture can cancel it.
- **Whole numbers:** `pageSize`, `maxRows`, `maxPages` and the `length` of a read must be whole numbers. `25.0` is accepted. `10.6` or the text `"25"` is refused, never rounded.
- **Formats:** CSV has a header row, invariant-culture numbers, ISO dates, Base64 for bytes and an empty cell for null. Values follow RFC 4180 quoting. JSON Lines has one object per row with native types and nulls. Column names and .NET types are in the receipt.
- **Query errors:** error rows from the query end the capture with `QUERY_FAILED`, and the capture is incomplete.
- **Receipt facts:** the receipt records the `sourceDigest` of the query at capture time, the row count and the number of executions. It also records the file length and its SHA-256.

## Receipts

Both kinds of capture return a receipt with these fields:

- `captureId`, `facts`, `representation`, `byteLength`, `sha256`, `consistency` and `sourceDigest`.
- `rowCount`, `reportedTotalRows`, `executions`, `totalsChanged`, `truncated` and `stopReason`.
- `columns` (name and type), `outcomes` (one per exported query) and `closed`.

`truncated` and `stopReason` are null for exports.
They are also null for results captures made by older builds.
`consistency` is `one-execution`, `one-page` or `paged-executions` with details.

## Permissions

Every call runs as the signed-in caller.
Kinetic BAQ security decides which queries they can list, read, export and run.
Baq adds no rule of its own.
Captures are stored in the Sandbox `UserData` folder of that caller.
A capture of another caller fails as `INTEGRITY`.

## Interruptions and cleanup

Each capture uses a UUID chosen by the caller.
Calling again with the same ID and request returns the kept receipt.
It does not export or run anything again.
The same ID with a different request is `CONFLICT`.

If a capture is interrupted after it started, its ID is never run again.
`capture.status` reports `incomplete`, and reading it gives `CAPTURE_INCOMPLETE`.
The caller closes it and starts again with a new ID.
Close captures and read snapshots when done.
A closed capture cannot be reopened, and reading it gives `CAPTURE_CLOSED`.
`read.close` also closes an interrupted snapshot.
`capture.close` given a snapshot ID releases its copy too.

Only one call at a time can work on a capture or snapshot ID.
A second call made meanwhile gets `CONFLICT` with `retryable: true`.
Nothing ran, so send the same request again.

## Limits

Ferry sets no size, row or query-count limit.
A caller can choose `maxRows` or `maxPages` for one capture.
The real limits belong to the server.
One capture runs inside one Function call.
So the request time and memory that the server allows bound very large exports or results.
Those boundaries have not been measured.
A single export of a typical query is small and fast.
Results are written to the file as each page arrives.
A single unpaged execution holds the whole native result in server memory.

## Installation and releases

Baq is built unpublished for every supported release.
It references `ICE:BO:BAQDesigner`, `ICE:BO:DynamicQuery`, Newtonsoft.Json and System.IO.Compression.
On Kinetic 2024.2 it is tested for compile, discovery and read-only use only.
The published Ferry host finds and dispatches it while it stays unpublished.
See [Installation](INSTALL.md).

## What is tested

- **Local:** composed checks against the real native contract types, and SDK tests.
- **Kinetic 2026.100, as the library owner:** install with no compile errors or warnings, listing and cursor, and definition with a stable digest.
- **Exports on Kinetic 2026.100:** bulk export with a missing query recorded, and a snapshot and range read of the ZIP.
- **Results on Kinetic 2026.100:** paged CSV over several executions, single-execution JSON Lines, and dispatch through the published host.
- **Cleanup on Kinetic 2026.100:** close of every capture.
- **Not tested:** other callers (native security decides), Kinetic 2025.2 at runtime, and large results or exports.

## Example

```javascript
const captureId = crypto.randomUUID();
const downloadId = crypto.randomUUID();
await saveRecoveryIds({ captureId, downloadId }); // Keep both IDs until the capture is closed.

const captured = await ferry.baq.captureResults({ captureId, queryId: 'ExampleQuery', format: 'csv', pageSize: 0 });
if (!captured.ok) throw Object.assign(new Error(captured.error.message), captured.error);
if (captured.value.truncated) console.warn('The capture stopped early:', captured.value.stopReason);

const received = await ferry.download({
  requestId: downloadId,
  source: ferry.baq.captureLocation(captureId),
  sink,
  requestedChunkBytes: 1048576
});
if (!received.ok) throw Object.assign(new Error(received.error.message), received.error); // The capture stays open.
if (received.value.sha256 !== captured.value.sha256 || received.value.byteLength !== captured.value.byteLength)
  throw new Error('The downloaded file differs from the capture receipt');

const closed = await ferry.baq.closeCapture(captureId); // Close only after a verified download.
if (!closed.ok) throw Object.assign(new Error(closed.error.message), closed.error);
```

The application supplies `sink`, which receives the verified bytes, and `saveRecoveryIds`, which stores the IDs.
Close the capture only after the download is verified.
A failed download keeps the capture, so the same download ID can resume it.
The facade methods throw or reject with a `TypeError` for malformed arguments, before any call.
Other SDK calls are `queries`, `queriesAll`, `query`, `exportQueries`, `cancelCapture`, `captureStatus`, `location` and `captureLocation`.

See all [providers](PROVIDERS.md) and the [SDK guide](SDK.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
