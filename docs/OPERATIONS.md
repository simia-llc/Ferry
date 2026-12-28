# Operating and troubleshooting Ferry

## Before an installation or upgrade

Identify the actual Epicor Kinetic release and database version, intended company and caller. Choose the matching [build target](INSTALL.md). Do not select an EF6/EF Core package because of an environment's name. Choose it from the actual release.

Read the installed host/provider signatures and dependencies. Back up libraries that will be replaced and verify that the backups can be read. Review company mappings and references separately from code. Compile and independently read back the final package, then run owned fixture checks through the intended authenticated route.

Upgrading from the old string-based contract requires changing consumers. A new host cannot understand a request containing the old `iArguments` field in place of `iRequest`. Keep consumer deployment coordinated with the host/provider change. A local source build does not update an already installed consumer.

For rollback, reconcile any uncertain deployment first, then restore only the affected validated backup through the supported native workflow. Verify the restored signatures and enabled/published state. Rolling back a Function library does not remove files that its earlier calls created.

## What to retain when something fails

Keep the environment/company/caller, provider address, complete location, request ID, operation name, typed error code/flags and relevant Epicor correlation ID. For archive saves, keep the archive identity, save ID, destination and immutable request facts. Preserve cleanup records as well as the primary error.

Do not copy passwords, tokens, file byte payloads or unrelated business data into logs. Internal temporary paths and journals are implementation evidence. They are not supported places for applications to write.

## Diagnose by symptom

| Symptom | Likely distinction | Useful next action |
|---|---|---|
| Provider missing from discovery | Not installed/enabled/public/mapped, inaccessible, or descriptor failed | Inspect `DiscoveryErrors`, native Function state and intended-user access |
| “Invalid Ferry Function response” after an upgrade | Old string contract, wrong route or malformed transport envelope | Compare native signature and caller adapter version |
| `ACCESS_DENIED` | Function rejected before entry, or backend denied an operation | Inspect current identity and relevant native permissions; an enum name is not a grant |
| `CONFLICT` | Destination exists, revision changed, operation facts changed, or resource is busy | Read current state and compare exact facts before choosing another action |
| `PUBLICATION_UNCERTAIN` or `uncertain: true` | File/record may have been published despite the failed reply | Reconcile the same ID; do not switch IDs or erase evidence |
| `INTEGRITY` | Bytes, retained partial data, source identity or receipt did not match | Preserve evidence; verify source/sink/operation identity rather than skipping checks |
| Unknown file length | Catalog metadata does not include bytes | Use managed download so the snapshot can establish size |
| `REFERENCE_UNAVAILABLE` | Catalog name exists but its native byte service supplied no content | Report unavailable content; do not fetch a different assembly silently |
| `ARCHIVE_LIMIT` | ZIP admission/resource/deadline envelope exceeded | Reduce the selected set or archive size; do not resume a partial ZIP build |
| `cleanupPending` after success | Destination verified; temporary resource cleanup did not finish | Keep the success receipt and retry the exact cleanup separately |
| Increasing memory despite small chunks | Backend retrieves a whole object at initial capture/publication | Check provider buffering behavior and qualify the actual object sizes |
| Different pages contain shifts/duplicates | Listing changed between offset-based pages | Refresh the listing; do not claim a frozen directory snapshot |
| `DESCRIPTOR_CHANGED` from a provider | The provider changed since the host cached its descriptor; the host refreshes and retries once on its own | Seen only if a provider changes twice during one request; call again |
| EF6 reports an unsupported `ArrayLength` LINQ node | Wrong FileStore query target | Rebuild with `epicor-12.1-ef6`; do not load all blobs to make metadata work |

English backend messages are useful diagnostics, not reliable error categories. Prefer the code and explicit retry/uncertainty fields. Detailed rules are in [resume versus retry](HANDBOOK.md#resume-versus-retry).

## Cleanup decisions

| Resource | Normal owner/lifetime | Correct action |
|---|---|---|
| Upload staging | Current caller/company/request until settled | Resume, or reconcile; then cancel/close where permitted and clean closed state |
| Download snapshot | Provider/caller/snapshot ID | Same-provider `read.close` with the same location and ID |
| FileStore read cache | Current caller/company/file revision | Let bounded lazy expiry run; `cacheMinutes: 0` bypasses reuse |
| ZIP workspace | Caller-owned completed archive during retention | Explicit archive close/discard after save/download or a deliberate abandonment decision |
| Uncertain provider publication journal | Evidence needed to resolve an outcome | Preserve and reconcile; expiry is not proof of nonpublication |
| Sandbox note sidecar | Metadata for that logical file | Provider delete removes it; consumers must not manage sidecars directly |
| Descriptor cache (`UserData/FerryDescriptorCache/<company>/`) | Current caller; one small file per provider | Safe to delete at any time; the next call describes the provider again. The provider confirms the cached fingerprint and the operation effect before every cached use |

`transfers.maintenance` requires a positive page size and an explicit inactivity cutoff. Begin with `dryRun: true`, examine eligible closed IDs, and apply only the authorized scope. Active transfers, unresolved publications, unknown files and another caller's state are not disposable just because their folder looks old.

Some providers leave stable scope-lock files as infrastructure. An empty operation inventory does not require deleting those guards. Removing active guards can defeat synchronization.

## Acceptance checklist

The following are distinct claims. Record which were actually completed:

1. Local source checks and example tests passed.
2. Native compilation passed, with compiler warnings recorded accurately.
3. Independent native export/readback matched final code, signature, references and mappings.
4. Authenticated fixture operations passed for each deployed provider and relevant root.
5. Fixtures, snapshots, stages and task-owned native helpers were cleaned up and checked.
6. The actual consumer and intended end user passed their workflow.

An administrator API call does not satisfy the last item. Small fixtures do not establish a large-file/load envelope. A deliberately lost reply tests uncertainty handling. It is not proof of a process crash, clustered deployment or disk failure.

Refresh installed facts before deployment or before claims about current availability. Routine documentation work does not require reinstalling Functions or creating production fixtures.

## I/O extension 1

Use `io.list` with an explicit page size to inspect retained operations and orphaned admissions. Batch item outcomes are paged separately. `io.cleanup` is dry-run by default. It compacts only exact settled journals after a tombstone exists. It retains admission, reservation and identity evidence, and no timeout or age policy sweeps unresolved work. Preserve admissions and unresolved effects.

The scoped `admissions-disabled` marker blocks new operation/batch admissions without blocking recovery. Status, reconcile and settled cleanup remain available while it is present. Preserve a compatible coordinator reader during rollback. Restoring older code cannot undo published files or metadata changes.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
