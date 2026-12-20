using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace Pulse;

public record Case(int Id, string Title, string Brief, string Service, string Solution, string[] Keywords, Sample[] Events);
public record Diagnosis(string Project, int Id, string Hypothesis, string[] Observations, string[] Evidence);
public class Training
{
    readonly Case[] cases;
    public Training()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "cases.json");
        cases = File.Exists(path) ? JsonSerializer.Deserialize<Case[]>(File.ReadAllText(path), Control.Json)! : [];
    }
    public object Index() => cases.Select(c => new { c.Id, c.Title, c.Brief, c.Service });
    Case Find(int id) => cases.FirstOrDefault(c => c.Id == id) ?? throw new InvalidDataException("Unknown incident lab");
    static Sample[] Signals(Case c) => c.Events.Select(e => Sanitize.Scrub(e with
    {
        Project = "lab",
        Ts = e.Ts + 900000,
        TraceId = e.TraceId ?? "",
        SpanId = e.SpanId ?? "",
        ParentId = e.ParentId ?? "",
        Message = e.Message ?? "",
        Name = e.Name ?? ""
    })).ToArray();
    public object Open(int id, Project p)
    {
        var c = Find(id);
        var report = p.Reports.FirstOrDefault(r => r.Id == id);
        var events = Signals(c);
        return new
        {
            c.Id,
            c.Title,
            c.Brief,
            c.Service,
            report,
            solution = report == null ? null : c.Solution,
            events = events.Select(e => new { key = Identity.Key(e), sample = e })
        };
    }

    // Match whole words and keep decimals intact. Formatting a number as 1,024 or 1,024.0
    // should not affect a citation. The lab UI displays at most three decimal places.
    static string Words(string text)
    {
        text = Regex.Replace(text.ToLowerInvariant(), @"(?<=\d),(?=\d{3}\b)", "");
        text = Regex.Replace(text, @"(?<=\d)ms\b", " ms");
        var parts = Regex.Matches(text, @"[\p{L}\p{N}]+(?:\.\d+)?").Select(m =>
            decimal.TryParse(m.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
                ? n.ToString("G29", CultureInfo.InvariantCulture) : m.Value);
        return string.Join(' ', parts);
    }

    static bool Cites(Sample sample, string note)
    {
        var words = " " + Words(note) + " ";
        bool Has(string phrase) => phrase.Length > 0 && words.Contains(" " + phrase + " ", StringComparison.Ordinal);

        if (sample.Kind == "log")
        {
            // Use the selected log's message, never common metadata such as lab.case or service.
            foreach (var token in sample.Message.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int equal = token.IndexOf('=');
                if (equal <= 0 || equal == token.Length - 1) continue;
                var field = Words(token[..equal]);
                var value = Words(token[(equal + 1)..]);
                if (Has($"{field} {value}") || Has($"{value} {field}") ||
                    Has($"{field} was {value}") || Has($"{field} is {value}") || Has($"{field} of {value}"))
                    return true;
            }
            return false;
        }
        return Has(Words(sample.Name)) ||
               Has(Words(sample.Value.ToString("0.###", CultureInfo.InvariantCulture))) ||
               (sample.Kind == "span" && Has(Words(sample.SpanId)));
    }

    public void Submit(Control control, Diagnosis d)
    {
        var c = Find(d.Id);
        var data = Signals(c);
        Control.Require(d.Hypothesis?.Trim().Length is >= 30 and <= 1200 && d.Observations?.Length == 3 && d.Evidence?.Length == 3,
            "Write a hypothesis of at least 30 characters and select three exhibits.");
        string[] kinds = ["log", "metric", "span"];
        string[] hints = [
            "In your log finding, quote a field=value pair from the selected message.",
            "In your metric finding, include the selected metric's name or displayed value.",
            "In your trace finding, include the selected operation, duration in ms or span ID."
        ];
        for (int i = 0; i < 3; i++)
        {
            var sample = data.FirstOrDefault(e => e.Kind == kinds[i] && Identity.Key(e) == d.Evidence![i]);
            Control.Require(sample != null && d.Observations![i]?.Trim().Length is >= 12 and <= 500,
                "Cite a record and describe the finding for each signal.");
            Control.Require(Cites(sample!, d.Observations![i]), hints[i]);
        }
        Control.Require(d.Observations!.Select(o => o.Trim().ToLowerInvariant()).Distinct().Count() == 3, "Provide a separate finding for each exhibit.");
        Control.Require(c.Keywords.Any(k => d.Hypothesis!.Contains(k, StringComparison.OrdinalIgnoreCase)),
            "Revisit the causal mechanism. Explain which operation or resource broke and how it affected the request.");
        control.Change(w =>
        {
            var p = w.Find(d.Project);
            if (!p.Reports.Any(r => r.Id == d.Id)) p.Reports.Add(new(d.Id, Control.Now, d.Hypothesis!, d.Observations!, d.Evidence!));
        });
    }
}
