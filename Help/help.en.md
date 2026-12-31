# WG-Frog: help

[Polski](help.pl.md)

WG-Frog connects your computer to WireGuard servers. It can keep several tunnels on at once and add VXLAN to one of them. It does not need the WireGuard app, but can run next to it.

## First steps

Click **Add** and paste a WireGuard configuration or load it from a .conf file. Then click **Connect**.

### Tunnels from the WireGuard app

1. In the WireGuard app click the arrow next to “Add Tunnel” and export all tunnels to a .zip file.
2. In WG-Frog click **Import…**, **Choose file…** and pick that file.
3. Select the tunnels to add and click **Import**.
4. Delete the exported file, because it contains unencrypted keys.

Use the same tunnel in only one program and on one computer at a time. Two with the same key keep disconnecting each other.

### New version

When a new version is out, the program shows a notification and a **New version** button above the list. It opens the releases page on GitHub with the description and the download. The program checks this once a day and downloads nothing by itself. You can turn this off in the settings.

**Installed program:** click **Quit** and run the new installer. Your tunnels and settings stay, and the service and the copy started after sign-in update themselves when the program starts.

**Program from a .zip file:** click **Quit**, replace WG-Frog.exe in the program folder and start it. Your tunnels and settings stay, and the copy started after sign-in updates itself. The `driver` folder must be next to the program. Up to version 0.8.3 it was called `sterownik`; that one works too, so replacing the exe file alone is enough.

The folder `C:\Program Files\WG-Frog` belongs to the service. If you have unpacked the program there, it offers on start to copy itself together with your tunnels to `%LOCALAPPDATA%\Programs\WG-Frog` and puts a shortcut on the desktop. The old folder stays as it is. Put later versions into the new one: right-click the shortcut and choose **Open file location**.

### From a .zip file to the installer

1. In the old program click **Quit**.
2. Run the installer and start WG-Frog from the Start menu.
3. The program finds the old folder and asks whether to copy the tunnels. If it does not find it, click **Tunnels from the zip version…** on the empty list and choose the folder with your previous WG-Frog.exe.

The old folder stays unchanged as a backup. From now on start only the installed program: changes made in one are not visible in the other. When everything works, you can delete the old folder.

### Uninstalling

Remove WG-Frog in Windows Settings, **Apps**, **Installed apps**. This also removes the service, starting after sign-in, the FrogVXLAN adapter and the firewall rules. You will be asked about the tunnels, and they stay unless you choose to delete them.

## List and states

- **Connected**: the server replied within the last 3 minutes.
- **Connecting…**: the adapter is ready and the program is waiting for the first reply.
- **Idle**: nothing is being sent, so it is unknown whether the server responds. The first traffic will show.
- **Server not responding**: data goes out, but nothing has come back for over 20 seconds. Check the internet connection, server address and keys. The program keeps trying to wake the server and notices by itself when it is back. If the tunnel has several servers, you will see which one is silent. A server whose name cannot be resolved does not block the others: the program adds it by itself when the name starts working. The exception is a server meant to carry the whole internet or the DNS of this computer. Without its address the tunnel will not start.
- **Networks overlap**: the tunnel works, but another connection has the same addresses. Click **Resolve**.
- **Hung, reconnecting**: the program ends this tunnel and connects it again by itself.

Active tunnels are at the top of the list. Click the bar under the header to show only active ones. A star adds a tunnel to favourites.

Right-click a tunnel for a menu: connect, edit, save as .conf, copy the configuration and delete.

## Tray and startup

The X button hides the window to the tray and the tunnels keep working. Left-click the icon to open the window, right-click it for tunnels with switches. **Quit** closes the program.

A coloured icon means some tunnel is working, grey means none, and an exclamation mark means a problem. Windows 11 hides new icons under the ^ arrow near the clock. You can drag it from there to the taskbar.

### Connecting after sign-in

In **Settings** turn on **Start after signing in to Windows**, and on the tunnel select **Connect at startup**. If you move the program folder, start the program once from the new location.

Windows then starts the program without asking for permission, so it starts a protected copy from `C:\Program Files\WG-Frog-okno`, which other programs cannot replace. Tunnels, settings and the log stay where they were. After you turn this option off, the copy is removed, at the latest the next time you start the program from its own folder. With the .zip version do that before you delete the folder; uninstalling does it for you.

## Before sign-in

Select **Before sign-in** on the tunnel. The program installs a Windows service that connects this tunnel right after the computer starts. The tunnel also works after you sign out and after you close the window.

- A manual disconnect lasts until you sign out or restart Windows. Then the service connects the tunnel again.
- Without internet the service keeps trying, every 20 seconds and after every network change.
- The computer itself can read a copy of this tunnel's key, without your password or PIN. Only administrators can access it.
- With **Quit** you choose whether to close only the program or stop the service too. A stopped service starts again with the program or the computer.
- After you replace WG-Frog.exe, the service updates itself when the program first starts. Its tunnels disconnect for a few seconds.
- The service disappears after you clear the option on the last tunnel or click **Remove service…** in Settings. With the .zip version do this before deleting the program folder; uninstalling does it for you.

