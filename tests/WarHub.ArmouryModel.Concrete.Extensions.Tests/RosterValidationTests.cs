using FluentAssertions;
using WarHub.ArmouryModel.Concrete;
using WarHub.ArmouryModel.Source;
using Xunit;

namespace WarHub.ArmouryModel;

/// <summary>
/// Roster validation raises each error on the roster node BattleScribe raises it on, and
/// identifies the rule (entry id and constraint id) that produced it.
/// </summary>
public class RosterValidationTests
{
    private static readonly CategoryEntryNode Troops = NodeFactory.CategoryEntry("Troops", "cat-troops");

    private static readonly CostTypeNode Points = NodeFactory.CostType("pts", -1m);

    private static readonly GamesystemNode Gamesystem = NodeFactory.Gamesystem("gst")
        .AddCostTypes(Points)
        .AddCategoryEntries(Troops)
        .AddForceEntries(new ForceEntryCore
        {
            Id = "fe",
            Name = "Detachment",
            CategoryLinks = [new CategoryLinkCore { Id = "fe-troops", Name = "Troops", TargetId = "cat-troops" }],
        }.ToNode());

    private static ForceEntryNode ForceEntry => Gamesystem.ForceEntries[0];

    [Fact]
    public void Root_entry_constraint_is_raised_on_the_force_category_node_of_its_primary_category()
    {
        var unit = new SelectionEntryCore
        {
            Id = "se-unit",
            Name = "Unit",
            CategoryLinks = [new CategoryLinkCore { Id = "se-unit-troops", Name = "Troops", TargetId = "cat-troops", Primary = true }],
            Constraints = [MaxOne("con-unit-max", scope: "parent")],
        }.ToNode();
        var catalogue = NodeFactory.Catalogue(Gamesystem, "cat").AddSelectionEntries(unit);
        var force = NodeFactory.Force(ForceEntry, catalogue)
            .AddCategories(NodeFactory.Category(Troops, id: "node-troops"))
            .AddSelections(
                NodeFactory.Selection(unit, entryId: "se-unit")
                    .AddCategories(NodeFactory.Category(Troops).WithPrimary(true)),
                NodeFactory.Selection(unit, entryId: "se-unit")
                    .AddCategories(NodeFactory.Category(Troops).WithPrimary(true)));

        var errors = Validate(catalogue, force);

        var (message, info) = errors.Should().ContainSingle().Subject;
        info.RaisedOn.Should().BeAssignableTo<ICategorySymbol>().Which.Id.Should().Be("node-troops");
        info.RuleEntryId.Should().Be("se-unit");
        info.RuleId.Should().Be("con-unit-max");
        message.Should().Be("Troops has 1 too many selections of Unit (maximum 1)");
    }

    [Fact]
    public void Child_entry_constraint_is_raised_on_the_parent_selection()
    {
        var banner = new SelectionEntryCore
        {
            Id = "se-banner",
            Name = "Banner",
            Constraints = [MaxOne("con-banner-max", scope: "parent")],
        };
        var squad = new SelectionEntryCore
        {
            Id = "se-squad",
            Name = "Squad",
            SelectionEntries = [banner],
        }.ToNode();
        var catalogue = NodeFactory.Catalogue(Gamesystem, "cat").AddSelectionEntries(squad);
        var force = NodeFactory.Force(ForceEntry, catalogue)
            .AddSelections(
                NodeFactory.Selection(squad, entryId: "se-squad", id: "node-squad")
                    .AddSelections(
                        NodeFactory.Selection(squad.SelectionEntries[0], entryId: "se-banner"),
                        NodeFactory.Selection(squad.SelectionEntries[0], entryId: "se-banner")));

        var errors = Validate(catalogue, force);

        var (message, info) = errors.Should().ContainSingle().Subject;
        info.RaisedOn.Should().BeAssignableTo<ISelectionSymbol>().Which.Id.Should().Be("node-squad");
        info.RuleEntryId.Should().Be("se-banner");
        info.RuleId.Should().Be("con-banner-max");
        message.Should().Be("Squad has 1 too many selections of Banner (maximum 1)");
    }

