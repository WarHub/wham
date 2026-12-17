using BattleScribeSpec.Protocol;
using BattleScribeSpec.Roster;
using WarHub.ArmouryModel.Concrete;
using WarHub.ArmouryModel.EditorServices;
using WarHub.ArmouryModel.Source;
using WarHub.ArmouryModel.Source.BattleScribe;
using WarHub.ArmouryModel.Source.Yaml;
using ProtocolRosterState = BattleScribeSpec.Roster.RosterState;
using WhamRosterState = WarHub.ArmouryModel.EditorServices.RosterState;

namespace WarHub.ArmouryModel.RosterEngine.Spec;

/// <summary>
/// Adapts the ISymbol-based <see cref="WhamRosterEngine"/> to the BattleScribeSpec
/// <see cref="IRosterEngine"/> interface. Thin translation layer:
/// <list type="bullet">
///   <item>Protocol ID → engine's ID-based API</item>
///   <item>ISymbol roster tree → Protocol state mapping via <see cref="StateMapper"/></item>
/// </list>
/// </summary>
public sealed class SpecRosterEngineAdapter : IRosterEngine
{
    private WhamRosterEngine? _coreEngine;
    private WhamRosterState? _state;
    private WhamCompilation? _catalogCompilation;
    private string? _specId;

    public void SetTestContext(string specId) => _specId = specId;

    public IReadOnlyList<string> Setup(ProtocolGameSystem gameSystem, ProtocolCatalogue[] catalogues)
    {
        var compilation = ProtocolConverter.CreateCompilation(gameSystem, catalogues);
        _catalogCompilation = compilation;
        _coreEngine = new WhamRosterEngine();
        _state = _coreEngine.CreateRoster(compilation, _specId);
        return [];
    }