## Trusted networks

At work a tunnel to work is not needed. The program can disconnect it there and connect it everywhere else.

1. When you are there, select **Connect at startup** or **Before sign-in** on the tunnel and click **Trusted networks…**.
2. Enter a name, click **Save this network**, then **Save**.

- A network is recognised by the router's MAC and IP address, the same way over cable and Wi-Fi. After replacing the router, save the network again.
- Recognising it by the Wi-Fi name alone is an extra. Newer Windows versions provide the name only with Location turned on.
- A manual connect or disconnect lasts until you enter or leave a trusted network.
- A router's MAC address and a Wi-Fi name can be faked. Do not use this for a tunnel that should protect traffic on untrusted networks.

## Problems

### Networks overlap

Before connecting, the program compares the tunnel's networks with the local network and other tunnels. If something overlaps, you can:

- send only selected addresses through the new tunnel,
- disconnect the other tunnel,
- connect anyway or send the whole network through the tunnel.

The **Resolve** button on a running tunnel asks first and disconnects it for a moment only after you choose.

When a tunnel connects automatically, the program uses your previous choice. Without one it does not connect and shows a notification.

### The tunnel hung

Every tunnel is a separate process. If it stops responding, the program connects it again after half a minute. Buttons in **Settings** end a tunnel immediately. If the window itself hangs, start the program again. It will offer to end the previous one.

### Log

Open the details and log below the tunnel description. It is also in WG-Frog.log next to the program, and the service log is in `C:\Program Files\WG-Frog\dane`. The log also records when the server stops and starts responding. Three older files are kept, for example WG-Frog.1.log. They contain no keys, but they do contain tunnel names and addresses.

## VXLAN and MikroTik

VXLAN carries a whole local network through the tunnel, including DHCP. You need a router that supports it, for example MikroTik with RouterOS 7.

1. In the tunnel window select **Add VXLAN**.
2. Enter the router's address in the tunnel, the VNI, and the names of the bridge and the WireGuard interface on the router. Save.
3. Click **MikroTik…** below the path diagram. You get commands to paste and commands that undo them.

- VXLAN works in one tunnel at a time, because it uses one network adapter.
- Do not bridge the FrogVXLAN adapter with an Ethernet adapter in Windows. It may create a network loop.
- VXLAN without WireGuard is not encrypted.

### VXLAN is waiting for the router

WireGuard works, but VXLAN is waiting for the router or the adapter has a 169.254… address? Check in this order:

- **An antivirus with its own firewall**, for example Norton or ESET. The program adds a rule only to Windows Firewall. In the antivirus, allow incoming UDP on the port from the VXLAN settings (usually 4789) from the router's address in the tunnel. In Norton the tunnel's network (the adapter “Frog-” and the tunnel name) also had to be marked as private. Do this only with a network you trust.
- **The port on the router.** Commands from versions before 0.9.3 did not give it next to the computer's address, and RouterOS before 7.18 then used 8472. Check with `/interface vxlan vteps print detail`. The port must be the same as in the tunnel.

## Security

The keys are encrypted for your Windows account. On another computer or after reinstalling Windows such tunnels cannot be read. There are two ways around this:

- **Master password** (Settings, Security): copy the file WG-Frog-sejf.json to the new computer and enter the password once. The .zip version keeps it in the program folder, the installed one in `%LOCALAPPDATA%\WG-Frog`.
- **Export…** below the list: saves tunnels to a password-protected .wgfrog file, or to a .zip with unencrypted .conf files.

The password cannot be recovered. Without it you cannot open the tunnels on another computer or after reinstalling Windows.

After setting the password you can add a PIN and choose when the program asks for it. After 5 wrong attempts only the password works.

- The PIN stops a person who sits down at your unlocked computer. It does not stop another program running under your account.
- With **Ask for the master password every time the program starts**, your Windows account alone is not enough to open the tunnel file.
- Tunnel names, VXLAN settings and the log are always plain text.

## Changes in Windows

- Tunnel adapters named `Frog-name`, which disappear after disconnecting together with their addresses, routes and DNS.
- The FrogVXLAN adapter, if you use VXLAN. A button in **Settings** removes it.
- The WireGuard and TAP-Windows6 drivers.
- Firewall rules named “FrogVXLAN (…)”, only for this program, while the window or the service is running.
- The task “WG-Frog - start z Windows” in Task Scheduler and the folder `C:\Program Files\WG-Frog-okno`, if you turn on starting after sign-in.
- The WG-Frog service and a folder in Program Files, if a tunnel connects before sign-in.

The files WG-Frog-tunele.json or WG-Frog-sejf.json and WG-Frog.log are created next to the program. The installed program keeps them in `%LOCALAPPDATA%\WG-Frog`.

A tunnel for all internet traffic (0.0.0.0/0, and ::/0 for IPv6) works, but after it disconnects the traffic takes the normal route. The program has no kill switch.

You can start the program with `--connect name` to connect the given tunnels right away.
