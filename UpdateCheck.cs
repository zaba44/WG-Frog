// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace FrogVXLAN;

/// <summary>Asks GitHub whether there is a newer release. Only tells about it: nothing is downloaded or replaced.</summary>
internal static class UpdateCheck
{
    /// <summary>Always this address, never one from the reply.</summary>
    public const string ReleasesPage = "https://github.com/zaba44/WG-Frog/releases";
    private const string Address = "https://api.github.com/repos/zaba44/WG-Frog/releases?per_page=20";

    public static Version Current { get; } = ThreeParts(Assembly.GetExecutingAssembly().GetName().Version!);

    /// <summary>Null = this is the newest version. Without internet or a sensible reply it throws HttpRequestException, OperationCanceledException or JsonException.</summary>
    public static async Task<Version?> FindNewer()
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 2 << 20 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WG-Frog");   // GitHub requires a name; the version stays here
        return Newest(await client.GetStringAsync(Address)) is { } v && v > Current ? v : null;
    }

    /// <summary>The highest published version, including pre-releases. Tags that are not a version are skipped.</summary>
    internal static Version? Newest(string json)
    {
        using JsonDocument d = JsonDocument.Parse(json);
        if (d.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException();
        Version? newest = null;
        foreach (JsonElement e in d.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || e.TryGetProperty("draft", out JsonElement draft) && draft.ValueKind == JsonValueKind.True) continue;
            if (!e.TryGetProperty("tag_name", out JsonElement tag) || tag.ValueKind != JsonValueKind.String || !Version.TryParse(tag.GetString()!.TrimStart('v'), out Version? v)) continue;
            v = ThreeParts(v);
            if (newest == null || v > newest) newest = v;
        }
        return newest;
    }

    private static Version ThreeParts(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
