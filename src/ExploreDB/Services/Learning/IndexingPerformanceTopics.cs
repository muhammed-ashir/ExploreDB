using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class IndexingPerformanceTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "idx_anatomy",
                Title = "Clustered, Non-Clustered, Covering (INCLUDE) & Filtered Indexes",
                Category = "Indexing & Tuning",
                Icon = "bi-lightning",
                ColorClass = "text-primary",
                Summary = "Design high-impact B-tree indexes using equality-before-inequality key order, INCLUDE columns to eliminate Key Lookups, and Filtered Indexes for sparse subsets.",
                Keywords = new() { "Clustered Index", "Non-Clustered Index", "INCLUDE", "Covering Index", "Filtered Index", "Key Lookup", "B-tree", "Heap" },
                OverviewParagraphs = new()
                {
                    "A Clustered Index IS the table itself—stored sorted in a B-tree by the clustering key (only ONE per table; a table without one is a Heap). A Non-Clustered Index is a separate, smaller B-tree containing your chosen key columns plus a pointer back to the Clustered Index key (or RID on a Heap).",
                    "When a Non-Clustered Index matches your `WHERE` filter, SQL Server seeks to the matching entries. If your `SELECT` asks for extra columns NOT in that index, SQL Server must perform a **Key Lookup** back to the Clustered Index for every matching row! Adding those extra selected columns to `INCLUDE (...)` turns it into a **Covering Index** and removes the Key Lookup completely."
                },
                KeyTakeaways = new()
                {
                    "Key Column Order Rule: Put **Equality (`=`)** filter columns first, **Inequality (`>`, `<`, `BETWEEN`)** columns next, and **Sort (`ORDER BY`)** columns if compatible.",
                    "Put columns ONLY needed in `SELECT` (not searched/sorted) into `INCLUDE (...)` rather than the index key—this keeps the B-tree small and narrow.",
                    "Filtered Indexes (`WHERE Status = 'Pending'`) index only a tiny active subset of rows—minimal disk/write cost and blazing seeks.",
                    "Every extra index speeds up reads but slows down `INSERT`/`UPDATE`/`DELETE`—aim for fewer, well-designed covering indexes rather than one index per column."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Covering & Filtered Index Syntax",
                        Syntax = @"-- Query we want to make blazing fast:
-- SELECT OrderID, OrderTotal, ShippedDate
-- FROM dbo.Orders
-- WHERE CustomerID = @CustID AND OrderDate >= @FromDate;

-- Covering Non-Clustered Index:
-- 1) CustomerID (=) before OrderDate (>=)
-- 2) OrderTotal & ShippedDate in INCLUDE (OrderID comes free if it's the Clustered PK!)
CREATE NONCLUSTERED INDEX IX_Orders_CustomerID_OrderDate
ON dbo.Orders (CustomerID, OrderDate)
INCLUDE (OrderTotal, ShippedDate);

-- Filtered Index for sparse queue/pending rows:
CREATE NONCLUSTERED INDEX IX_Orders_PendingQueue
ON dbo.Orders (OrderDate)
INCLUDE (CustomerID, OrderTotal)
WHERE Status = 'Pending';",
                        Clauses = new()
                        {
                            new() { Clause = "Key Columns (...)", Description = "Sorted in B-tree order; supports seeking & sorting. Keep narrow and order Equality before Inequality." },
                            new() { Clause = "INCLUDE (...)", Description = "Stored only at the leaf level (not sorted); avoids Key Lookups without bloating upper B-tree pages." },
                            new() { Clause = "WHERE (Filtered Index)", Description = "Only rows matching the filter enter the index. Query WHERE clause must imply the same filter!" }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Inspecting Existing Indexes & Usage Stats on Your Database",
                        Kind = "Runnable Demo",
                        Description = "Run this DMV script against any connected SQL Server database in Query Runner to inspect index types, INCLUDE columns, and read vs. write counts.",
                        TabName = "Demo_InspectIndexes.sql",
                        Sql = @"SELECT TOP (25)
    OBJECT_SCHEMA_NAME(i.object_id) + '.' + OBJECT_NAME(i.object_id) AS TableName,
    i.name AS IndexName,
    i.type_desc AS IndexType,
    i.has_filter,
    i.filter_definition,
    COALESCE(us.user_seeks, 0)   AS UserSeeks,
    COALESCE(us.user_scans, 0)   AS UserScans,
    COALESCE(us.user_lookups, 0) AS UserLookups,
    COALESCE(us.user_updates, 0) AS UserUpdates
FROM sys.indexes AS i
LEFT JOIN sys.dm_db_index_usage_stats AS us
    ON us.object_id = i.object_id
   AND us.index_id  = i.index_id
   AND us.database_id = DB_ID()
WHERE OBJECTPROPERTY(i.object_id, 'IsUserTable') = 1
ORDER BY (COALESCE(us.user_seeks, 0) + COALESCE(us.user_scans, 0)) DESC;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Putting Inequality Column BEFORE Equality Column in Index Key",
                        Explanation = "If the index is `(OrderDate, CustomerID)`, seeking `OrderDate >= '2026-01-01'` scans ALL customers' orders since Jan 1 and checks `CustomerID` afterwards. Putting `CustomerID` first jumps straight to that customer's dates!",
                        AvoidSql = @"CREATE INDEX IX_BadOrder ON dbo.Orders (OrderDate, CustomerID);",
                        PreferSql = @"CREATE INDEX IX_GoodOrder ON dbo.Orders (CustomerID, OrderDate)
INCLUDE (OrderTotal);"
                    }
                },
                PerformanceNotes = new()
                {
                    "The Clustered Index key is silently appended to EVERY Non-Clustered Index on the table! Keep your Clustered Index narrow, unique, static, and ever-increasing (e.g., `INT`/`BIGINT IDENTITY`, not a random `UNIQUEIDENTIFIER` `NEWID()` which causes heavy fragmentation).",
                    "Note on Filtered Indexes: Queries using local variables or parameterized `WHERE Status = @Status` cannot use a filtered index unless `OPTION (RECOMPILE)` exposes the literal `'Pending'`."
                },
                ExploreDbTip = "Open ExploreDB's Table Explorer to inspect existing indexes, keys, and columns before creating new indexes—you may just need to add an `INCLUDE` column to an existing index instead of creating a duplicate.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Index keys: Equality (=) first, Inequality (<, >) second. Non-filter SELECT columns go in INCLUDE.",
                    QuickSyntax = @"CREATE NONCLUSTERED INDEX IX_Tbl_Eq_Range
