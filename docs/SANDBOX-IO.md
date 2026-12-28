# Sandbox folders

## What it is for

Sandbox works with the named server folders of Epicor Kinetic, such as UserData and CompanyData.
The application chooses a logical folder and a relative path.
It does not need to know the physical location on disk.

Use it for bounded file reads, stable downloads, new files and explicit unconditional overwrites.
It can also attach a note and a source description to a file.
It has no native revision guard.
Choose overwrite only when unconditional replacement is intended.

| Action | Support |
|---|---|
| Browse one folder or its descendants | Yes, with paged results |
| Read or download a file | Yes. Managed downloads use a stable copy |
| Create a new file | Yes. An existing destination conflicts |
| Replace content | Yes, with explicit `onExists: 'overwrite'`. There is no revision guard |
| Edit note and source | Yes. Retained operation IDs support exact recovery |
| Create or remove a directory | Yes. Removal refuses a directory that is not empty |
| Delete | One exact file and its descriptive metadata. Optional content guard (length and SHA-256). Recovery receipts and stable coordination remain |

The native address is `FerrySandbox/FerryPlugin_SandboxFolder`.
The provider exposes the supported native Sandbox folders through the typed capabilities of Silica.

## Silica

The provider acquires the native File and Directory capabilities and bounded I/O helpers of Silica once per request.
Copies use the Silica copy helper with a 64 KiB working buffer and no total file cap.
Reads use the Silica range reader and keep the Ferry short-read integrity checks.
Owned data streams use the Silica ownership scope.
A secondary disposal failure becomes a Ferry `CleanupErrors` record, and the primary exception is kept.
The package declares a Silica library reference and has no direct Sandbox fallback.

Ferry still owns location restrictions, listing order, filters and cursors.
It also owns snapshots, publication journals, metadata sidecars and receipts.
The traversal and document factories of Silica do not replace those policies.

Install a compatible Silica contract before this provider.
The provider is included in all three maintained native targets.
Each target needs the matching Silica build.
On Kinetic 2024.2 the folder list holds UserData and CompanyData only.
FileShare and Ftp are absent there and are refused.
The five typed Silica acquisitions use contract 2 on every target.
Matching Function and company access is required, with direct database access set to 0.

## Location and architecture

A location is `{ folder: '<ServerFolder-name>', path: 'relative/file.bin' }`.
The descriptor lists the folder names that the installation supports.
The provider resolves and validates them.
The Ferry host does not compile those names into itself.
An empty path addresses the folder root for browsing.
Preserve the complete location that the provider returns.

```mermaid
flowchart LR
    H[Ferry host] --> P[Sandbox plugin]
    P --> L[Validate logical folder and relative path]
    L --> C[Silica capabilities]
    C --> B[Sandbox.IO backend]
    P --> M[Optional metadata sidecar]
    P --> S[UserData snapshots and write journals]
```

Paths are relative to the selected logical root.
The provider refuses traversal, control characters and protected internal state trees.
In UserData, every top-level folder whose name starts with `Ferry` belongs to Ferry and is protected, in any letter case.
`FerrySandbox`, `FerrySandboxMetadata` and `FerrySandboxMetadataOperations` are protected in every folder.
Ordinary similarly named CompanyData folders are permitted.

Windows can reach one folder by more than one name.
So a path part that ends with a dot or a space is refused, because Windows drops those characters.
A `~` is refused in the first path part, because a short name such as `FERRYS~1` can stand for a protected folder.
Deeper names with `~` stay valid.

