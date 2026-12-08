# Multi-instance Feed Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Move the scoreboard feed, "first" claims and leaderboard invalidation out of process memory so deploys lose nothing and several instances can serve.

**Architecture:** `Feed` keeps the local fan-out to connected scoreboards but no longer holds state. It writes events and claims to an `IFeedStore`, and a hosted `FeedPump` reads every instance's events back from the store and delivers them locally.

**Tech Stack:** .NET 10, Microsoft.Azure.Cosmos 3.64.0 change feed pull model, NUnit.

**Spec:** `docs/superpowers/specs/2026-12-08-multi-instance-feed-design.md`

Run tests with `dotnet test ChristmasKataServer/Tests`.

## Global Constraints

- Container `feed`, partition key `/pk`. Events use `pk` = `event`, claims use `pk` = `claim`.
- Claim ids: `first-puzzle-<puzzle id>`, `first-round-<round>`.
- `GET /feed` returns the latest 8 tiles, newest first.
- HTTP and server-sent-event shapes do not change.

## Review Focus

- **Two instances score the same first at once.** Exactly one tile carries the banner. Covered by claim tests in Task 1 for the in-memory store; the Cosmos store relies on create-conflict and has no automated test.
- **Scores saved before this change.** No old full marks are announced as a new first after deploy. Test in Task 2.
- **The change feed read fails or the connection drops.** The pump logs, waits and resumes from its last continuation, and the server keeps serving. No automated test.
- **An event is written before the pump is listening.** Events written during startup must still reach scoreboards. Covered for the in-memory store in Task 1.
- **Reset between events.** README must name the `feed` container, or old tiles and firsts carry into the next event. Task 3.

---

### Task 1: `IFeedStore` and the in-memory store

**Files:**
- Create: `ChristmasKataServer/WebAPI/Abstractions/IFeedStore.cs`, `ChristmasKataServer/WebAPI/Service/InMemoryFeedStore.cs`
- Modify: `ChristmasKataServer/WebAPI/Service/Feed.cs` (add `TeamsChanged` event record)
- Test: `ChristmasKataServer/Tests/Service/InMemoryFeedStoreTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed record TeamsChanged : FeedEvent;

public interface IFeedStore
{
    Task Append(FeedEvent feedEvent);               // TileAdded, ShowAdded or TeamsChanged
    Task<bool> Claim(string id);                    // true only for the first caller, across instances
    Task<IReadOnlyList<Tile>> LatestTiles(int count);   // newest first
    IAsyncEnumerable<FeedEvent> Listen(CancellationToken cancellationToken);
}
```

`Listen` starts listening when it is called, not when it is first enumerated, and yields every event appended after that call.

- [ ] **Step 1: Write the failing tests** `Claim_is_true_once_per_id`, `Concurrent_claims_have_one_winner` (50 parallel claims of one id, one true), `LatestTiles_returns_newest_first_and_only_tiles` (10 tiles and a show appended, ask for 8), `Listen_yields_events_appended_after_the_call_even_before_enumeration`, `Every_listener_gets_every_event`.
- [ ] **Step 2: Run** `dotnet test ChristmasKataServer/Tests --filter InMemoryFeedStoreTests`. Expected: build error, `InMemoryFeedStore` does not exist.
- [ ] **Step 3: Implement** with a lock, a list of events, a set of claims and one unbounded channel per listener.
- [ ] **Step 4: Run the whole suite.** Expected: all pass.
- [ ] **Step 5: Commit** "Add the feed store that instances will share".

---

### Task 2: `Feed` on the store, `FeedPump`, endpoints

**Files:**
- Modify: `ChristmasKataServer/WebAPI/Service/Feed.cs`, `ChristmasKataServer/WebAPI/API/FeedEndpoints.cs`, `ChristmasKataServer/WebAPI/API/KataEndpoints.cs`, `ChristmasKataServer/WebAPI/API/ShowEndpoints.cs`, `ChristmasKataServer/WebAPI/Program.cs`
- Create: `ChristmasKataServer/WebAPI/Service/FeedPump.cs`
- Test: `ChristmasKataServer/Tests/Service/FeedTests.cs`, `ChristmasKataServer/Tests/Api/FeedApiTests.cs`

**Interfaces:**
- Consumes: `IFeedStore`, `TeamsChanged`.
- Produces:

