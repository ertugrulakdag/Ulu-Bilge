using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using SqlParser;
using SqlParser.Ast;
using SqlParser.Dialects;
using DataType = SqlParser.Ast.DataType;
using UluBilge.Core.Models;
using UluBilge.Data.Abstract;

namespace UluBilge.Data.Database
{
    public sealed class GenericReportSqlValidator : IGenericReportSqlValidator
    {
        private const int MaximumSqlLength = 32_768;
        private const int MaximumNodeCount = 10_000;
        private const int MaximumDepth = 128;
        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> ChildProperties = new();

        // Her düğüm açıkça izin alır; yeni ayrıştırıcı yapıları kendiliğinden yetki kazanmaz.
        private static readonly HashSet<string> AllowedNodes = new(StringComparer.Ordinal)
        {
            "Statement+Select", "Query", "Select", "SetExpression+SelectExpression", "SetExpression+QueryExpression",
            "SetExpression+SetOperation", "SetExpression+ValuesExpression", "Values",
            "With", "CommonTableExpression", "Ident", "ObjectName", "TableAlias", "TableWithJoins",
            "TableFactor+Table", "TableFactor+Derived", "TableFactor+NestedJoin",
            "Join", "JoinOperator+Inner", "JoinOperator+LeftOuter", "JoinOperator+RightOuter",
            "JoinOperator+FullOuter", "JoinOperator+CrossJoin", "JoinConstraint+On",
            "JoinConstraint+Using", "JoinConstraint+Natural", "JoinConstraint+None",
            "SelectItem+UnnamedExpression", "SelectItem+ExpressionWithAlias", "SelectItem+Wildcard",
            "SelectItem+QualifiedWildcard", "WildcardAdditionalOptions",
            "DistinctFilter+Distinct", "DistinctFilter+On", "GroupByExpression+Expressions",
            "OrderBy", "OrderByExpression", "Offset", "Fetch",
            "NamedWindowDefinition", "NamedWindowExpression+NamedWindow", "NamedWindowExpression+NamedWindowSpec",
            "WindowType+WindowSpecType", "WindowType+NamedWindow", "WindowSpec", "WindowFrame",
            "WindowFrameBound+CurrentRow", "WindowFrameBound+Preceding", "WindowFrameBound+Following",
            "Expression+Identifier", "Expression+CompoundIdentifier", "Expression+Wildcard",
            "Expression+QualifiedWildcard", "Expression+LiteralValue", "Expression+Nested",
            "Expression+BinaryOp", "Expression+UnaryOp", "Expression+Between", "Expression+Case",
            "Expression+Cast", "Expression+TypedString", "Expression+Exists", "Expression+Subquery",
            "Expression+InList", "Expression+InSubquery", "Expression+Like", "Expression+ILike",
            "Expression+SimilarTo", "Expression+IsDistinctFrom", "Expression+IsNotDistinctFrom",
            "Expression+IsNull", "Expression+IsNotNull", "Expression+IsTrue", "Expression+IsNotTrue",
            "Expression+IsFalse", "Expression+IsNotFalse", "Expression+IsUnknown", "Expression+IsNotUnknown",
            "Expression+Function", "Expression+Extract", "Expression+Interval", "Expression+AtTimeZone",
            "Expression+Substring", "Expression+Position", "Expression+Trim", "Expression+Overlay",
            "Expression+Ceil", "Expression+Floor", "Expression+Tuple", "Expression+GroupingSets",
            "Expression+Cube", "Expression+Rollup", "Expression+AnyOp", "Expression+AllOp",
            "FunctionArguments+None", "FunctionArguments+List", "FunctionArgumentList",
            "FunctionArg+Unnamed", "FunctionArgExpression+FunctionExpression", "FunctionArgExpression+Wildcard",
            "FunctionArgExpression+QualifiedWildcard", "FunctionArgumentClause+OrderBy",
            "Value+Number", "Value+Boolean", "Value+Null", "Value+SingleQuotedString", "Value+Placeholder",
            "CharacterLength+IntegerLength", "ExactNumberInfo+None", "ExactNumberInfo+Precision",
            "ExactNumberInfo+PrecisionAndScale"
        };

