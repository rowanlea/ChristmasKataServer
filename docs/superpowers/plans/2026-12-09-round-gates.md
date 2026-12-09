# Round Gates Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A team that finishes a round cannot start the next one until an organiser clears its gate from an admin page.

**Architecture:** The gate is state on the team (`Participant.Gates`) and one extra condition in `Participant.IsUnlocked`, so the challenge endpoint and `Progress` pick it up without knowing about gates. Organisers act through two admin endpoints behind a configured key, served to a Razor page at `/admin`. Teams are told through one sentence, built in one place and sent in the 403 body, the submission response and `/progress`.

**Tech Stack:** .NET 10 minimal API and Razor Pages, Newtonsoft (Cosmos documents), NUnit with `WebApplicationFactory`, plain JavaScript modules, Go (`hth` harness in `../christmas-2025`).

**Spec:** `docs/superpowers/specs/2026-12-09-round-gates-design.md`

## Global Constraints

- Gates are the last puzzle of rounds 1 to 6: 1.4, 2.4, 3.4, 4.4, 5.3, 6.3. Round 7 has no gate.
- The pass mark stays `Points.PassPercent` (80). Never write 80 as a literal.
- The score on a gate puzzle counts when submitted. Only the next puzzle waits.
- Team-facing sentence, exactly: `Round {N} done. Explain your solution to an organiser to unlock {X.Y}.` It is built only by `Gates.Notice`.
- Configuration key `Admin:Key` (environment variable `Admin__Key`). When it is empty or missing, `/admin` and every `/admin/...` endpoint answer 404.
- No undo of a cleared gate, no organiser accounts, no skipping a puzzle a team has not passed.
- A team must never meet an unexplained refusal.
- All paths below are relative to `ChristmasKataServer/` unless they start with `../christmas-2025/`.
- Tests: `dotnet test` in `ChristmasKataServer/`. Harness tests: `go test ./...` in `../christmas-2025/`.

## Review Focus

1. A team passed a gate puzzle before this change was deployed, so it has no gate entry: it is listed as waiting with no wait time, and can be cleared. (Task 1, Task 4)
2. Two organisers press "Clear gate" for the same team, or one double-clicks: the second request answers 409 and changes nothing. (Task 4)
3. A clear request for an unknown team, a team that is not waiting, round 7, round 0 or a round that is not a number: 404 or 409, no state change. (Task 4)
4. A team improves its gate puzzle score while waiting, or after the gate is cleared: the time it reached the gate does not move and a cleared gate stays cleared. (Task 1)
5. A wrong or missing admin key gets 401 with no team data in the body, and team credentials do not open admin endpoints. (Task 4)

---

### Task 1: Gate rule on the team

**Files:**
- Create: `ChristmasKataServer/WebAPI/Service/Gates.cs`
- Modify: `ChristmasKataServer/WebAPI/Model/Participant.cs`
- Test: `ChristmasKataServer/Tests/Service/ParticipantTests.cs`, new `ChristmasKataServer/Tests/Service/GatesTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record Gate(DateTimeOffset? ReachedAt, DateTimeOffset? ClearedAt);`
  - `public Dictionary<string, Gate> Gates { get; set; } = new();` on `Participant`, keyed by round number as a string (`"1"`).
  - `public sealed record ScoreUpdate(int BestPoints, Puzzle? Unlocked, string? Notice);`
  - `public ScoreUpdate RecordScore(Puzzle puzzle, int correct, DateTimeOffset now)`
  - `public int? WaitingAtGate { get; }` on `Participant`, marked `[JsonIgnore]`: the lowest round from 1 to 6 whose last puzzle is passed and whose gate has no `ClearedAt`.
  - `public bool ClearGate(int round, DateTimeOffset now)`: sets `ClearedAt` and returns true only when `WaitingAtGate == round`.
  - `public static class Gates` with `bool IsGate(Puzzle puzzle)`, `Puzzle? After(int round)` (first puzzle of the next round, null for round 7 and for rounds that do not exist) and `string Notice(int round)`.

- [ ] **Step 1: Write the failing tests**

`GatesTests.cs`:

