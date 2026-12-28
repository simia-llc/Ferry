# Efx

Efx is the Functions provider at `FerryEfx/FerryPlugin_Efx`.
It gives applications native definition, authoring and lifecycle operations for Function libraries in Epicor Kinetic.
It also offers readable file views of libraries, Functions and captures.
The JavaScript entry point is `ferry.efx`.
A separate import, `@simia-llc/ferry/efx`, exports `createEfx` for an existing Ferry SDK.
The content type is `epicor.function-library`.

Efx is experimental.
Administrator compilation, grouped creation and save, same-ID receipt recovery, validation and completion have been tested.
Wrapper import, managed backup and replacement, and distribution install have also been tested.
The supported write subset is tested on Kinetic 2025.2 as well.
Restricted-user access, every workflow representation, process-crash recovery and consumer acceptance are not tested.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the installed profile, its operations and the write rule for each field |
| `defaults.get` | read | Returns the native defaults for a new library |
| `libraries.list`, `libraries.search` | read | Lists libraries by kind, status or ID prefix |
| `library.info` | read | Reads library metadata and a definition hash for comparing installations |
| `functions.list`, `functions.search`, `function.info` | read | Lists Functions and reads Function metadata |
| `definition.get`, `definitions.get` | read | Reads complete library definitions with a source digest |
| `workflow.get` | read | Reads one widget Function workflow through a deprecated native method |
| `dependencies.cycle`, `dependencies.order` | read | Detects circular library references and computes an installation order |
| `identifier.library`, `identifier.function`, `identifier.parameter` | read | Checks whether a proposed ID is valid |
| `selection.preview` | read | Pages through a library selection and returns its digest |
| `changes.preview` | read | Prepares a proposed definition without saving or compiling it |
| `changes.apply` | nativeMutation | Saves typed edits and returns the compiler diagnostics |
| `library.create` | nativeMutation | Creates a library from native defaults, with optional first rows |
| `owner.change` | nativeMutation | Changes the owner of a library |
| `lifecycle.promote`, `lifecycle.demote` | nativeMutation | Promotes a library to production or demotes it |
| `lifecycle.uninstall` | nativeMutation | Uninstalls an installed library |
| `validation.code`, `validation.workflow`, `validation.expression` | read | Checks unsaved code, workflow or expressions and stores nothing |
| `completion.code`, `completion.expression` | read | Returns completion items for unsaved text |
| `expression.preprocess` | read | Prepares an expression for the native expression editor |
| `authoring.widgets`, `authoring.eol`, `authoring.references`, `authoring.dbEntities`, `authoring.entities`, `authoring.identifier`, `authoring.types` | read | Returns editor lookups: widgets, line endings, references, entities, identifiers and types |
| `authoring.serviceKinds`, `authoring.services`, `authoring.serviceApi`, `authoring.tableset`, `authoring.tablesetInCompany` | read | Returns service and tableset metadata for editors |
| `capture.open` | ownedState | Retains one representation of a library for later reads |
| `export.capture` | ownedState | Retains one native package export in EFXJ or EFXB format |
| `export.selection` | ownedState | Exports each library in a selection to its own capture |
| `capture.close` | ownedState | Releases a capture and keeps its identity |
| `input.begin`, `input.write`, `input.seal`, `input.close` | ownedState | Stages package bytes in verified chunks |
| `input.status` | read | Reports the state of a staged input |
| `import.inspect` | read | Parses a staged package without importing or running it |
| `import.preview` | ownedState | Stores an import plan bound to the input, options and target |
| `import.apply` | nativeMutation | Imports a package with explicit native options |
| `import.managed` | nativeMutation | Backs up an existing target, then imports a previewed plan |
| `install.apply` | nativeMutation | Installs a distribution package |
| `copy.preview` | read | Plans a library copy and writes nothing |
| `copy.apply` | nativeMutation | Applies a copy plan after it checks the source and target again |
| `content.search`, `content.relationships` | ownedState | Starts a paged text search or relationship report owned by the caller |
| `content.advance` | ownedState | Scans the next part of a report |
| `content.status`, `content.page` | read | Reads report progress and result pages |
| `content.close` | ownedState | Closes a report |
| `operation.status` | read | Reads a write receipt |
| `operation.reconcile` | ownedState | Compares a receipt with current state and updates the receipt |
| `operation.close` | ownedState | Closes a settled receipt |
| `list`, `stat` | read | Lists and describes file views of libraries, Functions and captures |
| `read.begin` | ownedState | Freezes one representation as a snapshot |
| `read`, `read.acquire`, `read.status` | read | Reads snapshot ranges and snapshot state |
| `read.close` | ownedState | Releases a snapshot |

