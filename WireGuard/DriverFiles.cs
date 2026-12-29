// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using FrogVXLAN.Service;

namespace FrogVXLAN.WireGuard;

/// <summary>
/// The folder with the drivers next to the program. Up to version 0.8.3 it was called "sterownik", and an update may replace only the exe,
/// so the old name keeps working.
/// </summary>
internal static class DriverFiles
{
    public const string FolderName = "driver";
    private const string OldFolderName = "sterownik";
    public static readonly string[] FolderNames = [FolderName, OldFolderName];

    /// <summary>The copies in Program Files always get the whole new folder, so the old one is no longer needed there.</summary>
    public static void RemoveOldFolder(string copyFolder) => ServiceInstaller.DeleteFolder(Path.Combine(copyFolder, OldFolderName));

    /// <summary>The path in the new folder, or in the old one when only that one has it.</summary>
    public static string Locate(string programFolder, params string[] path)
    {
        string current = Path.Combine([programFolder, FolderName, .. path]), old = Path.Combine([programFolder, OldFolderName, .. path]);
        return !Path.Exists(current) && Path.Exists(old) ? old : current;
    }
}
