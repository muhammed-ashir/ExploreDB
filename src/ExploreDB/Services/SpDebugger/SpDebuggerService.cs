using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace ExploreDB.Services.SpDebugger;

public class SpDebuggerService : IDisposable
{
    private readonly ILogger<SpDebuggerService> _logger;
    private SpDebugSessionState? _activeSession;
    private CancellationTokenSource? _activeCts;
    private SqlConnection? _activeConnection;

    public SpDebuggerService(ILogger<SpDebuggerService> logger)
    {
        _logger = logger;
    }

    public SpDebugSessionState? ActiveSession => _activeSession;

    public SpDebugSessionState CreateSession(string database, string schema, string procedureName, string procedureDefinition)
    {
        // Cleanup any prior session to guarantee zero memory leaks
        DisposeActiveSession();

        var session = new SpDebugSessionState
        {
            Database = database,
            Schema = string.IsNullOrWhiteSpace(schema) ? "dbo" : schema,
            ProcedureName = procedureName,
            ProcedureDefinition = procedureDefinition
        };

        ParseAndPrepareSession(session);
        _activeSession = session;
        return session;
    }

    public void ParseAndPrepareSession(SpDebugSessionState session)
    {
        if (string.IsNullOrWhiteSpace(session.ProcedureDefinition))
        {
            session.ErrorMessage = "Procedure definition is empty.";
            return;
        }

        try
        {
            var parser = new TSql160Parser(true);
            using var reader = new StringReader(session.ProcedureDefinition);
            var fragment = parser.Parse(reader, out IList<ParseError> errors);

            if (errors != null && errors.Count > 0)
            {
                var sb = new StringBuilder("SQL Parse Errors:\n");
                foreach (var err in errors)
                {
                    sb.AppendLine($"Line {err.Line}, Col {err.Column}: {err.Message}");
                }
                session.ErrorMessage = sb.ToString();
                return;
            }

            var visitor = new ProcedureAstVisitor(session.ProcedureDefinition);
            fragment.Accept(visitor);

            session.Parameters = visitor.Parameters;
            session.Statements = visitor.Statements;
            session.Warnings = visitor.Warnings;
            session.BodyStatementList = visitor.BodyStatementList;

            if (session.Statements.Count == 0)
            {
                // Fallback: If no procedural body statements parsed, treat entire body as a single statement
                session.Statements.Add(new SpStatementStep
                {
                    StepIndex = 0,
                    LineNumber = 1,
                    EndLineNumber = session.ProcedureDefinition.Split('\n').Length,
                    StatementText = session.ProcedureDefinition,
                    StatementType = "BATCH"
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to parse stored procedure definition");
            session.ErrorMessage = $"Failed to parse stored procedure: {ex.Message}";
        }
    }

    public async Task<bool> RecordDebugSessionAsync(string connectionString, SpDebugSessionState session, CancellationToken externalCts = default)
    {
        if (session.Statements.Count == 0)
        {
            session.ErrorMessage = "No executable statements found in procedure.";
            return false;
        }

        DisposeActiveCts();
        _activeCts = CancellationTokenSource.CreateLinkedTokenSource(externalCts);
        var ct = _activeCts.Token;

        session.IsRecording = true;
        session.ErrorMessage = null;
        session.StepSnapshots.Clear();

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            using var conn = new SqlConnection(connectionString);
            _activeConnection = conn;
            conn.FireInfoMessageEventOnUserErrors = true;
            await conn.OpenAsync(ct);

            session.ExecutionMessages.Clear();
            int currentStepId = -1;
            SpDebugStepSnapshot? currentSnapshot = null;
            var currentVars = new Dictionary<string, SpVariableInfo>(StringComparer.OrdinalIgnoreCase);
            var pendingMessages = new List<string>();

            conn.InfoMessage += (s, e) =>
            {
                void RecordMsg(string msg)
                {
                    if (string.IsNullOrWhiteSpace(msg)) return;
                    session.ExecutionMessages.Add(msg);
                    if (currentSnapshot != null)
                    {
                        if (!currentSnapshot.Messages.Contains(msg))
                        {
                            currentSnapshot.Messages.Add(msg);
                        }
                    }
                    else
                    {
                        pendingMessages.Add(msg);
                    }
                }

                foreach (SqlError err in e.Errors)
                {
                    RecordMsg(err.Message);
                }
                if (e.Errors.Count == 0 && !string.IsNullOrWhiteSpace(e.Message))
                {
                    RecordMsg(e.Message);
                }
            };

            // Build instrumented T-SQL batch that executes in a single roundtrip with sub-second rollback
            var script = BuildInstrumentedBatch(session);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = script;
            cmd.CommandTimeout = 120; // 2 min max for recording

            session.RecordedSteps.Clear();
            session.StepSnapshots.Clear();

            // Initialize variables with input parameter values
            foreach (var p in session.Parameters)
            {
                currentVars[p.Name] = new SpVariableInfo
                {
                    Name = p.Name,
                    DataType = p.DataType,
                    Value = p.Value ?? "NULL",
                    IsParameter = true,
                    IsOutput = p.IsOutput
                };
            }
            currentVars["@@ROWCOUNT"] = new SpVariableInfo
            {
                Name = "@@ROWCOUNT",
                DataType = "INT",
                Value = "0",
                IsSystem = true
            };

            // Pre-seed Snapshot 0 (Initial state before any statement executes)
            var initialStmt = session.Statements.Count > 0 ? session.Statements[0] : null;
            var snap0 = new SpDebugStepSnapshot
            {
                StepIndex = 0,
                LineNumber = initialStmt?.LineNumber ?? 1,
                EndLineNumber = initialStmt?.EndLineNumber ?? 1,
                StatementText = initialStmt?.StatementText ?? "",
                StatementType = initialStmt?.StatementType ?? "START",
                DurationMs = 0
            };
            foreach (var kv in currentVars)
            {
                snap0.Variables[kv.Key] = new SpVariableInfo
                {
                    Name = kv.Value.Name,
                    DataType = kv.Value.DataType,
                    Value = kv.Value.Value,
                    PreviousValue = null,
                    IsParameter = kv.Value.IsParameter,
                    IsOutput = kv.Value.IsOutput,
                    IsSystem = kv.Value.IsSystem
                };
            }
            session.RecordedSteps.Add(snap0);
            session.StepSnapshots[0] = snap0;
            currentSnapshot = null; // Baseline snap0 remains clean with 0 messages

            using (ct.Register(() =>
            {
                try { cmd.Cancel(); } catch { }
            }))
            {
                using var reader = await cmd.ExecuteReaderAsync(ct);

                do
                {
                    int fieldCount = reader.FieldCount;
                    if (fieldCount == 0) continue;

                    string firstCol = reader.GetName(0);

                    // 1. Step Marker: Step {stepId} is executing
                    if (firstCol.Equals("__EXPLOREDB_STEP__", StringComparison.OrdinalIgnoreCase))
                    {
                        if (await reader.ReadAsync(ct))
                        {
                            currentStepId = Convert.ToInt32(reader[0]);
                        }

                        var stmt = session.Statements.FirstOrDefault(s => s.StepIndex == currentStepId);
                        var prevSnap = session.RecordedSteps.Count > 0 ? session.RecordedSteps[^1] : snap0;

                        var newSnap = new SpDebugStepSnapshot
                        {
                            StepIndex = currentStepId,
                            LineNumber = stmt?.LineNumber ?? prevSnap.LineNumber,
                            EndLineNumber = stmt?.EndLineNumber ?? prevSnap.EndLineNumber,
                            StatementText = stmt?.StatementText ?? "",
                            StatementType = stmt?.StatementType ?? "STATEMENT",
                            DurationMs = stopwatch.ElapsedMilliseconds,
                            Messages = new List<string>()
                        };

                        CloneSnapshotState(prevSnap, newSnap);

                        if (pendingMessages.Count > 0)
                        {
                            foreach (var pMsg in pendingMessages)
                            {
                                if (!newSnap.Messages.Contains(pMsg))
                                {
                                    newSnap.Messages.Add(pMsg);
                                }
                            }
                            pendingMessages.Clear();
                        }

                        session.RecordedSteps.Add(newSnap);
                        session.StepSnapshots[currentStepId] = newSnap;
                        currentSnapshot = newSnap;
                        continue;
                    }

                    // 2. Temp Table probe
                    if (firstCol.Equals("__EXPLOREDB_TEMP_NAME__", StringComparison.OrdinalIgnoreCase))
                    {
                        string? ttName = null;
                        int totalRows = 0;
                        if (await reader.ReadAsync(ct))
                        {
                            ttName = reader.GetString(0);
                            totalRows = Convert.ToInt32(reader[1]);
                        }

                        if (await reader.NextResultAsync(ct) && ttName != null)
                        {
                            var ttInfo = new SpTempTableInfo
                            {
                                Name = ttName,
                                TotalRowCount = totalRows
                            };
                            int fCount = reader.FieldCount;
                            for (int c = 0; c < fCount; c++)
                            {
                                ttInfo.Columns.Add(reader.GetName(c));
                            }
                            int ttRowCount = 0;
                            while (await reader.ReadAsync(ct))
                            {
                                if (++ttRowCount <= 500)
                                {
                                    var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                                    for (int c = 0; c < fCount; c++)
                                    {
                                        row[ttInfo.Columns[c]] = await reader.IsDBNullAsync(c, ct) ? null : reader.GetValue(c);
                                    }
                                    ttInfo.Rows.Add(row);
                                }
                            }

                            var targetSnap = currentSnapshot ?? (session.RecordedSteps.Count > 0 ? session.RecordedSteps[^1] : snap0);
                            targetSnap.TempTables.RemoveAll(t => t.Name.Equals(ttName, StringComparison.OrdinalIgnoreCase));
                            targetSnap.TempTables.Add(ttInfo);
                        }
                        continue;
                    }

                    // 3. Variables Probe
                    if (firstCol.Equals("__EXPLOREDB_VAR_NAME__", StringComparison.OrdinalIgnoreCase))
                    {
                        var targetSnap = currentSnapshot ?? (session.RecordedSteps.Count > 0 ? session.RecordedSteps[^1] : snap0);
                        string? stepRowCountStr = null;
                        while (await reader.ReadAsync(ct))
                        {
                            var vName = reader.GetString(0);
                            var vType = reader.FieldCount > 1 && !reader.IsDBNull(1) ? reader.GetString(1) : "VARCHAR(50)";
                            var vVal = reader.FieldCount > 2 && !reader.IsDBNull(2) ? reader.GetString(2) : "NULL";

                            if (string.Equals(vName, "@@ROWCOUNT", StringComparison.OrdinalIgnoreCase))
                            {
                                stepRowCountStr = vVal;
                            }

                            var prevVal = currentVars.TryGetValue(vName, out var existingVar) ? existingVar.Value : null;
                            var matchingParam = session.Parameters.FirstOrDefault(p => p.Name.Equals(vName, StringComparison.OrdinalIgnoreCase));
                            var updatedVar = new SpVariableInfo
                            {
                                Name = vName,
                                DataType = vType,
                                Value = vVal,
                                PreviousValue = prevVal,
                                IsParameter = matchingParam != null,
                                IsOutput = matchingParam?.IsOutput ?? false,
                                IsSystem = vName.StartsWith("@@", StringComparison.Ordinal)
                            };
                            currentVars[vName] = updatedVar;
                            targetSnap.Variables[vName] = updatedVar;
                        }

                        if (currentSnapshot != null &&
                            stepRowCountStr != null &&
                            long.TryParse(stepRowCountStr, out long rowCountVal))
                        {
                            var rowCountMsg = FormatRowCountMessage(currentSnapshot.LineNumber, currentSnapshot.StatementType, rowCountVal);
                            if (rowCountMsg != null)
                            {
                                session.ExecutionMessages.Add(rowCountMsg);
                                if (!currentSnapshot.Messages.Contains(rowCountMsg))
                                {
                                    currentSnapshot.Messages.Add(rowCountMsg);
                                }
                            }
                        }

                        continue;
                    }

                    // 4. Real user SELECT result set
                    var activeStmt = session.Statements.FirstOrDefault(s => s.StepIndex == currentStepId);
                    var rsInfo = new SpResultSetInfo
                    {
                        StepIndex = currentStepId,
                        LineNumber = activeStmt?.LineNumber ?? 0,
                        StatementSummary = activeStmt?.StatementText?.Trim() ?? ""
                    };
                    for (int i = 0; i < fieldCount; i++)
                    {
                        var colName = reader.GetName(i);
                        rsInfo.Columns.Add(string.IsNullOrEmpty(colName) ? $"Column{i}" : colName);
                    }

                    int rowLimit = 500; // Cap to 500 preview rows to protect RAM
                    int rowCount = 0;
                    while (await reader.ReadAsync(ct))
                    {
                        if (++rowCount <= rowLimit)
                        {
                            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                            for (int i = 0; i < fieldCount; i++)
                            {
                                row[rsInfo.Columns[i]] = await reader.IsDBNullAsync(i, ct) ? null : reader.GetValue(i);
                            }
                            rsInfo.Rows.Add(row);
                        }
                    }
                    rsInfo.TotalRowCount = rowCount;

                    var rsTargetSnap = currentSnapshot ?? (session.RecordedSteps.Count > 0 ? session.RecordedSteps[^1] : snap0);
                    rsTargetSnap.ResultSets.Add(rsInfo);
                }
                while (await reader.NextResultAsync(ct));
            }

            // Append final Completed snapshot
            var lastSnap = session.RecordedSteps.Count > 0 ? session.RecordedSteps[^1] : snap0;
            var lastStmt = session.Statements.Count > 0 ? session.Statements[^1] : null;
            var snapCompleted = new SpDebugStepSnapshot
            {
                StepIndex = session.Statements.Count,
                LineNumber = lastStmt?.EndLineNumber ?? 1,
                EndLineNumber = lastStmt?.EndLineNumber ?? 1,
                StatementText = "Execution Completed",
                StatementType = "COMPLETED",
                DurationMs = stopwatch.ElapsedMilliseconds,
                Messages = new List<string>(session.ExecutionMessages)
            };
            CloneSnapshotState(lastSnap, snapCompleted);
            session.RecordedSteps.Add(snapCompleted);

            // Pre-execution baseline must never have messages
            snap0.Messages.Clear();

            session.IsRecorded = true;
            session.CurrentStepIndex = 0;
            stopwatch.Stop();
            session.TotalServerExecutionMs = stopwatch.ElapsedMilliseconds;
            return true;
        }
        catch (OperationCanceledException)
        {
            session.ErrorMessage = "Debug recording was cancelled.";
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during stored procedure debug recording");
            session.ErrorMessage = $"Execution Error: {ex.Message}";
            return false;
        }
        finally
        {
            session.IsRecording = false;
            _activeConnection = null;
        }
    }

    private static void CloneSnapshotState(SpDebugStepSnapshot source, SpDebugStepSnapshot target)
    {
        foreach (var kv in source.Variables)
        {
            target.Variables[kv.Key] = new SpVariableInfo
            {
                Name = kv.Value.Name,
                DataType = kv.Value.DataType,
                Value = kv.Value.Value,
                PreviousValue = kv.Value.Value,
                IsParameter = kv.Value.IsParameter,
                IsOutput = kv.Value.IsOutput,
                IsSystem = kv.Value.IsSystem
            };
        }

        foreach (var tt in source.TempTables)
        {
            var cloneTt = new SpTempTableInfo
            {
                Name = tt.Name,
                TotalRowCount = tt.TotalRowCount,
                Columns = new List<string>(tt.Columns)
            };
            foreach (var r in tt.Rows)
            {
                cloneTt.Rows.Add(new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase));
            }
            target.TempTables.Add(cloneTt);
        }

        foreach (var rs in source.ResultSets)
        {
            var cloneRs = new SpResultSetInfo
            {
                StepIndex = rs.StepIndex,
                LineNumber = rs.LineNumber,
                StatementSummary = rs.StatementSummary,
                Columns = new List<string>(rs.Columns),
                Rows = new List<IDictionary<string, object?>>(rs.Rows),
                TotalRowCount = rs.TotalRowCount
            };
            target.ResultSets.Add(cloneRs);
        }

        foreach (var msg in source.Messages)
        {
            if (!target.Messages.Contains(msg))
            {
                target.Messages.Add(msg);
            }
        }
    }

    private string BuildInstrumentedBatch(SpDebugSessionState session)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SET NOCOUNT ON;");
        sb.AppendLine("SET LOCK_TIMEOUT 5000;");
        sb.AppendLine("SET XACT_ABORT ON;");
        sb.AppendLine();

        // 1. Begin Sandbox Transaction
        sb.AppendLine("-- [EXPLOREDB DEBUG SANDBOX: DRY RUN]");
        sb.AppendLine("BEGIN TRANSACTION;");
        sb.AppendLine("DECLARE @__exploredb_rowcount__ INT = 0;");
        sb.AppendLine();

        // 2. Declare and initialize parameters
        foreach (var p in session.Parameters)
        {
            var val = string.IsNullOrWhiteSpace(p.Value) ? "NULL" : p.Value.Trim();
            if (!val.Equals("NULL", StringComparison.OrdinalIgnoreCase) &&
                (p.DataType.Contains("CHAR", StringComparison.OrdinalIgnoreCase) ||
                 p.DataType.Contains("DATE", StringComparison.OrdinalIgnoreCase) ||
                 p.DataType.Contains("TIME", StringComparison.OrdinalIgnoreCase)) &&
                !val.StartsWith("'"))
            {
                val = $"'{val.Replace("'", "''")}'";
            }
            sb.AppendLine($"DECLARE {p.Name} {p.DataType} = {val};");
        }
        sb.AppendLine();

        // Collect all variable names and types (parameters + declared)
        var varTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in session.Parameters)
        {
            varTypes[p.Name] = p.DataType;
        }

