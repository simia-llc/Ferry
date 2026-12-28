# Optional evidence providers

Ferry can turn an explicitly selected source in Epicor Kinetic into a stable, downloadable artifact.
Optional source providers supply file-log records, local Windows events and posting trees.
They also supply named native business-object exports, mapped-entity database exports and report history.
A consumer application chooses an investigation, presents the results and decides what they mean.

These providers use the existing `ferry/2` typed boundary.
Install only the source families that the receiving site needs.
The SDK also supplies pure HAR and Event XML import, typed-cell materialization, comparison and explicit transformations.
It also supplies CSV projections and bundle manifests.
Those tools need content that you supply, and they perform no compulsory upload.

## The six providers

| Provider | Purpose |
|---|---|
| [Logs](LOGS.md) | Capture and query supported XML log records from an explicit file source. |
| [WindowsEvents](WINDOWS-EVENTS.md) | Read accessible local Windows event channels and capture event XML. |
| [PostingLogs](POSTING-LOGS.md) | Read posting-log headers, nodes, and selected subtrees. |
| [BOExport](BO-EXPORT.md) | Read and export named business-object profiles. |
| [DbExport](DB-EXPORT.md) | Read explicit mapped-entity projections for supported evidence profiles. |
| [SSRS report history](SSRS.md) | Capture the report history of the current user through native services. |

The addresses are `FerryLogs/FerryPlugin_Logs`, `FerryWindowsEvents/FerryPlugin_WindowsEvents` and `FerryPostingLogs/FerryPlugin_PostingLogs`.
They continue with `FerryBOExport/FerryPlugin_BOExport` and `FerryDbExport/FerryPlugin_DbExport`.

## They are optional

All six providers ship in the Evidence package.
Install it only when your site needs these sources.
The Evidence package requires Core and Silica.
Keep the provider libraries enabled and unpublished, because the published Ferry host dispatches them.
Read [solution packages](PACKAGES.md) for package contents and installation order.

A missing provider returns `PLUGIN_UNAVAILABLE`.
The SDK methods stay available either way.

## Resolve a source before capturing it

`ferry.evidence.catalog(signal)` returns the descriptors of the installed providers.
Catalog presence, a logical-root name, a successful listing and a successful byte read are separate observations.
The catalog does not establish where the active logger writes.
A catalog entry does not grant access either.

`probe({source, recursive, pageSize, sampleBytes, snapshotId, signal, onCandidate})` keeps the complete provider and location.
It checks the exact file or directory and follows listing continuation.
It can read a prefix through an owned reader.
Filenames do not admit or reject content.
Format hints are observations of a prefix, not proof that a parser supports the file.
`onCandidate` can consume the inventory one entry at a time.
Otherwise the caller receives a collected candidate array.
Directory traversal does not follow links and reports any scope it skipped or could not see.

`discover({candidates, resolveConfiguration, ...probeOptions})` combines explicit selections with candidates from a configuration resolver.
The caller supplies that resolver.
A resolver must use a supported route at the receiving site and attach its origin.
Ferry does not guess a universal configuration API or a physical log path.
Repeated candidates keep their origins.
Each sampled source candidate needs a distinct, kept, nonempty snapshot GUID.
A failed read does not give that GUID a new meaning.
A failed candidate does not stop independent probes.

Probe outcomes distinguish denied, unconfigured, unsupported, unavailable, missing, readable-empty, listed, sample-read and incomplete-listing.
They report each one where the selected route supplies that evidence.
An unrecognized backend failure keeps its actual code.
`complete` describes inventory coverage.
Inspect `sampleRead`, errors, cleanup and recursive `listingCoverage` separately.
A successful empty read does not recognize a format.
Opening a sample can still read a whole file when the backend needs that.
The result records the observed buffering.

