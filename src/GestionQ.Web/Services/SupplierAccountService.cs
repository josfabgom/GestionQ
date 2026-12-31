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
    public interface ISupplierAccountService
    {
        Task<decimal> RecalculateSupplierBalanceAsync(int supplierId, bool saveChanges = true);
        Task<SupplierAccountDetailsViewModel?> BuildSupplierAccountDetailsAsync(int supplierId, DateTime? fromDate, DateTime? toDate);
        Task<AccountsPayableDashboardViewModel> BuildAccountsPayableDashboardAsync(int? branchId);
        Task<string> GenerateNextReceiptNumberAsync();
    }

    public class SupplierAccountService : ISupplierAccountService
    {
        private readonly ApplicationDbContext _context;

        public SupplierAccountService(ApplicationDbContext context)
        {
            _context = context;
        }

        public async Task<decimal> RecalculateSupplierBalanceAsync(int supplierId, bool saveChanges = true)
        {
            var supplier = await _context.Suppliers.FindAsync(supplierId);
            if (supplier == null) return 0m;

            var receivedPurchases = await _context.Purchases
                .AsNoTracking()
                .Where(p => p.SupplierId == supplierId && p.Status == PurchaseStatus.Received)
                .Select(p => new { p.DocumentType, p.TotalAmount })
                .ToListAsync();

            decimal debitsFromPurchases = receivedPurchases
                .Where(p => p.DocumentType != PurchaseDocumentType.CreditNote)
                .Sum(p => p.TotalAmount);

            decimal creditsFromNotes = receivedPurchases
                .Where(p => p.DocumentType == PurchaseDocumentType.CreditNote)
                .Sum(p => p.TotalAmount);

            decimal creditsFromPayments = await _context.PaymentReceipts
                .AsNoTracking()
                .Where(r => r.SupplierId == supplierId && r.Status == PaymentReceiptStatus.Active)
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;

            var adjustments = await _context.SupplierAccountAdjustments
                .AsNoTracking()
                .Where(a => a.SupplierId == supplierId)
                .Select(a => new { a.Type, a.Amount })
                .ToListAsync();

            decimal debitsFromAdjustments = adjustments
                .Where(a => a.Type == SupplierAdjustmentType.InitialBalance || a.Type == SupplierAdjustmentType.Debit)
                .Sum(a => a.Amount);

            decimal creditsFromAdjustments = adjustments
                .Where(a => a.Type == SupplierAdjustmentType.Credit)
                .Sum(a => a.Amount);

            decimal newBalance = Math.Round(
                (debitsFromPurchases + debitsFromAdjustments) - (creditsFromNotes + creditsFromPayments + creditsFromAdjustments),
                2);

            supplier.Balance = newBalance;
            if (saveChanges)
            {
                await _context.SaveChangesAsync();
            }

            return newBalance;
        }

        public async Task<string> GenerateNextReceiptNumberAsync()
        {
            var lastReceipt = await _context.PaymentReceipts
                .AsNoTracking()
                .OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.ReceiptNumber })
                .FirstOrDefaultAsync();

            int nextNum = (lastReceipt?.Id ?? 0) + 1;
            if (lastReceipt != null && !string.IsNullOrWhiteSpace(lastReceipt.ReceiptNumber) && lastReceipt.ReceiptNumber.StartsWith("OP-"))
            {
                if (int.TryParse(lastReceipt.ReceiptNumber.Substring(3), out int parsed) && parsed >= nextNum)
                {
                    nextNum = parsed + 1;
                }
            }

            return $"OP-{nextNum:D6}";
        }

        public async Task<SupplierAccountDetailsViewModel?> BuildSupplierAccountDetailsAsync(
            int supplierId,
            DateTime? fromDate,
            DateTime? toDate)
        {
            var supplier = await _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .Include(s => s.LinkedCustomer)
                .FirstOrDefaultAsync(s => s.Id == supplierId);

            if (supplier == null) return null;

            var purchases = await _context.Purchases
                .AsNoTracking()
                .Include(p => p.Branch)
                .Include(p => p.PaymentAllocations)
                    .ThenInclude(a => a.PaymentReceipt)
                .Where(p => p.SupplierId == supplierId)
                .OrderByDescending(p => p.InvoiceDate)
                .ThenByDescending(p => p.Id)
                .ToListAsync();

            var receipts = await _context.PaymentReceipts
                .AsNoTracking()
                .Include(r => r.Branch)
                .Include(r => r.PaymentMethod)
                .Include(r => r.User)
                .Include(r => r.Lines)
                    .ThenInclude(l => l.PaymentMethod)
                .Include(r => r.Allocations)
                    .ThenInclude(a => a.Purchase)
                .Where(r => r.SupplierId == supplierId)
                .OrderByDescending(r => r.PaymentDate)
                .ThenByDescending(r => r.Id)
                .ToListAsync();

            var adjustments = await _context.SupplierAccountAdjustments
                .AsNoTracking()
                .Include(a => a.Branch)
                .Include(a => a.User)
                .Where(a => a.SupplierId == supplierId)
                .OrderByDescending(a => a.Date)
                .ThenByDescending(a => a.Id)
                .ToListAsync();

            // Construir el mayor cronológico completo
            var allEntries = new List<(DateTime SortDate, int SortOrder, SupplierLedgerRowViewModel Row)>();

            foreach (var p in purchases.Where(x => x.Status == PurchaseStatus.Received))
            {
                bool isCreditNote = p.DocumentType == PurchaseDocumentType.CreditNote;
                var docDate = p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date;
                string compNum = string.IsNullOrWhiteSpace(p.VoucherLetter)
                    ? $"{p.DocumentTypeShortLabel} {p.ReferenceNumber}"
                    : $"{p.DocumentTypeShortLabel} {p.VoucherLetter} {p.ReferenceNumber}";

                allEntries.Add((
                    docDate,
                    1,
                    new SupplierLedgerRowViewModel
                    {
                        Date = docDate,
                        DueDate = p.DueDate,
                        MovementKind = isCreditNote ? "CreditNote" : "Purchase",
                        ReferenceId = p.Id,
                        DocumentLabel = compNum.Trim(),
                        Description = isCreditNote
                            ? (string.IsNullOrWhiteSpace(p.Notes) ? "Nota de Crédito de proveedor" : p.Notes)
                            : (p.AffectsStock ? "Compra de mercadería" : (string.IsNullOrWhiteSpace(p.Notes) ? "Factura de gastos / servicios" : p.Notes)),
                        BranchCode = p.Branch?.Code,
                        Debit = isCreditNote ? 0m : p.TotalAmount,
                        Credit = isCreditNote ? p.TotalAmount : 0m,
                        IsOverdue = p.IsOverdue,
                        StatusBadge = isCreditNote
                            ? "NC Aplicada"
                            : (p.PaymentStatus == PurchasePaymentStatus.Paid ? "Pagada" :
                               p.PaymentStatus == PurchasePaymentStatus.Partial ? "Pago Parcial" : "Impaga")
                    }));
            }

            foreach (var r in receipts.Where(x => x.Status == PaymentReceiptStatus.Active))
            {
                var payDate = r.PaymentDate.Year > 2000 ? r.PaymentDate : r.Date;
                string methodsText = r.Lines.Any()
                    ? string.Join(" + ", r.Lines.Select(l => l.PaymentMethod?.Name ?? "Pago").Distinct())
                    : (r.PaymentMethod?.Name ?? "Pago");

                string allocText = r.Allocations.Any()
                    ? " · Imputada a: " + string.Join(", ", r.Allocations.Select(a => a.Purchase?.ReferenceNumber ?? $"#{a.PurchaseId}"))
                    : (r.UnallocatedAmount > 0 ? " · Anticipo / A cuenta" : "");

                allEntries.Add((
                    payDate,
                    2,
                    new SupplierLedgerRowViewModel
                    {
                        Date = payDate,
                        MovementKind = "Payment",
                        ReferenceId = r.Id,
                        DocumentLabel = r.ReceiptNumber,
                        Description = $"{methodsText}{allocText}",
                        BranchCode = r.Branch?.Code,
                        Debit = 0m,
                        Credit = r.Amount,
                        StatusBadge = "Pago"
                    }));
            }

            foreach (var adj in adjustments)
            {
                bool isCredit = adj.Type == SupplierAdjustmentType.Credit;
                string label = adj.Type switch
                {
                    SupplierAdjustmentType.InitialBalance => "SALDO INICIAL",
                    SupplierAdjustmentType.Debit => "AJUSTE DÉBITO",
                    SupplierAdjustmentType.Credit => "AJUSTE CRÉDITO",
                    _ => "AJUSTE"
                };

                allEntries.Add((
                    adj.Date,
                    0,
                    new SupplierLedgerRowViewModel
                    {
                        Date = adj.Date,
                        MovementKind = "Adjustment",
                        ReferenceId = adj.Id,
                        DocumentLabel = label,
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
            decimal openingBalance = 0m;
            var filteredRows = new List<SupplierLedgerRowViewModel>();

            foreach (var entry in ordered)
            {
                if (fromDate.HasValue && entry.SortDate.Date < fromDate.Value.Date)
                {
                    running += entry.Row.Debit - entry.Row.Credit;
                    openingBalance = running;
                    continue;
                }

                if (toDate.HasValue && entry.SortDate.Date > toDate.Value.Date)
                {
                    continue;
                }

                running += entry.Row.Debit - entry.Row.Credit;
                entry.Row.RunningBalance = Math.Round(running, 2);
                filteredRows.Add(entry.Row);
            }

            var today = DateTime.Today;
            var soonLimit = today.AddDays(15);

            var unpaidReceived = purchases
                .Where(p => p.Status == PurchaseStatus.Received &&
                            p.DocumentType != PurchaseDocumentType.CreditNote &&
                            p.PendingAmount > 0.01m)
                .ToList();

            decimal overdueAmount = unpaidReceived
                .Where(p => p.DueDate.HasValue && p.DueDate.Value.Date < today)
                .Sum(p => p.PendingAmount);

            decimal dueSoonAmount = unpaidReceived
                .Where(p => p.DueDate.HasValue && p.DueDate.Value.Date >= today && p.DueDate.Value.Date <= soonLimit)
                .Sum(p => p.PendingAmount);

            decimal unallocatedPayments = receipts
                .Where(r => r.Status == PaymentReceiptStatus.Active && r.UnallocatedAmount > 0)
                .Sum(r => r.UnallocatedAmount);

            return new SupplierAccountDetailsViewModel
            {
                Supplier = supplier,
                FromDate = fromDate,
                ToDate = toDate,
                OpeningBalance = Math.Round(openingBalance, 2),
                CurrentBalance = supplier.Balance,
                OverdueAmount = Math.Round(overdueAmount, 2),
                DueSoonAmount = Math.Round(dueSoonAmount, 2),
                UnallocatedPaymentsAmount = Math.Round(unallocatedPayments, 2),
                TotalInvoicedPeriod = filteredRows.Where(r => r.MovementKind == "Purchase").Sum(r => r.Debit),
                TotalPaidPeriod = filteredRows.Where(r => r.MovementKind == "Payment").Sum(r => r.Credit),
                UnpaidInvoicesCount = unpaidReceived.Count,
                LedgerRows = filteredRows,
                Purchases = purchases,
                PaymentReceipts = receipts,
                Adjustments = adjustments
            };
        }

        public async Task<AccountsPayableDashboardViewModel> BuildAccountsPayableDashboardAsync(int? branchId)
        {
            var today = DateTime.Today;
            var in7Days = today.AddDays(7);
            var in30Days = today.AddDays(30);

            var suppliers = await _context.Suppliers
                .AsNoTracking()
                .Where(s => s.IsActive || s.Balance != 0)
                .ToListAsync();

            var purchaseQuery = _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                .Include(p => p.Branch)
                .Where(p => p.Status == PurchaseStatus.Received &&
                            p.DocumentType != PurchaseDocumentType.CreditNote &&
                            p.TotalAmount > p.PaidAmount + 0.005m);

            if (branchId.HasValue)
            {
                purchaseQuery = purchaseQuery.Where(p => p.BranchId == branchId.Value);
            }

            var unpaidInvoices = await purchaseQuery
                .OrderBy(p => p.DueDate ?? p.InvoiceDate)
                .ToListAsync();

            var checkQuery = _context.PaymentReceiptLines
                .AsNoTracking()
                .Include(l => l.PaymentReceipt)
                    .ThenInclude(r => r!.Supplier)
                .Include(l => l.PaymentReceipt)
                    .ThenInclude(r => r!.Branch)
                .Include(l => l.PaymentMethod)
                .Where(l => l.CheckStatus == CheckClearingStatus.Pending &&
                            l.PaymentReceipt != null &&
                            l.PaymentReceipt.Status == PaymentReceiptStatus.Active);

            if (branchId.HasValue)
            {
                checkQuery = checkQuery.Where(l => l.PaymentReceipt!.BranchId == branchId.Value);
            }

            var pendingChecks = await checkQuery
                .OrderBy(l => l.CheckDueDate ?? l.PaymentReceipt!.PaymentDate)
                .ToListAsync();

            var vm = new AccountsPayableDashboardViewModel
            {
                TotalDebt = suppliers.Where(s => s.Balance > 0).Sum(s => s.Balance),
                TotalSupplierCredits = Math.Abs(suppliers.Where(s => s.Balance < 0).Sum(s => s.Balance)),
                PendingChecks = pendingChecks,
                PendingChecksTotal = pendingChecks.Sum(c => c.Amount)
            };

            foreach (var inv in unpaidInvoices)
            {
                decimal pending = inv.PendingAmount;
                DateTime refDue = inv.DueDate?.Date ?? inv.InvoiceDate.Date;

                if (inv.DueDate.HasValue && refDue < today)
                {
                    int daysLate = (today - refDue).Days;
                    vm.TotalOverdue += pending;
                    vm.OverdueInvoices.Add(inv);

                    if (daysLate <= 30) vm.Aging1To30 += pending;
                    else if (daysLate <= 60) vm.Aging31To60 += pending;
                    else vm.AgingOver60 += pending;
                }
                else
                {
                    vm.AgingCurrent += pending;
                    if (inv.DueDate.HasValue && refDue <= in7Days) vm.DueNext7Days += pending;
                    if (inv.DueDate.HasValue && refDue <= in30Days)
                    {
                        vm.DueNext30Days += pending;
                        vm.UpcomingInvoices.Add(inv);
                    }
                    else if (!inv.DueDate.HasValue)
                    {
                        vm.UpcomingInvoices.Add(inv);
                    }
                }
            }

            var invoicesBySupplier = unpaidInvoices
                .GroupBy(p => p.SupplierId)
                .ToDictionary(g => g.Key, g => g.ToList());

            vm.TopDebtors = suppliers
                .Where(s => s.Balance > 0.01m || invoicesBySupplier.ContainsKey(s.Id))
                .Select(s =>
                {
                    invoicesBySupplier.TryGetValue(s.Id, out var list);
                    list ??= new List<Purchase>();
                    return new SupplierDebtSummaryRow
                    {
                        SupplierId = s.Id,
                        SupplierName = s.Name,
                        TaxId = s.TaxId,
                        Balance = s.Balance,
                        OverdueAmount = list.Where(i => i.IsOverdue).Sum(i => i.PendingAmount),
                        UnpaidCount = list.Count,
                        NextDueDate = list.Where(i => i.DueDate.HasValue).OrderBy(i => i.DueDate).Select(i => i.DueDate).FirstOrDefault()
                    };
                })
                .OrderByDescending(x => x.Balance)
                .ToList();

            return vm;
        }
    }
}
