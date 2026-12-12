using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;
using UluBilge.Core.Enums;
using UluBilge.Core.Models;
using UluBilge.Data.Abstract;

namespace UluBilge.Data.Database
{
    public sealed class DatabaseSchemaProvider(DatabaseConnectionSettings settings, GenericReportOptions options) : IDatabaseSchemaProvider, IDisposable
    {
        private readonly SemaphoreSlim initializationLock = new(1, 1);
        private DatabaseSchemaSnapshot? snapshot;

        public DatabaseSchemaSnapshot Snapshot => Volatile.Read(ref snapshot)
            ?? throw new InvalidOperationException("Veritabanı şeması henüz hazırlanmadı. Generic rapor şu anda çalıştırılamaz.");

        public async Task InitializeAsync(CancellationToken ct = default)
        {
            await initializationLock.WaitAsync(ct);
            try
            {
                if (snapshot is not null)
                    return;

                const string sql = """
                    SELECT c.oid::int AS ObjectId, n.nspname AS SchemaName, c.relname AS TableName,
                        CASE WHEN c.relkind = 'v' THEN 2 ELSE 1 END AS TableOrViewType,
                        a.attnum::int AS ColumnId, a.attname AS ColumnName,
                        format_type(a.atttypid, NULL) AS DataType, NOT a.attnotnull AS IsNullable,
                        array_position(pk.conkey, a.attnum) AS PrimaryKeyOrder,
                        COALESCE(ic.character_maximum_length, -1)::int AS MaxLength,
                        COALESCE(ic.numeric_precision, 0)::int AS Precision,
                        COALESCE(ic.numeric_scale, 0)::int AS Scale
                    FROM pg_class c
                    JOIN pg_namespace n ON n.oid = c.relnamespace
                    JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
                    LEFT JOIN pg_constraint pk ON pk.conrelid = c.oid AND pk.contype = 'p'
                    LEFT JOIN information_schema.columns ic ON ic.table_schema = n.nspname
                        AND ic.table_name = c.relname AND ic.column_name = a.attname
                    WHERE c.relkind IN ('r', 'p', 'v')
                        AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_'
                        AND has_schema_privilege(n.oid, 'USAGE') AND has_table_privilege(c.oid, 'SELECT')
                        AND NOT EXISTS (SELECT 1 FROM pg_inherits inheritance WHERE inheritance.inhparent = c.oid)
                        AND NOT EXISTS (
                            SELECT 1 FROM pg_attribute ca JOIN pg_type t ON t.oid = ca.atttypid
                            JOIN pg_namespace tn ON tn.oid = t.typnamespace
                            WHERE ca.attrelid = c.oid AND ca.attnum > 0 AND NOT ca.attisdropped
                                AND (ca.attgenerated <> '' OR tn.nspname <> 'pg_catalog'
                                    OR NOT has_column_privilege(c.oid, ca.attnum, 'SELECT')))
                    ORDER BY c.oid, a.attnum;

                    SELECT fk.oid::int AS ForeignKeyId, fk.conname AS Name,
                        fk.conrelid::int AS SourceObjectId, sa.attname AS SourceColumnName,
                        fk.confrelid::int AS TargetObjectId, ta.attname AS TargetColumnName,
                        k.ordinality::int AS ColumnOrder
                    FROM pg_constraint fk
                    CROSS JOIN LATERAL unnest(fk.conkey, fk.confkey) WITH ORDINALITY AS k(source_attnum, target_attnum, ordinality)
                    JOIN pg_attribute sa ON sa.attrelid = fk.conrelid AND sa.attnum = k.source_attnum
                    JOIN pg_attribute ta ON ta.attrelid = fk.confrelid AND ta.attnum = k.target_attnum
                    WHERE fk.contype = 'f' AND NOT sa.attisdropped AND NOT ta.attisdropped
                    ORDER BY fk.oid, k.ordinality;

                    SELECT c.oid::int AS ObjectId, c.relname AS Name, pg_get_viewdef(c.oid, true) AS Definition
                    FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
                    WHERE c.relkind = 'v' AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname !~ '^pg_'
                    ORDER BY c.oid;

                    SELECT datcollate FROM pg_database WHERE datname = current_database();

                    SELECT DISTINCT v.oid::int AS ViewObjectId,
                        CASE WHEN d.refclassid = 'pg_class'::regclass THEN d.refobjid::int END AS ReferencedObjectId,
                        CASE WHEN d.refclassid = 'pg_class'::regclass THEN 1 ELSE 0 END AS ReferencedClass,
                        rn.nspname AS SchemaName, rc.relname AS ObjectName
                    FROM pg_class v
                    JOIN pg_namespace vn ON vn.oid = v.relnamespace
                    JOIN pg_rewrite r ON r.ev_class = v.oid
                    JOIN pg_depend d ON d.classid = 'pg_rewrite'::regclass AND d.objid = r.oid
                    LEFT JOIN pg_class rc ON d.refclassid = 'pg_class'::regclass AND rc.oid = d.refobjid
                    LEFT JOIN pg_namespace rn ON rn.oid = rc.relnamespace
                    WHERE v.relkind = 'v' AND vn.nspname NOT IN ('pg_catalog', 'information_schema') AND vn.nspname !~ '^pg_'
                        AND NOT (d.refclassid = 'pg_class'::regclass AND d.refobjid = v.oid)
                        AND (d.refclassid = 'pg_class'::regclass
                            OR (d.refclassid = 'pg_proc'::regclass AND EXISTS (
                                SELECT 1 FROM pg_proc p JOIN pg_namespace pn ON pn.oid = p.pronamespace
                                WHERE p.oid = d.refobjid AND pn.nspname <> 'pg_catalog'))
                            OR (d.refclassid = 'pg_type'::regclass AND EXISTS (
                                SELECT 1 FROM pg_type t JOIN pg_namespace tn ON tn.oid = t.typnamespace
                                WHERE t.oid = d.refobjid AND tn.nspname <> 'pg_catalog'))
                            OR (d.refclassid = 'pg_operator'::regclass AND EXISTS (
                                SELECT 1 FROM pg_operator op JOIN pg_namespace onsp ON onsp.oid = op.oprnamespace
                                JOIN pg_proc p ON p.oid = op.oprcode JOIN pg_namespace pn ON pn.oid = p.pronamespace
                                WHERE op.oid = d.refobjid AND (onsp.nspname <> 'pg_catalog' OR pn.nspname <> 'pg_catalog'))))
                    ORDER BY ViewObjectId, ReferencedObjectId;
                    """;

                await using var connection = new NpgsqlConnection(settings.ReadConnection);
                await connection.OpenAsync(ct);
                await connection.ExecuteAsync(new CommandDefinition("SET search_path TO pg_catalog", cancellationToken: ct));
                using var results = await connection.QueryMultipleAsync(new CommandDefinition(sql,
                    commandTimeout: options.TimeoutSeconds, cancellationToken: ct));
                var columns = (await results.ReadAsync<ColumnRow>()).ToArray();
                var foreignKeys = (await results.ReadAsync<ForeignKeyRow>()).ToArray();
                var viewDefinitions = (await results.ReadAsync<ViewDefinitionRow>()).ToArray();
                var collation = await results.ReadSingleAsync<string>();

                var viewDependencies = (await results.ReadAsync<ViewDependencyRow>()).ToArray();

                // Dışlama hem tablolar hem view'ler için tek yerde uygulanır.
                var excluded = options.ExcludedTables.ToHashSet(StringComparer.Ordinal);
                var candidates = columns
                    .Where(column => !excluded.Contains(column.SchemaName + "." + column.TableName))
                    .GroupBy(column => column.ObjectId)
                    .ToDictionary(group => group.Key, group => group.OrderBy(column => column.ColumnId).ToArray());
                var allowedTables = GetAllowedObjects(candidates, viewDefinitions, viewDependencies);
                var tables = allowedTables.Values
                    .OrderBy(table => table[0].SchemaName, StringComparer.Ordinal)
                    .ThenBy(table => table[0].TableName, StringComparer.Ordinal)
                    .Select(table => CreateTable(table, allowedTables, foreignKeys))
                    .ToArray();
                // View tanımı aynı sütunlarla değişse bile yeniden başlangıçta sürüm değişir.
                var definitions = viewDefinitions.Where(view => allowedTables.ContainsKey(view.ObjectId))
                    .OrderBy(view => candidates[view.ObjectId][0].SchemaName, StringComparer.Ordinal)
                    .ThenBy(view => candidates[view.ObjectId][0].TableName, StringComparer.Ordinal)
                    .Select(view => new
                    {
                        candidates[view.ObjectId][0].SchemaName, candidates[view.ObjectId][0].TableName,
                        view.Definition,
                        Sources = viewDependencies.Where(dependency => dependency.ViewObjectId == view.ObjectId)
                            .Select(dependency => (dependency.SchemaName, dependency.ObjectName)).Distinct()
                            .OrderBy(source => source.SchemaName, StringComparer.Ordinal).ThenBy(source => source.ObjectName, StringComparer.Ordinal)
                            .Select(source => new { source.SchemaName, source.ObjectName }).ToArray()
                    }).ToArray();
                var version = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Collation = collation, Tables = tables, Views = definitions }))));
                var initialized = new DatabaseSchemaSnapshot
                {
                    Version = version,
                    LoadedAtUtc = DateTimeOffset.UtcNow,
                    Collation = collation,
                    Tables = Array.AsReadOnly(tables)
                };
                Volatile.Write(ref snapshot, initialized);
            }
            finally
            {
                initializationLock.Release();
            }
        }

        private static Dictionary<int, ColumnRow[]> GetAllowedObjects(Dictionary<int, ColumnRow[]> candidates,
            ViewDefinitionRow[] definitions, ViewDependencyRow[] dependencies)
        {
            var allowed = candidates.Where(pair => pair.Value[0].TableOrViewType == TableOrViewEnum.Table)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            var pending = definitions.Where(view => candidates.ContainsKey(view.ObjectId)).ToDictionary(view => view.ObjectId);
            var sources = dependencies.ToLookup(dependency => dependency.ViewObjectId);
            while (pending.Count > 0)
            {
                // Yalnızca tüm kaynakları önceden doğrulanmış view'leri ekle.
                // Döngüler, sistem nesneleri ve kullanıcı fonksiyonları bu kümeye giremez.
                var ready = pending.Values.Where(view => sources[view.ObjectId].All(dependency =>
                    dependency.ReferencedClass == 1 && dependency.ReferencedObjectId is int id && allowed.ContainsKey(id))).ToArray();
                if (ready.Length == 0)
                    break;
                foreach (var view in ready)
                {
                    pending.Remove(view.ObjectId);
                    var names = sources[view.ObjectId].Select(dependency => (dependency.SchemaName!, dependency.ObjectName!)).Distinct().ToArray();
                    try
                    {
                        GenericReportSqlValidator.ValidateViewDefinition(view.Definition, true, names);
                    }
                    catch (ValidationException)
                    {
                        continue;
                    }
                    allowed.Add(view.ObjectId, candidates[view.ObjectId]);
                }
            }
            return allowed;
        }

        private static DatabaseTableSchema CreateTable(ColumnRow[] table, IReadOnlyDictionary<int, ColumnRow[]> allowedTables, ForeignKeyRow[] foreignKeys)
        {
            var firstColumn = table[0];
            var columns = table.Select(column => new DatabaseColumnSchema
            {
                Name = column.ColumnName,
                DataType = column.DataType,
                IsNullable = column.IsNullable,
                PrimaryKeyOrder = column.PrimaryKeyOrder,
                MaxLength = column.MaxLength,
                Precision = column.Precision,
                Scale = column.Scale
            }).ToArray();
            var keys = foreignKeys
                .Where(key => key.SourceObjectId == firstColumn.ObjectId && allowedTables.ContainsKey(key.TargetObjectId))
                .GroupBy(key => key.ForeignKeyId)
                .OrderBy(group => group.First().Name, StringComparer.Ordinal)
                .Select(group =>
                {
                    var parts = group.OrderBy(key => key.ColumnOrder).ToArray();
                    var referencedTable = allowedTables[parts[0].TargetObjectId][0];
                    return new DatabaseForeignKeySchema
                    {
                        Name = parts[0].Name,
                        Columns = Array.AsReadOnly(parts.Select(key => key.SourceColumnName).ToArray()),
                        ReferencedSchemaName = referencedTable.SchemaName,
                        ReferencedTableName = referencedTable.TableName,
                        ReferencedColumns = Array.AsReadOnly(parts.Select(key => key.TargetColumnName).ToArray())
                    };
                }).ToArray();
            return new DatabaseTableSchema
            {
                SchemaName = firstColumn.SchemaName,
                TableName = firstColumn.TableName,
                TableOrViewType = firstColumn.TableOrViewType,
                Columns = Array.AsReadOnly(columns),
                ForeignKeys = Array.AsReadOnly(keys)
            };
        }

        private sealed class ColumnRow
        {
            public int ObjectId { get; set; }
            public string SchemaName { get; set; } = string.Empty;
            public string TableName { get; set; } = string.Empty;
            public TableOrViewEnum TableOrViewType { get; set; }
            public int ColumnId { get; set; }
            public string ColumnName { get; set; } = string.Empty;
            public string DataType { get; set; } = string.Empty;
            public bool IsNullable { get; set; }
            public int? PrimaryKeyOrder { get; set; }
            public int MaxLength { get; set; }
            public int Precision { get; set; }
            public int Scale { get; set; }
        }

        private sealed class ViewDefinitionRow
        {
            public int ObjectId { get; set; }
            public string Name { get; set; } = string.Empty;
            public string Definition { get; set; } = string.Empty;
        }

        private sealed class ViewDependencyRow
        {
            public int ViewObjectId { get; set; }
            public int? ReferencedObjectId { get; set; }
            public int ReferencedClass { get; set; }
            public string? SchemaName { get; set; }
            public string? ObjectName { get; set; }
        }

        private sealed class ForeignKeyRow
        {
            public int ForeignKeyId { get; set; }
            public string Name { get; set; } = string.Empty;
            public int SourceObjectId { get; set; }
            public string SourceColumnName { get; set; } = string.Empty;
            public int TargetObjectId { get; set; }
            public string TargetColumnName { get; set; } = string.Empty;
            public int ColumnOrder { get; set; }
        }

        public void Dispose() => initializationLock.Dispose();
    }
}
