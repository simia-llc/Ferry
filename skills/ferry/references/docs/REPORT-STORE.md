# ReportStore

ReportStore (`FerryReportStore/FerryPlugin_ReportStore`) reads the **current custom report store** in Epicor Kinetic.
The store holds one row per published print program.
Each row holds the bundle that Kinetic deploys to the report server, and the hash of that bundle.
ReportStore is read-only.
The SDK entry point is `ferry.reportStore`.

Use it to answer two questions that the [Reports](REPORTS.md) provider cannot:

- What exactly is published right now, and when was it last changed?
- Does the report server still hold what the store would deploy? If not, Kinetic redeploys the stored bundle over it the next time the report is rendered or copied.

## Why a separate library

The store table (`Ice.CustomReportStore`) is not in the BAQ catalog, and no service lists it.
The only way to read it without SQL is a typed database query inside a Function.
That needs read-only database access and a table reference.
The Reports library deliberately has neither.
Keeping the store reader separate means Reports needs no database access at all.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | The operations and scope of the provider |
| `store.list` | read | Store rows in this tenant, optionally under a `prefix`. The prefix is a display path such as `reports/CustomReports/MyFolder`. `pageSize` 0 or omitted returns everything. Otherwise follow `nextCursor` |
| `store.get` | read | One row by display path (`printProgram`) or by its exact stored path (`storedPrintProgram`) |
| `drift.check` | read | Compares the stored hash of the row with a report-server hash that you supply (`reportHash`) |

Each row has these fields:

- `printProgram` (the display path) and `storedPrintProgram` (the stored full path).
- `contentHash` and `hashFormat` (`hex-sha256`, `base64-sha256`, `other` or `none`).
- `contentLength`, the size of the bundle.
- `createdBy`, `createdOn`, `modifiedBy` and `modifiedOn`.

The bundle itself is the newest history version.
Read it with the Reports `history.get` operation.

`store.list` returns `items`, `nextCursor`, `tenant` and `consistency`.
It pages by stored path in database order.
`store.get` returns the row and a note about its content.
A path with no row returns `NOT_FOUND`.

## Checking drift

`drift.check` needs the hash of the report server.
The Reports `layouts.resolve` operation calculates it exactly as the native service does.
The SDK `ferry.reportStore.drift({ reports: ferry.reports, printProgram })` does both steps.
A print program that spans several folders needs `folder` named, or the SDK returns `INVALID_REQUEST`.
If the layouts cannot be resolved completely, the SDK returns `LAYOUT_UNAVAILABLE`.

`drift.check` returns `printProgram`, `storedPrintProgram`, `storedContentHash`, `hashFormat`, `reportHash`, `inSync` and `meaning`.
`inSync` is true only for a `hex-sha256` stored hash that equals the report-server hash, ignoring case.

- **`inSync: true`:** the report server holds what the store would deploy.
- **`inSync: false`:** Kinetic will redeploy the stored bundle on the next render or copy.
- **Web route:** a layout published through the Kinetic web route is always out of step. The report server keeps a reformatted copy, while the store keeps the bytes that were sent.
- **`hashFormat: base64-sha256`:** a row written by the classic import (`ImportCustomSsrsReports`). Its hash can never match, so the report is redeployed every time.

## Several report roots

A tenant can have store rows under more than one report root.
Copies of a database can leave rows under old roots beside the current one.
When a display path matches more than one row, `store.get` and `drift.check` fail with `AMBIGUOUS`.
The error lists the stored paths.
Pass the one you mean as `storedPrintProgram`.

## Scope and permissions

Rows are limited to the custom report paths of the signed-in tenant.
In the cloud that is `/reports/CustomReports/Tenants/<tenant>/`.
Without a tenant it is `/reports/CustomReports/`.
Without a tenant, paths under `/reports/CustomReports/Tenants/` are excluded too.
Rows of other tenants in the same table are never returned.

**ReportStore reads the database table directly, not through a native service.**
So business-object security does not apply to what it returns.
Native security decides only who may call the Function.
Any caller allowed to run it sees every store row in the tenant scope.
Those rows are metadata only: paths, hashes, sizes and who changed them.
Bundle content is never returned.
Reports `history.get` reads the content through the native service.

## Installation and releases

ReportStore is built unpublished for every supported release.
The library has read-only database access and one read-only table reference, `ICE.CustomReportStore`.
It also references Newtonsoft.Json.
On Kinetic 2025.2 and 2024.2 it also references `EntityFramework.SqlServer.dll`.
Those releases read the bundle length with SQL `DATALENGTH`.
The published Ferry host dispatches ReportStore while it stays unpublished.
See [Installation](INSTALL.md).

## What is tested

- **Kinetic 2026.100:** the typed query compiles and runs, and the package installs with no errors.
- **More on Kinetic 2026.100:** listing and paging, the tenant scope, the ambiguous case, and drift in both directions.
- **Kinetic 2024.2 and 2025.2:** every operation runs: listing with a prefix and a followed cursor, both kinds of `store.get`, `NOT_FOUND`, `AMBIGUOUS` and `drift.check`.
- **Same on every release:** the descriptor is identical on all three releases.
- **Not tested:** other users, and on-premises paths without a tenant.

## Limits

- The provider needs database access set to read-only and one read-only table reference.
- It never writes, publishes or deletes.
- It returns no bundle bytes.
- On Kinetic 2024.2 and 2025.2, `drift.check` has been seen returning only `inSync: false`. The test systems held only Base64 rows, which never match.
- On-premises paths without a tenant have not been tested.

## Example

```javascript
const result = await ferry.reportStore.drift({
  reports: ferry.reports, printProgram: 'reports/CustomReports/ExampleReport'
});
if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
console.log(result.value.inSync, result.value.meaning);
```

The SDK also offers `list`, `get` and `driftCheck`.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
