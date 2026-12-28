# Recover interrupted work

Keep the operation identity before you send a recoverable request.
Keep the immutable source and destination facts with that identity.

## Unknown outcomes

A lost response does not prove that a write failed.
The native service may have committed the change.

1. Retain the original request ID.
2. Read the operation status.
3. Reconcile the same operation.
4. Inspect the recorded effect and cleanup state.
5. Select the next action from those facts.

Do not create another write only because the first response is missing.
Do not repeat an import to test whether the first import succeeded.

## Recover an upload

1. Before the first `ferry.upload` call, store the request ID and the transfer facts.
   The facts are `fileName`, `byteLength`, `sha256` if you have it, `destination`, `onExists` and `requestedChunkBytes`.
2. If the upload fails with `uncertain: false`, nothing was published.
   For a connection or service failure, call `ferry.upload` again with the same ID, facts and bytes.
   Ferry reuses the bytes it already accepted.
   A changed fact returns `CONFLICT`.
   Errors such as `ACCESS_DENIED` or a name `CONFLICT` need a fix first.
3. If the upload fails with `PUBLICATION_UNCERTAIN`, do not upload again under a new ID.
   Calling `ferry.upload` again with the same ID only returns `PUBLICATION_UNCERTAIN` again.
   Call `ferry.transfers.reconcile({ requestId })` and read `value.status`.
4. For `complete`, the receipt is `value.receipt`.
   Close the transfer with `ferry.transfers.close({ requestId })`, then delete your stored record.
   Calling `ferry.upload` again with the same ID and facts also returns that receipt, even after close.
5. For `notCommitted`, nothing was published.
   To finish, call `ferry.upload` again with the same ID and facts.
   To abandon, call `ferry.transfers.cancel` and then `ferry.transfers.close`.
   Reconcile on a canceled transfer, closed or not, answers `notCommitted` with `cancellable: false`.
6. For `unknown`, keep the stored record.
   Reconcile again later.

`ferry.transfers.status({ requestId })` shows the stored `phase`, `acceptedBytes` and, after completion, `receipt`.
The [SDK guide](SDK.md#transfer-control) lists every phase.

A browser `File` object does not survive a page reload.
After a reload, ask the user to select the same file again.
Compare its name and size with the stored facts before you resume.
The [SDK guide](SDK.md#resume-versus-retry) lists the facts that must match.

## Cleanup

Close only resources that the operation owns.
A failed request can name an identity that belongs to another request.
Naming an identity does not grant ownership.

Keep recovery records while publication remains uncertain.
Successful publication and successful cleanup are separate results.
Report both.

Unknown files or child directories can prevent cleanup.
Do not delete them to make a test pass.
Inspect their ownership first.

## Errors

Preserve the typed error code and context.
Keep cleanup errors with the original failure.
Do not reduce the result to a message string.
The [error codes](ERROR-CODES.md) page gives the meaning and next step of each code.

Cancellation does not invalidate an authoritative receipt.
Check the returned state before you decide whether work committed.
