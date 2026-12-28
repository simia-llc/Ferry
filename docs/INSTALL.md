# Install Ferry

This guide builds, installs and checks the Ferry native Functions in Epicor Kinetic.
It covers dependencies, build lanes, import, verification, rollback and each provider's installation notes.

## Choose an install route

The recommended route is Simia Setup.
Ferry ships library packages only, with no Solution Workbench solutions.
Developers can import the library files themselves.

| You want | Use | Silica |
|---|---|---|
| Everything, set up for you | Simia Setup. It installs Call, Silica and every Ferry library, then sets owners, mappings and publication. | Installed by Simia Setup |
| Selected components, or one library | The `.efxj` library files in `dist/native/<lane>/`, imported in Epicor Function Maintenance. Read [components and library packages](PACKAGES.md). | Install Silica first for Storage, Archives, Development or Evidence. Data and Reports do not need it. |
| Your own company and owner IDs | A rebuild with your IDs, imported in Epicor Function Maintenance | Install Silica first for FerrySandbox, FerryZip, FerryCustomizationStore and the six evidence providers |

Every route needs Call first.
After any route, do the [administrator checklist](#administrator-checklist).

## Administrator checklist

1. Find your server version in the About information of the Kinetic client.
   An application version that starts with `11.3.200` uses lane `epicor-11.3.200-ef6`.
   One that starts with `12.1` uses `epicor-12.1-ef6`, and one that starts with `12.2` uses `epicor-12.2-efcore`.
2. Install Call, then Silica if your route needs it.
3. Install Ferry by the route you chose above.
4. Open each Ferry library in Epicor Function Maintenance.
   Set a valid owner, allow your company, and keep the library enabled.
5. Publish `Ferry` and `FerryClient`.
   In this guide, publish and promote mean the same action: promote the library to production.
   Leave the provider libraries unpublished. The host calls them.
6. Give REST callers an API key, in API Key Maintenance.
   If the key has an access scope, the scope must allow the `Ferry` library.
   Add `FerryClient` when pages acquire the installed browser client.
   Provider libraries need no scope entry.
7. As the intended user, call `plugins.list` through Ferry.
   Confirm that every provider you need is listed.

Use the exact screen and action names that your Kinetic release shows.
The sections below give the detailed checks.

## What gets installed

The native host is `Ferry/Dispatch`.
The JavaScript SDK calls this host Function.
The host discovers provider Functions and calls them under the current caller.

The eight standard providers are:

- `FerryStorage/FerryPlugin_FileStore`
- `FerrySandbox/FerryPlugin_SandboxFolder`
- `FerryFileTransfer/FerryPlugin_FileTransfer`
- `FerryServerReferences/FerryPlugin_ServerReferences`
- `FerryCustomizationStore/FerryPlugin_CustomizationStore`
- `FerryZip/FerryPlugin_Zip`
- `FerryEfx/FerryPlugin_Efx`
- `FerryBpm/FerryPlugin_Bpm`

Every lane also builds these providers:

- `FerryBaq/FerryPlugin_Baq`, read-only.
- `FerryTable/FerryPlugin_Table`, read-only.
- `FerryAttachments/FerryPlugin_Attachments`, read-only.
- `FerryReports/FerryPlugin_Reports`, report definitions and layouts, with writes.
- `FerryReportStore/FerryPlugin_ReportStore`, the current custom report store, read-only.
- `FerrySystemMonitor/FerryPlugin_SystemMonitor`, tasks, schedules and report outputs.

The six optional evidence providers are FerryLogs, FerryWindowsEvents, FerryPostingLogs, FerryBOExport, FerryDbExport and FerrySsrs.
The browser client library `FerryClient` is a companion to the host.

Install the providers that the application needs and the target supports.
The host discovers enabled, public, company-mapped provider Functions, whatever their publication state.
It uses an in-memory query for discovery.
Ordinary callers need no saved catalog BAQ and no Function Designer permission.

## Requirements

Use the package lane that matches the receiving native API.
Check the application version and database query provider.
Step 1 of the [administrator checklist](#administrator-checklist) maps the application version to a lane.
Do not select a lane from an environment name.
A lane describes runtime compatibility, not an installation.

## Dependencies

Ferry requires separately installed dependencies:

| Dependency | Required contract | Purpose | Repository |
|---|---|---|---|
| CallLib and matching CallUBAQ | 1 | Dispatch provider calls under the current caller | [simia-llc/Call](https://github.com/simia-llc/Call) |
| Silica | 1 | Provide native file capabilities to the applicable providers | [simia-llc/Silica](https://github.com/simia-llc/Silica) |

Core requires Call.
Storage, Archives, Development and Evidence also require Silica.
Data and Reports do not require Silica.
Simia Setup installs both. On the manual route, install them yourself first.
Individual source packages in `dist/native` do not bundle either dependency.
Select dependency packages for the receiving native API before importing Ferry.
CallLib and CallUBAQ must come from the same compatible Call distribution.
Silica provides targets for native package versions `4.3.200`, `5.1.100`, and `5.2.100`.
Do not assume that a package from another lane is compatible.
Verify dependency compilation and representative calls in each receiving host.

Ferry references CallLib and acquires its Run delegate once per request.
The host does not call the native Function runner directly.
DynamicQuery remains a host reference for the unsaved provider catalog query.
Ferry includes only a small Call consumer helper, not the Call implementation or its packages.

FerrySandbox, FerryZip, FerryCustomizationStore and the six evidence providers reference the Silica Function library.
Their generated bodies include the Silica acquisition helpers from `plugins/silica`.
Building them needs no other source checkout.
Install and check Silica before these providers, with the intended company mapping and caller access.
The Kinetic 2024.2 lane needs the matching Silica `epicor-11.3.200` package.
Install it before FerrySandbox.
FerryStorage, FerryFileTransfer and FerryServerReferences do not acquire Silica.
The Ferry host and FileStore do not acquire Silica either.
FerryEfx, FerryBpm and the Data and Reports providers do not acquire Silica.

Install in this order:

1. Install compatible CallLib and CallUBAQ packages from [Call](https://github.com/simia-llc/Call).
2. Install compatible Silica packages from [Silica](https://github.com/simia-llc/Silica), if a selected library needs Silica.
3. Check the dependencies with the intended caller.
4. Import Ferry, FerryClient, and the selected providers.

Follow [Call's instructions](https://github.com/simia-llc/Call) and [Silica's installation guide](https://github.com/simia-llc/Silica/blob/main/docs/reference/INSTALLATION.md).

## Build lanes

All lanes build from the same source and the same `ferry/2` contract.

| Target | Kinetic release | Native package version | Database query provider | Libraries | Default output |
|---|---|---|---|---|---|
| `epicor-11.3.200-ef6` | 2024.2 | `4.3.200` | EF6 | Host, FerryClient, 14 default providers, plus 6 evidence providers with `--include-evidence` | `dist/native/epicor-11.3.200-ef6/` |
| `epicor-12.1-ef6` | 2025.2 | `5.1.100` | EF6 | Host, FerryClient, 14 default providers, plus 6 evidence providers with `--include-evidence` | `dist/native/epicor-12.1-ef6/` |
| `epicor-12.2-efcore` | 2026.100 | `5.2.100` | EF Core | Host, FerryClient, 14 default providers, plus 6 evidence providers with `--include-evidence` | `dist/native/epicor-12.2-efcore/` |

The optional evidence build adds six providers to each lane.
A full lane then holds 22 libraries: the host, FerryClient and 20 providers.
The shipped `dist/native` folders are full lanes.

The EF6 lanes select SQL `DATALENGTH` for FileStore and declare `EntityFramework.SqlServer.dll`.
On the Kinetic 2025.2 lane, CustomizationStore reads lengths as nullable Int64 values through query materialization.
Its root listing reads only folder strings, then deduplicates and sorts them with ordinal comparison.
The EF Core lane keeps binary SQL collation.
Each lane declares CallLib contract 1 with CallUBAQ.
Each lane declares Silica contract 2 for the providers that reference Silica.
Nine libraries embed the Silica acquisition and accept only that contract: FerrySandbox, FerryZip, FerryCustomizationStore, FerryLogs, FerryWindowsEvents, FerryPostingLogs, FerryBOExport, FerryDbExport and FerrySsrs.
Upgrade Silica and every one of those libraries you have installed in one change.
If Silica moves to a new contract while one of them stays on an older build, that library refuses every call with "Unsupported Silica contract".
No dependency implementation is bundled.
A target name does not certify every patch release in its version family.

The Kinetic 2024.2 lane is tested on application and database version `11.3.200.39`, with native package version `4.3.200`.
An application or database version is not the package ICE version.
Inspect the native export of the target before you select the ICE version.
The older Sandbox assembly on that lane exposes only UserData and CompanyData.
Discover the folder values from the installed descriptor.

## Configure the packages

Read [components and library packages](PACKAGES.md) for the components, import order and updates.

The supplied packages use company `FERRYDEMO` and owner `FERRYOWNER`.
These values are examples.
Do not create an account or company only to match them.

The recommended default is to import the packages as shipped.
Then set the owner and the company mapping in Epicor Function Maintenance, as the [checklist](#administrator-checklist) says.
Rebuild with the receiving owner and company before import only when you need installation-specific packages.

For installation-specific packages, run:

```text
python scripts/build-native.py --target epicor-12.2-efcore --company YOUR_COMPANY --owner YOUR_OWNER --include-evidence --node /path/to/node --out-dir /path/to/packages
python scripts/build-native.py --target epicor-12.1-ef6 --company YOUR_COMPANY --owner YOUR_OWNER --include-evidence --node /path/to/node --out-dir /path/to/packages
python scripts/build-native.py --target epicor-11.3.200-ef6 --company YOUR_COMPANY --owner YOUR_OWNER --include-evidence --node /path/to/node --out-dir /path/to/packages
```

Use your actual Python and Node executable paths.
Supply the company ID and Function owner ID explicitly.
The builder needs Node to generate FerryClient.
It does not contact Epicor.
Building does not compile the C# in Kinetic.

Every output directory includes `build-manifest.json`.
It records the target, version, EF and native API selection, package and code hashes, and a build-only qualification status.
The builder refuses a directory that holds another target's manifest.
`--target` cannot be combined with version, EF or native API overrides.
`--out-dir` selects another isolated directory.
Packages go to the target-specific output directory when `--out-dir` is absent.

The builder composes `server/TypedBridge.template.cs` around each reviewed in-process core.
Import the generated complete body.
The individual core files are not standalone v2 Functions.

Validate the generated EFXJ files with your normal package validation tooling before import.
The packages are source artifacts.

### Custom builds

A custom build uses `--epicor-version <native-version> --file-store-ef <efcore|ef6>` instead of `--target`.
It can select `--native-api ice-4.3.200` explicitly. The default native API is `current`.
EF Core is the custom-build default.
The default output is `dist/native/custom-<native-version>-<ef>/`.
A non-current native API adds its profile name to the output directory.
A custom build is not qualification of that target.
Do not select a target from an old library package stamp.
Do not assume that optional providers work on EF6 without a check.

### Browser client

Ferry maintains the `FerryClient/Get` companion.
The builder bundles the browser source with Node, selected by `--node <node-executable>` or PATH.
Its `browser-client/` artifacts and manifest descriptor keep the public contract, SHA-256 and UTF-8 byte length.
Install `FerryClient.efxj` for consumers that acquire the installed client.
It has no extra references and no database access.
The [SDK guide](SDK.md#installed-browser-client) describes how a consumer uses it.

Consumers can acquire the installed client without embedding or pinning a Ferry release.
FerryClient is tested on Kinetic 2025.2 and 2024.2.
On Kinetic 2024.2 the tests include an ordinary user's authenticated transfer and cleanup.
Browser policy, framework startup and application acceptance remain with the consuming application.

### Optional evidence packages

Add `--include-evidence` to a target build to generate FerryLogs, FerryWindowsEvents, FerryPostingLogs, FerryBOExport, FerryDbExport and FerrySsrs.
Each starts unpublished.
The manifest labels their qualification separately from the default providers.
Building an older lane does not establish native compatibility of these services, mapped entities or Windows assembly.

All six reference Newtonsoft.Json, System.Xml.XDocument, System.Xml.ReaderWriter, Silica contract 2 and Ferry.
Each also has its own references:

| Provider | Additional references and access |
|---|---|
| WindowsEvents | System.Diagnostics.EventLog. Channel access needs a Windows receiving host. |
| PostingLogs | `ERP:BO:PeLogViewer`. |
| BOExport | ICE BO SysActivityLog, SysTask, SysTaskLog, MailLog, SysActivityTracker, ChgLog and ERP BO CRMCall, GlbAlert, AlertLog. No direct database access. |
| DbExport | DirectDBAccess 1 with read-only ICE.ChgLog, SysActivity, SysActivityDetail and SysActivityReportRender references on newer targets. The Kinetic 2024.2 build excludes SysActivityReportRender and refuses that profile. It does not inherit business-object row security. |
| Ssrs | Native ReportMonitor and SysTask services. No direct database access. |

Select the actual receiving system before import.
Inspect existing library and dependency state, and back up replacements.
Check the composed bodies and an exact independent readback.
Check profile, channel and parent scope as administrator and as the intended ordinary caller.
Check stable capture, read and export, then exact cleanup.
Promote only the required providers.
Configuration changes, consumer screens, log migration and report-output retrieval are outside these packages.
Read [evidence usage](EVIDENCE.md) for the shared checks.

The evidence providers are tested on Kinetic 2025.2 with all 14 installed libraries.
Those tests cover exact compilation and export comparison, 12-provider dispatch, selected runtime as an administrator and exact cleanup.
Authenticated sessions without a tenant label can use evidence captures within receiving-deployment storage.
WindowsEvents refuses to run on a host that is not Windows.
Positive Windows event and posting-log sources and ordinary-user acceptance are not tested.
Rebuilt packages for other lanes do not inherit this native evidence.

## Import and check

1. Export the existing libraries before replacement.
2. Import the matching packages in Epicor Function Maintenance.
3. Set the intended owner and company mappings.
4. Check each reference.
5. Compile the libraries.
6. Export the installed libraries.
7. Compare their source and signatures with the intended packages.
8. Test access through Ferry with the intended caller.

The detailed procedure follows.

1. Inspect the version of the receiving server and select the matching target.
   Read the metadata of each target library.
   Export and keep a validated backup of every existing library before you change it.
2. Review package identities, owner, owning company and allowed company mappings.
   Review references, Function signatures and bodies, permissions, and published and enabled flags against that target.
   Build with the receiving company and an intended owner that exists there.
3. Import each package in Epicor Function Maintenance.
   The matching Call pair and the required Silica library must already be available.
   For an overwrite, use the current digest or revision guard of the target.
   Treat a lost import response as uncertain.
   Inspect the target before any retry.
4. Inspect persisted import and compilation diagnostics.
   Resolve compilation and reference failures before you enable or promote a library.
   Set the intended owner and allowed receiving-company mapping through the supported workflow.
   Read them back independently.
   The workflow can require demotion to edit ownership or mappings.
   Then demote only the affected library, revalidate it and restore its intended publication state.
5. Export the destination libraries again.
   Confirm the final owner, mappings, references, signatures and composed C# bodies.
6. Invoke `plugins.list` through `Ferry/Dispatch` in the receiving company as the intended caller.
   Confirm every required exact `LibraryID/FunctionID`, and inspect any discovery errors.
   Exercise supported reads, writes and recovery on unique synthetic resources.
   Then verify their exact cleanup independently.
   Use each installed descriptor to determine supported operations.
   After an update, a provider can show its previous description for a moment.
   The server may still run the previously compiled library.
   Call `plugins.refresh` again before you rely on a new capability.

Ferry and FerryClient are published entry points.
Keep all 20 providers enabled and unpublished.
Ferry dispatches provider calls under the current caller through Call.
Native access rules still apply.

Provider libraries normally stay unpublished, enabled, public and company-mapped.
Their provider Functions stay enabled, public and valid.
Discovery accepts either publication state and calls providers through Ferry under the current caller.
Publish a provider only for an explicit, scoped exception.
Installation does not imply promotion.

An import can change company mappings.
Check the stored mappings after import.
Do not assume that a successful import preserves every setting.

Native import and readback, Function execution, and ordinary-user access are distinct checks.
FileStore publishes whole objects and creates whole snapshots.
FileTransfer downloads whole buffers.
Usable sizes therefore depend on the installation.
Measure them there rather than assume them.

### Receiving an exported library

A kept library export can contain backup exports with the exporting user's owner, source company and company mappings.
The builder also emits `Mode: Backup`, with its explicit `--owner` and `--company` arguments.
Those fields are not a receiving-site setup procedure.
Do not strip `Owner`, substitute an empty tenant, or change export mode by hand.
Those edits do not establish a valid native import route.

| Receiving check | Required evidence and response |
|---|---|
| Ownership and maintenance rights | Read back the installed owner and owning company. Verify that the intended maintainer can manage the library through the supported ownership and security workflow. A workaround reported at another site is not qualification of this target. |
| Allowed company mappings | Inspect each selected Ferry library and its dependencies for an allowed mapping to the actual receiving company. A mapping to the exporter's company does not provision a different company. Preserve other authorized mappings. |
| Disabled or invalid state | Compare the exported flags with the installed library and Function flags. An import or compile failure can leave disabled state. Keep its diagnostics and fix the actual dependency or compile error before activation. A package with `Disabled=false` does not prove enabled receiving state. |
| Publication and discovery | Verify final promotion, public visibility, caller access and `plugins.list` in the receiving company. Preserve the exact HTTP or native error if discovery or invocation fails. A 404 alone does not identify the missing prerequisite. |
| Catalog company scope | Dispatch rebinds the deserialized query tables and mapping criterion to `Session.CompanyID` before execution. Company text in an older serialized template is not the runtime company. Inspect actual mappings and discovery results before changing query text. |

### Archives kept after a separator failure

ZIP archives or CustomizationStore snapshots can remain after a separator-related close failure in an older provider.
Install and verify the corrected composed provider through the same controlled workflow.
Record the raw `GetFiles` and `GetDirectories` paths of the receiving server and the exact kept journal.
Do this before you diagnose the trigger.
Reconcile unresolved saves under their original IDs.
Then retry close for those same owned IDs.
A separator error is not permission to remove unknown resources.
It is not a reason to reinstall a consumer to generate replacement IDs.
Read the [recovery guide](RECOVERY.md) for the general rules.

## Rollback

If an import fails or its response is uncertain, export and inspect the current library state first.
Restore only the validated backup of the affected library, with a fresh target guard.
Export and verify it again.
A library rollback does not delete FileStore rows.
Delete test rows only by exact ID and current revision.
Keep compatible journal readers when you roll back an I/O extension.

## Native differences

The `4.3.200` BPM contract lacks `GetEndOfLineSequence` and `GetDBEntityList`.
The descriptor omits the corresponding authoring operations.
The classic BPM profile refuses native writes except directive copy.

The Kinetic 2024.2 native API profile adapts the FileTransfer path inventory explicitly.
It uses an empty FileTransfer root identity.
Efx on that profile uses the actual `4.3.200` field catalog and the native XML workflow format.
Its descriptor excludes the editor operations that the native API does not provide.

Other profiles keep their operation-specific checks.
Read the installed descriptor before you request an operation.
An unavailable operation must not trigger an automatic alternative write.

## Provider notes

Every lane writes provider packages unpublished by default.
A provider needs no promotion, because the published Ferry host dispatches it.
Each provider below lists its references and the checks to run on a receiving system.

Ferry compiles the composed bodies of each provider under C# 7.3 against Kinetic client contract assemblies, with fixture checks.
That is local source evidence, not compilation in Kinetic.

### ZIP and CustomizationStore

Install Silica and Ferry first.
Verify final source, signature, references, mappings and authenticated caller behavior through the published Ferry host.
ZIP requires System.IO.Compression.
CustomizationStore requires an updatable `ICE.CustomizationStore` reference and DirectDBAccess 2.
It also requires the EF reference for its lane:

- EF Core: Microsoft.EntityFrameworkCore.Relational, for binary grouping.
- EF6: EntityFramework.SqlServer, for lengths and client-side ordinal folder grouping.

Read the [ZIP guide](ZIP.md) and the [CustomizationStore guide](CUSTOMIZATIONSTORE.md).

### ServerReferences

ServerReferences uses `ICE:BO:BpMethod` and `ICE:Lib:EcfTools`.
It has no direct database access.

### Efx

[Efx](EFX.md) is experimental.
The package references the native EfxLibraryDesigner, BpMethod and EcfTools services.
It also references Newtonsoft.Json, Newtonsoft.Json.Bson and System.IO.Compression.
It has no Silica dependency and no direct database writes.
Install the matching composed host and SDK when you check mutation effects and structured error records.

Supported Efx writes are tested on Kinetic 2025.2.
Five owner, lock, release and regeneration operations stay unavailable.
On Kinetic 2024.2, authoring, the linked XML workflow and distribution installation are tested with administrator rights.
Accounts without administrator rights are tested for backend access and native Efx refusals there.

### Bpm

[Bpm](BPM.md) is experimental.
Every lane builds FerryBpm unpublished.
The package references the native BpMethod and BAQDesigner services.
It also references Newtonsoft.Json, System.IO.Compression, System.Xml.XDocument and System.Xml.ReaderWriter.
It has no table references, no Silica dependency and DirectDBAccess 0.

Native writes are enabled on the Kinetic 2026.100 and 2025.2 lanes.
The Kinetic 2024.2 lane refuses them, except directive copy.
The Kinetic 2025.2 package rejects protected imports and known bodyless directive imports before native mutation.
Unpublished discovery and dispatch are tested as the library owner on Kinetic 2026.100.
Owner writes are tested on Kinetic 2025.2.
Ordinary-user access is not tested.

To replace an installed package, import it with the overwrite mode `Force`.
On a new installation or lane, install it unpublished before any publication.
Read back its source, signature, references and mappings.
Then, as the intended caller, run reads, save a disabled directive on an owned fixture, and clean it up.

### Baq

[Baq](BAQ.md) is read-only.
Every lane builds FerryBaq unpublished.
The package references the native BAQDesigner and DynamicQuery services, Newtonsoft.Json and System.IO.Compression.
It has no table references, no Silica dependency and DirectDBAccess 0.

Baq is tested on Kinetic 2026.100.
There, the import reports no compile errors or warnings.
The published host dispatches the unpublished provider.
On Kinetic 2024.2, compile, discovery and read-only smoke checks pass.
On a new installation or lane, install it and read back its signature, references and mappings.
Then, as the intended caller, run a listing, one export capture and one small results capture, and close the captures.

### Table

[Table](TABLE.md) is read-only.
Every lane builds FerryTable unpublished from the same source.
The package references the native BAQDesigner and DynamicQuery services and Newtonsoft.Json.
It has no table references, no Silica dependency and DirectDBAccess 0.

Table is tested on Kinetic 2026.100, where it imports unpublished with no errors.
On Kinetic 2024.2, compile, discovery and read-only smoke checks pass.
The Kinetic 2025.2 lane is build-only.
On a new installation or lane:

1. Install it and read back its signature, references and mappings.
2. As the intended caller, run `table.describe` on one table, a `rows.query` page, and one small capture.
3. Close the capture.
4. Check that a caller without access to a table or field is refused as you expect.
   This refusal is not tested.

### Reports

[Reports](REPORTS.md) reads and writes report definitions and layouts.
Every lane builds FerryReports unpublished.
It has DirectDBAccess 0, no table references and no Silica dependency.
Its references are:

- The native Report, RptDataDef, CustomReportStoreHistory, StructuredOutputDefinition and DynamicQuery services.
- The FileTransfer library.
- Newtonsoft.Json, System.IO.Compression, System.Xml.XDocument and System.Xml.ReaderWriter.

Reports is tested on Kinetic 2026.100.
On Kinetic 2024.2, compile, discovery and read-only smoke checks pass.
On a new installation or lane:

1. Install it and read back its signature, references and mappings.
2. Run the reads and one export package as the intended caller.
3. Check each write you need on an owned fixture: a copied style in a named test folder.
4. Record what stays behind, because the report server cannot delete layouts natively.
5. Close captures, inputs and operations.

### ReportStore

[ReportStore](REPORT-STORE.md) is read-only.
Every lane builds FerryReportStore unpublished.
The EF6 lanes also reference `EntityFramework.SqlServer.dll`.
Unlike the other providers, it has read-only database access, DirectDBAccess 1.
It has one read-only table reference, `ICE.CustomReportStore`, plus Newtonsoft.Json.
The server would also compile it with access 0 and the table reference.
The Check Syntax command of the Kinetic 2025.2 and later designer needs access 1 to see `Db`.

There is no local test harness, because the entity type of the store exists only on the server.
ReportStore is tested on Kinetic 2026.100, where the typed query compiles and runs.
The package imports there with no errors or designer warnings.
On Kinetic 2024.2 and 2025.2, compile, discovery and read-only smoke checks pass.
On a new installation, install it and read back its signature, references and database access.
Then run `store.list` and one `drift.check` as the intended caller.

### Attachments

[Attachments](ATTACHMENTS.md) is read-only.
Every lane builds FerryAttachments unpublished.
The package references the native Attachment, XFileRef and DocType services, Newtonsoft.Json and System.IO.Compression.
It has no table references, no Silica dependency and DirectDBAccess 0.

Attachments is tested on Kinetic 2026.100, with 0 compile errors and warnings.
The published host dispatches it there.
On Kinetic 2024.2, compile, discovery and read-only smoke checks pass.
On a new installation or lane, install it and read back its signature, references and mappings.
Then, as the intended caller, run these operations:

- `docTypes.list`.
- `attachments.list` for one record.
- `files.check` over a sample.
- One single-file capture and one multi-file capture.

Close the captures afterward.
Attachments live in the configured storage of the receiving system, which can be SharePoint.
A check there reads real documents.

### SystemMonitor

[SystemMonitor](SYSTEM-MONITOR.md) works on the caller's rows, and on every user's rows for a security manager.
Every lane builds FerrySystemMonitor unpublished.
The package references the native SysMonitor, SysMonitorTasks, SysTaskLog, ReportMonitor, UserFile, DynamicReport, BAQReport and SysPrinter services.
It also references Newtonsoft.Json.
It has no table references, no Silica dependency and DirectDBAccess 0.

SystemMonitor is tested on Kinetic 2026.100 as the library owner.
The import there reports no compile errors or warnings, and the independent readback matches.
A successful task cancel and printing are not tested.
On Kinetic 2024.2, compile, discovery and read-only smoke checks pass.
On a new installation or lane, install it and read back its signature, references and mappings.
Then, as the intended caller, run the reads, submit one harmless BAQ report, and `delete` that output.
Exercise `task.cancel`, `schedule.remove` and printing only on task-owned fixtures.
Print only to a printer you may use.
Check each result with a fresh read.

### Ssrs report history

Build FerrySsrs with `--include-evidence` for the matching lane.
It uses ReportMonitor and SysTask service references, Ferry, Silica and common JSON and XML assemblies.
Its database access is zero.
Keep the provider unpublished and map it only to the intended company.
Read the [report history guide](SSRS.md) for the difference between native checks and intended-user checks.
No external SQL connector or new browser client is required.

## I/O extension 1

Build each target lane from current source for I/O extension 1.
Keep the lane-specific CallLib, CallUBAQ and Silica dependencies.
Upgrade the host and the selected provider adapters together before you use the coordinated SDK operations.
Local compilation and package generation are not proof of compilation or runtime behavior in Kinetic.
Keep compatible journal readers on rollback.

## Lane qualification

The Call dispatch route is tested on Kinetic 2026.100 and 2025.2 hosts.
Authenticated transfers and cleanup through FileStore and Sandbox are tested on Kinetic 2025.2.
The Kinetic 2024.2 lane is tested with separate native readback, compiler, runtime and cleanup checks.
These results apply to the tested package bytes.
They do not prove a rebuilt package or another installation.
Check every receiving installation yourself.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
