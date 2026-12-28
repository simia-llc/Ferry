# Bpm

Bpm is the BPM provider at `FerryBpm/FerryPlugin_Bpm`.
It reads, edits, packages and maintains BPM directives in Epicor Kinetic.
It covers method directives, data directives and updatable-BAQ (UBAQ) directives.
It works through the native `BpMethodSvc` service.
The JavaScript entry point is `ferry.bpm`.
A separate import, `@simia-llc/ferry/bpm`, exports `createBpm` for an existing Ferry SDK.
The content type is `epicor.bpm-method`.

Bpm is a new, experimental provider.
Its owner tested reads, edits, creation, validation, replay, export, import, the maintenance effects and cleanup on Kinetic 2026.100.
It was also tested end to end through the real SDK and the published Ferry host.
Supported writes are tested on Kinetic 2025.2 as well.
Protected imports stay gated on Kinetic 2025.2.
Writes on Kinetic 2024.2 are not offered, except `copy.apply`.

The Bpm library stays unpublished behind the published Ferry host.
Keep Ferry plugins unpublished unless you have a specific reason to publish one.
Installing or verifying the provider does not include publishing it.
The host finds, describes and lists methods through an unpublished Bpm.
Older hosts that only admitted published plugins need a current host first.

## When to choose it

Use Bpm when an application needs to browse, review, edit, validate, export or import BPM directives.
Each application then does not need to learn the rules of `BpMethodSvc` again.
Bpm is the BPM counterpart of [Efx](EFX.md).
Choose [CustomizationStore](CUSTOMIZATIONSTORE.md) instead when you need the compiled directive assembly.
`ferry.bpm.compiledLocation` tells you where to look.

Bpm does not run directives, trigger the methods they hang on, or execute UBAQs.
Running a directive means calling its business object, data change or BAQ.
That is a separate action with its own effects.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the installed profile, its operations, field write rules and excluded native methods |
| `methods.list` | read | Lists methods in light rows, filtered by exact facts |
| `methods.read` | read | Reads the methods of one business object |
| `method.get` | read | Reads one method with its arguments, directives and source digest |
| `directives.list` | read | Lists directives, with an optional case-insensitive name search |
| `workflow.get` | read | Reads the workflow JSON of one directive |
| `context.get` | read | Returns the code context that editors use for a directive |
| `changes.preview` | read | Prepares a proposed change without saving it |
| `changes.apply` | nativeMutation | Saves directive edits, enables, disables or deletes a directive |
| `directive.create` | nativeMutation | Creates a directive from native defaults and your fields |
| `validation.directive`, `validation.code`, `validation.expression` | read | Checks unsaved directive work and stores nothing |
| `completion.code`, `completion.expression` | read | Returns completion items for unsaved text |
| `authoring.widgets`, `authoring.eol`, `authoring.references`, `authoring.variableTypes`, `authoring.identifier`, `authoring.dbEntities`, `authoring.types`, `authoring.classes`, `authoring.externalFolders`, `authoring.groups`, `authoring.entities`, `authoring.services`, `authoring.tables` | read | Returns read-only metadata for directive editors |
| `capture.open` | ownedState | Retains one method read for later file reads |
| `export.capture` | ownedState | Retains one native export of a group, a service or a table |
| `capture.close` | ownedState | Releases a capture and keeps its identity |
| `input.begin`, `input.write`, `input.seal`, `input.close` | ownedState | Stages package bytes in verified chunks |
| `input.status` | read | Reports the state of a staged input |
| `import.inspect` | read | Lists the directives in a staged package without importing it |
| `import.preview` | ownedState | Stores an import plan and reports directive IDs that already exist |
| `import.apply` | nativeMutation | Imports a package that matches its plan |
| `methods.register` | nativeMutation | Registers business object methods for directives |
| `triggers.prepare` | nativeMutation | Prepares table triggers for data directives |
| `ubaq.regenerate` | nativeMutation | Regenerates the base directives of an updatable BAQ |
| `group.update` | nativeMutation | Updates every directive in a directive group |
| `group.delete` | nativeMutation | Deletes the method and data directives in a group |
| `copy.preview` | read | Plans a disabled copy of directives and writes nothing |
| `copy.apply` | nativeMutation | Writes the planned copies as disabled directives |
| `content.search`, `content.relationships` | ownedState | Starts a paged text search or relationship report owned by the caller |
| `content.advance` | ownedState | Scans the next part of a report |
| `content.status`, `content.page` | read | Reads report progress and result pages |
| `content.close` | ownedState | Closes a report |
| `operation.status` | read | Reads a write receipt |
| `operation.reconcile` | ownedState | Compares a receipt with current state and updates the receipt |
| `operation.close` | ownedState | Closes a settled receipt |
| `list`, `stat` | read | Lists and describes file views of methods, directives and captures |
| `read.begin` | ownedState | Freezes one representation as a snapshot |
| `read`, `read.acquire`, `read.status` | read | Reads snapshot ranges and snapshot state |
| `read.close` | ownedState | Releases a snapshot |

