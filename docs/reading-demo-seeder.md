# Reading demo seeder

The CLI loads the existing Reading Core v1 authoring manifest through EF Core. Use a disposable
PostgreSQL database named `bandup_demo_<name>` on a loopback host, with the current migrations
already applied. Set `BANDUP_DEMO_CONNECTION` in your local shell to that database's connection
string. Keep the value out of Git and avoid pointing the CLI at a local tunnel to a remote database.

The command requires the Development environment and `--local-demo`. In a dry run it builds
the same import plan and checks the target for conflicts inside a transaction without saving
changes. Import saves the plan in one transaction. Pack references produce stable IDs, so
repeating the command keeps exact matches and rejects conflicts. Existing mappings for the pack's
keys are checked before any writes. The seed author is a disabled ordinary account whose random
password is immediately discarded after hashing.

The Git Bash commands below run from the repository root.

```bash
python local-reference/reading-content-v1/BandUp-Reading-Content-v1/validate_content.py
dotnet build tests/BandUp.IntegrationTests/BandUp.IntegrationTests.csproj -c Release
dotnet test --project tests/BandUp.IntegrationTests/BandUp.IntegrationTests.csproj -c Release --no-build --no-restore -- --filter-class '*ReadingDemoSeederTests'
DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Default="${BANDUP_DEMO_CONNECTION:?Set a local bandup_demo_ connection string}" dotnet run --project src/BandUp.Api -c Release --no-build --no-launch-profile -- --seed-reading-content "$(pwd -W)/local-reference/reading-content-v1/BandUp-Reading-Content-v1/content.json" --local-demo --dry-run
DOTNET_ENVIRONMENT=Development ASPNETCORE_ENVIRONMENT=Development ConnectionStrings__Default="${BANDUP_DEMO_CONNECTION:?Set a local bandup_demo_ connection string}" dotnet run --project src/BandUp.Api -c Release --no-build --no-launch-profile -- --seed-reading-content "$(pwd -W)/local-reference/reading-content-v1/BandUp-Reading-Content-v1/content.json" --local-demo
```

New passages, lessons and exercises are drafts. Answer keys have no verifier and exercises have
no recorded approval. Lesson mapping rows are stored, but the learner queries ignore mappings
to draft lessons. The pack leaves media empty and uses the default Reading duration for new
passages. The seeder preserves Admin-managed media and duration on existing draft records.

The local HTTP importer uses the unified Admin question request to create or repair drafts
with `isVerified: false`. During reviewed publication it sends the full question with
`isVerified: true` after the existing reviewer checks and pack confirmation.
See the [Admin passage contract](admin-passages-api.md).

A learner demo using standard Reading and Trainer routes requires published passages with
verified keys and approved exercises. The current model has no demo provenance that can satisfy
those requirements without recording approval. To use the standard flows, have an authorized
human review the content and publish it through the Admin API. If review is unavailable, the
smallest safe alternative is a Development-only preview for the seeded drafts, clearly marked
unreviewed and excluded from the standard learner catalog and SRS.
