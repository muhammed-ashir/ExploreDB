using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class JoinsAndSetsTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "join_start",
                Title = "Which Table to Start With & Join Cardinality",
                Category = "JOINs & Sets",
                Icon = "bi-diagram-3",
                ColorClass = "text-primary",
                Summary = "Choose the clearest driving table, understand 1-to-many row multiplication traps, and know when SQL Server's optimizer reorders joins vs. when your choice still matters.",
                Keywords = new() { "join order", "driving table", "selectivity", "cardinality", "fan out", "1-to-many", "LEFT JOIN" },
                OverviewParagraphs = new()
                {
                    "For INNER JOINs, SQL Server's cost-based optimizer can freely reorder tables physically based on statistics and indexes. However, for readability, maintainability, and OUTER JOIN correctness (where join order changes the actual result!), picking the right starting table is crucial.",
                    "A classic analytical bug happens when you join two unrelated 1-to-many child tables to the same parent (for example, joining Orders to both OrderItems and Payments) and then run SUM(). The rows multiply (fan-out), silently inflating totals!"
                },
                KeyTakeaways = new()
                {
                    "Most Selective First (Logical Design): Start conceptually from the entity where your primary filter eliminates the most rows.",
                    "Reporting / Fact-First: Start with the main event/fact table (Orders, Transactions), then LEFT JOIN lookup/dimension tables (Customers, Products).",
                    "With LEFT JOIN, order is semantically fixed: the left table keeps all its rows; switching tables changes the answer.",
                    "Never join two independent 1-to-many child tables before aggregating—pre-aggregate each child in a CTE or subquery first."
                },
                SampleTables = new()
                {
                    new SampleTable
                    {
                        TableName = "Orders",
                        Columns = new() { "OrderID", "OrderTotal" },
                        Rows = new() { new() { "101", "100.00" } }
                    },
                    new SampleTable
                    {
                        TableName = "OrderItems",
                        Columns = new() { "ItemID", "OrderID", "Product" },
                        Rows = new()
                        {
                            new() { "1", "101", "Keyboard" },
                            new() { "2", "101", "Mouse" }
                        }
                    },
                    new SampleTable
                    {
                        TableName = "OrderPayments",
                        Columns = new() { "PayID", "OrderID", "PaidAmount" },
                        Rows = new()
                        {
                            new() { "10", "101", "60.00" },
                            new() { "11", "101", "40.00" }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Fixing the 1-to-Many Join Fan-Out Bug",
                        Kind = "Runnable Demo",
                        Description = "Order 101 has 2 items AND 2 payments. Joining both directly yields 2 x 2 = 4 rows, doubling PaidAmount from 100.00 to 200.00! Pre-aggregating in CTEs fixes it.",
                        TabName = "Demo_JoinCardinality.sql",
                        Sql = @"WITH Orders AS (
    SELECT * FROM (VALUES (101, 100.00)) AS o(OrderID, OrderTotal)
),
OrderItems AS (
    SELECT * FROM (VALUES (1, 101, 'Keyboard'), (2, 101, 'Mouse')) AS i(ItemID, OrderID, Product)
),
OrderPayments AS (
    SELECT * FROM (VALUES (10, 101, 60.00), (11, 101, 40.00)) AS p(PayID, OrderID, PaidAmount)
),
ItemSummary AS (
    SELECT OrderID, COUNT(*) AS ItemCount FROM OrderItems GROUP BY OrderID
),
PaymentSummary AS (
    SELECT OrderID, SUM(PaidAmount) AS TotalPaid FROM OrderPayments GROUP BY OrderID
)
SELECT
    o.OrderID,
    o.OrderTotal,
    ISNULL(i.ItemCount, 0) AS ItemCount,
    ISNULL(p.TotalPaid, 0) AS TotalPaid
FROM Orders AS o
LEFT JOIN ItemSummary    AS i ON i.OrderID = o.OrderID
LEFT JOIN PaymentSummary AS p ON p.OrderID = o.OrderID;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "OrderID", "OrderTotal", "ItemCount", "TotalPaid" },
                            Rows = new() { new() { "101", "100.00", "2", "100.00" } }
                        },
                        Walkthrough = new()
                        {
                            "ItemSummary collapses 2 items into 1 row for OrderID 101.",
                            "PaymentSummary collapses 2 payments into 1 row for OrderID 101.",
                            "Joining 1-to-1 summaries to Orders guarantees OrderTotal and TotalPaid are never multiplied."
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Double-Counting When Joining Two Child Tables",
                        Explanation = "Each OrderItem row duplicates every OrderPayment row, multiplying SUM(PaidAmount) by the number of items.",
                        AvoidSql = @"SELECT o.OrderID, COUNT(i.ItemID) AS Items, SUM(p.PaidAmount) AS TotalPaid
FROM dbo.Orders o
JOIN dbo.OrderItems i ON i.OrderID = o.OrderID
JOIN dbo.OrderPayments p ON p.OrderID = o.OrderID
GROUP BY o.OrderID;",
                        PreferSql = @"SELECT
    o.OrderID,
    (SELECT COUNT(*) FROM dbo.OrderItems i WHERE i.OrderID = o.OrderID) AS Items,
    (SELECT SUM(p.PaidAmount) FROM dbo.OrderPayments p WHERE p.OrderID = o.OrderID) AS TotalPaid
FROM dbo.Orders o;"
                    }
                },
                PerformanceNotes = new()
                {
                    "INNER JOIN order in your SQL text does not force SQL Server's physical join order unless you add OPTION (FORCE ORDER), which is rarely recommended.",
                    "Always verify foreign keys and uniqueness on join columns—joining on non-unique columns is the fastest way to blow up row counts."
                },
                ExploreDbTip = "Open ExploreDB's Relationships view to inspect Foreign Keys and see which tables are 1-to-many children before writing multi-table joins.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Think in terms of granularity: know how many rows per key each join adds.",
                    QuickSyntax = @"-- Safe multi-child reporting: pre-aggregate or use APPLY/subqueries
