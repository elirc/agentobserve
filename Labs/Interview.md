# One hundred interview questions

Answer aloud in two minutes, then spend three minutes defending your assumptions against a counterexample. Score each answer 0 for a guess, 1 for a correct definition, 2 for applying it to Pulse and 3 for a measurable trade-off plus a failure mode. Revisit scores below 2 the following week.

## Context and distributed tracing

1. How do trace ID, span ID and parent span ID differ across two HTTP calls and a retry?
2. What should a gateway do with a missing or malformed traceparent header?
3. Why can trace baggage become a privacy problem even if span attributes are redacted?
4. How would you trace one consumer batch created from fifteen unrelated producers?
5. Which symptoms suggest clock skew when a downstream span starts before its parent?
6. How would you compute exclusive duration with two overlapping child intervals?
7. What does a missing parent imply about the completeness of a service graph?
8. When does tail sampling bias an error-rate estimate and how would you compensate?
9. What should remain searchable when a trace was sampled out but its error log survived?
10. Why can summing child durations misidentify the most valuable latency optimization?

## Collection and event semantics

11. Where should the collector establish tenant identity when the client supplies a project header?
12. How should an exporter distinguish permanent malformed input from a transient overload?
13. How would you reconcile an OTLP partial-success response with client retry behavior?
14. Which fields define an idempotent log write when the producer supplies no event ID?
15. How could two legitimate, identical-looking log entries be incorrectly deduplicated?
16. Why put a limit on decoded bytes in addition to the HTTP request limit?
17. How do you validate that a fake credential never reaches a queue, debug message or dead-letter sink?
18. What changes when a metric switches from cumulative to delta temporality?
19. How would you distinguish a gauge at zero from a missing measurement?
20. What precision can be lost when nanosecond timestamps cross JavaScript and how would you preserve it?

## Analytical SQL

21. How would you write a per-service error fraction without dividing by zero?
22. Why can an average of one-minute p95 values differ from an hourly p95?
23. What does a half-open time interval prevent when a query runs in adjacent windows?
24. How would you join deployments to requests without multiplying rows for overlapping versions?
25. What does a full scan in an execution plan tell you and what additional evidence would you gather?
26. How would you find the most expensive trace per route without sorting every row in the UI?
27. What is the difference between filtering rows before grouping and filtering groups after aggregation?
28. How can a join against mutable service metadata distort a historical incident report?
29. How would you estimate distinct series cheaply and validate the approximation?
30. What tests would you use to compare two SQL engines with different quantile algorithms?

## Storage layout and lifecycle

31. Why might PostgreSQL suit incident transitions while ClickHouse suits large time-range scans?
32. Which metric workloads benefit from a dedicated time-series engine and which require raw event access?
33. How do a partition key and a sorting key affect different parts of a query?
34. Why might one partition per service per hour produce a severe small-part problem?
35. How can column ordering and value locality affect compression?
36. What workloads make a secondary index cost more than it saves?
37. When can asynchronous merges expose duplicates to readers?
38. How would you verify retention after a TTL rule changes while old partitions still exist?
39. What happens to a late-arriving event whose event time precedes its retention boundary?
40. How would you migrate a heavily queried table to a new ordering key with a rollback path?

## Backpressure and distributed delivery

41. How would you choose the maximum size and age of an ingestion batch?
42. How can an event-count limit still permit an out-of-memory failure?
43. What happens to durability when Kafka offsets are committed before the database write?
44. When would a per-trace partition key be preferable to a per-project key?
45. Which observations distinguish a hot Kafka partition from a slow database?
46. How can synchronized exporter retries amplify a brief failure?
47. Why can adding consumers fail to increase throughput?
48. What must a worker do with a single invalid record that prevents batch progress?
49. How would you measure fairness between one large tenant and 100 small tenants?
50. What state must be durable for safe recovery after an acknowledgement is lost?

## Performance and capacity

51. At 20,000 events per second and 240 compressed bytes per event, how much single-copy storage does a day require?
52. How would you account for merges, replicas and free-space reserve in that estimate?
53. What evidence would distinguish live-object retention from high allocation churn?
54. How would you size an in-flight buffer for five seconds at a known peak byte rate?
55. If a queue has 90,000 events and intake is 5,000 per second while service is 8,000, when will it drain?
56. How do you report recovery time when reads recover before the write backlog drains?
57. Which measurements expose coordinated omission in a closed-loop benchmark?
58. Why separate warm-cache and cold-cache query latency?
59. How can a change in label cardinality consume resources faster than an equal change in point rate?
60. How would you distinguish CPU starvation, lock wait and downstream I/O using a profiler and traces?

## Reliability objectives and alerts

61. What distinguishes a user-visible SLI from a useful diagnostic metric?
62. How should cancelled requests and intentional client errors affect availability eligibility?
63. How many errors can a service allow at 99.95% over two million eligible operations?
64. How can a low-traffic service burn its budget with a single error?
65. What does a burn rate of 12 mean if the workload stays constant for two hours?
66. Why combine long and short windows in an alert rule?
67. How should the evaluator behave when its own telemetry source stops returning results?
68. When is it appropriate to send a ticket instead of paging the on-call engineer?
69. How can grouped notifications hide an independent outage in another region?
70. What should prevent a restarted evaluator from sending duplicate pages for a firing incident?

## Investigation and recovery

71. Which three queries would you run first when a deployment coincides with rising latency?
72. How can a changing traffic mix create a misleading aggregate failure rate?
73. What measurements distinguish an N+1 workload from one slow database operation?
74. How can a thread dump confirm a cyclic lock dependency?
75. What observations separate rising producer load from reduced consumer capacity?
76. Which facts would you require before routing traffic away from a region?
77. How do retries change the apparent number of failed user operations?
78. When might a rollback worsen an incident involving a database migration?
79. What belongs in an incident update when the root cause is uncertain?
80. How do you verify that a remediation prevented recurrence without recreating customer impact?

## API, UI and operational security

81. How would you constrain a dashboard query editor so users cannot execute arbitrary SQL?
82. How should stale API responses be handled when the user rapidly switches projects?
83. Which data should be cached in Redis and how should authorization affect cache keys?
84. Why can a trace ID alone be an unsafe lookup key?
85. How would you rotate collector credentials without dropping in-flight exports?
86. What makes a log rendering component vulnerable to displaying untrusted markup as active content?
87. How should a dashboard communicate a truncated result and partial availability?
88. How would you make a trace waterfall accessible to keyboard and screen-reader users?
89. What should an audit record capture when a user changes a retention policy?
90. How would you test that an incident solution is absent from public responses until evidence passes?

## Design judgment

91. What would you remove from Pulse for a single-developer laptop deployment and which guarantees would change?
92. How would you introduce a second region while keeping tenant data in its approved location?
93. When would pre-aggregation be a better investment than adding query replicas?
94. What would make you choose a durable disk spool instead of immediate shedding?
95. Which two signals best reveal that Pulse itself is dropping diagnostic data?
96. How would you test a restore without silently overwriting live tenant data?
97. What are the risks of charging by accepted events when sampling happens server-side?
98. Which part of a public benchmark must be published for another team to reproduce it?
99. How would you decide that a performance regression is real when two runs have different hardware?
100. If you had one week to improve reliability after three unrelated incidents, what evidence would guide the priority?
