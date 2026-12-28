// Effects are server descriptor facts, never request arguments or authorization.
export const effectKinds = Object.freeze(['read', 'ownedState', 'publication', 'nativeMutation', 'execution', 'unknown']);
export function operationEffect(operation, args = {}, descriptor) {
  if (['io.plan', 'io.status', 'io.list', 'batch.status', 'batch.items', 'bundle.status'].includes(operation)) return 'read';
  if (['bundle.begin', 'bundle.close'].includes(operation)) return 'ownedState';
  if (operation === 'bundle.advance') return 'unknown';
  if (['io.begin', 'io.seal', 'io.cancel', 'io.close', 'io.cleanup', 'batch.begin', 'batch.plan', 'batch.claim', 'batch.add',
    'batch.seal', 'batch.cancel', 'batch.close', 'readers.open', 'readers.close'].includes(operation)) return 'ownedState';
  if (['io.advance', 'io.execute', 'io.reconcile', 'batch.advance', 'batch.execute', 'batch.reconcile'].includes(operation)) return 'unknown';
  if (operation.startsWith('io.') || operation.startsWith('batch.') || operation.startsWith('readers.')) return 'unknown';
  if (['upload.publish', 'upload.reconcile'].includes(operation)) return 'publication';
  if (['upload.begin', 'upload.write', 'upload.advance', 'upload.cancel', 'upload.close', 'upload.cleanup',
    'upload.cleanup.scan', 'upload.acquire', 'batch.selectionComplete'].includes(operation)) return 'ownedState';
  if (operation === 'plugin.call') {
    // Known mutations form a floor; stale/malformed declarations cannot make
    // a possibly committed mutation look like a harmless transport failure.
    if (['publish', 'archive.save'].includes(args.pluginOperation)) return 'publication';
    if (['delete', 'updateMetadata', 'rename', 'move', 'directory.create', 'directory.ensure',
      'directory.remove', 'directory.rename', 'directory.move'].includes(args.pluginOperation)) return 'nativeMutation';
    if (['read.begin', 'read.close'].includes(args.pluginOperation)) return 'ownedState';
    if (args.pluginOperation === 'read.status') return 'read';
    const declared = descriptor?.operationEffects?.find(row => row.operation === args.pluginOperation);
    if (declared) {
      if (!effectKinds.includes(declared.effect)) throw new TypeError('Invalid provider operation effect');
      return declared.effect;
    }
    // An undeclared provider operation may have committed something; treat it as unknown.
    return 'unknown';
  }
  if (['delete', 'updateMetadata'].includes(operation)) return 'nativeMutation';
  if (['settings.effective', 'plugins.list', 'plugins.refresh', 'stat', 'list', 'read', 'upload.status', 'upload.status.acquire'].includes(operation)) return 'read';
  return 'unknown';
}
export const mayCommit = effect => ['publication', 'nativeMutation', 'execution', 'unknown'].includes(effect);
export const mayCreateResource = effect => effect === 'ownedState' || mayCommit(effect);
export const uncertaintyCode = effect => effect === 'publication' ? 'PUBLICATION_UNCERTAIN' : 'OPERATION_UNCERTAIN';
