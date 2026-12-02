# Installer

The product installer is built with [Inno Setup 6](https://jrsoftware.org/isinfo.php)
from the staged publish output:

```text
artifacts/
  stage/
    bin/
      wsm.exe                 # Native AOT CLI (control plane)
      wsm-session.exe         # WPF/WinForms session host (JIT)
      ui/                     # Native AOT WinUI management GUI
      connector/              # Native AOT WinUI RDP connector
      agent/                  # Wsm.Service.Host.exe: Windows service + user-mode tray/proxy
    LICENSE
    THIRD-PARTY-NOTICES.md
  installer/
    wsm-setup-x64.exe
```

The installer **requires administrator privileges**. Besides copying the
binaries it installs and starts the `WsmAgent` Windows service
(`agent\Wsm.Service.Host.exe`, `LocalSystem`, automatic start). The service owns
the sandbox VM engines and launches the same executable as a per-session
user-mode tray/proxy (`--user --proxy-only`).

The service data folder defaults to the installing user's
`%USERPROFILE%\Documents\WsmContainers` (more precisely, the folder resolved from
`ui-settings.json` by `wsm service install`). Override it explicitly with:

```powershell
wsm service install --force --data "D:\WsmContainers"
```

The management GUI and CLI are **control-plane only**: they connect to the
per-session tray proxy (`\\.\pipe\wsm-agent-user-<sessionId>`); the tray forwards
to the service. They never host a VM themselves. Without a service installation,
the same `agent\Wsm.Service.Host.exe --user` binary runs as the owner tray and
self-elevates (`--no-elevate` is diagnostic only).

The installer creates a Start Menu shortcut named **Windows Sandbox Manager**
pointing at `bin\ui\Wsm.Ui.WinUI.exe`. `bin\wsm-session.exe` is the
WPF/WinForms session companion, not the management GUI; the AOT `wsm.exe`
starts it automatically for `connect`/`desktop-view`.

Run locally:

```powershell
ISCC.exe installer\wsm.iss
```

The CI workflow installs Inno Setup and performs the same command. Do not add
Microsoft OS binaries (for example `mstscax.dll` or Windows image layers) to the
stage; see [`../THIRD-PARTY-NOTICES.md`](../THIRD-PARTY-NOTICES.md).
