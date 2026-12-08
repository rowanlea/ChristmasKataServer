# Multi-instance feed: design

## Intent

A deploy during the event must lose nothing that players or the big screen can see, and the server must be able to run as two or more instances. Today the scoreboard feed, the "first" announcements and the leaderboard cache live in one process.

## Approach

Cosmos only. Redis, Service Bus or SignalR were rejected: each needs a new Azure resource, credentials and cost for one evening.

## Design

- New container `feed`, partition key `/pk`.
- Every tile, light-show announcement and team registration is one event document (`pk` = `event`).
- Each instance reads the Cosmos change feed for `feed`, polling about once a second, and passes every new event to the scoreboards connected to it. The instance that wrote an event receives it the same way.
- `GET /feed` returns the latest 8 tiles by query, so they survive a deploy.
- "First" claims are documents with fixed ids (`first-puzzle-1.1`, `first-round-1`, `pk` = `claim`). Cosmos rejects a second create, so exactly one instance wins.
- At startup the server claims firsts for full marks already saved, so existing scores are never announced as new firsts.
- Every tile or registration event invalidates the leaderboard cache on the instance that receives it.
- `IFeedStore` has a Cosmos implementation and an in-memory implementation, chosen by `Storage:Provider`.

## Behaviour changes

- Scoreboard tiles arrive up to about 2 seconds later than before.
- Latest tiles and firsts survive a restart.

## Non-goals

- Rate limits stay per instance.
- The replica count is not changed. The README documents how to raise it.
