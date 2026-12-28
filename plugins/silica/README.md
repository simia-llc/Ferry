# Silica acquisition helpers

These files contain Silica's consumer acquisition helpers.
They check the carrier and expose named, typed capabilities.

Ferry renames the `SilicaPayload` parameter `version` to `silicaContractVersion`.
This avoids an enclosing-scope conflict in the older native compiler.
The integration check permits only that identifier substitution.

The native builder embeds these helpers in Sandbox, ZIP, and CustomizationStore.
Each invocation acquires its capabilities once.
It does not retain them across requests.
There is no direct Sandbox.IO fallback.

Builds read these local files.
They do not require another source checkout.
Integration tests can compare them with the separately maintained producer.
Local substitutes do not prove native compilation or permission.
