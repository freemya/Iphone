# iPhone Wi-Fi Transfer

Windows 10/11 desktop utility for transferring files between an iPhone and a Windows PC over the same Wi-Fi network.

## First version
- The Windows app starts a local, token-protected web page.
- Open the displayed address in iPhone Safari.
- Upload files selected on the iPhone to the PC.
- Download files from the PC to the iPhone through Safari.
- Received files are stored in Documents/iPhoneWiFiReceived.

## Build
GitHub Actions builds a self-contained Windows x64 EXE on every push to main and publishes it as release v0.1.0.

## Limitations
iOS only exposes files/photos that the user explicitly selects or shares. This is not a full-device backup utility and cannot read another app's private data (for example, WeChat data). Full iPhone backups require Apple's supported backup/pairing mechanisms.