The native Sandbox API and the authenticated context decide actual access.
A listed folder name does not promise that a particular caller can use it.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Reports fields, operations and capabilities. |
| `stat` | read | Reports whether a file or directory exists and returns its metadata. |
| `list` | read | Returns one page of files and directories, optionally including descendants. |
| `read` | read | Reads a bounded byte range directly from the file or from a snapshot. |
| `read.status` | read | Reports the state of a download snapshot. |
| `read.acquire` | read | Native callers only. Returns a copy capability for an open snapshot. |
| `read.begin` | ownedState | Streams a stable download snapshot that the caller owns. |
| `read.close` | ownedState | Releases a download snapshot. |
| `publish` | publication | Creates a file, or overwrites one when the caller selects overwrite. |
| `reconcile` | publication | Settles the outcome of an uncertain publication. |
| `updateMetadata` | nativeMutation | Changes the stored note and source description of a file. |
| `metadata.status` | read | Reports the state of one metadata edit by its operation ID. |
| `metadata.reconcile` | ownedState | Settles an uncertain metadata edit without repeating it. |
| `metadata.close` | ownedState | Closes a settled metadata edit and releases its preparation files. |
| `delete` | nativeMutation | Deletes one exact file and its descriptive metadata, with an optional expected length and SHA-256. |
| `directory.ensure` | nativeMutation | Creates a directory, or confirms that it exists. |
| `directory.remove` | nativeMutation | Removes one empty directory. |

Metadata recovery adds `metadata.status`, `metadata.reconcile` and `metadata.close`.
Discover these operations and `metadataRecoveryVersion: 1` in the descriptor before use.

Publication supports `onExists: 'fail'` and explicit `onExists: 'overwrite'`.
Fail preserves an existing destination, and overwrite can replace it.
A directory is never treated as a file destination.
The provider does not advertise revision-guarded replacement.
A revision requirement that it cannot enforce fails instead of pretending to protect an operation.
Do not simulate replacement with a delete followed by an upload.

## Directories

`directory.ensure` requires an explicit `parents: "require"` or `parents: "create"`.
An existing directory succeeds, and a file at that path fails.

`directory.remove` lists the directory first.
A directory that is not empty is refused with a definite `CONFLICT`, and nothing is removed.
A listing error during that check also counts as not empty.
Only the native delete itself can leave an uncertain outcome, reported as `OPERATION_UNCERTAIN`.
A missing directory answers `removed: false`.
Recursive directory delete is not offered.

Strict exclusive creation, directory rename, directory move and atomic revision removal are unavailable.
Removal can be guarded by content.
The descriptor declares the delete `content` token `supported` and the `revision` token `unavailable`, both as a non-atomic `observedPrecheck`.
So `files.remove` with `{ mode: 'ifUnchanged', expectedByteLength, expectedSha256 }` and a move with `sourceRemoval: { mode: 'ifUnchanged' }` are admitted.
Native file move overloads exist, but a coordinated sidecar rename and directory move are not part of the generic contract.

## Listing

Immediate children are listed by default.
`recursive: true` includes descendants where the backend permits traversal.
Files and directories, including empty directories, can be records.

`kind` selects files, directories or both.
`nameContains` matches names case-insensitively.
Matching runs before pages are filled.
A recursive files-only search still walks the children of a directory whose own name does not match.

Each page walks the current inventory once and keeps at most the candidates of the requested page.
Results follow ordinal path-segment order.
The opaque cursor records the last path and binds the folder, path, recursion and filters.
Keep those options unchanged across pages.
Numeric cursors from earlier builds must restart.
Concurrent changes are visible, because a listing is not a frozen view or a cache.
Native directory calls still return child arrays.
Ferry does not build a second sorted inventory or fetch metadata for every discarded candidate.

The native Sandbox refuses a whole directory enumeration when one child name is not a valid sandbox path.
The provider runs the directory and file enumerations separately, and only those that the request needs.
So one refusal cannot hide the other kind.
A refused enumeration makes the page `incomplete: true`, with an `incompleteReason` that names it.
No count of the missing entries is available.
If every enumeration that the request needs is refused, the listing fails with `IO_ERROR`.
A missing directory still fails.

Listings do not mark junctions or symbolic links.
A linked folder is walked like an ordinary folder.
The descriptor declares link-safe listings, so the Ferry folder walker enters subfolders.
Whole-folder copy, move and delete are therefore available through the Ferry batch helpers.

Native messages that quote a physical server path have it replaced with `(server path)`.
This applies in listing and cleanup diagnostics.
Provider messages name only the relative path of the caller.

## Common metadata and sidecars

Sizes are available for files.
This implementation does not establish a verified native revision, creator or timestamps, so those facts stay null.