        var allTempTables = new List<string>();
        var allTableVars = new List<string>();

        // 3. Emit statements with AST branch nesting
        if (session.BodyStatementList != null)
        {
            EmitStatements(sb, session.BodyStatementList, session, varTypes, allTempTables, allTableVars);
        }
        else
        {
            for (int i = 0; i < session.Statements.Count; i++)
            {
                var stmt = session.Statements[i];
                ExtractDeclaredVarsWithTypes(stmt.StatementText, varTypes);
                TrackTempTables(stmt.StatementText, allTempTables);
                TrackTableVariables(stmt.StatementText, allTableVars);

                sb.AppendLine($"-- STEP {stmt.StepIndex}: Line {stmt.LineNumber}");
                sb.AppendLine($"SELECT {stmt.StepIndex} AS [__EXPLOREDB_STEP__];");
                sb.AppendLine();

                sb.AppendLine(stmt.StatementText.TrimEnd(';'));
                sb.AppendLine(";");
                sb.AppendLine("SET @__exploredb_rowcount__ = @@ROWCOUNT;");
                sb.AppendLine();

                EmitProbes(sb, varTypes, allTempTables, allTableVars);
            }
        }

        // 4. Guaranteed Safety Rollback in all cases
        sb.AppendLine("-- [EXPLOREDB DEBUG FINISH: MANDATORY ROLLBACK]");
        sb.AppendLine("IF @@TRANCOUNT > 0");
        sb.AppendLine("BEGIN");
        sb.AppendLine("    ROLLBACK TRANSACTION;");
        sb.AppendLine("END;");

