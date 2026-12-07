# So funktioniert es

[English](how-it-works.md) · **Deutsch**

Dieser Leitfaden begleitet einen Arbeitsauftrag vom Analysten bis zum Urteil und zeigt, wie jeder Schritt mit
Microsoft Agent Framework gebaut ist. Er setzt gute Kenntnisse in C# und .NET voraus, aber keine in Agent Framework.

1. [Das Produkt und die Maschine, die es ausführt](#1-das-produkt-und-die-maschine-die-es-ausführt)
2. [Wer wo arbeitet](#2-wer-wo-arbeitet)
3. [Die Linie ist ein Workflow](#3-die-linie-ist-ein-workflow)
4. [Die Stationen](#4-die-stationen)
5. [Der Prüfdienst, über A2A](#5-der-prüfdienst-über-a2a)
6. [Drei Testsätze](#6-drei-testsätze)
7. [Ein Messgerät, das sich selbst prüft](#7-ein-messgerät-das-sich-selbst-prüft)
8. [Das Urteil](#8-das-urteil)
9. [Zusehen: Traces, Metriken, Logs und Gesprächsprotokolle](#9-zusehen-traces-metriken-logs-und-gesprächsprotokolle)
10. [Der Leitstand](#10-der-leitstand)
11. [Was dieser Machbarkeitsnachweis auslässt](#11-was-dieser-machbarkeitsnachweis-auslässt)

## 1. Das Produkt und die Maschine, die es ausführt

Jede Bank exportiert Kontoauszüge anders: Kommas, Semikolons oder Tabulatoren, `25/06/2027` oder `25.06.2027`, ein
Betrag mit Vorzeichen oder getrennte Spalten für Ein- und Ausgänge. Die Aufgabe der Fabrik ist, eine Bank anzubinden:
ein **Importprofil** zu erzeugen, das ihren Export richtig liest.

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

Ein Profil ist Daten, kein Code. Eine feste, von Hand geschriebene **Profilmaschine**
([`ProfileEngine.cs`](../src/Factory.Profiles/ProfileEngine.cs)) wendet es auf eine Datei an und erzeugt Buchungen.
Diese Entscheidung wiegt schwerer, als es aussieht:

- Nichts, was die Fabrik herstellt, wird je als Code ausgeführt. Ein falsches Profil kann eine Datei falsch lesen,
  aber sonst nichts anrichten.
- Das Produkt ist klein genug, um es erschöpfend zu prüfen. Erst das erlaubt es, dass Menschen aufhören, es zu lesen.
- Die Maschine ist absichtlich wörtlich. Datumsformate werden in der angegebenen Reihenfolge versucht, und eine Zeile,
  die sie nicht lesen kann, wird genau so behandelt, wie `onBadRow` sagt. Ein falsches Profil ist jedes Mal auf
  dieselbe Weise falsch, und genau das macht es für einen Test fassbar.

Beide Teams führen Profile auf derselben [`Bench`](../src/Factory.Profiles/Bench.cs) aus. „Bestanden“ bedeutet auf der
Linie und im Prüfdienst also dasselbe.

## 2. Wer wo arbeitet

```mermaid
flowchart TB
    subgraph people["Menschen: nur an den Rändern"]
        analyst["Analyst<br/>schreibt Arbeitsaufträge"]
        engineer["Fabrikingenieur<br/>stimmt Prompts und Regeln ab"]
        vteam["Prüfteam<br/>besitzt die Tests"]
    end
    subgraph factory["Die Linie: kein Mensch darin"]
        line["Planer, Entwickler,<br/>Entwicklungstests, Torwächter"]
    end
    subgraph gauge["Das Messgerät: Dienst eines anderen Teams"]
        verifier["Prüfdienst<br/>Holdout, Feld, Kalibrierung"]
    end
    analyst -- "factory/work-orders/" --> line
    engineer -- "factory/prompts/" --> line
    vteam -- "instruments/" --> verifier
    line -- "A2A: ein Profil" --> verifier
    verifier -- "Anzahlen und Tags" --> line
```

Die Ordner des Repositorys folgen denselben Grenzen. Der Leitstand bindet `factory/` ein; nur der Prüfdienst bindet
`instruments/` ein. Unter Docker sitzt der Prüfdienst außerdem in einem internen Netz ohne Weg nach draußen.

Geht ein Lauf schief, wird der Fehler dort behoben, wo er liegt:

| Der Fehler | Behoben in | Von |
|---|---|---|
| Der Arbeitsauftrag war unklar | `factory/work-orders/` | dem Analysten |
| Eine Station verhält sich bei jeder Bank schlecht | `factory/prompts/` oder den Regeln der Linie | dem Fabrikingenieur |
| Die Tests haben einen Fehler durchgelassen | `instruments/` | dem Prüfteam |
| Das Profil ist falsch | nirgends: die Linie erneut laufen lassen | niemandem |

Jede Änderung an den Prompts ändert die **Stationsversion**, einen Fingerabdruck, den jeder Lauf festhält. „Wie viele
Änderungen an der Fabrik waren nötig?“ wird so zu einer Abfrage.

## 3. Die Linie ist ein Workflow

Ein **Workflow** in Agent Framework ist ein Graph aus **Executors**, verbunden durch **Kanten**. Executors tauschen
typisierte Nachrichten aus; eine mit `AddEdge<T>` angelegte Kante leitet nur Nachrichten vom Typ `T` weiter. Hier hat
jede Übergabe ihren eigenen Nachrichtentyp ([`Messages.cs`](../src/Factory.Line/Workflow/Messages.cs)): Der Typ *ist*
die Route, und keine Kante braucht eine Bedingung.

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

Jede Station kann außerdem `LineStopped` senden (Runden oder Token-Budget aufgebraucht, Einreichungen verbraucht), an
einen siebten Executor, `stop`, der den Lauf ohne Freigabe beendet.

[`FactoryWorkflow.cs`](../src/Factory.Line/Workflow/FactoryWorkflow.cs) baut genau diesen Graphen:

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
    // ...LineStopped von jeder Station zu stop
    .WithOutputFrom(release, stop)
    .WithOpenTelemetry()
    .Build();
```

`Route<T>` ist ein Erweiterungsmember aus C# 14 auf `WorkflowBuilder`: ein beschriftetes `AddEdge<T>` in einem Aufruf.

Warum den Graphen von Hand bauen, statt die fertigen Muster von Agent Framework zu nutzen (sequenziell, Übergabe,
Gruppenchat)? Dort entscheiden Agenten, was als Nächstes geschieht. In einer Fabrik ist die Reihenfolge der Stationen
eine Regel: Die meisten Stationen sind gar keine Agenten, und jede Schleife braucht eine Grenze, die im Code steht.

Der Workflow läuft in **Superschritten**: Die in einem Schritt gesendeten Nachrichten werden zu Beginn des nächsten
zugestellt. Schleifen sind erlaubt; jede endet, weil eine Station aufhört, in sie hineinzusenden. Der Runner
([`LineRunner.cs`](../src/Factory.Line/LineRunner.cs)) startet den Graphen mit `InProcessExecution.RunStreamingAsync`
und liest seinen Ereignisstrom. Nirgends im Graphen wartet eine Station auf einen Menschen.

## 4. Die Stationen

| Station | Art | Was sie tut |
|---|---|---|
| planner | Agent, strukturierte Ausgabe | liest Arbeitsauftrag und Beispielvorschau; antwortet mit einem `ImportPlan` und listet **offene Fragen** an den Analysten |
| developer | Agent mit Werkzeugen | `list_samples`, `read_sample`, `write_profile`, `run_dev_tests`; schreibt das Profil und jede Nacharbeit |
| dev-tests | Code | führt den Kandidaten selbst auf den Beispielen aus und hält die Grenze für Nacharbeitsrunden |
| gatekeeper | Code | die Regeln der Fabrik: keine still übersprungenen Zeilen, keine Überspringregel, die eine echte Buchung versteckt |
| verifier | Agent eines anderen Teams, über A2A | der verborgene Holdout-Satz; antwortet mit Anzahlen und Tags |
| release | Code | gibt das angenommene Profil für den Feldlauf frei |
| stop | Code | macht aus dem `LineStopped` jeder Station das Ergebnis des Laufs |

**Ein Agent in einem Executor.** Planer und Entwickler sind `ChatClientAgent`s, die Agent Framework aus jedem
`IChatClient` mit `chatClient.AsAIAgent(options)` erzeugt. Jeder steckt in einem `Executor<T>` und hat damit eine
typisierte Eingabe und typisierte Ausgaben, nach denen der Graph routen kann
([`PlannerStation.cs`](../src/Factory.Line/Workflow/Executors/PlannerStation.cs)).

**Strukturierte Ausgabe.** `planner.RunAsync<ImportPlan>(...)` verlangt vom Modell JSON nach einem Schema, das aus dem
Record erzeugt wird (seine `[Description]`-Attribute werden zu den Beschreibungen im Schema), und deserialisiert die
Antwort.

**Werkzeuge sind gewöhnliche Methoden.** `AIFunctionFactory.Create(WriteProfile, "write_profile")` macht aus einer
Methode ein Werkzeug, das das Modell aufrufen kann; die Function-Invocation-Schleife von Agent Framework führt es aus.
Weiter die Linie hinunter geht, was `write_profile` tatsächlich gespeichert hat, nie das, was das Modell zu schreiben
*behauptet* ([`Workbench.cs`](../src/Factory.Line/Agents/Workbench.cs)).

**Ein Executor, vier Eingänge.** Der Entwickler ist das Ziel jeder Schleife. Er ist ein `Executor` mit
`ConfigureRoutes`: je ein Handler für `ImportPlan`, `DevTestsFailed`, `GateRejected` und `HoldoutFeedback`, die alle in
derselben Baumethode enden. Er hält eine `AgentSession` pro Lauf und erinnert sich bei der Nacharbeit, was er
geschrieben hat ([`DeveloperStation.cs`](../src/Factory.Line/Workflow/Executors/DeveloperStation.cs)).

**Stationen sagen, was sie getan haben.** `context.ReportAsync(station, message)` ist ein Erweiterungsmember aus
C# 14 auf `IWorkflowContext`, das ein eigenes `StationEvent` auslöst. Die Ereignisliste im Leitstand, die
strukturierten Logs und die Protokolle in `factory.db` stammen alle aus diesen Ereignissen; keine Station weiß von
ihnen.

**Das Modell antwortet, der Code entscheidet die Route.** Der Skript-Entwickler meldet immer Erfolg. Die Station
Entwicklungstests führt die Beispiele selbst aus und schickt den Kandidaten zurück, wenn sie scheitern.

## 5. Der Prüfdienst, über A2A

Der Prüfdienst ist ein `AIAgent` ohne Modell ([`VerifierAgent.cs`](../src/Factory.Verifier/VerifierAgent.cs)): eine
Unterklasse, deren `RunCoreAsync` eine Einreichung deserialisiert, sie beurteilt und mit einem Urteil antwortet. Für
die Linie ist er einfach ein weiterer Agent, und genau darum geht es: Ein Team, das vom Messgerät eines anderen Teams
abhängt, soll sich nicht darum kümmern müssen, ob hinter der Karte ein Modell, Regeln oder eine Prüfbank stecken.

```mermaid
sequenceDiagram
    participant S as Prüfstation
    participant C as VerifierClient
    participant V as Prüfdienst
    participant H as HoldoutVerifier
    C->>V: GET /.well-known/agent-card.json
    V-->>C: Agentenkarte + Vertragserweiterung
    C->>V: GET /.well-known/agent-contract.json
    V-->>C: Schemas + Hash
    Note over C: Hash prüfen (und den Pin, falls gesetzt)
    S->>C: SubmitAsync(Lauf, Bank, Profil)
    C->>V: A2A message:send (Bearer-Token)
    V->>H: VerifyAsync(Einreichung)
    Note over H: kalibriert? Budget übrig?<br/>verborgenen Holdout ausführen
    H-->>V: Verdict
    V-->>C: A2A-Antwort
    C-->>S: rejected: 1 von 5 gescheitert, Tags [thousands]
```

**Bereitstellen.** Der Prüfdienst registriert seinen Agenten mit `builder.AddAIAgent(name, factory)`, umhüllt ihn mit
`.AddA2AServer()` als A2A-Server und bildet die HTTP+JSON-Bindung mit `app.MapA2AHttpJson(...)` ab. Agent Framework
sichert die abgebildeten Endpunkte nicht selbst ab. Der Host ergänzt deshalb `.RequireAuthorization()` und einen
Bearer-Token-Handler, und `UseClaimsBasedAgentIsolation()` trennt A2A-Aufgaben nach Aufrufer
([`Program.cs`](../src/Factory.Verifier/Program.cs)).

**Aufrufen.** Die Linie löst die Karte mit `A2ACardResolver` auf und macht mit `card.AsAIAgent(http)` einen `AIAgent`
daraus. Die gesamte A2A-Nutzung auf Seiten der Linie steckt in
[`VerifierClient.cs`](../src/Factory.Line/Verifier/VerifierClient.cs). Änderungen in den Preview-Paketen bleiben so an
einer Stelle.

**Ein Vertrag und ein Pin.** Eine A2A-Karte sagt, wer ein Agent ist und wie man ihn erreicht, aber nicht, was eine
Nachricht enthalten muss. Die Karte des Prüfdienstes trägt deshalb eine Erweiterung, die auf ein Vertragsdokument
zeigt: JSON-Schemas für Einreichung, Urteil und Profil, erzeugt mit `AIJsonUtilities.CreateJsonSchema`, und ein Hash
darüber. Ist `Factory:Verifier:PinnedContractHash` gesetzt, lehnt die Linie einen Prüfdienst mit geändertem Vertrag
ab: Ein geändertes Messgerät braucht die Zustimmung eines Menschen, bevor es irgendetwas misst.

**Was durchdringt und was nicht.** Das Urteil enthält Anzahlen, die Tags der gescheiterten Fälle und Probleme mit dem
Profil selbst. Es enthält nie Fallnamen, Dateiinhalte oder erwartete Werte. Jeder Lauf hat fünf Einreichungen pro
Bank, gezählt vom Prüfdienst, und kann den Holdout-Satz deshalb nicht abtasten, bis er ihn auswendig kennt.

Der Status ist einer aus einer festen Menge (`VerdictStatus`). Nur zwei davon, *rejected* und *invalid-profile*,
betreffen den Kandidaten selbst; nur sie schicken ihn zurück zum Entwickler (`VerdictView.CandidateRejected`). Jede
andere Ablehnung, etwa ein verbrauchtes Budget oder ein nicht kalibrierter Prüfdienst, beendet den Lauf: Keine
Nacharbeit würde sie beheben.

## 6. Drei Testsätze

```mermaid
flowchart LR
    dev["Entwicklungssatz<br/><small>Beispiele des Analysten</small>"] -- "alles sichtbar" --> line["die Linie"]
    holdout["Holdout-Satz<br/><small>nur der Prüfdienst</small>"] -- "Anzahlen und Tags,<br/>5 Einreichungen pro Lauf" --> line
    field["Feldsatz<br/><small>Dateien des nächsten Monats</small>"] -- "einmal, nach der Freigabe" --> escapes["Durchschlüpfe"]
```

| Satz | Wer ihn sieht | Wofür |
|---|---|---|
| Entwicklung (`factory/work-orders/<bank>/samples/`) | die Linie, vollständig | Bauen und schnelle Prüfungen |
| Holdout (`instruments/<bank>/holdout/`) | nur der Prüfdienst | einen Kandidaten annehmen oder ablehnen |
| Feld (`instruments/<bank>/field/`) | der Prüfdienst, einmal pro Freigabe | finden, was beide übersehen haben |

Ein Fehler im Feldsatz ist ein **Durchschlupf**, eingestuft danach, was er einem Kunden antut:

| Schwere | Bedeutung | Beispiel in diesem Repository |
|---|---|---|
| Schwer | Geld ist still falsch: ein Datum, ein Betrag, eine fehlende oder überzählige Buchung, eine Datei, die hätte abgelehnt werden müssen | dogwoods `early-june`: der 1. Juni als 6. Januar gebucht |
| Mittel | das Geld stimmt, ein Verwendungszweck nicht | |
| Leicht | die Datei wird laut abgelehnt; nichts Falsches wird importiert | birchs `year-end-footer`: eine neue Schlusssaldo-Zeile |

Die Regel des Torwächters gegen still übersprungene Zeilen gibt es, um aus möglichen schweren Durchschlüpfen leichte
zu machen.

## 7. Ein Messgerät, das sich selbst prüft

Ein Testsatz, der alles durchlässt, ist wertlos, und einer, der ein korrektes Profil ablehnt, ist schlimmer. Bevor der
Prüfdienst irgendetwas beurteilt, **kalibriert** er sich deshalb
([`Calibration.cs`](../src/Factory.Verifier/Calibration.cs)):

```mermaid
flowchart TB
    ref["Referenzprofil jeder Bank<br/><small>vom Prüfteam von Hand geschrieben</small>"] --> passes{"besteht seinen<br/>Holdout?"}
    passes -- nein --> broken["der Holdout ist falsch:<br/>alles ablehnen"]
    passes -- ja --> mutants["Mutanten erzeugen:<br/>je ein plausibler Fehler"]
    mutants --> caught{"lässt der Holdout<br/>jede scheitern?"}
    caught -- "jede" --> clean["kalibriert, keine blinden Flecken"]
    caught -- "manche überleben" --> spots["blinde Flecken, namentlich genannt"]
    clean & spots --> score{"Wert ≥ 90 %?"}
    score -- ja --> judge["Einreichungen beurteilen"]
    score -- nein --> refuse["jede Einreichung ablehnen:<br/>not-calibrated"]
```

Die Mutanten sind die Fehler, die ein Entwickler, ob Modell oder Mensch, tatsächlich macht: Tag und Monat vertauscht;
eine „großzügige“ Datumsreihenfolge, die das vertauschte Format zuerst versucht; das Dezimaltrennzeichen vertauscht;
das Tausendertrennzeichen weggelassen; Ein- und Ausgang vertauscht; schlechte Zeilen übersprungen statt abgelehnt;
Überspringregeln weggelassen.

Mit den Instrumenten dieses Repositorys erkennt der Prüfdienst 16 von 17 (94 %), über der Schwelle von 90 %. Die eine
Überlebende ist *dogwood-credit: lenient date order*: Jede Holdout-Datei von dogwood stammt aus der zweiten
Monatshälfte, wo `dd/MM` und `MM/dd` nicht zu verwechseln sind. Das Messgerät meldet seinen eigenen blinden Fleck, und
genau durch diesen Fleck kommt der schwere Durchschlupf der Demo.

![Die Seite des Prüfdienstes: Kalibrierungswert, blinder Fleck und der Durchschlupf, der später durch ihn kam](images/verifier.png)

Die Kalibrierung läuft erneut, sobald sich die Instrumente ändern. Ein Fall, den das Prüfteam ergänzt, zählt also ab
der nächsten Einreichung, ohne Neustart. Um eine Änderung zu bemerken, bildet der Prüfdienst einen Fingerabdruck aus
Pfad, Größe und Schreibzeit jeder Instrumentdatei; das ist billig genug für jede Einreichung. Eine vollständige
Kalibrierung läuft nur, wenn sich dieser Fingerabdruck ändert.

## 8. Das Urteil

Die Fabrik gibt es, um eine Frage zu beantworten: Ist es sicher, diese Profile zu bauen, ohne dass sie jemand liest?
[`FactoryVerdict.cs`](../src/Factory.Line/Records/FactoryVerdict.cs) beantwortet sie aus den Protokollen der Linie und
der Anzeigetafel des Prüfdienstes.

```mermaid
flowchart TB
    start(["die Belege"]) --> severe{"ein schwerer Durchschlupf<br/>in einem aktuellen Feldlauf?"}
    severe -- ja --> rejects(["REJECTS"])
    severe -- nein --> gap{"mittlere Entwicklungs-Holdout-Lücke<br/>über 20 Punkte?"}
    gap -- ja --> rejects
    gap -- nein --> fielded{"jede Freigabe<br/>im Feldlauf gewesen?"}
    fielded -- nein --> incomplete(["INCOMPLETE"])
    fielded -- ja --> enough{"zwei oder mehr Banken angenommen,<br/>Prüfdienst kalibriert?"}
    enough -- ja --> supports(["SUPPORTS"])
    enough -- nein --> inconclusive(["INCONCLUSIVE"])
```

- **Schwere Durchschlüpfe entscheiden.** Ein einziger still falscher Betrag oder ein still falsches Datum verwirft die
  Idee, egal wie viele Banken durchgelaufen sind.
- **Die Entwicklungs-Holdout-Lücke** ist der Anteil der Holdout-Fälle, an denen die erste Einreichung gescheitert ist,
  nachdem alle Beispiele bestanden waren. Eine große Lücke heißt: Die Linie lernt ihre Beispiele, nicht die Bank.
- **Nur aktuelle Feldläufe zählen.** Nach einer Korrektur ist eine Bank wieder unvollständig, bis ihre neue Freigabe
  im Feldlauf war.

## 9. Zusehen: Traces, Metriken, Logs und Gesprächsprotokolle

```mermaid
flowchart LR
    subgraph cr["Prozess des Leitstands"]
        wf["Workflow-Spans<br/><small>WithOpenTelemetry()</small>"]
        ag["Agent-Spans<br/><small>AIAgentBuilder.UseOpenTelemetry</small>"]
        ch["Modell- und Werkzeug-Spans<br/><small>ChatClientBuilder.UseOpenTelemetry</small>"]
        own["Wurzel-Span des Laufs,<br/>Metriken der Fabrik"]
        http["HttpClient-Spans<br/><small>traceparent</small>"]
    end
    subgraph vs["Prozess des Prüfdienstes"]
        asp["ASP.NET-Core-Spans"]
        a2a["A2A-Server-Spans"]
        ver["verify- und case-Spans,<br/>Metriken des Prüfdienstes"]
    end
    cr -- OTLP --> dash[("Aspire-Dashboard")]
    vs -- OTLP --> dash
    http -- A2A-Aufruf --> asp
```

Jede Schicht sendet über `ActivitySource` und `Meter` von .NET; jeder Host wählt nur aus, welche Namen er sammelt, und
exportiert sie über OTLP, sobald `OTEL_EXPORTER_OTLP_ENDPOINT` gesetzt ist.

- **Ein Trace pro Arbeitsauftrag.** Der Runner öffnet einen Wurzel-Span; Workflow, Agenten und jeder Modell- und
  Werkzeugaufruf hängen darunter. Der A2A-Aufruf trägt einen `traceparent`-Header, und die Spans des Prüfdienstes
  gehören damit zum selben Trace.
- **GenAI-Semantikkonventionen.** Spans von Modellaufrufen enthalten Modell, Token-Zahlen und, bei eingeschalteter
  Inhaltserfassung, die Nachrichten (`Factory:Telemetry:CaptureContent`; für echte Kundendaten ausschalten).
- **Keine Lecks über die Telemetrie.** Spans von Holdout-Fällen heißen `case holdout` und tragen die Tags des Falls,
  nie seinen Namen. Das Dashboard ist für den Fabrikingenieur sichtbar.
- **Metriken.** `factory.runs`, `factory.rework` (nach der Station, die einen Kandidaten zurückgeschickt hat),
  `factory.run.duration`, `gen_ai.client.token.usage`, `verifier.submissions`, `verifier.field.escapes`.
- **Logs.** Jedes Ereignis einer Station ist ein strukturiertes Log, verknüpft mit dem Trace seines Laufs.
![Die Hälfte eines Traces auf Seiten der Linie: der Workflow, jeder Agentenlauf, jeder Modell- und Werkzeugaufruf](images/trace-line.png)

- **Gesprächsprotokolle.** `factory.db` hält jede Nachricht, jeden Werkzeugaufruf und jedes Ergebnis fest, die ein
  Agent gesehen hat, über einen `DelegatingChatClient` ganz innen in der Chat-Client-Pipeline. Traces leben im
  Speicher des Dashboards; diese Protokolle überdauern es.

## 10. Der Leitstand

[`Factory.ControlRoom`](../src/Factory.ControlRoom) ist eine Blazor Web App mit interaktivem Server-Rendering. Sie
betreibt die Linie in einem `BackgroundService` ([`FactoryFloor.cs`](../src/Factory.ControlRoom/FactoryFloor.cs)), der
einen Arbeitsauftrag nach dem anderen abarbeitet. Das Schließen des Browsers hält also nie einen Lauf an. Seiten
abonnieren das Ereignis `Changed` und zeichnen sich über die SignalR-Verbindung von Blazor neu, sobald eine Station
etwas meldet. Den Live-Zustand lesen sie aus einer unveränderlichen Momentaufnahme; die Laufprotokolle aus SQLite lesen
sie nur neu, wenn ein Lauf beginnt oder endet.

Das Liniendiagramm lässt Stationen über das `ExecutorInvokedEvent` des Workflows aufleuchten. Es zeigt also, was das
Framework tut, nicht was eine Seite annimmt. Plaketten zählen wiederholte Besuche, also Nacharbeit, und jede Schleife
zurück zum Entwickler wird gezählt, sobald sie genommen wird.

Mit Absicht bietet der Leitstand nur, was die Menschen an den Rändern tun: einen Arbeitsauftrag starten, den Feldlauf
starten, das Urteil lesen und am Ende bei den Kunden benutzen, was ausgeliefert wurde. Vor der Freigabe zeigt nichts ein
Profil: Selbst das Gesprächsprotokoll eines Laufs zeigt den Aufruf `write_profile` des Entwicklers nur als Hash des
Produkts. Ändern kann man ein Profil nirgends.

Die Seite **Releases** ist das Ende bei den Kunden
([`ReleasesPage.razor`](../src/Factory.ControlRoom/Components/Pages/ReleasesPage.razor)). Für jede Bank zeigt sie die
aktuelle Freigabe, ihre Herkunft (Lauf, Hash, Urteil des Holdouts, Stationsversion), einen Download von `profile.json`
und eine Möglichkeit, sie auszuprobieren: an den Beispielauszügen der Bank oder an einem hochgeladenen Auszug,
importiert von derselben Maschine, die auch die Tests benutzen. Eine Freigabe wird benutzt, nicht begutachtet. Importiert
sie etwas falsch, wird der Arbeitsauftrag, der Prompt oder der Test korrigiert, und die Linie läuft erneut.

Der Download ist ein kleiner Minimal-API-Endpunkt, `GET /releases/{bank}/{run}/profile.json`. Er liefert nur echte
Freigaben aus: Bank und Lauf-ID müssen sichere Ordnernamen sein, bevor eine Datei angefasst wird
([`ReleaseCatalog.cs`](../src/Factory.Line/Records/ReleaseCatalog.cs)).

## 11. Was dieser Machbarkeitsnachweis auslässt

- **Die Ergebnisse eines echten Modells.** Das Skript-Modell zeigt die Mechanik. Erst mit einem echten Modell zeigt
  sich, ob eine echte Linie das Urteil verdient.
- **Ein echtes Feld.** Der Feldsatz ist synthetisch, und die Demo verwendet ihn mehr als einmal. In einer echten Fabrik
  wird ein Feldsatz einmal verwendet und wandert dann in den Holdout.
- **Größe.** Eine Linie, ein Arbeitsauftrag nach dem anderen, SQLite. Nichts in der Linie setzt voraus, dass sie
  allein ist.
- **Identität.** Ein statisches Bearer-Token steht für kurzlebige Tokens eines Identitätsanbieters.
