# FileTransfer

## What it is for

FileTransfer gives an application access to files through the FileTransfer and ServerPath services of Epicor Kinetic.
Use it when those services expose the required location, such as a configured report or log folder.
Folder names and access depend on the installation.

It can browse, upload, overwrite, download and delete accessible files.
Uploads require explicit `onExists: 'overwrite'`, use the native service and verify the destination bytes.
Native permissions and folder configuration decide which locations are writable.
Metadata editing and revision-guarded replacement are not implemented.

| Action | Support |
|---|---|
| Browse, filter and recurse | Yes, for accessible configured roots |
| Download | Yes. A managed snapshot avoids fetching the full source for every chunk |
| Direct range read | Yes, but the backend still loads the whole file |
| Upload | Yes, with explicit overwrite only |
| Create only, conditional replace or edit metadata | Unavailable |
| Delete | Exact file only. Optional content guard (length and SHA-256). No revision guard or recursive directory deletion |

If Sandbox exposes the needed location and fits the work, select that provider explicitly.
Sandbox offers bounded native reads, creation and directory operations.

The native address is `FerryFileTransfer/FerryPlugin_FileTransfer`.

## Architecture and location

```mermaid
flowchart LR
    H[Ferry host] --> P[FileTransfer plugin]
    P --> R[ServerPath folder resolution]
    P --> F[FileTransfer service]
    F --> B[Configured server location]
    P --> S[UserData read snapshot]
```

A location is `{ folder: '<SpecialFolder-name>', path: 'relative/file.bin' }`.
The provider uses the installed service folder list and reports the names through discovery.
A listed root can still be unavailable, because it is unconfigured or denied to the caller.
A root `stat` asks the service whether the folder is available.
It does not declare existence from the folder list alone.

A non-root `stat` checks that the file exists, then lists its parent.
It answers `exists: false` when the path or any of its parent folders is missing.
On current targets the native folder listing refuses a missing folder.
The provider then checks each parent folder with listings that succeed.
A successful listing that lacks an ancestor proves that the path is absent, and no server path reaches the caller.
A listing that fails under a parent folder that does exist is still reported as an error.
The Kinetic 2024.2 adapter checks parent folders directly and needs no walk.

A location belongs to this provider.
It is never silently redirected to Sandbox.
Where the caller can choose either provider for an overlapping location, select Sandbox explicitly.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Reports fields, operations and capabilities. |
| `stat` | read | Reports whether a file or folder exists and returns its metadata. |
| `list` | read | Returns one page of files and folders, optionally including descendants. |
| `read` | read | Returns a byte range. The service loads the whole file for each direct read. |
| `read.status` | read | Reports the state of a download snapshot. |
| `read.acquire` | read | Native callers only. Returns a copy capability for an open snapshot. |
| `read.begin` | ownedState | Loads the file once into a download snapshot that the caller owns. |
| `read.close` | ownedState | Releases a download snapshot. |
| `publish` | publication | Writes a file with an explicit overwrite, then reads it back. |
| `reconcile` | publication | Settles the outcome of an uncertain publication. |
| `delete` | nativeMutation | Deletes one exact file, with an optional expected length and SHA-256. |

The provider does not advertise metadata editing or conditional replacement.

The native `UploadFile` method overwrites existing paths.
Ferry exposes that behavior through the explicit overwrite policy.
It does not claim atomic create-only or revision-guarded replacement.
The host refuses other policies before staging.
Folder list membership does not prove permission or configuration, and native errors stay visible.

All public results use the native typed contract.
File and folder records are in `Files`, other facts are in `Result`, and status, errors and paging are separate outputs.

## Listing and metadata

Listings contain files and directories.
Recursion is supported.
The common `kind` and case-insensitive `nameContains` filters apply before pagination.
Directories that do not match are still traversed during recursive searches.

Size and modified time come from the facts that the service supplies.
Creator, original creation time and atomic revision tokens stay unknown when the service does not supply them.
File and product versions can appear as provider metadata.
They are not a content revision guard.

Each page walks a fresh inventory once.
It keeps at most the candidates of the requested page, in ordinal path-segment order.
The opaque cursor binds the location and filters to the last returned path.
Numeric cursors from earlier builds must restart.
Keep all options unchanged while you follow a cursor.
Concurrent changes stay visible, because there is no frozen view or listing cache.
Ferry acquires ServerPath once for the whole walk inside its service callback.
Native directory results are still arrays.
There is no second sorted inventory and no repeated service acquisition for each directory.

