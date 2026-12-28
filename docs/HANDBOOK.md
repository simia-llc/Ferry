# Ferry, in plain English

This page explains the concepts without code. The [usage guide](USAGE.md) gives recipes, and the [SDK reference](SDK-REFERENCE.md) lists every method and option.

## What Ferry does

Ferry is the file-handling part of an Epicor Kinetic application. It can upload, download, list, inspect and delete files when the chosen storage provider supports those actions. It can also create and work with ZIP files through an optional provider.

Imagine an application exporting a report. The application decides which report the user wants, who is allowed to export it, and where to offer it for saving. Ferry takes responsibility for moving the resulting bytes and checking that the destination contains the expected file. Epicor and the storage provider still decide which locations the authenticated user can access.

Ferry does not provide a file-picker screen, a login screen or application permissions. It does not decide who should approve a report. It is a library and a set of Epicor Functions that applications call.

## The five names you will meet

| Name | Plain meaning |
|---|---|
| SDK | The JavaScript library an application calls. It handles the sequence of transfer requests. |
| Host | `Ferry/Dispatch`, the Epicor Function that receives requests, finds providers and manages upload progress. |
| Provider, also called a plugin | The part that understands a particular storage system. For example, FileStore understands database file rows. |
| Location | A provider's exact address for a file. It may be a row ID, a folder and path, or several identity fields. |
| Receipt | The result confirming what was published and what Ferry verified. |

A location only makes sense together with its provider. `CompanyData/report.csv` in Sandbox is not automatically the same file as a similarly named FileTransfer location. Keep the complete address returned by Ferry rather than rebuilding one from the display name.

```mermaid
flowchart LR
    App[Your application] --> SDK[Ferry JavaScript library]
    SDK --> Host[Ferry Function]
    Host --> Provider[Chosen storage provider]
    Provider --> Storage[Files or database records]
    Host --> Temp[Temporary upload storage]
```

Applications written in C# or other languages can call the same typed Function contract directly. The JavaScript library is a convenience, not a different storage system.

## Pick the provider that matches the job

**FileStore** stores files in the Epicor database. Use the exact returned row ID to read or change a file. It supports replacement guarded by a revision, so a user can avoid overwriting a row that changed after they inspected it. Its initial reads and publication load the whole stored object. Transferring in small pieces does not remove that memory cost.

**Sandbox** works with the supported Epicor logical server folders, such as UserData and CompanyData. It reads and copies files in bounded pieces. It can create a new file after verifying a temporary copy. It can also overwrite an existing file when the caller explicitly selects `onExists: 'overwrite'`. It offers no revision-guarded replacement and no file revision token. With the default `fail` policy, a repeated destination name is a conflict.

**FileTransfer** works with files through the Epicor FileTransfer and ServerPath services. It can list, download, upload and delete accessible files. Uploads require an explicit `onExists: 'overwrite'` policy. The native service creates or overwrites the file, and Ferry then reads the destination back. A partial read through this backend can still load the whole file. Use a managed download for repeated ranges.

**ServerReferences** shows the Epicor assembly-reference catalog. A catalog entry means the name exists in the catalog. It does not guarantee the service can return its bytes. This provider is read-only. File sizes become known when it captures a download copy.

**CustomizationStore** reads compiled program files and their debugging information from database records, and can write them. The compiled program file, usually a DLL, is called the PE or Data payload. The debugging information is called the PDB or Symbols payload. Select and download them separately. Folder, Assembly and Version together identify the database key. Writing a record does not install a Function, recompile a BPM, load an assembly or activate code. With `onExists: 'fail'`, an existing key is a conflict. An explicit `onExists: 'overwrite'` replaces it unconditionally, without a revision guard. The provider can also delete a payload.

**ZIP** makes complete temporary archives from explicitly selected Ferry files. It also captures an existing archive for browsing and prepares edited copies. Saving uses an explicit Save As destination, or an explicit ReplaceOriginal save back to the captured source. ReplaceOriginal uses the captured revision for FileStore, or an explicit unconditional overwrite where the provider supports it. Its current limits are deliberately small. Read the [ZIP guide](ZIP.md) before promising a batch size.

