using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace ExploreDB.Services;

public class VirtualRelationshipEntry
{
    public string FromTable { get; set; } = string.Empty;
    public string FromColumn { get; set; } = string.Empty;
    public string ToTable { get; set; } = string.Empty;
    public string ToColumn { get; set; } = string.Empty;
    public bool IsNullable { get; set; } = false;
    public RelationshipType Type { get; set; } = RelationshipType.Inferred;
    public int ConfidenceScore { get; set; } = 100;
    public string? MatchReason { get; set; }
    public bool IsApproved { get; set; } = true;
    public bool IsBlacklisted { get; set; } = false;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public string Key => $"{FromTable}|{FromColumn}|{ToTable}|{ToColumn}";
}

public class RelationshipVerificationResult
{
    public bool Success { get; set; }
    public bool HasOrphans { get; set; }
    public string Message { get; set; } = string.Empty;
    public int OrphanCount { get; set; } = 0;
}

public class RelationProfileMetadata
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastModified { get; set; } = DateTime.UtcNow;
    public int EntryCount { get; set; }
}

public class LookupTableEntry
{
    public string TableName { get; set; } = string.Empty;
    public string Schema { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int InDegree { get; set; }
    public List<string> ReferencingTables { get; set; } = new();
    public string DetectionReason { get; set; } = string.Empty;
    public bool IsAutoDetected { get; set; } = true;
}

public class ActiveRelationProfileState
{
    public string? ActiveProfileName { get; set; }
}

public class RelationProfile
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int Version { get; set; } = 1;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastModified { get; set; } = DateTime.UtcNow;
    public DateTime? ExportedAt { get; set; }
    public List<VirtualRelationshipEntry> Relationships { get; set; } = new();
    public List<string> NonRoutingTables { get; set; } = new();
    public List<string> DismissedLookupTables { get; set; } = new();
}

public class RelationProfileImportSummary
{
    public string ProfileName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int TotalRelationships { get; set; }
    public int MatchingSchemaCount { get; set; }
    public int UnmatchedSchemaCount { get; set; }
    public List<string> Warnings { get; set; } = new();
    public List<VirtualRelationshipEntry> ImportedEntries { get; set; } = new();
    public List<string> ImportedNonRoutingTables { get; set; } = new();
    public List<string> ImportedDismissedLookupTables { get; set; } = new();
}

public class VirtualRelationshipService
{
    private readonly ConnectionService _connectionService;
    private readonly SchemaService _schemaService;

    private readonly string _dataDirectory;
    private string ProfilesDir => Path.Combine(_dataDirectory, "RelationProfiles");
    private string ActiveProfileStatePath => Path.Combine(_dataDirectory, "active_relation_profile.json");

    // Entries for current active context (sticky shared profile or per-DB local)
    private readonly List<VirtualRelationshipEntry> _entries = new();

    // Non-routing lookup tables for current active context
    private readonly HashSet<string> _confirmedNonRoutingTables = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _dismissedLookupTables = new(StringComparer.OrdinalIgnoreCase);
    private List<LookupTableEntry> _suggestedLookupTables = new();

    public event Action? OnVirtualRelationshipsChanged;
    public event Action? OnNonRoutingTablesChanged;

    public VirtualRelationshipService(ConnectionService connectionService, SchemaService schemaService)
        : this(connectionService, schemaService, null)
    {
    }

    internal VirtualRelationshipService(ConnectionService connectionService, SchemaService schemaService, string? dataDirectoryOverride)
    {
        _connectionService = connectionService;
        _schemaService = schemaService;
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectoryOverride)
            ? AppEnvironmentService.AppDataDirectory
            : dataDirectoryOverride;

        _connectionService.OnConnectionChanged += HandleConnectionOrDatabaseChanged;
        _connectionService.OnDatabaseSwitched += HandleConnectionOrDatabaseChanged;
        _schemaService.OnTablesLoaded += HandleSchemaObjectsLoaded;
        _schemaService.OnViewsLoaded += HandleSchemaObjectsLoaded;