Lock, release and regenerate operations are not offered.
The host refuses them with `INVALID_REQUEST`.
Read the installed descriptor before you offer an action to a user.

## Read and edit a definition

Ask Ferry for its installed providers before you use Efx.
The facade performs initial discovery once.
Calls use the authenticated Function session and the native designer and authoring services.
Efx has no elevated account and no role system of its own.

```javascript
const current = requireSuccess(await ferry.efx.definition(libraryId));
const functionRow = current.efxFunction.find(row => row.functionID === functionId);
const changed = await ferry.efx.apply({
  libraryId, operationId, expectedDigest: current.sourceDigest,
  edits: [{ changeId: 'code', table: 'EfxFunction', changeKind: 'update',
    sysRowId: functionRow.sysRowID, sysRevId: functionRow.sysRevID,
    fields: { 'Body.Code': sourceText } }]
});
```

`requireSuccess` must keep the entire error, including `context.errorData`.
It must not throw only the message.
Keep `operationId` through an interruption.
Ask `status` or `reconcile` about that same operation.
Never replace it with a fresh ID to retry a possible write.

`ferry.efx.apply` and `writeView` save through `changes.apply`.
That operation calls the supported native `ApplyChangesWithDiagnostics` method directly.
The operation receipt keeps the returned compiler diagnostics in its `nativeResult`.
Inspect those diagnostics even when the save succeeds.
Successful persistence and a warning-free compile are separate facts.
`changes.preview` prepares the proposed definition without saving or compiling it.

The digest binds the complete definition that the caller read.
Each individual update also needs the original row ID and the exact revision string.
The `Revision` of a library alone is not enough.
Native Int64 revisions stay decimal strings.
Ferry refuses numbers above the exact integer range of JavaScript.
A `bigint` field value is encoded as a decimal string in a typed integer record.

Edits are explicit add, update and delete changes.
Omitted fields stay unchanged, and null clears a nullable field.
Deletion needs `changeKind: 'delete'`.
References belong to the library.
Several Function, signature, reference and mapping changes can share one native save.
`Body.Code` and `Body.Usings` replace only the selected code-body field.
The other field and unrelated rows are preserved.

`Body.Workflow` uses the selected native profile.
Modern profiles accept native designer JSON and remove CLR collection wrappers.
They keep model types and compare stored XML through the native graph after normalization.
The Kinetic 2024.2 profile accepts native XML and preserves its text after XML structure validation.
Workflow JSON conversion is not available there.
No profile infers a native graph from an arbitrary JSON envelope.

`library.create` supplies native library defaults and a new lineage ID.
New Function, signature, mapping and reference rows use typed changes and their complete native keys.
No client needs to supply `RowMod`.
Efx sets A, U or D inside the native adapter.
The field catalog in the installed descriptor records every reviewed native field and its write rule.
On Kinetic 2026.100, `Optional` and `DefaultValue` are read-only because native readback ignored requested changes.
Native-generated identity and bookkeeping fields cannot be patched.

### Enable, disable, describe and delete

`Disabled`, `Description` and `Notes` on `EfxLibrary` and `EfxFunction` are tested on Kinetic 2026.100 for the library owner.
A `delete` change on an `EfxFunction` row removes that Function and its signature rows.
A `delete` change on the `EfxLibrary` row removes the library with its Functions, signatures and mappings.
A `null` Notes value and an empty string stay different.
These edits were tested on unpublished, unfrozen libraries only.
Published, frozen, protected or installed libraries are not tested.
Other users, widget Functions and other releases are not tested either.

```javascript
const current = requireSuccess(await ferry.efx.definition(libraryId));
const fn = current.efxFunction.find(row => row.functionID === functionId);
const saved = await ferry.efx.apply({
  libraryId, operationId, expectedDigest: current.sourceDigest,
  edits: [{ changeId: 'disable', table: 'EfxFunction', changeKind: 'update',
    sysRowId: fn.sysRowID, sysRevId: fn.sysRevID,
    fields: { Disabled: true, Notes: 'Retired by the owner' } }]
});
```