The provider can store `provider.note` and `provider.source` in a protected sidecar.
Files without a sidecar remain valid files.
File names are not case-sensitive, so `Report.pdf` and `REPORT.PDF` share one sidecar.
Sidecars written by earlier builds keep working.
A patch changes only the supplied fields, and `null` clears an optional value.

Six read-only provider fields describe the last recorded Ferry events:

- `publishedAt` (UTC), `publishedBy` and `publishedSha256` describe the last verified Ferry publication.
- `metadataUpdatedAt` (UTC), `metadataUpdatedBy` and `metadataOperationId` describe the current metadata edit event.

The native descriptor advertises their types.
`list` and `stat` return them without hashing the file.
They do not fill the common file timestamps, authors or revision.
Existing files and earlier publication receipts are not backfilled.

Publication replay and reconciliation preserve the recorded event and later note edits.
A new Ferry publication at a replaced or externally removed path clears the notes and edit attribution of the earlier sidecar.
These fields are the last recorded events.
They are not an audit history, and they do not state that the current bytes still match the published hash.

Server Functions can call the typed `updateMetadata` after closing their output file.
Use a Function library reference to `FerrySandbox`.
Supply a retained operation GUID and inspect the returned receipt and cleanup facts.
Supply both note and source values, and use null to clear one.
A direct server write followed by a metadata update records the metadata caller and time.
It does not record a Ferry publication, because none was verified.
Sidecar paths, filenames and serialization are private details.
Consumers must not write them.

A sidecar is descriptive metadata, not proof of content identity.
An external writer can replace a file without updating it.
Deleting through this provider preserves attributed operation receipts, removes descriptive records and keeps the stable artifact writer.
External deletion does not take part in this lifecycle.

Native `delete` accepts an optional content guard: `expectedByteLength` with `expectedSha256`, always together.
The provider hashes the file under its own metadata lock and deletes it only if the length and SHA-256 still match.
If the file changed, it refuses with a definite `CONFLICT` and deletes nothing.
A length without a hash, or a malformed hash, is `INVALID_REQUEST`.
`expectedRevision` is still refused with `INVALID_REQUEST`, because Sandbox has no revision token.
A missing file answers `{ deleted: false }`.
Writers outside Ferry do not take that lock, so a write that lands between the check and the delete is not caught.
The guard is a non-atomic observed precheck, not compare-and-swap.

## Metadata edit recovery

Persist a nonempty GUID before you send an edit.
Pass it as the fifth SDK argument, `{ operationId }`, or as native `Request.OperationId`.
It binds the authenticated caller, the exact folder and path, and the patch.
The same ID with the same facts returns the original event.
The same ID with changed facts returns `CONFLICT`.
A new ID is a new edit and records its own event time, even for identical text.
Calls that omit the ID still work.
But a completely lost response cannot disclose the server-generated ID.

The SDK calls are:

```javascript
ferry.files.updateMetadata(source, patch, expectedRevision, signal, { operationId });
ferry.files.metadataStatus(source, operationId, signal);
ferry.files.reconcileMetadata(source, operationId, signal);
ferry.files.closeMetadata(source, operationId, signal);
```

`expectedRevision` stays unsupported, so pass `undefined`.
Direct host recovery calls use `plugin.call` with `Request.PluginOperation` set to the metadata operation.

The artifact writer lock is taken before the metadata effect starts.
A received lock conflict has `uncertain: false` and typed operation and phase diagnostics.
A possible effect with no proven witness stays uncertain.

- `metadata.status` observes that exact ID.
- `metadata.reconcile` can retain a witnessed receipt and settle old-record cleanup, without repeating the patch.
- `metadata.close` closes only a confirmed `complete` or `notCommitted` operation.

A verified edit can succeed with `cleanupPending: true`.
Close releases preparation payloads.
It keeps ownership, intent, summary and closure records.
Small receipts have no automatic expiry.
`closed: true` means the identity is closed.
`cleanupPending` can still report payload cleanup, so retry the same close to settle it.
An `updateMetadata` call on a closed ID returns `OPERATION_CLOSED`.
An operation with an unknown outcome cannot close or repeat.

