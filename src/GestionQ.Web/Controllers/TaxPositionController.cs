using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ClosedXML.Excel;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.ElectronicInvoices.View)]
    public class TaxPositionController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IBranchContextService _branchContext;

        public TaxPositionController(ApplicationDbContext context, IBranchContextService branchContext)
        {
            _context = context;
            _branchContext = branchContext;
        }

        public async Task<IActionResult> Index(int? year, int? month)
        {
            int targetYear = year ?? DateTime.Today.Year;
            int targetMonth = month ?? DateTime.Today.Month;
            var start = new DateTime(targetYear, targetMonth, 1);
            var end = start.AddMonths(1);

            var branchId = await _branchContext.GetCurrentBranchIdAsync();

            // Ventas ARCA aprobadas del mes
            var salesInvQuery = _context.ElectronicInvoices
                .AsNoTracking()
                .Include(e => e.Sale)
                .Where(e => e.IssueDate >= start && e.IssueDate < end &&
                            (e.Status == "Approved" || e.Status == "Aprobado"));

            if (branchId.HasValue)
                salesInvQuery = salesInvQuery.Where(e => e.Sale != null && e.Sale.BranchId == branchId.Value);

            var salesInvoices = await salesInvQuery.OrderBy(e => e.IssueDate).ToListAsync();

            // Compras fiscales recibidas del mes (excluir remitos sin valor fiscal si aplica)
            var purchasesQuery = _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                    .ThenInclude(s => s!.TaxCondition)
                .Include(p => p.Items)
                .Where(p => p.Status == PurchaseStatus.Received &&
                            p.DocumentType != PurchaseDocumentType.DeliveryNote &&
                            p.InvoiceDate >= start && p.InvoiceDate < end);

            if (branchId.HasValue)
                purchasesQuery = purchasesQuery.Where(p => p.BranchId == branchId.Value);

            var purchases = await purchasesQuery.OrderBy(p => p.InvoiceDate).ToListAsync();

            decimal salesNet = 0m, salesVatDebit = 0m, salesExempt = 0m, salesTotal = 0m;
            foreach (var inv in salesInvoices)
            {
                decimal sign = inv.InvoiceTypeCode is 3 or 8 or 13 ? -1m : 1m;
                salesNet += inv.NetAmount * sign;
                salesVatDebit += inv.VatAmount * sign;
                salesExempt += inv.ExemptAmount * sign;
                salesTotal += inv.TotalAmount * sign;
            }

            decimal purchNet = 0m, purchVatCredit = 0m, purchExempt = 0m, purchPerceptions = 0m, purchInternal = 0m, purchTotal = 0m;
            foreach (var p in purchases)
            {
                decimal sign = p.DocumentType == PurchaseDocumentType.CreditNote ? -1m : 1m;
                purchNet += p.NetAmount * sign;
                purchVatCredit += p.VatAmount * sign;
                purchExempt += p.ExemptAmount * sign;
                purchPerceptions += p.PerceptionsAmount * sign;
                purchInternal += p.InternalTaxesAmount * sign;
                purchTotal += p.TotalAmount * sign;
            }

            decimal technicalBalance = Math.Round(salesVatDebit - purchVatCredit, 2);
            decimal finalEstimatedPayable = Math.Round(technicalBalance - purchPerceptions, 2);

            ViewBag.Year = targetYear;
            ViewBag.Month = targetMonth;
            ViewBag.SalesCount = salesInvoices.Count;
            ViewBag.PurchasesCount = purchases.Count;
            ViewBag.SalesNet = Math.Round(salesNet, 2);
            ViewBag.SalesVatDebit = Math.Round(salesVatDebit, 2);
            ViewBag.SalesExempt = Math.Round(salesExempt, 2);
            ViewBag.SalesTotal = Math.Round(salesTotal, 2);

            ViewBag.PurchNet = Math.Round(purchNet, 2);
            ViewBag.PurchVatCredit = Math.Round(purchVatCredit, 2);
            ViewBag.PurchExempt = Math.Round(purchExempt, 2);
            ViewBag.PurchPerceptions = Math.Round(purchPerceptions, 2);
            ViewBag.PurchInternal = Math.Round(purchInternal, 2);
            ViewBag.PurchTotal = Math.Round(purchTotal, 2);

            ViewBag.TechnicalBalance = technicalBalance;
            ViewBag.FinalEstimatedPayable = finalEstimatedPayable;
            ViewBag.Purchases = purchases;

            return View();
        }

        public async Task<IActionResult> ExportLibroIvaCompras(int? year, int? month)
        {
            int targetYear = year ?? DateTime.Today.Year;
            int targetMonth = month ?? DateTime.Today.Month;
            var start = new DateTime(targetYear, targetMonth, 1);
            var end = start.AddMonths(1);
            var branchId = await _branchContext.GetCurrentBranchIdAsync();

            var query = _context.Purchases
                .AsNoTracking()
                .Include(p => p.Supplier)
                    .ThenInclude(s => s!.TaxCondition)
                .Include(p => p.Items)
                .Where(p => p.Status == PurchaseStatus.Received &&
                            p.DocumentType != PurchaseDocumentType.DeliveryNote &&
                            p.InvoiceDate >= start && p.InvoiceDate < end);

            if (branchId.HasValue)
                query = query.Where(p => p.BranchId == branchId.Value);

            var purchases = await query.OrderBy(p => p.InvoiceDate).ThenBy(p => p.Id).ToListAsync();

            var zipBytes = LibroIvaComprasExporter.BuildMonthlyZip(purchases, targetYear, targetMonth);
            return File(zipBytes, "application/zip", $"Libro_IVA_Compras_{targetYear:D4}_{targetMonth:D2}.zip");
        }

        public async Task<IActionResult> ExportPositionExcel(int? year, int? month)
        {
            int targetYear = year ?? DateTime.Today.Year;
            int targetMonth = month ?? DateTime.Today.Month;
            var start = new DateTime(targetYear, targetMonth, 1);
            var end = start.AddMonths(1);
            var branchId = await _branchContext.GetCurrentBranchIdAsync();

            var salesQuery = _context.ElectronicInvoices.AsNoTracking().Include(e => e.Sale)
                .Where(e => e.IssueDate >= start && e.IssueDate < end && (e.Status == "Approved" || e.Status == "Aprobado"));
            var purchQuery = _context.Purchases.AsNoTracking().Include(p => p.Supplier)
                .Where(p => p.Status == PurchaseStatus.Received && p.DocumentType != PurchaseDocumentType.DeliveryNote && p.InvoiceDate >= start && p.InvoiceDate < end);

            if (branchId.HasValue)
            {
                salesQuery = salesQuery.Where(e => e.Sale != null && e.Sale.BranchId == branchId.Value);
                purchQuery = purchQuery.Where(p => p.BranchId == branchId.Value);
            }

            var sales = await salesQuery.ToListAsync();
            var purchases = await purchQuery.ToListAsync();

            decimal debit = sales.Sum(i => (i.InvoiceTypeCode is 3 or 8 or 13 ? -1m : 1m) * i.VatAmount);
            decimal credit = purchases.Sum(p => (p.DocumentType == PurchaseDocumentType.CreditNote ? -1m : 1m) * p.VatAmount);
            decimal percep = purchases.Sum(p => (p.DocumentType == PurchaseDocumentType.CreditNote ? -1m : 1m) * p.PerceptionsAmount);

            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add($"Posición IVA {targetYear}-{targetMonth:D2}");
            ws.Cell(1, 1).Value = $"POSICIÓN MENSUAL DE IVA - {targetMonth:D2}/{targetYear}";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;

            ws.Cell(3, 1).Value = "Concepto";
            ws.Cell(3, 2).Value = "Importe";
            ws.Range(3, 1, 3, 2).Style.Font.Bold = true;
            ws.Range(3, 1, 3, 2).Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
            ws.Range(3, 1, 3, 2).Style.Font.FontColor = XLColor.White;

            var rows = new (string Label, decimal Val)[]
            {
                ($"IVA Débito Fiscal (Ventas ARCA: {sales.Count} cbtes)", debit),
                ($"IVA Crédito Fiscal (Compras: {purchases.Count} cbtes)", -credit),
                ("Saldo Técnico IVA (Débito - Crédito)", debit - credit),
                ("Percepciones sufridas en Compras", -percep),
                ("Posición Estimada Neta (+ a pagar / - a favor)", debit - credit - percep)
            };

            int r = 4;
            foreach (var item in rows)
            {
                ws.Cell(r, 1).Value = item.Label;
                ws.Cell(r, 2).Value = item.Val;
                ws.Cell(r, 2).Style.NumberFormat.Format = "$ #,##0.00";
                if (r == 6 || r == 8) ws.Row(r).Style.Font.Bold = true;
                r++;
            }

            ws.Columns().AdjustToContents();
            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"Posicion_IVA_{targetYear:D4}_{targetMonth:D2}.xlsx");
        }
    }
}