```csharp
[TestCase("1.4", true)] [TestCase("2.4", true)] [TestCase("3.4", true)]
[TestCase("4.4", true)] [TestCase("5.3", true)] [TestCase("6.3", true)]
[TestCase("1.1", false)] [TestCase("5.2", false)] [TestCase("7.1", false)]
public void IsGate_is_the_last_puzzle_of_rounds_1_to_6(string id, bool expected) =>
    Assert.That(Gates.IsGate(PuzzleCatalogue.Find(id)!), Is.EqualTo(expected));

[Test]
public void Notice_names_the_round_and_the_next_puzzle() =>
    Assert.That(Gates.Notice(1), Is.EqualTo("Round 1 done. Explain your solution to an organiser to unlock 2.1."));

[TestCase(0)] [TestCase(7)] [TestCase(8)]
public void After_is_null_outside_rounds_1_to_6(int round) => Assert.That(Gates.After(round), Is.Null);
```

Add to `ParticipantTests.cs` (`T0` is any fixed `DateTimeOffset`; `PassRound1(p, at)` records 136 on 1.1 to 1.4 at `at`). Update the existing `RecordScore` calls in this file to pass `T0`.

```csharp
[Test]
public void Next_round_stays_locked_until_the_gate_is_cleared()
{
    var p = New();
    PassRound1(p, T0);
    Assert.That(p.IsUnlocked(P("2.1")), Is.False);
    Assert.That(p.WaitingAtGate, Is.EqualTo(1));
    Assert.That(p.Gates["1"].ReachedAt, Is.EqualTo(T0));

    Assert.That(p.ClearGate(1, T0.AddMinutes(3)), Is.True);

    Assert.That(p.IsUnlocked(P("2.1")), Is.True);
    Assert.That(p.WaitingAtGate, Is.Null);
}

[Test]
public void Passing_a_gate_puzzle_reports_a_notice_and_no_unlock()
{
    var p = New();
    foreach (var id in new[] { "1.1", "1.2", "1.3" }) p.RecordScore(P(id), 136, T0);
    var update = p.RecordScore(P("1.4"), 120, T0);
    Assert.That(update.Unlocked, Is.Null);
    Assert.That(update.Notice, Is.EqualTo(Gates.Notice(1)));
    Assert.That(p.BestCorrect["1.4"], Is.EqualTo(120));
}

[Test]
public void A_better_score_while_waiting_keeps_the_time_reached_and_repeats_the_notice()
{
    var p = New();
    PassRound1(p, T0);
    var update = p.RecordScore(P("1.4"), 136, T0.AddMinutes(5));
    Assert.That(p.Gates["1"].ReachedAt, Is.EqualTo(T0));
    Assert.That(update.Notice, Is.EqualTo(Gates.Notice(1)));
}

[Test]
public void A_cleared_gate_stays_cleared_when_the_gate_puzzle_is_scored_again()
{
    var p = New();
    PassRound1(p, T0);
    p.ClearGate(1, T0);
    var update = p.RecordScore(P("1.4"), 136, T0.AddMinutes(1));
    Assert.That(p.IsUnlocked(P("2.1")), Is.True);
    Assert.That(update.Notice, Is.Null);
}

[Test]
public void ClearGate_refuses_a_round_the_team_is_not_waiting_at()
{
    var p = New();
    Assert.That(p.ClearGate(1, T0), Is.False);
    PassRound1(p, T0);
    Assert.That(p.ClearGate(2, T0), Is.False);
    Assert.That(p.ClearGate(7, T0), Is.False);
    Assert.That(p.ClearGate(1, T0), Is.True);
    Assert.That(p.ClearGate(1, T0), Is.False);
}

[Test]
public void A_team_that_passed_before_gates_existed_is_waiting_with_no_time_and_can_be_cleared()
{
    var p = New();
    foreach (var id in new[] { "1.1", "1.2", "1.3", "1.4" }) p.BestCorrect[id] = 136;
    Assert.That(p.WaitingAtGate, Is.EqualTo(1));
    Assert.That(p.IsUnlocked(P("2.1")), Is.False);
    Assert.That(p.ClearGate(1, T0), Is.True);
    Assert.That(p.Gates["1"].ReachedAt, Is.Null);
}

[Test]
public void Puzzles_inside_a_round_and_Santa_keep_the_old_rule()
{
    var p = New();
    p.RecordScore(P("1.1"), 120, T0);
    Assert.That(p.IsUnlocked(P("1.2")), Is.True);
    Assert.That(p.RecordScore(P("1.1"), 136, T0).Notice, Is.Null);
}
```

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test --filter "FullyQualifiedName~GatesTests|FullyQualifiedName~ParticipantTests"`
Expected: build errors for `Gates`, `Gate`, `WaitingAtGate`, `ClearGate` and the three-argument `RecordScore`.

- [ ] **Step 3: Implement `Gates` in `WebAPI/Service/Gates.cs`**

`IsGate` is true when the puzzle is the last in its round and `After(puzzle.Round)` is not null. All three members derive from `PuzzleCatalogue.All`; no round numbers or puzzle ids are written out.

- [ ] **Step 4: Implement the `Participant` changes**

`IsUnlocked(p)`: the existing rule, and when the previous puzzle is in an earlier round, also `Gates[previous.Round].ClearedAt` is set. `RecordScore`: when the score passes a gate puzzle, create the gate entry with `ReachedAt = now` if there is none; `Unlocked` is null for a gate puzzle; `Notice` is `Gates.Notice(round)` whenever the score passes a gate puzzle whose gate is not cleared, else null.

- [ ] **Step 5: Run to verify pass**

Run: `dotnet test --filter "FullyQualifiedName~GatesTests|FullyQualifiedName~ParticipantTests"`
Expected: PASS once the callers of `RecordScore` compile. If other files block the build, do Task 2 Step 3 first and run both tasks' tests together.

- [ ] **Step 6: Commit**

`git commit -m "feat: lock the next round behind a gate on the team"`

---

### Task 2: Repositories store and clear gates

**Files:**
- Modify: `WebAPI/Abstractions/IParticipantRepository.cs`, `WebAPI/Service/ParticipantRepository.cs`, `WebAPI/Service/CosmosParticipantRepository.cs`
- Modify: `Tests/Api/SpyRepository.cs`, `Tests/Api/KataApiFactory.cs`
- Test: `Tests/Service/InMemoryRepositoryTests.cs`, `Tests/Service/CosmosIntegrationTests.cs`

**Interfaces:**
- Consumes: `Participant.RecordScore(puzzle, correct, now)`, `Participant.ClearGate(round, now)`, `Participant.Gates` from Task 1.
- Produces:
  - Both repositories take a `TimeProvider` in the constructor (`ParticipantRepository(TimeProvider time)`, `CosmosParticipantRepository(ICosmosDbClient client, TimeProvider time)`) and pass `time.GetUtcNow()` to the model. `RecordScore`'s signature on the interface does not change.
  - `Task<bool> ClearGate(string teamName, int round);` on `IParticipantRepository`: false for an unknown team or a team not waiting at that round.
  - `GetScores()` also returns `Gates`. Update its doc comment: "its id, team name, best scores and gates".
  - `KataApiFactory.UnlockThrough(team, puzzleId)` clears every gate it passes on the way, so existing tests that unlock across rounds keep working.

- [ ] **Step 1: Write the failing tests**

In `InMemoryRepositoryTests.cs` (construct the repository with a `FakeTimeProvider`, as `KataApiFactory` does):

```csharp
[Test]
public async Task ClearGate_unlocks_the_next_round_once()
{
    // register "t", record 136 on 1.1 to 1.4
    Assert.That(await repository.ClearGate("t", 1), Is.True);
    Assert.That((await repository.GetParticipantBy("t"))!.IsUnlocked(P("2.1")), Is.True);
    Assert.That(await repository.ClearGate("t", 1), Is.False);
}