Native library defaults set `AllowCustomCodeFunctions` to `false`.
When `library.create` also adds a code Function, pass `library: { AllowCustomCodeFunctions: true }`.
Otherwise the native save is refused.
Because the native method ran, Ferry reports `OPERATION_UNCERTAIN`.
Reconcile that operation ID before you send a different request with a new ID.

### Which version is installed

To record what you tested against, read `library.info` for the library.
Its `identity` gives the GlobalID, the native Revision and `definitionSha256`.
That hash covers the library definition: code, parameters, references and settings.
It leaves out row-version and audit fields.
It also leaves out anything that differs by environment.
That means owner, owning company, company mappings, publication state and the Epicor version.
So the same library gives the same hash in different environments.
Compare that value between environments or over time.
It changes when the code, parameters, references or Function settings change.
On Kinetic 2026.100, the native Revision stayed the same after a library was imported again.
Do not rely on it.
The extra hash costs one more library read per call.
If the hash cannot be read, `identity` is empty and `identityError` says why.
The rest of `library.info` still returns.
The release of the Ferry host itself (the Core component) is the `release` field of `settings.effective` and `plugins.list`.
None of these reads exports anything.

## Work with unsaved code

```javascript
const validation = await ferry.efx.validateCode({
  libraryId, functionId, expectedDigest: current.sourceDigest,
  draftRevision: editorRevision, source: sourceText, edits: pendingEdits
});
```

Validation and completion send inline scalar draft records in one authoring call after initial discovery.
They create no durable draft, capture or mutation receipt.
The caller chooses its `draftRevision` and ignores responses for older revisions.
A successful validator call can return `valid: false`, so inspect its diagnostic rows.
Native diagnostic origin, file, severity and coordinates are kept.
Positions in an unsaved snippet and positions in a generated compiler file describe different sources.
Completion offsets and line-ending behavior depend on the target release.
Efx does not guess a text conversion or silently rewrite the source of the caller.

Named authoring operations cover code, workflow and expression validation, and completion.
They also cover widgets, line endings, references, entities, identifiers, matched types and service and tableset metadata.
They provide no general way to invoke a business object.
General Function execution remains the existing Call contract and is never a side effect of a save.

## Files, captures and native packages

Use `ferry.efx.location(libraryId, representation, functionId, captureId)` to keep the complete provider identity.
Native IDs keep their spelling and case.
Virtual-path helpers encode segments reversibly and reject alternative spellings.
No native ID is split on an unescaped slash.

Library views include `metadata.json`, `definition.json`, `mappings.json` and the four `references/*.json` collections.
Function views include `metadata.json` and `signature.json`.
Code Functions add `source.cs` and `usings.cs`.
Widget Functions add `workflow.native.xml`.
A Function with a thumbnail adds `thumbnail.bin`.
JSON files are content representations, not JSON control requests.
The thumbnail media type stays unknown unless it is established.

Stat reports an unknown byte length before capture.
`read.begin` freezes the selected representation.
Range reads and native stream acquisition use those kept bytes.
The regular Ferry download path verifies range and whole-content hashes.
Access to the native library is checked again when kept content is served.
Capture ownership alone is not enough after native access has been denied or revoked.

`export.capture` takes a caller capture ID and explicit native options.
`Format: 1` produces EFXJ, and `Format: 0` produces EFXB.
`Mode: 0` is backup, and `Mode: 1` is distribution.
Package, package version, publisher and hidden-install options are separate fixed facts.
Native distribution export needs binary format (`Mode: 1`, `Format: 0`).
Backup export works in both native formats.
Native `ExportLibrary` first allocates a complete byte array.
Later Ferry reads are bounded, but a small transfer buffer does not remove that first cost.

The native package of an export capture and a separately read definition are labeled as separate reads.
Equal before and after observations do not prove one snapshot of package and definition.
A coherent bundle must derive its review files from one faithful package, or refuse the requested guarantee.
There is no transaction or snapshot across several libraries.
Package views need the exact capture and format.
Closing a capture releases only owned content and keeps its identity as a tombstone.
The same ID cannot produce different content later.