        private static readonly HashSet<string> AllowedFunctions = new(StringComparer.Ordinal)
        {
            "count", "sum", "avg", "min", "max", "stddev", "stddev_pop", "stddev_samp", "variance", "var_pop", "var_samp",
            "string_agg", "bool_and", "bool_or", "every", "grouping",
            "date_part", "date_trunc", "date_bin", "make_date", "make_timestamp", "make_timestamptz",
            "age", "to_char", "to_date", "to_timestamp", "now", "current_date", "current_time",
            "current_timestamp", "localtime", "localtimestamp",
            "abs", "ceil", "ceiling", "floor", "round", "trunc", "power", "sqrt", "sign", "exp", "ln", "log", "log10",
            "pi", "sin", "cos", "tan", "atan", "atan2", "acos", "asin", "cot", "degrees", "radians", "mod",
            "concat", "concat_ws", "left", "right", "substring", "substr", "length", "char_length", "character_length",
            "octet_length", "bit_length", "trim", "btrim", "ltrim", "rtrim", "upper", "lower", "replace", "translate",
            "strpos", "reverse", "split_part", "lpad", "rpad", "repeat", "nullif", "coalesce", "greatest", "least",
            "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value", "last_value", "nth_value",
            "cume_dist", "percent_rank", "percentile_cont", "percentile_disc"
        };

        private static readonly HashSet<string> AllowedDataTypes = new(StringComparer.Ordinal)
        {
            "BigInt", "SmallInt", "Int", "Integer", "Int2", "Int4", "Int8", "Numeric", "Decimal", "Dec",
            "Real", "Float", "Float4", "Float8", "Double", "DoublePrecision", "Bool", "Boolean",
            "Char", "Character", "CharacterVarying", "CharVarying", "Varchar", "Text", "Bytea",
            "Date", "Time", "Timestamp", "Interval", "Uuid", "Json", "JsonB"
        };

        private static readonly HashSet<string> AllowedTypeAliases = new(StringComparer.Ordinal)
        {
            "bool", "bpchar", "int2", "int4", "int8", "float4", "float8", "timestamptz", "timetz",
            "uuid", "bytea", "json", "jsonb", "money"
        };

        private static readonly HashSet<string> AllowedBinaryOperators = new(StringComparer.Ordinal)
        {
            "Plus", "Minus", "Multiply", "Divide", "Modulo", "StringConcat", "Gt", "Lt", "GtEq", "LtEq", "Eq", "NotEq",
            "And", "Or", "BitwiseOr", "BitwiseAnd", "PGBitwiseXor", "PGBitwiseShiftLeft", "PGBitwiseShiftRight", "PGExp",
            "PGRegexMatch", "PGRegexIMatch", "PGRegexNotMatch", "PGRegexNotIMatch",
            "PGLikeMatch", "PGILikeMatch", "PGNotLikeMatch", "PGNotILikeMatch", "PGStartsWith",
            "Arrow", "LongArrow", "HashArrow", "HashLongArrow"
        };

        private static readonly HashSet<string> SystemColumns = new(StringComparer.Ordinal)
        {
            "tableoid", "xmin", "cmin", "xmax", "cmax", "ctid"
        };

        private static readonly HashSet<string> SessionIdentifiers = new(StringComparer.Ordinal)
        {
            "current_role", "current_schema", "current_catalog", "current_user", "session_user", "user"
        };

        public void Validate(string sql, IReadOnlyCollection<string> parameterNames, DatabaseSchemaSnapshot schema)
        {
            ArgumentNullException.ThrowIfNull(schema);
            ParseAndValidate(sql, parameterNames, schema.Tables.Select(table => (table.SchemaName, table.TableName)).ToHashSet(), false);
        }

        // Kaynakların kimliği pg_depend üzerinden çözülür; tanım pg_get_viewdef ile SELECT olarak alınır.
        internal static void ValidateViewDefinition(string definition, bool usesQuotedIdentifiers, IReadOnlyList<(string SchemaName, string TableName)> sources)
            => ParseAndValidate(definition, [], sources.ToHashSet(), true);

