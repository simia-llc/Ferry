# PostingLogs

PostingLogs reads posting logs recorded by Epicor Kinetic.
It reads posting headers, node trees and node search results through the native posting log viewer service.
Use it to inspect how a posting process ran.
Your application presents the tree and chooses which nodes to inspect.

The provider address is `FerryPostingLogs/FerryPlugin_PostingLogs`.
It is one of the [optional evidence providers](EVIDENCE.md).

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `describe` | read | Returns the provider descriptor and the effect of each operation. |
| `sources.list` | read | Lists the posting-log source. |
| `query` | read | Returns a page of posting headers, or the result of a node search. |
| `details` | read | Returns the node tree for one posting and node. |
| `capture.open` | ownedState | Captures a selected subtree into an owned, immutable capture. |
| `capture.status` | read | Reports whether a capture is ready, closed or incomplete. |
| `capture.close` | ownedState | Deletes the owned capture content and keeps its closure receipt. |
| `stat` | read | Returns the length and hash of a captured file. |
| `list` | read | Lists the files in a capture. |
| `read.begin` | ownedState | Copies a captured file into a separately owned, verified reader. |
| `read.status` | read | Reports the state of a reader. |
| `read` | read | Reads a byte range from a reader. |
| `read.acquire` | read | Gives a native caller typed access to a reader's verified copy. |
| `read.close` | ownedState | Closes a reader and deletes its owned copy. |

The provider does not change or delete posting logs.

## Identity

A posting is identified by its GUID.
A node is identified by canonical nonnegative 64-bit decimal text.
Never pass a node ID through a JavaScript number.
Root node `0` is an explicit selection, and parent `-1` is a sentinel value.

- `query` with `profile: 'headers'` takes positive `page` and `pageSize` values.
- `query` with `profile: 'find'` takes `postingId`, `nodeId` and `text`.
- `details` takes `postingId` and `nodeId`.
- `capture.open` takes `postingId`, `nodeId` and an optional `traverse` flag.

A search returns `foundNodeId` and `nextNodeId` as separate values.
They are native continuations, not a global search index.
Preserve exact node identities while you walk the tree.
A capture location is `{ captureId, representation }`.

## Permissions

The native posting service enforces its own access and posting context.
Later reads of a capture recheck that service route.
The owner can always close a capture.
Ferry calls services as the signed-in user and grants no rights.
Test access with the intended user, because other users have not been tested.

## Limits

- The native posting service requires posting logging to be enabled.
- An empty header result differs from a configuration failure.
- An empty response for a selected node means the posting log is gone. It returns `SOURCE_UNAVAILABLE`.
- One native response can hold a whole returned subtree in memory.
- No node-count or payload cap is imposed.

A complete response can still leave descendants unread.
A node whose children arrived in a response counts as read.
Select the subtree explicitly before you capture it.
With `traverse: true`, the capture also requests every other node that has or may have children.
It keeps the observed responses in `posting-responses-jsonl`.

The capture checks parent chains across responses.
It reports duplicate identities, cycles and changed node facts.
A node that claims children but returns none stays unresolved.
Coverage reports response counts, node counts and unresolved nodes for the selected subtree.
Separate live reads are not one snapshot.

Native lazy-tree traversal and node search have been checked only against service substitutes.
Test them against a populated posting log before you rely on them.

## Example

```javascript
const captureId = crypto.randomUUID(); // Save this before the call.
const captured = await ferry.evidence.posting.capture({ captureId, selection: {
  postingId: '00000000-0000-0000-0000-000000000000', nodeId: '0', traverse: true
} });
if (!captured.ok) throw Object.assign(new Error(captured.error.message), captured.error);
// Read captured.value.artifacts, then close the capture.
await ferry.evidence.posting.close(captureId);
```

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
