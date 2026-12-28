# WindowsEvents

WindowsEvents reads recorded events from local Windows event channels on the server that runs Epicor Kinetic.
It captures native event XML and records separately whether a readable message could be formatted.
Use it to collect server-side events next to other evidence.
It reads as the server's process identity, so only Epicor security managers may use it.
Other callers get `ACCESS_DENIED` for every operation except `describe`.
To read Event Viewer XML that you already have, use the SDK `importEventXml` helper instead.

The provider address is `FerryWindowsEvents/FerryPlugin_WindowsEvents`.
It is one of the [optional evidence providers](EVIDENCE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Returns the provider descriptor and the effect of each operation. |
| `sources.list` | read | Lists local channel names and the host that reads them. |
| `query` | read | Returns one page of matching events, with a continuation when more exist. |
| `details` | read | Returns one captured event by its exact locator. |
| `capture.open` | ownedState | Captures the selected events into an owned, immutable capture. |
| `capture.status` | read | Reports whether a capture is ready, closed or incomplete. |
| `capture.close` | ownedState | Deletes the owned capture content. It never clears the source channel. |
| `stat` | read | Returns the length and hash of a captured file. |
| `list` | read | Lists the files in a capture. |
| `read.begin` | ownedState | Copies a captured file into a separately owned, verified reader. |
| `read.status` | read | Reports the state of a reader. |
| `read` | read | Reads a byte range from a reader. |
| `read.acquire` | read | Gives a native caller typed access to a reader's verified copy. |
| `read.close` | ownedState | Closes a reader and deletes its owned copy. |

The provider does not clear channels, change channel configuration or retention, or open remote sessions.

## Identity

Every query and capture needs an exact `channel` name from the catalog.
Optional filters are:

- `from` and `to`: times with an explicit offset.
- `eventId`: a nonnegative 32-bit event ID.
- `level`: a byte-sized event level.
- `reverse`: `true` to read newest first.
- `provider`: an exact event provider name.
- `text`: case-insensitive text in the event XML or its available message.

`query` needs a positive `pageSize`.
When more events match, it returns `nextBookmark` and `binding`.
Keep the bookmark with its direction and selection to continue.
A continuation resumes after the last event of the previous page.

A capture with `allEvents: true` streams the whole selection.
Otherwise, a capture needs `pageSize` and records the remaining continuation.
A capture holds `native-event-xml` and `events-jsonl` files.

Each captured event keeps its host, channel, record ID text, ordinal, event ID, provider, time text, XML and XML hash.
`details` takes `captureId`, `recordHash`, and an `ordinal` or native `recordId`.
It refuses a locator that matches more than one event.
Record numbers can be reused after a channel changes, so the capture and XML hash identify the evidence.

## Permissions

Two separate boundaries apply.
The caller needs rights to run the provider Function.
The server process identity needs Windows rights to read the channel.
Kinetic user roles do not grant channel rights.
A channel listed in the catalog may still refuse reads.

Later reads of a capture recheck channel access.
The owner can always close a capture.
Ferry calls services as the signed-in user and grants no rights.
Test actual channel access with the intended user and server.

## Limits

- A host without Windows event support returns `UNSUPPORTED_PLATFORM`.
- Bookmark seeks work on Admin and Operational channels. Other channel types report their native failure.
- A bookmark failure does not mean the channel is empty.
- Clearing or rotating a channel can invalidate a bookmark.
- Separate queries are not one consistent snapshot.
- A message that cannot be formatted keeps its XML and reports a message status.
- Recorded event XML and formatted messages are distinct representations.
- This is not an EVTX file capture. Each event is the native XML for that one event.
- No day-range or row-count cap is imposed.

A source error can leave an incomplete owned capture.
Inspect it and close it under its original ID.
Canceling on the client does not prove that the native read stopped.

## Example

```javascript
const captureId = crypto.randomUUID(); // Save this before the call.
const captured = await ferry.evidence.windows.capture({ captureId, selection: {
  channel: 'Application',
  from: '2026-01-01T00:00:00Z', to: '2026-01-02T00:00:00Z',
  reverse: false, allEvents: true
} });
if (!captured.ok) throw Object.assign(new Error(captured.error.message), captured.error);
// Read captured.value.artifacts, then close the capture.
await ferry.evidence.windows.close(captureId);
```

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
