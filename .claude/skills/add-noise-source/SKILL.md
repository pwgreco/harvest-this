---
name: add-noise-source
description: Step-by-step workflow for adding a new noise module/source (INoiseSource) to harvest-this, including corpus, safety, tests, wiring, and docs. Use when the user asks to add a new kind of decoy activity or implement one of the modules from docs/ARCHITECTURE.md.
---

# Add a noise source

1. **Check the design.** Read the Modules table in docs/ARCHITECTURE.md and see how fauxx handles
   this module. Porting fauxx code or data is allowed (both AGPL), but record it in THIRD_PARTY_NOTICES.md. If the module needs
   an open design question in docs/ROADMAP.md answered, stop and ask the user.

2. **Corpus.** Put any word list or URL list in `src/HarvestThis.Core/Data/<name>.txt`, one entry per
   line, with `#` comments. It is embedded automatically. Load it with `EmbeddedData.ReadLines("<name>.txt")`.
   Every entry must be benign and outside the sensitive categories in CLAUDE.md guardrail 5. Record
   where third-party lists come from and their license in a header comment.

3. **Source.** Create `src/HarvestThis.Core/Sources/<Name>NoiseSource.cs`, implementing `INoiseSource`:
   - pure: no I/O, no clock, randomness only from the `Random` argument
   - add a constructor parameter that overrides the corpus, so tests can inject one
   - a short stable `Name` (e.g. `"cookies"`)
   - if it needs a new `NoiseKind`, add it to `NoiseAction.cs`

4. **Tests.** Create `tests/HarvestThis.Core.Tests/Sources/<Name>NoiseSourceTests.cs`, following
   `SearchQueryNoiseSourceTests`, with at least these tests:
   - the same seed gives the same sequence
   - the output has the right shape (kind, URL host, query)
   - **2000 samples from the default corpus all pass `SafetyFilter`**
   - the output varies

5. **Executor.** If the module needs a new way to perform actions (WebView2, DNS), add an
   `INoiseExecutor`. Put it in Core if it's cross-platform, otherwise in Tray. Never bypass `RateLimiter`.

6. **Wire up.** Register the source in the `NoiseEngine` construction in
   `src/HarvestThis.Tray/TrayContext.cs`.

7. **Docs.** Update the module's Status in the docs/ARCHITECTURE.md Modules table, and tick the
   roadmap item if one is done.

8. **Verify.** Run `scripts/check.sh`. Then use the `guardrails-reviewer` agent, and the
   `noise-realism-reviewer` agent if the source generates content.
