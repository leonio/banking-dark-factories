# Banking dark factories

**English** · [Deutsch](README.de.md)

A **dark factory** runs with the lights off. Work goes in at one end, product comes out at the other, and nobody
inside reviews or edits what is made. Trust comes from the instruments around the line, not from people reading its
output.

This repository is a small, runnable proof of concept of that idea for software, built on
[Microsoft Agent Framework](https://github.com/microsoft/agent-framework) for .NET. The product is deliberately simple:
an *import profile*, a few lines of JSON that say how to read one bank's CSV statement export. So the code is about
the factory, not the product.

![The control room: a work order going through the line, sent back once by the gatekeeper and once by the verifier](docs/images/floor.png)

## Run it

You need Docker and nothing else: no API key, no data to prepare.

```bash
docker compose up --build
```

| Open | What it is |
|---|---|
| http://localhost:8080 | The **control room**: start work orders, watch the line, run the field set, try or download what shipped, read the verdict |
| http://localhost:18888 | The **Aspire dashboard**: traces, metrics and logs from both services |

Press **Run all work orders**, then open **Verifier** and press **Run the field set**, then open **Verdict**. The
[demo walkthrough](docs/demo.md) turns that into a fifteen-minute story in two acts.

By default the agents run on a scripted stand-in for a model, so every run behaves the same way. That shows the
machinery of the factory; it says nothing about how well a real model would do. [Using a real
model](#use-a-real-model) is one setting.

## The idea in one picture

```mermaid
flowchart LR
    analyst(["Analyst"]) -- work order --> planner
    subgraph line["The line: lights out, no person inside"]
        planner["Planner<br/><small>agent</small>"] --> developer["Developer<br/><small>agent + tools</small>"]
        developer --> devtests["Dev tests<br/><small>code</small>"]
        devtests --> gatekeeper["Gatekeeper<br/><small>code</small>"]
        devtests -. samples fail .-> developer
        gatekeeper -. refused .-> developer
    end
    subgraph verifierteam["Verifier team"]
        verifier["Verifier<br/><small>agent over A2A, no model</small>"]
        instruments[("holdout set<br/>field set")]
        instruments --- verifier
    end
    gatekeeper -- submit --> verifier
    verifier -. counts + tags .-> developer
    verifier -- accepted --> release["Release"]
    release --> field{{"Field run"}}
    field --> verdict(["Verdict"])
```

People work only at the edges. The **analyst** writes the work order. The **factory engineer** tunes the stations'
prompts and the line's rules. The **verifier team** owns the tests. Nobody reads or edits a profile: when something
goes wrong, the fix goes into the work order, the factory or the tests, never into the product.

What makes that safe enough to try:

- **The product is checked, not read.** Tests decide whether a profile ships, and until it does the control room shows
  it only by its hash. Once released it is used, not reviewed: download it to deploy it, or try it on a statement.
- **The gauge belongs to someone else.** The verifier is a separate service run by another team. The line finds it by
  its [A2A](https://a2a-protocol.org) agent card and pins a hash of its contract, so the gauge cannot change without a
  person noticing.
- **The line learns counts and tags, never answers.** The holdout set stays hidden. A rejection says "1 of 5 cases
  failed: `thousands`", and each run gets five submissions, so the line cannot learn the test by heart.
- **The gauge checks itself first.** Before it judges anything, the verifier runs mutants: copies of a correct
  profile, each with one plausible mistake. A mutant it cannot catch is a **blind spot**, and it says so.
- **The field run finds what everything else missed.** Each release meets next month's files once. A failure there is
  an **escape**: *severe* if money is silently wrong, *minor* if the file is refused loudly.
- **The verdict is about safety, not output.** One severe escape means the domain is not ready to run dark, however
  many banks went through cleanly.

## How Agent Framework fits

| Agent Framework | Used for | Where |
|---|---|---|
| Workflows: `WorkflowBuilder`, executors, typed edges | the line and its loops | [`FactoryWorkflow.cs`](src/Factory.Line/Workflow/FactoryWorkflow.cs) |
| `ChatClientAgent` with structured output | the planner | [`PlannerStation.cs`](src/Factory.Line/Workflow/Executors/PlannerStation.cs) |
| `ChatClientAgent` with tools (`AIFunctionFactory`) | the developer | [`Workbench.cs`](src/Factory.Line/Agents/Workbench.cs) |
| A custom `AIAgent` | a verifier with no model inside | [`VerifierAgent.cs`](src/Factory.Verifier/VerifierAgent.cs) |
| A2A hosting: `AddAIAgent`, `AddA2AServer`, `MapA2AHttpJson` | serving the verifier | [`Factory.Verifier/Program.cs`](src/Factory.Verifier/Program.cs) |
| A2A client: `A2ACardResolver`, `card.AsAIAgent` | calling it like any agent | [`VerifierClient.cs`](src/Factory.Line/Verifier/VerifierClient.cs) |
| Workflow events: `ExecutorInvokedEvent`, a custom `WorkflowEvent` | the live control room | [`LineRunner.cs`](src/Factory.Line/LineRunner.cs) |
| `IChatClient` middleware: `UseOpenTelemetry`, `DelegatingChatClient` | traces, the token budget, transcripts | [`ChatClientFactory.cs`](src/Factory.Line/Ai/ChatClientFactory.cs) |

[How it works](docs/how-it-works.md) walks through each of these.

## What it looks like

**The verifier** checks itself before it judges anything. Here it reports its own blind spot, and the field run then
finds the severe escape that came through it.

![The verifier page: 94% calibrated, one blind spot, and the severe escape that came through it](docs/images/verifier.png)

**A run** shows the planner's open questions for the analyst, what each station said, the verifier's verdicts (counts
and tags only) and every agent's conversation. The product appears only as its hash.

![A run page: the product's hash, the open question, the station feed and the verifier's two verdicts](docs/images/run.png)

**Releases** are the customers' end. Download a profile to deploy it, or try it on a statement. Act 1's release for
dogwood-credit imports an early-June statement into January, March and September; act 2's, rebuilt by the same line
after the verifier team added one test case, gets it right.

![Act 1's dogwood-credit release reading 01/06 as 6 January](docs/images/releases-escape.png)

![Act 2's dogwood-credit release reading the same statement correctly](docs/images/releases.png)

**The verdict** turns the evidence into an answer.

![The verdict after act 2: SUPPORTS, every exit criterion met](docs/images/verdict-supports.png)

## Watching it work

There are two views of the same runs.

- **The control room** is the business view: which station is working, which loop was taken, what the verifier said,
  the blind spots, the escapes and the verdict. Every run page also has the full conversation of each agent.
- **The Aspire dashboard** is the engineer's view. Each work order is one trace that runs from the workflow through
  every agent and model call, across the A2A call, into the verifier and down to each holdout case. Holdout cases
  appear by their tags only. The metrics include runs, rework loops, run time and token usage. Logs are structured
  and linked to their traces.

![One trace across both services: the verifier station's A2A call continues inside the verifier](docs/images/trace-verifier.png)

## Use a real model

Copy `.env.example` to `.env` and set:

```bash
FACTORY_PROVIDER=OpenAI
FACTORY_MODEL=gpt-5-mini
FACTORY_API_KEY=...
# FACTORY_ENDPOINT=https://<resource>.openai.azure.com/openai/v1/   for Azure OpenAI, or any OpenAI-compatible endpoint
```

Then run `docker compose up --build` again. Everything else stays the same: the line, the verifier, the tests and the
verdict. Whether a real model earns a SUPPORTS verdict is exactly the experiment this repository exists for.

## Run it without Docker

You need the .NET 11 SDK. Start each service in its own terminal:

```bash
dotnet run --project src/Factory.Verifier        # http://localhost:5180
dotnet run --project src/Factory.ControlRoom     # http://localhost:5080
```

Both send telemetry to `localhost:4317`, which is where `docker compose up dashboard` puts the Aspire dashboard.

## What is where

```text
factory/
  work-orders/<bank>/   the analyst's brief and sample exports (the dev set)
  prompts/              the stations' prompts: what the factory engineer tunes
instruments/<bank>/     the verifier team's: reference profile, holdout set, field set
demo/holdout-fix/       the test case the verifier team adds in act 2 of the demo
src/
  Factory.Profiles/     the product format, the engine that runs it, the shared test bench
  Factory.Line/         the workflow, the agents, the A2A client, the run records, the verdict
  Factory.ControlRoom/  the Blazor app that runs the line and shows it
  Factory.Verifier/     the verifier team's A2A service: holdout, calibration, field run
tools/make-test-files.cs  regenerates every test file: dotnet run tools/make-test-files.cs
```

## Reading the code

The code is written for people who know C# and .NET well and Agent Framework not at all.

- **Comments say why.** Every public type and member has an XML comment, and the build fails without one. The
  remarks explain how each piece of Agent Framework is being used and why it was chosen.
- **Start at the graph.** [`FactoryWorkflow.cs`](src/Factory.Line/Workflow/FactoryWorkflow.cs), then the stations in
  [`Workflow/Executors`](src/Factory.Line/Workflow/Executors), then [`VerifierAgent.cs`](src/Factory.Verifier/VerifierAgent.cs)
  and [`HoldoutVerifier.cs`](src/Factory.Verifier/HoldoutVerifier.cs) on the other side of the A2A call.
- **Modern C#, where it reads better.** C# 14 extension members (`Route<T>` on the workflow builder,
  `context.ReportAsync`, `services.AddFactoryLine`), primary constructors, collection expressions, records.
- **No reflection-based JSON.** Every type is serialised through a source-generated `JsonSerializerContext`. The control
  room is the one exception: Blazor serialises its own component state with reflection.
- **One width.** 120 columns for code and comments; anything longer is broken one parameter per line.

## Read more

- [How it works](docs/how-it-works.md): the stations, the verifier, calibration, the verdict and telemetry, with
  diagrams.
- [The demo](docs/demo.md): a two-act walkthrough for an audience.

## Licence

[MIT](LICENSE)
