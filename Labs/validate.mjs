import assert from "node:assert/strict";
import { once } from "node:events";
import { readFile, mkdtemp, mkdir, rm, cp } from "node:fs/promises";
import { createServer } from "node:net";
import { spawn } from "node:child_process";
import { fileURLToPath } from "node:url";
import { setTimeout as wait } from "node:timers/promises";
import { join } from "node:path";

const dir = fileURLToPath(new URL("./", import.meta.url));
const read = name => readFile(join(dir, name), "utf8");
const numbers = n => Array.from({ length: n }, (_, i) => i + 1);
for (const [file, count] of [["Exercises", 50], ["Interview", 100], ["Design", 15]]) {
    const body = await read(file + ".md");
    const lines = [...body.matchAll(/^(\d+)\. (.+)$/gm)];
    assert.deepEqual(lines.map(x => Number(x[1])), numbers(count));
    assert.equal(new Set(lines.map(x => x[2])).size, count);
}
const weeks = [...(await read("Curriculum.md")).matchAll(/^\| (\d+) \|/gm)];
assert.deepEqual(weeks.map(x => Number(x[1])), numbers(12));

const cases = JSON.parse(await read("cases.json"));
assert.deepEqual(cases.map(c => c.id), numbers(30));
const traceIds = new Set();
let observations = 0;
for (const key of ["title", "brief", "solution"]) assert.equal(new Set(cases.map(c => c[key])).size, 30);
for (const c of cases) {
    assert.ok(c.keywords.length > 0 && c.solution.length >= 100 && c.keywords.every(k => k.length >= 2));
    const traces = Map.groupBy(c.events, e => e.traceId);
    assert.equal(traces.size, 5);
    for (const [id, rows] of traces) {
        assert.match(id, /^[a-f0-9]{32}$/);
        assert.ok(!traceIds.has(id));
        traceIds.add(id);
        assert.deepEqual(new Set(rows.map(e => e.kind)), new Set(["span", "log", "metric"]));
        const spans = rows.filter(r => r.kind === "span");
        const parents = new Map(spans.map(r => [r.spanId, r.parentId]));
        assert.equal(spans.length, parents.size);
        assert.equal(spans.filter(s => s.parentId === "").length, 1);
        assert.ok(spans.some(s => s.service === c.service));
        for (const row of rows) {
            observations++;
            assert.equal(row.tags["lab.case"], String(c.id));
            assert.ok(row.ts < 0 && row.ts >= -900_000 && Number.isInteger(row.ts));
            assert.ok(Number.isFinite(row.value));
            assert.match(row.spanId, /^[a-f0-9]{16}$/);
            assert.ok(["INFO", "WARN", "ERROR"].includes(row.severity));
            if (row.kind === "log") assert.match(row.message, /\b\w+=\S+/, "Every log needs a citable field");
            else assert.ok(row.name.trim().length > 0, "Every metric and span needs a citable name");
            const path = new Set();
            for (let p = row.spanId; p; p = parents.get(p)) {
                assert.ok(parents.has(p) && !path.has(p));
                path.add(p);
            }
        }
    }
}
console.log("PASS 12 weeks, 50 exercises, 100 interview questions, 15 design problems, 30 cases,", traceIds.size, "traces,", observations, "observations");

