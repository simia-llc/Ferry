# Logs

Logs captures XML log records from a file that another Ferry provider exposes.
For example, it can capture an Epicor Kinetic server log that a file provider can read.
It keeps the original bytes downloadable and makes the parsed records searchable.
The selected file provider stays responsible for storage, paths and byte access.

The provider address is `FerryLogs/FerryPlugin_Logs`.
It is one of the [optional evidence providers](EVIDENCE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Returns the provider descriptor and the effect of each operation. |
| `sources.list` | read | Lists the supported record formats. It does not locate log files. |
| `capture.open` | ownedState | Copies a selected source file and its parsed records into an owned capture. |
| `capture.status` | read | Reports whether a capture is ready, closed or incomplete. |
| `capture.close` | ownedState | Deletes the owned capture content and releases the retained source reader. |
| `stat` | read | Returns the length and hash of a captured file. |
| `list` | read | Lists the files in a capture. |
| `read.begin` | ownedState | Copies a captured file into a separately owned, verified reader. |
| `read.status` | read | Reports the state of a reader. |
| `read` | read | Reads a byte range from a reader. |
| `read.acquire` | read | Gives a native caller typed access to a reader's verified copy. |
| `read.close` | ownedState | Closes a reader and deletes its owned copy. |
| `query` | read | Searches all parsed records in a capture and returns one page with match counts. |
| `details` | read | Returns one captured record with its values, attributes and XML. |
| `nearby` | read | Returns the records before and after one captured record, in source order. |
| `statistics` | read | Returns counts and duration aggregates for matching records, optionally grouped. |
| `observe` | read | Compares two captures of the same source and reports how the file changed. |
| `codec.acquire` | read | Gives native code in the same request the reusable XML record scanner. |

Logs never writes to, renames or deletes the source file.

## Identity

`capture.open` takes three selection values:

- `source`: the complete `plugin` and `location` that the file provider returned.
- `snapshotId`: a GUID you create and save for the upstream source reader.
- `format`: `xml-records`, `server-log-xml` or `windows-event-xml`.

Save a separate capture GUID as well.
Two files with the same display name remain different sources.
Logs applies no filename rule and no fixed list of source providers.

A ready capture holds two files.
The `original` representation holds the copied source bytes, checked against the source snapshot.
The `records-jsonl` representation holds the parsed records.
A record is identified by its capture, its ordinal in decimal text and its record hash.
Record XML is rebuilt from the parse, so its hash is not a hash of original bytes.

## Query, details, nearby and statistics

- **`query`** takes `selection.captureId` and a positive 32-bit `pageSize`. Optional `skip` is nonnegative decimal text.
- Optional `query` filters are `text`, exact `user`, `action` and `correlation`, Boolean `exceptionsOnly`, and `from` and `to` with explicit offsets.
- Duration filters `minDurationMs` and `maxDurationMs` are exact native decimal text. Unknown or invalid durations never match them.
- Inverted or malformed filters are refused, even for an empty capture.
- **`details`** takes the exact `captureId`, a positive 64-bit decimal-text `ordinal` and the `recordHash`. A hash that does not match the capture returns a conflict.
- The detail `record` and flat `values` keep namespaced paths, repeated values, attributes, text, CDATA, exceptions and XML.
- **`nearby`** takes a center `captureId`, `ordinal` and `recordHash`, plus `before`, `after`, `pageSize` and optional `skip`. Adjacency is not correlation.
- **`statistics`** takes the query filters plus optional `groupBy`: `user`, `action`, `correlation`, `rootName` or `hasException`.

Statistics return matched counts, exception counts and minimum, maximum, total and mean milliseconds.
Missing and unknown durations are counted separately.
Null and empty values stay distinct, and no implicit grouping or incident policy is applied.
Grouping keeps one entry per distinct selected value.

`observe` takes `captureId` as the baseline and `currentCaptureId`.
Both must identify the same provider and location.
Equal hashes mean unchanged.
A verified old-length prefix in a larger capture proves an append.
A smaller capture reports truncate-or-rewrite, and other changed content reports rewrite.

## Reusable native scanner

`codec.acquire` returns one `XmlCodec` row for native code in the same request.
The row has `ContractVersion` 1, `CodecVersion` `ferry.xml-records/1` and a `Scan` delegate.
`Scan` takes a `TextReader`, a per-record callback and a format, and returns a DataSet.
It needs no Silica or source access, and the reader stays borrowed.
Each callback receives `Record` and `Values` tables, and the final DataSet has a typed `Coverage` table.
Returning false records a partial coverage that the consumer stopped.
Consumer exceptions propagate unchanged.
The delegate stays inside one native request and is not a REST contract.

## Permissions

The first copy needs snapshot access through the selected file provider.
Later reads of a capture recheck that provider's access, and a denial propagates.
A source catalog or listing does not grant access to another file.
Logs adds no file access of its own and never substitutes another route.
Ferry calls services as the signed-in user.
Captures belong to the authenticated company and user, and the owner can always close one.

## Limits

- The scanner reads one complete record at a time. It never builds a model of the whole file.
- One complete record and its derived values still occupy memory.
- No file-count, byte, node or record cap is imposed.
- A malformed tail keeps the original file and the parsed prefix, with incomplete parse coverage.
- Unsupported content stays as an original file with a parse failure. It never becomes an empty successful log.
- DTD and entity declarations are refused.
- A single detail larger than a native 32-bit length fails. The original and JSONL files stay downloadable.
- A statistics total that overflows the native decimal type is marked unavailable. Counts, minimum and maximum remain.

Time filters need an explicit offset, and recorded time text keeps its original offset and spelling.
Records without a time never match a time filter.
For `server-log-xml`, a `dur` value on an `Op` or `Trace` element is in milliseconds.
Other XML keeps its recorded duration text with unresolved units.

A rotated or missing original does not invalidate captured bytes.
`observe` compares accepted captures only, and your application chooses when to capture again.
A failed source-reader release does not block `capture.close`.
The result then reports `sourceRelease` with `closed: false` and the snapshot ID.
Close that reader through its own provider.
The original, index and JSONL files close together.
Readers opened separately outlive the capture and must be closed separately.

## Installation

Build it with `--include-evidence`, as described in [Installation](INSTALL.md).
It references Newtonsoft.Json, System.Xml.XDocument, System.Xml.ReaderWriter, Silica contract 2 and Ferry.
Database access is none.
Local scanner checks do not prove ordinary-user rights or recovery from concurrent failures.

## Example

```javascript
const captureId = crypto.randomUUID(); // Save both IDs before the call.
const snapshotId = crypto.randomUUID();
const captured = await ferry.evidence.logs.capture({ captureId, selection: {
  source: { plugin: logFile.plugin, location: logFile.location },
  snapshotId, format: 'server-log-xml'
} });
if (!captured.ok) throw Object.assign(new Error(captured.error.message), captured.error);

const page = await ferry.evidence.logs.query({ captureId, pageSize: 50, exceptionsOnly: true });
if (!page.ok) throw Object.assign(new Error(page.error.message), page.error);
await ferry.evidence.logs.close(captureId);
```

Here `logFile` is a complete location returned by a file provider such as [FileTransfer](FILETRANSFER.md).

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