```csharp
public sealed class Feed(IFeedStore store)
{
    Task InitialiseAsync(IParticipantRepository repository);          // claims firsts for saved full marks
    Task<Tile> Publish(Participant participant, Puzzle p, int correct, string sampledStates);
    Task PublishShow(string team, bool first);
    Task PublishTeamsChanged();
    Task<IReadOnlyList<Tile>> Latest();
    void Deliver(FeedEvent feedEvent);                                // local fan-out only
    ChannelReader<FeedEvent> Subscribe(CancellationToken cancellationToken);
}

public sealed class FeedPump(IFeedStore store, Feed feed, LeaderboardCache leaderboard, ILogger<FeedPump> logger) : BackgroundService;
```

- `Publish` decides the banner with `store.Claim`. The round is finished when `participant.BestCorrect` holds full marks for every puzzle in the round, so the participant passed in must be the one returned by `RecordScore`. Banner precedence is unchanged: Secret Santa, then round finish, then puzzle first.
- `Deliver(TileAdded)` broadcasts the tile then `LeaderboardChanged`. `Deliver(ShowAdded)` broadcasts it. `Deliver(TeamsChanged)` broadcasts nothing.
- `FeedPump` calls `store.Listen` as the first statement of `ExecuteAsync`, invalidates the leaderboard cache for `TileAdded` and `TeamsChanged`, then calls `feed.Deliver`.
- The submit endpoint keeps its own `leaderboard.Invalidate()` so the submitting instance is fresh at once.
- Registration calls `feed.PublishTeamsChanged()` after a team is created.

- [ ] **Step 1: Port `FeedTests`** to the new signatures, with a helper that publishes then delivers what the store yields. Keep every existing test's assertions. Add `Two_feeds_on_one_store_announce_a_first_once` (two `Feed` objects sharing a store, both publish full marks on 1.1, one banner) and `Latest_tiles_are_read_from_the_store` (a second `Feed` on the same store sees tiles the first published).
- [ ] **Step 2: Add API tests** `Feed_tiles_survive_a_new_feed_instance` is covered by the unit test above; add `Registration_refreshes_the_leaderboard_through_the_feed` only if the existing `Leaderboard_shows_a_team_registered_after_it_was_last_built` does not already cover it.
- [ ] **Step 3: Run.** Expected: build errors on the changed signatures.
- [ ] **Step 4: Implement** `Feed`, `FeedPump`, endpoint changes and wiring. Register `InMemoryFeedStore` for both providers for now.
- [ ] **Step 5: Run the whole suite.** Expected: all pass.
- [ ] **Step 6: Commit** "Share the scoreboard feed and firsts through a store".

---

### Task 3: Cosmos feed store

**Files:**
- Create: `ChristmasKataServer/WebAPI/Service/CosmosFeedStore.cs`
- Modify: `ChristmasKataServer/WebAPI/Database/ICosmosDbClient.cs`, `ChristmasKataServer/WebAPI/Database/CosmosDbClient.cs`, `ChristmasKataServer/WebAPI/Program.cs`, `README.md`

**Interfaces:**
- Consumes: `IFeedStore`.
- Produces: `ICosmosDbClient.Feed` container, `CosmosFeedStore(ICosmosDbClient client, TimeProvider time, ILogger<CosmosFeedStore> logger)` with `Task EnsureCreated()`.

No emulator, so no automated test. Keep it free of rules.

- [ ] **Step 1: Implement.**
  - Event document: `id` (new Guid), `pk` = `event`, `kind` (`tile`, `show`, `teams`), `seq` (UTC ticks), `tile`, `teamName`, `first`.
  - `Claim`: create `{ id, pk: "claim" }`; a `Conflict` response means false.
  - `LatestTiles`: `SELECT TOP @count * FROM c WHERE c.pk = "event" AND c.kind = "tile" ORDER BY c.seq DESC`, partition key `event`.
  - `Listen`: `GetChangeFeedIterator<T>(ChangeFeedStartFrom.Now(), ChangeFeedMode.LatestVersion)`, created when `Listen` is called. On `NotModified` wait 1 second. Skip documents whose `pk` is not `event`. On an exception log it, wait 5 seconds and recreate the iterator from the last continuation token.
- [ ] **Step 2: Wire it** for the Cosmos provider and call `EnsureCreated` at startup after the participants call.
- [ ] **Step 3: README.** Name the `feed` container beside the other two in the storage, pre-event and reset sections. Add how to raise the replica count: `az containerapp update --name ca-hack-the-halls --resource-group rg-hack-the-halls --min-replicas 2 --max-replicas 2`, with the note that rate limits are then per instance.
- [ ] **Step 4: Run the whole suite.** Expected: all pass.
- [ ] **Step 5: Check against a real Cosmos account.** Needs credentials. If none, stop and report it outstanding.
- [ ] **Step 6: Commit** "Keep the scoreboard feed in Cosmos so instances share it".