    [Fact]
    public void Roster_cost_limit_is_raised_on_the_roster()
    {
        var unit = new SelectionEntryCore { Id = "se-unit", Name = "Unit" }.ToNode();
        var catalogue = NodeFactory.Catalogue(Gamesystem, "cat").AddSelectionEntries(unit);
        var force = NodeFactory.Force(ForceEntry, catalogue)
            .AddSelections(
                NodeFactory.Selection(unit, entryId: "se-unit")
                    .AddCosts(NodeFactory.Cost(Points, 150m)));

        var errors = Validate(catalogue, force, costLimit: 100m);

        var (message, info) = errors.Should().ContainSingle().Subject;
        info.RaisedOn.Should().BeAssignableTo<IRosterSymbol>();
        info.RuleEntryId.Should().Be("costLimits");
        info.RuleId.Should().Be(Points.Id);
        message.Should().Be("Roster is over the pts limit by 50pts");
    }

    [Fact]
    public void Descendants_of_a_linked_selection_are_not_counted_as_selections_of_the_link()
    {
        // Selections reached through a link carry the link's id in their path, and so do
        // their descendants' paths ("link::child"); only the link's own selection counts.
        var character = new SelectionEntryCore
        {
            Id = "se-character",
            Name = "Character",
            Constraints = [MaxOne("con-character-max", scope: "roster", includeChildSelections: true)],
            SelectionEntries = [new SelectionEntryCore { Id = "se-weapon", Name = "Weapon" }],
        }.ToNode();
        var vehicle = new SelectionEntryCore
        {
            Id = "se-vehicle",
            Name = "Vehicle",
            EntryLinks =
            [
                new EntryLinkCore { Id = "el-driver", Name = "Character", TargetId = "se-character", Type = EntryLinkKind.SelectionEntry },
            ],
        }.ToNode();
        var catalogue = NodeFactory.Catalogue(Gamesystem, "cat")
            .AddSharedSelectionEntries(character)
            .AddSelectionEntries(vehicle);
        var force = NodeFactory.Force(ForceEntry, catalogue)
            .AddSelections(
                NodeFactory.Selection(vehicle, entryId: "se-vehicle")
                    .AddSelections(
                        NodeFactory.Selection(character, entryId: "el-driver::se-character")
                            .AddSelections(
                                NodeFactory.Selection(character.SelectionEntries[0], entryId: "el-driver::se-weapon"))));

        var errors = Validate(catalogue, force);

        errors.Should().BeEmpty();
    }

    private static ConstraintCore MaxOne(string id, string scope, bool includeChildSelections = false) => new()
    {
        Id = id,
        Field = "selections",
        Scope = scope,
        Value = 1,
        Type = ConstraintKind.Maximum,
        IncludeChildSelections = includeChildSelections,
    };

    private static List<(string Message, RosterValidationDiagnosticInfo Info)> Validate(
        CatalogueNode catalogue, ForceNode force, decimal costLimit = -1m)
    {
        var roster = NodeFactory.Roster(Gamesystem, "Roster")
            .AddForces(force)
            .WithCosts(NodeFactory.Cost(Points, 0m))
            .WithCostLimits(NodeFactory.CostLimit(Points, costLimit));
        var compilation = WhamCompilation.Create([
            SourceTree.CreateForRoot(Gamesystem),
            SourceTree.CreateForRoot(catalogue),
            SourceTree.CreateForRoot(roster),
        ]);
        var diagnostics = compilation.GetDiagnostics(TestContext.Current.CancellationToken);
        diagnostics.Where(d => d is not WhamDiagnostic { DiagnosticInfo: RosterValidationDiagnosticInfo })
            .Should().BeEmpty("the test data binds cleanly");
        return diagnostics
            .Select(d => d is WhamDiagnostic { DiagnosticInfo: RosterValidationDiagnosticInfo info }
                ? (d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), info)
                : default)
            .Where(x => x.info is not null)
            .ToList();
    }
}