        return sb.ToString();
    }

    private void EmitStatements(StringBuilder sb, StatementList? statementList, SpDebugSessionState session, Dictionary<string, string> varTypes, List<string> allTempTables, List<string> allTableVars)
    {
        if (statementList == null || statementList.Statements == null) return;
        foreach (var stmt in statementList.Statements)
        {
            EmitStatementOrBlock(sb, stmt, session, varTypes, allTempTables, allTableVars);
        }
    }

    private void EmitStatementOrBlock(StringBuilder sb, TSqlStatement stmt, SpDebugSessionState session, Dictionary<string, string> varTypes, List<string> allTempTables, List<string> allTableVars)
    {
        if (stmt is BeginEndBlockStatement block)
        {
            sb.AppendLine("BEGIN");
            EmitStatements(sb, block.StatementList, session, varTypes, allTempTables, allTableVars);
            sb.AppendLine("END;");
            return;
        }

        if (stmt is TryCatchStatement tc)
        {
            sb.AppendLine("BEGIN TRY");
            EmitStatements(sb, tc.TryStatements, session, varTypes, allTempTables, allTableVars);
            sb.AppendLine("END TRY");
            sb.AppendLine("BEGIN CATCH");
            EmitStatements(sb, tc.CatchStatements, session, varTypes, allTempTables, allTableVars);
            sb.AppendLine("END CATCH;");
            return;
        }

        if (stmt is IfStatement ifStmt)
        {
            var ifStep = session.Statements.FirstOrDefault(s => s.LineNumber == ifStmt.StartLine && s.Column == ifStmt.StartColumn && s.StatementType == "IF")
                         ?? session.Statements.FirstOrDefault(s => s.LineNumber == ifStmt.StartLine && s.StatementType == "IF");
            int ifStepId = ifStep?.StepIndex ?? 0;

            sb.AppendLine($"-- STEP {ifStepId}: Line {ifStmt.StartLine} (IF Condition)");
            sb.AppendLine($"SELECT {ifStepId} AS [__EXPLOREDB_STEP__];");
            sb.AppendLine();

            var condText = ExtractIfPredicateText(ifStmt, session.ProcedureDefinition, rewriteRowCount: true);
            sb.AppendLine($"IF {condText}");
            sb.AppendLine("BEGIN");

            if (ifStmt.ThenStatement is BeginEndBlockStatement thenBlock)
            {
                EmitStatements(sb, thenBlock.StatementList, session, varTypes, allTempTables, allTableVars);
            }
            else if (ifStmt.ThenStatement != null)
            {
                EmitStatementOrBlock(sb, ifStmt.ThenStatement, session, varTypes, allTempTables, allTableVars);
            }

            sb.AppendLine("END");

            if (ifStmt.ElseStatement != null)
            {
                sb.AppendLine("ELSE");
                sb.AppendLine("BEGIN");

                if (ifStmt.ElseStatement is BeginEndBlockStatement elseBlock)
                {
                    EmitStatements(sb, elseBlock.StatementList, session, varTypes, allTempTables, allTableVars);
                }
                else if (ifStmt.ElseStatement != null)
                {
                    EmitStatementOrBlock(sb, ifStmt.ElseStatement, session, varTypes, allTempTables, allTableVars);
                }

                sb.AppendLine("END");
            }
            sb.AppendLine(";");
            return;
        }

        // Normal statement
        var stmtText = ExtractFragmentText(stmt, session.ProcedureDefinition);
        if (string.IsNullOrWhiteSpace(stmtText)) return;

        ExtractDeclaredVarsFromAst(stmt, varTypes);
        TrackTempTablesFromAst(stmt, allTempTables);
        TrackTableVariablesFromAst(stmt, allTableVars);

        var stmtType = SpDebuggerService.GetStatementTypeName(stmt);
        var step = session.Statements.FirstOrDefault(s => s.LineNumber == stmt.StartLine && s.Column == stmt.StartColumn && s.StatementType == stmtType)
                   ?? session.Statements.FirstOrDefault(s => s.LineNumber == stmt.StartLine && s.StatementType == stmtType);
        int stepId = step?.StepIndex ?? 0;

        sb.AppendLine($"-- STEP {stepId}: Line {stmt.StartLine} ({stmtType})");
        sb.AppendLine($"SELECT {stepId} AS [__EXPLOREDB_STEP__];");
        sb.AppendLine();

        var emittedStmtText = stmt is WhileStatement
            ? stmtText
            : ExtractFragmentTextWithRowCount(stmt, session.ProcedureDefinition);
        sb.AppendLine(emittedStmtText.TrimEnd(';'));
        sb.AppendLine(";");

        bool preservesRowCount = stmt is DeclareVariableStatement declStmt && declStmt.Declarations.All(d => d.Value == null);
        if (!preservesRowCount)
        {
            sb.AppendLine("SET @__exploredb_rowcount__ = @@ROWCOUNT;");
        }
        sb.AppendLine();

        EmitProbes(sb, varTypes, allTempTables, allTableVars);
    }

    private static void TrackTempTablesFromAst(TSqlStatement stmt, List<string> allTempTables)
    {
        var tokens = stmt.ScriptTokenStream;
        if (tokens != null && stmt.FirstTokenIndex >= 0 && stmt.LastTokenIndex >= stmt.FirstTokenIndex &&
            stmt.LastTokenIndex < tokens.Count)
        {
            for (int i = stmt.FirstTokenIndex; i <= stmt.LastTokenIndex; i++)
            {
                var tok = tokens[i];
                if (tok.TokenType == TSqlTokenType.Identifier &&
                    !string.IsNullOrEmpty(tok.Text) &&
                    tok.Text[0] == '#' &&
                    !allTempTables.Contains(tok.Text, StringComparer.OrdinalIgnoreCase))
                {
                    allTempTables.Add(tok.Text);
                }
            }
        }
    }

    private static void TrackTableVariablesFromAst(TSqlStatement stmt, List<string> allTableVars)
    {
        if (stmt is DeclareTableVariableStatement tableDecl)
        {
            var varName = tableDecl.Body?.VariableName?.Value;
            if (!string.IsNullOrWhiteSpace(varName) &&
                !allTableVars.Contains(varName, StringComparer.OrdinalIgnoreCase))
            {
                allTableVars.Add(varName);
            }
        }
    }

    private static void ExtractDeclaredVarsFromAst(TSqlStatement stmt, Dictionary<string, string> varTypes)
    {
        if (stmt is not DeclareVariableStatement declStmt || declStmt.Declarations == null) return;

        foreach (var decl in declStmt.Declarations)
        {
            var varName = decl.VariableName?.Value;
            if (string.IsNullOrWhiteSpace(varName)) continue;

            if (decl.DataType is SqlDataTypeReference sdt && sdt.SqlDataTypeOption == SqlDataTypeOption.Cursor)
            {
                continue;
            }

            if (!varTypes.ContainsKey(varName))
            {
                varTypes[varName] = GetDataTypeString(decl.DataType);
            }
        }
    }

    private static void TrackTempTables(string text, List<string> allTempTables)
    {
        var ttMatches = System.Text.RegularExpressions.Regex.Matches(text, @"(?<!\w)#[a-zA-Z0-9_]+");
        foreach (System.Text.RegularExpressions.Match match in ttMatches)
        {
            if (!allTempTables.Contains(match.Value, StringComparer.OrdinalIgnoreCase))
            {
                allTempTables.Add(match.Value);
            }
        }
    }

    private static void TrackTableVariables(string text, List<string> allTableVars)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var matches = System.Text.RegularExpressions.Regex.Matches(
            text,
            @"(?i)(?:DECLARE\s+|,)\s*(@[a-zA-Z0-9_]+)\s+(?:AS\s+)?TABLE\b");
        foreach (System.Text.RegularExpressions.Match match in matches)
        {
            var varName = match.Groups[1].Value;
            if (!allTableVars.Contains(varName, StringComparer.OrdinalIgnoreCase))
            {
                allTableVars.Add(varName);
            }
        }
    }

    private static void EmitProbes(StringBuilder sb, Dictionary<string, string> varTypes, List<string> allTempTables, List<string> allTableVars)
    {
        sb.AppendLine("SELECT [__EXPLOREDB_VAR_NAME__], [DataType], [Val] FROM (");
        sb.AppendLine("  SELECT '@@ROWCOUNT' AS [__EXPLOREDB_VAR_NAME__], 'INT' AS [DataType], TRY_CONVERT(NVARCHAR(4000), @__exploredb_rowcount__) AS [Val]");
        foreach (var kvp in varTypes)
        {
            var varName = kvp.Key;
            var dataType = kvp.Value.Replace("'", "''");
            sb.AppendLine($"  UNION ALL SELECT '{varName}' AS [__EXPLOREDB_VAR_NAME__], '{dataType}' AS [DataType], TRY_CONVERT(NVARCHAR(4000), {varName}) AS [Val]");
        }
        sb.AppendLine(") AS [_vars];");

        foreach (var tt in allTempTables)
        {
            sb.AppendLine($"IF OBJECT_ID('tempdb..{tt}') IS NOT NULL");
            sb.AppendLine("BEGIN");
            sb.AppendLine($"    SELECT '{tt}' AS [__EXPLOREDB_TEMP_NAME__], COUNT_BIG(*) AS [TotalRows] FROM {tt};");
            sb.AppendLine($"    SELECT TOP 500 * FROM {tt};");
            sb.AppendLine("END;");
        }

        foreach (var tv in allTableVars)
        {
            sb.AppendLine($"SELECT '{tv}' AS [__EXPLOREDB_TEMP_NAME__], COUNT_BIG(*) AS [TotalRows] FROM {tv};");
            sb.AppendLine($"SELECT TOP 500 * FROM {tv};");
        }

        sb.AppendLine();
    }

    internal static string ExtractFragmentText(TSqlFragment fragment, string fullScript)
    {
        if (fragment.StartOffset >= 0 && fragment.FragmentLength > 0 &&
            fragment.StartOffset + fragment.FragmentLength <= fullScript.Length)
        {
            return fullScript.Substring(fragment.StartOffset, fragment.FragmentLength).Trim();
        }
        return string.Empty;
    }

    internal static string ExtractIfPredicateText(IfStatement ifStmt, string fullScript, bool rewriteRowCount = false)
    {
        if (ifStmt.Predicate == null) return string.Empty;

        // ScriptDom's ExistsPredicate has StartOffset/FirstTokenIndex pointing to '(' rather than 'EXISTS'.
        // Starting from the first non-trivia token after 'IF' through Predicate.LastTokenIndex keeps keywords like 'EXISTS'.
        var tokens = ifStmt.ScriptTokenStream;
        if (tokens != null && ifStmt.FirstTokenIndex >= 0 && ifStmt.Predicate.LastTokenIndex >= 0 &&
            ifStmt.Predicate.LastTokenIndex < tokens.Count)
        {
            int startIdx = ifStmt.FirstTokenIndex + 1;
            while (startIdx <= ifStmt.Predicate.LastTokenIndex &&
                   (tokens[startIdx].TokenType == TSqlTokenType.WhiteSpace ||
                    tokens[startIdx].TokenType == TSqlTokenType.SingleLineComment ||
                    tokens[startIdx].TokenType == TSqlTokenType.MultilineComment))
            {
                startIdx++;
            }

            if (startIdx <= ifStmt.Predicate.LastTokenIndex)
            {
                int startOffset = tokens[startIdx].Offset;
                var lastTok = tokens[ifStmt.Predicate.LastTokenIndex];
                int endOffset = lastTok.Offset + (lastTok.Text?.Length ?? 0);
                if (startOffset >= 0 && endOffset > startOffset && endOffset <= fullScript.Length)
                {
                    return ExtractSliceWithRowCount(fullScript, tokens, startIdx, ifStmt.Predicate.LastTokenIndex, startOffset, endOffset, rewriteRowCount);
                }
            }
        }

        return ExtractFragmentText(ifStmt.Predicate, fullScript);
    }

    internal static string ExtractFragmentTextWithRowCount(TSqlFragment fragment, string fullScript)
    {
        if (fragment.StartOffset < 0 || fragment.FragmentLength <= 0 ||
            fragment.StartOffset + fragment.FragmentLength > fullScript.Length)
        {
            return string.Empty;
        }

        int startOffset = fragment.StartOffset;
        int endOffset = startOffset + fragment.FragmentLength;
        return ExtractSliceWithRowCount(
            fullScript,
            fragment.ScriptTokenStream,
            fragment.FirstTokenIndex,
            fragment.LastTokenIndex,
            startOffset,
            endOffset,
            rewriteRowCount: true);
    }

    private static string ExtractSliceWithRowCount(
        string fullScript,
        IList<TSqlParserToken>? tokens,
        int firstTokenIndex,
        int lastTokenIndex,
        int startOffset,
        int endOffset,
        bool rewriteRowCount)
    {
        if (!rewriteRowCount || tokens == null || firstTokenIndex < 0 || lastTokenIndex < firstTokenIndex || lastTokenIndex >= tokens.Count)
        {
            return fullScript.Substring(startOffset, endOffset - startOffset).Trim();
        }

        StringBuilder? sb = null;
        int cursor = startOffset;

        for (int i = firstTokenIndex; i <= lastTokenIndex; i++)
        {
            var tok = tokens[i];
            if (tok.TokenType == TSqlTokenType.Variable &&
                string.Equals(tok.Text, "@@ROWCOUNT", StringComparison.OrdinalIgnoreCase) &&
                tok.Offset >= cursor &&
                tok.Offset + tok.Text.Length <= endOffset)
            {
                sb ??= new StringBuilder(endOffset - startOffset + 32);
                sb.Append(fullScript, cursor, tok.Offset - cursor);
                sb.Append("@__exploredb_rowcount__");
                cursor = tok.Offset + tok.Text.Length;
            }
        }

        if (sb == null)
        {
            return fullScript.Substring(startOffset, endOffset - startOffset).Trim();
        }

        if (cursor < endOffset)
        {
            sb.Append(fullScript, cursor, endOffset - cursor);
        }

        return sb.ToString().Trim();
    }

    private static string? FormatRowCountMessage(int lineNumber, string statementType, long rowCount)
    {
        if (string.IsNullOrEmpty(statementType)) return null;

        string upperType = statementType.ToUpperInvariant();
        string noun = rowCount == 1 ? "row" : "rows";
        return upperType switch
        {
            "SELECT" => $"Line {lineNumber} (SELECT): {rowCount:N0} {noun} selected",
            "INSERT" or "UPDATE" or "DELETE" or "MERGE" => $"Line {lineNumber} ({upperType}): {rowCount:N0} {noun} affected",
            _ => null
        };
    }

    internal static string GetStatementTypeName(TSqlStatement stmt) => stmt switch
    {
        SelectStatement => "SELECT",
        UpdateStatement => "UPDATE",
        InsertStatement => "INSERT",
        DeleteStatement => "DELETE",
        MergeStatement => "MERGE",
        SetVariableStatement => "SET",
        ExecuteStatement => "EXECUTE",
        DeclareVariableStatement => "DECLARE",
        DeclareTableVariableStatement => "DECLARE",
        CreateTableStatement => "CREATE TABLE",
        IfStatement => "IF",
        WhileStatement => "WHILE",
        BeginEndBlockStatement => "BLOCK",
        PrintStatement => "PRINT",
        _ => "STATEMENT"
    };

    internal static string GetDataTypeString(DataTypeReference? dt)
    {
        if (dt == null) return "VARCHAR(50)";
        if (dt is SqlDataTypeReference sdt)
        {
            var name = sdt.SqlDataTypeOption.ToString().ToUpper();
            if (sdt.Parameters.Count == 1)
            {
                return $"{name}({sdt.Parameters[0].Value})";
            }
            if (sdt.Parameters.Count == 2)
            {
                return $"{name}({sdt.Parameters[0].Value},{sdt.Parameters[1].Value})";
            }
            return name;
        }
        if (dt is XmlDataTypeReference)
        {
            return "XML";
        }
        if (dt is UserDataTypeReference udt)
        {
            return udt.Name?.BaseIdentifier?.Value ?? "VARCHAR(50)";
        }
        return "VARCHAR(50)";
    }

    private static void ExtractDeclaredVarsWithTypes(string text, Dictionary<string, string> varTypes)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!text.TrimStart().StartsWith("DECLARE", StringComparison.OrdinalIgnoreCase)) return;

        // Strip leading DECLARE
        var declContent = text.TrimStart();
        if (declContent.Length > 7)
        {
            declContent = declContent.Substring(7).Trim();
        }

        // Split by comma at the top level
        var parts = declContent.Split(',');
        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (part.StartsWith("@"))
            {
                var tokens = part.Split(new[] { ' ', '\t', '\r', '\n', '=', ';', '(' }, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 1)
                {
                    var varName = tokens[0].TrimEnd(';', ',');
                    // Exclude table variables (including AS TABLE and multi-line TABLE\r\n()
                    if (tokens.Length >= 2 &&
                        (tokens[1].Equals("TABLE", StringComparison.OrdinalIgnoreCase) ||
                         (tokens[1].Equals("AS", StringComparison.OrdinalIgnoreCase) && tokens.Length >= 3 && tokens[2].Equals("TABLE", StringComparison.OrdinalIgnoreCase))))
                    {
                        continue;
                    }
                    var dataType = tokens.Length >= 2 ? tokens[1].TrimEnd(';', ',') : "VARCHAR(50)";
                    if (!varTypes.ContainsKey(varName))
                    {
                        varTypes[varName] = dataType;
                    }
                }
            }
        }
    }

    public void CancelRecording()
    {
        try
        {
            _activeCts?.Cancel();
        }
        catch { }
    }

    public void DisposeActiveSession()
    {
        CancelRecording();
        if (_activeSession != null)
        {
            _activeSession.ClearMemory();
            _activeSession = null;
        }
    }

    private void DisposeActiveCts()
    {
        if (_activeCts != null)
        {
            try { _activeCts.Dispose(); } catch { }
            _activeCts = null;
        }
    }

    public void Dispose()
    {
        DisposeActiveSession();
        DisposeActiveCts();
        if (_activeConnection != null)
        {
            try { _activeConnection.Close(); _activeConnection.Dispose(); } catch { }
            _activeConnection = null;
        }
        GC.SuppressFinalize(this);
    }
}