## What each area does

| Area | Operations | Notes |
|---|---|---|
| Browse | `methods.list`, `methods.read`, `method.get`, `directives.list` | Filters are exact facts: source, system, business object, group and enabled. Callers cannot write where clauses. `directives.list` also takes `nameContains`. It keeps directives whose name contains the text, ignoring case. The comparison is plain characters, without accent or language rules. For BAQ directives, the native service returns only updatable BAQs of the session company that the caller owns or that are shared. |
| Read workflows | `workflow.get`, file views | Kinetic workflow JSON is read live. The stored body is native XAML. |
| Edit | `changes.preview`, `changes.apply`, `directive.create` | Guarded by the method digest and the exact revision of each row. The `sourceDigest` of the receipt is the method digest after the write. It equals what `method.get` returns, so it can be the next `expectedDigest` without a new read. `readbackDigest` covers the whole readback, compilation facts included, and is not a method digest. A directive VisibilityScope must be 0 (company specific), 1 (tenant specific) or 2 (global), the stored values. `group.update` checks the same. |
| Check code | `validation.directive`, `validation.code`, `validation.expression`, `completion.code`, `completion.expression`, `context.get` | Unsaved drafts. Nothing is stored. |
| Authoring lookups | `authoring.widgets`, `references`, `variableTypes`, `identifier`, `dbEntities`, `types`, `classes`, `externalFolders`, `groups`, `entities`, `services`, `tables`, `eol` | Read-only metadata for editors. |
| Capture | `capture.open`, `export.capture` | A kept method read, or a native export by group, service or table. |
| Import | `input.*`, `import.inspect`, `import.preview`, `import.apply` | Duplicate directive IDs are refused unless explicitly allowed. |
| Maintenance | `methods.register`, `triggers.prepare`, `ubaq.regenerate`, `group.update`, `group.delete` | Each is a named effect with its own receipt. There is no method deletion (see below). `methodMask` is a prefix mask: `GetNewUD33` also registers `GetNewUD33Attch`. Regenerating a UBAQ rewrites its `##BASE##` row (same ID, new row). It also sets the visibility of a custom base directive to 2 (global). Do not regenerate a BAQ whose directives you do not own. Give `ubaq.regenerate` the real BAQ ID, hyphens included. Bpm passes it to the native service unchanged. It looks for the generated directives under the method name with `-` written as `_`. Group effects are not read back, so check them with `directives.list`. |
| Recovery | `operation.status`, `operation.reconcile`, `operation.close`, `capture.close` | Same model as Efx. |

Bpm deliberately leaves out tenant-wide recompilation, cleanup and cache invalidation.
It also leaves out the alternate write paths `UpdateExt`, `ImportBySource` and `ImportMethod`.
It leaves out the reference lookup variant that an enabled directive can turn into a database write.
`schema.describe` lists each exclusion with its reason.

## How a directive is identified

