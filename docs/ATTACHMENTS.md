# Attachments

Attachments gives Ferry read access to the files attached to Epicor Kinetic records.
Examples are drawings on a job, certificates on a purchase order and payment documents on a vendor.
It lists attachments and reports document types and their storage.
It checks whether each file is still in storage.
It captures one file, or many in a ZIP, on the server.
Captured files download through normal verified, resumable Ferry reads.

The address is `FerryAttachments/FerryPlugin_Attachments`.
It is **read-only**: it never attaches, replaces or deletes a file.

## When to use it

- **Pull the documents for a record:** list the attachments of a job or order, then download one or capture them all as one ZIP.
- **Audit storage:** check a set of attachments. Find the ones whose file is gone, that are only links, or whose storage is not configured.
- **Package and move documents:** capture a selection with a manifest of what was captured and what was not.

## How attachments are stored

An attachment is two rows.
`XFileRef` is the document, with its number (`XFileRefNum`), locator, description and document type.
`XFileAttch` links a business record to that document.
One document can be linked to several records.

The document type decides where the file lives.
The native storage types are SharePoint (1), file system (2), attachment link (3) and collaboration link (4).
The others are ECM (5), Dropbox (6) and Google Drive (7).
A blank document type means the company default.
Ferry never reads storage settings or credentials.
It asks the native storage dispatcher (`AttachmentSvc.DownloadFileFromDocumentStorage`) for the bytes.
So every storage type that the native service supports works the same way.

```mermaid
flowchart LR
  R[Business record] -->|XFileAttch| X[XFileRef: number, locator, document type]
  X --> T[DocType: storage type]
  T -->|1, 2, 5, 6, 7| D[Native storage dispatcher] --> B[File bytes]
  T -->|3, 4| L[Link only: reported, never fetched]
  T -->|blank| C[Company default]
```

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the provider operations and fields. |
| `docTypes.list` | read | Every document type with its storage kind, whether it is link-only, and its size and extension settings. Credential columns are never returned. |
| `attachments.list` | read | One page of attachment links (`AttachmentSvc.GetRows`), filtered by exact record keys or reference number. `pageSize` is required, and `0` asks for every match. Follow `nextCursor` for the next page. |
| `attachments.tables` | read | Every table that has attachments, in table order. |
| `attachments.records` | read | One page of the records of a table, each with its attachment count, in key order. `pageSize` counts records and is required. A record never splits across pages. |
| `files.check` | read | For each selected `xFileRefNum`, reports whether the file still exists in storage. |
| `files.capture` | ownedState | Downloads the selected files into an owned capture. One reference gives the file itself, and several give `files.zip` with `manifest.json`. |
| `capture.status` | read | Returns the receipt of a capture. |
| `capture.close` | ownedState | Releases a capture. |
| `list` | read | Lists the attachments of a record folder as files. |
| `stat` | read | Returns the metadata of one attachment, capture or record folder. |
| `read.begin` | ownedState | Downloads an attachment once into a snapshot that the caller owns. |
| `read` | read | Returns a bounded byte range from a snapshot or a capture. |
| `read.status` | read | Reports the state of a snapshot. |
| `read.acquire` | read | Native callers only. Returns a copy capability for an open snapshot. |
| `read.close` | ownedState | Releases a snapshot. |

### Arguments and results

- `docTypes.list {}` returns `items` with `docTypeId`, `description`, `storageType`, `storage`, `linkOnly`, `fileTransferMode`, `maxAllowedSize`, `allowedFileExtensions` and `globalDocType`. It fails with `ACCESS_DENIED` when the caller cannot read document types.
- `attachments.list` takes `pageSize` (whole number, 0 or more), `cursor`, `relatedToSchemaName`, `relatedToFile`, `key1` to `key6`, `foreignSysRowId` and `xFileRefNum`. Filters are exact matches joined by AND.
- `attachments.list` items carry the record keys, `attachNum`, `xFileRefNum`, `docTypeId`, `fileName`, `description`, `locator`, `reference`, `attachmentRevision`, `storageType`, `storage` and `linkOnly`. The result also has `morePages`, `selectionDigest`, `nextCursor` and `consistency`.
- `attachments.tables {}` returns `tables` with `relatedToFile` and `relatedToSchemaName`.
- `attachments.records` takes `relatedToFile` (required), `relatedToSchemaName`, `pageSize` (1 or more, counting records) and `cursor`. Each record carries its keys, `foreignSysRowId` and its `attachments` count.
- `files.check` takes `xFileRefNums`, unique whole numbers from 1 to the Int32 maximum. Each outcome has `status`, `nativeExists`, `confirmedBy`, and when measured `byteLength` and `sha256`.
- `files.capture` takes `captureId` (a UUID) and `xFileRefNums`. The receipt has `representation` (`file` or `files.zip`), `fileName`, `contentType`, `byteLength`, `sha256`, `outcomes` and `closed`.

