// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace FrogVXLAN.Security;

/// <summary>
/// The folder with the tunnels, settings and log. Usually the one the program runs from. The program started after sign-in runs
/// from a protected copy, but its data stays in the user's folder. Any program can plant a link to a system file there,
/// so that copy reads and writes the data without administrator rights.
/// </summary>
internal static unsafe partial class UserData
{
    public static string Folder { get; private set; } = AppContext.BaseDirectory;

    /// <summary>The protected copy is running, and the data folder belongs to the user.</summary>
    public static bool IsSeparate { get; private set; }

    private static readonly Lazy<SafeAccessTokenHandle> Token = new(RestrictToken);

    public static void SetFolder(string folder) => (Folder, IsSeparate) = (folder, true);

    public static T RunWithDataAccess<T>(Func<T> work) => IsSeparate ? Unprivileged(work) : work();
    public static void RunWithDataAccess(Action work) => RunWithDataAccess(() => { work(); return 0; });

    /// <summary>With the rights the program would have if started without administrator consent. The work must be short and stay on the same thread.</summary>
    public static T Unprivileged<T>(Func<T> work) => WindowsIdentity.RunImpersonated(Token.Value, work);

    /// <summary>Whether an ordinary program of this user can write here.</summary>
    public static bool IsWritable(string folder)
    {
        string attempt = Path.Combine(folder, $"WG-Frog-{Guid.NewGuid():N}.tmp");
        try
        {
            return Unprivileged(() =>
            {
                using (new FileStream(attempt, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// A copy of our own token without administrator rights and with the integrity level of an ordinary program. Windows does not provide the linked token
    /// (TokenLinkedToken) in a form that could open files, unless a system service asks for it.
    /// </summary>
    private static SafeAccessTokenHandle RestrictToken()
    {
        const uint copy = 2, read = 8, adjustDefault = 0x80, luaToken = 4;
        const int owner = 4, level = 25;
        if (OpenProcessToken(-1, copy | read | adjustDefault, out SafeAccessTokenHandle mine) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        using (mine)
        {
            if (CreateRestrictedToken(mine, luaToken, 0, 0, 0, 0, 0, 0, out SafeAccessTokenHandle t) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                // The administrators group would own new files, and this token no longer has it.
                SetInformation(t, owner, WindowsIdentity.GetCurrent().User!, 0);
                SetInformation(t, level, new SecurityIdentifier("S-1-16-8192"), 0x20);
                return t;
            }
            catch { t.Dispose(); throw; }
        }

        static void SetInformation(SafeAccessTokenHandle t, int infoClass, SecurityIdentifier sid, uint attributes)
        {
            byte[] b = new byte[sid.BinaryLength];
            sid.GetBinaryForm(b, 0);
            fixed (byte* p = b)
            {
                var z = new SID_AND_ATTRIBUTES { Sid = (nint)p, Attributes = attributes };
                if (SetTokenInformation(t, infoClass, &z, sizeof(SID_AND_ATTRIBUTES)) == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES { public nint Sid; public uint Attributes; }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int CreateRestrictedToken(SafeAccessTokenHandle token, uint flags, uint n1, nint turnOff, uint n2, nint remove, uint n3, nint restrict, out SafeAccessTokenHandle fresh);
    [LibraryImport("advapi32.dll", SetLastError = true)]
    private static partial int SetTokenInformation(SafeAccessTokenHandle token, int infoClass, void* data, int size);
}
