// SystemMonitor owns native task, schedule, report-output and BAQ report submission semantics; this facade
// supplies typed arguments, exact Int64 identities and complete-paging helpers. Operations see the caller's
// own rows in the current company unless a security manager selects { userId } or { allUsers: true }.
// Report outputs are ordinary Ferry files: use location() with ferry.download or ferry.files.* to read,
// stat or delete them.
const provider = 'FerrySystemMonitor/FerryPlugin_SystemMonitor';
const states = ['active', 'history', 'all'];
const formats = ['PDF', 'Excel', 'Word', 'CSV', 'XML'];
const uuid = /^[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}$/i;
// The scope selector shared by listings: omitted (the caller), one exact userId, or allUsers.
const scopeArgs = ({ userId, allUsers } = {}) => {
  if (userId !== undefined && (typeof userId !== 'string' || !userId)) throw new TypeError('userId is an exact user ID');
  if (allUsers !== undefined && typeof allUsers !== 'boolean') throw new TypeError('allUsers is true or false');
  if (userId !== undefined && allUsers) throw new TypeError('Choose userId or allUsers, not both');
  return { ...(userId === undefined ? {} : { userId }), ...(allUsers ? { allUsers } : {}) };
};
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const requireText = (name, value) => { if (typeof value !== 'string' || !value) throw new TypeError(`An exact ${name} is required`); return value; };
const requirePageSize = value => { if (!Number.isSafeInteger(value) || value < 1) throw new TypeError('An explicit positive pageSize is required'); return value; };
// Int64 identities travel as decimal text. A safe integer is accepted and converted without loss.
const int64Text = (name, value) => {
  if (Number.isSafeInteger(value) && value > 0) return String(value);
  if (typeof value === 'bigint' && value > 0n) return value.toString();
  if (typeof value === 'string' && /^[1-9][0-9]{0,18}$/.test(value)) return value;
  throw new TypeError(`${name} is a positive Int64 as decimal text or a safe integer`);
};
const defined = values => Object.fromEntries(Object.entries(values).filter(([, value]) => value !== undefined));

