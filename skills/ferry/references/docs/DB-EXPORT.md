# DbExport

This provider exports explicitly scoped projections of Epicor Kinetic change history and recorded activity.
It reads mapped database entities with read-only access.
Use it to export company change history and recorded activity, such as report run aggregates.
It does not replace a business-object route or its row security.
Because it reads tables directly, it applies the native service security of the matching service itself.
Change history needs access to `BO.ChgLog` and `BO.ChgLog.GetRows`.
Activity needs `BO.SysActivityLog` and `BO.SysActivityLog.GetRows`.
A caller Epicor would refuse gets `ACCESS_DENIED`. `describe` and `sources.list` stay open.

The provider address is `FerryDbExport/FerryPlugin_DbExport`.
It is one of the [optional evidence providers](EVIDENCE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Returns the provider descriptor and the effect of each operation. |
| `sources.list` | read | Lists the supported profiles and their selection fields. |
| `query` | read | Returns one page from a profile as a typed dataset. |
| `details` | read | Returns detail rows for one exact activity parent. |
| `capture.open` | ownedState | Captures the selected pages into an owned, immutable capture. |
| `capture.status` | read | Reports whether a capture is ready, closed or incomplete. |
| `capture.close` | ownedState | Deletes the owned capture content and keeps its closure receipt. |
| `stat` | read | Returns the length and hash of a captured file. |
| `list` | read | Lists the files in a capture. |
| `read.begin` | ownedState | Copies a captured file into a separately owned, verified reader. |
| `read.status` | read | Reports the state of a reader. |
| `read` | read | Reads a byte range from a reader. |
| `read.acquire` | read | Gives a native caller typed access to a reader's verified copy. |
| `read.close` | ownedState | Closes a reader and deletes its owned copy. |

The provider accepts no SQL, no entity names and no setting changes.
It does not turn on logging.

## Profiles

| Profile | Selection and result |
|---|---|
| `changeTables` | Sorted distinct table names from current-company change history |
| `changeHistory` | Current-company change rows, filtered by optional `table`, `userId`, `recordKeys`, `from`, `to` and `text` |
| `activity` | Current-company activity for an `activityType`, ordered by `recent`, `count` or `runtime`, with optional `text` |
| `activityDetails` | Detail rows for one exact `activityType`, `activitySeq` and `activityId` parent, with optional rendering aggregates |

## Identity

Use the advertised profile and exact company or parent keys.
Every selection takes positive `page` and `pageSize` values.
`allPages: true` captures every remaining page.
A partial selection keeps `hasMore`.
Returned key spelling is preserved.
A capture location is `{ captureId, representation }`, and the captured file is `dataset-jsonl`.

Output uses the `ferry.evidence.dataset/1` schema with exact typed cells.
The raw change-history row version stays as base64 binary.
`rowversionDecimalText` gives the same value as exact unsigned decimal text.
Dates keep their native calendar time.
Original log text stays as recorded, and any interpretation is a separate derivative.

## Permissions

Function database rights govern this route.
Database access does not inherit business-object row security.
The provider adds explicit current-company predicates to every projection.
Activity details first prove one exact parent for the company, type, sequence and ID.
An ambiguous or mismatched parent returns `ACCESS_DENIED`, and the provider never guesses a child selection.
A parent that no longer exists returns `SOURCE_UNAVAILABLE`.
Later reads of a capture repeat the parent checks.
The owner can always close a capture.
Ferry calls services as the signed-in user and grants no rights.

The library uses read-only mapped access to `ICE.ChgLog`, `ICE.SysActivity`, `ICE.SysActivityDetail` and `ICE.SysActivityReportRender`.

## Limits

- Paging uses a native 32-bit offset. An offset beyond that range fails as a representation error.
- That offset bound is not a limit on the number of source rows.
- Text equality and ordering follow the database collation.
- List, parent and detail reads are separate live observations, so data can change between calls.
- A completed capture does not certify transaction-wide membership.
- Report your page coverage and continuation before you call an export complete.

Rendering aggregates apply only to report activity, type `6`.
Their times are in milliseconds and their sizes are in kilobytes.
Minimum, average and maximum values are recorded aggregates, not individual runs.
The Kinetic 2024.2 package has no rendering entity, so it reports `renderingSupported: false`.
A rendering request there returns `UNSUPPORTED_OPERATION`, and activity details still work.
Populated rendering detail has not been tested.
For report history without database access, use [SSRS report history](SSRS.md).

## Example

```javascript
const result = await ferry.evidence.db.detail({ profile: 'activityDetails',
  activityType: 6, activitySeq: 1001, activityId: 'ExampleReport',
  page: 1, pageSize: 100, includeRendering: true });
if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
const typed = ferry.evidence.dataset(result.value);
```

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
