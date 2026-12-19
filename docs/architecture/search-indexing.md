# Card 4 automatic indexing

The worker treats each message as a request to reconcile a source identity with PostgreSQL. The
message contains only the source kind and UUID. The same workflow runs from a database sweep.
Both paths share one indexing slot per worker. RabbitMQ prefetch is one, and the sweep submits
work directly without publishing messages.

## Mutation coverage

| Mutation | Signal |
|---|---|
| Publish a Reading passage or revision | Published passage ID |
| Publish a revision that archives its predecessor | Both passage IDs |
| Delete a draft passage or archive a published passage through deletion | Passage ID |
| Publish, edit, archive, or delete a lesson | Lesson ID |
| Insert, edit, delete, or reorder lesson examples | Parent lesson ID |

Draft-only Reading edits and creation are picked up when published. Successful idempotent
commands can send a duplicate signal. The command pipeline buffers notifications inside the
transaction and releases them after commit. A failed command or rollback discards the buffer.
Publishing uses the existing confirmed, mandatory RabbitMQ publisher. Each signal has its own
deadline. A failure is logged and the committed database change remains discoverable by the sweep.
The commit-to-publish window is recoverable without an outbox.

The durable queue is `bandup.search.indexing.v1` on `bandup.jobs`, bound to
`search.source.changed.v1`. Its ready backlog is limited to 1,024 messages and RabbitMQ can
discard the oldest signals on overflow. Duplicate, lost and out-of-order signals are safe because
the database remains authoritative. Queue delivery and inference may repeat.

## Reconciliation and writes

The indexing workflow runs directly from hosted services, outside the application command pipeline.
It reads the active processing generation and a canonical source snapshot, then skips a matching
index or builds chunks and embeddings. Each batch stays within the encoder's configured item and
aggregate character limits and has at most eight inputs. Input order is preserved and result count,
dimension, finiteness, and processing identity are checked. The CPU encoder also checks for an
ambient transaction and an active transaction on its scoped EF context.

Only final index writes take locks. Lock order is the processing-authority row in shared mode,
the source advisory lock, the publication owner, then lesson examples in ID order. Replacement
revalidates the live fingerprint and revision before replacing the complete index atomically.
Removal checks current eligibility under the same locks. An old cleanup signal cannot erase a
newly published index. A concurrent authoritative activation blocks final writes and vice versa.
Source changes trigger a bounded reread. Cancellation leaves an interrupted delivery unacknowledged
for redelivery when its channel closes.

Each sweep rotates across four keyset streams, published passages, published lessons, indexed
passage IDs, and indexed lesson IDs. Index-owner streams include orphaned or ineligible sources.
At the start of each pass, PostgreSQL returns the highest eligible UUID for that stream. The
worker keeps that boundary across scheduled cycles and pages in the same PostgreSQL UUID order,
strictly after its cursor and up to and including the boundary. Higher UUIDs arriving during a
pass are picked up by a later pass. A deleted boundary row does not prevent completion.

When the remaining range is empty, the stream clears its cursor and boundary and starts another
pass in a later cycle. A publication that becomes eligible behind the cursor, or a failed source
whose fault is corrected, can be reconciled on the next pass that reaches it. The bounded pass
allows that revisit even when higher UUIDs keep arriving. A worker retains at most one page per
stream. Cursors and boundaries are process-local. Restarting begins at the lowest UUID again,
so frequent restarts can delay coverage later in a large corpus. Recovery requires a compatible
worker to make progress through the passes. There is no fixed repair time. Sweeps run serially
within each worker. Multiple workers can perform redundant inference, and the database guards
their writes.

## Failure handling

| Delivery outcome | Behavior |
|---|---|
| Indexed, already current, or now ineligible | Acknowledge |
| Bad message schema, kind, or empty UUID | Reject |
| Transient overload, attempt timeout, database connection failure, serialization failure, or deadlock | Retry within the delivery budget with 2, 4, 8, then 16 second delays |
| Retry budget exhausted, invalid input, or permanent processing failure | Log and acknowledge. The published-source and indexed-owner streams recover outstanding work after the fault is corrected |
| Source or chunk budget exceeded | Log the source identity and limit, defer without immediate retry, and revisit during reconciliation |
| Processing generation changed or worker is incompatible | Leave the delivery unacknowledged and reconnect only after the local version is compatible |
| Shutdown or broker disconnect during processing | Cancel and leave unfinished delivery for broker redelivery |