FROM FactOrders o
LEFT JOIN AggregatedChildA a ON a.OrderID = o.OrderID
LEFT JOIN AggregatedChildB b ON b.OrderID = o.OrderID",
                    DoRules = new()
                    {
                        "Start from the core entity/fact table at the desired output grain.",
                        "Pre-aggregate 1-to-many child tables before joining multiple children together."
                    },
                    AvoidRules = new()
                    {
                        "Blindly adding JOINs and fixing duplicate counts with SELECT DISTINCT (which masks real fan-out bugs)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Order 101 has 3 line items and 2 shipments. If you INNER JOIN Orders -> OrderItems -> Shipments without pre-aggregating, how many rows are produced for Order 101?",
                        Options = new() { "2", "3", "5", "6" },
                        CorrectIndex = 3,
                        Explanation = "Each of the 3 OrderItems pairs with each of the 2 Shipments, producing 3 x 2 = 6 rows."
                    }
                }
            },

            new LearningTopic
            {
                Id = "join_types",
                Title = "INNER, LEFT, FULL OUTER & Self Joins",
                Category = "JOINs & Sets",
                Icon = "bi-intersect",
                ColorClass = "text-info",
                Summary = "Master all standard join types, self-referencing hierarchies, and the critical difference between placing a filter in ON vs. WHERE on a LEFT JOIN.",
                Keywords = new() { "INNER JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL OUTER JOIN", "SELF JOIN", "ON vs WHERE" },
                OverviewParagraphs = new()
                {
                    "Joins combine rows from two tables based on a matching predicate. An INNER JOIN returns only matching pairs. A LEFT OUTER JOIN keeps every row from the left table and fills unmatched right-side columns with NULLs. A FULL OUTER JOIN preserves unmatched rows from both sides.",
                    "The single most common LEFT JOIN bug in production SQL is putting a right-table filter inside WHERE instead of ON. Because WHERE runs after the join, `WHERE rightTable.Status = 'Paid'` discards all the NULL-padded unmatched rows and silently turns your LEFT JOIN into an INNER JOIN!"
                },
                KeyTakeaways = new()
                {
                    "INNER JOIN: Only matching rows from both tables.",
                    "LEFT JOIN: All rows from left table + matching rows from right (NULL when no match). Prefer LEFT JOIN over RIGHT JOIN for readability.",
                    "FULL OUTER JOIN: All rows from both tables—great for data reconciliation and finding orphans on either side.",
                    "Self Join: Joining a table to itself using distinct aliases (e.g., Employee e LEFT JOIN Employee mgr ON e.ManagerID = mgr.EmployeeID)."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "ON vs. WHERE in LEFT JOIN",
                        Syntax = @"-- Filter right table BEFORE matching (preserves unmatched Customers)
SELECT c.Name, o.OrderID
FROM dbo.Customers AS c
LEFT JOIN dbo.Orders AS o
    ON o.CustomerID = c.CustomerID
   AND o.Status = 'Paid';

-- Anti-join pattern: Find Customers with NO orders at all
SELECT c.Name
FROM dbo.Customers AS c
LEFT JOIN dbo.Orders AS o ON o.CustomerID = c.CustomerID
WHERE o.OrderID IS NULL;",
                        Clauses = new()
                        {
                            new() { Clause = "AND in ON clause", Description = "Limits which right-hand rows match, while STILL keeping every left-hand row." },
                            new() { Clause = "WHERE right.PK IS NULL", Description = "Finds left-hand rows that had zero matches (anti-join)." }
                        }
                    }
                },
                SampleTables = new()
                {
                    new SampleTable
                    {
                        TableName = "Customers",
                        Columns = new() { "CustomerID", "Name" },
                        Rows = new() { new() { "1", "Alice" }, new() { "2", "Bob" }, new() { "3", "Carol" } }
                    },
                    new SampleTable
                    {
                        TableName = "Orders",
                        Columns = new() { "OrderID", "CustomerID", "Status" },
                        Rows = new() { new() { "101", "1", "Paid" }, new() { "102", "2", "Cancelled" } }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "LEFT JOIN Filter in ON vs. WHERE + Self Join",
                        Kind = "Runnable Demo",
                        Description = "Compare how Alice, Bob, and Carol behave when filtering Status = 'Paid' inside ON vs. WHERE, plus an Employee-Manager self join.",
                        TabName = "Demo_JoinTypes.sql",
                        Sql = @"WITH Customers AS (
    SELECT * FROM (VALUES (1, 'Alice'), (2, 'Bob'), (3, 'Carol')) AS c(CustomerID, Name)
),
Orders AS (
    SELECT * FROM (VALUES (101, 1, 'Paid'), (102, 2, 'Cancelled')) AS o(OrderID, CustomerID, Status)
),
Employees AS (
    SELECT * FROM (VALUES (1, 'Dana (CEO)', NULL), (2, 'Evan', 1), (3, 'Fay', 2)) AS e(EmpID, EmpName, ManagerID)
)
-- Keeps all 3 customers; Bob & Carol show NULL for PaidOrderID
SELECT c.CustomerID, c.Name, o.OrderID AS PaidOrderID
FROM Customers AS c
LEFT JOIN Orders AS o
    ON o.CustomerID = c.CustomerID
   AND o.Status = 'Paid';

-- Self Join: Employee with Manager Name
WITH Employees AS (
    SELECT * FROM (VALUES (1, 'Dana (CEO)', NULL), (2, 'Evan', 1), (3, 'Fay', 2)) AS e(EmpID, EmpName, ManagerID)
)
SELECT
    e.EmpName AS Employee,
    COALESCE(m.EmpName, 'None (Top Level)') AS Manager
FROM Employees AS e
LEFT JOIN Employees AS m
    ON e.ManagerID = m.EmpID;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Customers Result (Query 1)",
                            Columns = new() { "CustomerID", "Name", "PaidOrderID" },
                            Rows = new()
                            {
                                new() { "1", "Alice", "101" },
                                new() { "2", "Bob", "NULL" },
                                new() { "3", "Carol", "NULL" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Accidently Converting LEFT JOIN into INNER JOIN",
                        Explanation = "Filtering `o.Status = 'Paid'` in WHERE rejects rows where `o.Status` is NULL (i.e., Carol who has no orders, and Bob whose only order was Cancelled).",
                        AvoidSql = @"SELECT c.Name, o.OrderID
FROM dbo.Customers c
LEFT JOIN dbo.Orders o ON o.CustomerID = c.CustomerID
WHERE o.Status = 'Paid'; -- Drops Carol!",
                        PreferSql = @"SELECT c.Name, o.OrderID
FROM dbo.Customers c
LEFT JOIN dbo.Orders o
    ON o.CustomerID = c.CustomerID
   AND o.Status = 'Paid'; -- Keeps Carol with NULL OrderID"
                    }
                },
                PerformanceNotes = new()
                {
                    "SQL Server chooses among Nested Loops, Merge Join, and Hash Match based on row counts, sort order, and indexes.",
                    "If you only need to check existence (not return columns from the second table), prefer WHERE EXISTS / NOT EXISTS over JOIN + DISTINCT."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Put right-table match conditions in ON; put final row exclusions in WHERE.",
                    QuickSyntax = @"FROM LeftTbl l
LEFT JOIN RightTbl r ON r.Key = l.Key AND r.IsActive = 1",
                    DoRules = new()
                    {
                        "Use LEFT JOIN consistently instead of mixing LEFT and RIGHT JOINs.",
                        "Filter optional right-table attributes inside the ON clause."
                    },
                    AvoidRules = new()
                    {
                        "Filtering right-table non-null values in WHERE after a LEFT JOIN.",
                        "Using comma-separated old-style joins (`FROM A, B WHERE A.id = B.id`)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "You want ALL Customers and only their orders from 2026 (customers without 2026 orders should still appear with NULL order columns). Where must `o.OrderYear = 2026` go?",
                        Options = new() { "In the WHERE clause", "In the ON clause of the LEFT JOIN", "In the HAVING clause", "Either ON or WHERE gives the exact same result" },
                        CorrectIndex = 1,
                        Explanation = "Putting `o.OrderYear = 2026` in WHERE discards unmatched customers (where OrderYear is NULL). Putting it in ON filters Orders before matching while preserving all Customers."
                    }
                }
            },

            new LearningTopic
            {
                Id = "join_cross",
                Title = "The Danger (and Power) of Cross Joins",
                Category = "JOINs & Sets",
                Icon = "bi-exclamation-triangle",
                ColorClass = "text-danger",
                Summary = "Understand Cartesian products—why accidental cross joins crash servers and when an explicit CROSS JOIN is actually the cleanest tool.",
                Keywords = new() { "CROSS JOIN", "Cartesian product", "missing ON", "calendar matrix", "combinations" },
                OverviewParagraphs = new()
                {
                    "A CROSS JOIN pairs every row from Table A with every row from Table B (producing A x B rows). When done accidentally—such as forgetting a join condition, joining on a non-unique constant, or accidentally self-joining without equating keys—it creates a catastrophic Cartesian explosion.",
                    "However, when used intentionally with explicit `CROSS JOIN` syntax, it is the cleanest way to build reporting matrices (for example, every Store x every Date, so days with zero sales still appear in a report when LEFT JOINed to Sales)."
                },
                KeyTakeaways = new()
                {
                    "1,000 rows CROSS JOIN 1,000 rows = 1,000,000 rows; three 1,000-row tables = 1,000,000,000 rows.",
                    "Never use comma joins (`FROM A, B`)—missing a WHERE predicate silently turns it into a CROSS JOIN.",
                    "Intentional CROSS JOIN shines for generating combinations, test data, and complete Date x Dimension grids."
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Intentional CROSS JOIN: Store x Month Sales Matrix",
                        Kind = "Runnable Demo",
                        Description = "Ensure every Store appears for every Month—even if a store had 0 sales in Feb.",
                        TabName = "Demo_CrossJoinMatrix.sql",
                        Sql = @"WITH Stores AS (
    SELECT * FROM (VALUES (1, 'North'), (2, 'South')) AS s(StoreID, StoreName)
),
Months AS (
    SELECT * FROM (VALUES ('2026-01'), ('2026-02')) AS m(SalesMonth)
),
Sales AS (
    SELECT * FROM (VALUES (1, '2026-01', 500), (1, '2026-02', 300), (2, '2026-01', 450)) AS sl(StoreID, SalesMonth, Amount)
)
SELECT
    st.StoreName,
    mo.SalesMonth,
    COALESCE(sa.Amount, 0) AS TotalSales
FROM Stores AS st
CROSS JOIN Months AS mo
LEFT JOIN Sales AS sa
    ON sa.StoreID = st.StoreID
   AND sa.SalesMonth = mo.SalesMonth
ORDER BY st.StoreName, mo.SalesMonth;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "StoreName", "SalesMonth", "TotalSales" },
                            Rows = new()
                            {
                                new() { "North", "2026-01", "500" },
                                new() { "North", "2026-02", "300" },
                                new() { "South", "2026-01", "450" },
                                new() { "South", "2026-02", "0" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Accidental Cartesian Explosion via Broken Join Predicate",
                        Explanation = "Notice the typo `ON o.CustomerID = o.CustomerID` (self-referencing!) or `ON 1 = 1` or comma joins without WHERE.",
                        AvoidSql = @"SELECT c.Name, o.OrderID
FROM dbo.Customers c
JOIN dbo.Orders o ON o.CustomerID = o.CustomerID; -- Typo! Matches ALL rows!",
                        PreferSql = @"SELECT c.Name, o.OrderID
FROM dbo.Customers c
JOIN dbo.Orders o ON o.CustomerID = c.CustomerID;"
                    }
                },
                PerformanceNotes = new()
                {
                    "In SQL Server execution plans, an intentional or accidental cross join shows up as a Nested Loops operator with NO Join Predicate (look for the warning icon!).",
                    "Keep CROSS JOIN inputs small (lookup tables, date ranges, small tally tables)."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Explicit CROSS JOIN = intentional N x M matrix. Missing/broken ON = server meltdown.",
                    QuickSyntax = @"SELECT a.Col, b.Col
FROM SmallSetA AS a
CROSS JOIN SmallSetB AS b;",
                    DoRules = new()
                    {
                        "Always use explicit ANSI `INNER JOIN ... ON` or `CROSS JOIN` so your intent is unmistakable.",
                        "Use CROSS JOIN + LEFT JOIN to fill missing zero-value gaps in reports."
                    },
                    AvoidRules = new()
                    {
                        "Comma-separated FROM lists (`FROM A, B`).",
                        "Cross joining large transactional tables without strict pre-filtering."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Table A has 500 rows and Table B has 200 rows. What does `SELECT * FROM A CROSS JOIN B` return?",
                        Options = new() { "700 rows", "500 rows", "100,000 rows", "Syntax error because ON is missing" },
                        CorrectIndex = 2,
                        Explanation = "CROSS JOIN produces the Cartesian product: 500 x 200 = 100,000 rows, and does not take an ON clause."
                    }
                }
            },

            new LearningTopic
            {
                Id = "join_apply",
                Title = "CROSS APPLY & OUTER APPLY",
                Category = "JOINs & Sets",
                Icon = "bi-arrow-repeat",
                ColorClass = "text-primary",
                Summary = "Use T-SQL's lateral join operators to run correlated top-N queries per group, invoke Table-Valued Functions per row, and simplify complex expressions.",
                Keywords = new() { "CROSS APPLY", "OUTER APPLY", "lateral join", "TOP 1 per group", "STRING_SPLIT", "TVF", "reusable alias" },
                OverviewParagraphs = new()
                {
                    "Standard JOINs evaluate both tables independently and then match them—the right table cannot reference columns from the left table inside a subquery. APPLY changes the game: it evaluates the right-side table expression ONCE for each row of the left table, allowing correlation.",
                    "Think of CROSS APPLY like an INNER JOIN (if the right side returns 0 rows for a left row, that left row is dropped), and OUTER APPLY like a LEFT JOIN (keeps the left row with NULLs if the right side returns 0 rows)."
                },
                KeyTakeaways = new()
                {
                    "CROSS APPLY = correlated INNER JOIN; OUTER APPLY = correlated LEFT JOIN.",
                    "Ideal for 'latest N orders per customer' when paired with `SELECT TOP (N) ... ORDER BY`.",
                    "Required when passing a table column into a Table-Valued Function like `STRING_SPLIT(c.Tags, ',')` or `OPENJSON(o.Payload)`.",
                    "Great for defining reusable column calculations in FROM so SELECT, WHERE, and GROUP BY can all share them."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "APPLY Patterns",
                        Syntax = @"-- 1) Top-N per group
SELECT c.Name, latest.OrderID, latest.OrderDate
FROM dbo.Customers AS c
OUTER APPLY (
    SELECT TOP (1) o.OrderID, o.OrderDate
    FROM dbo.Orders AS o
    WHERE o.CustomerID = c.CustomerID
    ORDER BY o.OrderDate DESC, o.OrderID DESC
) AS latest;

-- 2) Table-Valued Function per row
SELECT p.ProductID, s.value AS Tag
FROM dbo.Products AS p
CROSS APPLY STRING_SPLIT(p.TagList, ',') AS s;",
                        Clauses = new()
                        {
                            new() { Clause = "CROSS APPLY", Description = "Drops left rows that yield 0 rows on the right (like INNER JOIN)." },
                            new() { Clause = "OUTER APPLY", Description = "Preserves left rows with NULLs when the right side yields 0 rows (like LEFT JOIN)." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Latest Order Per Customer + Comma-Tag Splitting",
                        Kind = "Runnable Demo",
                        Description = "Uses OUTER APPLY to fetch each customer's most recent order (keeping Carol even with no orders) and CROSS APPLY with STRING_SPLIT.",
                        TabName = "Demo_CrossOuterApply.sql",
                        Sql = @"WITH Customers AS (
    SELECT * FROM (VALUES (1, 'Alice'), (2, 'Bob'), (3, 'Carol')) AS c(CustomerID, Name)
),
Orders AS (
    SELECT * FROM (VALUES
        (101, 1, '2026-01-10', 120.00),
        (102, 1, '2026-03-05', 260.00),
        (103, 2, '2026-02-14',  90.00)
    ) AS o(OrderID, CustomerID, OrderDate, Total)
)
SELECT
    c.CustomerID,
    c.Name,
    latest.OrderID   AS LatestOrderID,
    latest.OrderDate AS LatestOrderDate,
    latest.Total     AS LatestTotal
FROM Customers AS c
OUTER APPLY (
    SELECT TOP (1) o.OrderID, o.OrderDate, o.Total
    FROM Orders AS o
    WHERE o.CustomerID = c.CustomerID
    ORDER BY o.OrderDate DESC, o.OrderID DESC
) AS latest
ORDER BY c.CustomerID;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "CustomerID", "Name", "LatestOrderID", "LatestOrderDate", "LatestTotal" },
                            Rows = new()
                            {
                                new() { "1", "Alice", "102", "2026-03-05", "260.00" },
                                new() { "2", "Bob", "103", "2026-02-14", "90.00" },
                                new() { "3", "Carol", "NULL", "NULL", "NULL" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Using CROSS APPLY When You Still Want Rows With Zero Matches",
                        Explanation = "If Carol has no orders, CROSS APPLY silently drops Carol from the result. Use OUTER APPLY to keep her.",
                        AvoidSql = @"SELECT c.Name, latest.OrderID
FROM dbo.Customers c
CROSS APPLY (
    SELECT TOP (1) o.OrderID FROM dbo.Orders o
    WHERE o.CustomerID = c.CustomerID ORDER BY o.OrderDate DESC
) latest;",
                        PreferSql = @"SELECT c.Name, latest.OrderID
FROM dbo.Customers c
OUTER APPLY (
    SELECT TOP (1) o.OrderID FROM dbo.Orders o
    WHERE o.CustomerID = c.CustomerID ORDER BY o.OrderDate DESC
) latest;"
                    }
                },
                PerformanceNotes = new()
                {
                    "OUTER/CROSS APPLY with `TOP (1)` can be blazingly fast when there is a supporting index on `(CustomerID, OrderDate DESC)`—it performs one tiny seek per outer row.",
                    "However, if the outer table has millions of rows and no index supports the inner filter, APPLY may perform millions of scans. Benchmark APPLY vs. `ROW_NUMBER() OVER (PARTITION BY ...)` on large sets!"
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "APPLY lets the right query reference columns from each row of the left query.",
                    QuickSyntax = @"FROM OuterTbl o
OUTER APPLY (SELECT TOP (1) ... FROM InnerTbl i WHERE i.FK = o.PK ORDER BY ...) x",
                    DoRules = new()
                    {
                        "Use CROSS/OUTER APPLY for TVFs (`STRING_SPLIT`, `OPENJSON`, inline TVFs).",
                        "Create a composite index `(FK, SortCol DESC)` to make TOP-1 APPLY instant."
                    },
                    AvoidRules = new()
                    {
                        "Using CROSS APPLY with multi-statement TVFs on big tables (causes RBAR slowdowns)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "What is the key difference between CROSS APPLY and OUTER APPLY?",
                        Options = new()
                        {
                            "CROSS APPLY only works with views; OUTER APPLY works with tables.",
                            "CROSS APPLY drops left-side rows when the right-side expression returns 0 rows; OUTER APPLY keeps them with NULLs.",
                            "OUTER APPLY automatically removes duplicates.",
                            "CROSS APPLY is faster because it skips sorting."
                        },
                        CorrectIndex = 1,
                        Explanation = "CROSS APPLY acts like an INNER JOIN (requires >= 1 row from the right expression), while OUTER APPLY acts like a LEFT OUTER JOIN."
                    }
                }
            },

            new LearningTopic
            {
                Id = "join_sets",
                Title = "Set Operators: UNION, UNION ALL, INTERSECT & EXCEPT",
                Category = "JOINs & Sets",
                Icon = "bi-layers",
                ColorClass = "text-success",
                Summary = "Combine, compare, and diff entire result sets cleanly—and avoid the hidden sort/deduplication cost of UNION vs. UNION ALL.",
                Keywords = new() { "UNION", "UNION ALL", "INTERSECT", "EXCEPT", "set operators", "deduplicate", "diff" },
                OverviewParagraphs = new()
                {
                    "While JOINs combine columns side-by-side horizontally, Set Operators stack result sets vertically. All set operators require each SELECT to have the same number of columns and compatible data types, and column names come from the FIRST SELECT.",
                    "Unlike JOINs, set operators treat NULLs as equal when comparing rows! That makes `EXCEPT` and `INTERSECT` remarkably clean for finding differences between two datasets without messy `IS NULL` / `COALESCE` join logic."
                },
                KeyTakeaways = new()
                {
                    "UNION ALL appends rows as-is (fast, zero deduplication).",
                    "UNION removes duplicate rows across the combined set (forces an expensive Sort or Hash Aggregate).",
                    "INTERSECT returns distinct rows present in BOTH queries.",
                    "EXCEPT returns distinct rows present in the FIRST query but NOT in the SECOND (order matters!).",
                    "ORDER BY can only appear once at the very end of the entire set query."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Set Operator Rules & Precedence",
                        Syntax = @"SELECT Col1, Col2 FROM SetA
UNION ALL -- or UNION / INTERSECT / EXCEPT
SELECT Col1, Col2 FROM SetB
ORDER BY Col1; -- Must be at the very end, referencing SetA column names",
                        Clauses = new()
                        {
                            new() { Clause = "Precedence", Description = "INTERSECT has higher precedence than UNION and EXCEPT! Use parentheses if mixing operators." },
                            new() { Clause = "NULL handling", Description = "In UNION, INTERSECT, and EXCEPT, two NULL values are treated as matching/equal." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Comparing Two Datasets with EXCEPT & INTERSECT",
                        Kind = "Runnable Demo",
                        Description = "Compare Q1 Customers vs Q2 Customers to find retained customers (INTERSECT) and churned customers (EXCEPT).",
                        TabName = "Demo_SetOperators.sql",
                        Sql = @"WITH Q1Customers AS (
    SELECT * FROM (VALUES (1, 'Alice'), (2, 'Bob'), (3, 'Carol')) AS q1(CustomerID, Name)
),
Q2Customers AS (
    SELECT * FROM (VALUES (2, 'Bob'), (3, 'Carol'), (4, 'Dan')) AS q2(CustomerID, Name)
)
SELECT 'Retained (INTERSECT)' AS Category, CustomerID, Name
FROM (SELECT CustomerID, Name FROM Q1Customers INTERSECT SELECT CustomerID, Name FROM Q2Customers) r

UNION ALL

SELECT 'Churned in Q2 (EXCEPT)' AS Category, CustomerID, Name
FROM (SELECT CustomerID, Name FROM Q1Customers EXCEPT SELECT CustomerID, Name FROM Q2Customers) c

UNION ALL

SELECT 'New in Q2 (EXCEPT)' AS Category, CustomerID, Name
FROM (SELECT CustomerID, Name FROM Q2Customers EXCEPT SELECT CustomerID, Name FROM Q1Customers) n;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "Category", "CustomerID", "Name" },
                            Rows = new()
                            {
                                new() { "Retained (INTERSECT)", "2", "Bob" },
                                new() { "Retained (INTERSECT)", "3", "Carol" },
                                new() { "Churned in Q2 (EXCEPT)", "1", "Alice" },
                                new() { "New in Q2 (EXCEPT)", "4", "Dan" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Using UNION When Sets Are Already Disjoint",
                        Explanation = "If two queries already return non-overlapping rows (e.g., Archived vs. Active tagged with a Source column), UNION still pays for a full Sort/Distinct.",
                        AvoidSql = @"SELECT 'Active' AS Src, OrderID FROM dbo.ActiveOrders
UNION
SELECT 'Archive' AS Src, OrderID FROM dbo.ArchivedOrders;",
                        PreferSql = @"SELECT 'Active' AS Src, OrderID FROM dbo.ActiveOrders
UNION ALL
SELECT 'Archive' AS Src, OrderID FROM dbo.ArchivedOrders;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Default to UNION ALL unless you explicitly need duplicate removal.",
                    "EXCEPT and INTERSECT always deduplicate implicitly (like DISTINCT)."
                },
                ExploreDbTip = "EXCEPT is a quick ad-hoc way in Query Runner to compare rows between Staging and Production tables—or use ExploreDB's SQL Compare tool for schema diffs.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "UNION ALL = fast stack. UNION = stack + distinct. INTERSECT = both. EXCEPT = first minus second.",
                    QuickSyntax = @"SELECT ColA, ColB FROM Query1
UNION ALL
SELECT ColA, ColB FROM Query2
ORDER BY ColA;",
                    DoRules = new()
                    {
                        "Use UNION ALL by default when duplicates aren't possible or desired to be kept.",
                        "Use EXCEPT to quickly diff two tables/queries even when columns contain NULLs."
                    },
                    AvoidRules = new()
                    {
                        "Putting ORDER BY on intermediate queries inside a UNION (only valid at the end, unless wrapped in TOP)."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Query A returns rows {1, 1, 2} and Query B returns rows {1, 3}. What does `Query A EXCEPT Query B` return?",
                        Options = new() { "{1, 2}", "{2}", "{2, 3}", "{1, 1, 2}" },
                        CorrectIndex = 1,
                        Explanation = "EXCEPT removes any values appearing in Query B (so 1 is removed) and returns distinct remaining rows from Query A: just {2}."
                    }
                }
            }
        };
    }
}
