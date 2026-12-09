# ChristmasKataServer

Server for the LSCC Christmas kata, "Hack the Halls" (.NET 10 Web API). The kata spec is in [docs/spec.md](docs/spec.md), the HTTP contract is in [docs/api.md](docs/api.md), and the implementation plan is in `docs/superpowers/plans/`.

## What it does

Teams register, then fetch a puzzle script (a program that lights a Christmas tree of bulbs), run it with their own interpreter, and submit a 1200 x 1200 PNG of the result. The server samples the bulbs from the image, scores it against the expected tree, and keeps each team's best per puzzle. It also:

- serves a big-screen scoreboard at `/` with a live feed of submissions (server-sent events) and a live leaderboard that the host can hide on the big screen;
- serves a page for each team at `/team` showing its next puzzle, its status and best score on every puzzle, and how to make a light show;
- unlocks light shows for teams that get full marks on Santa (7.1), and plays the latest show per team on the scoreboard.

## Run locally

```bash
cd ChristmasKataServer
dotnet run --project WebAPI --launch-profile http
```

`appsettings.Development.json` selects the in-memory store, so this needs no other setup. Data is lost when the process stops. Open `http://localhost:5289/` for the scoreboard, `http://localhost:5289/team` for the team page, and see [docs/api.md](docs/api.md) for the API.

Tests: `dotnet test` in `ChristmasKataServer/`.

Two groups of tests need something installed, so `dotnet test` skips them. Run each from `ChristmasKataServer/` before an event:

```bash
# The admin and team pages in a real browser. Needs Chrome or Edge (set CHROME_PATH if it is somewhere unusual).
dotnet test -- NUnit.Where="class == Tests.Api.BrowserPageTests"

# The Cosmos stores. Needs a Cosmos emulator on localhost:8081.
dotnet test -- NUnit.Where="class == Tests.Service.CosmosIntegrationTests"
```

## Configuration

Any key can be set in `appsettings*.json`, user secrets, or an environment variable. Use `__` for `:` in environment variable names.

| Key | Env var | Purpose |
| --- | --- | --- |
| `Storage:Provider` | `Storage__Provider` | `Cosmos` (default) or `InMemory` |
| `accountEndpoint` | `accountEndpoint` | Cosmos account endpoint (Cosmos only) |
| `accountKey` | `accountKey` | Cosmos account key (Cosmos only, secret) |
| `Admin:Key` | `Admin__Key` | Organiser key for `/admin` (secret). Use a long random value of at least 20 characters. Admin is off when it is unset or shorter |

Never commit a real Cosmos key or organiser key.

Cosmos data lives in database `ChristmasKataServer`, in containers `participants`, `challenges` and `feed`. The server creates them if missing.

## Docker

Build from the solution folder (`ChristmasKataServer/ChristmasKataServer/`), then run. The image listens on port 8080 and uses `SkiaSharp.NativeAssets.Linux.NoDependencies`, so it needs no extra system packages.

```bash
docker build -f WebAPI/Dockerfile -t hack-the-halls .
docker run --rm -p 8080:8080 \
  -e Storage__Provider=InMemory \
  hack-the-halls
```

For Cosmos, replace `Storage__Provider` with `-e accountEndpoint=... -e accountKey=...`.

## Pre-event checklist

- [ ] Empty the Cosmos `participants`, `challenges` and `feed` containers (database `ChristmasKataServer`), so dry-run teams, scores, audit records, scoreboard tiles and "first" announcements are gone.
- [ ] Re-copy the harness art after any change to the pixel-art pass:
  - `christmas-2025/internal/viewer/static/tree.js` to `ChristmasKataServer/WebAPI/wwwroot/tree.js`
  - everything in `christmas-2025/internal/art/assets/` to `ChristmasKataServer/WebAPI/wwwroot/art/`

  The two are byte-identical at the time of writing. Check with `diff` before the event.
- [ ] Set `Admin__Key` on the container app (at least 20 characters), and check that `/admin` opens with it.
- [ ] Publish the `hth` release that prints the round gate message, and point teams at it.
- [ ] Run the dry run: register a team, get full marks on a puzzle, check it appears on the scoreboard, then restart the server and check nothing replays. Check that "Hide leaderboard" and "Show leaderboard" on the scoreboard hide and bring back the standings.
- [ ] Empty all three containers again after the dry run.

## Resetting between events

Organisers reset the server by hand, in this order:

1. In the Azure portal, open the Cosmos account's Data Explorer and delete the `participants`, `challenges` and `feed` containers in database `ChristmasKataServer`. This removes every team, secret, score and light show, the audit record of every challenge and submission, and the scoreboard tiles and "first" announcements. Export them first if you want to keep the results.
2. Restart the container app (Container App, Revisions and replicas, Restart; or `az containerapp revision restart`). The server caches the leaderboard in memory and only creates containers at startup, so without a restart it serves errors and old standings. On start it recreates the empty containers.

