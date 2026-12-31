# AGENTS.md

> **Keeping docs current**: If you discover that information in this file,
> in `docs/`, or in `docs/adrs/` is outdated, incomplete, or contradicts
> the actual codebase, **propose updates** as part of your changeset.
> Documentation should stay in sync with the code — treat it as a living
> reference, not a frozen snapshot.

wham — foundational .NET library (`WarHub.ArmouryModel`) and CLI tool for wargame
datafile management, with a BattleScribe-spec conformant roster engine.

## Stability & compatibility

This project is **experimental**. Breaking changes to public APIs, interfaces,
and project structure are expected and encouraged when they improve the design.
There is **no backwards compatibility requirement** — do not hesitate to rename,
remove, or restructure types, methods, or namespaces when it makes the codebase
cleaner or more correct. Prefer the right design over preserving the current API
surface.

## Build & test

```bash
git submodule update --init                            # first time (required)
dotnet restore && dotnet build                         # build all
dotnet test                                            # all tests
dotnet test tests/WarHub.ArmouryModel.RosterEngine.Tests/  # conformance only
dotnet test tests/WarHub.ArmouryModel.Concrete.Extensions.Generators.Tests/  # generator/analyzer tests
dotnet build -c Release                                # warnings are errors here; CI runs it too
dotnet pack                                            # NuGet packages (Release mode)
```

## Architecture

### Source model (4-layer, Roslyn-inspired)

```
XML file → DTO (*Core) → SourceNode tree → SourceTree
                              ↓
                  Compilation.AddSourceTrees()
                              ↓
                  Binder chain resolves IDs → Symbol
                              ↓
                  ISymbol public API
```

| Layer | Path |
|-------|------|
| DTO + immutable trees | `src/WarHub.ArmouryModel.Source/` |
| BattleScribe XML (de)serialization | `src/WarHub.ArmouryModel.Source.BattleScribe/` |
| Source Generator (`*Core` → `SourceNode`) | `src/WarHub.ArmouryModel.Source.CodeGeneration/` |
| ISymbol public API, Binder, Diagnostics | `src/WarHub.ArmouryModel.Extensions/` |
| Symbol implementations, lazy binding | `src/WarHub.ArmouryModel.Concrete.Extensions/` |
| Symbol source generators + analyzer | `src/WarHub.ArmouryModel.Concrete.Extensions.Generators/` |

### Roster engine (protocol-based, conformance-tested)

Works directly with `Protocol*` types from BattleScribeSpec.TestKit, not with
SourceNode/ISymbol. The compilation pipeline integrates effective entries and
constraint evaluation via `CompletionPart` phases:

```
WhamRosterEngine (IRosterEngine)
├── EntryResolver      — flatten entries, merge links, resolve info
└── EffectiveContainerEntrySymbol (abstract base)
    ├── EffectiveEntrySymbol        — selection entry effective wrapper
    └── EffectiveForceEntrySymbol   — force entry effective wrapper
    ├── EffectiveEntryCache — lazy cache, owns ModifierEvaluator
    │   └── CollectEffectiveResources() — single-pass resource resolution
    ├── EffectiveProfileSymbol — IProfileSymbol with modifier-applied characteristics
    ├── EffectiveRuleSymbol    — IRuleSymbol with modifier-applied description
    └── ModifierEvaluator      — apply modifiers, evaluate conditions, resolve scopes

Symbol completion pipeline (CompletionPart phases):
  Members → MembersCompleted → EffectiveEntries → CheckReferences → CheckConstraints
  (Bound reference fields are self-completing via Interlocked.CompareExchange)
  (RosterSymbol overrides EffectiveEntries + CheckConstraints phases)

ConstraintEvaluator (Concrete.Extensions) — symbol-layer constraint validation
StateMapper (RosterEngine.Spec) — thin Symbol→Protocol mapper (~140 LOC)
  Reads only the public Symbol API surface — no SourceNode access.
```

| Component | Path |
|-----------|------|
| WhamRosterEngine | `src/WarHub.ArmouryModel.RosterEngine/WhamRosterEngine.cs` |
| EntryResolver | `src/WarHub.ArmouryModel.RosterEngine/EntryResolver.cs` |
| Roster load / export / reload | `src/WarHub.ArmouryModel.RosterEngine/RosterLoader.cs` (see `docs/roster-engine.md`) |
| ConstraintEvaluator | `src/WarHub.ArmouryModel.Concrete.Extensions/Symbols/ConstraintEvaluator.cs` |
| StateMapper | `src/WarHub.ArmouryModel.RosterEngine.Spec/StateMapper.cs` |
| Effective symbols | `src/WarHub.ArmouryModel.Concrete.Extensions/Symbols/Effective/` |
| Conformance tests | `tests/WarHub.ArmouryModel.RosterEngine.Tests/ConformanceTests.cs` |

### Workspace layer (multi-roster management)

