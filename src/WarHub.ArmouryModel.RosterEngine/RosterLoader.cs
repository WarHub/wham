using System.Xml;
using System.Xml.Linq;
using WarHub.ArmouryModel.Concrete;
using WarHub.ArmouryModel.EditorServices;
using WarHub.ArmouryModel.Source;
using WarHub.ArmouryModel.Source.BattleScribe;
using WarHub.ArmouryModel.Source.XmlFormat;

namespace WarHub.ArmouryModel.RosterEngine;

/// <summary>
/// Reads a BattleScribe <c>.ros</c> document (<see cref="Parse"/>) and re-links the roster against a
/// catalogue compilation (<see cref="Link"/>), so that a loaded roster is the roster
/// <see cref="WhamRosterEngine"/> would have built itself from the same selections. Every refusal
/// is a <see cref="RosterLoadException"/>.
/// </summary>
internal static class RosterLoader
{
    private const string ForcesElementName = "forces";

    // ──────────────────────────────────────────────────────────────────────
    //  Parse: .ros XML → RosterNode
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Reads a <c>.ros</c> document into a <see cref="RosterNode"/>, carrying it as written: ids,
    /// names, numbers, customisations and <c>battleScribeVersion</c> are kept, nothing is validated
    /// against game data yet (see <see cref="Link"/>).
    /// <para>
    /// The reader follows BattleScribe's, which is the reference the conformance suite records:
    /// <list type="bullet">
    ///   <item>it matches elements by name, not by namespace, so a roster in a foreign or missing
    ///   schema namespace still loads;</item>
    ///   <item>it requires the roster's <c>&lt;forces&gt;</c> element, even when it is empty
    ///   (<c>&lt;forces/&gt;</c>). The writer omits an empty list, so a roster saved with no forces
    ///   cannot be read back — BattleScribe's behaviour, and the reason a forceless reload is
    ///   refused;</item>
    ///   <item>it words a document that is not well-formed as <c>ParseError at [row,col]:[r,c]</c>,
    ///   and an empty document as a premature end of file.</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <exception cref="RosterLoadException">The document cannot be read as a roster.</exception>
    public static RosterNode Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (string.IsNullOrWhiteSpace(xml))
        {
            // No root element to decide a document type from.
            throw new RosterLoadException(ParseError(1, 1, "Premature end of file."));
        }

        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            document = XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new RosterLoadException(ParseError(ex.LineNumber, ex.LinePosition, ex.Message), ex);
        }

        // XDocument.Load throws "Root element is missing" rather than returning a rootless document.
        var root = document.Root!;
        if (root.Name.LocalName != RootElementNames.Roster)
        {
            throw new RosterLoadException(
                $"This document is not a roster: its root element is <{root.Name.LocalName}>, not <{RootElementNames.Roster}>.");
        }

        if (!root.Elements().Any(x => x.Name.LocalName == ForcesElementName))
        {
            throw new RosterLoadException(
                $"Unable to satisfy the required <{ForcesElementName}> element on field '{ForcesElementName}' " +
                $"of roster '{(string?)root.Attribute("name")}': a roster document lists its forces, even " +
                $"when there are none (<{ForcesElementName}/>).");
        }

        MoveIntoRosterNamespace(root);

        try
        {
            using var reader = document.CreateReader();
            return BattleScribeXmlSerializer.Instance.DeserializeRoster(x => x.Deserialize(reader))
                ?? throw new RosterLoadException("The roster document deserialized to nothing.");
        }
        catch (InvalidOperationException ex)
        {
            // XmlSerializer reports a value it cannot read (number="many") as "There is an error in
            // XML document", with the reason in the inner exception.
            var reason = ex.InnerException is { } inner ? $" {inner.Message}" : "";
            throw new RosterLoadException($"{ex.Message}{reason}", ex);
        }
    }

    /// <summary>The wording of a document that is not well-formed XML.</summary>
    private static string ParseError(int line, int column, string message)
        => $"ParseError at [row,col]:[{line},{column}]: {message}";

    /// <summary>
    /// Puts every element in the roster schema namespace, dropping the document's own namespace
    /// declarations, so the namespace-aware serializer reads it the way a name-matching reader does.
    /// </summary>
    private static void MoveIntoRosterNamespace(XElement root)
    {
        XNamespace rosterNamespace = Namespaces.RosterXmlns;
        foreach (var element in root.DescendantsAndSelf())
        {
            element.Attributes().Where(x => x.IsNamespaceDeclaration).Remove();
            element.Name = rosterNamespace + element.Name.LocalName;
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    //  Link: RosterNode → RosterNode re-derived from the catalogue compilation
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Re-links a roster against <paramref name="catalogCompilation"/>, the game system and
    /// catalogues it will be edited with.
    /// <para>
    /// What the roster <em>chose</em> is kept exactly as written: every force and selection, their
    /// order, nesting, numbers, names, customisations and — so that ids captured before a save still
    /// address the same nodes after a load — their ids. What the engine <em>derives</em> from game data
    /// is derived again, the same way <see cref="WhamRosterEngine"/> derives it when it builds a
    /// roster, because a file's copy may be stale, partial or absent: selection costs and categories,
    /// force categories (a category node that survives keeps its id and notes), the roster's costs
    /// (one per cost type, totalled) and a cost limit for every cost type (the file's, or the type's
    /// default).
    /// </para>
    /// <para>
    /// A reference the compilation cannot resolve is refused rather than carried: a roster built for
    /// another game system, a force naming a catalogue or force entry that is not loaded, and a
    /// selection naming an entry its force or parent selection does not offer. A missing
    /// <c>gameSystemId</c> links to the loaded game system.
    /// </para>
    /// </summary>
    /// <exception cref="RosterLoadException">The roster references game data the compilation does not hold.</exception>
    public static RosterNode Link(RosterNode roster, WhamCompilation catalogCompilation)
    {
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(catalogCompilation);

        var gamesystem = catalogCompilation.GlobalNamespace.RootCatalogue;
        var gamesystemDecl = gamesystem.GetGamesystemDeclaration()
            ?? throw new InvalidOperationException("Compilation contains no gamesystem declaration.");

        if (!string.IsNullOrEmpty(roster.GameSystemId) && roster.GameSystemId != gamesystem.Id)
        {
            throw new RosterLoadException(
                $"Roster '{roster.Name}' was built for game system '{roster.GameSystemId}' ({roster.GameSystemName}), " +
                $"which is not loaded: the loaded game system is '{gamesystem.Id}' ({gamesystem.Name}).");
        }

        var catalogues = catalogCompilation.GlobalNamespace.Catalogues;
        var forces = roster.Forces.Select(x => LinkForce(x, catalogues)).ToArray();

        var costTypes = gamesystemDecl.CostTypes;
        var costLimits = costTypes
            .Select(ct => roster.CostLimits.FirstOrDefault(cl => cl.TypeId == ct.Id)
                ?? NodeFactory.CostLimit(ct, ct.DefaultCostLimit))
            .ToArray();

        return roster
            .WithId(EnsureId(roster.Id))
            .WithGameSystemId(gamesystem.Id)
            .WithCosts(costTypes.Select(ct => NodeFactory.Cost(ct, 0m)).ToArray())
            .WithCostLimits(costLimits)
            .WithForces(forces)
            .WithUpdatedCostTotals();
    }

    private static ForceNode LinkForce(ForceNode force, ImmutableArray<ICatalogueSymbol> catalogues)
    {
        var catalogue = catalogues.FirstOrDefault(x => x.Id == force.CatalogueId)
            ?? throw new RosterLoadException(
                $"Force '{force.Id}' ({force.Name}) names catalogue '{force.CatalogueId}' ({force.CatalogueName}), " +
                $"which is not loaded (loaded: {string.Join(", ", catalogues.Select(x => $"'{x.Id}'"))}).");

        var forceEntry = FindForceEntry(catalogue, force.EntryId)
            ?? throw new RosterLoadException(
                $"Force '{force.Id}' ({force.Name}) names force entry '{force.EntryId}', which catalogue " +
                $"'{catalogue.Id}' ({catalogue.Name}) and its game system do not define.");

        var rootEntries = EntryResolver.GetAvailableEntries(catalogue);
        var scope = $"force '{force.Id}' ({force.Name}) of catalogue '{catalogue.Id}'";
        var selections = force.Selections.Select(x => LinkSelection(x, rootEntries, scope)).ToArray();

        return force
            .WithId(EnsureId(force.Id))
            .WithCategories(KeepLoadedIds(WhamRosterEngine.BuildForceCategories(forceEntry, catalogue), force.Categories))
            .WithSelections(selections)
            .WithForces(force.Forces.Select(x => LinkForce(x, catalogues)).ToArray());
    }

    private static SelectionNode LinkSelection(
        SelectionNode selection,
        IReadOnlyList<AvailableEntry> available,
        string scope)
    {
        var avail = EntryResolver.FindByEntryIdOrDefault(available, selection.EntryId ?? "")
            ?? throw new RosterLoadException(
                $"Selection '{selection.Id}' ({selection.Name}) names entry '{selection.EntryId}', which " +
                $"{scope} does not offer.");

        // Normalise to the "linkId::targetId" path the engine writes, which the binder resolves.
        var entryId = EntryResolver.ComputeCompositeEntryId(avail);
        var number = selection.Number;
        var costs = WhamRosterEngine.BuildSelectionCosts(avail.Symbol)
            .Select(x => x.WithValue(x.Value * number))
            .ToArray();
        var categories = KeepLoadedIds(
            WhamRosterEngine.BuildSelectionCategories(avail.Symbol, avail.SourceGroup),
            selection.Categories);

        // Children are offered by the resolved entry, under the link prefix that reached it —
        // the same lookup SelectChildEntryById makes.
        var lastSeparator = entryId.LastIndexOf(WhamRosterEngine.EntryLinkIdSeparator, StringComparison.Ordinal);
        var linkPrefix = lastSeparator >= 0 ? entryId[..lastSeparator] : "";
        var childEntries = EntryResolver.GetChildEntries(EntryResolver.ResolveEntry(avail.Symbol), linkPrefix);
        var childScope = $"selection '{selection.Id}' ({selection.Name})";
        var children = selection.Selections.Select(x => LinkSelection(x, childEntries, childScope)).ToArray();

        return selection
            .WithId(EnsureId(selection.Id))
            .WithEntryId(entryId)
            .WithCosts(costs)
            .WithCategories(categories)
            .WithSelections(children);
    }

    /// <summary>
    /// Finds a force entry by id among the root force entries of <paramref name="catalogue"/> and
    /// of its game system, including nested child force entries.
    /// </summary>
    private static IForceEntrySymbol? FindForceEntry(ICatalogueSymbol catalogue, string? forceEntryId)
    {
        if (string.IsNullOrEmpty(forceEntryId))
        {
            return null;
        }
        return Find(catalogue.RootContainerEntries.OfType<IForceEntrySymbol>())
            ?? (catalogue.IsGamesystem ? null : Find(catalogue.Gamesystem.RootContainerEntries.OfType<IForceEntrySymbol>()));

        IForceEntrySymbol? Find(IEnumerable<IForceEntrySymbol> entries)
        {
            foreach (var entry in entries)
            {
                if (entry.Id == forceEntryId)
                {
                    return entry;
                }
                if (Find(entry.ChildForces) is { } nested)
                {
                    return nested;
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Gives each derived category the id and customisation of a loaded category of the same entry,
    /// when there is one, so a category node keeps its identity across a save and load.
    /// </summary>
    private static CategoryNode[] KeepLoadedIds(CategoryNode[] derived, IEnumerable<CategoryNode> loaded)
    {
        var unclaimed = loaded.Where(x => !string.IsNullOrEmpty(x.Id)).ToList();
        for (var i = 0; i < derived.Length; i++)
        {
            var match = unclaimed.Find(x => x.EntryId == derived[i].EntryId);
            if (match is null)
            {
                continue;
            }
            unclaimed.Remove(match);
            derived[i] = derived[i]
                .WithId(match.Id)
                .WithCustomName(match.CustomName)
                .WithCustomNotes(match.CustomNotes);
        }
        return derived;
    }

    private static string EnsureId(string? id) => string.IsNullOrEmpty(id) ? NodeFactory.NewId() : id;
}
