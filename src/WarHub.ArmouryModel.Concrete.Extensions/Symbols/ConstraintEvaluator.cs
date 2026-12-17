using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using WarHub.ArmouryModel.Source;

namespace WarHub.ArmouryModel.Concrete;

/// <summary>
/// Evaluates constraints on roster selections and generates diagnostics.
/// Works directly with Symbol types from Compilation.
/// </summary>
/// <remarks>
/// <para>
/// Every error is raised on a roster NODE, the way BattleScribe raises it: on the node that did
/// the counting, which is the node the constraint's scope resolves to. A <c>parent</c>-scoped
/// constraint on a root entry is raised on the force's category node for the entry's primary
/// category; on a child entry, on the parent selection. A <c>force</c> scope is raised on the
/// force, a <c>roster</c> scope on the roster, a cost limit on the roster. A hidden entry with
/// selections is raised on the node that holds them (the category, or the parent selection).
/// Entry-group constraints are raised on the owning selection: a group is not a roster node.
/// </para>
/// <para>
/// One deliberate departure: BattleScribe validates no category for an entry without one (its
/// "No Category" pseudo-category is skipped), so a <c>parent</c>-scoped or hidden violation on an
/// uncategorised root entry raises nothing there. Here it is raised on the first selection of the
/// violating entry, which is what the conformance specs record as the expected behaviour.
/// </para>
/// </remarks>
internal static class ConstraintEvaluator
{
    public static void Evaluate(RosterSymbol roster, WhamCompilation compilation, DiagnosticBag diagnostics)
    {
        var evaluator = new Evaluator(roster, compilation, diagnostics);
        evaluator.Run();
    }

    private sealed class Evaluator
    {
        private readonly RosterSymbol _roster;
        private readonly WhamCompilation _compilation;
        private readonly DiagnosticBag _diagnostics;
        private readonly EffectiveEntryCache _effectiveCache;
        private readonly Dictionary<string, IForceEntrySymbol> _forceEntryIndex;
        // Maps shared entry target ID → set of link IDs that reference it
        private readonly Dictionary<string, HashSet<string>> _sharedEntryLinkIds;
        // Maps entry link ID → its target's ID, and the IDs of links that target a group.
        private readonly Dictionary<string, string> _linkTargets;
        private readonly HashSet<string> _groupLinkIds;
        // BattleScribe raises a constraint counted on a link-reached (shared) entry once per node,
        // however many times it is reached: through two links, or once per force for a roster
        // scope. Keyed by (node, counted entry id, constraint id).
        private readonly HashSet<(ISymbol Node, string EntryId, string ConstraintId)> _raisedOnce;

        public Evaluator(
            RosterSymbol roster,
            WhamCompilation compilation,
            DiagnosticBag diagnostics)
        {
            _roster = roster;
            _compilation = compilation;
            _diagnostics = diagnostics;
            _effectiveCache = roster.GetOrCreateEffectiveEntryCache();
            _forceEntryIndex = new Dictionary<string, IForceEntrySymbol>(StringComparer.Ordinal);
            _sharedEntryLinkIds = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            _linkTargets = new Dictionary<string, string>(StringComparer.Ordinal);
            _groupLinkIds = new HashSet<string>(StringComparer.Ordinal);
            _raisedOnce = [];
            BuildIndex();
        }

        public void Run()
        {
            ValidateCostLimits();

            foreach (var force in AllForces(_roster.Forces))
            {
                ValidateForce(force);
            }

            ValidateForceEntryConstraints();
            ValidateCostRepeatCycles();
        }

