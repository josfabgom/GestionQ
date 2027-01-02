using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Services
{
    public interface ICustomerAccountService
    {
        Task<string> GenerateNextReceiptNumberAsync();
        Task<decimal> RecalculateCustomerBalanceAsync(int customerId, bool saveChanges = true);
        Task<List<UnpaidCustomerSaleViewModel>> GetUnpaidSalesAsync(int customerId);
        Task<CustomerAccountDetailsViewModel?> BuildCustomerAccountDetailsAsync(int customerId, DateTime? fromDate, DateTime? toDate);
        Task<AccountsReceivableDashboardViewModel> BuildAccountsReceivableDashboardAsync(int? branchId);
    }

    public class CustomerAccountService : ICustomerAccountService
    {
        private readonly ApplicationDbContext _context;

        public CustomerAccountService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<string> GenerateNextReceiptNumberAsync()
        {
            var last = await _context.CustomerPaymentReceipts
                .AsNoTracking()
                .OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.ReceiptNumber })
                .FirstOrDefaultAsync();

            int nextNum = (last?.Id ?? 0) + 1;
            if (last != null && !string.IsNullOrWhiteSpace(last.ReceiptNumber) && last.ReceiptNumber.StartsWith("RC-"))
            {
                if (int.TryParse(last.ReceiptNumber.Substring(3), out int parsed) && parsed >= nextNum)
                {
                    nextNum = parsed + 1;
                }
            }
            return $"RC-{nextNum:D6}";
        }

        private static decimal GetSaleCreditPortion(Sale sale)
        {
            decimal paidNonCtaCte = sale.Payments
                .Where(p => p.PaymentMethod == null ||
                            (!p.PaymentMethod.Name.Contains("Cuenta Corriente", StringComparison.OrdinalIgnoreCase) &&
                             !p.PaymentMethod.Name.Contains("Cta. Cte", StringComparison.OrdinalIgnoreCase) &&
                             !p.PaymentMethod.Name.Contains("Cta Cte", StringComparison.OrdinalIgnoreCase)))
                .Sum(p => p.Amount);

            decimal credit = Math.Round(sale.TotalAmount - paidNonCtaCte, 2);
            return credit > 0.005m ? credit : 0m;
        }

        public async Task<decimal> RecalculateCustomerBalanceAsync(int customerId, bool saveChanges = true)
        {
            var customer = await _context.Customers
                .Include(c => c.LinkedSupplier)
                .FirstOrDefaultAsync(c => c.Id == customerId);
            if (customer == null) return 0m;

            var sales = await _context.Sales
                .AsNoTracking()
                .Include(s => s.Payments)
                    .ThenInclude(p => p.PaymentMethod)
                .Where(s => s.CustomerId == customerId && !s.IsCancelled)
                .ToListAsync();

            decimal debitsFromSales = sales.Sum(GetSaleCreditPortion);

            decimal creditsFromReceipts = await _context.CustomerPaymentReceipts
                .AsNoTracking()
                .Where(r => r.CustomerId == customerId && r.Status == CustomerPaymentReceiptStatus.Active)
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;

            decimal creditsFromCompensations = 0m;
            if (customer.LinkedSupplier != null)
            {
                creditsFromCompensations = await _context.PaymentReceipts
                    .AsNoTracking()
                    .Include(r => r.PaymentMethod)
                    .Where(r => r.SupplierId == customer.LinkedSupplier.Id &&
                                r.Status == PaymentReceiptStatus.Active &&
                                r.PaymentMethod != null &&
                                r.PaymentMethod.Name.ToLower().Contains("compensaci"))
                    .SumAsync(r => (decimal?)r.Amount) ?? 0m;
            }

            var adjustments = await _context.CustomerAccountAdjustments
                .AsNoTracking()
                .Where(a => a.CustomerId == customerId)
                .Select(a => new { a.Type, a.Amount })
                .ToListAsync();

            decimal debitsFromAdj = adjustments
                .Where(a => a.Type == CustomerAdjustmentType.InitialDebt || a.Type == CustomerAdjustmentType.Debit)
                .Sum(a => a.Amount);

            decimal creditsFromAdj = adjustments
                .Where(a => a.Type == CustomerAdjustmentType.Credit)
                .Sum(a => a.Amount);

            // Convención GestionQ: Balance < 0 => cliente NOS DEBE; Balance > 0 => saldo a favor del cliente
            decimal newBalance = Math.Round(
                (creditsFromReceipts + creditsFromCompensations + creditsFromAdj) - (debitsFromSales + debitsFromAdj),
                2);

            customer.Balance = newBalance;
            if (saveChanges)
            {
                await _context.SaveChangesAsync();
            }

            return newBalance;
        }

        public async Task<List<UnpaidCustomerSaleViewModel>> GetUnpaidSalesAsync(int customerId)
        {
            var customer = await _context.Customers
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == customerId);
            if (customer == null) return new List<UnpaidCustomerSaleViewModel>();

            int termDays = customer.DefaultPaymentTermDays > 0 ? customer.DefaultPaymentTermDays : 30;

            var sales = await _context.Sales
                .AsNoTracking()
                .Include(s => s.Branch)
                .Include(s => s.PointOfSale)
                .Include(s => s.Payments)
                    .ThenInclude(p => p.PaymentMethod)
                .Where(s => s.CustomerId == customerId && !s.IsCancelled)
                .OrderBy(s => s.Date)
                .ToListAsync();

            var saleIds = sales.Select(s => s.Id).ToList();
            var allocMap = await _context.CustomerPaymentAllocations
                .AsNoTracking()
                .Include(a => a.CustomerPaymentReceipt)
                .Where(a => saleIds.Contains(a.SaleId) &&
                            a.CustomerPaymentReceipt != null &&
                            a.CustomerPaymentReceipt.Status == CustomerPaymentReceiptStatus.Active)
                .GroupBy(a => a.SaleId)
                .Select(g => new { SaleId = g.Key, Applied = g.Sum(x => x.AmountApplied) })
                .ToDictionaryAsync(x => x.SaleId, x => x.Applied);

            var result = new List<UnpaidCustomerSaleViewModel>();
            foreach (var s in sales)
            {
                decimal credit = GetSaleCreditPortion(s);
                if (credit <= 0.005m) continue;

                allocMap.TryGetValue(s.Id, out decimal collected);
                if (credit - collected <= 0.01m) continue;

                result.Add(new UnpaidCustomerSaleViewModel
                {
                    SaleId = s.Id,
                    Date = s.Date,
                    DueDate = s.Date.Date.AddDays(termDays),
                    TicketNumber = s.FormattedTicketNumber,
                    BranchName = s.Branch?.Name,
                    SaleTotal = s.TotalAmount,
                    CreditAmount = credit,
                    CollectedAmount = Math.Round(collected, 2)
                });
            }

            return result;
        }

        public async Task<CustomerAccountDetailsViewModel?> BuildCustomerAccountDetailsAsync(
            int customerId,
            DateTime? fromDate,
            DateTime? toDate)
        {
            var customer = await _context.Customers
                .AsNoTracking()
                .Include(c => c.TaxCondition)
                .Include(c => c.LinkedSupplier)
                .FirstOrDefaultAsync(c => c.Id == customerId);
            if (customer == null) return null;

            int termDays = customer.DefaultPaymentTermDays > 0 ? customer.DefaultPaymentTermDays : 30;

            var sales = await _context.Sales
                .AsNoTracking()
                .Include(s => s.Branch)
                .Include(s => s.PointOfSale)
                .Include(s => s.ElectronicInvoice)
                .Include(s => s.Payments)
                    .ThenInclude(p => p.PaymentMethod)
                .Where(s => s.CustomerId == customerId && !s.IsCancelled)
                .OrderByDescending(s => s.Date)
                .ToListAsync();

            var receipts = await _context.CustomerPaymentReceipts
                .AsNoTracking()
                .Include(r => r.Branch)
                .Include(r => r.PaymentMethod)
                .Include(r => r.User)
                .Include(r => r.Allocations)
                    .ThenInclude(a => a.Sale)
                        .ThenInclude(s => s!.PointOfSale)
                .Where(r => r.CustomerId == customerId)
                .OrderByDescending(r => r.PaymentDate)
                .ThenByDescending(r => r.Id)
                .ToListAsync();

            var adjustments = await _context.CustomerAccountAdjustments
                .AsNoTracking()
                .Include(a => a.Branch)
                .Include(a => a.User)
                .Where(a => a.CustomerId == customerId)
                .OrderByDescending(a => a.Date)
                .ThenByDescending(a => a.Id)
                .ToListAsync();

            var compensations = new List<PaymentReceipt>();
            if (customer.LinkedSupplier != null)
            {
                compensations = await _context.PaymentReceipts
                    .AsNoTracking()
                    .Include(r => r.Branch)
                    .Include(r => r.PaymentMethod)
                    .Where(r => r.SupplierId == customer.LinkedSupplier.Id &&
                                r.Status == PaymentReceiptStatus.Active &&
                                r.PaymentMethod != null &&
                                r.PaymentMethod.Name.ToLower().Contains("compensaci"))
                    .OrderByDescending(r => r.PaymentDate)
                    .ToListAsync();
            }

            var unpaidSales = await GetUnpaidSalesAsync(customerId);
            var unpaidMap = unpaidSales.ToDictionary(u => u.SaleId);

            var allEntries = new List<(DateTime SortDate, int SortOrder, CustomerLedgerRowViewModel Row)>();

            foreach (var s in sales)
            {
                decimal creditPortion = GetSaleCreditPortion(s);
                if (creditPortion <= 0.005m) continue;

                var dueDate = s.Date.Date.AddDays(termDays);
                bool isUnpaid = unpaidMap.TryGetValue(s.Id, out var uSale);
                string docLbl = s.ElectronicInvoice != null && !string.IsNullOrWhiteSpace(s.ElectronicInvoice.FormattedVoucherNumber)
                    ? $"{s.ElectronicInvoice.InvoiceTypeDesc} {s.ElectronicInvoice.FormattedVoucherNumber}"
                    : $"Ticket {s.FormattedTicketNumber}";

                allEntries.Add((
                    s.Date,
                    1,
                    new CustomerLedgerRowViewModel
                    {
                        Date = s.Date,
                        DueDate = dueDate,
                        MovementKind = "Sale",
                        ReferenceId = s.Id,
                        DocumentLabel = docLbl,
                        Description = creditPortion < s.TotalAmount
                            ? $"Venta Cta. Cte. (parcial sobre ${s.TotalAmount:N2})"
                            : "Venta en Cuenta Corriente",
                        BranchCode = s.Branch?.Code,
                        Debit = creditPortion,
                        Credit = 0m,
                        IsOverdue = isUnpaid && uSale!.IsOverdue,
                        StatusBadge = !isUnpaid ? "Cobrada" : (uSale!.CollectedAmount > 0 ? "Parcial" : "Impaga")
                    }));
            }

            foreach (var r in receipts.Where(x => x.Status == CustomerPaymentReceiptStatus.Active))
            {
                var payDate = r.PaymentDate.Year > 2000 ? r.PaymentDate : r.Date;
                string allocText = r.Allocations.Any()
                    ? " · Imputado a: " + string.Join(", ", r.Allocations.Select(a => a.Sale?.FormattedTicketNumber ?? $"#{a.SaleId}"))
                    : " · A cuenta corriente";

                allEntries.Add((
                    payDate,
                    2,
                    new CustomerLedgerRowViewModel
                    {
                        Date = payDate,
                        MovementKind = "Receipt",
                        ReferenceId = r.Id,
                        DocumentLabel = r.ReceiptNumber,
                        Description = $"{r.PaymentMethod?.Name ?? "Cobro"}{allocText}",
                        BranchCode = r.Branch?.Code,
                        Debit = 0m,
                        Credit = r.Amount,
                        StatusBadge = "Cobro"
                    }));
            }

            foreach (var comp in compensations)
            {
                var payDate = comp.PaymentDate.Year > 2000 ? comp.PaymentDate : comp.Date;
                allEntries.Add((
                    payDate,
                    2,
                    new CustomerLedgerRowViewModel
                    {
                        Date = payDate,
                        MovementKind = "Compensation",
                        ReferenceId = comp.Id,
                        DocumentLabel = comp.ReceiptNumber,
                        Description = "Compensación de saldos con Proveedor vinculado",
                        BranchCode = comp.Branch?.Code,
                        Debit = 0m,
                        Credit = comp.Amount,
                        StatusBadge = "Compensación"
                    }));
            }

            foreach (var adj in adjustments)
            {
                bool isCredit = adj.Type == CustomerAdjustmentType.Credit;
                string lbl = adj.Type switch
                {
                    CustomerAdjustmentType.InitialDebt => "SALDO INICIAL",
                    CustomerAdjustmentType.Debit => "AJUSTE DÉBITO",
                    CustomerAdjustmentType.Credit => "AJUSTE CRÉDITO",
                    _ => "AJUSTE"
                };

                allEntries.Add((
                    adj.Date,
                    0,
                    new CustomerLedgerRowViewModel
                    {
                        Date = adj.Date,
                        MovementKind = "Adjustment",
                        ReferenceId = adj.Id,
                        DocumentLabel = lbl,
                        Description = adj.Concept,
                        BranchCode = adj.Branch?.Code,
                        Debit = isCredit ? 0m : adj.Amount,
                        Credit = isCredit ? adj.Amount : 0m,
                        StatusBadge = "Ajuste"
                    }));
            }

            var ordered = allEntries
                .OrderBy(e => e.SortDate.Date)
                .ThenBy(e => e.SortOrder)
                .ThenBy(e => e.Row.ReferenceId)
                .ToList();

            decimal running = 0m;
            decimal openingDebt = 0m;
            var filteredRows = new List<CustomerLedgerRowViewModel>();

            foreach (var entry in ordered)
            {
                if (fromDate.HasValue && entry.SortDate.Date < fromDate.Value.Date)
                {
                    running += entry.Row.Debit - entry.Row.Credit;
                    openingDebt = running;
                    continue;
                }

                if (toDate.HasValue && entry.SortDate.Date > toDate.Value.Date)
                {
                    continue;
                }

                running += entry.Row.Debit - entry.Row.Credit;
                entry.Row.RunningDebt = Math.Round(running, 2);
                filteredRows.Add(entry.Row);
            }

            var today = DateTime.Today;
            var soonLimit = today.AddDays(15);

            // Deuda actual real según Balance (negativo en Customer.Balance = cliente nos debe)
            decimal currentDebt = Math.Round(-customer.Balance, 2);
            decimal overdueAmount = unpaidSales.Where(u => u.IsOverdue).Sum(u => u.PendingAmount);
            decimal dueSoonAmount = unpaidSales.Where(u => !u.IsOverdue && u.DueDate.Date <= soonLimit).Sum(u => u.PendingAmount);

            // Si no hay ventas desglosadas pero tiene saldo deudor histórico, reflejarlo coherentemente
            if (currentDebt > 0 && overdueAmount > currentDebt)
            {
                overdueAmount = currentDebt;
            }

            return new CustomerAccountDetailsViewModel
            {
                Customer = customer,
                FromDate = fromDate,
                ToDate = toDate,
                OpeningDebt = Math.Round(openingDebt, 2),
                CurrentDebt = currentDebt,
                OverdueAmount = Math.Round(overdueAmount, 2),
                DueSoonAmount = Math.Round(dueSoonAmount, 2),
                TotalSalesPeriod = filteredRows.Where(r => r.MovementKind == "Sale").Sum(r => r.Debit),
                TotalCollectedPeriod = filteredRows.Where(r => r.MovementKind == "Receipt" || r.MovementKind == "Compensation").Sum(r => r.Credit),
                UnpaidSalesCount = unpaidSales.Count,
                LedgerRows = filteredRows,
                UnpaidSales = unpaidSales,
                PaymentReceipts = receipts,
                Adjustments = adjustments
            };
        }

        public async Task<AccountsReceivableDashboardViewModel> BuildAccountsReceivableDashboardAsync(int? branchId)
        {
            var today = DateTime.Today;
            var in7Days = today.AddDays(7);
            var in30Days = today.AddDays(30);

            var customers = await _context.Customers
                .AsNoTracking()
                .Include(c => c.LinkedSupplier)
                .Where(c => c.IsActive || c.Balance != 0)
                .ToListAsync();

            var debtorIds = customers.Where(c => c.Balance < -0.005m).Select(c => c.Id).ToList();

            var salesQuery = _context.Sales
                .AsNoTracking()
                .Include(s => s.Customer)
                .Include(s => s.PointOfSale)
                .Include(s => s.Payments)
                    .ThenInclude(p => p.PaymentMethod)
                .Where(s => s.CustomerId != null && !s.IsCancelled && debtorIds.Contains(s.CustomerId.Value));

            if (branchId.HasValue)
            {
                salesQuery = salesQuery.Where(s => s.BranchId == branchId.Value);
            }

            var candidateSales = await salesQuery.OrderBy(s => s.Date).ToListAsync();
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

            var vm = new AccountsReceivableDashboardViewModel
            {
                TotalReceivable = Math.Round(customers.Where(c => c.Balance < 0).Sum(c => -c.Balance), 2),
                TotalCustomerCredits = Math.Round(customers.Where(c => c.Balance > 0).Sum(c => c.Balance), 2)
            };

            var custMap = customers.ToDictionary(c => c.Id);
            var perCustomerOverdue = new Dictionary<int, (decimal Overdue, int UnpaidCount, DateTime? OldestDue)>();

            foreach (var s in candidateSales)
            {
                decimal credit = GetSaleCreditPortion(s);
                if (credit <= 0.005m) continue;

                allocMap.TryGetValue(s.Id, out decimal collected);
                decimal pending = Math.Round(credit - collected, 2);
                if (pending <= 0.01m) continue;

                var cust = custMap[s.CustomerId!.Value];
                int termDays = cust.DefaultPaymentTermDays > 0 ? cust.DefaultPaymentTermDays : 30;
                var dueDate = s.Date.Date.AddDays(termDays);

                if (!perCustomerOverdue.TryGetValue(cust.Id, out var stat))
                {
                    stat = (0m, 0, null);
                }
                stat.UnpaidCount++;
                if (stat.OldestDue == null || dueDate < stat.OldestDue) stat.OldestDue = dueDate;

                if (dueDate < today)
                {
                    int daysLate = (today - dueDate).Days;
                    vm.TotalOverdue += pending;
                    stat.Overdue += pending;

                    if (daysLate <= 30) vm.Aging1To30 += pending;
                    else if (daysLate <= 60) vm.Aging31To60 += pending;
                    else vm.AgingOver60 += pending;

                    vm.OverdueSales.Add(new OverdueCustomerSaleRow
                    {
                        SaleId = s.Id,
                        CustomerId = cust.Id,
                        CustomerName = cust.Name,
                        CustomerPhone = cust.Phone,
                        TicketNumber = s.FormattedTicketNumber,
                        SaleDate = s.Date,
                        DueDate = dueDate,
                        PendingAmount = pending,
                        DaysOverdue = daysLate
                    });
                }
                else
                {
                    vm.AgingCurrent += pending;
                    if (dueDate <= in7Days) vm.DueNext7Days += pending;
                    if (dueDate <= in30Days) vm.DueNext30Days += pending;
                }

                perCustomerOverdue[cust.Id] = stat;
            }

            vm.OverdueSales = vm.OverdueSales.OrderByDescending(x => x.DaysOverdue).ToList();

            vm.TopDebtors = customers
                .Where(c => c.Balance < -0.005m)
                .Select(c =>
                {
                    perCustomerOverdue.TryGetValue(c.Id, out var st);
                    return new CustomerDebtSummaryRow
                    {
                        CustomerId = c.Id,
                        CustomerName = c.Name,
                        InternalCode = c.InternalCode,
                        Cuit = c.Cuit,
                        Phone = c.Phone,
                        Email = c.Email,
                        DebtAmount = Math.Round(-c.Balance, 2),
                        OverdueAmount = Math.Round(st.Overdue, 2),
                        UnpaidSalesCount = st.UnpaidCount,
                        OldestDueDate = st.OldestDue,
                        HasLinkedSupplier = c.LinkedSupplier != null
                    };
                })
                .OrderByDescending(x => x.DebtAmount)
                .ToList();

            return vm;
        }
    }
}
