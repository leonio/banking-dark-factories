# Demo: eine Dunkelfabrik in zwei Akten

[English](demo.md) · **Deutsch**

Ein Ablauf von etwa fünfzehn Minuten für ein Publikum. Er braucht nur Docker, und weil die Agenten auf einem
Skript-Modell laufen, verhält er sich jedes Mal gleich.

Die Geschichte: Die Fabrik bindet drei Banken an, und alle drei werden ausgeliefert. Dann findet der Feldlauf heraus,
dass eine von ihnen Zahlungen still auf den falschen Tag bucht. Die Lösung ist kein Patch am Profil, sondern ein
fehlender Testfall. Sobald das Prüfteam ihn ergänzt, macht dieselbe, unveränderte Linie die Bank richtig.

```mermaid
flowchart LR
    subgraph act1["Akt 1: eine Fabrik, die gut aussieht"]
        a1["aster, birch, dogwood<br/>alle freigegeben"] --> f1["Feldlauf:<br/>ein schwerer Durchschlupf"]
        f1 --> r1(["REJECTS"])
    end
    subgraph act2["Akt 2: das Messgerät reparieren, nicht das Produkt"]
        t2["das Prüfteam ergänzt<br/>den fehlenden Testfall"] --> d2["dogwood erneut:<br/>abgelehnt, Tag 'dates', behoben"]
        d2 --> f2["Feldlauf: sauber"]
        f2 --> s2(["SUPPORTS"])
    end
    r1 --> t2
```

## Bevor das Publikum kommt

Im Ordner des Repositorys. Der erste Build dauert einige Minuten; vorher erledigen.

```bash
docker compose down -v          # sauberer Anfang: keine Läufe, keine Freigaben
docker compose up --build -d
```

http://localhost:8080 (den Leitstand) und http://localhost:18888 (das Aspire-Dashboard) nebeneinander öffnen.

## Akt 1: eine Fabrik, die gut aussieht (etwa 8 Minuten)

**1. Zuerst das Messgerät.** **Verifier** öffnen.

> Calibration 94%: 16 of 17 mutants caught. Blind spots: dogwood-credit: lenient date order.

Dazu sagen: Bevor der Prüfdienst irgendetwas beurteilt, lässt er Kopien eines korrekten Profils mit je einem
plausiblen Fehler laufen und prüft, ob seine verborgenen Tests sie erkennen. Unter 90 % lehnt er alles ab. Er erkennt
alle bis auf einen, und er sagt, welchen. Diese Zeile merken.

**2. Die Linie laufen lassen.** **Floor** öffnen und **Run all work orders** drücken. Jede Bank dauert etwa zehn
Sekunden. Auf die Stationen zeigen, während sie aufleuchten: In der dunklen Mitte arbeitet kein Mensch.

| Bank | Was passiert | Die Pointe |
|---|---|---|
| aster-bank | Der Entwickler nennt eine Spalte, die es nicht gibt, und meldet trotzdem „fertig“. Entwicklungstests: 0 von 2 Beispielen bestanden. Die Schleife *samples fail* leuchtet auf. | Dem Tor vertrauen, nicht dem Modell. |
| birch-savings | Der Planer stellt eine offene Frage: *kein Beispielbetrag erreicht tausend*. Das Profil besteht die Beispiele; der Prüfdienst lehnt es ab: 1 von 5 Fällen gescheitert, Tag `thousands`. Die Schleife *counts + tags* leuchtet auf. Die zweite Version wird angenommen. | Der Holdout fängt, was die Beispiele nicht zeigen können, und die Linie erfährt ein einziges Wort. |
| dogwood-credit | Der Planer fragt: *jedes Beispieldatum liegt nach dem 12.* Das erste Profil überspringt Zeilen, die es nicht lesen kann; der **Torwächter lehnt ab**. Das zweite wird angenommen: 5 von 5 Holdout-Fällen. | Die Regeln der Fabrik schlagen bestandene Tests. Die offene Frage merken. |

**3. In einen Lauf hineinschauen.** Die Lauf-ID von birch anklicken. Die offene Frage zeigen, die Urteile des
Prüfdienstes (Anzahlen und Tags, sonst nichts) und das Gesprächsprotokoll: jede Anweisung, jeder Werkzeugaufruf und
jedes Ergebnis, das der Entwickler gesehen hat, das Profil selbst nur als Hash.

**open in Aspire** anklicken. Im Wasserfall `verif` in den Filter tippen: Der HTTP-Aufruf der Prüfstation setzt sich im
**Prüfdienst** fort (`A2AServer.SendMessage`, `verify birch-savings`, fünf Spans `case holdout`). Dazu sagen: Ein Trace
überquert zwei Dienste und zwei Teams, und die Holdout-Fälle erscheinen nur mit ihren Tags.

**4. Der Feldlauf.** **Verifier** öffnen und **Run the field set** drücken.

> **Minor** birch-savings · year-end-footer: refused: line 7: 'Endsaldo' is not a date in dd.MM.yyyy
> **Severe** dogwood-credit · early-june: transactions[0].date: expected 2027-06-01, got 2027-01-06

Dazu sagen: birch lehnt eine Datei ab, weil die Bank eine Schlusssaldo-Zeile ergänzt hat. Laut, also leicht: Nichts
Falsches wurde importiert, und genau das hat uns die Regel des Torwächters eingebracht. dogwood ist der Fall, auf den
es ankommt. Sein Profil liest Datumsangaben „zuerst MM/dd, dann dd/MM, zur Sicherheit“. Jedes Beispiel und jede
Holdout-Datei stammte aus der zweiten Monatshälfte, wo nur eine Lesart gültig ist. Am 1. Juni bucht es die Zahlung
still auf den 6. Januar.

