using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class StoredProcsDebuggingTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "debug_print",
                Title = "Debugging Stored Procedures: PRINT, NOWAIT, @@ROWCOUNT & SP Debugger",
                Category = "Stored Procedures",
                Icon = "bi-bug",
                ColorClass = "text-info",
                Summary = "Trace stored procedure execution accurately without buffered PRINT delays, avoid the @@ROWCOUNT reset trap, and leverage ExploreDB's SP Debugger.",
                Keywords = new() { "PRINT", "RAISERROR NOWAIT", "@@ROWCOUNT", "NOCOUNT", "debugging", "stored procedure", "SP Debugger" },
                OverviewParagraphs = new()
                {
                    "`PRINT` is the quickest way to trace variable states inside a T-SQL batch or stored procedure, but it has two notorious quirks: (1) SQL Server buffers `PRINT` output so messages may not appear until the procedure finishes (or buffer fills), and (2) `PRINT` concatenating a `NULL` variable silently prints NOTHING!",
                    "For real-time streaming messages during long-running loops, use `RAISERROR ('...', 0, 1) WITH NOWAIT;`. And whenever capturing `@@ROWCOUNT`, save it to a local variable IMMEDIATELY on the very next line—because even an `IF` or `PRINT` statement resets `@@ROWCOUNT`!"
                },
                KeyTakeaways = new()
                {
                    "Save `DECLARE @Rows INT = @@ROWCOUNT;` immediately after DML—any subsequent statement (even `PRINT` or `SET`) overwrites `@@ROWCOUNT`.",
                    "If `@Var` is `NULL`, `'Msg: ' + @Var` evaluates to `NULL` and prints nothing! Always wrap with `COALESCE(CAST(@Var AS NVARCHAR(50)), '<NULL>')` (or use `CONCAT`).",
                    "Use `RAISERROR ('Step 1 done', 0, 1) WITH NOWAIT;` for unbuffered real-time progress messages.",
                    "Put `SET NOCOUNT ON;` at the top of stored procedures to suppress noisy `(N rows affected)` messages and reduce network chatter."
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Safe Tracing with CONCAT, @@ROWCOUNT Capture & NOWAIT",
                        Kind = "Runnable Demo",
                        Description = "Run in Query Runner and check the Messages tab to see immediate output, safe NULL formatting, and captured row counts.",
                        TabName = "Demo_DebuggingPrint.sql",
                        Sql = @"SET NOCOUNT ON;

DROP TABLE IF EXISTS #WorkItems;
CREATE TABLE #WorkItems (ID INT PRIMARY KEY, Status VARCHAR(20));
INSERT INTO #WorkItems VALUES (1, 'Pending'), (2, 'Pending'), (3, 'Done');

DECLARE @TargetStatus VARCHAR(20) = NULL;
DECLARE @RowsAffected INT;

-- Safe against NULL: CONCAT converts NULL to '' instead of wiping out the whole string
PRINT CONCAT('TargetStatus = [', COALESCE(@TargetStatus, 'NULL'), ']');

-- Immediate unbuffered progress message (severity 0 = info, not an error)
RAISERROR('Updating pending items...', 0, 1) WITH NOWAIT;

UPDATE #WorkItems
SET Status = 'Processed'
WHERE Status = 'Pending';

-- Capture @@ROWCOUNT on the VERY NEXT LINE!
SET @RowsAffected = @@ROWCOUNT;

PRINT CONCAT('Rows updated: ', @RowsAffected);

SELECT * FROM #WorkItems;
DROP TABLE IF EXISTS #WorkItems;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Checking @@ROWCOUNT After PRINT or IF",
                        Explanation = "Every statement—including `PRINT` and `IF`—resets `@@ROWCOUNT`! Calling `PRINT` before checking `@@ROWCOUNT` makes `@@ROWCOUNT` equal 0.",
                        AvoidSql = @"UPDATE dbo.Orders SET Status = 'Shipped' WHERE OrderID = 101;
PRINT 'Update attempted';
IF @@ROWCOUNT = 0 -- BUG: PRINT reset @@ROWCOUNT to 0!
    PRINT 'No rows found!';",
                        PreferSql = @"DECLARE @Updated INT;
UPDATE dbo.Orders SET Status = 'Shipped' WHERE OrderID = 101;
SET @Updated = @@ROWCOUNT;

PRINT CONCAT('Rows updated: ', @Updated);
IF @Updated = 0
    PRINT 'No rows found!';"
                    }
                },
                PerformanceNotes = new()
                {
                    "`SET NOCOUNT ON;` inside triggers and stored procedures avoids sending `DONE_IN_PROC` rowcount packets for every internal statement.",
                    "Remove verbose loop `PRINT` statements before deploying high-frequency OLTP procedures to production."
                },
                ExploreDbTip = "Instead of scattering dozens of PRINTs, launch ExploreDB's SP Debugger from the Tools Hub to step through stored procedures, inspect variables, and view intermediate states directly.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Capture @@ROWCOUNT immediately, use CONCAT/COALESCE with PRINT, and use RAISERROR(..., 0, 1) WITH NOWAIT for live progress.",
                    QuickSyntax = @"SET NOCOUNT ON;
