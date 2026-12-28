# ServerReferences

## What it is for

ServerReferences lets an application browse the assembly reference catalog of Epicor Kinetic.
It can download an available compiled program file, usually a DLL.
Use it to inspect or export a reference that the server knows by name.
It never installs, replaces, activates or deletes an assembly.

There are two separate checks.
The catalog can contain a name even when the byte service cannot supply that file.
So a successful listing does not promise a successful download.
The file length is unknown until the provider captures the content.

| Action | Support |
|---|---|
| List and inspect catalog names | Yes, without fetching DLL content |
| Download available content | Yes, through a managed snapshot |
| Read bytes without a snapshot | Unavailable |
| Browse directories, upload, edit metadata or delete assemblies | Unavailable |

```mermaid
flowchart TD
    Catalog[Browse reference names] --> Select[Select exact returned location]
    Select --> Capture[Ask native service for assembly bytes]
    Capture --> Missing[No content: report unavailable]
    Capture --> Snapshot[Complete temporary snapshot]
    Snapshot --> Download[Read verified ranges and save]
    Download --> Close[Close the snapshot]
```

`FerryServerReferences/FerryPlugin_ServerReferences` is a flat, read-only provider.
It uses the native `ferry/2` Function signature.
The Ferry host discovers it like any other provider and has no routing specific to it.

## Catalog and identity

The provider calls `Ice.BO.BpMethodSvc.GetAvailableReferences` with `referenceGroup: "Assemblies"`.
The exact returned **Name** is the identifier passed to `Ice.Lib.EcfToolsSvc.GetAssemblyBytes(assemblyId)`.
A location is `{ "assemblyId": "Newtonsoft.Json" }`, not a filename or a file system path.
The identifier is the complete catalog name, and it is case-sensitive.
Preserve its case, and do not rebuild it from a display filename.
In native requests, use a one-row `Location` table with `AssemblyId`.
File results expose `Location__AssemblyId`.

The catalog fields `Name`, `FileName` and `Version` are kept as `Provider__Name`, `Provider__FileName` and `Provider__Version`.
Other returned scalar catalog fields are also kept as provider metadata.
The common `FileName` comes from the catalog.
Unknown length, MIME type, revision, timestamps and authors are `DBNull`, which is null through the SDK.
A catalog version is metadata, not a revision token.
Do not treat an unknown size as zero.

`list` and `stat` never request assembly bytes.
`stat.exists` means that the exact identifier is in the catalog.
It does not prove that the content can be retrieved.
A missing identifier returns `exists: false` from `stat` and `NOT_FOUND` from `read.begin`.
A listed reference for which the byte service returns null or empty content fails with `REFERENCE_UNAVAILABLE`.
Backend exceptions use the shared Ferry typed error classification and keep the relevant native context.
Failure outputs contain no file bytes or successful result data.

This catalog of native references is separate from the CustomizationStore record catalog.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Native descriptor with the operations below, location and metadata fields, and capabilities. |
| `list` | read | Full metadata catalog in ordinal `Name` order. Filters apply before paging. |
| `stat` | read | Exact, case-sensitive catalog `Name` lookup. Metadata only. |
| `read.begin` | ownedState | One native whole-assembly retrieval into a managed UserData snapshot. Requires a snapshot GUID from the caller. |
| `read` | read | Bounded seek and read from that snapshot. Requires the same location and snapshot GUID. |
| `read.status` | read | Reports the state of an existing caller-owned capture without fetching the assembly again. |
| `read.acquire` | read | Native callers only. Returns a copy capability for an open snapshot. |
| `read.close` | ownedState | Removes the copied bytes and ready state of the snapshot and keeps a small closing receipt. Repeated close succeeds. |

The provider does not offer publication, replacement, metadata updates, reconciliation or deletion of server assemblies.
Its only writes are its own temporary snapshot files.
The catalog is a read-only copy source.
Catalog entries have logical identity and no physical traversal links.

## Listing

Listing takes a positive `PageSize`, an optional `Cursor` and a `Kind` of `file`, `directory` or `both`.
It also takes a case-insensitive `NameContains`, applied to the catalog `FileName`.
A directory-only listing returns an empty `Files` table.
This flat provider refuses `Recursive: true` and a nonempty list location.

Offset cursors enumerate a fresh ordered catalog.
Each cursor is tied to its `Kind` and `NameContains`.
A cursor sent with different filters fails with `CONFLICT`.
A malformed cursor fails with `INVALID_REQUEST`.
Treat the cursor as opaque.
Bare numeric cursors from earlier builds are refused, so restart the listing.
Concurrent catalog changes can shift pages, because a listing is not a snapshot.

Every list call reads the whole catalog, whatever the page size.
So small pages are the slow way to read it.
`describe` says so with `wholeCatalogListing: true`.
A consumer that wants every row should ask for the rest in one large page.
Fewer, larger pages read the catalog faster than many small ones.

## Snapshot and memory behavior

`GetAssemblyBytes` returns a complete `byte[]` in the native service contract.
Its REST `returnObj` is Base64 when content is returned.
This whole-buffer allocation is unavoidable at the initial capture.
The provider writes the buffer once to a snapshot file in the UserData folder of the caller.
It stores the length and SHA-256 in its state and releases the buffer when the Function call ends.
Later reads allocate only their returned range plus Base64 and output overhead.
No guessed total size or arbitrary chunk size limit is advertised.
Byte array and Function transport limits still apply.

