# Twelve weeks with Pulse

This is a hands-on track for an engineer familiar with HTTP and basic SQL. Budget eight to twelve hours each week. Use only synthetic data. Keep a journal with the commit or file version, test command, environment, claim, evidence and what would change your mind.

Start in the app's investigation view. It contains the 30 case briefs and measured replays. Keep the demo source and raw case archive closed until you have written the diagnosis. Use the [mentor guide](README.md) for the evidence rubric. A submitted solution is a debrief, never the first step of an investigation.

The assignments below cover [50 coding exercises](Exercises.md), [100 interview prompts](Interview.md) and [15 design reviews](Design.md). Each numbered range is inclusive. Use a disposable project to keep your case reports separate from another learner's reports.

| Week | Focus | Cases | Code | Interview | Design | Milestone |
| ---: | --- | --- | --- | --- | --- | --- |
| 1 | Signal model and trust boundaries | 1–2 | 1–4 | 1–8 | 1 | Context propagation test |
| 2 | Collection, redaction and replay | 3–5 | 5–8 | 9–17 | 2 | Private, replayable intake |
| 3 | Analytical SQL and log search | 6–8 | 9–12 | 18–25 | 3 | Reproducible search notebook |
| 4 | Metric semantics and visualization | 9–10 | 13–16 | 26–33 | 4 | Correct dashboard under missing data |
| 5 | Columnar storage and lifecycle | 11–13 | 17–21 | 34–42 | 5–6 | Storage decision record |
| 6 | Trace trees, critical path and sampling | 14–16 | 22–26 | 43–50 | 7 | Dependency graph and sampling report |
| 7 | Causality, releases and incident reports | 17–19 | 27–30 | 51–58 | 8 | Controlled remediation test |
| 8 | SLIs, budgets and meaningful alerts | 20–21 | 31–34 | 59–67 | 9 | Alert replay and budget worksheet |
| 9 | Routing, state and coordination | 22–24 | 35–38 | 68–76 | 10–11 | Incident simulation and handoff |
| 10 | Batching, pressure and capacity | 25–27 | 39–42 | 77–84 | 12 | Capacity plan with overload limits |
| 11 | Profiling and recovery | 28–30 | 43–46 | 85–92 | 13–14 | Profile and verified replay |
| 12 | Capstone and independent review | Revisit two weak reports | 47–50 | 93–100 | 15 | Case study and live demonstration |

## Weekly practice

**Week 1.** Draw a request as an HTTP edge, worker and dependency. Annotate clocks, context propagation and each place project identity is checked. Compare two matching signals and one unrelated signal. Pass when two concurrent requests retain correct parents and the malformed-header test cannot connect unrelated traces.

**Week 2.** List the bytes crossing the exporter, processor, broker and store boundaries. Force one retry and one oversize input. Track the count at every step. Pass when an injected artificial credential is absent at controlled boundaries and replay produces the intended unique count.

**Week 3.** Work from a question such as which routes produced the largest number of failed requests in a bounded window. Write the raw query, a grouped query and an execution-plan explanation. Pass when paging reconciles with the full count and the query stays tenant-scoped.

**Week 4.** Plot a gauge, counter delta and latency distribution. Add one reset, one quiet interval and one missing interval. Compare the dashboard against a hand-computed fixture. Pass when an operator can distinguish unusual latency, missing telemetry and legitimate zero.

**Week 5.** Compare a row store, time-series engine and column store against the same write, scan, update and retention requirements. Measure available engines and label missing results explicitly. Pass when the decision record links an observed result to the chosen sort key and describes a migration trigger.

**Week 6.** Reconstruct unordered spans, including one orphan, then measure parent time excluding overlapping children. Estimate sampled coverage. Pass when the summed child duration can exceed elapsed time without the UI displaying negative exclusive time.

**Week 7.** Before changing anything, predict which signal would improve if your proposed cause is correct. Separate a release correlation from an independent alternative cause. Pass when a controlled comparison and a rejected alternative are recorded in an incident report.

**Week 8.** Choose one user journey and define eligible, good and missing events. Replay a burst, a prolonged low-grade outage and telemetry loss. Pass when thresholds have a documented reason, each page names an action and a quiet service does not look healthy merely because it has no samples.

**Week 9.** Practice incident command with a peer or a timer. Send notifications to an isolated capture sink. Simulate a failed delivery, a duplicate evaluation and overlapping acknowledgements. Pass when the history supports a reliable reconstruction and the handoff names impact, uncertainty, mitigation and next update.

**Week 10.** Estimate steady and burst input bytes, queue headroom and drain time before load testing. Vary one parameter at a time. Pass when measurements include dropped work and a documented stop condition before the host runs out of resources.

**Week 11.** Profile a small workload twice, interpret the live heap separately from allocation rate and measure recovery after restoring a sink. Pass when the report distinguishes service availability from backlog recovery and accounts for every accepted unique test event.

**Week 12.** Repair two incidents and repeat the original workload with controls. Ask a reviewer to reproduce one claim from the evidence alone. Pass when the reviewer can reproduce it, identify an unresolved limitation and explain when to roll back.

## Review rhythm

- Begin with a five-minute prediction. State the expected signal and how the prediction could fail.
- Run the assigned cases before reading the implementation. Spend twenty minutes per case before seeking a hint.
- Pair one exercise with an investigation. Save the first failing test and the passing result.
- Close with two timed interview answers and one design critique. Use the remaining questions as retrieval practice the next day.
- At weeks 4, 8 and 12, present a ten-minute review. Require reproducibility, bounded resource use, honest treatment of missing evidence and one concrete correction.

A weak result is a prompt for another experiment. If a diagnosis matched a keyword but failed to explain the evidence, redo the report with a different observation and a testable falsifier.
