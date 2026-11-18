# HCS Process Isolate Desktop Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 完成真实 HCS 进程隔离容器的非 RDP 完整桌面与逐窗口镜像，并锁定 HCS VM 引擎不变。

**Architecture:** 沿用 `WindowsContainerEngine`、会话内 Agent、共享 section 和现有 `frame-buffer`/`window-mirror` provider。先用当前 Server 2022 容器确定实际断点，再分别修复会话、像素和输入链路；不引入 RDP、VNC 或跨 silo 窗口注入。

**Tech Stack:** .NET 10、C#、HCS/WCOW/HNS、PowerShell 5.1、WinForms、WinUI 3、xUnit。

**Spec:** `docs/superpowers/specs/2026-11-18-hcs-process-isolate-desktop-design.md`

## Global Constraints

- 锁定 `src/20-Engines/Wsm.Engine.Hcs/`；开始和结束都用 `git diff --exit-code b5158ba -- src/20-Engines/Wsm.Engine.Hcs` 验证零差异。
- 只改进程隔离引擎、容器桌面 provider 及其必要镜像/服务/CLI/WinUI 接线；不使用 HCS VM、Windows Sandbox、UDK 或 Hyper-V 隔离验收。
- 不尝试 RDP/TermService 修复，不重复跨 silo HWND 或 token/session 注入实验。
- 不卸载 Windows 更新，不改宿主注册表或宿主系统镜像；只修改本项目管理的容器基础层。
- 不在主显示器弹窗、不截图用户桌面、不模拟宿主输入；真实验收使用来宾日志、协议探针和次级显示/不可见测试宿主。
- 若当前实验与官方 Windows Sandbox 同时出现 `0x80370106`，立即停止启动实验并记录，等待人工恢复。
- 开始前仅提交已有未提交改动，不创建空标记；每个功能最小提交，最终合并本地 `main`。
- 不新增依赖；Agent 必须兼容 Server Core 的 PowerShell 5.1，密码不得进入日志或提交。

## Review Focus

- **登录在约 121 秒被拆除**：Task 2 的有界探针必须在 150 秒时仍看到同一 Active console 会话、常驻 shell 和 Agent。
- **窗口表存在但像素全黑**：Task 3/4 的健康检查必须同时要求心跳和真实非零像素，不能以进程或窗口表代替画面。
- **pagefile 直通失败后留下 4 KB 占位文件**：Task 3 必须验证完整容量 file 映射回退及持续心跳。
- **镜像操作落到错误窗口或宿主会话**：Task 4 只通过来宾窗口 ID、坐标和状态变化验证，不发送宿主模拟输入。
- **异常启动遗留写侧/HCS 资源**：Task 2–5 均验证重复启动收养、失败清理及停止幂等。

---

### Task 1: 当前真实容器基线

**Files:**
- Create locally, ignored: `artifacts/process-isolate-20261118/baseline.ps1` and logs.
- Modify: `docs/investigation/13-container-desktop-and-rdp.md` (only current measurements).

**Interfaces:**
- Consumes: existing `wsm create --engine container`, `wsm start --local`, `wsm exec --local`, `wsm desktop --local`, `wsm stop --local`.
- Produces: one current container id, prepared Server 2022 layer path, scratch root, session timeline and first failing assertion for Task 2.

- [ ] **Step 1: Verify the starting Git boundary and build the product**

Run `git status --short`, `git diff --exit-code b5158ba -- src/20-Engines/Wsm.Engine.Hcs`, and `dotnet build WindowsSandboxManager.slnx --no-restore`. Commit any pre-existing user changes separately before implementation; otherwise do not create a start commit. Expected: build succeeds and HCS VM diff is empty.

- [ ] **Step 2: Write the bounded baseline probe**

The probe selects an installed, prepared Server 2022 layer, sets `WSM_CONTAINER_BASE_IMAGE` and `WSM_CONTAINER_DESKTOP=1`, creates one uniquely named container through the product CLI, and records qwinsta/tasklist/LSM/shell/read output into files under the scratch root. Every wait has a timeout; it never probes or starts RDP.

