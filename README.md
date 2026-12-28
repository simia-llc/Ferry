# Ferry

Ferry moves and manages files through Functions in Epicor Kinetic.
It provides a JavaScript SDK and 20 storage, data, report, and evidence providers.
It transfers bytes in resumable pieces, checks the finished content, and reports a verified result.

Applications supply authentication and business rules. Ferry checks transfer state, file identity, and content hashes.

The host owns the transfer protocol and common file metadata.
Each provider owns its location format, extended metadata, storage operations, and backend behavior.
Applications supply an authenticated Function caller, byte sources and sinks, and their own presentation and business rules.

SDK 1.0.0 uses native DataSets for structured inputs and outputs, with one row per file or folder.
Success, error and paging outputs are separate and typed.
Transport control facts use scalar tables.
Explicitly requested native text or JSON content remains content.

## Terms

| Term | Meaning |
|---|---|
| Lane | One build of the native packages for one Kinetic version family, such as `epicor-12.2-efcore`. Use the lane that matches your server. |
| Native API | The version of the server programming interface that a lane compiles against, such as `5.2.100`. |
| `ferry/2` | The Function signature of the Ferry host: typed DataSets in and out, with Base64 only for file bytes. |
| Descriptor | The description that each installed provider returns: its operations, location fields and capabilities. |
| Call | CallLib and CallUBAQ, a separate product. Ferry uses it to call providers as the current user. |
| Silica | A separate library that gives some providers native file access. |
| Library package | One `.efxj` file per Ferry library and lane, in `dist/native/<lane>/`. Simia Setup installs them for you. |
| Publish | Promote a Function library to production so that REST callers can call it. |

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

## Start

1. Read the [installation guide](docs/INSTALL.md).
2. Select a [provider](docs/PROVIDERS.md).
3. Read the [SDK guide](docs/SDK.md). It shows how to write the `invoke` function that calls Ferry.
4. Review [recovery rules](docs/RECOVERY.md) and the [error codes](docs/ERROR-CODES.md).
5. Check the [release status](docs/RELEASE-STATUS.md).

The SDK guide is the starting page for developers.
The [handbook](docs/HANDBOOK.md) explains the concepts in plain English.
The [usage guide](docs/USAGE.md) gives recipes.
The [SDK reference](docs/SDK-REFERENCE.md) lists every method and option.

Install with Simia Setup, or import the [library packages](docs/PACKAGES.md) yourself.
The components are Core, Storage, Archives, Development, Evidence, Data, and Reports.

The source includes the host, providers, SDK, TypeScript declarations, and native builders.
The `dist/native` directory contains packages for three native API profiles.

| Package lane | Kinetic release | Native API | Database query provider |
|---|---|---|---|
| `epicor-11.3.200-ef6` | 2024.2 | 4.3.200 | EF6 |
| `epicor-12.1-ef6` | 2025.2 | 5.1.100 | EF6 |
| `epicor-12.2-efcore` | 2026.100 | 5.2.100 | EF Core |

Each lane includes 22 libraries and 23 Functions.
FerryClient supplies two Functions: `Get` and `GetTypes`.

## JavaScript quick start

Use Node.js 22 or later for Node applications and the file helpers.
The core SDK and Blob source also work in a modern browser.
Install the release directory as a local dependency.
The package is not published to the public npm registry.

```js
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';
import { createBlobSource } from '@simia-llc/ferry/blob-source';

// invoke is the application's authenticated Function caller. See docs/SDK.md.
const ferry = createFerry({ call: createEpicorCall({ invoke }) });
const discovered = await ferry.plugins.list();
if (!discovered.ok) throw Object.assign(new Error(discovered.error.message), discovered.error);

const plugin = 'FerryStorage/FerryPlugin_FileStore';
if (!discovered.value.plugins[plugin]) throw new Error('FileStore is unavailable');

const requestId = crypto.randomUUID(); // Persist with source/destination for recovery.
const uploaded = await ferry.upload({
  requestId,
  source: createBlobSource(file),
  destination: { plugin, location: { fileName: file.name } },
  requestedChunkBytes: 256 * 1024
});
if (!uploaded.ok) throw Object.assign(new Error(uploaded.error.message), uploaded.error);

const details = await ferry.files.stat({ plugin, location: uploaded.value.destination.location });
```

