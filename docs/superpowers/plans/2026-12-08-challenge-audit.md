# Challenge Audit Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Persist every issued challenge and every submission attempt in Cosmos DB so organisers can audit an event afterwards.

**Architecture:** The in-memory `ChallengeStore` becomes an `IChallengeStore` with two implementations, chosen by the existing `Storage:Provider` setting. All rules (expiry, single use, what an attempt records) live in one document class, `ChallengeRecord`, so both stores are thin: the in-memory one guards a dictionary with a lock, the Cosmos one does an ETag read-modify-replace.

**Tech Stack:** .NET 10, ASP.NET Core minimal APIs, Microsoft.Azure.Cosmos 3.64.0 with Newtonsoft.Json, NUnit.

**Spec:** `docs/superpowers/specs/2026-12-08-challenge-audit-design.md`

All paths are relative to the repo root, `ChristmasKataServer/`. Run tests with `dotnet test ChristmasKataServer/Tests`.

## Global Constraints

- Container `challenges` in database `ChristmasKataServer`, partition key `/teamName`.
- Document field names are camelCase: `id`, `teamName`, `puzzle`, `size`, `script`, `expected`, `issuedAt`, `expiresAt`, `taken`, `attempts`.
- Attempt field names: `at`, `outcome`, `secondsAfterIssue`, `submitted`, `correct`, `bulbCount`, `points`.
- Outcome values: `scored`, `expired`, `duplicate`, `invalid-image`, `error`.
- A challenge lasts 5 minutes and takes one scored submission.
- Nothing is purged. An expired challenge answers `410` permanently.
- HTTP responses do not change, apart from `410` replacing the `404` that used to follow an hour after expiry.
- No admin page, no recording of refused fetches (`403`, `429`), no PNG bytes stored.

Three decisions the spec left open, made here:

- `taken` is a stored flag. It is true while a submission is being scored and after a scored attempt.
- `secondsAfterIssue` is stored on each attempt, so timing queries need no date arithmetic in Cosmos SQL.
- When the score write fails after a challenge is taken, the attempt is recorded with outcome `error` and the challenge becomes usable again.

## Review Focus

- **Largest scripts fit in one Cosmos item.** Puzzle 5.1 (5,000 lines) and 7.1 (48 rows) must serialise well under the 2 MB item limit. Test in Task 1.
- **Two submissions for one challenge at the same moment.** Exactly one is scored, the other gets `409`. Tested for the in-memory store in Task 2. The Cosmos store relies on the ETag check and has no automated test, so Task 3 ends with a manual check.
- **The process dies between taking a challenge and recording the result.** The record stays `taken` with no scored attempt, and the team gets `409` and fetches a new challenge. Accepted; the audit query in Task 3 documents how to spot these.
- **A team keeps submitting to an expired challenge.** Every refusal appends an attempt. The submissions rate limit (30 per 5 minutes per team) keeps one document far below the item limit over an evening, so there is no cap.
- **Organisers reset between events.** The reset steps in `README.md` must name the `challenges` container, or the next event's audit starts with last event's data. Covered in Task 3.

---

### Task 1: `ChallengeRecord`

**Files:**
- Create: `ChristmasKataServer/WebAPI/Service/ChallengeRecord.cs`
- Test: `ChristmasKataServer/Tests/Service/ChallengeRecordTests.cs`

**Interfaces:**
- Consumes: `Puzzle`, `GeneratedChallenge` (`WebAPI.Kata.Puzzles`), `Tree.ToAnswerLine()`, `Points.For(int correct, int bulbCount)`.
- Produces:

```csharp
namespace WebAPI.Service;

public enum TakeOutcome { Ok, NotFound, AlreadySubmitted, Expired }

public static class AttemptOutcome
{
    public const string Scored = "scored";
    public const string Expired = "expired";
    public const string Duplicate = "duplicate";
    public const string InvalidImage = "invalid-image";
    public const string Error = "error";
}

public sealed record Attempt(
    DateTimeOffset At, string Outcome, double SecondsAfterIssue,
    string? Submitted, int? Correct, int? BulbCount, int? Points);

public sealed class ChallengeRecord
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    public string Id { get; set; }            // Guid, "D" format
    public string TeamName { get; set; }
    public string Puzzle { get; set; }        // puzzle id, e.g. "1.1"
    public int Size { get; set; }
    public string Script { get; set; }
    public string Expected { get; set; }      // answer line
    public DateTimeOffset IssuedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Taken { get; set; }
    public List<Attempt> Attempts { get; set; } = new();
    public string? ETag { get; set; }         // JSON name "_etag"

    public static ChallengeRecord Issue(string team, Puzzle puzzle, GeneratedChallenge generated, DateTimeOffset now);
    public TakeOutcome Take(DateTimeOffset now);
    public void Complete(DateTimeOffset now, string outcome, string? submitted = null, int? correct = null);
}
```

`TakeOutcome` moves here from `ChallengeStore.cs`; delete it there in this task so the project still compiles.

- [ ] **Step 1: Write the failing tests**

Use `_puzzle = PuzzleCatalogue.Find("1.1")!`, `Now = new DateTimeOffset(2026, 12, 10, 18, 0, 0, TimeSpan.Zero)`, and a helper `Issue()` returning `ChallengeRecord.Issue("team-07", _puzzle, new GeneratedChallenge("SIZE 16\n", new Tree(16)), Now)`.

