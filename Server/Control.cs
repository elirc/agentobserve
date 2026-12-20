using System.Text.Json;
namespace Pulse;

public record Org(string Id, string Name);
public record Board(string Id, string Name, string Service, string Metric, string Stat, string Kind, string Group);
public record Rule(string Id, string Name, string Service, string Metric, double Threshold, int Minutes, string Route,
    string Severity, bool Enabled = true, bool Firing = false, double? Last = null, long Checked = 0,
    string ObjectiveId = "", double? ShortValue = null, double? LongValue = null);
public record Objective(string Id, string Service, double Target, int Days);
public record Deploy(string Id, string Service, string Version, long Ts, string Note);
public record Update(long Ts, string Note);
public record Incident(string Id, string Name, string Service, string Severity, string Status, long Ts,
    string Owner, List<Update> Timeline, string RuleId = "");
public record Notice(string Id, string IncidentId, long Ts, string Route, string Message, string Status, int Attempts = 0, long Next = 0);
public record Report(int Id, long Ts, string Hypothesis, string[] Observations, string[] Evidence);
public class Project
{
    public required string Id { get; set; }
    public required string Org { get; set; }
    public required string Name { get; set; }
    public int Retention { get; set; } = 7;
    public List<Board> Boards { get; set; } = [];
    public List<Rule> Rules { get; set; } = [];
    public List<Objective> Objectives { get; set; } = [];
    public List<Deploy> Deploys { get; set; } = [];
    public List<Incident> Incidents { get; set; } = [];
    public List<Notice> Notices { get; set; } = [];
    public List<Report> Reports { get; set; } = [];
    public HashSet<string> Practice { get; set; } = [];
}
public class Workspace
{
    public List<Org> Orgs { get; set; } = [new("acme", "Acme Inc.")];
    public List<Project> Projects { get; set; } = [new() { Id = "prod", Org = "acme", Name = "Production" }];
    public Project Find(string id) => Projects.FirstOrDefault(p => p.Id == id) ?? throw new InvalidDataException("Unknown project");
}
public record ActionInput(string Op, string Project = "prod", string Id = "", string Name = "", string Service = "",
    string Metric = "", string Stat = "mean", string Kind = "metric", string Group = "", double Value = 0, int Window = 5,
    string Route = "Inbox", string Severity = "P2", string Note = "", string Owner = "", string Status = "");
