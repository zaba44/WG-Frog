// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using FrogVXLAN.WireGuard;

namespace FrogVXLAN.Networking;

/// <summary>
/// Creates and removes the program's adapter. Does the same as tapctl from OpenVPN (SetupAPI), so OpenVPN is not needed.
/// The adapter is recognized by its name and hardware id, so TAP adapters of other programs stay untouched.
/// </summary>
public static unsafe partial class AdapterInstaller
{
    public const string AdapterName = "FrogVXLAN";
    private const string HardwareId = @"root\tap0901";

    private const string NetworkRegistryKey = @"SYSTEM\CurrentControlSet\Control\Network\{4D36E972-E325-11CE-BFC1-08002BE10318}";
    private const string ClassRegistryKey = @"SYSTEM\CurrentControlSet\Control\Class\{4D36E972-E325-11CE-BFC1-08002BE10318}";
    private static readonly Guid NetworkClass = new("4d36e972-e325-11ce-bfc1-08002be10318");

    private const int DICD_GENERATE_ID = 1, DIF_REGISTERDEVICE = 0x19, SPDRP_HARDWAREID = 1, SPDRP_DRIVER = 9, DIGCF_PRESENT = 2;
    private const int ERROR_NO_DRIVER_SELECTED = unchecked((int)0xE0000203);

    public static string DriverFolder => DriverFiles.Locate(AppContext.BaseDirectory,
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "amd64");

    /// <summary>The id of the FrogVXLAN adapter, or null when there is none.</summary>
    public static Guid? Find()
    {
        foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            if (ni.Name.Equals(AdapterName, StringComparison.OrdinalIgnoreCase)
                && ni.Description.StartsWith("TAP-Windows", StringComparison.OrdinalIgnoreCase))
                return Guid.Parse(ni.Id);
        return null;
    }

