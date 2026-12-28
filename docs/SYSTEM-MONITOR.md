# SystemMonitor

SystemMonitor gives an application the background work of Epicor Kinetic.
It covers running and finished tasks, the log of each task, scheduled (recurring) tasks, report outputs and running BAQ reports.
Report outputs are ordinary Ferry files.
They download through the normal verified, resumable Ferry reads.
An application can use Ferry as its report back end: submit, watch, download and tidy up.
The SDK entry point is `ferry.systemMonitor`.

The address is `FerrySystemMonitor/FerryPlugin_SystemMonitor`.

## When to use it

- **Run a report and get the file.** Submit a BAQ report, follow its task, and download the output when it is ready.
- **Show progress and failures.** Kinetic shows a "Report Submitted" toast and nothing else. `tasks.list` and `task.get` show status, progress and the reason a task failed.
- **Watch cheaply.** `changes.check` asks one exact question per kind ("is anything newer than revision N?"). It does not download the whole monitor.
- **Administer.** A security manager can see and manage the tasks, schedules and outputs of every user.
- **Tidy up.** Cancel a running task, remove a recurring schedule, or delete an output.

## Operations

| Operation | Effect | What it does |
|---|---|---|
| `schema.describe` | read | Describes the provider, its operations and the recorded clock offset |
| `changes.check` | read | Returns the newest task and report revisions in scope, and whether each is newer than the revisions you pass. Call it first without revisions to get a baseline |
| `tasks.list` | read | One page of tasks, newest first. `state` is `active`, `history` or `all`, and `pageSize` is required. Optional filters are `from` and `to` (start time), `status` and `taskType`. Follow `nextCursor` |
| `task.get` | read | One task, plus `failure`: why it failed, if known |
| `task.log` | read | One page of a task log in entry order. Pass `afterEntry` from `nextAfterEntry` for the next page. `errorsOnly` limits it to error entries |
| `task.cancel` | nativeMutation | Asks the native service to cancel a running task. Needs `expectedRevision` |
| `schedules.list` | read | Scheduled task definitions, soonest next run first |
| `schedule.remove` | nativeMutation | Removes one scheduled task definition. Needs `expectedRevision`. `userId` names another owner |
| `reports.parameters` | read | The options, styles and defaults of a BAQ report |
| `reports.submit` | execution | Runs a BAQ report once, now: generate it, or print it on a server printer |
| `reports.status` | read | The state and task of a submission |
| `reports.close` | ownedState | Releases the Ferry record of a submission |
| `printers.list` | read | The SSRS server printers the caller can use |
| `list`, `stat` | read | Report outputs as files, newest first. `location: { sysTaskNum }` limits the list to the outputs of one task. `nameContains` filters by description |
| `delete` | nativeMutation | Deletes one output. Pass `expectedRevision` to refuse the delete if the output changed |
| `read.begin` | ownedState | Freezes one report output as a snapshot |
| `read`, `read.acquire`, `read.status` | read | Reads snapshot ranges and snapshot state. Use `ferry.download` rather than calling these yourself |
| `read.close` | ownedState | Releases a snapshot |

## Scope: whose work you see

Every call runs as the signed-in user.
By default SystemMonitor returns and changes only the rows of that user in the current company.

A **security manager** can widen that.
Pass `userId` for one other user, or `allUsers: true` for every user in the current company.
Passing both is `INVALID_REQUEST`.
Listings accept these: `tasks.list`, `schedules.list`, `changes.check`, and output `list` through its location.
A security manager can also read, cancel, remove or delete the task, schedule or output of another user by its exact identity.

Ferry decides who is a security manager from the native user record itself.
It reads the `SecurityMgr` flag on the own user record of the caller, through `UserFileSvc.GetUserFile`.
It reads the flag only when a wider scope or the row of another user is actually asked for.
It reads it at most once per request.

- An ordinary user who asks for `userId` or `allUsers` gets `ACCESS_DENIED`.
- An ordinary user who names the task, schedule or output of another user sees it reported as absent (`NOT_FOUND`, `exists: false` or `deleted: false`).
- Rows from another company are never returned, even with `allUsers`.

