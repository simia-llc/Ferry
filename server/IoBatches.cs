// Incremental immutable batch selection. Each call handles one admission/claim;
// execution stays in the SDK with caller-selected concurrency and backpressure.
if (op.StartsWith("batch.", StringComparison.Ordinal))
{
    string batchId = requestGuid(a.Value<string>("requestId")).ToString("N");
    var batchRoot = ioPath("", "");
    var batchIdentity = ioStoreIdentityPath;
    if (!Sandbox.IO.File.Exists(batchIdentity))
    {
        if (op != "batch.plan" || Sandbox.IO.Directory.Exists(batchRoot))
            throw ferryError("RECOVERY_REQUIRED", "I/O store identity is missing.");
        Sandbox.IO.Directory.CreateDirectory(userPath(new[] { "Ferry", Session.CompanyID }));
        ioWrite(
            batchIdentity,
            new Newtonsoft.Json.Linq.JObject
            {
                ["ioContractVersion"] = 1,
                ["company"] = Session.CompanyID,
                ["user"] = Session.UserID,
                ["tenant"] = ioTenant,
                ["hostScope"] = ioHostScope,
            }
        );
        Sandbox.IO.Directory.CreateDirectory(batchRoot);
    }
    else
    {
        var identity = ioRead(batchIdentity);
        if (
            identity.Value<string>("company") != Session.CompanyID
            || identity.Value<string>("user") != Session.UserID
            || identity.Value<string>("tenant") != ioTenant
            || identity.Value<string>("hostScope") != ioHostScope
        )
            throw ferryError("ACCESS_DENIED", "Batch store owner mismatch.");
        if (!Sandbox.IO.Directory.Exists(batchRoot))
            throw ferryError("RECOVERY_REQUIRED", "Initialized batch store disappeared.");
    }
    var directory = ioPath(batchId, "");
    bool fresh = false;
    if (!Sandbox.IO.Directory.Exists(directory))
    {
        if (op != "batch.plan" || (a.Value<string>("mode") ?? "start") != "start")
            throw ferryError("RECOVERY_REQUIRED", "Batch resume cannot create missing state.");
        if (Sandbox.IO.File.Exists(ioPath("", "admissions-disabled")))
            throw ferryError("UNSUPPORTED_OPERATION", "New I/O admissions disabled.");
        if (Sandbox.IO.File.Exists(ioPath("", "admission-" + batchId + ".json")))
            throw ferryError("RECOVERY_REQUIRED", "Previously admitted batch state disappeared.");
        string proposedError = a.Value<string>("onError"),
            proposedBasis = a.Value<string>("selectionBasis") ?? "explicitItems",
            proposedMembership = a.Value<string>("membershipConsistency") ?? "observedSelection";
        if (
            !new[] { "stop", "continueIndependent" }.Contains(proposedError)
            || !new[] { "explicitItems", "observedWalk" }.Contains(proposedBasis)
        )
            throw ferryError("INVALID_REQUEST", "Explicit valid batch policies required.");
        if (proposedMembership != "observedSelection")
            throw ferryError("UNSUPPORTED_CONDITION", "Stable tree membership unavailable.");
        var proposedFacts = new Newtonsoft.Json.Linq.JObject
        {
            ["onError"] = proposedError,
            ["selectionBasis"] = proposedBasis,
            ["membershipConsistency"] = proposedMembership,
            ["selectionComplete"] = a.Value<bool?>("selectionComplete") ?? proposedBasis == "explicitItems",
        };
        ioWrite(
            ioPath("", "admission-" + batchId + ".json"),
            new Newtonsoft.Json.Linq.JObject
            {
                ["company"] = Session.CompanyID,
                ["user"] = Session.UserID,
                ["tenant"] = ioTenant,
                ["hostScope"] = ioHostScope,
                ["requestId"] = batchId,
                ["requestDigest"] = ioDigest(proposedFacts),
            }
        );
        Sandbox.IO.Directory.CreateDirectory(directory);
        fresh = true;
    }
    // batch.status is a pure read: it shares the lock with other status reads and
    // waits only for an append in progress. Every other call is the single writer.
    using (var batchLock = ioAcquire(ioPath(batchId, "writer.lock"), op == "batch.status"))
    {
        Newtonsoft.Json.Linq.JObject batch;
        if (op == "batch.plan")
        {
            string onError = a.Value<string>("onError"),
                selectionBasis = a.Value<string>("selectionBasis") ?? "explicitItems",
                membership = a.Value<string>("membershipConsistency") ?? "observedSelection";
            if (
                !new[] { "stop", "continueIndependent" }.Contains(onError)
                || !new[] { "explicitItems", "observedWalk" }.Contains(selectionBasis)
            )
                throw ferryError("INVALID_REQUEST", "Explicit valid batch error/selection policies required.");
            if (membership != "observedSelection")
                throw ferryError(
                    "UNSUPPORTED_CONDITION",
                    "Stable point-in-time tree membership is unavailable."
                );
            var facts = new Newtonsoft.Json.Linq.JObject
            {
                ["onError"] = onError,
                ["selectionBasis"] = selectionBasis,
                ["membershipConsistency"] = membership,
                ["selectionComplete"] = a.Value<bool?>("selectionComplete")
                    ?? selectionBasis == "explicitItems",
            };
            string hash = ioDigest(facts);
            if (Sandbox.IO.File.Exists(ioPath(batchId, "reservation.json")))
            {
                batch = ioLoad(batchId);
                if (batch.Value<string>("kind") != "batch" || batch.Value<string>("requestDigest") != hash)
                    throw ferryError("CONFLICT", "Batch ID has different facts.");
                respond(batch);
                return;
            }
            if (!fresh)
                throw ferryError("RECOVERY_REQUIRED", "Interrupted batch admission.");
            batch = new Newtonsoft.Json.Linq.JObject
            {
                ["kind"] = "batch",
                ["requestId"] = batchId,
                ["requestDigest"] = hash,
                ["ioContractVersion"] = 1,
                ["phase"] = "planning",
                ["facts"] = facts,
                ["selectionComplete"] = selectionBasis == "explicitItems",
            };
            ioWrite(
                ioPath(batchId, "reservation.json"),
                new Newtonsoft.Json.Linq.JObject
                {
                    ["company"] = Session.CompanyID,
                    ["user"] = Session.UserID,
                    ["tenant"] = ioTenant,
                    ["hostScope"] = ioHostScope,
                    ["requestId"] = batchId,
                    ["requestDigest"] = hash,
                }
            );
            ioSave(batchId, batch);
            respond(batch);
            return;
        }
        batch = ioLoad(batchId);
        if (batch.Value<string>("kind") != "batch")
            throw ferryError("CONFLICT", "ID belongs to another operation kind.");
        if (op == "batch.selectionComplete")
        {
            if (
                batch.Value<string>("phase") != "planning"
                || batch["facts"].Value<string>("selectionBasis") != "observedWalk"
            )
                throw ferryError("CONFLICT", "Only an unsealed observed selection accepts coverage.");
            var observation = a["observation"] as Newtonsoft.Json.Linq.JObject;
            if (
                observation?.Value<bool?>("complete") != true
                || !goodHash(observation.Value<string>("selectionDigest"))
            )
                throw ferryError("INVALID_REQUEST", "Complete bound observation evidence required.");
            batch["selectionObservation"] = observation.DeepClone();
            batch["selectionComplete"] = true;
            ioSave(batchId, batch);
            respond(batch);
            return;
        }
        Func<string, string> itemKey = itemId => sha(System.Text.Encoding.UTF8.GetBytes(itemId));
        Func<string, Newtonsoft.Json.Linq.JObject> readItem = key =>
        {
            var reservation = ioPath(batchId, "item-" + key + ".reservation");
            var file = ioPath(batchId, "item-" + key + ".json");
            if (!Sandbox.IO.File.Exists(file) || !Sandbox.IO.File.Exists(reservation))
                throw ferryError("RECOVERY_REQUIRED", "Reserved batch item is incomplete.");
            var item = ioRead(file);
            var reserved = ioRead(reservation);
            if (ioDigest(item) != reserved.Value<string>("digest"))
                throw ferryError("RECOVERY_REQUIRED", "Batch item digest changed.");
            return item;
        };
        if (op == "batch.add")
        {
            if (batch.Value<string>("phase") != "planning")
                throw ferryError("CONFLICT", "A sealed batch cannot add or replace items.");
            if (
                batch["facts"].Value<string>("selectionBasis") == "observedWalk"
                && batch.Value<bool?>("selectionComplete") == true
            )
                throw ferryError(
                    "CONFLICT",
                    "Completed observation cannot add items; seal its exact selection."
                );
            var item = a["item"] as Newtonsoft.Json.Linq.JObject;
            string itemId = item?.Value<string>("itemId");
            if (
                String.IsNullOrEmpty(itemId)
                || !(item["intent"] is Newtonsoft.Json.Linq.JObject)
                || !(item["dependencies"] is Newtonsoft.Json.Linq.JArray)
            )
                throw ferryError("INVALID_REQUEST", "Item ID, intent and explicit dependency list required.");
            var dependencies = (Newtonsoft.Json.Linq.JArray)item["dependencies"];
            dependencies = new Newtonsoft.Json.Linq.JArray(
                dependencies.Select(d =>
                    d is Newtonsoft.Json.Linq.JObject
                        ? d["itemId"]?.DeepClone() ?? Newtonsoft.Json.Linq.JValue.CreateNull()
                        : d.DeepClone()
                )
            );
            item["dependencies"] = dependencies;
            if (
                dependencies.Any(d =>
                    d.Type != Newtonsoft.Json.Linq.JTokenType.String || String.IsNullOrEmpty((string)d)
                )
                || dependencies.Select(d => (string)d).Distinct(StringComparer.Ordinal).Count()
                    != dependencies.Count
            )
                throw ferryError("INVALID_REQUEST", "Invalid duplicate dependency identities.");
            string key = itemKey(itemId),
                digest = ioDigest(item);
            var reservation = ioPath(batchId, "item-" + key + ".reservation");
            if (Sandbox.IO.File.Exists(reservation))
            {
                if (ioDigest(readItem(key)) != digest)
                    throw ferryError("CONFLICT", "Item ID already has different facts.");
                respond(new { itemId, added = false });
                return;
            }
            ioWrite(reservation, new Newtonsoft.Json.Linq.JObject { ["digest"] = digest });
            ioWrite(ioPath(batchId, "item-" + key + ".json"), item);
            respond(new { itemId, added = true });
            return;
        }
        // Metadata graph is buffered for cycle/selection validation. Payloads
        // are never buffered here; output and execution remain paged/per-item.
        var keys = Sandbox
            .IO.Directory.GetFiles(directory)
            .Select(file => System.IO.Path.GetFileName(file.Subpath))
            .Where(name =>
                name.StartsWith("item-", StringComparison.Ordinal)
                && name.EndsWith(".reservation", StringComparison.Ordinal)
            )
            .OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => name.Substring(5, name.Length - 5 - 12))
            .ToArray();
        System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject> items = keys.Select(
                readItem
            )
            .ToDictionary(item => item.Value<string>("itemId"), item => item, StringComparer.Ordinal);
        Func<string, string> childId = itemId =>
            ioDigest(
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["batchId"] = batchId,
                        ["itemId"] = itemId,
                        ["step"] = "execute",
                    }
                )
                .Substring(0, 32);
        Func<string, Newtonsoft.Json.Linq.JObject> outcome = itemId =>
        {
            string child = childId(itemId);
            var claim = ioPath(batchId, "claim-" + itemKey(itemId) + ".json");
            var result = new Newtonsoft.Json.Linq.JObject
            {
                ["itemId"] = itemId,
                ["childRequestId"] = child,
                ["status"] = "pending",
            };
            if (!Sandbox.IO.File.Exists(claim))
                return result;
            var retainedClaim = ioRead(claim);
            if (
                retainedClaim.Value<string>("itemId") != itemId
                || retainedClaim.Value<string>("childRequestId") != child
                || retainedClaim.Value<string>("intentDigest") != ioDigest(items[itemId]["intent"])
            )
                throw ferryError("RECOVERY_REQUIRED", "Batch claim identity or intent changed.");
            result["status"] = "claimed";
            // A child whose writer is active stays "claimed" (in progress) rather
            // than being read mid-append or delaying that writer.
            try
            {
                var actual = ioObserve(child);
                if (actual == null)
                    return result;
                if (actual.Value<string>("requestDigest") != ioDigest(items[itemId]["intent"]))
                    throw ferryError("CONFLICT", "Claimed child has different immutable intent.");
                result["childPhase"] = actual["phase"].DeepClone();
                result["outcome"] = actual["outcome"]?.DeepClone();
                result["sourceDisposition"] = actual["sourceDisposition"]?.DeepClone();
                if (actual.Value<string>("outcome") == "complete")
                    result["status"] = "complete";
                else if (
                    new[] { "partial", "cancelled", "closed", "unknown" }.Contains(
                        actual.Value<string>("phase")
                    )
                )
                    result["status"] = actual.Value<string>("phase") == "unknown" ? "unknown" : "partial";
            }
            catch (Exception e)
            {
                result["recoveryCode"] = e.Data["Ferry.v1.Code"] as string ?? "RECOVERY_REQUIRED";
            }
            return result;
        };
        if (op == "batch.seal")
        {
            if (batch.Value<string>("phase") != "planning")
            {
                respond(batch);
                return;
            }
            if (batch.Value<bool?>("selectionComplete") != true)
                throw ferryError("RECOVERY_REQUIRED", "Incomplete observed selection cannot be sealed.");
            var pending = new System.Collections.Generic.HashSet<string>(items.Keys, StringComparer.Ordinal);
            var ordered = new System.Collections.Generic.List<string>();
            foreach (var item in items.Values)
            {
                foreach (var dep in (Newtonsoft.Json.Linq.JArray)item["dependencies"])
                    if (!items.ContainsKey((string)dep))
                        throw ferryError("INVALID_REQUEST", "Dependency item is absent.");
                ioPlan((Newtonsoft.Json.Linq.JObject)item["intent"]);
            }
            while (pending.Count > 0)
            {
                var ready = pending
                    .Where(key =>
                        ((Newtonsoft.Json.Linq.JArray)items[key]["dependencies"]).All(dep =>
                            !pending.Contains((string)dep)
                        )
                    )
                    .OrderBy(key => key, StringComparer.Ordinal)
                    .ToArray();
                if (ready.Length == 0)
                    throw ferryError("INVALID_REQUEST", "Batch dependency cycle.");
                foreach (var key in ready)
                {
                    pending.Remove(key);
                    ordered.Add(key);
                }
            }
            var destinations = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items.Values)
            {
                var endpoint = item["intent"]["destination"] as Newtonsoft.Json.Linq.JObject;
                if (
                    endpoint != null
                    && !destinations.Add(
                        ioEndpointIdentity(endpoint, getDescriptor(endpoint.Value<string>("plugin")))
                    )
                )
                    throw ferryError("CONFLICT", "Selected destination collision.");
            }
            batch["manifestDigest"] = ioDigest(
                new Newtonsoft.Json.Linq.JArray(
                    items
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => new Newtonsoft.Json.Linq.JObject
                        {
                            ["itemId"] = pair.Key,
                            ["digest"] = ioDigest(pair.Value),
                        })
                )
            );
            batch["phase"] = "sealed";
            batch["itemCount"] = items.Count;
            ioSave(batchId, batch);
            respond(batch);
            return;
        }
        if (batch["manifestDigest"] != null)
        {
            var actual = ioDigest(
                new Newtonsoft.Json.Linq.JArray(
                    items
                        .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => new Newtonsoft.Json.Linq.JObject
                        {
                            ["itemId"] = pair.Key,
                            ["digest"] = ioDigest(pair.Value),
                        })
                )
            );
            if (actual != batch.Value<string>("manifestDigest"))
                throw ferryError("RECOVERY_REQUIRED", "Sealed membership changed.");
        }
        System.Collections.Generic.Dictionary<string, Newtonsoft.Json.Linq.JObject> outcomes =
            items.Keys.ToDictionary(key => key, key => outcome(key), StringComparer.Ordinal);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var pair in items)
                if (
                    outcomes[pair.Key].Value<string>("status") == "pending"
                    && ((Newtonsoft.Json.Linq.JArray)pair.Value["dependencies"]).Any(dep =>
                        outcomes.ContainsKey((string)dep)
                        && new[] { "partial", "unknown", "blocked" }.Contains(
                            outcomes[(string)dep].Value<string>("status")
                        )
                    )
                )
                {
                    outcomes[pair.Key]["status"] = "blocked";
                    changed = true;
                }
        }
        if (op == "batch.claim")
        {
            if (new[] { "complete", "partial", "cancelled", "closed" }.Contains(batch.Value<string>("phase")))
            {
                respond(new { stopped = true });
                return;
            }
            if (!new[] { "sealed", "executing" }.Contains(batch.Value<string>("phase")))
                throw ferryError("CONFLICT", "Batch is not available for execution.");
            if (
                batch["facts"].Value<string>("onError") == "stop"
                && outcomes.Values.Any(row =>
                    row["recoveryCode"] != null
                    || new[] { "partial", "unknown", "blocked" }.Contains(row.Value<string>("status"))
                )
            )
            {
                respond(new { stopped = true });
                return;
            }
            var excluded = new System.Collections.Generic.HashSet<string>(
                (
                    (a["excludeItemIds"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray()
                ).Select(v => v is Newtonsoft.Json.Linq.JObject ? v.Value<string>("itemId") : (string)v),
                StringComparer.Ordinal
            );
            System.Collections.Generic.KeyValuePair<string, Newtonsoft.Json.Linq.JObject> chosen = items
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .FirstOrDefault(pair =>
                    !excluded.Contains(pair.Key)
                    && new[] { "pending", "claimed" }.Contains(outcomes[pair.Key].Value<string>("status"))
                    && ((Newtonsoft.Json.Linq.JArray)pair.Value["dependencies"]).All(dep =>
                        outcomes[(string)dep].Value<string>("status") == "complete"
                    )
                );
            if (chosen.Key == null)
            {
                respond(new { waiting = outcomes.Values.Any(row => row.Value<string>("status") == "claimed") });
                return;
            }
            string child = childId(chosen.Key);
            var claim = ioPath(batchId, "claim-" + itemKey(chosen.Key) + ".json");
            bool newlyClaimed = !Sandbox.IO.File.Exists(claim);
            if (newlyClaimed)
            {
                ioPrepareBatchChild(
                    child,
                    batchId,
                    chosen.Key,
                    (Newtonsoft.Json.Linq.JObject)chosen.Value["intent"]
                );
                ioWrite(
                    claim,
                    new Newtonsoft.Json.Linq.JObject
                    {
                        ["itemId"] = chosen.Key,
                        ["childRequestId"] = child,
                        ["intentDigest"] = ioDigest(chosen.Value["intent"]),
                    }
                );
            }
            batch["phase"] = "executing";
            ioSave(batchId, batch);
            respond(
                new
                {
                    itemId = chosen.Key,
                    childRequestId = child,
                    newlyClaimed,
                    intent = chosen.Value["intent"],
                }
            );
            return;
        }
        if (op == "batch.cancel")
        {
            if (!new[] { "complete", "partial", "closed", "cancelled" }.Contains(batch.Value<string>("phase")))
            {
                batch["phase"] = "cancelled";
                ioSave(batchId, batch);
            }
            respond(batch);
            return;
        }
        if (op == "batch.close")
        {
            if (batch.Value<string>("phase") == "closed")
            {
                respond(batch);
                return;
            }
            if (
                outcomes.Values.Any(row => new[] { "claimed", "unknown" }.Contains(row.Value<string>("status")))
            )
                throw ferryError("RECOVERY_REQUIRED", "Unresolved batch claims must retain evidence.");
            if (
                outcomes.Values.Any(row => row.Value<string>("status") != "complete")
                && a.Value<bool?>("acknowledgePartial") != true
            )
                throw ferryError("RECOVERY_REQUIRED", "Acknowledge exact partial outcomes before closing.");
            batch["phase"] = "closed";
            ioSave(batchId, batch);
            var compact = (Newtonsoft.Json.Linq.JObject)batch.DeepClone();
            compact.Remove("checkpointSequence");
            compact.Remove("checkpointHash");
            compact["compact"] = true;
            compact["checksum"] = ioDigest(compact);
            ioWrite(ioPath(batchId, "tombstone.json"), compact);
            respond(batch);
            return;
        }
        if (op == "batch.reconcile")
        {
            if (!new[] { "sealed", "executing", "cancelled" }.Contains(batch.Value<string>("phase")))
            {
                respond(batch);
                return;
            }
            if (outcomes.Values.All(row => row.Value<string>("status") == "complete"))
            {
                batch["phase"] = "complete";
                ioSave(batchId, batch);
            }
            else if (
                outcomes.Values.All(row =>
                    new[] { "complete", "partial", "blocked" }.Contains(row.Value<string>("status"))
                )
            )
            {
                batch["phase"] = "partial";
                ioSave(batchId, batch);
            }
            respond(batch);
            return;
        }
        if (op == "batch.status")
        {
            int pageSize = a.Value<int?>("pageSize") ?? 0;
            if (pageSize < 1)
                throw ferryError("INVALID_REQUEST", "Positive result pageSize required.");
            string cursor = a.Value<string>("cursor");
            var page = outcomes
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Where(pair => cursor == null || String.CompareOrdinal(pair.Key, cursor) > 0)
                .Take(pageSize)
                .ToArray();
            respond(
                new
                {
                    requestId = batchId,
                    phase = batch.Value<string>("phase"),
                    selectionBasis = batch["facts"].Value<string>("selectionBasis"),
                    selectionComplete = batch.Value<bool?>("selectionComplete") == true,
                    membershipConsistency = batch["facts"].Value<string>("membershipConsistency"),
                    itemCount = items.Count,
                    complete = batch["manifestDigest"] != null
                        && batch.Value<bool?>("selectionComplete") == true
                        && outcomes.Values.All(row => row.Value<string>("status") == "complete"),
                    itemOutcomes = page.Select(pair => pair.Value).ToArray(),
                    nextCursor = page.Length > 0
                    && outcomes.Keys.Any(key => String.CompareOrdinal(key, page.Last().Key) > 0)
                        ? page.Last().Key
                        : null,
                }
            );
            return;
        }
        throw ferryError("UNSUPPORTED_OPERATION", "Unknown batch operation.");
    }
}
