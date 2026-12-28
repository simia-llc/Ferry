# Reports

Reports moves report definitions in Epicor Kinetic.
It reads and writes these definitions:

- report styles
- Report Data Definitions (RDDs)
- SSRS layouts (RDL files), including their subreports
- custom report store history
- structured output definitions
- electronic interfaces (EIs)

It also exports any mix of these into one package.
The SDK entry point is `ferry.reports`.
The address is `FerryReports/FerryPlugin_Reports`.

## When to use it

- **Backup and transfer:** export styles with their RDDs, layouts, images, structured output and EIs into one package. Each item is hashed.
- **Moving a report between environments or companies:** stage the files of the package, then publish or import them with recorded receipts.
- **Knowing what the server will do:** find missing layouts, mixed RDDs and folder hashes before a render overwrites anything.

Rendering reports is not part of this provider.
Use [Ssrs](SSRS.md) or [SystemMonitor](SYSTEM-MONITOR.md) for report output.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the provider, its operations and each native method it never calls |
| `styles.list` | read | Lists report styles and splits each print program into its layout paths |
| `style.get` | read | Reads one style as the native export returns it |
| `rdds.list`, `rdd.get` | read | Lists RDDs and reads one RDD as unchanged native export XML |
| `rdl.get` | read | Reads the size, hash and byte-order mark of one layout |
| `layouts.resolve` | read | Finds the main and subreport layouts of a style, with a folder hash for each folder |
| `history.list`, `history.get` | read | Lists and reads versions in the custom report store history |
| `structuredOutputs.list`, `structuredOutput.get` | read | Lists and reads structured output definitions |
| `eis.list`, `ei.get` | read | Lists electronic interfaces and summarizes one export |
| `export.capture` | ownedState | Writes a mix of styles, RDDs, layouts, images, structured output and EIs to one owned ZIP |
| `capture.status` | read | Reads a capture receipt |
| `capture.close` | ownedState | Releases a capture file |
| `input.begin`, `input.write`, `input.seal`, `input.close` | ownedState | Stages files in verified chunks before a write |
| `input.status` | read | Reports the state of a staged input |
| `rdl.publish` | nativeMutation | Publishes layouts to the report server and the report store together |
| `history.restore` | nativeMutation | Republishes a stored history version |
| `rdd.import` | nativeMutation | Imports an RDD, optionally under a new ID |
| `style.import` | nativeMutation | Imports a style and its images, optionally under another style number |
| `style.copy` | nativeMutation | Copies a style with its layouts into a new folder |
| `structuredOutput.import` | nativeMutation | Creates a structured output definition |
| `ei.import` | nativeMutation | Imports an electronic interface export |
| `operation.status` | read | Reads a write receipt |
| `operation.reconcile` | ownedState | Reads the target back and updates the stored receipt |
| `operation.close` | ownedState | Closes a settled receipt |
| `list`, `stat` | read | Lists and describes file views of layouts, RDDs, styles, history versions, EIs and captures |
| `read.begin` | ownedState | Freezes one file view as a snapshot |
| `read`, `read.acquire`, `read.status` | read | Reads snapshot ranges and snapshot state |
| `read.close` | ownedState | Releases a snapshot |

## How stored layouts behave, and why it matters

Kinetic keeps its own copy of every custom layout package in a hidden table, the custom report store.
Before a report renders, the server compares that copy with the report server.
Some native "export" and "download" methods do the same.
**If the two differ, the server puts its stored copy back** and resets the data sources of the layouts.
A layout changed only on the report server is therefore silently lost.

Reports works with this behavior:

- **Layouts are read only with `ExportSsrsRdl`.** That method reads the report server and never redeploys anything.
- **Layouts are written only with `ExtractAndUploadReportsZip`.** That is the one native method that updates the report server and the store together. So nothing is reverted later.
- **Methods that redeploy or bypass the store are never called.** These are `ExportSsrsReports`, `PrepareZipWithSsrsReports`, `ImportSsrsRdl`, `ImportSsrsReports` and `ImportCustomSsrsReports`. `schema.describe` lists each one with the reason.

`ImportZippedReports`, `RestoreReportFromHistory`, `DeleteCustomReport` and rendering are excluded as well.

