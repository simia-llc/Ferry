"""Build lanes: one entry per supported Epicor version in scripts/native-targets.json (guide: docs/ADD-A-VERSION.md).

A lane names its package version and two version traits, each a key into a registry of named modules:

- "nativeApi" (default "current"): the native service API generation, in scripts/native_api.py NATIVE_APIS.
- "fileStoreEf": the Entity Framework flavor, in scripts/entity_framework.py ENTITY_FRAMEWORKS.

Optional lane keys:

- "catalogProfile": the targetProfile that provider catalogs (Bpm, Baq, Reports, Table, SystemMonitor, Attachments)
  report. Default: the lane name.
- "efxCatalogProfile": the targetProfile the Efx catalog reports. Default: the lane name.
- "efxLifecycleUnqualified": true leaves four Efx lifecycle operations unqualified (EFX_UNQUALIFIED_121 in
  scripts/typed_contract.py; compiled as efxTarget121). Default: false.
- "bpmIce51": true compiles the ICE 5.1 Bpm rules (bpmTarget121): a bodyless directive is saved with the empty
  workflow, and import refuses protected packages and directives without a workflow body. Default: false.
- "bpmQualifiedWrites": a list that limits Bpm native writes to those operations on this lane. Default: the API
  generation's policy.

A version whose traits all exist already is a data entry. Code changes only where the Epicor API or EF actually
differ, and then as a new module in the matching registry.
"""
from __future__ import annotations

import json
from pathlib import Path

from entity_framework import ENTITY_FRAMEWORKS
from native_api import NATIVE_APIS

LANE_KEYS = {"epicorVersion", "nativeApi", "fileStoreEf", "catalogProfile", "efxCatalogProfile", "efxLifecycleUnqualified",
             "bpmIce51", "bpmQualifiedWrites", "libraries", "externalDependencies", "evidence", "qualification"}
FLAGS = ("efxLifecycleUnqualified", "bpmIce51")

# Callers that name only the two traits (custom builds, single-plugin tests, the separately distributed Table build) get the
# traits those pairs always had, whatever lanes the file holds or in which order. A new API generation has no entry
# here; such callers must name a lane.
COMPATIBILITY_TRAITS = {
    ("ice-4.3.200", "ef6"): {"catalogProfile": "epicor-11.3.200-ef6-build-only", "efxCatalogProfile": "epicor-11.3.200-ef6"},
    ("ice-4.3.200", "efcore"): {"catalogProfile": "epicor-11.3.200-ef6-build-only", "efxCatalogProfile": "epicor-11.3.200-ef6"},
    ("current", "ef6"): {"catalogProfile": "epicor-12.1-ef6", "efxCatalogProfile": "epicor-12.1-ef6",
                         "efxLifecycleUnqualified": True, "bpmIce51": True},
    ("current", "efcore"): {"catalogProfile": "epicor-12.2-efcore", "efxCatalogProfile": "epicor-12.2-efcore"},
}


class Lane:
    def __init__(self, name: str | None, epicor_version: str | None, native_api: str, file_store_ef: str, traits: dict | None):
        if native_api not in NATIVE_APIS:
            raise ValueError(f"Unknown native API profile: {native_api}")
        if file_store_ef not in ENTITY_FRAMEWORKS:
            raise ValueError(f"Unknown Entity Framework flavor: {file_store_ef}")
        self.name = name
        self.epicor_version = epicor_version
        self.api = NATIVE_APIS[native_api]
        self.ef = ENTITY_FRAMEWORKS[file_store_ef]
        self._traits = traits

    def _trait(self, key: str, default):
        if self._traits is None:
            raise ValueError(f"No compatibility traits for nativeApi {self.api.name} with fileStoreEf {self.ef.name}; "
                             f"{key} needs a lane. Name a lane in scripts/native-targets.json.")
        return self._traits.get(key, default)

    @property
    def catalog_profile(self) -> str:
        return self._trait("catalogProfile", self.name)

    @property
    def efx_catalog_profile(self) -> str:
        return self._trait("efxCatalogProfile", self.name)

    @property
    def efx_lifecycle_unqualified(self) -> bool:
        return self._trait("efxLifecycleUnqualified", False)

    @property
    def bpm_ice51(self) -> bool:
        return self._trait("bpmIce51", False)

    @property
    def bpm_qualified_writes(self) -> set | None:
        """None when every Bpm native write is enabled; otherwise the only writes qualified on this lane."""
        # The API default applies only when the key is absent; load() refuses anything but a list of Bpm writes.
        if self._traits is not None and "bpmQualifiedWrites" in self._traits:
            return set(self._traits["bpmQualifiedWrites"])
        return None if self.api.bpm_qualified_writes is None else set(self.api.bpm_qualified_writes)

    def references(self, library_id: str, refs: list) -> list:
        """A library's references on this lane: the API generation's removals, then the EF flavor's changes."""
        return self.ef.references(library_id, self.api.references(library_id, refs))


def load(root: Path, targets_file: Path | None = None) -> dict:
    path = targets_file or root / "scripts/native-targets.json"
    targets = json.loads(path.read_text(encoding="utf-8"))
    bpm_operations = json.loads((root / "contracts/bpm/operations.json").read_text(encoding="utf-8"))["operations"]
    bpm_writes = {o["operation"] for o in bpm_operations if o["effect"] == "nativeMutation"}
    lanes = {}
    for name, entry in targets.items():
        for key in entry:
            if key not in LANE_KEYS and not key.endswith("Qualification"):
                raise ValueError(f"Lane {name}: unknown key {key}")
        for flag in FLAGS:
            if not isinstance(entry.get(flag, False), bool):
                raise ValueError(f"Lane {name}: {flag} must be true or false")
        if "bpmQualifiedWrites" in entry:
            writes = entry["bpmQualifiedWrites"]
            if not (isinstance(writes, list) and all(isinstance(w, str) for w in writes)):
                raise ValueError(f"Lane {name}: bpmQualifiedWrites must be a list of operation names")
            unknown = sorted(set(writes) - bpm_writes)
            if unknown:
                raise ValueError(f"Lane {name}: bpmQualifiedWrites names operations that are not Bpm native writes: {', '.join(unknown)}")
        lanes[name] = Lane(name, entry["epicorVersion"], entry.get("nativeApi", "current"), entry["fileStoreEf"], entry)
    return lanes


def resolve(root: Path, *, file_store_ef: str = "efcore", native_api: str = "current") -> Lane:
    """A lane for callers that name only the API generation and EF flavor, with COMPATIBILITY_TRAITS. Plugins that
    need no catalog traits (FileStore, FileTransfer) compose for any pair; the others need a pair listed there."""
    return Lane(None, None, native_api, file_store_ef, COMPATIBILITY_TRAITS.get((native_api, file_store_ef)))
