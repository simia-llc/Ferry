"""Build Ferry EFXJ packages using explicitly supplied target metadata."""
from __future__ import annotations

import argparse
import hashlib
import json
import uuid
import importlib.util
import shutil
import subprocess
from pathlib import Path
from typed_contract import signature, render_file, render_host_split, host_framework_signature, HOST_FRAMEWORK
import lanes
import release_components
from entity_framework import ENTITY_FRAMEWORKS
from native_api import NATIVE_APIS

ROOT = Path(__file__).resolve().parent.parent
TARGETS = json.loads((ROOT / "scripts/native-targets.json").read_text(encoding="utf-8"))

# Native EFXJ codes used below: ReferenceType 0 assembly, 1 table, 2 service, 3 Function library.
# Function Kind 2 is a code Function. DirectDBAccess 0 none, 1 read-only, 2 read/write.
OPTIONAL_EVIDENCE_PACKAGES = (
    ("FerrySsrs", "FerryPlugin_Ssrs", "plugins/Ssrs.cs", ["ICE:BO:ReportMonitor", "ICE:BO:SysTask"], [], []),
    ("FerryLogs", "FerryPlugin_Logs", "plugins/Logs.cs", [], [], []),
    ("FerryWindowsEvents", "FerryPlugin_WindowsEvents", "plugins/WindowsEvents.cs", [], [], ["System.Diagnostics.EventLog.dll"]),
    ("FerryPostingLogs", "FerryPlugin_PostingLogs", "plugins/PostingLogs.cs", ["ERP:BO:PeLogViewer"], [], []),
    ("FerryBOExport", "FerryPlugin_BOExport", "plugins/BOExport.cs", ["ICE:BO:SysActivityLog", "ICE:BO:SysTask", "ICE:BO:SysTaskLog", "ICE:BO:MailLog", "ERP:BO:CRMCall", "ICE:BO:SysActivityTracker", "ERP:BO:GlbAlert", "ERP:BO:AlertLog", "ICE:BO:ChgLog"], [], []),
    ("FerryDbExport", "FerryPlugin_DbExport", "plugins/DbExport.cs", [], ["ICE.ChgLog", "ICE.SysActivity", "ICE.SysActivityDetail", "ICE.SysActivityReportRender"], []),
)

