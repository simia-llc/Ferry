# I/O extension contract 1

This extension adds capabilities to `ferry/2` and provider contract 1.
The host advertises `ioContractVersion: 1` only when its coordinator is installed.
A descriptor does not prove permission, atomicity, or native qualification.

## Descriptor tables

`IoOperations`, `IoPolicies`, `IoConditions`, `IoMetadata`, and `IoRelations` contain scalar rows joined by `PluginId`.
`src/io-contract.mjs` checks their identities.
Duplicate identities are invalid.
Unknown facts remain null or `unknown`.
Do not infer missing capabilities from a provider name.

## Intent encoding

Each value uses a type tag, decimal UTF-8 byte count, colon, and content.

| Tag | Value |
|---|---|
| `n` | Null |
| `b` | Boolean, encoded as `1` or `0` |
| `s` | String |
| `d` | Exact integer |
| `f` | Nonintegral binary64 number |
| `a` | Ordered array |
| `o` | Object |

Sort object keys by ordinal UTF-16 code units.
Encode each key as a string before its value.
Containers concatenate their encoded child records.

Integers use invariant decimal text.
Normalize negative zero to zero.
Reject unsafe integers.

Nonintegral numbers use sixteen lowercase hexadecimal digits.
These digits represent their IEEE-754 bits in network byte order.
This format avoids differences between JavaScript and native decimal formatting.

Nonfinite values, undefined values, functions, and non-plain objects are invalid.
The coordinator normalizes identity GUIDs to 32 lowercase hexadecimal characters.
Ordinary strings preserve case.
SHA-256 of the encoded bytes is the intent digest.
Missing fields differ from null fields.

## Ownership and recovery

New owned resources require retained caller identities.
A lost response can leave an uncertain outcome.
Keep the identity for inspection.
A descriptor cannot reduce a known mutation's effects.

Successful discovery replaces the complete provider generation.
A failed refresh must not authorize a new mutation.

The [schema index](schema.json) defines table identities, scalar rules, and coordinator phases.
It does not define JSON-in-string transport.
Nested values use the existing typed table paths and collection markers.
Batch dependency rows contain scalar `ItemId` values.
Metadata action rows use explicit type discriminators.