### Entries that cannot be addressed

A directory can hold an entry whose name this provider cannot address.
Examples are a name that starts with `#`, or a name that contains `:`, `\` or control characters.
Empty, `.` or `..` segments, a segment that ends with a dot or a space, and `~` in the first segment also qualify.
The listing leaves that entry out instead of failing, and it does not walk the entry's subtree.
The page says so.
`page.incomplete` is `true`, `page.omittedEntries` counts what was left out, and `page.incompleteReason` explains it.
Show that to the user.
Do not treat the page as the full contents when you copy, delete or verify a folder.
The omitted entry still cannot be read, inspected with `stat` or deleted through FileTransfer.

On Kinetic 2024.2 the native inventory is flat and recursive.
The adapter validates the selected root and converts descendants to provider-relative paths.
It applies recursion, kind and name rules before keyset selection, and it excludes protected first segments.
It also leaves out and counts an entry that it cannot address.
Because the inventory is flat, it skips that entry's descendants without counting them.
A `.` or `..` segment from the native inventory still fails the listing, because it points outside the selected folder.
The service on that release can return an empty `FullName` for the selected root directory.
The adapter accepts that value only when the requested path is empty.
It requires exactly one root record and checks each descendant path.
Newer releases use the native folder listing instead.
This difference changes neither the overwrite contract nor snapshot ownership.

## Whole-buffer reads

`DownloadFile` returns a complete byte array.
So a direct range call loads the whole object and selects the requested range from it.
The requested range size does not bound that backend allocation.
Prefer an SDK download for repeated ranges.

For a managed download, `read.begin` loads the object once into a user and company scoped snapshot.
Later range calls read that copy, and `read.close` removes it.
The complete SHA-256 of the snapshot supports end-to-end download verification.
A snapshot copy whose length no longer matches its recorded state returns `INTEGRITY`.

```mermaid
flowchart LR
    A[DownloadFile whole buffer] --> B[Snapshot copy]
    B --> C[Range 1]
    B --> D[Range 2]
    B --> E[Later ranges]
