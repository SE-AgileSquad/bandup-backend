# Card 4 search persistence

Phase 2 provides source lookup, chunk planning, and index maintenance through the Application
interfaces `ISearchSourceReader`, `ISearchChunker`, and `ISearchIndexStore`. The shared PostgreSQL
database uses a separate `search` schema. The Content and Learning source adapters own the
publication projections and the row locks that protect them. API and Worker share the registrations.
Planning chunks reads the pinned local tokenizer without creating an ONNX session.

## Tables and processing identity

| Table | Contents | Keys and indexes |
|---|---|---|
| `search.indexed_sources` | UUIDv7 primary key, source kind and UUID, Reading revision, SHA-256 fingerprint, model repository and revision, encoder version, chunker version, UTC `indexed_at` | Unique source kind and UUID, processing-version lookup index |
| `search.search_chunks` | UUIDv7 primary key, owner, zero-based ordinal, exact text, `vector(384)`, generated English `tsvector`, inclusive model token count, citation field, optional example ID, citation start and length | Cascading owner FK, unique owner and ordinal, GIN on `search_text` |

The migration adds both tables and indexes. PostgreSQL already has the `vector` extension from
the initial migration. The generated full-text value uses `to_tsvector('pg_catalog.english',
text)`. Start with exact cosine distance (`<=>`) over eligible, version-compatible rows. The
database constrains source, ordinal, citation and fingerprint shape, and rejects zero vectors.
The store validates complete chunk ownership, exact text and citation, vector dimension and finite
components. pgvector also rejects non-finite vector values. Publication identities are polymorphic.
Their lifecycle is managed by their owning module, and their current eligibility is checked by the
source adapter.

One index entry per source records the full processing version. The encoder version includes the
managed preprocessing version and the SHA-256 pins for the graph and tokenizer. Bump that version
for an incompatible inference or preprocessing change. Bump the chunker version for changes to
projection, fingerprint canon, locator interpretation or chunking rules. Reindex before admitting a
new version into ranking. During a rollout, the candidate set must filter on every version field
before comparing embeddings. Use the same raw-character settings that determine the chunker version
on API and Worker, even when either process leaves an inference model disabled.

## Publication and citations

- **Reading passage** uses only the published revision's title and exact body. A new revision has
  its own ID and starts as a draft. Publishing it archives the previous revision through the
  current publishing workflow. A passage citation carries the revision's own ID and version.
- **Lesson** uses the published title, body, and learner-visible worked examples. Each example is
  ordered by sort order and ID and uses the canonical text `EvidenceSentence + "\n" + Paraphrase`.
  The example belongs to the published lesson and has no separate publication state.
- The projections never select question prompts, answer keys, grading explanations, attempts,
  user information, authoring notes, rights metadata, practice answers, or unrelated tables.
  Draft, archived, deleted and missing sources yield no snapshot.

The fingerprint hashes a versioned UTF-8 JSON projection of the source identity, revision and
exact ordered fields. For an example it also includes the example ID, sort order and evidence
field length, so an edit or a changed boundary between evidence and paraphrase invalidates the
index even if some displayed text stays the same. Lesson edits under the same ID require no
timestamp bump for detection.

Each chunk has its source key and a zero-based ordinal. The citation field selects `Title`,
`Body` or `Example`. An example citation names the example ID. Start and length are UTF-16
code units into the corresponding original canonical field. Whitespace trimmed from the edges
does not shift saved offsets. For example, `"  Tigers hunt.\n\nThey rest."` yields two body
chunks at offsets 2 and 16. A worked example stays separate from every other example and from
the lesson body.

## Chunk budgets

The pinned MiniLM tokenizer measures every emitted chunk. Counts include the encoder's two
special tokens and there are no text prefixes. The target is 180 tokens and the hard cap is
220. Blank lines and Markdown headings separate sections. A short section fits as one chunk.
For long sections, prefer a nearby sentence end, then a whitespace boundary, then a Unicode
scalar boundary. Each cut is verified with the actual tokenizer because token counts can change
when a word is split. Contiguous chunks in the same section reuse up to 20 text tokens where a
whole-word suffix fits. Empty or whitespace-only sections yield no chunks. Long inputs continue
until all non-whitespace content has been covered.