- [ ] **Step 3: Run create/start/exec and the 150-second session assertion**

Run the probe elevated. Assert `cmd.exe /c exit 0` returns 0, one console session becomes Active, and at both 30 and 150 seconds the same session, persistent `wsm-shell.cmd` and Agent remain. Expected for a passing baseline: all assertions true; otherwise preserve the first failure and exact logs.

- [ ] **Step 4: Record and commit only the measured baseline**

Stop the created container through `wsm stop <id> --local`, confirm its HCS id disappears, and append a dated baseline section to the investigation document. Do not copy old conclusions forward as current evidence.

```bash
git add docs/investigation/13-container-desktop-and-rdp.md
git commit -m "docs(container): record current process-isolation baseline"
```

### Task 2: 持续交互会话与 Agent 启动

**Files:**
- Modify only when implicated: `src/20-Engines/Wsm.Engine.WindowsContainer/WindowsContainerEngine.cs`, `ContainerDesktopOptions.cs`.
- Modify only when implicated: `src/10-Hcs/Wsm.Hcs.Storage/Internal/ContainerImageCustomizer.cs`, `Images/wsm-shell.cmd`, `Images/wsm-desktop-read.ps1`.
- Test: `tests/90-Tests/Wsm.Tests/Engines/WindowsContainerEngineLifecycleTests.cs` and/or `tests/90-Tests/Wsm.Tests/Hcs/ContainerImageCustomizerTests.cs`.
- Test locally: `artifacts/process-isolate-20261118/session-regression.ps1`.

**Interfaces:**
- Consumes: Task 1's first failing assertion and current `EnableDesktopSession(string, DesktopSessionOptions?)`, `WindowsContainerEngine.StartAsync`.
- Produces: a persistent Active container console session whose shell launches `wsm-desktop-read.ps1` in that same session; no new public interface.

- [ ] **Step 1: Add one failing regression for the measured defect**

Translate only Task 1's first failure into a test in the owning existing test class. The assertion must pin the required existing interface behavior (for example, the exact registry write, two-boot ordering, required command failure, or shell lifetime), not mock a newly invented implementation. The live counterpart must fail for the same reason.

- [ ] **Step 2: Run the focused test and prove RED**

Run `dotnet test tests/90-Tests/Wsm.Tests/Wsm.Tests.csproj --no-restore --filter "FullyQualifiedName~WindowsContainerEngineLifecycleTests|FullyQualifiedName~ContainerImageCustomizerTests"`. Expected: only the new regression fails for the measured reason; do not start implementation if it passes without a product change.

- [ ] **Step 3: Implement the smallest session fix**

Change the implicated existing method or payload only. Keep `EnableDesktopSession` and `StartAsync` signatures unchanged; do not add RDP settings, host registry changes, token manipulation, or another login experiment matrix.

- [ ] **Step 4: Run focused tests and the real 150-second regression**

Run the focused suite and `session-regression.ps1` against a fresh product-created container. Expected: focused tests pass; LSM reaches shell start, Agent's log names the console session/active desktop, and all remain after 150 seconds.

- [ ] **Step 5: Commit the session fix**

```bash
git add src/20-Engines/Wsm.Engine.WindowsContainer src/10-Hcs/Wsm.Hcs.Storage tests/90-Tests/Wsm.Tests/Engines/WindowsContainerEngineLifecycleTests.cs tests/90-Tests/Wsm.Tests/Hcs/ContainerImageCustomizerTests.cs
git commit -m "fix(container): keep the interactive desktop session alive"
```

### Task 3: 完整桌面共享内存与输入

