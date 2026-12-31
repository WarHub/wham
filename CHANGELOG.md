# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- CI builds the whole solution in Release, so warnings in the tests and internal projects
  fail it too. ([#332])

### Fixed

- CI no longer fails now and then in `dotnet pack` with `Invalid format '.15.0'`. The build
  wrote its version variables to `$GITHUB_ENV` once per project, in parallel, and nothing
  read them; it no longer writes them. ([#329])
- The benchmarks project restores and builds, and is part of the solution. ([#328])

## [0.16.0] - 2026-12-31

### Security

- `WarHub.ArmouryModel.Source.Yaml` depends on YamlDotNet 18.1.2, up from
  17.1.0. Earlier versions overflow the stack, and so end the process, on a small
  YAML document whose mapping key is a sequence that contains itself
  ([GHSA-r5w3-c3gf-w53h]); the package's reader loads documents through the
  affected `YamlStream.Load`. battlescribe-spec moves with it, because its
  TestKit pinned an affected version as well, and Dependabot is no longer told to
  ignore YamlDotNet 18.x. ([#367])
- The YAML reader refuses an entry that contains itself through an alias, with a
  `YamlBattleScribeFormatException`. It followed the alias until the stack
  overflowed, which ended the process. ([#369])

### Added

- **Roster load, export and reload.** `WhamRosterEngine` reads and writes
  BattleScribe `.ros` rosters through the existing `Source.BattleScribe`
  serializer: `LoadRoster` parses a document and re-links it against the game
  system and catalogues it will be edited with, `ExportRosterXml` writes the
  roster, and `ReloadRoster` does both, as a save and reopen would. A loaded
  roster keeps every choice and every node id it was saved with, so ids captured
  before a reload still address the same forces, selections and categories;
  costs, categories and cost totals are derived again from the catalogue rather
  than trusted. A document the engine will not load — not well-formed, not a
  roster, without a `<forces>` element, or naming a game system, catalogue or
  entry that is not loaded — is refused with a `RosterLoadException` and leaves
  the roster in hand untouched. `SpecRosterEngineAdapter` exposes them as
  `LoadRoster`, `ExportRosterXml` and `ReloadRoster`, the members the
  battlescribe-spec TestKit's `IRosterEngine` declares from 7cbfae6 on. No
  published package changes. ([#361])

### Changed

- **battlescribe-spec moves to main (3759da7)**, from 38527f2, and the spec
  adapter follows its TestKit: a step's `selections` output and the engine's
  `MutationResult.Selections` map an entry id to every selection node created
  for it, in roster order, instead of one id (**breaking** for
  `MutationResult.Selections`); `addForce`, `addChildForce` and `duplicateForce`
  report the new force's category nodes (`categories`); force categories carry
  their node id; every cost reports its cost type's `hidden` flag; validation
  errors fill `RaisedOnType`/`RaisedOnEntryId` (the TestKit dropped
  `OwnerType`/`OwnerEntryId`). The suite at that revision is larger and asks
  more of an engine: 69 of its roster specs failed on wham at first. They pass
  with the changes listed under Fixed and the roster load and export above.
  ([#358])

- **.NET 11**: the libraries and the `wham` tool are built for both `net10.0`
  and `net11.0`, so every package carries an asset for each runtime; consumers
  on .NET 10 keep working unchanged. The tests run on both runtimes. Building
  the repository now needs the .NET 11 SDK (`global.json`: 11.0.101 or a later
  11.0.x), and the Roslyn packages move to 5.12.0, the compiler of that SDK.
  ([#357])

### Fixed

- The roster engine counts selections the way BattleScribe's count control
  does. `SetSelectionCountById` threw `ArgumentException` for a count of zero
  or less; zero now removes the selection, whatever its min (which then reports
  the shortfall), and any other count on a child selection is clamped to the
  range its entry's effective `min`/`max` constraints on `selections` in
  `parent` scope allow, so a negative count lands on the min, or removes the
  selection when there is none. A selection directly in a force keeps its count,
  because an entry is counted there by adding selections of it. Selecting a
  child entry that is already at its max (a max-1 child is a checkbox, already
  ticked) leaves it as it is instead of raising it past the max. These are the
  `boundary-count-*` and `boundary-select-child-past-max` specs of
  battlescribe-spec 7cbfae6. ([#359])
- `SetCustomizationById` sets a custom name on a category, as BattleScribe
  does, instead of throwing `ArgumentException`; the roster model and symbols
  already carried it. ([#360])
- A force whose game system force entry links a category that only the force's
  catalogue defines gets that category. The link was resolved in the game
  system alone, so the force had no node for it and the root entries in it were
  not auto-selected; it now falls back to the catalogue the force is created
  with. ([#360])
- Roster costs count the selections of child forces. Both the roster's `costs`
  (`WithUpdatedCostTotals`) and the spec adapter's roster totals stopped at the
  top-level forces. The adapter also tracks the cost types the loaded
  catalogues use rather than those of the forces present, so a roster whose
  forces were all removed still reports them, at zero. ([#360])
- **Validation errors name the roster node they are raised on**, as
  BattleScribe places them: a root entry's constraint on the category node of
  its primary category (the entry's first selection when it has none), a child
  entry's on its parent selection, force- and roster-scoped ones on the force
  or the roster, category constraints on the force's category node. The new
  internal `RosterValidationDiagnosticInfo` carries the raising symbol and the
  rule identity (`entryId/constraintId`, or the reserved `hidden`,
  `collective` and cost-limit ids), and the spec adapter reports it in
  `ValidationErrorState`. Along the way the evaluator follows BattleScribe
  more closely: nested forces are validated and counted toward cost limits; a
  link's own constraints and its target's are checked separately; a hidden
  entry with selections raises one `(hidden)` error and its constraints are
  not checked; entries inside groups are validated against their parent
  selection; sibling selections of an entry whose children are all collective
  must carry the same number of each collective child; a selection counts
  toward a link only when it was made from that link, not when its path merely
  passes through it (descendants of a linked selection were counted as more of
  it); cost-valued constraints get their own codes (`WHAM0111`/`WHAM0112`);
  and messages use BattleScribe's wording ("has 1 too many selections of",
  "is over the pts limit by"). The spec adapter also reports a force
  category's custom name. Turns 39 battlescribe-spec roster specs green.
  ([#362])
- **An exported roster records what BattleScribe records.** `ExportRosterXml`
  wrote each selection's stored costs, which are its entry's costs before
  modifiers, so a cost a modifier changed was saved at its base value, and the
  roster's totals with it; it now writes each selection's effective costs and
  their totals. It no longer writes a `-1` cost limit for a cost type without a
  limit, which BattleScribe never writes, and it lists BattleScribe's
  `Uncategorised` category first in every force. Duplicating a force or a
  selection copied its category nodes with their ids, so two nodes of the roster
  shared an id; the copy now gets ids of its own. The conformance suite reads
  the specs from disk, so the two that compare an export with a snapshot
  (`roster-fractional-cost-export`, `protocol-kitchen-sink`) run against wham's
  own snapshots ([WarHub/battlescribe-spec#603]). No published package changes.
  ([#364])

## [0.15.0] - 2026-12-16

### Added

- **Roster engine, symbol model and workspace.** A Roslyn-inspired layer that
  turns BattleScribe data into a bound, queryable symbol graph, and an engine
  that builds and mutates rosters against it. Landed as a stack of eight
  reviewable layers, split out of the long-running `feature/roster-engine`
  branch:
  - `WarHub.ArmouryModel.Extensions` — the `ISymbol` abstraction, binders,
    diagnostics and compilation entry points. ([#317])
  - `WarHub.ArmouryModel.Concrete.Extensions` — concrete symbols, binding,
    effective values and `WhamCompilation`, with incremental compilation via a
    references model. ([#319])
  - `WarHub.ArmouryModel.Concrete.Extensions.Generators` — source generator
    emitting reference-checking boilerplate from `[Bound]` annotations. ([#318])
  - `WarHub.ArmouryModel.EditorServices` — `WhamWorkspace`, roster editing
    operations and Handlebars-based formatting. ([#320])
  - `WarHub.ArmouryModel.RosterEngine` — roster construction, force management,
    entry discovery and selection mutation over the symbol model. ([#321])
  - `WarHub.ArmouryModel.RosterEngine.Spec` — adapter for the BattleScribe-spec
    conformance suite, added as a git submodule. 410 specs, 362 passing.
    ([#322])
  - `Phalanx.SampleDataset` — sample BattleScribe data used by tests and
    benchmarks. ([#315])

  Design decisions are recorded in `docs/adrs/`.
- `WarHub.ArmouryModel.Source.Yaml` — reader for BattleScribe-schema data
  expressed as YAML, plus file-based setup on the spec adapter. ([#325])
- Support for the NewRecruit extensions to the BattleScribe data format: new
  nodes, attributes and enum values across `ModifierKind`, `ConditionKind`,
  `ConditionGroupKind`, `ConstraintKind` and `SelectionEntryKind`, modelled over
  BattleScribe v2.03. ([#308])
- Doc comments and round-trip/schema tests for the string-valued
  `ModifierKind`s (`prepend`, `append`, `replace`). The `prepend` modifier was
  originally contributed by [@The4D6] in [#221] and independently reimplemented
  in [#308]; this restores the documentation and adds the test coverage that
  came with the original contribution. ([#326])

### Changed

- **Breaking**: `NodeFactory.Force` takes an optional `catalogue` parameter in
  second position: `Force(ForceEntryNode forceEntry, CatalogueBaseNode? catalogue = null, string? id = null)`.
  This is source- and binary-breaking for callers that passed `id`
  positionally — `Force(entry, "some-id")` no longer compiles and must become
  `Force(entry, id: "some-id")`. Callers using named arguments, or passing only
  the force entry, are unaffected. ([#316])

  Previously the catalogue was always inferred from the force entry's nearest
  `CatalogueBaseNode` ancestor. That is wrong when a force entry is defined in
  the gamesystem but the resulting force should reference a different
  catalogue; the inference is still the default when `catalogue` is omitted.
- `IsXmlZipped(this XmlDocumentKind)` is retained but now reports whether *every*
  file of that kind is zipped, which is only true of `RepoDistribution`. Use
  `IsXmlZippedPath(this string)` to test an actual file. ([#324])
- deps: update Microsoft.CodeAnalysis.CSharp to 5.6.0,
  Microsoft.CodeAnalysis.Analyzers to 5.6.0, Serilog to 4.4.0,
  System.CommandLine to 2.0.10, Microsoft.NET.Test.Sdk to 18.8.1, NSubstitute to
  6.0.0, coverlet.collector to 10.0.1, Nerdbank.GitVersioning to 3.10.91 and
  FluentAssertions to 7.2.2. FluentAssertions is deliberately held on the 7.x
  line — 8.0.0 relicensed from Apache-2.0 to a commercial licence. YamlDotNet is
  held at 17.1.0 because 18.1.0 breaks the conformance suite's spec loader.
  ([#327])
- deps: update Microsoft.CodeAnalysis.CSharp and Microsoft.CodeAnalysis.Analyzers
  to 5.9.0, System.CommandLine to 3.0.1, Handlebars.Net to 2.5.0, Serilog to
  4.4.2, Serilog.Sinks.Console to 6.1.2, Microsoft.NET.Test.Sdk to 18.13.0,
  NSubstitute to 6.2.0, xunit.v3 to 4.0.4 (as `xunit.v3.mtp-off`),
  xunit.runner.visualstudio to 4.0.2, coverlet.collector to 10.1.1 and
  Nerdbank.GitVersioning to 3.10.94. `global.json` now asks for the .NET SDK
  10.0.405 or a later 10.0.x. The Roslyn packages stop at 5.9.0, the compiler
  of the .NET 10 SDK. ([#352])
- ci: pin GitHub Actions in a lockfile (`.github/workflows/actions.lock`), give
  every workflow least-privilege token permissions, pass the publish workflow
  its secret by name, and have Dependabot also update the .NET SDK and the
  `lib/battlescribe-spec` submodule. The publish workflow no longer uses the
  GitHub App token: it clones the public submodule with the default token, and
  a separate `tag` job creates the version tag, which the App token (scoped to
  `battlescribe-spec`) could not push to this repository. ([#352])
- build: add an empty `Directory.Build.targets` so the MSBuild search stops at
  the repository root. ([#313])

### Fixed

- The formatter's HTML output escapes every name again. Handlebars.Net 2.2.0 and
  later write a partial called alone on an indented line without HTML escaping
  (Handlebars-Net/Handlebars.Net#699), and the built-in template calls its cost,
  force and selection partials that way. No released version was affected.
  ([#354])
- `wham publish --url <uri>` and `--additional-urls <uri>` work again. In
  0.14.0, the first release on System.CommandLine 2.0, every value failed with
  `Cannot parse argument ... as expected type 'System.Uri'`, because that
  version has no built-in conversion to `Uri`; the options now have their own
  parser, which still rejects relative URIs. ([#352])
- Zipped BattleScribe datafiles (`.catz`, `.gstz`, `.rosz`, `.bsi`) can be read
  again. `IsXmlZipped` asked whether a document *kind*'s extension was zipped,
  but a kind's extension list is built as `(plain, zipped)` and the check only
  ever looked at the first entry — so it was always `false` and every zipped
  file was handed to the XML reader as raw ZIP bytes, failing with
  `XmlException: Data at the root level is invalid`. Zipped-ness is a property
  of the path, not the kind, so `LoadSourceAuto` now decides from the file
  extension via the new `IsXmlZippedPath`. This affected `wham publish` and
  `wham convert xml` on any source directory containing zipped datafiles.
  ([#311], [#324])
- `XmlDocumentKind.Unknown.IsXmlZipped()` no longer throws
  `KeyNotFoundException`. ([#324])
- The spec adapter's `ProtocolConverter` no longer guesses at unrecognised wire
  values. Its parsers each ended in a silent fallback, so an unknown modifier
  kind became `Set` and an unknown constraint kind became `Minimum` — a fixture
  using `prepend` was evaluated as `set`, and `exactly` as `min`, with no error.
  The maps are now derived from the `[XmlEnum]` attributes that define these
  names, so they stay complete as the model grows, and a genuinely unknown value
  throws. ([#322])
- The conformance harness no longer discards specs it cannot load. A bare
  `catch { continue; }` was silently removing them from the run, hiding 48
  fixtures that the pinned spec revision cannot deserialize. They are now
  reported as skipped. ([#322])

[#221]: https://github.com/WarHub/wham/pull/221
[#308]: https://github.com/WarHub/wham/pull/308
[#311]: https://github.com/WarHub/wham/issues/311
[#313]: https://github.com/WarHub/wham/pull/313
[#315]: https://github.com/WarHub/wham/pull/315
[#316]: https://github.com/WarHub/wham/pull/316
[#317]: https://github.com/WarHub/wham/pull/317
[#318]: https://github.com/WarHub/wham/pull/318
[#319]: https://github.com/WarHub/wham/pull/319
[#320]: https://github.com/WarHub/wham/pull/320
[#321]: https://github.com/WarHub/wham/pull/321
[#322]: https://github.com/WarHub/wham/pull/322
[#324]: https://github.com/WarHub/wham/pull/324
[#325]: https://github.com/WarHub/wham/pull/325
[#326]: https://github.com/WarHub/wham/pull/326
[#327]: https://github.com/WarHub/wham/pull/327
[#328]: https://github.com/WarHub/wham/issues/328
[#329]: https://github.com/WarHub/wham/issues/329
[#332]: https://github.com/WarHub/wham/issues/332
[#352]: https://github.com/WarHub/wham/pull/352
[#354]: https://github.com/WarHub/wham/pull/354
[#357]: https://github.com/WarHub/wham/pull/357
[#358]: https://github.com/WarHub/wham/pull/358
[#359]: https://github.com/WarHub/wham/pull/359
[#360]: https://github.com/WarHub/wham/pull/360
[#361]: https://github.com/WarHub/wham/pull/361
[#362]: https://github.com/WarHub/wham/pull/362
[#364]: https://github.com/WarHub/wham/pull/364
[#367]: https://github.com/WarHub/wham/pull/367
[#369]: https://github.com/WarHub/wham/pull/369
[GHSA-r5w3-c3gf-w53h]: https://github.com/advisories/GHSA-r5w3-c3gf-w53h
[WarHub/battlescribe-spec#603]: https://github.com/WarHub/battlescribe-spec/pull/603
[@The4D6]: https://github.com/The4D6

## [0.14.0] - 2026-02-28

### Changed

- chore: Target `net10.0` TFM. ([#259])
- deps: update dependencies and build tools. ([#259])
- deps: update System.CommandLine to 2.0.x. ([#259])
- deps: update Serilog to 4.x, Serilog.Sinks.Console to 6.x.
- deps: update Microsoft.CodeAnalysis.CSharp to 5.0.0. ([#259])
- refactor: migrate source generator to IIncrementalGenerator. ([#260])
- refactor: remove morelinq dependency, replace with local implementations.
- refactor: remove Optional dependency, replace with nullable references.
- refactor: code cleanup — remove warning suppressions, fix sync-over-async,
  move InternalsVisibleTo to csproj.

[#259]: https://github.com/WarHub/wham/pull/259
[#260]: https://github.com/WarHub/wham/pull/260

## [0.13.0] - 2021-09-16

### Changed

- `ListNode<T>`-derived classes (e.g. `ItemListNode`) now have covariant return with self type
  in `WithNodes` method override (e.g. `ItemListNode ItemListNode.WithNodes(nodes)`). ([#133])
- `wham publish` fixed to work on repositories with no `gst` file. ([#135])
  
[#133]: https://github.com/WarHub/wham/pull/133
[#135]: https://github.com/WarHub/wham/pull/135

## [0.12.0] - 2020-11-12

### Added

- Feat: Add support for roster migrations ([#131]).

### Changed

- deps: Use .NET 5 SDK for build, target only .NET 5 with NuGet packages.
- Fix: RosterTag name in v2.03 XSD schema (was `tags`, is `tag`) ([#121]).
- Refactor: Core types are now C# 9 nominal records ([#125]).
- Refactor: Xml serializers are now manually crafted using C# 9/.NET 5 Source Generators;
  this allows Xml serialization to work with C#9 records and (primarily) ImmutableArrays,
  as well as greatly reduce warmup-time in deployments like Blazor WASM, *and* remove
  any Reflection from that process ([#130]).

[#121]: https://github.com/WarHub/wham/pull/121
[#125]: https://github.com/WarHub/wham/pull/125
[#130]: https://github.com/WarHub/wham/pull/130
[#131]: https://github.com/WarHub/wham/pull/131

## [0.11.0] - 2020-07-15

### Added

- Added some base classes:
  - added QueryFilteredBase (QueryBase with ChildId), inherits from QueryBase
  - added SelectionParentBase, base of Force and Selection
  - added ModifierBase, base of Modifier and ModifierGroup
- Added descriptive comments to ModifierKind
- Added RosterTag type
- Added missing fields to be fully 2.03 schema compliant:
  - added CostType.Hidden
  - added ModifierGroup.ModifierGroups
  - added many fields to Publication:
    - ShortName
    - Publisher
    - PublicationDate
    - PublisherUrl
  - added CustomNotes and Tags to Roster
  - added CustomName and CustomNotes to RosterElementBase

### Changed

- CharacteristicType now inherits Commentable
- renamed SelectorBase to QueryBase
- BSv2.03 schema with the above changes

## [0.10.0] - 2020-06-03

### Added

- `readme` field on datafile root elements (gamesystem and catalogue) in code
  and in 2.03 schema ([#115]).

### Changed

- In `WarHub.ArmouryModel.ProjectModel.IDatafileInfo` interface
  `SourceNode? GetData()` changed to `async Task<SourceNode?> GetDataAsync()`;
  this also results in some APIs changing to be `async` as well, especially in
  `Workspaces.BattleScribe` namespace ([#117]).

[#115]: https://github.com/WarHub/wham/pull/115
[#117]: https://github.com/WarHub/wham/pull/117

## [0.9.0] - 2020-05-21

### Added

- C# 8.0 Nullable Reference Types support (NRTs) ([#111]).
- `netstandard2.1` targets in libraries to support NRT-enabled TFMs.

### Removed

- `WhamNodeCoreAttribute` class from `.Source` library (added by accident in v0.8).

[#111]: https://github.com/WarHub/wham/pull/111

## [0.8.0] - 2020-05-14

### Added

- `NodeList<T>.Slice(int, int)` method to support ranges in C#8 ([#89]).
- `comment` field on data elements (and in 2.03 schema) ([#108]).

### Changed

- Renamed `BattleScribeVersion` static well-known values from `V0_00` to `V0x00` ([#86]).
- Renamed `Resources` to `XmlResources` (`.Source` library) ([#86]).
- Changed `NodeList<T>.GetEnumerator()` and `ListNode<T>.GetEnumerator()`
  return type to custom enumerator `NodeList<T>.Enumerator` that's optimized
  for performance ([#89]).
- Changed all parameter names across the board to be camelCased. Also changed
  parameter names of `With` methods to `value` to mirror setters ([#90]).
- All Node `With` methods for collection properties are now extension methods,
  with the exception the ones where parameter name is the same as the property's
  that's being modified ([#90]).
- Renamed a couple of Source Core/Node properties ([#91]):
  - Category: IsPrimary -> Primary
  - CategoryLink: IsPrimary -> Primary
  - EntryBase: IsHidden -> Hidden
  - Repeat:
    - Repeats -> RepeatCount
    - IsRoundUp -> RoundUp
  - SelectorBase: PercentValue -> IsValuePercentage
  - SelectionEntryBase: Import -> Exported

[#86]: https://github.com/WarHub/wham/pull/86
[#89]: https://github.com/WarHub/wham/pull/89
[#90]: https://github.com/WarHub/wham/pull/90
[#91]: https://github.com/WarHub/wham/pull/91
[#108]: https://github.com/WarHub/wham/pull/108

## [0.7.0] - 2019-11-05

### Added

- Support for BattleScribe v2.03 data format ([#47])
- "Latest" channel (folder) for `Catalogue.xsd`.
- `wham --info` command that displays more detailed program info ([#64]).
- EntryLink now has `SelectionEntries`, `SelectionEntryGroups` and `EntryLinks` lists ([#77]).

### Changed

- Current version of schema changed to v2.03 (latest)
- `NodeFactory` in `WarHub.ArmouryModel.Source` namespace was rewritten to provide
  much more defaults, use other Nodes as value providers, and add more methods ([#58]).
- `INodeWithCore<TCore>` is now covariant on `TCore` parameter, updating it's
  signature to `interface INodeWithCore<out TCore>` ([#63]).
- Cores and Nodes' With and Update methods now check for equality of old and new,
  and when they're equal, return current instance ([#75]).
- `SourceRewriter` implementation fixed to actually work ([#75]).
- EntryLink now inherits from SelectionEntryBase instead of EntryBase ([#77]).

## Removed

- `SelectionEntryNode.CategoryEntryId` property was removed. It was a leftover from old format, pre-2.01 ([#59]).
- `SourceNode.Core` property was removed (#59). All other classes that
  previously declared it still have it.
- `SourceNode(NodeCore core, SourceNode parent)` constructor was replaced with
  a new one: `SourceNode(SourceNode parent)` since the `Core` property is no
  longer part of this type  ([#63]).
- `SourceNode` no longer implements `INodeWithCore<NodeCore>`  ([#63]).

[#47]: https://github.com/WarHub/wham/pull/47
[#58]: https://github.com/WarHub/wham/pull/58
[#59]: https://github.com/WarHub/wham/pull/59
[#63]: https://github.com/WarHub/wham/pull/63
[#64]: https://github.com/WarHub/wham/pull/64
[#75]: https://github.com/WarHub/wham/pull/75
[#77]: https://github.com/WarHub/wham/pull/77

## [0.6.17] - 2019-08-16

### Added

- Support for BattleScribe v2.02 data format ([#39])
- CLI tool `wham` installable via `dotnet install tool -g wham`
- XSD for `catalogue`, `roster` and `game system` XML, accessible via
  `WarHub.AmouryModel.Source.XmlFormat.Resources` class
- Migration XSL transforms for `game system` and `catalogue` XML files,
  accessible via `WarHub.AmouryModel.Source.XmlFormat.Resources` class. Supported
  BattleScribe versions:
  - 1.15
  - 2.00
  - 2.01
  - 2.02
- Migrations can be applied via `WarHub.ArmourtModel.Source.BattleScribe.DataVersionManagement`
  type. This type has methods that allow applying single migration XSL, as well as applying
  migrations that take given input to newest version known.

[#39]: https://github.com/WarHub/wham/pull/39

[Unreleased]: https://github.com/WarHub/wham/compare/v0.16.0...HEAD
[0.16.0]: https://github.com/WarHub/wham/compare/v0.15.0...v0.16.0
[0.15.0]: https://github.com/WarHub/wham/compare/v0.14.0...v0.15.0
[0.14.0]: https://github.com/WarHub/wham/compare/v0.13.0...v0.14.0
[0.13.0]: https://github.com/WarHub/wham/compare/v0.12.0...v0.13.0
[0.12.0]: https://github.com/WarHub/wham/compare/v0.11.0...v0.12.0
[0.11.0]: https://github.com/WarHub/wham/compare/v0.10.0...v0.11.0
[0.10.0]: https://github.com/WarHub/wham/compare/v0.9.0...v0.10.0
[0.9.0]: https://github.com/WarHub/wham/compare/v0.8.0...v0.9.0
[0.8.0]: https://github.com/WarHub/wham/compare/v0.7.0...v0.8.0
[0.7.0]: https://github.com/WarHub/wham/compare/v0.6.17...v0.7.0
[0.6.17]: https://github.com/WarHub/wham/compare/v0.3.0...v0.6.17