        private static void ParseAndValidate(string sql, IReadOnlyCollection<string> parameterNames,
            HashSet<(string SchemaName, string TableName)> allowedTables, bool viewDefinition)
        {
            ArgumentNullException.ThrowIfNull(parameterNames);
            if (string.IsNullOrWhiteSpace(sql) || sql.Length > MaximumSqlLength)
                throw new ValidationException($"SQL boş olamaz ve en fazla {MaximumSqlLength} karakter olabilir.");

            var supplied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in parameterNames)
                if (!IsParameterName(name) || !supplied.Add(name))
                    throw new ValidationException("SQL parametre adları @ ile başlamalı, benzersiz olmalı ve yalnızca harf, rakam veya alt çizgi içermelidir.");

            var placeholders = new Dictionary<string, string>(StringComparer.Ordinal);
            var normalizedSql = NormalizeParameters(sql, placeholders);
            Statement.Select statement;
            try
            {
                var statements = new SqlQueryParser().Parse(normalizedSql, new PostgreSqlDialect(),
                    new ParserOptions { RecursionLimit = MaximumDepth });
                if (statements.Count != 1 || statements[0] is not Statement.Select select)
                    throw new ValidationException("Generic rapor yalnızca tek bir PostgreSQL SELECT sorgusu veya SELECT ile biten CTE içerebilir.");
                statement = select;
            }
            catch (Exception exception) when (exception is ParserException or TokenizeException)
            {
                throw new ValidationException("SQL PostgreSQL sözdizimiyle ayrıştırılamadı veya karmaşıklık sınırını aşıyor.");
            }

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var nodeCount = 0;
            Visit(statement, 0, new HashSet<string>(StringComparer.Ordinal));
            if (!supplied.SetEquals(referenced))
                throw new ValidationException("SQL içinde kullanılan parametrelerle gönderilen parametreler birebir eşleşmelidir.");

