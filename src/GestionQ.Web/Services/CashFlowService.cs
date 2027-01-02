using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Services
{
    public class CashFlowEventItem
    {
        public DateTime Date { get; set; }
        public string Kind { get; set; } = string.Empty; // "Inflow", "Purchase", "Check"
        public string Label { get; set; } = string.Empty;
        public string Counterparty { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string? Url { get; set; }
        public bool IsOverdue { get; set; }
    }

    public class CashFlowDayRow
    {
        public DateTime Date { get; set; }
        public string Label => Date.ToString("dd/MM");
        public decimal ExpectedInflows { get; set; }
        public decimal PurchaseOutflows { get; set; }
        public decimal CheckOutflows { get; set; }
        public decimal TotalOutflows => Math.Round(PurchaseOutflows + CheckOutflows, 2);
        public decimal NetDay => Math.Round(ExpectedInflows - TotalOutflows, 2);
        public decimal ProjectedBalance { get; set; }
        public List<CashFlowEventItem> Events { get; set; } = new();
    }

    public class CashFlowProjectionViewModel
    {
        public int HorizonDays { get; set; } = 30;
        public decimal OpeningCashBalance { get; set; }
        public decimal TotalExpectedInflows { get; set; }
        public decimal TotalScheduledOutflows { get; set; }
        public decimal EndingProjectedBalance { get; set; }
        public decimal LowestProjectedBalance { get; set; }
        public int NegativeDaysCount { get; set; }
        public decimal OverduePayablesTotal { get; set; }
        public decimal OverdueChecksTotal { get; set; }
        public decimal OverdueReceivablesTotal { get; set; }
        public List<CashFlowDayRow> Days { get; set; } = new();
        public List<CashFlowEventItem> OverdueItems { get; set; } = new();
    }

    public interface ICashFlowService
    {
        Task<CashFlowProjectionViewModel> BuildProjectionAsync(int? branchId, int horizonDays = 30);
    }

    public class CashFlowService : ICashFlowService
    {
        private readonly ApplicationDbContext _context;

        public CashFlowService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<CashFlowProjectionViewModel> BuildProjectionAsync(int? branchId, int horizonDays = 30)
        {
            horizonDays = horizonDays is 7 or 15 or 30 ? horizonDays : 30;
            var today = DateTime.Today;
            var endDate = today.AddDays(horizonDays - 1);

            // 1. Saldo actual Caja Central
            var cashQuery = _context.CentralCashMovements.AsNoTracking().AsQueryable();
            if (branchId.HasValue)
                cashQuery = cashQuery.Where(m => m.BranchId == branchId.Value);

            var cashGroups = await cashQuery
                .GroupBy(m => m.Type)
                .Select(g => new { Type = g.Key, Total = g.Sum(x => x.Amount) })
                .ToListAsync();
            decimal openingCash = Math.Round(
                cashGroups.Where(x => x.Type == "Ingreso").Sum(x => x.Total) -
                cashGroups.Where(x => x.Type == "Egreso").Sum(x => x.Total), 2);

            // 2. Facturas de compra impagas
            var purchQuery = _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                .Where(p => p.Status == PurchaseStatus.Received &&
                            p.DocumentType != PurchaseDocumentType.CreditNote &&
                            p.TotalAmount > p.PaidAmount + 0.005m);
            if (branchId.HasValue)
                purchQuery = purchQuery.Where(p => p.BranchId == branchId.Value);

            var unpaidPurchases = await purchQuery.ToListAsync();

            // 3. Cheques emitidos pendientes de acreditación
            var checkQuery = _context.PaymentReceiptLines
                .AsNoTracking()
                .Include(l => l.PaymentReceipt)
                    .ThenInclude(r => r!.Supplier)
                .Where(l => l.CheckStatus == CheckClearingStatus.Pending &&
                            l.PaymentReceipt != null &&
                            l.PaymentReceipt.Status == PaymentReceiptStatus.Active);
            if (branchId.HasValue)
                checkQuery = checkQuery.Where(l => l.PaymentReceipt!.BranchId == branchId.Value);

            var pendingChecks = await checkQuery.ToListAsync();

            // 4. Cobranzas esperadas de clientes en Cuenta Corriente
            var debtorCusts = await _context.Customers
                .AsNoTracking()
                .Where(c => c.Balance < -0.005m)
                .ToDictionaryAsync(c => c.Id);

            var debtorIds = debtorCusts.Keys.ToList();
            var salesQuery = _context.Sales
                .AsNoTracking()
                .Include(s => s.PointOfSale)
                .Include(s => s.Payments)
                    .ThenInclude(p => p.PaymentMethod)
                .Where(s => s.CustomerId != null && !s.IsCancelled && debtorIds.Contains(s.CustomerId.Value));
            if (branchId.HasValue)
                salesQuery = salesQuery.Where(s => s.BranchId == branchId.Value);

            var candidateSales = await salesQuery.ToListAsync();
            var saleIds = candidateSales.Select(s => s.Id).ToList();
            var allocMap = await _context.CustomerPaymentAllocations
                .AsNoTracking()
                .Include(a => a.CustomerPaymentReceipt)
                .Where(a => saleIds.Contains(a.SaleId) &&
                            a.CustomerPaymentReceipt != null &&
                            a.CustomerPaymentReceipt.Status == CustomerPaymentReceiptStatus.Active)
                .GroupBy(a => a.SaleId)
                .Select(g => new { SaleId = g.Key, Applied = g.Sum(x => x.AmountApplied) })
                .ToDictionaryAsync(x => x.SaleId, x => x.Applied);

            // Inicializar días del horizonte
            var daysMap = new Dictionary<DateTime, CashFlowDayRow>();
            for (int i = 0; i < horizonDays; i++)
            {
                var d = today.AddDays(i);
                daysMap[d] = new CashFlowDayRow { Date = d };
            }

            var vm = new CashFlowProjectionViewModel
            {
                HorizonDays = horizonDays,
                OpeningCashBalance = openingCash
            };

            foreach (var p in unpaidPurchases)
            {
                decimal pending = Math.Round(p.TotalAmount - p.PaidAmount, 2);
                DateTime due = (p.DueDate ?? p.InvoiceDate).Date;
                var ev = new CashFlowEventItem
                {
                    Date = due,
                    Kind = "Purchase",
                    Label = $"Factura {p.VoucherLetter} {p.ReferenceNumber}",
                    Counterparty = p.Supplier?.Name ?? "Proveedor",
                    Amount = pending,
                    Url = $"/Purchases/Details/{p.Id}",
                    IsOverdue = due < today
                };

                if (due < today)
                {
                    vm.OverduePayablesTotal += pending;
                    vm.OverdueItems.Add(ev);
                }
                else if (due <= endDate && daysMap.TryGetValue(due, out var day))
                {
                    day.PurchaseOutflows += pending;
                    day.Events.Add(ev);
                }
            }

            foreach (var ch in pendingChecks)
            {
                DateTime due = (ch.CheckDueDate ?? ch.PaymentReceipt!.PaymentDate).Date;
                var ev = new CashFlowEventItem
                {
                    Date = due,
                    Kind = "Check",
                    Label = $"Cheque #{ch.CheckNumber ?? ch.Id.ToString()} ({ch.CheckBank ?? "Banco"})",
                    Counterparty = ch.PaymentReceipt?.Supplier?.Name ?? "Proveedor",
                    Amount = ch.Amount,
                    Url = $"/Suppliers/AccountsPayable",
                    IsOverdue = due < today
                };

                if (due < today)
                {
                    vm.OverdueChecksTotal += ch.Amount;
                    vm.OverdueItems.Add(ev);
                }
                else if (due <= endDate && daysMap.TryGetValue(due, out var day))
                {
                    day.CheckOutflows += ch.Amount;
                    day.Events.Add(ev);
                }
            }

            foreach (var s in candidateSales)
            {
                decimal paidNonCta = s.Payments
                    .Where(p => p.PaymentMethod == null ||
                                (!p.PaymentMethod.Name.Contains("Cuenta Corriente", StringComparison.OrdinalIgnoreCase) &&
                                 !p.PaymentMethod.Name.Contains("Cta. Cte", StringComparison.OrdinalIgnoreCase)))
                    .Sum(p => p.Amount);
                decimal credit = Math.Round(s.TotalAmount - paidNonCta, 2);
                if (credit <= 0.005m) continue;

                allocMap.TryGetValue(s.Id, out decimal collected);
                decimal pending = Math.Round(credit - collected, 2);
                if (pending <= 0.01m) continue;

                var cust = debtorCusts[s.CustomerId!.Value];
                int termDays = cust.DefaultPaymentTermDays > 0 ? cust.DefaultPaymentTermDays : 30;
                DateTime due = s.Date.Date.AddDays(termDays);

                var ev = new CashFlowEventItem
                {
                    Date = due,
                    Kind = "Inflow",
                    Label = $"Cobro Cta. Cte. {s.FormattedTicketNumber}",
                    Counterparty = cust.Name,
                    Amount = pending,
                    Url = $"/Customers/Details/{cust.Id}",
                    IsOverdue = due < today
                };

                if (due < today)
                {
                    vm.OverdueReceivablesTotal += pending;
                    vm.OverdueItems.Add(ev);
                }
                else if (due <= endDate && daysMap.TryGetValue(due, out var day))
                {
                    day.ExpectedInflows += pending;
                    day.Events.Add(ev);
                }
            }

            // Calcular saldo acumulado proyectado día por día
            decimal running = openingCash;
            decimal lowest = openingCash;
            int negDays = 0;

            foreach (var day in daysMap.Values.OrderBy(d => d.Date))
            {
                running = Math.Round(running + day.NetDay, 2);
                day.ProjectedBalance = running;
                if (running < lowest) lowest = running;
                if (running < 0) negDays++;
                vm.TotalExpectedInflows += day.ExpectedInflows;
                vm.TotalScheduledOutflows += day.TotalOutflows;
                vm.Days.Add(day);
            }

            vm.EndingProjectedBalance = running;
            vm.LowestProjectedBalance = lowest;
            vm.NegativeDaysCount = negDays;
            vm.OverdueItems = vm.OverdueItems.OrderBy(x => x.Date).ToList();

            return vm;
        }
    }
}