A BPM **method** is a `source` plus its exact `methodCode`:

| Source | Meaning | Example method code |
|---|---|---|
| `BO` | Method directives on a service method | `Erp.BO.Part.Update`, `Ice.Lib.<Service>.<Method>` |
| `DB` | Data directives on a table | `Erp.Part.Update` |
| `DQ` | Updatable-BAQ directives | `Ice.<company>/<queryId>.Update`, or `Ice._/<queryId>.Update` for an all-company BAQ. Each `-` in the BAQ ID is written as `_` here: BAQ `my-baq` has `Ice.<company>/my_baq.Update` |

The method code must match exactly, including case.
A case-insensitive database match does not stand in for the requested spelling.
A **directive** is its `directiveId`, a UUID within that method.

### Reading hidden UBAQ (DQ) hooks

The native BPM service hides some UBAQ hooks from ordinary reads.
For DQ rows it adds a filter.
The filter keeps only methods of updatable, non-system BAQs in the current company.
The caller must have written those BAQs, or they must be shared.
The filter compares `'<company>/' + QueryID` (with `-` written as `_`) with the `BusinessObject` of the method.
Hooks on system BAQs (method codes like `Ice._/zPartUpdate.Update`) are listed by `methods.list`.
Hooks on private BAQs of other users are listed too.
Neither can be read by method code through the native filter.

The native service skips that filter when the request names one exact `BusinessObject`.
Bpm uses this for a DQ method.
`method.get` reads the BAQ rows by the part of the method code between `Ice.` and the last `.<method>`.
Every other exact method read works the same way.
That includes `context.get`, file views, captures, edits and copies.
Bpm then keeps only the exact method code with its own arguments and directives.
The result, its `sourceDigest` and its row revisions are the same as any other read.
So later writes still bind.
A method that really is absent is still `NOT_FOUND`.
BO and DB methods are read by method code.

This means Bpm can read the directives, including code, on a private BAQ of another user.
Writes to such hooks are not tested.
The native checks still apply to any save.
Unfiltered DQ lists that do not name a BAQ still get the native filter and leave those hooks out.
One example is `directives.list` without `businessObject`.

### File views

File views use the location `{ source, methodCode, directiveId?, representation, captureId? }`:

| Representation | Scope | Content |
|---|---|---|
| `metadata.json` | method or directive | The native row (a directive body, thumbnail and generated code are left out) |
| `arguments.json` | method | The argument rows of the method |
| `directives.json` | method | Directive rows without large fields |
| `definition.json` | method | All three tables |
| `workflow.native.xml` | directive | The stored XAML body, with its declared encoding |
| `workflow.json` | directive | The Kinetic workflow JSON, read live (not available from a capture) |
| `cgc.txt` | directive | The stored `CGCCode` field text, when present |
| `thumbnail.bin` | directive | The decoded thumbnail, when the stored value is Base64 |
| `package.bpm` | export capture | Exact native export bytes. The location is `{ representation, captureId }` only |

JSON views use the `bpm-review/1` envelope.
Revisions and integers beyond the exact range of JavaScript are decimal strings.
Store each operation ID before you send the write.

## Reading and editing

```javascript
const read = await ferry.bpm.method('BO', 'Erp.BO.Part.Update');
if (!read.ok) throw Object.assign(new Error(read.error.message), read.error);
const definition = read.value;               // bpMethod, bpArgument, bpDirective, sourceDigest
const operationId = crypto.randomUUID();      // persist before sending
const saved = await ferry.bpm.writeDirective({
  baseDefinition: definition, directiveId, operationId,
  fields: { Name: 'Stamp revision', Order: 20 },
  workflow: editedWorkflowJson,               // optional; object or JSON text
  validation: 'report'                        // 'none' (default), 'report' or 'require'
});
```

Each save names the method digest it was based on and the exact revision of every changed row.
If someone changed the method meanwhile, the save is refused with `CONFLICT` before anything is sent.
Keep the draft and read again.