```csharp
[Test]
public void Issue_copies_the_challenge()
{
    var r = Issue();
    Assert.That(Guid.TryParseExact(r.Id, "D", out _), Is.True);
    Assert.That(r.TeamName, Is.EqualTo("team-07"));
    Assert.That(r.Puzzle, Is.EqualTo("1.1"));
    Assert.That(r.Size, Is.EqualTo(16));
    Assert.That(r.Script, Is.EqualTo("SIZE 16\n"));
    Assert.That(r.Expected, Is.EqualTo(new string('K', 136)));
    Assert.That(r.IssuedAt, Is.EqualTo(Now));
    Assert.That(r.ExpiresAt, Is.EqualTo(Now.AddMinutes(5)));
    Assert.That(r.Taken, Is.False);
    Assert.That(r.Attempts, Is.Empty);
}

[Test]
public void Take_claims_an_open_challenge_without_recording_an_attempt()
{
    var r = Issue();
    Assert.That(r.Take(Now.AddSeconds(30)), Is.EqualTo(TakeOutcome.Ok));
    Assert.That(r.Taken, Is.True);
    Assert.That(r.Attempts, Is.Empty);
}

[Test]
public void Take_when_taken_records_a_duplicate()
{
    var r = Issue();
    r.Take(Now.AddSeconds(30));
    Assert.That(r.Take(Now.AddSeconds(40)), Is.EqualTo(TakeOutcome.AlreadySubmitted));
    Assert.That(r.Attempts.Single(),
        Is.EqualTo(new Attempt(Now.AddSeconds(40), "duplicate", 40, null, null, null, null)));
}

[Test]
public void Take_at_expiry_records_expired_and_leaves_the_challenge_untaken()
{
    var r = Issue();
    Assert.That(r.Take(Now.AddMinutes(5)), Is.EqualTo(TakeOutcome.Expired));
    Assert.That(r.Taken, Is.False);
    Assert.That(r.Attempts.Single().Outcome, Is.EqualTo("expired"));
    Assert.That(r.Attempts.Single().SecondsAfterIssue, Is.EqualTo(300));
}

[Test]
public void Take_two_hours_after_expiry_is_still_Expired() =>
    Assert.That(Issue().Take(Now.AddHours(2)), Is.EqualTo(TakeOutcome.Expired));

[Test]
public void Taken_wins_over_expired()
{
    var r = Issue();
    r.Take(Now);
    Assert.That(r.Take(Now.AddMinutes(6)), Is.EqualTo(TakeOutcome.AlreadySubmitted));
}

[Test]
public void Complete_scored_records_the_result_and_keeps_the_challenge_taken()
{
    var r = Issue();
    r.Take(Now.AddSeconds(12));
    var line = new string('K', 135) + "R";
    r.Complete(Now.AddSeconds(12), AttemptOutcome.Scored, line, 135);
    Assert.That(r.Taken, Is.True);
    Assert.That(r.Attempts.Single(),
        Is.EqualTo(new Attempt(Now.AddSeconds(12), "scored", 12, line, 135, 136, Points.For(135, 136))));
}

[TestCase(AttemptOutcome.InvalidImage)]
[TestCase(AttemptOutcome.Error)]
public void Complete_with_a_failure_frees_the_challenge(string outcome)
{
    var r = Issue();
    r.Take(Now);
    r.Complete(Now, outcome);
    Assert.That(r.Taken, Is.False);
    Assert.That(r.Attempts.Single(), Is.EqualTo(new Attempt(Now, outcome, 0, null, null, null, null)));
    Assert.That(r.Take(Now), Is.EqualTo(TakeOutcome.Ok));
}

[Test]
public void Serialises_with_the_documented_field_names_and_round_trips()
{
    var r = Issue();
    r.Take(Now);
    r.Complete(Now.AddSeconds(3), AttemptOutcome.Scored, new string('K', 136), 136);
    r.ETag = "\"abc\"";

    var json = Newtonsoft.Json.Linq.JObject.FromObject(r);
    Assert.That(json.Properties().Select(p => p.Name), Is.EquivalentTo(new[]
    {
        "id", "teamName", "puzzle", "size", "script", "expected",
        "issuedAt", "expiresAt", "taken", "attempts", "_etag",
    }));
    Assert.That(((Newtonsoft.Json.Linq.JObject)json["attempts"]![0]!).Properties().Select(p => p.Name),
        Is.EquivalentTo(new[] { "at", "outcome", "secondsAfterIssue", "submitted", "correct", "bulbCount", "points" }));

    var back = json.ToObject<ChallengeRecord>()!;
    Assert.That(back.Id, Is.EqualTo(r.Id));
    Assert.That(back.IssuedAt, Is.EqualTo(r.IssuedAt));
    Assert.That(back.Taken, Is.True);
    Assert.That(back.Attempts, Is.EqualTo(r.Attempts));
    Assert.That(back.ETag, Is.EqualTo("\"abc\""));
}

[TestCase("5.1")]
[TestCase("7.1")]
public void Largest_scripts_fit_in_a_Cosmos_item(string puzzleId)
{
    var puzzle = PuzzleCatalogue.Find(puzzleId)!;
    var generated = new ChallengeGenerator().Generate(puzzle, new Random(1));
    var r = ChallengeRecord.Issue("team-07", puzzle, generated, Now);
    var bytes = System.Text.Encoding.UTF8.GetByteCount(Newtonsoft.Json.JsonConvert.SerializeObject(r));
    Assert.That(bytes, Is.LessThan(500_000));
}
```

- [ ] **Step 2: Run the tests and confirm they fail**

Run: `dotnet test ChristmasKataServer/Tests --filter ChallengeRecordTests`
Expected: build error, `ChallengeRecord` does not exist.

- [ ] **Step 3: Implement `ChallengeRecord.cs` with the types in the Interfaces block**

- Put `[JsonObject(NamingStrategyType = typeof(CamelCaseNamingStrategy))]` on `ChallengeRecord` and on `Attempt`, and `[JsonProperty("_etag")]` on `ETag`. Use Newtonsoft attributes, as `Participant` does, because the Cosmos SDK serialises with Newtonsoft.
- `Take` checks in this order: `Taken` gives `AlreadySubmitted` and appends a `duplicate` attempt; `ExpiresAt <= now` gives `Expired` and appends an `expired` attempt; otherwise set `Taken` and return `Ok`. It never returns `NotFound`.
- `Complete` appends one attempt and sets `Taken = outcome == AttemptOutcome.Scored`. When `correct` is given, `BulbCount` is `Size * (Size + 1) / 2` and `Points` is `Points.For(correct, bulbCount)`; otherwise both are null.
- `SecondsAfterIssue` is `(now - IssuedAt).TotalSeconds`.
- Remove `TakeOutcome` from `ChallengeStore.cs`.

