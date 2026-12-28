# Use the SDK

This is the starting guide for application developers: concepts, connection, then an API summary.
The [handbook](HANDBOOK.md) explains the same concepts in plain English.
The [usage guide](USAGE.md) gives short recipes.
The [SDK reference](SDK-REFERENCE.md) lists every method and option.
The [error codes](ERROR-CODES.md) page lists every error code with its next step.

Ferry is the file-handling part of an application that runs against Epicor Kinetic.
It moves files through Epicor Functions and gives one API over many storage providers.

## What Ferry does

Ferry can upload, download, list, inspect and delete files when the chosen provider supports those actions.
It can also create and work with ZIP files through an optional provider.

Imagine an application that exports a report.
The application decides which report the user wants, who may export it, and where to offer it for saving.
Ferry moves the resulting bytes and checks that the destination holds the expected file.
Kinetic and the storage provider still decide which locations the authenticated user can access.

Ferry does not provide a file-picker screen, a login screen or application permissions.
It does not decide who should approve a report.
It is a library and a set of Epicor Functions that applications call.

Applications supply their authenticated caller, stable upload sources, verified download sinks and business rules.
CallLib and CallUBAQ are an external prerequisite.
Silica provides native I/O to Sandbox, ZIP and CustomizationStore.
Read the [installation guide](INSTALL.md) and the [release status](RELEASE-STATUS.md) before integration.

## The five names you will meet

| Name | Plain meaning |
|---|---|
| SDK | The JavaScript library an application calls. It handles the sequence of transfer requests. |
| Host | `Ferry/Dispatch`, the Function that receives requests, finds providers and manages upload progress. |
| Provider, also called a plugin | The part that understands one storage system. For example, FileStore understands database file rows. |
| Location | The exact address of a file in one provider. It can be a row ID, a folder and path, or several identity fields. |
| Receipt | The result that confirms what was published and what Ferry verified. |

A location only makes sense together with its provider.
`CompanyData/report.csv` in Sandbox is not automatically the same file as a similar FileTransfer location.
Keep the complete address that Ferry returns.
Do not rebuild one from the display name.

```mermaid
flowchart LR
    App[Your application] --> SDK[Ferry JavaScript library]
    SDK --> Host[Ferry Function]
    Host --> Provider[Chosen storage provider]
    Provider --> Storage[Files or database records]
    Host --> Temp[Temporary upload storage]
```

Applications written in C# or other languages can call the same typed Function contract directly.
The JavaScript library is a convenience, not a different storage system.

## Connect the application

The package name is `@simia-llc/ferry`.
Install the release directory as a local dependency.
The package does not require a registry publication.
Browser applications can import the supplied ES modules through their own build or hosting system.
Node helpers require Node.js 22 or later.
The core and Blob source are browser-neutral.
They need a modern JavaScript environment with the APIs they use, including `crypto.randomUUID` and `AbortSignal`.

```javascript
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';

const call = createEpicorCall({ invoke });
const ferry = createFerry({ call });
const result = await ferry.plugins.list();
if (!result.ok) {
  throw Object.assign(new Error(result.error.message), result.error);
}
```

For direct file imports without package installation, import `createFerry` from `../src/ferry.mjs`.
Import `createEpicorCall` from `../src/epicor-call.mjs`, relative to an example in the `examples` directory.

The package has these entry points:

| Import path | Contents |
|---|---|
| `@simia-llc/ferry` | `createFerry` and the core SDK |
| `@simia-llc/ferry/epicor` | `createEpicorCall`, the Function adapter |
| `@simia-llc/ferry/blob-source` | `createBlobSource` for browser uploads |
| `@simia-llc/ferry/node-files` | Node file sources and sinks |
| `@simia-llc/ferry/datasets` | Native DataSet helpers |
| `@simia-llc/ferry/efx`, `/efx-package`, `/efx-content` | Efx facade, package and content helpers |
| `@simia-llc/ferry/bpm`, `/bpm-content` | Bpm facade and content helpers |
| `@simia-llc/ferry/baq`, `/table`, `/reports`, `/report-store`, `/attachments`, `/system-monitor` | Typed provider facades |
| `@simia-llc/ferry/evidence`, `/evidence-content` | Evidence facade and content helpers |
| `@simia-llc/ferry/host`, `/filestore`, `/node-staging` | Executable protocol and reference adapters |

The application supplies `invoke`.
It accepts a library, Function, parameters, and an optional cancellation signal.
It returns the native outputs.
Keep credentials outside source files.
Do not convert a rejected request into a success result.
The next section shows how to write it.

## Write the invoke function

`invoke` makes one Epicor REST v2 Function call.
The adapter passes `{ library, function, parameters }` and an optional `AbortSignal`.
By default `library` is `Ferry` and `function` is `Dispatch`.

