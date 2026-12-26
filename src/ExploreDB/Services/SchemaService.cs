using System.Collections.Concurrent;
using System.Data;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
namespace ExploreDB.Services;

public class TableInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public List<ColumnInfo> Columns { get; set; } = new();
    // Relations where this table has the FK (points to parent)
    public List<Relationship> OutgoingKeys { get; set; } = new();
    // Relations where this table is referenced by another (is parent of child)
    public List<Relationship> IncomingKeys { get; set; } = new();

    public List<string> PrimaryKeyColumns => Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList();
    public bool HasSinglePrimaryKey => PrimaryKeyColumns.Count == 1;
    
    // Views that reference this table
    public List<Dependency> ReferencedByViews { get; set; } = new();
    // Stored Procedures that reference this table
    public string? Definition { get; set; }
    public bool IsDefinitionLoaded { get; set; } = false;
    public List<Dependency> ReferencedBySPs { get; set; } = new();
    public List<Dependency> ReferencedByTriggers { get; set; } = new();

    public bool AreDependenciesLoaded { get; set; } = false;

    public List<TableIndexInfo> Indexes { get; set; } = new();
    public bool AreIndexesLoaded { get; set; } = false;

    public override string ToString() => FullName;
}

public class TableIndexColumnInfo
{
    public string Name { get; set; } = string.Empty;
    public int KeyOrdinal { get; set; }
    public bool IsDescending { get; set; }
    public bool IsIncluded { get; set; }
}

public class TableIndexInfo
{
    public string Name { get; set; } = string.Empty;
    public int IndexType { get; set; }
    public string TypeDesc { get; set; } = string.Empty;
    public bool IsUnique { get; set; }
    public bool IsPrimaryKey { get; set; }
    public bool IsUniqueConstraint { get; set; }
    public bool IsDisabled { get; set; }
    public bool HasFilter { get; set; }
    public string? FilterDefinition { get; set; }
    public int FillFactor { get; set; }
    public bool PadIndex { get; set; }
    public bool StatisticsNoRecompute { get; set; }
    public bool IgnoreDupKey { get; set; }
    public bool AllowRowLocks { get; set; } = true;
    public bool AllowPageLocks { get; set; } = true;
    public bool? OptimizeForSequentialKey { get; set; }
    public string? DataCompressionClause { get; set; }
    public List<TableIndexColumnInfo> Columns { get; set; } = new();

    public List<TableIndexColumnInfo> KeyColumns => Columns.Where(c => !c.IsIncluded).OrderBy(c => c.KeyOrdinal).ToList();
    public List<TableIndexColumnInfo> IncludedColumns => Columns.Where(c => c.IsIncluded).OrderBy(c => c.KeyOrdinal).ToList();
}

public class ColumnInfo
{
    public string Name { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public bool IsNullable { get; set; } = true;
    public bool IsIdentity { get; set; } = false;
    public bool IsComputed { get; set; } = false;
    public bool IsPrimaryKey { get; set; } = false;
    public bool IsUnique { get; set; } = false;
    
    // Lineage info (for views)
    public string? SourceSchema { get; set; }
    public string? SourceTable { get; set; }
    public string? SourceColumn { get; set; }
}

public enum RelationshipType
{
    Physical,     // Database constraint from sys.foreign_keys
    Inferred,     // Automatically detected via naming & anchor heuristics
    UserDefined   // Manually specified or confirmed by the user
}

public class Relationship
{
    public string FromTable { get; set; } = string.Empty;
    public string FromColumn { get; set; } = string.Empty;
    public string ToTable { get; set; } = string.Empty; // The table being referenced
    public string ToColumn { get; set; } = string.Empty;
    public bool IsNullable { get; set; } = false; // Whether the FK column allows NULL
    public RelationshipType Type { get; set; } = RelationshipType.Physical;
    public int ConfidenceScore { get; set; } = 100; // 0-100
    public string? MatchReason { get; set; }
}



public sealed record RelationObjectInfo(
    string Schema,
    string Name,
    string FullName,
    bool IsView,
    List<ColumnInfo> Columns,
    List<Relationship> OutgoingKeys,
    List<Relationship> IncomingKeys,
    List<string> PrimaryKeyColumns);

public class Dependency
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => string.IsNullOrEmpty(Schema) ? $"[{Name}]" : $"[{Schema}].[{Name}]";
    public string Type { get; set; } = "Unknown"; // 'Table', 'View', 'Procedure', 'Function', 'Trigger', 'Sequence', etc.
    
    public override string ToString() => FullName;
}

public class ViewInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public List<ColumnInfo> Columns { get; set; } = new();
    // Logical (Virtual / UserDefined) relationships attached via VirtualRelationshipService
    public List<Relationship> OutgoingKeys { get; set; } = new();
    public List<Relationship> IncomingKeys { get; set; } = new();
    
    public List<Dependency> Parents { get; set; } = new(); // What I select from
    public List<Dependency> Children { get; set; } = new(); // What selects from me
    // Stored Procedures and Functions that reference this view
    public List<Dependency> ReferencedBySPs { get; set; } = new();
    
    public bool AreDependenciesLoaded { get; set; } = false;
    public string? Definition { get; set; }
    public bool IsDefinitionLoaded { get; set; } = false;

    public override string ToString() => FullName;
}

public class SpParameter
{
    public string Name { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public bool IsOutput { get; set; } = false;
    public bool HasDefault { get; set; } = false;
    public string? DefaultValue { get; set; }
    public int MaxLength { get; set; } = -1;
    public int Precision { get; set; } = 0;
    public int Scale { get; set; } = 0;

    public string DisplayType
    {
        get
        {
            var type = DataType.ToUpper();
            if (type is "VARCHAR" or "NVARCHAR" or "CHAR" or "NCHAR")
                return MaxLength == -1 ? $"{DataType}(MAX)" : $"{DataType}({MaxLength})";
            if (type is "DECIMAL" or "NUMERIC")
                return $"{DataType}({Precision},{Scale})";
            return DataType;
        }
    }
}

public class SpInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public DateTime? CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }
    public List<SpParameter> Parameters { get; set; } = new();
    // Tables, Views, and SPs this SP references
    public List<Dependency> Dependencies { get; set; } = new();
    // Stored Procedures that reference this SP
    public List<Dependency> ReferencedBySPs { get; set; } = new();

    public bool AreDependenciesLoaded { get; set; } = false;
    public string? Definition { get; set; }
    public bool IsDefinitionLoaded { get; set; } = false;

    public override string ToString() => FullName;
}

public class FunctionParameter
{
    public string Name { get; set; } = string.Empty;
    public string DataType { get; set; } = string.Empty;
    public bool IsOutput { get; set; } = false;
    public int MaxLength { get; set; } = -1;
    public int Precision { get; set; } = 0;
    public int Scale { get; set; } = 0;

    public string DisplayType
    {
        get
        {
            var type = DataType.ToUpper();
            if (type is "VARCHAR" or "NVARCHAR" or "CHAR" or "NCHAR")
                return MaxLength == -1 ? $"{DataType}(MAX)" : $"{DataType}({MaxLength})";
            if (type is "DECIMAL" or "NUMERIC")
                return $"{DataType}({Precision},{Scale})";
            return DataType;
        }
    }
}

public class FunctionInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public string FunctionType { get; set; } = string.Empty; // e.g. Scalar, Inline Table, Multi-Statement Table
    public DateTime? CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }
    public List<FunctionParameter> Parameters { get; set; } = new();
    public string? ReturnType { get; set; } // Only for Scalar functions
    public List<Dependency> Dependencies { get; set; } = new();
    public List<Dependency> ReferencedBy { get; set; } = new();

    public bool AreDependenciesLoaded { get; set; } = false;
    public string? Definition { get; set; }
    public bool IsDefinitionLoaded { get; set; } = false;

    public override string ToString() => FullName;
}

public class TypeInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public bool IsTableType { get; set; } = false;
    public string? BaseType { get; set; } // For alias types
    public int MaxLength { get; set; } = -1;
    public int Precision { get; set; } = 0;
    public int Scale { get; set; } = 0;
    
    // For Table Types
    public List<ColumnInfo> Columns { get; set; } = new();
    
    // Dependencies
    public List<Dependency> UsedBy { get; set; } = new();
    public bool AreDependenciesLoaded { get; set; } = false;

    public override string ToString() => FullName;
}

public class TriggerInfo
{
    public int ObjectId { get; set; }
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => string.IsNullOrEmpty(Schema) ? $"[{Name}]" : $"[{Schema}].[{Name}]";
    public string ParentClass { get; set; } = "DML"; // 'DML' or 'DDL'
    public string ParentType { get; set; } = "Table"; // 'Table', 'View', 'Database'
    public string? ParentSchema { get; set; }
    public string? ParentName { get; set; }
    public string? ParentFullName => string.IsNullOrEmpty(ParentName)
        ? null
        : (string.IsNullOrEmpty(ParentSchema) ? $"[{ParentName}]" : $"[{ParentSchema}].[{ParentName}]");
    public bool IsInsteadOf { get; set; }
    public bool IsDisabled { get; set; }
    public List<string> Events { get; set; } = new();
    public DateTime? CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }
    public List<Dependency> Dependencies { get; set; } = new();
    public bool AreDependenciesLoaded { get; set; } = false;
    public string? Definition { get; set; }
    public bool IsDefinitionLoaded { get; set; } = false;

    public string TimingLabel => ParentClass == "DDL" ? "DDL" : (IsInsteadOf ? "INSTEAD OF" : "AFTER");

    public override string ToString() => FullName;
}

public class SynonymInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public string BaseObjectName { get; set; } = string.Empty;
    public DateTime? CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }

    public string? TargetServer { get; private set; }
    public string? TargetDatabase { get; private set; }
    public string? TargetSchema { get; private set; }
    public string? TargetObject { get; private set; }
    public bool IsCrossDatabase => !string.IsNullOrEmpty(TargetServer) || !string.IsNullOrEmpty(TargetDatabase);
    public string Definition => $"CREATE SYNONYM [{Schema}].[{Name}] FOR {BaseObjectName};";

    public void ParseBaseObjectName()
    {
        TargetServer = null;
        TargetDatabase = null;
        TargetSchema = null;
        TargetObject = null;

        if (string.IsNullOrWhiteSpace(BaseObjectName)) return;

        var parts = SplitSqlMultipartName(BaseObjectName);
        if (parts.Count == 1)
        {
            TargetObject = NullIfEmpty(parts[0]);
        }
        else if (parts.Count == 2)
        {
            TargetSchema = NullIfEmpty(parts[0]);
            TargetObject = NullIfEmpty(parts[1]);
        }
        else if (parts.Count == 3)
        {
            TargetDatabase = NullIfEmpty(parts[0]);
            TargetSchema = NullIfEmpty(parts[1]);
            TargetObject = NullIfEmpty(parts[2]);
        }
        else if (parts.Count >= 4)
        {
            TargetServer = NullIfEmpty(parts[0]);
            TargetDatabase = NullIfEmpty(parts[1]);
            TargetSchema = NullIfEmpty(parts[2]);
            TargetObject = NullIfEmpty(parts[3]);
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static List<string> SplitSqlMultipartName(string input)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        bool inBrackets = false;

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            if (inBrackets)
            {
                if (c == ']')
                {
                    if (i + 1 < input.Length && input[i + 1] == ']')
                    {
                        current.Append(']');
                        i++;
                    }
                    else
                    {
                        inBrackets = false;
                    }
                }
                else
                {
                    current.Append(c);
                }
            }
            else
            {
                if (c == '[')
                {
                    inBrackets = true;
                }
                else if (c == '.')
                {
                    result.Add(current.ToString().Trim());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
        }
        result.Add(current.ToString().Trim());
        return result;
    }

    public override string ToString() => FullName;
}

public class SequenceInfo
{
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string FullName => $"[{Schema}].[{Name}]";
    public string DataType { get; set; } = string.Empty;
    public byte Precision { get; set; }
    public byte Scale { get; set; }
    public string StartValue { get; set; } = string.Empty;
    public string Increment { get; set; } = string.Empty;
    public string MinimumValue { get; set; } = string.Empty;
    public string MaximumValue { get; set; } = string.Empty;
    public string CurrentValue { get; set; } = string.Empty;
    public bool IsCycling { get; set; }
    public bool IsCached { get; set; }
    public string? CacheSize { get; set; }
    public bool IsExhausted { get; set; }
    public DateTime? CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }

    public List<Dependency> UsedBy { get; set; } = new();
    public bool AreDependenciesLoaded { get; set; } = false;

    public string DisplayDataType =>
        DataType.Equals("decimal", StringComparison.OrdinalIgnoreCase) ||
        DataType.Equals("numeric", StringComparison.OrdinalIgnoreCase)
            ? $"{DataType.ToUpperInvariant()}({Precision},{Scale})"
            : DataType.ToUpperInvariant();

    public string Definition => BuildCreateScript();

    private string BuildCreateScript()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"CREATE SEQUENCE [{Schema}].[{Name}]");
        if (!string.IsNullOrEmpty(DataType))
            sb.AppendLine($"    AS {DisplayDataType}");
        if (!string.IsNullOrEmpty(StartValue))
            sb.AppendLine($"    START WITH {StartValue}");
        if (!string.IsNullOrEmpty(Increment))
            sb.AppendLine($"    INCREMENT BY {Increment}");
        if (!string.IsNullOrEmpty(MinimumValue))
            sb.AppendLine($"    MINVALUE {MinimumValue}");
        if (!string.IsNullOrEmpty(MaximumValue))
            sb.AppendLine($"    MAXVALUE {MaximumValue}");
        sb.AppendLine(IsCycling ? "    CYCLE" : "    NO CYCLE");
        if (IsCached)
            sb.Append(!string.IsNullOrEmpty(CacheSize) ? $"    CACHE {CacheSize};" : "    CACHE;");
        else
            sb.Append("    NO CACHE;");
        return sb.ToString();
    }

    public override string ToString() => FullName;
}

public sealed record SchemaHoverColumn(string Name, string DataType);

public sealed record SchemaHoverInfo(
    string Kind,
    string FullName,
    List<SchemaHoverColumn> Columns,
    bool IsDefinitionLoaded,
    string? Definition,
    string? TargetFullName = null,
    string? TargetKind = null);

public class SchemaCacheEntry
{
    public string ConnectionString { get; set; } = string.Empty;
    public List<TableInfo> Tables { get; set; } = new();
    public List<ViewInfo> Views { get; set; } = new();
    public List<SpInfo> StoredProcedures { get; set; } = new();
    public List<FunctionInfo> Functions { get; set; } = new();
    public List<TypeInfo> Types { get; set; } = new();
    public List<TriggerInfo> Triggers { get; set; } = new();
    public List<SynonymInfo> Synonyms { get; set; } = new();
    public List<SequenceInfo> Sequences { get; set; } = new();
    public DateTime LastAccessed { get; set; } = DateTime.Now;
    public DateTime LastFetched { get; set; } = DateTime.Now;
}

public class SchemaService
{
    private readonly ConnectionService _connectionService;
    public List<TableInfo> Tables { get; private set; } = new();
    public List<ViewInfo> Views { get; private set; } = new();
    public List<SpInfo> StoredProcedures { get; private set; } = new();
    public List<FunctionInfo> Functions { get; private set; } = new();
    public List<TypeInfo> Types { get; private set; } = new();
    public List<TriggerInfo> Triggers { get; private set; } = new();
    public List<SynonymInfo> Synonyms { get; private set; } = new();
    public List<SequenceInfo> Sequences { get; private set; } = new();
    
    public bool IsLoadingTables { get; private set; } = false;
    public bool IsLoadingViews { get; private set; } = false;
    public bool IsLoadingFunctions { get; private set; } = false;
    public bool IsLoadingStoredProcedures { get; private set; } = false;
    public bool IsLoadingTypes { get; private set; } = false;
    public bool IsLoadingTriggers { get; private set; } = false;
    public bool IsLoadingSynonyms { get; private set; } = false;
    public bool IsLoadingSequences { get; private set; } = false;
    
    public event Action? OnTablesLoaded;
    public event Action? OnViewsLoaded;
    public event Action? OnFunctionsLoaded;
    public event Action? OnStoredProceduresLoaded;
    public event Action? OnTypesLoaded;
    public event Action? OnTriggersLoaded;
    public event Action? OnSynonymsLoaded;
    public event Action? OnSequencesLoaded;
    public event Action<string>? OnError;

