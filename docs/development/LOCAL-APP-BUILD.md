# Private local app candidate

`tools/Build-LocalApp.ps1` compiles and packages the managed WPF app with its
`roomflow-host.exe` native engine. It does not launch either executable, run
device tests, upload files, or overwrite an earlier candidate. Use a stable
source snapshot: the script rejects a source manifest change during the build.

Run in PowerShell 7 on Windows x64 with the .NET SDK selected by `global.json`,
the pinned Rust/MSVC toolchain, and a populated private Cargo cache:

```powershell
./tools/Build-LocalApp.ps1 `
    -SourceRoot '<absolute source snapshot>' `
    -OutputRoot '<new absolute candidate directory outside source>' `
    -CargoExecutable '<pinned toolchain>/bin/cargo.exe' `
    -CargoHome '<populated private Cargo cache>' `
    -RustCompiler '<pinned toolchain>/bin/rustc.exe' `
    -RustupHome '<private Rustup directory>'
```

The native build uses locked offline resolution and `+crt-static`, selects
`roomflow-host` and its explicit `mf-aac` dependency, and rejects a selected
FDK dependency. The .NET restore uses locked dependencies; publish bundles the
.NET and Windows Desktop runtimes for `win-x64`. No driver is installed.

`publish/win-x64` contains the app, native host, host hash/protocol manifest and
OpenAir license notice. `evidence` retains compiler versions, command exit codes,
before/after source manifests, Cargo lock and complete published-file hashes.
`qualification/win-x64` contains the separate self-contained checkpoint console;
its complete manifest is retained separately and it is never launched by the build.
Interrupted or failed builds remain incomplete candidates in their own directory;
success is recorded only by the final `local-build-result.json`.

These files establish compile and package inspection only. Independent review,
native process/capture/routing qualification, actual receiver operation and
listening acceptance remain separate. The local-only mandate and the original
failed/consumed cases remain unchanged; this build script grants no execution
authority and renews no trial.
