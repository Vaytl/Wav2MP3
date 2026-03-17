# WAV to MP3 Converter

Fast batch WAV-to-MP3 converter for Windows. Self-contained single exe — no installation required.

![.NET 8](https://img.shields.io/badge/.NET-8.0-purple)
![Platform](https://img.shields.io/badge/platform-Windows%20x64-blue)
![License](https://img.shields.io/badge/license-MIT-green)

## Features

- **Drag & drop** — drop WAV files or folders directly onto the window
- **Batch conversion** — parallel processing using all CPU cores
- **Bitrate selection** — 128 / 160 / 192 / 256 / 320 kbps (default 320)
- **Universal format support** — PCM 8/16/24/32-bit, IEEE Float 32/64-bit, WAVE_FORMAT_EXTENSIBLE
- **Multichannel downmix** — 3.0 / 4.0 / 5.0 / 5.1 / 7.1 → stereo (ITU-R BS.775 coefficients)
- **Progress tracking** — per-file and overall progress bars
- **Cancellation** — stop conversion at any time
- **Dark theme** — modern dark purple UI

## Download

Download the latest `Wav2MP3.exe` from the [Releases](https://github.com/Vaytl/Wav2MP3/releases) page.

No .NET runtime installation needed — the exe is fully self-contained.

## Usage

1. Run `Wav2MP3.exe`
2. Drag & drop WAV files onto the window, or click **+ Add Files** / **+ Add Folder**
3. Select bitrate (default 320 kbps)
4. Optionally choose an output folder (defaults to same folder as source)
5. Click **Convert All**

## Tech Stack

- **WPF** (.NET 8, Windows Desktop)
- **NAudio** 2.2.1 — audio file reading
- **NAudio.Lame** 2.1.0 — LAME MP3 encoding

## Building from Source

```bash
dotnet publish --configuration Release
```

Output: `bin\Release\net8.0-windows\win-x64\publish\Wav2MP3.exe`

## License

MIT