internal class ProcedureAstVisitor : TSqlFragmentVisitor
{
    private readonly string _fullScript;
    public List<SpParameterInput> Parameters { get; } = new();
    public List<SpStatementStep> Statements { get; } = new();
    public List<SpPreFlightWarning> Warnings { get; } = new();
    public StatementList? BodyStatementList { get; private set; }

    public ProcedureAstVisitor(string fullScript)
    {
        _fullScript = fullScript;
    }

    public override void ExplicitVisit(CreateProcedureStatement node)
    {
        BodyStatementList = node.StatementList;
        ExtractHeader(node.Parameters);
        ExtractStatements(node.StatementList);
        base.ExplicitVisit(node);
    }

    public override void ExplicitVisit(AlterProcedureStatement node)
    {
        BodyStatementList = node.StatementList;
        ExtractHeader(node.Parameters);
        ExtractStatements(node.StatementList);
        base.ExplicitVisit(node);
    }

    public override void ExplicitVisit(CreateOrAlterProcedureStatement node)
    {
        BodyStatementList = node.StatementList;
        ExtractHeader(node.Parameters);
        ExtractStatements(node.StatementList);
        base.ExplicitVisit(node);
    }

    private void ExtractHeader(IList<ProcedureParameter> parameters)
    {
        if (parameters == null) return;
        foreach (var p in parameters)
        {
            var pName = p.VariableName?.Value ?? string.Empty;
            if (string.IsNullOrEmpty(pName)) continue;

            var typeName = GetDataTypeString(p.DataType);
            var isOutput = p.Modifier == ParameterModifier.Output;
            string? defVal = null;
            if (p.Value is Literal lit)
            {
                defVal = lit.Value;
            }

            Parameters.Add(new SpParameterInput
            {
                Name = pName,
                DataType = typeName,
                IsOutput = isOutput,
                HasDefault = defVal != null,
                DefaultValue = defVal,
                Value = defVal
            });
        }
    }

