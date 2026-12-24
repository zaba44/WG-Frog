# WG-Frog: copyright and additional terms

Copyright © 2026 Dominik Żabiński. Original: https://github.com/zaba44/WG-Frog

WG-Frog is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License, version 3, as published by the Free Software Foundation. It is distributed WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See [LICENSE](LICENSE) for details.

## Additional terms under section 7 of the GPL

1. **Author attribution (7b).** Every copy and every modified version must keep the notice “© Dominik Żabiński” and the link to the original project, both in the source code and in the legal notices shown by the program (Settings, About).
2. **Marking changes (7c).** The origin of this program must not be misrepresented. Modified versions must be clearly marked as modified and as different from the original WG-Frog.
3. **Name and logo (7e).** This license grants no rights to use the name “WG-Frog”, its logo or its frog mascot as trade names, trademarks or service marks. A modified version therefore needs its own name and graphics.

## Additional permission under section 7 of the GPL

You may combine this program with the unmodified `wireguard.dll` library by WireGuard LLC and with the Microsoft .NET runtime, and distribute the result, even though these components have their own licenses. For everything else the GPL applies.

## Graphics

The frog and logo graphics (`app.ico`, the files in `Graphics` and `docs`) are not covered by the GPL. © Dominik Żabiński, all rights reserved. You may build the program with them and distribute unmodified copies of WG-Frog that contain them.

## Included third-party components

| Component | Location | License |
|---|---|---|
| wireguard.dll 1.1, © WireGuard LLC | `driver/wireguard` | [Prebuilt Binaries License](driver/wireguard/LICENSE.txt) |
| TAP-Windows6 9.27.0, © OpenVPN | `driver/amd64`, `driver/arm64` | [GPL v2](driver/COPYRIGHT.GPL), [source code](driver/source/tap-windows6-9.27.0.zip) ([origin](https://github.com/OpenVPN/tap-windows6/archive/refs/tags/9.27.0.zip)) |

The driver files are unmodified and separate from the program. In the release files the `driver` folder is named `sterownik`. The TAP-Windows6 source code is in its `source` folder, in this repository and in every build that contains the driver. The release files also contain the .NET runtime, © .NET Foundation and Contributors, under the MIT license. Its license texts are in the `licenses` folder of the release.

“WireGuard” is a registered trademark of Jason A. Donenfeld. WG-Frog is not an official WireGuard project program and is not endorsed by it.
