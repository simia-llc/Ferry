// Efx bundle export run by the host, in steps. Mirrors the SDK workflow (src/efx-bundle.mjs and src/efx-package.mjs)
// so every client gets it with one operation family: bundle.begin, bundle.advance (one phase per call), bundle.status, bundle.close.
// State is owned by the caller: UserData/Ferry/<Company>/_bundle/<id>/state.<slot>.json, bound to company and user.
// A step whose provider call may have taken effect is recorded as an intent first. If its reply is lost, the bundle
// becomes "unknown" and is never replayed; the caller closes it and starts again.
if (op == "bundle.begin" || op == "bundle.advance" || op == "bundle.status" || op == "bundle.close")
{
    if (!String.IsNullOrEmpty(iBase64)) throw ferryError("INVALID_REQUEST", "Bundle operations take no bytes.");
    var bundleId = requestGuid(a.Value<string>("requestId"));
    const string efxPlugin = "FerryEfx/FerryPlugin_Efx";
    Func<string, Ice.Customization.Sandbox.FilePath> bundlePath = leaf =>
        userPath(new[] { "Ferry", Session.CompanyID, "_bundle", bundleId.ToString("N"), leaf });
    Func<Newtonsoft.Json.Linq.JObject> bundleLoad = () =>
    {
        Newtonsoft.Json.Linq.JObject best = null; bool found = false;
        for (int slot = 0; slot < 2; slot++)
        {
            var p = bundlePath("state." + slot.ToString() + ".json");
            if (!Sandbox.IO.File.Exists(p)) continue;
            found = true;
            try
            {
                var candidate = parseObject(Sandbox.IO.File.ReadAllText(p));
                var claimed = candidate.Value<string>("stateHash") ?? ""; candidate.Remove("stateHash");
                if (claimed != sha(System.Text.Encoding.UTF8.GetBytes(candidate.ToString(Newtonsoft.Json.Formatting.None))) ||
                    candidate.Value<string>("kind") != "bundle" || candidate.Value<string>("company") != Session.CompanyID ||
                    candidate.Value<string>("user") != Session.UserID || candidate.Value<string>("requestId") != bundleId.ToString("N")) continue;
                if (best == null || candidate.Value<long>("sequence") > best.Value<long>("sequence")) best = candidate;
            }
            catch { }
        }
        if (best == null) throw ferryError(found ? "INTEGRITY" : "NOT_FOUND", found ? "Bundle state is corrupt or belongs to another caller." : "Bundle not found.");
        return best;
    };
    Action<Newtonsoft.Json.Linq.JObject> bundleSave = state =>
    {
        state["sequence"] = state.Value<long>("sequence") + 1;
        state["updatedUtc"] = DateTime.UtcNow.ToString("o");
        state.Remove("stateHash");
        var text = state.ToString(Newtonsoft.Json.Formatting.None);
        Sandbox.IO.File.WriteAllText(bundlePath("state." + (state.Value<long>("sequence") % 2).ToString() + ".json"),
            new Newtonsoft.Json.Linq.JObject(state) { ["stateHash"] = sha(System.Text.Encoding.UTF8.GetBytes(text)) }.ToString(Newtonsoft.Json.Formatting.None));
    };
    Func<Newtonsoft.Json.Linq.JObject, object> bundleView = state =>
    {
        var view = (Newtonsoft.Json.Linq.JObject)state.DeepClone();
        view.Remove("manifestJson"); view.Remove("company"); view.Remove("user");
        return view;
    };
    // One provider call through the host, as plugin.call would make it. The reply object is returned without the
    // provider's "result" wrapper. Bytes, when given, are this host's own (never the caller's).
    Func<string, string, Newtonsoft.Json.Linq.JObject, string, Tuple<Newtonsoft.Json.Linq.JObject, string>> bundleCall = (plugin, operation, args, bytes) =>
    {
        var descriptor = getDescriptor(plugin);
        if (!((Newtonsoft.Json.Linq.JArray)descriptor["operations"]).Any(x => (string)x == operation))
            throw ferryError("PLUGIN_UNAVAILABLE", plugin + " does not offer " + operation + ".");
        var parts = parseAddress(plugin);
        setInvokeBase64(bytes);
        try
        {
            var reply = invoke(parts.Item1, parts.Item2, operation, args.ToString(Newtonsoft.Json.Formatting.None));
            var value = parseObject(reply.Item1);
            return Tuple.Create(value["result"] as Newtonsoft.Json.Linq.JObject ?? value, reply.Item2);
        }
        finally { setInvokeBase64(null); }
    };
    Func<string, string> segment = value => Uri.EscapeDataString(value).Replace("!", "%21").Replace("'", "%27").Replace("(", "%28").Replace(")", "%29").Replace("*", "%2A");
    Action<Exception, Newtonsoft.Json.Linq.JObject, string> knownFailure = (error, state, step) =>
    {
        state["phase"] = "failed"; state["failedStep"] = step;
        state["error"] = new Newtonsoft.Json.Linq.JObject { ["code"] = error.Data["Ferry.v1.Code"] as string ?? "OPERATION_FAILED", ["message"] = error.Message };
    };
    Func<Exception, bool> uncertain = error => error.Data["Ferry.v1.Uncertain"] is bool && (bool)error.Data["Ferry.v1.Uncertain"];

    var bundleRoot = userPath(new[] { "Ferry", Session.CompanyID, "_bundle", bundleId.ToString("N") });
    if (op == "bundle.begin")
    {
        var selection = a["selection"] as Newtonsoft.Json.Linq.JObject;
        var exportOptions = a["exportOptions"] as Newtonsoft.Json.Linq.JObject;
        var profile = a.Value<string>("profile");
        var archivePlugin = a.Value<string>("archivePlugin") ?? "FerryZip/FerryPlugin_Zip";
        if (selection == null || exportOptions == null || String.IsNullOrEmpty(profile)) throw ferryError("INVALID_REQUEST", "selection, exportOptions and profile are required.");
        if (selection["cursor"] != null) throw ferryError("INVALID_REQUEST", "The selection is paged by the bundle; give no cursor.");
        parseAddress(archivePlugin);
        // Derived views: readable representations stored beside the native payload, as the SDK's exportEfxBundle views.
        var requestedViews = a["views"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
        var viewPaths = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
        foreach (var requested in requestedViews)
        {
            var requestedView = requested as Newtonsoft.Json.Linq.JObject;
            // A DataSet collection table gives a view without a function a null functionId cell; null means absent.
            if (requestedView == null || String.IsNullOrEmpty(requestedView.Value<string>("libraryId")) || String.IsNullOrEmpty(requestedView.Value<string>("representation")) ||
                requestedView["functionId"] != null && requestedView["functionId"].Type != Newtonsoft.Json.Linq.JTokenType.Null && String.IsNullOrEmpty(requestedView.Value<string>("functionId")))
                throw ferryError("INVALID_REQUEST", "Each view needs an exact libraryId, representation and optional functionId.");
            var requestedPath = requestedView.Value<string>("libraryId") + "\n" + requestedView.Value<string>("functionId") + "\n" + requestedView.Value<string>("representation");
            if (!viewPaths.Add(requestedPath)) throw ferryError("INVALID_REQUEST", "View identities must be unique.");
        }
        var facts = new Newtonsoft.Json.Linq.JObject { ["selection"] = selection, ["exportOptions"] = exportOptions, ["profile"] = profile,
            ["archivePlugin"] = archivePlugin, ["fileName"] = a["fileName"], ["allowPartial"] = a.Value<bool?>("allowPartial") ?? false,
            ["selectionDigest"] = a["selectionDigest"], ["views"] = requestedViews };
        var factsDigest = sha(System.Text.Encoding.UTF8.GetBytes(facts.ToString(Newtonsoft.Json.Formatting.None)));
        if (Sandbox.IO.Directory.Exists(bundleRoot))
        {
            var existing = bundleLoad();
            if (existing.Value<string>("factsDigest") != factsDigest) throw ferryError("CONFLICT", "This bundle requestId was begun with other facts.");
            respond(bundleView(existing)); return;
        }
        Sandbox.IO.Directory.CreateDirectory(bundleRoot);
        var state = new Newtonsoft.Json.Linq.JObject
        {
            ["kind"] = "bundle", ["protocol"] = "ferry-bundle/1", ["requestId"] = bundleId.ToString("N"), ["company"] = Session.CompanyID, ["user"] = Session.UserID,
            ["sequence"] = 0, ["facts"] = facts, ["factsDigest"] = factsDigest, ["phase"] = "selecting",
            // Every identity is generated and journaled before first use.
            ["captureId"] = Guid.NewGuid().ToString("D"), ["inputId"] = Guid.NewGuid().ToString("D"), ["archiveRequestId"] = Guid.NewGuid().ToString("D"),
            ["items"] = new Newtonsoft.Json.Linq.JArray(), ["selectionPages"] = 0
        };
        bundleSave(state);
        respond(bundleView(state)); return;
    }
    if (!Sandbox.IO.Directory.Exists(bundleRoot)) throw ferryError("NOT_FOUND", "Bundle not found.");
    if (op == "bundle.status") { respond(bundleView(bundleLoad())); return; }

    System.IO.Stream bundleLock;
    try { bundleLock = Sandbox.IO.File.Open(bundlePath("writer.lock"), System.IO.FileMode.OpenOrCreate, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None); }
    catch (System.IO.IOException)
    {
        var busy = ferryError("CONFLICT", "Another call is advancing this bundle. Try again when it finishes.");
        busy.Data["Ferry.v1.Retryable"] = true; throw busy;
    }
    using (bundleLock)
    {
        var state = bundleLoad();
        var facts = (Newtonsoft.Json.Linq.JObject)state["facts"];
        var phase = state.Value<string>("phase");
        if (op == "bundle.close")
        {
            // Closes what the bundle still owns. The archive stays until bundle.close, so the caller can download it first.
            var cleanup = new Newtonsoft.Json.Linq.JArray();
            Action<string, string, Newtonsoft.Json.Linq.JObject> tryClose = (plugin, operation, args) =>
            {
                try { bundleCall(plugin, operation, args, null); }
                catch (Exception error) { if ((error.Data["Ferry.v1.Code"] as string) != "NOT_FOUND") cleanup.Add(new Newtonsoft.Json.Linq.JObject { ["plugin"] = plugin, ["operation"] = operation, ["message"] = error.Message }); }
            };
            if (state.Value<bool?>("inputOpen") == true) tryClose(efxPlugin, "input.close", new Newtonsoft.Json.Linq.JObject { ["inputId"] = state["inputId"] });
            if (state.Value<bool?>("captureOpen") == true) tryClose(efxPlugin, "capture.close", new Newtonsoft.Json.Linq.JObject { ["captureId"] = state["captureId"] });
            if (state["archive"] != null || phase == "archiveIntent")
                tryClose(facts.Value<string>("archivePlugin"), "archive.close", new Newtonsoft.Json.Linq.JObject { ["requestId"] = state["archiveRequestId"] });
            if (cleanup.Count > 0)
            {
                state["cleanupErrors"] = cleanup; bundleSave(state);
                var pending = ferryError("CLEANUP_PENDING", "Some bundle resources could not be closed; call bundle.close again.");
                pending.Data["Ferry.v1.Retryable"] = true; throw pending;
            }
            state["phase"] = "closed"; state["inputOpen"] = false; state["captureOpen"] = false; bundleSave(state);
            respond(bundleView(state)); return;
        }
        if (op == "bundle.advance")
        {
            if (phase == "ready" || phase == "failed" || phase == "unknown" || phase == "closed") { respond(bundleView(state)); return; }
            if (phase.EndsWith("Intent", StringComparison.Ordinal))
            {
                // A step was sent and its reply was lost. It is never sent again.
                state["phase"] = "unknown"; state["unknownStep"] = phase; bundleSave(state);
                var lost = ferryError("OPERATION_UNCERTAIN", "A bundle step may have taken effect without a reply. Close this bundle and begin a new one.");
                lost.Data["Ferry.v1.Uncertain"] = true; throw lost;
            }
            try
            {
                if (phase == "selecting")
                {
                    var args = (Newtonsoft.Json.Linq.JObject)facts["selection"].DeepClone();
                    if (state["cursor"] != null) args["cursor"] = state["cursor"];
                    var page = bundleCall(efxPlugin, "selection.preview", args, null).Item1;
                    var digest = page.Value<string>("selectionDigest");
                    if (state["selectionDigest"] != null && state.Value<string>("selectionDigest") != digest)
                        throw ferryError("CONFLICT", "The selected native catalog changed while paging.");
                    if (facts["selectionDigest"] != null && facts["selectionDigest"].Type != Newtonsoft.Json.Linq.JTokenType.Null && facts.Value<string>("selectionDigest") != digest)
                        throw ferryError("CONFLICT", "The selected native catalog changed.");
                    state["selectionDigest"] = digest;
                    foreach (var item in (page["items"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
                        ((Newtonsoft.Json.Linq.JArray)state["items"]).Add(item.Value<string>("libraryID"));
                    state["selectionPages"] = state.Value<int>("selectionPages") + 1;
                    var next = page.Value<string>("nextCursor");
                    if (!String.IsNullOrEmpty(next))
                    {
                        if (state.Value<string>("cursor") == next) throw ferryError("INTEGRITY", "The selection cursor did not advance.");
                        state["cursor"] = next;
                    }
                    else
                    {
                        var selectedIds = ((Newtonsoft.Json.Linq.JArray)state["items"]).Select(x => (string)x).ToArray();
                        if (((facts["views"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>()
                            .Any(wanted => !selectedIds.Contains(wanted.Value<string>("libraryId"))))
                        {
                            state["phase"] = "failed"; state["failedStep"] = "selection.preview";
                            state["error"] = new Newtonsoft.Json.Linq.JObject { ["code"] = "SELECTION_INCOMPLETE", ["message"] = "A requested view is outside the selected libraries." };
                            bundleSave(state); respond(bundleView(state)); return;
                        }
                        state.Remove("cursor");
                        state["captures"] = new Newtonsoft.Json.Linq.JArray(((Newtonsoft.Json.Linq.JArray)state["items"]).Select(id =>
                            new Newtonsoft.Json.Linq.JObject { ["libraryId"] = id, ["captureId"] = Guid.NewGuid().ToString("D") }));
                        state["phase"] = "exporting";
                    }
                    bundleSave(state);
                }
                else if (phase == "exporting")
                {
                    state["phase"] = "exportIntent"; state["captureOpen"] = true; bundleSave(state);
                    var args = (Newtonsoft.Json.Linq.JObject)facts["selection"].DeepClone();
                    args["captureId"] = state["captureId"]; args["captures"] = state["captures"]; args["selectionDigest"] = state["selectionDigest"];
                    args["exportOptions"] = facts["exportOptions"]; args["allowPartial"] = facts["allowPartial"];
                    Newtonsoft.Json.Linq.JObject group;
                    try { group = bundleCall(efxPlugin, "export.selection", args, null).Item1; }
                    catch (Exception error) when (!uncertain(error)) { knownFailure(error, state, "export.selection"); bundleSave(state); throw; }
                    var outcomes = (group["outcomes"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray();
                    var captures = (Newtonsoft.Json.Linq.JArray)state["captures"];
                    if (outcomes.Count != captures.Count || outcomes.Any(row => !captures.Any(c => c.Value<string>("libraryId") == row.Value<string>("libraryId") &&
                        String.Equals(c.Value<string>("captureId"), row.Value<string>("captureId"), StringComparison.OrdinalIgnoreCase))))
                        throw ferryError("INTEGRITY", "The export group differs from its journaled child identities.");
                    bool complete = group.Value<bool?>("complete") == true;
                    state["outcomes"] = outcomes; state["dependencies"] = group["dependencies"] ?? new Newtonsoft.Json.Linq.JArray(); state["complete"] = complete;
                    if (!complete && facts.Value<bool>("allowPartial") != true)
                    {
                        state["phase"] = "failed"; state["error"] = new Newtonsoft.Json.Linq.JObject { ["code"] = "SELECTION_INCOMPLETE", ["message"] = "A selected native export failed." };
                        bundleSave(state); respond(bundleView(state)); return;
                    }
                    // The export is settled. Describing reads only owned captures, so it can be retried.
                    state["phase"] = "describing"; bundleSave(state);
                }
                else if (phase == "describing")
                {
                    var outcomes = (Newtonsoft.Json.Linq.JArray)state["outcomes"];
                    bool complete = state.Value<bool>("complete");
                    // The manifest, built as src/efx-bundle.mjs builds it.
                    var manifest = new Newtonsoft.Json.Linq.JObject { ["schema"] = "efx-package/1", ["profile"] = facts["profile"], ["selectionDigest"] = state["selectionDigest"],
                        ["complete"] = complete, ["items"] = new Newtonsoft.Json.Linq.JArray(), ["payloads"] = new Newtonsoft.Json.Linq.JArray(),
                        ["dependencies"] = new Newtonsoft.Json.Linq.JArray(), ["requiredFeatures"] = new Newtonsoft.Json.Linq.JArray("native-payloads", "explicit-dependencies") };
                    var sources = new Newtonsoft.Json.Linq.JArray();
                    var listed = (state["dependencies"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray();
                    var viewRequests = ((facts["views"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>().ToArray();
                    if (viewRequests.Length > 0) ((Newtonsoft.Json.Linq.JArray)manifest["requiredFeatures"]).Add("derived-views");
                    foreach (var outcome in outcomes.OfType<Newtonsoft.Json.Linq.JObject>())
                    {
                        var outcomeOptions = (outcome["options"] as Newtonsoft.Json.Linq.JObject) ?? (Newtonsoft.Json.Linq.JObject)facts["exportOptions"];
                        var options = new Newtonsoft.Json.Linq.JObject();
                        foreach (var property in outcomeOptions.Properties()) options[Char.ToUpperInvariant(property.Name[0]) + property.Name.Substring(1)] = property.Value.DeepClone();
                        string libraryId = outcome.Value<string>("libraryId"), captureId = outcome.Value<string>("captureId");
                        string nativeFormat = options.Value<int?>("Format") == 1 ? "efxj" : "efxb";
                        ((Newtonsoft.Json.Linq.JArray)manifest["items"]).Add(new Newtonsoft.Json.Linq.JObject { ["libraryId"] = libraryId, ["captureId"] = captureId,
                            ["status"] = outcome["status"], ["nativeSourceView"] = outcome["nativeSourceView"] ?? "ExportLibrary", ["options"] = options });
                        if (outcome.Value<string>("status") != "captured") continue;
                        var payloadPath = "libraries/" + segment(libraryId) + "/package." + nativeFormat;
                        ((Newtonsoft.Json.Linq.JArray)manifest["payloads"]).Add(new Newtonsoft.Json.Linq.JObject { ["libraryId"] = libraryId, ["captureId"] = captureId,
                            ["nativeFormat"] = nativeFormat, ["nativeMode"] = options["Mode"], ["provenance"] = "ExportLibrary; captured definition and exact native payload",
                            ["path"] = payloadPath, ["role"] = "native", ["byteLength"] = Convert.ToString(outcome.Value<long>("byteLength")), ["sha256"] = outcome["sha256"] });
                        sources.Add(new Newtonsoft.Json.Linq.JObject { ["path"] = payloadPath, ["location"] = new Newtonsoft.Json.Linq.JObject {
                            ["libraryId"] = libraryId, ["representation"] = "package." + nativeFormat, ["captureId"] = captureId },
                            ["byteLength"] = Convert.ToString(outcome.Value<long>("byteLength")), ["sha256"] = outcome["sha256"] });
                        var count = outcome.Value<int?>("referenceCount");
                        var mine = listed.OfType<Newtonsoft.Json.Linq.JObject>().Where(row => row.Value<string>("from") == libraryId).ToArray();
                        if (count.HasValue && mine.Length == count.Value)
                            foreach (var row in mine) ((Newtonsoft.Json.Linq.JArray)manifest["dependencies"]).Add(new Newtonsoft.Json.Linq.JObject { ["from"] = libraryId, ["to"] = row["to"] });
                        else
                        {
                            // Older providers: read the capture's reference view, as the SDK falls back to.
                            var view = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = libraryId, ["representation"] = "references/libraries.json", ["captureId"] = captureId };
                            var snapshotId = Guid.NewGuid().ToString("D");
                            var opened = bundleCall(efxPlugin, "read.begin", new Newtonsoft.Json.Linq.JObject { ["location"] = view, ["snapshotId"] = snapshotId }, null).Item1;
                            try
                            {
                                var length = opened.Value<long>("byteLength");
                                var read = bundleCall(efxPlugin, "read", new Newtonsoft.Json.Linq.JObject { ["location"] = view, ["snapshotId"] = snapshotId, ["offset"] = 0, ["length"] = length }, null);
                                var bytes = Convert.FromBase64String(read.Item2 ?? "");
                                if (bytes.LongLength != length || sha(bytes) != opened.Value<string>("contentSha256")) throw ferryError("INTEGRITY", "Reference view read differs from its snapshot.");
                                var references = parseObject(System.Text.Encoding.UTF8.GetString(bytes));
                                foreach (var reference in (references["content"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray())
                                {
                                    var target = reference.Value<string>("LibraryRef") ?? reference.Value<string>("libraryRef") ?? reference.Value<string>("ReferenceID") ?? reference.Value<string>("referenceID");
                                    if (String.IsNullOrEmpty(target)) throw ferryError("INTEGRITY", "Captured dependency has no exact library identity.");
                                    ((Newtonsoft.Json.Linq.JArray)manifest["dependencies"]).Add(new Newtonsoft.Json.Linq.JObject { ["from"] = libraryId, ["to"] = target });
                                }
                            }
                            finally { bundleCall(efxPlugin, "read.close", new Newtonsoft.Json.Linq.JObject { ["location"] = view, ["snapshotId"] = snapshotId }, null); }
                        }
                        // Derived views of this library: their facts come from a snapshot, the archive reads their bytes.
                        foreach (var derived in viewRequests.Where(v => v.Value<string>("libraryId") == libraryId))
                        {
                            string derivedFunction = derived.Value<string>("functionId"), representation = derived.Value<string>("representation");
                            var derivedLocation = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = libraryId, ["representation"] = representation, ["captureId"] = captureId };
                            if (derivedFunction != null) derivedLocation["functionId"] = derivedFunction;
                            var derivedSnapshot = Guid.NewGuid().ToString("D");
                            var derivedFacts = bundleCall(efxPlugin, "read.begin", new Newtonsoft.Json.Linq.JObject { ["location"] = derivedLocation, ["snapshotId"] = derivedSnapshot }, null).Item1;
                            var derivedClosed = bundleCall(efxPlugin, "read.close", new Newtonsoft.Json.Linq.JObject { ["location"] = derivedLocation, ["snapshotId"] = derivedSnapshot }, null).Item1;
                            if (derivedClosed.Value<bool?>("closed") != true) throw ferryError("CLEANUP_PENDING", "Efx did not confirm view snapshot closure.");
                            if (!goodHash(derivedFacts.Value<string>("contentSha256"))) throw ferryError("INTEGRITY", "A view snapshot has no content hash.");
                            var derivedPath = "libraries/" + segment(libraryId) + "/views/" + (derivedFunction == null ? "library" : "functions/" + segment(derivedFunction)) + "/" +
                                String.Join("/", representation.Split('/').Select(segment));
                            var derivedLength = Convert.ToString(derivedFacts.Value<long>("byteLength"));
                            ((Newtonsoft.Json.Linq.JArray)manifest["payloads"]).Add(new Newtonsoft.Json.Linq.JObject { ["libraryId"] = libraryId, ["captureId"] = captureId,
                                ["nativeFormat"] = nativeFormat, ["nativeMode"] = options["Mode"], ["provenance"] = "ExportLibrary; captured definition and exact native payload",
                                ["path"] = derivedPath, ["role"] = "derived", ["byteLength"] = derivedLength, ["sha256"] = derivedFacts["contentSha256"] });
                            sources.Add(new Newtonsoft.Json.Linq.JObject { ["path"] = derivedPath, ["location"] = derivedLocation, ["byteLength"] = derivedLength, ["sha256"] = derivedFacts["contentSha256"] });
                        }
                    }
                    // A view whose library was not captured: allowed only for a partial bundle, which is then incomplete.
                    if (viewRequests.Any(v => !((Newtonsoft.Json.Linq.JArray)manifest["items"]).Any(i => i.Value<string>("libraryId") == v.Value<string>("libraryId") && i.Value<string>("status") == "captured")))
                    {
                        if (facts.Value<bool>("allowPartial") != true)
                        {
                            state["phase"] = "failed"; state["error"] = new Newtonsoft.Json.Linq.JObject { ["code"] = "SELECTION_INCOMPLETE", ["message"] = "A requested view has no successful capture." };
                            bundleSave(state); respond(bundleView(state)); return;
                        }
                        manifest["complete"] = false; complete = false;
                    }
                    state["sources"] = sources; state["complete"] = complete;
                    state["manifestJson"] = manifest.ToString(Newtonsoft.Json.Formatting.None);
                    state["phase"] = "staging"; bundleSave(state);
                }
                else if (phase == "staging")
                {
                    // Owned input staging is resumable by the provider: input.begin with the same identity reports accepted bytes.
                    var bytes = System.Text.Encoding.UTF8.GetBytes(state.Value<string>("manifestJson"));
                    var checksum = sha(bytes);
                    state["inputOpen"] = true; bundleSave(state);
                    var begun = bundleCall(efxPlugin, "input.begin", new Newtonsoft.Json.Linq.JObject { ["inputId"] = state["inputId"], ["byteLength"] = Convert.ToString(bytes.LongLength), ["sha256"] = checksum }, null).Item1;
                    long accepted = begun.Value<long>("acceptedBytes");
                    // One provider default chunk (plugins/managed/OwnedIO.cs): a request size, not a ceiling on the manifest.
                    const int chunk = 1024 * 1024;
                    for (long offset = accepted; offset < bytes.LongLength;)
                    {
                        int size = (int)Math.Min(chunk, bytes.LongLength - offset);
                        var part = new byte[size]; Array.Copy(bytes, offset, part, 0, size);
                        var written = bundleCall(efxPlugin, "input.write", new Newtonsoft.Json.Linq.JObject { ["inputId"] = state["inputId"], ["offset"] = Convert.ToString(offset), ["chunkSha256"] = sha(part) },
                            Convert.ToBase64String(part)).Item1;
                        if (written.Value<long>("acceptedBytes") != offset + size) throw ferryError("INTEGRITY", "Invalid input write receipt.");
                        offset += size;
                    }
                    var sealedInput = bundleCall(efxPlugin, "input.seal", new Newtonsoft.Json.Linq.JObject { ["inputId"] = state["inputId"] }, null).Item1;
                    if (sealedInput.Value<bool?>("sealed") != true || sealedInput.Value<long>("acceptedBytes") != bytes.LongLength) throw ferryError("INTEGRITY", "Input seal was not verified.");
                    state["manifestSha256"] = checksum; state["manifestByteLength"] = Convert.ToString(bytes.LongLength);
                    state["phase"] = "archiving"; bundleSave(state);
                }
                else if (phase == "archiving")
                {
                    state["phase"] = "archiveIntent"; bundleSave(state);
                    var entries = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["entryName"] = "manifest.json", ["kind"] = "file", ["sourceKey"] = "s0" });
                    var sourceRows = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject { ["sourceKey"] = "s0", ["plugin"] = efxPlugin, ["expectedRevision"] = state["manifestSha256"] });
                    var sourceLocations = new Newtonsoft.Json.Linq.JObject { ["s0"] = new Newtonsoft.Json.Linq.JObject { ["inputId"] = state["inputId"] } };
                    int index = 1;
                    foreach (var source in ((Newtonsoft.Json.Linq.JArray)state["sources"]).OfType<Newtonsoft.Json.Linq.JObject>())
                    {
                        var key = "s" + (index++).ToString();
                        entries.Add(new Newtonsoft.Json.Linq.JObject { ["entryName"] = source["path"], ["kind"] = "file", ["sourceKey"] = key });
                        sourceRows.Add(new Newtonsoft.Json.Linq.JObject { ["sourceKey"] = key, ["plugin"] = efxPlugin });
                        sourceLocations[key] = source["location"];
                    }
                    var args = new Newtonsoft.Json.Linq.JObject { ["requestId"] = state["archiveRequestId"], ["namePolicy"] = "exact", ["entries"] = entries,
                        ["sources"] = sourceRows, ["sourceLocations"] = sourceLocations };
                    if (facts["fileName"] != null && facts["fileName"].Type == Newtonsoft.Json.Linq.JTokenType.String) args["fileName"] = facts["fileName"];
                    Newtonsoft.Json.Linq.JObject created;
                    try { created = bundleCall(facts.Value<string>("archivePlugin"), "archive.create", args, null).Item1; }
                    catch (Exception error) when (!uncertain(error)) { knownFailure(error, state, "archive.create"); bundleSave(state); throw; }
                    if (created["location"] == null || created["rootLocation"] == null || !goodHash(created.Value<string>("sha256")))
                        throw ferryError("INTEGRITY", "The archive provider returned no verified archive.");
                    state["archive"] = new Newtonsoft.Json.Linq.JObject { ["plugin"] = facts["archivePlugin"], ["location"] = created["location"],
                        ["rootLocation"] = created["rootLocation"], ["sha256"] = created["sha256"], ["byteLength"] = created["byteLength"] };
                    state["phase"] = "verifying"; bundleSave(state);
                }
                else if (phase == "verifying")
                {
                    // Every entry must be exactly what the manifest declares, read through a snapshot of the archive.
                    var archive = (Newtonsoft.Json.Linq.JObject)state["archive"];
                    var plugin = archive.Value<string>("plugin");
                    var expected = new System.Collections.Generic.Dictionary<string, Tuple<string, string>>(StringComparer.Ordinal);
                    expected["manifest.json"] = Tuple.Create(state.Value<string>("manifestByteLength"), state.Value<string>("manifestSha256"));
                    foreach (var source in ((Newtonsoft.Json.Linq.JArray)state["sources"]).OfType<Newtonsoft.Json.Linq.JObject>())
                        expected[source.Value<string>("path")] = Tuple.Create(source.Value<string>("byteLength"), source.Value<string>("sha256"));
                    var observed = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                    var cursors = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
                    string cursor = null;
                    var parts = parseAddress(plugin);
                    do
                    {
                        var listArgs = new Newtonsoft.Json.Linq.JObject { ["location"] = archive["rootLocation"], ["recursive"] = true, ["kind"] = "file", ["pageSize"] = expected.Count };
                        if (cursor != null) listArgs["cursor"] = cursor;
                        getDescriptor(plugin); // Admission check: invoke below bypasses bundleCall, which would unwrap the listing.
                        var listing = parseObject(invoke(parts.Item1, parts.Item2, "list", listArgs.ToString(Newtonsoft.Json.Formatting.None)).Item1);
                        foreach (var file in ((listing["files"] as Newtonsoft.Json.Linq.JArray) ?? new Newtonsoft.Json.Linq.JArray()).OfType<Newtonsoft.Json.Linq.JObject>())
                        {
                            var fileLocation = (Newtonsoft.Json.Linq.JObject)file["location"];
                            var entryPath = fileLocation.Value<string>("path");
                            Tuple<string, string> want;
                            if (entryPath == null || !expected.TryGetValue(entryPath, out want) || !observed.Add(entryPath)) throw ferryError("INTEGRITY", "The archive contains an undeclared or duplicate entry.");
                            var snapshotId = Guid.NewGuid().ToString("D");
                            var entryFacts = bundleCall(plugin, "read.begin", new Newtonsoft.Json.Linq.JObject { ["location"] = fileLocation, ["snapshotId"] = snapshotId }, null).Item1;
                            var closed = bundleCall(plugin, "read.close", new Newtonsoft.Json.Linq.JObject { ["location"] = fileLocation, ["snapshotId"] = snapshotId }, null).Item1;
                            if (Convert.ToString(entryFacts.Value<long>("byteLength")) != want.Item1 || entryFacts.Value<string>("contentSha256") != want.Item2)
                                throw ferryError("INTEGRITY", "Archive entry " + entryPath + " differs from its declared capture.");
                            if (closed.Value<bool?>("closed") != true) throw ferryError("CLEANUP_PENDING", "The archive provider did not confirm snapshot closure.");
                        }
                        var next = listing.Value<string>("nextCursor");
                        if (!String.IsNullOrEmpty(next) && !cursors.Add(next)) throw ferryError("INTEGRITY", "The archive listing cursor did not advance.");
                        cursor = String.IsNullOrEmpty(next) ? null : next;
                    } while (cursor != null);
                    if (observed.Count != expected.Count) throw ferryError("INTEGRITY", "The archive inventory is incomplete.");
                    // The bundle no longer needs its input or captures; the archive stays for the caller until bundle.close.
                    var cleanup = new Newtonsoft.Json.Linq.JArray();
                    foreach (var release in new[] { Tuple.Create("input.close", "inputId", "inputOpen"), Tuple.Create("capture.close", "captureId", "captureOpen") })
                    {
                        try { bundleCall(efxPlugin, release.Item1, new Newtonsoft.Json.Linq.JObject { [release.Item2] = state[release.Item2] }, null); state[release.Item3] = false; }
                        catch (Exception error) { cleanup.Add(new Newtonsoft.Json.Linq.JObject { ["operation"] = release.Item1, ["message"] = error.Message }); }
                    }
                    if (cleanup.Count > 0) state["cleanupErrors"] = cleanup;
                    state["phase"] = "ready"; bundleSave(state);
                }
            }
            catch (Exception error)
            {
                var latest = state.Value<string>("phase");
                if (latest.EndsWith("Intent", StringComparison.Ordinal))
                {
                    // The step may have taken effect: record that, and never send it again.
                    state["phase"] = "unknown"; state["unknownStep"] = latest; bundleSave(state);
                    if (!(error.Data["Ferry.v1.Code"] is string)) error.Data["Ferry.v1.Code"] = "OPERATION_UNCERTAIN";
                    error.Data["Ferry.v1.Uncertain"] = true;
                }
                throw;
            }
            respond(bundleView(state)); return;
        }
    }
}