Native rows are checked after the native service returns them.
If a native read returns a row outside the selected scope, the call fails with `ACCESS_DENIED`.
The row is not passed on.

## Tasks

A task is identified by its `sysTaskNum`.
Task numbers, schedule numbers and revisions are 64-bit, so they travel as decimal text (`"2655128"`).
The SDK also accepts a safe JavaScript integer or a `bigint`.
A whole-valued JSON number is accepted too, even when it arrives as a double.

Each task returns the native `status` text unchanged.
It also returns an `outcome` read from that text.
The outcome is `running`, `pending`, `completed`, `completedWithErrors`, `failed` or `cancelled`.
It is `unknown` for text that Ferry does not recognize.
`history` is the native flag for "has ended".
Use `history`, not `outcome`, to decide whether a task is still active.
`isTaskActive` in the SDK does this.
`submitUser` says whose task it is.

A task view has `sysTaskNum`, `submitUser`, `description`, `taskType`, `status`, `outcome`, `history`, `progressPercent` and `activity`.
It continues with `startedOn`, `endedOn`, `lastActivityOn`, `recordedDurationMs`, `note`, `runProcedure` and `initiatorSource`.
It also has `agentId`, `agentSchedNum`, `agentTaskNum`, `processId`, `hostServerId`, `isSystemTask`, `errorMessage`, `revision` and `sysRowId`.

`recordedDurationMs` is the difference between the recorded start and end of the task.
Both come from the same row and clock.
The native service stores them with no zone.
So timestamps are returned as recorded calendar text without a zone, for example `2026-11-01T18:40:53.867`.
Date filters use the same form and refuse a zone.

To show those times to a person, read `recordedClockOffsetMinutes` in `describe`.
It is the offset from UTC of the clock the times were recorded on, in minutes.
It is `0`.
Kinetic stamps tasks, their log entries, schedules and reports in UTC, whatever the zone of the server.
A server whose own zone and database clock are Central still stamps its tasks in UTC.
So do not work the offset out from the zone of the server.
The text itself and the filters stay as they are.
Windows servers with other settings have not been measured.

### Why a task failed

The native service often marks a task `ERROR` and leaves its error message empty.
The reason is then only in the task log.
For example, a scheduled Function task can fail on every run this way.
The task says only `ERROR`, and the log says a shared library dependency is missing.
`task.get` returns `failure` from the error message when there is one.
Otherwise it uses the newest error entry in the log.
It says which, with `source: "errorMessage"` or `"taskLog"`, and `entryNum`.
Native line separators in error messages become ordinary line breaks.

### Task logs

`task.log` pages by entry number, not by page number.
A running task adds entries at the end, so a page you already read never shifts.
Messages are returned in full.

### Canceling

Canceling is a request.
The running task sees it and stops, or finishes first.
`task.cancel` refuses an ended task with `CONFLICT`.
It also refuses with `CONFLICT` if the task changed since you read it.
Read `revision` from `task.get` or `tasks.list` and pass it as `expectedRevision`.
After the request, the provider reads the task again and returns it.

If the call fails after the native service was asked, the result is `OPERATION_UNCERTAIN`.
Read the task with `task.get` before you decide anything.
Do not send the cancel again blindly.

## Running BAQ reports

`reports.submit` runs any SSRS BAQ report by its report ID, through the generic native BAQ Report service.
Other report types (Erp and Ice reports built on report data definitions) each have their own service.
Ferry cannot call those by name without reflection, so they are not offered.
Crystal BAQ reports render on the client and are refused with `UNSUPPORTED_OPERATION`.

1. Call `reports.parameters` with the report ID. It returns the report header and its **options**. Each option has a `seq`, label, data type, format and default. It also returns the report **styles** and defaults.
2. Choose a `submissionId` (a UUID) and **store it before you submit**.
3. Call `reports.submit` with the submission ID, report ID and `action` (`generate`, the default, or `print`).
4. Add an optional `format`: `PDF` (the default), `Excel`, `Word`, `CSV` or `XML`. You can also pass `styleNum`, `title` and `archiveCode`.
5. Pass option values as `{ seq, value }`. The SDK takes `{ [seq]: value }`. Values travel as text.
6. Follow the returned task (see below), then list and download the outputs of the task.

