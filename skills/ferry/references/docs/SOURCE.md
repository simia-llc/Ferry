# Source map

| Path | Responsibility |
|---|---|
| `src/` | JavaScript SDK, typed wire conversion, and client orchestration |
| `types/` | Public TypeScript declarations |
| `server/` | Native host and local host adapters |
| `plugins/` | Providers and shared native helpers |
| `contracts/` | Operation and capability definitions, including [browse sections](BROWSE.md) |
| `scripts/native_fields.py` | Field profiles for the native rows the Efx and Bpm providers save |
| `scripts/` | Native package builder, release components and library pins |
| `examples/` | SDK examples |
| `dist/native/` | Generated packages and browser bundles |

## Composition

`typed_contract.py` composes native source fragments.
It applies the selected database and native API adapters.
`TypedBridge.template.cs` exposes the public DataSet boundary.

The core uses JSON strings internally.
These internal strings are not the public wire contract.

Each supported Epicor version is a lane in `native-targets.json`, loaded by `lanes.py`.
A lane names a native API generation from `native_api.py` and an Entity Framework flavor from `entity_framework.py`.
`native_api.py` adapts known differences in the 4.3.200 services.
`entity_framework.py` holds the EF6 query rewrites and reference changes.
Keep API selection separate from EF6 or EF Core selection.
The two choices describe different compatibility boundaries.
A new version that reuses existing modules is a new lane entry only.

## Shared rules

The host owns transfer coordination.
Providers own storage identity and storage effects.
Applications own authentication and business policy.

A retained receipt records an operation.
It does not replace native authorization.
Recheck access when the provider contract requires it.

A metadata reader must close before another query starts on the same context.
Do not require multiple active result sets to make provider code work.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