def build(library_id, function_id, source, refs, direct_db, version, company, owner, file_store_ef="efcore", native_api="current",
          table_extension=None, description=None, lane=None):
    """lane: the build lane (scripts/lanes.py); without it, resolved from file_store_ef and native_api.
    table_extension and description serve external builds of the shared Table engine.
    The host (library Ferry) is built as two functions: the published Dispatch and the Private IoFramework that holds
    the I/O, batch and bundle code (docs/HOST-SPLIT.md). Every other library has one function."""
    lane = lane or lanes.resolve(ROOT, file_store_ef=file_store_ef, native_api=native_api)
    host_parts = render_host_split(ROOT, lane=lane) if library_id == "Ferry" else None
    code = host_parts["Dispatch"] if host_parts else render_file(ROOT, source, host=False, lane=lane, table_extension=table_extension)
    refs = lane.references(library_id, refs)
    body = json.dumps({"Code": code, "Usings": "using Newtonsoft.Json;\r\nusing Newtonsoft.Json.Linq;"},
                      separators=(",", ":"), ensure_ascii=False)
    # Library names; Epicor shows "Ferry <component version>: <name>" (release_components.library_description).
    descriptions = {
        "FerrySsrs": ("Ssrs provider", "Own report history via Epicor services; no SQL or SSRS phase timings"),
        "Ferry": ("host", "Ferry host protocol"),
        "FerryStorage": ("FileStore provider", "Native FileStore provider"),
        "FerrySandbox": ("Sandbox provider", "Sandbox folder storage provider"),
        "FerryFileTransfer": ("FileTransfer provider", "FileTransfer service storage provider"),
        "FerryCustomizationStore": ("CustomizationStore provider", "Read and create compiled store artifacts"),
        "FerryZip": ("ZIP provider", "Managed complete ZIP artifacts and entries"),
        "FerryEfx": ("Efx provider", "Native Functions definitions, authoring and captures"),
        "FerryBpm": ("Bpm provider", "BPM method/directive definitions, authoring and captures"),
        "FerryBaq": ("Baq provider", "BAQ definitions, native exports and captured results; read-only"),
        "FerryTable": ("Table provider", "Generic rows from BAQ-queryable tables through in-memory BAQ; read-only"),
        "FerryAttachments": ("Attachments provider", "Epicor attachment listing and stored-file retrieval; read-only"),
        "FerryReports": ("Reports provider", "Report styles, RDDs, SSRS layouts, history, structured output and EI; reads and writes"),
        "FerryReportStore": ("ReportStore provider", "Current custom report store rows and drift against the report server; read-only"),
        "FerrySystemMonitor": ("SystemMonitor provider", "Tasks, task logs, schedules, report outputs and BAQ report submission"),
        "FerryServerReferences": ("ServerReferences provider", "Read-only server assembly reference provider"),
        "FerryLogs": ("Logs provider", "Captured XML records over selected file providers"),
        "FerryWindowsEvents": ("WindowsEvents provider", "Local native event query and captured Event XML"),
        "FerryPostingLogs": ("PostingLogs provider", "Native posting nodes, search and explicit subtree capture"),
        "FerryBOExport": ("BOExport provider", "Named native BO read/export profiles and task evidence"),
        "FerryDbExport": ("DbExport provider", "Explicit company/parent scoped Db evidence projections"),
    }
    if description:
        library_description, function_description = description
    else:
        name, function_description = descriptions[library_id]
        library_description = release_components.library_description(release_components.read_json(ROOT / "scripts/release-components.json"), library_id, name)
    functions = [{
        "FunctionID": function_id, "Description": function_description,
        "Kind": 2, "RequireTransaction": False, "SingleRowMode": False,
        "Private": False, "Disabled": False, "Invalid": False, "Thumbnail": None,
        "FunctionSignature": signature(), "Body": body,
    }]
    if host_parts:
        # Private: callable only by Dispatch in this library, never over REST.
        functions.append({
            "FunctionID": HOST_FRAMEWORK, "Description": "Ferry host I/O, batches and bundles; called only by Dispatch",
            "Kind": 2, "RequireTransaction": False, "SingleRowMode": False,
            "Private": True, "Disabled": False, "Invalid": False, "Thumbnail": None,
            "FunctionSignature": host_framework_signature(),
            "Body": json.dumps({"Code": host_parts[HOST_FRAMEWORK], "Usings": "using Newtonsoft.Json;\r\nusing Newtonsoft.Json.Linq;"},
                               separators=(",", ":"), ensure_ascii=False),
        })
    return {
        "Mode": "Backup", "Version": version, "SystemCode": "ERP", "LibraryId": library_id,
        "Library": {
            "OriginalID": library_id, "Description": library_description,
            "GlobalID": str(uuid.uuid5(uuid.NAMESPACE_DNS, "ferry-" + library_id)),
            "EpicorVersion": version, "Revision": 1, "Published": not function_id.startswith("FerryPlugin_"), "Private": False,
            "Disabled": False, "Mode": 0, "AllowCustomCodeWidgets": False,
            "AllowCustomCodeFunctions": True, "DirectDBAccess": direct_db,
            "OwnedByCompany": company, "Owner": owner, "SharedWithGroup": "",
            "Functions": functions,
            "LibraryReferences": refs,
            "LibraryMappings": [{"Company": company, "Allowed": True}],
        },
    }


