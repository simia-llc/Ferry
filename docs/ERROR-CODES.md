# Error codes

This page lists the error codes that Ferry returns, what each one means and what the application should do next.
Use it to build error handling.
The [handbook](HANDBOOK.md) explains the recovery rules behind the "Next step" column.
The [usage guide](USAGE.md) shows the recovery calls.

## How an error arrives

Every SDK method returns `{ ok: true, value }` or `{ ok: false, error }`.
An error has these fields:

| Field | Meaning |
|---|---|
| `code` | A stable upper-case code from the tables below |
| `message` | Readable text. Do not parse it. |
| `retryable` | `true` only when nothing ran and the same request can be sent again unchanged |
| `uncertain` | `true` when a change may have happened. Reconcile or read the state before anything else. |
| `status` | The HTTP status of the Function call, when there was one. Otherwise `null`. |
| `context` | Details such as `epicorMessage`, `cleanupErrors` and native `errorData`. Keep it with the error. |
| `requestId` | Present on upload and download failures. Keep it for recovery. |

Read `uncertain` before `code`.
An uncertain error means "a write may have happened", whatever its code.
Read `retryable` next.
Only a `retryable: true` error permits sending the same request again without checking state first.

Constructors, source helpers and the typed provider facades throw or reject with a `TypeError` for malformed arguments.
That happens before any call, so nothing ran.

The tables say whether a change may have happened:

- **No**: the request made no change.
- **Maybe**: a change may have happened. The error has `uncertain: true`.
- **Partly**: some items finished and some did not. The context lists each item.

## Core codes

These codes can come from any provider or from the host.

| Code | Meaning | Change may have happened? | Next step |
|---|---|---|---|
| `ACCESS_DENIED` | The caller may not call this Function, operation or file. The Function call returned HTTP 401 or 403, or a native rights refusal. | No | Ask an administrator. Check the user security, the library company mapping and the API key access scope. Do not retry unchanged. |
| `INVALID_REQUEST` | Ferry refused the arguments, or the operation does not fit the current state. Examples: a missing option, a transfer that is not accepting bytes, or a provider operation that the descriptor does not list. | No | Fix the input. Read the current state before you call again. |
| `INVALID_CONTRACT` | A value broke the declared contract. Examples: a lossy number or a missing native capability. This usually means a host and providers from different builds. | No | Install a matching host and providers. Report the context. |
| `NOT_FOUND` | The exact location or ID does not exist, or this caller cannot see it. | No | List again and use a returned location. Do not rebuild a location from a display name. |
| `CONFLICT` | The current state disagrees with the request. Examples: the name exists and `onExists` is `fail`, the revision changed, a guarded delete found the file changed, or a request ID is reused with different facts. | No | If `retryable` is `true`, another call held the same ID. Send the same request again. Otherwise read the current state and decide. |
| `INTEGRITY` | Bytes, lengths, hashes or receipts did not match. A capture that belongs to another caller also reports this code. | No | Do not use the result. A download sink was not finished. Check whether the source changed, then start again. |
| `PUBLICATION_UNCERTAIN` | An upload or save may have published, but Ferry could not confirm it. | Maybe | Reconcile the same request ID. Do not upload again under a new ID. |
| `OPERATION_UNCERTAIN` | A change other than a file publication may have happened. Examples: a deletion, an import or a task removal. | Maybe | Read the status of the same operation ID, or read the target again. Do not repeat the change blindly. |
| `ABORTED` | The local cancellation signal stopped the wait. | Maybe, during publication | Read the transfer status before you cancel or retry. Check `uncertain`. |
| `TRANSPORT_ERROR` | A custom `call` function failed outside publication without a typed answer. | No | Send the same request again with the same IDs. |
| `EPICOR_FAILURE` | The Function call failed without a typed Ferry answer. Examples: HTTP 500, a network failure or an invalid response. `context.epicorMessage` holds the Epicor text. | No | Read `context.epicorMessage` and fix the cause. For a call that can change state, the adapter returns an uncertain code instead. |
| `OPERATION_FAILED` | A provider or native service failed without a more specific code. | No | Read `context.epicorMessage`. |
| `PLUGIN_UNAVAILABLE` | The provider is not installed, not mapped to the company, not visible to this caller, or does not offer the operation. | No | Run `plugins.list` as the same caller. Ask an administrator to install or map the provider. |
| `CLEANUP_PENDING` | The main result stands, but Ferry could not confirm that temporary resources were removed. | No for the main result | Keep the IDs. Retry the close or cleanup later. |
| `RECOVERY_REQUIRED` | Kept state needs explicit recovery. Ferry refuses to continue or to remove resources it does not own. | Maybe | Read the status of the original ID. Reconcile it. Do not delete unknown files to clear the error. |
| `IO_ERROR` | A secondary file operation failed. It normally appears as a row in `context.cleanupErrors`. | No for the main result | Retry the cleanup later. |
| `CANCELLED` | An archive attempt was canceled. | No | Start a new archive operation if you still need it. |

