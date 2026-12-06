using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class CtesTempTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "adv_cte",
                Title = "Common Table Expressions (CTEs) & Recursive CTEs",
                Category = "CTEs & Temp Objects",
                Icon = "bi-diagram-2",
                ColorClass = "text-success",
                Summary = "Structure multi-step SQL cleanly with chained CTEs, traverse parent-child hierarchies with Recursive CTEs, and avoid the max-recursion trap.",
                Keywords = new() { "CTE", "WITH", "Recursive CTE", "MAXRECURSION", "hierarchy", "org chart", "date series", "semicolon" },
                OverviewParagraphs = new()
                {
                    "A Common Table Expression (CTE) is a named, inline temporary result set scoped strictly to the single statement (`SELECT`, `INSERT`, `UPDATE`, `DELETE`, or `MERGE`) that immediately follows it. You can chain multiple CTEs separated by commas so each step builds clearly on the previous one.",
                    "A Recursive CTE references itself using two parts joined by `UNION ALL`: an Anchor Member (the starting root rows) and a Recursive Member (which iterates until no new rows are found, capped by `MAXRECURSION`—default 100)."
                },
                KeyTakeaways = new()
                {
                    "Always ensure the statement BEFORE `WITH` ends with a semicolon (`;WITH ...`), because `WITH` is also used in table hints.",
                    "CTEs are NOT materialized into tempdb—if you reference a non-recursive CTE 3 times in the outer query, SQL Server may re-execute its logic 3 times!",
                    "Recursive CTEs require an Anchor Member + `UNION ALL` + Recursive Member.",
                    "Always guard recursive CTEs against cycles or >100 levels using `OPTION (MAXRECURSION n)` (or `0` for unlimited, carefully)."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Chained & Recursive CTE Syntax",
                        Syntax = @";WITH AnchorAndChild AS (
    -- Anchor member
    SELECT EmpID, ManagerID, EmpName, 0 AS Depth
    FROM dbo.Employees
    WHERE ManagerID IS NULL

    UNION ALL

    -- Recursive member
    SELECT e.EmpID, e.ManagerID, e.EmpName, a.Depth + 1
    FROM dbo.Employees AS e
    INNER JOIN AnchorAndChild AS a ON e.ManagerID = a.EmpID
)
SELECT * FROM AnchorAndChild
OPTION (MAXRECURSION 100);",
                        Clauses = new()
                        {
                            new() { Clause = "Leading semicolon (;WITH)", Description = "Prevents syntax errors if the preceding statement lacked a semicolon." },
                            new() { Clause = "UNION ALL (Required)", Description = "Recursive CTEs only allow UNION ALL between anchor and recursive members." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Org Chart Hierarchy + Date Sequence Generator",
                        Kind = "Runnable Demo",
                        Description = "Walk an employee reporting tree with indentation and depth level using a recursive CTE.",
                        TabName = "Demo_RecursiveCTE.sql",
                        Sql = @"WITH Employees AS (
    SELECT * FROM (VALUES
        (1, NULL, 'Dana (CEO)'),
        (2, 1,    'Evan (VP Eng)'),
        (3, 1,    'Grace (VP Sales)'),
        (4, 2,    'Fay (Tech Lead)'),
        (5, 4,    'Henry (Engineer)')
    ) AS e(EmpID, ManagerID, EmpName)
),
OrgTree AS (
    SELECT
        EmpID,
        ManagerID,
        EmpName,
        0 AS Level,
        CAST(EmpName AS NVARCHAR(400)) AS HierarchyPath
    FROM Employees
    WHERE ManagerID IS NULL

    UNION ALL

    SELECT
        e.EmpID,
        e.ManagerID,
        e.EmpName,
        t.Level + 1,
        CAST(t.HierarchyPath + ' > ' + e.EmpName AS NVARCHAR(400))
    FROM Employees AS e
    INNER JOIN OrgTree AS t ON e.ManagerID = t.EmpID
)
SELECT
    EmpID,
    REPLICATE('  ', Level) + EmpName AS IndentedName,
    Level,
    HierarchyPath
FROM OrgTree
ORDER BY HierarchyPath
OPTION (MAXRECURSION 50);",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "EmpID", "IndentedName", "Level", "HierarchyPath" },
                            Rows = new()
                            {
                                new() { "1", "Dana (CEO)", "0", "Dana (CEO)" },
                                new() { "2", "  Evan (VP Eng)", "1", "Dana (CEO) > Evan (VP Eng)" },
                                new() { "4", "    Fay (Tech Lead)", "2", "Dana (CEO) > Evan (VP Eng) > Fay (Tech Lead)" },
                                new() { "5", "      Henry (Engineer)", "3", "Dana (CEO) > Evan (VP Eng) > Fay (Tech Lead) > Henry (Engineer)" },
                                new() { "3", "  Grace (VP Sales)", "1", "Dana (CEO) > Grace (VP Sales)" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Assuming a CTE Caches Its Result Across Multiple References",
                        Explanation = "Because a CTE is expanded inline like a view, joining a heavy CTE to itself executes the underlying aggregation twice. Materialize into a `#TempTable` instead if reused multiple times.",
                        AvoidSql = @"WITH HeavySummary AS (
    SELECT CustomerID, SUM(OrderTotal) AS Total FROM dbo.Orders GROUP BY CustomerID
)
SELECT a.CustomerID, a.Total, b.Total AS AvgComparison
FROM HeavySummary a
CROSS JOIN (SELECT AVG(Total) AS Total FROM HeavySummary) b;",
                        PreferSql = @"SELECT CustomerID, SUM(OrderTotal) AS Total
INTO #HeavySummary
FROM dbo.Orders
GROUP BY CustomerID;

SELECT CustomerID, Total, AVG(Total) OVER () AS AvgComparison
FROM #HeavySummary;"
                    }
                },
                PerformanceNotes = new()
                {
                    "For generating large number/date sequences (1,000+ rows), a recursive CTE loops row-by-row; prefer `GENERATE_SERIES(1, 1000)` in SQL Server 2022+ or a cross-joined tally CTE (`L0 x L1 x L2`).",
                    "In SQL Server, data types in the Anchor and Recursive columns must match (use `CAST(... AS NVARCHAR(400))` in the anchor if building paths)."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "CTEs improve readability and enable recursion, but they are inline query macros—not cached temp tables.",
                    QuickSyntax = @";WITH Step1 AS (...),
     Step2 AS (SELECT ... FROM Step1)
SELECT * FROM Step2;",
                    DoRules = new()
                    {
                        "Start CTE chains with `;WITH` when following other statements.",
                        "Match column types between Anchor and Recursive parts in recursive CTEs."
                    },
                    AvoidRules = new()
                    {
                        "Referencing an expensive CTE multiple times in one query—materialize to `#Temp` instead."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "If you reference a non-recursive CTE twice in the final `SELECT` (e.g., `FROM MyCTE a JOIN MyCTE b`), how does SQL Server execute it?",
                        Options = new()
                        {
                            "It automatically caches MyCTE in memory once and reuses it.",
                            "It expands the CTE definition inline at both references, potentially evaluating it twice.",
                            "It throws a compile error because CTEs can only be referenced once.",
                            "It forces a clustered index creation in tempdb."
                        },
                        CorrectIndex = 1,
                        Explanation = "In T-SQL, a CTE is a logical expression (like an inline view), not a materialized temp table. Referencing it multiple times can run the underlying query multiple times."
                    }
                }
            },

            new LearningTopic
            {
                Id = "cte_subqueries",
                Title = "Subqueries, Correlated Subqueries & EXISTS vs. IN",
                Category = "CTEs & Temp Objects",
                Icon = "bi-braces",
                ColorClass = "text-primary",
                Summary = "Choose confidently between IN, EXISTS, and JOINs, understand correlated vs. non-correlated subqueries, and avoid scalar subquery blowups.",
                Keywords = new() { "subquery", "correlated subquery", "EXISTS", "NOT EXISTS", "IN", "NOT IN", "scalar subquery", "semi join" },
                OverviewParagraphs = new()
                {
                    "A non-correlated subquery runs independently of the outer query (it could be highlighted and executed by itself). A correlated subquery references a column from the outer query, conceptually evaluating per outer row—though SQL Server's optimizer often converts simple correlated subqueries into efficient joins.",
                    "When checking whether a matching record exists in another table, `EXISTS` / `NOT EXISTS` is almost always safer and cleaner than `IN` / `NOT IN` because `EXISTS` ignores NULLs, supports multi-column composite keys, and stops scanning as soon as it finds the first matching row (short-circuit Semi Join)."
                },
                KeyTakeaways = new()
                {
                    "`EXISTS` returns TRUE/FALSE only (never UNKNOWN)—safe with NULLs and multi-column joins.",
                    "A scalar subquery in `SELECT` or `WHERE = (...)` MUST return at most 1 row and 1 column, or SQL Server throws Msg 512.",
                    "Unlike `JOIN`, `EXISTS` never duplicates rows from the outer table even if the inner table has 100 matches."
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Customers With At Least One Paid Order Over $200 (EXISTS vs JOIN)",
                        Kind = "Runnable Demo",
                        Description = "Alice has TWO orders over $200. Notice how INNER JOIN duplicates Alice unless DISTINCT is added, whereas EXISTS returns Alice cleanly once.",
                        TabName = "Demo_ExistsVsJoin.sql",
                        Sql = @"WITH Customers AS (
    SELECT * FROM (VALUES (1, 'Alice'), (2, 'Bob'), (3, 'Carol')) AS c(CustomerID, Name)
),
Orders AS (
    SELECT * FROM (VALUES
        (101, 1, 250.00, 'Paid'),
        (102, 1, 300.00, 'Paid'),
        (103, 2, 400.00, 'Cancelled'),
        (104, 3, 150.00, 'Paid')
    ) AS o(OrderID, CustomerID, Total, Status)
)
SELECT c.CustomerID, c.Name
FROM Customers AS c
WHERE EXISTS (
    SELECT 1
    FROM Orders AS o
    WHERE o.CustomerID = c.CustomerID
      AND o.Status = 'Paid'
      AND o.Total >= 200.00
);",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "CustomerID", "Name" },
                            Rows = new() { new() { "1", "Alice" } }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Using a Scalar Subquery That Can Return >1 Row",
                        Explanation = "If a customer has multiple orders, `(SELECT OrderDate FROM Orders ...)` crashes at runtime with Msg 512: 'Subquery returned more than 1 value.'",
                        AvoidSql = @"SELECT c.Name,
    (SELECT o.OrderDate FROM dbo.Orders o WHERE o.CustomerID = c.CustomerID) AS LastOrder
FROM dbo.Customers c;",
                        PreferSql = @"SELECT c.Name,
    (SELECT MAX(o.OrderDate) FROM dbo.Orders o WHERE o.CustomerID = c.CustomerID) AS LastOrder
FROM dbo.Customers c;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Writing `SELECT 1` vs `SELECT *` inside `EXISTS (...)` performs identically—SQL Server ignores the inner SELECT list in EXISTS.",
                    "When you need columns returned from the child table, use `OUTER APPLY (SELECT TOP (1) ...)` instead of running multiple scalar subqueries in SELECT (each scalar subquery scans the child table separately)."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Use EXISTS/NOT EXISTS for presence checks; use APPLY when you need multiple columns from the top matching row.",
                    QuickSyntax = @"WHERE EXISTS (SELECT 1 FROM Child c WHERE c.ParentID = p.ID)",
                    DoRules = new()
                    {
                        "Use `NOT EXISTS` instead of `NOT IN` on nullable foreign keys.",
                        "Use `EXISTS` instead of `JOIN + DISTINCT` when you only want to filter the outer table."
                    },
                    AvoidRules = new()
                    {
                        "Writing 4 separate scalar subqueries in SELECT against the same child table—combine them into 1 `OUTER APPLY`."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Does `WHERE EXISTS (SELECT * FROM Orders ...)` return all columns of `Orders` or slow down compared to `SELECT 1`?",
                        Options = new()
                        {
                            "Yes, SELECT * reads every column from disk.",
                            "No, SQL Server ignores the select list inside EXISTS and evaluates existence only.",
                            "Yes, SELECT * is a syntax error inside EXISTS.",
                            "SELECT 1 is only faster if there is a primary key."
                        },
                        CorrectIndex = 1,
                        Explanation = "Inside `EXISTS(...)`, SQL Server never materializes columns; it only tests whether at least one row qualifies (Semi Join)."
                    }
                }
            },

            new LearningTopic
            {
                Id = "cte_temp_objects",
                Title = "CTEs vs. Derived Tables vs. #Temp Tables vs. @Table Variables",
                Category = "CTEs & Temp Objects",
                Icon = "bi-hdd-stack",
                ColorClass = "text-info",
                Summary = "Pick the right intermediate container based on row count, indexing needs, statistics, transaction rollback behavior, and scope.",
                Keywords = new() { "#Temp", "##GlobalTemp", "@TableVariable", "CTE", "derived table", "tempdb", "cardinality", "statistics" },
                OverviewParagraphs = new()
                {
                    "When breaking a complex query into stages, T-SQL gives you four primary tools: Derived Tables, CTEs, Temporary Tables (`#Temp`), and Table Variables (`@Table`). Although they look interchangeable, they behave very differently under the hood.",
                    "Derived tables and CTEs are purely virtual (single-statement macros). `#Temp` tables live in `tempdb`, maintain full column statistics, support custom indexes, and participate in transactions. `@Table` variables are lightweight in scope, survive transaction rollbacks, and historically estimated only 1 row (though SQL 2019+ adds deferred compilation for `@Table` row counts)."
                },
                KeyTakeaways = new()
                {
                    "CTE / Derived Table: Single statement only, zero storage overhead, inline optimizer plan.",
                    "`#Temp` Table: Best for 100+ rows, multi-step reuse, or when you need indexes & accurate column statistics.",
                    "`@Table` Variable: Best for tiny sets (<100 rows) or preserving audit/error logs across a ROLLBACK.",
                    "Avoid creating `#Temp` inside tight loops or without `DROP TABLE IF EXISTS #Temp` at the start of re-runnable scripts."
                },
                SampleTables = new()
                {
                    new SampleTable
                    {
                        TableName = "Comparison Matrix",
                        Columns = new() { "Feature", "CTE / Derived", "#Temp Table", "@Table Variable" },
                        Rows = new()
                        {
                            new() { "Scope", "Single statement", "Session / Nested procs", "Current batch / proc" },
                            new() { "Column Statistics", "Uses base tables", "Yes (Auto-created)", "No column stats" },
                            new() { "Non-Clustered Indexes", "N/A", "Yes (CREATE INDEX)", "Inline INDEX only" },
                            new() { "Survives ROLLBACK?", "N/A", "No (Rolled back)", "Yes!" },
                            new() { "Best Row Volume", "Any (1-pass)", "Medium to Large (100+)", "Small (<100 rows)" }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Using a #Temp Table with Index for Multi-Step Processing",
                        Kind = "Runnable Demo",
                        Description = "Demonstrates safe cleanup (`DROP TABLE IF EXISTS`), populating `#OrderSummary`, adding an index, and querying it multiple times.",
                        TabName = "Demo_TempTable.sql",
                        Sql = @"DROP TABLE IF EXISTS #OrderSummary;

CREATE TABLE #OrderSummary (
    CustomerID INT NOT NULL PRIMARY KEY,
    OrderCount INT NOT NULL,
    TotalSpend DECIMAL(12, 2) NOT NULL
);

;WITH SampleOrders AS (
    SELECT * FROM (VALUES
        (1, 101, 250.00),
        (1, 102, 150.00),
        (2, 103, 900.00),
        (3, 104,  75.00)
    ) AS o(CustomerID, OrderID, Amount)
)
INSERT INTO #OrderSummary (CustomerID, OrderCount, TotalSpend)
SELECT CustomerID, COUNT(*), SUM(Amount)
FROM SampleOrders
GROUP BY CustomerID;

-- Reuse #OrderSummary across multiple queries without recomputing SampleOrders
SELECT * FROM #OrderSummary WHERE TotalSpend >= 300;
SELECT COUNT(*) AS TotalCustomers, SUM(TotalSpend) AS GrandTotal FROM #OrderSummary;

DROP TABLE IF EXISTS #OrderSummary;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Storing 100,000 Rows in a @Table Variable and Joining It",
                        Explanation = "Because `@Table` variables lack column distribution statistics (and pre-SQL 2019 estimate just 1 row), SQL Server often chooses terrible Nested Loops plans for large `@Table` joins.",
                        AvoidSql = @"DECLARE @BigList TABLE (CustomerID INT PRIMARY KEY);
INSERT INTO @BigList SELECT CustomerID FROM dbo.Customers; -- 100k rows!
SELECT o.* FROM dbo.Orders o JOIN @BigList b ON b.CustomerID = o.CustomerID;",
                        PreferSql = @"DROP TABLE IF EXISTS #BigList;
CREATE TABLE #BigList (CustomerID INT NOT NULL PRIMARY KEY);
INSERT INTO #BigList SELECT CustomerID FROM dbo.Customers;
SELECT o.* FROM dbo.Orders o JOIN #BigList b ON b.CustomerID = o.CustomerID;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Contrary to popular myth, `@Table` variables are ALSO backed by `tempdb`—they are NOT purely 'in-memory'.",
                    "Using `CREATE TABLE #T (...)` followed by `INSERT` gives better tempdb caching in stored procedures than `SELECT ... INTO #T` when called concurrently, though `SELECT INTO` uses minimal logging."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "CTE for single-query clarity; #Temp for large/reused datasets needing indexes & stats; @Table for tiny sets or post-ROLLBACK logging.",
                    QuickSyntax = @"DROP TABLE IF EXISTS #Stage;
CREATE TABLE #Stage (Id INT PRIMARY KEY, Val MONEY);
INSERT INTO #Stage ...;",
                    DoRules = new()
                    {
                        "Use `#Temp` tables to break apart 5+ join monolithic queries with bad row estimates.",
                        "Add `DROP TABLE IF EXISTS #Name` at the top of ad-hoc scripts."
                    },
                    AvoidRules = new()
                    {
                        "Putting thousands of rows into `@Table` variables and joining them to big tables."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Inside a `BEGIN TRAN ... ROLLBACK TRAN`, you insert a log row into `@ErrorLog` and another into `#ErrorLog`. After `ROLLBACK`, which table still contains the log row?",
                        Options = new() { "Both tables", "Neither table", "Only #ErrorLog", "Only @ErrorLog" },
                        CorrectIndex = 3,
                        Explanation = "Table variables (`@ErrorLog`) are NOT affected by user transaction ROLLBACK, which makes them uniquely useful for capturing error details inside a CATCH block after rolling back!"
                    }
                }
            }
        };
    }
}
