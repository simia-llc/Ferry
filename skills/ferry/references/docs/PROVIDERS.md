# Providers

Each Ferry provider reaches one kind of storage or service in Epicor Kinetic.
A provider is the part of Ferry that knows how that storage system works.
The application chooses the provider explicitly.
Ferry does not move a request to another provider because two locations look similar.
Select a provider by its storage and access rules, not by file name.
Preserve the complete location that a provider returns.
A file name alone is not a universal identity.

Start by asking the running host for `plugins.list()`.
The guides describe implemented behavior.
Discovery tells you what is installed and available to the current caller.

| Provider | Purpose |
|---|---|
| [FileStore](FILESTORE.md) | Store files in Epicor database file records. |
| [Sandbox](SANDBOX-IO.md) | Read and write files in logical native server folders. |
| [FileTransfer](FILETRANSFER.md) | Transfer files through Epicor FileTransfer and ServerPath services. |
| [ServerReferences](SERVER-REFERENCES.md) | Read assemblies from the native server reference catalog. |
| [CustomizationStore](CUSTOMIZATIONSTORE.md) | Read and modify compiled payloads in the native customization store. |
| [ZIP](ZIP.md) | Create, read, and edit managed ZIP archives. |
| [Efx](EFX.md) | Read, review, export, and modify supported Epicor Function definitions. |
| [Bpm](BPM.md) | Read and modify supported method, data, and updatable-query directives. |
| [Baq](BAQ.md) | Read, export, and run Business Activity Queries. |
| [Table](TABLE.md) | Read rows from any table that the native BAQ engine can query. |
| [Attachments](ATTACHMENTS.md) | Read and capture files attached to Epicor records. |
| [Reports](REPORTS.md) | Read, export, and write report styles, data definitions, SSRS layouts, structured output, and electronic interfaces. |
| [ReportStore](REPORT-STORE.md) | Read the current custom report store and compare it with the report server. |
| [SystemMonitor](SYSTEM-MONITOR.md) | Read and manage background tasks, task logs, schedules, and report outputs. |
| [Evidence](EVIDENCE.md) | Capture logs, events, posting trees, task records, change history and report history with the optional evidence providers. |

## Optional evidence providers

These six providers ship in the optional Evidence package.
They share one capture and read lifecycle, described in the [evidence overview](EVIDENCE.md).

| Provider | Purpose |
|---|---|
| [SSRS report history](SSRS.md) | Capture the current user's Epicor report history through native services. |
| [Logs](LOGS.md) | Capture and query supported XML log records from an explicit file source. |
| [WindowsEvents](WINDOWS-EVENTS.md) | Read accessible local Windows event channels and capture event XML. |
| [PostingLogs](POSTING-LOGS.md) | Read posting-log headers, nodes, and selected subtrees. |
| [BOExport](BO-EXPORT.md) | Read and export named business-object profiles. |
| [DbExport](DB-EXPORT.md) | Read explicit mapped-entity projections for supported evidence profiles. |

The evidence providers expose completed captures as ordinary immutable file parts.
A capture part is addressed by `captureId` and representation.
Their source query and profile identities stay separate.
The build adds them with `--include-evidence`.
The [evidence overview](EVIDENCE.md) describes discovery and the shared content and bundle helpers.

## Choose by the work you need to do