```
WhamWorkspace (owns all mutations, fires all events)
├── CatalogueCompilation (shared, rebuilt when catalogues change)
├── CatalogueTrees: ImmutableDictionary<DocumentId, SourceTree>
├── Version: long (incremented on every state change)
├── Per-roster (internal RosterDocumentState):
│   ├── CompilationTracker (lazily rebuilds RosterCompilation)
│   ├── RosterEditor (internal, undo/redo stack)
│   └── DocumentId (stable identity)
├── Events: WorkspaceChanged (EventHandler<WorkspaceChangedEventArgs>)
└── Background diagnostics (Task-based, snapshot-then-compute)
```

Workspace owns all roster mutations — no public `GetEditor()`. Consumers use
`ApplyOperation()`, `Undo()`, `Redo()` on the workspace. This ensures all
state changes fire events and prevents stale editor references.

Path: `src/WarHub.ArmouryModel.EditorServices/`

### External dependency

| Path | What |
|------|------|
| `lib/battlescribe-spec/` | Git submodule — conformance specs + TestKit |
| `lib/battlescribe-spec/specs/{category}/{id}.yaml` | YAML conformance specs |
| `lib/battlescribe-spec/src/BattleScribeSpec.TestKit/` | TestKit: IRosterEngine, SpecRunner, Protocol types |

## Code conventions

- **C# latest**, nullable enabled, implicit usings
- **Target frameworks**: libraries, the `wham` tool and the tests multi-target
  `net10.0;net11.0` (`WhamTargetFrameworks` in `Directory.Build.props`), so the
  packages serve both supported runtimes and the tests run on both. Use
  `<TargetFrameworks>$(WhamTargetFrameworks)</TargetFrameworks>` in new projects;
  generators stay on `netstandard2.0`. Building needs the .NET 11 SDK, and
  running the net10.0 tests needs the .NET 10 runtime as well
- **4-space indent** for `.cs`, 2-space for `.xml`/`.json`/`.csproj`
- **TreatWarningsAsErrors** in Release builds. CI builds the whole solution in Release,
  tests and internal projects included, so a warning anywhere fails it (the one exemption is
  CS0109 in Concrete.Extensions, set in its project file)