The versioned wrapper manifest declares payload paths, roles, lengths, hashes, native formats and modes.
It also declares item outcomes and dependency edges.
The SDK package helpers validate the complete inventory before Ferry ZIP operations build or deliver a wrapper.
Every entry other than the manifest must be declared.
Hashes establish integrity, not trusted authorship.
The hash of the whole wrapper belongs in an external receipt.

The Ferry ZIP writer emits parent directory entries.
Wrapper validation admits only empty directory entries that are exact ancestors of declared payload paths.
Other directories count as undeclared entries.
The selected native payload must agree with its manifest format, mode and source library before native import or install.

Native XML file bytes keep the native body text and honor its XML encoding declaration.
That includes the matching byte-order mark.
Code, usings and JSON views use UTF-8.
A native body that declares UTF-16 is never packaged as UTF-8 bytes under that unchanged declaration.

## Import, lifecycle and recovery

`stageInput` writes bounded, verified chunks to an owned input.
Sealing verifies the whole input.
Uploading, inspecting or closing this input never installs a library.
`import.inspect` parses text packages without native validation or import.
EFXB inspection uses the publisher BSON reader after its native header.
Unknown formats stay explicitly opaque.
`import.preview` reports the bound input, options and target observations.
A preview is not native compare-and-swap protection.

`import.apply` and `install.apply` are distinct named effects with fixed operation IDs.
Import needs `NewLibraryId` to match the explicit target.
Native Force replacement remains unconditional replacement.
Native install may publish or freeze a library and change its owner and mappings.
A backup cannot become installable just by changing its extension.
Raw callers choose their own backup workflow around these calls.
Managed preview and replacement bind the sealed input, effective options and target observation.
Replacing an existing target captures a native backup before import.
The native Force operation itself is still unconditional.
`import.managed` checks the target against its preview again just before the backup and import.
It refuses with `CONFLICT` if the target changed.

Native mutation intent is stored before the call.
Receipt phases are invoking, applied, verified, uncertain, notApplied or reconciled.
Prepared intent is kept separately.
Sometimes the native service accepts a save, but readback shows every requested field still at its old value.
A frozen, promoted library does this.
The write then answers phase notApplied, with verification `unchanged` and a `notAppliedReason`.
Demote a frozen library before you change it.

Duplicate IDs bind the exact request, and different facts conflict.
A missing or corrupt checkpoint prevents automatic replay.
Reconciliation observes current native state and can report that it matches the requested change.
It does not claim causation or exactly-once execution.
A later edit can supersede readback.
Native apply success, verification and cleanup remain separate facts.

When `operation.reconcile` reads back a `changes.apply` target that matches the request, the receipt becomes `reconciled`.
Its verification reads `requested-state-observed; cause-unproven`, and you can then close it.
Reconciliation cannot tell whether that write or a later one produced the state.
`import.preview` stores its plan, and `operation.reconcile` updates the receipt.
Both are labeled `ownedState`: they change records that Ferry owns, never the library.

Import, install, uninstall and regeneration return native error rows (`BOUpdError`) instead of always throwing.
An `Error` row means the native work may be partly done.
Ferry then reports `OPERATION_UNCERTAIN` with the native error text.
The receipt keeps the rows as `nativeErrors`.
Reconcile before you try again.
`library.create` returns its native save `diagnostics`, as `changes.apply` does.

Owner changes, promotion, demotion and uninstall use native services explicitly.
Their names refer to state within the selected environment.
They do not move a library to another environment.
Tenant-wide regeneration is not exercised.

The descriptor decides what a caller can reach through the Ferry host.
`lifecycle.lock`, `lifecycle.release`, `lifecycle.regenerate` and `lifecycle.regenerateAll` are not advertised on any release.
The host refuses them with `INVALID_REQUEST` "Plugin operation is unavailable."
`owner.change` is advertised on every release and is tested on Kinetic 2025.2.
The native `ChangeOwner` service also recomputes the Frozen flag of the library.
Frozen becomes true when someone other than the caller owns the library, and false when it is handed back.
So `owner.change` verifies Owner and every other field, but not Frozen.
On Kinetic 2025.2, the other four operations are left out of the descriptor.
Only a direct provider call that bypasses the host sees the provider refusal `UNQUALIFIED_OPERATION`.
Lock, release and regenerate receipts with no verifiable expected effect report applied.
Their verification reads `native-state-observed; effect-verification-pending`.
They are not marked verified just because unrelated definition fields match.

