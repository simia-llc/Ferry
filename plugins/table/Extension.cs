// Ferry's own Table build composes no extension: the hooks keep their defaults and only the BAQ catalog is
// reachable. Levels above 1 belong to a separately distributed Table build, which replaces this file.
// A replacement listTables changes only what tables.list shows. It cannot hide a table from resolveTable.
if (a["level"] != null && a["level"].Type != Newtonsoft.Json.Linq.JTokenType.Null && integralValue(a["level"]) != 1)
    throw ferryError("INVALID_REQUEST", "This Table reads the BAQ catalog only (level 1); higher levels need a separately distributed Table build.");