    private void ExtractStatements(StatementList? statementList)
    {
        if (statementList == null || statementList.Statements == null) return;

        foreach (var stmt in statementList.Statements)
        {
            ExtractStatement(stmt);
        }
    }

    private void ExtractStatement(TSqlStatement stmt)
    {
        if (stmt is BeginEndBlockStatement block)
        {
            if (block.StatementList != null)
            {
                ExtractStatements(block.StatementList);
            }
            return;
        }

        if (stmt is TryCatchStatement tc)
        {
            if (tc.TryStatements != null)
            {
                ExtractStatements(tc.TryStatements);
            }
            if (tc.CatchStatements != null)
            {
                ExtractStatements(tc.CatchStatements);
            }
            return;
        }

        if (stmt is IfStatement ifStmt)
        {
            ScanForWarnings(ifStmt);

            // 1. Register step for the IF condition itself
            var ifStartLine = ifStmt.StartLine;
            var predEndLine = ifStmt.Predicate.StartLine + (ExtractFragmentText(ifStmt.Predicate).Split('\n').Length - 1);
            var ifCondLength = (ifStmt.Predicate.StartOffset + ifStmt.Predicate.FragmentLength) - ifStmt.StartOffset;
            var ifCondText = ifCondLength > 0 && ifStmt.StartOffset + ifCondLength <= _fullScript.Length
                ? _fullScript.Substring(ifStmt.StartOffset, ifCondLength).Trim()
                : $"IF {ExtractFragmentText(ifStmt.Predicate)}";

            Statements.Add(new SpStatementStep
            {
                StepIndex = Statements.Count,
                LineNumber = ifStartLine,
                EndLineNumber = predEndLine >= ifStartLine ? predEndLine : ifStartLine,
                Column = ifStmt.StartColumn,
                StatementText = ifCondText,
                StatementType = "IF"
            });

            // 2. Extract then branch statements
            if (ifStmt.ThenStatement is BeginEndBlockStatement thenBlock)
            {
                ExtractStatements(thenBlock.StatementList);
            }
            else if (ifStmt.ThenStatement != null)
            {
                ExtractStatement(ifStmt.ThenStatement);
            }

            // 3. Extract else branch statements
            if (ifStmt.ElseStatement is BeginEndBlockStatement elseBlock)
            {
                ExtractStatements(elseBlock.StatementList);
            }
            else if (ifStmt.ElseStatement != null)
            {
                ExtractStatement(ifStmt.ElseStatement);
            }
            return;
        }

        ScanForWarnings(stmt);

        var startLine = stmt.StartLine;
        var text = ExtractFragmentText(stmt);
        if (string.IsNullOrWhiteSpace(text)) return;

        var lineCount = text.Split('\n').Length - 1;
        var endLine = startLine + lineCount;
        var stmtType = SpDebuggerService.GetStatementTypeName(stmt);

        string? childSchema = null;
        string? childProcName = null;
        var childArgs = new List<SpExecParamArg>();

        if (stmt is ExecuteStatement execStmt && execStmt.ExecuteSpecification?.ExecutableEntity is ExecutableProcedureReference procRef)
        {
            var procObj = procRef.ProcedureReference?.ProcedureReference?.Name;
            if (procObj != null)
            {
                childSchema = procObj.SchemaIdentifier?.Value;
                childProcName = procObj.BaseIdentifier?.Value ?? "";

                if (procRef.Parameters != null)
                {
                    foreach (var p in procRef.Parameters)
                    {
                        var argName = p.Variable?.Name;
                        var argVal = p.ParameterValue != null ? ExtractFragmentText(p.ParameterValue) : string.Empty;
                        childArgs.Add(new SpExecParamArg
                        {
                            ParameterName = argName,
                            ExpressionText = argVal,
                            IsOutput = p.IsOutput
                        });
                    }
                }
            }
        }

        Statements.Add(new SpStatementStep
        {
            StepIndex = Statements.Count,
            LineNumber = startLine,
            EndLineNumber = endLine,
            Column = stmt.StartColumn,
            StatementText = text,
            StatementType = stmtType,
            ExecChildSchema = childSchema,
            ExecChildProcedureName = childProcName,
            ExecChildArgs = childArgs
        });
    }

