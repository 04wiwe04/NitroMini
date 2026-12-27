# Nitro Mini

A lightweight Windows utility for the Acer Nitro 16 AN16-41. Adjust CPU and GPU limits, fan profiles, battery charging and keyboard lighting from one window.

**Windows x64** · **English and Russian** · **Administrator privileges required**

**Requires an AMD Ryzen 7 7840HS and an NVIDIA GeForce RTX 4070 Laptop GPU.** Other configurations are not supported.

[**Download Nitro Mini**](https://github.com/04wiwe04/NitroMini/releases/latest/download/NitroMini.exe) · [Release notes](https://github.com/04wiwe04/NitroMini/releases/latest) · [Build from source](#build-from-source)

![Nitro Mini in English with sample readings](docs/nitromini.png)

## Compatibility

This build targets the Acer Nitro AN16-41 with an AMD Ryzen 7 7840HS and an NVIDIA GeForce RTX 4070 Laptop GPU (Acer subsystem 16791025). It checks the configuration before opening the controls or applying a saved profile.

- Install [PawnIO](https://pawnio.eu) separately to control APU limits. STAPM sets the sustained power limit, SPL the slow power limit and FPL the fast power limit. All three are in watts.
- GPU controls require a single NVIDIA adapter and working NVML and NVAPI drivers.
- Turbo requires AC power. The battery, fan and four-zone lighting controls use Acer firmware interfaces.

If a setting cannot be read, its control stays disabled.

## How to use it

1. Launch `NitroMini.exe`. Windows will ask for administrator permission.
2. Use the flags in the header to switch between English and Russian.
3. Enter a value in **Target** and check the box to apply and maintain the limit. While checked, press Enter or leave the field to apply changes. Uncheck the box to restore the previous APU setting, remove the GPU frequency limit or restore the default GPU temperature target.
4. Close the window to keep Nitro Mini running in the system tray. Use **Exit** in the tray menu to quit.

When the GPU frequency limit is off, **Current** shows the maximum clock reported by the driver in MHz. The GPU’s actual clock varies with load.

Nitro Mini saves your profile and periodically checks enabled overrides. It can reapply them after a change. Adjust one setting at a time and monitor temperatures and system stability.

## Start with Windows

Enable **Start with Windows** in the tray menu. Windows Task Scheduler launches the same executable directly in the system tray when you sign in, including on battery power. Turn the option off to remove the task.

The task runs with administrator privileges. Choose a location you trust. If you move the executable, turn startup off and back on from the new location.

## Build from source

Install the .NET 10 SDK on Windows x64. From the repository root, run the following command in PowerShell.

```powershell
dotnet publish -c Release -o release
```

The output is `release\NitroMini.exe`. The self-contained build includes the .NET runtime.

Nitro Mini is an independent project and is not affiliated with Acer, AMD or NVIDIA.
