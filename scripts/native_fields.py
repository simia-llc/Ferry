"""Field profiles for the native rows that Ferry's Efx and Bpm patch engines save, and the native
option classes the Efx provider accepts. The build embeds them in the provider catalogs.

A save refuses a native row that carries a field this profile does not name. So a profile lists every
field of each table it saves, not only the fields Ferry edits. Each field is one line:

    Name type[/format] status [flags]

Status is Ferry's write rule for the field. Efx: create-only (set only on a new row), qualified (accepted
by the patch engine), unqualified (accepted, not runtime-checked), native-generated and ignored (refused).
Bpm: editable (accepted), create-only, read-only and native-generated (refused), special (written through
the path flag). Flags: key (row identity), null (accepts null), enum=a|b (allowed values),
classic=<status> (the rule on the ICE 4.3.200 lane), 12.2-only (absent on ICE 4.3.200).
"""

# Key order matters (native row identity); the key flags below must name the same fields.
EFX_KEYS = {"EfxLibrary": ["LibraryID"], "EfxFunction": ["LibraryID", "FunctionID"], "EfxFunctionSignature": ["LibraryID", "FunctionID", "Response", "ParameterID"], "EfxLibraryMapping": ["LibraryID", "Company"], "EfxRefAssembly": ["LibraryID", "Assembly"], "EfxRefLibrary": ["LibraryID", "LibraryRef"], "EfxRefService": ["LibraryID", "ServiceID"], "EfxRefTable": ["LibraryID", "TableID"]}

EFX_FIELDS = {
    "EfxLibrary": [
        "LibraryID string create-only key",
        "OriginalID string unqualified",
        "Description string qualified classic=unqualified",
        "GlobalID string/uuid unqualified",
        "EpicorVersion string unqualified",
        "Revision integer/int32 unqualified",
        "Published boolean unqualified",
        "Private boolean unqualified",
        "Disabled boolean qualified classic=unqualified",
        "Mode integer/int32 unqualified",
        "Frozen boolean unqualified",
        "AllowCustomCodeWidgets boolean unqualified",
        "AllowCustomCodeFunctions boolean unqualified",
        "DirectDBAccess integer/int32 unqualified",
        "OwnedByCompany string unqualified",
        "Owner string unqualified",
        "SharedWithGroup string unqualified",
        "Notes string qualified classic=unqualified",
        "Package string unqualified",
        "PackageVersion string unqualified",
        "Publisher string unqualified",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "DebugMode boolean unqualified",
        "DumpSources boolean unqualified",
        "AdvTracing boolean unqualified",
        "IsProtected boolean unqualified",
        "LockedBy string unqualified",
        "LockedOn string/date-time unqualified",
        "LockedFrom string unqualified",
        "BitFlag integer/int32 native-generated",
        "RowMod string native-generated",
    ],
    "EfxFunction": [
        "LibraryID string create-only key",
        "FunctionID string create-only key",
        "Description string qualified classic=unqualified",
        "Kind integer/int32 unqualified",
        "RequireTransaction boolean unqualified",
        "SingleRowMode boolean unqualified",
        "Private boolean unqualified",
        "Disabled boolean qualified classic=unqualified",
        "Invalid boolean unqualified",
        "Thumbnail string/byte unqualified",
        "Body string unqualified",
        "Notes string qualified classic=unqualified",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "BitFlag integer/int32 native-generated",
        "RowMod string native-generated",
    ],
    "EfxFunctionSignature": [
        "LibraryID string create-only key",
        "FunctionID string create-only key",
        "Response boolean create-only key",
        "ParameterID integer/int32 create-only key",
        "ArgumentName string unqualified",
        "Order integer/int32 unqualified",
        "DataType string unqualified",
        "DataTypeInfo string unqualified",
        "Optional boolean ignored classic=unqualified",
        "DefaultValue string ignored classic=unqualified",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "Description string unqualified 12.2-only",
        "BitFlag integer/int32 native-generated",
        "RowMod string native-generated",
    ],
    "EfxLibraryMapping": [
        "LibraryID string create-only key",
        "Company string create-only key",
        "Allowed boolean unqualified",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "BitFlag integer/int32 native-generated",
        "RowMod string native-generated",
    ],
    "EfxRefAssembly": [
        "LibraryID string create-only key",
        "Assembly string create-only key",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "RowMod string native-generated",
    ],
    "EfxRefLibrary": [
        "LibraryID string create-only key",
        "LibraryRef string create-only key",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "Mode integer/int32 unqualified",
        "RowMod string native-generated",
    ],
    "EfxRefService": [
        "LibraryID string create-only key",
        "ServiceID string create-only key",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "RowMod string native-generated",
    ],
    "EfxRefTable": [
        "LibraryID string create-only key",
        "TableID string create-only key",
        "Updatable boolean unqualified",
        "SysRevID integer/int64 native-generated",
        "SysRowID string/uuid native-generated",
        "RowMod string native-generated",
    ],
}

# As for EFX_KEYS: key order matters, and the key flags below must name the same fields.
BPM_KEYS = {"BpMethod": ["Source", "BpMethodCode"], "BpArgument": ["Source", "BpMethodCode", "Order"], "BpDirective": ["DirectiveID"]}