Use `operation.close` only after settlement.
Unresolved evidence is preserved.
Closing a resource never rolls back a native change or deletes a source library.
There is no invented retention period, tenant queue, retry ceiling or content quota.
The native package byte array and the stream and collection integer types remain real constraints.
The [recovery guide](RECOVERY.md) describes the general transport behavior.

## Build and release support

The Efx package references Newtonsoft.Json, EfxLibraryDesigner, BpMethod and EcfTools.
It does not use direct SQL or direct database writes.
[Installation](INSTALL.md) describes the build for each release.
The supported write subset is tested on Kinetic 2025.2.
Owner change is tested there, while lock, release and regeneration stay gated.
Callers see that gate as the host refusal `INVALID_REQUEST` "Plugin operation is unavailable."
On Kinetic 2024.2, Bpm advertises `copy.apply` as its only native write.
The host refuses the other Bpm native writes there with the same `INVALID_REQUEST`.
Consumers need the matching host and SDK for operation effects and structured errors.
The ordered `ferry/2` signature is unchanged.

`writeView` takes the base definition that the caller read and makes an explicit grouped patch.
It covers source and usings, Function and library metadata, and workflow JSON or native XML for the profile.
It also covers replacing or clearing a thumbnail.
Keyed collection edits and native package install remain explicit operations.
File views derived from an export come from the kept faithful package.
They name `ExportLibrary` as their source.
Current review files use the `efx-review/2` JSON envelope described below.
Older installed builds emitted `efx-native-package-definition/1` for a definition derived from an export.
Workflow JSON read from the live library is a separate native read.
It is not available as a view derived from a package whose faithful content is XML.

For service metadata, pass `serviceId: { product: { value: "ICE" }, kind: { value: "BO" }, name: "UserFile" }`.
Recursive type inputs may use `typeRefRows` from the Efx module.
It produces joined scalar TypeRefs and TypeArguments and a root ID.
Efx uses the publisher value constructors and the TypeRefData adapter.
It does not try to change fixed CLR value objects.

Selection preview supports an explicit positive `pageSize` and opaque cursors over a complete native metadata list.
Each page allocates the complete native list, because native list methods have no paging argument.
`selectAll` walks every page and keeps all identities.
It refuses a changed digest, a repeated identity or a cursor that does not advance.
Explicit `libraryIds` fail with item outcomes when an ID is missing, denied or excluded.
Export never silently uses only the current page.
The native business-object route is explicit and never falls back to a BAQ after denial.

Native revision tokens are signed Int64 decimal strings, including negative values if the native service returns them.
They are not byte counts.

## Generate references and call templates

Acquire an explicit selection once, then reuse that content for each derived output:

```javascript
const content = await ferry.efx.content({
  selection: [{ libraryId, functionIds: [functionId] }],
  context: { caller, environment, company }, signal
});
const calls = await ferry.efx.callTemplates({ content });
const reference = await ferry.efx.referenceMarkdown({ content });
const found = await ferry.efx.search({ content, query, caseSensitive: true, signal });
```

These helpers return results directly, with `complete` and `outcomes` or coverage.
They do not use the native `{ok,value}` envelope.
Invalid local arguments throw before acquisition.
Native read failures become outcomes for each library, including denied and canceled reads.
The context labels of the caller scope the result.
The existing authenticated Ferry connection supplies the actual authority.
Selecting one Function still reads its complete library definition once.
Omit `functionIds` to select all Functions in that definition.
An empty array selects only library-level information.
Select each library exactly once.
No tenant enumeration, persistent index or automatic refresh occurs.

A selection can instead supply `{libraryId, functionIds, definition, provenance}` or `{libraryId, functionIds, captureId, provenance}`.
Supplied definitions establish possession, not current native permission.
For a kept capture, pass an explicit positive `chunkBytes`.
The helper downloads and verifies its `definition.json` through ordinary Ferry snapshots.
It keeps the transfer and cleanup receipt and needs the lossless review format.
An unknown capture time stays unknown.
Reading a kept capture now does not make it current native state.
`provenance.observedAt` and `provenance.complete` are facts the caller supplies.
They are kept apart from the read time of the helper.
Keep this content within the recorded caller, environment and company context.
Do not reuse it as a fresh authorization check.