| Part | What to send or return |
|---|---|
| Method and URL | `POST <application-server>/api/v2/efx/<company>/<library>/<function>`. Escape each path segment. |
| `X-API-Key` header | A REST API key. REST v2 requires one. If the key has an access scope, the scope must allow the `Ferry` library. Add `FerryClient` when the page acquires the installed client. |
| `Authorization` header | The credentials of the signed-in user: `Basic` with user name and password, or a `Bearer` token. |
| `CallSettings` header | JSON such as `{"Company":"<company>","Plant":"<plant>"}`. Plant is optional. Use the same company as the URL. |
| `Content-Type` and `Accept` | `application/json` |
| Body | `JSON.stringify(parameters)`. The parameters are `iOperation`, `iRequest` and `iBase64`. |
| Success | Return the parsed JSON response object unchanged. It holds `oSuccess`, `oData`, `oErrorData`, `oBase64` and the other outputs. |
| HTTP failure | Throw an object with `status`, the HTTP status, and `message`, the `ErrorMessage` from the response body. |
| Network failure or cancellation | Throw the original error. A canceled `fetch` keeps `name: 'AbortError'`. |

The application server URL is the address of the Kinetic application server.
Give it a trailing `/`, so that a relative `api/v2/...` path keeps the server path.
Ferry needs no other route.
Providers are called by the host, not by `invoke`.

A refusal by Ferry arrives as an ordinary successful HTTP response with `oSuccess: false`.
Return it unchanged.
The adapter turns it into a typed error.

The adapter maps a thrown failure as follows:

| Thrown failure | Result |
|---|---|
| HTTP 401 or 403 | `ACCESS_DENIED` |
| Any other failure of a call that can change state | An uncertain code, such as `PUBLICATION_UNCERTAIN`, with `uncertain: true` |
| Cancellation of a read | `ABORTED` |
| Any other failure of a read | `EPICOR_FAILURE`, with the message in `context.epicorMessage` |

Do not retry inside `invoke`.
Ferry decides which failures are safe to repeat.
A hidden retry can repeat a write that already happened.

The `createInvoke` function below works in Node 22 and in a browser.
The configuration at the end is for a Node script.

```javascript
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';

// base: the application server URL, ending in '/'.
// authorization: returns the current Authorization header value.
export function createInvoke({ base, company, plant, apiKey, authorization }) {
  const callSettings = JSON.stringify(plant ? { Company: company, Plant: plant } : { Company: company });
  return async function invoke({ library, function: functionId, parameters }, signal) {
    const route = [company, library, functionId].map(encodeURIComponent).join('/');
    const response = await fetch(new URL('api/v2/efx/' + route, base), {
      method: 'POST',
      signal,
      headers: {
        'Content-Type': 'application/json',
        Accept: 'application/json',
        'X-API-Key': apiKey,
        Authorization: await authorization(),
        CallSettings: callSettings
      },
      body: JSON.stringify(parameters)
    });
    const text = await response.text();
    let body = null;
    try { body = text ? JSON.parse(text) : {}; } catch { body = null; }
    if (!response.ok)
      throw { status: response.status, message: body?.ErrorMessage ?? `HTTP ${response.status}` };
    if (body === null || typeof body !== 'object')
      throw { status: response.status, message: 'The response is not a JSON object.' };
    return body;
  };
}

const invoke = createInvoke({
  base: process.env.APP_SERVER_URL,
  company: process.env.COMPANY_ID,
  apiKey: process.env.API_KEY,
  authorization: async () => 'Basic ' + btoa(`${process.env.USER_ID}:${process.env.USER_PASSWORD}`)
});
const ferry = createFerry({ call: createEpicorCall({ invoke }) });
```

Read the values from the environment or a secret store.
Never put them in source files.
A browser page uses the token of the signed-in user instead of a password.

## Browser applications

A browser page can load the SDK in one of three ways:

1. Bundle `@simia-llc/ferry` with the build of the page. This is the preferred route.
2. Import the prebuilt module `dist/native/<lane>/browser-client/client.mjs`.
   It exports `createFerry`, `createEpicorCall`, `createBlobSource` and `validateFerryClientTypes`.
   Its types are in `ferry-browser-client.d.ts` in the same folder.
