# Round gates: explain your solution to unlock the next round

Date: 2026-12-09. Approved by Edward Farrow in conversation on the same day.

## Why

At the event on 2026-12-08 one team had AI solve all 23 puzzles in 7 minutes 20 seconds and could not explain its code. The scoreboard showed it level with a team that understood its solution. AI use stays allowed, but a team must understand what it submits. The gate makes that understanding the price of moving to the next round.

## Goals

- A team that finishes a round cannot start the next round until an organiser has heard it explain its solution.
- An organiser can see which teams are waiting and release one with a single action.
- A waiting team is told plainly what to do.

## Non-goals

- Undoing a cleared gate.
- Accounts for individual organisers.
- Letting an organiser skip a team past a puzzle it has not passed. Later puzzles build on earlier instructions, so a skip does not free a stuck team.

## Anti-goal

A team must never meet an unexplained refusal. Every place that tells a team what is next has to say "see an organiser" when the team is waiting at a gate.

## Design

**Gates.** The last puzzle of each of rounds 1 to 6 is a gate: 1.4, 2.4, 3.4, 4.4, 5.3 and 6.3. Round 7 has no gate, because nothing follows it.

**Rule.** The first puzzle of round N+1 is unlocked when the team has 80% or more on the last puzzle of round N and an organiser has cleared round N for that team. All other puzzles keep the current rule. The rule lives in `Participant.IsUnlocked`, which the challenge endpoint and `Progress` already use.

**Storage.** The team's document in the `participants` container gains the rounds an organiser has cleared, each with the time it was cleared. A document without the field means no rounds cleared.

**Scoring.** The score on a gate puzzle counts as soon as it is submitted. Only the next puzzle waits.

**Admin page.** `/admin` lists the teams waiting at a gate, oldest first, with the round and how long each has waited, and a "Clear gate" button that asks for confirmation. Below that it lists every team with its current puzzle and cleared rounds. The page refreshes every few seconds.

**Organiser login.** One key in configuration, `Admin:Key` (environment variable `Admin__Key`). The organiser types it once per browser, and the page sends it with each request. When no key is configured the admin page and its endpoints are off.

**What the team sees.**

- The team page shows "Round N done. Explain your solution to an organiser to unlock X.Y."
- Fetching the next round's first puzzle before the gate is cleared returns 403 with the same text. `hth` already prints the server's error text.
- The submission response for a gate puzzle says the team is waiting at a gate, and `hth` prints the message straight after the score.
- The scoreboard ladder keeps the team on the level it is waiting to start.

## Approaches considered

1. **Gate clear only (chosen).** A cleared-rounds list on the team, an admin page behind one configured key. Smallest change that meets the goals.
2. **A general "advance team" button.** Rejected: skipping a puzzle does not help a stuck team, because later puzzles need the earlier instructions.
3. **Azure sign-in for organisers.** Rejected for now: it needs Container App authentication set up and an account in the tenant for every helper, which is heavy for one evening.
4. **Unlock codes typed into `hth`.** Rejected: codes pass between teams.

Which puzzles are gates was also a choice. The last puzzle of every round was chosen over hand-picked puzzles because it is simpler to explain to teams.

## Left to the builder

- The shape of the admin endpoints and how the page stores and sends the key.
- How "waiting since" is worked out.
- Wording details and the styling of the admin page, in keeping with the existing team page.
- The in-memory repository needs the same behaviour as the Cosmos one.
