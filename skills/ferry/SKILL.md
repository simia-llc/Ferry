---
name: ferry
description: Integrate, troubleshoot, document, build or install Ferry file transfers, storage and evidence providers for Epicor Functions. Use it for ferry/2 DataSets and the storage providers FileStore, Sandbox, FileTransfer, ServerReferences, CustomizationStore and ZIP. Use it for Efx, Bpm directives, Baq queries, generic table rows and record attachments. Use it for report styles, RDDs, SSRS layouts and the caller's own system-monitor tasks, schedules and report outputs. It also covers the optional Logs, WindowsEvents, PostingLogs, BOExport, DbExport and report history providers. Does not replace consumer authentication or business policy.
version: 1.0.0
---

# Ferry

Ferry moves and manages files through Functions in Epicor Kinetic.
This skill matches the Ferry release named in its version.
Its references folder holds that release's documentation.
The references are implementation documentation.
They are not proof of a current deployment or permission to change an installation.

Use the current Ferry contracts to complete the requested file workflow.
Keep transport, provider storage rules and consumer business rules separate.
If the user names another application, treat it as a consumer of Ferry.
Do not copy its credentials or private code into Ferry.

## Start with the relevant facts

Read the [SDK guide](references/docs/SDK.md) for shared rules and exact method arguments.
Use the [TypeScript declarations](references/types/ferry.d.ts) for exact SDK types.
Use the [contract index](references/docs/ai/contract-index.json) for signatures and operation names.
Select a provider from the [provider index](references/docs/PROVIDERS.md).
Read only the relevant provider guide:

- [FileStore](references/docs/FILESTORE.md): exact row IDs, guarded replacement, whole-object buffering.
- [Sandbox](references/docs/SANDBOX-IO.md): logical folders, explicit create or overwrite publication, notes and event provenance.
- [FileTransfer](references/docs/FILETRANSFER.md): native service uploads with explicit overwrite, verified readback, reads and deletes.
- [ServerReferences](references/docs/SERVER-REFERENCES.md): catalog names, unknown metadata size, required snapshots.
- [CustomizationStore](references/docs/CUSTOMIZATIONSTORE.md): exact keys, separate PE and PDB payloads, explicit Data and Symbols publication and changes.
- [Efx](references/docs/EFX.md): named Function authoring, typed draft changes, lossless review files, export captures, sealed inputs and wrapper integrity. It also covers managed import, shared content acquisition, C# templates, Markdown references and scoped search and relationship coverage.
- [Bpm](references/docs/BPM.md): method, data and UBAQ directives, exact source and methodCode identity, native update shape, validation modes, duplicate-safe import and named maintenance effects. Native writes are tested for the library owner on Kinetic 2026.100.
- [Baq](references/docs/BAQ.md): read-only BAQ listing, definitions with a stable digest, and native `.baq` exports (one or a ZIP). It also offers CSV or JSON Lines result captures of regular BAQs, and `compareDefinitions`. Updatable BAQs are never executed.
- [Table](references/docs/TABLE.md): read-only rows from any BAQ-queryable table through an in-memory BAQ as the caller. It uses no SQL, no `Db` and no reflection.
- [Reports](references/docs/REPORTS.md): report styles, RDDs, SSRS layouts with subreports, store history, structured output and EIs. It builds one deterministic export package, and its writes have receipts and readback reconciliation.
- [ReportStore](references/docs/REPORT-STORE.md): the read-only current custom report store, tenant-scoped rows, `AMBIGUOUS` across report roots, and `drift.check` against the Reports folder hash.
- [Attachments](references/docs/ATTACHMENTS.md): read-only attachment listing by record, document-type storage kinds, per-file storage checks, and file captures (one file or a ZIP with a manifest).
- [SystemMonitor](references/docs/SYSTEM-MONITOR.md): tasks, task logs, schedules, report outputs as files, and BAQ report submission tracked by a durable `submissionId`.
- [ZIP](references/docs/ZIP.md): complete managed artifacts, immutable batch edits, explicit Save As or save-back, automatic ZIP32 or ZIP64 selection, checked numeric representations and unknown backend capacity.
- [Evidence](references/docs/EVIDENCE.md): source discovery, immutable capture and read lifetimes, exact typed cells, explicit derivatives and byte-verified bundles.
- [Logs](references/docs/LOGS.md): selected existing file providers, a streaming native XML scanner, original and derived records and indexed details.
- [WindowsEvents](references/docs/WINDOWS-EVENTS.md): local host and channel rights, native XML versus EVTX, unavailable message formatting and native bookmark limits.
- [PostingLogs](references/docs/POSTING-LOGS.md): posting and node identity, lazy traversal coverage and distinct found and next continuation.
- [BOExport](references/docs/BO-EXPORT.md): named native read profiles, exact task parents and original parameter slots. No arbitrary business execution and no database fallback.
- [Ssrs report history](references/docs/SSRS.md): current-user ReportMonitor and SysTask records, exact task duration and kept native authorization. Not SSRS execution phases.
- [DbExport](references/docs/DB-EXPORT.md): explicit company and parent mapped projections, exact rowversion and a globally unique rendering parent. Function and database authority are separate.

