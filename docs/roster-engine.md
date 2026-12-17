# Roster Engine Architecture

The wham roster engine is a BattleScribe-spec conformant implementation that
passes 304 conformance specs. It operates on ISymbol/WhamCompilation
types from the Roslyn-inspired compilation model.

See [ADR-0006](adrs/0006-isymbol-based-roster-engine.md) for the architectural
decision record.

## Overview

```
┌─────────────────────────────────────────────────────────┐
│         BattleScribeSpec.TestKit (Protocol types)        │
└──────────────────────┬──────────────────────────────────┘
                       ↓
┌──────────────────────────────────────────────────────────┐
│         RosterEngine.Spec (adapter layer)                │
│  ProtocolConverter → SpecRosterEngineAdapter → StateMapper│
└──────────────────────┬──────────────────────────────────┘
                       ↓
┌──────────────────────────────────────────────────────────┐
│            RosterEngine (core, ISymbol-based)             │
│  WhamRosterEngine + EntryResolver                        │
└──────────────────────┬──────────────────────────────────┘
                       ↓
┌──────────────────────────────────────────────────────────┐
│   Concrete.Extensions (symbols + effective wrappers)     │
│   ModifierEvaluator + EffectiveEntryCache (internal)     │
│   ConstraintEvaluator (internal)                         │
│   CompletionPart pipeline (Members, EffectiveEntries,    │
│     CheckReferences, CheckConstraints)                   │
│   Extensions (public ISymbol interfaces)                 │
│   Source (DTO types, SourceNode trees)                   │
└──────────────────────────────────────────────────────────┘
```

## Projects

### WarHub.ArmouryModel.RosterEngine

Core engine with zero TestKit dependency. Key classes:

