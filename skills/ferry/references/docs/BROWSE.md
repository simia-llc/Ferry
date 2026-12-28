# Browse sections

A provider can describe its own place in a file browser, Browser for instance, without the browser knowing the provider. The description is data only: folders, items, previews, actions and links that point at the provider's own typed operations. A consumer draws it with one generic renderer.

## Where it lives

- **Source:** the `browse` object in `contracts/<provider>/operations.json`. `scripts/typed_contract.py` checks it while composing (`validate_browse`) and refuses a section that:
  - names folders, item types or operations that don't exist, aren't advertised or declare no `effect`.
  - has bindings that aren't plain data.
  - has an action that changes Epicor data without a `confirm` title and message or a `form`.
  - uses a version 2 feature in a section that says it is version 1.
  - fills a guard argument from the item without `required: true`. A guard is any argument named `expected…`, such as `expectedRevision`.
  - gives a place a `category` that isn't text or an `order` that isn't a number.
- **At run time:** `schema.describe` returns it as one JSON text field, `browse`. Ferry's typed boundary carries flat tables, not nested documents, so the section is parsed by the consumer.
- **Discovery:** the provider's `describe` capabilities say `browse = 1` or `browse = 2`. A consumer reads the section only when someone opens the place, so discovery stays small.
- **Compatibility:** consumers that don't know `browse` ignore both the capability and the field. A consumer that finds an unknown `version` must fall back to its ordinary view of the provider.

Providers with a section: SystemMonitor (version 1), BAQ, BPM and Attachments (version 2).

## Shape

```json
{ "version": 1,
  "places":  [ { "id", "title", "icon", "description", "folder", "page"?, "category"?, "order"? } ],
  "folders": { "<id>": { "about"?, "entries"?: [...], "list"?: {...}, "days"?: {...}, "links"?: [...] } },
  "items":   { "<type>": { "key", "title", "fallbackTitle"?, "description"?, "type"?, "time"?, "status"?, "opens"?, "preview"?: [...], "actions"?: [...] } } }
```

### Places

A root shown in the browser's tree.
- `icon` is a name from the consumer's own icon set, and the consumer falls back to a generic one.
- `page` optionally names a custom page from a view package. Consumers that have it may show it. The folders remain the fallback.
- `category` optionally says which group of the consumer's tree the place belongs in. It is free text, and the consumer groups places by it. Use one of the names consumers already show where one fits: `"Files"`, `"Development"`, `"Monitoring"` or `"Tools"`. Without it, the consumer puts the place in its default group. SystemMonitor's place is `"Monitoring"`.
- `order` optionally places it within that group: lower numbers come first. Places without one follow, in the consumer's own order.
- Both only say where the place is shown. They grant nothing and change no operation.
- Ferry descriptors (`describe`) have no presentation fields. A consumer has no provider-supplied category for a provider without a browse section, so it chooses one itself.

### Folders

