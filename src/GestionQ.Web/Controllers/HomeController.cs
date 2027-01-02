using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Web.Services;

namespace GestionQ.Web.Controllers;

[Authorize]
public class HomeController(
    ApplicationDbContext context,
    IBranchContextService branchContext,
    IMemoryCache cache) : Controller
{
    public async Task<IActionResult> Index()
    {
        var currentBranch = await branchContext.GetCurrentBranchAsync();
        var accessibleBranches = await branchContext.GetAccessibleBranchesAsync();
        var accessibleIds = accessibleBranches.Select(b => b.Id).ToList();

        string cacheKey = $"dash_v2_{currentBranch?.Id.ToString() ?? "all"}_{string.Join("_", accessibleIds)}";
        var vm = await cache.GetOrCreateAsync(cacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(25);
            return await BuildDashboardDataAsync(currentBranch, accessibleBranches, accessibleIds);
        }) ?? new DashboardData();

        ViewBag.SalesToday = vm.SalesToday;
        ViewBag.TicketsToday = vm.TicketsToday;
        ViewBag.SalesYesterday = vm.SalesYesterday;
        ViewBag.SalesMonth = vm.SalesMonth;
        ViewBag.TicketsMonth = vm.TicketsMonth;
        ViewBag.TotalStockValue = vm.TotalStockValue;
        ViewBag.CentralCashBalance = vm.CentralCashBalance;
        ViewBag.OpenRegistersCount = vm.OpenRegistersCount;
        ViewBag.PendingTransfersCount = vm.PendingTransfersCount;
        ViewBag.PendingArcaCount = vm.PendingArcaCount;
        ViewBag.LowStockCount = vm.LowStockCount;
        ViewBag.DuePayablesWeekAmount = vm.DuePayablesWeekAmount;
        ViewBag.DuePayablesWeekCount = vm.DuePayablesWeekCount;
        ViewBag.TotalReceivableAmount = vm.TotalReceivableAmount;
        ViewBag.DailySalesSeries = vm.DailySalesSeries;
        ViewBag.CurrentBranch = currentBranch;
        ViewBag.BranchComparison = vm.BranchComparison;

        return View();
    }

    private async Task<DashboardData> BuildDashboardDataAsync(
        Branch? currentBranch,
        List<Branch> accessibleBranches,
        List<int> accessibleIds)
    {
        var today = DateTime.Today;
        var yesterday = today.AddDays(-1);
        var startOfMonth = new DateTime(today.Year, today.Month, 1);
        var thirtyDaysAgo = today.AddDays(-29);
        var arcaCutoff = DateTime.Now.AddDays(-5);

        var salesQuery = context.Sales.AsNoTracking().Where(s => !s.IsCancelled);
        var bpQuery = context.BranchProducts.AsNoTracking().Where(bp => bp.Product != null && !bp.Product.IsDepartment && bp.Product.IsActive);
        var cashQuery = context.CentralCashMovements.AsNoTracking().AsQueryable();
        var regQuery = context.CashRegisters.AsNoTracking().Where(c => c.ClosingDate == null);
        var transferQuery = context.StockTransfers.AsNoTracking().Where(t => t.Status == StockTransferStatus.InTransit);

        if (currentBranch != null)
        {
            salesQuery = salesQuery.Where(s => s.BranchId == currentBranch.Id);
            bpQuery = bpQuery.Where(bp => bp.BranchId == currentBranch.Id);
            cashQuery = cashQuery.Where(m => m.BranchId == currentBranch.Id);
            regQuery = regQuery.Where(c => c.BranchId == currentBranch.Id);
            transferQuery = transferQuery.Where(t => t.DestinationBranchId == currentBranch.Id || t.OriginBranchId == currentBranch.Id);
        }
        else if (accessibleIds.Count > 0)
        {
            salesQuery = salesQuery.Where(s => s.BranchId == null || accessibleIds.Contains(s.BranchId.Value));
            bpQuery = bpQuery.Where(bp => accessibleIds.Contains(bp.BranchId));
            cashQuery = cashQuery.Where(m => m.BranchId == null || accessibleIds.Contains(m.BranchId.Value));
            regQuery = regQuery.Where(c => c.BranchId == null || accessibleIds.Contains(c.BranchId.Value));
        }

        // Consolidar ventas de los últimos 30 días + inicio de mes en UNA sola consulta agrupada por día
        var seriesStart = startOfMonth < thirtyDaysAgo ? startOfMonth : thirtyDaysAgo;
        var dailyRaw = await salesQuery
            .Where(s => s.Date >= seriesStart)
            .GroupBy(s => s.Date.Date)
            .Select(g => new { Day = g.Key, Total = g.Sum(x => x.TotalAmount), Count = g.Count() })
            .ToListAsync();

        var todayRow = dailyRaw.FirstOrDefault(x => x.Day == today);
        var yesterdayRow = dailyRaw.FirstOrDefault(x => x.Day == yesterday);
        var monthRows = dailyRaw.Where(x => x.Day >= startOfMonth).ToList();

        var dailyMap = dailyRaw.ToDictionary(x => x.Day);
        var series = new List<DailySalesPoint>();
        for (int i = 0; i < 30; i++)
        {
            var d = thirtyDaysAgo.AddDays(i);
            dailyMap.TryGetValue(d, out var pt);
            series.Add(new DailySalesPoint
            {
                Date = d,
                Label = d.ToString("dd/MM"),
                Total = pt?.Total ?? 0m,
                Tickets = pt?.Count ?? 0
            });
        }

        var cashTotals = await cashQuery
            .GroupBy(m => m.Type)
            .Select(g => new { Type = g.Key, Total = g.Sum(x => x.Amount) })
            .ToListAsync();
        decimal ingTotal = cashTotals.Where(x => x.Type == "Ingreso").Sum(x => x.Total);
        decimal egrTotal = cashTotals.Where(x => x.Type == "Egreso").Sum(x => x.Total);

        var data = new DashboardData
        {
            SalesToday = todayRow?.Total ?? 0m,
            TicketsToday = todayRow?.Count ?? 0,
            SalesYesterday = yesterdayRow?.Total ?? 0m,
            SalesMonth = monthRows.Sum(x => x.Total),
            TicketsMonth = monthRows.Sum(x => x.Count),
            CentralCashBalance = ingTotal - egrTotal,
            TotalStockValue = await bpQuery.SumAsync(bp => (decimal?)(bp.Price * bp.Stock)) ?? 0m,
            LowStockCount = await bpQuery.CountAsync(bp => bp.Stock <= bp.MinimumStock),
            OpenRegistersCount = await regQuery.CountAsync(),
            PendingTransfersCount = await transferQuery.CountAsync(),
            PendingArcaCount = await salesQuery.CountAsync(s =>
                s.RequestElectronicInvoice
                && s.Date >= arcaCutoff
                && (s.ElectronicInvoice == null || (s.ElectronicInvoice.Status != "Approved" && s.ElectronicInvoice.Status != "Aprobado"))),
            DailySalesSeries = series
        };

        // Alertas financieras: Vencimientos de pagos/cheques de la semana + Cuentas a Cobrar
        var weekLimit = today.AddDays(7);
        var purchDueQ = context.Purchases.AsNoTracking()
            .Where(p => p.Status == PurchaseStatus.Received &&
                        p.DocumentType != PurchaseDocumentType.CreditNote &&
                        p.TotalAmount > p.PaidAmount + 0.005m &&
                        p.DueDate != null && p.DueDate <= weekLimit);
        var checksDueQ = context.PaymentReceiptLines.AsNoTracking()
            .Where(l => l.CheckStatus == CheckClearingStatus.Pending &&
                        l.PaymentReceipt != null && l.PaymentReceipt.Status == PaymentReceiptStatus.Active &&
                        l.CheckDueDate != null && l.CheckDueDate <= weekLimit);
        if (currentBranch != null)
        {
            purchDueQ = purchDueQ.Where(p => p.BranchId == currentBranch.Id);
            checksDueQ = checksDueQ.Where(l => l.PaymentReceipt!.BranchId == currentBranch.Id);
        }
        var purchDueList = await purchDueQ.Select(p => p.TotalAmount - p.PaidAmount).ToListAsync();
        var checksDueList = await checksDueQ.Select(l => l.Amount).ToListAsync();
        data.DuePayablesWeekAmount = Math.Round(purchDueList.Sum() + checksDueList.Sum(), 2);
        data.DuePayablesWeekCount = purchDueList.Count + checksDueList.Count;
        data.TotalReceivableAmount = Math.Round(await context.Customers.AsNoTracking()
            .Where(c => c.Balance < -0.005m)
            .SumAsync(c => (decimal?)(-c.Balance)) ?? 0m, 2);

        // Comparativo por sucursal en Vista Global
        if (currentBranch == null && accessibleBranches.Count > 1)
        {
            var salesTodayMap = await context.Sales.AsNoTracking()
                .Where(s => !s.IsCancelled && s.Date >= today && s.BranchId != null)
                .GroupBy(s => s.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Total = g.Sum(x => x.TotalAmount), Count = g.Count() })
                .ToDictionaryAsync(x => x.BranchId);

            var salesMonthMap = await context.Sales.AsNoTracking()
                .Where(s => !s.IsCancelled && s.Date >= startOfMonth && s.BranchId != null)
                .GroupBy(s => s.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Total = g.Sum(x => x.TotalAmount) })
                .ToDictionaryAsync(x => x.BranchId, x => x.Total);

            var openRegMap = await context.CashRegisters.AsNoTracking()
                .Where(c => c.ClosingDate == null && c.BranchId != null)
                .GroupBy(c => c.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.BranchId, x => x.Count);

            var stockValMap = await context.BranchProducts.AsNoTracking()
                .Where(bp => bp.Product != null && !bp.Product.IsDepartment)
                .GroupBy(bp => bp.BranchId)
                .Select(g => new { BranchId = g.Key, Val = g.Sum(x => x.Stock * x.Price) })
                .ToDictionaryAsync(x => x.BranchId, x => x.Val);

            var cashBalRaw = await context.CentralCashMovements.AsNoTracking()
                .Where(m => m.BranchId != null)
                .GroupBy(m => new { BranchId = m.BranchId!.Value, m.Type })
                .Select(g => new { g.Key.BranchId, g.Key.Type, Total = g.Sum(x => x.Amount) })
                .ToListAsync();

            foreach (var br in accessibleBranches)
            {
                salesTodayMap.TryGetValue(br.Id, out var st);
                salesMonthMap.TryGetValue(br.Id, out var sm);
                openRegMap.TryGetValue(br.Id, out var oc);
                stockValMap.TryGetValue(br.Id, out var sv);
                decimal ing = cashBalRaw.Where(x => x.BranchId == br.Id && x.Type == "Ingreso").Sum(x => x.Total);
                decimal egr = cashBalRaw.Where(x => x.BranchId == br.Id && x.Type == "Egreso").Sum(x => x.Total);

                data.BranchComparison.Add(new BranchSummaryRow
                {
                    Branch = br,
                    SalesToday = st?.Total ?? 0m,
                    TicketsToday = st?.Count ?? 0,
                    SalesMonth = sm,
                    OpenRegisters = oc,
                    StockValued = sv,
                    CentralCashBalance = ing - egr
                });
            }
        }

        return data;
    }

    public class DashboardData
    {
        public decimal SalesToday { get; set; }
        public int TicketsToday { get; set; }
        public decimal SalesYesterday { get; set; }
        public decimal SalesMonth { get; set; }
        public int TicketsMonth { get; set; }
        public decimal CentralCashBalance { get; set; }
        public decimal TotalStockValue { get; set; }
        public int OpenRegistersCount { get; set; }
        public int PendingTransfersCount { get; set; }
        public int PendingArcaCount { get; set; }
        public int LowStockCount { get; set; }
        public decimal DuePayablesWeekAmount { get; set; }
        public int DuePayablesWeekCount { get; set; }
        public decimal TotalReceivableAmount { get; set; }
        public List<DailySalesPoint> DailySalesSeries { get; set; } = new();
        public List<BranchSummaryRow> BranchComparison { get; set; } = new();
    }

    public class DailySalesPoint
    {
        public DateTime Date { get; set; }
        public string Label { get; set; } = string.Empty;
        public decimal Total { get; set; }
        public int Tickets { get; set; }
    }

    public class BranchSummaryRow
    {
        public Branch Branch { get; set; } = null!;
        public decimal SalesToday { get; set; }
        public int TicketsToday { get; set; }
        public decimal SalesMonth { get; set; }
        public int OpenRegisters { get; set; }
        public decimal StockValued { get; set; }
        public decimal CentralCashBalance { get; set; }
    }
}