The receipt holds `MetadataReceipt__OperationId`, `Status`, `Location__Folder`, `Location__Path`, `PatchDigest`, `MetadataDigest`, `MetadataUpdatedAt` and `MetadataUpdatedBy`.
`Status` is `complete`, `notCommitted` or `unknown`.
An `unknown` or `notCommitted` report can omit fields that were unavailable at that phase.
`complete` comes only from an immutable completion or from the exact effect witness that matches the intent.
Never infer that an edit did not commit from note equality or missing state.

The same open ID and facts return the original timestamp and file facts, even after a later edit or delete.
Read current file facts separately.
Cleanup errors carry `Action`, `Code` and `Message`.
Native error data carries a `MetadataOperation` row with the operation ID, phase, exception type, code, HRESULT and elapsed phase time.
The main `oErrorCode` and `oUncertain` outputs stay authoritative.

Metadata recovery is tested on Kinetic 2024.2, 2025.2 and 2026.100, in UserData and CompanyData.
Separate cleanup verification is included.
Ordinary users, consumers, process crashes and multiple server nodes are not tested.

## Permissions

Ferry applies path validation and protected-state exclusions.
It then relies on the authenticated Sandbox capabilities and Function permissions.
It calls the native services as the signed-in user.
It adds no security manager check and no per-file owner access rule.

A caller allowed to invoke this provider can attempt every supported operation, including create, metadata editing and delete.
The backend decides whether the selected root permits them.
A screen-level role check in a consumer does not restrict the generic provider endpoint.
Control who can call the provider through Function permissions.

In one tested installation, a user who was not a security manager had native read and write rights for UserData and CompanyData.
That user created, read, tagged and deleted files in both folders.
The user also tagged and deleted a CompanyData file created by an administrator.
So CompanyData is not restricted to security managers there.
This is not a portable claim about every installation or user.

## Read and snapshot behavior

Direct reads open the source, seek and read a bounded range.
Managed snapshots stream a stable copy into user and company scoped state.
They record its length and complete hash and serve later ranges from it.
`read.close` removes captured bytes and ready state, and small ownership and coordination records remain.

The current source can change after snapshot creation without changing the retained copy.
A repeated `read.begin` for a retained ready snapshot uses its saved bytes, even if the live source was removed.
A listing does not create a stable view.

## Publication and recovery

The provider streams the verified Ferry stage into a protected temporary file in the destination root.
It verifies the temporary content and records write intent.
The intent includes the earlier existence, length and SHA-256 of the destination.
The provider then moves the file with the selected fail or overwrite policy.
It verifies the destination before it issues a complete receipt.

```mermaid
flowchart LR
    A[Verified Ferry stage] --> B[Protected temporary copy]
    B --> C[Verify length and SHA-256]
    C --> D[Move with selected policy]
    D --> E[Verify final destination]
    E --> F[Complete receipt]
```

An operation journal records evidence for reconciliation.
A destination collision does not prove that the current operation created that destination.
Ambiguous outcomes remain unknown, and the provider never replays an ambiguous move.

With `onExists: 'fail'`, a destination that exists before this operation records intent is refused with a definite `CONFLICT`.
Nothing was published, and the Ferry host returns the transfer to ready.
A directory at the destination path is refused the same way under either policy.
The message names only the relative path.
Only an operation that already recorded write intent, and so may have moved its file, answers `PUBLICATION_UNCERTAIN`.
That operation must be reconciled.
Repeating a completed publication whose destination file has since disappeared or changed answers a definite `CONFLICT`.

Some interrupted publications have a provable outcome.
Reconcile checks them while it holds the publication lock, so a publication that is still running answers unknown.
If the temporary copy still exists and the destination is absent or unchanged, the move never happened.
Reconcile then reports `notCommitted` and records that in the journal.
It then deletes the temporary copy, and the same request can publish again.
Otherwise the outcome stays unknown, and the copy is kept as evidence.

A later publication by the same user cleans completed journals after the associated Ferry transfer has closed.
It also removes the receipts of closed read snapshots.
Other requests do not do this work, because each check costs a round trip to the server share.
Publication journals can retire after host closure.
So a missing journal alone cannot prove that an earlier operation did not commit, and reconciliation stays unknown.