The native save stores code without compiling it as a check.
A disabled directive with broken code saves successfully.
Enabling broken code is refused by the native service.
Choose how Bpm handles that:

- `validation: 'none'` saves as requested.
- `'report'` validates every changed directive that will be enabled and returns the findings with the receipt.
- `'require'` refuses the save with `VALIDATION_FAILED` before sending anything if validation finds an error.

`setEnabled({ ... enabled: true })` defaults to `'require'`.

Protected directives (`IsProtected`) are refused with `DIRECTIVE_PROTECTED`.
The generated `##BASE##` directives of the BAQ designer are refused with `DIRECTIVE_GENERATED`.
Regenerate UBAQ base directives with `regenerateUbaq` instead.
Method arguments are read-only signature rows.

`createDirective` asks the native service for a new directive with its defaults, applies your fields and saves it.
The receipt carries the new `directiveId`.
Use `directiveTypes` for the type number.
Method and BAQ directives are 1 pre, 2 base and 3 post.
Data directives are 0 in-transaction and 1 standard.

`deleteDirective` removes one directive, and `deleteGroup` removes every directive in a group.
Bpm never deletes a method registration.
The native `DeleteByID` removes the method row but leaves its argument rows behind.
No native service can then see or remove those rows.
Registering the method again then fails with a duplicate-key error.
A registered method with no directives is harmless, so leave it.
The native clients cannot delete a method either, so Ferry does not offer it.
Removing orphan argument rows that already exist needs a separate repair outside Bpm.

## Checking unsaved work

```javascript
const check = await ferry.bpm.validateDirective({ source, methodCode, directiveId, draftRevision: '12', workflow: draftJson });
const completion = await ferry.bpm.completeCode({ source, methodCode, directiveId, draftRevision: '13', snippet, position, workflow: draftJson });
```

Validation and completion use a directive code context.
Bpm builds it from the method arguments and the workflow variables.
`context.get` returns that context for editors that call the native code services themselves.
Diagnostics keep the native values.
A directive check reports severity 4 for compiler errors and 3 for success.
Bpm counts 1 and 4 as errors.
Compiler positions refer to the generated file, not your snippet.

## Export and import

`export.capture` keeps one native export of a directive group, the methods of a service, or the data directives of a table.
It serves the export as `package.bpm`.
Closing the capture releases its bytes, and the identity is never regenerated.
The native service can refuse to export a group that holds only a UBAQ (DQ) directive as "protected".
It does this even when the directive is not marked protected.
For BAQ directives, capture the method with `capture.open` instead.

Importing has a trap.
Importing a directive whose ID already exists adds a second copy with a new ID.
That copy can arrive enabled with no group, or disabled in the destination group, so do not count on either.
Bpm makes this explicit:

1. Stage the package with `stageInput`. It is verified by length and SHA-256 and never imported by staging.
2. `previewImport` lists the directives in the package and any IDs that already exist. It binds the options into a fixed plan.
3. `import` must match that plan. It refuses with `DUPLICATE_DIRECTIVES` while any package directive ID exists, unless `allowDuplicateDirectiveIds: true`.

To replace a directive with an edited package, export it and delete the existing directive.
Then import into the same group.
The directive returns with its original ID, but with a new row identity.
Read it again before you edit it.
A package import is an unconditional native operation.
The preview is not a compare-and-swap guard.

The native import closes the database connection of the request.
So Bpm cannot read the result in the same call, and the receipt says `applied` and `unverified`.
Call `reconcile` with the same operation ID.
It checks that every package directive ID exists and reports extra copies with the same name.
Those copies are expected, and accepted, when you allowed duplicates.
The native import can skip a method it cannot import and still return normally.
It then reports errors in its import log.
Bpm reports `OPERATION_UNCERTAIN` with the log, so reconcile to see what landed.

## Interrupted work

