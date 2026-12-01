# Third-party notices

Windows Sandbox Manager is licensed under the GNU Lesser General Public
License, version 2.1 (`LICENSE`). The following components are used by the
published applications and installer:

| Component | License | Notes |
|---|---|---|
| .NET 10 runtime / Windows Desktop runtime | MIT | Bundled by the self-contained/Native AOT publish. |
| Windows App SDK / WinUI 3 | Microsoft Windows App SDK license | Bundled as the self-contained Windows App Runtime; review Microsoft's redistribution terms before republishing this installer. |
| Windows SDK projections (CsWinRT) | MIT | Generated/runtime support from `Microsoft.Windows.SDK.NET.Ref`. |
| gRPC / Google.Protobuf | Apache-2.0 / BSD-3-Clause | Control-plane client used by `Wsm.Service.Client`. |
| CommunityToolkit.Mvvm | MIT | MVVM helpers in the WinUI management UI. |
| Inno Setup | Inno Setup license | Build-time installer compiler; not included in the installed product. |

## Microsoft OS components

The product talks to Windows components that are part of a licensed Windows
installation:

- `mstscax.dll` (Remote Desktop ActiveX control) is loaded from the operating
  system. It is **not** redistributed by this project.
- The `Interop.MSTSCLib.dll` / `AxInterop.MSTSCLib.dll` assemblies are generated
  at build time from the installed Windows type library. They are build
  artifacts, not files licensed under LGPL-2.1.
- `SandboxUDK.dll` is an OS-derived Windows Sandbox UDK projection. It is
  included only so the application can run on a machine with the Windows
  Sandbox feature; it is not licensed under LGPL-2.1 and must not be
  redistributed as a standalone SDK.
- Windows Sandbox/Windows Container base images and Windows Server layers are
  obtained separately by the user and are not part of this installer.

Do not redistribute Microsoft OS binaries, Windows images or Windows App SDK
runtime files outside the rights granted by Microsoft's own license terms.
