# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

A Windows desktop app (WPF, .NET 8) that displays as much hardware/system
information as possible — comparable to CPU-Z + CrystalDiskInfo + HWMonitor
combined. It is **x64-only** and ships an `app.manifest` requesting
`requireAdministrator`, because SMART pass-through and the LibreHardwareMonitor
kernel driver need elevation.

## Commands

```powershell
dotnet restore SysInfoHelper.csproj
dotnet build   SysInfoHelper.csproj -c Debug
dotnet build   SysInfoHelper.csproj -c Release

# Run: launch the built exe so the UAC elevation prompt appears.
# `dotnet run` does NOT elevate and sensors/SMART will be empty.
& .\bin\Debug\net8.0-windows\SysInfoHelper.exe

# Single-file publish
dotnet publish SysInfoHelper.csproj -c Release -r win-x64 `
  -p:PublishSingleFile=true --self-contained false
```

There is no test project yet. If you add one, prefer xUnit and keep provider
logic testable by isolating WMI/native calls behind the existing static
provider classes.

## Architecture

Data flows **Providers → `SystemReport` (Models) → WPF code-behind**. There is
no MVVM framework; the UI is built imperatively in `MainWindow.xaml.cs`.

### Three-tier data strategy (deliberate — see the design discussion)

Each fact is sourced from whichever mechanism is most accurate, because no
single API covers everything well:

- **WMI** (`System.Management`) — broad static inventory: OS, CPU sockets, DIMMs,
  motherboard/BIOS, GPU, disk identity. Reliable but slow and reports *rated*
  not *actual* values. Wrapped by `Providers/Wmi.cs` (`Wmi.All/Query` +
  `.Str/.U64/.I32` extensions that swallow missing-class/access errors).
- **P/Invoke + intrinsics** — the things WMI gets wrong:
  - `System.Runtime.Intrinsics.X86.X86Base.CpuId` in `CpuProvider` for real
    vendor/brand/family/model/stepping and instruction-set flags (no native
    CPUID shim needed — it's a managed intrinsic).
  - `GlobalMemoryStatusEx` / `GetNativeSystemInfo` in `Native/NativeMethods.cs`
    for accurate memory totals and processor architecture.
  - SMART for SATA/ATA drives is parsed from the `root\wmi`
    `MSStorageDriver_FailurePredict*` classes (the documented IOCTL-equivalent
    path) in `StorageProvider`.
- **LibreHardwareMonitorLib** — live sensors (temps, fans, voltages, clocks,
  load, power) and NVMe storage temperature/health, which need a kernel driver
  the library ships and signs. Owned by `SensorProvider`.

Raw NT syscalls were intentionally **not** used (undocumented, version-fragile,
no benefit here). Don't add them.

### Key files

| File | Role |
|---|---|
| `Models/Models.cs` | `SystemReport`, `InfoSection`/`InfoGroup`/`InfoItem`, `DiskInfo`, `SmartAttribute`, `SensorReading` (the only `INotifyPropertyChanged` type — its `Value` updates live), `Format` helpers. |
| `Providers/ReportBuilder.cs` | Aggregates every provider into a `SystemReport`; each provider call is wrapped so one failure can't blank the whole report. Also `ToPlainText` for export. |
| `Providers/*Provider.cs` | One static provider per domain (Cpu, Memory, Motherboard, Gpu, Os, Network, Battery, Storage). `SensorProvider` is the only instance class — it holds the open `Computer` for the app lifetime. |
| `Providers/NvmeProvider.cs` / `AtaProvider.cs` | Direct SMART via `DeviceIoControl`: NVMe Health-log + Identify (`IOCTL_STORAGE_QUERY_PROPERTY`), SATA attributes (`IOCTL_ATA_PASS_THROUGH`). Each exposes a `Diagnostic` string surfaced on the Storage tab when a probe fails. |
| `Providers/Wmi.cs` / `Native/NativeMethods.cs` | Shared WMI and P/Invoke surface. |
| `MainWindow.xaml(.cs)` | Builds tabs dynamically from `SystemReport`. Sensors poll on a 2 s `DispatcherTimer`; rows are updated in place via a `Hardware|Kind|Name` key so DataGrid grouping/scroll state survives refreshes. |

## Conventions and gotchas

- **Resilience over completeness:** providers must never throw out of
  `ReportBuilder`. Follow the existing pattern — wrap WMI/native access, return
  partial data, surface errors as an `InfoItem`/`Health` string rather than an
  exception. Hardware varies wildly; absent data is normal.
- **`SensorProvider` lifetime:** `EnsureOpen()` is idempotent and called on a
  background thread; `Poll()` and `StorageTemperatures()` are only valid after
  it. `Dispose()` (called on window close) must run or the LHM driver leaks.
- **Threading:** `ReportBuilder.Build` and `SensorProvider.Poll` run on
  `Task.Run`; all UI mutation happens back on the dispatcher. `SensorReading`
  is the only model that raises change notifications — keep other models as
  immutable snapshots rebuilt on full refresh.
- **x64 lock-in:** `CpuId` and the SMART byte-layout parsing assume x64. Keep
  `<Platforms>x64</Platforms>`; don't switch to AnyCPU.
- **Adding a category:** add a `*Provider` returning an `InfoSection`, register
  it in `ReportBuilder.Build`; the UI tab appears automatically. For per-device
  data use `InfoSection.Group(...)`.
- WMI date strings are CIM_DATETIME (`yyyymmddHHMMSS.ffffff±UTC`); reuse the
  existing `WmiDate` parsing rather than `DateTime.Parse`.
