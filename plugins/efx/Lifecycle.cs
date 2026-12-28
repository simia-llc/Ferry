if (op.StartsWith("lifecycle.", StringComparison.Ordinal) || op == "owner.change")
{
    if (op == "lifecycle.regenerateAll") throw ferryError("UNQUALIFIED_OPERATION", "Tenant-wide regeneration is not offered: its effect cannot be bounded or verified.");
    string target = required("libraryId");
    var expected = getLibrary(target); // Fresh native access before the requested effect.
    var library = (Newtonsoft.Json.Linq.JObject)expected["EfxLibrary"][0];
    library["RowMod"] = op == "lifecycle.uninstall" ? "D" : "U";
    if (op == "lifecycle.promote" || op == "lifecycle.demote") { library["Published"] = op == "lifecycle.promote"; library["Frozen"] = op == "lifecycle.promote"; }
    // ChangeOwner also recomputes Frozen from the new owner.
    // A library owned by another user reads back frozen, and unfrozen when handed back.
    // So owner.change verifies Owner and every other field, but not Frozen.
    if (op == "owner.change") { library["Owner"] = required("userId"); library.Remove("Frozen"); }
    // The ordinary definition comparison excludes native lock tokens and cannot
    // prove regeneration. So lock, release and regenerate pass no expected definition:
    // the receipt keeps the successful method result without claiming that
    // unchanged unrelated fields verify these effects.
    mutate(required("operationId"), target, () =>
    {
        // Uninstall and regeneration return a BOUpdErrorTableset. The other methods return nothing.
        object lifecycleReturned = null;
        this.CallService<Ice.Contracts.EfxLibraryDesignerSvcContract>(svc =>
        {
            bridgeNativeEffectInvoked = true;
            switch (op)
            {
                case "lifecycle.promote": svc.PromoteToProduction(target); break;
                case "lifecycle.demote": svc.DemoteFromProduction(target); break;
                case "lifecycle.uninstall": lifecycleReturned = svc.UninstallLibrary(target); break;
                case "owner.change": svc.ChangeOwner(target, required("userId")); break;
                case "lifecycle.lock": svc.LockLibrary(target); break;
                case "lifecycle.release": svc.ReleaseLibrary(target); break;
                case "lifecycle.regenerate": lifecycleReturned = svc.RegenerateLibrary(target); break;
                default: throw ferryError("INVALID_REQUEST", "Unknown lifecycle action.");
            }
        });
        var lifecycleOutput = new Newtonsoft.Json.Linq.JObject { ["nativeApplyReturned"] = true, ["operation"] = op };
        // Error rows make the receipt uncertain. Other returned rows stay in the receipt as nativeUpdate.
        if (lifecycleReturned != null) lifecycleOutput["nativeUpdate"] = nativeUpdateErrors(lifecycleReturned, "Native " + op);
        return lifecycleOutput;
    }, new[] { "lifecycle.lock", "lifecycle.release", "lifecycle.regenerate" }.Contains(op) ? null : expected);
    return;
}
