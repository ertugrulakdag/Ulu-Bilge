using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using UluBilge.Api.Controllers;
using UluBilge.Api.Extentions;
using UluBilge.Api.MCP.Tools;
using UluBilge.Api.Services;
using UluBilge.App.Authentication;
using UluBilge.App.Cqrs;
using UluBilge.App.Queries.ReportHandler;
using UluBilge.Core.Enums;
using UluBilge.Core.Models;
using UluBilge.Data.Abstract;
using UluBilge.Data.Database;
using UluBilge.Data.Repository;

namespace UluBilge.Test;

// Only this fixture's uniquely named database is created, changed and dropped.
[TestFixture, NonParallelizable]
public sealed class GenericReportIntegrationTests
{
    private readonly string databaseName = "ulubilge_generic_tests_" + Guid.NewGuid().ToString("N");
    private readonly GenericReportOptions options = new() { ExcludedTables = ["public.users", "public.hiddencustomerview", "public.excludedchild", "public.Ä"], MaxRows = 250 };
    private string masterConnectionString = null!;
    private DatabaseConnectionSettings settings = null!;
    private DatabaseSchemaProvider provider = null!;
    private bool databaseCreated;

    [OneTimeSetUp]
    public async Task CreateDatabase()
    {
        var configuredConnection = Environment.GetEnvironmentVariable("ULUBILGE_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(configuredConnection))
        {
            Assert.Ignore("ULUBILGE_TEST_CONNECTION ile CREATEDB yetkili PostgreSQL test bağlantısı gereklidir.");
            return;
        }
        var connection = new NpgsqlConnectionStringBuilder(configuredConnection) { Pooling = false, Database = "postgres" };
        masterConnectionString = connection.ConnectionString;
        ValidateDatabaseName();
        await using (var master = new NpgsqlConnection(masterConnectionString))
        {
            await master.OpenAsync();
            await master.ExecuteAsync($"CREATE DATABASE \"{databaseName}\" ENCODING 'UTF8'");
            databaseCreated = true;
        }
        connection.Database = databaseName;
        settings = new DatabaseConnectionSettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ReadConnection"] = connection.ConnectionString,
            ["ConnectionStrings:WriteConnection"] = connection.ConnectionString
        }).Build());
        await ExecuteAsync("""
            CREATE TABLE public.users (id int NOT NULL PRIMARY KEY, secret varchar(50));
            CREATE TABLE public.customers (id int NOT NULL PRIMARY KEY, country varchar(40) NULL, userid int NULL REFERENCES public.users(id));
            CREATE TABLE public.orders (customerid int NOT NULL REFERENCES public.customers(id), id int NOT NULL,
                amount decimal(12,2) NOT NULL, PRIMARY KEY (customerid, id));
            CREATE TABLE public.computed (id int, value int GENERATED ALWAYS AS (id + 1) STORED);
            CREATE TYPE public.location AS (latitude double precision, longitude double precision);
            CREATE TABLE public.customtypetable (id int, location public.location);
            CREATE TABLE public.documents (id int NOT NULL, xmlvalue xml, textvalue text, binaryvalue bytea);
            CREATE TABLE public.numbers (id int NOT NULL PRIMARY KEY);
            CREATE TABLE public.currentrecords (id int NOT NULL PRIMARY KEY, validfrom timestamp NOT NULL DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE public."ä" (id int NOT NULL PRIMARY KEY);
            CREATE TABLE public."Ä" (id int NOT NULL PRIMARY KEY, secret text);
            INSERT INTO public."ä" VALUES (1);
            INSERT INTO public."Ä" VALUES (2, 'case sensitive secret');
            CREATE TABLE public.inheritedparent (id int NOT NULL, secret text);
            CREATE TABLE public.excludedchild () INHERITS (public.inheritedparent);
            INSERT INTO public.excludedchild VALUES (1, 'secret child data');
            INSERT INTO public.users VALUES (1, 'secret');
            INSERT INTO public.customers VALUES (1, 'Germany', 1), (2, 'France', NULL), (3, NULL, NULL);
            INSERT INTO public.orders VALUES (1, 1, 12.50), (1, 2, 20.00), (2, 3, 5.00);
            INSERT INTO public.documents VALUES (1, '<value>ok</value>', repeat('Ğ', 10000), convert_to(repeat('x', 10000), 'UTF8'));
            INSERT INTO public.numbers SELECT generate_series(1, 10000);
            CREATE VIEW public.customerview AS SELECT * FROM public.customers;
            CREATE VIEW public.nestedcustomerview AS SELECT id, country FROM public.customerview;
            CREATE VIEW public.unqualifiedcustomerview AS SELECT id, country FROM public.customers;
            CREATE VIEW public.customersummary AS SELECT c.country, COUNT(*) AS customercount FROM public.customers c GROUP BY c.country;
            CREATE VIEW public.constantview AS SELECT 1 AS value;
            CREATE VIEW public.ctecustomerview AS WITH c AS (SELECT id, country FROM public.customers) SELECT id, country FROM c;
            CREATE VIEW public.hiddencustomerview AS SELECT id, country FROM public.customers;
            CREATE VIEW public.hiddennestedview AS SELECT * FROM public.hiddencustomerview;
            CREATE VIEW public.userview AS SELECT id, secret FROM public.users;
            CREATE VIEW public.nesteduserview AS SELECT * FROM public.userview;
            CREATE VIEW public.computedview AS SELECT * FROM public.computed;
            CREATE VIEW public.customtypeview AS SELECT id FROM public.customtypetable;
            CREATE VIEW public.systemview AS SELECT relname FROM pg_catalog.pg_class;
            CREATE VIEW public.sessionview AS SELECT current_user AS username;
            CREATE FUNCTION public.reportfunction() RETURNS int LANGUAGE sql AS 'SELECT 42';
            CREATE VIEW public.functionview AS SELECT public.reportfunction() AS value;
            CREATE VIEW public.inheritedview AS SELECT id, secret FROM public.inheritedparent;
            """);
        provider = new DatabaseSchemaProvider(settings, options);
        await new DatabaseSchemaHostedService(provider, NullLogger<DatabaseSchemaHostedService>.Instance).StartAsync(default);
    }

    [OneTimeTearDown]
    public async Task DropDatabase()
    {
        provider?.Dispose();
        if (!databaseCreated) return;
        ValidateDatabaseName();
        await using var master = new NpgsqlConnection(masterConnectionString);
        await master.OpenAsync();
        await master.ExecuteAsync($"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
    }

    [Test]
    public void SnapshotContainsOnlySupportedTablesAndAllowedRelationships()
    {
        var schema = DatabaseSchemaTool.GetDatabaseSchema(provider, options).Data.Schema;
        Assert.That(schema.Tables.Where(table => table.TableOrViewType == TableOrViewEnum.Table).Select(table => table.TableName),
            Is.EquivalentTo(new[] { "customers", "orders", "documents", "numbers", "currentrecords", "ä" }));
        Assert.That(schema.Tables.Where(table => table.TableOrViewType == TableOrViewEnum.View).Select(table => table.TableName),
            Is.EquivalentTo(new[] { "customerview", "nestedcustomerview", "unqualifiedcustomerview", "customersummary", "constantview", "ctecustomerview" }));
        var orders = schema.Tables.Single(table => table.TableName == "orders");
        Assert.Multiple(() =>
        {
            Assert.That(schema.Version, Has.Length.EqualTo(64));
            Assert.That(orders.Columns.Take(2).Select(column => column.PrimaryKeyOrder), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(orders.ForeignKeys.Single().ReferencedTableName, Is.EqualTo("customers"));
            Assert.That(schema.Tables.Single(table => table.TableName == "customers").ForeignKeys, Is.Empty);
            Assert.That(schema.Tables.Single(table => table.TableName == "customers").Columns.Single(column => column.Name == "country").IsNullable, Is.True);
        });
        Assert.Throws<NotSupportedException>(() => ((IList<DatabaseTableSchema>)schema.Tables).Clear());
        var view = schema.Tables.Single(table => table.TableName == "customerview");
        Assert.That(view.Columns.Select(column => column.Name), Is.EqualTo(new[] { "id", "country", "userid" }));
        Assert.That(view.Columns.All(column => column.PrimaryKeyOrder is null), Is.True);
        Assert.That(view.ForeignKeys, Is.Empty);
        var json = JsonSerializer.SerializeToElement(schema, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.That(json.GetProperty("tables").EnumerateArray().Single(table => table.GetProperty("tableName").GetString() == "customers").GetProperty("tableOrViewType").GetInt32(), Is.EqualTo(1));
        Assert.That(json.GetProperty("tables").EnumerateArray().Single(table => table.GetProperty("tableName").GetString() == "customerview").GetProperty("tableOrViewType").GetInt32(), Is.EqualTo(2));
    }

    [TestCase("customerview")]
    [TestCase("nestedcustomerview")]
    [TestCase("unqualifiedcustomerview")]
    [TestCase("ctecustomerview")]
    public async Task AllowedViewsSupportParameterizedReportsAndJoins(string viewName)
    {
        var report = await QueryAsync($"SELECT v.Country, SUM(o.Amount) AS Sales FROM public.{viewName} v INNER JOIN public.Orders o ON o.CustomerId = v.Id WHERE v.Country = @Country GROUP BY v.Country",
            [Parameter("country", GenericReportParameterType.String, "Germany")]);
        Assert.That(report.Rows.Single()["country"], Is.EqualTo("Germany"));
        Assert.That(report.Rows.Single()["sales"], Is.EqualTo(32.50m));
    }

    [TestCase("hiddencustomerview")]
    [TestCase("hiddennestedview")]
    [TestCase("userview")]
    [TestCase("nesteduserview")]
    [TestCase("computedview")]
    [TestCase("customtypeview")]
    [TestCase("systemview")]
    [TestCase("sessionview")]
    [TestCase("functionview")]
    [TestCase("inheritedview")]
    public void RejectsViewsThatBypassTheReportPolicy(string viewName) =>
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync($"SELECT * FROM public.{viewName}"));

    [Test]
    public async Task ViewDefinitionChangesVersionEvenWhenColumnsStayTheSame()
    {
        await ExecuteAsync("CREATE VIEW public.VersionedView AS SELECT c.Id FROM public.Customers c WHERE c.Id > 1");
        try
        {
            using var before = new DatabaseSchemaProvider(settings, options);
            await before.InitializeAsync();
            await ExecuteAsync("CREATE OR REPLACE VIEW public.VersionedView AS SELECT c.Id FROM public.Customers c WHERE c.Id > 2");
            using var after = new DatabaseSchemaProvider(settings, options);
            await after.InitializeAsync();
            Assert.That(after.Snapshot.Tables.Select(table => table.TableName), Is.EqualTo(before.Snapshot.Tables.Select(table => table.TableName)));
            Assert.That(after.Snapshot.Version, Is.Not.EqualTo(before.Snapshot.Version));
            await before.InitializeAsync();
            Assert.That(before.Snapshot.Tables.Single(table => table.TableName == "versionedview").TableOrViewType, Is.EqualTo(TableOrViewEnum.View));
        }
        finally { await ExecuteAsync("DROP VIEW public.VersionedView"); }
    }

    [Test]
    public async Task SnapshotStaysFixedUntilRestartAndVersionTracksMetadata()
    {
        using var first = new DatabaseSchemaProvider(settings, options);
        await first.InitializeAsync();
        var before = first.Snapshot;
        await ExecuteAsync("CREATE TABLE public.NewMetadata (Id int NOT NULL)");
        try
        {
            await first.InitializeAsync();
            Assert.That(first.Snapshot, Is.SameAs(before));
            using var restarted = new DatabaseSchemaProvider(settings, options);
            await restarted.InitializeAsync();
            Assert.That(restarted.Snapshot.Version, Is.Not.EqualTo(before.Version));
            Assert.That(restarted.Snapshot.Tables.Select(table => table.TableName), Does.Contain("newmetadata"));
        }
        finally { await ExecuteAsync("DROP TABLE public.NewMetadata"); }
        using var identical = new DatabaseSchemaProvider(settings, options);
        await identical.InitializeAsync();
        Assert.That(identical.Snapshot.Version, Is.EqualTo(before.Version));
    }

    [Test]
    public async Task EmptyExclusionsAreSupported()
    {
        using var all = new DatabaseSchemaProvider(settings, new GenericReportOptions());
        await all.InitializeAsync();
        Assert.That(all.Snapshot.Tables.Select(table => table.TableName), Does.Contain("users"));
        Assert.That(all.Snapshot.Tables.Select(table => table.TableName), Does.Contain("userview").And.Contain("nesteduserview").And.Contain("hiddencustomerview"));
    }

    [Test]
    public void InitialLoadFailureStopsStartup()
    {
        var invalid = new NpgsqlConnectionStringBuilder(settings.ReadConnection) { Database = databaseName + "_Missing" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ReadConnection"] = invalid.ConnectionString,
            ["ConnectionStrings:WriteConnection"] = invalid.ConnectionString
        }).Build();
        using var unavailable = new DatabaseSchemaProvider(new DatabaseConnectionSettings(configuration), options);
        var startup = new DatabaseSchemaHostedService(unavailable, NullLogger<DatabaseSchemaHostedService>.Instance);
        Assert.ThrowsAsync<PostgresException>(() => startup.StartAsync(default));
        Assert.Throws<InvalidOperationException>(() => _ = unavailable.Snapshot);
    }

    [Test]
    public async Task ParameterizedQueryRunsThroughExistingQueryDecorator()
    {
        var report = await QueryAsync("SELECT c.Country AS Country, COUNT(*) AS CustomerCount FROM public.Customers c WHERE c.Country = @Country GROUP BY c.Country",
            [Parameter("country", GenericReportParameterType.String, "Germany")]);
        Assert.Multiple(() =>
        {
            Assert.That(report.SVersion, Is.EqualTo(provider.Snapshot.Version));
            Assert.That(report.ReturnedRowCount, Is.EqualTo(1));
            Assert.That(report.IsTruncated, Is.False);
            Assert.That(report.Rows[0]["country"], Is.EqualTo("Germany"));
            Assert.That(report.Rows[0]["customercount"], Is.EqualTo(1));
            Assert.That(report.Columns.Select(column => column.DataType), Is.EqualTo(new[] { "character varying(40)", "bigint" }));
        });
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT u.Secret FROM public.Users u"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT 1 AS Value", version: new string('0', 64)));
        var injectedValue = await QueryAsync("SELECT c.Id FROM public.Customers c WHERE c.Country = @Country",
            [Parameter("country", GenericReportParameterType.String, "Germany'; DROP TABLE public.customers;--")]);
        Assert.That(injectedValue.Rows, Is.Empty);
    }

    [TestCase(GenericReportParameterType.String, "Germany")]
    [TestCase(GenericReportParameterType.Int32, "42")]
    [TestCase(GenericReportParameterType.Int64, "4294967296")]
    [TestCase(GenericReportParameterType.Decimal, "1234.5678")]
    [TestCase(GenericReportParameterType.Double, "1.25")]
    [TestCase(GenericReportParameterType.Boolean, "true")]
    [TestCase(GenericReportParameterType.Date, "2026-11-01")]
    [TestCase(GenericReportParameterType.DateTime, "2026-11-01T12:30:00")]
    [TestCase(GenericReportParameterType.DateTimeOffset, "2026-11-01T12:30:00+03:00")]
    [TestCase(GenericReportParameterType.Guid, "3ce301d2-036f-41cd-9146-42db74788399")]
    public async Task ConvertsParametersAndTypedNulls(GenericReportParameterType type, string text)
    {
        var value = type is GenericReportParameterType.Int32 or GenericReportParameterType.Int64 or GenericReportParameterType.Decimal
            or GenericReportParameterType.Double or GenericReportParameterType.Boolean ? JsonDocument.Parse(text).RootElement.Clone() : JsonSerializer.SerializeToElement(text);
        var report = await QueryAsync("SELECT @Value AS Value", [new() { Name = "value", Type = type, Value = value }]);
        Assert.That(report.Rows[0]["value"], Is.Not.Null);
        var empty = await QueryAsync("SELECT @Value AS Value", [Parameter("value", type, null)]);
        Assert.That(empty.Rows[0]["value"], Is.Null);
    }

    [Test]
    public async Task PostgreSqlDateTimeParametersAndResultsPreserveTheirMeaning()
    {
        var date = await QueryAsync("SELECT @Date AS value", [Parameter("Date", GenericReportParameterType.Date, "2026-11-01")]);
        Assert.That(date.Rows[0]["value"], Is.EqualTo(new DateOnly(2026, 11, 1)));
        var timestamp = await QueryAsync("SELECT @Timestamp AS value", [Parameter("Timestamp", GenericReportParameterType.DateTime, "2026-11-01T12:30:00")]);
        Assert.That(timestamp.Rows[0]["value"], Is.EqualTo(new DateTime(2026, 11, 1, 12, 30, 0, DateTimeKind.Unspecified)));
        Assert.That(((DateTime)timestamp.Rows[0]["value"]!).Kind, Is.EqualTo(DateTimeKind.Unspecified));
        var instant = await QueryAsync("SELECT @Instant AS value", [Parameter("Instant", GenericReportParameterType.DateTimeOffset, "2026-11-01T12:30:00+03:00")]);
        Assert.That(instant.Rows[0]["value"], Is.EqualTo(new DateTime(2026, 11, 1, 9, 30, 0, DateTimeKind.Utc)));
        Assert.That(((DateTime)instant.Rows[0]["value"]!).Kind, Is.EqualTo(DateTimeKind.Utc));
        var time = await QueryAsync("SELECT CAST('12:30:00' AS time) AS value");
        Assert.That(time.Rows[0]["value"], Is.EqualTo(new TimeOnly(12, 30)));
    }

    [Test]
    public async Task QueryTransactionsAreReadOnlyEvenForDatabaseOwner()
    {
        var work = new UnitOfWork(settings, NullLogger<UnitOfWork>.Instance);
        var failure = Assert.ThrowsAsync<PostgresException>(() => work.ExecuteQueryAsync(async ct =>
            await work.Connection.ExecuteAsync(new CommandDefinition("INSERT INTO public.customers(id, country) VALUES (99, 'should fail')",
                transaction: work.Transaction, cancellationToken: ct))));
        Assert.That(failure!.SqlState, Is.EqualTo(PostgresErrorCodes.ReadOnlySqlTransaction));
        await work.ExecuteQueryAsync(async ct =>
        {
            var count = await work.Connection.QuerySingleAsync<long>(new CommandDefinition("SELECT COUNT(*) FROM public.customers WHERE id = 99",
                transaction: work.Transaction, cancellationToken: ct));
            Assert.That(count, Is.Zero);
            return count;
        });
    }

    [Test]
    public async Task ReportFunctionsCannotBeShadowedByPublicSchemaFunctions()
    {
        await ExecuteAsync("CREATE FUNCTION public.lower(text) RETURNS text LANGUAGE sql IMMUTABLE AS 'SELECT ''shadowed''::text'");
        try
        {
            var report = await QueryAsync("SELECT lower(@Value) AS value", [Parameter("Value", GenericReportParameterType.String, "GERMANY")]);
            Assert.That(report.Rows[0]["value"], Is.EqualTo("germany"));
            Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT public.lower(@Value) AS value",
                [Parameter("Value", GenericReportParameterType.String, "GERMANY")]));
        }
        finally { await ExecuteAsync("DROP FUNCTION public.lower(text)"); }
    }

    [Test]
    public void InheritedParentsCannotExposeAnExcludedChild()
    {
        Assert.That(provider.Snapshot.Tables.Select(table => table.TableName), Does.Not.Contain("inheritedparent").And.Not.Contain("inheritedview").And.Not.Contain("excludedchild"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT secret FROM public.inheritedparent"));
    }

    [Test]
    public async Task Utf8UnquotedIdentifierFoldingCannotAccessDifferentCaseExcludedTable()
    {
        var allowed = await QueryAsync("SELECT id FROM public.ä");
        Assert.That(allowed.Rows[0]["id"], Is.EqualTo(1));
        Assert.That(provider.Snapshot.Tables.Select(table => table.TableName), Does.Contain("ä").And.Not.Contain("Ä"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT id FROM public.Ä"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT id FROM public.\"Ä\""));
    }

    [Test]
    public void NestedCteNamesCannotAuthorizeOuterSystemCatalogReferences()
    {
        const string query = "SELECT relname FROM pg_class WHERE EXISTS (WITH pg_class AS (SELECT c.id FROM public.customers c) SELECT 1 FROM pg_class)";
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync(query));
    }

    [TestCase("NaN", "double precision")]
    [TestCase("Infinity", "double precision")]
    [TestCase("-Infinity", "double precision")]
    [TestCase("NaN", "real")]
    [TestCase("Infinity", "real")]
    [TestCase("NaN", "numeric")]
    public async Task NonFinitePostgreSqlValuesRequireExplicitTextConversion(string value, string dataType)
    {
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync($"SELECT CAST('{value}' AS {dataType}) AS value"));
        var text = await QueryAsync($"SELECT CAST(CAST('{value}' AS {dataType}) AS text) AS value");
        Assert.That(text.Rows[0]["value"], Is.EqualTo(value));
    }

    [Test]
    public void UnsupportedPostgreSqlMonthIntervalsReturnValidationError()
    {
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT CAST('1 month' AS interval) AS value"));
    }

    [Test]
    public void RejectsInvalidParametersAndResultColumns()
    {
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT @Value AS Value", [Parameter("value", GenericReportParameterType.String, new string('x', 4001))]));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT @Value AS Value", [Parameter("value", GenericReportParameterType.Int32, "bad")]));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT @Value AS Value", [Parameter("value", GenericReportParameterType.Date, "01/11/2026")]));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT @Value AS Value", [Parameter("value", GenericReportParameterType.String, "a"), Parameter("@value", GenericReportParameterType.String, "b")]));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT 1 AS Value", Enumerable.Range(0, 101).Select(i => Parameter("P" + i, GenericReportParameterType.Int32, i)).ToArray()));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT 1 AS Value, 2 AS value"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT 1 + 1"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT " + string.Join(",", Enumerable.Range(0, 129).Select(i => $"1 AS C{i}"))));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT d.XmlValue FROM public.Documents d"));
        Assert.ThrowsAsync<ValidationException>(() => QueryAsync("SELECT 1 AS Value", maxRows: options.MaxRows + 1));
    }

    [Test]
    public async Task RowAndByteLimitsReturnWholeRowsAndTruncationFlag()
    {
        var exact = await QueryAsync("SELECT c.Id FROM public.Customers c ORDER BY c.Id", maxRows: 3);
        var limited = await QueryAsync("SELECT c.Id FROM public.Customers c ORDER BY c.Id", maxRows: 2);
        var defaults = await QueryAsync("SELECT n.Id FROM public.Numbers n ORDER BY n.Id");
        Assert.That(exact.IsTruncated, Is.False);
        Assert.That(limited.ReturnedRowCount, Is.EqualTo(2));
        Assert.That(limited.IsTruncated, Is.True);
        Assert.That(defaults.ReturnedRowCount, Is.EqualTo(200));
        Assert.That(defaults.IsTruncated, Is.True);
        var smallDefault = await QueryAsync("SELECT c.Id FROM public.Customers c", limits: new GenericReportOptions { MaxRows = 2 });
        Assert.That(smallDefault.ReturnedRowCount, Is.EqualTo(2));
        Assert.That(smallDefault.IsTruncated, Is.True);
        var tiny = new GenericReportOptions { MaxResultBytes = 1024 };
        foreach (var column in new[] { "textvalue", "binaryvalue" })
        {
            var large = await QueryAsync($"SELECT d.{column} FROM public.Documents d", limits: tiny);
            Assert.That(large.IsTruncated, Is.True);
            Assert.That(large.Rows, Is.Empty);
            Assert.That(JsonSerializer.SerializeToUtf8Bytes(large).Length, Is.LessThanOrEqualTo(tiny.MaxResultBytes));
        }
        var xml = await QueryAsync("SELECT CAST(d.XmlValue AS text) AS XmlText FROM public.Documents d");
        Assert.That(xml.Rows[0]["xmltext"], Is.EqualTo("<value>ok</value>"));
    }

    [Test]
    public async Task SqlExecutionHonorsTotalTimeoutAndRequestCancellation()
    {
        const string expensive = "SELECT SUM(CAST(a.Id AS bigint) + b.Id + c.Id) AS Total FROM public.Numbers a CROSS JOIN public.Numbers b CROSS JOIN public.Numbers c";
        var clock = Stopwatch.StartNew();
        var timeout = Assert.ThrowsAsync<ValidationException>(() => QueryAsync(expensive, limits: new GenericReportOptions { TimeoutSeconds = 1 }));
        Assert.That(timeout!.Message, Does.Contain("süre sınırını"));
        Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(8)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        try
        {
            await QueryAsync(expensive, ct: cancellation.Token);
            Assert.Fail("Query should have been cancelled.");
        }
        catch (OperationCanceledException) { Assert.That(cancellation.IsCancellationRequested, Is.True); }
    }

    [Test]
    public async Task HttpAndMcpUseTheSameQueryAndExistingAuthorization()
    {
        const string serverUrl = "https://localhost:7187";
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development", ApplicationName = typeof(ReportController).Assembly.FullName
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ReadConnection"] = settings.ReadConnection,
            ["ConnectionStrings:WriteConnection"] = settings.WriteConnection,
            ["Jwt:Issuer"] = "GenericTests", ["Jwt:Audience"] = "GenericTests.Rest",
            ["Jwt:SigningKeyBase64"] = Convert.ToBase64String(key.Key), ["OAuth:ServerUrl"] = serverUrl
        });
        builder.Services.AddControllers().AddApplicationPart(typeof(ReportController).Assembly);
        builder.Services.AddUluBilgeServices(builder.Configuration);
        builder.Services.AddSingleton<IDatabaseSchemaProvider>(provider);
        builder.Services.AddSingleton(options);
        builder.Services.AddHostedService<DatabaseSchemaHostedService>();
        builder.Services.AddApiAuthentication(builder.Configuration, builder.Environment);
        builder.Services.AddMcpOAuth(builder.Configuration, builder.Environment);
        builder.Services.AddMcpServer().WithHttpTransport().WithToolsFromAssembly(typeof(GenericReportTool).Assembly);
        await using var app = builder.Build();
        app.UseRouting();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapMcpOAuth();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri(serverUrl);
        var arguments = new
        {
            sql = "SELECT c.Country AS Country FROM public.CustomerView c WHERE c.Country = @Country",
            sVersion = provider.Snapshot.Version,
            parameters = new[] { new { name = "country", type = "String", value = "Germany" } }, maxRows = 100
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(false, "Report"));
        using var httpResponse = await client.PostAsJsonAsync("/v1/Report/GetGenericReport", arguments);
        Assert.That(httpResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var httpData = (await httpResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
        Assert.That(httpData.GetProperty("rows")[0].GetProperty("country").GetString(), Is.EqualTo("Germany"));
        Assert.That(httpData.GetProperty("sVersion").GetString(), Is.EqualTo(provider.Snapshot.Version));
        using var get = await client.GetAsync("/v1/Report/GetGenericReport");
        Assert.That(get.StatusCode, Is.EqualTo(HttpStatusCode.MethodNotAllowed));
#if !DEBUG
        client.DefaultRequestHeaders.Authorization = null;
        using var anonymous = await client.PostAsJsonAsync("/v1/Report/GetGenericReport", arguments);
        Assert.That(anonymous.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(false, "Region"));
        using var forbidden = await client.PostAsJsonAsync("/v1/Report/GetGenericReport", arguments);
        Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
#endif
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(true, "Report"));
        var schemaCall = await McpAsync("tools/call", new { name = "get_database_schema", arguments = new { } });
        var schemaData = schemaCall.GetProperty("result").GetProperty("structuredContent").GetProperty("data");
        Assert.That(schemaData.GetProperty("schema").GetProperty("version").GetString(), Is.EqualTo(provider.Snapshot.Version));
        Assert.That(schemaData.GetProperty("maxRows").GetInt32(), Is.EqualTo(options.MaxRows));
        Assert.That(schemaData.GetProperty("schema").GetProperty("tables").EnumerateArray()
            .Single(table => table.GetProperty("tableName").GetString() == "customerview").GetProperty("tableOrViewType").GetInt32(), Is.EqualTo(2));
        var reportCall = await McpAsync("tools/call", new { name = "get_generic_report", arguments });
        var reportData = reportCall.GetProperty("result").GetProperty("structuredContent").GetProperty("data");
        Assert.That(reportData.GetRawText(), Is.EqualTo(httpData.GetRawText()));
        var stale = await McpAsync("tools/call", new { name = "get_generic_report", arguments = new { sql = "SELECT 1 AS Value", sVersion = new string('0', 64) } });
        Assert.That(stale.GetProperty("result").GetProperty("isError").GetBoolean(), Is.True);
        foreach (var token in new[] { Token(true, "None"), Token(true, "Report", "offline_access"), Token(false, "Report") })
        {
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            using var denied = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
            Assert.That(denied.StatusCode, Is.AnyOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden));
        }

        string Token(bool mcp, string role, string scope = "mcp:tools") => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = mcp ? serverUrl + "/" : "GenericTests", Audience = mcp ? serverUrl + "/mcp" : "GenericTests.Rest",
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            IssuedAt = DateTime.UtcNow, NotBefore = DateTime.UtcNow, Expires = DateTime.UtcNow.AddMinutes(5),
            Claims = new Dictionary<string, object> { [JwtOptions.RoleClaimType] = role, ["scope"] = scope, ["sub"] = "1" }
        });

        async Task<JsonElement> McpAsync(string method, object parameters)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters })
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            using var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), body);
            var json = body.StartsWith("event:", StringComparison.Ordinal) || body.StartsWith("data:", StringComparison.Ordinal)
                ? string.Join("\n", body.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)).Select(line => line[5..].Trim())) : body;
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
    }

    private async Task<GetGenericReportAsync.Result> QueryAsync(string sql, IReadOnlyList<GenericReportParameter>? parameters = null,
        int? maxRows = null, string? version = null, GenericReportOptions? limits = null, CancellationToken ct = default)
    {
        var configuration = limits ?? options;
        var work = new UnitOfWork(settings, NullLogger<UnitOfWork>.Instance);
        var repository = new GenericReportRepository(work, provider, new GenericReportSqlValidator(), configuration);
        var handler = new QueryHandlerDecorator<GetGenericReportAsync.Query, GetGenericReportAsync.Result>(new GetGenericReportAsync.Handler(repository, configuration), work);
        return await handler.HandleAsync(new() { Sql = sql, SVersion = version ?? provider.Snapshot.Version, Parameters = parameters ?? [], MaxRows = maxRows }, ct);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(settings.ReadConnection);
        await connection.OpenAsync();
        await connection.ExecuteAsync(sql);
    }

    private static GenericReportParameter Parameter(string name, GenericReportParameterType type, object? value) =>
        new() { Name = name, Type = type, Value = JsonSerializer.SerializeToElement(value) };

    private void ValidateDatabaseName()
    {
        if (!Regex.IsMatch(databaseName, "^ulubilge_generic_tests_[a-f0-9]{32}$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Unexpected test database name.");
    }
}
