// Application supplies its authenticated Ferry SDK, exact scope labels and selected identities.
// Returns data/files for the application's chosen destination; never invokes a selected Function.
export async function describeAndSearch({ ferry, context, libraryId, functionIds, query, signal, onProgress, onResult }) {
  const content = await ferry.efx.content({ selection: [{ libraryId, functionIds }], context, signal, onProgress });
  const templates = await ferry.efx.callTemplates({ content });
  const reference = await ferry.efx.referenceMarkdown({ content });
  const search = await ferry.efx.search({ content, query, caseSensitive: true, signal, onProgress, onResult });
  // Keep coverage/outcomes even when there are no matches; denial is not absence.
  return { content, templates, reference, search };
}

// Pass this source to existing Ferry upload with an explicitly chosen destination and policy.
// Upload needs a file name, so the caller names the generated file.
export function generatedFileSource(artifact, fileName) {
  return { fileName, byteLength: artifact.byteLength, sha256: artifact.sha256,
    read: async (offset, length) => artifact.bytes.slice(offset, offset + length) };
}