## Capability and policy codes

These codes mean that the provider or host cannot give the guarantee that the request needs.
Nothing changed.
Read the installed descriptor and choose a supported operation or policy.

| Code | Meaning |
|---|---|
| `UNSUPPORTED_OPERATION` | The provider or host does not offer this operation here. |
| `UNSUPPORTED_POLICY` | The requested copy, move or rename policy is not supported by the provider. |
| `UNSUPPORTED_CONDITION` | The request needs a guarantee that is not available. Examples: a stable folder membership, or a guarded removal by a revision or content token that the source does not declare `supported`. |
| `CAPABILITY_UNKNOWN` | Ferry cannot establish whether the provider has the needed capability. |
| `CAPABILITY_UNAVAILABLE` | The installed provider does not advertise the operation or data that the call needs. |
| `UNQUALIFIED_OPERATION` | The operation is declared but not available on this build lane. |
| `UNQUALIFIED_TARGET` | Efx or Bpm native writes are not enabled on this build lane. |
| `UNQUALIFIED_NATIVE_SHAPE` | The native service returned a record shape that the provider does not project. |
| `NATIVE_REPRESENTATION` | The native paging value is too large for the native page type. Use a smaller range. |
| `NUMERIC_OVERFLOW` | A FileStore aggregate count or total is larger than a signed 64-bit integer. No partial total is returned. Narrow the selection. |

## Batch and selection codes

| Code | Meaning | Change may have happened? | Next step |
|---|---|---|---|
| `PARTIAL_OPERATION` | An I/O operation or batch did not finish every item. | Partly | Read the per-item results in `context`. Reconcile the items that are not settled. |
| `SELECTION_INCOMPLETE` | The selected set is incomplete. Examples: an explicit library is absent or denied, or a native list was partial. | No | Fix the selection, or accept the partial result on purpose. |

## Capture codes

Baq, Table, Attachments, Reports and SystemMonitor keep results in owned captures.

| Code | Meaning | Next step |
|---|---|---|
| `CAPTURE_INCOMPLETE` | The capture or snapshot was interrupted and holds no content. Its ID is never run again. | Close it and start again with a new ID. |
| `CAPTURE_CLOSED` | The capture is closed. A closed capture cannot be reopened. | Start a new capture with a new ID. |
| `CAPTURE_FAILED` | No selected item could be captured. | Read each item outcome in the message or receipt. |
| `QUERY_FAILED` | The query reported errors. | Fix the query or its parameters. |
| `EXPORT_FAILED` | The native export returned nothing. The message carries the native log. | Read the log and fix the cause. |
| `REPRESENTATION_UNAVAILABLE` | The requested form is not available. Examples: the capture holds another format, or a report output is not stored in the database. | Request the form that the capture or service holds. |
| `REPORT_UNAVAILABLE` | The service returned no stored bytes for a report output. It can still be rendering, or it failed or was purged. | Read the task status, then try again later. |
| `LAYOUT_UNAVAILABLE` | The report server returned no layout for a path. | Check the layout on the report server. |
| `LINK_ONLY` | The attachment document type stores a link, not a file. | Open the link outside Ferry. |
| `MISSING_AT_SOURCE` | An attachment file is missing in its storage. It appears in item outcomes. | Report it to the record owner. |
| `AMBIGUOUS` | More than one report root stores the requested name. | Select an exact root. |

