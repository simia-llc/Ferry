import { ioCollections, validateIoDescriptor } from './io-contract.mjs';
const camel = value => value ? value[0].toLowerCase() + value.slice(1) : value;
const pascal = value => value ? value[0].toUpperCase() + value.slice(1) : value;
const unsafe = new Set(['__proto__', 'prototype', 'constructor']);
const field = name => {
  if (typeof name !== 'string' || !name || name.includes('__') || unsafe.has(name))
    throw new TypeError('Invalid native dataset field name');
  return name;
};
const object = value => value && typeof value === 'object' && !Array.isArray(value);
const scalar = cell => {
  if (cell !== null && !['string', 'number', 'boolean'].includes(typeof cell)) throw new TypeError('Non-scalar native cell');
  if (typeof cell === 'number' && (!Number.isFinite(cell) || Number.isInteger(cell) && !Number.isSafeInteger(cell)))
    throw new TypeError('Lossy native number');
  return cell;
};
const unique = (target, name, value) => {
  if (Object.hasOwn(target, name)) throw new TypeError(`Duplicate native field or table: ${name}`);
  Object.defineProperty(target, name, { value, enumerable: true, configurable: true, writable: true });
};

export function requestDataSet(operation, args = {}) {
  if (!object(args)) throw new TypeError('Ferry arguments must be an object');
  const pluginOperation = ['plugin.call', 'stat', 'read', 'list', 'updateMetadata', 'delete'].includes(operation);
  if (pluginOperation && args.arguments != null) {
    if (!object(args.arguments)) throw new TypeError('Provider arguments must be an object');
    for (const name of Object.keys(args.arguments))
      if (['plugin', 'pluginoperation'].includes(name.toLowerCase()))
        throw new TypeError(`Reserved provider routing field: ${name}`);
  }
  const request = pluginOperation
    ? { plugin: args.plugin, ...(args.pluginOperation === undefined ? {} : { pluginOperation: args.pluginOperation }),
      ...(args.arguments ?? {}) }
    : args;
  const dataset = {};
  const collections = [];
  const add = (value, path) => {
    const row = {};
    const names = new Set();
    for (const [name, item] of Object.entries(value)) {
      field(name);
      if (item === undefined) continue;
      const normalized = pascal(name);
      if (names.has(normalized)) throw new TypeError(`Duplicate native field: ${normalized}`);
      names.add(normalized);
      const childPath = path === 'Request' ? pascal(name) : `${path}__${pascal(name)}`;
      if (childPath === 'CollectionTables') throw new TypeError('CollectionTables is reserved transport metadata');
      if (Array.isArray(item)) {
        collections.push({ Path: childPath });
        unique(dataset, childPath, item.map(entry => {
          if (!object(entry)) return { Value: scalar(entry) };
          const record = {};
          for (const [key, cell] of Object.entries(entry)) {
            field(key);
            if (cell !== undefined) unique(record, pascal(key), scalar(cell));
          }
          return record;
        }));
      } else if (object(item)) add(item, childPath);
      else unique(row, normalized, scalar(item));
    }
    unique(dataset, path, [row]);
  };
  add(request, 'Request');
  if (collections.length) dataset.CollectionTables = collections;
  return dataset;
}

function assign(target, path, value) {
  const parts = path.map(part => camel(field(part)));
  let current = target;
  for (const name of parts.slice(0, -1)) {
    if (Object.hasOwn(current, name) && !object(current[name])) throw new TypeError(`Conflicting native field path: ${name}`);
    if (!Object.hasOwn(current, name)) unique(current, name, {});
    current = current[name];
  }
  unique(current, parts.at(-1), value);
}
export function dataRow(row) {
  if (!object(row)) throw new TypeError('Invalid native dataset row');
  const value = {};
  for (const [column, cell] of Object.entries(row)) {
    assign(value, column.split('__'), scalar(cell));
  }
  return value;
}
const rows = (dataset, name) => {
  const table = dataset[name] ?? [];
  if (!Array.isArray(table)) throw new TypeError(`Invalid ${name} dataset table`);
  return table;
};
const arrayValues = table => table.map(row => {
  const value = dataRow(row);
  return Object.keys(row).length === 1 && Object.hasOwn(row, 'Value') ? value.value : value;
});

function descriptor(dataset, root, pluginId) {
  const selected = name => rows(dataset, name).filter(row => pluginId === undefined || row.PluginId === pluginId);
  const withoutPlugin = row => {
    const result = dataRow(row);
    delete result.pluginId;
    return result;
  };
  root.operations = selected('Operations').map(row => scalar(row.Value));
  root.operationEffects = selected('OperationEffects').map(withoutPlugin);
  for (const name of Object.keys(ioCollections)) root[name] = selected(pascal(name)).map(withoutPlugin);
  // A DataTable has a shared column set. Mixed discovery pads legacy rows with
  // DBNull/null when another provider advertises the additive I/O version.
  if (root.ioContractVersion === null) {
    if (Object.keys(ioCollections).some(name => root[name].length))
      throw new TypeError('I/O semantics require a descriptor version');
    delete root.ioContractVersion;
  }
  root.locationFields = selected('LocationFields').map(withoutPlugin);
  root.metadataFields = selected('MetadataFields').map(withoutPlugin);
  root.enums ??= {};
  root.capabilities ??= {};
  for (const [table, destination] of [['EnumValues', root.enums], ['CapabilityValues', root.capabilities]])
    for (const row of selected(table)) (destination[field(row.Field)] ??= []).push(scalar(row.Value));
  return validateIoDescriptor(root);
}