After destination verification, the journal records the publication event before the sidecar is updated.
If the metadata write fails after file publication, reconcile the same operation instead of starting a new publication.
A completed journal can repair the missing event.
Journals from earlier builds without a publication event remain without one.

Control strings that look like ISO dates are not converted to dates.
Native write failures keep their possible-effect uncertainty.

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
Reusing that closed ID for a new capture is refused while they remain.
This retention prevents lock replacement races and preserves exact-ID recovery.
The sweep before each `publish` removes closed receipts under the exclusive lock.
After that sweep, a closed ID is unknown and close answers closed.

These rules have local composed fault tests.
Native installation, permissions, process crashes and multiple server nodes are not tested.

## Native repeated I/O

Native callers can use `read.acquire` after `read.begin`.
It returns a typed snapshot copy delegate for bounded copying without a Function call per buffer.
The snapshot identity and ownership checks remain in force.
Ordinary REST read and download behavior is unchanged.

## Working example

Supply a relative path that the application owns in an accessible root.
Persist both IDs before dispatch.
The application supplies `byteSource`, `uploadRequestId` and `metadataOperationId`.

```javascript
const must = result => {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
};
const plugin = 'FerrySandbox/FerryPlugin_SandboxFolder';
const created = must(await ferry.upload({
  requestId: uploadRequestId, source: byteSource,
  destination: { plugin, location: {
    folder: 'UserData', path: chosenRelativePath
  } },
  onExists: 'fail', requestedChunkBytes: 65536
}));
const source = { plugin, location: created.destination.location };
const tagged = must(await ferry.files.updateMetadata(source, {
  provider: { note: 'Monthly export', source: 'Report screen' }
}, undefined, undefined, { operationId: metadataOperationId }));
if (tagged.metadataReceipt.status !== 'complete')
  throw new Error('Keep the retained metadata operation for reconciliation.');
const closed = must(await ferry.files.closeMetadata(source, metadataOperationId));
// Preserve closed.cleanupPending and cleanupErrors. A verified edit is still complete.
const page = must(await ferry.files.list({
  plugin, location: { folder: 'UserData', path: chosenParentPath },
  pageSize: 25, recursive: false, kind: 'file'
}));
```

`chosenRelativePath` is a file path, and `chosenParentPath` is the directory to browse.
An empty parent path means the logical root.
Check every result, even after a successful upload.
A failed note update does not mean that the created file disappeared.

To clear only the note, patch `{ provider: { note: null } }`.
Omit `source` to preserve it.
Do not send read-only event fields or an invented `expectedRevision`.
If you display the last publication date or hash, label it as a Ferry event.
It is not the modified date or the hash of the current file.

## Troubleshooting and cleanup

| Symptom | Meaning and next step |
|---|---|
| A root is advertised but a call fails | The folder name exists. Check the actual native access and configuration of the caller |
| Destination exists | Publish with fail answers a definite `CONFLICT` and writes nothing. Keep fail to preserve it, or explicitly choose overwrite to replace its bytes |
| `directory.remove` answers `CONFLICT` | The directory is not empty. Nothing was removed. Remove its contents first. The message names only your relative path |
| `directory.remove` answers `OPERATION_UNCERTAIN` | The emptiness check passed but the native delete failed, often because a child arrived. Check with `stat` before retrying |
| A revision argument is refused | The backend cannot enforce it. Removing it changes the requested guarantee |
| File saved but the publication reply failed | Reconcile the same upload ID. The file or event metadata may already exist |
| Event metadata looks old | An external writer may have changed the file without a Ferry event |
| A listing has `incomplete: true` and misses folders or files | The native Sandbox refused part of the directory, usually because one entry name is not a valid sandbox path. `incompleteReason` names which part. Rename or remove the bad entry through another route to see everything |
| A folders-only listing fails with `IO_ERROR` "Invalid subpath" | Every enumeration that the request needed was refused, so there was nothing to return |

The SDK closes download snapshots.
Provider deletion removes descriptive sidecar records and keeps the stable artifact writer and operation receipts.
Metadata preparation payloads have explicit closure.
Publication journals retire lazily after host closure.
Host staging has its own cleanup.
Keep unresolved state and exact IDs.
There is no scheduled cleaner.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