- [ ] **Step 4: Run the whole suite and confirm it passes**

Run: `dotnet test ChristmasKataServer/Tests`
Expected: all tests pass, including the existing `ChallengeStoreTests`.

- [ ] **Step 5: Commit**

```bash
git add ChristmasKataServer/WebAPI/Service/ChallengeRecord.cs ChristmasKataServer/WebAPI/Service/ChallengeStore.cs ChristmasKataServer/Tests/Service/ChallengeRecordTests.cs
git commit -m "Add the challenge record that audit storage will persist"
```

---

### Task 2: Store interface, in-memory store, endpoints

**Files:**
- Create: `ChristmasKataServer/WebAPI/Abstractions/IChallengeStore.cs`
- Create: `ChristmasKataServer/WebAPI/Service/InMemoryChallengeStore.cs`
- Delete: `ChristmasKataServer/WebAPI/Service/ChallengeStore.cs`
- Modify: `ChristmasKataServer/WebAPI/API/KataEndpoints.cs:34-130`
- Modify: `ChristmasKataServer/WebAPI/Program.cs:23-34`
- Modify: `README.md:73`, `docs/api.md:27`
- Test: rename `ChristmasKataServer/Tests/Service/ChallengeStoreTests.cs` to `InMemoryChallengeStoreTests.cs`
- Test: `ChristmasKataServer/Tests/Api/KataApiTests.cs`

**Interfaces:**
- Consumes: everything Task 1 produces.
- Produces:

```csharp
namespace WebAPI.Service;

public interface IChallengeStore
{
    Task<ChallengeRecord> Issue(string team, Puzzle puzzle, GeneratedChallenge generated);

    // NotFound, with a null record, for an unknown id or another team's challenge.
    Task<(TakeOutcome Outcome, ChallengeRecord? Challenge)> Take(Guid id, string team);

    Task Complete(Guid id, string team, string outcome, string? submitted = null, int? correct = null);
}

public sealed class InMemoryChallengeStore(TimeProvider time) : IChallengeStore
{
    public ChallengeRecord? Find(Guid id);   // for tests
}
```

- [ ] **Step 1: Port the store tests**

In the renamed `InMemoryChallengeStoreTests`, construct `new InMemoryChallengeStore(_time)`, make the tests `async`, and keep these with their current assertions: `Take_returns_the_challenge_once` (assert `taken!.Id == c.Id` and the 5 minute expiry), `Expired_challenge_stays_Expired_after_another_team_issues`, `Take_twice_is_AlreadySubmitted`, `Take_by_other_team_is_NotFound`, `Take_unknown_is_NotFound`, `Take_after_5_minutes_is_Expired`. Delete `Long_expired_challenges_are_purged` and `Long_expired_challenge_is_NotFound_even_when_no_one_issues`. Then add:

```csharp
[Test]
public async Task Take_by_other_team_records_nothing()
{
    var c = await Issue("a");
    await _store.Take(Guid.Parse(c.Id), "b");
    Assert.That(_store.Find(Guid.Parse(c.Id))!.Attempts, Is.Empty);
}

[Test]
public async Task Concurrent_take_succeeds_once()
{
    var c = await Issue("a");
    var outcomes = await Task.WhenAll(Enumerable.Range(0, 50)
        .Select(_ => Task.Run(() => _store.Take(Guid.Parse(c.Id), "a"))));
    Assert.That(outcomes.Count(o => o.Outcome == TakeOutcome.Ok), Is.EqualTo(1));
    Assert.That(_store.Find(Guid.Parse(c.Id))!.Attempts.Count(a => a.Outcome == "duplicate"), Is.EqualTo(49));
}

[Test]
public async Task Complete_records_the_attempt()
{
    var c = await Issue("a");
    await _store.Take(Guid.Parse(c.Id), "a");
    await _store.Complete(Guid.Parse(c.Id), "a", AttemptOutcome.InvalidImage);
    Assert.That(_store.Find(Guid.Parse(c.Id))!.Attempts.Single().Outcome, Is.EqualTo("invalid-image"));
    Assert.That((await _store.Take(Guid.Parse(c.Id), "a")).Outcome, Is.EqualTo(TakeOutcome.Ok));
}
```

