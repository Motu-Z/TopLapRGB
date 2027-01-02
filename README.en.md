<div align="center">

# TopLapRGB

A lighting console.

<br>

<a href="https://github.com/Motu-Z/TopLapRGB/releases"><img alt="Release" src="https://img.shields.io/github/v/release/Motu-Z/TopLapRGB?style=flat-square"></a>
<a href="LICENSE"><img alt="License" src="https://img.shields.io/badge/license-Apache_2.0-blue?style=flat-square"></a>
<img alt="Platform" src="https://img.shields.io/badge/platform-Windows_x64-0078d4?style=flat-square">
<a href="https://github.com/delip/declauded"><img alt="Declauded" src="https://raw.githubusercontent.com/delip/declauded/main/declauded.svg"></a>

<br>

[中文](README.md) | **English**

</div>

<p align="center">
  <img src="docs/assets/console-en.webp" alt="TopLapRGB console preview" width="860">
</p>

See it for yourself.

TopLapRGB controls lighting for laptop keyboards and other RGB devices. Customize effects, change the frontend, or integrate it into your own project.

It's still actively being built, so thanks for sticking with it. If your hardware isn't supported yet, feel free to send a device report or open a PR with an adapter.

If it's useful to you—or you just like what it's doing—a star is always appreciated.

## Setup

Windows x64 only for now. Grab what you need from [Releases](https://github.com/Motu-Z/TopLapRGB/releases):

- `TopLapRGB-vX.Y.Z-win-x64.zip` — main app (single-file NativeAOT build, no .NET runtime needed)
- `TopLapRgb.Diag-vX.Y.Z-win-x64.zip` — read-only diagnostic tool (included only in releases where it changes)

## Support

| Status           | Devices                                                                                       |
| ---------------- | --------------------------------------------------------------------------------------------- |
| **Verified**     | Select Tongfang-based per-key HID keyboards, `0x1A` EC Logo, `048D:7001` ITE light bar / Logo, AULA WIN 60 SE |
| **Experimental** | Standard HID LampArray, LANGTU T98, RK R98 RGB 2.0 (wired / 2.4G)                              |

See the [compatibility matrix](docs/COMPATIBILITY_MATRIX.md) for hardware IDs, DMI matching rules, and known limits.

## Docs

| Topic       | Links                                                                                                                                                                         |
| ----------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Status      | [Compatibility matrix](docs/COMPATIBILITY_MATRIX.md)                                                                                                                          |
| Development | [Architecture](docs/ARCHITECTURE.md) · [Device adapters](docs/DEVICE_ADAPTER_GUIDE.md) · [Layouts](docs/LAYOUT_GUIDE.md) · [Host integration](docs/HOST_INTEGRATION_GUIDE.md) |
| Project     | [Changelog](CHANGELOG.md) · [Contributing](.github/CONTRIBUTING.md) · [Third-party notices](docs/THIRD_PARTY_NOTICES.md)                                                      |

## Feedback

- Questions and ideas: [Discussions](https://github.com/Motu-Z/TopLapRGB/discussions)
- Bugs and feature requests: [Issues](https://github.com/Motu-Z/TopLapRGB/issues)
- Security reports: [Private advisories](https://github.com/Motu-Z/TopLapRGB/security/advisories/new)
- **Request a new device:** run `TopLapRgb.Diag --json` and attach the output using the New Device Adapter issue template

## Build

```bash
cd web && corepack pnpm install --frozen-lockfile && corepack pnpm check && corepack pnpm build
cd .. && dotnet build TopLapRGB.sln -c Release
```

## License

Released under [Apache-2.0](LICENSE). Third-party attributions are in [NOTICE](NOTICE). Our [Community Commitment](docs/COMMITMENT.md) is a separate, non-binding statement and does not modify or restrict the license.
