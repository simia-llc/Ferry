# Release status

This release contains current source and rebuilt packages for three native API profiles.
Each profile includes the host, browser client, and all 20 public providers.

The release manifest binds each file to its SHA-256.
Each native manifest also binds its packages and embedded Function bodies.
These checks establish package integrity.
They do not establish access or runtime behavior on another installation.

## Library packages

The release provides one library package per Ferry library for each lane.
The components are Core, Storage, Archives, Development, Evidence, Data, and Reports.
It provides no Solution Workbench solutions.
Silica and Call have their own releases.
Read the [package guide](PACKAGES.md) for membership, prerequisites, updates, and removal.

Package verification covers library membership, fake identities, and hashes.
Environment records and installation evidence are not part of this distribution.
Verify compilation, access, and required operations on the receiving system.

## Required checks

Check these evidence levels separately:

1. Source review.
2. Package structure and hashes.
3. Native import and compilation.
4. Complete source and signature readback.
5. Authenticated operations.
6. Cleanup of owned test resources.
7. Application and intended-user acceptance.

## Known boundaries

WindowsEvents needs a Windows host with accessible event channels.
PostingLogs needs posting logging and native access.
An empty result does not prove that a source is unavailable.

SSRS exposes current-user Epicor report history.
It does not expose SQL report-server execution logs or separate rendering-phase timings.

The classic BPM profile refuses native writes except directive copy.
Some editor and lifecycle operations differ between native APIs.
Check the installed descriptor and operation contract.

FileStore and some native service responses buffer whole objects.
Chunked transport does not remove that allocation.
ZIP field widths and numeric types impose representation constraints.
Backend capacity requires separate measurement.

## Dependency verification

Read the [dependency requirements](INSTALL.md#dependencies) before installation.
The repository includes three Ferry build lanes.
That inventory does not prove that every external dependency has a matching package or receiving-host qualification.
Silica publishes native package targets `4.3.200`, `5.1.100`, and `5.2.100`.
Package availability does not establish receiving-host compilation or runtime behavior.

Epicor is a trademark or registered trademark of Epicor Software Corporation registered in the United States and other countries. Kinetic is a brand of Epicor Software Corporation. Simia is independent and not affiliated with Epicor.