```

## Upload to a native service location

Use the same SDK upload call and stable request ID as other providers.
`byteSource` supplies the immutable filename, byte length, SHA-256 and read function.
`ferry` uses the authenticated caller of the application.

```javascript
const result = await ferry.upload({
  requestId: crypto.randomUUID(),
  source: byteSource,
  destination: {
    plugin: 'FerryFileTransfer/FerryPlugin_FileTransfer',
    location: { folder: 'CompanyData', path: 'exports/example.bin' }
  },
  onExists: 'overwrite',
  requestedChunkBytes: 65536
});
if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
```

Persist the request ID before calling when recovery is required.
The overwrite policy writes a new file or overwrites the selected file without comparing a revision.
The default `fail` policy is not supported here.
Do not supply an expected revision and assume that it is enforced.
The provider accepts every installed SpecialFolder value.
It does not limit uploads to folders that happened to pass a test.
Paths stay relative to the selected folder.
Protected Ferry state and control paths are not ordinary destinations.
An upload creates missing parent folders by itself.

Install the updated Ferry host before this provider.
The host admits the explicit policy.
The provider calls host status immediately before writing.
That check verifies the caller, the source facts, the destination and the publishing phase.
The native service receives the complete byte array.
`DownloadFile` then reads the destination back independently and checks length and SHA-256.
Array representation and actual memory constrain the upload.
The transport chunk size is not a file size limit.

A receipt means that the native call returned and those bytes were read back.
It does not promise that another writer cannot overwrite them later.
An upload or readback failure after the native call returns `PUBLICATION_UNCERTAIN`.
Its message carries the native text with any absolute server path replaced by `'(server path)'`.
A durable journal prevents replay.
Reconciliation returns `complete` only for a recorded completed operation whose current bytes still match.
Matching bytes alone do not prove which write produced them.
Attempted but unconfirmed writes stay unknown, so retain the same ID.
Journals are kept for recovery, with no automatic expiry or count cap.
Do not delete them to force a retry.

The provider writes its journal before it calls the native upload.
It does so under the same lock that reconciliation takes.
So if reconciliation finds no journal for a matching caller-owned transfer, no native write started.
It then returns `notCommitted`.
The host puts the transfer back to transfer or ready, so it can be published again or canceled.

One narrow case remains.
A caller could invoke the unpublished provider directly, with the same transfer ID, at that moment.
That call could still write after `notCommitted`.
The bytes would be the verified bytes of this transfer.

On Kinetic 2026.100, upload, overwrite, readback and delete are tested in WebDeployment, CustomReportDefinition, UserData and CompanyData.
In that installation, Report, ReportDefinition, Admin and ServerLogs refused writes with access denied.
EWADeployment and Attachment were not configured.
These are observed results, not a provider allowlist.
Kinetic 2025.2 upload runtime and arbitrary file sizes are not tested.

### Protected and refused paths

Ferry keeps its own state in UserData.
Under UserData, every top-level folder whose name starts with `Ferry` is reserved, in any letter case.
Examples are `Ferry`, `FerryFileTransfer`, `FerryBaq` or the folder of a future provider.
`FerrySandbox`, `FerrySandboxMetadata` and `FerrySandboxMetadataOperations` are reserved in every folder.
The same names are ordinary outside UserData.

Windows can reach one folder by more than one name.
It drops a trailing dot or space from a name, and it accepts short names such as `FERRYF~1`.
So FileTransfer refuses any path segment that ends with a dot or a space, in every folder.
It also refuses `~` in the first segment, where the protected names live.
Deeper names with `~`, such as an Office lock file like `~$report.docx`, stay usable.
A listing does not fail on such a native name.
It leaves the name out and counts it as omitted.
Stat, read, delete and upload refuse it.

The provider also blocks native control prefixes.
A storage path must not accidentally trigger an installed transfer interceptor.

## Access and sensitive folders

Ferry neither widens nor narrows the native folder rights.
The provider calls the FileTransfer and ServerPath services as the signed-in user, and those services decide.
In Kinetic 2026.100 the services grant these rights:

| Folder | Read | Write |
|---|---|---|
| Report, ReportDefinition, ServerLogs | every user | nobody |
| WebDeployment, CustomReportDefinition, UserData, CompanyData, EWADeployment, Attachment | every user | every user |
| Admin | security managers only | nobody |

- Downloads go through the folder check above. Listing through ServerPath makes no folder check of its own.
- So **any user can list and read the server logs**, through Ferry or by calling the native services directly. Server logs can hold sensitive data.
- An application that shows server-side folders must apply its own access gate. Ferry does not add one.
- A folder that is not configured on an installation is refused as not configured, whatever its rights.
- Service Security (method security) has no entry for the FileTransfer or ServerPath library services.
- In Kinetic 2026.100, Service Security lists only business object, process and report services.
- So an administrator cannot lock these services for some users. The folder rights above are the only control.

Denied or unconfigured roots produce error results with useful backend context.
Unknown metadata stays null instead of a guessed value.

## Folder operations

The FileTransfer service cannot create or remove a folder.
In Kinetic 2026.100, its file operations are download, upload, file exists, file delete and file details.
Download also has variants for a named company or user.
Upload creates any missing parent folders by itself.
Delete removes a file, never a folder.
Other releases are not inspected.

Ferry does not reach around the service to the server disk to fake folder operations.
So native rename, directory operations, atomic replacement or removal, and physical alias proof are unavailable here.
This is not a claim that every release lacks those features.
Removal can be guarded by content.
The descriptor declares the delete `content` token `supported` and the `revision` token `unavailable`, both as a non-atomic `observedPrecheck`.
A move from FileTransfer with `sourceRemoval: { mode: 'ifUnchanged' }` therefore checks the captured length and SHA-256 before it deletes the source.

The descriptor declares link-safe listings, so the Ferry folder walker enters FileTransfer subfolders.
A whole FileTransfer folder can be copied to a provider with `directory.ensure`, such as Sandbox.
A whole-folder move or delete of a FileTransfer folder is refused when the batch is sealed.
A whole-folder copy into FileTransfer is refused the same way.
Use Sandbox for that work where the same folder is reachable there.

The descriptor adds the observational `read.status`.
Composed source capture and destination `overwrite` publication use the supported service route.
These are source capabilities, so verify the installed descriptor before use.

## Deletion

Deletion targets one exact file.
It does not offer recursive directory removal.
The service has no revision token, so `delete` refuses `expectedRevision` with `INVALID_REQUEST` rather than silently accepting it.

Native `delete` accepts an optional content guard: `expectedByteLength` with `expectedSha256`, always together.
The provider downloads the file through the native service and compares its length and SHA-256 before it calls `FileDelete`.
If the file changed, it refuses with a definite `CONFLICT` and deletes nothing.
A length without a hash, or a malformed hash, is `INVALID_REQUEST`.
A missing file answers `{ deleted: false }`.
The check and the delete are separate service calls in the same provider call.
A write that lands between them is not caught.
So the guard is a non-atomic observed precheck, not compare-and-swap.
The download also costs one whole-file load.

A successful earlier download does not protect the source against a change in between.
A snapshot proves the captured bytes, not the identity of the file that a later delete removes.

## Working example

The application chooses a folder returned by discovery.
This example assumes that CompanyData is configured and accessible.
That is not a universal guarantee for every root.

```javascript
import { createFerryFileSink } from '@simia-llc/ferry/node-files';