- [ ] **Step 2: Write the failing API tests**

Add to `KataApiTests` a helper and these tests. `Record` reads the stored record for a fetched challenge:

```csharp
private ChallengeRecord Record(JsonElement challenge) =>
    _factory.Services.GetRequiredService<InMemoryChallengeStore>()
        .Find(challenge.GetProperty("challengeId").GetGuid())!;

[Test]
public async Task Fetch_stores_the_script_and_expected_answer()
{
    KnownAnswerIsTree16Cycle();
    var challenge = await Issue(_team, "1.1");

    var record = Record(challenge);
    Assert.That(record.TeamName, Is.EqualTo("team-07"));
    Assert.That(record.Puzzle, Is.EqualTo("1.1"));
    Assert.That(record.Script, Is.EqualTo(challenge.GetProperty("script").GetString()));
    Assert.That(record.Expected, Is.EqualTo(Line("tree-16-cycle.txt")));
    Assert.That(record.IssuedAt, Is.EqualTo(_factory.Time.GetUtcNow()));
    Assert.That(record.Attempts, Is.Empty);
}

[Test]
public async Task Submit_records_a_scored_attempt_with_timing()
{
    KnownAnswerIsTree16Cycle();
    var challenge = await Issue(_team, "1.1");
    _factory.Time.Advance(TimeSpan.FromSeconds(42));

    await Submit(_team, challenge, Fixture("tree-16-cycle.png"));

    Assert.That(Record(challenge).Attempts.Single(), Is.EqualTo(new Attempt(
        _factory.Time.GetUtcNow(), "scored", 42, Line("tree-16-cycle.txt"), 136, 136, 100)));
}

[Test]
public async Task Wrong_answer_is_recorded_as_scored_with_what_was_submitted()
{
    KnownAnswerIsTree16Cycle();
    var challenge = await Issue(_team, "1.1");

    await Submit(_team, challenge, Fixture("blank-16.png"));

    var attempt = Record(challenge).Attempts.Single();
    Assert.That(attempt.Outcome, Is.EqualTo("scored"));
    Assert.That(attempt.Submitted, Is.EqualTo(Line("blank-16.txt")));
    Assert.That(attempt.Correct, Is.EqualTo(0));
    Assert.That(attempt.Points, Is.EqualTo(0));
}

[Test]
public async Task Refused_and_failed_submissions_are_recorded_in_order()
{
    KnownAnswerIsTree16Cycle();
    var challenge = await Issue(_team, "1.1");

    await Submit(_team, challenge, new byte[2000]);
    _factory.Spy.FailRecordScore = true;
    await Submit(_team, challenge, Fixture("tree-16-cycle.png"));
    _factory.Spy.FailRecordScore = false;
    await Submit(_team, challenge, Fixture("tree-16-cycle.png"));
    await Submit(_team, challenge, Fixture("tree-16-cycle.png"));

    Assert.That(Record(challenge).Attempts.Select(a => a.Outcome),
        Is.EqualTo(new[] { "invalid-image", "error", "scored", "duplicate" }));
    Assert.That(Record(challenge).Attempts[1].Correct, Is.EqualTo(136));
}

[Test]
public async Task Submit_two_hours_after_expiry_is_410_and_recorded()
{
    KnownAnswerIsTree16Cycle();
    var challenge = await Issue(_team, "1.1");
    _factory.Time.Advance(TimeSpan.FromHours(2));

    var response = await Submit(_team, challenge, Fixture("tree-16-cycle.png"));

    Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Gone));
    Assert.That(Record(challenge).Attempts.Single().Outcome, Is.EqualTo("expired"));
}
```

