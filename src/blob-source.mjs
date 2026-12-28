// Browser File and Blob source. Each read materializes only the requested range.
export function createBlobSource(blob, { fileName = blob?.name, sha256 } = {}) {
  if (!blob || typeof blob.slice !== 'function' || !Number.isSafeInteger(blob.size) || blob.size < 0 ||
    typeof fileName !== 'string' || fileName.length === 0)
    throw new TypeError('A Blob and fileName are required');
  return {
    fileName, byteLength: blob.size, ...(sha256 ? { sha256 } : {}),
    async read(offset, length, signal) {
      signal?.throwIfAborted?.();
      if (!Number.isSafeInteger(offset) || offset < 0 || !Number.isSafeInteger(length) || length < 0)
        throw new RangeError('Invalid Blob read range');
      const bytes = new Uint8Array(await blob.slice(offset, offset + length).arrayBuffer());
      signal?.throwIfAborted?.();
      return bytes;
    }
  };
}