3. Acquire the installed client with `FerryClient/Get`.
   This needs a browser policy that allows code evaluation.
   Read [Installed browser client](#installed-browser-client).

In every case the page supplies `invoke`.
It sends the credentials of the signed-in user and an API key.
Ferry does not sign users in and does not provide a page host inside Kinetic.
The host of the page must give it the user token and the API key.
That integration is outside Ferry.
[Inlay](https://github.com/simia-llc/Inlay), a separate product, runs web apps inside Kinetic on the signed-in session.
Its guide explains how an app calls Functions.
An App Studio layer or a custom page needs its own integration.

## Select an operation

| SDK member | Purpose |
|---|---|
| `settings` | Read the effective protocol, scope, limits and cleanup policy |
| `plugins` | Discover provider capabilities |
| `files` | Read metadata and perform supported file operations |
| `readers` | Open and close managed readers |
| `upload`, `download` | Transfer bytes with verification |
| `transfers` | Inspect and reconcile transfer state |
| `io` | Coordinate operations with retained receipts |
| `directories` | Perform supported directory operations and walks |
| `batches` | Execute an explicit selection |
| `archives` | Create and read ZIP archives |
| `bundles` | Build an Efx library bundle in the Ferry host |
| `efx` | Read and modify supported Function definitions |
| `bpm` | Read and modify supported BPM directives |
| `baq` | List, export and run BAQs |
| `table` | Read rows from any BAQ-queryable table |
| `reports` | Read and write report definitions and layouts |
| `reportStore` | Read the custom report store and check drift |
| `attachments` | List and capture record attachments |
| `systemMonitor` | Read tasks, schedules and report outputs, and submit BAQ reports |
| `evidence` | Capture and query supported evidence sources |
| `pluginCall` | Call an advertised provider operation directly |

The [TypeScript declarations](../types/ferry.d.ts) define exact argument and result types.
The contract index in the `docs/ai` folder records the native signature and provider operations.
The installed descriptor defines the available operations for the current target.

Read the [examples](EXAMPLES.md) for complete transfer and report-history workflows.

## Pick the provider that matches the job

Every application should ask the host which providers and operations are available.
The release includes more providers than some installations install.
The [provider guide](PROVIDERS.md) compares all of them.
The file storage providers behave as follows.

| Provider | Use | Publication behavior |
|---|---|---|
| FileStore | Database file records | Create or exact-row revision-guarded replacement |
| Sandbox | Logical server folders | Create or explicit unconditional overwrite |
| FileTransfer | Native service files | Explicit unconditional overwrite |
| ServerReferences | Server reference catalog | Read-only snapshots |
| CustomizationStore | Compiled program and debug payloads | Create or overwrite either payload, metadata and delete, no activation |
| ZIP | Complete archives and entries | Immutable create and edit, Save As or save-back |

**FileStore** stores files in the Epicor database.
Use the exact returned row ID to read or change a file.
It supports replacement guarded by a revision.
A user can then avoid overwriting a row that changed after they inspected it.
Its initial reads and publication load the whole stored object.
Transfer in small pieces does not remove that memory cost.

**Sandbox** works with the supported logical server folders, such as UserData and CompanyData.
It reads and copies files in bounded pieces.
It creates a new file after it verifies a temporary copy.
It can overwrite a file only on an explicit unconditional request.
It does not offer a file revision token.

**FileTransfer** reads files through the native FileTransfer and ServerPath services.
It can list, download and delete accessible files.
It writes only by explicit unconditional overwrite, with verified readback.
A partial read through this backend can still load the whole file.
Use a managed download for repeated ranges.

**ServerReferences** shows the assembly-reference catalog of the server.
A catalog entry means the name exists in the catalog.
It does not guarantee that the service can return its bytes.
This provider is read-only.
File sizes become known when it captures a download copy.

**CustomizationStore** reads compiled program files and their debugging information from database records.
The compiled program file, usually a DLL, is the PE or Data payload.
The debugging information is the PDB or Symbols payload.
Select and download them separately.
Folder, Assembly and Version together identify the database key.
It can create or overwrite either payload and edit metadata.
Writing a record does not install a Function, recompile a BPM, load an assembly or activate code.

**ZIP** makes complete temporary archives from explicitly selected Ferry files.
It also captures an existing archive for browsing and prepares edited copies.
Saving uses an explicit Save As destination or a save-back to the captured source.
Read the [ZIP guide](ZIP.md) before you promise a batch size.

## File identity

Preserve the complete location returned by a provider.
A filename is not a universal identity.
Keep revision and hash values separate.
A revision can identify metadata without identifying the file bytes.

Use a stable source for uploads.
Use a destination that can verify the complete downloaded bytes.
Do not expose a partial file as the final result.

## What happens during an upload

1. The application assigns a request ID and identifies the source and destination.
2. Ferry receives pieces of the file into temporary storage. It records how many bytes it accepted.
3. Ferry checks the complete temporary file against the SHA-256 hash of the source.
4. The provider publishes the file with its own supported rules.
5. The provider verifies the destination. Ferry returns a receipt and closes the settled transfer.

SHA-256 is a fingerprint of the bytes.
Matching fingerprints help detect a wrong or damaged file.
They do not prove who may read the file and do not replace authentication.

```mermaid
flowchart LR
    A[Send pieces] --> B[Check complete temporary file]
    B --> C[Publish through provider]
    C --> D[Verify destination]
    D --> E[Return receipt]
```

"All bytes sent" is not the same as "file saved."
The provider can still be verifying or publishing.
Show those stages separately in the application.
A verified success can still carry `cleanupPending`.
The destination is then good, but temporary resources need another cleanup attempt.

If the source supplies no hash, the SDK reads the source once to calculate the hash.
It then reads the source again for the upload.
Keep the source unchanged while this happens.

## Resume versus retry

A **request ID** is the name of one logical transfer.
Keep it with the source, destination and pending result.
Persist request IDs before you send recoverable operations.

When sending bytes is interrupted, call `ferry.upload` again to resume.
Ferry reuses the bytes it already accepted.
The host compares these facts with the first call:

| Fact | Rule on resume |
|---|---|
| `requestId` | The same ID |
| `source.fileName` | Exactly the same name. A renamed copy of the same file does not match. |
| `source.byteLength` | The same length |
| `source.sha256` | The same hash. If you omit it, the SDK computes it from the bytes, so the bytes must be the same. |
| `destination` | The same plugin and exactly the same location object |
| `onExists` | The same policy |
| `requestedChunkBytes` | Not compared. Use the same value or a larger one, because the host keeps the chunk size it admitted first. |

Any other difference returns `CONFLICT` with the message "Request ID belongs to different transfer facts or ownership."
A changed source or changed destination is a different operation.
Do not disguise it as a resume.

A browser `File` object does not survive a page reload.
Before the first call, store the request ID and the facts in the table.
After a reload, ask the user to select the same file again.
Then compare its name and size with the stored facts before you resume.

An interruption during final publication is different.
The destination can already contain the file even though the reply never reached the application.
Ferry reports that as **publication uncertain**.
Do not upload another copy or delete the destination to "start clean."
Ask Ferry to reconcile the same request ID, with the same immutable facts.

`ferry.transfers.reconcile({ requestId })` returns `{ ok: true, value }`.
Read `value.status`:

| `value.status` | What it means | Next step |
|---|---|---|
| `complete` | The destination was verified for this operation | The receipt is `value.receipt`. Then call `transfers.close({ requestId })`. |
| `notCommitted` | The provider proved that this operation did not publish | To finish, call `ferry.upload` again with the same request ID and facts. Ferry publishes the kept bytes. To abandon, call `transfers.cancel` and then `transfers.close`. |
| `notCommitted` with `cancellable: false` | The transfer was canceled, so it never published | Call `transfers.close` if it is not closed yet. Then delete your stored record. |
| `unknown` | The evidence is still insufficient | Preserve the ID and state. Investigate or reconcile later. |

Calling `ferry.upload` again while publication is uncertain does not publish twice.
The host reads the kept state of that request ID first and answers `PUBLICATION_UNCERTAIN` again, with `uncertain: true` and the same `requestId`.
It does not check the destination first, so a destination that already holds the file cannot hide the uncertainty.
This answer does not settle the outcome.
Reconcile first.

Calling `ferry.upload` again after a completed upload returns the saved receipt, even after `transfers.close`.
The host answers from the kept state, so a destination that now holds the file cannot refuse it.
A transfer that was canceled and then closed keeps no receipt.
Calling `ferry.upload` again on it reports `PUBLICATION_UNCERTAIN`, or `INVALID_REQUEST` if the destination check refuses.
Reconcile then answers `notCommitted`.

Pressing Cancel in an application only stops the local wait, unless the server confirms cancellation.
It cannot undo a publication that already happened.
A verified success can carry pending cleanup, which remains a separate obligation.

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

Read the [recovery guide](RECOVERY.md) for the full rules.

## What happens during a download

The application chooses a provider and location and supplies a destination writer, called a **sink**.
Ferry checks the source metadata and asks for a stable temporary copy where supported.
It reads and verifies ranges.
It asks the sink to finish only after the complete content is verified.

That stable copy is a **snapshot**.
It keeps later parts of the download consistent if someone changes the original file.
A listing is not a snapshot.

For resumable downloads, the sink keeps a partial file and an identity record.
Ferry rechecks kept bytes before it reuses them.
The supplied Node file sink refuses an existing final destination.
Keep the same download request ID when you resume its partial file.
A new ID is not a shortcut around a checkpoint mismatch.

A browser application must supply an appropriate sink.
A sink that collects every piece into one Blob is convenient for small files.
It holds the whole download in memory, though.
The core SDK does not include a universal browser "Save file" implementation.

## Listing files without false promises

`list` gives a page of matching records and a cursor for the next page.
`stat` gives details for one exact location.
`read` gives a range of bytes.

Keep the same location and filters while you follow a cursor.
If you change the search, begin a new listing.
Most provider cursors are positions in a fresh ordered listing.
A file added or removed between pages can shift later results.
Do not describe paging as a frozen view of a changing folder.

Recursion means walking into child folders.
Use it only when the provider advertises it.
FileStore and the assembly catalog are flat.
They do not become folder trees because the application draws folders around them.

An unknown value is returned as `null`.
Do not display it as zero, midnight, an empty revision, or "owned by the current user."
Some providers cannot establish file dates or authors at all.

## Sandbox dates, notes and authors

Sandbox exposes editable `provider.note` and `provider.source`.
It also records five read-only event fields:

| Field | What you can honestly display |
|---|---|
| `provider.publishedAt` | When Ferry recorded a verified publication, in UTC |
| `provider.publishedBy` | Who performed that Ferry publication |
| `provider.publishedSha256` | The hash verified for that publication |
| `provider.metadataUpdatedAt` | When the note or source metadata was last updated, in UTC |
| `provider.metadataUpdatedBy` | Who made that metadata update |

These are records of actions by Ferry.
They are not native file creation or modification dates, current-file ownership or an audit history.
Another program can change the file without updating them.
Existing files do not receive invented history.

Server code that produces a file can record a note with typed `updateMetadata` after it closes its output.
That records a note update.
It does not claim that Ferry published bytes it never verified.
Consumers must not write the private sidecar files of Ferry.

## Replacement and deletion

Only advertise replacement when the selected provider supports it.
FileStore supports revision-guarded replacement.
Sandbox, FileTransfer and CustomizationStore accept only explicit unconditional overwrite.
ZIP editing creates a new complete archive and uses Save As or save-back.

Deleting an old file and then uploading a new one is two actions.
If the upload fails, the old file is already gone.
Ferry does not present that sequence as safe replacement.

Use exact locations for deletion.
If a provider offers a revision guard, pass the revision the user actually inspected.
A content hash or a catalog version is not automatically a revision token.

## Permissions

Ferry acts under the authenticated caller.
The backend and Function permissions determine access, along with the documented scope rules of the provider.
A folder that appears in a descriptor does not prove that the caller can access it.

Sandbox does not add a Security Manager gate or a per-file owner list.
CompanyData is shared according to the native permissions of the installation.
Restricting the screens of an application does not restrict other callers of the same Function endpoint.

The CustomizationStore catalog is shared, and access to its provider includes write capability.
Mapping a Function to a company is not proof of per-record authorization.
Decide the intended audience before you expose a writable provider.

## Temporary files and cleanup

Temporary files serve different purposes: upload staging, stable download snapshots, optional read caches, and completed ZIP workspaces.
Closing one does not imply that the others were removed.

Ordinary SDK workflows attempt the appropriate close operations.
If cleanup fails, keep the operation IDs and the cleanup details.
Retry cleanup after the underlying issue is resolved.
Do not recursively delete a whole temporary root because one file looks old.

Some cleanup happens lazily on a later request.
"Lazy" means it does not run while no requests arrive.
Ferry does not install a scheduled cleanup service.
Unresolved publications must not age into permission to publish again.

## Construction and results

```javascript
import { createFerry } from '@simia-llc/ferry';
import { createEpicorCall } from '@simia-llc/ferry/epicor';

const call = createEpicorCall({ invoke });
const ferry = createFerry({ call });
```

`invoke({ library, function, parameters }, signal)` is supplied by the application.
It performs the authenticated Function call.
Return native outputs directly, under `parameters`, or as `scalars` plus `datasets`.
The adapter defaults to library `Ferry` and Function `Dispatch`.
The `library` and `functionId` constructor options select another explicitly installed route.

Most applications should use this adapter.
A custom `call(operation, args, bytes, signal)` must return `{ result: { ok: true, value }, bytes? }` or `{ result: { ok: false, error } }`.
It must preserve publication uncertainty and typed failures.

SDK operations return `{ ok: true, value }` or `{ ok: false, error }`, including access denials.
Error fields are `code`, `message`, `retryable`, `uncertain`, `status`, and `context`.
Applicable workflows also include request IDs or kept archive handles.
Constructors and source helpers can throw on invalid construction arguments.
The typed provider facades, such as `ferry.baq`, also throw or reject with a `TypeError` for malformed arguments.
That happens before any call, so nothing ran.
Check `ok` before you use `value`.
The [error codes](ERROR-CODES.md) page lists every code with its next step.

Use this helper to keep typed error details when you work with exceptions:

```javascript
function requireSuccess(result) {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
}
```

An error can contain a request ID, `uncertain`, backend context and cleanup details.
Preserve them. Do not reduce an error to a display string.

`source` below means `{ plugin, location }`, with a complete location owned by the provider.
A signal is an optional `AbortSignal`.
Methods with positional parameters expect the signal in the position shown, not inside the location.

## Settings, discovery and files

| Method | Inputs | Success value |
|---|---|---|
| `settings.effective(options = {}, signal)` | Normally `{}` | Effective protocol, scope, limits and cleanup policy reported by the host |
| `plugins.list(options = {}, signal)` | Normally `{}` | `plugins` keyed by address, discovery errors and the retained DataSet |
| `plugins.refresh(options = {}, signal)` | Normally `{}` | Same fresh discovery behavior |
| `files.stat(source, signal)` | Exact source | `{ exists, file, dataSet }`. `file` is absent when not found. |
| `files.list(options, signal)` | `plugin`, positive `pageSize`, provider `location` and filters, optional `cursor` | `{ files, nextCursor, dataSet }` |
| `files.aggregate(options, signal)` | `plugin` and provider aggregate arguments | The provider `list.aggregate` result |
| `files.read(source, offset, length, signal, options = {})` | Nonnegative offset, positive length, provider options such as `snapshotId` or `cacheMinutes` | `{ result, bytes }`. `bytes` is a `Uint8Array`. `result` holds verified range facts. |
| `files.updateMetadata(source, patch, expectedRevision, signal, options = {})` | Provider-supported patch, revision where required, optional `operationId` | Updated `file` and retained native data |
| `files.metadataStatus(source, operationId, signal)` | Exact source and metadata operation ID | State of that metadata operation |
| `files.reconcileMetadata(source, operationId, signal)` | Exact source and metadata operation ID | Reconciled outcome of that operation |
| `files.closeMetadata(source, operationId, signal)` | Exact source and metadata operation ID | Close receipt |
| `files.delete(source, expectedRevision, signal)` | Exact source and optional enforceable revision | Provider deletion receipt |

After an update of Ferry or a provider, discovery can show the previous description for a moment.
The server may still run the previously compiled library.
Call `plugins.refresh` again before you rely on a new capability.

Common list filters are `kind: 'file' | 'directory' | 'both'` and `nameContains`.
`recursive: true` requires a supporting provider.
Keep every filter and location unchanged while you follow a cursor.
Unknown facts are null.
The individual provider guides document provider-specific filters and metadata.

`files.read` provider options are the **fifth** argument.
The SDK prevents them from changing the selected location, offset or length.
The SDK checks that each returned range matches its offset, length and SHA-256.
Snapshot-required providers need a `read.begin` first.
An ordinary `download` manages that lifecycle for you.

The `files` member also holds the I/O extension conveniences: `copy`, `move`, `remove`, `rename` and `setMetadata`.
It also holds the verification and iteration helpers.
They need an installed host and provider I/O extension 1.

## Upload

```javascript
const result = await ferry.upload({
  requestId, source: byteSource, destination: { plugin, location },
  onExists: 'fail', requestedChunkBytes: 65536, signal,
  onProgress: progress => console.log(progress.phase),
  progressPollMs: 1000
});
```

| Option | Requirement or default |
|---|---|
| `requestId` | GUID. Generated if omitted. Persist an explicit ID when recovery matters. |
| `source` | `{ fileName, byteLength, read(offset, length, signal), sha256? }` |
| `destination` | `{ plugin, location }`. Creation options belong to the provider. |
| `onExists` | Defaults to `fail`. `replace` only where supported and guarded. `overwrite` explicitly requests unconditional native writing where supported. |
| `requestedChunkBytes` | Required positive safe integer. The host can admit a smaller chunk. |
| `signal` | Optional local cancellation signal |
| `onProgress` | Optional observer. Its exceptions cannot change the transfer outcome. |
| `progressPollMs` | Defaults to 1000. A positive integer when progress polling is used. |

The source must return exactly the requested range as a `Uint8Array`.
Byte length must be a nonnegative safe integer.
A supplied SHA-256 must be lowercase 64-character hexadecimal.
Otherwise omit it and let Ferry hash the source through bounded reads.
Source bytes must stay stable through hashing, upload and any resume.

A chunk size in an example is a caller choice, not a measured service limit.
The host reports the admitted size.

Success is a receipt with canonical `destination.location`, `byteLength`, `stagedSha256` and `destinationVerified`.
Preserve `cleanupPending` and `cleanupError` when they are returned.
Failure includes `error.requestId`.
Reuse the same logical request after interrupted transmission.
Reconcile uncertain publication before another attempt.

This example uploads a browser file to FileStore:

```javascript
import { createBlobSource } from '@simia-llc/ferry/blob-source';

const plugin = 'FerryStorage/FerryPlugin_FileStore';
const discovered = requireSuccess(await ferry.plugins.list());
if (!discovered.plugins[plugin]) throw new Error('FileStore is unavailable');

const requestId = crypto.randomUUID(); // Persist with source and destination for recovery.
const uploaded = requireSuccess(await ferry.upload({
  requestId,
  source: createBlobSource(file),
  destination: { plugin, location: { fileName: file.name } },
  requestedChunkBytes: 256 * 1024
}));
const details = await ferry.files.stat({ plugin, location: uploaded.destination.location });
```

## Download and sink interface

`download({ requestId, source, sink, requestedChunkBytes, signal, onProgress })` requires the selected source, a sink, and a positive chunk size.
An omitted request ID is generated.
The request ID is also the managed snapshot ID for this download.

| Sink member | Contract |
|---|---|
| `prepare({ requestId, source, file }, signal)` | Prepare storage. Return `{ acceptedBytes }`, normally zero for a new destination. |
| `write(offset, bytes, signal)` | Persist a verified range |
| `finish({ requestId, source, file, byteLength, sha256 }, signal)` | Confirm that the sink holds exactly the bytes it was given, then expose the output. Return `{ byteLength, sha256 }`. |
| `read(offset, length, signal)` | Required only for nonzero resume. Return kept bytes for revalidation. |
| `close()` | Optional failure cleanup of local handles. It does not prove destination publication. |

The SDK checks every range before it calls `write`.
It also checks the whole-file SHA-256 against the snapshot of the provider, when the provider reports one.
It calls `finish` only after those checks pass, with the length and SHA-256 of the bytes it passed to `write`.
`finish` must confirm that the sink stored those bytes.
A sink that keeps bytes in memory can compare its stored length and return the values it received.
A sink that writes to disk should hash what it wrote, as the Node file sink does.
The SDK refuses a `finish` result whose length or hash differs.

Success includes `requestId`, canonical `source`, `file`, `byteLength`, `sha256` and the result of the sink.
It can also report pending snapshot cleanup.
On failure the SDK attempts sink close and snapshot close.
It keeps secondary cleanup errors without replacing the primary failure.

No browser file-saving sink is bundled.
Choose a sink with suitable memory and persistence behavior for the application.
This in-memory sink suits small files in a browser.
It does not resume, so it always starts at zero.

```javascript
function createBlobSink(type = 'application/octet-stream') {
  let parts = [];
  let stored = 0;
  let blob = null;
  return {
    prepare() { parts = []; stored = 0; return { acceptedBytes: 0 }; },
    write(offset, bytes) {
      if (offset !== stored) throw new Error('Out-of-order write');
      parts.push(bytes.slice());
      stored += bytes.length;
    },
    finish({ byteLength, sha256 }) {
      if (stored !== byteLength) throw new Error('Stored length differs');
      blob = new Blob(parts, { type });
      parts = [];
      return { byteLength, sha256 };
    },
    close() { parts = []; },
    get blob() { return blob; }
  };
}

const sink = createBlobSink();
const downloaded = await ferry.download({
  requestId: crypto.randomUUID(),
  source: { plugin, location },
  sink,
  requestedChunkBytes: 256 * 1024
});
if (!downloaded.ok) throw Object.assign(new Error(downloaded.error.message), downloaded.error);
const link = Object.assign(document.createElement('a'), {
  href: URL.createObjectURL(sink.blob), download: downloaded.value.file.fileName ?? 'download'
});
link.click();
```
For Node, use `openFerryFileSource(path, options)` and `createFerryFileSink(path)` from `@simia-llc/ferry/node-files`.
That module also exports lower-level `openFileSource` and `createFileSink`.
They use an older artifact-shaped interface and are not drop-in SDK inputs.

`createBlobSource(blob, { fileName, sha256 } = {})` from `@simia-llc/ferry/blob-source` uses `blob.name` if available.
Supply a filename for a plain Blob.
A Node upload source opens asynchronously.
The caller must close it in `finally`.

## Transfer control

All methods below take `(options, signal)`.
Use the same authenticated user and company that own the transfer.

| Method | Options | Meaning |
|---|---|---|
| `transfers.status` | `{ requestId }` | Read state, progress and receipt |
| `transfers.advance` | `{ requestId }` | Continue staged verification. An ordinary upload handles this. |
| `transfers.reconcile` | `{ requestId }` | Establish a complete, notCommitted or unknown publication outcome |
| `transfers.cancel` | `{ requestId }` | Cancel a safely cancelable unfinished transfer |
| `transfers.close` | `{ requestId }` | Close a settled complete or canceled transfer |
| `transfers.cleanup` | `{ requestId, dryRun? }` | Inspect or remove one closed transfer. Dry run defaults to true. |
| `transfers.maintenance` | `{ pageSize, inactiveBeforeUtc, cursor?, dryRun? }` | Page through eligible closed state under the current user and company. Dry run defaults to true. |

`transfers.status` returns the state that the host keeps for the transfer.
Its main fields are `phase`, `acceptedBytes`, `chunkBytes`, `source`, `destination` and `onExists`.
It also has `verifiedBytes` while the host verifies, and `receipt` after completion.
An unknown request ID returns `NOT_FOUND`.

| `phase` | Meaning |
|---|---|
| `transfer` | The host accepts bytes. `acceptedBytes` says how many it has. |
| `verifying` | The host checks the staged file against the source hash. |
| `ready` | The staged file is verified and waits for publication. |
| `publishing` | Publication started. The outcome is not recorded yet. |
| `uncertain` | Publication may have happened. Reconcile it. |
| `complete` | The provider verified the destination. `receipt` holds the result. |
| `cancelled` | The transfer was canceled before publication. |
| `closed` | The transfer is settled and its staged bytes are removed. |
| `admissionPending` | A copy or move reserved this upload and has not started it yet. |

The `onProgress` observer reports its own phases: `preparing`, `transferring`, `verifying`, `publishing` and `complete`.
They describe the work of the SDK, not the stored host state.

`transfers.reconcile` returns `{ status, receipt }` for `complete`, and `{ status, cancellable }` otherwise.

Explicit cleanup can find that a later request already performed lazy cleanup.
Inspect the actual state and errors.
Do not treat every repeated cleanup as a new failure.
Cleanup cannot safely cancel or forget an unresolved publication.

## Archive methods

Every archive operation requires an explicit `plugin`, normally `FerryZip/FerryPlugin_Zip`.
All options go in a single object, and `signal` belongs in that object.
Most methods generate a GUID if `requestId` is omitted.
Recovery requires you to keep the appropriate IDs and immutable facts.

| Method | Operation-specific inputs |
|---|---|
| `archives.create` | `entries`, optional `fileName`. Each entry has `entryName`, `kind`, and a `source` for files. |
| `archives.open` | `source`: one ordinary Ferry source |
| `archives.edit` | `archiveId`, `expectedArchiveSha256`, `changes`. Use a new operation ID for the new immutable result. |
| `archives.save` | `archiveId`, `saveMode: 'SaveAs'` or `'ReplaceOriginal'`, optional `onExists`. SaveAs requires `destination`. Save-back uses the captured source. Use a separate save request ID. |
| `archives.status` | `requestId` of the operation to inspect |
| `archives.reconcile` | Same save request ID and immutable archive, mode and destination facts |
| `archives.cancel` | `requestId`. Cooperative cancellation, not proof that an in-flight call stopped. |
| `archives.close` | `requestId`. Close or discard owned resources after a settled outcome. |
| `archives.downloadZip` | `entries` for a new archive **or** an existing `archive`. Optional `fileName`, creation `requestId`, `downloadRequestId`, plus normal download sink, chunk, signal and progress options. |

The SDK joins entries and changes to ordinary source records and location tables with scalar keys.
Callers normally need not construct those tables themselves.
Direct native callers must use explicit collection markers in the native DataSet.

An archive handle supplies `archiveId`, `requestId`, `location`, `rootLocation`, length, hash and retention facts.
Preserve returned locations.
List entries under `rootLocation`.
Download the completed ZIP through `location`.
Use returned entry locations for entry downloads.
Editing changes the new artifact, never the original handle.

`downloadZip` closes only an archive it created, and only after a successful download.
On failure it keeps `error.archive`, `error.creationRequestId` and `error.downloadRequestId`.
Preserve those for download recovery.
A caller-supplied archive remains the responsibility of the caller.

ZIP construction is synchronous and not resumable.
A kept, fully verified archive can be downloaded again during its retention period.
SaveAs passes through an explicit `onExists` policy.
ReplaceOriginal saves to the captured backing identity.
It uses the captured revision for FileStore replacement, or explicit unconditional overwrite where supported.
Read the [ZIP guide](ZIP.md) for behavior and limits.

Archive caller budgets and `requestedChunkBytes` must be positive JavaScript safe integers.
Numeric archive and receipt `byteLength` values must be nonnegative safe integers.
Lossy received lengths produce `INVALID_CONTRACT`.
A lossy save or reconcile receipt instead preserves `PUBLICATION_UNCERTAIN` and the same recovery ID.
Publication may have completed in that case.
Sizes and offsets around 4 GiB remain exact numbers.
Native-only ZIP64 work uses checked CLR numeric representations, independent of the SDK numeric contract.

## Calling an advertised provider extension

Use `ferry.pluginCall(plugin, pluginOperation, arguments, signal, bytes)` for a documented provider operation:

```javascript
const response = await ferry.pluginCall(plugin, 'read.close',
  { location: selected.location, snapshotId });
if (!response.ok) {
  // Keep response.error and the same snapshot identity for recovery.
}
```

A successful value holds the lower-level `{ result, bytes }` envelope.
The adapter `call('plugin.call', ...)` returns that envelope without the outer `{ ok, value }`.
Use advertised operations only.
Calling an internal-looking method name does not grant another provider capability.
Descriptor operation effects classify uncertain changes.
Ferry treats unknown extensions conservatively.

The typed facades `efx`, `bpm`, `baq`, `table`, `reports`, `reportStore`, `attachments` and `systemMonitor` wrap these calls.
The Efx facade exposes operation records.
Read each provider guide for its operations.

## Host bundles

The Ferry host can build an Efx library bundle itself.
Call `bundles.begin`, then `bundles.advance` until the phase is ready, then `bundles.close`.
`bundles.run(options, signal)` begins and advances until a settled phase: `ready`, `failed`, `unknown` or `closed`.
A lost advance reply is reported as uncertain.
`bundles.status` then shows what the host recorded.

## Installed browser client

`FerryClient/Get` returns a descriptor and JavaScript source.
`FerryClient/GetTypes` returns a descriptor and TypeScript declarations.
Check the declared byte count and SHA-256 before use.
Keep source acquisition separate from application authentication.

`Get` takes no inputs and returns two strings: `oDescriptor` (JSON) and `oSource`.
The source is a JavaScript expression that produces the factories.
The descriptor has `contract: "ferry/browser-client/1"`, `sdkVersion`, UTF-8 `bytes`, SHA-256 `sha256` and `exports`.
The exports are `createFerry`, `createEpicorCall`, `createBlobSource` and `validateFerryClientTypes`.
`validateFerryClientTypes({ runtimeDescriptor, typesDescriptor, declarations })` checks the declarations that `FerryClient/GetTypes` returns against the client descriptor.
Check the contract, required factories, length and digest before you initialize the expression.

The digest detects response corruption.
The authenticated installation supplies the trust boundary.
The digest is not an independent signature.
The product version is provenance, not a compatibility gate.

The client contains no credentials and no automatic endpoint selection.
Supply the authenticated `invoke` callback of the consumer to `createEpicorCall`.
Then pass the adapter to `createFerry`.
Browser policy must allow code initialization.
An absent, denied or incompatible installation must fail explicitly.
It must not fall back to a stale embedded SDK.

Acquire the client once per authenticated owner lifetime.
Acquire it again when a new owner opens.
An open owner keeps its acquired JavaScript, while native operations use the currently installed backend.

## Native wire format

The public protocol is `ferry/2`.
Control values use typed DataSets and scalars.
Base64 carries file bytes only.
Do not send the internal JSON interface as the public Function signature.
The native inputs are `iOperation` (String), `iRequest` (DataSet) and `iBase64` (String).
Structured outputs are DataSets plus scalar status and error fields.
The older JSON-string `iArguments` and `oResult` caller is incompatible with `ferry/2`.

## Builds and what was proved

Use the [named build lanes](INSTALL.md#build-lanes) for the actual Kinetic release and runtime family.
Keep the host, providers and the caller contract of the application compatible.

A generated package is not proof that Kinetic compiled it.
A compiler success is not proof that the intended user can use it.
A successful administrator API test is not proof that the screens of an application work.
Record these checks separately.

The general transfer host imposes no universal total-file limit.
Real limits still come from native types, request sizes, memory, request duration and the selected backend.
ZIP adds its own explicit admission limits.
A successful small fixture is evidence for that fixture, not an unlimited-file claim.

```mermaid
flowchart TD
    Source[One source tree] --> Lanes[Build lanes for each native API]
    Lanes --> Files[Separate packages and hash manifests]
    Files --> Verify[Compile and verify on the intended target]
```

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
