using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace ExploreDB.Services;

public enum CleanupStrategy
{
    Topological,
    ConstraintDisabling
}

public class CleanupTableItem
{
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{TableName}]";
    public long EstimatedRows { get; set; } = 0;
    public bool IsSelected { get; set; } = true;
    public bool IsAutoSelected { get; set; } = false;
    public string AutoSelectedReason { get; set; } = string.Empty;
    public List<string> ReferencedParents { get; set; } = new();
    public List<string> DependentChildren { get; set; } = new();
}

public class CleanupCycleLoop
{
    public List<string> Tables { get; set; } = new();
    public bool IsMutual { get; set; }

    public string FormattedChain
    {
        get
        {
            if (Tables.Count == 0) return string.Empty;
            var names = Tables.Select(t => t.Replace("[", "").Replace("]", "")).ToList();
            if (IsMutual && names.Count == 2)
            {
                return $"{names[0]} <-> {names[1]}";
            }
            return string.Join(" -> ", names) + " -> " + names[0];
        }
    }
}

public class CleanupNotice
{
    public string Severity { get; set; } = "info"; // "warning" | "info"
    public string Title { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public List<string> Items { get; set; } = new();
}

public class CleanupPlanStep
{
    public int StepNumber { get; set; }
    public string Schema { get; set; } = string.Empty;
    public string TableName { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{TableName}]";
    public string HierarchyLevel { get; set; } = "Leaf Table"; // "Leaf Table", "Intermediate", "Root Table"
    public long EstimatedRows { get; set; } = 0;
    public List<string> DependsOn { get; set; } = new();
    public List<string> ReferencedBy { get; set; } = new();
    public bool HasSelfReference { get; set; } = false;
    public bool IsInCycle { get; set; } = false;
    public List<string> CyclePartners { get; set; } = new();
    public string CycleLoopSummary { get; set; } = string.Empty;
    public string Explanation { get; set; } = string.Empty;
    public bool IsAutoSelected { get; set; } = false;
    public string AutoSelectedReason { get; set; } = string.Empty;
    public int DependentChildrenCount { get; set; } = 0;
}

public class CleanupPlanResult
{
    public List<CleanupPlanStep> Steps { get; set; } = new();
    public bool HasCycles { get; set; } = false;
    public List<string> CycleTables { get; set; } = new();
    public List<CleanupCycleLoop> CycleLoops { get; set; } = new();
    public List<string> SelfReferencingTables { get; set; } = new();
    public List<CleanupNotice> Notices { get; set; } = new();
    public long TotalEstimatedRows { get; set; } = 0;
    public int TotalTables => Steps.Count;
    public string DatabaseName { get; set; } = string.Empty;
    public string ServerName { get; set; } = string.Empty;
    public DateTime GeneratedAt { get; set; } = DateTime.Now;
    public CleanupStrategy Strategy { get; set; } = CleanupStrategy.ConstraintDisabling;
    public bool ReseedIdentities { get; set; } = true;
}

public class CleanupSessionState
{
    public string DatabaseName { get; set; } = string.Empty;
    public List<CleanupTableItem> Tables { get; set; } = new();
    public string TableFilter { get; set; } = string.Empty;
    public bool FilterCaseSensitive { get; set; } = false;
    public bool FilterMatchWholeWord { get; set; } = false;
    public bool FilterExactMatch { get; set; } = false;
    public CleanupStrategy Strategy { get; set; } = CleanupStrategy.ConstraintDisabling;
    public bool ReseedIdentities { get; set; } = true;
    public bool AutoIncludeChildTables { get; set; } = true;
    public bool ShowSelectedOnly { get; set; } = false;
    public CleanupPlanResult? Plan { get; set; }
}

public class DataCleanupService
{
    private readonly ConnectionService _connectionService;
    private readonly SchemaService _schemaService;

    public CleanupSessionState? SessionState { get; set; }

    public void SaveSessionState(CleanupSessionState state)
    {
        SessionState = state;
    }

    public void ClearSessionState()
    {
        SessionState = null;
    }

    public DataCleanupService(ConnectionService connectionService, SchemaService schemaService)
    {
        _connectionService = connectionService;
        _schemaService = schemaService;
        _connectionService.OnConnectionChanged += ClearSessionState;
    }

    /// <summary>
    /// Fetches all user tables with fast partition-based row estimates and foreign key relationship metadata.
    /// </summary>
    public async Task<List<CleanupTableItem>> GetTablesWithEstimatesAsync()
    {
        var result = new List<CleanupTableItem>();

        if (!_schemaService.IsDatabaseConnected)
        {
            return result;
        }

        // 1. Fetch row estimates from sys.partitions (sub-millisecond metadata query)
        var rowEstimates = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            const string sql = @"
                SELECT 
                    s.name AS SchemaName,
                    t.name AS TableName,
                    SUM(p.rows) AS RowCounts
                FROM sys.tables t
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                INNER JOIN sys.partitions p ON t.object_id = p.object_id
                WHERE p.index_id IN (0, 1)
                  AND t.is_ms_shipped = 0
                GROUP BY s.name, t.name;
            ";

            using var cmd = new SqlCommand(sql, conn);
            cmd.CommandTimeout = 30;
            using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var schema = reader.GetString(0);
                var table = reader.GetString(1);
                var rows = reader.GetInt64(2);
                rowEstimates[$"[{schema}].[{table}]"] = rows;
            }
        }
        catch
        {
            // Fallback if permissions or query fails
        }

        // 2. Populate from SchemaService.Tables (views stay excluded from data cleanup)
        var tableNameSet = _schemaService.Tables
            .Select(t => t.FullName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var t in _schemaService.Tables)
        {
            rowEstimates.TryGetValue(t.FullName, out var rowCount);

            var item = new CleanupTableItem
            {
                Schema = t.Schema,
                TableName = t.Name,
                EstimatedRows = rowCount,
                IsSelected = true,
                ReferencedParents = t.OutgoingKeys.Select(k => k.ToTable).Where(tableNameSet.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                DependentChildren = t.IncomingKeys.Select(k => k.FromTable).Where(tableNameSet.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            };

            result.Add(item);
        }

        return result.OrderBy(t => t.FullName).ToList();
    }

    /// <summary>
    /// Calculates the dependency-ordered deletion sequence for the selected tables using Kahn's topological sort.
    /// </summary>
    public CleanupPlanResult CalculateDeletionOrder(
        IEnumerable<CleanupTableItem> selectedTables,
        CleanupStrategy strategy = CleanupStrategy.ConstraintDisabling,
        bool reseedIdentities = true,
        string databaseName = "",
        string serverName = "")
    {
        string resolvedServer = serverName;
        if (string.IsNullOrWhiteSpace(resolvedServer) && !string.IsNullOrEmpty(_connectionService.ConnectionString))
        {
            try
            {
                var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_connectionService.ConnectionString);
                resolvedServer = builder.DataSource ?? string.Empty;
            }
            catch { }
        }

        var plan = new CleanupPlanResult
        {
            Strategy = strategy,
            ReseedIdentities = reseedIdentities,
            DatabaseName = string.IsNullOrWhiteSpace(databaseName) ? _schemaService.ActiveDatabase : databaseName,
            ServerName = resolvedServer,
            GeneratedAt = DateTime.Now
        };

        var selectedSet = new HashSet<string>(selectedTables.Select(t => t.FullName), StringComparer.OrdinalIgnoreCase);
        var tableDict = selectedTables.ToDictionary(t => t.FullName, StringComparer.OrdinalIgnoreCase);

        // Build in-scope graph:
        // A child table C has a foreign key to parent table P.
        // For DELETION: C MUST be deleted BEFORE P.
        // Therefore, edge C -> P means P depends on C being deleted first.
        var parentsOf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var childrenOf = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var selfReferencing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var full in selectedSet)
        {
            parentsOf[full] = new List<string>();
            childrenOf[full] = new List<string>();
        }

