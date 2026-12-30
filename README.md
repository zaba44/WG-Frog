# WG-Frog

**English** · [Polski](README.pl.md)

WG-Frog is a multi-tunnel WireGuard client for Windows: it keeps several VPN tunnels connected at the same time. It can connect them before sign-in through a Windows service and disconnect them automatically on trusted networks, such as your office.

It can also add a Layer 2 (L2) VXLAN bridge to MikroTik RouterOS 7 over a WireGuard tunnel, so a remote computer works as if it were plugged into the local network.

![WG-Frog main window](docs/main.png)

> This is an early public version. It works for its author every day, but it has not been widely tested or independently audited. Keep another way to reach remote computers while you try it.

## What it does

- Runs several WireGuard tunnels side by side, each in its own process. A tunnel that hangs is restarted without touching the others.
- Imports tunnels from the official WireGuard app, from .zip or .conf files.
- Shows whether the server really replies, not only that the adapter exists.
- Warns when the networks of two connections overlap and helps to solve it.
- Connects chosen tunnels before anyone signs in, using a Windows service.
- Disconnects a tunnel on trusted networks, for example at work, and connects it everywhere else.
- Adds VXLAN over a tunnel and prepares ready-to-paste commands for MikroTik (RouterOS 7): they create the VXLAN interface, add it to the bridge you choose and allow it in the firewall. The program never changes the router itself.
- Encrypts keys for your Windows account. A master password, a PIN and a password-protected backup are optional.
- English and Polish interface, light and dark theme.

## Install

Download `WG-Frog-Setup-…-x64.exe` from [Releases](https://github.com/zaba44/WG-Frog/releases) and run it. It adds WG-Frog to the Start menu, and you can remove it later in Windows Settings like any other program. Tunnels stay in `%LOCALAPPDATA%\WG-Frog`, also after an update.

If you have used the .zip version, the installed program offers to copy the tunnels from the old folder.

**Without installing:** unpack the .zip file to a permanent folder outside `C:\Program Files`, for example `C:\Tools\WG-Frog`, and start `WG-Frog.exe`. The `driver` folder must stay next to it. This version keeps your tunnels in the same folder.

The program needs administrator rights, because it creates network adapters. It is not code-signed, so Windows will show “Unknown publisher” and SmartScreen may warn you. You can compare the file's SHA-256 checksum with the one on the release page.

Only the 64-bit version for Intel and AMD processors (x64) on Windows 11 has been tested. .NET is included.

## Help

Click **Help** in the program or read it here: [English](Help/help.en.md), [Polski](Help/help.pl.md).

## Under the hood

- **WireGuard (Layer 3):** the official, signed `wireguard.dll` library (WireGuardNT) from the WireGuard project. The program does not use Wintun.
- **VXLAN (Layer 2):** the TAP-Windows6 network adapter driver from OpenVPN, signed by Microsoft. The program itself packs and unpacks the VXLAN frames. The driver is needed only for VXLAN.
- **MTU:** chosen automatically unless you set it. WireGuard gets at most 1420, and VXLAN gets 50 less than the tunnel, usually 1370.

Both components are in the `driver` folder, with their sources and licenses described in [NOTICE.md](NOTICE.md).

## Good to know

- There is no kill switch: when a tunnel for all traffic disconnects, traffic takes the normal route.
- The installed program is in a protected folder. The .zip version runs with administrator rights from the folder you put it in. Any program that can change files in that folder, including other programs on your account, could gain those rights. Do not keep it in a shared folder. Windows asks for permission when you start it manually. The service and the start after sign-in, which run without asking, use copies in protected folders.
- The program has no telemetry. Once a day it asks GitHub for the list of releases to tell you about a new version. It sends nothing about you or your tunnels and downloads nothing; GitHub sees only your IP address, as with any visit. You can turn this off in the settings.
- Logs and the list of tunnel names are plain text. Remove private names and addresses before you attach a log to an issue.
- Report security problems privately through **Security → Report a vulnerability** on GitHub, not in a public issue.

## What's next

No dates, just the order I plan to work in.

**Next**

- VXLAN directly between two computers
- “Which way will the traffic go?”: type an address and see which tunnel handles it
- “Why doesn't it work?”: the program checks the tunnel and tells you what is wrong

**After that**

- WireGuard server mode, with a QR code for phones
- Two computers in one local network without a MikroTik

**Later**

- Kill switch, as an option for each tunnel
- Tunnel groups
- Access to the whole local network behind the server

Missing something? [Open an issue](https://github.com/zaba44/WG-Frog/issues) and tell me how you would use it.

## Build

You need the .NET 10 SDK on Windows.

```
dotnet publish FrogVXLAN.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o output/standalone/x64
dotnet test Tests/FrogVXLAN.Tests.csproj
```

`build.bat` does the same from a menu. It can also make the installer from `Installer/setup.iss`, which needs [Inno Setup 7](https://jrsoftware.org/isdl.php) and the program built with `-p:ForInstaller=true`.

`Autostart/WG-Frog-start.exe` is a small C launcher built from `Autostart/start.c`. Rebuild it with `Autostart/build.bat` (needs Visual Studio Build Tools with C++) only if you change it.

The code and its comments are in English. Every text shown to the user is written in both languages in the same place: `T("polski", "English")`. Names of files, saved settings, command line arguments and messages between processes come from the first, Polish versions and stay as they are, so that updates keep existing tunnels.

## License

[GPL v3](LICENSE) with additional terms in [NOTICE.md](NOTICE.md): keep the author's name and the link to the original, mark modified versions, and do not use the WG-Frog name, logo or frog for them. Third-party components have their own licenses, also listed there.

If the program is useful to you, you can [support its author](https://cuplink.to/zaba44).

“WireGuard” is a registered trademark of Jason A. Donenfeld. This is not an official WireGuard project program.
