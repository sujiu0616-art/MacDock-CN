# Third-party notices

MacDock has **no third-party NuGet runtime dependencies** in the application project (`PackageReference` count is zero),
but the **self-contained release bundles Microsoft runtime components and Windows SDK WinRT projections**.
Their license texts are shipped in the `licenses/` folder next to the application (both in `bin/` output and in the
installed directory) and were copied verbatim from the toolchain on the build machine.

## Components bundled with the self-contained release

| Component | Files (examples) | Copyright / License | License text |
| --- | --- | --- | --- |
| .NET 10 Runtime | `coreclr.dll`, `hostfxr.dll`, `hostpolicy.dll`, `System.*.dll`, `Microsoft.CSharp.dll`, ... | © Microsoft Corporation / .NET Foundation — Microsoft .NET Library License | `licenses/LICENSE-dotnet.txt`, `licenses/ThirdPartyNotices-dotnet.txt` |
| Windows SDK WinRT projections (`Microsoft.Windows.SDK.NET.Ref` 10.0.19041.57) | `Microsoft.Windows.SDK.NET.dll`, `WinRT.Runtime.dll` | © Microsoft Corporation — Microsoft Windows SDK License (<https://aka.ms/WinSDKLicenseURL>) | `licenses/LICENSE-windows-sdk.txt` |

## MacDock itself

- Upstream Gravitone 0.2.1: Copyright (c) 2026 Stefano Lupano, MIT License.
- MacDock modifications: Copyright (c) 2026 sujiu0616-art, released under the same MIT terms.
- Full MIT text: `LICENSE` (and `NOTICE.md`).

## Earlier versions (removed, not shipped)

| Component | Earlier use | Licence |
| --- | --- | --- |
| [ManagedShell](https://github.com/cairoshell/ManagedShell) 0.0.374 | Notification-area tray host and legacy AppBar relay | Apache-2.0 |
| [Vortice.Windows](https://github.com/amerkoleci/Vortice.Windows) 3.8.3 | GPU genie window animation | MIT |

Build tooling only (not shipped as runtime libraries): [Inno Setup](https://jrsoftware.org/isinfo.php) 7 for the installer,
and the xUnit / coverlet test packages listed in the test project.

## Icons and trademarks

`MacDock.ico`, `MacDockNewFile.ico` and the original UI artwork are original to this project / upstream.
The bundled icon library in `app/Icons/` renders icons of third-party Windows / Microsoft applications
(for example Edge, Xbox, Store, Paint, Notepad); those application icons remain the property of their respective
owners and are used only to represent the corresponding installed applications.
MacDock is an independent project and is not affiliated with, endorsed by, or sponsored by Apple Inc. or Microsoft Corporation.
macOS and Dock are trademarks of Apple Inc.; Windows is a trademark of Microsoft Corporation.
