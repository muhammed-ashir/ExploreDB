using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class AggregationWindowTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "agg_grouping",
                Title = "GROUP BY, HAVING, ROLLUP & GROUPING SETS",
                Category = "Aggregation & Windows",
                Icon = "bi-bar-chart-steps",
                ColorClass = "text-info",
                Summary = "Summarize rows cleanly, compute subtotals/grand totals in a single scan with ROLLUP and GROUPING SETS, and master conditional aggregation.",
                Keywords = new() { "GROUP BY", "HAVING", "ROLLUP", "CUBE", "GROUPING SETS", "GROUPING", "conditional aggregation", "CASE WHEN" },
                OverviewParagraphs = new()
                {
                    "GROUP BY collapses multiple rows that share the same grouping keys into a single summary row. Every column in SELECT must either appear in GROUP BY or be wrapped in an aggregate function (`SUM`, `COUNT`, `MIN`, `MAX`, `AVG`, `STRING_AGG`).",
                    "When reports need subtotals and grand totals, developers often write multiple queries glued together with UNION ALL—scanning the table multiple times. T-SQL's `ROLLUP`, `CUBE`, and `GROUPING SETS` compute all subtotal levels in a single pass, and `GROUPING(col)` tells you whether a NULL is a real data value or a generated subtotal row."
                },
                KeyTakeaways = new()
                {
                    "Use `COUNT(CASE WHEN ... THEN 1 END)` or `SUM(CASE WHEN ... THEN Amount ELSE 0 END)` for pivot-style conditional counts in one scan.",
                    "`ROLLUP(a, b)` generates `(a, b)`, `(a)`, and `()` (hierarchical subtotals + grand total).",
                    "`CUBE(a, b)` generates all combinations: `(a, b)`, `(a)`, `(b)`, and `()`.",
                    "`GROUPING SETS((a, b), ())` lets you pick the exact subtotal levels you want.",
                    "Use `GROUPING(col) = 1` to label generated subtotal NULLs as `'ALL'` or `'Grand Total'`."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Subtotals & Conditional Aggregation",
                        Syntax = @"SELECT
    CASE WHEN GROUPING(Region) = 1 THEN 'ALL REGIONS' ELSE COALESCE(Region, 'Unknown') END AS Region,
    CASE WHEN GROUPING(Category) = 1 THEN 'ALL CATEGORIES' ELSE Category END AS Category,
    SUM(Amount) AS TotalSales,
    SUM(CASE WHEN Status = 'Paid' THEN Amount ELSE 0 END) AS PaidSales
FROM dbo.Sales
GROUP BY ROLLUP(Region, Category);",
                        Clauses = new()
                        {
                            new() { Clause = "GROUPING(col)", Description = "Returns 1 when the column is aggregated into a subtotal/grand-total row, 0 when it is a regular grouped value." },
                            new() { Clause = "HAVING vs WHERE", Description = "WHERE filters input rows before aggregation; HAVING filters summary rows after aggregation." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Subtotals + Conditional Metrics in One Pass",
                        Kind = "Runnable Demo",
                        Description = "Generates category subtotals per region and a grand total, while distinguishing real NULL regions from subtotal rows.",
                        TabName = "Demo_RollupGrouping.sql",
                        Sql = @"WITH Sales AS (
    SELECT * FROM (VALUES
        ('East', 'Hardware', 'Paid',      500.00),
        ('East', 'Software', 'Paid',      300.00),
        ('East', 'Software', 'Refunded',  100.00),
        ('West', 'Hardware', 'Paid',      400.00),
        (NULL,   'Hardware', 'Paid',      150.00)
    ) AS s(Region, Category, Status, Amount)
)
SELECT
    CASE WHEN GROUPING(Region) = 1   THEN '** GRAND TOTAL **'
         ELSE COALESCE(Region, '(No Region)') END AS Region,
    CASE WHEN GROUPING(Category) = 1 THEN '-- Region Subtotal --'
         ELSE Category END AS Category,
    COUNT(*) AS TxnCount,
    SUM(CASE WHEN Status = 'Paid' THEN Amount ELSE 0 END) AS NetPaidSales
FROM Sales
GROUP BY ROLLUP(Region, Category);",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "Region", "Category", "TxnCount", "NetPaidSales" },
                            Rows = new()
                            {
                                new() { "East", "Hardware", "1", "500.00" },
                                new() { "East", "Software", "2", "300.00" },
                                new() { "East", "-- Region Subtotal --", "3", "800.00" },
                                new() { "West", "Hardware", "1", "400.00" },
                                new() { "West", "-- Region Subtotal --", "1", "400.00" },
                                new() { "(No Region)", "Hardware", "1", "150.00" },
                                new() { "(No Region)", "-- Region Subtotal --", "1", "150.00" },
                                new() { "** GRAND TOTAL **", "-- Region Subtotal --", "5", "1350.00" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Assuming NULL in ROLLUP Always Means Subtotal",
                        Explanation = "If Region can legitimately be NULL in your table, `COALESCE(Region, 'Total')` mislabels real NULL data as 'Total'. Always check `GROUPING(Region) = 1` first.",
                        AvoidSql = @"SELECT COALESCE(Region, 'Total') AS Region, SUM(Amount)
FROM dbo.Sales
GROUP BY ROLLUP(Region);",
                        PreferSql = @"SELECT
    CASE WHEN GROUPING(Region) = 1 THEN 'Grand Total'
         ELSE COALESCE(Region, 'Missing Region') END AS Region,
    SUM(Amount)
FROM dbo.Sales
GROUP BY ROLLUP(Region);"
                    }
                },
                PerformanceNotes = new()
                {
                    "ROLLUP / GROUPING SETS scan the base data once instead of N separate UNION ALL queries.",
                    "Avoid `COUNT(DISTINCT col)` on many columns in huge tables if an approximate count (`APPROX_COUNT_DISTINCT` in SQL 2019+) is acceptable."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Use GROUPING SETS / ROLLUP for multi-level totals and CASE inside SUM/COUNT for conditional breakdowns.",
                    QuickSyntax = @"SELECT Region, Category, SUM(Amount)
FROM Sales
GROUP BY GROUPING SETS ((Region, Category), (Region), ());",
                    DoRules = new()
                    {
                        "Use `GROUPING(col)` to differentiate subtotal rows from real NULL values.",
                        "Use `SUM(CASE WHEN cond THEN val ELSE 0 END)` to compute multiple filtered metrics in one scan."
                    },
                    AvoidRules = new()
                    {
                        "Writing 3 separate `GROUP BY` queries joined by `UNION ALL` just to get subtotals."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "What does `GROUPING(Region)` return on a Grand Total row produced by `GROUP BY ROLLUP(Region, Category)`?",
                        Options = new() { "NULL", "0", "1", "The count of regions" },
                        CorrectIndex = 2,
                        Explanation = "`GROUPING(col)` returns 1 when `col` is collapsed/aggregated in a subtotal or grand-total row, and 0 when it represents a concrete group value (even if that value is NULL)."
                    }
                }
            },

            new LearningTopic
            {
                Id = "adv_window",
                Title = "Window Functions (OVER, PARTITION BY & Frames)",
                Category = "Aggregation & Windows",
                Icon = "bi-window-stack",
                ColorClass = "text-warning",
                Summary = "Compute running totals, moving averages, and group percentages without collapsing rows—and avoid the default RANGE frame trap.",
                Keywords = new() { "OVER", "PARTITION BY", "ORDER BY", "ROWS BETWEEN", "RANGE", "UNBOUNDED PRECEDING", "running total", "moving average" },
                OverviewParagraphs = new()
                {
                    "Window functions perform calculations across a set of rows related to the current row (`the window`) without collapsing rows like GROUP BY does. You keep all detail columns AND get group aggregates, running totals, or moving averages side-by-side.",
                    "When you add `ORDER BY` inside `OVER(...)`, SQL Server applies a default window frame of `RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW`. That detail matters: `RANGE` bundles duplicate `ORDER BY` values (ties) together and uses an on-disk tempdb spool, whereas `ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW` processes strictly row-by-row in memory and is dramatically faster!"
                },
                KeyTakeaways = new()
                {
                    "`OVER ()` = window is the entire result set (great for `% of Grand Total`).",
                    "`OVER (PARTITION BY CustomerID)` = resets the calculation per customer.",
                    "Adding `ORDER BY` inside `OVER(...)` turns an aggregate into a running calculation.",
                    "Always specify `ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW` for running totals—it avoids tie-grouping bugs and runs faster than the default `RANGE`."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Window Function Anatomy",
                        Syntax = @"SUM(Amount) OVER (
    PARTITION BY CustomerID
    ORDER BY OrderDate, OrderID
    ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
) AS RunningTotal",
                        Clauses = new()
                        {
                            new() { Clause = "PARTITION BY", Description = "Splits rows into independent buckets (like GROUP BY, without collapsing rows)." },
                            new() { Clause = "ORDER BY", Description = "Defines ordering inside each partition (required for running totals & ranking)." },
                            new() { Clause = "ROWS vs RANGE", Description = "`ROWS` counts physical rows (e.g., `ROWS BETWEEN 2 PRECEDING AND CURRENT ROW` = 3-row moving avg). `RANGE` groups equal ORDER BY keys together." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Running Total, % of Customer Spend & 2-Order Moving Average",
                        Kind = "Runnable Demo",
                        Description = "Notice the difference between ROWS (strictly sequential) and default RANGE when two orders happen on the same day!",
                        TabName = "Demo_WindowFrames.sql",
                        Sql = @"WITH Orders AS (
    SELECT * FROM (VALUES
        (101, 1, CAST('2026-01-01' AS DATE), 100.00),
        (102, 1, CAST('2026-01-05' AS DATE), 200.00),
        (103, 1, CAST('2026-01-05' AS DATE),  50.00),
        (104, 2, CAST('2026-01-02' AS DATE), 300.00)
    ) AS o(OrderID, CustomerID, OrderDate, Amount)
)
SELECT
    OrderID,
    CustomerID,
    OrderDate,
    Amount,
    SUM(Amount) OVER (PARTITION BY CustomerID) AS CustomerTotal,
    CAST(Amount * 100.0 / SUM(Amount) OVER (PARTITION BY CustomerID) AS DECIMAL(5,1)) AS PctOfCustomer,
    SUM(Amount) OVER (
        PARTITION BY CustomerID
        ORDER BY OrderDate, OrderID
        ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
    ) AS RunningTotal_ROWS,
    AVG(Amount) OVER (
        PARTITION BY CustomerID
        ORDER BY OrderDate, OrderID
        ROWS BETWEEN 1 PRECEDING AND CURRENT ROW
    ) AS TwoOrderMovingAvg
FROM Orders
ORDER BY CustomerID, OrderDate, OrderID;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "OrderID", "CustomerID", "OrderDate", "Amount", "CustomerTotal", "PctOfCustomer", "RunningTotal_ROWS", "TwoOrderMovingAvg" },
                            Rows = new()
                            {
                                new() { "101", "1", "2026-01-01", "100.00", "350.00", "28.6", "100.00", "100.00" },
                                new() { "102", "1", "2026-01-05", "200.00", "350.00", "57.1", "300.00", "150.00" },
                                new() { "103", "1", "2026-01-05", "50.00", "350.00", "14.3", "350.00", "125.00" },
                                new() { "104", "2", "2026-01-02", "300.00", "300.00", "100.0", "300.00", "300.00" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Omitting ROWS Frame on Running Totals (Slow RANGE Spool + Tie Bug)",
                        Explanation = "Without `ROWS BETWEEN ...`, SQL Server defaults to `RANGE`, causing duplicate dates to jump to the combined sum AND triggering an on-disk tempdb Window Spool.",
                        AvoidSql = @"SELECT OrderID, OrderDate,
    SUM(Amount) OVER (ORDER BY OrderDate) AS RunningTotal
FROM dbo.Orders;",
                        PreferSql = @"SELECT OrderID, OrderDate,
    SUM(Amount) OVER (
        ORDER BY OrderDate, OrderID
        ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
    ) AS RunningTotal
FROM dbo.Orders;"
                    }
                },
                PerformanceNotes = new()
                {
                    "An index matching `(PARTITION BY cols, ORDER BY cols) INCLUDE (agg_cols)` eliminates the Sort operator completely!",
                    "`ROWS` uses a lightweight in-memory spool; `RANGE` uses an on-disk tempdb spool (unless Batch Mode on Rowstore / Columnstore is active in SQL 2019+)."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "OVER() keeps detail rows intact; add ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW for fast running totals.",
                    QuickSyntax = @"SUM(Val) OVER (PARTITION BY Grp ORDER BY SortCol ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)",
                    DoRules = new()
                    {
                        "Include a unique tie-breaker (like OrderID) in ORDER BY for deterministic running totals.",
                        "Explicitly write `ROWS BETWEEN ...` whenever using ORDER BY with SUM/AVG/COUNT."
                    },
                    AvoidRules = new()
                    {
                        "Relying on the default `RANGE` frame for running totals on non-unique dates."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Two orders have the exact same `OrderDate = '2026-01-05'` (Amounts: 200 and 50; prior total was 100). If you write `SUM(Amount) OVER (ORDER BY OrderDate)` with NO `ROWS` clause, what running total does SQL Server show on the FIRST row of `2026-01-05`?",
                        Options = new() { "100", "300", "350", "200" },
                        CorrectIndex = 2,
                        Explanation = "Because the default frame with ORDER BY is `RANGE BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW`, peers with the same OrderDate are grouped together, returning 350 on BOTH rows of 2026-01-05."
                    }
                }
            },

            new LearningTopic
            {
                Id = "agg_ranking",
                Title = "Ranking & Offset Functions (ROW_NUMBER, RANK, LAG, LEAD)",
                Category = "Aggregation & Windows",
                Icon = "bi-trophy",
                ColorClass = "text-success",
                Summary = "Deduplicate tables cleanly, pick top-N per category, and compare rows across time without self-joins using LAG/LEAD.",
                Keywords = new() { "ROW_NUMBER", "RANK", "DENSE_RANK", "NTILE", "LAG", "LEAD", "FIRST_VALUE", "LAST_VALUE", "deduplicate" },
                OverviewParagraphs = new()
                {
                    "Ranking functions assign numbers to rows within each partition. Choosing the right one depends on how ties should behave: `ROW_NUMBER()` assigns unique sequential numbers (1,2,3,4), `RANK()` leaves gaps after ties (1,2,2,4), and `DENSE_RANK()` leaves no gaps (1,2,2,3).",
                    "Offset functions (`LAG`, `LEAD`, `FIRST_VALUE`, `LAST_VALUE`) let you peek at previous, next, first, or last rows inside the same partition—eliminating slow self-joins when computing month-over-month growth or time-between-events."
                },
                KeyTakeaways = new()
                {
                    "`ROW_NUMBER()` = unique sequence (best for pagination & deduplicating rows).",
                    "`RANK()` = competition ranking (1, 2, 2, 4); `DENSE_RANK()` = dense tiers (1, 2, 2, 3 — best for 'Top 3 distinct salaries').",
                    "`LAG(col, 1, 0)` peeks 1 row back with default 0 if none exists; `LEAD` peeks forward.",
                    "Watch out for `LAST_VALUE`: without `ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING`, it only looks up to the CURRENT ROW!"
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Comparing ROW_NUMBER / RANK / DENSE_RANK + MoM Delta with LAG",
                        Kind = "Runnable Demo",
                        Description = "Compare how ties in Sales behave across the three ranking functions, and compute revenue change from the prior month with LAG.",
                        TabName = "Demo_RankingAndLag.sql",
                        Sql = @"WITH MonthlySales AS (
    SELECT * FROM (VALUES
        ('2026-01', 1000.00),
        ('2026-02', 1250.00),
        ('2026-03', 1250.00),
        ('2026-04', 1500.00)
    ) AS m(SalesMonth, Revenue)
)
SELECT
    SalesMonth,
    Revenue,
    ROW_NUMBER() OVER (ORDER BY Revenue DESC, SalesMonth) AS RowNum,
    RANK()       OVER (ORDER BY Revenue DESC)             AS RankWithGaps,
    DENSE_RANK() OVER (ORDER BY Revenue DESC)             AS DenseRankNoGaps,
    LAG(Revenue, 1) OVER (ORDER BY SalesMonth)            AS PrevMonthRev,
    Revenue - LAG(Revenue, 1) OVER (ORDER BY SalesMonth)  AS MoM_Change
FROM MonthlySales
ORDER BY SalesMonth;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "SalesMonth", "Revenue", "RowNum", "RankWithGaps", "DenseRankNoGaps", "PrevMonthRev", "MoM_Change" },
                            Rows = new()
                            {
                                new() { "2026-01", "1000.00", "4", "4", "3", "NULL", "NULL" },
                                new() { "2026-02", "1250.00", "2", "2", "2", "1000.00", "250.00" },
                                new() { "2026-03", "1250.00", "3", "2", "2", "1250.00", "0.00" },
                                new() { "2026-04", "1500.00", "1", "1", "1", "1250.00", "250.00" }
                            }
                        }
                    },
                    new SqlExample
                    {
                        Title = "Deduplicating Latest Record Per Customer",
                        Kind = "Conceptual",
                        Description = "Keep only the newest order per CustomerID using a CTE + ROW_NUMBER().",
                        Sql = @"WITH RankedOrders AS (
    SELECT
        *,
        ROW_NUMBER() OVER (
            PARTITION BY CustomerID
            ORDER BY OrderDate DESC, OrderID DESC
        ) AS rn
    FROM dbo.Orders
)
SELECT OrderID, CustomerID, OrderDate, OrderTotal
FROM RankedOrders
WHERE rn = 1;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "The LAST_VALUE() Default Frame Surprise",
                        Explanation = "Because `ORDER BY` defaults the frame to `UNBOUNDED PRECEDING AND CURRENT ROW`, `LAST_VALUE` just returns the current row's value unless you extend the frame to `UNBOUNDED FOLLOWING`!",
                        AvoidSql = @"SELECT OrderID, Amount,
    LAST_VALUE(Amount) OVER (PARTITION BY CustomerID ORDER BY OrderDate) AS LatestAmt -- Wrong!