An unknown option `seq`, style or format is refused with `INVALID_REQUEST`.
When the default style is 0, Ferry uses the lowest style.

```javascript
const monitor = ferry.systemMonitor;
const submissionId = crypto.randomUUID();
await saveSomewhereDurable(submissionId);              // before submitting
let receipt = await monitor.submitReport({ submissionId, reportId: 'SalesRpt', format: 'PDF', options: { 2: 'ACME' } });
if (!receipt.ok && !receipt.error.uncertain) return receipt;
// Calling again with the same ID never submits again; it reports the same submission.
while (!receipt.ok || !receipt.value.task?.history) {
  await delay(2000);                                   // the application chooses the cadence
  receipt = await monitor.submissionStatus(submissionId);
  if (!receipt.ok) return receipt;
}
const files = await ferry.files.list({ ...monitor.outputsLocation(receipt.value.task.sysTaskNum), pageSize: 10 });
```

### How a submission is tracked

The native task agent creates the task **after** the submitting request returns.
A read in the same request does not see it.
So Ferry cannot hand back the task at once.
It must not rely on seeing the task to avoid submitting twice.
Instead:

- Before it asks the native service, Ferry writes a record of the submission in the Sandbox `UserData` folder of the caller. The record holds the facts and the `submissionId`. The write is create-only, so two simultaneous first calls cannot both submit.
- The task carries the note `Ferry:<submissionId>` (the native "User Description"). Ferry finds the task by that note.
- The receipt `state` is `visible` (the task exists, in `task`) or `queued` (accepted, but the agent has not created the task yet). It is `uncertain` when the service was asked but its answer was lost.
- Calling `reports.submit` again with the same ID and the same facts returns the receipt and **never submits again**. The same ID with different facts is `CONFLICT`.
- `reports.status` reports the same receipt. It returns `NOT_FOUND` when there is no record and no task with the note.
- `reports.close` deletes only the Ferry record. It does not touch the task or its output.

The receipt has `submissionId`, `replayed`, `note`, `phase` (`submitting` or `submitted`), `state`, `facts` and `task` (or null).

If `reports.submit` fails with `OPERATION_UNCERTAIN`, the report may or may not be running.
Call it again with the same ID, or call `reports.status`, until the task appears.

### Printing

`action: 'print'` prints on the server through SSRS.
`printers.list` returns the server printers (`SRSPrinter`) the caller can see.
Each has `printerId`, `description`, `networkPath`, `landscape` and `paperSize`.
Pass `printer: { printerId, copies? }`.
Ferry sends the native printer name and the copies in the native printer-settings format.
Page settings stay the defaults of the printer.
A printer that is not an SSRS printer, or is missing, returns `NOT_FOUND`.
Client printing (the Edge Agent), e-mail and fax delivery are not offered.

**Server printing is not tested.**
Test it against a printer you can safely print to before you rely on it.

## Scheduled tasks

`schedules.list` returns recurring task definitions.
Each has a description, schedule, next run, and the program that holds its parameters.
It reads them through the native System Monitor service, which carries no credentials.
The native task agent record carries the run-as user and encrypted password of the agent.
So Ferry never reads that record.

A schedule is identified by `agentId`, `agentSchedNum` and `agentTaskNum`.
`schedule.remove` sends only the one selected definition, marked for deletion.
It then lists the schedules again.
If the definition is still there, the result is `OPERATION_UNCERTAIN`.
Removing a definition stops future runs.
It does not cancel a run that already started.

Ferry submissions run once, now.
Creating a recurring schedule is not offered.

## Report outputs

Each output is a file with location `{ reportId }`, the exact row ID of the output.
Its file name is built from the description, the task number and the render format.
An example is `Stock Status-2655128.pdf`.
Characters that are not allowed in file names become `_`.

