# Banking Dark Factories

[English](README.md) · **Deutsch**

Eine **Dunkelfabrik** arbeitet bei ausgeschaltetem Licht. Am einen Ende geht Arbeit hinein, am anderen kommt das
Produkt heraus, und niemand in der Linie prüft oder ändert, was entsteht. Vertrauen entsteht durch die Messgeräte rund
um die Linie, nicht dadurch, dass Menschen das Ergebnis lesen.

Dieses Repository ist ein kleiner, lauffähiger Machbarkeitsnachweis dieser Idee für Software, gebaut mit
[Microsoft Agent Framework](https://github.com/microsoft/agent-framework) für .NET. Das Produkt ist absichtlich
einfach: ein *Importprofil*, ein paar Zeilen JSON, die sagen, wie der CSV-Kontoauszug einer Bank zu lesen ist. Im Code
geht es deshalb um die Fabrik, nicht um das Produkt.

![Der Leitstand: ein Arbeitsauftrag auf der Linie, einmal vom Torwächter und einmal vom Prüfdienst zurückgeschickt](docs/images/floor.png)

## Starten

Nötig ist nur Docker: kein API-Schlüssel, keine vorbereiteten Daten.

```bash
docker compose up --build
```

| Adresse | Was es ist |
|---|---|
| http://localhost:8080 | Der **Leitstand**: Arbeitsaufträge starten, der Linie zusehen, den Feldlauf starten, Freigaben ausprobieren oder herunterladen, das Urteil lesen |
| http://localhost:18888 | Das **Aspire-Dashboard**: Traces, Metriken und Logs beider Dienste |

**Run all work orders** drücken, dann unter **Verifier** auf **Run the field set**, dann **Verdict** öffnen. Der
[Demo-Ablauf](docs/demo.de.md) macht daraus eine Geschichte von fünfzehn Minuten in zwei Akten.

Standardmäßig laufen die Agenten auf einem Skript-Ersatz für ein Modell und verhalten sich deshalb jedes Mal gleich.
Das zeigt die Mechanik der Fabrik, sagt aber nichts darüber, wie gut ein echtes Modell wäre. [Ein echtes
Modell](#ein-echtes-modell-verwenden) ist eine einzige Einstellung.

## Die Idee in einem Bild

```mermaid
flowchart LR
    analyst(["Analyst"]) -- Arbeitsauftrag --> planner
    subgraph line["Die Linie: Licht aus, kein Mensch darin"]
        planner["Planer<br/><small>Agent</small>"] --> developer["Entwickler<br/><small>Agent + Werkzeuge</small>"]
        developer --> devtests["Entwicklungstests<br/><small>Code</small>"]
        devtests --> gatekeeper["Torwächter<br/><small>Code</small>"]
        devtests -. Beispiele scheitern .-> developer
        gatekeeper -. abgelehnt .-> developer
    end
    subgraph verifierteam["Prüfteam"]
        verifier["Prüfdienst<br/><small>Agent über A2A, ohne Modell</small>"]
        instruments[("Holdout-Satz<br/>Feldsatz")]
        instruments --- verifier
    end
    gatekeeper -- einreichen --> verifier
    verifier -. Anzahlen + Tags .-> developer
    verifier -- angenommen --> release["Freigabe"]
    release --> field{{"Feldlauf"}}
    field --> verdict(["Urteil"])
```

Menschen arbeiten nur an den Rändern. Der **Analyst** schreibt den Arbeitsauftrag. Der **Fabrikingenieur** stimmt die
Prompts der Stationen und die Regeln der Linie ab. Das **Prüfteam** besitzt die Tests. Niemand liest oder ändert ein
Profil: Geht etwas schief, wird der Arbeitsauftrag, die Fabrik oder der Test korrigiert, nie das Produkt.

Was das sicher genug macht, um es zu versuchen:

- **Das Produkt wird geprüft, nicht gelesen.** Tests entscheiden, ob ein Profil ausgeliefert wird, und bis dahin zeigt
  der Leitstand es nur als Hash. Nach der Freigabe wird es benutzt, nicht begutachtet: herunterladen, um es
  einzusetzen, oder an einem Kontoauszug ausprobieren.
- **Das Messgerät gehört jemand anderem.** Der Prüfdienst ist ein eigener Dienst eines anderen Teams. Die Linie findet
  ihn über seine [A2A](https://a2a-protocol.org)-Agentenkarte und pinnt einen Hash seines Vertrags. Das Messgerät kann
  sich also nicht ändern, ohne dass es ein Mensch merkt.
- **Die Linie erfährt Anzahlen und Tags, nie Antworten.** Der Holdout-Satz bleibt verborgen. Eine Ablehnung sagt
  „1 von 5 Fällen gescheitert: `thousands`“, und jeder Lauf hat fünf Einreichungen. Die Linie kann den Test also
  nicht auswendig lernen.
- **Das Messgerät prüft sich zuerst selbst.** Bevor der Prüfdienst irgendetwas beurteilt, führt er Mutanten aus:
  Kopien eines korrekten Profils mit je einem plausiblen Fehler. Eine Mutante, die er nicht erkennt, ist ein **blinder
  Fleck**, und er sagt es.
- **Der Feldlauf findet, was alles andere übersehen hat.** Jede Freigabe trifft einmal auf die Dateien des nächsten
  Monats. Ein Fehler dort ist ein **Durchschlupf**: *schwer*, wenn Geld still falsch ist, *leicht*, wenn die Datei
  laut abgelehnt wird.
- **Das Urteil handelt von Sicherheit, nicht von Ausstoß.** Ein einziger schwerer Durchschlupf heißt: Diese Domäne ist
  nicht reif für den Dunkelbetrieb, egal wie viele Banken sauber durchgelaufen sind.

## Wie Agent Framework hineinpasst

| Agent Framework | Wofür | Wo |
|---|---|---|
| Workflows: `WorkflowBuilder`, Executors, typisierte Kanten | die Linie und ihre Schleifen | [`FactoryWorkflow.cs`](src/Factory.Line/Workflow/FactoryWorkflow.cs) |
| `ChatClientAgent` mit strukturierter Ausgabe | der Planer | [`PlannerStation.cs`](src/Factory.Line/Workflow/Executors/PlannerStation.cs) |
| `ChatClientAgent` mit Werkzeugen (`AIFunctionFactory`) | der Entwickler | [`Workbench.cs`](src/Factory.Line/Agents/Workbench.cs) |
| Ein eigener `AIAgent` | ein Prüfdienst ohne Modell | [`VerifierAgent.cs`](src/Factory.Verifier/VerifierAgent.cs) |
| A2A-Hosting: `AddAIAgent`, `AddA2AServer`, `MapA2AHttpJson` | den Prüfdienst anbieten | [`Factory.Verifier/Program.cs`](src/Factory.Verifier/Program.cs) |
| A2A-Client: `A2ACardResolver`, `card.AsAIAgent` | ihn wie jeden Agenten aufrufen | [`VerifierClient.cs`](src/Factory.Line/Verifier/VerifierClient.cs) |
| Workflow-Ereignisse: `ExecutorInvokedEvent`, ein eigenes `WorkflowEvent` | der Live-Leitstand | [`LineRunner.cs`](src/Factory.Line/LineRunner.cs) |
| `IChatClient`-Middleware: `UseOpenTelemetry`, `DelegatingChatClient` | Traces, Token-Budget, Gesprächsprotokolle | [`ChatClientFactory.cs`](src/Factory.Line/Ai/ChatClientFactory.cs) |

[So funktioniert es](docs/how-it-works.de.md) geht jeden Punkt durch.

## So sieht es aus

**Der Prüfdienst** prüft sich selbst, bevor er irgendetwas beurteilt. Hier meldet er seinen eigenen blinden Fleck, und
der Feldlauf findet danach den schweren Durchschlupf, der durch ihn kam.

![Die Seite des Prüfdienstes: 94 % kalibriert, ein blinder Fleck und der schwere Durchschlupf, der durch ihn kam](docs/images/verifier.png)

**Ein Lauf** zeigt die offenen Fragen des Planers an den Analysten, was jede Station gesagt hat, die Urteile des
Prüfdienstes (nur Anzahlen und Tags) und das Gespräch jedes Agenten. Das Produkt erscheint nur als Hash.

![Eine Laufseite: Hash des Produkts, offene Frage, Ereignisse der Stationen und die zwei Urteile des Prüfdienstes](docs/images/run.png)

**Freigaben** sind das Ende bei den Kunden. Ein Profil herunterladen, um es einzusetzen, oder an einem Kontoauszug
ausprobieren. Die Freigabe für dogwood-credit aus Akt 1 liest einen Auszug von Anfang Juni als Januar, März und
September; die aus Akt 2, von derselben Linie neu gebaut, nachdem das Prüfteam einen Testfall ergänzt hat, liest ihn
richtig.

![Die Freigabe für dogwood-credit aus Akt 1 liest 01/06 als 6. Januar](docs/images/releases-escape.png)

![Die Freigabe für dogwood-credit aus Akt 2 liest denselben Auszug richtig](docs/images/releases.png)

**Das Urteil** macht aus den Belegen eine Antwort.

![Das Urteil nach Akt 2: SUPPORTS, alle Ausstiegskriterien erfüllt](docs/images/verdict-supports.png)

## Zusehen

Es gibt zwei Sichten auf dieselben Läufe.

- **Der Leitstand** ist die fachliche Sicht: welche Station arbeitet, welche Schleife genommen wurde, was der
  Prüfdienst gesagt hat, die blinden Flecken, die Durchschlüpfe und das Urteil. Jede Laufseite enthält außerdem das
  vollständige Gespräch jedes Agenten.
- **Das Aspire-Dashboard** ist die Sicht der Technik. Jeder Arbeitsauftrag ist ein Trace: vom Workflow durch jeden
  Agenten und jeden Modellaufruf, über den A2A-Aufruf in den Prüfdienst hinein, bis zu jedem Holdout-Fall.
  Holdout-Fälle erscheinen nur mit ihren Tags. Zu den Metriken gehören Läufe, Nacharbeitsschleifen, Laufzeit und
  Token-Verbrauch. Die Logs sind strukturiert und mit ihren Traces verknüpft.

![Ein Trace über beide Dienste: der A2A-Aufruf der Prüfstation setzt sich im Prüfdienst fort](docs/images/trace-verifier.png)

## Ein echtes Modell verwenden

`.env.example` nach `.env` kopieren und setzen:

```bash
FACTORY_PROVIDER=OpenAI
FACTORY_MODEL=gpt-5-mini
FACTORY_API_KEY=...
# FACTORY_ENDPOINT=https://<resource>.openai.azure.com/openai/v1/   für Azure OpenAI oder jeden OpenAI-kompatiblen Endpunkt
```

Dann erneut `docker compose up --build`. Alles andere bleibt gleich: die Linie, der Prüfdienst, die Tests und das
Urteil. Ob ein echtes Modell ein SUPPORTS verdient, ist genau das Experiment, für das es dieses Repository gibt.

## Ohne Docker starten

Nötig ist das .NET-11-SDK. Jeden Dienst in einem eigenen Terminal starten:

```bash
dotnet run --project src/Factory.Verifier        # http://localhost:5180
dotnet run --project src/Factory.ControlRoom     # http://localhost:5080
```

Beide senden Telemetrie an `localhost:4317`; dort lauscht das Aspire-Dashboard nach `docker compose up dashboard`.

## Was wo liegt

```text
factory/
  work-orders/<bank>/   Auftrag und Beispielexporte des Analysten (der Entwicklungssatz)
  prompts/              die Prompts der Stationen: was der Fabrikingenieur abstimmt
instruments/<bank>/     gehört dem Prüfteam: Referenzprofil, Holdout-Satz, Feldsatz
demo/holdout-fix/       der Testfall, den das Prüfteam in Akt 2 der Demo ergänzt
src/
  Factory.Profiles/     das Produktformat, die Maschine, die es ausführt, die gemeinsame Prüfbank
  Factory.Line/         der Workflow, die Agenten, der A2A-Client, die Laufprotokolle, das Urteil
  Factory.ControlRoom/  die Blazor-App, die die Linie betreibt und zeigt
  Factory.Verifier/     der A2A-Dienst des Prüfteams: Holdout, Kalibrierung, Feldlauf
tools/make-test-files.cs  erzeugt alle Testdateien neu: dotnet run tools/make-test-files.cs
```

## Den Code lesen

Der Code ist für Menschen geschrieben, die C# und .NET gut kennen, Agent Framework aber gar nicht.

- **Kommentare sagen, warum.** Jeder öffentliche Typ und jedes öffentliche Member hat einen XML-Kommentar; ohne bricht
  der Build ab. Die Bemerkungen erklären, wie jedes Stück Agent Framework eingesetzt wird und warum.
- **Beim Graphen anfangen.** [`FactoryWorkflow.cs`](src/Factory.Line/Workflow/FactoryWorkflow.cs), dann die Stationen
  in [`Workflow/Executors`](src/Factory.Line/Workflow/Executors), dann [`VerifierAgent.cs`](src/Factory.Verifier/VerifierAgent.cs)
  und [`HoldoutVerifier.cs`](src/Factory.Verifier/HoldoutVerifier.cs) auf der anderen Seite des A2A-Aufrufs.
- **Modernes C#, wo es sich besser liest.** Erweiterungsmember aus C# 14 (`Route<T>` am Workflow-Builder,
  `context.ReportAsync`, `services.AddFactoryLine`), primäre Konstruktoren, Collection-Ausdrücke, Records.
- **Kein JSON über Reflection.** Jeder Typ wird über einen quellgenerierten `JsonSerializerContext` serialisiert. Die
  einzige Ausnahme ist der Leitstand: Blazor serialisiert seinen eigenen Komponentenzustand über Reflection.
- **Eine Breite.** 120 Spalten für Code und Kommentare; was länger ist, wird pro Parameter umbrochen.

## Weiterlesen

- [So funktioniert es](docs/how-it-works.de.md): Stationen, Prüfdienst, Kalibrierung, Urteil und Telemetrie, mit
  Diagrammen.
- [Die Demo](docs/demo.de.md): ein Ablauf in zwei Akten für ein Publikum.

## Lizenz

[MIT](LICENSE)
