using System;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Linq;

namespace WarHub.ArmouryModel.CliTool
{
    internal static class CommandBuilderExtensions
    {
        // System.CommandLine has no built-in conversion to System.Uri, so an Option<Uri>
        // without a parser fails on every value ("Cannot parse argument ... as expected
        // type 'System.Uri'"). These parsers convert the tokens and reject relative URIs.

        public static void AddAbsoluteUriParser(this Option<Uri> option)
        {
            option.CustomParser = result =>
                result.Tokens.Count == 0 ? null : ParseAbsoluteUri(result, result.Tokens[^1].Value);
        }

        public static void AddAbsoluteUriParser(this Option<Uri[]> option)
        {
            option.CustomParser = result =>
                result.Tokens
                .Select(token => ParseAbsoluteUri(result, token.Value))
                .OfType<Uri>()
                .ToArray();
        }

        private static Uri? ParseAbsoluteUri(ArgumentResult result, string value)
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri))
            {
                return uri;
            }
            result.AddError($"Invalid URI '{value}'.");
            return null;
        }
    }
}