- [ ] **Step 3: Run the tests and confirm they fail**

Run: `dotnet test ChristmasKataServer/Tests`
Expected: build error, `InMemoryChallengeStore` does not exist.

- [ ] **Step 4: Implement the interface and `InMemoryChallengeStore`**

A `Dictionary<Guid, ChallengeRecord>` behind one lock. `Issue`, `Take` and `Complete` call the matching `ChallengeRecord` method with `time.GetUtcNow()` inside the lock and return completed tasks. `Take` returns `NotFound` when the id is missing or `TeamName != team`. `Complete` does nothing for an unknown id. Delete `ChallengeStore.cs`.

- [ ] **Step 5: Switch the endpoints and wiring to `IChallengeStore`**

In `KataEndpoints.cs`:
- Fetch: `var challenge = await store.Issue(participant.TeamName, found, generated);` and respond with `challengeId = challenge.Id`, `puzzle = challenge.Puzzle`, `size = challenge.Size`, `script = challenge.Script`, `expiresAt = challenge.ExpiresAt`.
- Submit: `await store.Take(id, team)`. Compare the sampled line with `challenge.Expected`.
- The `InvalidImageException` handler calls `await store.Complete(id, team, AttemptOutcome.InvalidImage)` where it called `Release`.
- The `RecordScore` catch calls `await store.Complete(id, team, AttemptOutcome.Error, sampled, correct)` and rethrows.
- After `RecordScore` succeeds, call `await store.Complete(id, team, AttemptOutcome.Scored, sampled, correct)` before invalidating the leaderboard.

In `Program.cs`, inside the `InMemory` branch, register `InMemoryChallengeStore` as a singleton and map `IChallengeStore` to it, the way the Cosmos branch maps `IParticipantRepository`. Remove `AddSingleton<ChallengeStore>()`. Leave the Cosmos branch without an `IChallengeStore` for now; Task 3 adds it. In the Cosmos branch register `InMemoryChallengeStore` the same way as a stopgap, so the app still starts.

- [ ] **Step 6: Update the two documents that describe expiry**

In `README.md:73` and `docs/api.md:27`, replace the "410 for one hour, then 404" wording with: an expired challenge answers `410`.

- [ ] **Step 7: Run the whole suite and confirm it passes**

Run: `dotnet test ChristmasKataServer/Tests`
Expected: all tests pass.

- [ ] **Step 8: Commit**

```bash
git add -A
git commit -m "Record every submission attempt against its challenge"
```

---

### Task 3: Cosmos store

**Files:**
- Create: `ChristmasKataServer/WebAPI/Service/CosmosChallengeStore.cs`
- Modify: `ChristmasKataServer/WebAPI/Database/ICosmosDbClient.cs`, `ChristmasKataServer/WebAPI/Database/CosmosDbClient.cs`
- Modify: `ChristmasKataServer/WebAPI/Program.cs` (Cosmos branch and the `EnsureCreated` block)
- Modify: `README.md:36`, `README.md:53`, `README.md:66`, and a new "Auditing an event" section

**Interfaces:**
- Consumes: `IChallengeStore`, `ChallengeRecord`, `TakeOutcome`.
- Produces:

```csharp
public interface ICosmosDbClient
{
    Container Container { get; }      // participants, unchanged
    Container Challenges { get; }     // new
}

public sealed class CosmosChallengeStore(ICosmosDbClient client, TimeProvider time) : IChallengeStore
{
    public Task EnsureCreated();
}
```

There is no Cosmos emulator in this repo, so this task has no automated test. Keep the class free of rules: every decision is already in `ChallengeRecord` and tested there.

- [ ] **Step 1: Expose the container**

`CosmosDbClient.Challenges` returns `db.GetContainer("challenges")`.

