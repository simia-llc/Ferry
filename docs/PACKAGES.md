# Components and library packages

Ferry ships one `.efxj` library package per native library and lane.
There are no Solution Workbench solutions.
Install with Simia Setup, or import the library packages yourself.
Use one native lane throughout the installation.

## Components

The libraries are grouped into components.
Each component has its own version, so an update can name what changed.

| Component | Libraries | Prerequisites |
|---|---|---|
| Core | Ferry, FerryClient | Call |
| Storage | FerryStorage, FerrySandbox, FerryFileTransfer | Core, Silica |
| Archives | FerryZip | Core, Silica |
| Development | FerryEfx, FerryBpm, FerryCustomizationStore, FerryServerReferences | Core, Silica |
| Evidence | FerryLogs, FerryWindowsEvents, FerryPostingLogs, FerryBOExport, FerryDbExport, FerrySsrs | Core, Silica |
| Data | FerryBaq, FerryTable, FerryAttachments | Core |
| Reports | FerryReports, FerryReportStore, FerrySystemMonitor | Core |

Core, Data, and Reports do not require Silica.
Storage, Archives, Development, and Evidence require Silica through at least one included library.
A feature component does not require another feature component for installation.
An operation can require a provider selected by the caller.
For example, a Logs file source needs its selected storage provider.
A source catalog does not grant access or install that provider.

The component split does not change the runtime code or native Function addresses.
The JavaScript SDK remains in Core through FerryClient.
Its optional feature methods remain available, even when their providers are absent.
A missing provider returns `PLUGIN_UNAVAILABLE`.

## Dependencies and downloads

The library packages are in `dist/native/<lane>/` of the release.
Get Silica from [its dist folder](https://github.com/simia-llc/Silica/tree/main/dist).
Install [CallLib and CallUBAQ](https://github.com/simia-llc/Call/tree/main/dist) from the same compatible Call distribution.
Core requires Call contract 1.
Storage, Archives, Development, and Evidence require Silica contract 2.
The native Ferry boundary uses `ferry/2` and I/O contract 1.

Native lanes are `epicor-11.3.200-ef6` (`4.3.200`), `epicor-12.1-ef6` (`5.1.100`), and `epicor-12.2-efcore` (`5.2.100`).
Each lane folder holds a `build-manifest.json` with the SHA-256 of every package.
Check each package against it before import.

## Install

Simia Setup is the recommended route.
It installs Call, Silica and the Ferry libraries in the right order, then sets owners, company mappings and publication.

To import the library packages yourself:

1. Install the matching Call distribution.
2. Install matching Silica, if a selected component needs it.
3. Import the libraries of the selected components in Epicor Function Maintenance, in this order:
   Ferry, FerryClient, then the provider libraries.
   Import the libraries that a library references first.
   [release-pins.json](../scripts/release-pins.json) lists them.
4. Follow the receiving-configuration steps below.

The [install guide](INSTALL.md) gives the detailed import and check procedure.

## Receiving configuration

Export the affected libraries before installation.
Replace only the selected libraries.

All distribution builds use fake company and owner identifiers.
Ferry uses company `FERRYDEMO` and owner `FERRYOWNER`.
Silica uses company `SILICADEMO` and owner `SILICAOWNER`.

Assign valid local owners after import.
Demote a published library before changing its owner.
Restore the intended publication state afterward.
Publish Ferry, FerryClient, and Silica.
Keep provider libraries enabled and unpublished.
Allow the receiving company and remove unused sample mappings.
Do not create real companies or accounts to match the examples.

Verify native compilation and installed source.
Test access with the intended caller.
Test the required operations before production use.
Keep receiving identities out of future distribution builds.

## Updates and removal

[release-components.json](../scripts/release-components.json) records the release, component versions, dependencies and contracts.
[release-pins.json](../scripts/release-pins.json) records the SHA-256 of every qualified library package per lane.
Component versions can change independently.
Keep an installation record of the release and the package hashes you installed.

Update only libraries whose package hashes changed.
These are distribution hashes, not hashes of a receiving export.
Receiving exports can contain different owner, company, and revision metadata.
Check compatibility with all declared dependencies before replacing a library.
Do not install an older package over a newer one.

Export a library before removing it.
Remove only the listed libraries through the supported Function Designer.
Remove dependent components before their prerequisites.
Keep Core while any Ferry feature component remains installed.
Keep Silica while another installed application or component requires it.
Verify actual library absence and remaining provider discovery.

## Build and verify

`scripts/build-native.py` builds the library packages for each lane.
Every released package must equal its pin in [release-pins.json](../scripts/release-pins.json).
To verify a package, compute its SHA-256 and compare it with the `sha256` value for that library and lane:

```text
sha256sum dist/native/<lane>/<Library>.efxj
certutil -hashfile dist\native\<lane>\<Library>.efxj SHA256
```

The first command is for Linux and macOS. The second command is for Windows.
Changed runtime source requires new native qualification and new reviewed pins.
Read [release status](RELEASE-STATUS.md) for evidence limits.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