[Test]
public async Task ClearGate_is_false_for_an_unknown_team() =>
    Assert.That(await repository.ClearGate("nobody", 1), Is.False);

[Test]
public async Task GetScores_carries_gates_and_no_secret()
{
    // register "t", record 136 on 1.1 to 1.4
    var team = (await repository.GetScores()).Single();
    Assert.That(team.WaitingAtGate, Is.EqualTo(1));
    Assert.That(team.UserSecret, Is.Empty);
}

[Test]
public async Task A_snapshot_does_not_share_gates_with_the_stored_team()
{
    // register "t", record 136 on 1.1 to 1.4
    var snapshot = (await repository.GetParticipantBy("t"))!;
    snapshot.ClearGate(1, DateTimeOffset.UtcNow);
    Assert.That((await repository.GetParticipantBy("t"))!.WaitingAtGate, Is.EqualTo(1));
}
```

In `CosmosIntegrationTests.cs`, following the existing tests' setup and skip rules: record 136 on 1.1 to 1.4, `ClearGate(team, 1)`, read the team back, assert `Gates["1"].ClearedAt` is set, `IsUnlocked(2.1)` is true, and `GetScores()` returns the gate.

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test --filter "FullyQualifiedName~InMemoryRepositoryTests"`
Expected: build errors for `ClearGate` and the new constructor.

