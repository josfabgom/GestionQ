using System;
using System.Collections.Generic;
using GestionQ.Domain.Entities;

namespace GestionQ.Web.Models
{
    public class SupplierLedgerRowViewModel
    {
        public DateTime Date { get; set; }
        public DateTime? DueDate { get; set; }
        public string MovementKind { get; set; } = string.Empty; // "Purchase", "CreditNote", "Payment", "Adjustment"
        public int ReferenceId { get; set; }
        public string DocumentLabel { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? BranchCode { get; set; }
        public decimal Debit { get; set; }   // Aumenta deuda con proveedor (Facturas, ND, Cargos)
        public decimal Credit { get; set; }  // Disminuye deuda con proveedor (Pagos, NC, Bonificaciones)
        public decimal RunningBalance { get; set; }
        public bool IsOverdue { get; set; }
        public string? StatusBadge { get; set; }
    }

    public class SupplierAccountDetailsViewModel
    {
        public Supplier Supplier { get; set; } = null!;
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public decimal OpeningBalance { get; set; }
        public decimal CurrentBalance { get; set; }
        public decimal OverdueAmount { get; set; }
        public decimal DueSoonAmount { get; set; }
        public decimal UnallocatedPaymentsAmount { get; set; }
        public decimal TotalInvoicedPeriod { get; set; }
        public decimal TotalPaidPeriod { get; set; }
        public int UnpaidInvoicesCount { get; set; }
        public List<SupplierLedgerRowViewModel> LedgerRows { get; set; } = new();
        public List<Purchase> Purchases { get; set; } = new();
        public List<PaymentReceipt> PaymentReceipts { get; set; } = new();
        public List<SupplierAccountAdjustment> Adjustments { get; set; } = new();
        public List<Branch> Branches { get; set; } = new();
        public int DefaultBranchId { get; set; }
    }

    public class AccountsPayableDashboardViewModel
    {
        public decimal TotalDebt { get; set; }
        public decimal TotalSupplierCredits { get; set; }
        public decimal TotalOverdue { get; set; }
        public decimal DueNext7Days { get; set; }
        public decimal DueNext30Days { get; set; }
        public decimal AgingCurrent { get; set; }
        public decimal Aging1To30 { get; set; }
        public decimal Aging31To60 { get; set; }
        public decimal AgingOver60 { get; set; }
        public decimal PendingChecksTotal { get; set; }
        public List<SupplierDebtSummaryRow> TopDebtors { get; set; } = new();
        public List<Purchase> OverdueInvoices { get; set; } = new();
        public List<Purchase> UpcomingInvoices { get; set; } = new();
        public List<PaymentReceiptLine> PendingChecks { get; set; } = new();
    }

    public class SupplierDebtSummaryRow
    {
        public int SupplierId { get; set; }
        public string SupplierName { get; set; } = string.Empty;
        public string? TaxId { get; set; }
        public decimal Balance { get; set; }
        public decimal OverdueAmount { get; set; }
        public int UnpaidCount { get; set; }
        public DateTime? NextDueDate { get; set; }
    }
}
