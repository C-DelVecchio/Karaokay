# ADR-016: Slice 8 cross-cutting hardening — absolute room GC, queue admission, reconnect storms, finale, and portfolio media

- **Status:** Accepted
- **Date:** 2026-12-03
- **Deciders:** Architect
- **Context level:** Slice 8 implementation / backend, web client, end-to-end tests, and portfolio docs
- **Related:** [ADR-004](004-dual-source-media-pipeline.md) (binary-media guard), [ADR-011](011-stage-claim-and-room-lifecycle.md) (stage claim and room lifecycle), [ADR-015](015-slice-8-android-stage-implementation.md) (companion Slice 8 Android stage), [ARCHITECTURE.md §4.3](../ARCHITECTURE.md#43-signalr-hub-contract) (hub contract), [ARCHITECTURE.md §5.1](../ARCHITECTURE.md#51-authoritative-playback-state-machine) (playback authority), [ARCHITECTURE.md §7](../ARCHITECTURE.md#7-phased-vertical-slice-implementation-roadmap) (Slice 8 scope and DoD), [PROJECT_STATE.md §2.11](../PROJECT_STATE.md#211-code-level-backlog-from-the-2026-11-30-re-audit) (backlog nit N-a)

## Context

Slice 8 is the final hardening pass in ARCHITECTURE.md §7. Slices 1–7 already shipped the room,
queue, playback authority, YouTube ingestion, cloud/self-host deployment, and native audio engine.
The remaining risks were operational rather than feature-level:

1. Idle-room GC closes participant-less rooms after 120 minutes (30 if never joined), but a room
   with one long-lived connection can live forever. A leaked stage/phone connection therefore pins
   a code and its in-memory state indefinitely.
2. Nothing bounds total queue length. Phones may enqueue library and YouTube items without limit,
   and both `JoinedRoom` snapshots and `GET /api/rooms/{code}` serialize the entire queue.
3. Reconnect coverage was a single join → disconnect → rejoin case. Stage-claim flapping multiple
   connections and a queue that changes during the reconnect window were untested.
4. The recruiter-facing Playwright journey did not exist as one end-to-end spec.
5. The README still had placeholder badges, no architecture diagram, no ADR index, and no demo
   media regeneration path. The Azure demo remains deploy-ready but undeployed, so a real live URL
   cannot be invented.
6. The phone remote showed a generic "could not be added" message for every failed enqueue, and the
   hub used "song not found" for all library failures, including a full queue.

## Decision

### 1. A 12 h absolute room-age cap that overrides idle state and live participants

`RoomLifecycleOptions.MaxRoomAgeHours` defaults to **12**; a non-positive value disables the cap,
matching the existing `RoomRateLimitOptions.PermitLimit <= 0` disable convention. The collector
closes a room when `now - CreatedAtUtc >= MaxRoomAge`, even when it has live participants and even
when it is not idle. The close follows the established path exactly: take `CommandLock`, re-check
registry identity, persist `ClosedAtUtc`, then remove the room. `RoomState.CreatedAtUtc` already
existed and `RoomStateMapper` already restores it from `PartyRoom.CreatedAtUtc`, so cold-start
rehydration keeps the real creation instant rather than resetting it at host start.

The with-participants override is deliberate. The cap is the hard guard against immortal/leaked
rooms, not another politeness threshold; an operator who leaves one stage connected forever must
not exhaust the finite four-letter code space. A party longer than 12 h is pathological, and the
room is recreatable from a phone in seconds. Idle budgets still handle ordinary abandonment, and a
room rehydrated after the cap is closed on the first sweep.

### 2. Queue admission cap, with full authoritative snapshots

`QueueOptions.MaxQueueLength` defaults to **50** (`<= 0` disables). `QueueService.EnqueueSongAsync`
checks the total queue length under the room command/sync locks and returns the existing
`HubErrorCodes.QueueFull`; both the library path and the YouTube path go through this method, so
the cached, downloading, and coalesced YouTube cases are all covered. YouTube's separate pending-
download caps remain unchanged.

Snapshots are **not** truncated or paginated. `BuildRoomSnapshot` still returns every queue row and
logs a warning if a legacy/over-cap room exceeds the limit. Truncating `RoomSnapshot` would change
the client contract (`queue` would no longer be authoritative), complicate sequence deltas, and
make display state silently wrong for older rooms. The admission cap is the real guard; payload
size is secondary to display correctness. A queue-specific options section was chosen over
extending `RoomLifecycle` because queue admission is not a room-lifetime concern.

### 3. Reconnect-storm coverage: snapshot convergence and one live stage claim

The Docker-gated integration suite now has two storm tests:

- **Reconnect storm.** A stable guest enqueues while a stage flaps repeatedly, transient guests
  join/disconnect, and four enqueues run concurrently. A gap client observes the first deltas, goes
  offline for the rest, then rejoins. The test asserts every stable delta is contiguous, the
  authoritative snapshot is at or ahead of the last observed sequence, a fresh rejoin matches the
  queue/sequence/playback fields, and the room ends with exactly one stage participant.
- **Stage-claim flap.** A second stage is denied while a live stage exists; the live stage is
  disposed, a replacement reclaims the claim with bounded retries, and after four cycles exactly
  one live claim remains.

The web unit layer also pins the two client-side behaviours: a rapid burst of sequence gaps
coalesces into exactly one in-flight resync (`createSingleFlight` in `sync.ts`), and repeated
`StageAlreadyClaimed` denials never reset the retry budget. No runtime bug was exposed; the
single-flight extraction is the production guard that makes the burst test meaningful.

### 4. Recruiter finale in the default Playwright lane; live lane unchanged

`e2e/recruiter-finale.spec.ts` opens a room-backed stage, joins from an emulated phone, enqueues
two synthetic demo songs, starts, and asserts the whole journey: Countdown → Playing → SongEnded →
automatic next-song Playing, sweep-fill canvas activity, and a live guide-vocal slider. It runs in
the hermetic default lane (API on `127.0.0.1:5255`, no yt-dlp shim) and records `data-phase` with a
`MutationObserver` because the `SongEnded` phase is a short local transition before the authority
advances.

The live lane is intentionally unchanged. `playwright.live.config.ts` is a single-spec cold-boot
smoke with a 90 s budget that exists to prove Azure scale-from-zero and SQL auto-pause; adding a
two-context, ~40 s natural-song journey would roughly triple that budget and make the weekly badge
flaky for a reason unrelated to cold boot. The finale therefore runs on the deterministic default
lane only.

### 5. Portfolio polish: real CI badge, honest live placeholder, text diagram, ADR index, generated GIF

- The README shows the real GitHub Actions CI badge for `C-DelVecchio/Karaokay`, workflow `ci.yml`,
  branch `main`. The live-smoke badge and URL remain clearly marked placeholders because the Azure
  demo is deploy-ready but not deployed and no operator has supplied the secrets.
- The architecture diagram is a Mermaid code block (text, reviewable in Git) rather than a binary
  image. It shows phones/stages connected to `StageHub`, then the API, database, media library, and
  optional YouTube pipeline.
- The README has an ADR index linking 001–016 and links the Slice 8 docs (`tv-checklist`,
  `ARCHITECTURE.md` §7, `PROJECT_STATE.md`).
- **GIF delivery is generator-only.** The binary-media guard (`check-binary-media.sh`) rejects
  tracked media-extension files over 100 KiB outside `public/demo-tracks`; a UI GIF is not a demo
  track, so committing one would violate the guard's intent even if a path trick allowed it.
  `src/clients/web/scripts/capture-demo-gif.mjs` drives the Playwright preview stack, records video,
  and converts with FFmpeg's palette filter to `artifacts/karaokay-demo.gif` (git-ignored). One
  command regenerates it; no binary is committed.

### 6. Clear phone copy for a full queue

`QueueFull` is mapped to one actionable transient notice in the phone's existing error banner
(`hubErrors.ts`, used by `useStageClient`). The hub's library-enqueue error message now distinguishes
a full queue from a missing song so non-web clients get the same clarity. The existing
`LobbyView` alert/banner and its dismiss behaviour are reused; no new notice component was added.

## Consequences

**Positive**

- No room can outlive the hard cap, even with a stuck stage or phone; the finite code space is
  protected without weakening normal idle collection.
- Queue growth is bounded at admission while `RoomSnapshot` stays a complete, stable contract.
  Older rooms are observable and warned about instead of silently truncated.
- Reconnect storms and stage-claim flaps have deterministic integration proof, not just a single
  happy-path reconnect.
- The recruiter journey is executable in CI with the same synthetic demo assets as the rest of the
  lane.
- The README shows real CI status, an honest live placeholder, a reviewable diagram, and an ADR
  index; demo media stays reproducible without binary commits.
- A full queue is explained to phones instead of surfacing as "song not found".

**Negative / Accepted risks**

- A legitimate party crossing 12 h loses its room mid-song. This is accepted and documented: the
  room is recreatable, and the cap is the only defense against immortal rooms.
- The absolute cap uses wall-clock creation time. Rehydrated rooms older than the cap close on the
  first sweep, which is intentional but means a long deployment outage can expire rooms.
- The admission cap applies per live in-memory room; a room rehydrated from a legacy database above
  the cap is not retroactively trimmed (snapshots log a warning).
- The 50-item default is a product judgement, not a measured optimum. Operators can tune or disable
  it through `Queue:MaxQueueLength`.
- The finale takes roughly the length of one demo song (~40 s). It is deliberately not part of the
  live lane, so the deployed-demo badge still measures cold boot only.
- No GIF is committed, so the README has no inline animation until an operator runs the generator
  and publishes it intentionally. This keeps C2/the binary guard intact.

**Governance**

- ARCHITECTURE.md remains the specification; this ADR records Slice 8 implementation decisions and
  is linked from the README ADR index.
- ADR-004 remains the media-policy decision of record; ADR-011 remains the lifecycle decision of
  record, extended here with the absolute cap.

## Alternatives considered

| Alternative | Why rejected |
|---|---|
| Keep only the idle-room budgets | A room with a live participant never idles; leaked connections would pin codes forever. |
| Treat the 12 h cap as another idle budget that still honors participants | Then the hard guard can be defeated by exactly the leaked/live connection it exists to bound. |
| Use a sliding activity window instead of creation time | Still lets an always-active room live forever; the requirement is an absolute ceiling. |
| Truncate snapshots at `MaxQueueLength` | Changes the authoritative snapshot contract and silently hides queue rows from older rooms; display correctness matters more than payload size. |
| Paginate the queue in both snapshots and deltas | Large contract change across web, Android, and tests for a scale this app never reaches; the admission cap removes the source of unbounded growth. |
| Use a database limit or unique constraint for queue length | Cannot serialize live per-room commands cheaply and would surface as a persistence failure instead of a `QueueFull` hub error. |
| Put `MaxQueueLength` inside `RoomLifecycleOptions` | Mixes lifetime and admission concerns; a `Queue` section mirrors the existing per-concern options style. |
| Run the finale in the live lane | The live lane intentionally budgets only cold-boot proof; a 40 s song journey would triple the weekly runtime and add unrelated flake risk. |
| Commit a small GIF under `public/demo-tracks` to satisfy the guard's allowlist | The allowlist exists for demo audio/lyrics, not UI media; using it as a loophole violates C2's intent. |
| Commit a GIF under a non-media extension or force-push it | The guard is the enforcement of a repository rule; bypassing it is not a documented exception. |
| Show the hub's raw server message for `QueueFull` | The old library message said "song not found", which is actively misleading when the queue is full. |

## Validation plan

- **Room GC:** unit tests cover never-joined/joined idle budgets, live-participant protection, the
  exact 12 h boundary, cap-over-idle precedence, the live-participant override, disabled cap, and
  the persist-before-evict order. Docker-gated integration covers both the original idle close and
  a cap close with a connected guest.
- **Queue cap:** unit tests cover rejection at the cap, disabled cap, the YouTube path rejecting
  before a download row exists, and the full legacy snapshot above the cap. A Docker-gated hub test
  fills the room to 50, asserts the next `EnqueueLibrarySong` returns `QueueFull` plus
  `HubError(QueueFull)`, and verifies both REST and a fresh join still see all 50 rows.
- **Reconnect storms:** Docker-gated integration tests for stage/guest flapping plus a gap client,
  contiguous stable deltas, final snapshot convergence, and exactly one live stage claim; Vitest
  covers a gap burst producing one in-flight resync and repeated claim denials preserving the retry
  budget.
- **Finale:** the default Playwright lane runs `recruiter-finale.spec.ts` and asserts the phase log,
  canvas pixel/motion probes, and guide-vocal gain changes. The live lane remains the single
  cold-boot smoke.
- **Portfolio:** the README links are checked by review; `check-binary-media.sh` stays green because
  the generator writes only ignored artifacts. CI remains the source of truth for the real badge.

## Addendum — 2026-12-03 post-audit fixes

The independent Slice 8 audit returned **BLOCK**. This addendum records the backend/web resolutions
without rewriting the decisions above.

- **S4 — recruiter finale flakiness.** The spec no longer waits for the transient `SongEnded` phase.
  After the first song starts it waits for the durable signal that the room advanced: the stage's
  `data-queue-item-id` changes to the next queue item, followed by `data-phase="playing"` and the
  next song title. The phase log is now a non-asserting `phase-trace` annotation, and the canvas and
  guide-vocal assertions are unchanged. The default lane was run three times after the change; all
  three passed with the finale alongside the other specs.
- **S5 — soft-nudge reset (web).** `useStageVideo` now uses the pure `softNudgeDecision` latch from
  `videoSync.ts`: entering the 40–120 ms band sets one rate and a fixed 5 s deadline, in-band ticks
  hold that rate without extending the deadline, and at the deadline the element returns to 1× and
  requires the drift to leave and re-enter the band before another nudge. Vitest pins the enter,
  hold, expiry, re-arm, and hard-seek/pause/dead-band resets. The Android agent applies the matching
  semantics in `VideoPacing`.
- **S7 — silent max-age eviction.** `RoomGarbageCollector` now injects the typed
  `IHubContext<StageHub, IStageHubClient>` (the same broadcast seam as `QueueService`) and sends
  `RoomClosed(reason)` to the room group before eviction. Max-age and idle closes use distinct
  reasons. The browser stage shows the reason in an alert banner and drops its stale snapshot; the
  phone resets to the join screen with the reason in its existing error notice. Unit tests assert
  the broadcast reason/group and the Docker-gated lifecycle test still covers the close path.
- **N6 — warning flood.** The over-cap snapshot warning is now one-shot per over-cap episode, using
  thread-safe state on `RoomState`; it re-arms when a snapshot observes the queue back at or below
  the admission cap.
- **N7 — test naming honesty.** The integration test is renamed
  `RapidStageFlapAndGuestChurnConvergeOnTheAuthoritativeSnapshot`, and its comment now states that the
  stage flaps and guest churn are serialized while the enqueue batch is the one concurrent phase.
  The word “storm” in §3 and the validation plan above is historical shorthand for rapid flap/churn,
  not a claim of many simultaneous clients; the corresponding web unit tests cover burst coalescing,
  not a concurrency benchmark.

## Addendum — 2026-12-03 round-2 re-audit

The re-audit verdict is **SHIP-WITH-NITS**. This addendum supersedes the first addendum's S5
description and records the remaining backend/web nits.

- **S5 — web re-arm semantics aligned with Android.** The first addendum described the web latch as
  requiring the drift to leave the band before another nudge. That converges too slowly: a steady
  in-band drift could get one window and stall. `softNudgeDecision` now re-arms on the next in-band
  tick after the 5 s deadline (the expiry tick returns to 1×, then a fresh window takes the current
  drift sign). Each window corrects ~25 ms at ±0.005, so persistent drift converges in bounded
  steps, matching Android `VideoPacing`. Hard-seek behavior is unchanged, and a pause/dead-band tick
  still clears the latch. Vitest pins enter, hold, expiry, re-arm-in-band across consecutive
  windows, and hard-seek/pause/dead-band resets.
- **GC broadcast-failure resilience.** The `RoomClosed` send is now wrapped in its own try/catch:
  a failed hub group is logged and collection proceeds to eviction instead of leaving an already
  persisted-closed room live until a later sweep. A unit test uses a throwing broadcast double and
  asserts the room is still evicted.
- **Idle-close reason coverage.** A unit test now asserts the idle sweep broadcasts the distinct
  `IdleClosedReason` (the max-age reason was already pinned), so both room-lifecycle reasons are
  covered.