![Die Seite des Prüfdienstes nach Akt 1: der gemeldete blinde Fleck und der schwere Durchschlupf, der durch ihn kam](images/verifier.png)

**Was ein Kunde sähe.** **Releases** öffnen, bei dogwood-credit *a statement of your own…* wählen und
`instruments/dogwood-credit/field/early-june.csv` hochladen. Jede Zahlung aus dem Juni landet in einem anderen Monat.

![Die Freigabe aus Akt 1 liest einen Auszug von Anfang Juni als Januar, März und September](images/releases-escape.png)

**5. Das Urteil.** **Verdict** öffnen.

> REJECTS a dark factory for this domain

Dazu sagen: Ein einziger stiller Durchschlupf genügt. Und man beachte, wessen Fehler es ist. Das Profil war falsch,
aber der **Holdout** hat es durchgelassen. Zwei Dinge haben uns gewarnt: die offene Frage des Planers und der blinde
Fleck, den der Prüfdienst selbst gemeldet hat. Niemand hat auf eines von beiden reagiert.

![Das Urteil nach Akt 1: REJECTS](images/verdict-rejects.png)

## Akt 2: das Messgerät reparieren, nicht das Produkt (etwa 5 Minuten)

**6. Das Prüfteam ergänzt den fehlenden Fall.** Niemand fasst das Profil, die Linie oder die Prompts an.

```bash
cp demo/holdout-fix/dogwood-credit/* instruments/dogwood-credit/holdout/
```

PowerShell: `Copy-Item demo/holdout-fix/dogwood-credit/* instruments/dogwood-credit/holdout/`

**Verifier** neu laden: Kalibrierung 100 %, 17 von 17, keine blinden Flecken. Der Prüfdienst hat die neue Datei bemerkt
und sich von selbst neu kalibriert.

**7. dogwood noch einmal laufen lassen.** Unter **Floor** neben dogwood-credit **Run** drücken.

> gatekeeper  refused: onBadRow is "skip" ...
> verifier    submission 1: rejected. 1 of 6 holdout cases failed; tags of the failed cases: dates.
> developer   round 1, rework: the verifier rejected it (dates)
> verifier    submission 2: accepted. All 6 holdout cases passed.

Beide Schleifen leuchten auf: *refused ×1* und *counts + tags ×1*. Dazu sagen: Der Fehler, der in Akt 1 durchgerutscht
ist, kommt jetzt nicht mehr am Prüfdienst vorbei. Die Linie hat ein Wort erfahren, „dates“, und das hat gereicht.

**8. Noch einmal das Urteil.** **Verdict** öffnen: *INCOMPLETE: run the field set*. Das Feldergebnis von dogwood gehört
zur alten Freigabe. Unter **Verifier** den Feldlauf starten, dann **Verdict** erneut öffnen:

> SUPPORTS a dark factory for this domain

![Das Urteil nach Akt 2: SUPPORTS](images/verdict-supports.png)

**Releases** öffnen und `early-june.csv` noch einmal hochladen: Die neue Freigabe bucht den Juni im Juni.

## Danach

Die Instrumente auf den Stand des Repositorys bringen und die Daten löschen:

```bash
git clean -f instruments
docker compose down -v
```

## Optional: das Messgerät beschädigen (2 Minuten)

Den Fall für den Monatsanfang von aster löschen:

```bash
rm instruments/aster-bank/holdout/early-month.*
```

PowerShell: `Remove-Item instruments/aster-bank/holdout/early-month.*`

**Verifier** zeigt jetzt 88 %, *refusing every submission*, und einen neuen blinden Fleck bei aster. aster laufen
lassen: Der Lauf stoppt beim Prüfdienst mit `not-calibrated`. Dazu sagen: Ein Messgerät mit Loch darf nicht
„angenommen“ sagen. Wiederherstellen mit `git checkout -- instruments`.

## Fragen, die kommen werden

**„Schummelt das Skript-Modell nicht? Es weiß doch, was es schreiben soll.“** Ja, absichtlich. Die Demo zeigt die
Mechanik der Fabrik und ihre Instrumente, und die hängen nicht davon ab, wie gut das Modell ist. Ob ein echtes Modell
ein SUPPORTS verdient, ist genau das Experiment, für das es dieses Repository gibt: `FACTORY_PROVIDER=OpenAI` in `.env`
setzen und dieselbe Demo laufen lassen.

**„Wer hätte das in einem normalen Team gefunden?“** Vielleicht jemand im Code-Review, der britische Datumsangaben
kennt. Vielleicht niemand, bis sich ein Kunde beschwert. Die Antwort der Dunkelfabrik ist nicht „ein Reviewer“, sondern
ein Testsatz, der jemandem gehört, kalibriert ist und mit jedem Durchschlupf besser wird.

**„Verdirbt man den Feldsatz nicht, wenn man ihn zweimal verwendet?“** In einer echten Fabrik schon: Ein Feldsatz wird
einmal verwendet und wandert dann in den Holdout. Einer Demo sieht man das nach.

**„Darf wirklich niemand das Produkt ansehen?“** Doch: Die Traces und die Laufprotokolle bewahren es auf, um die
Fabrik zu untersuchen. Was niemand tut, ist ein Profil von Hand zu korrigieren. Eine Korrektur von Hand macht die
nächste Bank nicht besser; eine Korrektur am Arbeitsauftrag, an den Prompts oder an den Tests macht jede Bank besser.
