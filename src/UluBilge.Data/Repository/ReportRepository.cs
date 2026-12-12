using Dapper;
using System.Data;
using UluBilge.Core.Models;
using UluBilge.Data.Abstract;

namespace UluBilge.Data.Repository
{
    public sealed class ReportRepository(IUnitOfWork unitOfWork) : IReportRepository
    {
        /// <summary>
        /// Northwind siparişlerinden ürün bazında satış raporu oluşturur ve indirim sonrası net satış tutarı en yüksek ürünleri listeler. Her ürün için ürün numarası ve adı, toplam satılan adet, sipariş sayısı ve net satış tutarı döndürülür.
        /// </summary>
        /// <remarks>
        /// Net satış, sipariş detaylarındaki UnitPrice × Quantity × (1 - Discount) tutarlarının toplamıdır ve iki ondalığa yuvarlanır; kargo bedeli dahil değildir. Sonuçlar net satış tutarına göre azalan, eşit tutarlarda ürün numarasına göre artan sırada döner. Satışı olmayan ürünler rapora dahil edilmez.
        /// </remarks>
        /// <param name="year">Sipariş tarihine (Orders.OrderDate) göre filtrelenecek yıl (1753–9999). Null ise tüm yıllar alınır.</param>
        /// <param name="topCount">Döndürülecek en fazla ürün sayısı (1–100). Query handler, değer gönderilmezse veya null ise 10 iletir.</param>
        /// <returns>Ürün satış özetleri; eşleşen satış yoksa boş liste.</returns>
        public async Task<IReadOnlyList<ProductSalesReportItem>> GetProductSalesAsync(int? year, int topCount, CancellationToken ct = default)
        { 
            const string sql = @"
            SELECT
                p.ProductID AS ProductId,
                p.ProductName,
                CAST(SUM(CAST(od.Quantity AS bigint)) AS bigint) AS TotalQuantity,
                CAST(COUNT(*) AS integer) AS OrderCount,
                CAST(SUM(CAST(od.UnitPrice AS decimal(19, 4)) * od.Quantity
                    * (1 - CAST(od.Discount AS decimal(9, 6)))) AS decimal(19, 2)) AS NetSales
            FROM public.order_details od
            INNER JOIN public.Orders o ON o.OrderID = od.OrderID
            INNER JOIN public.Products p ON p.ProductID = od.ProductID
            WHERE (CAST(@StartDate AS timestamp) IS NULL OR o.OrderDate >= @StartDate)
                AND (CAST(@EndDate AS timestamp) IS NULL OR o.OrderDate < @EndDate)
            GROUP BY p.ProductID, p.ProductName
            ORDER BY NetSales DESC, p.ProductID LIMIT @TopCount;";

            var parameters = CreateSalesParameters(year, topCount);

            var data = await unitOfWork.Connection.QueryAsync<ProductSalesReportItem>(new CommandDefinition(sql, parameters, unitOfWork.Transaction, cancellationToken: ct));
            return data.AsList();
        }

        /// <summary>
        /// Sipariş tarihine göre müşteri bazında satışları toplar ve net satış tutarı en yüksek müşterileri listeler.
        /// </summary>
        /// <remarks>
        /// İndirim sonrası net satışa kargo dahil değildir. Siparişler bir kez sayılır; satışı olmayan müşteriler dahil edilmez.
        /// Eşit net satış tutarlarında müşteri numarasına göre artan sıralanır. Yıl null ise tüm yıllar alınır.
        /// </remarks>
        public async Task<IReadOnlyList<CustomerSalesReportItem>> GetCustomerSalesAsync(int? year, int topCount, CancellationToken ct = default)
        {
            const string sql = @"
            SELECT
                c.CustomerID AS CustomerId,
                c.CompanyName,
                CAST(SUM(CAST(od.Quantity AS bigint)) AS bigint) AS TotalQuantity,
                CAST(COUNT(DISTINCT o.OrderID) AS integer) AS OrderCount,
                CAST(SUM(CAST(od.UnitPrice AS decimal(19, 4)) * od.Quantity
                    * (1 - CAST(od.Discount AS decimal(9, 6)))) AS decimal(19, 2)) AS NetSales
            FROM public.order_details od
            INNER JOIN public.Orders o ON o.OrderID = od.OrderID
            INNER JOIN public.Customers c ON c.CustomerID = o.CustomerID
            WHERE (CAST(@StartDate AS timestamp) IS NULL OR o.OrderDate >= @StartDate)
                AND (CAST(@EndDate AS timestamp) IS NULL OR o.OrderDate < @EndDate)
            GROUP BY c.CustomerID, c.CompanyName
            ORDER BY NetSales DESC, c.CustomerID LIMIT @TopCount;";

            var parameters = CreateSalesParameters(year, topCount);

            var data = await unitOfWork.Connection.QueryAsync<CustomerSalesReportItem>(new CommandDefinition(sql, parameters, unitOfWork.Transaction, cancellationToken: ct));
            return data.AsList();
        }

        /// <summary>
        /// Sipariş tarihine göre çalışan bazında satışları toplar ve net satış tutarı en yüksek çalışanları listeler.
        /// </summary>
        /// <remarks>
        /// İndirim sonrası net satışa kargo dahil değildir. Siparişler bir kez sayılır; satışı olmayan çalışanlar dahil edilmez.
        /// Eşit net satış tutarlarında çalışan numarasına göre artan sıralanır. Yıl null ise tüm yıllar alınır.
        /// </remarks>
        public async Task<IReadOnlyList<EmployeeSalesReportItem>> GetEmployeeSalesAsync(int? year, int topCount, CancellationToken ct = default)
        {
            const string sql = @"
            SELECT
                e.EmployeeID AS EmployeeId,
                e.FirstName,
                e.LastName,
                CAST(SUM(CAST(od.Quantity AS bigint)) AS bigint) AS TotalQuantity,
                CAST(COUNT(DISTINCT o.OrderID) AS integer) AS OrderCount,
                CAST(SUM(CAST(od.UnitPrice AS decimal(19, 4)) * od.Quantity
                    * (1 - CAST(od.Discount AS decimal(9, 6)))) AS decimal(19, 2)) AS NetSales
            FROM public.order_details od
            INNER JOIN public.Orders o ON o.OrderID = od.OrderID
            INNER JOIN public.Employees e ON e.EmployeeID = o.EmployeeID
            WHERE (CAST(@StartDate AS timestamp) IS NULL OR o.OrderDate >= @StartDate)
                AND (CAST(@EndDate AS timestamp) IS NULL OR o.OrderDate < @EndDate)
            GROUP BY e.EmployeeID, e.FirstName, e.LastName
            ORDER BY NetSales DESC, e.EmployeeID LIMIT @TopCount;";

            var parameters = CreateSalesParameters(year, topCount);

            var data = await unitOfWork.Connection.QueryAsync<EmployeeSalesReportItem>(new CommandDefinition(sql, parameters, unitOfWork.Transaction, cancellationToken: ct));
            return data.AsList();
        }

        private static DynamicParameters CreateSalesParameters(int? year, int topCount)
        {
            var parameters = new DynamicParameters();
            parameters.Add("TopCount", topCount, DbType.Int32);
            // Northwind sipariş tarihleri saat dilimi taşımayan tarihsel değerlerdir.
            parameters.Add("StartDate", year.HasValue ? new DateTime(year.Value, 1, 1) : (DateTime?)null, DbType.DateTime2);
            parameters.Add("EndDate", year.HasValue && year.Value < 9999 ? new DateTime(year.Value + 1, 1, 1) : (DateTime?)null, DbType.DateTime2);
            return parameters;
        }
    }
}
