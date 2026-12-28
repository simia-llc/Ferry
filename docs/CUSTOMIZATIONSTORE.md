# CustomizationStore

CustomizationStore reads and modifies compiled payloads in the native customization store of Epicor Kinetic.
Each record holds two separately addressable byte payloads, Data and Symbols.
Data is usually a compiled assembly, and Symbols is usually its debugging information.
Ferry browses, reads, creates, replaces and deletes these payloads.
It also updates the `Info` and `ForcePdbLoad` metadata of the record.
Storing bytes does not compile, register, load or activate a Function or a directive.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Reports fields, operations and capabilities. |
| `stat` | read | Reports whether a folder or payload exists and returns its metadata. |
| `list` | read | Returns one page of folders and payloads, optionally including descendants. |
| `read` | read | Returns a bounded byte range from a download snapshot. |
| `read.status` | read | Reports the state of a download snapshot. |
| `read.acquire` | read | Native callers only. Returns a copy capability for an open snapshot. |
| `read.begin` | ownedState | Captures one payload into a download snapshot that the caller owns. |
| `read.close` | ownedState | Releases a download snapshot. |
| `publish` | publication | Writes one payload, as a new payload or as an explicit overwrite. |
| `reconcile` | publication | Settles the outcome of an uncertain publication. |
| `updateMetadata` | nativeMutation | Changes the `info` text and the `forcePdbLoad` flag of a record. |
| `delete` | nativeMutation | Deletes one payload, or the whole record when that scope is requested. A payload delete can carry an expected length and SHA-256. |

## Identity and installation

The address is `FerryCustomizationStore/FerryPlugin_CustomizationStore`.
A file location is `{ view: 'file', folder, assembly, version, payload: 'Data' }`, or the same with `'Symbols'`.
Preserve the exact folder, assembly and version values, including the difference between null and empty.
Display filenames are not keys.

Install Ferry and a compatible Silica contract first.
The provider uses an updatable `ICE.CustomizationStore` reference, `DirectDBAccess:2` and the EF assembly of the target.
It is included in all maintained native targets.

## Permissions

The catalog is shared across companies.
A company mapping does not create a company filter or a per-assembly authorization.
Only Epicor security managers may write (`publish`, `reconcile`, `updateMetadata`, `delete`).
Other callers get `ACCESS_DENIED`.
Security managers read every assembly.
Anyone else reads an assembly only when Epicor would show them the source it was compiled from:

| Folder | Readable when |
|---|---|
| `:Efx` | The Function designer (`EfxLibraryDesignerSvc.GetLibrary`) returns that library to the caller. |
| `BO` | `BpMethodSvc` shows the caller the BPM method and every directive stored for it. Base Processing directives are hidden from users without BPM Advanced User, so they deny. |
| `Ubaq` | `BpMethodSvc` shows the caller the updatable query's method: a non-system query in their company that they wrote or that is shared. Two queries can compile to the same name; if either is hidden, the assembly is refused. |
| `DT` | Service security below. |
| Any other folder | Security managers only. |

`BO`, `Ubaq` and `DT` also need native service security for `BO.BpMethod` and `BO.BpMethod.GetRowsEx`.
Listings leave out assemblies the caller cannot read.
`stat` and the read operations return `ACCESS_DENIED` before looking the file up.
`read.close` stays open.
A returned key is not an authorization grant.
Ferry calls the store as the signed-in user and does not bypass or grant any right.

## Browse and download

Use a root location `{ view: 'root' }` or a folder location `{ view: 'folder', folder }` with `ferry.files.list`.
`recursive: true` on the root includes logical folders and their Data and Symbols files.
A folder is already the leaf catalog level, and recursive listing is accepted there too.
Filters run before offset pagination.
Keep the same selection and filters between pages.
Concurrent catalog changes can affect offsets.

`list` and `stat` project scalar metadata and database lengths without fetching payload blobs.
The EF Core build keeps raw folder case with binary collation.
The EF6 builds enumerate folder strings and apply ordinal distinct and ordering.
Both builds return byte lengths as nullable Int64.
The root folder listing materializes its distinct folder list before nested database work.

