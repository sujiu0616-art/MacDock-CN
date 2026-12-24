# Bundled license texts

This folder ships with MacDock (Debug/Release output and the installed `licenses\` folder).

- `LICENSE-dotnet.txt` — Microsoft .NET Library License, copied from the build toolchain's
  `D:\dotnet\LICENSE.txt`. Covers the bundled .NET 10 runtime files in self-contained releases.
- `ThirdPartyNotices-dotnet.txt` — third-party notices for the .NET runtime, copied from
  `D:\dotnet\ThirdPartyNotices.txt`.
- `LICENSE-windows-sdk.txt` — Microsoft Windows SDK License (plain text, from the
  `Microsoft.Windows.SDK.BuildTools.MSIX` NuGet package `sdk_license.txt`, the same Windows SDK
  license referenced by `Microsoft.Windows.SDK.NET.Ref`'s `licenseUrl` https://aka.ms/WinSDKLicenseURL).
  Covers `Microsoft.Windows.SDK.NET.dll` and `WinRT.Runtime.dll`.

MacDock itself (including the Gravitone-derived code) is MIT-licensed: see `../LICENSE`,
`../NOTICE.md`, `../THIRD-PARTY-NOTICES.md`.
