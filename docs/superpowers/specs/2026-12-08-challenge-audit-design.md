# Challenge audit: design

## Intent

Organisers want to audit the event afterwards: which script each team received, what they answered, whether each submission passed or failed, and how long each took. Today challenges live in an in-memory dictionary that keeps only the expected answer, and nothing about a submission survives except the team's best score per puzzle.

## Approach

Move the challenge store itself into Cosmos DB. A separate audit log beside the in-memory store was rejected because the two could disagree.

## Design

- New container `challenges`, partition key `/teamName`. One document per issued challenge.
- Document fields: `id`, `teamName`, `puzzle`, `size`, `script`, `expected` (answer line), `issuedAt`, `expiresAt`, `attempts[]`.
- Attempt fields: `at`, `outcome` (`scored`, `expired`, `duplicate`, `invalid-image`), `submitted` (answer line), `correct`, `bulbCount`, `points`. Fields that do not apply to an outcome are null.
- A challenge is single use. The Cosmos store enforces this with an ETag conditional replace, the same pattern as `ReadModifyReplace` in `CosmosParticipantRepository`.
- `IChallengeStore` has a Cosmos implementation and an in-memory implementation, chosen by the existing `Storage:Provider` setting. Tests use the in-memory one.
- An invalid image is recorded as an attempt and leaves the challenge usable, as now.

## Behaviour changes

- Nothing is purged. An expired challenge returns `410` permanently, where it used to return `404` an hour after expiry.
- Open challenges survive a restart, and more than one server instance can run.

## Non-goals

- No admin page. Audit is by query in Cosmos Data Explorer, with example queries in the server docs.
- Refused fetches (`403` locked, `429` rate limited) are not recorded.
- Submitted PNG bytes are not stored, only the sampled answer line.

## Left to the builder

- The exact shape of the store interface.
- How a failure to record the score after a challenge is taken is represented, provided the challenge stays usable as it does today.