## Identity

Use the exact identities that each read returns.
A style is its report ID plus style number.
An RDD is its report definition ID.
A layout is its report path.
A history version needs the stored path that `history.list` returns, plus the version number.

File views use these locations:

| Location | File |
|---|---|
| `{ captureId }` | `package.zip` |
| `{ kind: 'rdl', path }` | `layout.rdl` |
| `{ kind: 'rdd', rptDefId }` | `rdd.xml` |
| `{ kind: 'style', reportId, styleNum }` | `style.json` |
| `{ kind: 'history', printProgram, version }` | `bundle.zip` (stored full path) |
| `{ kind: 'ei', eftHeadUid }` | `ei.xml` |

The SDK builds locations with `styleLocation`, `rddLocation`, `layoutLocation`, `historyLocation`, `eiLocation` and `captureLocation`.
`read.begin` streams into the snapshot file and needs a distinct `snapshotId`.
For current server content, `list` and `stat` hash the streamed content as its revision without keeping it.
Every write takes an `operationId`.
Store it before you send the write.

## Reading

| Operation | What it does |
|---|---|
| `styles.list` | All report styles, or a filtered set, in one native query. `PrintProgram` is split into its layout paths. BarTender label paths are marked as external templates. `pageSize: 0` returns everything. Filters are `reportIdPrefix`, `rptTypeId` and `customOnly` |
| `style.get` | One style as the native `ExportReportStyle` returns it: report, style, printers, images, routing rule and components. It adds `Paths` and `sourceDigest` |
| `rdds.list`, `rdd.get` | RDD listing, and one RDD as the native export XML, unchanged |
| `rdl.get` | Facts about one layout: size, hash and byte-order mark. Read the bytes through the `rdl` location. A layout that cannot be exported returns `LAYOUT_UNAVAILABLE` |
| `layouts.resolve` | The main and subreport layouts of a style, each with a status: `exported`, `missing-layout` or `failed`. It also returns the hash of each folder, calculated the native way |
| `history.list`, `history.get` | Versions in the custom report store history. `history.list` takes the display path. `history.get` needs the stored full path that a list row returns |
| `structuredOutputs.list`, `structuredOutput.get` | Structured output definitions |
| `eis.list`, `ei.get` | Electronic interfaces (bank and payment file programs). `ei.get` returns a summary: tables, row counts and binary size. Read the export itself through the `ei` location |

`history.get` answers `NOT_FOUND` only when the history listing confirms the version is absent.
Any other native failure is returned as the native service reported it.
`style.get` answers `NOT_FOUND` only when a style query confirms that the style is absent.
`rdd.get` answers `NOT_FOUND` when the RDD does not exist.

An EI export can be very large, because the native export includes a large shared `Sources` table.
So Ferry streams it to a file and never holds it in memory.

`layouts.resolve` follows relative subreport names against the folder of the main layout.
It does not follow absolute names.
Its folder hash covers the resolved layouts only.
The native service hashes the whole SSRS folder.

### Mixed RDDs

A custom RDD whose rows still include some marked as system rows is reported with `containsSystemRows: true` and a count.
The XML is shipped unchanged.
The native import keeps those rows.
Copying an RDD natively never creates them, so the native export is the faithful copy.

### Missing layouts

A style can point at a layout the report server no longer has.
Reports records it per path and carries on.
It does not fail the whole style.

## Export packages

`export.capture` writes one ZIP (`reports-package/1`):

| Entry | Content |
|---|---|
| `manifest.json` | every selected item with its status, size, SHA-256, and mixed-RDD and folder-hash facts |
| `styles/<ReportID>/<StyleNum>.json` | the style tableset, which `style.import` reads |
| `images/<ReportID>/<StyleNum>.xml` | style images as DataSet XML with its schema (keeps byte columns) |
| `rdd/<RptDefID>.xml` | the native RDD export, unchanged |
| `reports/<path>.rdl` | each layout exactly as the report server holds it, byte-order mark included |
| `structured-output/<ID>.json`, `ei/<UID>.xml` | structured output and EI exports |

