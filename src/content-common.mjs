// Helpers shared by the Efx and BPM content tools (efx-content.mjs, bpm-content.mjs).

export const own = (value, key) => Object.prototype.hasOwnProperty.call(value ?? {}, key);
const lower = name => name[0].toLowerCase() + name.slice(1);
// Native field names may arrive PascalCase or camelCase; read either spelling.
export const nativeField = (value, name) => own(value, name) ? value[name] : value?.[lower(name)];
export const rows = (definition, table) => nativeField(definition, table) ?? [];
export const required = (ok, message) => { if (!ok) throw new TypeError(message); };
export const now = () => new Date().toISOString();
export const emit = (callback, value) => { if (callback) callback(structuredClone(value)); };
export const errorRecord = error => ({ code: error.code ?? 'CONTENT_ERROR', message: error.message ?? String(error), ...error });

export function position(text, offset) {
  const lines = text.slice(0, offset).split(/\r\n|\r|\n/);
  return { offset, line: lines.length, column: lines.at(-1).length + 1, coordinateUnits: 'UTF-16 code units; offset zero-based; line/column one-based' };
}

// Escapes a value for one Markdown table cell.
export const markdownCell = value => String(value ?? 'unknown').replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;')
  .replaceAll('|', '&#124;').replace(/[\r\n]/g, '<br>').replace(/([\\`*_\[\]])/g, '\\$1');

// Recognizes `EfxLib.<library>.<function>(` at token i, also as `this.EfxLib...`.
// Returns null when the tokens there are not such a call. CallLib.Call/Packed/Rest/RestNamed
// resolve their target only from two standalone string literals; CallLib.Get stays unresolved.
export function efxLibCall(tokens, i) {
  const group = tokens.slice(i, i + 6);
  if (group.length < 6 || group[0].kind !== 'identifier' || group[0].value !== 'EfxLib' || group[1].value !== '.' || group[2].kind !== 'identifier' ||
    group[3].value !== '.' || group[4].kind !== 'identifier' || group[5].value !== '(') return null;
  if (tokens[i - 1]?.value === '.' && !(tokens[i - 2]?.value === 'this' && tokens[i - 2]?.kind === 'identifier')) return null;
  const library = group[2].value, fn = group[4].value;
  let to = { libraryId: library, functionId: fn }, kind = 'inferred-source-call', reason;
  if (library === 'CallLib' && fn === 'Get') {
    to = null; kind = 'unresolved-source-call'; reason = 'Acquired Call delegates can invoke targets not resolved by this lexical helper';
  }
  if (library === 'CallLib' && ['Call', 'Packed', 'Rest', 'RestNamed'].includes(fn)) {
    const a = tokens[i + 6], comma = tokens[i + 7], b = tokens[i + 8], after = tokens[i + 9];
    if (a?.kind === 'string' && comma?.value === ',' && b?.kind === 'string' && [',', ')'].includes(after?.value)) to = { libraryId: a.value, functionId: b.value };
    else { to = null; kind = 'unresolved-source-call'; reason = 'Target arguments are not two standalone string literals'; }
  }
  return { kind, to, reason, offset: group[0].offset };
}
