namespace WarHub.ArmouryModel.RosterEngine;

/// <summary>
/// The engine refused to load a roster document: the payload is not well-formed XML, is not a
/// roster, or names a game system, catalogue or entry the engine does not hold.
/// <para>
/// A refusal is the engine's judgement of its input, not a fault: it leaves no half-loaded roster
/// behind, and the <see cref="EditorServices.RosterState"/> the caller holds is untouched, because
/// <see cref="WhamRosterEngine.LoadRoster(Concrete.WhamCompilation, string)"/> only returns a new
/// state once the whole document has been read and linked.
/// </para>
/// </summary>
public sealed class RosterLoadException : Exception
{
    /// <summary>Creates an exception with no message. Present for the standard exception shape.</summary>
    public RosterLoadException()
    {
    }

    /// <summary>Creates a refusal explaining why the roster was not loaded.</summary>
    public RosterLoadException(string message)
        : base(message)
    {
    }

    /// <summary>Creates a refusal explaining why the roster was not loaded, with the failure that caused it.</summary>
    public RosterLoadException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
