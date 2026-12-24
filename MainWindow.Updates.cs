// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net.Http;
using System.Text.Json;
using FrogVXLAN.Views;

namespace FrogVXLAN;

/// <summary>Information about a new version: a button above the pages and one notification for each version.</summary>
partial class MainWindow
{
    private const long FirstUpdateCheck = 60_000, UpdateCheckInterval = 24 * 3_600_000, UpdateCheckRetry = 3_600_000;

    private Version? _newVersion;
    private long _nextUpdateCheck = Environment.TickCount64 + FirstUpdateCheck;   // after the automatic tunnels, which may carry the internet

    Version? IMainWindow.NewVersion => _newVersion;
    void IMainWindow.ShowNewVersion() => OpenUrl(UpdateCheck.ReleasesPage);

    /// <summary>Every second, from the window timer.</summary>
    private async Task CheckForUpdate()
    {
        if (_store.Settings.SkipUpdateCheck) { _newVersion = null; return; }
        if (Environment.TickCount64 < _nextUpdateCheck) return;
        _nextUpdateCheck = Environment.TickCount64 + UpdateCheckRetry;
        try
        {
            Version? v = await Task.Run(UpdateCheck.FindNewer);
            if (_stopping || IsDisposed) return;
            _nextUpdateCheck = Environment.TickCount64 + UpdateCheckInterval;
            if (_store.Settings.SkipUpdateCheck) return;   // turned off in the meantime
            _newVersion = v;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { return; }   // no internet is not a reason to bother anyone

        if (_newVersion == null || _store.Settings.AnnouncedVersion == _newVersion.ToString()) return;
        _store.Settings.AnnouncedVersion = _newVersion.ToString();
        SaveQuietly();
        Log(T($"Jest nowa wersja programu: {_newVersion}. Opis i plik do pobrania: {UpdateCheck.ReleasesPage}", $"A new version of the program is available: {_newVersion}. Description and download: {UpdateCheck.ReleasesPage}"));
        _tray?.Notify(T($"Nowa wersja WG-Frog {_newVersion}", $"New version: WG-Frog {_newVersion}"), T("Otwórz okno programu i kliknij „Nowa wersja”, żeby zobaczyć, co się zmieniło.", "Open the program window and click “New version” to see what has changed."), false);
    }

    internal void SetNewVersionForTest(Version v) { _newVersion = v; RefreshState(); }
}
