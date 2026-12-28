"""Source-owned provider semantic descriptors; never infer these from an address."""
PROVIDERS = {
    'plugins/FileStore.cs': ('flat', True, ['fail', 'replace'], 'observedPrecheck', True),
    'plugins/SandboxFolder.cs': ('hierarchy', False, ['fail', 'overwrite'], 'unknown', True),
    'plugins/FileTransfer.cs': ('hierarchy', True, ['overwrite'], 'unconditional', True),
    'plugins/ServerReferences.cs': ('catalog', True, [], 'unknown', False),
    'plugins/CustomizationStore.cs': ('catalog', True, ['fail', 'overwrite'], 'observedPrecheck', True),
    'plugins/Zip.cs': ('archive', False, [], 'unknown', False),
    'plugins/Efx.cs': ('catalog', True, [], 'unknown', False),
    'plugins/Bpm.cs': ('catalog', True, [], 'unknown', False),
    'plugins/Baq.cs': ('catalog', True, [], 'unknown', False),
    'plugins/Table.cs': ('catalog', False, [], 'unknown', False),
    'plugins/Attachments.cs': ('catalog', True, [], 'unknown', False),
    'plugins/SystemMonitor.cs': ('catalog', True, [], 'unknown', True),
    'plugins/Ssrs.cs': ('capture', False, [], 'unknown', False),
    'plugins/Logs.cs': ('capture', False, [], 'unknown', False),
    'plugins/WindowsEvents.cs': ('capture', False, [], 'unknown', False),
    'plugins/PostingLogs.cs': ('capture', False, [], 'unknown', False),
    'plugins/BOExport.cs': ('capture', False, [], 'unknown', False),
    'plugins/DbExport.cs': ('capture', False, [], 'unknown', False),
}

METADATA_FIELDS = {
    'plugins/FileStore.cs': [
        ('provider.category', 'descriptive', 'string', True),
        ('provider.fileType', 'descriptive', 'string', True),
        ('provider.relatedToSchemaName', 'association', 'string', True),
        ('provider.relatedToTable', 'association', 'string', True),
        ('provider.foreignSysRowID', 'association', 'string', True),
    ],
    'plugins/SandboxFolder.cs': [
        ('provider.note', 'descriptive', 'string', True),
        ('provider.source', 'descriptive', 'string', True),
    ],
    'plugins/CustomizationStore.cs': [
        ('provider.info', 'descriptive', 'string', True),
        ('provider.forcePdbLoad', 'backend', 'boolean', False),
    ],
}

# Providers whose delete accepts a guard (expected revision and/or expected length with SHA-256).
GUARDED_DELETE = ('plugins/FileStore.cs', 'plugins/SandboxFolder.cs', 'plugins/FileTransfer.cs', 'plugins/CustomizationStore.cs')

# The location fields that identify the same object, for every provider whose kind is not capture.
IDENTITY_FIELDS = {
    'plugins/FileStore.cs': 'id',
    'plugins/SandboxFolder.cs': 'folder,path',
    'plugins/FileTransfer.cs': 'folder,path',
    'plugins/CustomizationStore.cs': 'view,folder,assembly,version,payload',
    'plugins/ServerReferences.cs': 'assemblyId',
    'plugins/Zip.cs': 'archiveId,view,path',
    'plugins/Efx.cs': 'libraryId,functionId,representation,captureId',
    'plugins/Bpm.cs': 'source,methodCode,directiveId,representation,captureId',
    'plugins/Baq.cs': 'queryId,representation,captureId',
    'plugins/Table.cs': 'captureId,representation',
    'plugins/Attachments.cs': 'xFileRefNum,captureId',
    'plugins/SystemMonitor.cs': 'reportId',
}