| Metadata | Meaning |
|---|---|
| `revision` | The native row revision, as decimal text |
| `createdAt`, `modifiedAt` | When the output was created and last acted on (recorded calendar text) |
| `createdBy` | The user the output belongs to |
| `provider.sysTaskNum` | The task that produced it |
| `provider.renderFormat` | The native render format (`PDF`, `Excel`, `CSV`, …) |
| `provider.available` | `true` when the bytes are stored in the database, so Ferry can read them |
| `provider.purgeOn` | When the native service will purge it |
| `provider.lastAction`, `provider.status`, `provider.workstationId` | The native delivery fields, unchanged |

The content type comes from the render format in a listing.
When the output is read, Ferry also checks the first bytes and reports what it found.
It recognizes PDF, ZIP-based Office files and older Office files.

Ferry can read only outputs stored in the database (`available: true`).
An older output kept as a file on a server share is listed but refused with `REPRESENTATION_UNAVAILABLE`.
An output with no stored bytes yet, or no longer, is `REPORT_UNAVAILABLE`.
Recipients, e-mail body, fax, printer and page settings and design fields are never returned.

Outputs are listed by user, not by workstation.
Kinetic shows a preview only on the workstation that asked for it.
SystemMonitor lists every output in scope, whichever client submitted it.

### Deleting an output

`delete` removes the exact output, using the exact native key of the row just read.
It then reads the output back.
Pass `expectedRevision` (from `stat` or the listing) to refuse the delete if the output changed.
Deleting an output that is not there, or not visible to the caller, returns `deleted: false`.
If the native service accepted the delete but the output is still there, the result is `OPERATION_UNCERTAIN`.

## Watching for changes

```javascript
let seen = await monitor.changes();           // baseline, nothing reported as changed
// later, at a cadence the application chooses:
const now = await monitor.changes({ taskRevision: seen.value.taskRevision, reportRevision: seen.value.reportRevision });
if (now.ok && now.value.tasksChanged) refreshTasks();
if (now.ok) seen = now;
```

Each check reads at most one task row and one output row.
It reports added and changed rows.
It does not report deleted or purged rows, because a deletion leaves no newer revision.
An omitted revision reports `false` for that kind.
A security manager can pass `allUsers: true` to watch the whole company.
Ferry sets no polling interval, so choose one that suits the application.

A Ferry call is an ordinary server request.
Unlike the native monitor polling, it counts as activity for the idle timeout of the session.

## In a file browser

SystemMonitor describes its own place for a file browser in a [browse section](BROWSE.md).
The place is in the "Monitoring" group of the browser.
It shows running tasks, task history by day, scheduled tasks and report outputs.
A security manager also sees Everyone.
The section uses only operations that SystemMonitor declares, so the browser knows which ones change something.
Canceling a task and removing a schedule each ask first, in their own words.
Both send the current revision of the row.
The browser refuses either one if the row has no revision, rather than sending it unguarded.

## How this differs from the native System Monitor

| Native monitor | SystemMonitor |
|---|---|
| Kinetic polls its full lists of reports, tasks and logs about twice a minute, on every page | `changes.check` reads one row per kind. Lists are paged and filtered on the server |
| The classic change check filters reports by workstation and can report false changes | Revisions are compared exactly and filtered by user |
| Previews reach only the workstation that asked (`web_<user>`, or machine and session) | Outputs are listed by user, and any client can get them |
| "Display all tasks" is a client toggle over an unpaged read | All-users scope is checked against the own security-manager flag of the caller, and paged |
| A submitted report gives a toast and no task number | A submission gives a durable ID that finds its task, and never runs twice |
| A failed task often shows only `ERROR` | `task.get` returns the reason from the log |
| Task numbers are 64-bit numbers in JSON | Decimal text, so JavaScript never rounds them |
| Logs page by page number | Logs page by entry number, so appended entries never shift a page |
| Report bytes are one array, held in memory by the browser | One server snapshot, read in verified ranges |
| Status text in mixed spellings, compared ad hoc | Raw status kept, with one documented, case-insensitive outcome |

## Permissions

Every call runs as the caller, and native service security still applies.
Snapshots and submission records are stored in the Sandbox `UserData` folder of the caller.
A snapshot stays readable only while the output still exists and is visible to the caller.
After the output is deleted or purged, reads are refused with `ACCESS_DENIED`.
`read.close` still releases the snapshot.

