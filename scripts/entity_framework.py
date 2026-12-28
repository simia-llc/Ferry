"""Entity Framework flavors a lane can run (scripts/native-targets.json "fileStoreEf").

EF Core lanes use the plugin source as written. EF6 cannot translate byte[].Length or EF Core's Collate API, so the
EF6 flavor rewrites those expressions and swaps the EF Core reference for EntityFramework.SqlServer. Each rewrite
checks it found exactly what it expects, so a source change cannot silently skip it.
"""
from __future__ import annotations

import re


def _ef6_file_store(core: str) -> str:
    # EF6 cannot translate byte[].Length. Stat, list, snapshot cache and aggregate stay on SQL.
    if core.count("r.Content.Length") != 4:
        raise ValueError("Review the FileStore EF6 metadata projections")
    return core.replace("r.Content.Length", "System.Data.Entity.SqlServer.SqlFunctions.DataLength(r.Content)")


def _ef6_report_store(core: str) -> str:
    # EF6 cannot translate byte[].Length ("ArrayLength is not supported in
    # LINQ to Entities"). SQL DATALENGTH gives the same length, and NULL content stays 0. The column is
    # varbinary(max), so DATALENGTH materializes as Int64 and the Int32 overload needs the explicit cast.
    expression = "r.Content == null ? 0 : r.Content.Length"
    if core.count(expression) != 1:
        raise ValueError("Review the ReportStore EF6 content length projection")
    return core.replace(expression, "(long?)System.Data.Entity.SqlServer.SqlFunctions.DataLength(r.Content) ?? 0L")


def _ef6_customization_store(core: str) -> str:
    # EF6 lacks EF Core's Collate API. Read folder strings only, then retain
    # exact ordinal identities; never collapse keys using database collation.
    for column in ("Data", "Symbols"):
        expression = f"r.{column}.Length"
        # Listing/stat and the independent metadata-mutation receipt each
        # project lengths. Both must use nullable Int64 EF6 DATALENGTH.
        if core.count(expression) != 2:
            raise ValueError("Review the CustomizationStore EF6 length projections")
        core = core.replace(expression, f"System.Data.Entity.SqlServer.SqlFunctions.DataLength(r.{column})")
    # The query may be wrapped over lines, so whitespace between its tokens is not significant.
    folders = 'Db.CustomizationStore.Select(r=>Microsoft.EntityFrameworkCore.RelationalDbFunctionsExtensions.Collate(Microsoft.EntityFrameworkCore.EF.Functions,r.Folder,"Latin1_General_100_BIN2")).Distinct().OrderBy(f=>f)'
    pattern = re.compile(r"\s*".join(re.escape(ch) for ch in folders))
    if len(pattern.findall(core)) != 1:
        raise ValueError("Review the CustomizationStore EF6 folder query")
    return pattern.sub(lambda _: 'Db.CustomizationStore.Select(r=>r.Folder).AsEnumerable().Distinct(StringComparer.Ordinal).OrderBy(f=>f,StringComparer.Ordinal)', core)


class EntityFramework:
    def __init__(self, name: str, adapters: dict, added_references: dict, removed_references: dict):
        self.name = name
        self._adapters = adapters
        self._added = added_references
        self._removed = removed_references

    def adapt(self, source: str, core: str) -> str:
        """Rewrite a plugin's composed source for this flavor (unchanged when it needs nothing)."""
        adapter = self._adapters.get(source)
        return adapter(core) if adapter else core

    def references(self, library_id: str, refs: list) -> list:
        """A library's references on this flavor: removals first, then additions, in a fixed order."""
        removed = set(self._removed.get(library_id, ()))
        refs = [r for r in refs if r["ReferenceID"] not in removed]
        # Added references are assemblies (EFXJ ReferenceType 0).
        return refs + [{"ReferenceType": 0, "ReferenceID": name} for name in self._added.get(library_id, ())]


ENTITY_FRAMEWORKS = {
    "efcore": EntityFramework("efcore", {}, {}, {}),
    "ef6": EntityFramework(
        "ef6",
        {"plugins/FileStore.cs": _ef6_file_store, "plugins/ReportStore.cs": _ef6_report_store,
         "plugins/CustomizationStore.cs": _ef6_customization_store},
        {"FerryStorage": ["EntityFramework.SqlServer.dll"], "FerryReportStore": ["EntityFramework.SqlServer.dll"],
         "FerryCustomizationStore": ["EntityFramework.SqlServer.dll"]},
        {"FerryCustomizationStore": ["Microsoft.EntityFrameworkCore.Relational.dll"]},
    ),
}
