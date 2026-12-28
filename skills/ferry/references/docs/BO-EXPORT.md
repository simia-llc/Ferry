# BOExport

This provider reads and exports evidence from Epicor Kinetic business-object services.
It uses a closed set of named read profiles, such as tasks, audit records and change history.
It keeps every returned table and field as exact typed cells and produces downloadable JSONL captures.
Use it to collect task, audit, mail, alert or change-history evidence without database access.

The provider address is `FerryBOExport/FerryPlugin_BOExport`.
It is one of the [optional evidence providers](EVIDENCE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Returns the provider descriptor and the effect of each operation. |
| `sources.list` | read | Lists the profiles with their admitted filter fields, types and orders. |
| `query` | read | Returns one page from a profile as a typed dataset. |
| `details` | read | Returns one record and its related tables by exact keys. |
| `capture.open` | ownedState | Captures the selected pages or record into an owned, immutable capture. |
| `capture.status` | read | Reports whether a capture is ready, closed or incomplete. |
| `capture.close` | ownedState | Deletes the owned capture content and keeps its closure receipt. |
| `stat` | read | Returns the length and hash of a captured file. |
| `list` | read | Lists the files in a capture. |
| `read.begin` | ownedState | Copies a captured file into a separately owned, verified reader. |
| `read.status` | read | Reports the state of a reader. |
| `read` | read | Reads a byte range from a reader. |
| `read.acquire` | read | Gives a native caller typed access to a reader's verified copy. |
| `read.close` | ownedState | Closes a reader and deletes its owned copy. |

The provider never runs a method that the caller names.
It accepts no query text, runs no business process and has no database fallback.

## Profiles

| Profile | Native route | Detail keys |
|---|---|---|
| `audit` | SysActivityLog list | `sequence` |
| `tasks` | SysTask list | `taskNum` |
| `task-messages` | SysTaskLog list for an authorized task | `taskNum` parent, paged messages |
| `email` | MailLog list | `logNum` |
| `calls` | CRMCall list | `relatedTo`, `key1`, `key2`, `key3`, `callNum` |
| `tracking` | SysActivityTracker list | List only |
| `alerts` | GlbAlert list | `alertNum` |
| `alert-errors` | AlertLog list | List only |
| `taskEvidence` | One SysTask record | `taskNum`, with optional paged messages |
| `recordHistory` | ChgLog change history | `system` (`ICE` or `ERP`), `table`, `recordId` GUID |

## Identity

Use an advertised profile and its exact native keys.
A task number given as text, such as `"007"`, names the same task as `7`.

- List selections take `profile`, positive `page` and `pageSize`, and optional `filters`.
- Each filter has `field`, `operator`, `valueType` and `valueText`.
- `order: 'newest'` works only where the catalog lists it for that profile.
- `allPages: true` follows native continuation from the selected starting page.
- `mode: 'list'` or `mode: 'details'` selects the mode explicitly.

Capture uses detail mode for `taskEvidence` and `recordHistory`, or when you select it.
Otherwise it captures list pages.
`taskEvidence` keeps every original task parameter slot, including false, zero and null values.

Output uses the `ferry.evidence.dataset/1` schema with flat `tables`, `columns` and `cells`.
Each cell keeps its observed type, exact text and null state.
Long and decimal values stay as text, and bytes stay as base64.
Empty tables stay present, and declared column types stay unknown.
A capture location is `{ captureId, representation }`, and the captured file is `dataset-jsonl`.

## Permissions

Business-object services enforce their own access rules.
The provider adds current-company checks where a profile carries a company.
Task messages require an authorized parent task and each returned message is checked against it.
A denied service call never falls back to database access.
Ferry calls services as the signed-in user and grants no rights.

Later reads of a capture recheck the source.
A native denial returns `ACCESS_DENIED`.
A parent record that a matching list confirms is gone returns `SOURCE_UNAVAILABLE`.
The owner can always close a capture.
Ordinary-user service scope has not been tested.
Test access with the intended user before you rely on it.

## Limits

- A single detail read can hold every related table in memory before export.
- Page and page-size values are positive 32-bit integers.
- No row, page or filter-count cap is imposed.
- A single page with further native pages is not a complete dataset.
- Pages read at different times do not form a transaction snapshot.
- Keep coverage and continuation fields with exported records.
- A recorded email success describes an attempt, not delivery.
- A tracking export reads the tracking settings. It does not enable tracking or change retention.
- Alert exports do not maintain or trigger alerts.
- Empty change history does not prove that no change happened.
- This provider does not retrieve a completed report output file.

## Example

```javascript
const captureId = crypto.randomUUID(); // Save this before the call.
const captured = await ferry.evidence.bo.capture({ captureId, selection: {
  profile: 'taskEvidence', taskNum: '12345',
  includeMessages: true, pageSize: 100, allPages: true
} });
if (!captured.ok) throw Object.assign(new Error(captured.error.message), captured.error);
// captured.value.artifacts holds dataset-jsonl. Read it, then close the capture.
await ferry.evidence.bo.close(captureId);
```

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
