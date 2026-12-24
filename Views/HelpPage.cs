// © 2026 Dominik Żabiński, https://github.com/zaba44/WG-Frog. SPDX-License-Identifier: GPL-3.0-only. Additional terms: NOTICE.md
using System.Text;
using FrogVXLAN.Ui;
using static FrogVXLAN.Ui.Look;

namespace FrogVXLAN.Views;

/// <summary>Help from Help\*.md, the same file you read on GitHub. Every "##" chapter is a separate card.</summary>
internal sealed class HelpPage : Page
{
    private const int PerRow = 5;
    private readonly Action _goBack;
    private readonly Action<Page> _navigate;
    private readonly int _chapter;

    public HelpPage(Action goBack, Action<Page> navigate, int chapter = 0)
    {
        (_goBack, _navigate, _chapter) = (goBack, navigate, chapter);
        List<(string Title, string Content)> r = Chapters(Load());
        var adapters = new StackLayout([.. r.Select((x, i) => (Control)new ActionButton(x.Title, () => navigate(new HelpPage(goBack, navigate, i)), ButtonKind.Filter) { IsSelected = i == chapter })
            .Chunk(PerRow).Select(x => new RowLayout(x) { Gap = 6 })]) { Gap = 6 };
        BuildSheet(T("Pomoc", "Help"), goBack, [adapters, new TextLabel(r[chapter].Title, 17, 2), .. Blocks(r[chapter].Content).Select(BuildControl)]);
    }

    public override Page Recreate() => new HelpPage(_goBack, _navigate, _chapter);

    internal static string Load()
    {
        using Stream s = typeof(HelpPage).Assembly.GetManifestResourceStream(IsEnglish ? "help.en.md" : "help.pl.md")!;
        using var c = new StreamReader(s, Encoding.UTF8);
        return c.ReadToEnd().Replace("\r\n", "\n");
    }

    internal static List<(string Title, string Content)> Chapters(string md) =>
        [.. md.Split("\n## ").Skip(1).Select(x => x.Split('\n', 2)).Select(x => (x[0].Trim(), x[1].Trim()))];

    internal enum Block { Paragraph, Heading, Bullet, Code }

    internal static IEnumerable<(Block Kind, string Text)> Blocks(string md)
    {
        string[] lines = md.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string l = lines[i].Trim();
            if (l.StartsWith("```"))
            {
                int start = i + 1;
                while (++i < lines.Length && !lines[i].StartsWith("```")) { }
                yield return (Block.Code, string.Join("\r\n", lines[start..i]));
            }
            else if (l.StartsWith("### ")) yield return (Block.Heading, l[4..]);
            else if (l.StartsWith("- ")) yield return (Block.Bullet, "•  " + PlainText(l[2..]));
            else if (l.Length > 0) yield return (Block.Paragraph, PlainText(l));
        }
    }

    /// <summary>Bold text marks names seen on the screen, so in the window it becomes quoted.</summary>
    private static string PlainText(string s)
    {
        string[] c = s.Replace("`", "").Split("**");
        return string.Concat(c.Select((x, i) => i % 2 == 0 ? x : IsEnglish ? $"“{x}”" : $"„{x}”"));
    }

    private static Control BuildControl((Block Kind, string Text) b) => b.Kind switch
    {
        Block.Heading => new TextLabel(b.Text, 15, 2),
        Block.Code => new TextField(b.Text, b.Text.Split('\n').Length, readOnly: true),
        _ => new TextLabel(b.Text),
    };
}