export function resultDataSet(operation, dataset, nextCursor = '', errorData = {}) {
  if (!object(dataset) || !object(errorData)) throw new TypeError('Invalid native Ferry dataset');
  if (rows(dataset, 'Result').length > 1) throw new TypeError('Multiple singular result records');
  let value = rows(dataset, 'Result').length ? dataRow(rows(dataset, 'Result')[0]) : {};
  if (operation === 'list') {
    value.files = rows(dataset, 'Files').map(dataRow);
    value.nextCursor = nextCursor || null;
  } else if (operation === 'stat' || operation === 'updateMetadata') {
    const files = rows(dataset, 'Files');
    if (files.length > 1) throw new TypeError('Stat returned multiple file records');
    if (files.length) value.file = dataRow(files[0]);
  } else if (Object.hasOwn(dataset, 'Plugins')) {
    value.plugins = {};
    for (const row of rows(dataset, 'Plugins')) {
      const plugin = dataRow(row), id = plugin.pluginId;
      if (typeof id !== 'string' || !id || Object.hasOwn(value.plugins, id))
        throw new TypeError('Invalid native plugin identity');
      delete plugin.pluginId;
      unique(value.plugins, id, descriptor(dataset, plugin, id));
    }
    for (const table of ['Operations', 'OperationEffects', 'LocationFields', 'MetadataFields', 'EnumValues',
      'CapabilityValues', ...Object.keys(ioCollections).map(pascal)])
      for (const row of rows(dataset, table)) {
        dataRow(row);
        if (typeof row.PluginId !== 'string' || !Object.hasOwn(value.plugins, row.PluginId))
          throw new TypeError(`Orphan native descriptor row: ${table}`);
      }
    value.errors = rows(errorData, 'DiscoveryErrors').map(dataRow);
  } else if (Object.hasOwn(value, 'contractVersion') && Object.hasOwn(dataset, 'Operations')) {
    value = descriptor(dataset, value);
  } else {
    for (const [name, table] of Object.entries(dataset)) {
      if (name === 'Result') continue;
      if (!Array.isArray(table)) throw new TypeError(`Invalid ${name} dataset table`);
      assign(value, name.split('__'), arrayValues(table));
    }
    if (nextCursor || Object.hasOwn(value, 'pageComplete') || operation === 'upload.cleanup.scan') value.nextCursor = nextCursor || null;
  }
  if (Array.isArray(value.metadataOutcomes)) for (const outcome of value.metadataOutcomes) {
    if (outcome.valueType === undefined || outcome.valueType === null) continue;
    const kind = outcome.valueType;
    if (!['null', 'string', 'boolean', 'number'].includes(kind)) throw new TypeError('Invalid metadata outcome value type');
    const observed = kind === 'null' ? null : outcome[`${kind}Value`];
    if (kind !== 'null' && typeof observed !== kind) throw new TypeError('Metadata outcome scalar discriminator mismatch');
    outcome.observedValue = observed;
  }
  const restoreDifferences = current => {
    if (!object(current)) return;
    if (Array.isArray(current.differences)) for (const difference of current.differences) {
      for (const name of ['expected', 'actual']) {
        const kind = difference[`${name}ValueType`];
        if (kind === undefined || kind === null) continue;
        if (!['null', 'string', 'boolean', 'number', 'json'].includes(kind)) throw new TypeError('Invalid difference value type');
        const cell = kind === 'null' ? null : difference[`${name}${pascal(kind)}Value`];
        if (kind !== 'null' && typeof cell !== (kind === 'json' ? 'string' : kind)) throw new TypeError('Difference scalar discriminator mismatch');
        difference[name] = kind === 'json' ? JSON.parse(cell) : cell;
      }
    }
    for (const child of Object.values(current)) if (object(child)) restoreDifferences(child);
  };
  restoreDifferences(value);
  value.dataSet = dataset;
  return value;
}

// Preserve every scalar error table, including empty collections, without coercion.
export function errorDataSet(dataset) {
  if (!object(dataset)) throw new TypeError('Invalid Ferry error dataset');
  const result = {};
  for (const [name, table] of Object.entries(dataset)) {
    field(name);
    if (!Array.isArray(table)) throw new TypeError('Invalid error table');
    result[name] = table.map(row => {
      if (!object(row)) throw new TypeError('Invalid error row');
      for (const [column, cell] of Object.entries(row)) {
        field(column);
        if (cell !== null && !['string','boolean','number'].includes(typeof cell)) throw new TypeError('Non-scalar error cell');
        if (typeof cell === 'number' && (!Number.isFinite(cell) || Number.isInteger(cell) && !Number.isSafeInteger(cell))) throw new TypeError('Lossy error number');
      }
      return { ...row };
    });
  }
  return result;
}
