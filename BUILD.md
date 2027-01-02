# Building RelayHub 1.3.0

Use Windows x64, PowerShell 7.2+, the .NET 10 SDK and a JDK with java and javac on PATH (tested with JDK 25). Run the following from the repository root. Network access is required to restore dependencies.

    node guide.cjs
    dotnet build Multiplayer.csproj
    dotnet publish Multiplayer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o dist/server
    pwsh -NoProfile -File Android/build.ps1
    pwsh -NoProfile -File Installer/build.ps1

The Android script downloads hash-checked tools and creates a local signing identity under %LOCALAPPDATA%\RelayHub\signing. Keep that folder private. An independently signed build cannot update an app signed by another developer. Setup includes the APK, SDK and guide and checks extraction without installing. The outputs are Android/out/RelayHub.apk and Installer/out/RelayHubSetup.exe.

## Tests

Run the local server smoke test from PowerShell.

    dotnet bin/Debug/net10.0-windows/RelayHub.dll --test --port 41943

Copy the SDK into the debug output and run the hub check first to prepare an isolated test certificate. The next checks cover moderation, admission settings and authenticated phone commands.

    Copy-Item SDK bin/Debug/net10.0-windows -Recurse -Force
    dotnet bin/Debug/net10.0-windows/RelayHub.dll --hub-check

    dotnet bin/Debug/net10.0-windows/RelayHub.dll --relay-check --expiry
    dotnet bin/Debug/net10.0-windows/RelayHub.dll --admin-check
    dotnet bin/Debug/net10.0-windows/RelayHub.dll --phone-check
    dotnet bin/Debug/net10.0-windows/RelayHub.dll --protection-check
    dotnet bin/Debug/net10.0-windows/RelayHub.dll --ui-check --manager-check

The protection suite uses synthetic rejection events and a test clock. The phone suite uses local TLS and simulated devices. Neither requires generating traffic against a live server.

For Node.js integration tests run the following from the repository root. The script starts a fresh local server on each of six consecutive ports to isolate rate limits. The last test waits for real leases to expire.

    pwsh -NoProfile -File tests/Run.ps1

See [SDK build instructions](SDK/START-HERE.md) for CMake and devkitPro. Obtain a configured game export from Game Manager before building the console sample.

## Dependencies and privacy

- [QRCoder 1.6.0](https://github.com/codebude/QRCoder) and [.NET](https://github.com/dotnet/runtime) use MIT licenses. See [notices](notices).
- Android uses the Android platform and Google build tooling. The SDK uses separately installed libcurl, mbedTLS, zlib and libctru. Review the licenses of the libraries linked into your game before distribution.
- The server can contact api.ipify.org and www.microsoft.com for network monitoring. Hosting records player IP addresses and diagnostics locally. Do not upload player logs, phone approvals, private certificates, keys or a configured export to this repository.