Call templates preserve input and output order, exact names and native types.
Each template offers two forms, native first:

1. **Native call:** the typed accessor `this.EfxLib.<Library>.<Function>(...)`. It needs a library reference to the target in the calling library.
2. **CallLib call:** `EfxLib.CallLib.Call(..., "Throw")`. It needs a reference to CallLib and works for any ID.

From inside the same library, `this.ThisLib.<Function>(...)` needs no reference.
On Kinetic 2026.100, a Function with no outputs returns nothing (`void`).
One output returns that value.
Several outputs return a tuple in output order whose elements carry the output names.
The template unpacks each case accordingly.
A library or Function ID that is not a C# identifier has no accessor.
That form is then marked unavailable with the reason.

Both forms use a `RequiredInput<T>` placeholder that throws until the caller replaces it.
Generation never runs the Function.
Standard CLR scalars, nullable value types, arrays and qualified complex names are supported.
Unknown syntax or extended `DataTypeInfo` stays in structured issues and suppresses both calls.
Missing or duplicate ordering or an unknown direction also suppresses them.
Add the required type references in the consuming Function.
Readable metadata does not prove that a Function can be called.

Each template has `forms`, a list of `{form: 'native' | 'callLib', label, available, reason, text, bytes, sha256, …}`.
A consumer can offer each form as its own copy choice.
The `text` of the template (format version 2) holds both forms, native first, each in its own C# block.
The native return shapes are tested on Kinetic 2026.100 only.
Kinetic 2025.2 is not tested.

The Markdown reference includes library metadata and state, selected Functions, ordered signatures and exact native type information.
It also includes declared references, coverage and provenance.
Text is escaped for Markdown.
Both outputs include UTF-8 bytes, media type, output SHA-256, generation time and format version.
These output facts differ from the source digest, source observation time and capture identity.
The output exposes a byte source for an ordinary Ferry upload.
No extra server operation or destination policy is introduced.

## Search and relationship coverage

`search` needs a nonempty literal `query` and an explicit Boolean `caseSensitive`.
Optional `fields` selects `names`, `descriptions`, `signatures`, `source`, `usings` and `workflow`.
All of them are searched by default, because these are the text categories the provider supports.
Matches keep exact native identity.
They report representation, field, excerpt and provenance.
They also report a zero-based UTF-16 offset and length, and a one-based line and column in UTF-16 code units.
Case-insensitive matching uses ECMAScript Unicode simple case folding, without changing identities.
Matches do not overlap.
Workflow matching searches decoded XML text, including markup, not rendered or entity-expanded values.
XML byte inputs honor their declaration and a supported decoder encoding.
Unknown or mismatched encodings produce an explicit outcome.

Search emits optional `onResult` records and `onProgress` events.
It observes cancellation before reads and between content representations.
A synchronous result callback can abort within one representation.
Results are held in memory with the complete definitions, and there is no hidden result cap.
For a very large single representation, external cancellation takes effect between representations.
Callback exceptions reject the helper.
Callbacks must not throw if the caller needs the final result.
Partial, denied, unsupported, failed and canceled outcomes stay in coverage.
No match means no match within the content that was searched successfully.

`relationships` uses the same content.
Native references yield `declared-library-dependency` records.
The small `csharp-lexical-efxlib/1` recognizer yields inferred direct `EfxLib.Library.Function(...)` calls.
It also yields literal targets passed to `EfxLib.CallLib.Call/Packed/Rest/RestNamed`.
Dynamic targets and Call delegate acquisition are recorded as unresolved observations.
Ordinary strings and comments are excluded.
These are lexical observations with original positions, not semantic bindings or proof of execution.
Preprocessor directives, interpolated and raw strings, and workflow node semantics are not supported by this helper.
Workflow relationship extraction is not available.
No compiler or graph view is included.
Empty relationships never prove nonuse by external apps, REST, schedules, dynamic calls or unselected content.

### Paged search on the server