- **AnalysisMode=All** for established library projects
- **AnalysisMode=Default** for ported projects (Extensions, Concrete.Extensions, EditorServices)
- **Central Package Management**: all package versions in `Directory.Packages.props`
- **xUnit v3** for tests, **FluentAssertions** `[7.x, 8.0)` for assertions.
  The v3 projects reference `xunit.v3.mtp-off`: `dotnet test` runs the whole
  solution through VSTest, and the remaining xunit v2 projects cannot run on
  Microsoft.Testing.Platform (see #331)
- **Nerdbank.GitVersioning** for version numbers from git history

## Project groups

**NuGet packages** (IsPackable=true, strict analysis):
Source, Source.BattleScribe, ProjectModel, Workspaces.BattleScribe, Workspaces.Gitree, CliTool (`wham` dotnet tool)

**Internal** (IsPackable=false, relaxed analysis):
Extensions, Concrete.Extensions, Concrete.Extensions.Generators, EditorServices, RosterEngine, RosterEngine.Spec, Phalanx.SampleDataset

**External submodule**: BattleScribeSpec.TestKit (from `lib/battlescribe-spec`)

## Conformance testing

- Specs in `lib/battlescribe-spec/specs/roster/{category}/{id}.yaml`, read from disk: the
  test project copies the submodule's `specs/` folder next to the test assembly, so an
  `expectedFile` step finds its snapshot beside the spec. wham's own snapshot is the
  `{id}.{stepId}.wham.ros` override; without one the spec is held to the NewRecruit base.
  The gamedata specs under `specs/gamedata/` are listed too and reported as skipped
  (wham's adapter runs roster specs only)
- Engine name: **"wham"** (registered in `ConformanceTests.cs`)
- Per-engine overrides: specs can have `engines.wham:` section for wham-specific expectations
- Error format: `on: '<kind> ${{ steps.<step>.<output> }}', from: 'entryId/constraintId'`.
  `on:` names the roster NODE the engine raised the error on (`ValidationErrorState.RaisedOnType`
  plus `RaisedOnId`, a node id minted per run), never a catalogue entry; `roster` and `group`
  are written bare. `ConstraintEvaluator` raises each validation diagnostic on a symbol
  (`RosterValidationDiagnosticInfo.RaisedOn`: roster, force, category node or selection) and
  `StateMapper` reports that symbol's id; where BattleScribe raises nothing (an uncategorised
  root entry), the base expectation is the entry's first selection
- Step outputs `selections` and `categories` map an entry id to the LIST of node ids the step
  created for it, in roster order (`${{ steps.x.selections.se-a }}` is the first)
- `errors:` = exact set match; `errorsContain:` = subset match
- Run single spec: `dotnet test tests/WarHub.ArmouryModel.RosterEngine.Tests/ --filter "DisplayName~my-spec-id"`

## Common tasks

**Fix a conformance test failure:**
1. Read the failing spec YAML in `lib/battlescribe-spec/specs/`
2. Trace through WhamRosterEngine → EntryResolver/ModifierEvaluator/ConstraintEvaluator
3. Fix the engine code; run `dotnet test tests/WarHub.ArmouryModel.RosterEngine.Tests/`

**Add a NuGet dependency:**
1. Add `<PackageVersion>` to `Directory.Packages.props`
2. Add `<PackageReference>` (without version) to the consuming `.csproj`

**Modify CI:**
- `.github/workflows/ci.yml` — main CI (build, test, pack)
- `.github/workflows/publish.yml` — NuGet publishing; its `tag` job creates the
  version tag with the default token (`contents: write`), so `pack` stays
  read-only
- Actions are referenced by full release tag (`actions/checkout@v7.0.1`) and
  pinned to commits in `.github/workflows/actions.lock`. After changing a
  `uses:` line run `gh actions-lock` and commit the lockfile; never edit it by
  hand. `gh actions-lock --verify` must pass.
- Every workflow starts from a read-only (or empty) `permissions` block and
  grants each job only what it uses.

**Modify generators/analyzers (Concrete.Extensions.Generators):**
1. Generator project is netstandard2.0 (Roslyn requirement) — no records, no
   `ImmutableArray` collection expressions, explicit `using` directives needed
2. Make changes in `src/WarHub.ArmouryModel.Concrete.Extensions.Generators/`
3. Run generator tests: `dotnet test tests/WarHub.ArmouryModel.Concrete.Extensions.Generators.Tests/`
4. Run consuming project tests: `dotnet test tests/WarHub.ArmouryModel.Concrete.Extensions.Tests/`

## Known gotchas

- **Submodule required**: `git submodule update --init` before building
- **Submodule access**: `lib/battlescribe-spec` is a public repository, so `ci.yml`
  and `publish.yml` clone it with the default token. No workflow needs a GitHub
  App token; do not reintroduce one for the checkout (Dependabot runs cannot read
  secrets)
- **Roslyn follows the SDK**: `Microsoft.CodeAnalysis.*` in `Directory.Packages.props`
  must not be newer than the compiler in the .NET SDK that `global.json` selects
  (11.0.1xx ships Roslyn 5.12). A generator built against a newer Roslyn is not
  loaded (CS9057) and the build fails on the missing generated types.
  `.github/dependabot.yml` ignores those versions
- **Ported projects**: Extensions, Concrete.Extensions, EditorServices were ported from
  phalanx with relaxed analysis (`AnalysisMode=Default`, `GenerateDocumentationFile=false`)
- **`dotnet pack` uses Release**, but skips projects marked `IsPackable=false` (the tests and
  the internal projects). A clean pack says nothing about them; `dotnet build -c Release` does
- **Version variables stay off**: `NBGV_SetCloudBuildVersionVars` is `false` in
  `Directory.Build.props`, because parallel builds tore lines in `$GITHUB_ENV` (#329). In a
  workflow read the version with `dotnet nbgv get-version`
- **Benchmarks run on .NET 10**: BenchmarkDotNet 0.15 does not run on .NET 11, so
  `tests/WarHub.ArmouryModel.Benchmarks` targets `net10.0` alone
- **Code generation**: `WarHub.ArmouryModel.Source` uses a C# Source Generator —
  changes to `*Core` types require regeneration
- **Concrete.Extensions generators**: `Concrete.Extensions.Generators` provides:
  - `[GenerateSymbol(SymbolKind.X)]` — generates `Kind` property + 3 `Accept` overloads
  - `[Bound]` on properties — generates `CheckReferencesCore` accessing all bound properties
  - `WHAM001` analyzer — warns when `GetBoundField` is called without `[Bound]`
  - `WHAM002` analyzer — warns when `GetBoundField` lambda is not `static`
  - Symbol classes using these must be `partial`
- **BattleScribe quirks**: some spec default expectations match BattleScribe bugs rather than
  "correct" behavior; wham uses engine-specific overrides for these (documented in
  `docs/adrs/0004-battlescribe-spec-conformance-testing.md`)
- **Entry link entryId format**: Selections created from entry links MUST use
  `"linkId::targetId"` format for `entryId` (matching BattleScribe). This produces
  `SourceEntryPath = [link, target]` with `SourceEntry` = resolved target.
  Single-segment `entryId = "linkId"` causes `InvalidCastException` in
  `SelectionSymbol.SourceEntry`.

## Documentation

- `docs/roster-engine.md` — Roster engine architecture overview
- `docs/incremental-compilation.md` — Incremental compilation design and benchmark results
- `docs/latent-issues-plan.md` — Plan for addressing known latent issues
- `docs/adrs/` — Architecture Decision Records