- **WhamRosterEngine**: Functional API — takes `RosterNode` + `Compilation`,
  returns modified `RosterNode`. Operations: CreateRoster, AddForce,
  RemoveForce, SelectEntry, SelectChildEntry, DeselectSelection, etc., and
  roster persistence: LoadRoster, ExportRosterXml, ReloadRoster (see
  [Roster Persistence](#roster-persistence-load-export-reload)).
- **ModifierEvaluator** (internal to Concrete.Extensions): Evaluates
  `IEffectSymbol` effects with `EvalContext(ISelectionSymbol?, IForceSymbol?, EntrySymbol)`.
  All methods accept and consume ISymbol types exclusively.
- Entry resolution leverages the Compilation's Binder for link targets.

### WarHub.ArmouryModel.RosterEngine.Spec

Adapter bridging TestKit's `IRosterEngine` to the ISymbol engine:

- **ProtocolConverter**: Protocol* → SourceNode trees → WhamCompilation
- **SpecRosterEngineAdapter**: `IRosterEngine` impl maintaining current state
- **StateMapper**: Thin (~140 LOC) Symbol→Protocol mapper. Reads only the public
  Symbol API — no SourceNode access, no internal helpers.

## Components

### Effective Entry Symbols (Roslyn-style SubstitutedSymbol pattern)

Wrapper symbols in `Concrete.Extensions/Symbols/Effective/` that implement the
same public interfaces but return modifier-applied values:

- **EffectiveContainerEntrySymbol**: Abstract base for effective container entries — provides
  shared Name, IsHidden, Constraints, Costs, Resources, PublicationReference, standalone flags.
- **EffectiveSelectionEntrySymbol**: Extends base, wraps `ISelectionEntryContainerSymbol` — adds
  Categories, PrimaryCategory. Accessed via `EffectiveEntryCache.GetEffectiveEntry`.
- **EffectiveForceEntrySymbol**: Extends base, wraps `IForceEntrySymbol` — full effective
  computation. Accessed via `IForceSymbol.EffectiveSourceEntry`.
- **EffectiveProfileSymbol**: `IProfileSymbol` wrapper with modifier-applied characteristics.
- **EffectiveRuleSymbol**: `IRuleSymbol` wrapper with modifier-applied description.
- **EffectiveCharacteristicSymbol**: Wraps `ICharacteristicSymbol` with effective Value.
- **EffectivePublicationReferenceSymbol**: Wraps `IPublicationReferenceSymbol` with effective Page.
- **EffectiveConstraintSymbol**: Wraps `IConstraintSymbol` with effective Query.
- **EffectiveQuerySymbol**: Wraps `IQuerySymbol` with effective ReferenceValue.
- **EffectiveCostSymbol**: Wraps `ICostSymbol` with effective Value.

Access patterns:
```csharp
// From ISelectionSymbol → effective entry (populated via cache)
var sel = roster.Forces[0].Selections[0];
var effectiveName = sel.EffectiveSourceEntry.Name;     // modifier-applied
var effectiveCosts = sel.EffectiveSourceEntry.Costs;   // modifier-applied
var profiles = sel.EffectiveSourceEntry.Resources.OfType<IProfileSymbol>(); // effective profiles
var rules = sel.EffectiveSourceEntry.Resources.OfType<IRuleSymbol>();       // effective rules

// From IForceSymbol → effective force entry with effective resources
var force = roster.Forces[0];
var forceProfiles = force.EffectiveSourceEntry.Resources.OfType<IProfileSymbol>();

// OriginalDefinition navigates back to the declared symbol
var original = sel.EffectiveSourceEntry.OriginalDefinition; // non-null for effective symbols

// From IForceSymbol → effective entry for force-context lookups
var effectiveEntry = force.GetEffectiveEntry(catalogueEntry);
```

Caching is handled by `EffectiveEntryCache` (ConcurrentDictionary-based), which
is self-initializing on `RosterSymbol`. The cache lazily creates its own
`ModifierEvaluator` from the roster symbol and compilation
— no external wiring required. It also resolves profiles, rules, categories,
costs, and publication data into effective wrapper symbols. `StateMapper` walks
the symbol tree directly and reads only the public API — all business logic
lives in the Symbol layer.

### ModifierEvaluator (~960 lines, internal to Concrete.Extensions)

Evaluates modifiers and conditions using IEffectSymbol/IConditionSymbol.
All public methods accept ISymbol types (ISelectionSymbol, IForceSymbol).
Constructor takes `IRosterSymbol` and `WhamCompilation`.

**Symbol-layer API usage**: Both ModifierEvaluator and ConstraintEvaluator
consume public symbol APIs exclusively. The compilation pipeline guarantees
that catalogue compilation completes all phases up to CheckReferences before
roster compilation starts — so catalogue symbol properties (e.g.
`IEntrySymbol.ReferencedEntry`, shared entry chains, modifier condition
references) are safe to access. Roster member symbols (Force, Selection, Cost,
Category) also complete all phases through CheckReferences before the
`CheckConstraints` phase begins, so their bound properties (`SourceEntry`,
`CostType`, etc.) are resolved. Some symbol properties like
`SelectionSymbol.EntryId` and `ForceSymbol.EntryId` are thin wrappers over
declaration data, but they are accessed through the public symbol API surface.

When a cost type cannot be resolved (the bound type is an error symbol — a data
error already reported by the binder), cost entries are skipped rather than
falling back to declaration-layer data. This ensures binding errors propagate
correctly rather than being masked.

Evaluates modifiers and conditions using IEffectSymbol/IConditionSymbol:

- **Effect types**: set, increment, decrement, append, add/remove category
- **Target kinds**: name, hidden, costs, characteristics, constraint values,
  categories, page, rule description
- **Condition evaluation**: IQuerySymbol comparison with scope resolution
- **Scopes**: self, parent, force, roster, primary-category, ancestor
- **Repeat handling**: Multiplicative repeat counts based on queries

## BattleScribe Behavioral Alignment

| Behavior | BattleScribe | wham | Notes |
|----------|-------------|------|-------|
| scope=parent on uncategorised entries | No error | Error (correct) | `scope-parent` spec has wham override |
| Shared constraint counting | Counts across all links | Same | via `_sharedEntryLinkIds` index |
| Constraint merging (link+shared) | Most restrictive wins | Same | Keys by direction+valueKind |
| Modifier on constraint value | Modifies boundary | Same | `GetEffectiveConstraintValues` |
| Auto-select on min constraint | Yes | Yes | On addForce |
| field=forces on SelectionEntry | Always 0 | Same | Child filter never matches |
| Hidden entry + selections | Error with constraintId="hidden" | Same | Checks `IsEffectivelyHidden` |

## CompletionPart Pipeline (Roslyn-inspired)

Symbol completion proceeds through ordered phases using a `CompletionPart`
flags enum. Each phase has `Start`/`Finish` pairs with CAS-protected
once-only execution:

```
Phase 0-1: Members             — compute GetMembers() (all symbols)
Phase 2-3: EffectiveEntries    — compute effective entry symbols (RosterSymbol only)
Phase 4-5: CheckReferences     — force-access bound fields, report diagnostics (all symbols)
Phase 6-7: CheckConstraints    — evaluate constraint diagnostics (RosterSymbol only)
```

Bound reference fields (e.g. `Type`, `Publication`, `SourceEntry`) are
**self-completing**: each property getter lazily binds on first access using
`Interlocked.CompareExchange`, so there is no separate `BindReferences` phase.
The `CheckReferences` phase force-accesses all bound fields to ensure binding
diagnostics are reported during `ForceComplete`.

Non-roster symbols auto-complete phases 2-7 in the base virtual methods.
`RosterSymbol` overrides `ComputeEffectiveEntries()` and
`EvaluateConstraints()` to perform actual work.

**EffectiveEntries phase** (`RosterSymbol.ComputeEffectiveEntries`):
1. Force-complete only referenced catalogues (gamesystem + each force's catalogue)
2. Create `EffectiveEntryCache` for the roster
3. Walk force→selection tree, eagerly populate `SelectionSymbol.lazyEffectiveSourceEntry`

**CheckConstraints phase** (`RosterSymbol.EvaluateConstraints`):
1. Call `ConstraintEvaluator.Evaluate(roster, compilation, diagnosticBag)`
2. Diagnostics are stored in `WhamCompilation.ConstraintDiagnostics`
3. Accessed via `compilation.GetConstraintDiagnostics()`

### ConstraintEvaluator (~810 lines, internal to Concrete.Extensions)

Symbol-layer constraint evaluator that consumes public symbol APIs exclusively.
Produces `WhamDiagnostic` instances with structured args:

- **Args format**: `[ownerType, ownerEntryId, entryId, constraintId]`
- **Diagnostic codes**: `WRN_ConstraintMinSelections` through
  `WRN_ConstraintCostLimit` (WHAM0100-0107)
- **Force catalogue**: Uses `force.CatalogueReference.Catalogue` to get the
  per-force catalogue (requires correct `catalogueId` on force nodes)
- **Entry link handling**: Merges link + shared constraints, counts across
  all links to the same shared entry

## Entry Link Selection Binding

When creating selections from entry links, the `entryId` must use
BattleScribe's `"::"` path format:

```
entryId = "linkId::targetId"   ← correct (produces 2-element path)
entryId = "linkId"             ← WRONG (produces 1-element path, cast fails)
```

The binder resolves this into `SourceEntryPath = [link, resolvedTarget]`:
- `SourceEntryPath.SourceEntries[0]` = the entry link symbol
- `SourceEntryPath.SourceEntries[1]` = the resolved target entry
- `SourceEntry` = last element = resolved target (`ISelectionEntrySymbol`)

`WhamRosterEngine.BuildEntryIdPath()` generates this format automatically.

## Roster Persistence (load, export, reload)

`WhamRosterEngine` reads and writes BattleScribe `.ros` XML through the
`Source.BattleScribe` serializer; nothing new is serialized by hand.

- **ExportRosterXml(state)** writes the roster node as wham writes any data file.
  Every node carries its id. What a `.ros` file records but the engine derives is
  written as BattleScribe writes it (`RosterExporter`): each selection's effective
  costs (entry costs after modifiers × number) and the roster's totals of them, a
  cost limit only for a cost type that has one (wham keeps `-1` for "no limit";
  BattleScribe never writes one), and every force's `Uncategorised` category
  (`(No Category)`) first, with an id derived from the force's so the same roster
  always exports the same document. Still not written: resolved rules, profiles and
  force publications, and zero costs for cost types an entry does not declare.
- **LoadRoster(catalogCompilation, xml)** parses (`RosterLoader.Parse`), re-links
  (`RosterLoader.Link`) and returns a new `RosterState` over the given catalogue
  compilation. The overload taking a `RosterNode` re-links only.
- **ReloadRoster(state)** is export followed by load, against the state's own
  catalogue compilation.

Load keeps what the roster *chose* — forces, selections, order, nesting,
numbers, names, customisations and every id — so ids captured before a reload
still address the same nodes. It re-derives what the engine derives from game
data, the same way the engine does when it adds them: selection costs (entry
costs × number) and categories, force categories (a category of the same entry
keeps the loaded node's id and notes), the roster's cost totals and a cost limit
per cost type. Forces resolve through `catalogueId` and their force entry, root
selections among the force catalogue's available entries, child selections among
the parent entry's children (`EntryResolver`), and entry ids are normalised to
the `linkId::targetId` path.

Every refusal is a `RosterLoadException`, and nothing is half-loaded: the caller
keeps its state. Refused: an empty or not well-formed document (`ParseError at
[row,col]:[r,c]`, an empty one as `Premature end of file`), a root element that
is not `roster`, a roster with no `<forces>` element, a `gameSystemId` other than
the loaded game system, a force naming a catalogue or force entry that is not
loaded, and a selection naming an entry its force or parent does not offer.

Two rules follow BattleScribe's reader, which the conformance suite records:
elements are matched by name, not namespace (a roster in a foreign schema
namespace loads), and `<forces>` is required even when empty. The writer omits an
empty `<forces>` list, so a roster with no forces cannot be reloaded
(`roundtrip-reload-forceless-roster`), exactly as in BattleScribe.

## Expected Failures

2 specs tagged `undefined-behavior` that all engines fail:
- `modifier-group-on-infogroup` — ModifierGroup on infoGroup
- `modifier-group-on-category-link` — ModifierGroup on categoryLink

## File Layout

```
src/WarHub.ArmouryModel.Concrete.Extensions/Symbols/Effective/
├── EffectiveContainerEntrySymbol.cs (abstract base: shared container entry effective logic)
├── EffectiveEntrySymbol.cs       (selection entry effective wrapper)
├── EffectiveForceEntrySymbol.cs  (force entry effective wrapper)
├── EffectiveConstraintSymbol.cs  (wrapper: constraint with effective query)
├── EffectiveQuerySymbol.cs       (wrapper: query with effective ReferenceValue)
├── EffectiveCostSymbol.cs        (wrapper: cost with effective Value)
├── EffectiveEntryCache.cs        (self-initializing cache, owns ModifierEvaluator)
├── EffectiveEntryKey.cs          (cache key type)
└── ModifierEvaluator.cs          (~1000 lines, internal)

src/WarHub.ArmouryModel.Concrete.Extensions/Symbols/
└── ConstraintEvaluator.cs        (~810 lines, internal, symbol-layer constraints)

src/WarHub.ArmouryModel.Concrete.Extensions/Utilities/
└── CompletionPart.cs             (8-bit flags enum: Members, EffectiveEntries, CheckReferences, CheckConstraints)

src/WarHub.ArmouryModel.RosterEngine/
├── WhamRosterEngine.cs      (~790 lines)
├── EntryResolver.cs          (~530 lines)
├── RosterLoader.cs           (.ros parse + re-link against a catalogue compilation)
└── RosterLoadException.cs    (load refusal)

src/WarHub.ArmouryModel.RosterEngine.Spec/
├── SpecRosterEngineAdapter.cs (IRosterEngine impl, uses GetConstraintDiagnostics())
├── ProtocolConverter.cs       (Protocol → SourceNode)
├── StateMapper.cs             (ISymbol → Protocol state)
tests/WarHub.ArmouryModel.RosterEngine.Tests/
├── ConformanceTests.cs       (runs all 304 specs)
└── WarHub.ArmouryModel.RosterEngine.Tests.csproj
```

## Related ADRs

- [ADR-0001](adrs/0001-roslyn-inspired-compilation-model.md) — Compilation model (ported from phalanx)
- [ADR-0003](adrs/0003-protocol-based-roster-engine.md) — Why protocol types over ISymbol
- [ADR-0004](adrs/0004-battlescribe-spec-conformance-testing.md) — Conformance testing strategy
- [ADR-0007](adrs/0007-incremental-compilation-references.md) — Incremental compilation via references

## See Also

- [Incremental Compilation](incremental-compilation.md) — Design and benchmark
  results for catalogue/roster compilation splitting