**Empty is present, and null is absent.**
A zero-byte Data or Symbols value is listed, has length zero and downloads successfully.
`ForcePdbLoad` does not prove that Symbols exists.
No file validity is inferred from the display extension.
`revision` is null, because Version and ModifiedOn are not concurrency tokens.
Info is opaque text.
ModifiedOn (`modifiedAt`) is UTC.
Epicor stamps it in UTC, and so does every Ferry write.
The descriptor says so with `recordedClockOffsetMinutes: 0`.

Download uses a completed owned snapshot.
The native database payload is materialized as a whole byte array, then sent in bounded chunks.
This is not database streaming.
It also does not promise that an allocation of Int32 size will succeed.
Replaying a ready snapshot preserves the captured content.
`read.close` works after source deletion.

## Select display names before paging

List options include `fileNamePrefix` and `fileNameExact`, which are ordinal and case-sensitive.
They intersect with the case-insensitive `nameContains`, `kind` and `recursive` filters before paging.
An empty prefix accepts all names.
An empty exact string matches no name, which differs from omitting `fileNameExact`.
Cursors bind the canonical location and these filters.
A changed filter or an unbound numeric cursor from an earlier build is refused.
Matching runs on metadata and does not claim database pushdown.
Results are not grouped by display filename.
Version and the separate Data and Symbols identities are preserved.

## Upload or replace either payload

Use an ordinary Ferry upload source:

```javascript
const must = result => {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
};
const plugin = 'FerryCustomizationStore/FerryPlugin_CustomizationStore';
const destination = { plugin, location: {
  view: 'file', folder: 'MyOwnedFolder', assembly: 'my.assembly',
  version: '', payload: 'Symbols'
} };
// The application supplies pdbSource and persists uploadRequestId before the call.
const uploaded = must(await ferry.upload({
  requestId: uploadRequestId, source: pdbSource, destination,
  onExists: 'overwrite', requestedChunkBytes: 65536
}));
```

`onExists: 'fail'` refuses a selected payload that is already present.
It can add missing Symbols to an existing Data record, or missing Data to a Symbols-only record.
`onExists: 'overwrite'` explicitly replaces the selected payload.
This is an unconditional replacement, not a compare-and-swap.
The companion payload and existing metadata are preserved unless you supply the matching options.

The optional `location.create` accepts `info` and `forcePdbLoad`.
For Data publication only, it also accepts `symbols` as a Ferry source.
These options also apply during an explicit overwrite.
With `onExists: 'fail'` they describe a new record only.
If the record already exists, a request that carries them is refused with `CONFLICT`, and nothing is written.
A new record defaults `ForcePdbLoad` to false and omitted payloads to null.
A Symbols source may select an immutable ZIP entry.
The normal capability, identity, snapshot and ownership checks still apply.

Creation options are left out of the canonical location in the receipt.
The receipt uses the canonical view, folder, assembly, version and payload identity.
The SDK compares that identity and keeps the complete recovery receipt.
A changed payload or another changed key is an identity mismatch.
It means an uncertain publication, never automatic cleanup or success.

## Publication and recovery

Publication verifies the owned host staging facts and captures optional Symbols.
It records write intent, writes through the database and checks the result independently.
That check covers the selected bytes, the companion payload and the metadata before completion.
The receipt describes the selected payload.

An ambiguous commit or readback needs reconciliation with the original request ID.
A retained intent is never permission to write again.
Matching bytes do not prove who wrote them, and elapsed time is not permission to repeat a write.
Settled journals retire only after their owned host transfer is closed or absent.
Uncertain journals are kept.
No count or elapsed-time expiry authorizes a change.

A failure before the database save starts is definite.
The journal records a rejection, and reconcile reports `notCommitted`.
A failure once the save has started stays uncertain.
A database row carries no operation identity that could prove the outcome.
In both cases the captured Symbols copy is deleted, and its length and hash stay in the journal.

A short scope guard coordinates changes and journal updates.
Publication guards are released while the source is captured.
Snapshot reads share the lock of their snapshot, so parallel chunk reads by one user run together.
They never take the per-user publication lock.
Other calls clean up retired journals only when that lock is free.
Closing a snapshot removes its lock file.
A later cleanup removes lock files left by earlier builds.

Companion capture records the canonical selected source before allocation.
Recovery uses that exact location and snapshot ID.
Successful transport alone does not confirm closure.
Capture and publication receipts must match their retained identity, content hash and length.
Cleanup failures stay separate from the primary failure and keep their exact resource identity.

