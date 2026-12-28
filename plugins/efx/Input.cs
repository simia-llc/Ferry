if (op.StartsWith("input.", StringComparison.Ordinal))
{
    string id = required("inputId");
    withOwned(id, op == "input.begin", () =>
    {
        if (op == "input.begin")
        {
            long size = Int64.Parse(required("byteLength"), System.Globalization.CultureInfo.InvariantCulture);
            string checksum = required("sha256");
            if (size < 0 || !System.Text.RegularExpressions.Regex.IsMatch(checksum, "^[a-f0-9]{64}$")) throw ferryError("INVALID_REQUEST", "Input needs its exact length and SHA-256.");
            var facts = new Newtonsoft.Json.Linq.JObject { ["kind"] = "input", ["byteLength"] = size, ["sha256"] = checksum };
            if (!exists(id, "intent.json"))
            {
                createIntent(id, facts); writeBytes(id, "input.bin", new byte[0]);
                saveOwned(id, "input.json", new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["acceptedBytes"] = 0L, ["sealed"] = false });
            }
            else if (!Newtonsoft.Json.Linq.JToken.DeepEquals(loadOwned(id, "intent.json")["facts"], facts)) throw ferryError("CONFLICT", "Input ID has different immutable facts.");
            respond(loadOwned(id, "input.json")); return;
        }
        var state = loadOwned(id, "input.json");
        if (op == "input.write")
        {
            if (state.Value<bool>("sealed")) throw ferryError("CONFLICT", "A sealed input is immutable.");
            byte[] bytes = Convert.FromBase64String(iBase64 ?? "");
            long offset = Int64.Parse(required("offset"), System.Globalization.CultureInfo.InvariantCulture);
            if (offset < 0 || bytes.Length == 0 || offset > state.Value<long>("acceptedBytes") || bytes.LongLength > state["facts"].Value<long>("byteLength") - offset || sha(bytes) != required("chunkSha256")) throw ferryError("INTEGRITY", "Input range or chunk digest is invalid.");
            using (var stream = Sandbox.IO.File.Open(ownedPath(id, "input.bin"), System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
            {
                if (stream.Length != state.Value<long>("acceptedBytes")) throw ferryError("INPUT_INCOMPLETE", "Input checkpoint and bytes disagree; reconcile this input instead of appending.");
                stream.Position = offset;
                if (offset < stream.Length)
                {
                    if (bytes.LongLength > stream.Length - offset) throw ferryError("CONFLICT", "A repeated input chunk may not overlap new content.");
                    foreach (byte value in bytes) if (stream.ReadByte() != value) throw ferryError("CONFLICT", "Repeated input bytes differ.");
                }
                else { stream.Write(bytes, 0, bytes.Length); stream.Flush(); state["acceptedBytes"] = stream.Length; saveOwned(id, "input.json", state); }
            }
        }
        else if (op == "input.seal")
        {
            using (var stream = Sandbox.IO.File.OpenRead(ownedPath(id, "input.bin")))
            using (var hash = System.Security.Cryptography.SHA256.Create())
            {
                string actual = BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                if (stream.Length != state["facts"].Value<long>("byteLength") || actual != state["facts"].Value<string>("sha256")) throw ferryError("INTEGRITY", "Staged input verification failed.");
            }
            state["sealed"] = true; saveOwned(id, "input.json", state);
        }
        else if (op == "input.close")
        {
            // Input closure retains the identity tombstone. It never installs/deletes a library.
            if (exists(id, "input.bin")) Sandbox.IO.File.Delete(ownedPath(id, "input.bin"));
            state["closed"] = true; saveOwned(id, "input.json", state);
        }
        else if (op != "input.status") throw ferryError("INVALID_REQUEST", "Unknown input operation.");
        respond(state);
    });
    return;
}
Func<string, byte[]> verifiedInput = id =>
{
    var state = loadOwned(id, "input.json");
    if (state.Value<bool?>("sealed") != true || state.Value<bool?>("closed") == true) throw ferryError("INPUT_INCOMPLETE", "Import requires a retained verified sealed input.");
    byte[] bytes;
    using (var stream = Sandbox.IO.File.OpenRead(ownedPath(id, "input.bin")))
    {
        // Native ImportLibrary/InstallLibrary require byte[]; Int32 is the native representation constraint.
        if (stream.Length > Int32.MaxValue) throw ferryError("NATIVE_REPRESENTATION", "The native libraryPackage byte[] cannot represent this stream length.");
        bytes = new byte[(int)stream.Length];
        for (int received = 0; received < bytes.Length;)
        { int n = stream.Read(bytes, received, bytes.Length - received); if (n == 0) throw ferryError("INTEGRITY", "Short staged input read."); received += n; }
    }
    if (bytes.LongLength != state["facts"].Value<long>("byteLength") || sha(bytes) != state["facts"].Value<string>("sha256")) throw ferryError("INTEGRITY", "The sealed input changed.");
    return bytes;
};
__EFX_PACKAGES__
if (op == "import.inspect" || op == "import.preview" || op == "import.apply" || op == "install.apply" || op == "import.managed")
{
    string input = required("inputId"); byte[] bytes = null; Newtonsoft.Json.Linq.JObject wrapper = null;
    withOwned(input, false, () =>
    {
        if (loadOwned(input, "input.json")["facts"].Value<string>("sha256") != required("inputSha256")) throw ferryError("CONFLICT", "Input digest changed.");
        var selected = unwrapInput(input, a.Value<string>("payloadPath")); bytes = selected.Item1; wrapper = selected.Item2;
    });
    if (wrapper == null && sha(bytes) != required("inputSha256")) throw ferryError("CONFLICT", "Input digest differs from the selected immutable input.");
    if (op == "import.inspect" || op == "import.preview")
    {
        var inputFacts = loadOwned(input, "input.json")["facts"];
        var inspection = new Newtonsoft.Json.Linq.JObject { ["inputId"] = input, ["sha256"] = inputFacts["sha256"], ["byteLength"] = inputFacts["byteLength"],
            ["nativeValidationInvoked"] = false, ["format"] = "opaque-native-package", ["installationSuitability"] = "unqualified" };
        // EFXJ parsing is inspection only. It confers no trust and executes no native authoring service.
        try
        {
            if (bytes == null) throw new Newtonsoft.Json.JsonReaderException("A wrapper has no selected payload.");
            var package = inspectNativePackage(bytes);
            inspection["format"] = bytes.Length >= 2 && bytes[0] == 0xef && bytes[1] == 1 ? "efxb" : "efxj"; inspection["nativeMode"] = package["Mode"]?.DeepClone();
            inspection["libraryId"] = package["LibraryId"]?.DeepClone(); inspection["version"] = package["Version"]?.DeepClone();
            inspection["installationSuitability"] = package.Value<string>("Mode") == "Backup" ? "backup-import-only; native InstallLibrary rejected in target research" : package.Value<string>("Mode") == "Package" ? "distribution; native install validation required" : "unknown-native-mode";
        }
        catch (Newtonsoft.Json.JsonReaderException) { /* Binary native input remains opaque; do not infer suitability from its extension. */ }
        if (wrapper != null) { inspection["wrapper"] = wrapper; inspection["format"] = "efx-wrapper/1"; }
        if (op == "import.preview")
        {
            var target = required("libraryId");
            object observed = null; this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => observed = svc.GetLibrary(target));
            var observedDefinition = Newtonsoft.Json.Linq.JObject.FromObject(observed); nativeDefinition(observedDefinition);
            inspection["targetDigest"] = digest(observedDefinition); inspection["targetLibraryId"] = target;
            inspection["options"] = options.DeepClone(); inspection["nativeMethod"] = required("nativeMethod"); inspection["payloadPath"] = a.Value<string>("payloadPath");
            inspection["conditionalReplacement"] = false; inspection["planDigest"] = digest(inspection);
            string planId = required("planId"), planFile = "plan-" + ownedId(planId).ToString("N") + ".json";
            withOwned(input, false, () =>
            {
                if (exists(input, planFile) && loadOwned(input, planFile).Value<string>("planDigest") != inspection.Value<string>("planDigest")) throw ferryError("CONFLICT", "Preview plan identity has changed facts.");
                if (!exists(input, planFile)) saveOwned(input, planFile, inspection);
            });
            inspection["planId"] = planId;
        }
        respond(inspection); return;
    }
    if (bytes == null) throw ferryError("INVALID_REQUEST", "A wrapped import needs one explicit native payloadPath.");
    string targetId = required("libraryId");
    string nativeMethod = op == "install.apply" ? "InstallLibrary" : "ImportLibrary";
    string managedTargetDigest = null;
    if (op == "import.managed")
    {
        var plan = loadOwned(input, "plan-" + ownedId(required("planId")).ToString("N") + ".json");
        managedTargetDigest = plan.Value<string>("targetDigest");
        if (required("planDigest") != plan.Value<string>("planDigest") || plan.Value<string>("sha256") != required("inputSha256") ||
            plan.Value<string>("targetLibraryId") != targetId || plan.Value<string>("payloadPath") != a.Value<string>("payloadPath") || !Newtonsoft.Json.Linq.JToken.DeepEquals(plan["options"], options)) throw ferryError("CONFLICT", "Managed apply does not match its immutable preview.");
        nativeMethod = plan.Value<string>("nativeMethod");
        if (nativeMethod != "ImportLibrary" && nativeMethod != "InstallLibrary") throw ferryError("INVALID_REQUEST", "Preview native method is not an import/install operation.");
        if (digest(readLibrary(targetId)) != plan.Value<string>("targetDigest")) throw ferryError("CONFLICT", "The preview target changed. Preserve it and make a new preview.");
    }
    if (nativeMethod == "InstallLibrary" && inspectNativePackage(bytes).Value<string>("Mode") != "Package") throw ferryError("PACKAGE_NOT_INSTALLABLE", "Native backup exports are import inputs; this target requires a distribution package for InstallLibrary.");
    if (nativeMethod == "InstallLibrary" && inspectNativePackage(bytes).Value<string>("LibraryId") != targetId) throw ferryError("CONFLICT", "Install target differs from the native package identity.");
    if (nativeMethod == "ImportLibrary" && (string)option(options, "NewLibraryId") != targetId) throw ferryError("INVALID_REQUEST", "Import NewLibraryId must match the explicit target.");
    var nativeImportOptions = nativeMethod == "ImportLibrary" ? makeImportOptions(options) : null;
    var nativeInstallOptions = nativeMethod == "InstallLibrary" ? makeInstallOptions(options) : null;
    if (op == "import.managed" && a.Value<string>("backupCaptureId") != null && ownedId(a.Value<string>("backupCaptureId")) == ownedId(required("operationId"))) throw ferryError("CONFLICT", "Backup capture and native mutation need distinct identities.");
    mutate(required("operationId"), targetId, () =>
    {
        object result = null; Newtonsoft.Json.Linq.JObject backupReceipt = null;
        if (op == "import.managed")
        {
            var before = readLibrary(targetId);
            // Recheck the preview target inside the guarded effect, before backup or import.
            // The earlier check leaves a window in which another writer can change the target.
            if (digest(before) != managedTargetDigest) throw ferryError("CONFLICT", "The preview target changed. Preserve it and make a new preview.");
            if (before["EfxLibrary"].Any())
            {
                string backupId = required("backupCaptureId"); var backupOptions = a["backupOptions"] as Newtonsoft.Json.Linq.JObject;
                if (backupOptions == null || optionInt(backupOptions, "Mode") != 0) throw ferryError("INVALID_REQUEST", "Managed replacement needs explicit native backup options.");
                withOwned(backupId, true, () =>
                {
                    if (exists(backupId, "intent.json")) throw ferryError("CONFLICT", "Backup identity is already used; it cannot be regenerated.");
                    backupOptions = Newtonsoft.Json.Linq.JObject.FromObject(makeExportOptions(backupOptions));
                    var facts = new Newtonsoft.Json.Linq.JObject { ["libraryId"] = targetId, ["operation"] = "export.capture", ["options"] = backupOptions };
                    createIntent(backupId, facts); byte[] backupBytes = null;
                    this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc => backupBytes = svc.ExportLibrary(targetId, makeExportOptions(backupOptions)));
                    writeBytes(backupId, "payload.bin", backupBytes);
                    var captured = new Newtonsoft.Json.Linq.JObject { ["facts"] = facts, ["definition"] = before, ["definitionDigest"] = digest(before),
                        ["byteLength"] = backupBytes.LongLength, ["sha256"] = sha(backupBytes), ["consistency"] = "separate-native-package-and-definition" };
                    saveOwned(backupId, "capture.json", captured); backupReceipt = Newtonsoft.Json.Linq.JObject.FromObject(captureReceipt(backupId, captured));
                });
            }
        }
        this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
        {
            bridgeNativeEffectInvoked = true;
            if (nativeMethod == "ImportLibrary") result = svc.ImportLibrary(bytes, nativeImportOptions);
            else result = svc.InstallLibrary(bytes, nativeInstallOptions);
        });
        // A returned BOUpdErrorTableset can report a partial import without throwing.
        var output = result == null ? new Newtonsoft.Json.Linq.JObject { ["nativeApplyReturned"] = true } : nativeUpdateErrors(result, "Native " + nativeMethod);
        if (backupReceipt != null) output["backup"] = backupReceipt;
        return output;
    }, null);
    return;
}
