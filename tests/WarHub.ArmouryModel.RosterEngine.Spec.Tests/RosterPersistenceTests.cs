using BattleScribeSpec.Protocol;
using FluentAssertions;
using WarHub.ArmouryModel.Concrete;
using WarHub.ArmouryModel.EditorServices;
using WarHub.ArmouryModel.Source;
using Xunit;
using CoreEngine = WarHub.ArmouryModel.RosterEngine.WhamRosterEngine;

namespace WarHub.ArmouryModel.RosterEngine.Spec.Tests;

/// <summary>
/// Roster load, export and reload on <see cref="CoreEngine"/>, and their wiring through
/// <see cref="SpecRosterEngineAdapter"/>: the round trip is lossless, node ids survive it, derived
/// data is re-derived from the catalogue, and every refusal is a <see cref="RosterLoadException"/>
/// that leaves the roster in hand untouched.
/// </summary>
public class RosterPersistenceTests
{
    private const string RosterNamespace = "http://www.battlescribe.net/schema/rosterSchema";

    private static readonly CoreEngine Engine = new();

    private static (ProtocolGameSystem GameSystem, ProtocolCatalogue[] Catalogues) CreateSetup()
    {
        var gs = new ProtocolGameSystem
        {
            Id = "gs-1",
            Name = "Test System",
            CostTypes =
            [
                new ProtocolCostType { Id = "pts", Name = "pts", DefaultCostLimit = -1 },
                new ProtocolCostType { Id = "pl", Name = "PL", DefaultCostLimit = -1 },
            ],
            CategoryEntries =
            [
                new ProtocolCategoryEntry { Id = "cat-hq", Name = "HQ" },
                new ProtocolCategoryEntry { Id = "cat-troops", Name = "Troops" },
            ],
            ForceEntries =
            [
                new ProtocolForceEntry
                {
                    Id = "fe-1",
                    Name = "Detachment",
                    CategoryLinks =
                    [
                        new ProtocolCategoryLink { Id = "cl-fe-hq", TargetId = "cat-hq", Name = "HQ" },
                        new ProtocolCategoryLink { Id = "cl-fe-troops", TargetId = "cat-troops", Name = "Troops" },
                    ],
                },
            ],
        };
        var cat = new ProtocolCatalogue
        {
            Id = "cat-1",
            Name = "Test Catalogue",
            GameSystemId = "gs-1",
            SelectionEntries =
            [
                new ProtocolSelectionEntry
                {
                    Id = "se-captain",
                    Name = "Captain",
                    Type = "unit",
                    Costs =
                    [
                        new ProtocolCostValue { Name = "pts", TypeId = "pts", Value = 25 },
                        new ProtocolCostValue { Name = "PL", TypeId = "pl", Value = 2 },
                    ],
                    CategoryLinks = [new ProtocolCategoryLink { Id = "cl-captain-hq", TargetId = "cat-hq", Name = "HQ", Primary = true }],
                },
                new ProtocolSelectionEntry
                {
                    Id = "se-squad",
                    Name = "Squad",
                    Type = "unit",
                    Costs = [new ProtocolCostValue { Name = "pts", TypeId = "pts", Value = 10 }],
                    CategoryLinks = [new ProtocolCategoryLink { Id = "cl-squad-troops", TargetId = "cat-troops", Name = "Troops", Primary = true }],
                    SelectionEntries =
                    [
                        new ProtocolSelectionEntry
                        {
                            Id = "se-trooper",
                            Name = "Trooper",
                            Type = "model",
                            Costs = [new ProtocolCostValue { Name = "pts", TypeId = "pts", Value = 7 }],
                        },
                    ],
                },
            ],
            EntryLinks = [new ProtocolEntryLink { Id = "el-relic", Name = "Relic", TargetId = "se-relic" }],
            SharedSelectionEntries =
            [
                new ProtocolSelectionEntry
                {
                    Id = "se-relic",
                    Name = "Relic",
                    Type = "upgrade",
                    Costs = [new ProtocolCostValue { Name = "pts", TypeId = "pts", Value = 15 }],
                },
            ],
        };
        return (gs, [cat]);
    }

    private static WhamCompilation CreateCompilation()
    {
        var (gs, cats) = CreateSetup();
        return ProtocolConverter.CreateCompilation(gs, cats);
    }