## Path separators in cleanup

Snapshot cleanup and publication journal discovery accept native listing paths with forward slashes, backslashes or mixed separators.
This changes only how the final enumerated name is extracted.
Database keys keep their exact null, empty and case meaning.
Snapshot close checks for unknown files and child directories before it removes owned payloads or ownership records.
A directory without an owner that is not empty also refuses close.
Publication retirement keeps the same ownership, settled-phase, host-transfer and exact-resource checks.

An earlier build could fail cleanup on a separator.
Keep the retained IDs after such an error.
Reconcile first where required, then retry the exact cleanup with a corrected provider.
Do not start a fresh publication or delete a journal.
Local tests cover both EF profiles, not the path format of every receiving server.

## Metadata and deletion

```javascript
must(await ferry.files.updateMetadata(uploaded.destination, {
  info: 'opaque metadata', forcePdbLoad: true
}));
must(await ferry.files.delete(uploaded.destination));
```

Metadata updates accept only `info` (string or null) and `forcePdbLoad` (boolean).
They preserve payload bytes and exact keys.
`updateMetadata` keeps its existing result fields and also returns a file receipt that is read back independently.
Scalar length projections avoid loading payloads for that receipt.

Deletion defaults to the selected payload.
Deleting Data preserves Symbols, and deleting Symbols preserves Data.
Removing the last payload removes the empty record.
An absent selection is an idempotent deletion result.
Native `delete` also accepts `deleteScope: 'record'` for an explicit whole-record deletion.
Use `plugin.call` when you select that scope.
Neither operation offers a revision guard, and an `expectedRevision` is refused.

Deleting a selected payload accepts an optional content guard: `expectedByteLength` with `expectedSha256`, always together.
The provider checks that payload under its store lock and deletes it only if the length and SHA-256 still match.
If it changed, the provider refuses with a definite `CONFLICT` and deletes nothing.
A length without a hash, or a malformed hash, is `INVALID_REQUEST`.
The guard covers one payload, so a guarded delete with `deleteScope: 'record'` is `INVALID_REQUEST`.
A missing payload answers `{ deleted: false }`.
The check and the delete are not one database step, and writers outside Ferry do not take the store lock.
A write that lands between them is not caught.
The guard is a non-atomic observed precheck, not compare-and-swap.

These operations affect storage only.
Applications stay responsible for any registration, activation or runtime cache refresh that their product needs.
Renaming the database key is not part of metadata updates.

## Composed operations

The descriptor adds the observational `read.status`.
Composed copy uses the exact-key `fail` and `overwrite` publication.
Source removal uses the selected-payload delete, either unguarded or guarded by content.
The descriptor declares the delete `content` token `supported` and the `revision` token `unavailable`, both as a non-atomic `observedPrecheck`.
So `files.remove` with `{ mode: 'ifUnchanged', expectedByteLength, expectedSha256 }` and a move with `sourceRemoval: { mode: 'ifUnchanged' }` are admitted.
Metadata mapping exposes `provider.info` as descriptive and `provider.forcePdbLoad` as an explicit backend value.
It writes the native patch fields `info` and `forcePdbLoad`.
Companion preservation stays the publication rule.
Logical catalog folders do not become writable file system directories.
Atomic row guards and physical alias proof are not qualified.
These are source capabilities, so verify the installed descriptor before use.

## Limits

- Data and Symbols are separate payloads. Preserve the companion payload when you modify one.
- A metadata query does not load payload bytes.
- A download materializes the whole payload as one byte array, then sends it in bounded chunks.
- No maximum payload size is promised. Native database identity constraints still apply.
- Stored content does not activate an application or select its business behavior.
- Delete has no revision guard. Its optional content guard is a non-atomic precheck.

## Verification

Kinetic 2026.100 tests cover empty Data and Symbols, independent Symbols writes, overwrite and metadata updates.
They also cover recursive folder listing, payload-preserving deletion, final-record removal and Symbols-only creation.
Data and Symbols reopen, companion preservation and copy-out are tested there too.
Kinetic 2024.2 tests cover native compilation, readback, scoped SDK runtime and exact cleanup.
Kinetic 2025.2 runtime for the current feature set is not tested.
Each maintained package lane is built and checked separately.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