FROM dbo.Orders;",
                        PreferSql = @"SELECT OrderID, Amount,
    LAST_VALUE(Amount) OVER (
        PARTITION BY CustomerID
        ORDER BY OrderDate, OrderID
        ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING
    ) AS LatestAmt
FROM dbo.Orders;"
                    }
                },
                PerformanceNotes = new()
                {
                    "LAG and LEAD avoid self-joins, cutting table scans in half.",
                    "When using `ROW_NUMBER() ... WHERE rn <= 3`, SQL Server often uses a Top N Sort optimization instead of sorting the entire partition."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "ROW_NUMBER deduplicates; DENSE_RANK handles tied tiers; LAG/LEAD replace self-joins.",
                    QuickSyntax = @"WITH Ranked AS (
    SELECT *, ROW_NUMBER() OVER (PARTITION BY KeyCol ORDER BY SortCol DESC) AS rn
    FROM MyTable
)
SELECT * FROM Ranked WHERE rn = 1;",
                    DoRules = new()
                    {
                        "Use `DENSE_RANK()` when asked for 'top 3 highest salaries' including ties.",
                        "Always add `ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING` for `LAST_VALUE()`."
                    },
                    AvoidRules = new()
                    {
                        "Using `ROW_NUMBER()` without a deterministic tie-breaker when order matters."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Salaries in a department are 100k, 100k, 90k, 80k. Which function assigns ranks 1, 1, 2, 3?",
                        Options = new() { "ROW_NUMBER()", "RANK()", "DENSE_RANK()", "NTILE(3)" },
                        CorrectIndex = 2,
                        Explanation = "DENSE_RANK assigns equal values the same rank without leaving gaps (1, 1, 2, 3), whereas RANK leaves a gap (1, 1, 3, 4)."
                    }
                }
            }
        };
    }
}
