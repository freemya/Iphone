# iPhone Wi-Fi Transfer

Windows 10/11 desktop utility targeting .NET 10 for transferring files between an iPhone and a Windows PC over the same Wi-Fi network.

## Features
- The Windows app starts a local, token-protected web page.
- Open the displayed address in iPhone Safari.
- Upload files selected on the iPhone to the PC.
- Download files from the PC to the iPhone through Safari.
- Received files are stored in Documents/iPhoneWiFiReceived.
- The web page is embedded in the EXE, so no separate `wwwroot` folder is needed.
- Includes a matching app/window/taskbar icon.

## Download and prerequisites
The EXE is published as a small framework-dependent Windows x64 single-file app. Before launching it, install both Microsoft .NET 10 Desktop Runtime (x64) and ASP.NET Core 10 Runtime (x64). The EXE itself does not bundle those runtimes.

Download both runtimes from the official [.NET 10 download page](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).

## Build
GitHub Actions builds a Windows x64 single-file EXE targeting .NET 10 on every push to main and replaces the asset in release v0.1.0. The static web assets and icon are included in the EXE.

## Limitations
iOS only exposes files/photos that the user explicitly selects or shares. This is not a full-device backup utility and cannot read another app's private data (for example, WeChat data). Full iPhone backups require Apple's supported backup/pairing mechanisms.
