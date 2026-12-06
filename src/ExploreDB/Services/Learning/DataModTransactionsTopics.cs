using System.Collections.Generic;

namespace ExploreDB.Services.Learning
{
    public static class DataModTransactionsTopics
    {
        public static List<LearningTopic> GetTopics() => new()
        {
            new LearningTopic
            {
                Id = "dml_safe_update",
                Title = "Safe UPDATE & DELETE with JOINs and OUTPUT",
                Category = "DML & Transactions",
                Icon = "bi-shield-check",
                ColorClass = "text-danger",
                Summary = "Write T-SQL UPDATE/DELETE FROM joins accurately, preview affected rows first, audit changes with OUTPUT, and batch large modifications to avoid blocking.",
                Keywords = new() { "UPDATE", "DELETE", "OUTPUT", "INSERTED", "DELETED", "batching", "TOP", "rollback", "safety" },
                OverviewParagraphs = new()
                {
                    "Updating or deleting production rows is unforgiving—a missing WHERE clause or ambiguous JOIN can wipe out an entire table in milliseconds. T-SQL supports `UPDATE alias SET ... FROM Table alias JOIN ...` and `DELETE alias FROM Table alias JOIN ...`, which are powerful once you master the exact syntax.",
                    "Even better: you can turn any `UPDATE`/`DELETE` into a `SELECT` preview first, wrap test runs in `BEGIN TRAN ... ROLLBACK`, and capture exact before/after values in a single atomic statement using the `OUTPUT` clause (`DELETED.*` and `INSERTED.*`)."
                },
                KeyTakeaways = new()
                {
                    "T-SQL syntax requires repeating the target alias: `UPDATE t SET ... FROM dbo.Target t JOIN ...`.",
                    "If a JOIN matches multiple source rows to one target row, `UPDATE` updates that target row non-deterministically—ensure 1-to-1 or pre-aggregate!",
                    "`OUTPUT deleted.Col, inserted.Col` returns or logs every modified row atomically without a second SELECT.",
                    "For deleting/updating >50,000 rows in production, loop in batches (`DELETE TOP (5000)`) to avoid giant transaction log spikes and table lock escalation."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "T-SQL Joined UPDATE / DELETE & OUTPUT",
                        Syntax = @"-- Preview first by commenting UPDATE and uncommenting SELECT!
-- SELECT o.OrderID, o.Status AS OldStatus, 'Archived' AS NewStatus
UPDATE o
SET o.Status = 'Archived'
OUTPUT deleted.OrderID, deleted.Status AS OldStatus, inserted.Status AS NewStatus
FROM dbo.Orders AS o
INNER JOIN dbo.Customers AS c ON c.CustomerID = o.CustomerID
WHERE c.IsClosed = 1
  AND o.Status <> 'Archived';",
                        Clauses = new()
                        {
                            new() { Clause = "deleted / inserted", Description = "Virtual tables exposed by OUTPUT: `deleted` holds old values (UPDATE/DELETE); `inserted` holds new values (INSERT/UPDATE)." },
                            new() { Clause = "OUTPUT ... INTO @Log", Description = "Redirects audited changes straight into a table or table variable." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Safe Joined UPDATE + OUTPUT Audit Demo (Using #Temp Tables)",
                        Kind = "Runnable Demo",
                        Description = "Runs safely inside `#Temp` tables so nothing in your real database is touched. Updates VIP customer discounts and outputs before/after rows.",
                        TabName = "Demo_SafeUpdateOutput.sql",
                        Sql = @"DROP TABLE IF EXISTS #Customers, #Orders;

CREATE TABLE #Customers (CustomerID INT PRIMARY KEY, Tier VARCHAR(20));
CREATE TABLE #Orders    (OrderID INT PRIMARY KEY, CustomerID INT, DiscountPct DECIMAL(5,2));

INSERT INTO #Customers VALUES (1, 'VIP'), (2, 'Standard');
INSERT INTO #Orders    VALUES (101, 1, 0.00), (102, 1, 5.00), (103, 2, 0.00);

-- Apply 15% discount to VIP orders and immediately audit old vs new values
UPDATE o
SET o.DiscountPct = 15.00
OUTPUT
    deleted.OrderID,
    deleted.DiscountPct  AS BeforeDiscount,
    inserted.DiscountPct AS AfterDiscount
FROM #Orders AS o
INNER JOIN #Customers AS c ON c.CustomerID = o.CustomerID
WHERE c.Tier = 'VIP'
  AND o.DiscountPct < 15.00;

DROP TABLE IF EXISTS #Customers, #Orders;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "OUTPUT Result",
                            Columns = new() { "OrderID", "BeforeDiscount", "AfterDiscount" },
                            Rows = new()
                            {
                                new() { "101", "0.00", "15.00" },
                                new() { "102", "5.00", "15.00" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Deleting Millions of Rows in One Massive Transaction",
                        Explanation = "A single `DELETE FROM dbo.Logs WHERE CreatedAt < '2024-01-01'` escalates row locks to a full Table Lock (blocking all users) and balloons the transaction log.",
                        AvoidSql = @"DELETE FROM dbo.AuditLogs
WHERE CreatedAt < '2024-01-01'; -- Locks entire table for minutes!",
                        PreferSql = @"WHILE 1 = 1
BEGIN
    DELETE TOP (5000)
    FROM dbo.AuditLogs
    WHERE CreatedAt < '2024-01-01';

    IF @@ROWCOUNT < 5000 BREAK;
END;"
                    }
                },
                PerformanceNotes = new()
                {
                    "SQL Server escalates row/page locks to a full Table Lock around ~5,000 locks per statement; batching at 2,000–4,500 rows often prevents lock escalation.",
                    "Note that `OUTPUT` without `INTO` cannot be used directly on a table with enabled Triggers—add `OUTPUT ... INTO @AuditTable` if triggers exist."
                },
                ExploreDbTip = "In ExploreDB's Query Runner, highlight just your `SELECT` preview before running an `UPDATE`/`DELETE`, or inspect Data Cleanup Tool for guided table cleanups.",
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Preview as SELECT first, keep UPDATE/DELETE joins 1-to-1, audit with OUTPUT, and batch >5,000-row deletes.",
                    QuickSyntax = @"UPDATE t SET t.Col = s.Col
OUTPUT deleted.ID, deleted.Col, inserted.Col
FROM TargetTable t
JOIN SourceTable s ON s.ID = t.ID;",
                    DoRules = new()
                    {
                        "Test destructive scripts inside `BEGIN TRAN ... SELECT ... ROLLBACK` before committing.",
                        "Chunk large deletes/updates in batches of ~2,000–5,000 rows."
                    },
                    AvoidRules = new()
                    {
                        "Running `UPDATE`/`DELETE` with a 1-to-many join where multiple source rows match one target row."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Inside an `UPDATE ... OUTPUT` statement, which virtual table holds the column values AFTER the update?",
                        Options = new() { "updated", "after", "inserted", "new" },
                        CorrectIndex = 2,
                        Explanation = "T-SQL uses `deleted` for pre-update (or deleted) values and `inserted` for post-update (or newly inserted) values."
                    }
                }
            },

            new LearningTopic
            {
                Id = "dml_upsert_merge",
                Title = "Upsert Patterns & MERGE Caveats",
                Category = "DML & Transactions",
                Icon = "bi-arrow-left-right",
                ColorClass = "text-warning",
                Summary = "Implement safe, race-condition-free Upserts (Insert-or-Update) and learn why SQL Server experts treat MERGE with caution.",
                Keywords = new() { "UPSERT", "MERGE", "HOLDLOCK", "UPDLOCK", "concurrency", "race condition", "WHEN MATCHED" },
                OverviewParagraphs = new()
                {
                    "An 'Upsert' updates a row if a key already exists, or inserts it if it does not. While T-SQL provides the `MERGE` statement for combining `INSERT`, `UPDATE`, and `DELETE` in one statement, `MERGE` has notorious edge cases in SQL Server.",
                    "Specifically, under default `READ COMMITTED` isolation, `MERGE` does NOT automatically prevent two concurrent sessions from both checking 'not found' and colliding with a Primary Key violation (error 2627)—unless you apply `WITH (HOLDLOCK)` (serializable range lock) on the target. Even then, `MERGE` has known historical bugs with indexed views, cascading triggers, and Halloween protection."
                },
                KeyTakeaways = new()
                {
                    "Naive `IF EXISTS (...) UPDATE ELSE INSERT` has a race condition under concurrency unless wrapped in a transaction with `UPDLOCK, HOLDLOCK`.",
                    "The industry-recommended T-SQL Upsert pattern is `BEGIN TRAN` -> `UPDATE target WITH (UPDLOCK, HOLDLOCK)` -> `IF @@ROWCOUNT = 0 INSERT` -> `COMMIT`.",
                    "If you use `MERGE`, ALWAYS put `WITH (HOLDLOCK)` on the target table and end the `MERGE` statement with a semicolon `;`."
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Concurrency-Safe Single-Row & Set-Based Upsert",
                        Kind = "Runnable Demo",
                        Description = "Compare the rock-solid UPDATE-then-INSERT pattern against MERGE WITH (HOLDLOCK) using safe #Temp tables.",
                        TabName = "Demo_SafeUpsert.sql",
                        Sql = @"DROP TABLE IF EXISTS #Inventory, #IncomingBatch;

CREATE TABLE #Inventory (SKU VARCHAR(20) PRIMARY KEY, Qty INT NOT NULL);
INSERT INTO #Inventory VALUES ('KB-01', 10), ('MS-02', 5);

CREATE TABLE #IncomingBatch (SKU VARCHAR(20) PRIMARY KEY, DeltaQty INT NOT NULL);
INSERT INTO #IncomingBatch VALUES ('MS-02', 7), ('HD-03', 12);

-- Pattern 1: Set-based UPDATE then INSERT inside a locked transaction
SET XACT_ABORT ON;
BEGIN TRAN;

UPDATE inv WITH (UPDLOCK, HOLDLOCK)
SET inv.Qty = inv.Qty + inc.DeltaQty
FROM #Inventory AS inv
INNER JOIN #IncomingBatch AS inc ON inc.SKU = inv.SKU;

INSERT INTO #Inventory (SKU, Qty)
SELECT inc.SKU, inc.DeltaQty
FROM #IncomingBatch AS inc
WHERE NOT EXISTS (
    SELECT 1 FROM #Inventory AS inv WHERE inv.SKU = inc.SKU
);

COMMIT TRAN;

SELECT * FROM #Inventory ORDER BY SKU;

DROP TABLE IF EXISTS #Inventory, #IncomingBatch;",
                        ExpectedOutput = new SampleTable
                        {
                            TableName = "Result",
                            Columns = new() { "SKU", "Qty" },
                            Rows = new()
                            {
                                new() { "HD-03", "12" },
                                new() { "KB-01", "10" },
                                new() { "MS-02", "12" }
                            }
                        }
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Using MERGE Without HOLDLOCK (or Without Semicolon)",
                        Explanation = "Without `WITH (HOLDLOCK)`, two concurrent threads running `MERGE` for a new SKU both see no match and one crashes with a PK violation. Also, `MERGE` uniquely requires a trailing `;`!",
                        AvoidSql = @"MERGE dbo.Inventory AS tgt
USING @Batch AS src ON tgt.SKU = src.SKU
WHEN MATCHED THEN UPDATE SET tgt.Qty += src.DeltaQty
WHEN NOT MATCHED THEN INSERT (SKU, Qty) VALUES (src.SKU, src.DeltaQty)",
                        PreferSql = @"MERGE dbo.Inventory WITH (HOLDLOCK) AS tgt
USING @Batch AS src ON tgt.SKU = src.SKU
WHEN MATCHED THEN UPDATE SET tgt.Qty += src.DeltaQty
WHEN NOT MATCHED THEN INSERT (SKU, Qty) VALUES (src.SKU, src.DeltaQty);"
                    }
                },
                PerformanceNotes = new()
                {
                    "Updating first (`UPDATE WITH (UPDLOCK, HOLDLOCK)`) and inserting missing keys only when needed avoids `MERGE`'s extra spooling overhead when most rows are updates."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Prefer explicit `UPDATE WITH (UPDLOCK, HOLDLOCK)` + `INSERT` inside a transaction; if using `MERGE`, always add `WITH (HOLDLOCK)` and a trailing `;`.",
                    QuickSyntax = @"BEGIN TRAN;
UPDATE tgt WITH (UPDLOCK, HOLDLOCK) SET ... FROM dbo.Tgt tgt JOIN @Src s ON ...;
INSERT INTO dbo.Tgt (...) SELECT ... FROM @Src s WHERE NOT EXISTS (...);
COMMIT;",
                    DoRules = new()
                    {
                        "Guard concurrent upserts with `UPDLOCK, HOLDLOCK` inside an explicit transaction.",
                        "Always terminate `MERGE` statements with `;`."
                    },
                    AvoidRules = new()
                    {
                        "Running unlocked `IF EXISTS ... UPDATE ELSE INSERT` in high-concurrency APIs."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "Why can `IF NOT EXISTS (SELECT 1 FROM T WHERE ID = @id) INSERT INTO T ...` still throw a Primary Key violation under high concurrency?",
                        Options = new()
                        {
                            "IF NOT EXISTS ignores Primary Keys.",
                            "Under default READ COMMITTED, Session A and Session B can both read 'not exists' before either inserts, causing both to try inserting.",
                            "INSERT statements always lock the whole database.",
                            "@@ROWCOUNT resets inside IF blocks."
                        },
                        CorrectIndex = 1,
                        Explanation = "Without a transaction + `UPDLOCK, HOLDLOCK` (Serializable range lock), the check and the insert are not atomically serialized against concurrent inserts of the same key."
                    }
                }
            },

            new LearningTopic
            {
                Id = "dml_transactions",
                Title = "Transactions, TRY...CATCH, XACT_ABORT & Isolation Levels",
                Category = "DML & Transactions",
                Icon = "bi-lock",
                ColorClass = "text-info",
                Summary = "Guarantee all-or-nothing atomicity, handle runtime errors cleanly without leaving zombie open transactions, and understand READ COMMITTED vs. RCSI vs. NOLOCK.",
                Keywords = new() { "BEGIN TRAN", "COMMIT", "ROLLBACK", "TRY CATCH", "XACT_ABORT", "XACT_STATE", "THROW", "NOLOCK", "RCSI", "deadlock" },
                OverviewParagraphs = new()
                {
                    "A transaction groups multiple changes into a single atomic unit: either all succeed (`COMMIT`) or none apply (`ROLLBACK`). However, by default in SQL Server (`XACT_ABORT OFF`), many runtime errors (like PK violations or conversion errors) abort ONLY the failing statement while leaving the transaction OPEN and holding locks!",
                    "Always pair `SET XACT_ABORT ON;` with `BEGIN TRY ... BEGIN CATCH` and check `@@TRANCOUNT > 0` (or `XACT_STATE()`) before rolling back, then re-throw with `THROW;`."
                },
                KeyTakeaways = new()
                {
                    "`SET XACT_ABORT ON;` ensures almost any runtime error automatically rolls back the transaction rather than leaving locks dangling if the client disconnects or times out.",
                    "Inside `CATCH`, check `IF @@TRANCOUNT > 0 ROLLBACK TRAN;` (or check `XACT_STATE() <> 0`).",
                    "Use `THROW;` (with no arguments inside CATCH) to re-raise the original error number, message, and line number.",
                    "Avoid `WITH (NOLOCK)` in production logic—it causes dirty reads, skipped rows, and duplicate rows during page splits. Prefer `READ_COMMITTED_SNAPSHOT` (RCSI) at the database level."
                },
                SyntaxBlocks = new()
                {
                    new SyntaxBlock
                    {
                        Title = "Production-Grade Stored Procedure Transaction Template",
                        Syntax = @"SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRAN;

    -- Step 1: Debit Account A
    -- Step 2: Credit Account B

    COMMIT TRAN;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRAN;

    THROW; -- Preserves original error number, severity, and line
END CATCH;",
                        Clauses = new()
                        {
                            new() { Clause = "XACT_STATE()", Description = "1 = committable open txn, -1 = uncommittable (must rollback, cannot commit), 0 = no active txn." },
                            new() { Clause = "THROW vs RAISERROR", Description = "`THROW;` inside CATCH preserves original error details and respects XACT_ABORT; legacy RAISERROR did not." }
                        }
                    }
                },
                Examples = new()
                {
                    new SqlExample
                    {
                        Title = "Demonstrating Atomic Rollback on Mid-Transaction Failure",
                        Kind = "Runnable Demo",
                        Description = "Simulates a bank transfer where the second step fails (negative balance check / PK error) and verifies Account A's debit is completely rolled back.",
                        TabName = "Demo_TryCatchTransaction.sql",
                        Sql = @"DROP TABLE IF EXISTS #Accounts;
CREATE TABLE #Accounts (AccountID INT PRIMARY KEY, Balance MONEY NOT NULL CHECK (Balance >= 0));
INSERT INTO #Accounts VALUES (1, 500.00), (2, 100.00);

SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRAN;
        UPDATE #Accounts SET Balance -= 100.00 WHERE AccountID = 2; -- Succeeds (0 left)
        UPDATE #Accounts SET Balance -= 200.00 WHERE AccountID = 2; -- Violates CHECK (Balance >= 0)!
    COMMIT TRAN;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRAN;

    SELECT
        ERROR_NUMBER()  AS ErrorNum,
        ERROR_MESSAGE() AS ErrorMsg,
        @@TRANCOUNT     AS OpenTxnsAfterRollback;
END CATCH;

-- Verify Account 2 is still 100.00 (first UPDATE was rolled back!)
SELECT * FROM #Accounts ORDER BY AccountID;

DROP TABLE IF EXISTS #Accounts;"
                    }
                },
                Pitfalls = new()
                {
                    new PitfallComparison
                    {
                        Title = "Sprinkling WITH (NOLOCK) Everywhere for 'Speed'",
                        Explanation = "`NOLOCK` (READ UNCOMMITTED) can read uncommitted transactions that later roll back, miss committed rows mid-scan, or read the same row twice during a B-tree page split!",
                        AvoidSql = @"SELECT SUM(OrderTotal) FROM dbo.Orders WITH (NOLOCK);",
                        PreferSql = @"-- Enable RCSI once at the DB level so readers don't block writers:
-- ALTER DATABASE MyDB SET READ_COMMITTED_SNAPSHOT ON;
SELECT SUM(OrderTotal) FROM dbo.Orders;"
                    }
                },
                PerformanceNotes = new()
                {
                    "Keep transactions as short as possible—never wait for external HTTP calls or user input inside `BEGIN TRAN`.",
                    "Always access tables in the same consistent order across procedures (e.g., Orders then OrderItems) to minimize deadlocks."
                },
                CheatSheet = new CheatSheetCard
                {
                    Summary = "Use `SET XACT_ABORT ON`, `TRY...CATCH`, `IF @@TRANCOUNT > 0 ROLLBACK`, and `THROW;`—and turn on RCSI instead of `NOLOCK`.",
                    QuickSyntax = @"SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRAN; ... COMMIT TRAN;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRAN;
    THROW;
END CATCH;",
                    DoRules = new()
                    {
                        "Set `XACT_ABORT ON` in every transactional stored procedure.",
                        "Always verify `@@TRANCOUNT > 0` before calling `ROLLBACK`."
                    },
                    AvoidRules = new()
                    {
                        "Leaving `NOLOCK` hints on financial/inventory queries.",
                        "Catching errors and silently swallowing them without rolling back or re-throwing."
                    }
                },
                Quiz = new()
                {
                    new QuizQuestion
                    {
                        Question = "With `SET XACT_ABORT OFF` (default) and NO `TRY...CATCH`, what happens if statement #2 of a 3-statement `BEGIN TRAN` fails with a Primary Key error?",
                        Options = new()
                        {
                            "The whole transaction rolls back automatically.",
                            "Statement #2 fails, statement #3 still runs, and the transaction stays OPEN holding locks!",
                            "SQL Server closes the connection immediately.",
                            "Statement #1 rolls back but #3 commits."
                        },
                        CorrectIndex = 1,
                        Explanation = "By default (`XACT_ABORT OFF`), constraint errors only abort the single failing statement—leaving the transaction open and statement #3 still executing!"
                    }
                }
            }
        };
    }
}
