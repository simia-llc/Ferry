# Contributing

Issues are welcome.
Open an issue to report a problem or ask a question.
Pull requests are by arrangement: open an issue first to discuss the change.

Report security problems as described in [SECURITY.md](SECURITY.md), not in a public issue.

Do not include company data, credentials, customer records or machine paths in an issue.
Use synthetic identities in examples.

## Build

The build needs Python 3 and Node 22 or later.

1. Build the native packages for each lane in `scripts/native-targets.json`.
   The [installation guide](docs/INSTALL.md) shows the command.
   The released packages use company `FERRYDEMO` and owner `FERRYOWNER`.
2. Compare each built package with its SHA-256 in `scripts/release-pins.json`.
   The [package guide](docs/PACKAGES.md#build-and-verify) describes the check.

`release-manifest.json` records the SHA-256 of each file in this repository.
