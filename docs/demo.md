# Demo: a dark factory, in two acts

**English** · [Deutsch](demo.de.md)

A walkthrough of about fifteen minutes for an audience. It needs Docker and nothing else, and because the agents run
on a scripted model it behaves the same way every time.

The story: the factory onboards three banks, and all three ship. Then the field run finds that one of them silently
books payments on the wrong day. The fix is not a patch to the profile but a missing test case, and once the verifier
team adds it, the same line, unchanged, gets the bank right.

```mermaid
flowchart LR
    subgraph act1["Act 1: a factory that looks fine"]
        a1["aster, birch, dogwood<br/>all released"] --> f1["field run:<br/>a severe escape"]
        f1 --> r1(["REJECTS"])
    end
    subgraph act2["Act 2: fix the gauge, not the product"]
        t2["the verifier team adds<br/>the missing test case"] --> d2["dogwood again:<br/>rejected, tag 'dates', fixed"]
        d2 --> f2["field run: clean"]
        f2 --> s2(["SUPPORTS"])
    end
    r1 --> t2
```

## Before the audience arrives

From the repository folder. The first build takes a few minutes, so do it beforehand.

```bash
docker compose down -v          # a clean slate: no runs, no releases
docker compose up --build -d
```

Open http://localhost:8080 (the control room) and http://localhost:18888 (the Aspire dashboard) side by side.

## Act 1: a factory that looks fine (about 8 minutes)

**1. The gauge first.** Open **Verifier**.

> Calibration 94%: 16 of 17 mutants caught. Blind spots: dogwood-credit: lenient date order.

Say: before the verifier judges anything, it runs copies of a correct profile with one plausible mistake each, and
checks that its hidden tests catch them. Below 90% it refuses everything. It catches all but one, and it tells us which
one. Remember that line.

**2. Run the line.** Open **Floor** and press **Run all work orders**. Each bank takes about ten seconds. Point at the
stations as they light up: the dark middle is where no person works.

| Bank | What happens | The point |
|---|---|---|
| aster-bank | The developer names a column that does not exist and says it is done anyway. Dev tests: 0 of 2 samples pass. The *samples fail* loop lights up. | Trust the gate, not the model. |
| birch-savings | The planner asks an open question: *no sample amount reaches a thousand*. The profile passes the samples; the verifier rejects it: 1 of 5 cases failed, tag `thousands`. The *counts + tags* loop lights up. Second version accepted. | The holdout catches what the samples cannot show, and the line learns one word. |
| dogwood-credit | The planner asks: *every sample date is after the 12th*. The first profile skips rows it cannot read; the **gatekeeper refuses it**. The second is accepted: 5 of 5 holdout cases. | Factory rules beat passing tests. Remember the open question. |

**3. Look inside a run.** Click birch's run id. Show the open question, the verifier's verdicts (counts and tags,
nothing else), and the transcript: every instruction, tool call and result the developer saw, with the profile itself
shown only as a hash.

Click **open in Aspire**. In the waterfall, type `verif` in the filter: the verifier station's HTTP call continues into
the **verifier** service (`A2AServer.SendMessage`, `verify birch-savings`, five `case holdout` spans). Say: one trace
crosses two services and two teams, and the holdout cases appear by their tags only.

**4. The field run.** Open **Verifier** and press **Run the field set**.

> **Minor** birch-savings · year-end-footer: refused: line 7: 'Endsaldo' is not a date in dd.MM.yyyy
> **Severe** dogwood-credit · early-june: transactions[0].date: expected 2027-06-01, got 2027-01-06

Say: birch refuses a file because the bank added a closing-balance line. Loud, so minor: nothing wrong was imported,
and that is what the gatekeeper's rule bought us. Dogwood is the one that matters. Its profile reads dates "MM/dd
first, then dd/MM, to be safe". Every sample and every holdout file was from the second half of a month, where only
one reading is valid. On 1 June it silently books the payment on 6 January.

![The verifier page after act 1: the blind spot it reported, and the severe escape that came through it](images/verifier.png)

**What a customer would see.** Open **Releases** and, under dogwood-credit, choose *a statement of your own…* and pick
`instruments/dogwood-credit/field/early-june.csv`. Every June payment lands in another month.

![Act 1's release importing an early-June statement into January, March and September](images/releases-escape.png)

**5. The verdict.** Open **Verdict**.

> REJECTS a dark factory for this domain

Say: one silent escape is enough. And notice whose fault it is. The profile was wrong, but the **holdout** let it
through. Two things warned us: the planner's open question, and the verifier's own blind spot. Nobody acted on either.

![The verdict after act 1: REJECTS](images/verdict-rejects.png)

## Act 2: fix the gauge, not the product (about 5 minutes)

**6. The verifier team adds the missing case.** Nobody touches the profile, the line or the prompts.

```bash
cp demo/holdout-fix/dogwood-credit/* instruments/dogwood-credit/holdout/
```

PowerShell: `Copy-Item demo/holdout-fix/dogwood-credit/* instruments/dogwood-credit/holdout/`

Refresh **Verifier**: calibration 100%, 17 of 17, no blind spots. The verifier noticed the new file and calibrated
again by itself.

**7. Run dogwood again.** On **Floor**, press **Run** next to dogwood-credit.

> gatekeeper  refused: onBadRow is "skip" ...
> verifier    submission 1: rejected. 1 of 6 holdout cases failed; tags of the failed cases: dates.
> developer   round 1, rework: the verifier rejected it (dates)
> verifier    submission 2: accepted. All 6 holdout cases passed.

Both loops light up: *refused ×1* and *counts + tags ×1*. Say: the mistake that escaped in act 1 can no longer get
past the verifier. The line learned one word, "dates", and that was enough.

**8. The verdict again.** Open **Verdict**: *INCOMPLETE: run the field set*. Dogwood's field result belongs to the old
release. Run the field set on **Verifier**, then open **Verdict** again:

> SUPPORTS a dark factory for this domain

![The verdict after act 2: SUPPORTS](images/verdict-supports.png)

Open **Releases** and upload `early-june.csv` again: the new release books June in June.

## Afterwards

Put the instruments back as the repository has them, and clear the data:

```bash
git clean -f instruments
docker compose down -v
```

## Optional: break the gauge (2 minutes)

Delete aster's early-month case:

```bash
rm instruments/aster-bank/holdout/early-month.*
```

PowerShell: `Remove-Item instruments/aster-bank/holdout/early-month.*`

**Verifier** now shows 88%, *refusing every submission*, and a new blind spot for aster. Run aster: it stops at the
verifier with `not-calibrated`. Say: a gauge with a hole in it does not get to say "accepted". Restore with
`git checkout -- instruments`.

## Questions you will be asked

**"Isn't the scripted model cheating? It knows what to write."** Yes, on purpose. The demo shows the factory's
machinery and its instruments, which do not depend on how good the model is. Whether a real model earns a SUPPORTS
verdict is the experiment this repository exists for: set `FACTORY_PROVIDER=OpenAI` in `.env` and run the same demo.

**"Who would have caught this in a normal team?"** Perhaps a reviewer who knows UK dates. Perhaps nobody, until a
customer complained. The dark factory's answer is not "a reviewer" but a test set that someone owns, that is
calibrated, and that gets better every time something escapes.

**"Doesn't running the field set twice spoil it?"** In a real factory, yes: a field set is used once, then retired into
the holdout. A demo can be forgiven.

**"Can people really never look at the product?"** They can: the traces and the run records keep it, for diagnosing the
factory. What they never do is fix a profile by hand. A fix by hand would make the next bank no better; a fix to the work order,
the prompts or the tests makes every bank better.