        private static IEnumerable<ForceSymbol> AllForces(ImmutableArray<ForceSymbol> forces)
        {
            foreach (var force in forces)
            {
                yield return force;
                foreach (var nested in AllForces(force.Forces))
                    yield return nested;
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Cost limit validation
        // ──────────────────────────────────────────────────────────────────

        private void ValidateCostLimits()
        {
            // Aggregate total costs from roster
            var totalCosts = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var force in AllForces(_roster.Forces))
            {
                AggregateCostsRecursive(force.ChildSelections, totalCosts);
            }

            // Use Symbol-layer RosterCostSymbol which pairs Cost+CostLimit
            // and exposes Limit (null = no limit) and CostType.
            foreach (var rosterCost in _roster.Costs)
            {
                if (rosterCost.Limit is not { } limitValue) continue;
                if (GetRosterCostTypeId(rosterCost) is not { } typeId) continue;
                var actual = totalCosts.GetValueOrDefault(typeId, 0m);
                if (actual > limitValue + 0.001m)
                {
                    Raise(ErrorCode.WRN_ExceedsCostLimit, _roster, "costLimits", typeId,
                        NodeName(_roster), rosterCost.CostType.Name, FormatNumber(actual - limitValue));
                }
            }
        }

        private static void AggregateCostsRecursive(
            ImmutableArray<SelectionSymbol> selections,
            Dictionary<string, decimal> totals)
        {
            foreach (var sel in selections)
            {
                // Use Symbol-layer Costs (CostSymbol) instead of Declaration-layer (CostNode).
                // Safe because by CheckConstraints phase, all member symbols have completed
                // through CheckReferences and their [Bound] Type properties are resolved.
                foreach (var cost in sel.Costs)
                {
                    if (GetCostTypeId(cost) is not { } typeId) continue;
                    totals.TryGetValue(typeId, out var current);
                    totals[typeId] = current + cost.Value;
                }
                AggregateCostsRecursive(sel.ChildSelections, totals);
            }
        }

        /// <summary>
        /// Resolves the cost type ID from a <see cref="RosterCostSymbol"/>.
        /// Returns <see langword="null"/> when the bound type is an error symbol
        /// (binding failure already reported by the binder).
        /// </summary>
        private static string? GetRosterCostTypeId(RosterCostSymbol rosterCost) =>
            rosterCost.CostType is IErrorSymbol ? null : rosterCost.CostType.Id;

        // ──────────────────────────────────────────────────────────────────
        //  Cost repeat cycle validation
        // ──────────────────────────────────────────────────────────────────

        private void ValidateCostRepeatCycles()
        {
            // Delegate cycle detection to ModifierEvaluator which already computed it
            // during effective cost evaluation. One diagnostic per distinct cycle group.
            var cycleGroups = _effectiveCache.Evaluator.GetCostRepeatCycleGroups();
            if (cycleGroups.Count == 0)
                return;

            // Determine which cycle groups are actually present in the roster
            // (at least one participating selection must exist).
            var presentEntryIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var force in AllForces(_roster.Forces))
            {
                foreach (var sel in FlattenSelections(force.ChildSelections))
                {
                    if (sel.SourceEntry?.Id is { } id)
                        presentEntryIds.Add(id);
                }
            }

            foreach (var group in cycleGroups)
            {
                // Only emit a diagnostic if this cycle is actually present in the roster.
                bool present = false;
                foreach (var id in group)
                {
                    if (presentEntryIds.Contains(id)) { present = true; break; }
                }
                if (!present) continue;

                // Use the smallest ID as the canonical representative to get a stable diagnostic.
                // A data problem, not a count: raised on the roster.
                var representative = group.Min(StringComparer.Ordinal)!;
                Raise(ErrorCode.WRN_CostRepeatCycle, _roster, representative, "", representative);
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Force entry constraints (field=forces)
        // ──────────────────────────────────────────────────────────────────

        private void ValidateForceEntryConstraints()
        {
            // BattleScribe evaluates a force entry's constraints once per force instance and hangs
            // every result on the roster, so N forces over a limit raise N identical errors.
            var forceCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var force in _roster.Forces)
            {
                if (force.EntryId is not { } entryId) continue;
                forceCounts[entryId] = forceCounts.GetValueOrDefault(entryId) + 1;
            }

            foreach (var force in _roster.Forces)
            {
                if (force.EntryId is not { } entryId) continue;
                if (!_forceEntryIndex.TryGetValue(entryId, out var forceEntry))
                    continue;

                foreach (var constraint in forceEntry.Constraints)
                {
                    var query = constraint.Query;
                    if (query.ValueKind != QueryValueKind.ForceCount) continue;

                    var count = query.ScopeKind == QueryScopeKind.ContainingRoster
                        ? forceCounts.GetValueOrDefault(entryId)
                        : 1;
                    var constraintValue = query.ReferenceValue ?? 0m;

                    CheckConstraint(query, constraintValue, count, _roster,
                        entryId, constraint.Id ?? "", forceEntry.Name, isGroup: false, suffix: "");
                }
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Force validation: root entries, selections, force categories
        // ──────────────────────────────────────────────────────────────────

        private void ValidateForce(ForceSymbol force)
        {
            var catalogue = force.CatalogueReference.Catalogue;

            // Collect force category IDs to filter constraint validation to relevant entries.
            var forceCategoryIds = GetForceCategoryIds(force);

            // Walk root-level entries in the catalogue (not descendants).
            // Descendants' constraints are checked per parent selection in ValidateSelection.
            foreach (var entry in GetRootEntries(catalogue))
            {
                ValidateRootEntry(entry, force, forceCategoryIds);
            }

            var forceScopeChecked = new HashSet<(string entryId, IConstraintSymbol constraint)>();
            foreach (var sel in force.ChildSelections)
            {
                ValidateSelection(sel, force, forceScopeChecked);
            }

            ValidateCategoryConstraints(force);
        }

        private void ValidateRootEntry(
            ISelectionEntryContainerSymbol entry,
            ForceSymbol force,
            HashSet<string> forceCategoryIds)
        {
            var targetId = GetTargetEntryId(entry);
            if (targetId is null) return;

            var target = entry.IsReference ? entry.ReferencedEntry as ISelectionEntryContainerSymbol : null;
            var isLink = target is not null;
            // Selections made from a link carry the link's id in their path; count by it, so a
            // link's own constraint counts only what that link created.
            var countId = isLink ? entry.Id! : targetId;
            var firstSelection = FirstSelectionOf(force.ChildSelections, countId);

            // A hidden entry with selections is an error, raised on the node that holds them.
            // This runs for ALL entries (not filtered by force categories).
            if (IsEffectivelyHidden(entry, force))
            {
                if (CountSelectionsInForce(countId, force) > 0)
                {
                    var node = CategoryNodeFor(entry, force, firstSelection) ?? (ISymbol?)firstSelection ?? force;
                    Raise(ErrorCode.WRN_HiddenEntrySelected, node, targetId, "hidden",
                        NodeName(node), entry.Name);
                }
                // A hidden entry's constraints are not evaluated.
                return;
            }

            // Skip constraint validation for entries not relevant to this force.
            if (!EntryMatchesForceCategories(target ?? entry, forceCategoryIds))
                return;

            // The link's own constraints, then the target's: each is evaluated independently.
            var constraintSources = new List<(IConstraintSymbol Constraint, string DeclaringEntryId)>();
            foreach (var c in entry.Constraints)
                constraintSources.Add((c, entry.Id ?? targetId));
            if (target is not null)
            {
                foreach (var c in target.Constraints)
                    constraintSources.Add((c, targetId));
            }
            if (constraintSources.Count == 0) return;

            // Compute effective constraint values (modifiers can change constraint boundaries)
            var effectiveValues = GetEffectiveConstraintValues(entry, null, force);
            if (target is not null)
            {
                foreach (var (k, v) in GetEffectiveConstraintValues(target, null, force))
                    effectiveValues.TryAdd(k, v);
            }

            foreach (var (constraint, declaringEntryId) in constraintSources)
            {
                var query = constraint.Query;
                var constraintId = constraint.Id ?? "";
                var constraintValue = effectiveValues.GetValueOrDefault(constraintId, query.ReferenceValue ?? 0m);

                // field=forces on selection entry: BS always counts 0 forces
                if (query.ValueKind == QueryValueKind.ForceCount)
                {
                    CheckConstraint(query, constraintValue, 0, _roster,
                        declaringEntryId, constraintId, entry.Name, isGroup: false, suffix: "");
                    continue;
                }

                // A shared constraint counts every link to the shared entry; any other counts
                // only what this entry (or link) created.
                var shared = query.Options.HasFlag(QueryOptions.SharedConstraint);
                decimal count;
                if (query.ValueKind == QueryValueKind.SelectionCount)
                {
                    count = shared && isLink
                        ? CountSharedSelectionsInScope(query, targetId, force)
                        : CountSelectionsInScope(query, countId, force);
                }
                else if (query.ValueKind == QueryValueKind.MemberValue)
                {
                    count = CountCostInScope(query, countId, force);
                }
                else
                {
                    continue;
                }

                var suffix = "";
                if (query.Options.HasFlag(QueryOptions.ValuePercentage))
                {
                    var total = CountTotalSelectionsInScope(query, force);
                    suffix = $" / {FormatNumber(constraintValue)}% of selections";
                    constraintValue = total * constraintValue / 100m;
                    if (query.Options.HasFlag(QueryOptions.ValueRoundUp))
                        constraintValue = Math.Ceiling(constraintValue);
                }

                var raisedOn = RootScopeNode(query, entry, force, firstSelection);

                // A constraint counted on a link-reached entry is raised once per node.
                if (isLink && !_raisedOnce.Add((raisedOn, shared ? targetId : countId, constraintId)))
                    continue;

                CheckConstraint(query, constraintValue, count, raisedOn,
                    declaringEntryId, constraintId, entry.Name, isGroup: false, suffix);
            }
        }

        /// <summary>
        /// The node a constraint on a root entry is raised on: the node its scope resolves to.
        /// </summary>
        private ISymbol RootScopeNode(
            IQuerySymbol query,
            ISelectionEntryContainerSymbol entry,
            ForceSymbol force,
            SelectionSymbol? firstSelection)
        {
            switch (query.ScopeKind)
            {
                case QueryScopeKind.ContainingRoster:
                    return _roster;
                case QueryScopeKind.ContainingForce:
                case QueryScopeKind.PrimaryCatalogue:
                    return force;
                case QueryScopeKind.Parent:
                case QueryScopeKind.PrimaryCategory:
                    // A root selection's parent is the force's category for its primary category.
                    // Without one, the first selection of the entry (see the class remarks).
                    return CategoryNodeFor(entry, force, firstSelection) ?? (ISymbol?)firstSelection ?? force;
                case QueryScopeKind.ReferencedEntry when query.ScopeSymbol is ICategoryEntrySymbol category:
                    return CategoryNode(force, (category.ReferencedEntry ?? category).Id) ?? (ISymbol)force;
                case QueryScopeKind.Self:
                    return (ISymbol?)firstSelection ?? force;
                default:
                    return force;
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Selection validation: child entries of a selection
        // ──────────────────────────────────────────────────────────────────

        private void ValidateSelection(
            SelectionSymbol parent,
            ForceSymbol force,
            HashSet<(string entryId, IConstraintSymbol constraint)> forceScopeChecked)
        {
            if (TryGetSourceEntry(parent) is { } parentEntry)
            {
                foreach (var childEntry in ChildEntries(parentEntry))
                {
                    ValidateChildEntry(childEntry, parent, force, forceScopeChecked);
                }
                ValidateCollectiveCounts(parent, parentEntry, force);
            }

            foreach (var child in parent.ChildSelections)
            {
                ValidateSelection(child, force, forceScopeChecked);
            }
        }

        /// <summary>
        /// The entries a selection's children can come from: its entry's child entries, and the
        /// groups among them together with the entries inside those groups.
        /// </summary>
        private static IEnumerable<ISelectionEntryContainerSymbol> ChildEntries(ISelectionEntryContainerSymbol entry)
        {
            foreach (var child in entry.ChildSelectionEntries)
            {
                yield return child;
                if (child is ISelectionEntryGroupSymbol || (child.ReferencedEntry is ISelectionEntryGroupSymbol))
                {
                    var group = (ISelectionEntryContainerSymbol?)(child.ReferencedEntry as ISelectionEntryGroupSymbol) ?? child;
                    foreach (var nested in ChildEntries(group))
                        yield return nested;
                }
            }
        }

        private void ValidateChildEntry(
            ISelectionEntryContainerSymbol childEntry,
            SelectionSymbol parent,
            ForceSymbol force,
            HashSet<(string entryId, IConstraintSymbol constraint)> forceScopeChecked)
        {
            var childId = GetTargetEntryId(childEntry);
            if (childId is null) return;

            var target = childEntry.IsReference ? childEntry.ReferencedEntry as ISelectionEntryContainerSymbol : null;
            var isGroup = (target ?? childEntry) is ISelectionEntryGroupSymbol;
            var ownId = childEntry.Id ?? childId;

            // The children of this parent made from the entry (or from the group), with the
            // count a parent-scoped constraint sees: per model for a collective child.
            var matching = new List<SelectionSymbol>();
            decimal perModelCount = 0;
            var parentCount = parent.SelectedCount;
            foreach (var child in parent.ChildSelections)
            {
                if (!IsFromEntry(child, ownId, isGroup)) continue;
                matching.Add(child);
                var childCount = child.SelectedCount;
                if (parentCount > 0 && IsChildCollective(child))
                    childCount /= parentCount;
                perModelCount += childCount;
            }
            var context = matching.Count > 0 ? matching[0] : null;

            // A hidden child entry (or group) with selections: raised on the parent.
            if (matching.Count > 0 && IsEffectivelyHidden(target ?? childEntry, force, context))
            {
                Raise(ErrorCode.WRN_HiddenEntrySelected, parent, childId, "hidden",
                    NodeName(parent), childEntry.Name);
                if (!isGroup)
                    return; // A hidden entry's constraints are not evaluated.
            }

            var constraintSources = new List<(IConstraintSymbol Constraint, string DeclaringEntryId)>();
            foreach (var c in childEntry.Constraints)
                constraintSources.Add((c, ownId));
            if (target is not null)
            {
                foreach (var c in target.Constraints)
                    constraintSources.Add((c, childId));
            }
            if (constraintSources.Count == 0) return;

            var effectiveValues = GetEffectiveConstraintValues(childEntry, context, force);
            if (target is not null)
            {
                foreach (var (k, v) in GetEffectiveConstraintValues(target, context, force))
                    effectiveValues.TryAdd(k, v);
            }

            foreach (var (constraint, declaringEntryId) in constraintSources)
            {
                var query = constraint.Query;
                var constraintId = constraint.Id ?? "";
                var constraintValue = effectiveValues.GetValueOrDefault(constraintId, query.ReferenceValue ?? 0m);

                if (query.ValueKind == QueryValueKind.ForceCount)
                {
                    CheckConstraint(query, constraintValue, 0, _roster,
                        declaringEntryId, constraintId, childEntry.Name, isGroup, suffix: "");
                    continue;
                }
                if (query.ValueKind is not (QueryValueKind.SelectionCount or QueryValueKind.MemberValue))
                    continue;

                switch (query.ScopeKind)
                {
                    case QueryScopeKind.Parent:
                    {
                        var count = query.ValueKind == QueryValueKind.SelectionCount
                            ? (query.Options.HasFlag(QueryOptions.IncludeDescendantSelections)
                                ? CountWithin(parent, ownId, isGroup, descendants: true)
                                : perModelCount)
                            : CostWithin(parent, ownId, isGroup, query);
                        CheckConstraint(query, constraintValue, count, parent,
                            declaringEntryId, constraintId, childEntry.Name, isGroup, suffix: "");
                        break;
                    }
                    case QueryScopeKind.ContainingForce or QueryScopeKind.ContainingRoster
                        when forceScopeChecked.Add((ownId, constraint)):
                    {
                        // Force/roster-scope constraint on a nested entry — evaluated once per force
                        var count = query.ValueKind == QueryValueKind.SelectionCount
                            ? CountSelectionsInScope(query, ownId, force)
                            : CountCostInScope(query, ownId, force);
                        ISymbol raisedOn = query.ScopeKind == QueryScopeKind.ContainingRoster ? _roster : force;
                        CheckConstraint(query, constraintValue, count, raisedOn,
                            declaringEntryId, constraintId, childEntry.Name, isGroup, suffix: "");
                        break;
                    }
                    case QueryScopeKind.ReferencedEntry when query.ScopeSymbol is ISelectionEntryContainerSymbol scopeEntry:
                    {
                        // Scoped to an ancestor entry: counted in, and raised on, the nearest
                        // ancestor selection made from that entry.
                        var scopeId = (scopeEntry.ReferencedEntry ?? scopeEntry).Id;
                        if (scopeId is null || FindAncestorSelection(parent, scopeId) is not { } ancestor)
                            break;
                        var count = query.ValueKind == QueryValueKind.SelectionCount
                            ? CountWithin(ancestor, ownId, isGroup, descendants: true)
                            : CostWithin(ancestor, ownId, isGroup, query);
                        CheckConstraint(query, constraintValue, count, ancestor,
                            declaringEntryId, constraintId, childEntry.Name, isGroup, suffix: "");
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// BattleScribe's collective bookkeeping: sibling selections of one entry must carry the
        /// same number of each collective child. Raised on the selection that carries the child
        /// unevenly, with the reserved rule id <c>collective</c>.
        /// </summary>
        /// <remarks>
        /// Only entries whose children are all collective (or hidden) are checked: an entry with
        /// a visible non-collective child is instanced — each of its selections is a node of its
        /// own whose collective children belong to that instance alone (BattleScribe's check
        /// likewise stops at a non-collective child entry).
        /// </remarks>
        private void ValidateCollectiveCounts(
            SelectionSymbol selection,
            ISelectionEntryContainerSymbol selectionEntry,
            ForceSymbol force)
        {
            if (selection.EntryId is not { } entryId) return;
            if (!AreAllChildrenCollectiveOrHidden(selectionEntry)) return;

            var siblings = selection.ContainingSymbol switch
            {
                SelectionSymbol parentSelection => parentSelection.ChildSelections,
                ForceSymbol parentForce => parentForce.ChildSelections,
                _ => [],
            };

            foreach (var childEntry in selectionEntry.ChildSelectionEntries)
            {
                var resolved = childEntry.ReferencedEntry as ISelectionEntryContainerSymbol ?? childEntry;
                if (resolved is ISelectionEntryGroupSymbol || !resolved.IsCollective) continue;
                if (GetTargetEntryId(childEntry) is not { } childId) continue;
                var ownId = childEntry.Id ?? childId;

                var own = CountWithin(selection, ownId, isGroup: false, descendants: false);
                if (own == 0) continue;

                decimal total = 0;
                decimal models = 0;
                var uneven = false;
                foreach (var sibling in siblings)
                {
                    if (!string.Equals(sibling.EntryId, entryId, StringComparison.Ordinal)) continue;
                    var siblingCount = CountWithin(sibling, ownId, isGroup: false, descendants: false);
                    total += siblingCount;
                    models += sibling.SelectedCount;
                    if (siblingCount != own) uneven = true;
                }

                if (uneven || (models > 0 && total % models != 0))
                {
                    Raise(ErrorCode.WRN_CollectiveCountMismatch, selection, childId, "collective",
                        selection.Name, childEntry.Name);
                }
            }
        }

        private static bool AreAllChildrenCollectiveOrHidden(ISelectionEntryContainerSymbol entry)
        {
            foreach (var child in entry.ChildSelectionEntries)
            {
                var resolved = child.ReferencedEntry as ISelectionEntryContainerSymbol ?? child;
                if (!resolved.IsCollective && !resolved.IsHidden)
                    return false;
                if (resolved is ISelectionEntryGroupSymbol && !AreAllChildrenCollectiveOrHidden(resolved))
                    return false;
            }
            return true;
        }

        private void ValidateCategoryConstraints(ForceSymbol force)
        {
            // Count selections per category using Symbol-layer CategorySymbol.SourceEntry
            var categoryCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var sel in FlattenSelections(force.ChildSelections))
            {
                foreach (var cat in sel.Categories)
                {
                    if (cat.SourceEntry is not IErrorSymbol && cat.SourceEntry.Id is { } categoryId)
                    {
                        categoryCounts[categoryId] =
                            categoryCounts.GetValueOrDefault(categoryId) + sel.SelectedCount;
                    }
                }
            }

            // Check force entry category link constraints, raised on the force's category node.
            if (force.EntryId is not { } forceEntryId) return;
            if (!_forceEntryIndex.TryGetValue(forceEntryId, out var forceEntry))
                return;

            foreach (var catLink in forceEntry.Categories)
            {
                var targetEntry = catLink.ReferencedEntry ?? catLink;
                var catTargetId = targetEntry.Id;
                if (catTargetId is null) continue;
                ISymbol raisedOn = CategoryNode(force, catTargetId) ?? (ISymbol)force;

                foreach (var constraint in catLink.Constraints)
                {
                    var query = constraint.Query;
                    if (query.ValueKind != QueryValueKind.SelectionCount) continue;

                    var constraintValue = query.ReferenceValue ?? 0m;
                    var count = categoryCounts.GetValueOrDefault(catTargetId);

                    if (query.Comparison == QueryComparisonType.GreaterThanOrEqual
                        && count < constraintValue - 0.001m && constraintValue > 0)
                    {
                        Raise(ErrorCode.WRN_MinCategoryCountViolation, raisedOn, catTargetId, constraint.Id ?? "",
                            NodeName(raisedOn), FormatNumber(constraintValue - count), "of", catLink.Name,
                            FormatNumber(constraintValue), "");
                    }
                    else if (query.Comparison == QueryComparisonType.LessThanOrEqual
                        && constraintValue >= 0 && count > constraintValue + 0.001m)
                    {
                        Raise(ErrorCode.WRN_MaxCategoryCountViolation, raisedOn, catTargetId, constraint.Id ?? "",
                            NodeName(raisedOn), FormatNumber(count - constraintValue), "of", catLink.Name,
                            FormatNumber(constraintValue), "");
                    }
                }
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Roster nodes
        // ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// The force's category node for the entry's (effective) primary category, or null when
        /// the entry has none or the force has no such category.
        /// </summary>
        private CategorySymbol? CategoryNodeFor(
            ISelectionEntryContainerSymbol entry,
            ForceSymbol force,
            SelectionSymbol? selection)
        {
            var effective = _effectiveCache.GetEffectiveEntry(entry, selection, force);
            var primary = effective.PrimaryCategory;
            if (primary is null && entry.IsReference && entry.ReferencedEntry is ISelectionEntryContainerSymbol target)
                primary = _effectiveCache.GetEffectiveEntry(target, selection, force).PrimaryCategory;
            if (primary is null) return null;
            return CategoryNode(force, (primary.ReferencedEntry ?? primary).Id);
        }

        private static CategorySymbol? CategoryNode(ForceSymbol force, string? categoryEntryId)
        {
            if (categoryEntryId is null) return null;
            foreach (var cat in force.Categories)
            {
                if (cat.SourceEntry is not IErrorSymbol && cat.SourceEntry.Id == categoryEntryId)
                    return cat;
            }
            return null;
        }

        private SelectionSymbol? FirstSelectionOf(ImmutableArray<SelectionSymbol> selections, string entryId)
        {
            foreach (var sel in selections)
            {
                if (EntryIdMatches(sel.EntryId, entryId))
                    return sel;
            }
            return null;
        }

        private SelectionSymbol? FindAncestorSelection(SelectionSymbol from, string entryId)
        {
            for (ISymbol? sym = from; sym is not null; sym = sym.ContainingSymbol)
            {
                if (sym is SelectionSymbol sel && EntryIdMatches(sel.EntryId, entryId))
                    return sel;
                if (sym is ForceSymbol)
                    break;
            }
            return null;
        }

        private static ISelectionEntryContainerSymbol? TryGetSourceEntry(SelectionSymbol selection)
        {
            try
            {
                return selection.SourceEntry is IErrorSymbol ? null : selection.SourceEntry;
            }
            catch (InvalidCastException)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether a selection was made from the entry (or link) with the given own id, or from
        /// inside the group with that id.
        /// </summary>
        private bool IsFromEntry(SelectionSymbol selection, string ownId, bool isGroup)
        {
            if (isGroup)
            {
                return selection.EntryGroupId is { } groupId && LastSegment(groupId) == ownId;
            }
            return EntryIdMatches(selection.EntryId, ownId);
        }

        private decimal CountWithin(SelectionSymbol container, string ownId, bool isGroup, bool descendants)
        {
            decimal count = 0;
            var selections = descendants ? FlattenSelections(container.ChildSelections) : container.ChildSelections;
            foreach (var sel in selections)
            {
                if (IsFromEntry(sel, ownId, isGroup))
                    count += sel.SelectedCount;
            }
            return count;
        }

        private decimal CostWithin(SelectionSymbol container, string ownId, bool isGroup, IQuerySymbol query)
        {
            var costTypeId = query.ValueTypeSymbol?.Id;
            if (costTypeId is null) return 0m;
            var selections = query.Options.HasFlag(QueryOptions.IncludeDescendantSelections)
                ? FlattenSelections(container.ChildSelections)
                : container.ChildSelections;
            decimal sum = 0;
            foreach (var sel in selections)
            {
                if (!IsFromEntry(sel, ownId, isGroup)) continue;
                foreach (var cost in sel.Costs)
                {
                    if (GetCostTypeId(cost) == costTypeId)
                        sum += cost.Value;
                }
            }
            return sum;
        }

        private static string LastSegment(string path)
        {
            var index = path.LastIndexOf("::", StringComparison.Ordinal);
            return index < 0 ? path : path[(index + 2)..];
        }

        // ──────────────────────────────────────────────────────────────────
        //  Counting helpers
        // ──────────────────────────────────────────────────────────────────

        private decimal CountSelectionsInScope(IQuerySymbol query, string targetId, ForceSymbol force)
        {
            decimal count = 0;
            foreach (var sel in SelectionsInScope(query, force))
            {
                if (EntryIdMatches(sel.EntryId, targetId))
                    count += sel.SelectedCount;
            }
            return count;
        }

        /// <summary>
        /// Counts selections for shared constraints: sums across ALL entry links
        /// pointing to the same shared entry.
        /// </summary>
        private decimal CountSharedSelectionsInScope(IQuerySymbol query, string sharedEntryId, ForceSymbol force)
        {
            // Collect all IDs that map to this shared entry
            var matchIds = new HashSet<string>(StringComparer.Ordinal) { sharedEntryId };
            if (_sharedEntryLinkIds.TryGetValue(sharedEntryId, out var linkIds))
            {
                foreach (var lid in linkIds)
                    matchIds.Add(lid);
            }

            decimal count = 0;
            foreach (var sel in SelectionsInScope(query, force))
            {
                if (EntryIdMatchesAny(sel.EntryId, matchIds))
                    count += sel.SelectedCount;
            }
            return count;
        }

        private decimal CountCostInScope(IQuerySymbol query, string targetId, ForceSymbol force)
        {
            var costTypeId = query.ValueTypeSymbol?.Id;
            if (costTypeId is null) return 0m;

            decimal sum = 0;
            foreach (var sel in SelectionsInScope(query, force))
            {
                if (!EntryIdMatches(sel.EntryId, targetId)) continue;
                // Use Symbol-layer Costs for consistency with AggregateCostsRecursive.
                foreach (var cost in sel.Costs)
                {
                    if (GetCostTypeId(cost) is { } resolvedId && resolvedId == costTypeId)
                        sum += cost.Value;
                }
            }
            return sum;
        }

        private decimal CountTotalSelectionsInScope(IQuerySymbol query, ForceSymbol force)
        {
            decimal count = 0;
            foreach (var sel in SelectionsInScope(query, force))
                count += sel.SelectedCount;
            return count;
        }

        private IEnumerable<SelectionSymbol> SelectionsInScope(IQuerySymbol query, ForceSymbol force)
        {
            bool descSel = query.Options.HasFlag(QueryOptions.IncludeDescendantSelections);
            bool descForce = query.Options.HasFlag(QueryOptions.IncludeDescendantForces);
            return query.ScopeKind == QueryScopeKind.ContainingRoster
                ? GetRosterSelections(descSel, descForce)
                : GetForceSelections(force, descSel, descForce);
        }

        private static IEnumerable<SelectionSymbol> GetForceSelections(
            ForceSymbol force, bool descSel, bool descForce)
        {
            var top = descSel ? FlattenSelections(force.ChildSelections) : force.ChildSelections;
            foreach (var sel in top)
                yield return sel;
            if (descForce)
            {
                foreach (var child in force.Forces)
                {
                    foreach (var sel in GetForceSelections(child, descSel, descForce))
                        yield return sel;
                }
            }
        }

        private IEnumerable<SelectionSymbol> GetRosterSelections(bool descSel, bool descForce)
        {
            foreach (var force in _roster.Forces)
            {
                foreach (var sel in GetForceSelections(force, descSel, descForce))
                    yield return sel;
            }
        }

        private int CountSelectionsInForce(string entryId, ForceSymbol force)
        {
            int count = 0;
            foreach (var sel in FlattenSelections(force.ChildSelections))
            {
                if (EntryIdMatches(sel.EntryId, entryId))
                    count += sel.SelectedCount;
            }
            return count;
        }

        private bool IsEffectivelyHidden(ISelectionEntryContainerSymbol entry, ForceSymbol force, ISelectionSymbol? selection = null)
        {
            // Fast path: if entry has no effects (modifiers), just use the declaration value.
            // This avoids the full effective entry evaluation (name, costs, constraints, etc.)
            // which is expensive and unnecessary when we only need the hidden flag.
            if (entry.Effects.IsEmpty)
                return entry.IsHidden;

            // Slow path: evaluate modifiers that can change hidden state
            return _effectiveCache.Evaluator.GetEffectiveHidden(entry, selection, force);
        }

        private static IEnumerable<SelectionSymbol> FlattenSelections(ImmutableArray<SelectionSymbol> selections)
        {
            foreach (var sel in selections)
            {
                yield return sel;
                foreach (var desc in FlattenSelections(sel.ChildSelections))
                    yield return desc;
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Force category filtering
        // ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Collects the set of category IDs from a force's categories.
        /// Forces with no categories return an empty set (meaning only
        /// uncategorized entries should be evaluated).
        /// </summary>
        private static HashSet<string> GetForceCategoryIds(ForceSymbol force)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cat in force.Categories)
            {
                if (cat.SourceEntry is not IErrorSymbol && cat.SourceEntry.Id is { } catId)
                    ids.Add(catId);
            }
            return ids;
        }

        /// <summary>
        /// Checks if an entry's primary category is among the force's declared categories.
        /// Entries without a primary category are allowed in any force.
        /// When the force has no categories, only uncategorized entries are allowed.
        /// </summary>
        private static bool EntryMatchesForceCategories(
            ISelectionEntryContainerSymbol entry, HashSet<string> forceCategoryIds)
        {
            var primaryCat = entry.PrimaryCategory;
            if (primaryCat is null)
                return true;

            var catTarget = primaryCat.ReferencedEntry ?? primaryCat;
            return catTarget.Id is { } catId && forceCategoryIds.Contains(catId);
        }

        // ──────────────────────────────────────────────────────────────────
        //  Constraint checking and raising
        // ──────────────────────────────────────────────────────────────────

        private void CheckConstraint(
            IQuerySymbol query,
            decimal limit,
            decimal actual,
            ISymbol raisedOn,
            string entryId,
            string constraintId,
            string? entryName,
            bool isGroup,
            string suffix)
        {
            var isMin = query.Comparison == QueryComparisonType.GreaterThanOrEqual;
            var isMax = query.Comparison == QueryComparisonType.LessThanOrEqual;

            decimal difference;
            if (isMin && actual < limit - 0.001m)
            {
                difference = limit - actual;
            }
            else if (isMax && limit >= 0 && actual > limit + 0.001m)
            {
                difference = actual - limit;
            }
            else
            {
                return;
            }

            var preposition = isGroup ? "from" : "of";
            var node = NodeName(raisedOn);
            switch (query.ValueKind)
            {
                case QueryValueKind.MemberValue:
                    var costName = query.ValueTypeSymbol?.Name ?? "";
                    Raise(isMin ? ErrorCode.WRN_MinCostViolation : ErrorCode.WRN_MaxCostViolation,
                        raisedOn, entryId, constraintId,
                        node, FormatNumber(difference), preposition, entryName ?? "", FormatNumber(limit), suffix, costName);
                    break;
                case QueryValueKind.ForceCount:
                    Raise(isMin ? ErrorCode.WRN_MinForceCountViolation : ErrorCode.WRN_MaxForceCountViolation,
                        raisedOn, entryId, constraintId,
                        node, FormatNumber(difference), preposition, entryName ?? "", FormatNumber(limit), suffix);
                    break;
                default:
                    Raise(isMin ? ErrorCode.WRN_MinSelectionCountViolation : ErrorCode.WRN_MaxSelectionCountViolation,
                        raisedOn, entryId, constraintId,
                        node, FormatNumber(difference), preposition, entryName ?? "", FormatNumber(limit), suffix);
                    break;
            }
        }

        private void Raise(ErrorCode code, ISymbol raisedOn, string ruleEntryId, string ruleId, params object[] args)
        {
            var info = new RosterValidationDiagnosticInfo(code, raisedOn, ruleEntryId, ruleId, args);
            _diagnostics.Add(info, Location.None);
        }

        private static string NodeName(ISymbol node) => node switch
        {
            SelectionSymbol { SelectedCount: > 1 } sel => $"{sel.SelectedCount.ToString(CultureInfo.InvariantCulture)}x {sel.Name}",
            _ => node.Name,
        };

        private static string FormatNumber(decimal value) =>
            value.ToString("0.####", CultureInfo.InvariantCulture);

        // ──────────────────────────────────────────────────────────────────
        //  Index building
        // ──────────────────────────────────────────────────────────────────

        private void BuildIndex()
        {
            var gs = _compilation.GlobalNamespace.RootCatalogue;
            IndexCatalogue(gs);
            foreach (var force in AllForces(_roster.Forces))
            {
                IndexCatalogue(force.CatalogueReference.Catalogue);
            }
        }

        private void IndexCatalogue(ICatalogueSymbol catalogue)
        {
            foreach (var entry in catalogue.RootContainerEntries)
            {
                if (entry is ISelectionEntryContainerSymbol selEntry)
                    IndexEntry(selEntry);
                if (entry is IForceEntrySymbol { Id: { } feId } fe)
                    _forceEntryIndex.TryAdd(feId, fe);
            }
            foreach (var entry in catalogue.SharedSelectionEntryContainers)
                IndexEntry(entry);
        }

        private void IndexEntry(ISelectionEntryContainerSymbol entry)
        {
            var targetId = GetTargetEntryId(entry);

            // Track link → shared entry mapping for shared constraint counting
            if (entry.Id != targetId && entry.Id is not null && targetId is not null)
            {
                if (!_sharedEntryLinkIds.TryGetValue(targetId, out var linkIds))
                {
                    linkIds = new HashSet<string>(StringComparer.Ordinal);
                    _sharedEntryLinkIds[targetId] = linkIds;
                }
                linkIds.Add(entry.Id);
                _linkTargets.TryAdd(entry.Id, targetId);
                if (entry.ReferencedEntry is ISelectionEntryGroupSymbol)
                    _groupLinkIds.Add(entry.Id);
            }

            // Recurse into children
            foreach (var child in entry.ChildSelectionEntries)
                IndexEntry(child);
        }

        private static string? GetTargetEntryId(ISelectionEntryContainerSymbol entry)
        {
            // For entry links, the target entry ID is the referenced entry's ID
            if (entry.ReferencedEntry is { } referenced)
                return referenced.Id;
            return entry.Id;
        }

        private static IEnumerable<ISelectionEntryContainerSymbol> GetRootEntries(ICatalogueSymbol catalogue)
        {
            foreach (var entry in catalogue.RootContainerEntries)
            {
                if (entry is ISelectionEntryContainerSymbol selEntry)
                    yield return selEntry;
            }
        }

        // ──────────────────────────────────────────────────────────────────
        //  Cost type ID resolution
        // ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Resolves the cost type ID from a <see cref="CostSymbol"/>.
        /// Returns <see langword="null"/> when the bound type is an error symbol
        /// (binding failure already reported by the binder).
        /// </summary>
        private static string? GetCostTypeId(CostSymbol cost) =>
            cost.Type is IErrorSymbol ? null : cost.Type.Id;

        // ──────────────────────────────────────────────────────────────────
        //  EntryId path matching
        // ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// Whether a selection was made from the entry (or entry link) <paramref name="id"/>.
        /// A selection's entry id is a <c>::</c> path of the links it was reached through,
        /// ending with the id of the entry it was made from (<c>root-link::link::entry</c>), so
        /// the entry's id is the last segment and a link to that entry the one before it. Paths
        /// of descendant selections pass through their ancestors' links, which therefore do not
        /// match. A link to a group matches every selection reached through it.
        /// </summary>
        private bool EntryIdMatches([NotNullWhen(true)] string? selectionEntryId, string id)
        {
            if (selectionEntryId is null) return false;
            if (selectionEntryId == id)
                return true;
            var span = selectionEntryId.AsSpan();
            var lastSep = span.LastIndexOf("::", StringComparison.Ordinal);
            if (lastSep < 0)
                return false;
            var last = span[(lastSep + 2)..];
            if (last.SequenceEqual(id.AsSpan()))
                return true;
            if (_groupLinkIds.Contains(id))
                return ContainsSegment(span, id);
            if (!_linkTargets.TryGetValue(id, out var linkTarget) || !last.SequenceEqual(linkTarget.AsSpan()))
                return false;
            var head = span[..lastSep];
            var prevSep = head.LastIndexOf("::", StringComparison.Ordinal);
            var previous = prevSep < 0 ? head : head[(prevSep + 2)..];
            return previous.SequenceEqual(id.AsSpan());
        }

        private static bool ContainsSegment(ReadOnlySpan<char> path, string id)
        {
            while (true)
            {
                var sepIndex = path.IndexOf("::", StringComparison.Ordinal);
                if (sepIndex < 0)
                    return path.SequenceEqual(id.AsSpan());
                if (path[..sepIndex].SequenceEqual(id.AsSpan()))
                    return true;
                path = path[(sepIndex + 2)..];
            }
        }

        /// <summary>
        /// Whether a selection was made from any of the entries (or entry links) in <paramref name="ids"/>.
        /// </summary>
        private bool EntryIdMatchesAny([NotNullWhen(true)] string? selectionEntryId, HashSet<string> ids)
        {
            if (selectionEntryId is null) return false;
            foreach (var id in ids)
            {
                if (EntryIdMatches(selectionEntryId, id))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Gets effective constraint values from the <see cref="_effectiveCache"/>.
        /// Returns a dictionary of constraint ID → effective ReferenceValue,
        /// extracted from the effective entry's constraints.
        /// </summary>
        private Dictionary<string, decimal> GetEffectiveConstraintValues(
            IContainerEntrySymbol entry,
            ISelectionSymbol? selection,
            IForceSymbol? force)
        {
            if (entry is ISelectionEntryContainerSymbol sec)
            {
                var effectiveEntry = _effectiveCache.GetEffectiveEntry(sec, selection, force);
                var result = new Dictionary<string, decimal>(StringComparer.Ordinal);
                foreach (var constraint in effectiveEntry.Constraints)
                {
                    if (constraint.Id is { } id)
                    {
                        result[id] = constraint.Query.ReferenceValue ?? 0m;
                    }
                }
                return result;
            }
            // Fallback: return declared values for non-selection-entry containers
            var fallback = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var constraint in entry.Constraints)
            {
                if (constraint.Id is { } id)
                {
                    fallback[id] = constraint.Query.ReferenceValue ?? 0m;
                }
            }
            return fallback;
        }

        /// <summary>
        /// Checks if a selection's source entry is collective by resolving through
        /// the entry chain. Used for per-model constraint counting.
        /// </summary>
        private static bool IsChildCollective(SelectionSymbol child)
        {
            try
            {
                var sourceEntry = child.SourceEntry;
                if (sourceEntry is null) return false;
                // Check the source entry itself
                if (sourceEntry.IsCollective) return true;
                // Check through the effective entry chain (for entry links to collective targets)
                ISelectionEntryContainerSymbol current = sourceEntry;
                for (var depth = 0; depth < 32 && current.ReferencedEntry is { } referenced; depth++)
                {
                    if (referenced.IsCollective) return true;
                    current = referenced;
                }
                return current.IsCollective;
            }
            catch
            {
                return false;
            }
        }
    }
}