Every native write takes your `operationId` and records its intent before the native call.
It leaves a receipt with a phase: invoking, applied, verified, notApplied or uncertain.
If the reply is lost, call `status` or `reconcile` with the **same** ID.
Never retry under a new ID, because that could apply the change twice.
Reconcile observes current state and cannot prove which call caused it.

A verified receipt means Bpm read the method back and found the requested fields.
That includes the workflow, compared through the native JSON projection.
Effects without a single readable target, such as group updates, stay "applied" with verification pending.
`closeOperation` refuses an unresolved receipt.
Sometimes `reconcile` finds exactly what a lost save, creation, copy or import asked for.
It then marks the receipt verified, and the receipt can close.
Snapshots, captures and inputs close separately and keep their identities.

## Metadata and editable fields

Editable directive fields are `Name`, `Description`, `Order`, `IsEnabled`, `ReenterMax`, `PreventDeadloops` and `VisibilityScope`.
`Company`, `DirectiveGroup` and `Thumbnail` (a Base64 string) are editable too.
The body is editable through `Body.Workflow`.
Editable method fields are `DebugMode`, `DumpSources` and `AdvTracing`.
`Disabled` is not editable, because the native update refuses it and no native BPM service writes it.
Everything else is read-only or maintained by the server.
`schema.describe` lists every field with its write status.
Bpm accepts writes to these fields.
On Kinetic 2026.100, changes to `Description`, `Order` and `Body.Workflow` and directive deletion are tested.
The other fields and releases are not tested.

`group.delete` removes the method and data directives of a group.
The native `DeleteDirectiveGroup` leaves BAQ directives in the group and still reports success.
`group.update` does reach data directives.
Neither can be read back, so their receipts stay `applied`.
Like single-directive edits, both refuse a group that holds a protected directive (`DIRECTIVE_PROTECTED`).
They also refuse a group with a BAQ designer `##` directive (`DIRECTIVE_GENERATED`).
Bpm reads the group members first, and the refusal names each one.
Nothing is sent.

## Permissions

Bpm runs as the signed-in user.
It has no elevated identity, no SQL and no direct database access.
Kinetic BPM security decides who can read or change directives.
Bpm adds no role rules.
The right to list a directive does not imply the right to change it.
Access for other users is left to that native security and is not tested separately.
Owned state (receipts, captures and inputs) lives in the user data of the caller under `FerryBpm/<company>/`.
Bpm checks it against the caller on every use.

## Size, memory and listing

Native method reads and exports return whole objects, and Bpm holds them in memory.
Reading a busy source without a filter can be large.
Every BAQ directive body on one system can add up to several megabytes.
Prefer `methods.list` for light rows.
Then use `method.get`, or `methods.read` for a single business object.

`methods.list` pages with your `pageSize`, and 0 asks for the complete native list.
Its cursor is bound to the filters and is refused for any other selection.
The native service numbers list pages from 1 and treats page 0 as page 1.
So Bpm starts at page 1.
Older Bpm builds started at page 0 and returned the first page twice.
A cursor from such an older listing that points at page 1 is refused, so start a new listing.

Native imports take a byte array, so that representation (Int32 length) limits a package.
Bpm imposes no other size or count limits.

## Installation and releases

The native build produces `FerryBpm` for every supported release.
It references `ICE:BO:BpMethod`, `ICE:BO:BAQDesigner`, Newtonsoft.Json and the compression and XML assemblies.
It has no table references.
Native writes are enabled on Kinetic 2026.100 and Kinetic 2025.2.
Kinetic 2024.2 offers only `copy.apply` among the native writes.
The host refuses the others there with `INVALID_REQUEST` "Plugin operation is unavailable."

On Kinetic 2025.2, new bodyless directives receive a valid empty workflow.
That includes copies of bodyless directives.
Known imported bodyless directives are refused before any change with `NATIVE_PACKAGE_INCOMPATIBLE`.
Protected imports are gated there.