### Provider details that change answers

- Table filters are ANDed: `eq`, `ne`, `lt`, `le`, `gt`, `ge`, `between`, `in`, `notIn`, `startsWith`, `contains`, `endsWith`, `like`, `isNull`, `notNull`.
- Table values are text, typed per field. Dates are ISO text without a zone.
- Table order is completed by the clustered unique key. Pages carry exact decimal and Int64 text and bound cursors.
- Table captures write CSV or JSONL. A capture with `pageSize: 0` is much faster than many paged requests. UD columns come through `<Table>_UD`.
- Reports reads SSRS layouts only with `ExportSsrsRdl`. It never calls the exporters that redeploy layouts.
- Reports publishes through `ExtractAndUploadReportsZip`. It verifies a publish by the new history `ContentHash` in the store, because the report server keeps a re-serialized copy.
- Reports keeps RDD XML unchanged and reports mixed RDDs. Electronic interface exports stream to a file.
- ReportStore drift uses the Reports folder hash. Base64 hashes from classic layouts never match.
- Attachments fetches files through the native storage dispatcher. It never fetches link-only types.
- Attachments reports missing, unconfigured and denied files as separate results.
- The native existence check misreports some names. Confirm a "missing" answer by download.
- SystemMonitor pages tasks with exact Int64 text and takes the failure reason from the task log. Task logs use keyset paging.
- SystemMonitor uses the caller's scope by default. `userId` and `allUsers` work only when the caller's own `UserFile.SecurityMgr` is set.
- SystemMonitor guards task cancel, schedule removal and output delete with exact one-row change checks. A `submissionId` never submits twice.

## Integrate without guessing

