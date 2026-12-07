# How it works

**English** · [Deutsch](how-it-works.de.md)

This guide follows one work order from the analyst to the verdict, and shows how each step is built with Microsoft
Agent Framework. It assumes you know C# and .NET well and Agent Framework not at all.

1. [The product, and the machine that runs it](#1-the-product-and-the-machine-that-runs-it)
2. [Who works where](#2-who-works-where)
3. [The line is a workflow](#3-the-line-is-a-workflow)
4. [The stations](#4-the-stations)
5. [The verifier, over A2A](#5-the-verifier-over-a2a)
6. [Three test sets](#6-three-test-sets)
7. [A gauge that checks itself](#7-a-gauge-that-checks-itself)
8. [The verdict](#8-the-verdict)
9. [Watching it: traces, metrics, logs and transcripts](#9-watching-it-traces-metrics-logs-and-transcripts)
10. [The control room](#10-the-control-room)
11. [What this proof of concept leaves out](#11-what-this-proof-of-concept-leaves-out)

## 1. The product, and the machine that runs it

Every bank exports statements differently: commas or semicolons or tabs, `25/06/2027` or `25.06.2027`, one signed
amount or separate money-in and money-out columns. The factory's job is to onboard a bank: to produce an **import
profile** that reads its export correctly.

```json
{
  "delimiter": "tab",
  "headerLine": 1,
  "columns": { "date": "Date", "description": "Details", "amount": null, "debit": "Paid out", "credit": "Paid in" },
  "dateFormats": [ "dd/MM/yyyy" ],
  "decimalSeparator": ".",
  "thousandsSeparator": ",",
  "skipRowsStartingWith": [ "BALANCE BROUGHT FORWARD" ],
  "onBadRow": "reject"
}
```

A profile is data, not code. A fixed, hand-written **profile engine**
([`ProfileEngine.cs`](../src/Factory.Profiles/ProfileEngine.cs)) applies it to a file and produces transactions. That
choice matters more than it looks:

- Nothing the factory makes ever runs as code, so a bad profile can read a file wrongly but cannot do anything else.
- The product is small enough to verify exhaustively, which is what lets people stop reading it.
- The engine is deliberately literal. Date formats are tried in the order given, and a row it cannot read is handled
  exactly as `onBadRow` says. A wrong profile is wrong the same way every time, which is what lets a test catch it.

Both teams run profiles on the same [`Bench`](../src/Factory.Profiles/Bench.cs), so "passed" means the same thing on
the line and in the verifier.

## 2. Who works where

```mermaid
flowchart TB
    subgraph people["People: only at the edges"]
        analyst["Analyst<br/>writes work orders"]
        engineer["Factory engineer<br/>tunes prompts and rules"]
        vteam["Verifier team<br/>owns the tests"]
    end
    subgraph factory["The line: no person inside"]
        line["planner, developer,<br/>dev tests, gatekeeper"]
    end
    subgraph gauge["The gauge: another team's service"]
        verifier["verifier<br/>holdout, field, calibration"]
    end
    analyst -- "factory/work-orders/" --> line
    engineer -- "factory/prompts/" --> line
    vteam -- "instruments/" --> verifier
    line -- "A2A: a profile" --> verifier
    verifier -- "counts and tags" --> line
```

The repository's folders follow the same boundaries. The control room mounts `factory/`; only the verifier mounts
`instruments/`. In Docker the verifier also sits on an internal network with no route out.

When a run goes wrong, it is fixed where the fault is:

| The fault | Fixed in | By |
|---|---|---|
| The work order was unclear | `factory/work-orders/` | the analyst |
| A station behaves badly for every bank | `factory/prompts/`, or the line's rules | the factory engineer |
| The tests let a mistake through | `instruments/` | the verifier team |
| The profile is wrong | nowhere: run the line again | nobody |

Every change to the prompts changes the **station version**, a fingerprint each run records. "How many factory
changes did it take?" becomes a query.

## 3. The line is a workflow

An Agent Framework **workflow** is a graph of **executors** joined by **edges**. Executors exchange typed messages;
an edge created with `AddEdge<T>` forwards only messages of type `T`. Here every hand-off has its own message type
([`Messages.cs`](../src/Factory.Line/Workflow/Messages.cs)), so the type *is* the route and no edge needs a condition.

```mermaid
flowchart LR
    WO(["WorkOrder"]) --> planner
    planner -- ImportPlan --> developer
    developer -- Candidate --> devtests["dev-tests"]
    devtests -- DevTestsFailed --> developer
    devtests -- DevTestsPassed --> gatekeeper
    gatekeeper -- GateRejected --> developer
    gatekeeper -- GatePassed --> verifier
    verifier -- HoldoutFeedback --> developer
    verifier -- Accepted --> release
    release --> out(["RunOutcome"])
```

Every station can also send `LineStopped` (rounds or token budget used up, submissions spent) to a seventh executor,
`stop`, which ends the run without a release.

[`FactoryWorkflow.cs`](../src/Factory.Line/Workflow/FactoryWorkflow.cs) builds exactly this graph:

```csharp
return new WorkflowBuilder(plan)
    .Route<ImportPlan>(plan, build, "plan")
    .Route<Candidate>(build, test, "candidate")
    .Route<DevTestsFailed>(test, build, "samples fail")
    .Route<DevTestsPassed>(test, gate, "samples pass")
    .Route<GateRejected>(gate, build, "refused")
    .Route<GatePassed>(gate, verify, "submit")
    .Route<HoldoutFeedback>(verify, build, "counts + tags")
    .Route<Accepted>(verify, release, "accepted")
    // ...LineStopped from every station to stop
    .WithOutputFrom(release, stop)
    .WithOpenTelemetry()
    .Build();
```

`Route<T>` is a C# 14 extension member on `WorkflowBuilder`, a labelled `AddEdge<T>` in one call.

Why build the graph by hand instead of using Agent Framework's ready-made patterns (sequential, hand-off, group
chat)? Those let agents decide what happens next. In a factory the order of stations is policy: most stations are not
agents at all, and every loop needs a bound that lives in code.

The workflow runs in **super-steps**: the messages sent in one step are delivered at the start of the next. Loops are
allowed; each one ends because a station stops sending into it. The runner
([`LineRunner.cs`](../src/Factory.Line/LineRunner.cs)) starts the graph with `InProcessExecution.RunStreamingAsync` and
reads its event stream. Nowhere in the graph does a station wait for a person.

## 4. The stations

| Station | Kind | What it does |
|---|---|---|
| planner | agent, structured output | reads the work order and sample previews; answers with an `ImportPlan` and lists **open questions** for the analyst |
| developer | agent with tools | `list_samples`, `read_sample`, `write_profile`, `run_dev_tests`; writes the profile and every rework |
| dev-tests | code | runs the candidate on the samples itself, and owns the bound on rework rounds |
| gatekeeper | code | the factory's rules: no silently skipped rows, no skip rule that hides a real transaction |
| verifier | another team's agent, over A2A | the hidden holdout set; answers with counts and tags |
| release | code | publishes the accepted profile for the field run |
| stop | code | turns any station's `LineStopped` into the run's outcome |

**An agent inside an executor.** The planner and the developer are `ChatClientAgent`s, which Agent Framework creates
from any `IChatClient` with `chatClient.AsAIAgent(options)`. Each is wrapped in an `Executor<T>`, so that it has a
typed input and typed outputs the graph can route
([`PlannerStation.cs`](../src/Factory.Line/Workflow/Executors/PlannerStation.cs)).

**Structured output.** `planner.RunAsync<ImportPlan>(...)` asks the model for JSON matching a schema generated from
the record, whose `[Description]` attributes become the schema's descriptions, and deserialises the answer.

**Tools are plain methods.** `AIFunctionFactory.Create(WriteProfile, "write_profile")` turns a method into a tool the
model can call; Agent Framework's function-invocation loop runs it. The candidate that moves down the line is what
`write_profile` actually saved, never what the model *says* it wrote
([`Workbench.cs`](../src/Factory.Line/Agents/Workbench.cs)).

**One executor, four inputs.** The developer is the target of every loop. It is an `Executor` with
`ConfigureRoutes`: one handler each for `ImportPlan`, `DevTestsFailed`, `GateRejected` and `HoldoutFeedback`, all
ending in the same build method. It keeps one `AgentSession` per run, so on rework it remembers what it wrote
([`DeveloperStation.cs`](../src/Factory.Line/Workflow/Executors/DeveloperStation.cs)).

**Stations say what they did.** `context.ReportAsync(station, message)` is a C# 14 extension member on
`IWorkflowContext` that raises a custom `StationEvent`. The control room's feed, the structured logs and the run's
records in `factory.db` all come from those events; no station knows about any of them.

**The model answers; code decides the route.** The scripted developer always claims success. The dev-test station
runs the samples itself and sends the candidate back when they fail.

## 5. The verifier, over A2A

The verifier is an `AIAgent` with no model inside
([`VerifierAgent.cs`](../src/Factory.Verifier/VerifierAgent.cs)): a subclass that implements `RunCoreAsync` by
deserialising a submission, judging it, and answering with a verdict. To the line it is just another agent, which is
the point: a team that depends on another team's gauge should not care whether a model, rules or a test bench is
behind the card.

```mermaid
sequenceDiagram
    participant S as verifier station
    participant C as VerifierClient
    participant V as verifier service
    participant H as HoldoutVerifier
    C->>V: GET /.well-known/agent-card.json
    V-->>C: agent card + contract extension
    C->>V: GET /.well-known/agent-contract.json
    V-->>C: schemas + hash
    Note over C: check the hash (and the pin, if set)
    S->>C: SubmitAsync(run, bank, profile)
    C->>V: A2A message:send (bearer token)
    V->>H: VerifyAsync(submission)
    Note over H: calibrated? budget left?<br/>run the hidden holdout
    H-->>V: Verdict
    V-->>C: A2A reply
    C-->>S: rejected: 1 of 5 failed, tags [thousands]
```

**Hosting.** The verifier registers its agent with `builder.AddAIAgent(name, factory)`, wraps it in an A2A server with
`.AddA2AServer()`, and maps the HTTP+JSON binding with `app.MapA2AHttpJson(...)`. Agent Framework does not secure the
endpoints it maps, so the host adds `.RequireAuthorization()` and a bearer-token handler, and
`UseClaimsBasedAgentIsolation()` scopes A2A tasks by caller
([`Program.cs`](../src/Factory.Verifier/Program.cs)).

**Calling it.** The line resolves the card with `A2ACardResolver` and turns it into an `AIAgent` with
`card.AsAIAgent(http)`. All A2A use on the line's side is in
[`VerifierClient.cs`](../src/Factory.Line/Verifier/VerifierClient.cs), so churn in the preview packages stays there.

**A contract and a pin.** An A2A card says who an agent is and how to reach it, but not what a message must contain.
The verifier's card carries an extension pointing at a contract document: JSON Schemas for the submission, the verdict
and the profile, generated with `AIJsonUtilities.CreateJsonSchema`, and a hash over them. Set
`Factory:Verifier:PinnedContractHash` and the line refuses a verifier whose contract has changed: a changed gauge needs
a person's approval before it measures anything.

**What leaks, and what does not.** The verdict carries counts, the tags of failed cases, and problems with the profile
itself. It never carries case names, file contents or expected values. Each run gets five submissions per bank,
counted by the verifier, so the line cannot probe the holdout set until it has memorised it.

The status is one of a fixed set (`VerdictStatus`). Only two of them, *rejected* and *invalid-profile*, are about the
candidate itself, so only those send it back to the developer (`VerdictView.CandidateRejected`). Any other refusal,
such as a spent budget or an uncalibrated verifier, stops the run: no rework would fix it.

## 6. Three test sets

```mermaid
flowchart LR
    dev["Dev set<br/><small>the analyst's samples</small>"] -- "everything visible" --> line["the line"]
    holdout["Holdout set<br/><small>verifier only</small>"] -- "counts and tags,<br/>5 submissions per run" --> line
    field["Field set<br/><small>next month's files</small>"] -- "once, after release" --> escapes["escapes"]
```

| Set | Who sees it | What it is for |
|---|---|---|
| dev (`factory/work-orders/<bank>/samples/`) | the line, in full | building and quick checks |
| holdout (`instruments/<bank>/holdout/`) | the verifier only | accepting or rejecting a candidate |
| field (`instruments/<bank>/field/`) | the verifier, once per release | finding what both missed |

A field-set failure is an **escape**, graded by what it does to a customer:

| Severity | Meaning | Example in this repository |
|---|---|---|
| Severe | money is silently wrong: a date, an amount, a missing or extra transaction, a file that should have been refused | dogwood's `early-june`: 1 June booked as 6 January |
| Moderate | the money is right, a description is not | |
| Minor | the file is refused loudly; nothing wrong is imported | birch's `year-end-footer`: a new closing-balance line |

The gatekeeper's rule against silently skipping rows exists to turn would-be severe escapes into minor ones.

## 7. A gauge that checks itself

A test set that passes everything is worthless, and a test set that fails a correct profile is worse. So before it
judges anything, the verifier **calibrates** ([`Calibration.cs`](../src/Factory.Verifier/Calibration.cs)):

```mermaid
flowchart TB
    ref["each bank's reference profile<br/><small>hand-written by the verifier team</small>"] --> passes{"passes its<br/>holdout?"}
    passes -- no --> broken["the holdout is wrong:<br/>refuse everything"]
    passes -- yes --> mutants["generate mutants:<br/>one plausible mistake each"]
    mutants --> caught{"does the holdout<br/>fail each one?"}
    caught -- "every one" --> clean["calibrated, no blind spots"]
    caught -- "some survive" --> spots["blind spots, listed by name"]
    clean & spots --> score{"score ≥ 90%?"}
    score -- yes --> judge["judge submissions"]
    score -- no --> refuse["refuse every submission:<br/>not-calibrated"]
```

The mutants are the mistakes a developer, model or person, actually makes: day and month swapped; a "lenient" date
order that tries the swapped format first; the decimal separator flipped; the thousands separator dropped; money in
and out swapped; bad rows skipped instead of refused; skip rules dropped.

With the repository's instruments the verifier catches 16 of 17 (94%), above the 90% threshold. The one survivor is
*dogwood-credit: lenient date order*: every dogwood holdout file is from the second half of a month, where `dd/MM` and
`MM/dd` cannot be confused. The gauge reports its own blind spot, and that blind spot is what the demo's severe
escape comes through.

![The verifier page: the calibration score, the blind spot, and the escape that later came through it](images/verifier.png)

Calibration runs again whenever the instruments change, so a case the verifier team adds counts from the next
submission, with no restart. To notice a change it fingerprints every instrument file's path, size and write time,
which is cheap enough to check on every submission; a full calibration only runs when that fingerprint moves.

## 8. The verdict

The factory exists to answer one question: is it safe to build these profiles with nobody reading them?
[`FactoryVerdict.cs`](../src/Factory.Line/Records/FactoryVerdict.cs) answers it from the line's records and the
verifier's scoreboard.

```mermaid
flowchart TB
    start(["the evidence"]) --> severe{"any severe escape<br/>in a current field run?"}
    severe -- yes --> rejects(["REJECTS"])
    severe -- no --> gap{"mean dev-holdout gap<br/>over 20 points?"}
    gap -- yes --> rejects
    gap -- no --> fielded{"every release through<br/>the field run?"}
    fielded -- no --> incomplete(["INCOMPLETE"])
    fielded -- yes --> enough{"two or more banks accepted,<br/>verifier calibrated?"}
    enough -- yes --> supports(["SUPPORTS"])
    enough -- no --> inconclusive(["INCONCLUSIVE"])
```

- **Severe escapes decide.** One silent wrong amount or date rejects the idea, however many banks went through.
- **The dev-holdout gap** is the share of holdout cases the first submission failed, after every sample had passed. A
  large gap means the line learns its samples, not the bank.
- **Only current field runs count.** After a fix, a bank is incomplete again until its new release has been through
  the field.

## 9. Watching it: traces, metrics, logs and transcripts

```mermaid
flowchart LR
    subgraph cr["control room process"]
        wf["workflow spans<br/><small>WithOpenTelemetry()</small>"]
        ag["agent spans<br/><small>AIAgentBuilder.UseOpenTelemetry</small>"]
        ch["model and tool spans<br/><small>ChatClientBuilder.UseOpenTelemetry</small>"]
        own["line run root span,<br/>factory metrics"]
        http["HttpClient spans<br/><small>traceparent</small>"]
    end
    subgraph vs["verifier process"]
        asp["ASP.NET Core spans"]
        a2a["A2A server spans"]
        ver["verify and case spans,<br/>verifier metrics"]
    end
    cr -- OTLP --> dash[("Aspire dashboard")]
    vs -- OTLP --> dash
    http -- A2A call --> asp
```

Every layer emits through .NET's `ActivitySource` and `Meter`; each host only chooses which names to collect and
exports them over OTLP when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.

- **One trace per work order.** The runner opens a root span; the workflow, the agents and every model and tool call
  nest under it. The A2A call carries a `traceparent` header, so the verifier's spans join the same trace.
- **GenAI semantic conventions.** Model-call spans carry the model, token counts and, with content capture on, the
  messages (`Factory:Telemetry:CaptureContent`; turn it off for real customer data).
- **No leaks through telemetry.** Holdout case spans are named `case holdout` and tagged with the case's tags, never
  its name. The dashboard is shared with the factory engineer.
- **Metrics.** `factory.runs`, `factory.rework` (by the station that sent a candidate back), `factory.run.duration`,
  `gen_ai.client.token.usage`, `verifier.submissions`, `verifier.field.escapes`.
- **Logs.** Every station event is a structured log, linked to its run's trace.
![The line's half of a trace: the workflow, each agent run, each model call and each tool call](images/trace-line.png)

- **Transcripts.** `factory.db` keeps every message, tool call and tool result each agent saw, through a
  `DelegatingChatClient` that sits innermost in the chat client pipeline. Traces live in the dashboard's memory; these
  survive it.

## 10. The control room

[`Factory.ControlRoom`](../src/Factory.ControlRoom) is a Blazor Web App with interactive server rendering. It hosts the
line in a `BackgroundService` ([`FactoryFloor.cs`](../src/Factory.ControlRoom/FactoryFloor.cs)) that runs one work
order at a time, so closing the browser never stops a run. Pages subscribe to the floor's `Changed` event and redraw
over Blazor's SignalR connection the moment a station reports. They read the live state from an immutable snapshot of
the floor, and re-read the run records from SQLite only when a run starts or finishes.

The line diagram lights stations from the workflow's own `ExecutorInvokedEvent`, so it shows what the framework is
doing rather than what a page assumes. Badges count repeat visits, which means rework. Each loop back to the developer
is counted as it is taken.

By design, the control room offers only what people at the edges do: start a work order, run the field set, read the
verdict, and at the customers' end use what shipped. Nothing before release shows a profile: even a run's transcript
shows the developer's `write_profile` call as the product's hash. Nothing anywhere edits one.

The **Releases** page is the customers' end ([`ReleasesPage.razor`](../src/Factory.ControlRoom/Components/Pages/ReleasesPage.razor)).
For each bank it shows the current release, where it came from (the run, the hash, the holdout verdict, the station
version), a download of `profile.json`, and a way to try it: on the bank's sample statements or on one uploaded from
disk, imported by the same engine the tests use. A release is used, not reviewed. If it imports something wrongly, the
fix goes into the work order, the prompts or the tests, and the line runs again.

The download is a small minimal API endpoint, `GET /releases/{bank}/{run}/profile.json`. It serves only real releases:
the bank and run id must be safe folder names before any file is touched
([`ReleaseCatalog.cs`](../src/Factory.Line/Records/ReleaseCatalog.cs)).

## 11. What this proof of concept leaves out

- **A real model's results.** The scripted model shows the machinery. Run it with a real model to see whether a real
  line earns the verdict.
- **A real field.** The field set is synthetic, and the demo runs it more than once. In a real factory a field set is
  used once, then retired into the holdout.
- **Scale.** One line, one work order at a time, SQLite. Nothing in the line assumes it is alone.
- **Identity.** A static bearer token stands in for short-lived tokens from an identity provider.