    /// <summary>
    /// A roster built through the engine: a Detachment holding a Captain (renamed, with notes), a
    /// Squad of three Troopers and a Relic selected through an entry link, with a points limit.
    /// </summary>
    private static (RosterState State, string ForceId, string SquadId, string TrooperId, string CaptainId) BuildRoster(
        WhamCompilation compilation)
    {
        var state = Engine.CreateRoster(compilation, "Persisted Roster");
        var catalogue = compilation.GlobalNamespace.Catalogues.First(x => x.Id == "cat-1");
        var forceEntry = compilation.GlobalNamespace.RootCatalogue.RootContainerEntries
            .OfType<IForceEntrySymbol>().Single();

        var force = Engine.AddForceById(state, forceEntry, catalogue);
        var forceId = force.ForceId!;
        var squad = Engine.SelectEntryById(force.State, forceId, "se-squad");
        var trooper = Engine.SelectChildEntryById(squad.State, forceId, squad.SelectionId!, "se-trooper");
        state = Engine.SetSelectionCountById(trooper.State, forceId, trooper.SelectionId!, 3);
        var captain = Engine.SelectEntryById(state, forceId, "se-captain");
        state = Engine.SetCustomizationById(captain.State, forceId, captain.SelectionId, null, "Lord Captain", "Leads from the front");
        state = Engine.SelectEntryById(state, forceId, "el-relic").State;
        state = Engine.SetCostLimit(state, "pts", 500);
        return (state, forceId, squad.SelectionId!, trooper.SelectionId!, captain.SelectionId!);
    }