if (process.argv.includes("--integration")) {
    // Only use a fresh loopback server with a private data directory. Never submit to a user's project.
    const config = process.argv.includes("--debug-server") ? "Debug" : "Release";
    const demoDll = join(dir, "Demo/bin/Release/net10.0/Demo.dll");
    const tmpRoot = join(dir, ".pulse");
    await mkdir(tmpRoot, { recursive: true });
    const data = await mkdtemp(join(tmpRoot, "integration-"));
    const serverDir = join(data, "Server");
    await cp(join(dir, "../Server/bin", config, "net10.0"), serverDir, { recursive: true });
    await cp(join(dir, "cases.json"), join(serverDir, "cases.json"));
    const listener = createServer();
    listener.listen(0, "127.0.0.1");
    await once(listener, "listening");
    const url = "http://127.0.0.1:" + listener.address().port;
    listener.close();
    await once(listener, "close");
    const env = { ...process.env, PULSE_URL: url, PULSE_DATA: data, PULSE_SEED: "0", PULSE_PROJECT: "prod", PULSE_TOKEN: "", PULSE_CLUSTER: "0" };
    const server = spawn("dotnet", [join(serverDir, "Server.dll"), "--urls", url], { env, cwd: dir, stdio: "inherit", windowsHide: true });
    const call = async path => {
        const response = await fetch(url + path);
        assert.equal(response.status, 200);
        return response.json();
    };
    try {
        for (let i = 0; i < 300; i++) {
            if (server.exitCode !== null) throw new Error("Isolated server failed to start");
            if (await fetch(url + "/health").then(r => r.ok, () => false)) break;
            await wait(200);
        }
        const summaries = await call("/api/labs");
        assert.equal(summaries.length, 30);
        assert.ok(summaries.every(s => !s.solution && !s.keywords && !s.events));
        for (const c of cases) {
            const item = await call("/api/labs/" + c.id + "?project=prod");
            assert.ok(!item.solution && !item.keywords && !item.report);
            assert.equal(item.events.length, c.events.length);
            assert.equal(new Set(item.events.map(e => e.key)).size, c.events.length);
        }
        const submit = payload => fetch(url + "/api/diagnose", {
            method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(payload)
        });
        const first = "/api/labs/1?project=prod";
        const { events } = await call(first);
        const exhibit = ["log", "metric", "span"].map(kind => events.filter(e => e.sample.kind === kind)
            .find(e => e.sample.traceId === events.filter(e => e.sample.kind === "log")[2].sample.traceId));
        const evidence = exhibit.map(e => e.key);
        const observations = exhibit.map(({sample: s}) => s.name + " showed " + (s.message || s.value) + " in the affected request");
        const hypothesis = "The number of SQL calls scales with cart size. " + cases[0].keywords[0] + " describes this query shape.";
        const report = { id: 1, project: "prod", hypothesis, evidence, observations };
        assert.equal((await submit({ ...report, evidence: evidence.slice(1) })).status, 400);
        assert.equal((await submit({ ...report, evidence: evidence.map(() => evidence[0]) })).status, 400);
        assert.equal((await submit({ ...report, hypothesis: "I have no concrete explanation for these observations." })).status, 400);
        // A correct hypothesis and valid record keys cannot substitute for a concrete observation.
        const [log, metric, span] = exhibit.map(e => e.sample);
        const rows = log.message.match(/\brows=(\d+)\b/)[1];
        for (const [i, text] of [
            [0, "This request seems unexpectedly busy."],
            [1, "The selected point is above baseline."],
            [2, "The request took longer than expected."],
            [0, "The message showed rows=" + rows + "0 in the request."],
            [1, "The measured count was " + metric.value + ".5 for this request."],
            [2, "I saw the same delay in span f" + span.spanId + "."],
        ]) {
            const response = await submit({ ...report, observations: observations.with(i, text) });
            assert.equal(response.status, 400);
            const error = await response.json();
            assert.deepEqual(Object.keys(error), ["error"]);
            assert.ok(error.error.includes(["log finding", "metric finding", "trace finding"][i]));
        }
        assert.ok(!(await call(first)).solution);
        const varied = [
            "I counted " + rows + " ROWS in this request.",
            "The recorded count reached " + metric.value.toFixed(1) + " on this request.",
            "The selected span took " + span.value.toLocaleString("en-US", { maximumFractionDigits: 3 }) + "ms.",
        ];
        assert.equal((await submit({ ...report, observations: varied })).status, 200);
        const completed = await call(first);
        assert.equal(completed.solution, cases[0].solution);
        assert.deepEqual(completed.report.observations, varied);
        assert.ok(!completed.keywords);
        // Verify field=value, name punctuation, case folding and full span IDs on an idempotent resubmit.
        assert.equal((await submit({ ...report, observations: [
            "The event showed rows=" + rows + " for this request.",
            "The signal " + metric.name.toUpperCase().replaceAll(".", " ") + " increased.",
            "I measured the work on span " + span.spanId.toUpperCase() + ".",
        ] })).status, 200);
        assert.deepEqual((await call(first)).report.observations, varied);
        assert.ok(!(await call("/api/labs/2?project=prod")).solution);
        const demo = spawn("dotnet", [demoDll, "--case", "1"], { env, cwd: dir, stdio: "inherit", windowsHide: true });
        assert.equal((await once(demo, "exit"))[0], 0);
        let samples = [];
        for (let i = 0; i < 100; i++) {
            samples = await call("/api/search?project=prod&limit=200");
            if (samples.length >= cases[0].events.length) break;
            await wait(200);
        }
        assert.equal(samples.length, cases[0].events.length);
        assert.equal(new Set(samples.map(s => s.traceId)).size, 5);
        assert.ok(samples.every(s => s.traceId && s.spanId));
        assert.deepEqual(new Set(samples.map(s => s.kind)), new Set(["log", "metric", "span"]));
        console.log("PASS private grading, 30 unopened cases, cross-signal OTLP HTTP export and search");
    } finally {
        if (server.exitCode === null && !server.signalCode) {
            const stopped = once(server, "exit");
            server.kill();
            await stopped;
        }
        if (data.startsWith(join(tmpRoot, "integration-"))) await rm(data, { recursive: true, force: true, maxRetries: 3 });
    }
}