- [ ] **Step 3: Implement**

In-memory: `ClearGate` under the team's existing lock; `Copy` also copies `Gates`; `GetScores` includes `Gates`. Cosmos: `ClearGate` through the existing `ReadModifyReplace`, returning false when `GetParticipantBy` finds no team; `GetScores` query becomes `SELECT c.id, c.teamName, c.BestCorrect, c.Gates FROM c`. `SpyRepository` forwards `ClearGate`. Update every constructor call and the DI registrations that the compiler reports.

- [ ] **Step 4: Run the whole suite**

Run: `dotnet test`
Expected: PASS. Any test that crossed a round boundary through the HTTP API and now gets 403 is fixed by using `UnlockThrough`, not by weakening the gate.

- [ ] **Step 5: Commit**

`git commit -m "feat: repositories record and clear round gates"`

---

### Task 3: Teams are told they are at a gate

**Files:**
- Modify: `WebAPI/API/KataEndpoints.cs`, `WebAPI/API/Progress.cs`, `docs/api.md`
- Test: `Tests/Api/KataApiTests.cs`, `Tests/Service/ProgressTests.cs`

**Interfaces:**
- Consumes: `ScoreUpdate.Notice`, `Participant.WaitingAtGate`, `Gates.Notice`, `Gates.After`.
- Produces:
  - Submission response gains `notice` (string or null) beside `unlocked`.
  - `TeamProgress(string TeamName, string Next, bool ShowsUnlocked, List<PuzzleProgress> Puzzles, string? Notice)`; JSON property `notice`.
  - `POST /puzzles/{id}/challenges` for the first puzzle of a round whose gate is not cleared, when the previous puzzle is passed: 403 with `error` equal to `Gates.Notice(round)`. The existing "reach 80% on X first" text stays for every other locked puzzle.

- [ ] **Step 1: Write the failing tests**

`KataApiTests.cs` (use `_factory.Spy` or the repository to record scores directly where a real submission is not the point):

```csharp
[Test]
public async Task Passing_a_gate_puzzle_scores_and_returns_the_notice()
{
    // unlock through 1.3, KnownAnswerIsTree16Cycle(), issue 1.4, submit the matching fixture PNG
    Assert.That(body.GetProperty("points").GetInt32(), Is.EqualTo(100));
    Assert.That(body.GetProperty("unlocked").ValueKind, Is.EqualTo(JsonValueKind.Null));
    Assert.That(body.GetProperty("notice").GetString(),
        Is.EqualTo("Round 1 done. Explain your solution to an organiser to unlock 2.1."));
}

[Test]
public async Task Fetching_the_next_round_before_the_gate_is_cleared_is_403_with_the_notice()
{
    // record 136 on 1.1 to 1.4 through the repository
    var response = await _team.PostAsync("/puzzles/2.1/challenges", null);
    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    Assert.That((await Json(response)).GetProperty("error").GetString(),
        Is.EqualTo("Round 1 done. Explain your solution to an organiser to unlock 2.1."));
}

[Test]
public async Task Fetching_the_next_round_after_the_gate_is_cleared_is_201()
{
    // record 136 on 1.1 to 1.4, repository.ClearGate("team-07", 1)
    await Issue(_team, "2.1");
}

[Test]
public async Task A_locked_puzzle_inside_a_round_keeps_the_pass_mark_message()
{
    var response = await _team.PostAsync("/puzzles/1.2/challenges", null);
    Assert.That((await Json(response)).GetProperty("error").GetString(), Does.Contain("on 1.1 first"));
}

[Test]
public async Task A_submission_inside_a_round_has_a_null_notice() { /* 1.1 full marks: notice is null, unlocked is "1.2" */ }
```