A folder is drawn from one or more of these parts:
- **`entries`:** fixed children.
  - Each opens a `folder` or a provider `location` (the provider's own file view).
  - `scope` adds values that apply to everything below, for SystemMonitor `{ "allUsers": true }`. Scope values that are location fields also apply to locations.
  - `when: { probe, args }` shows the entry only if that read succeeds (SystemMonitor's Everyone appears for security managers).
- **`list`:** one operation listed into items.
  - `args`: the operation's arguments.
  - `rows`: the result field holding the rows.
  - `pages`: `"all"` follows `nextCursor` to the end. Otherwise only the first page is listed, with a "More…" entry.
  - `order`: `"reverse"` lists the rows in reverse.
  - `item`: the item type the rows become.
- **`days`:** rows grouped into one folder per day of `field`, newest first.
  - Each day folder reads its rows again with `fromArg`/`toArg` set to that day.
  - A folder titled `earlier` continues before the last day shown.
- **`links`:** extra children that open a provider location bound to the item that was opened.

### Bindings

Argument values are literals or `{ "from": "item.<field>" | "scope.<field>", "as"?: "integer" | "string" | "boolean", "when"?: "item.<field>" | "scope.<field>", "required"?: true }`. There are no expressions.
- A binding with `when` is sent only if that value is truthy.
- A binding without a value (missing, null, empty text, or not a number when `as` is `integer`) is left out of the call.
- **`required: true`** means the argument must never be left out:
  - If the binding has no value, the consumer refuses the action and names the argument. For example: "Cancel task needs expectedRevision, which this task doesn't have". It must never send the action without it.
  - For an action with `fresh`, the check is made against the fresh row, just before the call.
  - On a read (a list, a live block or a probe), the consumer doesn't send the read. It shows the same message in its place.
  - A required binding that also has `when` is required only when its `when` holds.
- Mark every guard `required`: `expectedRevision`, expected hashes, and row IDs used as optimistic-concurrency guards. Without the mark, a missing guard would drop silently and the provider would act unguarded. The composer refuses an `expected…` binding on an action without it.
- An unmarked binding without a value is left out of the call.
- SystemMonitor marks `expectedRevision` on both of its actions (`task.cancel`, `schedule.remove`). It also marks the identity arguments of those actions: `sysTaskNum`, `agentId`, `agentSchedNum` and `agentTaskNum`. So a row that lacks one is refused in Browser rather than by Epicor.

### Items

- **`key`:** the fields that identify an item.
- **Text:** `title`, `description` and `type` are templates. `{field}` inserts a value, and `{field|format}` formats it. The formats are `datetime`, `date`, `time`, `firstLine`, `trimDash` (drops a trailing " -"), `durationMs` and `percent`. Parts joined by " · " that come out empty are dropped.
- **Other fields:**
  - `time`: the field shown as the item's date.
  - `status`: the field shown as its status chip.
  - `opens`: makes the item a folder.
- **Preview blocks:**
  - `header`: icon, title and subtitle.
  - `facts`: labeled fields with formats (`status` draws a chip).
  - `text`: a field as a growable text block.
  - `code`: a field with a language.
  - `content`: a field of a named content type, for a view package to render. It falls back to `code`.
  - `table`: rows from a field.
  - `live`: a second read whose result fills an inner block after the preview shows. It is optional per item (`when: { field, in }`).
  - `properties`: every field, as the consumer shows "All properties".
- **Actions:**
  - `operation` and `args`: what to call.
  - `fresh`: a read whose `row` replaces the item before binding (for current revisions).
  - `when: { field, in }`: when the action is offered.
  - `confirm`: title and message.
  - `done`: the message afterwards.
  - `refresh`: `"parent"` or `"self"`.
  - **Effect is never restated.** It comes from the operation's own `effect` in the `operations` of `schema.describe`. So the consumer's confirmation, coloring and guarded-write rules follow the provider's declaration. Those rules are operation IDs, reconcile, and never re-sending.
  - A consumer treats an operation that `schema.describe` doesn't declare as a write and confirms it. The composer therefore requires every operation a section names to declare its effect.
  - SystemMonitor's section names these operations, all declared. `changes.check`, `tasks.list`, `task.get`, `task.log` and `schedules.list` are reads. `task.cancel` and `schedule.remove` are `nativeMutation`. Its locations open the provider's own file view (`list`, `stat`, `read.*`, `delete`), whose effects are declared too.

## Version 2

Version 2 keeps everything above and adds what BAQ, BPM and Attachments need. Those three providers describe themselves at version 2. SystemMonitor stays at 1, because nothing it does needs more.

**Compatibility.** A provider advertises `browse = 2` and a section says `"version": 2`. A consumer that only knows version 1 checks for `browse = 1`, so it ignores the provider and keeps drawing its ordinary view. Consumers of version 2 draw both versions.

### The rule for what is described

A section describes what the provider has and every step that is one call, one copy or one download. Work that takes several steps with decisions between them (stage a file, inspect it, preview, apply) doesn't become a little programming language here. The action names a **handler** instead, and the consumer's view package supplies the code. The section still owns its label, icon, conditions, wording and form. A consumer without that handler doesn't offer the action, and everything else in the place still works.

### Text

Wherever a section gives text (titles, descriptions, types, columns, facts, form values), it may give a template or one of two small shapes:

- `{ "parts": [text...], "join": ", " }`: the parts that aren't empty, joined.
- `{ "when": <condition>, "then": text, "else": text }`: one of two texts.

Templates gain:
- **Alternatives:** `{alias/tableID}` uses the first field that has a value.
- **Empty parts:** a part whose fields all came out empty is dropped, along with any words around them.
- **Formats with arguments:**
  - `flag:Yes words:No words` for the values Epicor stores as true: `"true"` and 1 (the second is optional).
  - `plural:word` writes "1 word" or "2 words".
  - `head:16` keeps the first 16 characters.
  - `minus:otherField` gives the difference, or nothing when it is 0.
  - `map:name` looks the value up in the section's `maps`. `map:name:field` puts another field's value and a dot in front of the key.
  - `lookup:name` reads from a `lookups` table (below).
- **Field paths** reach `scope.<field>`, and `listed.<field>` for the whole answer the row was listed from.

`maps` at the top of the section are plain tables of text: `{ "directiveType": { "BO.1": "Pre-processing", ... } }`.

`values` at the top of the section give words for raw fields: `{ "<field>": text }`, for example `{ "visibilityScope": "{visibilityScope|map:visibilityScope}" }`.
- A consumer uses them wherever it shows a field by its name: `properties` blocks, `table` blocks without `columns`, and its own property grids. The text is worked out against the row the field belongs to.
- If the text comes out empty (a value the map doesn't know), the raw value shows instead. The consumer may show the raw value beside the words.
- They change only what is shown. Bindings, forms and anything sent to the provider still use the raw value.
- The composer refuses a `values` text that names a map the section doesn't define.

### Conditions

`when` takes `{ field, in }`, `{ field, notIn }` and `{ field, present: true | false }` (has a value or not). It also takes `{ field, pattern }` and `{ field, notPattern }`, a regular expression for text the provider itself formats. A list of conditions must all hold. A condition's `field` may name `scope.<field>`.

### Folders and lists

- **`about`** may be a list of paragraphs, and it can use `{title}`, the folder's name.
- **`order: "user"`** leaves the folder to the sort the user chose. Without it, a folder keeps the provider's order.
- **`actions`:** actions on the folder itself. On a place's folder these are the place's root actions. Their rows are the folder's item and scope.
- **`list`** gains:
  - `pages: "more"` lists one page and adds a folder that continues from `nextCursor`. `more: { title, description }` names it. Its limit reason goes in `why`.
  - `why`: free text saying why a `pageSize` is what it is. Consumers ignore it.
  - `where`: a condition. Rows that don't meet it aren't listed.
  - `sort`: a list of `{ field, numeric?: true }`, applied in order.
  - `first: true` puts the listed items before the folder's `entries`.
  - `errors`: `{ "<code>": { title, message } }`, what to say when the read fails with that code. These are shown plainly, with no Try again.
  - `handler`: rows come from the consumer's handler instead of an operation (for rows the consumer itself keeps). It still names `item`.
- **`search`:** a box on the folder that finds items by typed text. `{ operation, arg, args?, rows, item, title?, passes?, sort?, errors?, why? }`.
  - The consumer calls `operation` with `args` (bound as in a list, against the folder's scope) plus `arg` set to the typed text. `rows` names the result field, and each row becomes an `item`, as in a list.
  - `passes` adds row fields to each found item's scope, as `opens` and `passes` do for an opened item. The item's actions and previews then see the same scope as when it is reached by browsing. BPM passes `methodCode` from `bpMethodCode`.
  - `title` labels the box. `sort`, `errors` and `why` work as in a list.
  - The operation must be a read. The composer refuses anything else, and refuses an `arg` that `args` also binds.
  - A consumer sends no call for empty text.
- **`entries[].when`** may be `{ handler }` as well as a probe: the entry shows when the handler says so.
- **`opens`** may be joined by `passes: { "<scope name>": "<field>" }`, which adds fields of the opened item to the scope below it.

### Items

- **`columns`** at the top of the section lists extra columns: `[{ name, label?, filterable?: true }]`. An item fills them with `meta: { "<name>": text }`.
- **`status`** may be text as well as a field name.
- **`icon`:** text naming the item's icon, so a disabled directive can look disabled.
- **`location`:** bindings that make the item open as a provider folder rather than a section folder. Its actions still apply.
- **`download`:** `{ location, name }`. The item is a file: a provider location bound to the item, saved under a text name.
- **`layout: "wide"`** draws the preview as a full definition page, using the viewer's width.

### Preview blocks

- **`row`** on any block moves it to a path inside the row (`"row": "dynamicQueryDesigner.0"`).
- **`facts`** fields may give `value` (text) instead of `field`, and `otherwise` for when it comes out empty.
- **`table`:** `rows` names a list. `title` heads it. `columns: [{ label, value }]` chooses what shows, and each `value` is text. Without `columns`, every field shows except those in `skip`. `showEmpty: true` keeps a table with no rows, saying "None". Otherwise an empty table isn't shown. `order` names a field to sort by.
- **`lines`:** a list of one-line entries: `rows`, `icon`, `title`, `subtitle`, `heading`, `sort`.
- **`chips`:** `chips: [text...]`, each drawn as a chip when it isn't empty.
- **`json`:** the row as folded JSON, labeled `label`.
- **`properties`** takes an optional `title` and `field`.
- **`live`:** `show` may be a list of blocks. `lookups` names tables in the answer so its rows can refer to each other: `{ "<name>": { rows, key, value, join? } }`. With `join`, every matching row's `value` is joined. Without it, the first one's is used. `{subQueryID|lookup:subquery}` then reads a name instead of a GUID.
- **`handler`:** `{ "block": "handler", "handler": "<id>" }`, drawn by the consumer's handler. Left out when it has none.

### Actions

An action does one of these:
- calls `operation`.
- **`copy`:** text to copy.
- **`save`:** `{ location, name }`, one download.
- **`handler`:** the consumer's code, with `args` passed to it as they are. It still names the `operation` that sets its effect, so confirmations follow the provider's declaration. A handler may be offered only sometimes. It may supply its own `form` when the fields depend on a read. With `"local": true` and no `operation`, the action changes only the consumer's own state.

And also:
- **`form`:** `{ title, note?, fields: [{ name, label, value?, required?, multiline?, help?, options?: [[value, label]...] }] }`. `value`, `title` and `note` are text. A form opens from `fresh` when there is one. Bindings can read answers with `form.<name>`.
- **`label`** is text, so it can name the row.
- **`confirm`** may add `typeToConfirm`, text the user must type.
- **`danger`:** `true` or `false` overrides the color that follows from the effect. Use `false` for a change that is safe to make, such as enabling something.
- **`advanced`:** `true` groups it with rarely used actions.

The composer requires `confirm` wording for an action whose operation is a `nativeMutation` or similar **and** it has no `form`. A form is its own confirmation, and `ownedState` (Ferry's own retained captures) needs none.

### File actions

`fileActions` at the top of the section offers an action on matching files anywhere in the consumer: `[{ id, label, icon, operation, handler, extensions: ["bpm"] }]`. The handler reads the file through the consumer. BPM's directive import is the example.

## Not in the format

Rows grids, watch-until-done submissions and cross-provider links are not part of a browse section. Consumers draw them from their own code.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