| Provider | Choose it for | Create or change content | Delete |
|---|---|---|---|
| [FileStore](FILESTORE.md) | Files stored as Epicor database rows | Create. Replace an exact row with its current revision. | Exact row, optional revision or content guard |
| [Sandbox](SANDBOX-IO.md) | Files in supported logical server folders | Create or explicit overwrite. Edit descriptive notes. | Exact file and its Ferry metadata, optional content guard |
| [FileTransfer](FILETRANSFER.md) | Files exposed by the Epicor file services | Explicit native overwrite. No metadata editing. | Exact file, optional content guard |
| [ServerReferences](SERVER-REFERENCES.md) | Downloading an assembly listed in the server reference catalog | Read-only | No server-assembly deletion |
| [CustomizationStore](CUSTOMIZATIONSTORE.md) | Reading and writing compiled program and debug payloads | Create or overwrite Data or Symbols. Edit metadata. | Selected payload (optional content guard) or explicit whole record |
| [Efx](EFX.md) | Native Function libraries, source views and reviewed packages | Named native authoring, import and lifecycle effects | Explicit native uninstall. Owned capture and input closure. |
| [Bpm](BPM.md), experimental | BPM method, data and UBAQ directives, workflow views and native exports | Guarded directive edits and creation, duplicate-safe import, named maintenance effects (Kinetic 2026.100 only) | Exact directive or method deletion. Owned capture and input closure. |
| [Baq](BAQ.md) | BAQ definitions, native `.baq` exports (one or many in a ZIP) and captured CSV or JSON Lines results | None. Read-only. | Owned capture closure |
| [Table](TABLE.md) | Rows from any BAQ-queryable table: typed pages, CSV or JSON Lines captures, and table, field, key and code-list discovery | None. Read-only. | Owned capture closure |
| [Reports](REPORTS.md) | Report styles, RDDs, SSRS layouts with subreports, history, structured output and EIs, and one export package | Publish layouts, restore history, import RDD, style, structured output or EI, copy a style. Receipts and readback reconciliation. | None, because layouts cannot be deleted verifiably. Owned capture and input closure. |
| [ReportStore](REPORT-STORE.md) | The current custom report store rows in this tenant, and drift between them and the report server | None. Read-only. | None |
| [Attachments](ATTACHMENTS.md) | Files attached to Epicor records: listing, storage checks and captures (one file or a ZIP) | None. Read-only. | Owned capture closure |
| [SystemMonitor](SYSTEM-MONITOR.md) | Tasks, task logs, schedules and report outputs, and running BAQ reports | Submit a BAQ report (generate or server print). Cancel a task. Remove a schedule. | Exact report output, optional revision guard |
| [ZIP](ZIP.md) | Creating ZIPs, browsing entries and preparing edited archives | Build a new complete archive. Save As or save-back. | Entry removal in a new archive. Close temporary archives. |
| [Logs](LOGS.md), optional | Captured XML records through a selected file provider | Original or derived capture. No source mutation. | Close exact owned captures and readers |
| [WindowsEvents](WINDOWS-EVENTS.md), optional | Local native channel evidence | Captured native event XML or JSONL. No channel mutation. | Close owned captures and readers |
| [PostingLogs](POSTING-LOGS.md), optional | Native posting catalogs, trees and search | Explicit selected subtree capture. No posting mutation. | Close owned captures and readers |
| [BOExport](BO-EXPORT.md), optional | Selected native business-object evidence and task parts | Named read and export profiles. No business writes. | Close owned captures and readers |
| [DbExport](DB-EXPORT.md), optional | Company-scoped and parent-scoped mapped projections | Read-only declared projections. No business-object fallback. | Close owned captures and readers |
| [Ssrs](SSRS.md), optional | The current user's report history from ReportMonitor and SysTask records | Captures with exact ordinals and immutable bytes. No report execution. | Close owned captures and readers |

The file providers can list, inspect and download their supported file records.
A directory record is something to browse, not a byte source.
ZIP entry changes are archive operations, not ordinary provider `delete` or `updateMetadata` calls.

## Keep the right identity

| Provider | File identity | What must not stand in for it |
|---|---|---|
| FileStore | Exact returned `location.id` | A display filename that could match several rows |
| Sandbox | `folder` and relative `path` | A physical server path or another provider's folder |
| FileTransfer | Its own `folder` and relative `path` | A Sandbox location assumed to mean the same thing |
| ServerReferences | Exact `assemblyId`, taken from the catalog Name | DLL filename or catalog Version |
| CustomizationStore | Exact `folder`, `assembly`, `version`, plus `payload` | A guessed BPM folder, stripped extension or normalized key |
| Efx | Exact library ID, Function ID and representation, with optional owned capture or input identity | A display name, normalized ID or incomplete virtual path |
| Bpm | Exact source and methodCode, optional directiveId and representation, owned captureId | A case-insensitive method-code match, a directive name or a group name |
| Baq | Exact queryId with representation, or an owned captureId | A query description, a sanitized ZIP entry name or an archive hash as a query version |
| Table | `Schema.Table` with exact field names from `table.describe`, a page cursor bound to its selection, an owned captureId | A DataTableID alias, a field label, or a cursor from another selection |
| Reports | `{kind:'rdl', path}`, `{kind:'rdd', rptDefId}`, `{kind:'style', reportId, styleNum}`, `{kind:'history', stored printProgram, version}`, or an owned captureId | A case-normalized layout path, a history display path for GetByID, or a package entry name |
| ReportStore | A display path under `reports/CustomReports/`, or the exact stored path when several report roots hold it | A display path that matches more than one report root (refused as `AMBIGUOUS`) |
| Attachments | Exact xFileRefNum, an owned captureId, or a record folder (relatedToFile plus exact keys) | A file name, a stored locator or URL, or an AttachNum without its record |
| SystemMonitor | `sysTaskNum` for a task, `agentId`, `agentSchedNum` and `agentTaskNum` for a schedule, the exact row ID in `{ reportId }` for a report output, and a caller-chosen `submissionId` | A task description, or a new submission in place of the same `submissionId` |
| ZIP | Returned archive ID, view and optional entry path | An entry display name without its archive |
| Evidence captures | Exact provider, captureId and representation. Native sources keep their own compound keys. | Basename, task number without its authorized parent, posting node without posting GUID, or event number without capture or hash |

Keep `plugin` together with the complete returned `location`.
A content hash checks bytes.
It does not give a provider a revision guard.
It does not prove that a file belongs to your operation.

## Understand the cost of a download

