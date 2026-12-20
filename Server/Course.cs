using System.Text.RegularExpressions;

namespace Pulse;

/// <summary>The four authored reading lists are the only public course resources.
/// The incident archive and its grading terms stay in Training.</summary>
public static class Course
{
    public record Assignment(string Key, string Kind, int Number, string Text);
    public record Week(int Number, string Focus, string Milestone, string Goal, int[] Cases, Assignment[] Tasks);

    public static readonly Week[] Weeks = Load();
    public static readonly HashSet<string> Keys = Weeks.SelectMany(w => w.Tasks).Select(t => t.Key).ToHashSet();

    static string[] Lines(string file)
    {
        using var stream = typeof(Course).Assembly.GetManifestResourceStream($"Pulse.Course.{file}.md")
            ?? throw new InvalidDataException("Course reading missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n');
    }

    static Dictionary<int, string> Bank(string name) =>
        Lines(name).Select(line => Regex.Match(line, @"^(\d+)\. (.+)$"))
            .Where(m => m.Success).ToDictionary(m => int.Parse(m.Groups[1].Value), m => m.Groups[2].Value);

    static int[] Numbers(string cell)
    {
        var parts = cell.Split(['–', '-']);
        if (!int.TryParse(parts[0], out int first)) return [];
        return Enumerable.Range(first, int.Parse(parts[^1]) - first + 1).ToArray();
    }

    static Week[] Load()
    {
        var topics = Lines("Curriculum");
        var sections = new[] { ("code", Bank("Exercises")), ("interview", Bank("Interview")), ("design", Bank("Design")) };
        List<Week> weeks = [];
        foreach (string line in topics.Where(x => Regex.IsMatch(x, @"^\| \d+ \|")))
        {
            string[] cells = line.Trim('|').Split('|', StringSplitOptions.TrimEntries);
            int week = int.Parse(cells[0]);
            var prefix = $"**Week {week}.** ";
            string goal = topics.Single(t => t.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
            List<Assignment> tasks = [];
            for (int i = 0; i < sections.Length; i++)
            {
                var (kind, bank) = sections[i];
                foreach (int n in Numbers(cells[3 + i])) tasks.Add(new($"{kind}-{n}", kind, n, bank[n]));
            }
            if (week == 12) tasks.Add(new("review-12", "review", 12, cells[2] + ". Document what changed in your diagnosis."));
            weeks.Add(new(week, cells[1], cells[6], goal, Numbers(cells[2]), tasks.ToArray()));
        }
        return weeks.ToArray();
    }
}