Open scoreboard pages reconnect by themselves after the restart. Teams from the old event must register again, so players need a fresh `hth login <team>`.

## Round gates

The last puzzle of each of rounds 1 to 6 is a gate: 1.4, 2.4, 3.4, 4.4, 5.3 and 6.3. A team that passes a gate puzzle keeps its score, but the next round stays locked until the team has explained its solution to an organiser. AI tools are allowed; the gate checks that a team understands what it submitted.

The team page and `hth` both tell a waiting team to see an organiser. To release a team:

1. Open `/admin` and type the organiser key. The tab remembers it until it is closed. Do not type the key on a team's laptop.
2. "Waiting at gate" lists the teams to see, longest wait first.
3. Hear the team out, then press "Clear gate" for that team and confirm.

A cleared gate cannot be undone from the page. The time a team reached each gate and the time it was cleared are kept in `Gates` on the team's document in `participants`.

A team whose scores were stored before gates existed is listed with no wait time, and waits only at the gate in front of its next puzzle. The pre-event reset removes such teams.

Teams need the `hth` release that prints the gate message after a submission. With an older `hth` they see the message on the team page and when they try the next round.

With no `Admin__Key` set, or one shorter than 20 characters, `/admin` answers 404 and no gate can be cleared, so teams stop at the end of round 1.

## Running more than one instance

Nothing a player or the big screen sees is held in one instance's memory. Scores, challenges, scoreboard tiles and "first" announcements are in Cosmos, and each instance reads new feed events from Cosmos about once a second, so a tile can reach a scoreboard up to 2 seconds after the submission. A deploy mid-event loses no scores, challenges, tiles or firsts. Open scoreboards reconnect by themselves, and a request in flight on the old instance may fail and need a rerun.

To run two instances:

```bash
az containerapp update --name ca-hack-the-halls --resource-group rg-hack-the-halls --min-replicas 2 --max-replicas 2
```

Rate limits are counted per instance, so with two instances a team can get up to double the allowance.

## Auditing an event

Each document in the `challenges` container is one issued challenge: the script sent to the team, the expected answer, and every submission attempt with its time, outcome and the answer submitted. `secondsAfterIssue` is the time from fetch to submission. Attempt outcomes are `scored`, `expired`, `duplicate`, `invalid-image` and `error`. An `error` attempt means the score could not be saved; the challenge was then freed, so the team could submit to it again.

These are not recorded: fetches refused with 403 or 429, uploads over 1 MiB, and submissions to an unknown challenge or another team's.

Run these in the Data Explorer against `challenges`, one at a time.

Every attempt, with timing:

```sql
SELECT c.teamName, c.puzzle, c.issuedAt, a.at, a.secondsAfterIssue, a.outcome, a.correct, a.bulbCount, a.points
FROM c JOIN a IN c.attempts
```

Attempts that did not get full marks:

```sql
SELECT c.teamName, c.puzzle, a.at, a.outcome, a.correct, a.bulbCount
FROM c JOIN a IN c.attempts
WHERE a.outcome != "scored" OR a.correct < a.bulbCount
```

Challenges fetched and never submitted (the team's program failed or timed out):

```sql
SELECT c.teamName, c.puzzle, c.issuedAt FROM c WHERE ARRAY_LENGTH(c.attempts) = 0
```

One team's history on one puzzle, with the script and both answers:

```sql
SELECT c.issuedAt, c.script, c.expected, c.attempts
FROM c WHERE c.teamName = "team-07" AND c.puzzle = "2.2"
```

Taken but never scored:

```sql
SELECT c.id, c.teamName, c.puzzle FROM c
WHERE c.taken AND NOT EXISTS (SELECT VALUE a FROM a IN c.attempts WHERE a.outcome = "scored")
```

A row from the last query means one of two things: the server stopped part-way through a submission, or the score was saved and the audit write then failed. Check the team's best score in `participants` to tell them apart.

## Behaviour worth knowing

- A challenge lasts 5 minutes and takes one submission. A submission whose PNG is rejected (400 or 413) does not use up the challenge, so the team can retry. After expiry the challenge answers 410.
- Rate limits are per team, per 5 minutes: 30 challenge requests, 30 submissions, 10 show uploads. Beyond that the server returns 429.
- Light shows unlock on full marks on 7.1.
- Scores stay live for the whole event. Near the end the host presses "Hide leaderboard" on the scoreboard, which hides the standings on that screen only, and presses "Show leaderboard" at prize-giving. `/leaderboard` itself is public and always live; teams are not told about it.
