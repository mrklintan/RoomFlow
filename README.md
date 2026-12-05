# RoomFlow

RoomFlow streams Windows system audio to selected AirPlay receivers. You can choose an advertised speaker pair or individual rooms and adjust their volume independently.

## Install on Windows 11 x64

Download and run the per-user MSI from [GitHub Releases](https://github.com/mrklintan/RoomFlow/releases/latest). Start RoomFlow from the Start menu, select your receivers and click **Start**. Use **Stop** before changing the selection. The installer includes the .NET desktop runtime.

## Release 1.0.41

Each Start uses the selected endpoints for the duration of that session. Stop releases them so the next Start can use a different selection. The audio sender handles partial writes and temporary backpressure. Hardware compatibility depends on the receiver. The installer is version 1.0.41 and preserves the locally tested executable with file version 1.0.40.0.

## Build

Use Windows x64, PowerShell 7, the SDK selected by `global.json`, Rust/MSVC and the pinned Cargo dependencies. See the [build instructions](docs/development/LOCAL-APP-BUILD.md) and [MSI packaging script](packaging/make-installer.py). Build the native host from `native/openair` with `cargo build --locked --release -p roomflow-host`.

## Licenses

Original RoomFlow code is distributed under the [MIT license](LICENSE). The bundled OpenAir host and RoomFlow modifications under `native/openair` are [GPL-3.0-only](native/openair/LICENSE). Third-party components retain their own licenses. The [notices](notices) accompany the installer. The release tag provides the corresponding RoomFlow and OpenAir source.