def main():
    # The lane list comes first: --target's choices depend on it.
    pre = argparse.ArgumentParser(add_help=False, allow_abbrev=False)  # "--target" must not abbreviate "--targets-file"
    pre.add_argument("--targets-file", type=Path)
    targets_file = pre.parse_known_args()[0].targets_file
    targets = json.loads(targets_file.read_text(encoding="utf-8")) if targets_file else TARGETS
    lane_list = lanes.load(ROOT, targets_file)
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--targets-file", type=Path, help="Lane list to build from instead of scripts/native-targets.json (tests use it)")
    parser.add_argument("--target", choices=tuple(targets), help="Maintained native build target")
    parser.add_argument("--epicor-version", help="Explicit package version for a custom build target")
    parser.add_argument("--company", required=True, help="Target company ID")
    parser.add_argument("--owner", required=True, help="Function library owner ID")
    parser.add_argument("--file-store-ef", choices=tuple(ENTITY_FRAMEWORKS),
                        help="Installed FileStore query provider; EF6 uses its native SQL DATALENGTH mapping")
    parser.add_argument("--out-dir", type=Path)
    parser.add_argument("--node", help="Node executable for the included FerryClient browser companion; otherwise resolve Node from PATH")
    parser.add_argument("--native-api", choices=tuple(NATIVE_APIS), help="Explicit native service API profile for a custom target")
    parser.add_argument("--include-evidence", action="store_true", help="Also build optional evidence providers; source build is not native qualification")
    args = parser.parse_args()
    profile = targets.get(args.target)
    if profile:
        if args.epicor_version is not None or args.file_store_ef is not None or args.native_api is not None:
            parser.error("--target cannot be combined with --epicor-version, --file-store-ef or --native-api")
        args.epicor_version, args.file_store_ef = profile["epicorVersion"], profile["fileStoreEf"]
        args.native_api = profile.get("nativeApi", "current")
        lane = lane_list[args.target]
    elif not args.epicor_version:
        parser.error("Supply --target or --epicor-version")
    args.file_store_ef = args.file_store_ef or "efcore"
    args.native_api = args.native_api or "current"
    if not profile:
        # A custom build gets the compatibility traits of its API generation and EF flavor (scripts/lanes.py).
        lane = lanes.resolve(ROOT, file_store_ef=args.file_store_ef, native_api=args.native_api)

    def package(library_id, function_id, source, refs, direct_db):
        return build(library_id, function_id, source, refs, direct_db, args.epicor_version, args.company, args.owner, lane=lane)
    target_name = args.target or f"custom-{args.epicor_version}-{args.file_store_ef}"
    if not args.target and args.native_api != "current":
        target_name += f"-{args.native_api}"
    args.out_dir = args.out_dir or ROOT / "dist" / "native" / target_name
    manifest_path = args.out_dir / "build-manifest.json"
    if manifest_path.exists() and json.loads(manifest_path.read_text(encoding="utf-8"))["target"] != target_name:
        parser.error("Output directory belongs to a different build target; choose another directory")
    for label in ("epicor_version", "company", "owner"):
        if not getattr(args, label).strip():
            parser.error(f"--{label.replace('_', '-')} must not be empty")
    args.out_dir.mkdir(parents=True, exist_ok=True)
    packages = (
        # The host gets the lane like every plugin; no lane adapts it yet.
        package("Ferry", "Dispatch", "server/Dispatch.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DynamicQuery"},
            {"ReferenceType": 3, "ReferenceID": "CallLib"},
        ], 0),
        package("FerryStorage", "FerryPlugin_FileStore", "plugins/FileStore.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 1, "ReferenceID": "ICE.FileStore", "Updatable": True},
            # FileStoreSvc decides row security codes other than "" and SEC000 (docs/FILESTORE.md).
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:FileStore"},
        ], 2),
        package("FerrySandbox", "FerryPlugin_SandboxFolder", "plugins/SandboxFolder.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 3, "ReferenceID": "Silica"},
        ], 0),
        package("FerryFileTransfer", "FerryPlugin_FileTransfer", "plugins/FileTransfer.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 3, "ReferenceID": "Ferry"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:FileTransfer"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:ServerPath"},
        ], 0),
        package("FerryZip", "FerryPlugin_Zip", "plugins/Zip.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.IO.Compression.dll"},
            {"ReferenceType": 3, "ReferenceID": "Silica"},
            {"ReferenceType": 3, "ReferenceID": "Ferry"},
        ], 0),
        package("FerryCustomizationStore", "FerryPlugin_CustomizationStore", "plugins/CustomizationStore.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "Microsoft.EntityFrameworkCore.Relational.dll"},
            {"ReferenceType": 1, "ReferenceID": "ICE.CustomizationStore", "Updatable": True},
            # Read checks (docs/CUSTOMIZATIONSTORE.md): stored directives and Ubaq owners, library and method visibility.
            {"ReferenceType": 1, "ReferenceID": "ICE.BpDirective", "Updatable": False},
            {"ReferenceType": 1, "ReferenceID": "ICE.BpMethod", "Updatable": False},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:EfxLibraryDesigner"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BpMethod"},
            {"ReferenceType": 3, "ReferenceID": "Silica"},
            {"ReferenceType": 3, "ReferenceID": "Ferry"},
        ], 2),
        package("FerryEfx", "FerryPlugin_Efx", "plugins/Efx.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.Bson.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.IO.Compression.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.Xml.XDocument.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.Xml.ReaderWriter.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:EfxLibraryDesigner"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BpMethod"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:EcfTools"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:UserFile"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DynamicQuery"},
        ], 0),
        package("FerryBpm", "FerryPlugin_Bpm", "plugins/Bpm.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.IO.Compression.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.Xml.XDocument.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.Xml.ReaderWriter.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BpMethod"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BAQDesigner"},
        ], 0),
        package("FerryBaq", "FerryPlugin_Baq", "plugins/Baq.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.IO.Compression.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BAQDesigner"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DynamicQuery"},
        ], 0),
        package("FerryTable", "FerryPlugin_Table", "plugins/Table.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BAQDesigner"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DynamicQuery"},
        ], 0),
        package("FerryAttachments", "FerryPlugin_Attachments", "plugins/Attachments.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.IO.Compression.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:Attachment"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:XFileRef"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DocType"},
        ], 0),
        package("FerryReports", "FerryPlugin_Reports", "plugins/Reports.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.IO.Compression.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.Xml.XDocument.dll"},
            {"ReferenceType": 0, "ReferenceID": "System.Xml.ReaderWriter.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:Report"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:RptDataDef"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:CustomReportStoreHistory"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:StructuredOutputDefinition"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DynamicQuery"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:FileTransfer"},
        ], 0),
        package("FerryReportStore", "FerryPlugin_ReportStore", "plugins/ReportStore.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 1, "ReferenceID": "ICE.CustomReportStore", "Updatable": False},
        ], 1),
        package("FerrySystemMonitor", "FerryPlugin_SystemMonitor", "plugins/SystemMonitor.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:SysMonitor"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:SysMonitorTasks"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:SysTaskLog"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:ReportMonitor"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:UserFile"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:DynamicReport"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Rpt:BAQReport"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:SysPrinter"},
        ], 0),
        package("FerryServerReferences", "FerryPlugin_ServerReferences", "plugins/ServerReferences.cs", [
            {"ReferenceType": 0, "ReferenceID": "Newtonsoft.Json.dll"},
            {"ReferenceType": 2, "ReferenceID": "ICE:BO:BpMethod"},
            {"ReferenceType": 2, "ReferenceID": "ICE:Lib:EcfTools"},
        ], 0),
    )
    if args.include_evidence:
        common_refs = [{"ReferenceType": 0, "ReferenceID": name} for name in ("Newtonsoft.Json.dll", "System.Xml.XDocument.dll", "System.Xml.ReaderWriter.dll")]
        common_refs += [{"ReferenceType": 3, "ReferenceID": name} for name in ("Silica", "Ferry")]
        for library, function, source, services, tables, assemblies in OPTIONAL_EVIDENCE_PACKAGES:
            refs = common_refs + [{"ReferenceType": 2, "ReferenceID": name} for name in services]
            refs += [{"ReferenceType": 1, "ReferenceID": name, "Updatable": False} for name in tables]
            refs += [{"ReferenceType": 0, "ReferenceID": name} for name in assemblies]
            packages += (package(library, function, source, refs, 1 if tables else 0),)
    node = args.node or shutil.which("node")
    if not node:
        parser.error("Building FerryClient requires Node; supply --node with its executable path")
    client_dir = args.out_dir / "browser-client"
    subprocess.run([node, str(ROOT / "scripts/build-browser-client.mjs"), "--out-dir", str(client_dir)], check=True)
    spec = importlib.util.spec_from_file_location("ferry_client_library", ROOT / "scripts/build-client-library.py")
    client_builder = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(client_builder)
    packages += (client_builder.build_client_library(client_dir / "ferry-browser-client.js",
        client_dir / "ferry-browser-client.json", args.epicor_version, args.company, args.owner),)
    manifest = {"target": target_name, "epicorVersion": args.epicor_version, "nativeApi": args.native_api,
                "fileStoreEf": args.file_store_ef, "company": args.company, "owner": args.owner,
                "nativeContract": "ferry/2", "browserClient": json.loads((client_dir / "ferry-browser-client.json").read_text(encoding="utf-8")),
                "qualification": "Build output; native qualification is separate",
                "externalDependencies": profile["externalDependencies"] if profile else ["Silica contract 2", "CallLib contract 1 with CallUBAQ"], "packages": []}
    if args.include_evidence:
        manifest["optionalEvidenceProviders"] = [entry[0] for entry in OPTIONAL_EVIDENCE_PACKAGES]
        manifest["evidenceQualification"] = "Optional unpublished source builds. Qualify compilation, access and runtime on the receiving system."
    for built in packages:
        optional_evidence = args.include_evidence and built["LibraryId"] in {entry[0] for entry in OPTIONAL_EVIDENCE_PACKAGES}
        if profile and built["LibraryId"] not in profile["libraries"] and not optional_evidence:
            continue
        target = args.out_dir / (built["LibraryId"] + ".efxj")
        target.write_text(json.dumps(built, ensure_ascii=False, separators=(",", ":")), encoding="utf-8-sig")
        manifest["packages"].append({"library": built["LibraryId"], "file": target.name,
            "sha256": hashlib.sha256(target.read_bytes()).hexdigest(),
            "codeSha256": {f["FunctionID"]: hashlib.sha256(json.loads(f["Body"])["Code"].replace("\r\n", "\n").encode()).hexdigest()
                           for f in built["Library"]["Functions"]}})
        print(target)
    # LF on every platform, so a rebuild matches the released bytes.
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