`ProgressTests.cs`:

```csharp
[Test]
public void A_team_waiting_at_a_gate_has_the_notice_and_the_next_round_locked()
{
    var progress = Progress.Build(/* team with 136 on 1.1 to 1.4, gate not cleared */);
    Assert.That(progress.Notice, Is.EqualTo(Gates.Notice(1)));
    Assert.That(progress.Next, Is.EqualTo("2.1"));
    Assert.That(progress.Puzzles.Single(p => p.Id == "2.1").Status, Is.EqualTo("locked"));
}

[Test]
public void A_team_not_at_a_gate_has_no_notice() { /* fresh team, and a team whose gate 1 is cleared: Notice is null */ }
```

`Tests/Service/LadderTests.cs`: `A_team_waiting_at_a_gate_sits_on_the_level_it_is_waiting_to_start`: a team with 136 on 1.1 to 1.4 and no cleared gate is on rung `2.1`. This pins the spec's scoreboard rule; `Ladder` needs no change.

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test --filter "FullyQualifiedName~KataApiTests|FullyQualifiedName~ProgressTests"`
Expected: FAIL on the missing `notice` and the old 403 text.

- [ ] **Step 3: Implement**

Challenge endpoint: when the puzzle is locked, the previous puzzle is passed and `participant.WaitingAtGate == previous.Round`, answer with `Gates.Notice`; otherwise the existing message. Submission response adds `notice = update.Notice`. `Progress.Build` sets `Notice` from `WaitingAtGate`.

- [ ] **Step 4: Document in `docs/api.md`**

Add `notice` to the submission and `/progress` responses and the gate 403 to the challenge endpoint, each with the exact sentence.

- [ ] **Step 5: Run the whole suite**

Run: `dotnet test`
Expected: PASS.

- [ ] **Step 6: Commit**

`git commit -m "feat: tell teams when they are waiting at a round gate"`

---

### Task 4: Admin endpoints behind the organiser key

**Files:**
- Create: `WebAPI/API/AdminEndpoints.cs`
- Modify: `WebAPI/Program.cs` (one `app.MapAdminEndpoints();` line), `Tests/Api/KataApiFactory.cs`, `docs/api.md`, `README.md`
- Test: new `Tests/Api/AdminApiTests.cs`

**Interfaces:**
- Consumes: `IParticipantRepository.GetScores()`, `ClearGate(team, round)`, `Participant.WaitingAtGate`, `Gates.After`, `Feed.PublishTeamsChanged()`, `Progress.Build`.
- Produces:
  - Header `X-Admin-Key`. Both endpoints carry `SkipTeamValidationAttribute` and an endpoint filter: 404 when `Admin:Key` is empty or missing, 401 `{ "error": "Invalid admin key" }` when the header is missing or wrong. Compare with `CryptographicOperations.FixedTimeEquals` over UTF-8 bytes.
  - `GET /admin/teams` returns 200:
    ```json
    { "waiting": [ { "teamName": "a", "round": 1, "next": "2.1", "waitingSince": "2026-12-10T19:05:00+00:00" } ],
      "teams":   [ { "teamName": "a", "current": "2.1", "clearedRounds": [] } ] }
    ```
    `waiting` is ordered by `waitingSince` ascending with null last, then by team name. `teams` is ordered by team name. `current` is `Progress.Build(team).Next`.
  - `POST /admin/teams/{teamName}/gates/{round:int}` returns 204 and publishes `TeamsChanged`; 404 `{ "error": "unknown team" }`; 409 `{ "error": "team is not waiting at this gate" }`.
  - `KataApiFactory.AdminKey` (`"test-admin-key"`), set as `Admin:Key` in its in-memory configuration, and `HttpClient Admin()` returning a client with the header. A second factory option or subclass runs with no key.

- [ ] **Step 1: Write the failing tests**

`AdminApiTests.cs`, one behaviour per test, with these assertions:

- `Teams_without_a_key_is_401`: no header gives 401; the body does not contain a registered team's name.
- `Teams_with_a_wrong_key_is_401`.
- `Team_credentials_do_not_open_admin`: a registered team's client (no `X-Admin-Key`) gives 401 on both endpoints.
- `Admin_is_404_when_no_key_is_configured`: both endpoints, with and without a header, including an empty `X-Admin-Key`.
- `Teams_lists_who_is_waiting_oldest_first`: teams `a` and `b` pass round 1, `b` two minutes earlier (advance `_factory.Time`); `waiting[0].teamName == "b"`, `round == 1`, `next == "2.1"`, `waitingSince` equals the time `b` passed.
- `A_team_with_no_time_reached_is_listed_last`: set `BestCorrect` for round 1 directly on a third team through the in-memory repository so it has no gate entry; it is in `waiting` with `waitingSince` null, after the others.
- `Teams_lists_every_team_with_current_puzzle_and_cleared_rounds`: a fresh team has `current == "1.1"` and `clearedRounds == []`; after a clear, `clearedRounds == [1]` and `current == "2.1"`.
- `Clear_unlocks_the_next_round`: 204, then the team's `POST /puzzles/2.1/challenges` is 201 and the team leaves `waiting`.
- `Clear_twice_is_409_the_second_time`, and the gate's `ClearedAt` is unchanged.
- `Clear_for_a_team_not_at_the_gate_is_409` with `[TestCase(1)]` (fresh team), `[TestCase(2)]` (waiting at 1), `[TestCase(7)]`, `[TestCase(0)]`; the team's progress is unchanged afterwards.
- `Clear_for_an_unknown_team_is_404`.
- `Clear_with_a_round_that_is_not_a_number_is_404` (`/admin/teams/a/gates/x`).
- `Clear_publishes_a_feed_event`: after a clear, the feed store holds one more `TeamsChanged`.

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test --filter "FullyQualifiedName~AdminApiTests"`
Expected: FAIL with 404 on every admin route.

