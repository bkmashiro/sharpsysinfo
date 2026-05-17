# SysInfo Helper

A Windows desktop app that reports as much hardware/system detail as possible —
CPU, memory, motherboard/BIOS, GPU, disks with **S.M.A.R.T.**, OS, and **live
sensors** (temperatures, fan RPM, voltages, clocks, load, power). Think CPU-Z +
CrystalDiskInfo + HWMonitor in one window.

## Requirements

- Windows 10/11, x64
- .NET 8 SDK to build (Desktop Runtime to run a published build)
- Runs **elevated** (UAC prompt on launch) — required for disk SMART and the
  sensor kernel driver

## Build & run

```powershell
dotnet build SysInfoHelper.csproj -c Release
& .\bin\Release\net8.0-windows\SysInfoHelper.exe
```

Launch the `.exe` (not `dotnet run`) so Windows shows the elevation prompt;
without it the Storage SMART and Sensors tabs will be empty.

## How data is gathered

| Source | Used for |
|---|---|
| WMI (`System.Management`) | OS, CPU sockets, DIMMs, motherboard/BIOS, GPU, disk identity |
| CPUID intrinsic + Win32 P/Invoke | true CPU vendor/family/stepping/feature flags, accurate memory totals |
| `MSStorageDriver_*` (root\wmi) | SATA/ATA S.M.A.R.T. attribute table |
| LibreHardwareMonitorLib | live temps/fans/voltages/clocks/load/power, NVMe temp/health |

## Features

- Tabbed UI: Summary, OS, CPU, Memory, Motherboard, GPU, Network, Battery, Storage, Sensors
- CPU cache & topology (L1/L2/L3, SMT, NUMA) via `GetLogicalProcessorInformationEx`
- NVMe SMART/Health **and** Identify (capacity, namespaces, LBA size) via `DeviceIoControl`
- SATA/ATA SMART attribute table via `IOCTL_ATA_PASS_THROUGH`
- Per-disk volumes/partitions with free space; removable-vs-onboard detection (disk & memory)
- Battery charge, chemistry, design-vs-full-charge **wear %** and cycle count (laptops)
- Sensors auto-refresh every 2 s
- **Export report…** writes a full plain-text snapshot

## Notes

- Available data depends on hardware, drivers, and chipset support; missing
  values show as `—` rather than failing.
- Third-party: [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0), `System.Management`.

See `CLAUDE.md` for architecture and contribution guidance.
