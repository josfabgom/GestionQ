using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Web.Services;

namespace GestionQ.Web.Controllers;

[Authorize]
public class HomeController(ApplicationDbContext context, IBranchContextService branchContext) : Controller
{
    public async Task<IActionResult> Index()
    {
        var currentBranch = await branchContext.GetCurrentBranchAsync();
        var accessibleBranches = await branchContext.GetAccessibleBranchesAsync();
        var accessibleIds = accessibleBranches.Select(b => b.Id).ToList();

        var today = DateTime.Today;
        var startOfMonth = new DateTime(today.Year, today.Month, 1);

        var salesQuery = context.Sales.Where(s => !s.IsCancelled);
        var bpQuery = context.BranchProducts.Where(bp => bp.Product != null && !bp.Product.IsDepartment);
        var cashQuery = context.CentralCashMovements.AsQueryable();

        if (currentBranch != null)
        {
            salesQuery = salesQuery.Where(s => s.BranchId == currentBranch.Id);
            bpQuery = bpQuery.Where(bp => bp.BranchId == currentBranch.Id);
            cashQuery = cashQuery.Where(m => m.BranchId == currentBranch.Id);
        }
        else if (accessibleIds.Count > 0)
        {
            salesQuery = salesQuery.Where(s => s.BranchId == null || accessibleIds.Contains(s.BranchId.Value));
            bpQuery = bpQuery.Where(bp => accessibleIds.Contains(bp.BranchId));
            cashQuery = cashQuery.Where(m => m.BranchId == null || accessibleIds.Contains(m.BranchId.Value));
        }

        ViewBag.SalesToday = await salesQuery.Where(s => s.Date >= today).SumAsync(s => (decimal?)s.TotalAmount) ?? 0m;
        ViewBag.SalesMonth = await salesQuery.Where(s => s.Date >= startOfMonth).SumAsync(s => (decimal?)s.TotalAmount) ?? 0m;
        ViewBag.TotalClients = await context.Customers.CountAsync();
        ViewBag.TotalStockValue = await bpQuery.SumAsync(bp => (decimal?)(bp.Price * bp.Stock)) ?? 0m;
        ViewBag.CentralCashBalance =
            (await cashQuery.Where(m => m.Type == "Ingreso").SumAsync(m => (decimal?)m.Amount) ?? 0m)
            - (await cashQuery.Where(m => m.Type == "Egreso").SumAsync(m => (decimal?)m.Amount) ?? 0m);
        ViewBag.CurrentBranch = currentBranch;

        // Comparativo por sucursal cuando estamos en Vista Global
        var branchComparison = new List<BranchSummaryRow>();
        if (currentBranch == null && accessibleBranches.Count > 0)
        {
            var salesTodayMap = await context.Sales
                .Where(s => !s.IsCancelled && s.Date >= today && s.BranchId != null)
                .GroupBy(s => s.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Total = g.Sum(x => x.TotalAmount), Count = g.Count() })
                .ToDictionaryAsync(x => x.BranchId);

            var salesMonthMap = await context.Sales
                .Where(s => !s.IsCancelled && s.Date >= startOfMonth && s.BranchId != null)
                .GroupBy(s => s.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Total = g.Sum(x => x.TotalAmount) })
                .ToDictionaryAsync(x => x.BranchId, x => x.Total);

            var openRegMap = await context.CashRegisters
                .Where(c => c.ClosingDate == null && c.BranchId != null)
                .GroupBy(c => c.BranchId!.Value)
                .Select(g => new { BranchId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.BranchId, x => x.Count);

            var stockValMap = await context.BranchProducts
                .Where(bp => bp.Product != null && !bp.Product.IsDepartment)
                .GroupBy(bp => bp.BranchId)
                .Select(g => new { BranchId = g.Key, Val = g.Sum(x => x.Stock * x.Price) })
                .ToDictionaryAsync(x => x.BranchId, x => x.Val);

            var cashBalRaw = await context.CentralCashMovements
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

                branchComparison.Add(new BranchSummaryRow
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

        ViewBag.BranchComparison = branchComparison;
        return View();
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