export function createSystemMonitor({ ferry, address = provider }) {
  if (typeof ferry?.pluginCall !== 'function') throw new TypeError('A Ferry SDK with generic pluginCall is required');
  let discovery;
  const call = async (operation, args = {}, signal) => {
    args = structuredClone(args);
    if (ferry.plugins?.list) {
      discovery ??= ferry.plugins.list();
      const found = await discovery;
      if (!found.ok) { discovery = undefined; return found; }
      if (!found.value.plugins?.[address]) return { ok: false, error: { code: 'PLUGIN_UNAVAILABLE', message: 'SystemMonitor is not callable in this native context.', retryable: false, uncertain: false } };
    }
    const result = await ferry.pluginCall(address, operation, args, signal);
    if (!result.ok) return result;
    return { ok: true, value: result.value?.result ?? result.value };
  };
  // Follows one selection's pages; refuses a continuation that does not advance.
  const all = async (fetch, collect, next, argument) => {
    const items = [], seen = new Set(); let position;
    do {
      const page = await fetch(position); if (!page.ok) return page;
      items.push(...(collect(page.value) ?? [])); position = next(page.value) ?? undefined;
      if (position !== undefined && seen.has(String(position))) return { ok: false, error: { code: 'INTEGRITY', message: `Native ${argument} paging did not advance`, retryable: false, uncertain: false } };
      if (position !== undefined) seen.add(String(position));
    } while (position !== undefined);
    return { ok: true, value: items };
  };
  const taskArgs = ({ state, pageSize, cursor, from, to, status, taskType, userId, allUsers } = {}) => {
    if (!states.includes(state)) throw new TypeError(`state must be one of ${states.join(', ')}`);
    return { state, pageSize: requirePageSize(pageSize), ...defined({ cursor, from, to, status, taskType }), ...scopeArgs({ userId, allUsers }) };
  };
  let api;
  return api = Object.freeze({
    address, raw: call,
    describe: signal => call('schema.describe', {}, signal),
    // Exact one-row probes. Omit a revision for a baseline; then pass back the returned revisions.
    // Added and changed rows are detected; purged or deleted rows are not.
    changes: ({ taskRevision, reportRevision, userId, allUsers } = {}, signal) => call('changes.check', { ...defined({
      taskRevision: taskRevision === undefined || taskRevision === null ? undefined : String(taskRevision),
      reportRevision: reportRevision === undefined || reportRevision === null ? undefined : String(reportRevision) }), ...scopeArgs({ userId, allUsers }) }, signal),
    tasks: (args, signal) => call('tasks.list', taskArgs(args), signal),
    tasksAll: async (args, signal) => {
      const { cursor: _ignored, ...first } = args ?? {};
      const listed = await all(cursor => api.tasks({ ...first, ...(cursor === undefined ? {} : { cursor }) }, signal), value => value.tasks, value => value.nextCursor, 'task');
      return listed.ok ? { ok: true, value: { tasks: listed.value, complete: true, consistency: 'separate native pages; tasks can move between pages while new tasks are added' } } : listed;
    },
    // The task plus its failure reason, taken from the task log when Epicor left ErrorMsg empty.
    task: (sysTaskNum, signal) => call('task.get', { sysTaskNum: int64Text('sysTaskNum', sysTaskNum) }, signal),
    log: ({ sysTaskNum, pageSize, afterEntry, errorsOnly } = {}, signal) => {
      if (afterEntry !== undefined && (!Number.isSafeInteger(afterEntry) || afterEntry < 0)) throw new TypeError('afterEntry is a nonnegative entry number');
      if (errorsOnly !== undefined && typeof errorsOnly !== 'boolean') throw new TypeError('errorsOnly is true or false');
      return call('task.log', { sysTaskNum: int64Text('sysTaskNum', sysTaskNum), pageSize: requirePageSize(pageSize), ...defined({ afterEntry, errorsOnly }) }, signal);
    },
    logAll: async (args, signal) => {
      const { afterEntry: start, ...rest } = args ?? {};
      const listed = await all(after => api.log({ ...rest, ...(after === undefined ? (start === undefined ? {} : { afterEntry: start }) : { afterEntry: after }) }, signal), value => value.entries, value => value.nextAfterEntry, 'log');
      return listed.ok ? { ok: true, value: { entries: listed.value, complete: true, consistency: 'keyset by EntryNum; a running task can append later entries' } } : listed;
    },
    // A cancel request for the caller's own running task, guarded by the revision last read.
    // An uncertain outcome is reconciled by reading the task again, never by repeating blindly.
    cancel: ({ sysTaskNum, expectedRevision } = {}, signal) => call('task.cancel', { sysTaskNum: int64Text('sysTaskNum', sysTaskNum), expectedRevision: requireText('expectedRevision', expectedRevision) }, signal),
    schedules: (scope, signal) => call('schedules.list', scopeArgs(scope), signal),
    // userId names another owner's schedule (security managers only).
    removeSchedule: ({ agentId, agentSchedNum, agentTaskNum, expectedRevision, userId } = {}, signal) => {
      if (!Number.isSafeInteger(agentTaskNum) || agentTaskNum < 1) throw new TypeError('agentTaskNum is a positive integer');
      return call('schedule.remove', { agentId: requireText('agentId', agentId), agentSchedNum: int64Text('agentSchedNum', agentSchedNum), agentTaskNum,
        expectedRevision: requireText('expectedRevision', expectedRevision), ...scopeArgs({ userId }) }, signal);
    },
    // A BAQ report's options (by seq), styles and defaults, for building a submission.
    reportParameters: (reportId, signal) => call('reports.parameters', { reportId: requireText('reportId', reportId) }, signal),
    // Runs a BAQ report once, now. Persist submissionId first: repeating it never submits again. It returns
    // the task that already carries it, so an uncertain reply is reconciled by calling again with the same ID.
    submitReport: ({ submissionId, reportId, action = 'generate', format, styleNum, title, archiveCode, options = {}, printer } = {}, signal) => {
      if (typeof submissionId !== 'string' || !uuid.test(submissionId)) throw new TypeError('submissionId is a UUID the caller persists before submitting');
      if (!['generate', 'print'].includes(action)) throw new TypeError("action is 'generate' or 'print'");
      if (format !== undefined && !formats.includes(format)) throw new TypeError(`format is one of ${formats.join(', ')}`);
      if (action === 'print' && !record(printer)) throw new TypeError('Printing needs printer { printerId, copies? }');
      if (action !== 'print' && printer !== undefined) throw new TypeError('A printer applies only to the print action');
      if (!record(options)) throw new TypeError('options maps option seq to value');
      const optionRows = Object.entries(options).map(([seq, value]) => {
        if (!/^-?[0-9]+$/.test(seq)) throw new TypeError('Option keys are seq numbers from reportParameters');
        return { seq: Number(seq), value: value === null || value === undefined ? null : value instanceof Date ? value.toISOString() : String(value) };
      });
      for (const [name, value] of [['styleNum', styleNum], ['archiveCode', archiveCode]])
        if (value !== undefined && (!Number.isSafeInteger(value) || value < 0)) throw new TypeError(`${name} is a nonnegative integer`);
      return call('reports.submit', { submissionId, reportId: requireText('reportId', reportId), action, ...defined({ format, styleNum, title, archiveCode }),
        ...(optionRows.length ? { options: optionRows } : {}), ...(printer ? { printer: { printerId: requireText('printerId', printer.printerId), ...defined({ copies: printer.copies }) } } : {}) }, signal);
    },
    // A submission's phase and task (null until the agent creates it); close releases only Ferry's record.
    submissionStatus: (submissionId, signal) => call('reports.status', { submissionId: requireText('submissionId', submissionId) }, signal),
    closeSubmission: (submissionId, signal) => call('reports.close', { submissionId: requireText('submissionId', submissionId) }, signal),
    printers: ({ pageSize, cursor } = {}, signal) => call('printers.list', { pageSize: requirePageSize(pageSize), ...defined({ cursor }) }, signal),
    // File locations for ferry.download and ferry.files: one output, or a listing of outputs.
    location: reportId => ({ plugin: address, location: { reportId: requireText('reportId', reportId) } }),
    outputsLocation: (sysTaskNum, scope) => ({ plugin: address, location: { ...(sysTaskNum === undefined ? {} : { sysTaskNum: int64Text('sysTaskNum', sysTaskNum) }), ...scopeArgs(scope) } }),
    states, formats
  });
}

// Native History, not the outcome text, says whether a task has ended; an unrecognised status can still be active.
export const isTaskActive = task => Boolean(record(task) && task.history === false);
