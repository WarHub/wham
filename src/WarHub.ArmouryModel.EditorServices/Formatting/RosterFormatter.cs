using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using HandlebarsDotNet;
using WarHub.ArmouryModel.Source;

namespace WarHub.ArmouryModel.EditorServices.Formatting;

public static partial class RosterFormatter
{
    private static readonly JsonSerializerOptions jsonOptions = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    public static ImmutableArray<RosterFormat> BuiltinFormatters { get; } =
        FormatManifestResources.GetFormatJsonResourceNames()
        .Select(name => FormatManifestResources.LoadFormatDefinition(name))
        .ToImmutableArray();

    /// <summary>
    /// Handlebars template can reference members of <see cref="RosterCore"/>
    /// by accessing the root context's "roster" property: <code>Name: {{roster.name}}</code>.
    /// </summary>
    /// <param name="roster"></param>
    /// <param name="format"></param>
    /// <returns></returns>
    public static string Format(RosterNode roster, RosterFormat format)
    {
        return format.Method switch
        {
            FormatMethod.Handlebars => GetHandlebars(),
            FormatMethod.Json => GetJson(),
            _ => throw new ArgumentException($"Unknown {nameof(FormatMethod)} value '{format.Method}'.", nameof(format)),
        };

        string GetHandlebars()
        {
            if (format.Template is null)
            {
                return "";
            }
            try
            {
                var templateBuilder = Handlebars.Compile(UnindentPartialCalls(format.Template));
                var context = new
                {
                    roster = roster.Core,
                    // TODO consider more things, e.g. configuration/options of the template
                };
                return templateBuilder(context);
            }
            catch (HandlebarsException)
            {
                return $"Error: Failed to compile or execute Handlebars template '{format.Name}'.";
            }
        }
        string GetJson()
        {
            return JsonSerializer.Serialize(roster.Core, jsonOptions);
        }
    }

    /// <summary>
    /// Removes the indentation in front of every partial call that starts a line:
    /// <c>    {{> name}}</c> becomes <c>{{> name}}</c>.
    /// </summary>
    /// <remarks>
    /// Handlebars.Net 2.2.0 and later write the output of a partial called alone on an indented line
    /// without HTML escaping (Handlebars-Net/Handlebars.Net#699, still open in 2.5.0). The built-in
    /// Default template calls its force, selection and cost partials that way, so names from roster
    /// and catalogue files would reach the HTML output as markup. A partial called at the start of its
    /// line is escaped as usual; the only difference is that its output is not indented.
    /// Remove once a Handlebars.Net release fixes #699.
    /// </remarks>
    private static string UnindentPartialCalls(string template) =>
        IndentedPartialCall().Replace(template, "");

    // Whitespace other than line breaks at the start of a line, followed by a partial call: "{{", then any
    // further "{", "~" or whitespace (Handlebars.Net accepts "{{ > name}}" too), then ">".
    [GeneratedRegex(@"^[^\S\r\n]+(?=\{\{[{~\s]*>)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex IndentedPartialCall();
}
