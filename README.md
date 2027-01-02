# Nitro Mini

Set CPU and GPU limits, choose a cooling profile, and control battery charging and keyboard lighting on the Acer Nitro AN16-41.

**Windows x64** · **English and Russian** · **Administrator required**

[**Download Nitro Mini**](https://github.com/04wiwe04/NitroMini/releases/latest/download/NitroMini.exe) · [Release notes](https://github.com/04wiwe04/NitroMini/releases/latest) · [Build from source](#build-from-source)

Requires the Ryzen 7 7840HS and RTX 4070 Laptop GPU. Install [PawnIO](https://pawnio.eu) for CPU power and temperature controls.

> [!NOTE]
> The source preview below shows sample values. The CPU clock cap applies on AC power. GPU power editing requires a driver that exposes a manual limit. Unstable clock offsets can cause crashes.

![Nitro Mini showing CPU and GPU limits, charging, cooling and lighting](docs/nitromini.png)

## Build from source

With the .NET 10 SDK on Windows x64, run `dotnet publish -c Release -o release`. The output is `release\NitroMini.exe`.

Nitro Mini is independent and is not affiliated with Acer, AMD or NVIDIA.
