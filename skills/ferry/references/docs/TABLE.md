# Table

Table reads rows from any table that the Epicor Kinetic BAQ engine can query.
Name a table, choose fields, add simple conditions and an order, and get typed rows back one page at a time.
You can also capture the whole selection on the server as a CSV or JSON Lines file.
Download that file with the normal verified, resumable Ferry reads.
The SDK entry point is `ferry.table`.

The address is `FerryTable/FerryPlugin_Table`.
Table is **read-only**.
It never writes, and it never writes SQL.
Every request becomes an unsaved one-table BAQ that the native query engine runs as the caller.

## When to use it

- **Ad hoc rows** from a table nobody wrote a BAQ for: parts of a type, recent transactions, a dictionary table.
- **Exports** of a filtered table to CSV or JSON Lines, captured on the server and downloaded in verified pieces.
- **Discovery** of which tables exist, with their fields, types, keys, indexes and code lists.

Use [Baq](BAQ.md) for joins, calculated fields, parameters and saved queries.
Use a specialized provider for tables that BAQ cannot reach.
Examples are [ReportStore](REPORT-STORE.md) for `Ice.CustomReportStore`, and [CustomizationStore](CUSTOMIZATIONSTORE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the provider and its operations |
| `tables.list` | read | The BAQ-queryable tables (`BAQDesignerSvc.GetTableList`), filtered by schema and name prefix. `pageSize` 0 or omitted returns all |
| `table.describe` | read | The fields of one table (type, label, format, nullability), the order key, every index with its columns, code lists and the site and territory restriction flags |
| `rows.query` | read | One page of rows. Follow `nextCursor` for the next page. `withTotal` also asks for the total row count |
| `rows.capture` | ownedState | Runs the selection and writes every row to an owned `results.csv` or `results.jsonl` |
| `capture.status` | read | Reads a capture receipt |
| `capture.close` | ownedState | Releases a capture file |
| `list`, `stat` | read | Lists and describes the file view of a capture |
| `read.begin` | ownedState | Streams a capture into a snapshot and checks its hash |
| `read`, `read.acquire`, `read.status` | read | Reads snapshot ranges and snapshot state |
| `read.close` | ownedState | Releases a snapshot |

### Listing tables

- `tables.list` takes `pageSize` (0 or absent returns all), `cursor`, `prefix` and `schema`.
- `tables.list` returns `tables` (table, tableId, schema, description, tableType), `totalTables`, `selectionDigest`, `nextCursor` and `consistency`.

The prefix matches `Schema.Table` or the bare name, ignoring case.
The catalog has one row per data table ID, and several rows can share a physical table.

## Selecting rows

A selection is `{ table, fields?, where?, orderBy? }`.

- **table** is `Schema.Table`, for example `Erp.Part` or `Ice.FileStore`. Case does not matter. A table BAQ cannot reach is `NOT_FOUND`.
- **fields** are exact field names from `table.describe`, matched without regard to case. Leave them out to get every field except binary ones. Binary fields (for example `Ice.FileStore.Content`) are returned only when named.
- **where** conditions are combined with AND:

| Operator | Meaning |
|---|---|
| `eq`, `ne`, `lt`, `le`, `gt`, `ge` | Compare one value |
| `between` | `values: [low, high]`, both ends included |
| `in`, `notIn` | `values: [...]` |
| `startsWith`, `contains`, `endsWith` | Text match. `%`, `_` and `[` in your value match literally |
| `like` | Text pattern. Your `%` and `_` are wildcards |
| `isNull`, `notNull` | No value |

Values are written as text, or as plain numbers and Booleans.
Ferry converts each one to the field type before anything runs.
It refuses a value that does not fit.
Examples are `1.5` for an integer field, `yes` for a true or false field, or a time on a date field.
Dates are `yyyy-MM-dd`.
Date-times are `yyyy-MM-ddTHH:mm:ss` with optional fractions and **no time zone**.
Kinetic stores them without one.
Pass them as text, because JavaScript `Date` objects are refused.
Binary and row-version fields cannot be filtered.
A text value that looks like an injection attempt stays a plain literal.
Unknown members, fields or operators are refused with `INVALID_REQUEST` before any execution.

- **orderBy** is a list of field names or `{ field, direction: 'asc' | 'desc' }`. Ferry then adds the order key of the table, so equal rows can never swap between pages.

The order key is the clustered unique index, else the primary key, else a unique index.
For `Erp.PartTran` that is `IX_PartTran` (Company, SysDate, SysTime, TranNum), not its `SysRowID` primary key.
The reply lists the full order used.

```js
const page = await ferry.table.query({
  table: 'Erp.Part',
  fields: ['PartNum', 'PartDescription', 'NetWeight'],
  where: [{ field: 'TypeCode', op: 'in', values: ['M', 'K'] }, { field: 'PartNum', op: 'startsWith', value: 'ST' }],
  orderBy: ['PartNum'],
  pageSize: 100
});
if (!page.ok) throw Object.assign(new Error(page.error.message), page.error);
for (const row of page.value.rows) console.log(row.PartNum, row.NetWeight);   // NetWeight is exact decimal text
// page.value.nextCursor continues the same selection; ferry.table.pages(...) iterates every page.
```

## What comes back

Rows use the exact field names.
Each column in `columns` says how its cells are written:

| Encoding | Cells |
|---|---|
| `native` | strings, 32-bit integers, Booleans |
| `decimal-string` | decimals as exact invariant text (`"12345678901234.12345678"`) |
| `int64-string` | 64-bit integers as exact text, including `SysRevID` |
| `iso-string` | date-times as ISO text with no time zone added |
| `guid-string` | GUIDs as lowercase canonical text |
| `base64` | binary fields |

Text is used where a JavaScript number would lose digits.
Captured JSON Lines files use native JSON types, like [Baq](BAQ.md) results captures.
CSV files use invariant culture, ISO dates, Base64 bytes and empty cells for null.

A `rows.query` reply also has `table`, `page`, `pageSize`, `rowCount`, `executionMs`, `selectionDigest`, `nextCursor`, `orderKey` and `consistency`.
`totalRows` appears only with `withTotal` and a positive page size.
`order` lists each field, direction and source of the full order.
Error rows from the query return `QUERY_FAILED` with the error text and correlation ID.

`table.describe` returns fields with `filterable`, `sortable` and `selectedByDefault`.
It also returns the key fields and every index with its columns (`indexFields`).
Code lists from the data dictionary come back as `{ field, code, description }` rows.
For example, Part `TypeCode` has M Manufactured, P Purchased and K Sales Kit.
If the caller cannot read the dictionary tables, `dictionaryNote` says so.
The rest is still returned.

`fieldSource` says where the fields came from, and each field also has `source`:

- `designer`: the field list of the BAQ designer, the normal case.
- `execution`: the designer has no fields for the table. Table ran one query that selects no fields and one row, and took the result column names and types.

The designer loads its list of registered tables once per application server process.
A table or view registered in the data dictionary after the server started is listed and can be queried.
It has no designer fields until the server restarts.
Fields derived from execution have SQL types inferred from the .NET types of the result.
Examples are `nvarchar`, `int`, `bit`, `datetime` and `uniqueidentifier`.
`SysRevID` bytes count as `timestamp`, and other bytes as `varbinary`.
These fields carry no labels, descriptions, code lists or "like" links.
A table that returns no columns either is `NOT_FOUND`.
A selection that ends with no fields, for example all binary and none named, is `INVALID_REQUEST`.

## Access level

This build reads level 1 only.
A request with a `level` other than 1 is refused with `INVALID_REQUEST`.

## User-defined columns

UD columns live in their own extension table, and the catalog lists it.
An example is `Erp.Part_UD`, with TableType `UD`.
Query that table for UD fields.
Joining UD fields into the base table is not built.

## Paging and consistency

- `rows.query` needs an explicit `pageSize`. `0` runs the query once and returns every row in the reply. A positive value asks for that page.
- Every page is a fresh execution. Rows can move between pages if data changes while you page, and the reply says so in `consistency`. With unchanged data, the key-completed order gives the same rows every time.
- A cursor belongs to its exact selection and page size, and any other request refuses it.
- A table with no unique index pages in caller order only. The reply warns that rows can repeat or be skipped.
- `withTotal` costs a count over the selection. On a large table that count can take far longer than a page without it. Ask for it only when you need it.
- A page larger than `pageSize` means the server ignored paging. The reply then says `one-execution` and has no cursor.

## Captures

`rows.capture` takes a UUID chosen by the caller (`captureId`), the selection, a `format` (`csv` or `jsonl`) and a `pageSize`.
It never asks for totals.
`pageSize: 0` is the fast choice.
A single execution produced the same bytes as a paged capture, with the same SHA-256, in a fraction of the time.
Paging limits how much the server returns per execution.
The cost is running the query again for every page.
The time per page grows with depth, so deep pages are slower than early ones.
Server memory for a single large execution has not been measured.

The receipt records the row count, executions, elapsed time, the full order and the columns.
It also records the file length and its SHA-256.
The receipt fields are `captureId`, `representation`, `table`, `format`, `pageSize`, `byteLength`, `sha256`, `consistency` and `rowCount`.
They continue with `executions`, `orderKey`, `elapsedMs`, `capturedAt`, `fields`, `where`, `order`, `columns` and `closed`.

A full page that matches the page before it stops the capture with `INTEGRITY`.
That stops it from paging forever, as it would with a server that ignores the page number.
A result whose consecutive pages really hold identical rows stops the same way.
Capture it with `pageSize: 0`.

The same ID with the same request returns the kept receipt without running anything again.
A different request is `CONFLICT`.
An interrupted capture is never run again under its ID.
`capture.status` says `incomplete` and returns the capture's facts, and reading it gives `CAPTURE_INCOMPLETE`.
The caller closes it and starts again with a new ID.
Close captures when done, because a closed capture gives `CAPTURE_CLOSED`.
`read.begin` streams a capture into the snapshot and checks its hash.
Nothing is held whole in memory.
`read.close` also closes an interrupted snapshot.
`capture.close` given a snapshot ID releases its copy too.

Only one call at a time can work on a capture or snapshot ID.
A second call made meanwhile gets `CONFLICT` with `retryable: true`.
Nothing ran, so send the same request again.

## Permissions

Every call runs as the signed-in caller.
The BAQ engine applies company scope and its table and field security, as it does for any BAQ the caller runs.
Ferry adds no table list or field list of its own beyond what the BAQ designer reports.
Captures live in the Sandbox `UserData` folder of the caller (`FerryTable/<company>/<id>/`).
A capture of another caller fails as `INTEGRITY`.

Denial for a caller who does not own the library has **not** been tested.

## Limits

Ferry sets no row, field, page-size or capture-size limit.
The real bounds belong to the server:

- One capture runs inside one Function call, so the request time that the server allows bounds it.
- An unpaged execution holds the whole native result in memory before Ferry writes it.
- An inline `rows.query` reply carries every row of its page through the typed boundary. Use captures for large results.

## Installation and releases

Table is built unpublished for every supported release from the same source.
It references `ICE:BO:BAQDesigner`, `ICE:BO:DynamicQuery` and Newtonsoft.Json.
It has no table references and no direct database access.
On Kinetic 2024.2 it is tested for compile, discovery and read-only use only.
The published Ferry host finds and dispatches it while it stays unpublished.
See [Installation](INSTALL.md).

## What is tested

- **Local:** composed checks against the real native contract types, and SDK tests.
- **Kinetic 2026.100, as the library owner:** install with no errors, describe, list, typed pages and cursors, and every operator family.
- **More on Kinetic 2026.100:** binary and date-time fields, paged and single-execution captures of over two million rows, and a streamed snapshot and range read.
- **Host and cleanup on Kinetic 2026.100:** dispatch through the published host, and cleanup.
- **Not tested:** other callers (security denial), Kinetic 2025.2 at runtime, and server memory for very large single executions.

## SDK

- `tables(args)` and `tablesAll(args)` list tables. `table(name)` describes one.
- `query(args)` returns one page. `pages(args)` iterates every page and refuses a repeated cursor.
- `capture({captureId, format, pageSize, ...selection})` runs a capture. `format` defaults to `'csv'`.
- `captureStatus`, `closeCapture` and `captureLocation(id)` manage a capture.
- `encodeWhere(where)` turns `in`, `notIn` and `between` lists into native rows. It refuses `Date` values.
- `restoreRows(value)` rebuilds rows from a reply.

## Example

```javascript
const page = await ferry.table.query({
  table: 'Erp.Part',
  fields: ['PartNum', 'PartDescription', 'NetWeight'],
  where: [{ field: 'PartNum', op: 'startsWith', value: 'EX' }],
  orderBy: ['PartNum'],
  pageSize: 100
});
if (!page.ok) throw Object.assign(new Error(page.error.message), page.error);
for (const row of page.value.rows) console.log(row.PartNum, row.NetWeight);
```

`page.value.nextCursor` continues the same selection.
`ferry.table.pages` iterates every page.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