| Provider | Initial capture | Later managed-download reads |
|---|---|---|
| FileStore | Loads the whole database object | Bounded ranges from a stable copy |
| Sandbox | Copies through bounded streams | Bounded ranges from a stable copy |
| FileTransfer | Native service returns the whole file | Bounded ranges from a stable copy |
| ServerReferences | Native service returns the whole assembly | Bounded ranges. A snapshot is required. |
| CustomizationStore | Loads one selected PE or PDB payload | Bounded ranges. A snapshot is required. |
| Efx | Native definition or export allocates complete content and freezes the selected representation | Bounded snapshot ranges. Current native read access is rechecked. |
| Bpm | Native method read or export allocates the whole object. The selected view is frozen. | Bounded ranges. A snapshot is required. |
| Baq | One native archive or definition in memory. Results are written per page, but an unpaged execution holds the whole result. | Bounded ranges. A snapshot is required. |
| Table | One native page in memory (the whole result when `pageSize` is 0). Captures stream rows to the file, and snapshots are streamed copies. | Bounded ranges. A snapshot is required. |
| Reports | Each native export (layout, RDD XML, style, history bundle) is whole in memory. A package holds its entries in memory while it is written, except electronic interfaces, which stream to a file. | Bounded ranges. A snapshot is required. |
| Attachments | Each file is returned whole, so one complete file is in memory per download | Bounded ranges. A snapshot is required. |
| ZIP | Captures a complete bounded archive. Selected compressed entries are materialized and verified. | Bounded ranges. A snapshot is required. |
| Evidence providers | Source-dependent native page, tree, event or file snapshot. Completed exports stream, one XML record at a time. | Independent verified owned copy, bounded ranges, current source-route checks |

The SDK `download` manages snapshots and verifies the saved output.
A small requested chunk does not remove an initial whole-file allocation.
ZIP has format and representation constraints and optional caller budgets.
The other providers do not advertise a universal measured safe file size.

The ZIP provider accepts single-volume ZIP32 and ZIP64 archives and writes the needed encoding automatically.
For large workloads, use the installed descriptor and a proven streaming source and destination.
ZIP64 does not remove the whole-object buffering of other providers.

## Shared setup for the examples

Provider examples assume an authenticated `ferry` instance.
They also assume a stable upload `byteSource` where used, and a destination `sink` for downloads.
The application supplies those objects.
The [SDK guide](SDK.md) shows their contracts.

Use this helper to keep typed error details when you work with exceptions.
The executable recipes in `examples/transfer-recipes.mjs` also supply it.

```javascript
function requireSuccess(result) {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
}
```

An error can contain a request ID, `uncertain`, backend context and cleanup details.
Preserve them. Do not reduce an error to a display string.
Persist request IDs with source and destination facts before you send work.
Do this whenever recovery must survive an application restart.

The examples use files and paths selected by the application.
Discovery, a successful list or a documentation example is not permission to modify every returned file.

## Builds, access and evidence

All three build lanes include the host and the standard providers.
Efx is experimental.
Bpm is experimental and builds unpublished on every lane.
Its native writes are available on the Kinetic 2026.100 and 2025.2 lanes.
The Kinetic 2024.2 lane refuses Bpm writes except directive copy.
Baq, Table, Attachments, Reports, ReportStore and SystemMonitor build unpublished on every lane.
ReportStore is the one provider with database access, read-only and on one table.
Sandbox, ZIP and CustomizationStore require Silica.
ZIP and CustomizationStore also call the Ferry host.
The [installation guide](INSTALL.md) lists the exact target commands and references.

Function access and backend permissions both matter.
The scope of FileStore is the current tenant and company.
A FileStore row with a security code other than blank or `SEC000` is visible only to callers the native FileStore service admits.
Sandbox CompanyData follows native shared-folder access.
The CustomizationStore catalog is shared, and its provider includes payload and metadata changes.
The individual guides explain these distinctions.

Refresh the native inventory, signature and reference readback, and caller behavior before you assert a current deployment.
The [recovery guide](RECOVERY.md) explains recovery and cleanup.
The [release status](RELEASE-STATUS.md) lists the evidence levels and known boundaries.

## I/O extension 1

The standard providers expose kept capture status.
The ordinary targets of composed publication are FileStore, Sandbox, FileTransfer and CustomizationStore.
ServerReferences, ZIP and Efx provide read and capture sources with their own specialized workflows.
FileStore rename and Sandbox ensure and empty removal are the native primitives of this extension.
Each provider guide states its conditional, metadata, alias and link limits.
Ferry infers no universal filesystem behavior.

## Native report history

[Ssrs](SSRS.md), address `FerrySsrs/FerryPlugin_Ssrs`, is an optional own-report history provider that uses no SQL.
It captures ReportMonitor and SysTask observations with exact ordinals, immutable bytes and source reauthorization.
It does not supply SSRS execution phases.

Read the [SDK guide](SDK.md) to call a provider.
Read [solution packages](PACKAGES.md) to choose which providers to install.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