ON dbo.Tbl (EqualityCol, RangeCol)
INCLUDE (SelectOnlyCol1, SelectOnlyCol2);",
                    DoRules = new()
                    {
                        "Use `INCLUDE` to eliminate expensive Key Lookups.",
                        "Use Filtered Indexes for statuses like `'Pending'` or `WHERE DeletedAt IS NULL`."
                    },
                    AvoidRules = new()
                    {
                        "Creating a separate single-column index for every column in the table.",
                        "Using random `NEWID()` GUIDs as a Clustered Primary Key (prefer `INT`/`BIGINT` or `NEWSEQUENTIALID()`)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "For `SELECT Total FROM Orders WHERE Status = 'Open' AND CreatedAt >= '2026-05-01'`, which Non-Clustered Index key order is optimal?",
                        Options = new()
                        {
                            "(CreatedAt, Status) INCLUDE (Total)",
                            "(Status, CreatedAt) INCLUDE (Total)",
                            "(Total, Status, CreatedAt)",
                            "(CreatedAt) INCLUDE (Status, Total)"
                        },
                        CorrectIndex = 1,
                        Explanation = "Equality predicates (`Status = 'Open'`) belong before inequality/range predicates (`CreatedAt >= ...`), with `Total` in `INCLUDE` so the query is fully covered."
                    }
                }
            },

            new LearningTopic
            {
                Id = "idx_exec_plans",
                Title = "Execution Plans: Scans, Seeks, Lookups & Memory Grants",
                Category = "Indexing & Tuning",
                Icon = "bi-activity",
                ColorClass = "text-success",
                Summary = "Read SQL Server query execution patterns right-to-left, diagnose Index Scans vs. Key Lookups vs. Spills, and pair findings with ExploreDB's Slow Query Analyzer.",
                Keywords = new() { "execution plan", "Index Seek", "Index Scan", "Key Lookup", "Hash Match", "Nested Loops", "Memory Grant", "Spill", "SET STATISTICS IO" },
                OverviewParagraphs = new()
                {
                    "SQL Server execution plans flow **right-to-left, top-to-bottom** (arrows show data flowing from child operators into parent operators). Arrow thickness represents row count, and warning triangles highlight spills to `tempdb`, implicit conversions, or missing join predicates.",
                    "When tuning a slow query, `SET STATISTICS IO, TIME ON;` in Query Runner is your fastest X-ray: focus on **logical reads** (8KB pages read from buffer pool/disk). Dropping logical reads almost always drops CPU and elapsed time."
                },
                KeyTakeaways = new()
                {
                    "**Index Seek**: Jumps directly down B-tree to matching rows (usually great!).",
                    "**Table / Index Scan**: Reads every page in the table/index (fine for tiny tables or reading most rows; bad on 10M-row selective lookups).",
                    "**Key Lookup**: Loops back to Clustered Index for missing columns—often flips to a full Scan past a small tipping point (~1% of rows).",
                    "**TempDB Spill (Sort/Hash Warning)**: Happens when estimated rows << actual rows (stale stats or non-SARGable expressions), causing an undersized memory grant that overflows to disk."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Instant Query Diagnostics in Query Runner",
                        Syntax = @"SET STATISTICS IO, TIME ON;

-- Run your query here, then inspect the Messages tab for:
-- Table 'Orders'. Scan count 1, logical reads 4520, ...
-- SQL Server Execution Times: CPU time = 47 ms, elapsed time = 52 ms.

SET STATISTICS IO, TIME OFF;",
                        Clauses = new()
                        {
                            new() { Clause = "logical reads", Description = "Most reliable tuning metric! Each unit = one 8KB page read from memory. Aim to minimize logical reads." },
                            new() { Clause = "Nested Loops vs Hash Match", Description = "Nested Loops excels for small outer sets + indexed inner seeks. Hash Match excels for large unsorted joins." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Benchmarking Queries with SET STATISTICS IO, TIME ON",
                        Kind = "Runnable Demo",
                        Description = "Run this in Query Runner and open the Messages tab to see real logical reads, CPU time, and elapsed time for two equivalent queries.",
                        TabName = "Demo_StatisticsIO.sql",
                        Sql = @"SET STATISTICS IO, TIME ON;

DROP TABLE IF EXISTS #BigDemo;
SELECT TOP (10000)
    ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS ID,
    ABS(CHECKSUM(NEWID())) % 100 AS CategoryID,
    REPLICATE('X', 80) AS Payload
INTO #BigDemo
FROM sys.all_objects a
CROSS JOIN sys.all_objects b;

CREATE CLUSTERED INDEX IX_BigDemo_ID ON #BigDemo (ID);

-- 1) No index on CategoryID -> Table/Clustered Index Scan
SELECT COUNT(*) AS MatchesBeforeIndex FROM #BigDemo WHERE CategoryID = 42;

-- 2) Add narrow Non-Clustered Index on CategoryID -> Index Seek
CREATE NONCLUSTERED INDEX IX_BigDemo_Cat ON #BigDemo (CategoryID);
SELECT COUNT(*) AS MatchesAfterIndex FROM #BigDemo WHERE CategoryID = 42;

DROP TABLE IF EXISTS #BigDemo;
SET STATISTICS IO, TIME OFF;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Tuning Based Only on 'Subtree Cost %' Instead of Actual Reads & Time",
                        Explanation = "Estimated subtree percentages can mislead when statistics are stale or scalar UDFs hide cost. Always check `logical reads`, actual vs. estimated rows, and elapsed ms.",
                        AvoidSql = @"-- Guessing why a query is slow without measuring I/O or plans
SELECT * FROM dbo.Orders WHERE CustomerID = 42;",
                        PreferSql = @"SET STATISTICS IO, TIME ON;
SELECT OrderID, OrderDate, OrderTotal
FROM dbo.Orders
WHERE CustomerID = 42;
SET STATISTICS IO, TIME OFF;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Wait for an **Estimated vs. Actual Rows** mismatch (e.g., estimated 1 row, actual 500,000 rows)—that usually points to outdated statistics (`UPDATE STATISTICS`), `@Table` variables, or non-SARGable predicates.",
                    "Stop writing `SELECT *` in production queries—requesting unused wide `NVARCHAR(MAX)` columns forces Key Lookups and inflates Sort/Hash memory grants."
                },
                ExploreDbTip = "Use ExploreDB's Slow Query Analyzer and Profiler to surface the highest-CPU, highest-read queries from your live SQL Server DMVs/XEvents without manual trace setup.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Measure logical reads with `SET STATISTICS IO, TIME ON`, eliminate unneeded Key Lookups/Scans, and investigate Estimated vs. Actual row gaps.",
                    QuickSyntax = @"SET STATISTICS IO, TIME ON;
-- Your query
SET STATISTICS IO, TIME OFF;",
                    DoRules = new()
                    {
                        "Watch `logical reads` before and after every optimization.",
                        "Select only the columns you actually need (no `SELECT *`).",
                        "Keep statistics fresh when large tables change >10–20%."
                    },
                    AvoidRules = new()
                    {
                        "Ignoring Sort/Hash Spill warnings or `CONVERT_IMPLICIT` warnings in plans."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "In `SET STATISTICS IO ON` output, which metric is the MOST consistent indicator of query work across repeated test runs (regardless of warm vs. cold disk cache)?",
                        Options = new() { "elapsed time (ms)", "physical reads", "logical reads", "read-ahead reads" },
                        CorrectIndex = 2,
                        Explanation = "`logical reads` counts total 8KB pages read from the buffer pool regardless of whether pages came from RAM or disk, making it repeatable and consistent."
                    }
                }
            }
        };
    }
}