- [ ] **Step 3: Implement `MapAdminEndpoints(this WebApplication app)` and register it in `Program.cs`**

The key is read from `IConfiguration` per request, so tests can run with and without it. `ClearGate` returning false is split into 404 and 409 by one `GetParticipantBy` lookup.

- [ ] **Step 4: Run the whole suite**

Run: `dotnet test`
Expected: PASS.

- [ ] **Step 5: Document**

`docs/api.md`: both endpoints, the header and every status. `README.md`: add `Admin:Key` / `Admin__Key` to the configuration table ("Organiser key for `/admin`. Use a long random value. Admin is off when unset"), a short "Round gates" section saying which puzzles are gates and how to clear one, and a pre-event checklist line: "Set `Admin__Key` on the container app and check `/admin` opens with it."

- [ ] **Step 6: Commit**

`git commit -m "feat: admin endpoints to list and clear round gates"`

---

### Task 5: Admin page and the team page notice

**Files:**
- Create: `WebAPI/Pages/Admin.cshtml`, `WebAPI/Pages/Admin.cshtml.cs`, `WebAPI/wwwroot/admin.js`, `WebAPI/wwwroot/admin.css`
- Modify: `WebAPI/wwwroot/team.js`
- Test: `Tests/Api/TeamPageTests.cs`, new `Tests/Api/AdminPageTests.cs`

**Interfaces:**
- Consumes: `GET /admin/teams`, `POST /admin/teams/{teamName}/gates/{round}`, `X-Admin-Key`, `progress.notice`.
- Produces: page `/admin`.

- [ ] **Step 1: Write the failing tests**

`AdminPageTests.cs`:

- `Admin_page_is_served_when_a_key_is_configured`: `GET /admin` is 200 HTML, links `/admin.js`, `/admin.css` and `/tokens.css`, and contains elements with ids `key-form`, `waiting` and `teams`.
- `Admin_page_is_404_when_no_key_is_configured`.
- `Admin_page_does_not_contain_the_key`: the body does not contain `KataApiFactory.AdminKey`.
- `Admin_page_needs_no_team_credentials`: 200 with no team headers.