    public bool AreTablesLoaded { get; private set; } = false;
    public bool AreViewsLoaded { get; private set; } = false;
    public bool AreFunctionsLoaded { get; private set; } = false;
    public bool AreStoredProceduresLoaded { get; private set; } = false;
    public bool AreTypesLoaded { get; private set; } = false;
    public bool AreTriggersLoaded { get; private set; } = false;
    public bool AreSynonymsLoaded { get; private set; } = false;
    public bool AreSequencesLoaded { get; private set; } = false;

    public string ActiveDatabase
    {
        get
        {
            if (string.IsNullOrEmpty(_connectionService.ConnectionString)) return string.Empty;
            try
            {
                var builder = new SqlConnectionStringBuilder(_connectionService.ConnectionString);
                return builder.InitialCatalog ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    public bool IsDatabaseConnected
    {
        get
        {
            if (string.IsNullOrEmpty(_connectionService.ConnectionString)) return false;
            try
            {
                var builder = new SqlConnectionStringBuilder(_connectionService.ConnectionString);
                return !string.IsNullOrEmpty(builder.InitialCatalog);
            }
            catch
            {
                return false;
            }
        }
    }

    private readonly ILogger<SchemaService> _logger;
    private readonly IConfiguration _config;
    private readonly Dictionary<string, SchemaCacheEntry> _schemaCache = new();
    private readonly int _maxCacheSize = 10;
    private string? _activeLoadedCacheKey;
    private DateTime _activeLoadedAt;

    public SchemaService(ConnectionService connectionService, ILogger<SchemaService> logger, IConfiguration config)
    {
        _connectionService = connectionService;
        _logger = logger;
        _config = config;
        _maxCacheSize = _config.GetValue<int>("MaxSchemaCacheCount", 10);
    }

    public (List<string> Tables, List<string> Views, List<string> Columns, List<string> Sps, List<string> Functions) GetCachedSchema(string connectionString)
    {
        if (!string.IsNullOrEmpty(connectionString) && _schemaCache.TryGetValue(connectionString, out var entry))
        {
            var cols = entry.Tables.SelectMany(t => t.Columns.Select(c => c.Name))
                .Union(entry.Views.SelectMany(v => v.Columns.Select(c => c.Name)))
                .Distinct()
                .ToList();
            
            return (
                entry.Tables.Select(t => t.FullName).ToList(),
                entry.Views.Select(v => v.FullName).ToList(),
                cols,
                entry.StoredProcedures.Select(sp => sp.FullName).ToList(),
                entry.Functions.Select(f => f.FullName).ToList()
            );
        }
        return (new(), new(), new(), new(), new());
    }

    public async Task<string?> GetStoredProcedureDefinitionAsync(string fullName)
    {
        if (string.IsNullOrEmpty(_connectionService.ConnectionString)) return null;

        try 
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT OBJECT_DEFINITION(OBJECT_ID(@FullName))";
            cmd.Parameters.AddWithValue("@FullName", fullName);
            var result = await cmd.ExecuteScalarAsync();
            return result as string;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching SP definition for {FullName}", fullName);
            return null;
        }
    }

    public async Task<string?> GetFunctionDefinitionAsync(string fullName)
    {
        if (string.IsNullOrEmpty(_connectionService.ConnectionString)) return null;

        try 
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT OBJECT_DEFINITION(OBJECT_ID(@FullName))";
            cmd.Parameters.AddWithValue("@FullName", fullName);
            var result = await cmd.ExecuteScalarAsync();
            return result as string;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching Function definition for {FullName}", fullName);
            return null;
        }
    }

    public Task LoadSchemaAsync(bool forceRefresh = false)
    {
        if (string.IsNullOrEmpty(_connectionService.ConnectionString))
        {
            _activeLoadedCacheKey = null;
            Tables = new(); Views = new(); Functions = new(); StoredProcedures = new(); Types = new(); Triggers = new(); Synonyms = new(); Sequences = new();
            AreTablesLoaded = false; AreViewsLoaded = false; AreFunctionsLoaded = false; AreStoredProceduresLoaded = false; AreTypesLoaded = false; AreTriggersLoaded = false; AreSynonymsLoaded = false; AreSequencesLoaded = false;
            OnTablesLoaded?.Invoke();
            OnViewsLoaded?.Invoke();
            OnFunctionsLoaded?.Invoke();
            OnStoredProceduresLoaded?.Invoke();
            OnTypesLoaded?.Invoke();
            OnTriggersLoaded?.Invoke();
            OnSynonymsLoaded?.Invoke();
            OnSequencesLoaded?.Invoke();
            return Task.CompletedTask;
        }
        
        var builder = new SqlConnectionStringBuilder(_connectionService.ConnectionString);
        
        if (string.IsNullOrEmpty(builder.InitialCatalog))
        {
            _activeLoadedCacheKey = null;
            Tables = new(); Views = new(); Functions = new(); StoredProcedures = new(); Types = new(); Triggers = new(); Synonyms = new(); Sequences = new();
            AreTablesLoaded = false; AreViewsLoaded = false; AreFunctionsLoaded = false; AreStoredProceduresLoaded = false; AreTypesLoaded = false; AreTriggersLoaded = false; AreSynonymsLoaded = false; AreSequencesLoaded = false;
            OnTablesLoaded?.Invoke();
            OnViewsLoaded?.Invoke();
            OnFunctionsLoaded?.Invoke();
            OnStoredProceduresLoaded?.Invoke();
            OnTypesLoaded?.Invoke();
            OnTriggersLoaded?.Invoke();
            OnSynonymsLoaded?.Invoke();
            OnSequencesLoaded?.Invoke();
            return Task.CompletedTask;
        }

        string cacheKey = _connectionService.ConnectionString;
        var expirationHours = _config.GetValue<int>("SchemaCacheExpirationHours", 24);

        // Already loaded and unexpired for this exact connection string (e.g. window focus regain): no-op
        if (!forceRefresh &&
            AreTablesLoaded && AreViewsLoaded && AreFunctionsLoaded && AreStoredProceduresLoaded && AreTypesLoaded && AreTriggersLoaded && AreSynonymsLoaded && AreSequencesLoaded &&
            string.Equals(_activeLoadedCacheKey, cacheKey, StringComparison.OrdinalIgnoreCase) &&
            (DateTime.Now - _activeLoadedAt).TotalHours < expirationHours)
        {
            return Task.CompletedTask;
        }

        if (!forceRefresh && _schemaCache.TryGetValue(cacheKey, out var cacheEntry))
        {
            if ((DateTime.Now - cacheEntry.LastFetched).TotalHours >= expirationHours)
            {
                _logger.LogInformation("Schema cache expired for {ConnectionString}, forcing refresh.", cacheKey);
            }
            else
            {
                _logger.LogInformation("Loading schema from cache for {ConnectionString}", cacheKey);
                cacheEntry.LastAccessed = DateTime.Now;
                
                Tables = cacheEntry.Tables;
                Views = cacheEntry.Views;
                Functions = cacheEntry.Functions;
                StoredProcedures = cacheEntry.StoredProcedures;
                Types = cacheEntry.Types;
                Triggers = cacheEntry.Triggers;
                Synonyms = cacheEntry.Synonyms;
                Sequences = cacheEntry.Sequences;

                AreTablesLoaded = true;
                AreViewsLoaded = true;
                AreFunctionsLoaded = true;
                AreStoredProceduresLoaded = true;
                AreTypesLoaded = true;
                AreTriggersLoaded = true;
                AreSynonymsLoaded = true;
                AreSequencesLoaded = true;
                _activeLoadedCacheKey = cacheKey;
                _activeLoadedAt = cacheEntry.LastFetched;

                OnTablesLoaded?.Invoke();
                OnViewsLoaded?.Invoke();
                OnFunctionsLoaded?.Invoke();
                OnStoredProceduresLoaded?.Invoke();
                OnTypesLoaded?.Invoke();
                OnTriggersLoaded?.Invoke();
                OnSynonymsLoaded?.Invoke();
                OnSequencesLoaded?.Invoke();
                return Task.CompletedTask;
            }
        }

        _activeLoadedCacheKey = null;
        AreTablesLoaded = false;
        AreViewsLoaded = false;
        AreFunctionsLoaded = false;
        AreStoredProceduresLoaded = false;
        AreTypesLoaded = false;
        AreTriggersLoaded = false;
        AreSynonymsLoaded = false;
        AreSequencesLoaded = false;

        _logger.LogInformation("Kicking off Parallel Eager Schema Load Tasks...");
        
        _ = LoadAllAndCacheAsync(cacheKey);
        
        return Task.CompletedTask;
    }

    private async Task LoadAllAndCacheAsync(string cacheKey)
    {
        await Task.WhenAll(
            LoadTablesAsync(),
            LoadViewsAsync(),
            LoadFunctionsAsync(),
            LoadStoredProceduresAsync(),
            LoadTypesAsync(),
            LoadTriggersAsync(),
            LoadSynonymsAsync(),
            LoadSequencesAsync()
        );

        if (AreTablesLoaded && AreViewsLoaded && AreFunctionsLoaded && AreStoredProceduresLoaded && AreTypesLoaded && AreTriggersLoaded && AreSynonymsLoaded && AreSequencesLoaded)
        {
            var now = DateTime.Now;
            var newEntry = new SchemaCacheEntry
            {
                ConnectionString = cacheKey,
                Tables = Tables,
                Views = Views,
                Functions = Functions,
                StoredProcedures = StoredProcedures,
                Types = Types,
                Triggers = Triggers,
                Synonyms = Synonyms,
                Sequences = Sequences,
                LastAccessed = now,
                LastFetched = now
            };

            _activeLoadedCacheKey = cacheKey;
            _activeLoadedAt = now;

            lock (_schemaCache)
            {
                if (_schemaCache.Count >= _maxCacheSize && !_schemaCache.ContainsKey(cacheKey))
                {
                    var oldest = _schemaCache.Values.OrderBy(x => x.LastAccessed).First();
                    _schemaCache.Remove(oldest.ConnectionString);
                }
                _schemaCache[cacheKey] = newEntry;
            }
        }
    }

    public async Task LoadTablesAsync()
    {
        if (AreTablesLoaded || !IsDatabaseConnected) return;
        
        IsLoadingTables = true;
        Tables = new List<TableInfo>();
        OnTablesLoaded?.Invoke();

        try 
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            var batchSql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT s.name AS SchemaName, t.name AS Name
                FROM sys.tables t
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id;

                SELECT s.name AS SchemaName, o.name AS TableName, c.name AS ColumnName,
                    CASE 
                        WHEN ty.name LIKE 'System.%' OR ty.name LIKE '%.%' THEN ISNULL(sty.name, ty.name)
                        ELSE ty.name 
                    END AS DataType,
                    c.is_identity AS IsIdentity,
                    c.is_computed AS IsComputed,
                    c.is_nullable AS IsNullable
                FROM sys.columns c
                INNER JOIN sys.objects o ON c.object_id = o.object_id
                INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
                INNER JOIN sys.types ty ON c.user_type_id = ty.user_type_id
                LEFT JOIN sys.types sty ON c.system_type_id = sty.user_type_id AND sty.is_user_defined = 0
                WHERE o.type = 'U';

                SELECT 
                    tp.name AS ParentTable, cp.name AS ParentColumn, cp.is_nullable AS IsNullable,
                    tr.name AS RefTable, cr.name AS RefColumn,
                    sp.name AS ParentSchema, sr.name AS RefSchema
                FROM sys.foreign_keys fk
                INNER JOIN sys.tables tp ON fk.parent_object_id = tp.object_id
                INNER JOIN sys.schemas sp ON tp.schema_id = sp.schema_id
                INNER JOIN sys.tables tr ON fk.referenced_object_id = tr.object_id
                INNER JOIN sys.schemas sr ON tr.schema_id = sr.schema_id
                INNER JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
                INNER JOIN sys.columns cp ON fkc.parent_object_id = cp.object_id AND fkc.parent_column_id = cp.column_id
                INNER JOIN sys.columns cr ON fkc.referenced_object_id = cr.object_id AND fkc.referenced_column_id = cr.column_id
                OPTION (FORCE ORDER);

                SELECT 
                    s.name AS SchemaName,
                    t.name AS TableName,
                    c.name AS ColumnName,
                    i.is_primary_key AS IsPrimaryKey,
                    i.is_unique AS IsUnique
                FROM sys.indexes i
                INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                INNER JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
                INNER JOIN sys.tables t ON i.object_id = t.object_id
                INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                WHERE i.is_primary_key = 1 OR (i.is_unique = 1 AND i.is_unique_constraint = 1);
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = batchSql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();
            
            var newTables = new List<TableInfo>();
            while (await reader.ReadAsync())
            {
                newTables.Add(new TableInfo 
                { 
                    Schema = reader.GetString(0), 
                    Name = reader.GetString(1) 
                });
            }
            newTables = newTables.OrderBy(t => t.FullName).ToList();
            var tableDict = newTables.ToDictionary(t => t.FullName);

            int yieldCount = 0;
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    var schema = reader.GetString(0);
                    var table = reader.GetString(1);
                    var colName = reader.GetString(2);
                    var dataType = reader.GetString(3);
                    var isIdentity = !reader.IsDBNull(4) && reader.GetBoolean(4);
                    var isComputed = !reader.IsDBNull(5) && reader.GetBoolean(5);
                    var isNullable = reader.IsDBNull(6) || reader.GetBoolean(6);
                    
                    var key = $"[{schema}].[{table}]";
                    if (tableDict.TryGetValue(key, out var t))
                    {
                        t.Columns.Add(new ColumnInfo 
                        { 
                            Name = colName, 
                            DataType = NormalizeDataType(dataType),
                            IsNullable = isNullable,
                            IsIdentity = isIdentity,
                            IsComputed = isComputed
                        });
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    
                    var parentFull = $"[{reader.GetString(5)}].[{reader.GetString(0)}]";
                    var refFull = $"[{reader.GetString(6)}].[{reader.GetString(3)}]";

                    if (tableDict.TryGetValue(parentFull, out var parent) && tableDict.TryGetValue(refFull, out var reference))
                    {
                        var rel = new Relationship 
                        { 
                            FromTable = parentFull, 
                            FromColumn = reader.GetString(1),
                            ToTable = refFull, 
                            ToColumn = reader.GetString(4),
                            IsNullable = reader.GetBoolean(2),
                            Type = RelationshipType.Physical,
                            ConfidenceScore = 100
                        };
                        parent.OutgoingKeys.Add(rel);
                        reference.IncomingKeys.Add(rel);
                    }
                }
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    var schema = reader.GetString(0);
                    var table = reader.GetString(1);
                    var colName = reader.GetString(2);
                    var isPk = reader.GetBoolean(3);
                    var isUq = reader.GetBoolean(4);

                    var key = $"[{schema}].[{table}]";
                    if (tableDict.TryGetValue(key, out var t))
                    {
                        var col = t.Columns.FirstOrDefault(c => string.Equals(c.Name, colName, StringComparison.OrdinalIgnoreCase));
                        if (col != null)
                        {
                            if (isPk) col.IsPrimaryKey = true;
                            if (isUq) col.IsUnique = true;
                        }
                    }
                }
            }

