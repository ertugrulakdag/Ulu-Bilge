using System.ComponentModel.DataAnnotations;
using UluBilge.Core.Enums;
using UluBilge.Core.Models;
using UluBilge.Data.Database;

namespace UluBilge.Test;

[TestFixture]
public sealed class GenericReportSqlValidatorTests
{
    private readonly GenericReportSqlValidator validator = new();
    private readonly DatabaseSchemaSnapshot schema = new()
    {
        Version = new string('A', 64), LoadedAtUtc = DateTimeOffset.UtcNow, Collation = "C.UTF-8",
        Tables =
        [
            new() { SchemaName = "public", TableName = "customers", TableOrViewType = TableOrViewEnum.Table, Columns = [], ForeignKeys = [] },
            new() { SchemaName = "public", TableName = "customerview", TableOrViewType = TableOrViewEnum.View, Columns = [], ForeignKeys = [] },
            new() { SchemaName = "public", TableName = "CaseSensitive", TableOrViewType = TableOrViewEnum.Table, Columns = [], ForeignKeys = [] },
            new() { SchemaName = "public", TableName = "ä", TableOrViewType = TableOrViewEnum.Table, Columns = [], ForeignKeys = [] }
        ]
    };

    [TestCase("SELECT c.country AS country, COUNT(*) AS total FROM public.customers c GROUP BY c.country;")]
    [TestCase("WITH countries AS (SELECT c.country FROM public.customers c) SELECT c.country FROM countries c;")]
    [TestCase("SELECT c.country FROM \"public\".\"customers\" c WHERE EXISTS (SELECT 1 FROM public.customers x WHERE x.country = c.country);")]
    [TestCase("SELECT ROW_NUMBER() OVER (ORDER BY c.country) AS rowid, c.country FROM public.customers c;")]
    [TestCase("SELECT SUM(c.id) OVER (PARTITION BY c.country ORDER BY c.id ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS total FROM public.customers c")]
    [TestCase("SELECT CAST(NULL AS text) AS value;")]
    [TestCase("SELECT NULL::numeric(19,4) AS value, TIMESTAMP '1997-01-01' AS date;")]
    [TestCase("SELECT v.country FROM public.customerview v;")]
    [TestCase("SELECT EXTRACT(YEAR FROM c.createdat) AS year, SUM(CASE WHEN c.country IS NULL THEN 0 ELSE 1 END) AS total FROM public.customers c GROUP BY EXTRACT(YEAR FROM c.createdat);")]
    [TestCase("SELECT c.country FROM PUBLIC.CUSTOMERS c ORDER BY c.country LIMIT 10 OFFSET 2")]
    [TestCase("SELECT * FROM public.\"CaseSensitive\"")]
    [TestCase("SELECT * FROM public.ä")]
    [TestCase("SELECT * FROM public.\"ä\"")]
    [TestCase("SELECT COALESCE(c.country, 'Unknown') AS country, date_trunc('year', c.createdat) AS year FROM public.customers c")]
    [TestCase("SELECT COUNT(*) FILTER (WHERE c.country IS NOT NULL) AS total FROM public.customers c")]
    [TestCase("SELECT c.id FROM public.customers c UNION ALL SELECT d.id FROM public.customers d")]
    [TestCase("SELECT c.country, COUNT(*) AS total FROM public.customers c GROUP BY ROLLUP(c.country)")]
    [TestCase("SELECT c.id FROM public.customers c INNER JOIN public.customerview v ON v.id=c.id")]
    [TestCase("SELECT 1 AS value -- @NotAParameter\n")]
    [TestCase("SELECT '@NotAParameter' AS value, 'it''s @StillText' AS text")]
    [TestCase("SELECT 1 AS value /* @NotAParameter /* @NestedComment */ */")]
    [TestCase("SELECT current_date AS day, CURRENT_TIMESTAMP AS now")]
    public void AllowsReportingSelects(string sql) => Assert.DoesNotThrow(() => validator.Validate(sql, [], schema));

