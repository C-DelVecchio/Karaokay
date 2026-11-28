# ADR-011: One live stage per room and idle-room reclamation (Slice 6a public-demo hardening)

- **Status:** Accepted
- **Date:** 2026-11-28
- **Deciders:** Architect
- **Context level:** Slice 6a public demo / SignalR join contract and room lifecycle
- **Related:** [ADR-001](001-single-replica-signalr-azure.md) (single-replica scale-to-zero topology), [ARCHITECTURE.md §4.3](../ARCHITECTURE.md#43-signalr-contracts-typed-hub-single-hub-hubsstage) (hub contracts), [ARCHITECTURE.md §5.1](../ARCHITECTURE.md#51-unified-state-machine-per-queue-item--room-playback) (single-writer playback), [ARCHITECTURE.md §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) (Slice 6a), [slice-3 review](../review/slice-3-review.md) (M2/M3), [slice-6a review](../review/slice-6a-review.md)

## Context

The Slice 3 review left two majors open specifically because the public Azure demo changes their
risk profile:

- **M2 — the stage role was client-declared.** `JoinRequest.Role` was trusted, so any guest who
  knew a room code could join as `"stage"` and invoke stage-only methods (`ReportSongEnded`,
  `UpdateStageCapabilities`). In a private party that is mostly a prank; on a public URL it is an
  unauthenticated write to shared playback state.
- **M3 — rooms were never collected.** Every `/stage` load created a room with no close path, no
  sweep, and no creation limit. The four-letter alphabet (`ABCDEFGHJKLMNPRSTUVWXYZ`) yields only
  **279,841** codes, and a public site can burn through them with ordinary browsing.

The demo also has no accounts, no cookies required for participation, and no out-of-band channel
to a room's creator. Any hardening decision therefore had to work with what a browser already
has: a room code and a SignalR connection, and it had to survive a transport reconnect that
silently replaces the connection id.

## Decision

### 1. Exactly one live stage per room, claimed by connection

`RoomState` owns a single stage claim. `JoinRoom` evaluates the request under the room's existing
`CommandLock` (the same lock used by queue, playback, and the idle collector), so a join racing
the collector either wins or finds the room gone.

- A stage join succeeds only when no **other** connection currently holds the claim. When it
  succeeds, the connection id becomes the claim.
- `OnDisconnectedAsync` removes the participant; removing the stage participant frees the claim,
  so the next stage join succeeds.
- A rehydrated room (cold restart, Slice 4's `RoomRehydrator`) starts with **no** claim. The old
  process's WebSocket is gone, and keeping a claim would permanently lock the room to a dead
  connection.
- Rejoining as a guest is unaffected; the claim is about the stage role only.

### 2. Denial is a complete, side-effect-free contract

A denied stage join receives:

- `JoinAck { success: false, sessionToken: null, reason: "StageAlreadyClaimed" }`, and
- `HubError(StageAlreadyClaimed, "Another stage is already connected to this room.")`.

It deliberately receives **no `JoinedRoom` snapshot**, is **not registered as a participant**, and
is **not added to the SignalR group**. Because no membership exists, every later room command from
that connection fails `NotJoined` at `RequireRoomAsync` — the denial cannot be "retried" into
authority by calling another hub method. The two messages are one contract because clients see the
invocation return value and the pushed error independently.

Identity/role changes on an existing connection are cleaned up before the claim is evaluated: if
the connection re-joins with a different display name or role (including guest → stage that is
then denied), the old participant is removed, the connection leaves the room group, and the room
receives `ParticipantLeft`. A **former guest therefore stops receiving room broadcasts on a denied
stage join** instead of lingering as a ghost subscriber.

### 3. The stage retries only a resync denial, twice, ~30 s apart

A dropped WebSocket means the browser reconnects with a **new connection id**. During the server's
disconnect-detection window (roughly 30 s), the old connection can still look like the room's live
stage, so the reconnecting stage can transiently collide with its own stale claim. The web client
therefore distinguishes:

- **Fresh page join denial** — show the notice and do not retry; a genuine second stage should just
  see it.
- **Resync/reconnect denial** — retry the join up to **2 times, 30 s apart**, with the notice
  visible and dismissible. Once the old connection is reaped, the join succeeds and the normal
  full-snapshot resync continues.

This is a bounded UX remedy, not a security bypass: a fresh join still never displaces a live
stage, and dismissing the notice cancels any pending retry.

### 4. Idle rooms expire, persist `ClosedAtUtc`, then evict

`RoomGarbageCollector` sweeps the registry every **60 s**. A room with no live participants is
closed when its last activity is older than:

- **120 minutes** if it has ever had a participant (`JoinedRoomIdleMinutes`), or
- **30 minutes** if it never had one (`NeverJoinedRoomIdleMinutes`), so an abandoned `/stage` load
  cannot pin a code.

For each candidate the collector takes the room's `CommandLock`, re-checks membership and the
budget, writes `PartyRoom.ClosedAtUtc`, and only then evicts the room from the hot registry.
Activity is touched by joins, leaves, disconnects, and commands, so an active party is never
collected. Playback state alone does not keep an empty room alive; an empty room is reclaimed even
if a stale row says `Playing`. A persistence failure leaves the room live and logs a warning; the
next sweep retries.

### 5. Codes become reusable through a filtered unique index

The database index on `PartyRoom.Code` changes from unique over all rows to unique **only where
`ClosedAtUtc IS NULL`** (migration `20261128183924_AddRoomLifecycle`). Closed rows remain as
history while their code re-enters the generator's pool. This is the point of the close step: the
finite 279,841-code space must not be consumed permanently by every visit to the demo.

The provider-specific filter syntax is already handled in the model (`"ClosedAtUtc" IS NULL` for
PostgreSQL, `[ClosedAtUtc] IS NULL` for SQL Server), so both providers migrate the same rule.

### 6. Room creation is rate-limited per IP

`POST /api/rooms` gets a fixed-window per-IP policy:

- Default **6 rooms per 10 minutes**, configurable through `RoomRateLimit:PermitLimit` and
  `RoomRateLimit:WindowMinutes`.
- A non-positive `PermitLimit` disables the policy. The Playwright lane uses that switch
  (`RoomRateLimit__PermitLimit=0`) because long room-flow specs would otherwise share one bucket.
- The rejection handler is shared with the YouTube policies, so a limited request returns the same
  structured `429` + `Retry-After` shape everywhere.

The limiter partitions on `Connection.RemoteIpAddress` and returns a no-op partition when no
remote IP is available (tests and loopback scenarios already cover that path).

## Consequences

**Positive**

- A public visitor cannot seize stage authority by claiming a role. The worst a second stage can
  do is see a clear notice and keep using the local demo stage.
- Denied connections have zero standing: no snapshot, no membership, and `NotJoined` on every
  command. The contract is testable with one join plus one follow-up invocation.
- Idle demo traffic stops consuming the finite code space, and room codes recycle after close.
- Room creation has the same abuse bound as the existing YouTube surface, with one rejection
  handler and one configuration style.
- The claim and the collector reuse the room `CommandLock`, so there are no new lock orders or
  background races with queue/playback writes.

**Negative / Accepted risks**

- **Reconnect collision is visible for up to ~60 s.** The retry budget is two attempts at 30 s; a
  stage that reconnects exactly while its old connection is being reaped may show "another stage
  is connected" for one or two retry cycles. Accepted: the alternative is server-side grace logic
  keyed on an identity the anonymous demo does not have.
- **A malicious guest can still occupy the stage claim** by joining as `"stage"` first. The claim
  prevents a *second* stage, not a hostile first one. Accepted for an anonymous demo; the stage
  role can still only end/advance the queue, and the room is disposable.
- **Closed rooms are retained as history.** Their rows and queue items remain until a future
  retention job; the filtered index is what keeps them out of the code space. Accepted at
  party-demo scale.
- **The rate limit is per IP, not per person.** A NAT'd party shares one bucket; 6 rooms per 10
  minutes is ample for one stage load plus retries, and a larger event would tune the knob.
- **The collector's persistence failure path is the least-exercised branch.** It is intentionally
  fail-open (room stays live); unit coverage drives the happy path and the membership re-check,
  with the SQL failure branch noted in the Slice 6a review backlog.

**Governance**

- Slice 3 review **M2** and **M3** are **CLOSED** by this decision and its implementation.
- This ADR changes the join contract (`JoinAck.reason` carries `StageAlreadyClaimed` and a denial
  omits the snapshot), so the blueprint §4.3 is updated to match. The rest of the §4.3/§5.1
  contract is unchanged.
- The room lifecycle knobs live in `appsettings.json` / environment variables; the cloud profile
  keeps the documented defaults (120/30/60 s) and does not override them.

## Alternatives considered

| Alternative | Why rejected |
|---|---|
| Stage secret minted at room creation and carried by the stage URL | The only distribution channel in an anonymous demo is the room code itself. A secret printed on the stage screen is visible to anyone in the room, and putting it in the QR/URL would leak it to every phone that joins. No secret, no real boundary. |
| Bind the stage claim to the session token returned by `JoinRoom` | Tokens rotate on every join (including reconnects), so the claim would identify "the token issued to the connection that claimed", not a durable stage identity. It would still allow a hostile first claimant and would break the legitimate reconnect path. |
| Trust the first stage role forever and ignore disconnects | A closed laptop or a crashed tab would lock the room's stage permanently; the public demo has no admin path to clear it. |
| Give the denied stage a read-only snapshot so it can display the room | A snapshot is a membership-grade disclosure and lets the second stage render queue state it cannot act on; it also invites clients to treat denial as a soft state. The contract keeps denial total: no snapshot, no group, `NotJoined` afterwards. |
| Server-side reconnect grace by IP/user agent | The anonymous demo has no stable identity to match a new connection to the old one; IP is shared and spoofable at the edges. A bounded client retry is the honest fix. |
| Sweep rooms on every join instead of a background collector | Joins are the hot path and would pay a full-registry scan; a 60 s background sweep amortizes the cost and still frees codes promptly. |
| Keep the unique index over all rows and delete closed rooms | Deletion loses the review/history trail and needs cascade decisions for queue rows; a filtered unique index preserves history while recycling the code. |
| Cap total rooms instead of expiring idle ones | A cap turns a slow leak into an instant outage once reached; expiry addresses the actual cause (abandoned rooms), and the rate limit bounds the creation rate. |

## Validation plan

- `StageHubJoinTests` cover claim success, denial (failed ack + `HubError(StageAlreadyClaimed)`,
  no snapshot, no membership), `NotJoined` on a follow-up command after denial, claim release on
  disconnect, and rehydrated rooms starting unclaimed.
- `stageClaim.test.ts` covers the client's fresh-join no-retry path, the resync retry schedule
  (2 × 30 s), the dismissible notice, and duplicate `HubError` tolerance.
- `RoomGarbageCollectorTests` drive the injected `TimeProvider` and sweep interval through the
  120/30-minute budgets, the membership re-check, and the eviction path.
- `RoomRateLimitIntegrationTests` assert the 6/10-minute `429` + `Retry-After` behavior and the
  disabled-policy switch used by Playwright.
- The lifecycle migration is exercised by the provider matrix in CI (PostgreSQL and SQL Server),
  including the filtered unique index syntax; the Docker-gated tests run in CI rather than on a
  Docker-less laptop.
