using WarHub.ArmouryModel.Concrete;
using WarHub.ArmouryModel.EditorServices;
using WarHub.ArmouryModel.Source;

namespace WarHub.ArmouryModel.RosterEngine;

/// <summary>
/// Builds the roster node <see cref="WhamRosterEngine.ExportRosterXml"/> writes. A BattleScribe
/// roster file records some values that wham derives rather than stores; this writes them the way
/// BattleScribe does:
/// <list type="bullet">
///   <item>each selection's costs are its effective costs (entry costs after modifiers, times its
///   number), and the roster's costs are their totals. The stored nodes keep the entry's unmodified
///   costs, so a cost a modifier changed would otherwise be saved at its base value;</item>
///   <item>a cost limit is written only for a cost type that has one. wham keeps a limit for every
///   cost type and marks "no limit" with a negative value; BattleScribe removes a limit set below
///   zero and so never writes one;</item>
///   <item>every force lists BattleScribe's "Uncategorised" category (<c>(No Category)</c>) first,
///   as BattleScribe writes it whether or not a selection uses it.</item>
/// </list>
/// <see cref="RosterLoader"/> derives all three again on load, so a reload is unaffected.
/// </summary>
internal static class RosterExporter
{
    /// <summary>The entry id BattleScribe gives the category of selections that have none.</summary>
    internal const string NoCategoryEntryId = "(No Category)";

    /// <summary>The name BattleScribe gives that category.</summary>
    internal const string NoCategoryName = "Uncategorised";

    public static RosterNode Prepare(RosterState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var rosterSymbol = state.RosterSymbol
            ?? throw new InvalidOperationException("The state has no roster to export.");
        var roster = state.RosterRequired;

        var totals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var forces = rosterSymbol.Forces.Select(x => PrepareForce(x, totals)).ToArray();
        var costs = roster.Costs
            .Select(x => x.WithValue(x.TypeId is { } typeId ? totals.GetValueOrDefault(typeId) : 0m))
            .ToArray();
        var costLimits = roster.CostLimits.Where(x => x.Value >= 0).ToArray();

        return roster
            .WithCosts(costs)
            .WithCostLimits(costLimits)
            .WithForces(forces);
    }

    private static ForceNode PrepareForce(IForceSymbol force, Dictionary<string, decimal> totals)
    {
        var node = force.GetDeclaration() as ForceNode
            ?? throw new InvalidOperationException($"Force '{force.Id}' has no declaration to export.");
        var selections = force.Selections.Select(x => PrepareSelection(x, totals)).ToArray();
        var childForces = force.Forces.Select(x => PrepareForce(x, totals)).ToArray();
        var categories = node.Categories.Prepend(NoCategory(node)).ToArray();

        return node
            .WithCategories(categories)
            .WithSelections(selections)
            .WithForces(childForces);
    }

    private static SelectionNode PrepareSelection(ISelectionSymbol selection, Dictionary<string, decimal> totals)
    {
        var node = selection.GetDeclaration()
            ?? throw new InvalidOperationException($"Selection '{selection.Id}' has no declaration to export.");

        var costs = new List<CostNode>();
        foreach (var cost in selection.EffectiveSourceEntry.Costs)
        {
            if (cost.Type?.Id is not { } typeId)
            {
                continue;
            }
            var value = cost.Value * selection.SelectedCount;
            costs.Add(NodeFactory.Cost(name: cost.Name, typeId: typeId, value: value));
            totals[typeId] = totals.GetValueOrDefault(typeId) + value;
        }

        var children = selection.Selections.Select(x => PrepareSelection(x, totals)).ToArray();
        return node
            .WithCosts(costs.ToArray())
            .WithSelections(children);
    }

    /// <summary>
    /// The "Uncategorised" category node of <paramref name="force"/>. Its id is derived from the
    /// force's, so exporting the same roster twice writes the same document.
    /// </summary>
    private static CategoryNode NoCategory(ForceNode force) =>
        NodeFactory.Category(
            id: $"{force.Id}-uncategorised",
            name: NoCategoryName,
            entryId: NoCategoryEntryId,
            entryGroupId: null,
            customName: null,
            customNotes: null,
            publicationId: null,
            page: null,
            primary: false);
}