The example chunk size is a caller choice, not a measured service limit.
The host reports the admitted size.
SDK operations return `{ ok: true, value }` or `{ ok: false, error }`, including access denials.

## Providers

- File storage: [FileStore](docs/FILESTORE.md), [Sandbox](docs/SANDBOX-IO.md), [FileTransfer](docs/FILETRANSFER.md), [ServerReferences](docs/SERVER-REFERENCES.md) and [CustomizationStore](docs/CUSTOMIZATIONSTORE.md).
- Archives: [ZIP](docs/ZIP.md) for managed ZIP creation and entry management.
- Development: [Efx](docs/EFX.md) for Function libraries and the experimental [Bpm](docs/BPM.md) for BPM directives.
- Data: the read-only [Baq](docs/BAQ.md), [Table](docs/TABLE.md) for rows from any BAQ-queryable table, and [Attachments](docs/ATTACHMENTS.md).
- Reports: [Reports](docs/REPORTS.md) for report styles, RDDs and SSRS layouts, and the read-only [ReportStore](docs/REPORT-STORE.md) for the custom report store and drift.
- Operations: [SystemMonitor](docs/SYSTEM-MONITOR.md) for tasks, schedules, report outputs and BAQ reports.
- Evidence: the optional [evidence providers](docs/EVIDENCE.md) add [Logs](docs/LOGS.md), [WindowsEvents](docs/WINDOWS-EVENTS.md), [PostingLogs](docs/POSTING-LOGS.md), [BOExport](docs/BO-EXPORT.md), [DbExport](docs/DB-EXPORT.md) and [Ssrs report history](docs/SSRS.md).

The [provider guide](docs/PROVIDERS.md) compares supported actions, identity, memory use and build availability.

The evidence providers share source discovery, immutable capture and read ownership, exact typed export and evidence-bundle helpers.
Build them explicitly with `--include-evidence`.
Investigation screens and log migration remain outside Ferry.
The report history provider reads the current user's reports and recorded task duration.
It does not claim SSRS phase timings.

## I/O extension 1

I/O extension 1 adds optional server-side helpers for copy, move and batches.
It needs a host and providers built from this release.
The SDK provides owned readers, verification, checkpointed listing and walks, durable copy and move, and other mutations.
It also adds sealed batches and immutable archive edit conveniences.
Native signatures remain `ferry/2`.
Coordinated workflows require an installed host and provider I/O extension 1.
Package and source completion is separate from native deployment and consumer adoption.

## Source

See [the source map](docs/SOURCE.md) to modify Ferry.

`server/Dispatch.cs` and the C# files under `plugins/` are native operation cores.
The builder composes each with `server/TypedBridge.template.cs` to create the complete typed Function body.
The host library `Ferry` has two Functions: the published `Dispatch` and a private `IoFramework`.
`IoFramework` holds the I/O, batch and bundle code.
`server/host.mjs`, `server/node-staging.mjs`, and `plugins/filestore.mjs` are executable protocol and reference adapters.
Package generation and local tests do not substitute for native compilation or access testing.

## Agents

AI agents can use Ferry and Inlay through the [Ferry MCP server](https://github.com/simia-llc/ferry-mcp), a separate repository with its own guide and agent skill.
The [Ferry AI skill](skills/ferry/SKILL.md) works on its own and carries this release's documentation.
Copy the `skills/ferry` folder into your assistant's skills folder.
Follow [the contribution standard](CONTRIBUTING.md) for each change.

## Security

Read [SECURITY.md](SECURITY.md) to report a vulnerability.

## License

Copyright 2026 Simia LLC. Licensed under the Apache License, Version 2.0.
Read [LICENSE](LICENSE) and [NOTICE.md](NOTICE.md).
Dependencies keep their own licenses.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