## Efx, Bpm and Reports authoring codes

These codes come from the development and report providers.
Read the [Efx](EFX.md), [Bpm](BPM.md) and [Reports](REPORTS.md) guides for the full rules.
Nothing changed, unless the error has `uncertain: true`.

| Code | Meaning |
|---|---|
| `FIELD_READ_ONLY` | The field cannot be set by this operation or on this lane. |
| `SCHEMA_DRIFT` | The native record has rows that this field profile has not reviewed, so Ferry does not save it. |
| `VALIDATION_FAILED` | Native validation found errors in a directive that would be enabled. Nothing was sent. |
| `INPUT_INCOMPLETE` | A staged input is missing or its checkpoint and bytes disagree. Stage it again. |
| `PACKAGE_INTEGRITY` | A package has an invalid structure. |
| `PACKAGE_PROFILE` | A package uses a wrapper schema that Ferry does not support. |
| `PACKAGE_NOT_INSTALLABLE` | The package is a native backup export, not an installable package. |
| `NATIVE_PACKAGE_INCOMPATIBLE` | The native service on this lane cannot import the package as it is. The message names the fix. |
| `DUPLICATE_DIRECTIVES` | The package contains directive IDs that already exist. |
| `DIRECTIVE_PROTECTED` | The native service marks the directive as protected. |
| `DIRECTIVE_GENERATED` | The BAQ designer generates this directive. Change the BAQ instead. |
| `DIRECTIVE_TYPE_INCOMPATIBLE` | The directive type does not fit the copy target. |
| `METHOD_NOT_REGISTERED` | The copy target method is not registered. Register it as a separate operation first. |
| `UNSUPPORTED_REPRESENTATION` | Ferry cannot parse or rewrite this content safely. |
| `CONTENT_ERROR` | Source content could not be read as text or scanned. |
| `PUBLISH_REFUSED` | The report service found nothing to publish in the bundle. |
| `HISTORY_FLAT_BUNDLE` | The history version has a layout that cannot be restored by this operation. |
| `STYLE_COPY_CONFLICT` | A report style copy would overwrite existing rows. |
| `REFERENCE_UNAVAILABLE` | A listed assembly or payload returned no content. |
| `OPERATION_CLOSED` | A Sandbox metadata operation is already closed. |
| `REPORT_INCOMPLETE` | A content report was interrupted during admission. Keep the report ID. |
| `REPORT_CLOSED` | A content report is closed or closing. |

## Local helper codes

The content, evidence and package helpers in the SDK return these codes without calling a Function.
Nothing changed on the server.

| Code | Meaning |
|---|---|
| `INVALID_CONTENT` | Content does not follow the declared schema. |
| `PARSE_FAILURE` | Content is not valid JSON or XML. |
| `UNSUPPORTED_FORMAT` | The format is refused, for example XML with DTD or entity declarations. |
| `LOSSY_VALUE` | A number cannot be represented exactly. |
| `INVALID_SOURCE` | An explicit evidence source is missing. |
| `CODEC_UNAVAILABLE` | The runtime lacks a needed parser, such as an XML DOM parser. |
| `BUNDLE_FAILED` | A host bundle helper failed. Check `uncertain` and read the bundle status. |
| `LOCAL_FAILURE` | A local package helper failed. |
| `REPORT_DRIVER_FAILED` | A content report driver failed. |

## Codes that are not errors

Some values look like codes but are results:

- `transfers.reconcile` returns `status` values `complete`, `notCommitted` and `unknown`.
- Capture receipts report `stopReason` values such as `maxRows` and `cancelled`.

Read the [SDK reference](SDK-REFERENCE.md) for those result shapes.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