        foreach (var item in selectedTables)
        {
            var childFull = item.FullName;

            foreach (var parentFull in item.ReferencedParents.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (string.Equals(childFull, parentFull, StringComparison.OrdinalIgnoreCase))
                {
                    selfReferencing.Add(childFull);
                    continue; // Self-reference handled separately from multi-table cycle detection
                }

                if (tableDict.TryGetValue(parentFull, out var canonicalParent))
                {
                    parentsOf[childFull].Add(canonicalParent.FullName);
                    childrenOf[canonicalParent.FullName].Add(childFull);
                }
            }
        }

        // Compute Strongly Connected Components (Tarjan) so only true circular loops
        // (SCCs with 2+ tables) are flagged as cycles, not ancestor tables downstream of a cycle.
        var sccs = FindStronglyConnectedComponents(selectedSet, parentsOf);
        var nodeToScc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < sccs.Count; i++)
        {
            sccs[i].Sort(StringComparer.OrdinalIgnoreCase);
            foreach (var node in sccs[i])
            {
                nodeToScc[node] = i;
            }
        }

        var cyclicSccIndices = new HashSet<int>();
        var cyclicNodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < sccs.Count; i++)
        {
            if (sccs[i].Count > 1)
            {
                cyclicSccIndices.Add(i);
                foreach (var node in sccs[i])
                {
                    cyclicNodes.Add(node);
                }
                plan.CycleLoops.AddRange(ExtractCycleLoops(sccs[i], parentsOf));
            }
        }

        if (cyclicNodes.Count > 0)
        {
            plan.HasCycles = true;
            plan.CycleTables = cyclicNodes.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        }

        plan.SelfReferencingTables = selfReferencing
            .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Build condensation DAG of SCCs and run topological sort (child SCC -> parent SCC)
        var sccEdges = new List<HashSet<int>>(sccs.Count);
        var sccInDegree = new int[sccs.Count];
        for (int i = 0; i < sccs.Count; i++)
        {
            sccEdges.Add(new HashSet<int>());
        }

        foreach (var child in selectedSet)
        {
            int childScc = nodeToScc[child];
            foreach (var parent in parentsOf[child])
            {
                int parentScc = nodeToScc[parent];
                if (childScc != parentScc && sccEdges[childScc].Add(parentScc))
                {
                    sccInDegree[parentScc]++;
                }
            }
        }

        var readySccs = new SortedSet<(string Key, int Index)>(
            Comparer<(string Key, int Index)>.Create((a, b) =>
            {
                int cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Key, b.Key);
                return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
            }));

        for (int i = 0; i < sccs.Count; i++)
        {
            if (sccInDegree[i] == 0)
            {
                readySccs.Add((sccs[i][0], i));
            }
        }

        var orderedFullNames = new List<string>(selectedSet.Count);
        while (readySccs.Count > 0)
        {
            var current = readySccs.Min;
            readySccs.Remove(current);

            orderedFullNames.AddRange(sccs[current.Index]);

            foreach (var parentScc in sccEdges[current.Index])
            {
                sccInDegree[parentScc]--;
                if (sccInDegree[parentScc] == 0)
                {
                    readySccs.Add((sccs[parentScc][0], parentScc));
                }
            }
        }

        // Build Plan Steps
        int stepIndex = 1;
        long totalRows = 0;

        foreach (var full in orderedFullNames)
        {
            var item = tableDict[full];
            totalRows += item.EstimatedRows;

            var inScopeParents = parentsOf[full]
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var inScopeChildren = childrenOf[full]
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
            bool hasSelfRef = selfReferencing.Contains(full);
            bool inCycle = cyclicNodes.Contains(full);

            var cyclePartners = new List<string>();
            string cycleLoopSummary = string.Empty;

            if (inCycle)
            {
                int sccIdx = nodeToScc[full];
                cyclePartners = sccs[sccIdx]
                    .Where(n => !string.Equals(n, full, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var loopsForTable = plan.CycleLoops
                    .Where(l => l.Tables.Contains(full, StringComparer.OrdinalIgnoreCase))
                    .Select(l => l.FormattedChain)
                    .ToList();
                cycleLoopSummary = string.Join("; ", loopsForTable);
            }

            string level;
            string explanation;

            if (inCycle)
            {
                level = "Circular Dependency";
                var loopDetail = !string.IsNullOrEmpty(cycleLoopSummary)
                    ? cycleLoopSummary
                    : string.Join(", ", cyclePartners.Select(FormatDisplayName));

                explanation = $"Circular FK loop ({loopDetail}). Constraint disabling is required.";

                var cyclePartnerSet = new HashSet<string>(cyclePartners, StringComparer.OrdinalIgnoreCase);
                var nonCycleChildren = inScopeChildren.Where(c => !cyclePartnerSet.Contains(c)).ToList();
                var nonCycleParents = inScopeParents.Where(p => !cyclePartnerSet.Contains(p)).ToList();

                if (nonCycleChildren.Count > 0)
                {
                    explanation += $" Deleted after child(ren): {string.Join(", ", nonCycleChildren.Select(FormatDisplayName))}.";
                }
                if (nonCycleParents.Count > 0)
                {
                    explanation += $" Deleted before parent(s): {string.Join(", ", nonCycleParents.Select(FormatDisplayName))}.";
                }
            }
            else if (inScopeChildren.Count == 0 && inScopeParents.Count == 0)
            {
                level = "Independent Table";
                explanation = "No foreign key relationships with other selected tables.";
            }
            else if (inScopeChildren.Count == 0)
            {
                level = "Leaf Table";
                explanation = inScopeParents.Count > 0
                    ? $"Safe to delete first. References parent: {string.Join(", ", inScopeParents.Select(FormatDisplayName))}."
                    : "Safe to delete first (no children depend on it).";
            }
            else if (inScopeParents.Count == 0)
            {
                level = "Root Table";
                explanation = $"Root parent table. Deleted after dependent children: {string.Join(", ", inScopeChildren.Select(FormatDisplayName))}.";
            }
            else
            {
                level = "Intermediate Table";
                explanation = $"Deleted after children ({string.Join(", ", inScopeChildren.Select(FormatDisplayName))}), before parent ({string.Join(", ", inScopeParents.Select(FormatDisplayName))}).";
            }

            if (hasSelfRef)
            {
                explanation += " (Has self-referencing foreign key).";
            }

            plan.Steps.Add(new CleanupPlanStep
            {
                StepNumber = stepIndex++,
                Schema = item.Schema,
                TableName = item.TableName,
                HierarchyLevel = level,
                EstimatedRows = item.EstimatedRows,
                DependsOn = inScopeParents,
                ReferencedBy = inScopeChildren,
                HasSelfReference = hasSelfRef,
                IsInCycle = inCycle,
                CyclePartners = cyclePartners,
                CycleLoopSummary = cycleLoopSummary,
                Explanation = explanation,
                IsAutoSelected = item.IsAutoSelected,
                AutoSelectedReason = item.AutoSelectedReason,
                DependentChildrenCount = item.DependentChildren.Count
            });
        }

        plan.TotalEstimatedRows = totalRows;
        plan.Notices = BuildPlanNotices(plan);
        return plan;
    }

    private static List<List<string>> FindStronglyConnectedComponents(
        IEnumerable<string> nodes,
        IReadOnlyDictionary<string, List<string>> edges)
    {
        var index = 0;
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lowLink = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var onStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        var sccs = new List<List<string>>();

        void StrongConnect(string v)
        {
            indices[v] = index;
            lowLink[v] = index;
            index++;
            stack.Push(v);
            onStack.Add(v);

            if (edges.TryGetValue(v, out var neighbors))
            {
                foreach (var w in neighbors)
                {
                    if (!indices.ContainsKey(w))
                    {
                        StrongConnect(w);
                        lowLink[v] = Math.Min(lowLink[v], lowLink[w]);
                    }
                    else if (onStack.Contains(w))
                    {
                        lowLink[v] = Math.Min(lowLink[v], indices[w]);
                    }
                }
            }

            if (lowLink[v] == indices[v])
            {
                var component = new List<string>();
                while (true)
                {
                    var w = stack.Pop();
                    onStack.Remove(w);
                    component.Add(w);
                    if (string.Equals(w, v, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                }
                sccs.Add(component);
            }
        }

        foreach (var node in nodes.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (!indices.ContainsKey(node))
            {
                StrongConnect(node);
            }
        }

        return sccs;
    }

    private static List<CleanupCycleLoop> ExtractCycleLoops(
        List<string> sccNodes,
        IReadOnlyDictionary<string, List<string>> parentsOf)
    {
        var loops = new List<CleanupCycleLoop>();
        var sccSet = new HashSet<string>(sccNodes, StringComparer.OrdinalIgnoreCase);
        var coveredEdges = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static string EdgeKey(string from, string to) => $"{from}|{to}";

        // 1. Capture direct mutual pairs (A <-> B) cleanly first
        foreach (var u in sccNodes)
        {
            if (!parentsOf.TryGetValue(u, out var uParents)) continue;
            foreach (var v in uParents.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!sccSet.Contains(v)) continue;
                if (StringComparer.OrdinalIgnoreCase.Compare(u, v) >= 0) continue;

                if (parentsOf.TryGetValue(v, out var vParents) &&
                    vParents.Contains(u, StringComparer.OrdinalIgnoreCase))
                {
                    loops.Add(new CleanupCycleLoop
                    {
                        Tables = new List<string> { u, v },
                        IsMutual = true
                    });
                    coveredEdges.Add(EdgeKey(u, v));
                    coveredEdges.Add(EdgeKey(v, u));
                }
            }
        }

        // 2. Capture any remaining directed cycles (e.g. A -> B -> C -> A)
        foreach (var u in sccNodes)
        {
            if (!parentsOf.TryGetValue(u, out var uParents)) continue;
            foreach (var v in uParents.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!sccSet.Contains(v) || coveredEdges.Contains(EdgeKey(u, v)))
                {
                    continue;
                }

                var returnPath = FindShortestDirectedPath(v, u, sccSet, parentsOf);
                if (returnPath != null && returnPath.Count >= 2)
                {
                    // returnPath starts with v and ends with u; build distinct loop starting at u
                    var cycleTables = new List<string> { u };
                    for (int i = 0; i < returnPath.Count - 1; i++)
                    {
                        cycleTables.Add(returnPath[i]);
                    }

                    for (int i = 0; i < cycleTables.Count; i++)
                    {
                        var from = cycleTables[i];
                        var to = cycleTables[(i + 1) % cycleTables.Count];
                        coveredEdges.Add(EdgeKey(from, to));
                    }

                    loops.Add(new CleanupCycleLoop
                    {
                        Tables = cycleTables,
                        IsMutual = cycleTables.Count == 2
                    });
                }
            }
        }

        return loops;
    }

    private static List<string>? FindShortestDirectedPath(
        string start,
        string target,
        HashSet<string> allowedNodes,
        IReadOnlyDictionary<string, List<string>> edges)
    {
        var queue = new Queue<string>();
        var parentMap = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            [start] = null
        };
        queue.Enqueue(start);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
            {
                var path = new List<string>();
                string? step = current;
                while (step != null)
                {
                    path.Add(step);
                    parentMap.TryGetValue(step, out step);
                }
                path.Reverse();
                return path;
            }

            if (!edges.TryGetValue(current, out var neighbors)) continue;
            foreach (var next in neighbors.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                if (!allowedNodes.Contains(next) || parentMap.ContainsKey(next))
                {
                    continue;
                }

                parentMap[next] = current;
                queue.Enqueue(next);
            }
        }

        return null;
    }

    private static List<CleanupNotice> BuildPlanNotices(CleanupPlanResult plan)
    {
        var notices = new List<CleanupNotice>();

        if (plan.HasCycles)
        {
            notices.Add(new CleanupNotice
            {
                Severity = "warning",
                Title = "Circular Foreign Key Loop Detected",
                Message = "One or more tables reference each other circularly. Foreign key constraints will be temporarily disabled and re-enabled with verification during execution.",
                Items = plan.CycleLoops.Count > 0
                    ? plan.CycleLoops.Select(l => l.FormattedChain).ToList()
                    : plan.CycleTables.Select(FormatDisplayName).ToList()
            });
        }

        if (plan.Strategy == CleanupStrategy.Topological && plan.HasCycles)
        {
            notices.Add(new CleanupNotice
            {
                Severity = "info",
                Title = "Constraint Disabling Auto-Enabled",
                Message = "Topological Sort was selected, but circular dependencies prevent pure constraint-free deletion. The generated SQL script automatically disables and re-enables constraints."
            });
        }

        if (plan.SelfReferencingTables.Count > 0)
        {
            bool constraintsDisabled = plan.Strategy == CleanupStrategy.ConstraintDisabling || plan.HasCycles;
            notices.Add(new CleanupNotice
            {
                Severity = constraintsDisabled ? "info" : "warning",
                Title = "Self-Referencing Foreign Keys Detected",
                Message = constraintsDisabled
                    ? "These tables contain self-referencing foreign keys and are protected automatically because constraints are temporarily disabled during execution."
                    : "These tables reference themselves. In Topological Sort mode without disabling constraints, bulk DELETE may fail if rows reference non-null parent rows unless ON DELETE CASCADE is configured or Constraint Disabling is used.",
                Items = plan.SelfReferencingTables.Select(FormatDisplayName).ToList()
            });
        }

        return notices;
    }

    private static string FormatDisplayName(string fullName)
        => fullName.Replace("[", "").Replace("]", "");

    /// <summary>
    /// Generates a production-ready, transactional T-SQL cleanup script.
    /// </summary>
    public string GenerateSqlScript(CleanupPlanResult plan)
    {
        var sb = new StringBuilder();
        var timestamp = plan.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss");
        var dbName = string.IsNullOrWhiteSpace(plan.DatabaseName) ? "Current Database" : plan.DatabaseName;
        var notices = plan.Notices.Count > 0 ? plan.Notices : BuildPlanNotices(plan);
        bool usesConstraintDisabling = plan.Strategy == CleanupStrategy.ConstraintDisabling || plan.HasCycles;

        sb.AppendLine("-- =============================================================================");
        sb.AppendLine($"-- Database Table Cleanup Script");
        sb.AppendLine($"-- Target Database : [{dbName}]");
        sb.AppendLine($"-- Generated At    : {timestamp}");
        sb.AppendLine($"-- Total Tables    : {plan.TotalTables}");
        sb.AppendLine($"-- Estimated Rows  : {plan.TotalEstimatedRows:N0}");
        sb.AppendLine($"-- Strategy        : {(usesConstraintDisabling ? "Disable Constraints -> DELETE -> Re-enable WITH CHECK" : "Topological Sort (Child-to-Parent Order)")}");
        sb.AppendLine($"-- Reseed Identity : {(plan.ReseedIdentities ? "Enabled (Reseed to 0)" : "Disabled")}");
        if (notices.Count > 0)
        {
            sb.AppendLine("-- -----------------------------------------------------------------------------");
            sb.AppendLine("-- Notices & Warnings:");
            foreach (var notice in notices)
            {
                sb.AppendLine($"-- [{notice.Severity.ToUpperInvariant()}] {notice.Title}: {notice.Message}");
                foreach (var item in notice.Items)
                {
                    sb.AppendLine($"--     * {item}");
                }
            }
        }
        sb.AppendLine("-- =============================================================================");
        sb.AppendLine("SET NOCOUNT ON;");
        sb.AppendLine("SET XACT_ABORT ON;");
        sb.AppendLine();
        sb.AppendLine("BEGIN TRANSACTION;");
        sb.AppendLine("BEGIN TRY");

        if (usesConstraintDisabling)
        {
            sb.AppendLine();
            sb.AppendLine("    -- -------------------------------------------------------------------------");
            sb.AppendLine("    -- STEP 1: Disable Foreign Key Constraints on Selected Tables");
            sb.AppendLine("    -- -------------------------------------------------------------------------");
            foreach (var step in plan.Steps)
            {
                sb.AppendLine($"    ALTER TABLE {step.FullName} NOCHECK CONSTRAINT ALL;");
            }
        }

        sb.AppendLine();
        sb.AppendLine("    -- -------------------------------------------------------------------------");
        sb.AppendLine($"    -- {(usesConstraintDisabling ? "STEP 2" : "STEP 1")}: Delete Table Data in Dependency Order");
        sb.AppendLine("    -- -------------------------------------------------------------------------");

        foreach (var step in plan.Steps)
        {
            var cycleTag = step.IsInCycle ? " [CIRCULAR FK]" : "";
            var selfTag = step.HasSelfReference ? " [SELF-REF]" : "";
            sb.AppendLine($"    -- Step {step.StepNumber}: {step.HierarchyLevel}{cycleTag}{selfTag} (~{step.EstimatedRows:N0} rows)");
            sb.AppendLine($"    DELETE FROM {step.FullName};");
        }

        if (plan.ReseedIdentities)
        {
            sb.AppendLine();
            sb.AppendLine("    -- -------------------------------------------------------------------------");
            sb.AppendLine($"    -- {(usesConstraintDisabling ? "STEP 3" : "STEP 2")}: Reseed Identity Columns");
            sb.AppendLine("    -- -------------------------------------------------------------------------");
            foreach (var step in plan.Steps)
            {
                // Only reseed if table has an identity column; DBCC CHECKIDENT handles tables without identity gracefully or we wrap in check
                sb.AppendLine($"    IF OBJECTPROPERTY(OBJECT_ID(N'{step.FullName}'), 'TableHasIdentity') = 1");
                sb.AppendLine($"        DBCC CHECKIDENT (N'{step.FullName}', RESEED, 0) WITH NO_INFOMSGS;");
            }
        }

        if (usesConstraintDisabling)
        {
            sb.AppendLine();
            sb.AppendLine("    -- -------------------------------------------------------------------------");
            sb.AppendLine($"    -- {(plan.ReseedIdentities ? "STEP 4" : "STEP 3")}: Re-enable and Verify All Foreign Key Constraints");
            sb.AppendLine("    -- -------------------------------------------------------------------------");
            foreach (var step in plan.Steps)
            {
                sb.AppendLine($"    ALTER TABLE {step.FullName} WITH CHECK CHECK CONSTRAINT ALL;");
            }
        }

        sb.AppendLine();
        sb.AppendLine("    COMMIT TRANSACTION;");
        sb.AppendLine("    PRINT '>>> Table cleanup executed successfully. All selected tables have been emptied.';");
        sb.AppendLine("END TRY");
        sb.AppendLine("BEGIN CATCH");
        sb.AppendLine("    IF @@TRANCOUNT > 0");
        sb.AppendLine("        ROLLBACK TRANSACTION;");
        sb.AppendLine();
        sb.AppendLine("    DECLARE @ErrMsg NVARCHAR(4000) = ERROR_MESSAGE();");
        sb.AppendLine("    DECLARE @ErrSev INT = ERROR_SEVERITY();");
        sb.AppendLine("    DECLARE @ErrState INT = ERROR_STATE();");
        sb.AppendLine("    RAISERROR(@ErrMsg, @ErrSev, @ErrState);");
        sb.AppendLine("END CATCH;");

        return sb.ToString();
    }

    /// <summary>
    /// Generates RFC 4180 compliant CSV bytes with UTF-8 BOM (Excel-ready, including summary and notices).
    /// </summary>
    public byte[] GenerateCsvBytes(CleanupPlanResult plan)
    {
        var dbName = string.IsNullOrWhiteSpace(plan.DatabaseName) ? "Current Database" : plan.DatabaseName;
        var strategyText = plan.Strategy == CleanupStrategy.ConstraintDisabling
            ? "Constraint Disabling"
            : "Topological Sort";
        var notices = plan.Notices.Count > 0 ? plan.Notices : BuildPlanNotices(plan);

        using var ms = new MemoryStream();
        using (var writer = new StreamWriter(ms, new UTF8Encoding(true)))
        {
            // Summary & Notices block at the top so notices are immediately visible when opened in Excel
            writer.WriteLine(string.Join(",", EscapeCsv("Report Summary"), EscapeCsv("Table Cleanup Sequence Report")));
            writer.WriteLine(string.Join(",", EscapeCsv("Database"), EscapeCsv(dbName)));
            if (!string.IsNullOrWhiteSpace(plan.ServerName))
            {
                writer.WriteLine(string.Join(",", EscapeCsv("Server"), EscapeCsv(plan.ServerName)));
            }
            writer.WriteLine(string.Join(",", EscapeCsv("Generated At"), EscapeCsv(plan.GeneratedAt.ToString("yyyy-MM-dd HH:mm:ss"))));
            writer.WriteLine(string.Join(",", EscapeCsv("Execution Strategy"), EscapeCsv(strategyText)));
            writer.WriteLine(string.Join(",", EscapeCsv("Reseed Identities"), EscapeCsv(plan.ReseedIdentities ? "Yes" : "No")));
            writer.WriteLine(string.Join(",", EscapeCsv("Circular Dependencies"), EscapeCsv(plan.HasCycles ? $"Detected ({plan.CycleLoops.Count} loop(s))" : "None")));

            foreach (var notice in notices)
            {
                writer.WriteLine(string.Join(",",
                    EscapeCsv($"Notice ({notice.Severity.ToUpperInvariant()})"),
                    EscapeCsv($"{notice.Title}: {notice.Message}")));

                if (notice.Items.Count > 0)
                {
                    bool isCycleNotice = string.Equals(notice.Title, "Circular Foreign Key Loop Detected", StringComparison.OrdinalIgnoreCase);
                    if (isCycleNotice)
                    {
                        foreach (var item in notice.Items)
                        {
                            writer.WriteLine(string.Join(",", EscapeCsv("Circular Loop"), EscapeCsv(item)));
                        }
                    }
                    else
                    {
                        writer.WriteLine(string.Join(",", EscapeCsv("Affected Tables"), EscapeCsv(string.Join("; ", notice.Items))));
                    }
                }
            }

            writer.WriteLine();
            writer.WriteLine("Step,Schema,Table Name,Hierarchy Level,Tags,Estimated Rows,Depends On,Referenced By,Circular Dependency,Details");

            foreach (var step in plan.Steps)
            {
                var dependsOn = string.Join("; ", step.DependsOn);
                var refBy = string.Join("; ", step.ReferencedBy);
                var tagsList = new List<string>();
                if (step.IsInCycle)
                {
                    tagsList.Add("Circular FK");
                }
                if (step.HasSelfReference)
                {
                    tagsList.Add("Self-Ref");
                }
                if (step.IsAutoSelected)
                {
                    tagsList.Add("Auto-included");
                }
                if (step.DependentChildrenCount > 0)
                {
                    tagsList.Add(step.DependentChildrenCount == 1 ? "1 Child" : $"{step.DependentChildrenCount} Children");
                }
                var tags = tagsList.Count > 0 ? string.Join("; ", tagsList) : "None";
                var cycleCol = !string.IsNullOrEmpty(step.CycleLoopSummary) ? step.CycleLoopSummary : "None";

                writer.WriteLine(string.Join(",",
                    step.StepNumber,
                    EscapeCsv(step.Schema),
                    EscapeCsv(step.TableName),
                    EscapeCsv(step.HierarchyLevel),
                    EscapeCsv(tags),
                    step.EstimatedRows,
                    EscapeCsv(string.IsNullOrEmpty(dependsOn) ? "None" : dependsOn),
                    EscapeCsv(string.IsNullOrEmpty(refBy) ? "None" : refBy),
                    EscapeCsv(cycleCol),
                    EscapeCsv(step.Explanation)
                ));
            }

            writer.Flush();
        }

        return ms.ToArray();
    }

    /// <summary>
    /// Generates a self-contained, print/PDF-ready HTML report document.
    /// </summary>
    public string GenerateHtmlReport(CleanupPlanResult plan)
    {
        var sb = new StringBuilder();
        var dbName = string.IsNullOrWhiteSpace(plan.DatabaseName) ? "Current Database" : plan.DatabaseName;
        var serverName = plan.ServerName;
        if (string.IsNullOrWhiteSpace(serverName) && !string.IsNullOrEmpty(_connectionService.ConnectionString))
        {
            try
            {
                var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(_connectionService.ConnectionString);
                serverName = builder.DataSource ?? string.Empty;
            }
            catch { }
        }

        var dbTooltip = string.IsNullOrWhiteSpace(serverName)
            ? $"Database: {EscapeHtml(dbName)}"
            : $"Database: {EscapeHtml(dbName)}&#10;Server: {EscapeHtml(serverName)}";

        var strategyText = plan.Strategy == CleanupStrategy.ConstraintDisabling
            ? "Constraint Disabling"
            : "Topological Sort";

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("    <meta charset=\"UTF-8\">");
        sb.AppendLine("    <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\">");
        sb.AppendLine($"    <title>Cleanup Sequence Report — {EscapeHtml(dbName)}</title>");
        sb.AppendLine("    <style>");
        sb.AppendLine(@"
        :root {
            --bg-color: #0b1120;
            --surface-color: #1e293b;
            --text-primary: #f8fafc;
            --text-secondary: #94a3b8;
            --border-color: #334155;
            --primary-color: #38bdf8;
            --badge-leaf-bg: #064e3b;
            --badge-leaf: #6ee7b7;
            --badge-inter-bg: #0c4a6e;
            --badge-inter: #7dd3fc;
            --badge-root-bg: #3b0764;
            --badge-root: #c084fc;
            --badge-warn-bg: #451a03;
            --badge-warn: #fcd34d;
            --badge-auto-bg: #164e63;
            --badge-auto: #67e8f9;
            --badge-child-bg: #451a03;
            --badge-child: #fcd34d;
        }
        [data-theme=""light""] {
            --bg-color: #f8fafc;
            --surface-color: #ffffff;
            --text-primary: #0f172a;
            --text-secondary: #475569;
            --border-color: #e2e8f0;
            --primary-color: #0284c7;
            --badge-leaf: #059669;
            --badge-leaf-bg: #ecfdf5;
            --badge-inter: #0284c7;
            --badge-inter-bg: #f0f9ff;
            --badge-root: #7c3aed;
            --badge-root-bg: #f5f3ff;
            --badge-warn: #d97706;
            --badge-warn-bg: #fffbeb;
            --badge-auto: #0891b2;
            --badge-auto-bg: #ecfeff;
            --badge-child: #d97706;
            --badge-child-bg: #fffbeb;
        }
        [data-theme=""dark""] {
            --bg-color: #0b1120;
            --surface-color: #1e293b;
            --text-primary: #f8fafc;
            --text-secondary: #94a3b8;
            --border-color: #334155;
            --primary-color: #38bdf8;
            --badge-leaf-bg: #064e3b;
            --badge-leaf: #6ee7b7;
            --badge-inter-bg: #0c4a6e;
            --badge-inter: #7dd3fc;
            --badge-root-bg: #3b0764;
            --badge-root: #c084fc;
            --badge-warn-bg: #451a03;
            --badge-warn: #fcd34d;
            --badge-auto-bg: #164e63;
            --badge-auto: #67e8f9;
            --badge-child-bg: #451a03;
            --badge-child: #fcd34d;
        }
        * { box-sizing: border-box; margin: 0; padding: 0; }
        body {
            font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif;
            background-color: var(--bg-color);
            color: var(--text-primary);
            line-height: 1.5;
            padding: 32px 24px;
        }
        .container { max-width: 1240px; margin: 0 auto; }
        .header {
            display: flex;
            align-items: center;
            justify-content: space-between;
            margin-bottom: 24px;
            padding-bottom: 16px;
            border-bottom: 2px solid var(--border-color);
        }
        .header h1 { font-size: 1.6rem; font-weight: 700; }
        .header .meta { color: var(--text-secondary); font-size: 0.9rem; }
        .meta-db {
            cursor: help;
            border-bottom: 1px dotted var(--border-color);
            transition: border-color 0.15s ease;
        }
        .meta-db:hover {
            border-bottom-color: var(--text-secondary);
        }
        .header-right {
            display: flex;
            align-items: center;
            gap: 8px;
            font-size: 13px;
            color: var(--text-secondary);
        }
        .btn-theme-toggle {
            background: transparent;
            border: 1px solid var(--border-color);
            color: var(--text-secondary);
            border-radius: 4px;
            width: 28px;
            height: 28px;
            display: inline-flex;
            align-items: center;
            justify-content: center;
            cursor: pointer;
            transition: all 0.15s ease;
            padding: 0;
        }
        .btn-theme-toggle:hover {
            background: rgba(148, 163, 184, 0.15);
            color: var(--text-primary);
            border-color: var(--text-secondary);
        }
        .header-credit-text {
            color: var(--text-secondary);
            cursor: default;
        }
        .header-credit-link {
            color: var(--primary-color);
            font-weight: 600;
            text-decoration: none;
            display: inline-flex;
            align-items: center;
            gap: 4px;
            cursor: pointer;
        }
        .header-credit-link:hover {
            text-decoration: underline;
            text-underline-offset: 2px;
        }
        .header-credit-link svg {
            opacity: 0.8;
            transition: opacity 0.15s ease;
        }
        .header-credit-link:hover svg {
            opacity: 1;
        }
        .cards-grid {
            display: grid;
            grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
            gap: 16px;
            margin-bottom: 24px;
        }
        .card {
            background-color: var(--surface-color);
            border: 1px solid var(--border-color);
            border-radius: 8px;
            padding: 16px;
        }
        .card .title { font-size: 0.8rem; text-transform: uppercase; letter-spacing: 0.5px; color: var(--text-secondary); font-weight: 600; }
        .card .value { font-size: 1.5rem; font-weight: 700; margin-top: 4px; }
        .table-container {
            background-color: var(--surface-color);
            border: 1px solid var(--border-color);
            border-radius: 8px;
            overflow-x: auto;
        }
        table { width: 100%; border-collapse: collapse; text-align: left; font-size: 0.9rem; }
        th {
            background-color: rgba(0,0,0,0.02);
            padding: 12px 16px;
            font-weight: 600;
            border-bottom: 1px solid var(--border-color);
            color: var(--text-secondary);
        }
        td {
            padding: 12px 16px;
            border-bottom: 1px solid var(--border-color);
            vertical-align: top;
        }
        tr:last-child td { border-bottom: none; }
        .badge {
            display: inline-block;
            padding: 2px 8px;
            border-radius: 12px;
            font-size: 0.75rem;
            font-weight: 600;
        }
        .badge-leaf { background-color: var(--badge-leaf-bg); color: var(--badge-leaf); }
        .badge-inter { background-color: var(--badge-inter-bg); color: var(--badge-inter); }
        .badge-root { background-color: var(--badge-root-bg); color: var(--badge-root); }
        .badge-warn { background-color: var(--badge-warn-bg); color: var(--badge-warn); }
        .badge-auto { background-color: var(--badge-auto-bg); color: var(--badge-auto); }
        .badge-child { background-color: var(--badge-child-bg); color: var(--badge-child); }
        .badge-cycle { background-color: rgba(245, 158, 11, 0.16); color: #f59e0b; border: 1px solid rgba(245, 158, 11, 0.35); }
        .badge-self { background-color: rgba(56, 189, 248, 0.14); color: var(--primary-color); border: 1px solid rgba(56, 189, 248, 0.35); }
        .tags-cell { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
        .notices-section { display: flex; flex-direction: column; gap: 12px; margin-bottom: 24px; }
        .notice-box {
            border-radius: 8px;
            padding: 14px 16px;
            border: 1px solid var(--border-color);
            font-size: 0.9rem;
        }
        .notice-warning {
            background-color: rgba(245, 158, 11, 0.10);
            border-color: rgba(245, 158, 11, 0.38);
        }
        .notice-info {
            background-color: rgba(56, 189, 248, 0.08);
            border-color: rgba(56, 189, 248, 0.35);
        }
        .notice-title { font-weight: 700; margin-bottom: 4px; color: var(--text-primary); display: flex; align-items: center; gap: 8px; }
        .notice-warning .notice-title { color: var(--badge-warn); }
        .notice-info .notice-title { color: var(--primary-color); }
        .notice-msg { color: var(--text-secondary); font-size: 0.86rem; line-height: 1.45; }
        .cycle-pills { display: flex; flex-wrap: wrap; gap: 8px; margin-top: 10px; }
        .cycle-pill {
            display: inline-flex;
            align-items: center;
            gap: 6px;
            padding: 4px 10px;
            border-radius: 6px;
            font-family: 'Cascadia Code', Consolas, monospace;
            font-size: 0.82rem;
            font-weight: 600;
            background-color: var(--surface-color);
            border: 1px solid var(--border-color);
            color: var(--text-primary);
        }
        .cycle-arrow { color: var(--badge-warn); font-weight: 700; }
        .table-name { font-family: 'Cascadia Code', Consolas, monospace; font-weight: 600; font-size: 0.92rem; }
        .th-rows { text-align: right; white-space: nowrap; }
        .rows-count { font-variant-numeric: tabular-nums; font-weight: 600; white-space: nowrap; }
        @media print {
            body { background: #ffffff !important; color: #000000 !important; padding: 0; }
            .header-right { display: none !important; }
            .card, .table-container, .notice-box { border: 1px solid #ccc !important; box-shadow: none !important; }
            th { background-color: #f1f5f9 !important; }
        }
        ");
        sb.AppendLine("    </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("    <div class=\"container\">");
        sb.AppendLine("        <div class=\"header\">");
        sb.AppendLine("            <div>");
        sb.AppendLine($"                <h1>Table Cleanup Sequence Report</h1>");
        sb.AppendLine($"                <div class=\"meta\"><span class=\"meta-db\" title=\"{dbTooltip}\">Database: <strong>{EscapeHtml(dbName)}</strong></span> &bull; Generated On: {plan.GeneratedAt:MMMM dd, yyyy HH:mm}</div>");
        sb.AppendLine("            </div>");
        sb.AppendLine("            <div class=\"header-right\">");
        sb.AppendLine("                <button type=\"button\" class=\"btn-theme-toggle\" id=\"btnThemeToggle\" onclick=\"toggleTheme()\" title=\"Switch to Light mode\">");
        sb.AppendLine("                    <svg id=\"themeIconSun\" width=\"14\" height=\"14\" viewBox=\"0 0 16 16\" fill=\"currentColor\"><path d=\"M8 11a3 3 0 1 1 0-6 3 3 0 0 1 0 6zm0 1a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM8 0a.5.5 0 0 1 .5.5v2a.5.5 0 0 1-1 0v-2A.5.5 0 0 1 8 0zm0 13a.5.5 0 0 1 .5.5v2a.5.5 0 0 1-1 0v-2A.5.5 0 0 1 8 13zm8-5a.5.5 0 0 1-.5.5h-2a.5.5 0 0 1 0-1h2a.5.5 0 0 1 .5.5zM3 8a.5.5 0 0 1-.5.5h-2a.5.5 0 0 1 0-1h2A.5.5 0 0 1 3 8zm10.657-5.657a.5.5 0 0 1 0 .707l-1.414 1.415a.5.5 0 1 1-.707-.708l1.414-1.414a.5.5 0 0 1 .707 0zm-9.193 9.193a.5.5 0 0 1 0 .707L3.05 13.657a.5.5 0 0 1-.707-.707l1.414-1.414a.5.5 0 0 1 .707 0zm9.193 2.121a.5.5 0 0 1-.707 0l-1.414-1.414a.5.5 0 0 1 .707-.707l1.414 1.414a.5.5 0 0 1 0 .707zM4.464 4.465a.5.5 0 0 1-.707 0L2.343 3.05a.5.5 0 1 1 .707-.707l1.414 1.414a.5.5 0 0 1 0 .708z\"/></svg>");
        sb.AppendLine("                    <svg id=\"themeIconMoon\" width=\"14\" height=\"14\" viewBox=\"0 0 16 16\" fill=\"currentColor\" style=\"display: none;\"><path d=\"M6 .278a.768.768 0 0 1 .08.858 7.208 7.208 0 0 0-.878 3.46c0 4.021 3.278 7.277 7.318 7.277.527 0 1.04-.055 1.533-.16a.787.787 0 0 1 .81.316.733.733 0 0 1-.031.893A8.349 8.349 0 0 1 8.344 16C3.734 16 0 12.286 0 7.71 0 4.266 2.114 1.312 5.124.06A.752.752 0 0 1 6 .278zM4.858 1.311A7.269 7.269 0 0 0 1.02 7.71c0 4.02 3.279 7.276 7.319 7.276a7.316 7.316 0 0 0 5.205-2.162c-.337.042-.68.063-1.029.063-4.61 0-8.343-3.714-8.343-8.29 0-1.167.242-2.278.686-3.286z\"/></svg>");
        sb.AppendLine("                </button>");
        sb.AppendLine("                <span style=\"color: var(--border-color); margin: 0 4px; font-weight: 300;\">|</span>");
        sb.AppendLine("                <span class=\"header-credit-text\">Generated by</span>");
        sb.AppendLine("                <a href=\"https://apps.microsoft.com/store/detail/9NF6M6NT09BM?cid=DevShareMCLPCS\" target=\"_blank\" rel=\"noopener noreferrer\" class=\"header-credit-link\" title=\"Open ExploreDB on Microsoft Store\">");
        sb.AppendLine("                    <span>ExploreDB</span>");
        sb.AppendLine("                    <svg width=\"11\" height=\"11\" viewBox=\"0 0 16 16\" fill=\"currentColor\"><path fill-rule=\"evenodd\" d=\"M8.636 3.5a.5.5 0 0 0-.5-.5H1.5A1.5 1.5 0 0 0 0 4.5v10A1.5 1.5 0 0 0 1.5 16h10a1.5 1.5 0 0 0 1.5-1.5V7.864a.5.5 0 0 0-1 0V14.5a.5.5 0 0 1-.5.5h-10a.5.5 0 0 1-.5-.5v-10a.5.5 0 0 1 .5-.5h6.636a.5.5 0 0 0 .5-.5z\"/><path fill-rule=\"evenodd\" d=\"M16 .5a.5.5 0 0 0-.5-.5h-5a.5.5 0 0 0 0 1h3.793L6.146 9.146a.5.5 0 1 0 .708.708L15 1.707V5.5a.5.5 0 0 0 1 0v-5z\"/></svg>");
        sb.AppendLine("                </a>");
        sb.AppendLine("            </div>");
        sb.AppendLine("        </div>");

        sb.AppendLine("        <div class=\"cards-grid\">");
        sb.AppendLine("            <div class=\"card\">");
        sb.AppendLine("                <div class=\"title\">Total Tables</div>");
        sb.AppendLine($"                <div class=\"value\">{plan.TotalTables}</div>");
        sb.AppendLine("            </div>");
        sb.AppendLine("            <div class=\"card\">");
        sb.AppendLine("                <div class=\"title\">Estimated Rows to Wipe</div>");
        sb.AppendLine($"                <div class=\"value\">{plan.TotalEstimatedRows:N0}</div>");
        sb.AppendLine("            </div>");
        sb.AppendLine("            <div class=\"card\">");
        sb.AppendLine("                <div class=\"title\">Execution Strategy</div>");
        sb.AppendLine($"                <div class=\"value\" style=\"font-size: 1rem; margin-top: 8px;\">{strategyText}</div>");
        sb.AppendLine("            </div>");
        sb.AppendLine("            <div class=\"card\">");
        sb.AppendLine("                <div class=\"title\">Identities & Cycles</div>");
        sb.AppendLine($"                <div class=\"value\" style=\"font-size: 1rem; margin-top: 8px;\">");
        sb.AppendLine($"                    Reseed: {(plan.ReseedIdentities ? "Yes" : "No")}<br>");
        sb.AppendLine($"                    Cycles: {(plan.HasCycles ? "<span style='color: var(--badge-warn)'>Detected</span>" : "None")}");
        sb.AppendLine("                </div>");
        sb.AppendLine("            </div>");
        sb.AppendLine("        </div>");

        var notices = plan.Notices.Count > 0 ? plan.Notices : BuildPlanNotices(plan);
        if (notices.Count > 0)
        {
            sb.AppendLine("        <div class=\"notices-section\">");
            foreach (var notice in notices)
            {
                var boxClass = string.Equals(notice.Severity, "warning", StringComparison.OrdinalIgnoreCase)
                    ? "notice-warning"
                    : "notice-info";
                var iconChar = string.Equals(notice.Severity, "warning", StringComparison.OrdinalIgnoreCase)
                    ? "&#9888;"
                    : "&#9432;";

                sb.AppendLine($"            <div class=\"notice-box {boxClass}\">");
                sb.AppendLine($"                <div class=\"notice-title\"><span>{iconChar}</span><span>{EscapeHtml(notice.Title)}</span></div>");
                sb.AppendLine($"                <div class=\"notice-msg\">{EscapeHtml(notice.Message)}</div>");

                bool isCycleNotice = string.Equals(notice.Title, "Circular Foreign Key Loop Detected", StringComparison.OrdinalIgnoreCase);
                if (isCycleNotice && plan.CycleLoops.Count > 0)
                {
                    sb.AppendLine("                <div class=\"cycle-pills\">");
                    foreach (var loop in plan.CycleLoops)
                    {
                        var names = loop.Tables.Select(FormatDisplayName).ToList();
                        sb.Append("                    <span class=\"cycle-pill\">");
                        if (loop.IsMutual && names.Count == 2)
                        {
                            sb.Append($"{EscapeHtml(names[0])}<span class=\"cycle-arrow\">&harr;</span>{EscapeHtml(names[1])}");
                        }
                        else if (names.Count > 0)
                        {
                            for (int idx = 0; idx < names.Count; idx++)
                            {
                                sb.Append(EscapeHtml(names[idx]));
                                sb.Append("<span class=\"cycle-arrow\">&rarr;</span>");
                            }
                            sb.Append(EscapeHtml(names[0]));
                        }
                        sb.AppendLine("</span>");
                    }
                    sb.AppendLine("                </div>");
                }
                else if (notice.Items.Count > 0)
                {
                    sb.AppendLine("                <div class=\"cycle-pills\">");
                    foreach (var item in notice.Items)
                    {
                        sb.AppendLine($"                    <span class=\"cycle-pill\">{EscapeHtml(item)}</span>");
                    }
                    sb.AppendLine("                </div>");
                }

                sb.AppendLine("            </div>");
            }
            sb.AppendLine("        </div>");
        }

        sb.AppendLine("        <div class=\"table-container\">");
        sb.AppendLine("            <table>");
        sb.AppendLine("                <thead>");
        sb.AppendLine("                    <tr>");
        sb.AppendLine("                        <th style=\"width: 50px;\">#</th>");
        sb.AppendLine("                        <th>Table Name</th>");
        sb.AppendLine("                        <th>Tags</th>");
        sb.AppendLine("                        <th class=\"th-rows\" style=\"text-align: right; white-space: nowrap;\">Est. Rows</th>");
        sb.AppendLine("                        <th>Depends On</th>");
        sb.AppendLine("                        <th>Referenced By</th>");
        sb.AppendLine("                        <th>Dependency Details</th>");
        sb.AppendLine("                    </tr>");
        sb.AppendLine("                </thead>");
        sb.AppendLine("                <tbody>");

        foreach (var step in plan.Steps)
        {
            var tagsHtml = new StringBuilder();
            if (step.IsInCycle)
            {
                tagsHtml.Append("<span class=\"badge badge-cycle\">Circular FK</span>");
            }
            if (step.HasSelfReference)
            {
                tagsHtml.Append("<span class=\"badge badge-self\">Self-Ref</span>");
            }
            if (step.IsAutoSelected)
            {
                tagsHtml.Append("<span class=\"badge badge-auto\">Auto-included</span>");
            }
            if (step.DependentChildrenCount > 0)
            {
                var childLabel = step.DependentChildrenCount == 1 ? "1 Child" : $"{step.DependentChildrenCount} Children";
                tagsHtml.Append($"<span class=\"badge badge-child\">{childLabel}</span>");
            }
            if (tagsHtml.Length == 0)
            {
                tagsHtml.Append("<span style=\"color: var(--text-secondary); opacity: 0.5;\">&mdash;</span>");
            }

            var dependsOnHtml = step.DependsOn.Count > 0
                ? string.Join(", ", step.DependsOn.Select(d => $"<span style=\"font-family: monospace; font-size: 0.85rem;\">{EscapeHtml(d)}</span>"))
                : "<span style=\"color: var(--text-secondary); opacity: 0.6;\">None</span>";

            var refByHtml = step.ReferencedBy.Count > 0
                ? string.Join(", ", step.ReferencedBy.Select(r => $"<span style=\"font-family: monospace; font-size: 0.85rem;\">{EscapeHtml(r)}</span>"))
                : "<span style=\"color: var(--text-secondary); opacity: 0.6;\">None</span>";

            sb.AppendLine("                    <tr>");
            sb.AppendLine($"                        <td><strong>{step.StepNumber}</strong></td>");
            sb.AppendLine($"                        <td class=\"table-name\">{EscapeHtml(step.FullName)}</td>");
            sb.AppendLine($"                        <td><div class=\"tags-cell\">{tagsHtml}</div></td>");
            sb.AppendLine($"                        <td style=\"text-align: right; white-space: nowrap;\" class=\"rows-count\">{step.EstimatedRows:N0}</td>");
            sb.AppendLine($"                        <td style=\"font-size: 0.85rem;\">{dependsOnHtml}</td>");
            sb.AppendLine($"                        <td style=\"font-size: 0.85rem;\">{refByHtml}</td>");
            sb.AppendLine($"                        <td style=\"color: var(--text-secondary); font-size: 0.85rem;\">{EscapeHtml(step.Explanation)}</td>");
            sb.AppendLine("                    </tr>");
        }

        sb.AppendLine("                </tbody>");
        sb.AppendLine("            </table>");
        sb.AppendLine("        </div>");

        sb.AppendLine("    </div>");
        sb.AppendLine("    <script>");
        sb.AppendLine("        let currentTheme = 'dark';");
        sb.AppendLine("        try {");
        sb.AppendLine("            const saved = localStorage.getItem('exploredb_report_theme');");
        sb.AppendLine("            if (saved === 'light' || saved === 'dark') {");
        sb.AppendLine("                currentTheme = saved;");
        sb.AppendLine("            }");
        sb.AppendLine("        } catch (e) {}");
        sb.AppendLine("");
        sb.AppendLine("        function applyTheme(theme) {");
        sb.AppendLine("            currentTheme = theme;");
        sb.AppendLine("            document.documentElement.setAttribute('data-theme', theme);");
        sb.AppendLine("            const sun = document.getElementById('themeIconSun');");
        sb.AppendLine("            const moon = document.getElementById('themeIconMoon');");
        sb.AppendLine("            const toggleBtn = document.getElementById('btnThemeToggle');");
        sb.AppendLine("            if (theme === 'light') {");
        sb.AppendLine("                if (sun) sun.style.display = 'none';");
        sb.AppendLine("                if (moon) moon.style.display = 'inline';");
        sb.AppendLine("                if (toggleBtn) toggleBtn.title = 'Switch to Dark mode';");
        sb.AppendLine("            } else {");
        sb.AppendLine("                if (sun) sun.style.display = 'inline';");
        sb.AppendLine("                if (moon) moon.style.display = 'none';");
        sb.AppendLine("                if (toggleBtn) toggleBtn.title = 'Switch to Light mode';");
        sb.AppendLine("            }");
        sb.AppendLine("            try {");
        sb.AppendLine("                localStorage.setItem('exploredb_report_theme', theme);");
        sb.AppendLine("            } catch (e) {}");
        sb.AppendLine("        }");
        sb.AppendLine("");
        sb.AppendLine("        function toggleTheme() {");
        sb.AppendLine("            applyTheme(currentTheme === 'light' ? 'dark' : 'light');");
        sb.AppendLine("        }");
        sb.AppendLine("");
        sb.AppendLine("        applyTheme(currentTheme);");
        sb.AppendLine("    </script>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static string EscapeCsv(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        bool needsQuotes = text.Contains(',') || text.Contains('"') || text.Contains('\n') || text.Contains('\r');
        if (needsQuotes)
        {
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        }
        return text;
    }

    private static string EscapeHtml(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return System.Net.WebUtility.HtmlEncode(text);
    }
}