The raw document cap is the minimum of 4,096 UTF-16 code units, the encoder and reranker text
limits, and half the reranker's aggregate limit (rounded down, with a one-code-unit minimum).
The cap is part of the chunker version. During retrieval, cap each rerank query at 220 tokens
including single-sequence specials and enforce raw and aggregate limits independently. The
pinned tokenizers share the same WordPiece and preprocessing behavior. With both sequences at
220 tokens, the pair has at most 439 tokens with pair specials, below the 512-token limit.
Phase 3 splits indexing embedding batches by item and aggregate budgets. Phase 4 owns
reranking orchestration and must handle configurations that cannot fit a query and a document.

## Replacement and retrieval safety

Read a snapshot, construct its chunk set, and obtain embeddings outside the transaction.
`ReplaceAsync` verifies that the complete supplied chunk set matches the canonical plan and
copies and validates the vectors before acquiring locks. It then uses a short Read Committed
transaction.

1. A transaction-scoped advisory lock serializes replace and remove for the source key, including
   the first write.
2. A passage replacement locks its passage row. A lesson replacement locks the lesson and its
   existing example rows. The parent `FOR UPDATE` lock conflicts with the FK key-share lock
   needed by a new example. Existing example locks also cover child-only edits and deletions.
3. Reread the current publication and fingerprint while holding the locks. If the owner row is
   missing, ineligible or changed, return `SourceChanged`. An identical indexed version returns
   `AlreadyCurrent`.
4. Delete the old index owner (cascading its chunks), insert the new complete version, and commit.
   Failure rolls the replacement back. Conditional removal takes the same advisory and publication
   locks, then checks live eligibility. Phase 3 also holds the active processing generation through
   each final write.

PostgreSQL may detect a deadlock if an existing writer takes content locks in the opposite order.
The failed transaction rolls back. Phase 3 retries known transient transaction failures with a
fresh source read and checks live index state before repeating work.

Publication can change immediately after indexing commits. Index rows are never an access grant.
Phase 4 must require the current publication, exact current fingerprint and revision, compatible
processing version, and the caller's current source permissions before returning any text or
citation to a learner or sending it to reranking or the Assistant. Check candidates against live
projections using a coherent database snapshot. Exclude stale rows from the eligible result set and
allow candidate expansion when stale rows consume the initial candidate slots.

Phase 3 implements eligible-source enumeration, RabbitMQ consumers, retry policy, reconciliation,
and embedding execution. See [automatic indexing](search-indexing.md). Phase 4 owns retrieval
orchestration. Before introducing HNSW, measure exact cosine
latency and corpus size. A later migration can add an HNSW index with `vector_cosine_ops` after
measuring recall under eligibility and version filtering. Plan the build as maintenance work and
keep exact cosine available as a reference and fallback.

## Follow-up verification

Track the near-limit WordPiece allocation inefficiency, enabled-model readiness (F4), complete
artifact-distribution integrity (F5), Linux ONNX parity, combined host resource measurements,
and the formal retrieval acceptance benchmark. The existing `NU1903` cryptography advisory is
tracked separately.

Run the following from the repository root in Git Bash after resolving the separate NuGet
advisory. The integration fixture starts a disposable pgvector PostgreSQL container and applies
the actual migrations. It never uses the development connection string.

```bash
dotnet build tests/BandUp.UnitTests/BandUp.UnitTests.csproj -c Release && dotnet tests/BandUp.UnitTests/bin/Release/net10.0/BandUp.UnitTests.dll -namespace BandUp.UnitTests.Features.Search
BANDUP_ONNX_TEST_MODELS="$(pwd -W)/tools/retrieval/.local/models" dotnet tests/BandUp.UnitTests/bin/Release/net10.0/BandUp.UnitTests.dll -namespace BandUp.UnitTests.Features.Search
dotnet build tests/BandUp.IntegrationTests/BandUp.IntegrationTests.csproj -c Release && dotnet tests/BandUp.IntegrationTests/bin/Release/net10.0/BandUp.IntegrationTests.dll -class '*SearchPersistenceTests'
dotnet ef migrations has-pending-model-changes --project src/BandUp.Infrastructure --startup-project src/BandUp.Infrastructure
```