def descriptor(source):
    """The I/O semantic descriptor for one provider source, or None for a source without one."""
    if source not in PROVIDERS:
        return None
    kind, buffering, policies, enforcement, removable = PROVIDERS[source]

    def operation(name, support='supported', route='native'):
        return dict(operation=name, kind=kind, route=route, support=support,
                    identityOutcome='preserved' if name.startswith('read') else 'provider',
                    captureConsistency='stableAfterCapture',
                    listingConsistency='immutableCapture' if kind == 'capture' else 'liveObservation',
                    recoveryModel='retainedCapture' if name.startswith('read') else 'intentAndReceipt',
                    wholeObjectBuffering=buffering, evidenceRef=source)
    ops = [operation(name) for name in ['read.begin', 'read.status', 'read', 'read.close', 'list']]
    ops += [operation('publish', 'supported' if policies else 'unavailable'),
            operation('delete', 'supported' if removable else 'unavailable'),
            operation('rename', 'unavailable'), operation('directory.ensure', 'unavailable'),
            operation('directory.remove', 'unavailable')]
    if source == 'plugins/FileStore.cs':
        next(row for row in ops if row['operation'] == 'rename')['support'] = 'supported'
    if source == 'plugins/SandboxFolder.cs':
        for row in ops:
            if row['operation'] in ('directory.ensure', 'directory.remove'):
                row['support'] = 'supported'
    if source in ('plugins/FileStore.cs', 'plugins/SandboxFolder.cs', 'plugins/CustomizationStore.cs'):
        ops.append(operation('updateMetadata'))
    metadata = []
    for field, meaning, value_type, clearable in METADATA_FIELDS.get(source, []):
        metadata.append(dict(field=field, meaning=meaning, valueType=value_type, readable=True, writable=True,
                             clearable=clearable, preservationMode='explicit',
                             writePath=field.removeprefix('provider.') if source == 'plugins/CustomizationStore.cs' else field))
    identity_fields = 'captureId,representation' if kind == 'capture' else IDENTITY_FIELDS[source]
    extra_policies = []
    if source == 'plugins/FileStore.cs':
        extra_policies.append(dict(operation='rename', policyKind='namePolicy', value='provider', enforcement='observedPrecheck'))
    if source == 'plugins/SandboxFolder.cs':
        extra_policies.extend(dict(operation='directory.ensure', policyKind='parents', value=value, enforcement='native')
                              for value in ('require', 'create'))
    # Link-safe listing: every included provider declares that its listings are logical entries, so the non-following
    # walker (src/walk.mjs) may queue their subdirectories. Logical kinds (flat, catalog, archive, capture) have no
    # filesystem links. The hierarchy providers (Sandbox, FileTransfer) declare it too: physical links in those
    # folders are accepted, so whole-folder batch work on them is allowed.
    link_support = 'supported'
    # Guarded delete: these providers refuse a delete with CONFLICT when the file no longer has the expected revision
    # (FileStore only: Sandbox, FileTransfer and CustomizationStore have no native revision token) or the expected
    # length and SHA-256. The check runs in the same provider call just before the delete, not in one database or
    # filesystem step with it, so it is an observed precheck that is not atomic. Both rows carry a boolean atomic so the
    # ioConditions table keeps one column type in a native DataSet.
    if source in GUARDED_DELETE:
        delete_conditions = [
            dict(operation='delete', tokenKind='revision', enforcementPoint='observedPrecheck', atomic=False,
                 support='supported' if source == 'plugins/FileStore.cs' else 'unavailable', evidenceRef=source),
            dict(operation='delete', tokenKind='content', enforcementPoint='observedPrecheck', atomic=False,
                 support='supported', evidenceRef=source)]
    else:
        delete_conditions = [dict(operation='delete', tokenKind='revision', enforcementPoint='backendMutation', atomic=None,
                                  support='unknown' if source.endswith('SystemMonitor.cs') else 'unavailable',
                                  evidenceRef=source)]
    return dict(ioContractVersion=1, ioOperations=ops,
        ioPolicies=[dict(operation='publish', policyKind='onExists', value=p,
                         enforcement=enforcement if p == 'fail' else 'observedPrecheck' if p == 'replace' else 'unconditional')
                    for p in policies] + extra_policies,
        ioConditions=delete_conditions
            # FileStore refuses updateMetadata when expectedRevision is not the row's current SysRevID. The check is a
            # read before the save, not one step with it, so it is declared as an observed precheck that is not atomic.
            + ([dict(operation='updateMetadata', tokenKind='revision', enforcementPoint='observedPrecheck', atomic=False,
                     support='supported', evidenceRef=source)] if source == 'plugins/FileStore.cs' else []),
        ioMetadata=metadata,
        ioRelations=[dict(relation='sameObject', evidenceKind='canonicalLocation', support='supported', identityFields=identity_fields),
                     dict(relation='sameObject', evidenceKind='physicalAlias', support='unknown'),
                     dict(relation='link', evidenceKind='logicalEntriesOnly', support=link_support)])