**Files:**
- Modify: `src/30-Connections/Wsm.Connection.ContainerDesktop/Agent/container-desktop-agent.ps1`, `Internal/FrameBufferDesktopProvider.cs`, `Internal/SharedSectionSource.cs` only as required by the measured frame failure.
- Modify: `src/50-App/Wsm.Cli/DesktopViewCommand.cs` only for a measured presentation defect.
- Test: `tests/90-Tests/Wsm.Tests/Connection/FrameBufferHealthTests.cs`, `ContainerDesktopPassthroughTests.cs`.
- Test locally: `artifacts/process-isolate-20261118/frame-regression.ps1`.

**Interfaces:**
- Consumes: Task 2's live console Agent and existing `IContainerDesktopHost.StartAsync`/`SendInputAsync`/`StopAsync`.
- Produces: advancing non-black `frame-buffer` frames and guest-verifiable `launch`, pointer, key, text and clipboard behavior.

- [ ] **Step 1: Add the failing frame or mapping regression**

Pin the first observed failure in the existing health/passthrough test class: advancing sequence plus nonzero frame pixels for success; no-pixels/stale/unknown health for rejection; pagefile failure must renegotiate a full `ContainerDesktopFrame.Capacity(geometry)` file mapping rather than accept its 4 KB header stub.

- [ ] **Step 2: Run focused tests and prove RED**

Run `dotnet test tests/90-Tests/Wsm.Tests/Wsm.Tests.csproj --no-restore --filter "FullyQualifiedName~FrameBufferHealthTests|FullyQualifiedName~ContainerDesktopPassthroughTests"`. Expected: the new regression fails on the pre-fix code.

- [ ] **Step 3: Implement the minimal capture/mapping fix**

Preserve the existing frame layout and provider id. Capture in the active container desktop, use `CreateDIBSection`/shared mapping where supported, and keep one writer per container. Do not claim success from a black frame or fallback header.

- [ ] **Step 4: Verify real desktop frames and guest-side input**

Use `wsm desktop <id> --provider frame-buffer --no-present --local`, then issue product input commands that launch a known image GUI executable and perform a guest-side action whose result is written to a scratch file. Expected: frame health remains live, pixel sampling is nonzero, mapping mode and capacity are logged, and the guest result file proves the action. No host screenshots or synthetic host input.

- [ ] **Step 5: Commit the complete-desktop fix**

```bash
git add src/30-Connections/Wsm.Connection.ContainerDesktop src/50-App/Wsm.Cli/DesktopViewCommand.cs tests/90-Tests/Wsm.Tests/Connection/FrameBufferHealthTests.cs tests/90-Tests/Wsm.Tests/Connection/ContainerDesktopPassthroughTests.cs
git commit -m "fix(container): publish and operate the process-isolated desktop"
```

### Task 4: 逐窗口镜像与窗口操作

**Files:**
- Modify: `src/10-Hcs/Wsm.Hcs.Storage/Images/wsm-desktop-read.ps1`.
- Modify: `src/30-Connections/Wsm.Connection.ContainerDesktop/Internal/WindowMirrorDesktopProvider.cs`, `ContainerDesktopMirror.cs` only for a measured protocol defect.
- Modify: `src/50-App/Wsm.Cli/DesktopMirrorViewCommand.cs` only for a measured viewer defect.
- Test: `tests/90-Tests/Wsm.Tests/Connection/WindowMirrorHealthTests.cs`, `ContainerDesktopMirrorV2Tests.cs`, `ContainerDesktopFrameViewTests.cs`.
- Test locally: `artifacts/process-isolate-20261118/mirror-regression.ps1`.

**Interfaces:**
- Consumes: Task 2's session Agent, Task 3's mapping rules, existing mirror protocol v2 and `MirrorInputCommands`.
- Produces: non-black window surfaces and guest-verifiable activate/move/resize/close/key/text/wheel operations without changing public provider contracts.

- [ ] **Step 1: Add the failing mirror regression**

Pin the first observed mirror failure: a live writer must publish at least one readable window and nonzero pixels; stale/no-pixel/empty-table writers are rejected; v2 offsets and dirty rectangles remain compatible; an input command addresses the published guest window id rather than a host HWND.

