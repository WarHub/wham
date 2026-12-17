using System.Globalization;
using WarHub.ArmouryModel.Source;

namespace WarHub.ArmouryModel.Concrete;

internal static partial class ErrorFacts
{
    // private static string GetId(ErrorCode errorCode)
    // {
    //     return WhamMessageProvider.Instance.GetIdForErrorCode((int)errorCode);
    // }

    internal static DiagnosticSeverity GetSeverity(ErrorCode code)
    {
        if (IsWarning(code))
        {
            return DiagnosticSeverity.Warning;
        }
        else if (IsInfo(code))
        {
            return DiagnosticSeverity.Info;
        }
        else if (IsHidden(code))
        {
            return DiagnosticSeverity.Hidden;
        }
        else
        {
            return DiagnosticSeverity.Error;
        }
    }

    private static bool IsHidden(ErrorCode code) =>
        code.ToString().StartsWith("HDN", StringComparison.Ordinal);

    private static bool IsInfo(ErrorCode code) =>
        code.ToString().StartsWith("INF", StringComparison.Ordinal);

    private static bool IsWarning(ErrorCode code) =>
        code.ToString().StartsWith("WRN", StringComparison.Ordinal);

    public static string GetMessage(ErrorCode code, CultureInfo? culture)
    {
        // string message = ResourceManager.GetString(code.ToString(), culture);
        // return message;

        // FIXME in far future, replace with localizable resources

        return code switch
        {
            ErrorCode.ERR_GenericError =>
                "There was an uncategorized error. {0}",
            ErrorCode.ERR_SyntaxSupportNotYetImplemented =>
                "Support for this syntax was not yet implemented.",
            ErrorCode.ERR_UnknownEnumerationValue =>
                "Unknown enumeration value '{0}'.",
            ErrorCode.ERR_MissingGamesystem =>
                "Gamesystem is required for compilation, but was not found.",
            ErrorCode.ERR_MultipleGamesystems =>
                "Multiple gamesystems discovered, expected exactly one. Gamesystem '{0}' will be not used. Defaulting to first one provided, '{1}'.",
            ErrorCode.ERR_UnknownModuleType =>
                "This module was not recognized and will not be processed: '{0}'.",
            ErrorCode.ERR_NoBindingCandidates =>
                "No candidates for binding this reference were found (ref='{0}' in {1}). {2}",
            ErrorCode.ERR_MultipleViableBindingCandidates =>
                "Multiple candidates for binding this reference were found (ref='{0}' in {1}).",
            ErrorCode.ERR_UnviableBindingCandidates =>
                "There were candidates for binding this reference (ref='{0}' in {1}), but were disallowed due to some rules (visibility, scope).",
            // Roster validation. Worded as BattleScribe words them: {0} is the node the error is
            // raised on, {1} the shortfall or excess, {2} "of" (an entry) or "from" (a group),
            // {3} the counted entry, {4} the limit, {5} a suffix (percent basis, " each").
            ErrorCode.WRN_MinSelectionCountViolation =>
                "{0} must have {1} more selections {2} {3} (minimum {4}{5})",
            ErrorCode.WRN_MaxSelectionCountViolation =>
                "{0} has {1} too many selections {2} {3} (maximum {4}{5})",
            ErrorCode.WRN_BelowCostLimit =>
                "Below cost limit: on='{0}', from='{1}', min={2}, actual={3}.",
            // {0} the roster, {1} the cost type's name, {2} the overrun.
            ErrorCode.WRN_ExceedsCostLimit =>
                "{0} is over the {1} limit by {2}{1}",
            ErrorCode.WRN_MinForceCountViolation =>
                "{0} must have {1} more forces {2} {3} (minimum {4}{5})",
            ErrorCode.WRN_MaxForceCountViolation =>
                "{0} has {1} too many forces {2} {3} (maximum {4}{5})",
            ErrorCode.WRN_MinCategoryCountViolation =>
                "{0} must have {1} more selections {2} {3} (minimum {4}{5})",
            ErrorCode.WRN_MaxCategoryCountViolation =>
                "{0} has {1} too many selections {2} {3} (maximum {4}{5})",
            ErrorCode.WRN_CostRepeatCycle =>
                "Cost-field repeat cycle detected: entry '{0}' has a modifier repeat that transitively depends on its own cost. The looping modifier is not applied.",
            ErrorCode.WRN_HiddenEntrySelected =>
                "{0} cannot have any selections of {1} (hidden)",
            ErrorCode.WRN_CollectiveCountMismatch =>
                "All {0}s must have the same number of selections from {1}",
            // Cost-valued constraints; {6} is the cost type's name.
            ErrorCode.WRN_MinCostViolation =>
                "{0} must spend {1}{6} more {2} {3} (minimum {4}{6}{5})",
            ErrorCode.WRN_MaxCostViolation =>
                "{0} has spent {1}{6} too much {2} {3} (maximum {4}{6}{5})",
            _ => code.ToString(),
        };

        // return code.ToString();
    }

    public static LocalizableString GetMessageFormat(ErrorCode code)
    {
        // return new LocalizableResourceString(code.ToString(), ResourceManager, typeof(ErrorFacts));
        return code.ToString();
    }

    public static LocalizableString GetTitle(ErrorCode code)
    {
        // return new LocalizableResourceString(code.ToString() + s_titleSuffix, ResourceManager, typeof(ErrorFacts));
        return code.ToString();
    }

    public static LocalizableString GetDescription(ErrorCode code)
    {
        // return new LocalizableResourceString(code.ToString() + s_descriptionSuffix, ResourceManager, typeof(ErrorFacts));
        return null!;
    }

    public static string? GetHelpLink(ErrorCode code)
    {
        return null;
    }

    public static string GetCategory(ErrorCode code)
    {
        return Diagnostic.CompilerDiagnosticCategory;
    }

    internal static int GetWarningLevel(ErrorCode code)
    {
        if (IsInfo(code) || IsHidden(code))
        {
            // Info and hidden diagnostics should always be produced because some analyzers depend on them.
            return Diagnostic.InfoAndHiddenWarningLevel;
        }
        if (IsWarning(code))
        {
            return Diagnostic.DefaultWarningLevel;
        }
        // errors are 0
        return 0;
    }
}