- **Selection:** pass `styles` (report ID and style number), `rdds`, `paths`, `structuredOutputs` and `eis`, in any mix.
- **What a style pulls in:** a style also brings its RDD (`includeRdd`, on by default). It brings its layouts and subreports too (`includeLayouts`, on by default). Images are included only with `includeImages`.
- **Failures:** one failed item is recorded and the rest continue. If nothing exports, the capture fails.
- **Repeatable bytes:** entries are in name order with a fixed timestamp. So exporting the same content twice gives the same bytes.
- **Item status:** each item reports `exported`, `duplicate`, `missing-layout`, `not-found`, `failed`, `external` or `hashed`.
- **Replays:** the same capture ID with the same facts returns the kept receipt. Different facts are `CONFLICT`.
- **Interruptions:** an interrupted capture gives `CAPTURE_INCOMPLETE`, and a closed one gives `CAPTURE_CLOSED`.
- **Busy IDs:** while another call uses the same ID, the call answers a retryable `CONFLICT` and changes nothing. An unknown ID is `NOT_FOUND`.

## Writing

Every write takes an `operationId` (a UUID).
Files are staged first with `input.begin`, `input.write` and `input.seal`.
The SDK `stageInput` does this.
Repeating the same request with the same `operationId` returns the stored receipt and never writes twice.
That holds even after its input was closed.
The same ID with different facts is `CONFLICT`.
If a write fails after it started, the result is **uncertain**.
Run `operation.reconcile` before you try anything else.
It reads the target back and updates the stored receipt.
Each receipt also returns `before`: what was there when the write was admitted.

The receipt `verification` says how sure the readback is:

- `verified`: the readback shows the change.
- `store-unconfirmed`, `unconfirmed`: the target is there, but the readback cannot show that this write changed it.
- `missing`, `differs`, `ambiguous`: the target is absent, different, or matched more than once.
- `not-observed`: the readback itself failed. The receipt is still saved, with the failure as an observation. Run `operation.reconcile` later.
- `not-copied`: a style copy was refused because of conflicts.

The receipt `phase` is `applied`, `uncertain` or `refused`.

| Operation | Effect | Checked afterwards by |
|---|---|---|
| `rdl.publish` | Publishes a ZIP of `reports/CustomReports/...rdl` entries, or one RDL with its `path`, through `ExtractAndUploadReportsZip`. Subreports that the layouts use but the bundle lacks are added from the report server unchanged. The receipt lists them. Each publish adds a history version. | Every layout exists, and the store has a new history version whose hash equals the hash of what was sent. If the history could not be read before the publish, it is never `verified`. |
| `history.restore` | Republishes a stored history version. Versions without a `reports/` folder are refused with `HISTORY_FLAT_BUNDLE`, because the native service cannot restore those either. | As `rdl.publish` |
| `rdd.import` | Imports the XML of an RDD (`ImportReport`), optionally under a new ID (`targetRptDefId`). A system RDD header is refused. So is a target ID that already holds a system RDD. | Row counts per table |
| `style.import` | Imports a style (`ImportReportStyle`), optionally under another style number, plus its images. `allCompanies` must be stated. More than one routing rule is refused before anything is sent. The native import replaces a style that already has that number. The receipt says whether one existed. | Reading the style back. A replaced style must differ from its state at admission, otherwise `unconfirmed`. |
| `style.copy` | The native "copy style with layouts" into a new folder. If modified layouts already exist there, nothing is copied unless `overwrite` is set. | Finding the new style number |
| `structuredOutput.import` | Creates a structured output definition. An existing ID is refused with `CONFLICT`. The definition must carry its created and changed dates, because the native service does not fill them in. | Reading it back |
| `ei.import` | Imports an EI export. `formatVersion` names the Kinetic version that produced it. Whether cloud tenants allow deploying EIs is not known. | Listing it by name. The listing must differ from the one at admission, otherwise `unconfirmed`. |

`rdl.publish` checks the bundle before admission.
Entries must be `reports/CustomReports/<folders>/<name>.rdl` and well-formed XML.
Folder names must not contain any of `;?:@&=+$,\*<>|"/`.
Every main path of the print program must be present.
A refusal with "No reports found" returns `PUBLISH_REFUSED`.

Points to keep in mind:

