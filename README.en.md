# TopLapRGB

<div align="center">

<a href="https://github.com/Motu-Z/TopLapRGB/releases"><img alt="Release" src="https://img.shields.io/github/v/release/Motu-Z/TopLapRGB"></a>
<a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/License-Apache_2.0-blue.svg"></a>
<img alt="Platform" src="https://img.shields.io/badge/platform-Windows%20x64-0078d4">
<a href="https://github.com/delip/declauded"><img alt="Declauded" src="https://raw.githubusercontent.com/delip/declauded/main/declauded.svg"></a>

<br>

[中文](README.md) | **English**

</div>

Words like "lightweight" and "beautiful" are cheap—better to see it for yourself.

TopLapRGB aims to be a one-stop lighting control platform for laptop keyboards and other RGB devices. Customize your lighting effects freely, rebuild the frontend UI and interactions however you like, or integrate it directly into your own projects.

The project is still under active construction—thank you for your patience and support. If your device is not supported yet, feel free to open an issue using our template or submit a PR with an adapter.

If it helps you or you simply like it, a free Star is always appreciated!

## Getting Started

TopLapRGB currently supports **Windows x64** only and is still in an early stage. Connected devices include select Tongfang-based laptop keyboards, standard HID LampArray devices, auxiliary lights (Logo / light bar), and the LANGTU T98 external keyboard; Tongfang per-key HID keyboards, `0x1A` EC Logo, and `048D:7001` ITE light bar / Logo are confirmed on real hardware, while the rest remain experimental—see the [compatibility matrix](docs/COMPATIBILITY_MATRIX.md) for identifiers, DMI matching, and verification status.

Download what you need from [Releases](https://github.com/Motu-Z/TopLapRGB/releases):

- `TopLapRGB-vX.Y.Z-win-x64.zip`: Lighting control app, the main program (NativeAOT single-file, no .NET runtime required).
- `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`: Read-only diagnostic tool (bundled only in releases where it changed).

## Documentation

- Compatibility matrix: [`docs/COMPATIBILITY_MATRIX.md`](docs/COMPATIBILITY_MATRIX.md)
- Known limitations & roadmap: [`docs/KNOWN_LIMITATIONS.md`](docs/KNOWN_LIMITATIONS.md)
- Device adapter guide: [`docs/DEVICE_ADAPTER_GUIDE.md`](docs/DEVICE_ADAPTER_GUIDE.md)
- Keyboard layout guide: [`docs/LAYOUT_GUIDE.md`](docs/LAYOUT_GUIDE.md)
- Host integration guide: [`docs/HOST_INTEGRATION_GUIDE.md`](docs/HOST_INTEGRATION_GUIDE.md)
- Architecture: [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)
- Third-party notices: [`docs/THIRD_PARTY_NOTICES.md`](docs/THIRD_PARTY_NOTICES.md)
- Contributing: [`CONTRIBUTING.md`](CONTRIBUTING.md)
- Changelog: [`CHANGELOG.md`](CHANGELOG.md)

## Feedback

- For questions and feature discussions, visit [Discussions](https://github.com/Motu-Z/TopLapRGB/discussions). For bug reports or feature requests, open an issue in [Issues](https://github.com/Motu-Z/TopLapRGB/issues) using the appropriate template. For security vulnerabilities, please use [private security advisories](https://github.com/Motu-Z/TopLapRGB/security/advisories/new).
- To request support for an unsupported laptop or external keyboard, download `TopLapRgb.Diag-vX.Y.Z-win-x64.zip`, run `TopLapRgb.Diag --json`, and submit a "New Device Adapter" issue.

## Building

```bash
cd web && corepack pnpm install --frozen-lockfile && corepack pnpm check && corepack pnpm build
cd .. && dotnet build TopLapRGB.sln -c Release
```

## License

This project is released under the [`Apache-2.0`](LICENSE) license. Attribution for adapted third-party code is listed in [`NOTICE`](NOTICE).

Our voluntary stance is documented separately in the non-binding [Community Commitment](COMMITMENT.md), which does not modify or restrict the Apache License 2.0.