    private void ScanForWarnings(TSqlStatement stmt)
    {
        var text = ExtractFragmentText(stmt).ToUpperInvariant();
        if (text.Contains("SP_SEND_DBMAIL"))
        {
            Warnings.Add(new SpPreFlightWarning
            {
                RuleName = "External Mail Warning",
                Message = "This procedure contains 'sp_send_dbmail'. External emails cannot be rolled back by transactions.",
                LineNumber = stmt.StartLine,
                Severity = "Danger"
            });
        }
        if (text.Contains("XP_CMDSHELL"))
        {
            Warnings.Add(new SpPreFlightWarning
            {
                RuleName = "Shell Command Warning",
                Message = "This procedure contains 'xp_cmdshell'. OS level commands cannot be rolled back by transactions.",
                LineNumber = stmt.StartLine,
                Severity = "Danger"
            });
        }
        if (text.Contains("COMMIT") && text.Contains("TRAN"))
        {
            Warnings.Add(new SpPreFlightWarning
            {
                RuleName = "Internal Commit Warning",
                Message = "This procedure contains internal 'COMMIT TRANSACTION' statements.",
                LineNumber = stmt.StartLine,
                Severity = "Warning"
            });
        }
    }

    private string ExtractFragmentText(TSqlFragment fragment) => SpDebuggerService.ExtractFragmentText(fragment, _fullScript);

    private static string GetDataTypeString(DataTypeReference? dt) => SpDebuggerService.GetDataTypeString(dt);
}