## Interruptions and cleanup

Snapshots and submissions use UUIDs chosen by the caller.
If `read.begin` is interrupted after it started, the same snapshot ID is not used again.
Reading it gives `CAPTURE_INCOMPLETE`, so close it and use a new ID.
A closed snapshot gives `CAPTURE_CLOSED`.
`ferry.download` does this bookkeeping.
Close snapshots when done.
Close submission records once you no longer need to reconcile them.

## Errors

The provider returns `INVALID_REQUEST`, `NOT_FOUND`, `CONFLICT`, `ACCESS_DENIED`, `OPERATION_UNCERTAIN` and `UNSUPPORTED_OPERATION`.
It also returns `REPRESENTATION_UNAVAILABLE`, `REPORT_UNAVAILABLE`, `CAPTURE_INCOMPLETE`, `CAPTURE_CLOSED`, `INTEGRITY` and `NATIVE_REPRESENTATION`.
Follow the [recovery guide](RECOVERY.md) after an uncertain outcome.

## Limits

Ferry sets no row, page or size limit.
Page sizes are positive 32-bit numbers, as native paging is.
`GetReportBytes` returns a whole output as one array.
So the first read of a large output holds it in server memory once.
Later reads use bounded ranges from the snapshot.
Outputs are tested up to about 11.7 MB, and larger sizes are not tested.

## Installation and releases

SystemMonitor is built **unpublished** for every supported release.
It has service references to `ICE:BO:SysMonitor`, `ICE:BO:SysMonitorTasks`, `ICE:BO:SysTaskLog` and `ICE:BO:ReportMonitor`.
It also references `ICE:BO:UserFile`, `ICE:BO:DynamicReport`, `ICE:Rpt:BAQReport`, `ICE:BO:SysPrinter` and Newtonsoft.Json.
There are no table references and no direct database access.
On Kinetic 2024.2 the task row has no `HostServerID`, so `hostServerId` is null.
That release is tested for compile, discovery and read-only use only.
The published Ferry host finds and dispatches SystemMonitor while it stays unpublished.
See [Installation](INSTALL.md).

## What is tested

- **Local:** composed checks against the real native contract types, and SDK tests. The fixtures reproduce the native behaviors below.
- **Native behaviors:** asynchronous task creation, `GetBySysRowID` raising for an absent row, and integers delivered as doubles.
- **Kinetic 2026.100, as the library owner and a security manager:** install with no compile errors or warnings, and an independent export readback.
- **Reads:** `schema.describe`, `changes.check`, `tasks.list` with cursor paging, `task.get`, `task.log` paging, `schedules.list`, and all-users and other-user scope.
- **Other-user outputs:** a snapshot, range read and close of the output of another user (read-only).
- **Submission:** repeated submissions of a test report. Replays return the same task without a second submission, and a replay with other facts is `CONFLICT`.
- **Delete:** a stale revision is refused, deleted outputs read back absent, and a repeat delete returns `deleted: false`.
- **Schedule removal:** on a test schedule, a stale revision is refused, removal reads back absent, and a neighbor schedule is unchanged.
- **Cancel:** only the refusal of an ended task is tested.
- **Not tested:** a successful `task.cancel`, server printing and an ordinary caller at runtime.
- **Also not tested:** report options at runtime (local checks cover them), Kinetic 2025.2 at runtime, and outputs above about 11.7 MB.

## Example

```javascript
const monitor = ferry.systemMonitor;
const submissionId = crypto.randomUUID(); // store this before submitting
let receipt = await monitor.submitReport({ submissionId, reportId: 'ExampleBaqReport', format: 'PDF' });
while (!receipt.ok || !receipt.value.task?.history) {
  if (!receipt.ok && !receipt.error.uncertain) throw Object.assign(new Error(receipt.error.message), receipt.error);
  await new Promise(resolve => setTimeout(resolve, 2000));
  receipt = await monitor.submissionStatus(submissionId);
}
const outputs = await ferry.files.list({ ...monitor.outputsLocation(receipt.value.task.sysTaskNum), pageSize: 10 });
```

See all [providers](PROVIDERS.md).

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