The broker consumer uses no Redis message-ID cache. Current source and index state provide
idempotency without suppressing a later change. A broker outage leaves the database sweep running.
Permanent artifact or encoder configuration failures at startup prevent the explicitly enabled
indexing services from consuming. Runtime failures identify the source, disposition, exception type,
elapsed time and attempt without logging inputs or vectors.

## Activation, rollout, and rollback

Apply the normal EF migrations first. The new `search.processing_authority` table permits a
single row and starts empty. It contains the model, model revision, encoder version (graph and
tokenizer pins and preprocessing revision), chunker version, and a UUID generation. Workers never
change it at startup. Use identical processing settings on the command host and the intended workers.
The operator needs database migration or write access for the corresponding operation.

Run these commands with the intended worker configuration and pinned artifacts available:

```bash
dotnet run --project src/BandUp.Worker -- search-version
dotnet run --project src/BandUp.Worker -- activate-search-version none
dotnet run --project src/BandUp.Worker -- activate-search-version "$EXPECTED_SEARCH_GENERATION"
```

Use `none` only for first activation. For a rollout, provision and verify the new worker artifact
and settings, set `EXPECTED_SEARCH_GENERATION` to the current UUID, then activate the new identity.
Workers with the previous version stop taking search deliveries when they detect the mismatch.
In-flight old-generation writes fail the final authority check. The new workers backfill incompatible
rows. Existing rows with the same model, processing identity and current fingerprint are reusable.
For rollback, start the prior compatible configuration and explicitly activate its identity using
the current generation as the expected UUID. This creates a fresh generation even when returning to
the same processing identity. Availability during reindexing depends on progress through the corpus.

## Configuration and backfill

Configure these keys under `AI:Retrieval:Indexing`. Use double underscores for environment variables.

| Key | Default | Scope |
|---|---|---|
| `Enabled` | `false` | Worker consumer and sweep |
| `PublishNotifications` | `false` | API post-commit signals when using RabbitMQ |
| `PublishTimeout` | `00:00:02` | Maximum time per post-commit signal |
| `Interval` | `00:01:00` | Delay after a sweep cycle |
| `AttemptTimeout` | `00:01:00` | Time budget per admitted source attempt |
| `PageSize` | `16` | Keys per page, up to 128 |
| `SourcesPerCycle` | `16` | Attempted source keys per cycle, up to 1,024 |
| `SourceAttempts` | `2` | Live snapshot attempts per admitted job, up to 5 |
| `DeliveryAttempts` | `3` | RabbitMQ attempts per delivery, up to 5 |

Set `AI:Retrieval:Embedding:Enabled` and `ArtifactPath` on indexing workers. The encoder's
native batch size defaults to eight. The worker disables reranking. A configured but disabled
indexing worker does not resolve the encoder. Once a compatible active identity exists, enabling
the worker starts backfill automatically. The 60-second interval is a scheduling default. Repair
time also depends on corpus size, processing budgets, inference latency, and outages.

## Phase 4 boundary

Retrieval must filter to the active processing identity and validate the specific candidate
generation against current publication, revision, fingerprint and caller authorization before
using any text or citation. These checks must share a coherent database snapshot. Some index rows
can lag content changes until reconciliation. Phase 4 also owns query and retrieval orchestration.

## Per-source indexing budget

The approved MVP pack uses passages of roughly 350 words and five examples per lesson.
The indexing budget leaves room for longer educational material while bounding one job
on the shared 4-vCPU, 8-GB host:

| Limit | Maximum |
|---|---:|
| Source text, including title, body, examples and their separators | 32,768 UTF-16 code units |
| Worked examples | 32 |
| Chunks | 128 |
| Combined chunk text, including overlap | 65,536 UTF-16 code units |

PostgreSQL checks up to 98,304 UTF-8 bytes and 33 example rows before transferring the
projection. C# then checks the exact UTF-16 total. The guard and projection use a coherent
snapshot or the existing publication locks. The chunker rejects the whole job if its
limits are exceeded, before an embedding batch or index replacement. The 128-vector
ceiling bounds retained 384-float vector payloads to 192 KiB per indexing attempt before
persistence copies and array overhead. Existing per-batch limits and the worker's single
job slot still apply. Inference remains outside the index transaction.

Oversized jobs are deferred with no partial index. An older physical index can remain
until the source is shortened or removed. Live validation skips sources that exceed the
projection budget and continues to reject stale fingerprints. Edit or split oversized
material through the normal authoring workflow. The next eligible reconciliation pass
can index the whole source. This budget does not change authoring or publication rules.

WordPiece allocation optimization, shared VPS measurements, and NU1903 remediation
remain separate work.
