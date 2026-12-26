# Nitro Mini

A lightweight Windows utility for Acer Nitro laptops. Adjust CPU and GPU limits, fan profiles, battery charging and keyboard lighting from one window.

[**Download Nitro Mini**](https://github.com/04wiwe04/NitroMini/releases/latest/download/NitroMini.exe) · [Release notes](https://github.com/04wiwe04/NitroMini/releases/latest) · [Build from source](#build-from-source)

**Windows x64** · **English and Russian** · **Administrator privileges required**

![Nitro Mini in English showing current values and editable limits with sample readings](docs/nitromini.png)

## Compatibility

Nitro Mini is designed for Acer Nitro laptops. Available features vary by laptop model, hardware configuration, firmware and installed drivers. Nitro Mini checks each feature separately. Controls are disabled when their status cannot be read or the required interface is unavailable.

- **AMD APU limits** require a compatible Phoenix controller, a supported power management table and a separate [PawnIO](https://pawnio.eu) installation. Other processors can still use the remaining controls.
- **NVIDIA controls** require a single mobile NVIDIA GPU identified by both driver interfaces. Clock limits and temperature targets are checked independently.
- **Fan profiles and battery charging** depend on the features reported by Acer firmware. Turbo also requires AC power.
- **Keyboard lighting** requires compatible four-zone RGB controls.

A readable setting does not guarantee that the firmware will accept every change. Nitro Mini has not been tested on every Nitro model.

## How to use it

1. Launch `NitroMini.exe`. Windows will ask for administrator permission.
2. Use the flags in the header to switch between English and Russian.
3. Enter a value in **Target** and check the box to apply and maintain the limit. While checked, press Enter or leave the field to apply changes. Uncheck the box to restore the previous APU setting, remove the GPU frequency limit or restore the default GPU temperature target.
4. Close the window to keep Nitro Mini running in the system tray. Use **Exit** in the tray menu to quit.

When the GPU frequency limit is off, **Current** shows the maximum clock reported by the driver in MHz. The GPU’s actual clock varies with load.

Nitro Mini saves your profile and periodically checks enabled overrides. It can reapply them after a change. Adjust one setting at a time and monitor temperatures and system stability.

## Start with Windows

For automatic startup, copy `NitroMini.exe` to `C:\Program Files\Nitro Mini` as an administrator. Exit any running instance, launch the protected copy and enable **Start with Windows** in the tray menu. Keep the executable at that location when updating.

Nitro Mini uses Windows Task Scheduler to start directly in the system tray when you sign in, including on battery power. Turn the option off to remove the task. Manual launches work from other folders.

## Build from source

Install the .NET 10 SDK on Windows x64. From the repository root, run the following command in PowerShell.

```powershell
dotnet publish -c Release -o release
```

The output is `release\NitroMini.exe`. The self-contained build includes the .NET runtime.

Nitro Mini is an independent project and is not affiliated with Acer, AMD or NVIDIA.
