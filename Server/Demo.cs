namespace Pulse;

public static class Demo
{
    public const long Minute = 60000;
    static readonly string[] Services = ["api-gateway", "checkout-service", "payment-service", "user-service", "inventory-service", "order-service", "notification-service", "auth-service", "search-service", "cart-service", "recommendations", "shipping-service"];
    static readonly int[] Traffic = [1460, 920, 705, 515, 240, 200, 165, 132, 113, 96, 64, 46];
    static readonly string[] Ops = ["POST /api/orders", "POST /checkout", "POST /charges", "GET /users/{id}", "GET /inventory", "PUT /orders/{id}", "POST /send", "GET /session", "GET /search", "GET /cart", "GET /rank", "POST /quote"];
    static readonly int[] Parents = [-1, 0, 1, 0, 1, 1, 5, 3, 0, 1, 8, 5];
    static readonly int[] Duration = [168, 141, 93, 38, 42, 61, 18, 25, 58, 21, 36, 40];

    public static void Configure(Project p)
    {
        long t = Control.Now;
        p.Boards.AddRange([new("a","Gateway traffic",Services[0],"http.requests","sum","metric","API performance"),
            new("b","Payment latency",Services[2],"http.duration.p95","mean","metric","API performance")]);
        p.Rules.AddRange([new("latency","Payment latency above 300 ms",Services[2],"http.duration.p95",300,5,"Payments","P1"),
            new("cpu","Inventory CPU above 90%",Services[4],"process.cpu",90,10,"Platform","P2")]);
        p.Objectives.AddRange([new("o1", Services[0], 99, 7), new("o2", Services[2], 99.5, 7)]);
        p.Deploys.AddRange([new("dep1",Services[2],"v2.14.0",t-19*Minute,"Update payment provider client"),
            new("dep2",Services[0],"v4.8.2",t-44*Minute,"Add response caching"),
            new("dep3",Services[4],"v1.9.5",t-74*Minute,"Stock reconciliation")]);
        p.Incidents.AddRange([new("inc1","Elevated payment latency",Services[2],"P1","Investigating",t-16*Minute,"Alex Morgan",
            [new(t-16*Minute,"P95 exceeded 300 ms"),new(t-12*Minute,"Reviewing traces from the latest release")],"latency"),
            new("inc2","Increased checkout errors",Services[1],"P2","Open",t-7*Minute,"",[new(t-7*Minute,"Checkout retries increased")]),
            new("inc3","Cache warm-up delay",Services[4],"P3","Resolved",t-75*Minute,"Alex Morgan",
                [new(t-75*Minute,"Slow stock lookup"),new(t-66*Minute,"Cache restored. Latency returned to baseline.")])]);
        Control.Notify(p, p.Incidents[0], "Payments", "Elevated payment latency");
        Control.Notify(p, p.Incidents[1], "Inbox", "Increased checkout errors");
    }

    public static async Task Backfill(IStore store, Pipeline pipeline)
    {
        var end = (Control.Now / Minute) * Minute;
        var last = (await store.SearchAsync(new("prod", end - 121 * Minute, end + 1, "metric", Services[0], "http.requests", Limit: 1))).FirstOrDefault();
        long start = last == null ? end - 119 * Minute : (last.Ts / Minute + 1) * Minute;
        if (start > end) return;
        List<Sample> batch = [];
        for (var t = start; t <= end; t += Minute)
        {
            int n = (int)(t / Minute);
            var r = new Random(n);
            double load = 0.92 + Math.Sin(n * .17) * .13 + Math.Sin(n * .43) * .052 + Math.Sin(n * .8) * .04 + r.NextDouble() * .12;
            var trace = Guid.NewGuid().ToString("N");
            string Span(int i) => trace[..12] + i.ToString("x4");
            for (int i = 0; i < Services.Length; i++)
            {
                string svc = Services[i];
                var tags = new Dictionary<string, string> { { "environment", "production" }, { "region", "us-east-1" }, { "host", $"node-{i % 4 + 1}" }, { "synthetic", "true" } };
                var count = Math.Round(Traffic[i] * 60 * load * (.9 + r.NextDouble() * .2));
                bool slow = i == 2 && (end - t < 18 * Minute || n % 53 < 7);
                double errors = i == 2 ? 2.15 : i == 1 ? 1.2 : i == 5 ? .65 : .075;
                int delay = (int)(Duration[i] * (slow ? 4.9 : 1) * (.8 + .4 * r.NextDouble()));
                void Metric(string name, double value) => batch.Add(new("prod", t, "metric", svc, name, value, TraceId: trace, SpanId: Span(i), Tags: tags));
                Metric("http.requests", count);
                Metric("http.errors", Math.Round(count * errors * (.6 + .8 * r.NextDouble()) / 100));
                Metric("http.duration.p95", delay);
                Metric("process.cpu", Math.Round((31 + i * 2) * load + r.NextDouble() * 11, 1));
                var failed = (i == 2 && n % 10 == 0) || (i == 1 && n % 27 == 0) || (i == 0 && n % 97 == 0);
                var severity = failed ? "ERROR" : slow ? "WARN" : "INFO";
                var message = failed ? "Downstream request timed out after retry" : slow ? "Payment provider response exceeded latency threshold" : "Request completed successfully";
                var offset = i * 7;
                double duration = i == 0 ? 780 : i == 1 ? 670 : Math.Min(620, delay * .87);
                batch.Add(new("prod", t + offset, "span", svc, Ops[i], duration, severity, message, trace, Span(i), i == 0 ? "" : Span(Parents[i]), tags));
                batch.Add(new("prod", t + offset + 3, "log", svc, "http.server", 0, severity, $"{Ops[i]} · {message} · {(failed ? 504 : 200)}", trace, Span(i), "", tags));
            }
            if (batch.Count >= 420 || t == end)
            {
                if (await pipeline.SubmitAsync(batch) < 0) break;
                batch = [];
            }
        }
    }
}
