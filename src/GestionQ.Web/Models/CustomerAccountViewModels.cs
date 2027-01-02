using System;
using System.Collections.Generic;
using GestionQ.Domain.Entities;

namespace GestionQ.Web.Models
{
    public class CustomerLedgerRowViewModel
    {
        public DateTime Date { get; set; }
        public DateTime? DueDate { get; set; }
        public string MovementKind { get; set; } = string.Empty; // "Sale", "Receipt", "Compensation", "Adjustment"
        public int ReferenceId { get; set; }
        public string DocumentLabel { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string? BranchCode { get; set; }
        public decimal Debit { get; set; }   // Aumenta deuda del cliente (Ventas cta. cte., cargos)
        public decimal Credit { get; set; }  // Disminuye deuda del cliente (Cobros, compensaciones, créditos)
        public decimal RunningDebt { get; set; } // Deuda acumulada positiva = nos debe
        public bool IsOverdue { get; set; }
        public string? StatusBadge { get; set; }
    }

    public class UnpaidCustomerSaleViewModel
    {
        public int SaleId { get; set; }
        public DateTime Date { get; set; }
        public DateTime DueDate { get; set; }
        public string TicketNumber { get; set; } = string.Empty;
        public string? BranchName { get; set; }
        public decimal SaleTotal { get; set; }
        public decimal CreditAmount { get; set; }
        public decimal CollectedAmount { get; set; }
        public decimal PendingAmount => Math.Max(0m, Math.Round(CreditAmount - CollectedAmount, 2));
        public bool IsOverdue => PendingAmount > 0.01m && DueDate.Date < DateTime.Today;
        public int DaysOverdue => IsOverdue ? (DateTime.Today - DueDate.Date).Days : 0;
    }

    public class CustomerAccountDetailsViewModel
    {
        public Customer Customer { get; set; } = null!;
        public DateTime? FromDate { get; set; }
        public DateTime? ToDate { get; set; }
        public decimal OpeningDebt { get; set; }
        /// <summary>Deuda positiva = el cliente nos debe; negativo = saldo a favor del cliente.</summary>
        public decimal CurrentDebt { get; set; }
        public decimal OverdueAmount { get; set; }
        public decimal DueSoonAmount { get; set; }
        public decimal TotalSalesPeriod { get; set; }
        public decimal TotalCollectedPeriod { get; set; }
        public int UnpaidSalesCount { get; set; }
        public List<CustomerLedgerRowViewModel> LedgerRows { get; set; } = new();
        public List<UnpaidCustomerSaleViewModel> UnpaidSales { get; set; } = new();
        public List<CustomerPaymentReceipt> PaymentReceipts { get; set; } = new();
        public List<CustomerAccountAdjustment> Adjustments { get; set; } = new();
        public List<Branch> Branches { get; set; } = new();
        public int DefaultBranchId { get; set; }
    }

    public class AccountsReceivableDashboardViewModel
    {
        public decimal TotalReceivable { get; set; }
        public decimal TotalCustomerCredits { get; set; }
        public decimal TotalOverdue { get; set; }
        public decimal DueNext7Days { get; set; }
        public decimal DueNext30Days { get; set; }
        public decimal AgingCurrent { get; set; }
        public decimal Aging1To30 { get; set; }
        public decimal Aging31To60 { get; set; }
        public decimal AgingOver60 { get; set; }
        public List<CustomerDebtSummaryRow> TopDebtors { get; set; } = new();
        public List<OverdueCustomerSaleRow> OverdueSales { get; set; } = new();
    }

    public class CustomerDebtSummaryRow
    {
        public int CustomerId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string? InternalCode { get; set; }
        public string? Cuit { get; set; }
        public string? Phone { get; set; }
        public string? Email { get; set; }
        public decimal DebtAmount { get; set; }
        public decimal OverdueAmount { get; set; }
        public int UnpaidSalesCount { get; set; }
        public DateTime? OldestDueDate { get; set; }
        public bool HasLinkedSupplier { get; set; }
    }

    public class OverdueCustomerSaleRow
    {
        public int SaleId { get; set; }
        public int CustomerId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string? CustomerPhone { get; set; }
        public string TicketNumber { get; set; } = string.Empty;
        public DateTime SaleDate { get; set; }
        public DateTime DueDate { get; set; }
        public decimal PendingAmount { get; set; }
        public int DaysOverdue { get; set; }
    }

    public class CreateCustomerPaymentViewModel
    {
        public int CustomerId { get; set; }
        public int BranchId { get; set; }
        public DateTime PaymentDate { get; set; } = DateTime.Today;
        public int PaymentMethodId { get; set; }
        public decimal Amount { get; set; }
        public string? ReferenceNumber { get; set; }
        public string? Concept { get; set; }
        public string? Notes { get; set; }
        public bool AffectsCentralCash { get; set; } = true;
        public string? AllocationsJson { get; set; }
    }

    public class CustomerSaleAllocationInput
    {
        public int SaleId { get; set; }
        public decimal AmountApplied { get; set; }
    }
}
