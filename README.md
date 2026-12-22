# WG-Frog

**English** · [Polski](README.pl.md)

A WireGuard client for Windows that keeps several tunnels on at once and can add VXLAN to one of them.

![WG-Frog main window](docs/main.png)

> This is an early public version. It works for its author every day, but it has not been widely tested or independently audited. Keep another way to reach remote computers while you try it.

## What it does

- Runs several WireGuard tunnels side by side, each in its own process. A tunnel that hangs is restarted without touching the others.
- Imports tunnels from the official WireGuard app, from .zip or .conf files.
- Shows whether the server really replies, not only that the adapter exists.
- Warns when the networks of two connections overlap and helps to solve it.
- Connects chosen tunnels before anyone signs in, using a Windows service.
- Disconnects a tunnel on trusted networks, for example at work, and connects it everywhere else.
- Adds VXLAN over a tunnel and prepares the commands for a MikroTik router.
- Encrypts keys for your Windows account. A master password, a PIN and a password-protected backup are optional.
- English and Polish interface, light and dark theme.

## Install

1. Download the .zip file from [Releases](https://github.com/zaba44/WG-Frog/releases) and unpack it to a permanent folder, for example `C:\Tools\WG-Frog`. Do not use `C:\Program Files\WG-Frog`: the Windows service keeps its own copy there.
2. Start `WG-Frog.exe`. The `sterownik` (driver) folder must stay next to it.

The program needs administrator rights, because it creates network adapters. It is not code-signed, so Windows will show “Unknown publisher” and SmartScreen may warn you. You can compare the file's SHA-256 checksum with the one on the release page.

Only the 64-bit version for Intel and AMD processors (x64) on Windows 11 has been tested. .NET is included.

## Help

Click **Help** in the program or read it here: [English](Pomoc/pomoc.en.md), [Polski](Pomoc/pomoc.pl.md).

## Good to know

- There is no kill switch: when a tunnel for all traffic disconnects, traffic takes the normal route.
- The program runs with administrator rights from the folder you put it in. Any program that can change files in that folder, including other programs on your account, could gain those rights. Do not keep it in a shared folder. The service runs from a protected folder.
- The program has no telemetry and does not check for updates.
- Logs and the list of tunnel names are plain text. Remove private names and addresses before you attach a log to an issue.
- Report security problems privately through **Security → Report a vulnerability** on GitHub, not in a public issue.

## Build

You need the .NET 10 SDK on Windows.

```
dotnet publish FrogVXLAN.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o output/standalone/x64
dotnet test Testy/FrogVXLAN.Testy.csproj
```

The code and its comments are in Polish. Every text shown to the user is written in both languages in the same place: `T("polski", "English")`.

## License

[GPL v3](LICENSE) with additional terms in [NOTICE.md](NOTICE.md): keep the author's name and the link to the original, mark modified versions, and do not use the WG-Frog name, logo or frog for them. Third-party components have their own licenses, also listed there.

If the program is useful to you, you can [support its author](https://cuplink.to/zaba44).

“WireGuard” is a registered trademark of Jason A. Donenfeld. This is not an official WireGuard project program.
