# Package reference

Read the [installation procedures](../PACKAGES.md).
Ferry ships one EFXJ package per library and lane in `dist/native/<lane>/`.
There are no Solution Workbench solutions.
Simia Setup is the recommended install route.
Manual import in Epicor Function Maintenance remains documented.
Use [release-components.json](../../scripts/release-components.json) as the component registry.
Use [release-pins.json](../../scripts/release-pins.json) as the qualified library pins.

`scripts/release_components.py` resolves prerequisites, validates native library dependencies and gives an import order.
Verify a package by comparing its SHA-256 with its `sha256` pin for the same lane.

Core contains Ferry and FerryClient.
Storage, Archives, Development, and Evidence each require Core and Silica.
Data and Reports each require Core only.
Core requires Call contract 1 through CallLib and its matching CallUBAQ.
Call and Silica are external prerequisites with their own releases.

The `requires` field lists component prerequisites.
Resolve prerequisites before installation.
The `libraries` field is the exact installation scope.
In the pins, `sha256` identifies the qualified EFXJ package and `references` lists the libraries it references.
Import referenced libraries first.
Do not compare hashes across different native lanes.

Component version and contract version have different meanings.
A component version identifies released content.
A contract version identifies an interface requirement.
Neither value proves native permissions or runtime acceptance.

Fake company metadata is mandatory in distribution packages.
Receiving configuration belongs only in installed copies.
Ferry, FerryClient, and Silica are published entry points.
Provider libraries remain unpublished.
Preserve unrelated libraries during removal.
Verify provider absence through native readback and host discovery.

Read the [source map](../SOURCE.md) for code ownership.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