```js
const candidates = [
  { source: { plugin: configuredProvider, location: configuredLocation },
    snapshotId: retainedSampleId, origin: { kind: 'consumer-configuration' } }
];
const result = await ferry.evidence.discover({ candidates, pageSize: requestedPageSize,
  sampleBytes: requestedSampleBytes, recursive: false, signal });
if (!result.ok) throw Object.assign(new Error(result.error.message), result.error);
// Review every outcome. The consumer decides whether to save a preferred source.
```

The caller supplies configuration, page and sample choices, persistence and cancellation.
If an output destination lies outside the namespace of the chosen provider, choose an explicit suitable route.
An access denial never triggers a different provider.

## Keep capture and reader ownership distinct

The facades are `ferry.evidence.logs`, `.windows`, `.posting`, `.bo` and `.db`.
`ferry.evidence.provider(address)` works for any provider, including report history.
Each facade offers `catalog(signal)`, `query(selection, signal)` and `detail(selection, signal)`.
It also offers `capture({captureId, selection, signal})`, `status(captureId, signal)` and `close(captureId, signal)`.
Logs also offers `nearby(selection, signal)` and `statistics(selection, signal)`.
Other providers refuse those operations unless they advertise them.
Capture errors keep the plugin and the capture ID.

1. Create a capture GUID and save it with the complete selection before you send the call.
2. Call `capture` with that ID.
3. Read the receipt. Each artifact row has `captureId`, `representation`, `fileName`, `byteLength` and `sha256`.
4. Read or download the artifacts with ordinary Ferry readers.
5. Call `close` with the same ID.

A completed `capture.open` repeated with the same selection returns the same artifacts.
A different selection under that ID conflicts.
An interrupted capture with no completion receipt is incomplete.
It is never rebuilt under that identity.
Inspect and close the original capture before you choose another attempt.
A lost reply can leave owned work behind.
Canceling on the client does not prove that a native service call stopped.
`capture.status` reports ready, closed or incomplete under the original ID.
It is not a progress API for a capture that is still being built.

The owner record is written before content.
The fixed ready record is written last.
Storage lives in the logical `UserData` namespace of the receiving deployment.
It is isolated by provider, by authenticated company and user, and by the exact tenant label of the session.
On-premises sessions may have an empty or null tenant label.
Authenticated company and user are still required, and a missing one is `ACCESS_DENIED`.
No fallback tenant identifier is invented.
Shared or copied storage and multiple server nodes need their own topology checks.
Known payloads are deleted on an explicit close.
Ownership, lock and closure receipts remain.
There is no automatic expiry.

Capture receipts contain flat `artifacts` rows with `captureId`, `representation`, `fileName`, `byteLength` and `sha256`.
They also hold coverage specific to the source.
The SDK adds an exact Ferry `source` with the artifact hash as its expected revision.
A completed artifact does not prove that every page, lazy node or source record was selected or readable.

Each ready capture also has a virtual directory at `{captureId}`.
`stat` describes that directory.
`list` applies `kind`, case-insensitive `nameContains`, a positive `pageSize` and a cursor bound to the capture and filter.
Its entries are fixed artifact records with no physical traversal links.
`representation` identifies one file and is not a listable directory.
These providers advertise read and list support with logical entries only.
Publishing, deleting, renaming and directory changes are explicitly unavailable.

## Shared read lifecycle

Use the returned source of an artifact with the ordinary owned-reader or download APIs.
`read.begin` creates an independent verified copy.
Closing its capture later does not delete that reader.
Repeating the original reader admission also replays its independently kept copy after the capture closes.
Keep its snapshot GUID and close it separately.
`read.acquire` is a native typed copy, not one Base64 call per buffer.
Current source-route checks apply to reads, and a source denial is passed on.
Owned cleanup remains available after such a denial.

