using BattleScribeSpec;
using BattleScribeSpec.Roster;
using WarHub.ArmouryModel.RosterEngine.Spec;
using Xunit;

namespace WarHub.ArmouryModel.RosterEngine.Tests;

/// <summary>
/// Runs the battlescribe-spec roster specs against wham. The specs are read from disk — the
/// submodule's <c>specs/</c> folder, copied next to this assembly by the project file — rather
/// than from the TestKit's embedded resources, because a spec that compares an exported file
/// (<c>expectedFile</c>) reads its snapshot from the folder the spec was loaded from.
/// </summary>
public class ConformanceTests
{
    public static IEnumerable<object[]> AllSpecs()
    {
        foreach (var (path, id, category) in SpecLoader.DiscoverSpecs(RosterSpecsDirectory()))
        {
            SpecFile? spec;
            try
            {
                spec = SpecLoader.Load(path);
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception)
#pragma warning restore CA1031
            {
                // Yield it anyway rather than dropping it here. A fixture the pinned
                // TestKit cannot parse is reported by Spec() as a *skipped* test, so it
                // stays visible in the totals. Dropping it silently would understate how
                // much of the suite actually runs.
                spec = null;
            }
            if (spec is not null)
            {
                if (spec.Setup.DataSource is { Length: > 0 }) continue;
                if (spec.ShouldSkip("wham")) continue;
            }
            yield return [SpecLoader.SpecName(category, id)];
        }
    }

    /// <summary>
    /// The GameData specs (<c>specs/gamedata/</c>) test a data editor, which wham's conformance
    /// adapter does not implement. They are listed so the totals show them, and skipped.
    /// </summary>
    public static IEnumerable<object[]> GameDataSpecs()
    {
        var gameDataDir = SpecLoader.FindGameDataSpecsDirectory();
        if (gameDataDir is null)
        {
            yield break;
        }
        foreach (var (_, id, category) in SpecLoader.DiscoverGameDataSpecs(gameDataDir))
        {
            yield return [SpecLoader.SpecName(category, id)];
        }
    }

    [Theory]
    [MemberData(nameof(AllSpecs))]
    public void Spec(string specName)
    {
        SpecFile spec;
        try
        {
            spec = SpecLoader.Load(SpecLoader.ResolveRosterSpec(specName));
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
#pragma warning restore CA1031
        {
            // The pinned battlescribe-spec revision ships fixtures whose shape its own
            // TestKit types cannot deserialize. That is a defect in the pin, not in the
            // engine, so it is a skip rather than a failure — but a *reported* skip, so
            // the gap is countable instead of invisible.
            Assert.Skip($"Spec {specName} cannot be parsed by the pinned battlescribe-spec TestKit: {ex.Message}");
            return;
        }
        using var engine = new SpecRosterEngineAdapter();
        var runner = new RosterRunner(engine, engineName: "wham");
        var result = runner.Run(spec);
        if (spec.IsExpectedToFail("wham"))
        {
            Assert.False(result.Passed,
                $"Spec {specName} is marked as expected-to-fail for wham but now passes. " +
                "Update the spec to remove the 'wham: fail' expectation.");
            return;
        }
        Assert.True(result.Passed, $"Spec {specName} failed:\n{string.Join("\n", result.Failures)}");
    }

    [Theory]
    [MemberData(nameof(GameDataSpecs))]
    public void GameDataSpec(string specName)
        => Assert.Skip($"GameData spec {specName}: wham's conformance adapter runs roster specs only.");

    /// <summary>
    /// The roster specs folder copied next to this assembly. Missing means the submodule was not
    /// checked out, which must fail loudly rather than yield an empty, passing suite.
    /// </summary>
    private static string RosterSpecsDirectory()
        => SpecLoader.FindRosterSpecsDirectory()
            ?? throw new InvalidOperationException(
                $"No specs/roster folder above '{AppContext.BaseDirectory}'. " +
                "Run 'git submodule update --init lib/battlescribe-spec' and rebuild.");
}