- **The report server keeps its own copy.** After a publish, the report server holds a reformatted layout. It has a byte-order mark, indentation and Unix line ends. The shared data source is rewritten to the full path of the tenant.
- **The store keeps exactly what you sent.** So Ferry checks the new version in the store, not the bytes on the server. If that check fails, the receipt says `store-unconfirmed`.
- **Subreports go with their layout.** The native service refuses a bundle whose main layout uses a subreport that is not in it. The only message is "No reports found in the specified locations".
- **Missing subreports are added.** Ferry adds any missing subreport as the current copy on the report server and lists it in the receipt. A subreport with no server copy, or one outside `CustomReports`, stops the publish before anything changes.
- **Copying redeploys the source first.** `style.copy` reverts the layouts of the source style to the stored version before it checks for conflicts. This happens even when the copy is refused.
- **A refused copy is a stored receipt.** That step runs after admission, so a conflict refusal is stored (phase `refused`, `sourceRedeployed: true`, code `STYLE_COPY_CONFLICT`). To retry with `overwrite`, use a new `operationId`. The copied layouts exist only on the report server until you publish them.
- **One publish at a time per user.** The native service stages every layout publish in the same file in the folder of the user. Ferry holds a lock across each `rdl.publish` and `history.restore`. A second one by the same user meanwhile fails with a retryable `CONFLICT` before anything changes. Anything outside Ferry that stages the same file does not take the lock.
- **The native style import ignores `CompanyList`.** Set it again afterwards if the style was limited to some companies.
- **Nothing is deleted.** The native delete removes only the store copy and leaves the layouts on the report server. So the result could not be checked.
- **Is the server in step with the store?** Use the drift check of the separate [ReportStore](REPORT-STORE.md) provider.

## Permissions

Every call runs as the signed-in user, and native security decides.
Reports adds no gate of its own.
Captures, inputs and receipts live in the `UserData` folder of that user.
Identities of another user fail as `INTEGRITY`.

## Limits

Ferry sets no size or count limit.
One capture or write runs inside one Function call.
So the request time and memory of the server are the real bound, and those have not been measured.
A single layout or style export is typically fast.
An RDD export can take several seconds.
An EI export can be very large, and Ferry streams it to a file.

## Installation and releases

Reports is built unpublished for every supported release.
It uses no direct database access.
On Kinetic 2024.2 the service has no read by print program.
So `history.list` composes the same read over `GetList` there, which has not been run on a server yet.
That release is tested for compile, discovery and read-only use only, and its writes are not tested.
The published Ferry host dispatches Reports while it stays unpublished.
See [Installation](INSTALL.md).
References:

- Newtonsoft.Json, System.IO.Compression, System.Xml.XDocument and System.Xml.ReaderWriter.
- `ICE:BO:Report`, `ICE:BO:RptDataDef`, `ICE:BO:CustomReportStoreHistory`, `ICE:BO:StructuredOutputDefinition`, `ICE:BO:DynamicQuery` and `ICE:Lib:FileTransfer`.

## What is tested

- **Local:** composed checks against the real native contract types, and the SDK tests.
- **Kinetic 2026.100 reads:** every read, on owned fixtures.
- **Kinetic 2026.100 writes:** every write except `ei.import`, on owned fixtures. That covers publish, a second publish, replay, history restore and reconcile.
- **More writes on Kinetic 2026.100:** RDD, style and structured output import, and style copy.
- **Not tested:** other users, Kinetic 2025.2 at runtime, history reads across tenants and very large packages.
- **Also not tested:** `ei.import` against a real system, because EI exports are very large.

## Example

```javascript
const captureId = crypto.randomUUID();
const exported = await ferry.reports.exportPackage({
  captureId, styles: [{ reportId: 'ExampleReport', styleNum: 1001 }], includeImages: true
});
if (!exported.ok) throw Object.assign(new Error(exported.error.message), exported.error);
const received = await ferry.download({
  source: ferry.reports.captureLocation(captureId), sink, requestedChunkBytes: 1048576
});
await ferry.reports.closeCapture(captureId);
```

The package includes the RDD and layouts of each style by default.
The application supplies `sink`, which receives the verified bytes.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