    [TestCase("SELECT * FROM public.users")]
    [TestCase("SELECT * FROM public.secretview")]
    [TestCase("SELECT * FROM public.\"Customers\"")]
    [TestCase("SELECT * FROM public.CaseSensitive")]
    [TestCase("SELECT * FROM public.Ä")]
    [TestCase("SELECT * FROM customers")]
    [TestCase("SELECT * FROM Northwind.public.customers")]
    [TestCase("SELECT * FROM server.Northwind.public.customers")]
    [TestCase("SELECT * FROM pg_catalog.pg_class")]
    [TestCase("SELECT * FROM information_schema.tables")]
    [TestCase("SELECT * FROM public.customers TABLESAMPLE SYSTEM(10)")]
    [TestCase("SELECT * INTO public.other FROM public.customers")]
    [TestCase("SELECT * INTO TEMP other FROM public.customers")]
    [TestCase("SELECT 1 AS value; SELECT 2 AS value;")]
    [TestCase("SELECT 1 AS value; DELETE FROM public.customers")]
    [TestCase("DELETE FROM public.customers")]
    [TestCase("UPDATE public.customers SET country='Germany'")]
    [TestCase("INSERT INTO public.customers (country) VALUES ('Germany')")]
    [TestCase("DROP TABLE public.customers")]
    [TestCase("CALL public.refresh_data()")]
    [TestCase("WITH changed AS (DELETE FROM public.customers RETURNING *) SELECT * FROM changed")]
    [TestCase("WITH changed AS (INSERT INTO public.customers(country) VALUES('Germany') RETURNING *) SELECT * FROM changed")]
    [TestCase("WITH RECURSIVE n AS (SELECT 1 UNION ALL SELECT 1 FROM n) SELECT * FROM n")]
    [TestCase("SELECT * FROM public.customers FOR UPDATE")]
    [TestCase("SELECT * FROM public.customers FOR SHARE SKIP LOCKED")]
    [TestCase("SELECT public.myfunction() AS value")]
    [TestCase("SELECT public.lower('value') AS value")]
    [TestCase("SELECT pg_catalog.lower('value') AS value")]
    [TestCase("SELECT * FROM public.myfunction()")]
    [TestCase("SELECT * FROM generate_series(1,100)")]
    [TestCase("SELECT current_user AS value")]
    [TestCase("SELECT session_user AS value")]
    [TestCase("SELECT current_role AS value")]
    [TestCase("SELECT CURRENT_SCHEMA AS value")]
    [TestCase("SELECT current_catalog AS value")]
    [TestCase("SELECT user AS value")]
    [TestCase("SELECT pg_sleep(1) AS value")]
    [TestCase("SELECT set_config('search_path','public',false) AS value")]
    [TestCase("SELECT pg_read_file('/etc/passwd') AS value")]
    [TestCase("SELECT nextval('public.seq') AS value")]
    [TestCase("SELECT dblink('host=other','SELECT 1') AS value")]
    [TestCase("SELECT 'public.users'::regclass AS value")]
    [TestCase("SELECT CAST('value' AS public.usertype) AS value")]
    [TestCase("SELECT 1 OPERATOR(public.+) 2 AS value")]
    [TestCase("SELECT 1 ! 2 AS value")]
    [TestCase("SELECT c.xmin FROM public.customers c")]
    [TestCase("SELECT c.ctid FROM public.customers c")]
    [TestCase("SELECT pg_class.relname FROM public.customers.pg_class")]
    [TestCase("SELECT c.country COLLATE public.custom_collation FROM public.customers c")]
    [TestCase("SELECT $1 AS value")]
    [TestCase("SELECT $$@FakeParameter$$ AS value")]
    [TestCase("SELECT E'abc\\def' AS value")]
    [TestCase("SELECT U&'d\\0061t' AS value")]
    [TestCase("SELECT '\\' AS value")]
    [TestCase("SELECT `country` FROM public.customers")]
    [TestCase("SELECT [country] FROM public.customers")]
    [TestCase("SELECT relname FROM pg_class WHERE EXISTS (WITH pg_class AS (SELECT c.id FROM public.customers c) SELECT 1 FROM pg_class)")]
    [TestCase("SELECT 1 FROM (WITH pg_class AS (SELECT c.id FROM public.customers c) SELECT 1 FROM pg_class) q UNION ALL SELECT 1 FROM pg_class")]
    [TestCase("WITH first AS (SELECT * FROM pg_class), pg_class AS (SELECT c.id FROM public.customers c) SELECT * FROM first")]
    public void RejectsUnsupportedOrUnauthorizedSql(string sql) =>
        Assert.Throws<ValidationException>(() => validator.Validate(sql, [], schema));

    [Test]
    public void RequiresExactlyTheSuppliedParameters()
    {
        const string sql = "SELECT c.country FROM public.customers c WHERE c.country = @Country OR c.country = @country";
        Assert.DoesNotThrow(() => validator.Validate(sql, ["@Country"], schema));
        Assert.Throws<ValidationException>(() => validator.Validate(sql, [], schema));
        Assert.Throws<ValidationException>(() => validator.Validate(sql, ["@Country", "@Unused"], schema));
        Assert.Throws<ValidationException>(() => validator.Validate(sql, ["@Country", "@country"], schema));
        Assert.Throws<ValidationException>(() => validator.Validate("SELECT @Country AS value, $1 AS other", ["@Country"], schema));
        Assert.Throws<ValidationException>(() => validator.Validate("SELECT @@Country AS value", ["@Country"], schema));
    }

    [Test]
    public void QuotedTextAndCommentsDoNotBecomeParameters()
    {
        const string sql = "SELECT @Value AS value, '@NotAParameter' AS text /* @Comment /* @Nested */ */ -- @End\n";
        Assert.DoesNotThrow(() => validator.Validate(sql, ["@Value"], schema));
        Assert.Throws<ValidationException>(() => validator.Validate(sql, ["@Value", "@Comment"], schema));
    }

    [Test]
    public void CteScopeSupportsNestedNamesWithoutExposingOuterTables()
    {
        const string sql = "WITH x AS (SELECT c.id FROM public.customers c) SELECT * FROM x WHERE EXISTS (WITH y AS (SELECT id FROM x) SELECT 1 FROM y)";
        Assert.DoesNotThrow(() => validator.Validate(sql, [], schema));
    }

    [Test]
    public void LimitsLengthAndComplexityBeforeExecutingSql()
    {
        Assert.Throws<ValidationException>(() => validator.Validate("SELECT 1 AS value" + new string(' ', 32768), [], schema));
        Assert.Throws<ValidationException>(() => validator.Validate("SELECT " + new string('(', 129) + "1" + new string(')', 129) + " AS value", [], schema));
        Assert.Throws<ValidationException>(() => validator.Validate("SELECT 1 /*" + string.Concat(Enumerable.Repeat("/*", 129)), [], schema));
    }
}
