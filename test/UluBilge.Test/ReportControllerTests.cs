using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using UluBilge.App.Cqrs;
using UluBilge.App.Queries.ReportHandler;
using UluBilge.Core.Enums;
using UluBilge.Data.Database;
using UluBilge.Data.Repository;

namespace UluBilge.Test;

// Sales endpoints are disabled; exercise their existing handlers and PostgreSQL repository directly.
[TestFixture, NonParallelizable]
public sealed class ReportRepositoryIntegrationTests
{
    private readonly string databaseName = "ulubilge_sales_tests_" + Guid.NewGuid().ToString("N");
    private string adminConnectionString = null!;
    private DatabaseConnectionSettings settings = null!;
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

        var builder = new NpgsqlConnectionStringBuilder(configuredConnection) { Pooling = false, Database = "postgres" };
        adminConnectionString = builder.ConnectionString;
        ValidateDatabaseName();
        await using (var admin = new NpgsqlConnection(adminConnectionString))
        {
            await admin.OpenAsync();
            await admin.ExecuteAsync($"CREATE DATABASE \"{databaseName}\" ENCODING 'UTF8'");
            databaseCreated = true;
        }

        builder.Database = databaseName;
        settings = new DatabaseConnectionSettings(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:ReadConnection"] = builder.ConnectionString,
            ["ConnectionStrings:WriteConnection"] = builder.ConnectionString
        }).Build());

        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UluBilge.slnx")))
            directory = directory.Parent;
        if (directory is null)
            throw new DirectoryNotFoundException("UluBilge repository root was not found.");
        var script = await File.ReadAllTextAsync(Path.Combine(directory.FullName, "src", "UluBilge.Migration", "Migrations", "20261029T1700_MasterScript.sql"));
        await using var connection = new NpgsqlConnection(settings.WriteConnection);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await connection.ExecuteAsync(new CommandDefinition(script, transaction: transaction, commandTimeout: 120));
        await transaction.CommitAsync();
    }

    [OneTimeTearDown]
    public async Task DropDatabase()
    {
        if (!databaseCreated) return;
        ValidateDatabaseName();
        await using var admin = new NpgsqlConnection(adminConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"DROP DATABASE \"{databaseName}\" WITH (FORCE)");
    }

    [Test]
    public async Task NorthwindSchemaIncludesAllSeededTablesAndViews()
    {
        using var provider = new DatabaseSchemaProvider(settings, new GenericReportOptions());
        await provider.InitializeAsync();
        Assert.That(provider.Snapshot.Tables.Count(table => table.TableOrViewType == TableOrViewEnum.Table), Is.EqualTo(13));
        Assert.That(provider.Snapshot.Tables.Where(table => table.TableOrViewType == TableOrViewEnum.View).Select(table => table.TableName),
            Is.EquivalentTo(new[]
            {
                "customer_and_suppliers_by_city", "alphabetical_list_of_products", "current_product_list", "orders_qry",
                "products_above_average_price", "products_by_category", "quarterly_orders", "invoices",
                "order_details_extended", "order_subtotals", "product_sales_for_1997", "category_sales_for_1997",
                "sales_by_category", "sales_totals_by_amount", "summary_of_sales_by_quarter", "summary_of_sales_by_year"
            }));
    }

    [Test]
    public async Task ProductSales_DefaultLimit_YearFilter_AndEmptyYear()
    {
        var defaults = await ProductSalesAsync();
        var all = await ProductSalesAsync(topCount: 50);
        var year = await ProductSalesAsync(year: 1997, topCount: 100);
        var top = await ProductSalesAsync(year: 1997, topCount: 3);
        var empty = await ProductSalesAsync(year: 1753);

        Assert.Multiple(() =>
        {
            Assert.That(defaults.Data.Select(item => item.ProductId), Is.EqualTo(all.Data.Take(10).Select(item => item.ProductId)));
            Assert.That(year.Data, Is.Not.Empty);
            Assert.That(year.Data.Select(item => item.ProductId), Is.Unique);
            Assert.That(year.Data.Select(item => item.ProductId), Is.EqualTo(year.Data.OrderByDescending(item => item.NetSales).ThenBy(item => item.ProductId).Select(item => item.ProductId)));
            Assert.That(top.Data.Select(item => item.ProductId), Is.EqualTo(year.Data.Take(3).Select(item => item.ProductId)));
            Assert.That(all.Data.First().NetSales, Is.GreaterThanOrEqualTo(year.Data.Max(item => item.NetSales)));
            Assert.That(empty.Data, Is.Empty);
        });
    }

    [Test]
    public async Task CustomerSales_DefaultLimit_YearFilter_AndEmptyYear()
    {
        var defaults = await CustomerSalesAsync();
        var all = await CustomerSalesAsync(topCount: 50);
        var year = await CustomerSalesAsync(year: 1997, topCount: 100);
        var top = await CustomerSalesAsync(year: 1997, topCount: 3);
        var empty = await CustomerSalesAsync(year: 1753);

        Assert.Multiple(() =>
        {
            Assert.That(defaults.Data.Select(item => item.CustomerId), Is.EqualTo(all.Data.Take(10).Select(item => item.CustomerId)));
            Assert.That(year.Data, Is.Not.Empty);
            Assert.That(year.Data.Select(item => item.CustomerId), Is.Unique);
            Assert.That(year.Data.Select(item => item.CustomerId), Is.EqualTo(year.Data.OrderByDescending(item => item.NetSales).ThenBy(item => item.CustomerId, StringComparer.Ordinal).Select(item => item.CustomerId)));
            Assert.That(top.Data.Select(item => item.CustomerId), Is.EqualTo(year.Data.Take(3).Select(item => item.CustomerId)));
            Assert.That(all.Data.First().NetSales, Is.GreaterThanOrEqualTo(year.Data.Max(item => item.NetSales)));
            Assert.That(empty.Data, Is.Empty);
        });
    }

    [Test]
    public async Task EmployeeSales_DefaultLimit_YearFilter_AndEmptyYear()
    {
        var defaults = await EmployeeSalesAsync();
        var all = await EmployeeSalesAsync(topCount: 50);
        var year = await EmployeeSalesAsync(year: 1997, topCount: 100);
        var top = await EmployeeSalesAsync(year: 1997, topCount: 3);
        var empty = await EmployeeSalesAsync(year: 1753);

        Assert.Multiple(() =>
        {
            Assert.That(defaults.Data.Select(item => item.EmployeeId), Is.EqualTo(all.Data.Take(10).Select(item => item.EmployeeId)));
            Assert.That(year.Data, Is.Not.Empty);
            Assert.That(year.Data.Select(item => item.EmployeeId), Is.Unique);
            Assert.That(year.Data.Select(item => item.EmployeeId), Is.EqualTo(year.Data.OrderByDescending(item => item.NetSales).ThenBy(item => item.EmployeeId).Select(item => item.EmployeeId)));
            Assert.That(top.Data.Select(item => item.EmployeeId), Is.EqualTo(year.Data.Take(3).Select(item => item.EmployeeId)));
            Assert.That(all.Data.First().NetSales, Is.GreaterThanOrEqualTo(year.Data.Max(item => item.NetSales)));
            Assert.That(empty.Data, Is.Empty);
        });
    }

    [TestCase("product")]
    [TestCase("customer")]
    [TestCase("employee")]
    public void InvalidFilters_AreRejectedByQueryDecorator(string report)
    {
        (int? Year, int? TopCount)[] filters =
        [
            (1752, null), (DateTime.UtcNow.Year + 1, null), (null, 0),
            (null, 101), (null, 51), (1997, 101)
        ];
        foreach (var (year, topCount) in filters)
        {
            Assert.ThrowsAsync<ValidationException>(() => RunAsync(year, topCount),
                $"{report}: year={year}, topCount={topCount}");
        }

        Task RunAsync(int? year, int? topCount) => report switch
        {
            "product" => ProductSalesAsync(year, topCount),
            "customer" => CustomerSalesAsync(year, topCount),
            "employee" => EmployeeSalesAsync(year, topCount),
            _ => throw new ArgumentOutOfRangeException(nameof(report))
        };
    }

    [Test]
    public async Task SalesTotals_MatchProductReport_AndOrdersAreCountedOnce()
    {
        // Northwind'de 1997 yılının tüm ürün, müşteri ve çalışanları 100 kayıt sınırına sığar.
        var products = await ProductSalesAsync(year: 1997, topCount: 100);
        var customers = await CustomerSalesAsync(year: 1997, topCount: 100);
        var employees = await EmployeeSalesAsync(year: 1997, topCount: 100);

        Assert.Multiple(() =>
        {
            Assert.That(customers.Data.Sum(item => item.TotalQuantity), Is.EqualTo(products.Data.Sum(item => item.TotalQuantity)));
            Assert.That(employees.Data.Sum(item => item.TotalQuantity), Is.EqualTo(products.Data.Sum(item => item.TotalQuantity)));
            // Her grup iki ondalığa yuvarlandığı için toplamlar küçük bir yuvarlama farkı içerebilir.
            Assert.That(customers.Data.Sum(item => item.NetSales), Is.EqualTo(products.Data.Sum(item => item.NetSales)).Within(1m));
            Assert.That(employees.Data.Sum(item => item.NetSales), Is.EqualTo(products.Data.Sum(item => item.NetSales)).Within(1m));
            Assert.That(customers.Data.Sum(item => item.OrderCount), Is.EqualTo(employees.Data.Sum(item => item.OrderCount)));
            Assert.That(customers.Data.Sum(item => item.OrderCount), Is.LessThan(products.Data.Sum(item => item.OrderCount)));
        });
    }

    private Task<GetProductSalesAsync.Result> ProductSalesAsync(int? year = null, int? topCount = null)
    {
        var work = new UnitOfWork(settings, NullLogger<UnitOfWork>.Instance);
        var handler = new GetProductSalesAsync.Handler(new ReportRepository(work));
        return new QueryHandlerDecorator<GetProductSalesAsync.Query, GetProductSalesAsync.Result>(handler, work)
            .HandleAsync(new() { Year = year, TopCount = topCount });
    }

    private Task<GetCustomerSalesAsync.Result> CustomerSalesAsync(int? year = null, int? topCount = null)
    {
        var work = new UnitOfWork(settings, NullLogger<UnitOfWork>.Instance);
        var handler = new GetCustomerSalesAsync.Handler(new ReportRepository(work));
        return new QueryHandlerDecorator<GetCustomerSalesAsync.Query, GetCustomerSalesAsync.Result>(handler, work)
            .HandleAsync(new() { Year = year, TopCount = topCount });
    }

    private Task<GetEmployeeSalesAsync.Result> EmployeeSalesAsync(int? year = null, int? topCount = null)
    {
        var work = new UnitOfWork(settings, NullLogger<UnitOfWork>.Instance);
        var handler = new GetEmployeeSalesAsync.Handler(new ReportRepository(work));
        return new QueryHandlerDecorator<GetEmployeeSalesAsync.Query, GetEmployeeSalesAsync.Result>(handler, work)
            .HandleAsync(new() { Year = year, TopCount = topCount });
    }

    private void ValidateDatabaseName()
    {
        if (!Regex.IsMatch(databaseName, "^ulubilge_sales_tests_[a-f0-9]{32}$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Unexpected test database name.");
    }
}