- [ ] **Step 2: Run focused tests and prove RED**

Run `dotnet test tests/90-Tests/Wsm.Tests/Wsm.Tests.csproj --no-restore --filter "FullyQualifiedName~WindowMirrorHealthTests|FullyQualifiedName~ContainerDesktopMirrorV2Tests|FullyQualifiedName~ContainerDesktopFrameViewTests"`. Expected: only the measured regression fails.

- [ ] **Step 3: Implement the minimal window capture/routing fix**

Keep the existing WSMM v2 layout unless a failing compatibility test proves a revision necessary. Capture in the session that owns the windows, skip `WSM_MIRROR_HOST`, and route commands through the existing queue; no cross-silo window or token operations.

- [ ] **Step 4: Verify the real window mirror without host UI automation**

Run `wsm desktop <id> --provider window-mirror --no-present --local` and `wsm desktop-view --frame <mirror.shm> --mode windows --print-table --seconds 30`. Use product queue commands to launch a GUI, then move/resize it and cause a guest-visible text or dialog result. Expected: nonzero pixels, stable window id and updated guest rect/result in the next published table; closing removes the entry. A visible viewer may run only on the secondary display or in the hidden test desktop.

- [ ] **Step 5: Commit the window-mirror fix**

```bash
git add src/10-Hcs/Wsm.Hcs.Storage/Images/wsm-desktop-read.ps1 src/30-Connections/Wsm.Connection.ContainerDesktop src/50-App/Wsm.Cli/DesktopMirrorViewCommand.cs tests/90-Tests/Wsm.Tests/Connection
git commit -m "fix(container): mirror process-isolated windows to the host"
```

### Task 5: 产品入口、完整验证与合并

**Files:**
- Modify only for measured wiring defects: `src/30-Connections/Wsm.Service.Contracts/`, `src/30-Connections/Wsm.Service.Client/`, `src/40-Host/Wsm.Service.Host/`, `src/50-App/Wsm.Ui.WinUI/`.
- Test: existing service mapping, desktop connector and ViewModel tests.
- Modify: `docs/investigation/13-container-desktop-and-rdp.md`, `README.md` only to match verified behavior.

**Interfaces:**
- Consumes: working Tasks 2–4 through existing `IContainerDesktopHost` and `ContainerDesktopConnector`.
- Produces: WinUI Desktop and Windows (RAIL) buttons use the verified process-isolation providers; no HCS VM connector changes.

- [ ] **Step 1: Exercise both product entry paths**

Through service and forced-local routes, start/adopt, query status, send input and stop both providers; repeat each start to verify adoption. Run existing `DesktopServiceMappingTests`, `PrepareConnectModeTests`, `SandboxInstanceViewModelTests` and relevant connector tests. Add a failing regression only if a measured route differs.

- [ ] **Step 2: Verify WinUI wiring without opening host windows**

Use the real ViewModel/connector and invisible diagnostic host to invoke Desktop and Windows (RAIL). Expected: returned provider ids and frame paths match Tasks 3/4, viewer launch is the only UI action, and no RDP API is called.

- [ ] **Step 3: Run final verification**

Run `dotnet build WindowsSandboxManager.slnx --no-restore`, the complete suite through `artifacts/test-hidden-desktop/HiddenDesktopRunner.exe`, `git diff --check`, and `git diff --exit-code b5158ba -- src/20-Engines/Wsm.Engine.Hcs`. Expected: build succeeds, all tests pass, whitespace check and HCS VM diff are clean. Record any unverified Server 2025 item explicitly rather than claiming it.

- [ ] **Step 4: Commit actual changes and merge locally**

Update only documentation affected by verified behavior, commit the remaining product/test/docs changes, ensure `git status --short` is empty, then fast-forward or merge the feature branch into local `main`. Do not push without authorization and do not create an empty completion commit.

```bash
git commit -m "docs(container): record verified process-isolation desktop support"
git switch main
git merge --ff-only feat/windows-container-desktop
```
