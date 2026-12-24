// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Text.Json;
using Xunit;

namespace FrogVXLAN.Tests;

public class UpdateTests
{
    [Fact]
    public void Newest_release_is_the_highest_version_not_the_latest_entry()
    {
        const string json = """
            [{"tag_name":"0.8.3","draft":false,"prerelease":true},{"tag_name":"v0.10","draft":false},{"tag_name":"0.9.0"},
             {"tag_name":"9.9.9","draft":true},{"tag_name":"test-build"},{"tag_name":7},{},"x"]
            """;
        Assert.Equal(new Version(0, 10, 0), UpdateCheck.Newest(json));
        Assert.Null(UpdateCheck.Newest("[]"));
    }

    [Theory]
    [InlineData("""{"message":"API rate limit exceeded"}""")]
    [InlineData("<html>Sign in to the hotel network</html>")]
    public void Other_reply_is_an_error_and_not_a_new_version(string text) => Assert.ThrowsAny<JsonException>(() => UpdateCheck.Newest(text));

    [Fact]
    public void Own_version_has_three_parts() => Assert.True(UpdateCheck.Current is { Build: >= 0, Revision: -1 });

    [Fact]
    public void Turning_the_check_off_is_saved()
    {
        var m = new TunnelStore { Settings = { SkipUpdateCheck = true, AnnouncedVersion = "1.2.3" } };
        AppSettings u = JsonSerializer.Deserialize(JsonSerializer.Serialize(m, Json.Default.TunnelStore), Json.Default.TunnelStore)!.Settings;
        Assert.Equal((true, "1.2.3"), (u.SkipUpdateCheck, u.AnnouncedVersion));
        Assert.DoesNotContain("skipUpdateCheck", JsonSerializer.Serialize(new TunnelStore(), Json.Default.TunnelStore));
    }
}