Every application should ask the host which providers and operations are available. The repository includes more providers than some installations have installed.

## What happens during an upload

1. The application assigns a request ID and identifies the source and destination.
2. Ferry receives pieces of the file into temporary storage. It records how many bytes were accepted.
3. Ferry checks the complete temporary file against the source's SHA-256 hash.
4. The provider publishes the file using its own supported rules.
5. The provider verifies the destination. Ferry returns a receipt and closes the settled transfer.

SHA-256 is a fingerprint of the bytes. Matching fingerprints help detect a wrong or damaged file. They do not prove who is allowed to read the file and are not a substitute for authentication.

```mermaid
flowchart LR
    A[Send pieces] --> B[Check complete temporary file]
    B --> C[Publish through provider]
    C --> D[Verify destination]
    D --> E[Return receipt]
```

“All bytes sent” is not the same as “file saved.” The provider may still be verifying or publishing. Show those stages separately in the application. A verified success can still carry `cleanupPending`, meaning the destination is good but temporary resources need another cleanup attempt.

If the source did not provide a hash, the JavaScript library reads it once to calculate the hash. It then reads it again for the upload. Keep the source unchanged while this happens.

## Resume versus retry

A **request ID** is the name of one logical transfer. Keep it with the source, destination and pending result.

When sending bytes is interrupted, use the same ID and the same source bytes to resume. Ferry can reuse acknowledged bytes. A changed source or changed destination is a different operation and must not be disguised as a resume.

An interruption during final publication is different. The destination may already contain the file even though the reply never reached the application. Ferry reports that as **publication uncertain**. Do not upload another copy or delete the destination to “start clean.” Ask Ferry to reconcile the same request ID.

| Reconciliation result | What it means | Next step |
|---|---|---|
| `complete` | The destination was verified for this operation | Use the receipt; close the transfer if needed |
| `notCommitted` | The provider proved that this operation did not publish | Inspect the retained transfer and make a deliberate resume/retry decision |
| `unknown` | The evidence is still insufficient | Preserve the ID and state; investigate or reconcile later |

Pressing Cancel in an application only stops the local wait unless the server confirms cancellation. It cannot undo a publication that already happened.

```mermaid
flowchart TD
    Lost[Publication reply is missing or invalid] --> Keep[Keep the same request ID]
    Keep --> Check[Ask Ferry to reconcile]
    Check --> Complete[Complete: use verified receipt]
    Check --> Absent[Not committed: decide how to resume]
    Check --> Unknown[Unknown: preserve evidence]
    Complete --> Close[Close settled transfer]
    Unknown --> Check
```

## What happens during a download

The application chooses a provider/location and supplies a destination writer, called a **sink**. Ferry checks the source metadata and asks for a stable temporary copy where supported. It reads and verifies ranges. It asks the sink to finish only after the complete content is verified.

That stable copy is a **snapshot**. It keeps later parts of the download consistent if someone changes the original file. A listing is not a snapshot.

For resumable downloads, the sink retains a partial file and an identity record. Ferry rechecks retained bytes before reusing them. The supplied Node file sink refuses an existing final destination. Keep the same download request ID when resuming its partial file. A new ID is not a shortcut around a checkpoint mismatch.

A browser application must supply an appropriate sink. A sink that collects every piece into one Blob can be convenient for small files, but it holds the whole download in memory. The core SDK does not include a universal browser “Save file” implementation.

## Listing files without making false promises

`list` gives you a page of matching records and a cursor for the next page. `stat` gives you details for one exact location. `read` gives you a range of bytes.

Keep the same location and filters while following a cursor. If you change the search, begin a new listing. Most provider cursors are positions in a fresh ordered listing, so a file added or removed between pages can shift later results. Do not describe paging as a frozen view of a changing folder.

Recursion means walking into child folders. Only use it when the provider advertises it. FileStore and the assembly catalog are flat. They do not become folder trees because the application draws folders around them.

An unknown value is returned as `null`. Do not display it as zero, midnight, an empty revision, or as owned by the current user. Some providers cannot establish file dates or authors at all.