A server search first asks the Function catalog which libraries and Functions could contain the text.
It then reads the candidate text straight from the catalog, in one set of queries run as you.
It does not read each library through the designer.
In each library it scans only the library fields or Functions whose catalog rows matched.
The hits are the same as a full scan, and each hit has provenance `catalog-query`.
This works on every release.
On Kinetic 2024.2 the signature table has no Description column, so signature descriptions are not searched there.
That release stores none.

A library that you selected by name but the designer does not list for you is read through the designer.
It reports the same failure as a full scan, whatever it contains.
A finished search is a snapshot.
Pages are served from what the scan read, and libraries are not read again.
If the catalog cannot be read, the search falls back to the designer.
It then gives the same hits, more slowly.

The server reports are `content.search` and `content.relationships`, with `content.advance`, `content.status`, `content.page` and `content.close`.
Efx also supplies a verified selection archive and read-only copy previews with a guarded native copy apply.
Cheap revision stamps are explicitly unavailable.
Native content acquisition still allocates complete selected definitions.
Restricted-user access and consumer acceptance for these additions are not tested.

## Lossless review files and cleanup

Every generated JSON file uses `{schema:"efx-review/2", representation, nativeSourceView, integerEncoding, content}`.
`integerEncoding` is `SysRevID-and-unsafe-integers-as-decimal-strings`.
All `SysRevID` values become decimal strings in a cloned review value.
Integers outside the exact range of JavaScript become decimal strings too.
Safe integers remain numbers.
A `definition.json` read from the live library has definition tables in `content`.
A definition derived from an export has `content.nativePackage`.
Raw native package bytes, source, usings and XML strings keep their original representations.
Native concurrency digests also keep theirs.
Native `definition.get` and the typed control contract keep their existing shape.
Extract the review `content` before a deliberate workflow edit.
A review envelope is not native workflow input.

Wrapper creation validates its manifest and payload source arguments before staging.
Failures after admission keep the `inputId`, archive `requestId` and any returned archive.
They also keep the attempted snapshot ID, location and plugin.
A payload mismatch keeps the primary integrity error.
It adds separate `cleanupErrors` when the snapshot close fails.
Preserve these records and reconcile uncertain resources.
Close exact owned resources only when appropriate.
A verified wrapper can still report `cleanupPending` for its manifest input.
Nothing in this cleanup deletes a source capture.

`stageInput` validates every returned identity and content pair and needs an affirmative sealed receipt.
Wrapper verification checks snapshot identity and location as well as bytes.
Both snapshot close and input close must affirm closure.

Selection exports record each child capture attempt before allocation.
Closing a group checks that each attempted child still matches its selected library and export facts.
That preserves unrelated captures after an ID collision.
A child ID that belongs to another caller is left open and listed in `skippedChildren`.
The group still closes.

Typed edits need the exact value cell before they change source, usings or workflow.
A missing string cell cannot silently clear code.
Library creation validates declared scalar fields and refuses duplicate option spellings.
The SDK encodes mixed selection-rule values with explicit scalar tags.
A null native validation response is unqualified, not a valid draft.

Compiler-failure diagnostics keep the original message, operation, library and correlation.
A recognized compiler-text prefix adds code, severity, generated file and start and end coordinates.
`FieldSource=parsed-compiler-text` marks extraction from text rather than a structured compiler API.
Unavailable fields remain null.
Positions identify generated files.
Mapping to authored source, and the native coordinate base and units, are not verified.

## Read status

The descriptor adds an observational `read.status` for input and capture views that are already kept.
It does not acquire again or refresh missing bytes.
It does not bypass current ownership or native access.
Functions remain logical catalog and capture sources, not ordinary file targets for publish or delete.
Verify the installed descriptor before you use these source capabilities.

## Bundles built by the Ferry host

The Ferry host can build the same verified library bundle as the SDK `exportEfxBundle`, with no client in the loop.
Call `bundle.begin` with a selection, export options and a profile.
Then call `bundle.advance` until the phase is `ready`.
Each call does one step: select, export, describe the payloads and views, stage the manifest, build the archive, verify every entry.
Download the archive from its `archive.location`, then call `bundle.close`.