    public IReadOnlyList<string> SetupFromFiles(IReadOnlyList<(string FileName, string Content)> files)
    {
        var warnings = new List<string>();
        var roots = new List<SourceNode>();
        foreach (var (fileName, content) in files)
        {
            SourceNode? root;
            try
            {
                root = Path.GetExtension(fileName).ToUpperInvariant() switch
                {
                    ".YAML" or ".YML" => YamlBattleScribeReader.ReadSourceNode(new StringReader(content)),
                    ".CAT" or ".GST" or ".XML" => DeserializeXml(content),
                    var ext => throw new NotSupportedException($"Unsupported data file extension '{ext}' ({fileName})."),
                };
            }
            catch (NotSupportedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to parse data file '{fileName}': {ex.Message}", ex);
            }
            if (root is null)
            {
                warnings.Add($"{fileName}: produced no root node");
                continue;
            }
            roots.Add(root);
        }
        var trees = roots.Select(SourceTree.CreateForRoot).ToImmutableArray();
        var compilation = WhamCompilation.Create(trees);
        _catalogCompilation = compilation;
        _coreEngine = new WhamRosterEngine();
        _state = _coreEngine.CreateRoster(compilation, _specId);
        return warnings;

        static SourceNode? DeserializeXml(string content)
        {
            using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content));
            return ms.DeserializeSourceNodeAuto();
        }
    }

    public ActionOutputs AddForce(string forceEntryId, string catalogueId)
    {
        var engine = EnsureEngine();
        var state = EnsureState();
        var compilation = (WhamCompilation)state.Compilation;

        var catalogue = ResolveCatalogueById(compilation, catalogueId);
        var forceEntry = ResolveForceEntryById(compilation, forceEntryId);

        var result = engine.AddForceById(state, forceEntry, catalogue);
        _state = result.State;

        return new ActionOutputs
        {
            ForceId = result.ForceId,
            Selections = result.Selections,
            Categories = CollectForceCategories(result.ForceId),
        };
    }

    public ActionOutputs AddChildForce(string parentForceId, string forceEntryId, string catalogueId)
    {
        var engine = EnsureEngine();
        var state = EnsureState();
        var compilation = (WhamCompilation)state.Compilation;

        var catalogue = ResolveCatalogueById(compilation, catalogueId);
        var forceEntry = ResolveForceEntryById(compilation, forceEntryId);

        var result = engine.AddChildForceById(state, parentForceId, forceEntry, catalogue);
        _state = result.State;

        return new ActionOutputs
        {
            ForceId = result.ForceId,
            Categories = CollectForceCategories(result.ForceId),
        };
    }

    public void RemoveForce(string forceId)
    {
        _state = EnsureEngine().RemoveForceById(EnsureState(), forceId);
    }

    public ActionOutputs SelectEntry(string forceId, string entryId)
    {
        var result = EnsureEngine().SelectEntryById(EnsureState(), forceId, entryId);
        _state = result.State;

        return new ActionOutputs
        {
            SelectionId = result.SelectionId,
            Selections = result.Selections
        };
    }

    public ActionOutputs SelectChildEntry(string forceId, string parentSelectionId, string entryId)
    {
        var result = EnsureEngine().SelectChildEntryById(
            EnsureState(), forceId, parentSelectionId, entryId);
        _state = result.State;

        return new ActionOutputs
        {
            SelectionId = result.SelectionId,
            Selections = result.Selections
        };
    }

    public void DeselectSelection(string forceId, string selectionId)
    {
        _state = EnsureEngine().DeselectSelectionById(EnsureState(), forceId, selectionId);
    }

    public void SetSelectionCount(string forceId, string selectionId, int count)
    {
        _state = EnsureEngine().SetSelectionCountById(EnsureState(), forceId, selectionId, count);
    }

    public ActionOutputs DuplicateSelection(string forceId, string selectionId)
    {
        var result = EnsureEngine().DuplicateSelectionById(EnsureState(), forceId, selectionId);
        _state = result.State;
        return new ActionOutputs { SelectionId = result.SelectionId };
    }

    public ActionOutputs DuplicateForce(string forceId)
    {
        var result = EnsureEngine().DuplicateForceById(EnsureState(), forceId);
        _state = result.State;
        return new ActionOutputs
        {
            ForceId = result.ForceId!,
            // The new force's own category nodes, not the source force's.
            Categories = CollectForceCategories(result.ForceId),
        };
    }

    public void SetCostLimit(string costTypeId, decimal value)
    {
        _state = EnsureEngine().SetCostLimit(EnsureState(), costTypeId, value);
    }

    public void SetCustomization(string forceId, string? selectionId, string? categoryEntryId,
        string? customName, string? customNotes)
    {
        _state = EnsureEngine().SetCustomizationById(
            EnsureState(), forceId, selectionId, categoryEntryId, customName, customNotes);
    }

    public ProtocolRosterState GetRosterState()
    {
        var state = EnsureState();
        var compilation = (WhamCompilation)state.Compilation;

        var rosterSymbol = state.RosterSymbol
            ?? throw new InvalidOperationException("No roster symbol found in state.");

        var mapper = new StateMapper(rosterSymbol, compilation);
        return mapper.MapRosterState();
    }

    public IReadOnlyList<ValidationErrorState> GetValidationErrors()
    {
        var state = GetRosterState();
        return state.ValidationErrors;
    }

    // Persistence. Public members with the TestKit's IRosterEngine signatures, so they implement
    // ExportRosterXml/LoadRoster/ReloadRoster on TestKit revisions that declare them. A refused load
    // surfaces as the engine's RosterLoadException and leaves _state as it was.

    public string ExportRosterXml() => EnsureEngine().ExportRosterXml(EnsureState());

    public void LoadRoster(string xml)
    {
        var compilation = _catalogCompilation
            ?? throw new InvalidOperationException("Engine not set up. Call Setup first.");
        _state = EnsureEngine().LoadRoster(compilation, xml);
    }

    public void ReloadRoster() => _state = EnsureEngine().ReloadRoster(EnsureState());

    public void Dispose()
    {
        _coreEngine = null;
        _state = null;
        _catalogCompilation = null;
    }

    // ──────────────────────────────────────────────────────────────────
    //  Internal helpers
    // ──────────────────────────────────────────────────────────────────

    private WhamRosterEngine EnsureEngine()
        => _coreEngine ?? throw new InvalidOperationException("Engine not set up. Call Setup first.");

    private WhamRosterState EnsureState()
        => _state ?? throw new InvalidOperationException("Engine not set up. Call Setup first.");

    /// <summary>
    /// The <c>categories</c> output of a step that created a force: category entry id → the ids of
    /// the force's own category nodes of that entry, in force order. Keyed by the same id
    /// <see cref="StateMapper"/> reports as a category's <c>EntryId</c>. Null when the force has none.
    /// </summary>
    private Dictionary<string, List<string>>? CollectForceCategories(string? forceId)
    {
        if (forceId is null || EnsureState().RosterSymbol is not { } roster)
        {
            return null;
        }

        var force = FindForce(roster.Forces, forceId);
        if (force is null)
        {
            return null;
        }

        Dictionary<string, List<string>>? map = null;
        foreach (var cat in force.Categories)
        {
            var entryId = cat.SourceEntry.Id;
            if (string.IsNullOrEmpty(entryId) || string.IsNullOrEmpty(cat.Id))
            {
                continue;
            }

            map ??= new(StringComparer.Ordinal);
            if (!map.TryGetValue(entryId, out var ids))
            {
                map[entryId] = ids = [];
            }
            ids.Add(cat.Id);
        }
        return map;

        static IForceSymbol? FindForce(ImmutableArray<IForceSymbol> forces, string id)
        {
            foreach (var f in forces)
            {
                if (f.Id == id)
                {
                    return f;
                }
                if (FindForce(f.Forces, id) is { } nested)
                {
                    return nested;
                }
            }
            return null;
        }
    }

    private static ICatalogueSymbol ResolveCatalogueById(WhamCompilation compilation, string catalogueId)
    {
        foreach (var cat in compilation.GlobalNamespace.Catalogues)
        {
            if (cat.Id == catalogueId) return cat;
        }
        throw new ArgumentException($"Catalogue '{catalogueId}' not found.", nameof(catalogueId));
    }

    private static IForceEntrySymbol ResolveForceEntryById(WhamCompilation compilation, string forceEntryId)
    {
        foreach (var cat in compilation.GlobalNamespace.Catalogues)
        {
            foreach (var entry in cat.RootContainerEntries)
            {
                if (entry is IForceEntrySymbol fe && fe.Id == forceEntryId)
                    return fe;
                if (entry is IForceEntrySymbol feParent)
                {
                    var nested = FindNestedForceEntry(feParent, forceEntryId);
                    if (nested is not null) return nested;
                }
            }
        }
        throw new ArgumentException($"Force entry '{forceEntryId}' not found.", nameof(forceEntryId));
    }

    private static IForceEntrySymbol? FindNestedForceEntry(IForceEntrySymbol parent, string id)
    {
        foreach (var child in parent.ChildForces)
        {
            if (child.Id == id) return child;
            var nested = FindNestedForceEntry(child, id);
            if (nested is not null) return nested;
        }
        return null;
    }
}