## Sandbox dates, notes and authors

Sandbox exposes editable `provider.note` and `provider.source`. It also records five read-only event fields:

| Field | What you can honestly display |
|---|---|
| `provider.publishedAt` | When Ferry recorded a verified publication, in UTC |
| `provider.publishedBy` | Who performed that Ferry publication |
| `provider.publishedSha256` | The hash verified for that publication |
| `provider.metadataUpdatedAt` | When the note/source metadata was last updated, in UTC |
| `provider.metadataUpdatedBy` | Who made that metadata update |

These are records of Ferry's actions. They are not native filesystem creation/modified dates, current-file ownership or an audit history. Another program can change the file without updating them. Existing files do not receive invented history.

Server code that produces a file can use the [C# helper](../examples/SandboxMetadata.cs) after closing its output. That records a note update. It does not claim Ferry published bytes that it never verified. Consumers must not write Ferry's private sidecar files.

## Replacement and deletion

Only advertise replacement when the selected provider supports it. FileStore supports revision-guarded replacement. Sandbox, FileTransfer and CustomizationStore offer only an explicit unconditional overwrite. ZIP editing creates a new complete archive, saved with Save As or an explicit ReplaceOriginal.

Deleting an old file and then uploading a new one is two actions. If the upload fails, the old file is already gone. Ferry does not present that sequence as safe replacement.

Use exact locations for deletion. If a provider offers a revision guard, pass the revision the user actually inspected. A content hash or a catalog version is not automatically a revision token. FileStore, Sandbox, FileTransfer and CustomizationStore also accept a content guard: the expected length and SHA-256 of the bytes the user saw. Both guards are checks just before the delete, not atomic with it, so a write in that short window is not caught.

## Permissions

Ferry acts under the authenticated Epicor caller. The backend and Function permissions determine access, along with the provider's documented scope rules. A folder appearing in a descriptor does not prove the caller can access it.

Sandbox does not add a Security Manager gate or per-file owner list. CompanyData is shared according to the installation's native permissions. Restricting an application's screens does not restrict other callers of the same Function endpoint.

CustomizationStore has a separate concern: its catalog is shared, and access to its provider includes write capability. Mapping a Function to a company is not proof of per-record authorization. Decide the intended audience before exposing a writable provider.

## Temporary files and cleanup

Temporary files serve different purposes: upload staging, stable download snapshots, optional read caches, and completed ZIP workspaces. Closing one does not imply that all the others were removed.

Ordinary SDK workflows attempt the appropriate close operations. If cleanup fails, retain the operation IDs and the cleanup details. Retry cleanup after the underlying issue is resolved. Do not recursively delete a whole temporary root because one file looks old.

Some cleanup happens lazily on a later request. “Lazy” means it will not run while no requests arrive. Ferry does not install a scheduled cleanup service. Unresolved publications must not be aged into permission to publish again.

## Choosing a build and knowing what was proved

Use the [named native build targets](INSTALL.md) for the actual Epicor/runtime family. Keep the host, providers and application's caller contract compatible. The older JSON-string `iArguments`/`oResult` caller is incompatible with `ferry/2`.

A generated package is not proof that Epicor compiled it. A compiler success is not proof that the intended user can use it. A successful administrator API test is not proof that an application's screens work. Record these checks separately.

The general transfer host does not impose one universal total-file limit. Real limits still come from native types, request sizes, memory, request duration and the selected backend. ZIP adds its own explicit admission limits. A successful small fixture is evidence for that fixture, not an unlimited-file claim.

```mermaid
flowchart TD
    Source[One maintained source tree] --> Old[Build target: Kinetic 2025.2 / EF6]
    Source --> New[Build target: Kinetic 2026.100 / EF Core]
    Old --> OldFiles[Separate packages and hash manifest]
    New --> NewFiles[Separate packages and hash manifest]
    OldFiles --> Verify[Compile and verify on intended target]
    NewFiles --> Verify
```

Continue with [working usage patterns](USAGE.md), [the exact SDK API](SDK-REFERENCE.md), or [operations and troubleshooting](OPERATIONS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
