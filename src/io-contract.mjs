import { sha256 } from './sha256.mjs';

export const ioContractVersion = 1;
export const ioCollections = Object.freeze({
  ioOperations: ['operation', 'route'],
  ioPolicies: ['operation', 'policyKind', 'value'],
  ioConditions: ['operation', 'tokenKind', 'enforcementPoint'],
  ioMetadata: ['field'],
  ioRelations: ['relation', 'evidenceKind']
});

// Typed, length-delimited UTF-8 records preserve null/absence and case. Object
// fields use ordinal UTF-16 ordering; arrays retain order; -0 normalizes to 0.
export function canonicalIntent(value) {
  const encoder = new TextEncoder();
  const record = (tag, text) => `${tag}${encoder.encode(text).length}:${text}`;
  const visit = item => {
    if (item === null) return 'n0:';
    if (typeof item === 'string') return record('s', item);
    if (typeof item === 'boolean') return item ? 'b1:1' : 'b1:0';
    if (typeof item === 'number') {
      if (!Number.isFinite(item) || Number.isInteger(item) && !Number.isSafeInteger(item))
        throw new TypeError('I/O facts require exactly representable numbers');
      if (Number.isInteger(item)) return record('d', String(item));
      const bytes = new Uint8Array(8);
      new DataView(bytes.buffer).setFloat64(0, item, false);
      return record('f', [...bytes].map(byte => byte.toString(16).padStart(2, '0')).join(''));
    }
    if (Array.isArray(item)) return record('a', item.map(visit).join(''));
    if (item && Object.getPrototypeOf(item) === Object.prototype)
      return record('o', Object.keys(item).sort().map(key => visit(key) + visit(item[key])).join(''));
    throw new TypeError('I/O facts must contain only typed JSON values');
  };
  return encoder.encode(visit(value));
}
export const intentDigest = value => sha256(canonicalIntent(value));

export function validateIoDescriptor(descriptor) {
  if (descriptor.ioContractVersion === undefined) {
    if (Object.keys(ioCollections).some(name => descriptor[name]?.length))
      throw new TypeError('I/O semantics require a descriptor version');
    return descriptor;
  }
  if (descriptor.ioContractVersion !== ioContractVersion) throw new TypeError('Unsupported I/O descriptor version');
  for (const [collection, keys] of Object.entries(ioCollections)) {
    const rows = descriptor[collection];
    if (!Array.isArray(rows)) throw new TypeError(`Missing ${collection}`);
    const seen = new Set();
    for (const row of rows) {
      if (!row || typeof row !== 'object' || Array.isArray(row)) throw new TypeError(`Invalid ${collection} row`);
      for (const value of Object.values(row)) {
        if (value !== null && !['string', 'boolean', 'number'].includes(typeof value))
          throw new TypeError(`Non-scalar ${collection} cell`);
        canonicalIntent(value);
      }
      if (keys.some(key => typeof row[key] !== 'string' || !row[key])) throw new TypeError(`Missing ${collection} identity`);
      const id = intentDigest(keys.map(key => row[key]));
      if (seen.has(id)) throw new TypeError(`Duplicate ${collection} identity`);
      seen.add(id);
      if ('support' in row && !['supported', 'unavailable', 'unknown'].includes(row.support))
        throw new TypeError(`Invalid ${collection} support`);
      if ('atomic' in row && row.atomic !== null && typeof row.atomic !== 'boolean')
        throw new TypeError('Atomic must be boolean or null');
    }
  }
  return descriptor;
}