            Tables = newTables;
            AreTablesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Tables"); 
            OnError?.Invoke($"Error loading tables: {ex.Message}");
        }
        finally
        {
            IsLoadingTables = false;
            OnTablesLoaded?.Invoke();
        }
    }

    public event Action? OnRelationshipsUpdated;

    public RelationObjectInfo? FindRelationObject(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return null;

        string clean = fullName.Replace("[", "").Replace("]", "").Trim();

        foreach (var t in Tables)
        {
            if (string.Equals(t.FullName, fullName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.FullName.Replace("[", "").Replace("]", "").Trim(), clean, StringComparison.OrdinalIgnoreCase))
            {
                return ToRelationObjectInfo(t);
            }
        }

        foreach (var v in Views)
        {
            if (string.Equals(v.FullName, fullName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(v.FullName.Replace("[", "").Replace("]", "").Trim(), clean, StringComparison.OrdinalIgnoreCase))
            {
                return ToRelationObjectInfo(v);
            }
        }

        if (!clean.Contains('.'))
        {
            var matchedTable = Tables.FirstOrDefault(t => string.Equals(t.Name, clean, StringComparison.OrdinalIgnoreCase));
            if (matchedTable != null) return ToRelationObjectInfo(matchedTable);

            var matchedView = Views.FirstOrDefault(v => string.Equals(v.Name, clean, StringComparison.OrdinalIgnoreCase));
            if (matchedView != null) return ToRelationObjectInfo(matchedView);
        }

        return null;
    }

    public List<RelationObjectInfo> GetAllRelationObjects()
    {
        var list = new List<RelationObjectInfo>(Tables.Count + Views.Count);
        foreach (var t in Tables) list.Add(ToRelationObjectInfo(t));
        foreach (var v in Views) list.Add(ToRelationObjectInfo(v));
        return list;
    }

    public bool IsViewObject(string? fullName)
        => FindRelationObject(fullName)?.IsView == true;

    /// <summary>
    /// Resolves whether a column on a loaded table or view allows NULL values.
    /// Defaults to <paramref name="fallback"/> if the object or column cannot be resolved.
    /// </summary>
    public bool ResolveColumnIsNullable(string? objectName, string? columnName, bool fallback = true)
    {
        if (string.IsNullOrWhiteSpace(objectName) || string.IsNullOrWhiteSpace(columnName))
        {
            return fallback;
        }

        var relObj = FindRelationObject(objectName);
        var col = relObj?.Columns.FirstOrDefault(c =>
            string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
        return col?.IsNullable ?? fallback;
    }

    public static (string Schema, string Name) SplitSchemaAndName(string? fullName, SchemaService? schemaService = null)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return (string.Empty, string.Empty);
        var clean = fullName.Replace("[", "").Replace("]", "").Trim();
        var parts = clean.Split('.');
        if (parts.Length > 1)
        {
            return (parts[0], string.Join(".", parts.Skip(1)));
        }
        if (schemaService != null)
        {
            var matched = schemaService.FindRelationObject(fullName);
            if (matched != null && !string.IsNullOrEmpty(matched.Schema))
            {
                return (matched.Schema, matched.Name);
            }
        }
        return (string.Empty, clean);
    }

    public static string FormatObjectDisplay(string? fullName, SchemaService? schemaService = null)
    {
        var (schema, name) = SplitSchemaAndName(fullName, schemaService);
        return !string.IsNullOrEmpty(schema) ? $"{schema}.{name}" : name;
    }

    public static List<object> BuildAutocompleteRelations(IReadOnlyList<Relationship> outgoingKeys, IReadOnlyList<Relationship> incomingKeys)
    {
        var list = new List<object>(outgoingKeys.Count + incomingKeys.Count);
        foreach (var k in outgoingKeys)
        {
            list.Add(new { fromCol = k.FromColumn, toTable = k.ToTable.ToLower(), toCol = k.ToColumn });
        }
        foreach (var k in incomingKeys)
        {
            list.Add(new { fromCol = k.ToColumn, toTable = k.FromTable.ToLower(), toCol = k.FromColumn });
        }
        return list;
    }

    public static RelationObjectInfo ToRelationObjectInfo(TableInfo t)
        => new(t.Schema, t.Name, t.FullName, false, t.Columns, t.OutgoingKeys, t.IncomingKeys, t.PrimaryKeyColumns);

    public static RelationObjectInfo ToRelationObjectInfo(ViewInfo v)
        => new(v.Schema, v.Name, v.FullName, true, v.Columns, v.OutgoingKeys, v.IncomingKeys, new List<string>());

    public void ApplyVirtualRelationships(IEnumerable<Relationship> virtualRelationships)
    {
        var objectDict = new Dictionary<string, (bool IsView, List<Relationship> Outgoing, List<Relationship> Incoming)>(StringComparer.OrdinalIgnoreCase);

        foreach (var t in Tables)
        {
            var entry = (false, t.OutgoingKeys, t.IncomingKeys);
            objectDict.TryAdd(t.FullName, entry);
            var clean = t.FullName.Replace("[", "").Replace("]", "").Trim();
            objectDict.TryAdd(clean, entry);
        }

        foreach (var v in Views)
        {
            var entry = (true, v.OutgoingKeys, v.IncomingKeys);
            objectDict.TryAdd(v.FullName, entry);
            var clean = v.FullName.Replace("[", "").Replace("]", "").Trim();
            objectDict.TryAdd(clean, entry);
        }

        // Bare-name fallback only when no full schema-qualified key collides
        foreach (var t in Tables)
            objectDict.TryAdd(t.Name, (false, t.OutgoingKeys, t.IncomingKeys));
        foreach (var v in Views)
            objectDict.TryAdd(v.Name, (true, v.OutgoingKeys, v.IncomingKeys));

        // Remove existing non-physical relationships from both tables and views first
        foreach (var table in Tables)
        {
            table.OutgoingKeys.RemoveAll(r => r.Type != RelationshipType.Physical);
            table.IncomingKeys.RemoveAll(r => r.Type != RelationshipType.Physical);
        }

        foreach (var view in Views)
        {
            view.OutgoingKeys.RemoveAll(r => r.Type != RelationshipType.Physical);
            view.IncomingKeys.RemoveAll(r => r.Type != RelationshipType.Physical);
        }

        foreach (var rel in virtualRelationships)
        {
            if (string.IsNullOrWhiteSpace(rel.FromTable) || string.IsNullOrWhiteSpace(rel.ToTable))
                continue;

            var cleanFrom = rel.FromTable.Replace("[", "").Replace("]", "").Trim();
            var cleanTo = rel.ToTable.Replace("[", "").Replace("]", "").Trim();

            if ((objectDict.TryGetValue(rel.FromTable, out var parent) || objectDict.TryGetValue(cleanFrom, out parent)) &&
                (objectDict.TryGetValue(rel.ToTable, out var reference) || objectDict.TryGetValue(cleanTo, out reference)))
            {
                // Disallow virtual relationship if this column already has a physical foreign key constraint on a table
                if (!parent.IsView)
                {
                    bool hasPhysicalFk = parent.Outgoing.Any(k =>
                        k.Type == RelationshipType.Physical &&
                        string.Equals(k.FromColumn, rel.FromColumn, StringComparison.OrdinalIgnoreCase));

                    if (hasPhysicalFk) continue;
                }

                // Avoid duplicate if relationship already exists on the same columns
                bool exists = parent.Outgoing.Any(k =>
                    string.Equals(k.ToTable.Replace("[", "").Replace("]", ""), cleanTo, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(k.FromColumn, rel.FromColumn, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(k.ToColumn, rel.ToColumn, StringComparison.OrdinalIgnoreCase));

                if (!exists)
                {
                    parent.Outgoing.Add(rel);
                    reference.Incoming.Add(rel);
                }
            }
        }

        OnRelationshipsUpdated?.Invoke();
    }

    public async Task LoadViewsAsync()
    {
        if (AreViewsLoaded || !IsDatabaseConnected) return;
        
        IsLoadingViews = true;
        Views = new List<ViewInfo>();
        OnViewsLoaded?.Invoke();

        try 
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            var batchSql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT s.name AS SchemaName, v.name AS Name
                FROM sys.views v
                INNER JOIN sys.schemas s ON v.schema_id = s.schema_id;

                SELECT s.name AS SchemaName, o.name AS TableName, c.name AS ColumnName,
                    CASE 
                        WHEN ty.name LIKE 'System.%' OR ty.name LIKE '%.%' THEN ISNULL(sty.name, ty.name)
                        ELSE ty.name 
                    END AS DataType,
                    c.is_nullable AS IsNullable
                FROM sys.columns c
                INNER JOIN sys.objects o ON c.object_id = o.object_id
                INNER JOIN sys.schemas s ON o.schema_id = s.schema_id
                INNER JOIN sys.types ty ON c.user_type_id = ty.user_type_id
                LEFT JOIN sys.types sty ON c.system_type_id = sty.user_type_id AND sty.is_user_defined = 0
                WHERE o.type = 'V';
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = batchSql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();
            
            var newViews = new List<ViewInfo>();
            while (await reader.ReadAsync())
            {
                newViews.Add(new ViewInfo 
                { 
                    Schema = reader.GetString(0), 
                    Name = reader.GetString(1) 
                });
            }
            newViews = newViews.OrderBy(v => v.FullName).ToList();
            var viewDict = newViews.ToDictionary(v => v.FullName);

            int yieldCount = 0;
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    var schema = reader.GetString(0);
                    var table = reader.GetString(1);
                    var colName = reader.GetString(2);
                    var dataType = reader.GetString(3);
                    var isNullable = reader.IsDBNull(4) || reader.GetBoolean(4);
                    
                    var key = $"[{schema}].[{table}]";
                    if (viewDict.TryGetValue(key, out var view))
                    {
                        view.Columns.Add(new ColumnInfo
                        {
                            Name = colName,
                            DataType = NormalizeDataType(dataType),
                            IsNullable = isNullable
                        });
                    }
                }
            }

            Views = newViews;
            AreViewsLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Views"); 
            OnError?.Invoke($"Error loading views: {ex.Message}");
        }
        finally
        {
            IsLoadingViews = false;
            OnViewsLoaded?.Invoke();
        }
    }

    public async Task LoadFunctionsAsync()
    {
        if (AreFunctionsLoaded || !IsDatabaseConnected) return;
        
        IsLoadingFunctions = true;
        Functions = new List<FunctionInfo>();
        OnFunctionsLoaded?.Invoke();

        try 
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            var batchSql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT 
                    s.name AS SchemaName, o.name AS FuncName, o.type AS FuncType, o.create_date AS CreatedDate, o.modify_date AS ModifiedDate
                FROM sys.objects o
                JOIN sys.schemas s ON o.schema_id = s.schema_id
                WHERE o.type IN ('FN', 'IF', 'TF') AND o.is_ms_shipped = 0
                ORDER BY s.name, o.name;

                SELECT 
                    s.name AS SchemaName, o.name AS FuncName, pm.name AS ParamName, t.name AS DataType,
                    pm.is_output AS IsOutput, pm.max_length AS MaxLength, pm.precision AS Precision, pm.scale AS Scale, pm.parameter_id AS ParamId
                FROM sys.objects o
                JOIN sys.schemas s ON o.schema_id = s.schema_id
                JOIN sys.parameters pm ON pm.object_id = o.object_id
                JOIN sys.types t ON pm.user_type_id = t.user_type_id
                WHERE o.type IN ('FN', 'IF', 'TF') AND o.is_ms_shipped = 0
                ORDER BY s.name, o.name, pm.parameter_id;
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = batchSql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();
            
            var newFunctions = new List<FunctionInfo>();
            while (await reader.ReadAsync())
            {
                var typeCode = reader.GetString(2).Trim();
                newFunctions.Add(new FunctionInfo 
                { 
                    Schema = reader.GetString(0), 
                    Name = reader.GetString(1),
                    FunctionType = typeCode switch {
                        "FN" => "Scalar",
                        "IF" => "Inline Table",
                        "TF" => "Multi-Statement Table",
                        _ => typeCode
                    },
                    CreatedDate = await reader.IsDBNullAsync(3) ? null : reader.GetDateTime(3),
                    ModifiedDate = await reader.IsDBNullAsync(4) ? null : reader.GetDateTime(4)
                });
            }
            var fnDict = newFunctions.ToDictionary(f => f.FullName);

            int yieldCount = 0;
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    var schema = reader.GetString(0);
                    var funcName = reader.GetString(1);
                    var paramName = await reader.IsDBNullAsync(2) ? "" : reader.GetString(2);
                    var dataType = reader.GetString(3);
                    var isOutput = reader.GetBoolean(4);
                    var maxLen = reader.GetInt16(5);
                    var prec = reader.GetByte(6);
                    var scale = reader.GetByte(7);
                    var paramId = reader.GetInt32(8);

                    var fnFull = $"[{schema}].[{funcName}]";
                    if (fnDict.TryGetValue(fnFull, out var fn))
                    {
                        var rawLen = maxLen;
                        var upperType = dataType.ToUpper();
                        int displayLen = rawLen;
                        if (upperType is "NVARCHAR" or "NCHAR")
                            displayLen = rawLen == -1 ? -1 : rawLen / 2;
                        
                        if (paramId == 0)
                        {
                            var displayType = upperType;
                            if (displayType is "VARCHAR" or "NVARCHAR" or "CHAR" or "NCHAR")
                                displayType = displayLen == -1 ? $"{upperType}(MAX)" : $"{upperType}({displayLen})";
                            else if (displayType is "DECIMAL" or "NUMERIC")
                                displayType = $"{upperType}({prec},{scale})";

                            fn.ReturnType = displayType;
                        }
                        else
                        {
                            fn.Parameters.Add(new FunctionParameter
                            {
                                Name = paramName,
                                DataType = dataType,
                                MaxLength = displayLen,
                                Precision = prec,
                                Scale = scale,
                                IsOutput = isOutput
                            });
                        }
                    }
                }
            }

            Functions = newFunctions;
            AreFunctionsLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Functions"); 
            OnError?.Invoke($"Error loading functions: {ex.Message}");
        }
        finally
        {
            IsLoadingFunctions = false;
            OnFunctionsLoaded?.Invoke();
        }
    }

    public async Task LoadStoredProceduresAsync()
    {
        if (AreStoredProceduresLoaded || !IsDatabaseConnected) return;

        IsLoadingStoredProcedures = true;
        StoredProcedures = new List<SpInfo>();
        OnStoredProceduresLoaded?.Invoke();

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();
            
            var batchSql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT 
                    s.name AS SchemaName, p.name AS ProcName, p.create_date AS CreatedDate, p.modify_date AS ModifiedDate
                FROM sys.procedures p
                JOIN sys.schemas s ON p.schema_id = s.schema_id
                WHERE p.is_ms_shipped = 0
                ORDER BY s.name, p.name;

                SELECT 
                    s.name AS SchemaName, p.name AS ProcName, pm.name AS ParamName, t.name AS DataType,
                    pm.is_output AS IsOutput, pm.has_default_value AS HasDefault,
                    CAST(pm.default_value AS NVARCHAR(256)) AS DefaultValue,
                    pm.max_length AS MaxLength, pm.precision AS Precision, pm.scale AS Scale
                FROM sys.procedures p
                JOIN sys.schemas s ON p.schema_id = s.schema_id
                JOIN sys.parameters pm ON pm.object_id = p.object_id
                JOIN sys.types t ON pm.user_type_id = t.user_type_id
                WHERE p.is_ms_shipped = 0
                ORDER BY s.name, p.name, pm.parameter_id;
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = batchSql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();

            var newSps = new List<SpInfo>();
            while (await reader.ReadAsync())
            {
                newSps.Add(new SpInfo
                {
                    Schema = reader.GetString(0),
                    Name = reader.GetString(1),
                    CreatedDate = await reader.IsDBNullAsync(2) ? null : reader.GetDateTime(2),
                    ModifiedDate = await reader.IsDBNullAsync(3) ? null : reader.GetDateTime(3)
                });
            }
            var spDict = newSps.ToDictionary(sp => sp.FullName);

            int yieldCount = 0;
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    var schema = reader.GetString(0);
                    var procName = reader.GetString(1);
                    var paramName = reader.GetString(2);
                    var dataType = reader.GetString(3);
                    var isOutput = reader.GetBoolean(4);
                    var hasDefault = reader.GetBoolean(5);
                    var defaultValue = await reader.IsDBNullAsync(6) ? null : reader.GetString(6);
                    var maxLen = reader.GetInt16(7);
                    var prec = reader.GetByte(8);
                    var scale = reader.GetByte(9);

                    var spFull = $"[{schema}].[{procName}]";
                    if (spDict.TryGetValue(spFull, out var sp))
                    {
                        var rawLen = maxLen;
                        var upperType = dataType.ToUpper();
                        int displayLen = rawLen;
                        if (upperType is "NVARCHAR" or "NCHAR")
                            displayLen = rawLen == -1 ? -1 : rawLen / 2;

                        sp.Parameters.Add(new SpParameter
                        {
                            Name = paramName,
                            DataType = dataType,
                            IsOutput = isOutput,
                            HasDefault = hasDefault,
                            DefaultValue = defaultValue,
                            MaxLength = displayLen,
                            Precision = prec,
                            Scale = scale
                        });
                    }
                }
            }

            StoredProcedures = newSps;
            AreStoredProceduresLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Stored Procedures");
            OnError?.Invoke($"Error loading stored procedures: {ex.Message}");
        }
        finally
        {
            IsLoadingStoredProcedures = false;
            OnStoredProceduresLoaded?.Invoke();
        }
    }

    public async Task LoadTypesAsync()
    {
        if (AreTypesLoaded || !IsDatabaseConnected) return;

        IsLoadingTypes = true;
        Types = new List<TypeInfo>();
        OnTypesLoaded?.Invoke();

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();
            
            var batchSql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT 
                    s.name AS SchemaName, t.name AS TypeName, t.is_table_type AS IsTableType,
                    bt.name AS BaseTypeName, t.max_length AS MaxLength, t.precision AS Precision, t.scale AS Scale, tt.type_table_object_id AS TypeTableObjId
                FROM sys.types t
                JOIN sys.schemas s ON t.schema_id = s.schema_id
                LEFT JOIN sys.types bt ON t.system_type_id = bt.user_type_id AND bt.is_user_defined = 0
                LEFT JOIN sys.table_types tt ON t.user_type_id = tt.user_type_id
                WHERE t.is_user_defined = 1 AND t.is_assembly_type = 0
                ORDER BY s.name, t.name;

                SELECT 
                    c.object_id AS ObjectId, c.name AS ColumnName, t.name AS DataType
                FROM sys.columns c
                JOIN sys.types t ON c.user_type_id = t.user_type_id
                JOIN sys.table_types tt ON c.object_id = tt.type_table_object_id;
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = batchSql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();

            var typeTableMap = new Dictionary<int, TypeInfo>();
            
            var newTypes = new List<TypeInfo>();
            while (await reader.ReadAsync())
            {
                var isTableType = reader.GetBoolean(2);
                var t = new TypeInfo
                {
                    Schema = reader.GetString(0),
                    Name = reader.GetString(1),
                    IsTableType = isTableType,
                    BaseType = await reader.IsDBNullAsync(3) ? null : reader.GetString(3),
                    MaxLength = reader.GetInt16(4),
                    Precision = reader.GetByte(5),
                    Scale = reader.GetByte(6)
                };
                
                if (isTableType && !await reader.IsDBNullAsync(7))
                {
                    int typeObjId = reader.GetInt32(7);
                    typeTableMap[typeObjId] = t;
                }
                
                newTypes.Add(t);
            }

            int yieldCount = 0;
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    if (++yieldCount % 5000 == 0) await Task.Delay(1);
                    int objId = reader.GetInt32(0);
                    if (typeTableMap.TryGetValue(objId, out var typeInfo))
                    {
                        typeInfo.Columns.Add(new ColumnInfo
                        {
                            Name = reader.GetString(1),
                            DataType = reader.GetString(2)
                        });
                    }
                }
            }

            Types = newTypes;
            AreTypesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Types");
            OnError?.Invoke($"Error loading types: {ex.Message}");
        }
        finally
        {
            IsLoadingTypes = false;
            OnTypesLoaded?.Invoke();
        }
    }

    public async Task LoadTypeDependenciesAsync(string fullName)
    {
        var typeInfo = Types.FirstOrDefault(t => t.FullName == fullName);
        if (typeInfo == null || typeInfo.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new Microsoft.Data.SqlClient.SqlConnection(_connectionService.ConnectionString);
            var sql = @"
                DECLARE @TypeId INT;
                SELECT @TypeId = user_type_id FROM sys.types WHERE name = @Name AND schema_id = SCHEMA_ID(@Schema);

                IF @TypeId IS NOT NULL
                BEGIN
                    SELECT DISTINCT SchemaName, ObjectName, ObjectType
                    FROM (
                        SELECT s.name AS SchemaName, o.name AS ObjectName, 
                               CASE WHEN o.type = 'V' THEN 'View' ELSE 'Table' END AS ObjectType
                        FROM sys.columns c
                        JOIN sys.objects o ON c.object_id = o.object_id
                        JOIN sys.schemas s ON o.schema_id = s.schema_id
                        WHERE c.user_type_id = @TypeId AND o.type IN ('U', 'V')
                        
                        UNION ALL

                        SELECT s.name AS SchemaName, tt.name AS ObjectName, 
                               'Type' AS ObjectType
                        FROM sys.columns c
                        JOIN sys.table_types tt ON c.object_id = tt.type_table_object_id
                        JOIN sys.schemas s ON tt.schema_id = s.schema_id
                        WHERE c.user_type_id = @TypeId
                        
                        UNION ALL
                        
                        SELECT s.name AS SchemaName, o.name AS ObjectName, 
                               CASE WHEN o.type IN ('P', 'PC') THEN 'SP' ELSE 'Function' END AS ObjectType
                        FROM sys.parameters p
                        JOIN sys.objects o ON p.object_id = o.object_id
                        JOIN sys.schemas s ON o.schema_id = s.schema_id
                        WHERE p.user_type_id = @TypeId
                        
                        UNION ALL
                        
                        SELECT s.name AS SchemaName, o.name AS ObjectName, 
                               CASE WHEN o.type IN ('P', 'PC') THEN 'SP'
                                    WHEN o.type = 'V' THEN 'View'
                                    WHEN o.type IN ('FN', 'IF', 'TF') THEN 'Function'
                                    ELSE 'Other' END AS ObjectType
                        FROM sys.sql_expression_dependencies d
                        JOIN sys.objects o ON d.referencing_id = o.object_id
                        JOIN sys.schemas s ON o.schema_id = s.schema_id
                        WHERE d.referenced_class = 6 AND d.referenced_id = @TypeId
                    ) AS results
                    ORDER BY ObjectType, SchemaName, ObjectName;
                END
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@Schema", typeInfo.Schema);
            cmd.Parameters.AddWithValue("@Name", typeInfo.Name);
            cmd.CommandTimeout = 300;

            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();
            
            var usedBy = new List<Dependency>();
            while (await reader.ReadAsync())
            {
                usedBy.Add(new Dependency
                {
                    Schema = await reader.IsDBNullAsync(0) ? string.Empty : reader.GetString(0),
                    Name = await reader.IsDBNullAsync(1) ? string.Empty : reader.GetString(1),
                    Type = await reader.IsDBNullAsync(2) ? string.Empty : reader.GetString(2)
                });
            }
            
            typeInfo.UsedBy = usedBy;
            typeInfo.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading dependencies for type {Type}", fullName);
            OnError?.Invoke($"Error fetching dependencies for Type {fullName}: {ex.Message}");
        }
    }

    public async Task LoadTriggersAsync()
    {
        if (AreTriggersLoaded || !IsDatabaseConnected) return;

        IsLoadingTriggers = true;
        Triggers = new List<TriggerInfo>();
        OnTriggersLoaded?.Invoke();

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            var batchSql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT
                    tr.object_id AS ObjectId,
                    CASE WHEN tr.parent_class = 1 THEN ISNULL(ps.name, '') ELSE '' END AS SchemaName,
                    tr.name AS TriggerName,
                    CASE WHEN tr.parent_class = 0 THEN 'DDL' ELSE 'DML' END AS ParentClass,
                    CASE
                        WHEN tr.parent_class = 0 THEN 'Database'
                        WHEN po.type = 'V' THEN 'View'
                        ELSE 'Table'
                    END AS ParentType,
                    ps.name AS ParentSchema,
                    po.name AS ParentName,
                    tr.is_instead_of_trigger AS IsInsteadOf,
                    tr.is_disabled AS IsDisabled,
                    tr.create_date AS CreatedDate,
                    tr.modify_date AS ModifiedDate
                FROM sys.triggers tr
                LEFT JOIN sys.objects po ON tr.parent_class = 1 AND tr.parent_id = po.object_id
                LEFT JOIN sys.schemas ps ON po.schema_id = ps.schema_id
                WHERE tr.is_ms_shipped = 0
                ORDER BY SchemaName, tr.name;

                SELECT
                    te.object_id AS ObjectId,
                    te.type_desc AS EventType
                FROM sys.trigger_events te
                JOIN sys.triggers tr ON te.object_id = tr.object_id
                WHERE tr.is_ms_shipped = 0
                ORDER BY te.object_id, te.type;
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = batchSql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();

            var newTriggers = new List<TriggerInfo>();
            var triggerById = new Dictionary<int, TriggerInfo>();
            while (await reader.ReadAsync())
            {
                int objId = reader.GetInt32(0);
                var tr = new TriggerInfo
                {
                    ObjectId = objId,
                    Schema = await reader.IsDBNullAsync(1) ? string.Empty : reader.GetString(1),
                    Name = reader.GetString(2),
                    ParentClass = reader.GetString(3),
                    ParentType = reader.GetString(4),
                    ParentSchema = await reader.IsDBNullAsync(5) ? null : reader.GetString(5),
                    ParentName = await reader.IsDBNullAsync(6) ? null : reader.GetString(6),
                    IsInsteadOf = reader.GetBoolean(7),
                    IsDisabled = reader.GetBoolean(8),
                    CreatedDate = await reader.IsDBNullAsync(9) ? null : reader.GetDateTime(9),
                    ModifiedDate = await reader.IsDBNullAsync(10) ? null : reader.GetDateTime(10)
                };
                newTriggers.Add(tr);
                triggerById[objId] = tr;
            }

            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    int objId = reader.GetInt32(0);
                    string eventType = reader.GetString(1);
                    if (triggerById.TryGetValue(objId, out var tr) && !tr.Events.Contains(eventType, StringComparer.OrdinalIgnoreCase))
                    {
                        tr.Events.Add(eventType);
                    }
                }
            }

            Triggers = newTriggers;
            AreTriggersLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Triggers");
            OnError?.Invoke($"Error loading triggers: {ex.Message}");
        }
        finally
        {
            IsLoadingTriggers = false;
            OnTriggersLoaded?.Invoke();
        }
    }

    public async Task LoadTriggerDependenciesAsync(string fullName)
    {
        var trigger = Triggers.FirstOrDefault(t => t.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (trigger == null || trigger.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            var sql = @"
                SELECT DISTINCT
                    ISNULL(d.referenced_schema_name, s.name) AS TargetSchema,
                    d.referenced_entity_name AS TargetName,
                    ro.type AS TargetType
                FROM sys.sql_expression_dependencies d
                LEFT JOIN sys.objects ro ON d.referenced_id = ro.object_id
                LEFT JOIN sys.schemas s ON ro.schema_id = s.schema_id
                WHERE d.referencing_id = @ObjectId
                  AND d.referenced_entity_name IS NOT NULL
                OPTION (RECOMPILE);
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@ObjectId", trigger.ObjectId);
            cmd.CommandTimeout = 300;

            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();

            var deps = new List<Dependency>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync())
            {
                var tSchema = await reader.IsDBNullAsync(0) ? string.Empty : reader.GetString(0);
                var tName = await reader.IsDBNullAsync(1) ? string.Empty : reader.GetString(1);
                var tType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();
                // Skip SQL Server trigger pseudo-tables (inserted/deleted), #temp tables, and unresolved schema-less entries
                if (string.IsNullOrEmpty(tSchema) || string.IsNullOrEmpty(tName)) continue;

                string depType = tType switch
                {
                    "U" => "Table",
                    "V" => "View",
                    "P" or "PC" => "Procedure",
                    "FN" or "IF" or "TF" or "FS" or "FT" => "Function",
                    "SN" => "Synonym",
                    "SO" => "Sequence",
                    _ => "Object"
                };

                var dep = new Dependency { Schema = tSchema, Name = tName, Type = depType };
                if (seen.Add($"{depType}:{dep.FullName}"))
                {
                    deps.Add(dep);
                }
            }

            trigger.Dependencies = deps;
            trigger.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching dependencies for trigger {FullName}", fullName);
            OnError?.Invoke($"Error fetching dependencies for trigger {fullName}: {ex.Message}");
        }
    }

    public async Task LoadSynonymsAsync()
    {
        if (AreSynonymsLoaded || !IsDatabaseConnected) return;

        IsLoadingSynonyms = true;
        Synonyms = new List<SynonymInfo>();
        OnSynonymsLoaded?.Invoke();

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            var sql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                SELECT
                    s.name AS SchemaName,
                    syn.name AS SynonymName,
                    syn.base_object_name AS BaseObjectName,
                    syn.create_date AS CreatedDate,
                    syn.modify_date AS ModifiedDate
                FROM sys.synonyms syn
                JOIN sys.schemas s ON syn.schema_id = s.schema_id
                WHERE syn.is_ms_shipped = 0
                ORDER BY s.name, syn.name;
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();
            var newSynonyms = new List<SynonymInfo>();
            while (await reader.ReadAsync())
            {
                var syn = new SynonymInfo
                {
                    Schema = reader.GetString(0),
                    Name = reader.GetString(1),
                    BaseObjectName = await reader.IsDBNullAsync(2) ? string.Empty : reader.GetString(2),
                    CreatedDate = await reader.IsDBNullAsync(3) ? null : reader.GetDateTime(3),
                    ModifiedDate = await reader.IsDBNullAsync(4) ? null : reader.GetDateTime(4)
                };
                syn.ParseBaseObjectName();
                newSynonyms.Add(syn);
            }

            Synonyms = newSynonyms;
            AreSynonymsLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Synonyms");
            OnError?.Invoke($"Error loading synonyms: {ex.Message}");
        }
        finally
        {
            IsLoadingSynonyms = false;
            OnSynonymsLoaded?.Invoke();
        }
    }

    public sealed record ResolvedSynonymTarget(
        string TargetKind,
        TableInfo? Table = null,
        ViewInfo? View = null,
        SpInfo? Procedure = null,
        FunctionInfo? Function = null);

    /// <summary>
    /// Resolves a synonym to its underlying object within the currently connected database
    /// (Tables, Views, Stored Procedures, or Functions) for SQL autocomplete and documentation.
    /// Cross-database, linked-server, sequence, and unresolved synonyms return null.
    /// </summary>
    public ResolvedSynonymTarget? ResolveLocalSynonymForAutocomplete(SynonymInfo? syn)
        => ResolveLocalSynonymTarget(syn, ActiveDatabase, Tables, Views, StoredProcedures, Functions);

    private static ResolvedSynonymTarget? ResolveLocalSynonymTarget(
        SynonymInfo? syn,
        string activeDatabase,
        IReadOnlyList<TableInfo> tables,
        IReadOnlyList<ViewInfo> views,
        IReadOnlyList<SpInfo> sps,
        IReadOnlyList<FunctionInfo> functions)
    {
        if (syn == null || string.IsNullOrWhiteSpace(syn.TargetObject)) return null;
        if (!string.IsNullOrEmpty(syn.TargetServer)) return null;
        if (!string.IsNullOrEmpty(syn.TargetDatabase) &&
            !string.Equals(syn.TargetDatabase, activeDatabase, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var targetSchema = !string.IsNullOrEmpty(syn.TargetSchema) ? syn.TargetSchema : "dbo";
        var targetFull = $"[{targetSchema}].[{syn.TargetObject}]";

        var table = tables.FirstOrDefault(t => t.FullName.Equals(targetFull, StringComparison.OrdinalIgnoreCase));
        if (table != null) return new ResolvedSynonymTarget("Table", Table: table);

        var view = views.FirstOrDefault(v => v.FullName.Equals(targetFull, StringComparison.OrdinalIgnoreCase));
        if (view != null) return new ResolvedSynonymTarget("View", View: view);

        var sp = sps.FirstOrDefault(s => s.FullName.Equals(targetFull, StringComparison.OrdinalIgnoreCase));
        if (sp != null) return new ResolvedSynonymTarget("Procedure", Procedure: sp);

        var fn = functions.FirstOrDefault(f => f.FullName.Equals(targetFull, StringComparison.OrdinalIgnoreCase));
        if (fn != null) return new ResolvedSynonymTarget("Function", Function: fn);

        return null;
    }

    /// <summary>
    /// Builds JavaScript-ready autocomplete descriptors for all locally resolved synonyms
    /// (Table, View, Stored Procedure, or Function targets).
    /// </summary>
    public List<object> GetAutocompleteSynonyms()
    {
        var result = new List<object>();
        foreach (var syn in Synonyms)
        {
            var resolved = ResolveLocalSynonymForAutocomplete(syn);
            if (resolved == null) continue;

            if (resolved.Table != null)
            {
                var t = resolved.Table;
                result.Add(new
                {
                    name = syn.Name,
                    schema = syn.Schema,
                    fullName = syn.FullName,
                    targetKind = "Table",
                    targetFullName = t.FullName,
                    columns = t.Columns.Select(c => c.Name).ToList(),
                    primaryKeys = t.Columns.Where(c => c.IsPrimaryKey).Select(c => c.Name).ToList(),
                    relations = BuildAutocompleteRelations(t.OutgoingKeys, t.IncomingKeys)
                });
            }
            else if (resolved.View != null)
            {
                var v = resolved.View;
                result.Add(new
                {
                    name = syn.Name,
                    schema = syn.Schema,
                    fullName = syn.FullName,
                    targetKind = "View",
                    targetFullName = v.FullName,
                    columns = v.Columns.Select(c => c.Name).ToList(),
                    relations = BuildAutocompleteRelations(v.OutgoingKeys, v.IncomingKeys)
                });
            }
            else if (resolved.Procedure != null)
            {
                var s = resolved.Procedure;
                result.Add(new
                {
                    name = syn.Name,
                    schema = syn.Schema,
                    fullName = syn.FullName,
                    targetKind = "Procedure",
                    targetFullName = s.FullName,
                    parameters = s.Parameters.Select(p => new { name = p.Name, type = p.DisplayType }).ToList()
                });
            }
            else if (resolved.Function != null)
            {
                var f = resolved.Function;
                result.Add(new
                {
                    name = syn.Name,
                    schema = syn.Schema,
                    fullName = syn.FullName,
                    targetKind = "Function",
                    targetFullName = f.FullName,
                    functionType = f.FunctionType,
                    parameters = f.Parameters.Select(p => new { name = p.Name, type = p.DisplayType }).ToList()
                });
            }
        }
        return result;
    }

    public async Task LoadSequencesAsync()
    {
        if (AreSequencesLoaded || !IsDatabaseConnected) return;

        IsLoadingSequences = true;
        Sequences = new List<SequenceInfo>();
        OnSequencesLoaded?.Invoke();

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();

            var sql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                IF OBJECT_ID('sys.sequences') IS NOT NULL
                BEGIN
                    SELECT
                        s.name AS SchemaName,
                        seq.name AS SequenceName,
                        t.name AS DataType,
                        seq.precision AS Precision,
                        seq.scale AS Scale,
                        CAST(seq.start_value AS NVARCHAR(100)) AS StartValue,
                        CAST(seq.increment AS NVARCHAR(100)) AS Increment,
                        CAST(seq.minimum_value AS NVARCHAR(100)) AS MinimumValue,
                        CAST(seq.maximum_value AS NVARCHAR(100)) AS MaximumValue,
                        CAST(seq.current_value AS NVARCHAR(100)) AS CurrentValue,
                        seq.is_cycling AS IsCycling,
                        seq.is_cached AS IsCached,
                        CAST(seq.cache_size AS NVARCHAR(100)) AS CacheSize,
                        seq.is_exhausted AS IsExhausted,
                        seq.create_date AS CreatedDate,
                        seq.modify_date AS ModifiedDate
                    FROM sys.sequences seq
                    JOIN sys.schemas s ON seq.schema_id = s.schema_id
                    JOIN sys.types t ON seq.user_type_id = t.user_type_id
                    WHERE seq.is_ms_shipped = 0
                    ORDER BY s.name, seq.name;
                END
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = 600;

            using var reader = await cmd.ExecuteReaderAsync();
            var newSequences = new List<SequenceInfo>();
            while (await reader.ReadAsync())
            {
                newSequences.Add(new SequenceInfo
                {
                    Schema = reader.GetString(0),
                    Name = reader.GetString(1),
                    DataType = await reader.IsDBNullAsync(2) ? string.Empty : reader.GetString(2),
                    Precision = await reader.IsDBNullAsync(3) ? (byte)0 : Convert.ToByte(reader.GetValue(3)),
                    Scale = await reader.IsDBNullAsync(4) ? (byte)0 : Convert.ToByte(reader.GetValue(4)),
                    StartValue = await reader.IsDBNullAsync(5) ? string.Empty : reader.GetString(5),
                    Increment = await reader.IsDBNullAsync(6) ? string.Empty : reader.GetString(6),
                    MinimumValue = await reader.IsDBNullAsync(7) ? string.Empty : reader.GetString(7),
                    MaximumValue = await reader.IsDBNullAsync(8) ? string.Empty : reader.GetString(8),
                    CurrentValue = await reader.IsDBNullAsync(9) ? string.Empty : reader.GetString(9),
                    IsCycling = !await reader.IsDBNullAsync(10) && reader.GetBoolean(10),
                    IsCached = !await reader.IsDBNullAsync(11) && reader.GetBoolean(11),
                    CacheSize = await reader.IsDBNullAsync(12) ? null : reader.GetString(12),
                    IsExhausted = !await reader.IsDBNullAsync(13) && reader.GetBoolean(13),
                    CreatedDate = await reader.IsDBNullAsync(14) ? null : reader.GetDateTime(14),
                    ModifiedDate = await reader.IsDBNullAsync(15) ? null : reader.GetDateTime(15)
                });
            }

            Sequences = newSequences;
            AreSequencesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading Sequences");
            OnError?.Invoke($"Error loading sequences: {ex.Message}");
        }
        finally
        {
            IsLoadingSequences = false;
            OnSequencesLoaded?.Invoke();
        }
    }

    public async Task LoadSequenceDependenciesAsync(string fullName)
    {
        var sequence = Sequences.FirstOrDefault(s => s.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (sequence == null || sequence.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            var sql = @"
                DECLARE @SeqId INT = OBJECT_ID(@FullName);

                IF @SeqId IS NOT NULL
                BEGIN
                    SELECT DISTINCT
                        CASE WHEN o.type IN ('D', 'C') AND po.object_id IS NOT NULL THEN ps.name ELSE s.name END AS SourceSchema,
                        CASE WHEN o.type IN ('D', 'C') AND po.object_id IS NOT NULL THEN po.name ELSE o.name END AS SourceName,
                        CASE WHEN o.type IN ('D', 'C') AND po.object_id IS NOT NULL THEN po.type ELSE o.type END AS SourceType
                    FROM sys.sql_expression_dependencies d
                    JOIN sys.objects o ON d.referencing_id = o.object_id
                    JOIN sys.schemas s ON o.schema_id = s.schema_id
                    LEFT JOIN sys.objects po ON o.parent_object_id = po.object_id
                    LEFT JOIN sys.schemas ps ON po.schema_id = ps.schema_id
                    WHERE d.referenced_id = @SeqId
                    OPTION (RECOMPILE);
                END
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.CommandTimeout = 300;

            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();

            var usedBy = new List<Dependency>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadAsync())
            {
                var srcSchema = await reader.IsDBNullAsync(0) ? string.Empty : reader.GetString(0);
                var srcName = await reader.IsDBNullAsync(1) ? string.Empty : reader.GetString(1);
                var srcType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();
                if (string.IsNullOrEmpty(srcName)) continue;

                string depType = srcType switch
                {
                    "U" => "Table",
                    "V" => "View",
                    "P" or "PC" => "Procedure",
                    "FN" or "IF" or "TF" or "FS" or "FT" => "Function",
                    "TR" or "TA" => "Trigger",
                    _ => "Other"
                };

                var dep = new Dependency { Schema = srcSchema, Name = srcName, Type = depType };
                if (seen.Add($"{depType}:{dep.FullName}"))
                {
                    usedBy.Add(dep);
                }
            }

            sequence.UsedBy = usedBy;
            sequence.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching dependencies for sequence {FullName}", fullName);
            OnError?.Invoke($"Error fetching dependencies for sequence {fullName}: {ex.Message}");
        }
    }

    private static readonly ConcurrentDictionary<string, bool> _seqKeySupportedCache = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<bool> SupportsOptimizeForSequentialKeyAsync(SqlConnection conn)
    {
        string cacheKey = $"{conn.DataSource}|{conn.ServerVersion}";
        if (_seqKeySupportedCache.TryGetValue(cacheKey, out bool cached))
            return cached;

        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT CASE WHEN COL_LENGTH('sys.indexes', 'optimize_for_sequential_key') IS NOT NULL THEN CAST(1 AS BIT) ELSE CAST(0 AS BIT) END";
            object? result = await cmd.ExecuteScalarAsync();
            bool supported = result != null && result != DBNull.Value && Convert.ToBoolean(result);
            _seqKeySupportedCache[cacheKey] = supported;
            return supported;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<Dictionary<int, List<(int PartitionNumber, string Compression)>>> ReadPartitionCompressionsAsync(SqlDataReader reader)
    {
        var result = new Dictionary<int, List<(int PartitionNumber, string Compression)>>();
        while (await reader.ReadAsync())
        {
            int indexId = Convert.ToInt32(reader.GetValue(0));
            int partitionNumber = Convert.ToInt32(reader.GetValue(1));
            string compression = await reader.IsDBNullAsync(2) ? "NONE" : reader.GetString(2);

            if (!result.TryGetValue(indexId, out var list))
            {
                list = new List<(int PartitionNumber, string Compression)>();
                result[indexId] = list;
            }
            list.Add((partitionNumber, compression));
        }
        return result;
    }

    public static string? FormatDataCompressionClause(IReadOnlyList<(int PartitionNumber, string Compression)> partitions)
    {
        if (partitions == null || partitions.Count == 0)
            return null;

        var normalized = new List<(int PartitionNumber, string Compression)>(partitions.Count);
        bool anyCompressed = false;
        string? firstCompression = null;
        bool allSame = true;

        for (int i = 0; i < partitions.Count; i++)
        {
            string comp = string.IsNullOrWhiteSpace(partitions[i].Compression)
                ? "NONE"
                : partitions[i].Compression.Trim().ToUpperInvariant();

            if (!string.Equals(comp, "NONE", StringComparison.Ordinal))
                anyCompressed = true;

            if (firstCompression == null)
                firstCompression = comp;
            else if (!string.Equals(firstCompression, comp, StringComparison.Ordinal))
                allSame = false;

            normalized.Add((partitions[i].PartitionNumber, comp));
        }

        if (!anyCompressed || firstCompression == null)
            return null;

        if (allSame)
            return $"DATA_COMPRESSION = {firstCompression}";

        normalized.Sort((a, b) => a.PartitionNumber.CompareTo(b.PartitionNumber));

        var byCompression = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var compressionOrder = new List<string>();
        foreach (var (partNum, comp) in normalized)
        {
            if (!byCompression.TryGetValue(comp, out var list))
            {
                list = new List<int>();
                byCompression[comp] = list;
                compressionOrder.Add(comp);
            }
            list.Add(partNum);
        }

        var parts = new List<string>(compressionOrder.Count);
        foreach (string comp in compressionOrder)
        {
            var nums = byCompression[comp];
            var ranges = new List<string>();
            int runStart = nums[0];
            int runEnd = nums[0];

            for (int i = 1; i < nums.Count; i++)
            {
                if (nums[i] == runEnd)
                    continue;

                if (nums[i] == runEnd + 1)
                {
                    runEnd = nums[i];
                }
                else
                {
                    ranges.Add(runStart == runEnd ? $"{runStart}" : $"{runStart} TO {runEnd}");
                    runStart = nums[i];
                    runEnd = nums[i];
                }
            }
            ranges.Add(runStart == runEnd ? $"{runStart}" : $"{runStart} TO {runEnd}");
            parts.Add($"DATA_COMPRESSION = {comp} ON PARTITIONS ({string.Join(", ", ranges)})");
        }

        return string.Join(", ", parts);
    }

    public static string BuildIndexWithClause(TableIndexInfo? idx)
    {
        if (idx == null)
            return string.Empty;

        string typeDesc = idx.TypeDesc ?? string.Empty;
        bool isColumnstore = idx.IndexType is 5 or 6 || typeDesc.Contains("COLUMNSTORE", StringComparison.OrdinalIgnoreCase);
        bool isHash = idx.IndexType == 7 || typeDesc.Contains("HASH", StringComparison.OrdinalIgnoreCase);
        bool isXml = idx.IndexType == 3 || string.Equals(typeDesc, "XML", StringComparison.OrdinalIgnoreCase);
        bool isSpatial = idx.IndexType == 4 || string.Equals(typeDesc, "SPATIAL", StringComparison.OrdinalIgnoreCase);

        if (isHash)
            return string.Empty;

        var opts = new List<string>();
        if (isColumnstore)
        {
            if (!string.IsNullOrEmpty(idx.DataCompressionClause) &&
                !string.Equals(idx.DataCompressionClause, "DATA_COMPRESSION = COLUMNSTORE", StringComparison.OrdinalIgnoreCase))
            {
                opts.Add(idx.DataCompressionClause);
            }

            return opts.Count > 0 ? $"WITH ({string.Join(", ", opts)})" : string.Empty;
        }

        if (idx.PadIndex)
            opts.Add("PAD_INDEX = ON");

        if (!isXml && idx.StatisticsNoRecompute)
            opts.Add("STATISTICS_NORECOMPUTE = ON");

        if (!isXml && !isSpatial && idx.IgnoreDupKey)
            opts.Add("IGNORE_DUP_KEY = ON");

        if (!idx.AllowRowLocks)
            opts.Add("ALLOW_ROW_LOCKS = OFF");

        if (!idx.AllowPageLocks)
            opts.Add("ALLOW_PAGE_LOCKS = OFF");

        if (idx.FillFactor > 0)
            opts.Add($"FILLFACTOR = {idx.FillFactor}");

        if (!isXml && !isSpatial && idx.OptimizeForSequentialKey == true)
            opts.Add("OPTIMIZE_FOR_SEQUENTIAL_KEY = ON");

        if (!isXml && !string.IsNullOrEmpty(idx.DataCompressionClause))
            opts.Add(idx.DataCompressionClause);

        return opts.Count > 0 ? $"WITH ({string.Join(", ", opts)})" : string.Empty;
    }

    public async Task LoadTableIndexesAsync(string fullName)
    {
        var table = Tables.FirstOrDefault(t => t.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (table == null || table.AreIndexesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();
            bool hasSeqKey = await SupportsOptimizeForSequentialKeyAsync(conn);
            string seqKeySelect = hasSeqKey
                ? "i.optimize_for_sequential_key AS OptimizeForSequentialKey,"
                : "CAST(NULL AS BIT) AS OptimizeForSequentialKey,";

            var sql = @"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

                DECLARE @TableId INT = OBJECT_ID(@FullName);
                IF @TableId IS NOT NULL
                BEGIN
                    SELECT
                        i.index_id AS IndexId,
                        i.name AS IndexName,
                        CAST(i.type AS INT) AS IndexType,
                        i.type_desc AS TypeDesc,
                        i.is_unique AS IsUnique,
                        i.is_primary_key AS IsPrimaryKey,
                        i.is_unique_constraint AS IsUniqueConstraint,
                        i.is_disabled AS IsDisabled,
                        i.has_filter AS HasFilter,
                        i.filter_definition AS FilterDefinition,
                        i.fill_factor AS IndexFillFactor,
                        i.is_padded AS IsPadded,
                        ISNULL(st.no_recompute, 0) AS StatisticsNoRecompute,
                        i.ignore_dup_key AS IgnoreDupKey,
                        i.allow_row_locks AS AllowRowLocks,
                        i.allow_page_locks AS AllowPageLocks,
                        /*SEQ_KEY_SELECT*/
                        c.name AS ColumnName,
                        ic.key_ordinal AS KeyOrdinal,
                        ic.is_descending_key AS IsDescending,
                        ic.is_included_column AS IsIncluded
                    FROM sys.indexes i
                    LEFT JOIN sys.stats st ON st.object_id = i.object_id AND st.stats_id = i.index_id
                    LEFT JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
                    LEFT JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
                    WHERE i.object_id = @TableId
                      AND i.type > 0
                      AND i.name IS NOT NULL
                    ORDER BY i.is_primary_key DESC, i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id;

                    SELECT
                        p.index_id AS IndexId,
                        p.partition_number AS PartitionNumber,
                        p.data_compression_desc AS DataCompression
                    FROM sys.partitions p
                    WHERE p.object_id = @TableId
                      AND p.index_id > 0
                    ORDER BY p.index_id, p.partition_number;
                END
            ".Replace("/*SEQ_KEY_SELECT*/", seqKeySelect);

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.CommandTimeout = 300;

            using var reader = await cmd.ExecuteReaderAsync();

            var indexMap = new Dictionary<int, TableIndexInfo>();
            var ordered = new List<TableIndexInfo>();
            while (await reader.ReadAsync())
            {
                int indexId = reader.GetInt32(0);
                if (!indexMap.TryGetValue(indexId, out var idx))
                {
                    idx = new TableIndexInfo
                    {
                        Name = reader.GetString(1),
                        IndexType = await reader.IsDBNullAsync(2) ? 0 : Convert.ToInt32(reader.GetValue(2)),
                        TypeDesc = await reader.IsDBNullAsync(3) ? string.Empty : reader.GetString(3),
                        IsUnique = reader.GetBoolean(4),
                        IsPrimaryKey = reader.GetBoolean(5),
                        IsUniqueConstraint = reader.GetBoolean(6),
                        IsDisabled = reader.GetBoolean(7),
                        HasFilter = reader.GetBoolean(8),
                        FilterDefinition = await reader.IsDBNullAsync(9) ? null : reader.GetString(9),
                        FillFactor = await reader.IsDBNullAsync(10) ? 0 : Convert.ToInt32(reader.GetValue(10)),
                        PadIndex = !await reader.IsDBNullAsync(11) && Convert.ToBoolean(reader.GetValue(11)),
                        StatisticsNoRecompute = !await reader.IsDBNullAsync(12) && Convert.ToBoolean(reader.GetValue(12)),
                        IgnoreDupKey = !await reader.IsDBNullAsync(13) && Convert.ToBoolean(reader.GetValue(13)),
                        AllowRowLocks = await reader.IsDBNullAsync(14) || Convert.ToBoolean(reader.GetValue(14)),
                        AllowPageLocks = await reader.IsDBNullAsync(15) || Convert.ToBoolean(reader.GetValue(15)),
                        OptimizeForSequentialKey = await reader.IsDBNullAsync(16) ? null : Convert.ToBoolean(reader.GetValue(16))
                    };
                    indexMap[indexId] = idx;
                    ordered.Add(idx);
                }

                if (!await reader.IsDBNullAsync(17))
                {
                    idx.Columns.Add(new TableIndexColumnInfo
                    {
                        Name = reader.GetString(17),
                        KeyOrdinal = await reader.IsDBNullAsync(18) ? 0 : Convert.ToInt32(reader.GetValue(18)),
                        IsDescending = !await reader.IsDBNullAsync(19) && Convert.ToBoolean(reader.GetValue(19)),
                        IsIncluded = !await reader.IsDBNullAsync(20) && Convert.ToBoolean(reader.GetValue(20))
                    });
                }
            }

            if (await reader.NextResultAsync())
            {
                var partitionCompressions = await ReadPartitionCompressionsAsync(reader);
                foreach (var (indexId, idx) in indexMap)
                {
                    if (partitionCompressions.TryGetValue(indexId, out var parts))
                    {
                        idx.DataCompressionClause = FormatDataCompressionClause(parts);
                    }
                }
            }

            table.Indexes = ordered;
            table.AreIndexesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading indexes for table {FullName}", fullName);
            OnError?.Invoke($"Error loading indexes for table {fullName}: {ex.Message}");
        }
    }

    public async Task LoadTableDependenciesAsync(string fullName)
    {
        var table = Tables.FirstOrDefault(t => t.FullName == fullName);
        if (table == null || table.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            
            var sql = @"
                DECLARE @RefId INT = OBJECT_ID(@FullName);

                SELECT DISTINCT
                    s.name AS SourceSchema,
                    o.name AS SourceName,
                    o.type AS SourceType
                FROM sys.sql_expression_dependencies d
                JOIN sys.objects o ON d.referencing_id = o.object_id
                JOIN sys.schemas s ON o.schema_id = s.schema_id
                WHERE d.referenced_id = @RefId
                OPTION (RECOMPILE);

                SELECT
                    ISNULL(s.name, '') AS TriggerSchema,
                    tr.name AS TriggerName,
                    tr.is_instead_of_trigger AS IsInsteadOf,
                    tr.is_disabled AS IsDisabled
                FROM sys.triggers tr
                JOIN sys.objects o ON tr.object_id = o.object_id
                LEFT JOIN sys.schemas s ON o.schema_id = s.schema_id
                WHERE tr.parent_class = 1
                  AND tr.parent_id = @RefId
                  AND tr.is_ms_shipped = 0
                ORDER BY tr.name;";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.CommandTimeout = 300;

            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();
            
            table.ReferencedByViews.Clear();
            table.ReferencedBySPs.Clear();
            table.ReferencedByTriggers.Clear();
            var crossTableTriggers = new List<Dependency>();

            while (await reader.ReadAsync())
            {
                var schema = await reader.IsDBNullAsync(0) ? string.Empty : reader.GetString(0);
                var name = await reader.IsDBNullAsync(1) ? string.Empty : reader.GetString(1);
                var type = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();
                if (string.IsNullOrEmpty(name)) continue;

                if (type == "V")
                    table.ReferencedByViews.Add(new Dependency { Schema = schema, Name = name, Type = "View" });
                else if (type == "P")
                    table.ReferencedBySPs.Add(new Dependency { Schema = schema, Name = name, Type = "Procedure" });
                else if (type == "FN" || type == "IF" || type == "TF")
                    table.ReferencedBySPs.Add(new Dependency { Schema = schema, Name = name, Type = "Function" });
                else if (type == "TR" || type == "TA")
                    crossTableTriggers.Add(new Dependency { Schema = schema, Name = name, Type = "Trigger (References Table)" });
            }

            var seenTriggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var schema = await reader.IsDBNullAsync(0) ? string.Empty : reader.GetString(0);
                    var name = await reader.IsDBNullAsync(1) ? string.Empty : reader.GetString(1);
                    bool isInsteadOf = !await reader.IsDBNullAsync(2) && reader.GetBoolean(2);
                    bool isDisabled = !await reader.IsDBNullAsync(3) && reader.GetBoolean(3);
                    if (string.IsNullOrEmpty(name)) continue;

                    var timing = isInsteadOf ? "INSTEAD OF" : "AFTER";
                    var state = isDisabled ? ", Disabled" : "";
                    var dep = new Dependency { Schema = schema, Name = name, Type = $"Trigger ({timing}{state})" };
                    if (seenTriggers.Add(dep.FullName))
                    {
                        table.ReferencedByTriggers.Add(dep);
                    }
                }
            }

            foreach (var trDep in crossTableTriggers)
            {
                if (seenTriggers.Add(trDep.FullName))
                {
                    table.ReferencedByTriggers.Add(trDep);
                }
            }

            table.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching dependencies for table {FullName}", fullName);
            OnError?.Invoke($"Error fetching dependencies for table {fullName}: {ex.Message}");
        }
    }

    private static string NormalizeDataType(string dataType)
    {
        if (string.IsNullOrWhiteSpace(dataType)) return dataType;
        return dataType switch
        {
            "System.Byte[]" => "rowversion",
            "System.String" => "nvarchar",
            "System.Int32"  => "int",
            "System.Int64"  => "bigint",
            "System.Int16"  => "smallint",
            "System.Byte"   => "tinyint",
            "System.Boolean" => "bit",
            "System.DateTime" => "datetime",
            "System.Decimal" => "decimal",
            "System.Double"  => "float",
            "System.Single"  => "real",
            "System.Guid"    => "uniqueidentifier",
            _ => dataType.Contains('.') ? dataType.Split('.').Last() : dataType
        };
    }

    public async Task LoadViewLineageAndDependenciesAsync(string fullName)
    {
        var view = Views.FirstOrDefault(v => v.FullName == fullName);
        if (view == null || view.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            
            // 1. Column Lineage
            var lineageSql = $@"
                SELECT 
                    ISNULL(d.referenced_schema_name, 'dbo') AS SourceSchema,
                    d.referenced_entity_name AS SourceTable,
                    d.referenced_minor_name AS SourceColumn
                FROM sys.dm_sql_referenced_entities('{view.FullName}', 'OBJECT') d
                WHERE d.referenced_minor_name IS NOT NULL";

            using var cmdLineage = conn.CreateCommand();
            cmdLineage.CommandText = lineageSql;
            cmdLineage.CommandTimeout = 300;
            
            await conn.OpenAsync();
            using var readerLineage = await cmdLineage.ExecuteReaderAsync();
            var colDict = view.Columns.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);
            
            while (await readerLineage.ReadAsync())
            {
                var sourceSchema = readerLineage.GetString(0);
                var sourceTable = readerLineage.GetString(1);
                var sourceColName = readerLineage.GetString(2);
                if (colDict.TryGetValue(sourceColName, out var col) && string.IsNullOrEmpty(col.SourceTable))
                {
                    col.SourceSchema = sourceSchema;
                    col.SourceTable = sourceTable;
                    col.SourceColumn = sourceColName;
                }
            }
            await readerLineage.CloseAsync();

            // 2. Dependencies (What this view references, and what references this view)
            var depsSql = @"
                DECLARE @RefId INT = OBJECT_ID(@FullName);

                -- What it references (Parents)
                SELECT DISTINCT
                    ISNULL(d.referenced_schema_name, s.name) AS TargetSchema,
                    d.referenced_entity_name AS TargetName,
                    ro.type AS TargetType
                FROM sys.sql_expression_dependencies d
                LEFT JOIN sys.objects ro ON d.referenced_id = ro.object_id
                LEFT JOIN sys.schemas s ON ro.schema_id = s.schema_id
                WHERE d.referencing_id = @RefId
                OPTION (RECOMPILE);

                -- What references it (Children/ReferencedBySPs)
                SELECT DISTINCT
                    s.name AS SourceSchema,
                    o.name AS SourceName,
                    o.type AS SourceType
                FROM sys.sql_expression_dependencies d
                JOIN sys.objects o ON d.referencing_id = o.object_id
                JOIN sys.schemas s ON o.schema_id = s.schema_id
                WHERE d.referenced_id = @RefId
                OPTION (RECOMPILE);
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = depsSql;
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.CommandTimeout = 300;

            using var reader = await cmd.ExecuteReaderAsync();
            
            view.Parents.Clear();
            while (await reader.ReadAsync())
            {
                var tSchema = await reader.IsDBNullAsync(0) ? null : reader.GetString(0);
                var tName = await reader.IsDBNullAsync(1) ? null : reader.GetString(1);
                var tType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();
                if (!string.IsNullOrEmpty(tSchema))
                {
                    string depType = tType == "V" ? "View" : (tType == "U" ? "Table" : "Function");
                    view.Parents.Add(new Dependency { Schema = tSchema, Name = tName, Type = depType });
                }
            }

            view.Children.Clear();
            view.ReferencedBySPs.Clear();
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var sSchema = await reader.IsDBNullAsync(0) ? null : reader.GetString(0);
                    var sName = await reader.IsDBNullAsync(1) ? null : reader.GetString(1);
                    var sType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();

                    if (sType == "V")
                        view.Children.Add(new Dependency { Schema = sSchema, Name = sName, Type = "View" });
                    else if (sType == "P")
                        view.ReferencedBySPs.Add(new Dependency { Schema = sSchema, Name = sName, Type = "Procedure" });
                    else if (sType is "FN" or "IF" or "TF")
                        view.ReferencedBySPs.Add(new Dependency { Schema = sSchema, Name = sName, Type = "Function" });
                }
            }

            view.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching lineage and dependencies for view {FullName}", fullName);
            OnError?.Invoke($"Error fetching dependencies for view {fullName}: {ex.Message}");
        }
    }

    public async Task LoadSpDependenciesAsync(string fullName)
    {
        var sp = StoredProcedures.FirstOrDefault(s => s.FullName == fullName);
        if (sp == null || sp.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            
            var depsSql = @"
                DECLARE @RefId INT = OBJECT_ID(@FullName);

                -- What it references (Dependencies)
                SELECT DISTINCT
                    ISNULL(d.referenced_schema_name, s.name) AS TargetSchema,
                    d.referenced_entity_name AS TargetName,
                    ro.type AS TargetType,
                    d.referenced_class AS ReferencedClass
                FROM sys.sql_expression_dependencies d
                LEFT JOIN sys.objects ro ON d.referenced_id = ro.object_id
                LEFT JOIN sys.schemas s ON ro.schema_id = s.schema_id
                WHERE d.referencing_id = @RefId
                OPTION (RECOMPILE);

                -- What references it (ReferencedBySPs)
                SELECT DISTINCT
                    s.name AS SourceSchema,
                    o.name AS SourceName,
                    o.type AS SourceType
                FROM sys.sql_expression_dependencies d
                JOIN sys.objects o ON d.referencing_id = o.object_id
                JOIN sys.schemas s ON o.schema_id = s.schema_id
                WHERE d.referenced_id = @RefId
                OPTION (RECOMPILE);
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = depsSql;
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.CommandTimeout = 300;

            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();
            
            sp.Dependencies.Clear();
            while (await reader.ReadAsync())
            {
                var tSchema = await reader.IsDBNullAsync(0) ? null : reader.GetString(0);
                var tName = await reader.IsDBNullAsync(1) ? null : reader.GetString(1);
                var tType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();
                var refClass = await reader.IsDBNullAsync(3) ? (byte)1 : reader.GetByte(3);
                
                if (!string.IsNullOrEmpty(tSchema))
                {
                    string depType = "Function";
                    if (refClass == 6)
                        depType = "Type";
                    else if (tType == "V")
                        depType = "View";
                    else if (tType == "U")
                        depType = "Table";
                    else if (tType == "P")
                        depType = "Procedure";

                    sp.Dependencies.Add(new Dependency { Schema = tSchema, Name = tName, Type = depType });
                }
            }

            sp.ReferencedBySPs.Clear();
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var sSchema = await reader.IsDBNullAsync(0) ? null : reader.GetString(0);
                    var sName = await reader.IsDBNullAsync(1) ? null : reader.GetString(1);
                    var sType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();

                    if (sType == "P")
                        sp.ReferencedBySPs.Add(new Dependency { Schema = sSchema, Name = sName, Type = "Procedure" });
                    else if (sType == "FN" || sType == "IF" || sType == "TF")
                        sp.ReferencedBySPs.Add(new Dependency { Schema = sSchema, Name = sName, Type = "Function" });
                }
            }

            sp.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching dependencies for SP {FullName}", fullName);
            OnError?.Invoke($"Error fetching dependencies for SP {fullName}: {ex.Message}");
        }
    }

    public async Task LoadFunctionDependenciesAsync(string fullName)
    {
        var fn = Functions.FirstOrDefault(f => f.FullName == fullName);
        if (fn == null || fn.AreDependenciesLoaded || string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            
            var depsSql = @"
                DECLARE @RefId INT = OBJECT_ID(@FullName);

                -- What it references (Dependencies)
                SELECT DISTINCT
                    ISNULL(d.referenced_schema_name, s.name) AS TargetSchema,
                    d.referenced_entity_name AS TargetName,
                    ro.type AS TargetType,
                    d.referenced_class AS ReferencedClass
                FROM sys.sql_expression_dependencies d
                LEFT JOIN sys.objects ro ON d.referenced_id = ro.object_id
                LEFT JOIN sys.schemas s ON ro.schema_id = s.schema_id
                WHERE d.referencing_id = @RefId
                OPTION (RECOMPILE);

                -- What references it (ReferencedBy)
                SELECT DISTINCT
                    s.name AS SourceSchema,
                    o.name AS SourceName,
                    o.type AS SourceType
                FROM sys.sql_expression_dependencies d
                JOIN sys.objects o ON d.referencing_id = o.object_id
                JOIN sys.schemas s ON o.schema_id = s.schema_id
                WHERE d.referenced_id = @RefId
                OPTION (RECOMPILE);
            ";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = depsSql;
            cmd.Parameters.AddWithValue("@FullName", fullName);
            cmd.CommandTimeout = 300;

            await conn.OpenAsync();
            using var reader = await cmd.ExecuteReaderAsync();
            
            fn.Dependencies.Clear();
            while (await reader.ReadAsync())
            {
                var tSchema = await reader.IsDBNullAsync(0) ? null : reader.GetString(0);
                var tName = await reader.IsDBNullAsync(1) ? null : reader.GetString(1);
                var tType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();
                var refClass = await reader.IsDBNullAsync(3) ? (byte)1 : reader.GetByte(3);
                
                if (!string.IsNullOrEmpty(tSchema))
                {
                    string depType = "Function";
                    if (refClass == 6)
                        depType = "Type";
                    else if (tType == "V")
                        depType = "View";
                    else if (tType == "U")
                        depType = "Table";
                    else if (tType == "P")
                        depType = "Procedure";

                    fn.Dependencies.Add(new Dependency { Schema = tSchema, Name = tName, Type = depType });
                }
            }

            fn.ReferencedBy.Clear();
            if (await reader.NextResultAsync())
            {
                while (await reader.ReadAsync())
                {
                    var sSchema = await reader.IsDBNullAsync(0) ? null : reader.GetString(0);
                    var sName = await reader.IsDBNullAsync(1) ? null : reader.GetString(1);
                    var sType = await reader.IsDBNullAsync(2) ? null : reader.GetString(2)?.Trim();

                    string depType = sType == "V" ? "View" : (sType == "P" ? "Procedure" : "Function");
                    fn.ReferencedBy.Add(new Dependency { Schema = sSchema, Name = sName, Type = depType });
                }
            }

            fn.AreDependenciesLoaded = true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching dependencies for Function {FullName}", fullName);
            OnError?.Invoke($"Error fetching dependencies for Function {fullName}: {ex.Message}");
        }
    }

    public Task<string> GenerateTableDdlAsync(string fullName)
        => GenerateTableDdlInternalAsync(fullName, _connectionService.ConnectionString);

    private async Task<string> GenerateTableDdlInternalAsync(string fullName, string connectionString)
    {
        if (string.IsNullOrEmpty(connectionString)) return string.Empty;

        try
        {
            using var conn = new SqlConnection(connectionString);
            await conn.OpenAsync();
            bool hasSeqKey = await SupportsOptimizeForSequentialKeyAsync(conn);
            string seqKeySelect = hasSeqKey
                ? "i.optimize_for_sequential_key AS OptimizeForSequentialKey,"
                : "CAST(NULL AS BIT) AS OptimizeForSequentialKey,";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
-- 1. Columns & Defaults & Computed & Identities
SELECT 
    c.name AS ColumnName,
    c.column_id AS ColumnId,
    t.name AS TypeName,
    c.max_length AS MaxLength,
    c.precision AS Precision,
    c.scale AS Scale,
    c.is_nullable AS IsNullable,
    c.is_identity AS IsIdentity,
    ISNULL(CAST(ic.seed_value AS VARCHAR(50)), '1') AS IdentitySeed,
    ISNULL(CAST(ic.increment_value AS VARCHAR(50)), '1') AS IdentityIncrement,
    c.is_computed AS IsComputed,
    ISNULL(cc.definition, '') AS ComputedDefinition,
    ISNULL(cc.is_persisted, 0) AS IsPersisted,
    ISNULL(dc.name, '') AS DefaultConstraintName,
    ISNULL(dc.definition, '') AS DefaultDefinition,
    ISNULL(c.default_object_id, 0) AS DefaultObjectId,
    ISNULL(OBJECT_SCHEMA_NAME(c.default_object_id), '') AS BoundDefaultSchema,
    ISNULL(OBJECT_NAME(c.default_object_id), '') AS BoundDefaultName
FROM sys.columns c
JOIN sys.types t ON c.user_type_id = t.user_type_id
LEFT JOIN sys.identity_columns ic ON c.object_id = ic.object_id AND c.column_id = ic.column_id
LEFT JOIN sys.computed_columns cc ON c.object_id = cc.object_id AND c.column_id = cc.column_id
LEFT JOIN sys.default_constraints dc ON c.object_id = dc.parent_object_id AND c.column_id = dc.parent_column_id
WHERE c.object_id = OBJECT_ID(@FullName)
ORDER BY c.column_id;

-- 2. Primary Key & Unique Constraints
SELECT 
    kc.name AS ConstraintName,
    kc.type AS ConstraintType,
    i.index_id AS IndexId,
    CAST(i.type AS INT) AS IndexTypeCode,
    i.type_desc AS IndexTypeDesc,
    i.fill_factor AS IndexFillFactor,
    i.is_padded AS IsPadded,
    ISNULL(st.no_recompute, 0) AS StatisticsNoRecompute,
    i.ignore_dup_key AS IgnoreDupKey,
    i.allow_row_locks AS AllowRowLocks,
    i.allow_page_locks AS AllowPageLocks,
    /*SEQ_KEY_SELECT*/
    c.name AS ColumnName,
    ic.key_ordinal AS KeyOrdinal,
    ic.is_descending_key AS IsDescending
FROM sys.key_constraints kc
JOIN sys.indexes i ON kc.parent_object_id = i.object_id AND kc.unique_index_id = i.index_id
LEFT JOIN sys.stats st ON st.object_id = i.object_id AND st.stats_id = i.index_id
JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
WHERE kc.parent_object_id = OBJECT_ID(@FullName)
ORDER BY kc.name, ic.key_ordinal;

-- 3. Foreign Key Constraints
SELECT 
    fk.name AS ForeignKeyName,
    SCHEMA_NAME(pt.schema_id) AS ParentSchema,
    pt.name AS ParentTable,
    pc.name AS ParentColumn,
    SCHEMA_NAME(rt.schema_id) AS ReferencedSchema,
    rt.name AS ReferencedTable,
    rc.name AS ReferencedColumn,
    fkc.constraint_column_id AS ColumnOrdinal,
    fk.delete_referential_action_desc AS DeleteAction,
    fk.update_referential_action_desc AS UpdateAction
FROM sys.foreign_keys fk
JOIN sys.tables pt ON fk.parent_object_id = pt.object_id
JOIN sys.tables rt ON fk.referenced_object_id = rt.object_id
JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
JOIN sys.columns pc ON fkc.parent_object_id = pc.object_id AND fkc.parent_column_id = pc.column_id
JOIN sys.columns rc ON fkc.referenced_object_id = rc.object_id AND fkc.referenced_column_id = rc.column_id
WHERE fk.parent_object_id = OBJECT_ID(@FullName)
ORDER BY fk.name, fkc.constraint_column_id;

-- 4. Check Constraints
SELECT 
    ck.name AS ConstraintName,
    ck.definition AS CheckDefinition
FROM sys.check_constraints ck
WHERE ck.parent_object_id = OBJECT_ID(@FullName);

-- 5. Secondary Indexes (Non-PK, Non-UQ)
SELECT 
    i.index_id AS IndexId,
    i.name AS IndexName,
    i.is_unique AS IsUnique,
    CAST(i.type AS INT) AS IndexTypeCode,
    i.type_desc AS IndexType,
    ISNULL(i.filter_definition, '') AS FilterDefinition,
    i.fill_factor AS IndexFillFactor,
    i.is_padded AS IsPadded,
    ISNULL(st.no_recompute, 0) AS StatisticsNoRecompute,
    i.ignore_dup_key AS IgnoreDupKey,
    i.allow_row_locks AS AllowRowLocks,
    i.allow_page_locks AS AllowPageLocks,
    /*SEQ_KEY_SELECT*/
    c.name AS ColumnName,
    ic.key_ordinal AS KeyOrdinal,
    ic.is_descending_key AS IsDescending,
    ic.is_included_column AS IsIncluded
FROM sys.indexes i
LEFT JOIN sys.stats st ON st.object_id = i.object_id AND st.stats_id = i.index_id
JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
WHERE i.object_id = OBJECT_ID(@FullName)
  AND i.is_primary_key = 0
  AND i.is_unique_constraint = 0
  AND i.type > 0
ORDER BY i.name, ic.is_included_column, ic.key_ordinal;

-- 6. Partition Data Compression
SELECT
    p.index_id AS IndexId,
    p.partition_number AS PartitionNumber,
    p.data_compression_desc AS DataCompression
FROM sys.partitions p
WHERE p.object_id = OBJECT_ID(@FullName)
  AND p.index_id > 0
ORDER BY p.index_id, p.partition_number;
".Replace("/*SEQ_KEY_SELECT*/", seqKeySelect);
            cmd.Parameters.AddWithValue("@FullName", fullName);

            using var reader = await cmd.ExecuteReaderAsync();

            var colDefinitions = new List<string>();
            var boundDefaults = new List<(string Schema, string Name, string ColumnName)>();

            // 1. Process Columns
            while (await reader.ReadAsync())
            {
                string colName = reader["ColumnName"].ToString()!;
                string typeName = reader["TypeName"].ToString()!;
                short maxLength = Convert.ToInt16(reader["MaxLength"]);
                byte precision = Convert.ToByte(reader["Precision"]);
                byte scale = Convert.ToByte(reader["Scale"]);
                bool isNullable = Convert.ToBoolean(reader["IsNullable"]);
                bool isIdentity = Convert.ToBoolean(reader["IsIdentity"]);
                string seed = reader["IdentitySeed"].ToString()!;
                string inc = reader["IdentityIncrement"].ToString()!;
                bool isComputed = Convert.ToBoolean(reader["IsComputed"]);
                string compDef = reader["ComputedDefinition"].ToString()!;
                bool isPersisted = Convert.ToBoolean(reader["IsPersisted"]);
                string defConstName = reader["DefaultConstraintName"].ToString()!;
                string defVal = reader["DefaultDefinition"].ToString()!;
                int defaultObjId = Convert.ToInt32(reader["DefaultObjectId"]);
                string boundDefSchema = reader["BoundDefaultSchema"].ToString()!;
                string boundDefName = reader["BoundDefaultName"].ToString()!;

                if (isComputed)
                {
                    string persistedStr = isPersisted ? " PERSISTED" : "";
                    colDefinitions.Add($"    [{colName}] AS {compDef}{persistedStr}");
                    continue;
                }

                string formattedType = FormatSqlType(typeName, maxLength, precision, scale);
                var parts = new List<string> { $"    [{colName}] {formattedType}" };

                if (isIdentity)
                {
                    parts.Add($"IDENTITY({seed},{inc})");
                }

                if (!string.IsNullOrEmpty(defVal))
                {
                    if (!string.IsNullOrEmpty(defConstName))
                    {
                        parts.Add($"CONSTRAINT [{defConstName}] DEFAULT {defVal}");
                    }
                    else
                    {
                        parts.Add($"DEFAULT {defVal}");
                    }
                }
                else if (defaultObjId != 0 && !string.IsNullOrEmpty(boundDefName))
                {
                    boundDefaults.Add((boundDefSchema, boundDefName, colName));
                }

                parts.Add(isNullable ? "NULL" : "NOT NULL");
                colDefinitions.Add(string.Join(" ", parts));
            }

            // 2. Primary Key & Unique Constraints
            await reader.NextResultAsync();
            var keyConstraints = new Dictionary<int, (string Type, TableIndexInfo Index)>();
            var keyConstraintOrder = new List<int>();
            while (await reader.ReadAsync())
            {
                string name = reader["ConstraintName"].ToString()!;
                string type = reader["ConstraintType"].ToString()!;
                int indexId = Convert.ToInt32(reader["IndexId"]);
                string col = reader["ColumnName"].ToString()!;
                bool isDesc = Convert.ToBoolean(reader["IsDescending"]);

                if (!keyConstraints.TryGetValue(indexId, out var entry))
                {
                    var idxInfo = new TableIndexInfo
                    {
                        Name = name,
                        IndexType = Convert.ToInt32(reader["IndexTypeCode"]),
                        TypeDesc = reader["IndexTypeDesc"].ToString()!,
                        IsPrimaryKey = type.Trim().Equals("PK", StringComparison.OrdinalIgnoreCase),
                        IsUniqueConstraint = !type.Trim().Equals("PK", StringComparison.OrdinalIgnoreCase),
                        FillFactor = reader["IndexFillFactor"] == DBNull.Value ? 0 : Convert.ToInt32(reader["IndexFillFactor"]),
                        PadIndex = reader["IsPadded"] != DBNull.Value && Convert.ToBoolean(reader["IsPadded"]),
                        StatisticsNoRecompute = reader["StatisticsNoRecompute"] != DBNull.Value && Convert.ToBoolean(reader["StatisticsNoRecompute"]),
                        IgnoreDupKey = reader["IgnoreDupKey"] != DBNull.Value && Convert.ToBoolean(reader["IgnoreDupKey"]),
                        AllowRowLocks = reader["AllowRowLocks"] == DBNull.Value || Convert.ToBoolean(reader["AllowRowLocks"]),
                        AllowPageLocks = reader["AllowPageLocks"] == DBNull.Value || Convert.ToBoolean(reader["AllowPageLocks"]),
                        OptimizeForSequentialKey = reader["OptimizeForSequentialKey"] == DBNull.Value ? null : Convert.ToBoolean(reader["OptimizeForSequentialKey"])
                    };
                    entry = (type, idxInfo);
                    keyConstraints[indexId] = entry;
                    keyConstraintOrder.Add(indexId);
                }
                entry.Index.Columns.Add(new TableIndexColumnInfo
                {
                    Name = col,
                    KeyOrdinal = Convert.ToInt32(reader["KeyOrdinal"]),
                    IsDescending = isDesc,
                    IsIncluded = false
                });
            }

            // 3. Foreign Key Constraints
            await reader.NextResultAsync();
            var fks = new Dictionary<string, (string ParentSchema, string ParentTable, string RefSchema, string RefTable, string DelAction, string UpdAction, List<(string FromCol, string ToCol)> Cols)>();
            while (await reader.ReadAsync())
            {
                string fkName = reader["ForeignKeyName"].ToString()!;
                string parentSchema = reader["ParentSchema"].ToString()!;
                string parentTable = reader["ParentTable"].ToString()!;
                string fromCol = reader["ParentColumn"].ToString()!;
                string refSchema = reader["ReferencedSchema"].ToString()!;
                string refTable = reader["ReferencedTable"].ToString()!;
                string toCol = reader["ReferencedColumn"].ToString()!;
                string delAction = reader["DeleteAction"].ToString()!;
                string updAction = reader["UpdateAction"].ToString()!;

                if (!fks.TryGetValue(fkName, out var entry))
                {
                    entry = (parentSchema, parentTable, refSchema, refTable, delAction, updAction, new List<(string, string)>());
                    fks[fkName] = entry;
                }
                entry.Cols.Add((fromCol, toCol));
            }

            var fkDefinitions = new List<string>();
            foreach (var (fkName, entry) in fks)
            {
                string fromCols = string.Join(", ", entry.Cols.Select(c => $"[{c.FromCol}]"));
                string toCols = string.Join(", ", entry.Cols.Select(c => $"[{c.ToCol}]"));
                var sbFk = new StringBuilder();
                sbFk.Append($"    CONSTRAINT [{fkName}] FOREIGN KEY ({fromCols}) REFERENCES [{entry.RefSchema}].[{entry.RefTable}] ({toCols})");
                if (!string.Equals(entry.DelAction, "NO_ACTION", StringComparison.OrdinalIgnoreCase))
                {
                    sbFk.Append($" ON DELETE {entry.DelAction.Replace("_", " ")}");
                }
                if (!string.Equals(entry.UpdAction, "NO_ACTION", StringComparison.OrdinalIgnoreCase))
                {
                    sbFk.Append($" ON UPDATE {entry.UpdAction.Replace("_", " ")}");
                }
                fkDefinitions.Add(sbFk.ToString());
            }

            // 4. Check Constraints
            await reader.NextResultAsync();
            var checkDefinitions = new List<string>();
            while (await reader.ReadAsync())
            {
                string name = reader["ConstraintName"].ToString()!;
                string def = reader["CheckDefinition"].ToString()!;
                checkDefinitions.Add($"    CONSTRAINT [{name}] CHECK {def}");
            }

            // 5. Secondary Indexes
            await reader.NextResultAsync();
            var indexes = new Dictionary<int, TableIndexInfo>();
            var indexOrder = new List<int>();
            while (await reader.ReadAsync())
            {
                int indexId = Convert.ToInt32(reader["IndexId"]);
                string idxName = reader["IndexName"].ToString()!;
                string filter = reader["FilterDefinition"].ToString()!;
                string col = reader["ColumnName"].ToString()!;
                bool isDesc = Convert.ToBoolean(reader["IsDescending"]);
                bool isInc = Convert.ToBoolean(reader["IsIncluded"]);

                if (!indexes.TryGetValue(indexId, out var entry))
                {
                    entry = new TableIndexInfo
                    {
                        Name = idxName,
                        IndexType = Convert.ToInt32(reader["IndexTypeCode"]),
                        TypeDesc = reader["IndexType"].ToString()!,
                        IsUnique = Convert.ToBoolean(reader["IsUnique"]),
                        HasFilter = !string.IsNullOrEmpty(filter),
                        FilterDefinition = string.IsNullOrEmpty(filter) ? null : filter,
                        FillFactor = reader["IndexFillFactor"] == DBNull.Value ? 0 : Convert.ToInt32(reader["IndexFillFactor"]),
                        PadIndex = reader["IsPadded"] != DBNull.Value && Convert.ToBoolean(reader["IsPadded"]),
                        StatisticsNoRecompute = reader["StatisticsNoRecompute"] != DBNull.Value && Convert.ToBoolean(reader["StatisticsNoRecompute"]),
                        IgnoreDupKey = reader["IgnoreDupKey"] != DBNull.Value && Convert.ToBoolean(reader["IgnoreDupKey"]),
                        AllowRowLocks = reader["AllowRowLocks"] == DBNull.Value || Convert.ToBoolean(reader["AllowRowLocks"]),
                        AllowPageLocks = reader["AllowPageLocks"] == DBNull.Value || Convert.ToBoolean(reader["AllowPageLocks"]),
                        OptimizeForSequentialKey = reader["OptimizeForSequentialKey"] == DBNull.Value ? null : Convert.ToBoolean(reader["OptimizeForSequentialKey"])
                    };
                    indexes[indexId] = entry;
                    indexOrder.Add(indexId);
                }

                entry.Columns.Add(new TableIndexColumnInfo
                {
                    Name = col,
                    KeyOrdinal = Convert.ToInt32(reader["KeyOrdinal"]),
                    IsDescending = isDesc,
                    IsIncluded = isInc
                });
            }

            // 6. Partition Data Compression
            if (await reader.NextResultAsync())
            {
                var partitionCompressions = await ReadPartitionCompressionsAsync(reader);
                foreach (int indexId in keyConstraintOrder)
                {
                    if (partitionCompressions.TryGetValue(indexId, out var parts))
                        keyConstraints[indexId].Index.DataCompressionClause = FormatDataCompressionClause(parts);
                }
                foreach (int indexId in indexOrder)
                {
                    if (partitionCompressions.TryGetValue(indexId, out var parts))
                        indexes[indexId].DataCompressionClause = FormatDataCompressionClause(parts);
                }
            }

            foreach (int indexId in keyConstraintOrder)
            {
                var (type, entry) = keyConstraints[indexId];
                string typeLabel = type.Trim().Equals("PK", StringComparison.OrdinalIgnoreCase) ? "PRIMARY KEY" : "UNIQUE";
                string colsStr = string.Join(", ", entry.Columns.Select(c => $"[{c.Name}]" + (c.IsDescending ? " DESC" : " ASC")));
                string withClause = BuildIndexWithClause(entry);
                string withSuffix = string.IsNullOrEmpty(withClause) ? string.Empty : $" {withClause}";
                colDefinitions.Add($"    CONSTRAINT [{entry.Name}] {typeLabel} {entry.TypeDesc} ({colsStr}){withSuffix}");
            }

            colDefinitions.AddRange(fkDefinitions);
            colDefinitions.AddRange(checkDefinitions);

            if (colDefinitions.Count == 0)
            {
                return string.Empty;
            }

            var sb = new StringBuilder();



            sb.AppendLine($"CREATE TABLE {fullName} (");
            sb.AppendLine(string.Join(",\r\n", colDefinitions));
            sb.AppendLine(");");
            sb.AppendLine("GO");

            if (indexOrder.Count > 0)
            {
    
                sb.AppendLine();
                foreach (int indexId in indexOrder)
                {
                    var entry = indexes[indexId];
                    string uqStr = entry.IsUnique ? "UNIQUE " : "";
                    string keyCols = string.Join(", ", entry.KeyColumns.Select(k => $"[{k.Name}]" + (k.IsDescending ? " DESC" : " ASC")));
                    sb.Append($"CREATE {uqStr}{entry.TypeDesc} INDEX [{entry.Name}] ON {fullName} ({keyCols})");
                    if (entry.IncludedColumns.Count > 0)
                    {
                        sb.Append($" INCLUDE ({string.Join(", ", entry.IncludedColumns.Select(c => $"[{c.Name}]"))})");
                    }
                    if (!string.IsNullOrEmpty(entry.FilterDefinition))
                    {
                        sb.Append($" WHERE {entry.FilterDefinition}");
                    }
                    string withClause = BuildIndexWithClause(entry);
                    if (!string.IsNullOrEmpty(withClause))
                    {
                        sb.Append($" {withClause}");
                    }
                    sb.AppendLine(";");
                    sb.AppendLine("GO");
                }
            }

            if (boundDefaults.Count > 0)
            {
                sb.AppendLine();
                foreach (var (bSchema, bName, col) in boundDefaults)
                {
                    string defFull = string.IsNullOrEmpty(bSchema) ? $"[{bName}]" : $"[{bSchema}].[{bName}]";
                    sb.AppendLine($"EXEC sp_bindefault N'{defFull}', N'{fullName}.[{col}]';");
                    sb.AppendLine("GO");
                }
            }

            return sb.ToString();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating Table DDL for {FullName}", fullName);
            return $"-- Error generating Table DDL: {ex.Message}";
        }
    }

    private static string FormatSqlType(string typeName, short maxLength, byte precision, byte scale)
    {
        string lower = typeName.ToLowerInvariant();
        switch (lower)
        {
            case "varchar":
            case "varbinary":
                return maxLength == -1 ? $"{typeName.ToUpperInvariant()}(MAX)" : $"{typeName.ToUpperInvariant()}({maxLength})";
            case "nvarchar":
                return maxLength == -1 ? $"{typeName.ToUpperInvariant()}(MAX)" : $"{typeName.ToUpperInvariant()}({maxLength / 2})";
            case "char":
            case "binary":
                return $"{typeName.ToUpperInvariant()}({maxLength})";
            case "nchar":
                return $"{typeName.ToUpperInvariant()}({maxLength / 2})";
            case "decimal":
            case "numeric":
                return $"{typeName.ToUpperInvariant()}({precision}, {scale})";
            case "datetime2":
            case "time":
            case "datetimeoffset":
                return $"{typeName.ToUpperInvariant()}({scale})";
            default:
                return typeName.ToUpperInvariant();
        }
    }

    public async Task LoadDefinitionAsync(string fullName)
    {
        if (string.IsNullOrEmpty(_connectionService.ConnectionString)) return;

        // Try to match against table first (generate DDL)
        var table = Tables.FirstOrDefault(t => t.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (table != null)
        {
            table.Definition = await GenerateTableDdlAsync(fullName);
            table.IsDefinitionLoaded = true;
            return;
        }

        var trigger = Triggers.FirstOrDefault(t => t.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (trigger != null)
        {
            if (trigger.IsDefinitionLoaded) return;
            try
            {
                using var conn = new SqlConnection(_connectionService.ConnectionString);
                await conn.OpenAsync();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT definition FROM sys.sql_modules WHERE object_id = @ObjectId";
                cmd.Parameters.AddWithValue("@ObjectId", trigger.ObjectId);
                trigger.Definition = await cmd.ExecuteScalarAsync() as string;
                trigger.IsDefinitionLoaded = true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching definition for trigger {FullName}", fullName);
                OnError?.Invoke($"Error fetching definition for trigger {fullName}: {ex.Message}");
            }
            return;
        }

        try
        {
            using var conn = new SqlConnection(_connectionService.ConnectionString);
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT OBJECT_DEFINITION(OBJECT_ID(@FullName)) AS Def";
            cmd.Parameters.AddWithValue("@FullName", fullName);
            var result = await cmd.ExecuteScalarAsync() as string;

            // Try to match against view, sp, or function
            var view = Views.FirstOrDefault(v => v.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
            if (view != null) { view.Definition = result; view.IsDefinitionLoaded = true; return; }

            var sp = StoredProcedures.FirstOrDefault(s => s.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
            if (sp != null) { sp.Definition = result; sp.IsDefinitionLoaded = true; return; }

            var fn = Functions.FirstOrDefault(f => f.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
            if (fn != null) { fn.Definition = result; fn.IsDefinitionLoaded = true; }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching definition for {FullName}", fullName);
            OnError?.Invoke($"Error fetching definition for {fullName}: {ex.Message}");
        }
    }

    private static string ExtractDatabaseName(string? connectionString)
    {
        if (string.IsNullOrEmpty(connectionString)) return string.Empty;
        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            return builder.InitialCatalog ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private (List<TableInfo> Tables, List<ViewInfo> Views, List<SpInfo> Sps, List<FunctionInfo> Functions, List<SynonymInfo> Synonyms, string EffectiveDatabase) GetHoverListsForConnection(string? connectionString)
    {
        string effectiveConn = !string.IsNullOrEmpty(connectionString) ? connectionString : _connectionService.ConnectionString;
        string effectiveDb = ExtractDatabaseName(effectiveConn);

        if (!string.IsNullOrEmpty(connectionString))
        {
            lock (_schemaCache)
            {
                if (_schemaCache.TryGetValue(connectionString, out var entry))
                {
                    return (entry.Tables, entry.Views, entry.StoredProcedures, entry.Functions, entry.Synonyms, effectiveDb);
                }
            }

            if (!string.IsNullOrEmpty(_connectionService.ConnectionString) &&
                !string.Equals(connectionString, _connectionService.ConnectionString, StringComparison.OrdinalIgnoreCase))
            {
                return (new(), new(), new(), new(), new(), effectiveDb);
            }
        }

        return (Tables, Views, StoredProcedures, Functions, Synonyms, effectiveDb);
    }

    private static string ComposeSynonymHoverDefinition(SynonymInfo syn, string targetKind, string targetFullName, string? targetDef)
    {
        var sb = new StringBuilder();
        sb.AppendLine(syn.Definition);
        sb.AppendLine("GO");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(targetDef))
        {
            sb.AppendLine($"-- Target: {targetFullName} ({targetKind})");
            sb.Append(targetDef.TrimStart());
        }
        else
        {
            sb.Append($"-- Target definition unavailable ({targetFullName} may be encrypted or lack VIEW DEFINITION permission).");
        }
        return sb.ToString();
    }

    private static (string TargetFullName, List<SchemaHoverColumn> Columns, bool IsDefinitionLoaded, string? Definition)? ExtractResolvedTargetHoverDetails(ResolvedSynonymTarget resolved)
    {
        if (resolved.Table != null)
        {
            var cols = resolved.Table.Columns.Select(c => new SchemaHoverColumn(c.Name, c.DataType)).ToList();
            return (resolved.Table.FullName, cols, resolved.Table.IsDefinitionLoaded, resolved.Table.IsDefinitionLoaded ? resolved.Table.Definition : null);
        }
        if (resolved.View != null)
        {
            var cols = resolved.View.Columns.Select(c => new SchemaHoverColumn(c.Name, c.DataType)).ToList();
            return (resolved.View.FullName, cols, resolved.View.IsDefinitionLoaded, resolved.View.IsDefinitionLoaded ? resolved.View.Definition : null);
        }
        if (resolved.Procedure != null)
        {
            return (resolved.Procedure.FullName, new List<SchemaHoverColumn>(), resolved.Procedure.IsDefinitionLoaded, resolved.Procedure.IsDefinitionLoaded ? resolved.Procedure.Definition : null);
        }
        if (resolved.Function != null)
        {
            return (resolved.Function.FullName, new List<SchemaHoverColumn>(), resolved.Function.IsDefinitionLoaded, resolved.Function.IsDefinitionLoaded ? resolved.Function.Definition : null);
        }
        return null;
    }

    public SchemaHoverInfo? ResolveHoverObject(string objectName, string? connectionString = null)
    {
        if (string.IsNullOrWhiteSpace(objectName)) return null;
        string unbracketed = objectName.Replace("[", "").Replace("]", "").Trim('.');
        if (string.IsNullOrWhiteSpace(unbracketed)) return null;

        var parts = unbracketed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;

        string? schema = parts.Length >= 2 ? parts[^2] : null;
        string name = parts[^1];

        var (tables, views, sps, functions, synonyms, effectiveDb) = GetHoverListsForConnection(connectionString);

        var table = tables
            .Where(t =>
                (schema == null || string.Equals(t.Schema, schema, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => string.Equals(t.Schema, "dbo", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();

        if (table != null)
        {
            var cols = table.Columns
                .Select(c => new SchemaHoverColumn(c.Name, c.DataType))
                .ToList();
            return new SchemaHoverInfo("Table", table.FullName, cols, table.IsDefinitionLoaded, table.IsDefinitionLoaded ? table.Definition : null);
        }

        var view = views
            .Where(v =>
                (schema == null || string.Equals(v.Schema, schema, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => string.Equals(v.Schema, "dbo", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();

        if (view != null)
        {
            var cols = view.Columns
                .Select(c => new SchemaHoverColumn(c.Name, c.DataType))
                .ToList();
            return new SchemaHoverInfo("View", view.FullName, cols, view.IsDefinitionLoaded, view.IsDefinitionLoaded ? view.Definition : null);
        }

        var sp = sps
            .Where(s =>
                (schema == null || string.Equals(s.Schema, schema, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => string.Equals(s.Schema, "dbo", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();

        if (sp != null)
        {
            return new SchemaHoverInfo("Procedure", sp.FullName, new List<SchemaHoverColumn>(), sp.IsDefinitionLoaded, sp.IsDefinitionLoaded ? sp.Definition : null);
        }

        var fn = functions
            .Where(f =>
                (schema == null || string.Equals(f.Schema, schema, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => string.Equals(f.Schema, "dbo", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .FirstOrDefault();

        if (fn != null)
        {
            return new SchemaHoverInfo("Function", fn.FullName, new List<SchemaHoverColumn>(), fn.IsDefinitionLoaded, fn.IsDefinitionLoaded ? fn.Definition : null);
        }

        var candidateSynonyms = synonyms
            .Where(s =>
                (schema == null || string.Equals(s.Schema, schema, StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => string.Equals(s.Schema, "dbo", StringComparison.OrdinalIgnoreCase) ? 0 : 1);

        foreach (var syn in candidateSynonyms)
        {
            var resolved = ResolveLocalSynonymTarget(syn, effectiveDb, tables, views, sps, functions);
            if (resolved == null) continue;

            var details = ExtractResolvedTargetHoverDetails(resolved);
            if (details == null) continue;

            string? composedDef = details.Value.IsDefinitionLoaded
                ? ComposeSynonymHoverDefinition(syn, resolved.TargetKind, details.Value.TargetFullName, details.Value.Definition)
                : null;

            return new SchemaHoverInfo(
                "Synonym",
                syn.FullName,
                details.Value.Columns,
                details.Value.IsDefinitionLoaded,
                composedDef,
                details.Value.TargetFullName,
                resolved.TargetKind);
        }

        return null;
    }

    public Task<string?> GetOrLoadHoverDefinitionAsync(string fullName, string? connectionString = null)
        => GetOrLoadHoverDefinitionInternalAsync(fullName, connectionString, allowSynonym: true);

    private async Task<string?> GetOrLoadHoverDefinitionInternalAsync(string fullName, string? connectionString, bool allowSynonym)
    {
        if (string.IsNullOrWhiteSpace(fullName)) return null;

        string effectiveConn = !string.IsNullOrEmpty(connectionString) ? connectionString : _connectionService.ConnectionString;
        if (string.IsNullOrEmpty(effectiveConn)) return null;

        if (string.IsNullOrEmpty(ExtractDatabaseName(effectiveConn))) return null;

        var (tables, views, sps, functions, synonyms, effectiveDb) = GetHoverListsForConnection(effectiveConn);

        var table = tables.FirstOrDefault(t => t.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (table != null)
        {
            if (table.IsDefinitionLoaded && table.Definition != null)
            {
                return table.Definition;
            }
            var ddl = await GenerateTableDdlInternalAsync(table.FullName, effectiveConn);
            if (!string.IsNullOrWhiteSpace(ddl) && !ddl.StartsWith("-- Error generating Table DDL:", StringComparison.Ordinal))
            {
                table.Definition = ddl;
                table.IsDefinitionLoaded = true;
            }
            return ddl;
        }

        var view = views.FirstOrDefault(v => v.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (view != null && view.IsDefinitionLoaded) return view.Definition;

        var sp = sps.FirstOrDefault(s => s.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (sp != null && sp.IsDefinitionLoaded) return sp.Definition;

        var fn = functions.FirstOrDefault(f => f.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
        if (fn != null && fn.IsDefinitionLoaded) return fn.Definition;

        if (allowSynonym && view == null && sp == null && fn == null)
        {
            var syn = synonyms.FirstOrDefault(s => s.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
            if (syn != null)
            {
                var resolved = ResolveLocalSynonymTarget(syn, effectiveDb, tables, views, sps, functions);
                if (resolved == null) return null;

                var details = ExtractResolvedTargetHoverDetails(resolved);
                if (details == null) return null;

                var targetDef = await GetOrLoadHoverDefinitionInternalAsync(details.Value.TargetFullName, effectiveConn, allowSynonym: false);
                return ComposeSynonymHoverDefinition(syn, resolved.TargetKind, details.Value.TargetFullName, targetDef);
            }
        }

        try
        {
            using var conn = new SqlConnection(effectiveConn);
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT OBJECT_DEFINITION(OBJECT_ID(@FullName)) AS Def";
            cmd.Parameters.AddWithValue("@FullName", fullName);
            var result = await cmd.ExecuteScalarAsync() as string;

            if (view != null) { view.Definition = result; view.IsDefinitionLoaded = true; }
            else if (sp != null) { sp.Definition = result; sp.IsDefinitionLoaded = true; }
            else if (fn != null) { fn.Definition = result; fn.IsDefinitionLoaded = true; }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error fetching hover definition for {FullName}", fullName);
            return null;
        }
    }
}
