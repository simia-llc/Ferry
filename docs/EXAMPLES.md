# Examples

Examples require an authenticated caller or Ferry instance.
They contain no connection profile.
Importing an example does not start a transfer.

| Example | Purpose |
|---|---|
| [Transfer recipes](../examples/transfer-recipes.mjs) | Upload, download, listing, metadata, and reconciliation |
| [Report history](../examples/report-history.mjs) | Capture and page the current user's report history |
| [Report workflow](../examples/report-history-workflow.mjs) | Acquire the installed client and download a verified capture |
| [Efx editor](../examples/efx-editor.mjs) | Validate and apply a Function code edit, keeping the full receipt and recovery ID |
| [Evidence XML codec](../examples/UseEvidenceXmlCodec.cs) | Acquire the FerryLogs XML codec once inside a Function and check its typed contract |

Persist recovery IDs before you call these functions.
Supply an output destination that checks the complete bytes.
Keep cleanup results with the primary result.

The transfer recipes use 65,536 bytes as their initial chunk request.
This is a tunable example value.
The server's effective settings can reduce it.
It is not a maximum file size.

Try each example on a test system first.
Test native permissions separately with the intended user.