Every read of a kept capture rechecks its native source parent, because access can be revoked.
A denial, or a parent that now belongs to someone else, is `ACCESS_DENIED`.
A parent that a separate native list confirms no longer exists is `SOURCE_UNAVAILABLE`.
If that check itself fails, the original error is kept.
So a capture over a purgeable native source becomes unreadable once the native service purges that source.
Examples are a task purge or a report-history purge.
Download what you need to keep before native retention removes it.
Closing the capture always works for its owner.
Logs do not need a rotated original to still exist.
Business-object and database parent checks, and Windows channel checks, keep their own source rules.

## Shared limits

- Native reader ranges use nonnegative 64-bit offsets and positive 32-bit lengths.
- The JavaScript SDK requires exact safe integers.
- These are representation limits, not a total source-size policy.
- Native bodies can still hold a whole service response or one XML record in memory. Each provider page describes its cost.
- Source-specific native calls cannot always be canceled.
- A completed artifact does not prove that every page, node or record was selected or readable.
- Independent captures are not one transaction snapshot.

## Export originals and useful derivatives

The SDK also works on content that you supply.
These helpers perform no upload and prove no native access.

`artifact({document, fileName})` creates fixed UTF-8 JSON bytes and a reusable byte source.
Exact native long and decimal values use text with their observed type.
A BigInt cannot silently stand in for a JSON string in identity hashing.
Unknown declared column types and nullability stay unknown.
`dataset(model)` turns an exported page into tables, rows and exact typed cells.
It does not invent numbers or UTC conversions.
It keeps absent cells apart from null cells, and it keeps empty tables.

`importHar(text, options)` keeps request and response bodies, repeated headers, original entries and recorded timings.
`importEventXml(xml, options)` uses a real DOM parser.
It keeps the original supplied XML, namespaces, repeated fields and the exact event-ID text.
It labels serialized event elements as derivatives.
DTD and entity declarations are refused.
Neither helper imports EVTX binary files.
Hashes supplied by the caller are labeled as assertions, not as independently verified original bytes.
The native XML scanner is described in [Logs](LOGS.md).

`compare(a, b)` distinguishes missing from null and uses explicit JSON values and array positions.
`transform(document, {recipe, transform})` produces a copy.
It keeps the original hash and records the derivative hash and recipe.
The consumer supplies any redaction decision.
`csv(rows, {columns, spreadsheetSafe})` is an explicit scalar projection.
Null and missing values become empty cells.
The default formula prefix changes only the derivative.

`prepareBundle({entries, outcomes, selection, generatedAt})` needs exact sources, names, lengths and hashes.
It returns the manifest, a fixed `manifestArtifact` byte source and the explicit ZIP entries.
Stage its `manifestArtifact` through an ordinary authorized Ferry provider.
`bundle({plugin, requestId, prepared, manifestSource, pageSize, signal})` creates a ZIP with the existing archive operations.
It checks every finished file entry, including the manifest, against its declared length and hash.
A check of the sources alone, before building, would leave a race.
`bundleVerified` refers to the ZIP bytes.
`evidenceComplete` reflects the outcomes that the caller declared for each source.
Independent captures are not one transaction snapshot.

A bundle mismatch keeps the created archive and request identity in the error context.
Inspect or explicitly close that artifact.
The helper does not publish it, erase the receipt or refresh sources under hidden new IDs.

## Packages and verification

Install the six optional providers from the Evidence package, enabled and unpublished.
See [installation](INSTALL.md), [solution packages](PACKAGES.md) and each provider page.
Each provider needs its own native compile, readback and signed-in runtime check on the receiving server.
It also needs an ordinary-user check there.

Local checks cover real .NET XML parsing and the composed native boundary with explicit source substitutes.
They also cover SDK discovery, content and bundle behavior, and the browser bundle with a real browser DOM parser.
Local business-object and database substitutes do not prove native service authorization or SQL materialization.
Native compile, readback and runtime as an administrator are tested on Kinetic 2025.2 and 2026.100.
Windows events and posting logs have their own source-specific limits, described on their pages.
Other identities and other receiving servers are not tested.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