1. Use the authenticated Function caller of the application with `createEpicorCall({ invoke })`, then `createFerry({ call })`. Ferry provides no credentials or login system. The [SDK guide](references/docs/SDK.md#write-the-invoke-function) shows how to write `invoke` as a REST v2 call. It sends `POST <server>/api/v2/efx/<company>/<library>/<function>` with `X-API-Key`, `Authorization` and `CallSettings` headers and `parameters` as the JSON body. It returns the parsed response unchanged and throws `{ status, message }` on an HTTP failure. It never retries.
2. Discover installed providers under the intended caller. Select the explicit `LibraryID/FunctionID` and a supported operation.
3. Preserve complete returned locations. Never translate a display filename into an assumed identity.
4. Check the SDK `ok` result before you consume `value`. Keep typed errors, retryability, uncertainty, IDs and cleanup records.
5. Do not replace an unknown file fact with an invented default.
6. Supply stable byte sources and a sink that verifies its final content. For Node, use `openFerryFileSource` and `createFerryFileSink`.
7. A browser needs an appropriate sink. Small transfer chunks do not remove the whole-object buffering of a backend.
8. Keep the same request ID and facts for an interrupted logical operation. Distinguish ordinary byte resume from publication recovery.

Use `ferry.pluginCall(plugin, pluginOperation, arguments, signal, bytes)` for a documented extension.
Use the typed facades where they exist: `ferry.efx`, `ferry.bpm`, `ferry.baq`, `ferry.table`, `ferry.reports`, `ferry.reportStore`, `ferry.attachments` and `ferry.systemMonitor`.
A generic `pluginCall` keeps `{ result, bytes }` inside its successful value.
The typed Efx facade exposes operation records.
Descriptor operation effects classify uncertain changes, and unknown extensions are treated conservatively.
Direct read options are the fifth argument to `files.read`.
The public directory namespace is `ferry.directories`.

Read the installed descriptor before you select an operation.
Do not infer installed capabilities from a source package.
A build does not authorize deployment.

## Contract distinctions

- Public native inputs are `iOperation` (String), `iRequest` (DataSet) and `iBase64` (String). Structured outputs are DataSets plus scalar status and error fields. Read the [native wire format](references/docs/SDK.md#native-wire-format).
- Internal JSON variables and REST table serialization do not revive the old string-valued control contract.
- Preserve explicit collection markers for empty, single and multiple record arrays. Collection cells stay scalar.
- Publication uncertainty dominates other diagnostics. Reconcile the same ID before a new write.
- Never convert `unknown` into a retry only because no destination is visible at one moment.
- A verified success can have `cleanupPending`. Preserve the receipt and clean the exact owned resource separately.
- Sandbox publication events are not native modified dates or authors, a content revision or an audit history.
- Sandbox sidecar files stay private. C# writers use typed `updateMetadata` after they close their output.
- Persist an explicit metadata operation GUID before dispatch. Status and reconciliation with the same ID keep attribution without retouching.
- Close only complete or notCommitted metadata edits, and keep pending cleanup. A new ID creates a new event, even for identical text.
- An overwrite API is not proof of conditional replacement. Sandbox, FileTransfer and CustomizationStore accept explicit unconditional overwrite.
- ZIP SaveAs passes through the selected policy. ReplaceOriginal keeps the backing identity. FileStore replacement requires its native revision guard.
- ZIP construction is never resumable, and partial ZIPs are never exposed. Ready-artifact downloads and same-operation recovery have separate lifetimes.
- Catalog presence, Function mapping, a screen role check and permission to create records are different facts.
- Do not impose the role rule of a consumer on a generic provider, or imply that the provider enforces it.
- Efx derived tools return reports directly. Keep complete outcomes, exact selection and source provenance.
- Reuse one explicit Efx content report. Supplied bytes do not prove native access, and kept captures are not fresh state.
- Generated output hashes are not native revision tokens. Never interpret an empty relationship result as unused.
- Efx and Bpm offer read-only copy previews and guarded copies into a new library or a disabled directive. Lightweight Efx stamps are unavailable.

## Receipts and snapshots

- Bind publication, capture and input receipts to exact kept identities, canonical locations and content facts.
- A successful transport is not confirmed closure. Require the affirmative closed or sealed result of the resource.
- Preserve observed-equivalence attribution and unknown outcomes when provider markers are absent.
- Batch children marked `admissionPending` are already reserved. Resume their admission rather than starting fresh work.
- FileStore, FileTransfer and Sandbox snapshots keep immutable ownership before bytes. They keep owner, closing and lock records after payload cleanup.
- Retry snapshot cleanup with the same ID. Never remove coordination files or adopt unjournaled captures.
- Native copy reserves its upload child as `admissionPending` before it exposes `uploadIntent`. Missing admitted child evidence stays unresolved.
- Provider routing keys are forbidden inside nested arguments. Upload receipt identity and canonical location must match before close.

## Install or change Ferry

Read the [installation guide](references/docs/INSTALL.md) for build lanes, dependencies, import, checks and rollback.
Read the [package guide](references/docs/PACKAGES.md) before installation or component removal.
Use the [package reference](references/docs/ai/PACKAGES.md) for exact manifests and dependency rules.
Keep fake company metadata in distribution builds.
Verify dependency closure and the native lane before installation.
Rebuild sample packages with the actual receiving owner and company when needed.

Choose the native target from `scripts/native-targets.json`.
Do not guess it from an environment label.
The `epicor-11.3.200-ef6` lane is Kinetic 2024.2, with native package version `4.3.200`.
It requires CallLib contract 1, CallUBAQ and the matching Silica contract 2 package.
Its Sandbox has UserData and CompanyData only.
It lacks two BPM authoring helpers and uses an empty FileTransfer root identity.
Its Efx profile uses the native XML workflow, and eight editor operations are unavailable there.
Distinguish an application or database version from the ICE package stamp.
Local tests against newer client assemblies do not prove that an older server compiles a package.

Supported Efx writes are tested on Kinetic 2025.2.
Efx owner, lock, release and regeneration operations stay unavailable.
Bpm protected import stays unavailable.
A bodyless BPM package must be exported again after a valid workflow is saved.
Security Manager alone does not establish Efx developer permissions.
A configuration-only source save needs a persisted readback before you report success.

Compose the typed wrapper and helpers with the native builder.
Core `.cs` files alone are not importable v2 Functions.
Preserve signatures, references and provider boundaries unless their change is part of the work.
An integration task implies no new framework, replacement protocol or compatibility host.

Keep the Ferry host and FerryClient published and the providers unpublished by default.
Discovery admits unpublished providers and published exceptions.
Dispatch still uses the caller through CallLib.
Installation, enabling and verification do not authorize publication.
For a receiving site, read back the owner, owning company and allowed company mappings.
Also read back library and Function enabled and public state, validity and the intended publication state.
Backup export flags do not establish imported state or maintenance rights.
Dispatch already rebinds discovery to `Session.CompanyID`.
Inspect actual mappings before you change template company text.
Do not hand-edit `Owner` or the export `Mode`.

FerryClient is part of the native distribution.
Every lane emits the companion, its browser source and a descriptor.
Read the [installed browser client](references/docs/SDK.md#installed-browser-client) section before a consumer acquires it.

ZIP and CustomizationStore inventories accept both slash forms.
Preserve exact allowlists, unknown-directory refusal, owner checks and unresolved-save guards.
After an older separator-related close failure, reconcile the same IDs before exact cleanup with corrected code.
Do not replay installation or erase journals.

Before a native replacement, back up the installed library and make the intended package concrete.
After an uncertain write, inspect persisted state before any retry.
Record compilation diagnostics.
Compare final code, signatures, references and mappings independently.
Then check the relevant authenticated workflows and remove only proven task-owned fixtures.

Follow the contribution standard in `CONTRIBUTING.md` for every change to Ferry or a provider.
Documentation is part of the same change set.
Every new provider needs a human guide and an AI reference.

## Repeated native work

The host uses CallLib contract 1 and CallUBAQ for dynamic provider dispatch.
It acquires the Call delegate once per request.
Unknown Call outcomes stay uncertain.
The host keeps its DynamicQuery dependency for unsaved catalog discovery.

Acquire typed delegates once per owned resource or request, and reuse bounded stream work.
Never dispatch a Function, acquire a framework or serialize Base64 for each buffer.
Record acquisition and call counts with timing.
Do not replace measured backend constraints with arbitrary application ceilings.

A read-only package launch can use the request-only reader when the consumer has expected immutable package facts.
That reader still performs full ZIP and entry verification and uses whole-object memory.
Release it within the request.
Persistent work keeps durable archive recovery.
Never substitute the transient reader for it silently.

## I/O extension 1

The I/O conveniences cover readers, copy and move, rename, metadata and directory operations, batches, traversal and archives.
Require current installed semantic descriptors and kept caller IDs.
Never turn an unknown effect into a retry with a fresh ID.
Do not infer atomic revision removal or silently follow unqualified links.

## Evidence ownership

Read the [evidence overview](references/docs/EVIDENCE.md) for ownership rules of the optional providers.
They require an authenticated company and user.
Preserve the supplied `Session.TenantID` value in the principal and records.
On-premises sessions can omit that tenant label within receiving-deployment storage.
Do not invent a fallback identity.
Do not claim shared-storage or multi-node isolation without topology proof.

The evidence providers start unpublished and are built with `--include-evidence`.
Preserve source-specific authority, keys, coverage and independent reader cleanup.
Catalog roots do not resolve active logger output by themselves.
Use an explicit configuration resolver.
Supplied HAR or XML and a source hash assertion do not prove native access.
File completion, a parsed prefix, exhausted pages and expanded lazy trees are different scopes.
Keep capture and reader IDs when a reply is lost.
Native source calls are not universally cancelable.
WindowsEvents refuses to run on a host that is not Windows.
Consumers own their migrations and decisions.

## Recover and report

Follow the [recovery guide](references/docs/RECOVERY.md) after an uncertain write.
Read the [error codes](references/docs/ERROR-CODES.md) for the meaning and next step of each code.
Preserve typed errors and cleanup results.
Do not repeat a mutation to discover its outcome.

An agent with an MCP client can call Ferry and Inlay through the [Ferry MCP server](https://github.com/simia-llc/ferry-mcp).
Use its read tools before its change tools.
Read an uncertain change back before anything else.
The separate `ferry-mcp` skill covers installing, configuring and operating that server.

Explain behavior in plain English and show correct executable examples when useful.
Keep source tests, native compilation and readback, authenticated runtime, cleanup and consumer acceptance separate.
State which were performed and which were not.
Never turn a small fixture, administrator call, lost reply or one node into a general guarantee.
That includes size, ordinary-user, process-crash and multi-node guarantees.
A blocked route blocks only its dependent actions.
Continue independent work and record the precise remaining dependency.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