    /// <summary>Adds the driver to the Windows driver store (from the "driver" folder next to the program, if present) and creates the adapter.</summary>
    public static void Create(Action<string> log)
    {
        if (RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture)
            throw new InvalidOperationException(T($"Kartę może założyć tylko wersja programu dla tego Windows ({RuntimeInformation.OSArchitecture}).", $"Only the program version made for this Windows can create the adapter ({RuntimeInformation.OSArchitecture})."));
        if (Find() != null) { log(T("Karta FrogVXLAN już istnieje.", "The FrogVXLAN adapter already exists.")); return; }

        string inf = Path.Combine(DriverFolder, "OemVista.inf");
        if (File.Exists(inf))
        {
            var (code, text) = WindowsNetwork.Run("pnputil.exe", "/add-driver", inf);
            // 259 = this version of the driver is already in the store
            if (code is not (0 or 259)) throw new InvalidOperationException(T($"Windows nie przyjął sterownika (kod {code}): {text}", $"Windows did not accept the driver (code {code}): {text}"));
            log(T("Sterownik TAP jest w magazynie Windows.", "The TAP driver is in the Windows driver store."));
        }

        Guid classGuid = NetworkClass;
        nint list = SetupDiCreateDeviceInfoList(&classGuid, 0);
        if (list == -1) throw Failure("SetupDiCreateDeviceInfoList");
        try
        {
            SP_DEVINFO_DATA d = new() { cbSize = sizeof(SP_DEVINFO_DATA) };
            if (SetupDiCreateDeviceInfo(list, "Net", &classGuid, "FrogVXLAN", 0, DICD_GENERATE_ID, &d) == 0) throw Failure("SetupDiCreateDeviceInfo");
            string id = HardwareId + "\0\0";
            fixed (char* p = id)
                if (SetupDiSetDeviceRegistryProperty(list, &d, SPDRP_HARDWAREID, p, id.Length * 2) == 0) throw Failure("SetupDiSetDeviceRegistryProperty");
            if (SetupDiCallClassInstaller(DIF_REGISTERDEVICE, list, &d) == 0) throw Failure("DIF_REGISTERDEVICE");
            try
            {
                if (DiInstallDevice(0, list, &d, null, 0, null) == 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    throw new InvalidOperationException(error == ERROR_NO_DRIVER_SELECTED
                        ? T($"W Windows nie ma sterownika TAP-Windows6. Umieść jego pliki w folderze {DriverFolder}.", $"The TAP-Windows6 driver is not in Windows. Put its files in the folder {DriverFolder}.")
                        : T("Nie udało się zainstalować karty: ", "Could not install the adapter: ") + new Win32Exception(error).Message);
                }
                SetName(ReadAdapterId(list, &d));
            }
            catch
            {
                DiUninstallDevice(0, list, &d, 0, null);   // do not leave a half-created adapter
                throw;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
        log(T("Założono kartę FrogVXLAN.", "The FrogVXLAN adapter was created."));
    }

    private static void SetName(Guid id)
    {
        string? present = null;
        for (int i = 0; i < 100 && present == null; i++)
        {
            using RegistryKey? k = Registry.LocalMachine.OpenSubKey($@"{NetworkRegistryKey}\{id:B}\Connection");
            present = k?.GetValue("Name") as string;
            if (present == null) Thread.Sleep(100);
        }
        string text = T("brak nazwy połączenia w rejestrze", "no connection name in the registry");
        for (int i = 0; i < 20 && present != null; i++)
        {
            (_, text) = WindowsNetwork.Run("netsh.exe", "interface", "set", "interface", "name=" + present, "newname=" + AdapterName);
            if (Find() == id) return;
            Thread.Sleep(250);
        }
        throw new InvalidOperationException(T("Nie udało się nazwać karty: ", "Could not name the adapter: ") + text);
    }

    /// <summary>Removes the program's adapter. The driver stays in the Windows driver store, because another program may use it.</summary>
    public static void Remove(Action<string> log)
    {
        if (Find() is not { } wantedClass) { log(T("Karty FrogVXLAN nie ma w systemie.", "The FrogVXLAN adapter is not in the system.")); return; }
        Guid classGuid = NetworkClass;
        nint list = SetupDiGetClassDevs(&classGuid, null, 0, DIGCF_PRESENT);
        if (list == -1) throw Failure("SetupDiGetClassDevs");
        try
        {
            SP_DEVINFO_DATA d = new() { cbSize = sizeof(SP_DEVINFO_DATA) };
            for (int i = 0; SetupDiEnumDeviceInfo(list, i, &d) != 0; i++)
            {
                string hardware = ReadProperty(list, &d, SPDRP_HARDWAREID);
                if (!hardware.Equals(HardwareId, StringComparison.OrdinalIgnoreCase)) continue;
                if (ReadAdapterId(list, &d) != wantedClass) continue;
                if (DiUninstallDevice(0, list, &d, 0, null) == 0) throw Failure("DiUninstallDevice");
                log(T("Usunięto kartę FrogVXLAN.", "The FrogVXLAN adapter was removed."));
                return;
            }
        }
        finally { SetupDiDestroyDeviceInfoList(list); }
        throw new InvalidOperationException(T("Nie znaleziono urządzenia karty FrogVXLAN.", "The FrogVXLAN adapter device was not found."));
    }

    private static Guid ReadAdapterId(nint list, SP_DEVINFO_DATA* d)
    {
        for (int i = 0; i < 100; i++)
        {
            // "{class}\0012" - the last part is the class subkey with the adapter id
            string driver = ReadProperty(list, d, SPDRP_DRIVER);
            int dash = driver.LastIndexOf('\\');
            if (dash > 0)
            {
                using RegistryKey? k = Registry.LocalMachine.OpenSubKey(ClassRegistryKey + driver[dash..]);
                if (Guid.TryParse(k?.GetValue("NetCfgInstanceId") as string, out Guid id)) return id;
            }
            Thread.Sleep(100);
        }
        throw new InvalidOperationException(T("Windows nie nadał karcie identyfikatora.", "Windows did not assign an identifier to the adapter."));
    }

    private static string ReadProperty(nint list, SP_DEVINFO_DATA* d, int property)
    {
        char* buffer = stackalloc char[512];
        new Span<char>(buffer, 512).Clear();
        return SetupDiGetDeviceRegistryProperty(list, d, property, null, buffer, 1022, null) == 0 ? "" : new string(buffer);
    }

    private static Win32Exception Failure(string where)
    {
        int code = Marshal.GetLastPInvokeError();
        return new Win32Exception(code, $"{where}: {new Win32Exception(code).Message}");
    }

    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public nint Reserved;
    }

    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial nint SetupDiCreateDeviceInfoList(Guid* classGuid, nint window);
    [LibraryImport("setupapi.dll")]
    private static partial int SetupDiDestroyDeviceInfoList(nint list);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiCreateDeviceInfoW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SetupDiCreateDeviceInfo(nint list, string name, Guid* classGuid, string description, nint window, int flags, SP_DEVINFO_DATA* d);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiSetDeviceRegistryPropertyW", SetLastError = true)]
    private static partial int SetupDiSetDeviceRegistryProperty(nint list, SP_DEVINFO_DATA* d, int property, void* data, int bytes);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceRegistryPropertyW", SetLastError = true)]
    private static partial int SetupDiGetDeviceRegistryProperty(nint list, SP_DEVINFO_DATA* d, int property, int* type, void* data, int bytes, int* needed);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial int SetupDiCallClassInstaller(int function, nint list, SP_DEVINFO_DATA* d);
    [LibraryImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", SetLastError = true)]
    private static partial nint SetupDiGetClassDevs(Guid* classGuid, char* enumerator, nint window, int flags);
    [LibraryImport("setupapi.dll", SetLastError = true)]
    private static partial int SetupDiEnumDeviceInfo(nint list, int index, SP_DEVINFO_DATA* d);
    [LibraryImport("newdev.dll", SetLastError = true)]
    private static partial int DiInstallDevice(nint window, nint list, SP_DEVINFO_DATA* d, void* driver, int flags, int* reboot);
    [LibraryImport("newdev.dll", SetLastError = true)]
    private static partial int DiUninstallDevice(nint window, nint list, SP_DEVINFO_DATA* d, int flags, int* reboot);
}