            void Visit(object? node, int depth, HashSet<string> ctes)
            {
                if (node is null || node is string || node.GetType().IsValueType) return;
                if (depth > MaximumDepth || ++nodeCount > MaximumNodeCount)
                    throw new ValidationException("SQL sorgusu izin verilen karmaşıklık sınırını aşıyor.");
                if (node is IEnumerable items)
                {
                    foreach (var item in items) Visit(item, depth + 1, ctes);
                    return;
                }

                var type = node.GetType();
                var name = type.FullName?.Replace("SqlParser.Ast.", "", StringComparison.Ordinal) ?? "";
                if (node is DataType dataType)
                {
                    if (dataType is DataType.Custom custom)
                    {
                        if (custom.Name.Values.Count != 1 || !AllowedTypeAliases.Contains(Name(custom.Name.Values[0])))
                            Reject("Özel veya sistem nesnelerine erişen veri tipleri kullanılamaz.");
                    }
                    else if (!AllowedDataTypes.Contains(type.Name))
                        Reject("Bu PostgreSQL veri tipi raporlarda kullanılamaz.");
                }
                else if (node is DateTimeField)
                {
                    if (node is DateTimeField.Custom) Reject("Özel tarih alanları kullanılamaz.");
                }
                else if (!AllowedNodes.Contains(name))
                    Reject($"Generic raporda desteklenmeyen SQL yapısı: {name}.");

                switch (node)
                {
                    case Query query:
                    {
                        if (query.Locks?.Count > 0 || query.ForClause is not null || query.Settings?.Count > 0
                            || query.FormatClause is not null || query.LimitBy?.Count > 0)
                            Reject("Kilitleme, oturum ayarları ve rapor dışı sorgu uzantıları kullanılamaz.");
                        var scope = new HashSet<string>(ctes, StringComparer.Ordinal);
                        if (query.With is { } with)
                        {
                            if (with.Recursive) Reject("Recursive CTE raporlarda desteklenmez.");
                            foreach (var cte in with.CteTables)
                            {
                                if (cte.From is not null) Reject("Bu CTE uzantısı raporlarda kullanılamaz.");
                                Visit(cte.Alias, depth + 1, scope);
                                Visit(cte.Query, depth + 1, scope);
                                if (!scope.Add(Name(cte.Alias.Name))) Reject("CTE adları benzersiz olmalıdır.");
                            }
                        }
                        foreach (var property in Properties(type))
                            if (property.Name != nameof(Query.With)) Visit(property.GetValue(node), depth + 1, scope);
                        return;
                    }
                    case SqlParser.Ast.Select select when select.Into is not null || select.Top is not null
                        || select.LateralViews?.Count > 0 || select.PreWhere is not null || select.ClusterBy?.Count > 0
                        || select.DistributeBy?.Count > 0 || select.SortBy?.Count > 0 || select.QualifyBy is not null
                        || select.ValueTableMode is not null || select.ConnectBy is not null:
                        Reject("SELECT INTO, TOP ve PostgreSQL raporlarında desteklenmeyen uzantılar kullanılamaz.");
                        break;
                    case TableFactor.Table table:
                    {
                        if (table.Args is not null || table.WithHints?.Count > 0 || table.Version is not null
                            || table.Partitions?.Count > 0 || table.WithOrdinality)
                            Reject("Tablo fonksiyonları, ipuçları ve özel tablo uzantıları kullanılamaz.");
                        var names = table.Name.Values.Select(Name).ToArray();
                        var allowed = names.Length == 1 && ctes.Contains(names[0])
                            || names.Length == 2 && allowedTables.Contains((names[0], names[1]))
                            || viewDefinition && names.Length == 1 && allowedTables.Any(source => source.TableName == names[0]);
                        if (!allowed)
                            Reject("Sorgu yalnızca get_database_schema sonucundaki izinli tablo ve view'leri schema.nesne biçiminde kullanabilir.");
                        break;
                    }
                    case Expression.Function function:
                        if (function.Name.Values.Count != 1 || !AllowedFunctions.Contains(Name(function.Name.Values[0])))
                            Reject("Sorgu yalnızca raporlama için izin verilen yerleşik PostgreSQL fonksiyonlarını kullanabilir.");
                        break;
                    case Expression.BinaryOp binary when !AllowedBinaryOperators.Contains(binary.Op.ToString()) || binary.PgOptions?.Count > 0:
                        Reject("Özel PostgreSQL işleçleri raporlarda kullanılamaz.");
                        break;
                    case Expression.UnaryOp unary when unary.Op.ToString() is not ("Plus" or "Minus" or "Not" or "PGBitwiseNot"):
                        Reject("Bu PostgreSQL tekli işleci raporlarda kullanılamaz.");
                        break;
                    case Expression.Cast cast when cast.Kind.ToString() is not ("Cast" or "DoubleColon") || cast.Format is not null:
                        Reject("Yalnızca standart PostgreSQL CAST ifadeleri kullanılabilir.");
                        break;
                    case Expression.Identifier identifier when SystemColumns.Contains(Name(identifier.Ident)) || SessionIdentifiers.Contains(Name(identifier.Ident)):
                        Reject("Sistem sütunları ve oturum bilgileri raporlarda kullanılamaz.");
                        break;
                    case Expression.CompoundIdentifier column when column.Idents.Count > 2 || SystemColumns.Contains(Name(column.Idents[^1])):
                        Reject("Sütunları adlarıyla veya tablo takma adıyla belirtin; sistem sütunları kullanılamaz.");
                        break;
                    case Value.Placeholder placeholder:
                        if (!placeholders.TryGetValue(placeholder.Value, out var parameter) || !supplied.Contains(parameter))
                            Reject("Sorguda tanımlanmamış SQL parametresi kullanılıyor.");
                        referenced.Add(parameter!);
                        break;
                    case WildcardAdditionalOptions wildcard when Properties(type).Any(property => property.GetValue(wildcard) is not null):
                        Reject("Özel yıldız sütun seçimi uzantıları raporlarda kullanılamaz.");
                        break;
                    case OrderBy order when order.Interpolate is not null:
                        Reject("Sıralama interpolasyonu raporlarda kullanılamaz.");
                        break;
                    case Fetch fetch when fetch.Percent:
                        Reject("Yüzde ile satır sınırı raporlarda kullanılamaz.");
                        break;
                    case Ident identifier when identifier.QuoteStyle is not (null or '"'):
                        Reject("PostgreSQL nesne adlarında yalnızca çift tırnak kullanılabilir.");
                        break;
                }
                foreach (var property in Properties(type))
                    Visit(property.GetValue(node), depth + 1, ctes);
            }
        }