`TeamPageTests.cs`: `Team_script_shows_the_gate_notice`: `/team.js` contains `progress.notice`.

- [ ] **Step 2: Run to verify failure**

Run: `dotnet test --filter "FullyQualifiedName~AdminPageTests|FullyQualifiedName~TeamPageTests"`
Expected: FAIL with 404 on `/admin`.

- [ ] **Step 3: Build the admin page**

`Admin.cshtml` is `@page "/admin"`, following `Team.cshtml`'s head and header markup and reusing `tokens.css`; `AdminModel.OnGet` returns `NotFound()` when `Admin:Key` is empty. `admin.js` behaviour:

- Key form: store the key in `localStorage` under `hth.adminKey`; on 401 clear it and show the form with "Key not recognised". A "Sign out" button clears it.
- Every 5 seconds, and after each clear, `GET /admin/teams` and re-render. On a network error keep the last list and show "Server unreachable, retrying".
- Waiting list: team name, "round N", "waiting M min" worked out from `waitingSince` ("waiting" alone when it is null), and a "Clear gate" button. The button asks `confirm("Clear round N for <team>? They can start X.Y.")`, is disabled while its request runs, and treats 409 as already done (refresh, no error).
- An empty waiting list reads "No team is waiting".
- All teams table: team name, current puzzle, cleared rounds.
- Team names go into the page with `textContent`, never `innerHTML`.

Refine the existing look (tokens, panel and table styles from `team.css`); do not introduce a new visual direction.

- [ ] **Step 4: Show the notice on the team page**

In `team.js`, `setNextUp` shows `progress.notice` in place of the usual detail when it is set. While a notice is showing, a `leaderboard` feed event reloads progress, so the page updates when the organiser clears the gate without a reload. Without a notice the page keeps listening only to its own `tile` events.

- [ ] **Step 5: Run the suite, then check in a browser**

Run: `dotnet test`, expected PASS. Then `dotnet run --project WebAPI --launch-profile http` with `Admin__Key=dev` set, register a team, record full marks on 1.1 to 1.4 with `hth`, and check: the team page shows the notice, `/admin` lists the team with a wait time, "Clear gate" removes it, and the team page moves to 2.1 without a reload.

- [ ] **Step 6: Commit**

`git commit -m "feat: admin page for round gates and gate notice on the team page"`

---

### Task 6: `hth` prints the notice

**Files:**
- Modify: `../christmas-2025/internal/api/client.go`, `../christmas-2025/cmd/hth/run.go`, `../christmas-2025/README.md`
- Test: `../christmas-2025/internal/api/client_test.go`, `../christmas-2025/cmd/hth/run_test.go`

**Interfaces:**
- Consumes: `notice` in the submission response (Task 3).
- Produces: `Notice *string \`json:"notice"\`` on `api.Score`.

- [ ] **Step 1: Write the failing tests**

`client_test.go`: a response with `"notice": "Round 1 done. Explain your solution to an organiser to unlock 2.1."` decodes into `Score.Notice`; a response without the field leaves it nil.
`run_test.go`: with that response, stdout contains the score line and then the notice sentence on its own line, and does not contain `Unlocked`. With no notice the output is unchanged from today.

- [ ] **Step 2: Run to verify failure**

Run: `go test ./internal/api/ ./cmd/hth/` in `../christmas-2025/`
Expected: FAIL, `Score` has no field `Notice`.

- [ ] **Step 3: Implement**

Add the field; in `runPuzzle` print the notice after the score line when it is not nil and not empty.

- [ ] **Step 4: Run to verify pass**

Run: `go test ./...` in `../christmas-2025/`
Expected: PASS.

- [ ] **Step 5: Document**

`../christmas-2025/README.md`, "Scoring and unlocks": one sentence saying the last puzzle of each round is a gate and the team explains its solution to an organiser to unlock the next round.

- [ ] **Step 6: Commit in the harness repository**

`git commit -m "feat: print the round gate notice after a submission"`