The GUID identifies the snapshot session, and `ContentSha256` identifies its content.
`Revision` stays null.
State binds the exact provider location, company, user and session.
The UserData scope supplies user isolation.
An exclusive snapshot lock serializes capture, range reads and close.
A repeated begin reuses a completed snapshot without consulting the live catalog or fetching bytes again.
An interrupted begin keeps owned state for close and recovery under the same ID.
Close can discharge owned state after source deletion and after a lost or incomplete begin.

Close works like the FileTransfer close.
It first checks the snapshot folder for unknown files or folders and refuses with `RECOVERY_REQUIRED` if it finds any.
It writes a closing receipt before it deletes the content and state files.
The lock file, the owner record and the closing receipt stay.
The lock and the folder are never deleted.
A later `read.begin` with that closed ID fails with `CONFLICT`.
So a delayed retry cannot recreate a snapshot after close.
Use a new snapshot ID for a new capture.
Retained receipts are small and have no automatic expiry.

Every range returns `Result.Offset`, `BytesRead`, `ByteLength` (the total snapshot length) and `Sha256` (the chunk hash).
It also returns `ContentSha256` (the whole snapshot hash), `Revision` and `Location__AssemblyId`.
Bytes appear only in `oBase64`.
A request beyond the end returns an empty range with the requested offset and zero bytes read.
That range keeps the total length and carries the SHA-256 of empty bytes.
Negative offsets and nonpositive lengths are refused.

A direct `read` requires a snapshot and reports `INVALID_REQUEST` if it is omitted.
This prevents an accidental whole-DLL retrieval for every chunk.
`describe` advertises `snapshotRequired: true`, `readSnapshot: true` and `wholeObjectBuffering: true`.
It also advertises `rangeRead: false`, because the underlying service is not a range service.

The SDK `download` performs this lifecycle automatically.
It lets a location-bound snapshot establish a previously unknown size before it prepares the sink.
It validates any known size and revision, verifies hashes and attempts close even after a lost begin response.
The host Function and the native signature need no update for this provider.

A capture stays stable after it is acquired.
It is not an atomic snapshot of an external file.

## Working example

```javascript
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';
import { createFerryFileSink } from '@simia-llc/ferry/node-files';

const must = result => {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
};
const ferry = createFerry({ call: createEpicorCall({ invoke }) }); // authenticated caller
const plugin = 'FerryServerReferences/FerryPlugin_ServerReferences';
const page = must(await ferry.files.list({
  plugin, pageSize: 500, nameContains: 'Newtonsoft'
}));
// selected is an actual file chosen by the application from page.files.
// download opens the snapshot, verifies the bytes and closes the snapshot.
const receipt = must(await ferry.download({
  requestId: downloadRequestId,
  source: { plugin, location: selected.location },
  requestedChunkBytes: 65536,
  sink: createFerryFileSink('Newtonsoft.Json.dll')
}));
```

For explicit ranges, call `read.begin` and `read.close` through `plugin.call`.
Pass the location and the snapshot ID, and keep the GUID even if the begin response is lost.
Pass `{ snapshotId }` as the **fifth** argument to `ferry.files.read(source, offset, length, signal, options)`.
Always close in a `finally` or recovery path.
Snapshots have no background expiry, so an abandoned session needs a close with the same ID.
A successful download may separately report pending cleanup.

Discover the provider under the intended caller before relying on it.
Published state, company mapping and service reference metadata do not prove that the intended user can call it.

## Troubleshooting and cleanup

| Result | Meaning and action |
|---|---|
| Stat says absent | The exact Name is not in the current catalog. Refresh the selection |
| `REFERENCE_UNAVAILABLE` | The name exists, but the native byte service supplied no content. Do not substitute another assembly |
| Snapshot ID required | Use `download`, or begin a snapshot before direct ranges |
| Source location mismatch | Keep the original Name and snapshot ID, because they are bound together |
| `RECOVERY_REQUIRED` on close | The snapshot folder holds unknown files. Remove only the unknown obstacle and retry the same close |
| `cleanupPending` | Retry the exact snapshot close with its original location and ID |

Closing a snapshot removes the temporary copy.
It does not remove the installed server assembly.
Keep this distinction in application labels.
"Release download copy" and "delete assembly" are different operations, and only the first exists here.

## Permissions

The provider calls the native catalog and assembly services as the signed-in user.
Native access rules decide what the caller can read.
Read-only describes the provider contract, not a permission bypass.
A catalog entry does not grant access to unrelated server paths.

## Build and verification

All maintained native targets build `FerryServerReferences.efxj`.
It references `Newtonsoft.Json.dll`, `ICE:BO:BpMethod` and `ICE:Lib:EcfTools`.
Direct database access is disabled.
Use the [installation procedure](INSTALL.md) and the native wire format in the [SDK guide](SDK.md).
A native service reference is a dependency, not proof that the intended user has permission.

Local tests compile the generated provider with service and Sandbox substitutes.
They verify that listing and `stat` retrieve no bytes, and that one fetch serves capture, repeated begin and ranges.
They also check stability after simulated source replacement, exact reconstruction and hashes, and bounds.
Unavailable content, filter-bound cursors and cleanup are covered too.
Cleanup tests include busy locks, unknown resources, interrupted begin and refusal of begin after close.
These substitutes are not native compilation evidence.

The provider is installed and run as an administrator on Kinetic 2024.2, 2025.2 and 2026.100.
On Kinetic 2026.100 the tests cover catalog lookup, stable capture reopen, a complete assembly copy and exact cleanup.
The copy check reads the destination SHA-256 back.
Administrator runtime results do not establish ordinary user access or backend capacity.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
