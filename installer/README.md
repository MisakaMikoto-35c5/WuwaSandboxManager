# Installer

The product installer is built with [Inno Setup 6](https://jrsoftware.org/isinfo.php)
from the staged publish output:

```text
artifacts/
  stage/
    bin/
      wsm.exe                 # Native AOT CLI
      wsm-session.exe         # WPF/WinForms session host (JIT)
      ui/                     # Native AOT WinUI management GUI
      connector/              # Native AOT WinUI RDP connector
    LICENSE
    THIRD-PARTY-NOTICES.md
  installer/
    wsm-setup-x64.exe
```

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