const must = result => {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
};
const plugin = 'FerryFileTransfer/FerryPlugin_FileTransfer';
const page = must(await ferry.files.list({
  plugin, location: { folder: 'CompanyData', path: 'exports' },
  pageSize: 25, recursive: false, kind: 'file', nameContains: 'report'
}));
if (page.incomplete) console.warn(page.incompleteReason);

// selected is a file the application chooses from page.files.
// The application persists downloadRequestId before the call.
const receipt = must(await ferry.download({
  requestId: downloadRequestId,
  source: { plugin, location: selected.location },
  sink: createFerryFileSink('report-copy.csv'),
  requestedChunkBytes: 65536
}));
```

Keep the complete returned location and the download ID.
Do not convert a service location into a Sandbox location to recover from an access failure.
The two providers can have different configuration and permissions.

For a separately authorized deletion, use `files.delete({ plugin, location: selected.location })`.
It deletes the current file at that path.
There is no enforceable revision argument here.
To delete only the bytes that you downloaded, use `files.remove` with `{ mode: 'ifUnchanged', expectedByteLength, expectedSha256 }` and the length and hash from the download.

## Troubleshooting and cleanup

An unconfigured root, an inaccessible root and a missing file are different results.
Inspect the typed error and the backend context.
The English service text does not override the typed uncertainty and error fields.
Changing the displayed folder name or reducing the chunk size does not repair permissions.
It also does not change the whole-file memory need of the native service.

The SDK attempts snapshot close after success or failure, including a lost begin reply.
Preserve an attempted snapshot ID after a lost begin reply.
Retain cleanup IDs when close fails.
Deleting a source file does not close its retained download snapshot.
That stable copy survives source deletion until it is closed.

## Snapshot failure recovery

The provider saves immutable caller, company and source ownership in an owner record before it allocates captured bytes.
An interrupted begin can be closed with the same snapshot ID and source location.
This works even when the original source is unavailable.
A ready capture is kept separate from ownership.
Unjournaled content from older builds is kept for inspection, never silently adopted.

Begin and close share a stable exclusive writer lock.
Close checks the complete child inventory before it deletes payload or ready state.
Unknown files or directories, or a busy writer, leave those bytes intact.
Close writes a closing record first.
After a deletion or checkpoint failure, remove only the known obstacle and retry the same close.
A successful close releases content and ready state.
It keeps small ownership and closing records and the coordination lock.
Reusing that closed ID for a new capture is refused.
This retention prevents lock replacement races and preserves exact-ID recovery.
No age or count cleanup policy is implied.

These rules have local composed fault tests.
Native installation, permissions, process crashes and multiple server nodes are not tested.

## Native repeated I/O

Native callers can use `read.acquire` after `read.begin`.
It returns a typed snapshot copy delegate for bounded copying without a Function call per buffer.
The snapshot identity and ownership checks remain in force.
Ordinary REST read and download behavior is unchanged.

## Installation and limits

The provider is included in all maintained native targets.
It needs the FileTransfer and ServerPath service references.
It also needs a reference to the updated Ferry host for caller-owned transfer validation.
It does not need Silica or direct database access.
See [installation](INSTALL.md) for the import procedure.

No total file size limit is measured or asserted.
Whole-buffer service calls are the main resource cost.
Qualify server memory and request time for your actual file sizes.
Test the intended caller, because administrator results do not establish ordinary user access.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