        private static PropertyInfo[] Properties(Type type) => ChildProperties.GetOrAdd(type, static type =>
            type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(property => property.CanRead && property.GetIndexParameters().Length == 0).ToArray());

        private static string Name(Ident identifier) => identifier.QuoteStyle is null
            ? string.Create(identifier.Value.Length, identifier.Value, static (destination, value) =>
            {
                for (var index = 0; index < value.Length; index++)
                    destination[index] = value[index] is >= 'A' and <= 'Z' ? (char)(value[index] + ('a' - 'A')) : value[index];
            })
            : identifier.Value;

        // Npgsql'nin @ad parametreleri PostgreSQL'de @ tekli işleciyle çakışır.
        // Yalnızca sorgu kodundaki parametreleri parser için $n yap; çalıştırılan SQL değiştirilmez.
        private static string NormalizeParameters(string sql, Dictionary<string, string> parameters)
        {
            var output = new StringBuilder(sql.Length);
            var depth = 0;
            for (var index = 0; index < sql.Length;)
            {
                var start = index;
                var character = sql[index];
                if (character is '\'' or '"')
                {
                    var quote = character;
                    index++;
                    var closed = false;
                    while (index < sql.Length)
                    {
                        if (sql[index] == '\\')
                            Reject("Ters eğik çizgili SQL sabitleri desteklenmez; değerleri parametreyle gönderin.");
                        if (sql[index++] != quote) continue;
                        if (index < sql.Length && sql[index] == quote) { index++; continue; }
                        closed = true;
                        break;
                    }
                    if (!closed) Reject("SQL sabiti veya nesne adı kapatılmamış.");
                }
                else if (character == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
                {
                    index += 2;
                    while (index < sql.Length && sql[index] is not ('\r' or '\n')) index++;
                }
                else if (character == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
                {
                    index += 2;
                    var comments = 1;
                    while (index < sql.Length && comments > 0)
                    {
                        if (index + 1 < sql.Length && sql[index] == '/' && sql[index + 1] == '*')
                        {
                            if (++comments > MaximumDepth) Reject("SQL yorumları çok derin.");
                            index += 2;
                        }
                        else if (index + 1 < sql.Length && sql[index] == '*' && sql[index + 1] == '/') { comments--; index += 2; }
                        else index++;
                    }
                    if (comments != 0) Reject("SQL yorumu kapatılmamış.");
                }
                else if (character == '$')
                {
                    // Dolarlı ve kaçışlı sabitler yerine parametreler kullanılır; yerel $n parametreleri kabul edilmez.
                    Reject("PostgreSQL $ sabitleri ve konumsal parametreler yerine @ad parametrelerini kullanın.");
                }
                else if (character == '@' && index + 1 < sql.Length && (char.IsAsciiLetter(sql[index + 1]) || sql[index + 1] == '_'))
                {
                    index += 2;
                    while (index < sql.Length && (char.IsAsciiLetterOrDigit(sql[index]) || sql[index] == '_')) index++;
                    var name = sql[start..index];
                    if (!IsParameterName(name)) Reject("SQL parametre adı geçersiz.");
                    var placeholder = "$" + (parameters.Count + 1);
                    parameters.Add(placeholder, name);
                    output.Append(placeholder);
                    continue;
                }
                else
                {
                    if (character == '(' && ++depth > MaximumDepth) Reject("SQL sorgusu çok derin.");
                    if (character == ')') depth--;
                    index++;
                }
                output.Append(sql, start, index - start);
            }
            return output.ToString();
        }

        private static bool IsParameterName(string? name) => name is { Length: >= 2 and <= 129 } && name[0] == '@'
            && (char.IsAsciiLetter(name[1]) || name[1] == '_')
            && name.AsSpan(2).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_") < 0;

        private static void Reject(string message) => throw new ValidationException(message);
    }
}
