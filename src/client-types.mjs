import { sha256 } from './sha256.mjs';
export function checkClientTypes({ runtimeDescriptor, typesDescriptor, declarations }) {
  const expected = runtimeDescriptor?.declarations;
  if (runtimeDescriptor?.contract !== 'ferry/browser-client/1' || expected?.contract !== 'ferry/browser-types/1' ||
    typesDescriptor?.contract !== expected.contract || typeof declarations !== 'string') throw new TypeError('Installed client declarations are unavailable or have an unsupported contract');
  const bytes = new TextEncoder().encode(declarations);
  if (expected.sourceSha256 !== runtimeDescriptor.sha256 || typesDescriptor.sourceSha256 !== runtimeDescriptor.sha256 ||
    expected.sha256 !== typesDescriptor.sha256 || expected.bytes !== typesDescriptor.bytes ||
    expected.entryPoint !== typesDescriptor.entryPoint || expected.bytes !== bytes.length || sha256(bytes) !== expected.sha256)
    throw new TypeError('Installed runtime and declarations do not belong to the same build');
  return { declarations, descriptor: structuredClone(typesDescriptor) };
}
