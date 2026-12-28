// Optional Node filesystem source and sink for ferry.upload/ferry.download. Browser code uses blob-source.mjs.
import { open, readFile, writeFile, unlink, stat, link } from 'node:fs/promises';
import { basename } from 'node:path';
import { createHash } from 'node:crypto';

async function hashFile(path, signal, onProgress) {
  const handle = await open(path, 'r');
  try {
    const hash = createHash('sha256'), buffer = Buffer.allocUnsafe(1024 * 1024);
    let position = 0;
    for (;;) {
      signal?.throwIfAborted();
      const { bytesRead } = await handle.read(buffer, 0, buffer.length, position);
      if (!bytesRead) break;
      hash.update(buffer.subarray(0, bytesRead)); position += bytesRead;
      onProgress?.({ phase: 'hashing', verifiedBytes: position });
    }
    return { byteLength: position, sha256: hash.digest('hex') };
  } finally { await handle.close(); }
}

export async function openFileSource(path, { signal, onProgress } = {}) {
  const identity = await hashFile(path, signal, onProgress);
  const handle = await open(path, 'r');
  return {
    file: { ...identity, fileName: basename(path) },
    async read(offset, length, signal) {
      signal?.throwIfAborted();
      const bytes = Buffer.allocUnsafe(length);
      const { bytesRead } = await handle.read(bytes, 0, length, offset);
      return bytes.subarray(0, bytesRead);
    },
    close: () => handle.close(),
  };
}

export function createFileSink(path) {
  const partial = path + '.partial', checkpoint = path + '.transfer.json';
  let handle;
  return {
    async prepare(artifact, signal) {
      signal?.throwIfAborted();
      if (handle) throw Object.assign(Error('Destination sink is already open'), { code: 'CONFLICT' });
      try { await stat(path); throw Error('Destination already exists'); }
      catch (error) { if (error.code !== 'ENOENT') throw error; }
      const identity = JSON.stringify({ artifactId: artifact.artifactId, byteLength: artifact.byteLength, sha256: artifact.sha256 });
      let retained;
      try { retained = await readFile(checkpoint, 'utf8'); }
      catch (error) {
        if (error.code !== 'ENOENT') throw error;
      }
      if (retained !== undefined) {
        if (retained !== identity) throw Object.assign(Error('Partial destination belongs to another artifact'), { code: 'CONFLICT' });
        handle = await open(partial, 'r+');
      } else {
        // Create the bytes exclusively before claiming them. A pre-existing
        // .partial without a matching checkpoint is not ours to adopt or write.
        handle = await open(partial, 'wx+');
        try { await writeFile(checkpoint, identity, { flag: 'wx' }); }
        catch (error) { await handle.close(); handle = undefined; throw error; }
      }
    },
    async read(offset, length, signal) {
      signal?.throwIfAborted(); const bytes = Buffer.allocUnsafe(length);
      const { bytesRead } = await handle.read(bytes, 0, length, offset);
      return bytes.subarray(0, bytesRead);
    },
    async write(offset, bytes, signal) {
      let done = 0;
      while (done < bytes.length) {
        signal?.throwIfAborted();
        const { bytesWritten } = await handle.write(bytes, done, bytes.length - done, offset + done);
        if (!bytesWritten) throw Error('Destination write made no progress');
        done += bytesWritten;
      }
    },
    async finish(artifact, signal) {
      signal?.throwIfAborted(); await handle.sync();
      const actual = await hashFile(partial, signal);
      if (actual.byteLength !== artifact.byteLength || actual.sha256 !== artifact.sha256.toLowerCase())
        throw Error('Persisted destination failed whole-file verification');
      await handle.close(); handle = undefined;
      // link is an atomic no-replace publication, unlike rename on POSIX.
      await link(partial, path);
      const cleanupErrors = [];
      for (const resource of [partial, checkpoint]) {
        try { await unlink(resource); }
        catch (error) { cleanupErrors.push({ action: 'unlink', resource, code: error.code ?? 'IO_ERROR', message: error.message }); }
      }
      return cleanupErrors.length ? { ...actual, cleanupPending: true, cleanupErrors } : actual;
    },
    async close() { if (handle) { await handle.close(); handle = undefined; } },
  };
}

export async function openFerryFileSource(path, options = {}) {
  const source = await openFileSource(path, options);
  return { ...source.file, read: source.read, close: source.close };
}

export function createFerryFileSink(path) {
  const sink = createFileSink(path);
  return {
    async prepare({ requestId, file }, signal) {
      await sink.prepare({ artifactId: `${requestId}:${file.revision}`, byteLength: file.byteLength,
        sha256: null }, signal);
      let acceptedBytes = 0;
      try { acceptedBytes = (await stat(path + '.partial')).size; }
      catch (error) { if (error.code !== 'ENOENT') throw error; }
      return { acceptedBytes };
    },
    read: sink.read,
    write: sink.write,
    async finish({ requestId, file, byteLength, sha256 }, signal) {
      return sink.finish({ artifactId: `${requestId}:${file.revision}`, byteLength, sha256 }, signal);
    },
    close: sink.close
  };
}
