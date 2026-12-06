using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class QueryFoundationsTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "found_logical_order",
                Title = "Logical Query Processing Order",
                Category = "Query Foundations",
                Icon = "bi-list-ol",
                ColorClass = "text-primary",
                Summary = "Understand why SQL Server evaluates FROM and WHERE before SELECT, and how this explains alias errors, HAVING vs. WHERE, and window function placement.",
                Keywords = new() { "execution order", "logical processing", "alias", "SELECT", "FROM", "WHERE", "GROUP BY", "HAVING", "ORDER BY", "TOP", "OFFSET" },
                OverviewParagraphs = new()
                {
                    "Even though you write a SQL query starting with SELECT, SQL Server does NOT evaluate SELECT first. Instead, the query engine follows a strict logical processing sequence that transforms virtual tables from one phase to the next.",
                    "Understanding this logical order immediately demystifies the most common T-SQL errors: why you cannot reference a SELECT column alias inside WHERE, why HAVING runs after grouping, and why ORDER BY is the first clause that sees SELECT aliases (and the last phase before TOP/OFFSET)."
                },
                KeyTakeaways = new()
                {
                    "Written order: SELECT -> FROM -> WHERE -> GROUP BY -> HAVING -> ORDER BY.",
                    "Logical order: FROM -> ON -> JOIN -> WHERE -> GROUP BY -> HAVING -> SELECT (and window functions) -> DISTINCT -> ORDER BY -> TOP / OFFSET-FETCH.",
                    "Column aliases created in SELECT only become visible to ORDER BY—never to WHERE, GROUP BY, or HAVING.",
                    "Remember: logical order defines correctness and scoping, whereas the Query Optimizer is free to physically reorder operations (e.g., pushing filters down into index seeks) as long as the result is identical."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Logical Evaluation Pipeline",
                        Syntax = @"-- (5) SELECT   <expressions>, <window_functions>
-- (5b) DISTINCT
-- (1) FROM     <left_table>
-- (1b) <join_type> JOIN <right_table> ON <join_predicate>
-- (2) WHERE    <row_filter_predicate>
-- (3) GROUP BY <grouping_columns>
-- (4) HAVING   <group_filter_predicate>
-- (6) ORDER BY <sort_list>
-- (7) TOP (N) / OFFSET n ROWS FETCH NEXT m ROWS ONLY",
                        Clauses = new()
                        {
                            new() { Clause = "1. FROM & JOIN", Description = "Builds the initial working dataset by combining tables and evaluating ON predicates." },
                            new() { Clause = "2. WHERE", Description = "Filters individual rows before any grouping occurs. Rows failing WHERE never reach GROUP BY." },
                            new() { Clause = "3. GROUP BY", Description = "Collapses rows into one summary row per distinct grouping key." },
                            new() { Clause = "4. HAVING", Description = "Filters entire groups (e.g., HAVING COUNT(*) > 2) after aggregates are computed." },
                            new() { Clause = "5. SELECT & DISTINCT", Description = "Evaluates expressions, window functions (OVER), and aliases; DISTINCT removes duplicate output rows." },
                            new() { Clause = "6-7. ORDER BY & TOP/OFFSET", Description = "Sorts the final result set (making SELECT aliases visible) and slices the top/paged rows." }
                        }
                    }
                },
                SampleTables = new()
                {
                    new SampleTable
                    {
                        TableName = "Orders",
                        Caption = "Shared sample Orders table",
                        Columns = new() { "OrderID", "CustomerID", "Status", "OrderTotal" },
                        Rows = new()
                        {
                            new() { "101", "1", "Paid", "250.00" },
                            new() { "102", "1", "Paid", "150.00" },
                            new() { "103", "2", "Cancelled", "400.00" },
                            new() { "104", "2", "Paid", "90.00" },
                            new() { "105", "3", "Paid", "500.00" }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Tracing Each Phase on Customer Spend",
                        Kind = "Conceptual",
                        Description = "Find customers whose paid orders total at least 300, ordered from highest to lowest spend.",
                        Sql = @"SELECT
    o.CustomerID,
    COUNT(*)          AS PaidOrderCount,
    SUM(o.OrderTotal) AS TotalSpend
FROM dbo.Orders AS o
WHERE o.Status = 'Paid'
GROUP BY o.CustomerID
HAVING SUM(o.OrderTotal) >= 300
ORDER BY TotalSpend DESC;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "CustomerID", "PaidOrderCount", "TotalSpend" },
                            Rows = new()
                            {
                                new() { "3", "1", "500.00" },
                                new() { "1", "2", "400.00" }
                            }
                        },
                        Walkthrough = new()
                        {
                            "FROM reads all 5 rows from dbo.Orders.",
                            "WHERE drops OrderID 103 (Status = 'Cancelled'), leaving 4 Paid rows.",
                            "GROUP BY forms 3 groups: CustomerID 1 (2 rows), CustomerID 2 (1 row: 90.00), CustomerID 3 (1 row: 500.00).",
                            "HAVING drops CustomerID 2 because SUM(OrderTotal) is 90.00 (< 300).",
                            "SELECT computes PaidOrderCount and TotalSpend; ORDER BY sorts by the alias TotalSpend DESC."
                        }
                    },
                    new SqlExample
                    {
                        Title = "Runnable Self-Contained Logical Order Demo",
                        Kind = "Runnable Demo",
                        Description = "Run this directly in Query Runner—no existing tables required. Notice how CROSS APPLY can introduce a reusable expression earlier in the FROM phase if you want to avoid repeating logic in WHERE and SELECT.",
                        TabName = "Demo_LogicalOrder.sql",
                        Sql = @"WITH Orders AS (
    SELECT * FROM (VALUES
        (101, 1, 'Paid',      250.00),
        (102, 1, 'Paid',      150.00),
        (103, 2, 'Cancelled', 400.00),
        (104, 2, 'Paid',       90.00),
        (105, 3, 'Paid',      500.00)
    ) AS v(OrderID, CustomerID, Status, OrderTotal)
)
SELECT
    o.CustomerID,
    COUNT(*)          AS PaidOrderCount,
    SUM(o.OrderTotal) AS TotalSpend,
    calc.TaxEstimate