    private static string Ros(string forces, string costs = "<costs/>", string gameSystemId = "gs-1", string xmlns = RosterNamespace)
        => $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <roster id="ros-1" name="Loaded Roster" battleScribeVersion="2.03" gameSystemId="{gameSystemId}" gameSystemName="Test System" gameSystemRevision="1" xmlns="{xmlns}">
              {costs}
              {forces}
            </roster>
            """;

    private static string Force(string selections, string catalogueId = "cat-1", string entryId = "fe-1")
        => $"""
            <forces>
              <force id="f-1" name="Detachment" entryId="{entryId}" catalogueId="{catalogueId}" catalogueRevision="1" catalogueName="Test Catalogue">
                <selections>{selections}</selections>
              </force>
            </forces>
            """;

    // ──────────────────────────────────────────────────────────────────
    //  Export → load round trip
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void ExportRosterXml_WritesBattleScribeRosterDocument()
    {
        var (state, forceId, squadId, _, _) = BuildRoster(CreateCompilation());

        var xml = Engine.ExportRosterXml(state);

        xml.Should().StartWith("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
        var root = System.Xml.Linq.XDocument.Parse(xml).Root!;
        root.Name.LocalName.Should().Be("roster");
        root.Name.NamespaceName.Should().Be(RosterNamespace);
        xml.Should().Contain($"id=\"{forceId}\"").And.Contain($"id=\"{squadId}\"");
    }

    [Fact]
    public void LoadRoster_OfExportedRoster_RoundTripsByteForByte()
    {
        var compilation = CreateCompilation();
        var (state, _, _, _, _) = BuildRoster(compilation);
        var exported = Engine.ExportRosterXml(state);

        var loaded = Engine.LoadRoster(compilation, exported);

        Engine.ExportRosterXml(loaded).Should().Be(exported);
    }

    [Fact]
    public void ReloadRoster_KeepsEveryNodeAndItsId()
    {
        var (state, forceId, squadId, trooperId, captainId) = BuildRoster(CreateCompilation());
        var before = state.RosterRequired;

        var reloaded = Engine.ReloadRoster(state).RosterRequired;

        reloaded.Id.Should().Be(before.Id);
        reloaded.Name.Should().Be("Persisted Roster");
        var force = reloaded.Forces.Should().ContainSingle().Subject;
        force.Id.Should().Be(forceId);
        force.Categories.Select(x => x.Id).Should().Equal(before.Forces[0].Categories.Select(x => x.Id));
        force.Selections.Select(x => x.Id).Should().Equal(before.Forces[0].Selections.Select(x => x.Id));
        var squad = force.Selections.Single(x => x.Id == squadId);
        var trooper = squad.Selections.Should().ContainSingle().Subject;
        trooper.Id.Should().Be(trooperId);
        trooper.Number.Should().Be(3);
        var captain = force.Selections.Single(x => x.Id == captainId);
        captain.CustomName.Should().Be("Lord Captain");
        captain.CustomNotes.Should().Be("Leads from the front");
        force.Selections.Should().Contain(x => x.EntryId == "el-relic::se-relic");
        reloaded.CostLimits.Should().Contain(x => x.TypeId == "pts" && x.Value == 500);
        reloaded.Costs.Single(x => x.TypeId == "pts").Value.Should().Be(10 + 21 + 25 + 15);
    }

    [Fact]
    public void ReloadRoster_LeavesRosterLive_ForIdsCapturedBeforeTheReload()
    {
        var (state, forceId, squadId, trooperId, _) = BuildRoster(CreateCompilation());

        state = Engine.ReloadRoster(state);
        state = Engine.SetSelectionCountById(state, forceId, trooperId, 5);
        state = Engine.DeselectSelectionById(state, forceId, squadId);

        var force = state.RosterRequired.Forces.Single();
        force.Selections.Should().NotContain(x => x.Id == squadId);
        state.RosterRequired.Costs.Single(x => x.TypeId == "pts").Value.Should().Be(25 + 15);
    }

    // ──────────────────────────────────────────────────────────────────
    //  Load re-links against the catalogue
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void LoadRoster_RederivesCostsAndCategories_FromTheCatalogue()
    {
        // Stale roster and selection costs, no force categories, a placeholder selection category,
        // and no PL cost on the Captain at all: everything derived must come from game data.
        var xml = Ros(
            costs: """<costs><cost name="pts" typeId="pts" value="999"/></costs>""",
            forces: Force("""
                <selection id="s-captain" name="Captain" entryId="se-captain" number="1" type="unit">
                  <costs><cost name="pts" typeId="pts" value="999"/></costs>
                  <categories><category id="c-captain" name="Uncategorized" entryId="(No Category)" primary="true"/></categories>
                </selection>
                <selection id="s-squad" name="Squad" entryId="se-squad" number="2" type="unit">
                  <categories><category id="c-squad" name="Troops" entryId="cat-troops" primary="true"/></categories>
                  <selections>
                    <selection id="s-trooper" name="Trooper" entryId="se-trooper" number="4" type="model"/>
                  </selections>
                </selection>
                """));

        var roster = Engine.LoadRoster(CreateCompilation(), xml).RosterRequired;

        roster.Id.Should().Be("ros-1");
        roster.Name.Should().Be("Loaded Roster");
        roster.Costs.Select(x => (x.TypeId, x.Value)).Should().Equal(("pts", 25m + 20m + 28m), ("pl", 2m));
        roster.CostLimits.Select(x => x.TypeId).Should().Equal("pts", "pl");
        var force = roster.Forces.Single();
        force.Categories.Select(x => x.EntryId).Should().Equal("cat-hq", "cat-troops");
        var captain = force.Selections.Single(x => x.Id == "s-captain");
        captain.Costs.Select(x => (x.TypeId, x.Value)).Should().Equal(("pts", 25m), ("pl", 2m));
        captain.Categories.Should().ContainSingle().Which.EntryId.Should().Be("cat-hq");
        var squad = force.Selections.Single(x => x.Id == "s-squad");
        squad.Number.Should().Be(2);
        squad.Costs.Single().Value.Should().Be(20);
        // A category of the same entry keeps the loaded node's id.
        squad.Categories.Should().ContainSingle().Which.Id.Should().Be("c-squad");
        squad.Selections.Single().Costs.Single().Value.Should().Be(28);
    }

    [Fact]
    public void LoadRoster_ReadsRosterInForeignNamespace()
    {
        var xml = Ros(
            xmlns: "http://www.battlescribe.net/schema/NOT-A-REAL-SCHEMA",
            forces: Force("""<selection id="s-squad" name="Squad" entryId="se-squad" number="1" type="unit"/>"""));

        var roster = Engine.LoadRoster(CreateCompilation(), xml).RosterRequired;

        roster.Forces.Single().Selections.Single().Id.Should().Be("s-squad");
    }

    [Fact]
    public void LoadRoster_AcceptsEmptyForcesElement()
    {
        var roster = Engine.LoadRoster(CreateCompilation(), Ros("<forces/>")).RosterRequired;

        roster.Name.Should().Be("Loaded Roster");
        roster.Forces.Should().BeEmpty();
    }

    // ──────────────────────────────────────────────────────────────────
    //  Refusals
    // ──────────────────────────────────────────────────────────────────

    public static TheoryData<string, string, string> RefusedPayloads() => new()
    {
        { "empty", "", "Premature end of file" },
        { "whitespace", "  \n ", "Premature end of file" },
        { "truncated", """<?xml version="1.0"?><roster id="r" name="Broken" gameSystemId="gs-1" """, "ParseError at [row,col]:[1," },
        { "not a roster", """<catalogue id="c" name="C" xmlns="http://www.battlescribe.net/schema/catalogueSchema"/>""", "not a roster" },
        { "no forces element", Ros(""), "on field 'forces'" },
        {
            "unreadable attribute value",
            Ros(Force("""<selection id="s-squad" name="Squad" entryId="se-squad" number="many" type="unit"/>""")),
            "error in XML document"
        },
        { "unknown game system", Ros("<forces/>", gameSystemId: "gs-other"), "'gs-other'" },
        { "unknown catalogue", Ros(Force("", catalogueId: "cat-other")), "'cat-other'" },
        { "unknown force entry", Ros(Force("", entryId: "fe-other")), "'fe-other'" },
        {
            "unknown selection entry",
            Ros(Force("""<selection id="s-x" name="X" entryId="se-other" number="1" type="unit"/>""")),
            "'se-other'"
        },
        {
            "child entry at the root",
            Ros(Force("""<selection id="s-t" name="Trooper" entryId="se-trooper" number="1" type="model"/>""")),
            "'se-trooper'"
        },
    };

    [Theory]
    [MemberData(nameof(RefusedPayloads))]
    public void LoadRoster_RefusesPayload(string payloadName, string xml, string messageContains)
    {
        var act = () => Engine.LoadRoster(CreateCompilation(), xml);

        act.Should().Throw<RosterLoadException>(payloadName)
            .Which.Message.Should().Contain(messageContains);
    }

    [Fact]
    public void ReloadRoster_OfForcelessRoster_IsRefused()
    {
        // The writer omits an empty <forces> list and the reader requires it, as BattleScribe's do.
        var state = Engine.CreateRoster(CreateCompilation(), "Empty");

        Engine.ExportRosterXml(state).Should().NotContain("<forces");
        var act = () => Engine.ReloadRoster(state);

        act.Should().Throw<RosterLoadException>().Which.Message.Should().Contain("on field 'forces'");
    }

    // ──────────────────────────────────────────────────────────────────
    //  Adapter wiring
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void Adapter_RefusedLoad_KeepsTheRosterInHand()
    {
        using var adapter = new SpecRosterEngineAdapter();
        var (gs, cats) = CreateSetup();
        adapter.Setup(gs, cats);
        var forceId = adapter.AddForce("fe-1", "cat-1").ForceId!;
        adapter.SelectEntry(forceId, "se-squad");
        var before = adapter.ExportRosterXml();

        var act = () => adapter.LoadRoster(Ros(Force("", catalogueId: "cat-other")));

        act.Should().Throw<RosterLoadException>();
        adapter.ExportRosterXml().Should().Be(before);
        adapter.GetRosterState().Forces.Single().Selections.Single().Name.Should().Be("Squad");
    }

    [Fact]
    public void Adapter_LoadThenReload_KeepsIdsAndState()
    {
        using var adapter = new SpecRosterEngineAdapter();
        var (gs, cats) = CreateSetup();
        adapter.Setup(gs, cats);
        adapter.LoadRoster(Ros(Force("""<selection id="s-squad" name="Squad" entryId="se-squad" number="1" type="unit"/>""")));
        var loaded = adapter.GetRosterState();

        adapter.ReloadRoster();
        var reloaded = adapter.GetRosterState();

        loaded.Name.Should().Be("Loaded Roster");
        reloaded.Should().BeEquivalentTo(loaded);
        adapter.DeselectSelection("f-1", "s-squad");
        adapter.GetRosterState().Forces.Single().Selections.Should().BeEmpty();
    }
}