Kinetic 2024.2 does not expose the line-ending or database-entity authoring helpers.
Its descriptor omits `authoring.eol` and `authoring.dbEntities`.
Direct provider calls for them return `CAPABILITY_UNAVAILABLE`.
Kinetic 2025.2 and 2026.100 keep both helpers.
See [Installation](INSTALL.md).

## Derived tools

`content` acquires selected methods once, with their live workflow JSON by default.
`search`, `referenceMarkdown` and `relationships` then work on that content without further native reads:

- **search:** literal search across names, descriptions, groups, custom code and workflow text, with exact identities and positions.
- **relationships:** reports Efx Function calls in custom code, using the same lexical recognizer as Efx. It also reports Function and method calls declared by workflow widgets. These are observations, not proof that anything runs. An empty result does not mean unused.
- **compiledLocation:** gives the CustomizationStore folder and assembly name of a compiled directive. It follows observed naming. Disabled directives have none.

## Paged reports and disabled copies

Use `searchNative` and `relationshipsNative` for owned reports that the caller drives.
Preserve report and advance IDs through an interruption.
`copyPreview` compares methods and DQ columns and reports protected and generated directives and name collisions.
It changes no native rows.
`copyApply` keeps the IDs supplied by the native service before it writes disabled copies.
The release restrictions on native writes still apply.

## Native workflow readback comparison

On Kinetic 2026.100, readback may add empty references and usings.
It may also add known empty link-converter dictionaries or CLR collection wrappers.
Verification compares those observed defaults without changing the submitted or acquired document.
Nonempty links, references and usings, unknown members and node types remain significant.

## Browsing

Bpm describes a place for a file browser in a [browse section](BROWSE.md).
The place lets a user search directives by name.
It also shows readable value labels, such as "Pre-processing" for a directive type.

## What is tested

| Evidence | Status |
|---|---|
| Composed body compiles under C# 7.3 on all three releases against the `BpMethod` and `BAQDesigner` contracts | Done |
| Fixture checks: descriptors, release gates, exact identity, the native update shape, row ownership, replay and conflict, refusals, validation modes, creation, views, snapshots, captures, import duplicate guard and reconcile, maintenance receipts, paging, reconcile-then-close, group refusals, bodyless copies | Done |
| SDK facade and derived tools | Done |
| Install, readback, reads, authoring, validation, replay, export, import and cleanup on Kinetic 2026.100, as the library owner | Done |
| Maintenance effects on owned fixtures: method registration, trigger preparation, UBAQ regeneration, group update and delete, allowed duplicate import | Done |
| End to end through the real SDK and the published Ferry host: register, create, edit and delete a directive, recovery closes | Done |
| `ImportProtected`, service and table exports, other releases | Not tested |
| Other users | Left to native security by design, not tested separately |

## Limits

- Supported directive sources are `BO`, `DB` and `DQ`.
- Native method reads and exports return whole objects, and Bpm buffers them in memory.
- Reading a busy source without a filter can be large. Use `methods.list` first, then read one method.
- Native imports take a byte array, so the native array length limits a package.
- Group updates and group deletes cannot be read back, so their receipts stay `applied`.
- The native group delete leaves updatable-BAQ directives in the group.
- On Kinetic 2024.2, Bpm refuses every native write except `copy.apply`.
- Kinetic 2024.2 does not offer `authoring.eol` or `authoring.dbEntities`.
- On Kinetic 2025.2, protected imports are not offered.

Bpm sets no other size or count limit.

## Example

```javascript
const read = await ferry.bpm.method('BO', 'Erp.BO.Part.Update');
if (!read.ok) throw Object.assign(new Error(read.error.message), read.error);
const operationId = crypto.randomUUID(); // store this before sending
const saved = await ferry.bpm.writeDirective({
  baseDefinition: read.value, directiveId, operationId,
  fields: { Description: 'Checks the part class' },
  validation: 'report'
});
if (!saved.ok && saved.error.uncertain) {
  const receipt = await ferry.bpm.reconcile(operationId); // same ID, never a new one
}
```

`directiveId` comes from the `bpDirective` rows of the method read.

Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.
See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
