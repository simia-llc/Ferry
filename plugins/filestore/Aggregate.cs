// One metadata scan per requested group page. Prefixes are independent ordinal selections.
// The scan does not perform nested queries, native calls or writes while its reader is open.
if (op == "list.aggregate")
{
    var aggregatePrefixes = a["prefixes"] as Newtonsoft.Json.Linq.JArray;
    if (aggregatePrefixes == null)
        throw ferryError(
            "INVALID_REQUEST",
            "Explicit Prefixes rows are required, including an empty collection."
        );
    var aggregateIds = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
    foreach (var prefixRow in aggregatePrefixes)
        if (
            !(prefixRow is Newtonsoft.Json.Linq.JObject)
            || prefixRow["prefixId"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
            || String.IsNullOrEmpty(prefixRow.Value<string>("prefixId"))
            || prefixRow["prefix"]?.Type != Newtonsoft.Json.Linq.JTokenType.String
            || !aggregateIds.Add(prefixRow.Value<string>("prefixId"))
            || ((Newtonsoft.Json.Linq.JObject)prefixRow)
                .Properties()
                .Any(p => p.Name != "prefixId" && p.Name != "prefix")
        )
            throw ferryError(
                "INVALID_REQUEST",
                "Each prefix needs a unique nonempty prefixId and an explicit string prefix."
            );
    foreach (
        string aggregateFilter in new[]
        {
            "category",
            "relatedToSchemaName",
            "relatedToTable",
            "foreignSysRowID",
        }
    )
        if (
            a.Property(aggregateFilter) != null
            && a[aggregateFilter].Type != Newtonsoft.Json.Linq.JTokenType.String
        )
            throw ferryError("INVALID_REQUEST", "Aggregate filters must be strings.");
    int aggregatePageSize = a.Value<int?>("pageSize") ?? 0,
        aggregateOffset = 0;
    if (aggregatePageSize < 1)
        throw ferryError("INVALID_REQUEST", "A positive group pageSize is required.");
    var aggregateFacts = (Newtonsoft.Json.Linq.JObject)a.DeepClone();
    aggregateFacts.Remove("cursor");
    aggregateFacts.Remove("pageSize");
    string aggregateDigest = sha(
        System.Text.Encoding.UTF8.GetBytes(aggregateFacts.ToString(Newtonsoft.Json.Formatting.None))
    );
    string aggregateCursor = a.Value<string>("cursor") ?? "";
    if (aggregateCursor.Length > 0)
    {
        var aggregateParts = aggregateCursor.Split(':');
        if (
            aggregateParts.Length != 3
            || aggregateParts[0] != "a1"
            || aggregateParts[2] != aggregateDigest
            || !Int32.TryParse(
                aggregateParts[1],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out aggregateOffset
            )
            || aggregateOffset < 0
            || aggregateOffset > aggregatePrefixes.Count
        )
            throw ferryError("INVALID_REQUEST", "Aggregate cursor belongs to another selection.");
    }
    string aggregateCategory = a.Value<string>("category"),
        aggregateSchema = a.Value<string>("relatedToSchemaName"),
        aggregateTable = a.Value<string>("relatedToTable"),
        aggregateForeignText = a.Value<string>("foreignSysRowID");
    Guid aggregateForeign = Guid.Empty;
    if (
        aggregateForeignText != null
        && (!Guid.TryParse(aggregateForeignText, out aggregateForeign) || aggregateForeign == Guid.Empty)
    )
        throw ferryError("INVALID_REQUEST", "Invalid aggregate foreignSysRowID.");
    var aggregateQuery = Db.FileStore.Where(r =>
        r.TenantID == Session.TenantID && r.Company == Session.CompanyID
    );
    if (aggregateCategory != null)
        aggregateQuery = aggregateQuery.Where(r => r.Category == aggregateCategory);
    if (aggregateSchema != null)
        aggregateQuery = aggregateQuery.Where(r => r.RelatedToSchemaName == aggregateSchema);
    if (aggregateTable != null)
        aggregateQuery = aggregateQuery.Where(r => r.RelatedToTable == aggregateTable);
    if (aggregateForeignText != null)
        aggregateQuery = aggregateQuery.Where(r => r.ForeignSysRowID == aggregateForeign);
    var aggregateSelected = aggregatePrefixes
        .Skip(aggregateOffset)
        .Take(aggregatePageSize)
        .OfType<Newtonsoft.Json.Linq.JObject>()
        .ToArray();
    var aggregateCounts = new long[aggregateSelected.Length];
    var aggregateTotals = new long[aggregateSelected.Length];
    var aggregateNulls = new long[aggregateSelected.Length];
    var aggregateUnknown = new long[aggregateSelected.Length];
    var aggregateNewest = new Newtonsoft.Json.Linq.JObject[aggregateSelected.Length];
    DateTime aggregateStarted = DateTime.UtcNow;
    // Decide restricted security codes before the scan, because the scan makes no native calls.
    // Rows with a refused code are left out of every count, total and newest file.
    var aggregateDenied = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
    if (aggregateSelected.Length > 0)
        foreach (
            var aggregateRestricted in aggregateQuery
                .Where(r => r.SecCode != null && r.SecCode != "" && r.SecCode != "SEC000")
                .Select(r => new { r.SysRowID, r.SecCode })
                .ToList()
        )
            if (
                !openSecCode(aggregateRestricted.SecCode)
                && !secCodeAllows(aggregateRestricted.SysRowID, aggregateRestricted.SecCode)
            )
                aggregateDenied.Add(aggregateRestricted.SecCode.Trim());
    // Nullable Int64 is the shared materialization type. Entity Framework translates Content.Length to SQL DATALENGTH.
    // The EF6 lane rewrites it to the SQL Server DataLength function. A null Content counts as a known 0.
    try
    {
        if (aggregateSelected.Length > 0)
            foreach (
                var aggregateRow in aggregateQuery.Select(r => new
                {
                    r.SysRowID,
                    r.FileName,
                    r.SysRevID,
                    r.CreatedOn,
                    r.ModifiedOn,
                    r.CreatedBy,
                    r.ModifiedBy,
                    r.Category,
                    r.RelatedToSchemaName,
                    r.RelatedToTable,
                    r.ForeignSysRowID,
                    r.SecCode,
                    NullPayload = r.Content == null,
                    SizeBytes = r.Content == null ? (long?)null : (long?)r.Content.Length,
                })
            )
            {
                if (
                    aggregateDenied.Count > 0
                    && !openSecCode(aggregateRow.SecCode)
                    && aggregateDenied.Contains(aggregateRow.SecCode.Trim())
                )
                    continue;
                Newtonsoft.Json.Linq.JObject aggregateCandidate = null;
                for (int aggregateIndex = 0; aggregateIndex < aggregateSelected.Length; aggregateIndex++)
                {
                    if (
                        !(aggregateRow.FileName ?? "").StartsWith(
                            aggregateSelected[aggregateIndex].Value<string>("prefix"),
                            StringComparison.Ordinal
                        )
                    )
                        continue;
                    aggregateCounts[aggregateIndex] = checked(aggregateCounts[aggregateIndex] + 1);
                    if (aggregateRow.NullPayload)
                        aggregateNulls[aggregateIndex] = checked(aggregateNulls[aggregateIndex] + 1);
                    else if (!aggregateRow.SizeBytes.HasValue)
                        aggregateUnknown[aggregateIndex] = checked(aggregateUnknown[aggregateIndex] + 1);
                    else
                        aggregateTotals[aggregateIndex] = checked(
                            aggregateTotals[aggregateIndex] + aggregateRow.SizeBytes.Value
                        );
                    if (aggregateCandidate == null)
                        aggregateCandidate = Newtonsoft.Json.Linq.JObject.FromObject(
                            new
                            {
                                location = new { id = aggregateRow.SysRowID.ToString("D") },
                                fileName = aggregateRow.FileName,
                                byteLength = aggregateRow.SizeBytes
                                    ?? (aggregateRow.NullPayload ? (long?)0 : null),
                                revision = Convert.ToBase64String(aggregateRow.SysRevID ?? new byte[0]),
                                createdAt = aggregateRow.CreatedOn,
                                modifiedAt = aggregateRow.ModifiedOn,
                                createdBy = aggregateRow.CreatedBy,
                                modifiedBy = aggregateRow.ModifiedBy,
                            }
                        );
                    var aggregatePrior = aggregateNewest[aggregateIndex];
                    DateTime? aggregateDate = aggregateCandidate.Value<DateTime?>("createdAt"),
                        aggregatePriorDate = aggregatePrior?.Value<DateTime?>("createdAt");
                    if (
                        aggregatePrior == null
                        || Nullable.Compare(aggregateDate, aggregatePriorDate) > 0
                        || Nullable.Compare(aggregateDate, aggregatePriorDate) == 0
                            && StringComparer.Ordinal.Compare(
                                aggregateCandidate["location"].Value<string>("id"),
                                aggregatePrior["location"].Value<string>("id")
                            ) < 0
                    )
                        aggregateNewest[aggregateIndex] = aggregateCandidate;
                }
            }
    }
    catch (OverflowException)
    {
        throw ferryError(
            "NUMERIC_OVERFLOW",
            "Aggregate count or total exceeds signed Int64. No partial total is complete."
        );
    }
    var aggregateOutput = new Newtonsoft.Json.Linq.JArray();
    var aggregateNewestOutput = new Newtonsoft.Json.Linq.JArray();
    for (int aggregateIndex = 0; aggregateIndex < aggregateSelected.Length; aggregateIndex++)
    {
        string aggregateId = aggregateSelected[aggregateIndex].Value<string>("prefixId");
        aggregateOutput.Add(
            new Newtonsoft.Json.Linq.JObject
            {
                ["prefixId"] = aggregateId,
                ["prefix"] = aggregateSelected[aggregateIndex]["prefix"],
                ["entryCount"] = aggregateCounts[aggregateIndex]
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["totalBytes"] =
                    aggregateUnknown[aggregateIndex] == 0
                        ? aggregateTotals[aggregateIndex]
                            .ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : null,
                ["nullPayloadCount"] = aggregateNulls[aggregateIndex]
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["unknownLengthCount"] = aggregateUnknown[aggregateIndex]
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["complete"] = aggregateUnknown[aggregateIndex] == 0,
            }
        );
        if (aggregateNewest[aggregateIndex] != null)
        {
            var newest = (Newtonsoft.Json.Linq.JObject)aggregateNewest[aggregateIndex].DeepClone();
            newest["prefixId"] = aggregateId;
            aggregateNewestOutput.Add(newest);
        }
    }
    int aggregateEnd = checked(aggregateOffset + aggregateSelected.Length);
    respond(
        new
        {
            aggregates = aggregateOutput,
            newestFiles = aggregateNewestOutput,
            selectionDigest = aggregateDigest,
            complete = aggregateUnknown.All(value => value == 0),
            pageComplete = aggregateEnd == aggregatePrefixes.Count,
            nextCursor = aggregateEnd < aggregatePrefixes.Count
                ? "a1:"
                    + aggregateEnd.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + ":"
                    + aggregateDigest
                : null,
            readStartedAt = aggregateStarted,
            readCompletedAt = DateTime.UtcNow,
            consistency = "one live metadata scan per group page; pages are independent observations",
            filterExecution = "native association filters; ordinal prefix tests over metadata",
        }
    );
    return;
}