`xFileRefNum` values must be whole numbers from 1 to the Int32 maximum.
`pageSize` and a read `length` must also be whole numbers.
A whole-valued number such as `25.0` is accepted.
`10.6` or the text `"25"` is refused with `INVALID_REQUEST`, never rounded.

## Browsing tables and records

No native business object groups or counts attachments.
The Attachment, XFileRef, AttachmentTransfer and XAttachMetaData contracts only list, get, download and manage storage.
Listing every attachment to find the tables is too heavy on a large installation.
So both browsing operations use `AttachmentSvc.GetRows` alone, which accepts a `BY` ordering in its where clause.
They use no direct database access.

- `attachments.tables` asks for one row past the last table seen (`RelatedToFile > 'last' BY RelatedToFile`). It reads once per table, plus one read that finds none. A repeated table returns `INTEGRITY`.
- `attachments.records` reads one table ordered by `RelatedToSchemaName` and `Key1` to `Key6`, in native pages of 500 rows.
- It groups consecutive rows into records and stops when the requested number of records is complete.
- Its cursor resumes at the first row of the next record. The 500-row native page is an operating choice, not a limit.

Pages are separate native reads, so records can shift between requests when attachments change.

## How files are identified

A location is exactly one of these forms:

- `{ xFileRefNum }` is one attachment file. Content is downloaded once, at `read.begin`, into a snapshot that later reads use.
- `{ captureId }` is the file of a retained capture.
- `{ relatedToFile, key1, ... }` is a record folder. It can also carry `relatedToSchemaName`, `foreignSysRowId` and `key2` to `key6`.

A record folder has no content of its own.
`list` returns the attachments of that record as `{ xFileRefNum }` files.
`stat` of a record folder reports a directory, and reads of it return `INVALID_REQUEST`.

For `{ xFileRefNum }`, `stat` and `list` recheck the reference on each call.
The revision is based on the row revision of the reference.
`byteLength` stays null until `read.begin` downloads the file.
Capture views serve verified retained bytes, and their revision is the SHA-256.
`read.begin` needs a snapshot ID that differs from the source capture ID.

The file name is the last part of the stored locator, with `%20` and similar escapes decoded.
A link is identified by its reference number.
Ferry never follows the locator itself.

## What each result means

| Result | Meaning |
|---|---|
| `NOT_FOUND` / `notFound` | No `XFileRef` with that number, for example a link whose reference row was deleted. `attachments.list` reports such links as `reference: "missing"` and `storage: "noReference"`. |
| `LINK_ONLY` / `linkOnly` | The document type stores a link (storage type 3 or 4). Ferry reports the locator and never fetches it. |
| `MISSING_AT_SOURCE` / `missingAtSource` | The reference exists but the storage no longer has the file. |
| `STORAGE_NOT_CONFIGURED` / `storageNotConfigured` | Blank document type and no company default attachment type. The native application cannot open these files either. |
| `ACCESS_DENIED` / `accessDenied` | The native service refused the call for this caller. The native message is in the `epicorMessage` field of the error. |
| `DOWNLOAD_FAILED` / `error` | Any other native failure, with the native message. |

The native service reports these storage outcomes only as message text.
Ferry classifies them from the message and always keeps the original.

The `storage` field of a listed attachment has a few more values.
A blank document type reports `companyDefault`.
A document type absent from the catalog reports `undefinedDocType`.
If the caller cannot read document types, storage reports `unknown`.

`files.check` answers with the native existence check first.
When that check says the file is missing, Ferry confirms by downloading it once.
The bytes are measured, then discarded.
`confirmedBy` says which call decided.
Per-item failures never fail the whole call.

Two SharePoint behaviors are known on Kinetic 2026.100:

- The native existence check answered "missing" for files whose names contain `&`, yet the download returned them. That is why `files.check` confirms every "missing" answer by downloading.
- A file whose name contains an apostrophe cannot be downloaded through the native service at all. The native SharePoint helper builds an invalid query (`InvalidClientQueryException`). Ferry reports it as `DOWNLOAD_FAILED` with that message, not as missing.

## Captures

- **One reference:** the receipt has the file name, content type, length and SHA-256. A missing, link-only or unconfigured file is refused before anything is stored, so the same `captureId` can be used again.
- **Several references:** one ZIP with an entry per captured file, plus `manifest.json` (`attachments-manifest/1`).
- Each entry is named `<xFileRefNum>-<file name>`. Characters other than letters, digits, dot, underscore, space and hyphen become `_`.
- The manifest lists the company, the capturing user and time, and every selected reference with its outcome.
- A reference that fails is recorded, and the rest continue. If none is captured, the capture fails with `CAPTURE_FAILED`.
- Entries are stored without recompression, because most attachments, such as PDF, images and Office files, are already compressed.

## Permissions