- [ ] **Step 2: Implement `CosmosChallengeStore`**

- `Issue`: build the record with `ChallengeRecord.Issue`, then `CreateItemAsync(record, new PartitionKey(team))`.
- `Take` and `Complete`: a private read-modify-replace, copied in shape from `CosmosParticipantRepository.ReadModifyReplace`: `ReadItemAsync<ChallengeRecord>(id.ToString(), new PartitionKey(team))`, apply the record method, `ReplaceItemAsync` with `IfMatchEtag = read.ETag`, retry on `PreconditionFailed` up to 5 attempts.
- A `NotFound` from the read makes `Take` return `(TakeOutcome.NotFound, null)` and makes `Complete` return without writing. Another team's challenge is in a different partition, so it is `NotFound` with no extra check.
- `Take` writes for every outcome except `NotFound`, because `Expired` and `AlreadySubmitted` each append an attempt.
- `EnsureCreated`: `CreateContainerIfNotExistsAsync(new ContainerProperties("challenges", "/teamName"))` on the container's database.

- [ ] **Step 3: Wire it up**

In the Cosmos branch of `Program.cs`, replace the Task 2 stopgap with `CosmosChallengeStore` registered as a singleton and mapped to `IChallengeStore`. After the existing `cosmosRepository.EnsureCreated()` call, call `EnsureCreated()` on the `CosmosChallengeStore` when it is registered. The participants call must stay first, because it creates the database.

- [ ] **Step 4: Update `README.md`**

- Line 36: Cosmos data lives in containers `participants` and `challenges`.
- Lines 53 and 66: the pre-event checklist and the reset steps delete or empty both containers.
- Add a section "Auditing an event" with a paragraph saying each document in `challenges` is one issued challenge with the script sent, the expected answer and every submission attempt, and that these are not recorded: fetches refused with `403` or `429`, uploads over 1 MiB, and submissions to another team's or an unknown challenge. Then these Data Explorer queries:

```sql
-- Every attempt, with timing
SELECT c.teamName, c.puzzle, c.issuedAt, a.at, a.secondsAfterIssue, a.outcome, a.correct, a.bulbCount, a.points
FROM c JOIN a IN c.attempts

-- Attempts that did not get full marks
SELECT c.teamName, c.puzzle, a.at, a.outcome, a.correct, a.bulbCount
FROM c JOIN a IN c.attempts
WHERE a.outcome != "scored" OR a.correct < a.bulbCount

-- Challenges fetched and never submitted (the team's program failed or timed out)
SELECT c.teamName, c.puzzle, c.issuedAt FROM c WHERE ARRAY_LENGTH(c.attempts) = 0

-- One team's history on one puzzle, with the script and both answers
SELECT c.issuedAt, c.script, c.expected, c.attempts
FROM c WHERE c.teamName = "team-07" AND c.puzzle = "2.2"

-- Taken but never scored (the server stopped mid-submission)
SELECT c.id, c.teamName, c.puzzle FROM c
WHERE c.taken AND NOT EXISTS (SELECT VALUE a FROM a IN c.attempts WHERE a.outcome = "scored")
```

- [ ] **Step 5: Run the suite**

Run: `dotnet test ChristmasKataServer/Tests`
Expected: all tests pass.

- [ ] **Step 6: Check against a real Cosmos account**

This needs `accountEndpoint` and `accountKey`, which only the organisers hold. Start the server with `Storage__Provider=Cosmos`, then with `hth`: fetch and solve 1.1, submit a wrong answer, and submit to a challenge after 5 minutes. In Data Explorer, confirm the `challenges` container exists with partition key `/teamName`, that the three documents show `scored`, `scored` and `expired` attempts, and that the first query above returns rows. Restart the server between a fetch and its submission and confirm the submission is still scored. If no account is available, stop and report that this step is outstanding.

- [ ] **Step 7: Commit**

```bash
git add -A
git commit -m "Keep challenges and submission attempts in Cosmos for audit"
```