From the JavaScript SDK, `ferry.bundles.run({requestId, selection, exportOptions, profile})` begins and advances until the bundle settles.
`ferry.bundles.begin`, `advance`, `status` and `close` make single calls.
To download a ready bundle, pass both parts of its archive.
Use `ferry.download({source: {plugin: state.archive.plugin, location: state.archive.location}, ...})`.
A location without its plugin is refused.
A step whose reply is lost marks the bundle `unknown` and is never repeated.
Close it and begin again.

To add derived views, pass `views` to `bundle.begin`.
It is a list of `{libraryId, representation, functionId}` rows.
Leave out `functionId` for a library-level view.
Each view is stored beside its native payload with the role `derived`, as the SDK does.
The verify step reads each archive entry once, so it takes most of the time for a large selection.

## Native workflow readback comparison

On Kinetic 2026.100, readback may add empty references and usings.
It may also add known empty link-converter dictionaries or CLR collection wrappers.
Verification compares those observed defaults without changing the submitted or acquired document.
Nonempty links, references and usings, unknown members and node types remain significant.

## Native metadata and source access

Native library info and revision metadata can succeed for a user while the full library read is denied.
Metadata success does not grant access to source.
Efx keeps its native source-access check.
These metadata routes do not make lightweight revision stamps available.

## Native XML profile on 2024.2

On Kinetic 2024.2, `describe()` identifies `workflowFormat: 'native-xml'` and a native write adapter.
It reports a catalog of 91 fields.
`writeView` accepts `representation: 'workflow.native.xml'` only after it checks that installed descriptor.
Another profile returns `REPRESENTATION_UNAVAILABLE` before any change.
Supply the exact native XML text, the definition the caller read, the original row revision and a stable operation ID.

The installed schema marks three identifier prechecks unavailable.
It also marks unsaved workflow validation and code and expression validation and completion unavailable.
The older BpMethod editor parses BPM context and cannot serve these Efx draft operations correctly.
Native save compilation is separate and remains usable.
Read the descriptor before you offer editor actions.

The EfxDeveloper role permits native library creation.
The EfxPowerDeveloper role supplies the rights to author custom code.
An account with an empty group list can make configuration-only saves that ignore source changes while returning success.
Always inspect verification and differences, and read persisted source independently.
Grouped native creation, nonempty namespace usings and source saves are tested on this release.
Linked native XML workflow saves and execution are tested as well.
EFXB distribution creation, install, execution and uninstall are tested too.
Ordinary accounts without Efx roles are refused by the native designer and authoring methods.
The native using parser accepts namespace using lines and ignores C# aliases.

## Limits

- `ExportLibrary` allocates the complete package as one byte array before Ferry reads it in bounded ranges.
- Native imports take a byte array, so the native array length limits a package.
- Kinetic 2026.100 rejected imported IDs longer than 30 UTF-16 units. The copy adapter keeps this constraint.
- On Kinetic 2026.100, `Optional` and `DefaultValue` are read-only because native readback ignored changes.
- Kinetic 2024.2 stores workflows as native XML. Workflow JSON is not available there.
- Kinetic 2024.2 marks the identifier checks and unsaved draft checks unavailable in its descriptor.
- Lightweight revision stamps are unavailable. Ferry does not replace them with a complete definition read.
- No transaction or consistent snapshot spans several libraries.
- Native method reads return whole definitions, and Efx holds them in memory.

Efx sets no retention period, retry ceiling or content quota of its own.

## Example

```javascript
const read = await ferry.efx.definition('ExampleLibrary');
if (!read.ok) throw Object.assign(new Error(read.error.message), read.error);
const fn = read.value.efxFunction.find(row => row.functionID === 'ExampleFunction');
const operationId = crypto.randomUUID(); // store this before sending
const saved = await ferry.efx.apply({
  libraryId: 'ExampleLibrary', operationId, expectedDigest: read.value.sourceDigest,
  edits: [{ changeId: 'code', table: 'EfxFunction', changeKind: 'update',
    sysRowId: fn.sysRowID, sysRevId: fn.sysRevID, fields: { 'Body.Code': sourceText } }]
});
if (!saved.ok && saved.error.uncertain) {
  const receipt = await ferry.efx.reconcile(operationId); // same ID, never a new one
}
```

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md) and the [SDK guide](SDK.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
