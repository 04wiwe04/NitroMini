# Nitro Mini

Adjust APU power limits, GPU clocks, cooling, charging and keyboard lighting on the Acer Nitro AN16-41 with Ryzen 7 7840HS and RTX 4070 Laptop GPU.

**Windows x64** · **English and Russian** · **AN16-41 only**

[**Download Nitro Mini**](https://github.com/04wiwe04/NitroMini/releases/latest/download/NitroMini.exe) · [Release notes](https://github.com/04wiwe04/NitroMini/releases/latest) · [Build from source](#build-from-source)

Requires administrator privileges. Install [PawnIO](https://pawnio.eu) separately for APU controls.

Core clock offset is optional. The driver reports the available range. Unstable offsets can cause crashes. Clear the checkbox to restore the previous offset.

![Nitro Mini with sample data](docs/nitromini.png)

## Build from source

Run `dotnet publish -c Release -o release` with the .NET 10 SDK on Windows x64. The output is `release\NitroMini.exe`.

Nitro Mini is independent and is not affiliated with Acer, AMD or NVIDIA.
