using FluentAssertions;
using WarHub.ArmouryModel.EditorServices.Formatting;
using WarHub.ArmouryModel.Source;
using Xunit;
using static WarHub.ArmouryModel.Source.NodeFactory;

namespace WarHub.ArmouryModel.EditorServices;

public class RosterFormatterTests
{
    private static RosterNode CreateRoster() =>
        Roster(Gamesystem("TestGst"), "Test Roster");

    [Fact]
    public void Format_Json_ReturnsValidJsonContainingRosterName()
    {
        var roster = CreateRoster();
        var format = new RosterFormat { Method = FormatMethod.Json };

        var result = RosterFormatter.Format(roster, format);

        result.Should().Contain("\"name\"").And.Contain("Test Roster");
    }

    [Fact]
    public void Format_Handlebars_WithSimpleTemplate_ReturnsRosterName()
    {
        var roster = CreateRoster();
        var format = new RosterFormat { Method = FormatMethod.Handlebars, Template = "{{roster.name}}" };

        var result = RosterFormatter.Format(roster, format);

        result.Should().Be("Test Roster");
    }

    [Fact]
    public void Format_Handlebars_WithNullTemplate_ReturnsEmptyString()
    {
        var roster = CreateRoster();
        var format = new RosterFormat { Method = FormatMethod.Handlebars, Template = null };

        var result = RosterFormatter.Format(roster, format);

        result.Should().BeEmpty();
    }

    [Fact]
    public void Format_Handlebars_WithInvalidTemplate_ReturnsErrorMessage()
    {
        var roster = CreateRoster();
        var format = new RosterFormat { Name = "BadTemplate", Method = FormatMethod.Handlebars, Template = "{{#each}}{{/if}}" };

        var result = RosterFormatter.Format(roster, format);

        result.Should().Contain("Error:");
    }

    [Fact]
    public void Format_UnknownFormatMethod_ThrowsArgumentException()
    {
        var roster = CreateRoster();
        var format = new RosterFormat { Method = (FormatMethod)999 };

        var act = () => RosterFormatter.Format(roster, format);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void BuiltinFormatters_ReturnsNonEmptyCollection()
    {
        RosterFormatter.BuiltinFormatters.Should().NotBeEmpty();
    }

    // Names come from roster and catalogue files, which can be crafted. The HTML output is shown in
    // the app, so markup in a name must come out escaped.
    private const string Markup = "<img src=x onerror=alert(1)>";

    [Fact]
    public void Format_DefaultHtmlTemplate_EscapesNamesAtEveryLevel()
    {
        var cost = new CostCore { Name = "Cost" + Markup, TypeId = "pts", Value = 5 };
        var selection = new SelectionCore
        {
            Name = "Selection" + Markup,
            Costs = [cost],
            Selections = [new SelectionCore { Name = "Child" + Markup }],
        };
        var force = new ForceCore
        {
            Name = "Force" + Markup,
            CatalogueName = "Catalogue" + Markup,
            Selections = [selection],
        };
        var roster = (Roster(Gamesystem("Gst" + Markup), "Roster" + Markup).Core with
        {
            Costs = [cost],
            Forces = [force],
        }).ToNode();
        var format = RosterFormatter.BuiltinFormatters.Single(x => x.OutputFormat == OutputFormat.Html);

        var result = RosterFormatter.Format(roster, format);

        result.Should().NotContain("<img");
        // roster, game system, roster cost, force, catalogue, selection, selection cost, child selection
        CountOccurrences(result, "&lt;img").Should().Be(8);
    }

    [Theory]
    [InlineData("<div>\n    {{> p}}\n</div>")]
    [InlineData("<div>\r\n\t{{> p}}\r\n</div>")]
    [InlineData("<ul>\n  {{#with roster}}\n  <li>\n    {{> p}}\n  </li>\n  {{/with}}\n</ul>")]
    [InlineData("<div>\n    {{> p}}\n    <i>{{> p}}</i>\n</div>")]
    [InlineData("<div>\n    {{>p}}\n</div>")]
    [InlineData("<div>\n    {{ > p}}\n</div>")]
    [InlineData("<div>\n    {{\n    > p}}\n</div>")]
    [InlineData("    {{> p}}\n")]
    public void Format_Handlebars_IndentedPartialCall_EscapesValues(string body)
    {
        var roster = CreateRoster().WithName(Markup);
        var format = new RosterFormat
        {
            Template = body + "{{#*inline \"p\"}}[{{@root.roster.name}}]{{/inline}}",
        };

        var result = RosterFormatter.Format(roster, format);

        result.Should().NotContain("<img").And.Contain("[&lt;img");
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }
}
