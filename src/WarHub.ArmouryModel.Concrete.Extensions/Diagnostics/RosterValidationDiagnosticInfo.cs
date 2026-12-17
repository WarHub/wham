using WarHub.ArmouryModel.Source;

namespace WarHub.ArmouryModel.Concrete;

/// <summary>
/// A roster validation error: the roster node it is raised on, and the rule that raised it.
/// </summary>
/// <remarks>
/// The node is the one that did the counting, following BattleScribe: a constraint is raised on
/// the node its scope resolves to (the roster, a force, a force's category, or the parent
/// selection), not on a selection picked out of the counted set.
/// </remarks>
internal sealed class RosterValidationDiagnosticInfo : DiagnosticInfo
{
    internal RosterValidationDiagnosticInfo(
        ErrorCode code,
        ISymbol raisedOn,
        string ruleEntryId,
        string ruleId,
        params object[] args)
        : base(WhamMessageProvider.Instance, (int)code, args)
    {
        RaisedOn = raisedOn;
        RuleEntryId = ruleEntryId;
        RuleId = ruleId;
    }

    private RosterValidationDiagnosticInfo(RosterValidationDiagnosticInfo original, DiagnosticSeverity severity)
        : base(original, severity)
    {
        RaisedOn = original.RaisedOn;
        RuleEntryId = original.RuleEntryId;
        RuleId = original.RuleId;
    }

    /// <summary>
    /// The roster node the error is raised on: the <see cref="IRosterSymbol"/>, a
    /// <see cref="IForceSymbol"/>, one of a force's <see cref="ICategorySymbol"/> nodes, or a
    /// <see cref="ISelectionSymbol"/>.
    /// </summary>
    public ISymbol RaisedOn { get; }

    /// <summary>
    /// The entry that declares the rule: the link for a link's own constraint, the target for a
    /// constraint declared on the target, or <c>costLimits</c> for a roster cost limit.
    /// </summary>
    public string RuleEntryId { get; }

    /// <summary>
    /// The rule: a constraint id, the cost type id of a cost limit, or one of the reserved ids
    /// <c>hidden</c> (a hidden entry has selections) and <c>collective</c> (sibling selections
    /// carry a collective child unevenly).
    /// </summary>
    public string RuleId { get; }

    internal override DiagnosticInfo GetInstanceWithSeverity(DiagnosticSeverity severity) =>
        new RosterValidationDiagnosticInfo(this, severity);
}