FROM Orders AS o
CROSS APPLY (SELECT CAST(SUM(o2.OrderTotal) * 0.10 AS DECIMAL(10,2)) AS TaxEstimate
             FROM Orders AS o2
             WHERE o2.CustomerID = o.CustomerID AND o2.Status = 'Paid') AS calc
WHERE o.Status = 'Paid'
GROUP BY o.CustomerID, calc.TaxEstimate
HAVING SUM(o.OrderTotal) >= 300
ORDER BY TotalSpend DESC;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "CustomerID", "PaidOrderCount", "TotalSpend", "TaxEstimate" },
                            Rows = new()
                            {
                                new() { "3", "1", "500.00", "50.00" },
                                new() { "1", "2", "400.00", "40.00" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Referencing a SELECT Alias in WHERE",
                        Explanation = "Because WHERE executes before SELECT, the alias NetAmount does not exist yet during WHERE evaluation (SQL Server throws Msg 207: Invalid column name).",
                        AvoidSql = @"SELECT
    OrderID,
    OrderTotal - Discount AS NetAmount
FROM dbo.Orders
WHERE NetAmount > 100;",
                        PreferSql = @"-- Option A: Repeat expression or wrap in CTE / Derived Table
WITH Computed AS (
    SELECT OrderID, OrderTotal - Discount AS NetAmount
    FROM dbo.Orders
)
SELECT OrderID, NetAmount
FROM Computed
WHERE NetAmount > 100;"
                    },
                    new PitfallComparison
                    {
                        Title = "Filtering Row-Level Predicates in HAVING Instead of WHERE",
                        Explanation = "Putting non-aggregate filters in HAVING forces SQL Server to group rows you didn't even need, wasting CPU and memory.",
                        AvoidSql = @"SELECT CustomerID, SUM(OrderTotal) AS Spend
FROM dbo.Orders
GROUP BY CustomerID
HAVING CustomerID = 1;",
                        PreferSql = @"SELECT CustomerID, SUM(OrderTotal) AS Spend
FROM dbo.Orders
WHERE CustomerID = 1
GROUP BY CustomerID;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Filtering early in WHERE enables index seeks and shrinks hash/sort memory grants in GROUP BY and ORDER BY.",
                    "Putting TOP without ORDER BY returns arbitrary rows depending on physical storage and parallelism.",
                    "Using CTEs or CROSS APPLY for computed expressions is purely logical; the optimizer inlines them without extra temp storage."
                },
                ExploreDbTip = "Run the demo in Query Runner and inspect the Messages / Execution Time badge. If a SELECT alias fails in WHERE, wrapping the base calculation in a CTE keeps your query both valid and DRY.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Write SELECT first, but think FROM -> WHERE -> GROUP BY -> HAVING -> SELECT -> ORDER BY -> TOP.",
                    QuickSyntax = @"SELECT col, COUNT(*) AS Cnt
FROM TableA
WHERE row_filter
GROUP BY col
HAVING group_filter
ORDER BY Cnt DESC;",
                    DoRules = new()
                    {
                        "Filter individual rows in WHERE before grouping.",
                        "Use CTEs or derived tables when filtering on computed SELECT expressions.",
                        "Always pair TOP or OFFSET/FETCH with a deterministic ORDER BY."
                    },
                    AvoidRules = new()
                    {
                        "Referencing SELECT aliases inside WHERE, GROUP BY, or HAVING.",
                        "Putting window functions (ROW_NUMBER, SUM() OVER) inside WHERE."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Which clause is the FIRST one in a standard SELECT query that can legally reference a column alias defined in the SELECT list?",
                        Options = new() { "WHERE", "GROUP BY", "HAVING", "ORDER BY" },
                        CorrectIndex = 3,
                        Explanation = "ORDER BY is evaluated after SELECT, so it is the first (and only standard) clause where SELECT column aliases are in scope."
                    },
                    new QuizQuestion
                    {
                        Question = "What happens if you write: SELECT CustomerID, ROW_NUMBER() OVER(ORDER BY OrderDate) AS rn FROM Orders WHERE rn = 1?",
                        Options = new()
                        {
                            "It returns the first order per customer.",
                            "It fails with 'Invalid column name rn' because WHERE runs before SELECT/window functions.",
                            "It returns all rows where OrderDate is minimum.",
                            "It silently ignores the WHERE filter."
                        },
                        CorrectIndex = 1,
                        Explanation = "Window functions are evaluated in the SELECT phase, after WHERE. Wrap the window query in a CTE and filter WHERE rn = 1 in the outer query."
                    }
                }
            },

            new LearningTopic
            {
                Id = "found_null_logic",
                Title = "NULL & Three-Valued Logic",
                Category = "Query Foundations",
                Icon = "bi-question-diamond",
                ColorClass = "text-warning",
                Summary = "Master TRUE/FALSE/UNKNOWN logic, IS NULL vs. = NULL, COALESCE vs. ISNULL differences, NULLIF, and the classic NOT IN NULL trap.",
                Keywords = new() { "NULL", "IS NULL", "IS NOT NULL", "COALESCE", "ISNULL", "NULLIF", "NOT IN", "NOT EXISTS", "three-valued logic" },
                OverviewParagraphs = new()
                {
                    "In SQL, NULL does not mean zero or an empty string—it means 'unknown' or 'missing'. Because of that, any comparison with NULL using =, <>, <, or > evaluates to UNKNOWN rather than TRUE or FALSE.",
                    "A WHERE clause only keeps rows where the predicate evaluates to TRUE. Rows evaluating to FALSE or UNKNOWN are discarded. This single rule explains why `WHERE ManagerID <> 5` silently hides rows where ManagerID is NULL, and why `NOT IN` returns zero rows whenever the subquery contains even a single NULL."
                },
                KeyTakeaways = new()
                {
                    "Always test for NULL with IS NULL or IS NOT NULL—never `= NULL` or `<> NULL`.",
                    "COALESCE is ANSI-standard, accepts 2+ arguments, and uses data-type precedence; ISNULL is T-SQL specific, takes 2 arguments, and forces the result type to the first argument's type.",
                    "NULLIF(a, b) returns NULL if a = b; otherwise it returns a—ideal for preventing divide-by-zero errors.",
                    "Prefer NOT EXISTS over NOT IN when checking for missing records in nullable columns."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Essential NULL Functions & Predicates",
                        Syntax = @"-- Checking NULL
WHERE Col IS NULL
WHERE Col IS NOT NULL

-- Replacing NULL
COALESCE(expr1, expr2, expr3)   -- Returns first non-NULL; ANSI standard
ISNULL(check_expr, replacement) -- T-SQL only; result takes type of check_expr

-- Turning specific values into NULL
NULLIF(expr1, expr2)            -- Returns NULL when expr1 = expr2",
                        Clauses = new()
                        {
                            new() { Clause = "COALESCE vs ISNULL truncation", Description = "ISNULL(ShortCode, 'VeryLongFallback') truncates 'VeryLongFallback' to ShortCode's length! COALESCE picks the highest-precedence/longest type." },
                            new() { Clause = "COUNT(*) vs COUNT(Col)", Description = "COUNT(*) counts every row including NULLs; COUNT(Col) ignores rows where Col IS NULL." }
                        }
                    }
                },
                SampleTables = new()
                {
                    new SampleTable
                    {
                        TableName = "Customers",
                        Columns = new() { "CustomerID", "Name", "Region" },
                        Rows = new()
                        {
                            new() { "1", "Alice", "West" },
                            new() { "2", "Bob", "NULL" },
                            new() { "3", "Carol", "East" }
                        }
                    },
                    new SampleTable
                    {
                        TableName = "Blacklist",
                        Columns = new() { "CustomerID", "Reason" },
                        Rows = new()
                        {
                            new() { "3", "Chargeback" },
                            new() { "NULL", "Pending Review" }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Safe Divide-by-Zero & Fallback Formatting",
                        Kind = "Conceptual",
                        Description = "Compute unit price safely when Quantity might be 0, and normalize missing regions.",
                        Sql = @"SELECT
    CustomerID,
    Name,
    COALESCE(Region, 'Unassigned') AS RegionLabel,
    TotalSpend / NULLIF(OrderCount, 0) AS AvgOrderValue
FROM dbo.CustomerStats;",
                        Walkthrough = new()
                        {
                            "COALESCE replaces NULL Region with 'Unassigned'.",
                            "When OrderCount = 0, NULLIF(0, 0) returns NULL, so TotalSpend / NULL evaluates to NULL instead of throwing a Divide by zero error."
                        }
                    },
                    new SqlExample
                    {
                        Title = "Runnable Demo: Why NOT IN Fails vs NOT EXISTS",
                        Kind = "Runnable Demo",
                        Description = "Run this script to see NOT IN return 0 rows while NOT EXISTS correctly returns Customers 1 and 2.",
                        TabName = "Demo_NullTrap.sql",
                        Sql = @"WITH Customers AS (
    SELECT * FROM (VALUES
        (1, 'Alice', 'West'),
        (2, 'Bob',   NULL),
        (3, 'Carol', 'East')
    ) AS c(CustomerID, Name, Region)
),
Blacklist AS (
    SELECT * FROM (VALUES
        (3,    'Chargeback'),
        (NULL, 'Pending Review')
    ) AS b(CustomerID, Reason)
)
-- 1) TRAP: Returns 0 rows because (1 <> 3 AND 1 <> NULL) is UNKNOWN!
SELECT 'NOT IN' AS Method, c.CustomerID, c.Name
FROM Customers AS c
WHERE c.CustomerID NOT IN (SELECT b.CustomerID FROM Blacklist AS b)

UNION ALL

-- 2) SAFE: NOT EXISTS checks row presence and handles NULLs properly
SELECT 'NOT EXISTS' AS Method, c.CustomerID, c.Name
FROM Customers AS c
WHERE NOT EXISTS (
    SELECT 1 FROM Blacklist AS b WHERE b.CustomerID = c.CustomerID
);",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "Method", "CustomerID", "Name" },
                            Rows = new()
                            {
                                new() { "NOT EXISTS", "1", "Alice" },
                                new() { "NOT EXISTS", "2", "Bob" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "ISNULL Truncation Trap",
                        Explanation = "ISNULL uses the exact data type and length of its first argument. If Flag is CHAR(1) and NULL, 'Unknown' gets silently truncated to 'U'.",
                        AvoidSql = @"DECLARE @Code CHAR(1) = NULL;
SELECT ISNULL(@Code, 'Unknown'); -- Returns 'U'!",
                        PreferSql = @"DECLARE @Code CHAR(1) = NULL;
SELECT COALESCE(@Code, 'Unknown'); -- Returns 'Unknown'"
                    },
                    new PitfallComparison
                    {
                        Title = "Using <> Without Accounting for NULLs",
                        Explanation = "Region <> 'West' evaluates to UNKNOWN for NULL rows, hiding Bob.",
                        AvoidSql = @"SELECT * FROM Customers WHERE Region <> 'West';",
                        PreferSql = @"SELECT * FROM Customers
WHERE Region <> 'West' OR Region IS NULL;"
                    }
                },
                PerformanceNotes = new()
                {
                    "COALESCE(a, b) is internally rewritten by SQL Server as CASE WHEN a IS NOT NULL THEN a ELSE b END, which evaluates `a` twice if `a` is a subquery! Use ISNULL for expensive single subqueries, or compute in a CTE/CROSS APPLY.",
                    "NOT EXISTS can leverage an Anti Semi Join in the execution plan and avoids extra NULL-checking spools that nullable NOT IN requires."
                },
                ExploreDbTip = "In ExploreDB's Table Explorer, check nullable columns before writing NOT IN or <> filters—nullable foreign keys are the #1 source of surprise empty results.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "NULL means unknown. Comparisons with NULL yield UNKNOWN, which WHERE rejects.",
                    QuickSyntax = @"WHERE Col IS NULL