Every call runs as the signed-in caller.
The native retrieval methods take only the reference number.
So the native service does not check the business record that an attachment belongs to.
Access depends on the rights of the caller to `AttachmentSvc` and to the company.
On Kinetic 2026.100, an ordinary user with no security groups could check and download attachments.
Ferry gives no wider access than calling `AttachmentSvc` directly.
Captures are stored in the Sandbox UserData folder of the caller.
Another caller's attempt to read a capture fails with `INTEGRITY`.

If the caller cannot read `DocTypeSvc`, listings still work and report storage as `unknown`.
`docTypes.list` then fails with `ACCESS_DENIED`.

## Interruptions and cleanup

Each capture uses a UUID that the caller chooses.
Calling again with the same ID and the same selection returns the retained receipt without downloading anything again.
The same ID with a different selection returns `CONFLICT`.
An interrupted multi-file capture never reuses its ID.
`capture.status` reports `incomplete`, and reading it gives `CAPTURE_INCOMPLETE`.
Close it and start again with a new ID.
A closed capture returns `CAPTURE_CLOSED`.

Close captures and read snapshots when you finish.
`read.close` also closes an interrupted snapshot.
`capture.close` given a snapshot ID releases its copy too.

Only one call at a time can work on a capture or snapshot ID.
A second call made meanwhile gets `CONFLICT` with `retryable: true`.
Nothing ran, so send the same request again.

## Limits

Ferry sets no size, count or page limit.
The native service returns each file whole, in one reply, and its length is unknown until it arrives.
So the server holds one complete file in memory while it writes the capture.
Reading a capture into a snapshot also loads that capture whole.
The real ceilings are the memory and request time that the server allows.

On Kinetic 2026.100 none was reached.
The largest file captured was about 39 MB.
One call captured 29 files into a ZIP of about 59 MB, and a snapshot of that ZIP was created and read.
That is the largest size tested, not a supported maximum.

A record folder with only `relatedToFile` lists every attachment of that table.
Pass `pageSize` and follow the cursor for large tables.

## SDK

The SDK member is `ferry.attachments`.

| Method | Purpose |
|---|---|
| `docTypes()` | List document types |
| `list({ pageSize, ... })` | One page of attachment links |
| `listAll({ pageSize, ... })` | Every page, with a positive `pageSize`. It stops on an empty cursor and refuses a repeated cursor |
| `check(xFileRefNums)` | Check storage for each reference |
| `capture({ captureId, xFileRefNums })` | Capture one or more files |
| `captureStatus(captureId)`, `closeCapture(captureId)` | Read or release a capture |
| `location(xFileRefNum)`, `captureLocation(captureId)`, `recordLocation({ relatedToFile, ... })` | Build Ferry locations |

References must be unique positive safe Int32 values.
Through the host, `plugin.call` flattens provider arguments into the request row.
Arrays travel as collection tables, and `list` takes a `Location` table.

## Example

```javascript
import { createFerryFileSink } from '@simia-llc/ferry/node-files';

const must = result => {
  if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
  return result.value;
};
const page = must(await ferry.attachments.list({
  relatedToFile: 'JobHead', key1: 'ExampleJob', pageSize: 100
}));
const refs = page.items.filter(item => !item.linkOnly).map(item => item.xFileRefNum);

const captureId = crypto.randomUUID();
const capture = must(await ferry.attachments.capture({ captureId, xFileRefNums: refs }));
try {
  must(await ferry.download({
    requestId: crypto.randomUUID(),
    source: ferry.attachments.captureLocation(captureId),
    sink: createFerryFileSink(capture.fileName ?? 'attachments.zip'),
    requestedChunkBytes: 65536
  }));
} finally {
  const closed = await ferry.attachments.closeCapture(captureId);
  if (!closed.ok) console.warn('Retain the capture ID and close it again.', closed.error);
}
```

## Installation and targets

The provider is built unpublished for every target.
It references `ICE:BO:Attachment`, `ICE:BO:XFileRef`, `ICE:BO:DocType`, Newtonsoft.Json and System.IO.Compression.
It has no table references, no Silica dependency and direct database access set to 0.
The published Ferry host discovers and dispatches it while it stays unpublished.

## What was tested

- **Local:** composed checks on both current targets against the real native contract types, SDK tests and public type checks.
- **Kinetic 2026.100, installed unpublished, as the library owner:** imported with no errors and no compile errors or warnings.
- Every operation ran on real data there, and every capture and snapshot was closed.
- That run covered document types, record listing with a broken and a link-only attachment, and native paging with cursors.
- It covered `files.check` over a sample, and single and multi-file captures with every failure kind in the manifest.
- It covered live, capture and snapshot reads with ranges, refusal then reuse of a capture ID, and dispatch through the published host.
- Two independent downloads of the same files gave the same SHA-256.
- **Kinetic 2024.2:** compilation, discovery and a read-only smoke test only.
- **Not tested:** other callers inside the Function, the Kinetic 2025.2 target at runtime, and storage types other than SharePoint and links.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