-- DML here
DECLARE @RC INT = @@ROWCOUNT;
RAISERROR('Processed %d rows', 0, 1, @RC) WITH NOWAIT;",
                    DoRules = new()
                    {
                        "Use `CONCAT(...)` or `COALESCE(...)` when printing nullable variables.",
                        "Capture `@@ROWCOUNT` and `@@ERROR` in a single `SELECT @rc = @@ROWCOUNT, @err = @@ERROR;` immediately after DML."
                    },
                    AvoidRules = new()
                    {
                        "Writing `'Value: ' + @NullableVar` in `PRINT` (silently prints blank if `@NullableVar` is NULL)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "An `UPDATE` modifies 5 rows, followed immediately by `PRINT 'Done';` and then `SELECT @@ROWCOUNT;`. What does `SELECT @@ROWCOUNT` return?",
                        Options = new() { "5", "1", "0", "NULL" },
                        CorrectIndex = 2,
                        Explanation = "Because `PRINT` executes right after the `UPDATE` and affects 0 rows, it resets `@@ROWCOUNT` to 0 before `SELECT @@ROWCOUNT` runs."
                    }
                }
            },

            new LearningTopic
            {
                Id = "sp_param_sniffing",
                Title = "Parameter Sniffing & Plan Stability",
                Category = "Stored Procedures",
                Icon = "bi-sliders",
                ColorClass = "text-warning",
                Summary = "Understand why a stored procedure can run in 10ms one day and time out the next—and how to fix skewed parameter plans cleanly.",
                Keywords = new() { "parameter sniffing", "RECOMPILE", "OPTIMIZE FOR", "plan cache", "skewed data", "local variable" },
                OverviewParagraphs = new()
                {
                    "When SQL Server compiles a stored procedure for the very first time, it 'sniffs' the parameter values passed in that first call and builds an execution plan tailored to those values, then caches that plan for future callers.",
                    "Parameter sniffing is usually a feature, NOT a bug! It only hurts when your data is heavily skewed: e.g., Customer A has 2 orders (optimizer picks Index Seek + Nested Loops) while Customer B has 2,000,000 orders (needs Hash/Merge Join + Scan). Whichever customer runs first locks the other into the wrong plan."
                },
                KeyTakeaways = new()
                {
                    "`OPTION (RECOMPILE)` compiles a fresh plan every execution using exact runtime parameter values—ideal for reporting procs or optional-filter search procs (`@Status IS NULL OR Status = @Status`), as long as execution frequency isn't thousands/sec.",
                    "`OPTION (OPTIMIZE FOR UNKNOWN)` or copying to local variables uses average density stats instead of the sniffed outlier—safe when most calls are uniform.",
                    "`OPTION (OPTIMIZE FOR (@CustomerID = 999))` pins compilation to a typical representative value.",
                    "SQL Server 2022 introduces Parameter Sensitive Plan (PSP) Optimization, caching up to 3 plans for skewed predicates."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Common Mitigation Hints",
                        Syntax = @"-- 1) Best for dynamic/optional search filters & low-to-medium frequency reports:
SELECT OrderID, OrderTotal
FROM dbo.Orders
WHERE (@CustomerID IS NULL OR CustomerID = @CustomerID)
  AND (@Status IS NULL OR Status = @Status)
OPTION (RECOMPILE);

-- 2) Best for high-frequency OLTP when you just want an average-distribution plan:
SELECT OrderID, OrderTotal
FROM dbo.Orders
WHERE CustomerID = @CustomerID
OPTION (OPTIMIZE FOR UNKNOWN);",
                        Clauses = new()
                        {
                            new() { Clause = "OPTION (RECOMPILE)", Description = "Recompiles just that single statement using actual runtime values; allows SARGable simplification of `@Param IS NULL` patterns." },
                            new() { Clause = "Dynamic SQL (sp_executesql)", Description = "For multi-optional search procs called 1000x/sec, building only the active predicates via `sp_executesql` caches clean optimal plans per combination." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Demonstrating Skewed Distribution & RECOMPILE Search Pattern",
                        Kind = "Conceptual",
                        Description = "A classic search stored procedure with optional filters. Without OPTION (RECOMPILE), SQL Server cannot simplify `(@Status IS NULL OR Status = @Status)` into a clean Index Seek.",
                        Sql = @"CREATE OR ALTER PROCEDURE dbo.usp_SearchOrders
    @CustomerID INT = NULL,
    @MinTotal   DECIMAL(10,2) = NULL,
    @Status     VARCHAR(20) = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SELECT OrderID, CustomerID, OrderDate, OrderTotal, Status
    FROM dbo.Orders
    WHERE (@CustomerID IS NULL OR CustomerID = @CustomerID)
      AND (@MinTotal   IS NULL OR OrderTotal >= @MinTotal)
      AND (@Status     IS NULL OR Status = @Status)
    OPTION (RECOMPILE);
END;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Masking Parameters with Local Variables Everywhere by Habit",
                        Explanation = "Assigning `@LocalID = @ParamID` blinds the optimizer to the actual value, forcing average-density estimates (which can hurt fast outlier lookups).",
                        AvoidSql = @"CREATE PROCEDURE dbo.usp_GetCustomerOrders @CustomerID INT
AS
BEGIN
    DECLARE @LocalCustomerID INT = @CustomerID; -- Blinds optimizer!
    SELECT * FROM dbo.Orders WHERE CustomerID = @LocalCustomerID;
END;",
                        PreferSql = @"CREATE PROCEDURE dbo.usp_GetCustomerOrders @CustomerID INT
AS
BEGIN
    -- Keep parameter direct unless proven skewed; use explicit hints if needed:
    SELECT * FROM dbo.Orders
    WHERE CustomerID = @CustomerID;
    -- OPTION (OPTIMIZE FOR UNKNOWN) -- explicit & self-documenting if skewed
END;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Never slap `WITH RECOMPILE` at the stored procedure header—it recompiles EVERY statement in the proc. Put `OPTION (RECOMPILE)` only on the specific statement suffering from skew.",
                    "If a high-concurrency proc (>500 calls/sec) needs different plans for small vs. large customers, consider branching (`IF @IsBigCustomer EXEC usp_Orders_Big ELSE EXEC usp_Orders_Small`)."
                },
                ExploreDbTip = "Use ExploreDB's Profiler and Slow Query Analyzer to spot queries whose actual duration varies wildly between runs despite identical SQL text—that's the classic fingerprint of parameter sniffing.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Parameter sniffing is normal caching; fix skew with statement-level OPTION (RECOMPILE), OPTIMIZE FOR UNKNOWN, or sp_executesql.",
                    QuickSyntax = @"WHERE (@Filter IS NULL OR Col = @Filter)
OPTION (RECOMPILE);",
                    DoRules = new()
                    {
                        "Use statement-level `OPTION (RECOMPILE)` for catch-all optional filter queries.",
                        "Branch or use `OPTIMIZE FOR` when one outlier parameter ruins the plan for everyone else."
                    },
                    AvoidRules = new()
                    {
                        "Using `CREATE PROCEDURE ... WITH RECOMPILE` at the proc level.",
                        "Blindly copying all parameters to local variables without checking plan impact."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "You have a reporting stored procedure called 10 times a minute with 6 optional parameters (`@P1 IS NULL OR Col1 = @P1 ...`). Which approach gives the best plan per call without excessive CPU overhead?",
                        Options = new()
                        {
                            "Add WITH (NOLOCK) to all tables",
                            "Add OPTION (RECOMPILE) to the SELECT statement",
                            "Copy all 6 parameters into local DECLARE variables",
                            "Add OPTION (MAXDOP 1)"
                        },
                        CorrectIndex = 1,
                        Explanation = "At 10 calls/minute, statement-level `OPTION (RECOMPILE)` has negligible CPU cost and lets SQL Server eliminate the `IS NULL` branches and seek on whichever parameters were actually supplied."
                    }
                }
            },

            new LearningTopic
            {
                Id = "sp_udf_vs_itvf",
                Title = "Scalar UDFs vs. Inline Table-Valued Functions (iTVFs)",
                Category = "Stored Procedures",
                Icon = "bi-speedometer2",
                ColorClass = "text-danger",
                Summary = "Learn why traditional Scalar UDFs and Multi-Statement TVFs destroy query performance (RBAR) and how Inline TVFs unlock full parallelism and index seeks.",
                Keywords = new() { "UDF", "scalar function", "iTVF", "inline table-valued function", "RBAR", "parallelism", "APPLY" },
                OverviewParagraphs = new()
                {
                    "T-SQL Scalar User-Defined Functions (`RETURNS INT BEGIN ... RETURN @x END`) look harmless and modular, but in SQL Server (especially pre-2019 or when UDF Inlining cannot apply), a scalar UDF runs Row-By-Agonizing-Row (RBAR): if your query returns 500,000 rows, the function executes 500,000 separate times, suppresses parallelism across the entire query, and hides its real I/O cost from execution plans!",
                    "An Inline Table-Valued Function (`RETURNS TABLE AS RETURN (SELECT ...)`) has NO `BEGIN...END` body—it acts like a parameterized view. SQL Server expands its SQL directly into the caller's execution plan, preserving Index Seeks, accurate row estimates, and parallelism."
                },
                KeyTakeaways = new()
                {
                    "Scalar UDFs = hidden RBAR loops, killed parallelism, and inaccurate cost estimates (even SQL 2019+ Scalar UDF Inlining skips many functions with loops/variables/GETDATE).",
                    "Multi-Statement TVFs (`RETURNS @tbl TABLE (...) BEGIN ...`) also hide row counts and block inlining.",
                    "Inline TVFs (`RETURNS TABLE AS RETURN (SELECT ...)`) have zero function-call overhead and compose cleanly with `CROSS APPLY`."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Convert Scalar UDF -> Inline Table-Valued Function (iTVF)",
                        Syntax = @"-- Inline TVF: No BEGIN/END, single RETURN (SELECT ...)
CREATE OR ALTER FUNCTION dbo.fn_GetCustomerOrderTotal (@CustomerID INT)
RETURNS TABLE
AS
RETURN (
    SELECT COALESCE(SUM(o.OrderTotal), 0) AS TotalSpend
    FROM dbo.Orders AS o
    WHERE o.CustomerID = @CustomerID
      AND o.Status = 'Paid'
);

-- Call via CROSS APPLY: expands inline into a fast Hash/Nested Loop join!
SELECT c.CustomerID, c.Name, t.TotalSpend
FROM dbo.Customers AS c
CROSS APPLY dbo.fn_GetCustomerOrderTotal(c.CustomerID) AS t;",
                        Clauses = new()
                        {
                            new() { Clause = "RETURNS TABLE AS RETURN (...)", Description = "The exact signature that makes a TVF 'Inline' (optimizable like a view)." },
                            new() { Clause = "CROSS APPLY", Description = "Calls the iTVF per row; if the iTVF always aggregates to 1 row, CROSS APPLY keeps all outer rows." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Simulating Inline Expansion vs Scalar Logic",
                        Kind = "Runnable Demo",
                        Description = "Demonstrates the exact inline APPLY pattern (using a CTE in place of the dbo function so it runs anywhere without CREATE FUNCTION permissions).",
                        TabName = "Demo_InlineTvfPattern.sql",
                        Sql = @"WITH Customers AS (
    SELECT * FROM (VALUES (1, 'Alice'), (2, 'Bob'), (3, 'Carol')) AS c(CustomerID, Name)
),
Orders AS (
    SELECT * FROM (VALUES
        (101, 1, 'Paid', 250.00),
        (102, 1, 'Paid', 150.00),
        (103, 2, 'Cancelled', 400.00)
    ) AS o(OrderID, CustomerID, Status, OrderTotal)
)
-- Equivalent to CROSS APPLY dbo.fn_GetCustomerOrderTotal(c.CustomerID)
SELECT
    c.CustomerID,
    c.Name,
    stats.PaidCount,
    stats.TotalSpend
FROM Customers AS c
CROSS APPLY (
    SELECT
        COUNT(*) AS PaidCount,
        COALESCE(SUM(o.OrderTotal), 0.00) AS TotalSpend
    FROM Orders AS o
    WHERE o.CustomerID = c.CustomerID
      AND o.Status = 'Paid'
) AS stats
ORDER BY c.CustomerID;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "CustomerID", "Name", "PaidCount", "TotalSpend" },
                            Rows = new()
                            {
                                new() { "1", "Alice", "2", "400.00" },
                                new() { "2", "Bob", "0", "0.00" },
                                new() { "3", "Carol", "0", "0.00" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Calling a Scalar UDF in SELECT or WHERE",
                        Explanation = "Calling a scalar UDF inside WHERE forces row-by-row execution AND makes the predicate non-SARGable.",
                        AvoidSql = @"SELECT c.Name, dbo.ufn_GetTotalSpend(c.CustomerID) AS Spend
FROM dbo.Customers c
WHERE dbo.ufn_GetTotalSpend(c.CustomerID) > 500;",
                        PreferSql = @"SELECT c.Name, s.TotalSpend AS Spend
FROM dbo.Customers c
CROSS APPLY dbo.fn_GetCustomerOrderTotal(c.CustomerID) s
WHERE s.TotalSpend > 500;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Converting a single scalar UDF into an iTVF + `CROSS APPLY` frequently speeds up batch queries by 10x–100x and re-enables parallel execution.",
                    "If you do create a scalar UDF on SQL Server 2019+, check `sys.sql_modules.is_inlineable` to see whether SQL Server can inline it."
                },
                ExploreDbTip = "Browse ExploreDB's Function Explorer to audit existing Scalar Functions (`FN`) vs. Inline Table-Valued Functions (`IF`) in your database.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Avoid Scalar UDFs & Multi-Statement TVFs in data queries; write Inline TVFs (`RETURNS TABLE AS RETURN (...)`) + `CROSS APPLY`.",
                    QuickSyntax = @"CREATE FUNCTION dbo.fn_Name(@Id INT)
RETURNS TABLE AS RETURN (SELECT ... WHERE Id = @Id);",
                    DoRules = new()
                    {
                        "Use Inline TVFs for reusable parameterized SQL logic.",
                        "Audit `WHERE` clauses for scalar UDFs that silently kill index seeks."
                    },
                    AvoidRules = new()
                    {
                        "`RETURNS @TableVar TABLE (...) BEGIN ... RETURN END` (Multi-Statement TVFs) on large datasets."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "What syntax defines an Inline Table-Valued Function (iTVF) that SQL Server's optimizer can inline like a view?",
                        Options = new()
                        {
                            "RETURNS @T TABLE (...) BEGIN INSERT INTO @T ... RETURN END",
                            "RETURNS TABLE AS RETURN (SELECT ...)",
                            "RETURNS INT WITH INLINE AS BEGIN RETURN ... END",
                            "RETURNS CURSOR AS SELECT ..."
                        },
                        CorrectIndex = 1,
                        Explanation = "An Inline TVF uses `RETURNS TABLE AS RETURN (SELECT ...)` with a single query and no `BEGIN...END` block or `@table` variable."
                    }
                }
            }
        };
    }
}
