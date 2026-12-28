// A Ferry-owned installed browser client. Consumers acquire it from Epicor;
// they do not compile a copy into their own product or select a Ferry release.
import { readFile, mkdir, writeFile } from 'node:fs/promises';
import { resolve, dirname, relative } from 'node:path';
import { createHash } from 'node:crypto';
import { pathToFileURL } from 'node:url';

export async function buildBrowserClient(root = resolve(import.meta.dirname, '..')) {
  const modules = new Map();
  async function visit(path) {
    const file = resolve(root, path), id = relative(root, file).replaceAll('\\', '/');
    if (!id.startsWith('src/')) throw Error('Browser client imports must stay in Ferry src');
    if (modules.has(id)) return id;
    modules.set(id, '');
    let text = (await readFile(file, 'utf8')).replaceAll('\r\n', '\n');
    for (const match of [...text.matchAll(/^import\s*\{([^}]+)\}\s*from\s*['"]([^'"]+)['"];?/gm)]) {
      if (!match[2].startsWith('.')) throw Error('External browser dependency: ' + match[2]);
      const dependency = await visit(relative(root, resolve(dirname(file), match[2])));
      const bindings = match[1].split(',').map(value => {
        const parts = value.trim().split(/\s+as\s+/);
        if (!parts.every(part => /^[\w$]+$/.test(part))) throw Error('Unsupported import binding');
        return parts.length === 2 ? parts[0] + ':' + parts[1] : parts[0];
      });
      text = text.replace(match[0], `const {${bindings.join(',')}} = load(${JSON.stringify(dependency)});`);
    }
    const names = [];
    text = text.replace(/^export\s+(const|let|class|(?:async\s+)?function\s*\*?)\s+([\w$]+)/gm, (_, kind, name) => { names.push(name); return kind + ' ' + name; });
    if (/^\s*(import|export)\s/m.test(text)) throw Error('Unsupported browser module syntax: ' + id);
    modules.set(id, text + '\nObject.assign(exports,{' + names.join(',') + '});');
    return id;
  }
  const exports = { createFerry: 'src/ferry.mjs', createEpicorCall: 'src/epicor-call.mjs', createBlobSource: 'src/blob-source.mjs', validateFerryClientTypes: 'src/ferry.mjs' };
  for (const path of Object.values(exports)) await visit(path);
  const source = '(() => {\nconst modules={' + [...modules].map(([id, text]) => JSON.stringify(id) + ':(load,exports)=>{\n' + text + '\n}').join(',\n') +
    '};\nconst cache=Object.create(null); function load(id){if(cache[id])return cache[id]; const exports=cache[id]={}; modules[id](load,exports); return exports;}\nreturn Object.freeze({' +
    Object.entries(exports).map(([name, path]) => name + ':load(' + JSON.stringify(path) + ').' + name).join(',') + '});\n})()';
  // Parse without executing before generating a native package.
  new Function('return ' + source);
  const pkg = JSON.parse(await readFile(resolve(root, 'package.json'), 'utf8'));
  const declarationSources = await Promise.all(['core', 'ferry', 'epicor-call', 'blob-source'].map(name => readFile(resolve(root, 'types', name + '.d.ts'), 'utf8')));
  const declarations = declarationSources.join('\n').replace(/^import type .*\r?\n/gm, '').replace(/^export type \* .*\r?\n/gm, '').replaceAll('\r\n', '\n');
  const sourceSha256 = createHash('sha256').update(source).digest('hex');
  const typesDescriptor = { contract: 'ferry/browser-types/1', bytes: Buffer.byteLength(declarations), sha256: createHash('sha256').update(declarations).digest('hex'), sourceSha256, entryPoint: 'ferry-browser-client.d.ts' };
  return { source, declarations, typesDescriptor, descriptor: { contract: 'ferry/browser-client/1', sdkVersion: pkg.version,
    bytes: Buffer.byteLength(source), sha256: sourceSha256, exports: Object.keys(exports), declarations: typesDescriptor } };
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const i = process.argv.indexOf('--out-dir');
  if (i < 0 || !process.argv[i + 1]) throw Error('Supply --out-dir');
  const out = resolve(process.argv[i + 1]); await mkdir(out, { recursive: true });
  const client = await buildBrowserClient();
  await writeFile(resolve(out, 'ferry-browser-client.js'), client.source);
  await writeFile(resolve(out, 'ferry-browser-client.json'), JSON.stringify(client.descriptor, null, 2) + '\n');
  await writeFile(resolve(out, 'ferry-browser-client.d.ts'), client.declarations);
  await writeFile(resolve(out, 'ferry-browser-types.json'), JSON.stringify(client.typesDescriptor, null, 2) + '\n');
  await writeFile(resolve(out, 'client.mjs'), 'const factories = ' + client.source + ';\n' +
    client.descriptor.exports.map(name => 'export const ' + name + ' = factories.' + name + ';').join('\n') + '\n');
  await writeFile(resolve(out, 'package.json'), JSON.stringify({ name: '@simia-llc/ferry', version: client.descriptor.sdkVersion,
    type: 'module', types: './ferry-browser-client.d.ts', exports: Object.fromEntries(['.', './epicor', './blob-source'].map(path => [path, { types: './ferry-browser-client.d.ts', import: './client.mjs', default: './client.mjs' }])) }, null, 2) + '\n');
  console.log(JSON.stringify(client.descriptor));
}