        LoadCurrentDatabaseEntries();
        DetectLookupTables();
        if ((_schemaService.AreTablesLoaded && _schemaService.Tables.Count > 0) ||
            (_schemaService.AreViewsLoaded && _schemaService.Views.Count > 0))
        {
            SyncActiveToSchema();
        }
    }

    private void HandleConnectionOrDatabaseChanged()
    {
        _entries.Clear();
        _confirmedNonRoutingTables.Clear();
        _dismissedLookupTables.Clear();
        _suggestedLookupTables.Clear();
        LoadCurrentDatabaseEntries();
        DetectLookupTables();
        SyncActiveToSchema();
        OnNonRoutingTablesChanged?.Invoke();
    }

    private void HandleSchemaObjectsLoaded()
    {
        if (!string.IsNullOrEmpty(_connectionService.ActiveServer) && !string.IsNullOrEmpty(_schemaService.ActiveDatabase))
        {
            LoadCurrentDatabaseEntries();
        }
        DetectLookupTables();
        SyncActiveToSchema();
        OnNonRoutingTablesChanged?.Invoke();
    }

    private string? _activeProfileName;
    public string? ActiveProfileName => _activeProfileName;

    public static string ProfilesDirectoryPath => Path.Combine(AppEnvironmentService.AppDataDirectory, "RelationProfiles");
    public static string ActiveProfileStateFilePath => Path.Combine(AppEnvironmentService.AppDataDirectory, "active_relation_profile.json");

    public static string GetSafeFileName(string name)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var clean = new string(name.Where(c => !invalidChars.Contains(c)).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "UnnamedProfile" : clean.Trim();
    }

    public static string GetProfileFilePath(string profileName)
    {
        var fileName = $"{GetSafeFileName(profileName)}.json";
        return Path.Combine(ProfilesDirectoryPath, fileName);
    }

    private string ResolveProfileFilePath(string profileName)
    {
        var fileName = $"{GetSafeFileName(profileName)}.json";
        return Path.Combine(ProfilesDir, fileName);
    }

    private string? LoadSavedActiveProfileName()
    {
        if (!File.Exists(ActiveProfileStatePath)) return null;
        try
        {
            var json = File.ReadAllText(ActiveProfileStatePath);
            var state = JsonSerializer.Deserialize<ActiveRelationProfileState>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return string.IsNullOrWhiteSpace(state?.ActiveProfileName) ? null : state.ActiveProfileName.Trim();
        }
        catch
        {
            return null;
        }
    }

    private void SaveActiveProfileSelection(string? profileName)
    {
        try
        {
            if (!Directory.Exists(_dataDirectory))
            {
                Directory.CreateDirectory(_dataDirectory);
            }

            var cleanName = string.IsNullOrWhiteSpace(profileName) ? null : profileName.Trim();
            var state = new ActiveRelationProfileState { ActiveProfileName = cleanName };
            var json = JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ActiveProfileStatePath, json);
        }
        catch { }
    }

    public void LoadCurrentDatabaseEntries()
    {
        _entries.Clear();
        _confirmedNonRoutingTables.Clear();
        _dismissedLookupTables.Clear();
        _activeProfileName = null;

        var savedProfileName = LoadSavedActiveProfileName();
        if (!string.IsNullOrWhiteSpace(savedProfileName))
        {
            var profilePath = ResolveProfileFilePath(savedProfileName);
            if (File.Exists(profilePath))
            {
                try
                {
                    var json = File.ReadAllText(profilePath);
                    var profile = JsonSerializer.Deserialize<RelationProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (profile != null)
                    {
                        _activeProfileName = profile.Name;
                        if (profile.Relationships != null) _entries.AddRange(profile.Relationships);
                        if (profile.NonRoutingTables != null)
                        {
                            foreach (var t in profile.NonRoutingTables) _confirmedNonRoutingTables.Add(t);
                        }
                        if (profile.DismissedLookupTables != null)
                        {
                            foreach (var t in profile.DismissedLookupTables) _dismissedLookupTables.Add(t);
                        }
                        return;
                    }
                }
                catch { }
            }
            else
            {
                // Profile file was deleted; cleanly fall back to No Virtual Relations
                SaveActiveProfileSelection(null);
            }
        }
    }

    public void SaveCurrentDatabaseEntries()
    {
        if (!string.IsNullOrEmpty(_activeProfileName))
        {
            SaveActiveProfileToFile(_activeProfileName);
        }
    }

    private void SaveActiveProfileToFile(string profileName)
    {
        try
        {
            if (!Directory.Exists(ProfilesDir))
            {
                Directory.CreateDirectory(ProfilesDir);
            }

            var profilePath = ResolveProfileFilePath(profileName);
            RelationProfile profile;
            if (File.Exists(profilePath))
            {
                try
                {
                    var existingJson = File.ReadAllText(profilePath);
                    profile = JsonSerializer.Deserialize<RelationProfile>(existingJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new RelationProfile();
                }
                catch
                {
                    profile = new RelationProfile();
                }
            }
            else
            {
                profile = new RelationProfile();
            }

            profile.Name = profileName;
            profile.LastModified = DateTime.UtcNow;
            profile.Relationships = new List<VirtualRelationshipEntry>(_entries);
            profile.NonRoutingTables = _confirmedNonRoutingTables.ToList();
            profile.DismissedLookupTables = _dismissedLookupTables.ToList();

            var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(profilePath, json);
        }
        catch { }
    }

    public static string NormalizeFullTableName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        return name.Replace("[", "").Replace("]", "").Trim();
    }

    public void SyncActiveToSchema()
    {
        var tables = _schemaService.Tables;
        var existingPhysicalFkColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tables != null)
        {
            foreach (var t in tables)
            {
                foreach (var fk in t.OutgoingKeys.Where(k => k.Type == RelationshipType.Physical))
                {
                    var normFrom = NormalizeFullTableName(fk.FromTable);
                    existingPhysicalFkColumns.Add($"{normFrom}|{fk.FromColumn}");
                    if (normFrom.Contains('.'))
                    {
                        var dot = normFrom.LastIndexOf('.');
                        existingPhysicalFkColumns.Add($"{normFrom.Substring(dot + 1)}|{fk.FromColumn}");
                    }
                }
            }
        }

        var activeList = _entries
            .Where(e => e.IsApproved && !e.IsBlacklisted)
            .Where(e =>
            {
                var normFrom = NormalizeFullTableName(e.FromTable);
                var colKey = $"{normFrom}|{e.FromColumn}";
                var colKeyShort = normFrom.Contains('.') ? $"{normFrom.Substring(normFrom.LastIndexOf('.') + 1)}|{e.FromColumn}" : colKey;
                return !existingPhysicalFkColumns.Contains(colKey) && !existingPhysicalFkColumns.Contains(colKeyShort);
            })
            .Select(e => new Relationship
            {
                FromTable = e.FromTable,
                FromColumn = e.FromColumn,
                ToTable = e.ToTable,
                ToColumn = e.ToColumn,
                IsNullable = e.IsNullable,
                Type = e.Type,
                ConfidenceScore = e.ConfidenceScore,
                MatchReason = e.MatchReason ?? "Virtual"
            })
            .ToList();

        _schemaService.ApplyVirtualRelationships(activeList);
        OnVirtualRelationshipsChanged?.Invoke();
    }

    /// <summary>
    /// Executes a safe, bounded referential integrity check against SQL Server with WITH (NOLOCK).
    /// </summary>
    public async Task<RelationshipVerificationResult> VerifyRelationshipAsync(Relationship rel, CancellationToken ct = default)
    {
        var connStr = _connectionService.ConnectionString;
        if (string.IsNullOrWhiteSpace(connStr))
        {
            return new RelationshipVerificationResult
            {
                Success = false,
                Message = "No active database connection."
            };
        }

        try
        {
            using var conn = new SqlConnection(connStr);
            await conn.OpenAsync(ct);

            // Check if any non-null child keys exist that do not exist in the parent table
            var checkSql = $@"
                SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
                SELECT TOP 1 1 
                FROM {rel.FromTable} c WITH (NOLOCK)
                WHERE c.[{rel.FromColumn}] IS NOT NULL 
                  AND NOT EXISTS (
                      SELECT 1 FROM {rel.ToTable} p WITH (NOLOCK) 
                      WHERE p.[{rel.ToColumn}] = c.[{rel.FromColumn}]
                  );";

            using var cmd = conn.CreateCommand();
            cmd.CommandText = checkSql;
            cmd.CommandTimeout = 5; // Fast 5s timeout

            var result = await cmd.ExecuteScalarAsync(ct);
            if (result == null || result == DBNull.Value)
            {
                return new RelationshipVerificationResult
                {
                    Success = true,
                    HasOrphans = false,
                    Message = "100% verified! All foreign keys exist in parent table."
                };
            }
            else
            {
                return new RelationshipVerificationResult
                {
                    Success = true,
                    HasOrphans = true,
                    Message = "Orphan rows detected (some child IDs do not exist in the parent table). Consider using LEFT JOIN."
                };
            }
        }
        catch (Exception ex)
        {
            return new RelationshipVerificationResult
            {
                Success = false,
                Message = $"Verification error: {ex.Message}"
            };
        }
    }

    public IReadOnlyList<VirtualRelationshipEntry> GetActiveVirtualEntries()
    {
        return _entries.Where(e => e.IsApproved && !e.IsBlacklisted).ToList();
    }

    public void AddCustomRelationship(Relationship rel)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        rel.Type = RelationshipType.UserDefined;
        rel.ConfidenceScore = 100;
        rel.MatchReason = "User defined custom relationship";

        var key = $"{rel.FromTable}|{rel.FromColumn}|{rel.ToTable}|{rel.ToColumn}";
        _entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

        _entries.Add(new VirtualRelationshipEntry
        {
            FromTable = rel.FromTable,
            FromColumn = rel.FromColumn,
            ToTable = rel.ToTable,
            ToColumn = rel.ToColumn,
            IsNullable = rel.IsNullable,
            Type = RelationshipType.UserDefined,
            ConfidenceScore = 100,
            MatchReason = rel.MatchReason,
            IsApproved = true,
            IsBlacklisted = false
        });

        SaveCurrentDatabaseEntries();
        SyncActiveToSchema();
    }

    public void DeleteRelationship(VirtualRelationshipEntry entry)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        _entries.RemoveAll(e => string.Equals(e.Key, entry.Key, StringComparison.OrdinalIgnoreCase));
        SaveCurrentDatabaseEntries();
        SyncActiveToSchema();
    }

    public List<RelationProfileMetadata> GetAvailableProfiles()
    {
        var list = new List<RelationProfileMetadata>();
        if (!Directory.Exists(ProfilesDir)) return list;

        try
        {
            var files = Directory.GetFiles(ProfilesDir, "*.json");
            foreach (var file in files)
            {
                try
                {
                    var json = File.ReadAllText(file);
                    var profile = JsonSerializer.Deserialize<RelationProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                    if (profile != null && !string.IsNullOrWhiteSpace(profile.Name))
                    {
                        list.Add(new RelationProfileMetadata
                        {
                            Name = profile.Name,
                            Description = profile.Description,
                            CreatedAt = profile.CreatedAt,
                            LastModified = profile.LastModified,
                            EntryCount = profile.Relationships?.Count ?? 0
                        });
                    }
                }
                catch { }
            }
        }
        catch { }

        return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool SaveAsNewProfile(string profileName, string? description = null, bool copyCurrentEntries = true)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return false;

        try
        {
            if (!Directory.Exists(ProfilesDir))
            {
                Directory.CreateDirectory(ProfilesDir);
            }

            var cleanName = profileName.Trim();
            bool shouldCopy = copyCurrentEntries && !string.IsNullOrEmpty(_activeProfileName);

            var profile = new RelationProfile
            {
                Name = cleanName,
                Description = description?.Trim(),
                CreatedAt = DateTime.UtcNow,
                LastModified = DateTime.UtcNow,
                Relationships = shouldCopy ? new List<VirtualRelationshipEntry>(_entries) : new List<VirtualRelationshipEntry>(),
                NonRoutingTables = shouldCopy ? _confirmedNonRoutingTables.ToList() : new List<string>(),
                DismissedLookupTables = shouldCopy ? _dismissedLookupTables.ToList() : new List<string>()
            };

            var filePath = ResolveProfileFilePath(cleanName);
            var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(filePath, json);

            SaveActiveProfileSelection(cleanName);
            _activeProfileName = cleanName;

            if (!shouldCopy)
            {
                _entries.Clear();
                _confirmedNonRoutingTables.Clear();
                _dismissedLookupTables.Clear();
            }

            DetectLookupTables();
            SyncActiveToSchema();
            OnNonRoutingTablesChanged?.Invoke();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SwitchToProfile(string profileName)
    {
        var profilePath = ResolveProfileFilePath(profileName);
        if (!File.Exists(profilePath)) return;

        try
        {
            var json = File.ReadAllText(profilePath);
            var profile = JsonSerializer.Deserialize<RelationProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (profile == null) return;

            SaveActiveProfileSelection(profile.Name);

            _activeProfileName = profile.Name;
            _entries.Clear();
            _confirmedNonRoutingTables.Clear();
            _dismissedLookupTables.Clear();

            if (profile.Relationships != null)
            {
                _entries.AddRange(profile.Relationships);
            }
            if (profile.NonRoutingTables != null)
            {
                foreach (var t in profile.NonRoutingTables) _confirmedNonRoutingTables.Add(t);
            }
            if (profile.DismissedLookupTables != null)
            {
                foreach (var t in profile.DismissedLookupTables) _dismissedLookupTables.Add(t);
            }

            DetectLookupTables();
            SyncActiveToSchema();
            OnNonRoutingTablesChanged?.Invoke();
        }
        catch { }
    }

    public void SwitchToNone()
    {
        SaveActiveProfileSelection(null);

        LoadCurrentDatabaseEntries();
        DetectLookupTables();
        SyncActiveToSchema();
        OnNonRoutingTablesChanged?.Invoke();
    }

    // ==========================================
    // Non-Routing Lookup Table Engine & Methods
    // ==========================================

    public IReadOnlySet<string> GetActiveNonRoutingTables()
    {
        return _confirmedNonRoutingTables;
    }

    public IReadOnlyList<LookupTableEntry> GetSuggestedLookupTables()
    {
        return _suggestedLookupTables;
    }

    public IReadOnlyList<string> GetDismissedLookupTables()
    {
        return _dismissedLookupTables.OrderBy(t => t).ToList();
    }

    public void DetectLookupTables()
    {
        _suggestedLookupTables.Clear();
    }

    public void ConfirmLookupTable(string tableName)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        var norm = NormalizeFullTableName(tableName);
        var fullKey = _schemaService.FindRelationObject(tableName)?.FullName ?? tableName;
        _confirmedNonRoutingTables.Add(fullKey);
        _dismissedLookupTables.Remove(fullKey);
        _suggestedLookupTables.RemoveAll(s => string.Equals(s.TableName, fullKey, StringComparison.OrdinalIgnoreCase) || string.Equals(NormalizeFullTableName(s.TableName), norm, StringComparison.OrdinalIgnoreCase));

        SaveCurrentDatabaseEntries();
        OnNonRoutingTablesChanged?.Invoke();
    }

    public void ConfirmAllLookupTables()
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        foreach (var item in _suggestedLookupTables.ToList())
        {
            _confirmedNonRoutingTables.Add(item.TableName);
        }
        _suggestedLookupTables.Clear();

        SaveCurrentDatabaseEntries();
        OnNonRoutingTablesChanged?.Invoke();
    }

    public void DismissLookupTable(string tableName)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        var norm = NormalizeFullTableName(tableName);
        var fullKey = _schemaService.FindRelationObject(tableName)?.FullName ?? tableName;
        _dismissedLookupTables.Add(fullKey);
        _confirmedNonRoutingTables.Remove(fullKey);
        _suggestedLookupTables.RemoveAll(s => string.Equals(s.TableName, fullKey, StringComparison.OrdinalIgnoreCase) || string.Equals(NormalizeFullTableName(s.TableName), norm, StringComparison.OrdinalIgnoreCase));

        SaveCurrentDatabaseEntries();
        OnNonRoutingTablesChanged?.Invoke();
    }

    public void AddCustomNonRoutingTable(string tableName)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        var norm = NormalizeFullTableName(tableName);
        var fullKey = _schemaService.FindRelationObject(tableName)?.FullName ?? tableName;
        _confirmedNonRoutingTables.Add(fullKey);
        _dismissedLookupTables.Remove(fullKey);
        _suggestedLookupTables.RemoveAll(s => string.Equals(s.TableName, fullKey, StringComparison.OrdinalIgnoreCase) || string.Equals(NormalizeFullTableName(s.TableName), norm, StringComparison.OrdinalIgnoreCase));

        SaveCurrentDatabaseEntries();
        OnNonRoutingTablesChanged?.Invoke();
    }

    public void RemoveNonRoutingTable(string tableName)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        var norm = NormalizeFullTableName(tableName);
        _confirmedNonRoutingTables.RemoveWhere(t => 
            string.Equals(t, tableName, StringComparison.OrdinalIgnoreCase) || 
            string.Equals(NormalizeFullTableName(t), norm, StringComparison.OrdinalIgnoreCase));

        SaveCurrentDatabaseEntries();
        DetectLookupTables();
        OnNonRoutingTablesChanged?.Invoke();
    }

    public void RestoreDismissedLookupTable(string tableName)
    {
        if (string.IsNullOrEmpty(_activeProfileName)) return;

        var norm = NormalizeFullTableName(tableName);
        _dismissedLookupTables.RemoveWhere(t => 
            string.Equals(t, tableName, StringComparison.OrdinalIgnoreCase) || 
            string.Equals(NormalizeFullTableName(t), norm, StringComparison.OrdinalIgnoreCase));

        SaveCurrentDatabaseEntries();
        DetectLookupTables();
        OnNonRoutingTablesChanged?.Invoke();
    }

    public void DeleteProfile(string profileName)
    {
        var profilePath = ResolveProfileFilePath(profileName);
        if (File.Exists(profilePath))
        {
            try { File.Delete(profilePath); } catch { }
        }

        if (string.Equals(_activeProfileName, profileName, StringComparison.OrdinalIgnoreCase))
        {
            SaveActiveProfileSelection(null);
            LoadCurrentDatabaseEntries();
            DetectLookupTables();
            SyncActiveToSchema();
            OnNonRoutingTablesChanged?.Invoke();
        }
        else
        {
            OnVirtualRelationshipsChanged?.Invoke();
        }
    }

    public string ExportProfileJson(string? profileName = null)
    {
        RelationProfile exportModel;

        if (string.IsNullOrEmpty(profileName) || string.Equals(profileName, _activeProfileName, StringComparison.OrdinalIgnoreCase))
        {
            exportModel = new RelationProfile
            {
                Name = _activeProfileName ?? "Exported_Relations",
                Description = "Exported Relation Profile from ExploreDB",
                CreatedAt = DateTime.UtcNow,
                LastModified = DateTime.UtcNow,
                ExportedAt = DateTime.UtcNow,
                Version = 1,
                Relationships = new List<VirtualRelationshipEntry>(_entries),
                NonRoutingTables = _confirmedNonRoutingTables.ToList(),
                DismissedLookupTables = _dismissedLookupTables.ToList()
            };
        }
        else
        {
            var profilePath = ResolveProfileFilePath(profileName);
            if (File.Exists(profilePath))
            {
                try
                {
                    var json = File.ReadAllText(profilePath);
                    exportModel = JsonSerializer.Deserialize<RelationProfile>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new RelationProfile { Name = profileName };
                }
                catch
                {
                    exportModel = new RelationProfile { Name = profileName };
                }
            }
            else
            {
                exportModel = new RelationProfile { Name = profileName };
            }
            exportModel.ExportedAt = DateTime.UtcNow;
        }

        return JsonSerializer.Serialize(exportModel, new JsonSerializerOptions { WriteIndented = true });
    }

    public RelationProfileImportSummary AnalyzeImportJson(string jsonContent)
    {
        var summary = new RelationProfileImportSummary();
        if (string.IsNullOrWhiteSpace(jsonContent))
        {
            summary.Warnings.Add("File is empty.");
            return summary;
        }

        List<VirtualRelationshipEntry>? entries = null;
        string profileName = "Imported Profile";
        string? description = null;
        List<string> nonRouting = new();
        List<string> dismissed = new();

        try
        {
            var profile = JsonSerializer.Deserialize<RelationProfile>(jsonContent, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (profile?.Relationships != null && profile.Relationships.Count > 0)
            {
                entries = profile.Relationships;
                if (!string.IsNullOrWhiteSpace(profile.Name)) profileName = profile.Name;
                description = profile.Description;
                if (profile.NonRoutingTables != null) nonRouting = profile.NonRoutingTables;
                if (profile.DismissedLookupTables != null) dismissed = profile.DismissedLookupTables;
            }
        }
        catch { }

        if (entries == null)
        {
            try
            {
                entries = JsonSerializer.Deserialize<List<VirtualRelationshipEntry>>(jsonContent, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch { }
        }

        if (entries == null || entries.Count == 0)
        {
            summary.Warnings.Add("Could not recognize valid relationship entries in this .exploredb file.");
            return summary;
        }

        summary.ProfileName = profileName;
        summary.Description = description;
        summary.TotalRelationships = entries.Count;
        summary.ImportedEntries = entries;
        summary.ImportedNonRoutingTables = nonRouting;
        summary.ImportedDismissedLookupTables = dismissed;

        var loadedObjects = new HashSet<string>(
            _schemaService.Tables.Select(t => t.FullName).Concat(_schemaService.Views.Select(v => v.FullName)),
            StringComparer.OrdinalIgnoreCase);

        int matching = 0;
        int unmatched = 0;
        var unmatchedTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var e in entries)
        {
            bool fromOk = loadedObjects.Contains(e.FromTable) || _schemaService.FindRelationObject(e.FromTable) != null;
            bool toOk = loadedObjects.Contains(e.ToTable) || _schemaService.FindRelationObject(e.ToTable) != null;
            if (fromOk && toOk)
            {
                matching++;
            }
            else
            {
                unmatched++;
                if (!fromOk) unmatchedTables.Add(e.FromTable);
                if (!toOk) unmatchedTables.Add(e.ToTable);
            }
        }

        summary.MatchingSchemaCount = matching;
        summary.UnmatchedSchemaCount = unmatched;

        if (unmatched > 0)
        {
            summary.Warnings.Add($"{unmatched} relationship(s) reference tables or views not in the current database ({string.Join(", ", unmatchedTables.Take(5))}{(unmatchedTables.Count > 5 ? "..." : "")}). They will still be preserved in the profile for other databases.");
        }

        return summary;
    }

    public void ExecuteImport(RelationProfileImportSummary summary, string targetProfileName, bool asNewProfile)
    {
        if (summary.ImportedEntries == null || summary.ImportedEntries.Count == 0) return;

        if (asNewProfile)
        {
            var cleanName = string.IsNullOrWhiteSpace(targetProfileName) ? summary.ProfileName : targetProfileName.Trim();
            var profile = new RelationProfile
            {
                Name = cleanName,
                Description = summary.Description,
                CreatedAt = DateTime.UtcNow,
                LastModified = DateTime.UtcNow,
                Relationships = new List<VirtualRelationshipEntry>(summary.ImportedEntries),
                NonRoutingTables = summary.ImportedNonRoutingTables?.ToList() ?? new(),
                DismissedLookupTables = summary.ImportedDismissedLookupTables?.ToList() ?? new()
            };

            if (!Directory.Exists(ProfilesDir))
            {
                Directory.CreateDirectory(ProfilesDir);
            }

            var filePath = ResolveProfileFilePath(cleanName);
            var json = JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(filePath, json);

            SaveActiveProfileSelection(cleanName);
            _activeProfileName = cleanName;

            _entries.Clear();
            _entries.AddRange(summary.ImportedEntries);

            _confirmedNonRoutingTables.Clear();
            if (summary.ImportedNonRoutingTables != null)
            {
                foreach (var t in summary.ImportedNonRoutingTables) _confirmedNonRoutingTables.Add(t);
            }
            _dismissedLookupTables.Clear();
            if (summary.ImportedDismissedLookupTables != null)
            {
                foreach (var t in summary.ImportedDismissedLookupTables) _dismissedLookupTables.Add(t);
            }

            DetectLookupTables();
            SyncActiveToSchema();
            OnNonRoutingTablesChanged?.Invoke();
        }
        else if (!string.IsNullOrEmpty(_activeProfileName))
        {
            var existingKeys = new HashSet<string>(_entries.Select(e => e.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var entry in summary.ImportedEntries)
            {
                if (!existingKeys.Contains(entry.Key))
                {
                    _entries.Add(entry);
                    existingKeys.Add(entry.Key);
                }
            }

            if (summary.ImportedNonRoutingTables != null)
            {
                foreach (var t in summary.ImportedNonRoutingTables)
                {
                    _confirmedNonRoutingTables.Add(t);
                }
            }

            SaveCurrentDatabaseEntries();
            DetectLookupTables();
            SyncActiveToSchema();
            OnNonRoutingTablesChanged?.Invoke();
        }
    }
}