public class Control
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public static string Id() => Guid.NewGuid().ToString("N")[..12];
    public static string[] Routes => ["Inbox", "On-call", "Platform", "Payments"];
    readonly object mutex = new();
    readonly Action<string> save;
    string snapshot;
    public Control(string directory, bool cluster, bool seed)
    {
        var file = Path.Combine(directory, "workspace.json");
        string? data;
        if (cluster)
        {
            var pg = new ClusterState();
            data = pg.Read();
            save = pg.Save;
        }
        else
        {
            data = File.Exists(file) ? File.ReadAllText(file) : null;
            save = json => { File.WriteAllText(file + ".tmp", json); File.Move(file + ".tmp", file, true); };
        }
        if (data == null)
        {
            var w = new Workspace();
            if (seed) Demo.Configure(w.Projects[0]);
            data = JsonSerializer.Serialize(w, Json);
            save(data);
        }
        snapshot = data;
    }
    public Workspace Read() => JsonSerializer.Deserialize<Workspace>(Volatile.Read(ref snapshot), Json)!;
    public void Change(Action<Workspace> edit)
    {
        lock (mutex)
        {
            var w = Read();
            edit(w);
            var next = JsonSerializer.Serialize(w, Json);
            if (next == snapshot) return;
            if (next.Length > 4_000_000) throw new InvalidDataException("Workspace limit reached");
            save(next);
            Volatile.Write(ref snapshot, next);
        }
    }
    public static void Require(bool ok, string problem = "Check the supplied fields")
    {
        if (!ok) throw new InvalidDataException(problem);
    }
    public static void Notify(Project p, Incident incident, string route, string message)
    {
        var status = Webhook(route) == null ? "Delivered" : "Pending";
        p.Notices.Insert(0, new(Id(), incident.Id, Now, route, message, status));
        if (p.Notices.Count > 500) p.Notices.RemoveAll(n => n.Status == "Delivered" && n.Ts < p.Notices[499].Ts);
    }
    public static Uri? Webhook(string route) => route != "Inbox" &&
        Uri.TryCreate(Environment.GetEnvironmentVariable("PULSE_WEBHOOK_" + route.Replace("-", "").ToUpperInvariant()), UriKind.Absolute, out var uri)
        && uri.Scheme == "https" ? uri : null;

    public string Apply(ActionInput a)
    {
        var id = Id();
        foreach (var prop in typeof(ActionInput).GetProperties().Where(p => p.PropertyType == typeof(string)))
            Require(prop.GetValue(a) is string s && s.Length <= (prop.Name == "Note" ? 1000 : 128));
        Change(w =>
        {
            var p = w.Find(a.Project);
            void Title() => Require(!string.IsNullOrWhiteSpace(a.Name), "A name is required");
            void Service() => Require(!string.IsNullOrWhiteSpace(a.Service), "A service is required");
            void Priority() => Require(a.Severity is "P1" or "P2" or "P3" or "P4");
            switch (a.Op)
            {
                case "practice":
                    Require(Course.Keys.Contains(a.Id) && a.Status is "done" or "open", "Unknown practice item");
                    if (a.Status == "done") p.Practice.Add(a.Id);
                    else p.Practice.Remove(a.Id);
                    break;
                case "org":
                    Title(); Require(w.Orgs.Count < 50 && w.Projects.Count < 100);
                    w.Orgs.Add(new(id, a.Name));
                    w.Projects.Add(new() { Org = id, Id = id, Name = "Default" });
                    break;
                case "project":
                    Title(); Require(w.Orgs.Any(o => o.Id == a.Id) && w.Projects.Count < 100);
                    w.Projects.Add(new() { Org = a.Id, Id = id, Name = a.Name });
                    break;
                case "renameOrg":
                    Title(); var index = w.Orgs.FindIndex(o => o.Id == p.Org);
                    w.Orgs[index] = new(p.Org, a.Name);
                    break;
                case "renameProject": Title(); p.Name = a.Name; break;
                case "retention":
                    Require(a.Window is >= 1 and <= 90, "Retention must be 1 to 90 days");
                    Require(p.Objectives.All(o => o.Days <= a.Window), "Shorten or remove longer SLO windows first");
                    p.Retention = a.Window; break;
                case "board":
                    Title(); Require(p.Boards.Count < 60 && a.Kind is "span" or "metric" or "log"
                        && a.Stat is "count" or "mean" or "sum" or "p95" or "max" or "errors");
                    p.Boards.Add(new(id, a.Name, a.Service, a.Metric, a.Stat, a.Kind, a.Group.Trim().Length == 0 ? "My dashboard" : a.Group));
                    break;
                case "removeBoard": Require(p.Boards.RemoveAll(b => b.Id == a.Id) > 0); break;
                case "rule":
                    Title(); Priority();
                    Require(Routes.Contains(a.Route) && a.Window is >= 1 and <= 60 && a.Metric.Length > 0 && p.Rules.Count < 40);
                    if (a.Metric == "slo.burn")
                    {
                        var objective = p.Objectives.Find(o => o.Id == a.Id)
                            ?? throw new InvalidDataException("Select an availability objective");
                        Require(a.Window >= 5 && a.Value > 0, "Burn policies need a positive threshold and a window of 5 to 60 minutes");
                        p.Rules.Add(new(id, a.Name, objective.Service, a.Metric, a.Value, a.Window, a.Route, a.Severity, ObjectiveId: objective.Id));
                    }
                    else
                    {
                        Service();
                        p.Rules.Add(new(id, a.Name, a.Service, a.Metric, a.Value, a.Window, a.Route, a.Severity));
                    }
                    break;
                case "toggleRule":
                    int k = p.Rules.FindIndex(r => r.Id == a.Id); Require(k >= 0);
                    p.Rules[k] = p.Rules[k] with { Enabled = !p.Rules[k].Enabled }; break;
                case "removeRule": Require(p.Rules.RemoveAll(r => r.Id == a.Id) > 0); break;
                case "retryNotice":
                    var notice = p.Notices.FindIndex(n => n.Id == a.Id && n.Status == "Failed");
                    Require(notice >= 0, "Delivery is no longer failed");
                    Require(Webhook(p.Notices[notice].Route) != null, "Configure a receiver before retrying");
                    p.Notices[notice] = p.Notices[notice] with { Status = "Pending", Attempts = 0, Next = 0 };
                    break;
                case "slo":
                    Service(); Require(a.Value is > 0 and < 100 && a.Window >= 1 && a.Window <= p.Retention && p.Objectives.Count < 32,
                        "Target must be between 0 and 100 and window within retention");
                    p.Objectives.Add(new(id, a.Service, a.Value, a.Window)); break;
                case "removeSlo":
                    Require(!p.Rules.Any(r => r.ObjectiveId == a.Id), "Remove linked burn policies first");
                    Require(p.Objectives.RemoveAll(o => o.Id == a.Id) > 0); break;
                case "deploy":
                    Title(); Service(); p.Deploys.Insert(0, new(id, a.Service, a.Name, Now, a.Note)); break;
                case "incident":
                    Title(); Priority();
                    var inc = new Incident(id, a.Name, a.Service, a.Severity, "Open", Now, a.Owner, [new(Now, a.Note.Length == 0 ? "Incident declared" : a.Note)]);
                    p.Incidents.Insert(0, inc); Notify(p, inc, "Inbox", a.Name); break;
                case "update":
                    int i = p.Incidents.FindIndex(r => r.Id == a.Id); Require(i >= 0);
                    var old = p.Incidents[i];
                    Require(a.Status is "Open" or "Investigating" or "Monitoring" or "Resolved");
                    old.Timeline.Add(new(Now, a.Status + " · " + a.Owner + " · " + a.Note));
                    p.Incidents[i] = old with { Status = a.Status, Owner = a.Owner };
                    if (old.Status != a.Status) Notify(p, old, "Inbox", a.Status + " · " + old.Name);
                    break;
                default: throw new InvalidDataException("Unsupported action");
            }
        });
        return id;
    }
}