COALESCE(a, b, 'Default')
Total / NULLIF(Qty, 0)
WHERE NOT EXISTS (SELECT 1 FROM B WHERE B.Id = A.Id)",
                    DoRules = new()
                    {
                        "Use IS NULL / IS NOT NULL for null checks.",
                        "Use NOT EXISTS instead of NOT IN on subqueries.",
                        "Use NULLIF(divisor, 0) to guard divisions."
                    },
                    AvoidRules = new()
                    {
                        "Writing `Col = NULL` or `Col <> NULL` (unless ANSI_NULLS is OFF, which is deprecated).",
                        "Passing a longer fallback string to ISNULL(short_col, long_text)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Given `DECLARE @x VARCHAR(2) = NULL; SELECT ISNULL(@x, 'NONE');`, what does SQL Server return?",
                        Options = new() { "NONE", "NO", "NULL", "Arithmetic overflow error" },
                        CorrectIndex = 1,
                        Explanation = "ISNULL takes the data type and length of the first argument (`VARCHAR(2)`), so `'NONE'` is silently truncated to `'NO'`."
                    },
                    new QuizQuestion
                    {
                        Question = "Why does `WHERE ID NOT IN (1, 2, NULL)` return 0 rows?",
                        Options = new()
                        {
                            "SQL Server forbids NULL inside IN lists.",
                            "`ID <> NULL` evaluates to UNKNOWN, making the entire AND chain UNKNOWN.",
                            "NOT IN requires an index.",
                            "It only fails if ID itself is NULL."
                        },
                        CorrectIndex = 1,
                        Explanation = "`x NOT IN (1, 2, NULL)` expands to `x <> 1 AND x <> 2 AND x <> NULL`. Since `x <> NULL` is UNKNOWN, `TRUE AND UNKNOWN` is UNKNOWN, and WHERE filters out UNKNOWN."
                    }
                }
            },

            new LearningTopic
            {
                Id = "found_sargability",
                Title = "SARGability & Index-Friendly Filters",
                Category = "Query Foundations",
                Icon = "bi-lightning-charge",
                ColorClass = "text-success",
                Summary = "Write Search ARGument-able (SARGable) predicates so SQL Server uses Index Seeks instead of full Table/Index Scans.",
                Keywords = new() { "SARGable", "Index Seek", "Index Scan", "YEAR", "DATEADD", "LIKE", "implicit conversion", "WHERE", "performance" },
                OverviewParagraphs = new()
                {
                    "SARGable stands for Search ARGument-able. A predicate in a WHERE, JOIN, or HAVING clause is SARGable when SQL Server can use an index B-tree to seek directly to matching rows instead of scanning every row in the table.",
                    "Whenever you wrap an indexed column in a function (like YEAR(OrderDate) = 2026), perform math on the column side, use a leading wildcard (LIKE '%smith'), or trigger an implicit type conversion, SQL Server loses the ability to seek on the index and must compute the expression for every single row."
                },
                KeyTakeaways = new()
                {
                    "Keep the indexed column naked (unmodified) on one side of the operator.",
                    "Replace YEAR(dt) = 2026 or CONVERT(DATE, dt) = '2026-05-01' with half-open ranges: `dt >= '2026-01-01' AND dt < '2027-01-01'`.",
                    "Avoid wrapping columns in ISNULL/COALESCE in WHERE clauses.",
                    "Match parameter/literal data types to the column type (VARCHAR vs NVARCHAR) to prevent implicit conversion scans."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "The Golden Rule: Isolate the Column",
                        Syntax = @"-- NON-SARGABLE (Forces Scan)
WHERE Function(IndexedCol) = @Value
WHERE IndexedCol + 10 > 100

-- SARGABLE (Allows Seek)
WHERE IndexedCol = ReverseFunction(@Value)
WHERE IndexedCol > 100 - 10",
                        Clauses = new()
                        {
                            new() { Clause = "Half-open date ranges", Description = "Use `>= Start AND < NextBoundary` instead of BETWEEN for DATETIME/DATETIME2 so timestamps at 23:59:59.997 aren't missed or double-counted." },
                            new() { Clause = "Prefix LIKE", Description = "`LIKE 'Ana%'` is SARGable (Seek). `LIKE '%Ana%'` is NOT SARGable (Scan)." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "SARGable Date Range Filtering",
                        Kind = "Runnable Demo",
                        Description = "Demonstrates the exact half-open interval pattern that captures all timestamps in May 2026 without wrapping OrderDate in YEAR()/MONTH().",
                        TabName = "Demo_SargableDates.sql",
                        Sql = @"WITH Orders AS (
    SELECT * FROM (VALUES
        (1, CAST('2026-04-30T23:59:59.997' AS DATETIME2), 120.00),
        (2, CAST('2026-05-01T00:00:00.000' AS DATETIME2),  85.00),
        (3, CAST('2026-05-31T23:59:59.999' AS DATETIME2), 210.00),
        (4, CAST('2026-06-01T00:00:00.000' AS DATETIME2), 300.00)
    ) AS v(OrderID, OrderDate, Total)
)
-- SARGable: Uses >= start of month and < start of next month
SELECT OrderID, OrderDate, Total
FROM Orders
WHERE OrderDate >= '2026-05-01'
  AND OrderDate <  '2026-06-01';",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "OrderID", "OrderDate", "Total" },
                            Rows = new()
                            {
                                new() { "2", "2026-05-01 00:00:00.000", "85.00" },
                                new() { "3", "2026-05-31 23:59:59.999", "210.00" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Wrapping Date Columns in YEAR() / MONTH()",
                        Explanation = "YEAR(OrderDate) = 2026 evaluates YEAR() for every row in the table, preventing an Index Seek on OrderDate.",
                        AvoidSql = @"SELECT OrderID, OrderTotal
FROM dbo.Orders
WHERE YEAR(OrderDate) = 2026 AND MONTH(OrderDate) = 5;",
                        PreferSql = @"SELECT OrderID, OrderTotal
FROM dbo.Orders
WHERE OrderDate >= '2026-05-01'
  AND OrderDate <  '2026-06-01';"
                    },
                    new PitfallComparison
                    {
                        Title = "Implicit VARCHAR -> NVARCHAR Conversion",
                        Explanation = "NVARCHAR has higher precedence than VARCHAR. Comparing a VARCHAR column to an NVARCHAR literal/parameter forces SQL Server to convert every row's column value to NVARCHAR.",
                        AvoidSql = @"-- OrderCode is VARCHAR(20), but N'...' is NVARCHAR
SELECT OrderID FROM dbo.Orders
WHERE OrderCode = N'ORD-9001';",
                        PreferSql = @"-- Match the column's exact type (VARCHAR)
SELECT OrderID FROM dbo.Orders
WHERE OrderCode = 'ORD-9001';"
                    },
                    new PitfallComparison
                    {
                        Title = "Wrapping Columns in ISNULL() in WHERE",
                        Explanation = "ISNULL(ShippedDate, '9999-12-31') makes ShippedDate non-SARGable.",
                        AvoidSql = @"SELECT OrderID FROM dbo.Orders
WHERE ISNULL(ShippedDate, '1900-01-01') >= '2026-01-01';",
                        PreferSql = @"SELECT OrderID FROM dbo.Orders
WHERE ShippedDate >= '2026-01-01';"
                    }
                },
                PerformanceNotes = new()
                {
                    "Switching a non-SARGable scan to a SARGable seek on a 10M-row table often drops logical reads from 100,000+ pages down to 3–4 pages.",
                    "If you genuinely need substring matching (`%term%`), consider Full-Text Search or trigrams rather than standard B-tree indexes.",
                    "If you must filter on a computed expression repeatedly (e.g., `RIGHT(Phone, 4)`), add a persisted computed column and index it."
                },
                ExploreDbTip = "Use ExploreDB's Slow Query Analyzer to spot queries doing high logical reads—check their WHERE clauses for functions on columns or mismatched N'...' string literals.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Leave indexed columns untouched on the left side of comparisons; push all transformations to the parameter/literal side.",
                    QuickSyntax = @"WHERE CreatedAt >= @StartDate AND CreatedAt < @EndDateExclusive
WHERE LastName LIKE 'Joh%'
WHERE (Status = @Status OR @Status IS NULL) OPTION (RECOMPILE)",
                    DoRules = new()
                    {
                        "Use `>=` and `<` boundaries for date/time ranges.",
                        "Match parameter types (`VARCHAR` vs `NVARCHAR`, `INT` vs `BIGINT`) to table columns.",
                        "Keep `LIKE` wildcards trailing (`'prefix%'`), not leading."
                    },
                    AvoidRules = new()
                    {
                        "Calling `YEAR()`, `CAST()`, `UPPER()`, or `ISNULL()` directly on an indexed column in WHERE.",
                        "Using `OR` across different columns when `UNION ALL` can seek each index independently."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Which predicate allows SQL Server to perform an Index Seek on an indexed `OrderDate` (`DATETIME2`) column?",
                        Options = new()
                        {
                            "WHERE CAST(OrderDate AS DATE) = '2026-05-10'",
                            "WHERE DATEDIFF(day, OrderDate, GETDATE()) <= 7",
                            "WHERE OrderDate >= DATEADD(day, -7, CAST(GETDATE() AS DATE))",
                            "WHERE CONVERT(VARCHAR(10), OrderDate, 120) = '2026-05-10'"
                        },
                        CorrectIndex = 2,
                        Explanation = "Option C keeps `OrderDate` naked on the left side and computes the threshold once on the right side, enabling an Index Seek."
                    },
                    new QuizQuestion
                    {
                        Question = "Why can `WHERE Email = N'a@b.com'` cause an Index Scan if `Email` is `VARCHAR(100)`?",
                        Options = new()
                        {
                            "Email addresses cannot be indexed.",
                            "NVARCHAR has higher precedence than VARCHAR, forcing an implicit CONVERT_IMPLICIT on every `Email` value.",
                            "N'...' disables SQL Server's optimizer.",
                            "VARCHAR columns only support LIKE."
                        },
                        CorrectIndex = 1,
                        Explanation = "Because NVARCHAR outranks VARCHAR in SQL Server type precedence, SQL Server converts the `Email` column to NVARCHAR row-by-row, preventing a clean seek."
                    }
                }
            }
        };
    }
}