BPM_FIELDS = {
    "BpMethod": [
        "Source string read-only key enum=BO|DB|DQ",
        "BpMethodCode string read-only key",
        "SystemCode string read-only null",
        "ObjectNS string read-only null",
        "BusinessObject string read-only null",
        "Name string read-only null",
        "Description string read-only null",
        "Version string read-only null",
        "HasRootTransaction boolean read-only",
        "SignatureStatus integer read-only",
        "Disabled boolean read-only",
        "SystemFlag boolean read-only",
        "SysRevID integer native-generated",
        "SysRowID string/uuid native-generated",
        "DebugMode boolean editable",
        "DumpSources boolean editable",
        "AdvTracing boolean editable",
        "HasOutdatedDirectives boolean read-only",
        "HasPreProcessing boolean read-only",
        "HasBaseProcessing boolean read-only",
        "HasPostProcessing boolean read-only",
        "IsMDRSEnabled boolean read-only",
        "BitFlag integer native-generated",
        "RowMod string native-generated null",
    ],
    "BpArgument": [
        "Source string read-only key",
        "BpMethodCode string read-only key",
        "Order integer read-only key",
        "BpArgumentName string read-only",
        "Type string read-only null",
        "Direction string read-only null enum=INPUT|OUTPUT|INPUT-OUTPUT|RETVAL",
        "TypeInfo string read-only null",
        "SystemFlag boolean read-only",
        "SysRevID integer native-generated",
        "SysRowID string/uuid native-generated",
        "BitFlag integer native-generated",
        "RowMod string native-generated null",
    ],
    "BpDirective": [
        "DirectiveID string/uuid native-generated key",
        "Source string create-only",
        "BpMethodCode string create-only",
        "DirectiveType integer create-only",
        "Name string editable",
        "Order integer editable",
        "IsEnabled boolean editable",
        "ReenterMax integer editable",
        "PreventDeadloops boolean editable",
        "VisibilityScope integer editable",
        "Company string editable null",
        "DirectiveGroup string editable null",
        "IsUpToDate boolean native-generated",
        "CGCCode string read-only null",
        "Body string special null path=Body.Workflow",
        "Thumbnail string editable null",
        "SysRevID integer native-generated",
        "SysRowID string/uuid native-generated",
        "Description string editable null",
        "IsProtected boolean read-only",
        "DisplayOrder integer native-generated",
        "CompilerDiagnostics string native-generated null",
        "BitFlag integer native-generated",
        "RowMod string native-generated null",
    ],
}

# Option classes of Ice.Lib.EfxLibraryDesigner that the Efx provider builds from caller options.
EFX_OPTIONS = {
    "Ice.Lib.EfxLibraryDesigner.ExportOptions": ["Mode integer/int32 enum=0|1", "Format integer/int32 enum=0|1", "Package string null", "PackageVersion string null", "Publisher string null", "InstallAsHidden boolean"],
    "Ice.Lib.EfxLibraryDesigner.FunctionInfoSearchOptions": ["kind integer/int32 enum=0|1|2|3", "libraryId string", "functionId string"],
    "Ice.Lib.EfxLibraryDesigner.FunctionSearchOptions": ["kind integer/int32 enum=0|1|2|3", "libraryID string", "functionIDStartsWith string"],
    "Ice.Lib.EfxLibraryDesigner.ImportOptions": ["NewLibraryId string null", "OverwriteMode integer/int32 enum=0|1|2", "IsProtected boolean"],
    "Ice.Lib.EfxLibraryDesigner.InstallOptions": ["AllowUpgrade boolean", "EnableIn integer/int32 enum=0|1|2", "IsProtected boolean"],
    "Ice.Lib.EfxLibraryDesigner.LibraryInfoSearchOptions": ["libraryId string"],
    "Ice.Lib.EfxLibraryDesigner.LibrarySearchOptions": ["kind integer/int32 enum=0|1|2|3", "startsWith string", "rollOutMode integer/int32 enum=0|1|2", "status integer/int32 enum=0|1|2"],
}


def _parse(line, has_status=False):
    """Split one line into the catalog field, its status (field profiles only) and its flags."""
    name, kind, *rest = line.split()
    status = rest.pop(0) if has_status else None
    base, _, fmt = kind.partition("/")
    field = {"name": name, "type": base}
    if fmt:
        field["format"] = fmt
    flags = {}
    for item in rest:
        key, _, value = item.partition("=")
        flags[key] = value if value else True
    return field, status, flags


def efx_fields(classic_api):
    """The Efx catalog fields for one API profile, in profile order."""
    rows = []
    for table, lines in EFX_FIELDS.items():
        for line in lines:
            field, status, flags = _parse(line, has_status=True)
            if classic_api and "12.2-only" in flags:
                continue
            if classic_api and "classic" in flags:
                status = flags["classic"]
            rows.append({"table": table, **field, "key": "key" in flags, "writeStatus": status})
    return rows


def bpm_fields():
    """The Bpm catalog fields, with enum values kept for the catalog's fieldEnums table."""
    rows = []
    for table, lines in BPM_FIELDS.items():
        for line in lines:
            field, status, flags = _parse(line, has_status=True)
            row = {"table": table, **field, "writeStatus": status, "nullable": "null" in flags}
            if "key" in flags:
                row["key"] = True
            if "path" in flags:
                row["writePath"] = flags["path"]
            if "enum" in flags:
                row["enumValues"] = flags["enum"].split("|")
            rows.append(row)
    return rows


def efx_options():
    """Option fields per native class, with integer enum values."""
    result = {}
    for cls, lines in EFX_OPTIONS.items():
        rows = []
        for line in lines:
            field, _, flags = _parse(line)
            if "null" in flags:
                field["nullable"] = True
            if "enum" in flags:
                field["enumValues"] = [int(v) for v in flags["enum"].split("|")]
            rows.append(field)
        result[cls] = rows
    return result
