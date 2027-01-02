using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Customers.View)]
    public class CustomerPaymentsController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ICustomerAccountService _customerAccountService;
        private readonly IBranchContextService _branchContext;
        private readonly IAuditService _auditService;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IConfiguration _config;

        public CustomerPaymentsController(
            ApplicationDbContext context,
            ICustomerAccountService customerAccountService,
            IBranchContextService branchContext,
            IAuditService auditService,
            UserManager<IdentityUser> userManager,
            IConfiguration config)
        {
            _context = context;
            _customerAccountService = customerAccountService;
            _branchContext = branchContext;
            _auditService = auditService;
            _userManager = userManager;
            _config = config;
        }

        public async Task<IActionResult> Index(string? q, int? customerId, DateTime? fromDate, DateTime? toDate, int page = 1, int pageSize = 30)
        {
            page = Math.Max(1, page);
            var branchId = await _branchContext.GetCurrentBranchIdAsync();

            var query = _context.CustomerPaymentReceipts
                .AsNoTracking()
                .Include(r => r.Customer)
                .Include(r => r.Branch)
                .Include(r => r.PaymentMethod)
                .Include(r => r.User)
                .Include(r => r.Allocations)
                .AsQueryable();

            if (branchId.HasValue)
                query = query.Where(r => r.BranchId == branchId.Value);

            if (customerId.HasValue)
                query = query.Where(r => r.CustomerId == customerId.Value);

            if (fromDate.HasValue)
                query = query.Where(r => r.PaymentDate >= fromDate.Value.Date);

            if (toDate.HasValue)
                query = query.Where(r => r.PaymentDate <= toDate.Value.Date);

            if (!string.IsNullOrWhiteSpace(q))
            {
                string term = q.Trim();
                query = query.Where(r => r.ReceiptNumber.Contains(term) ||
                                         r.Concept.Contains(term) ||
                                         (r.Customer != null && (r.Customer.Name.Contains(term) || (r.Customer.Cuit != null && r.Customer.Cuit.Contains(term)))));
            }

            decimal totalActive = await query
                .Where(r => r.Status == CustomerPaymentReceiptStatus.Active)
                .SumAsync(r => (decimal?)r.Amount) ?? 0m;

            int totalItems = await query.CountAsync();
            var items = await query
                .OrderByDescending(r => r.PaymentDate)
                .ThenByDescending(r => r.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = q ?? "";
            ViewBag.CustomerId = customerId;
            ViewBag.FromDate = fromDate;
            ViewBag.ToDate = toDate;
            ViewBag.TotalActive = totalActive;
            ViewBag.Customers = await _context.Customers.AsNoTracking().Where(c => c.IsActive).OrderBy(c => c.Name).ToListAsync();
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };

            return View(items);
        }

        [Authorize(Policy = Permissions.Customers.Edit)]
        public async Task<IActionResult> Create(int? customerId)
        {
            var customers = await _context.Customers
                .AsNoTracking()
                .Where(c => c.IsActive || c.Balance != 0)
                .OrderBy(c => c.Name)
                .ToListAsync();

            var paymentMethods = await _context.PaymentMethods
                .AsNoTracking()
                .Where(pm => pm.IsActive && !pm.Name.ToLower().Contains("cuenta corriente"))
                .OrderBy(pm => pm.Name)
                .ToListAsync();

            var branches = await _branchContext.GetAccessibleBranchesAsync();
            int defaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();

            List<UnpaidCustomerSaleViewModel> unpaidSales = new();
            Customer? selectedCustomer = null;
            if (customerId.HasValue)
            {
                selectedCustomer = customers.FirstOrDefault(c => c.Id == customerId.Value);
                unpaidSales = await _customerAccountService.GetUnpaidSalesAsync(customerId.Value);
            }

            ViewBag.Customers = customers;
            ViewBag.PaymentMethods = paymentMethods;
            ViewBag.Branches = branches;
            ViewBag.SelectedCustomer = selectedCustomer;
            ViewBag.UnpaidSales = unpaidSales;

            var vm = new CreateCustomerPaymentViewModel
            {
                CustomerId = customerId ?? 0,
                BranchId = defaultBranchId,
                PaymentDate = DateTime.Today,
                PaymentMethodId = paymentMethods.FirstOrDefault()?.Id ?? 0,
                Amount = selectedCustomer != null && selectedCustomer.Balance < 0 ? Math.Abs(selectedCustomer.Balance) : 0m,
                AffectsCentralCash = true
            };

            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> GetCustomerUnpaidSales(int customerId)
        {
            var customer = await _context.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == customerId);
            if (customer == null) return NotFound();

            var unpaid = await _customerAccountService.GetUnpaidSalesAsync(customerId);
            return Json(new
            {
                customerId = customer.Id,
                customerName = customer.Name,
                debt = customer.Balance < 0 ? Math.Abs(customer.Balance) : 0m,
                credit = customer.Balance > 0 ? customer.Balance : 0m,
                unpaidSales = unpaid
            });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(CreateCustomerPaymentViewModel vm)
        {
            if (vm.CustomerId <= 0)
            {
                TempData["Error"] = "Debe seleccionar un cliente.";
                return RedirectToAction(nameof(Create));
            }

            vm.Amount = Math.Round(vm.Amount, 2);
            if (vm.Amount <= 0m)
            {
                TempData["Error"] = "El importe a cobrar debe ser mayor a $0.";
                return RedirectToAction(nameof(Create), new { customerId = vm.CustomerId });
            }

            var customer = await _context.Customers.FindAsync(vm.CustomerId);
            if (customer == null)
            {
                TempData["Error"] = "Cliente no encontrado.";
                return RedirectToAction(nameof(Index));
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = vm.BranchId > 0 ? vm.BranchId : await _branchContext.GetEffectiveWriteBranchIdAsync();

            var allocInputs = new List<CustomerSaleAllocationInput>();
            if (!string.IsNullOrWhiteSpace(vm.AllocationsJson))
            {
                try
                {
                    allocInputs = JsonSerializer.Deserialize<List<CustomerSaleAllocationInput>>(
                        vm.AllocationsJson,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                }
                catch { }
            }

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                string receiptNumber = await _customerAccountService.GenerateNextReceiptNumberAsync();
                decimal totalAllocated = 0m;

                var receipt = new CustomerPaymentReceipt
                {
                    ReceiptNumber = receiptNumber,
                    Date = DateTime.Now,
                    PaymentDate = vm.PaymentDate.Date,
                    Amount = vm.Amount,
                    Concept = string.IsNullOrWhiteSpace(vm.Concept)
                        ? $"Cobro Cuenta Corriente - {customer.Name}"
                        : vm.Concept.Trim(),
                    CustomerId = customer.Id,
                    BranchId = targetBranchId,
                    PaymentMethodId = vm.PaymentMethodId > 0 ? vm.PaymentMethodId : null,
                    ReferenceNumber = vm.ReferenceNumber?.Trim(),
                    Notes = vm.Notes?.Trim(),
                    AffectsCentralCash = vm.AffectsCentralCash,
                    Status = CustomerPaymentReceiptStatus.Active,
                    UserId = user?.Id
                };

                foreach (var al in allocInputs.Where(a => a.SaleId > 0 && a.AmountApplied > 0.005m))
                {
                    decimal apply = Math.Round(al.AmountApplied, 2);
                    if (totalAllocated + apply > vm.Amount + 0.01m)
                    {
                        apply = Math.Max(0m, Math.Round(vm.Amount - totalAllocated, 2));
                    }
                    if (apply <= 0.005m) break;

                    receipt.Allocations.Add(new CustomerPaymentAllocation
                    {
                        SaleId = al.SaleId,
                        AmountApplied = apply
                    });
                    totalAllocated = Math.Round(totalAllocated + apply, 2);
                }

                receipt.UnallocatedAmount = Math.Max(0m, Math.Round(vm.Amount - totalAllocated, 2));

                _context.CustomerPaymentReceipts.Add(receipt);

                // Reducir deuda del cliente (subir Balance)
                customer.Balance = Math.Round(customer.Balance + vm.Amount, 2);

                await _context.SaveChangesAsync();

                if (vm.AffectsCentralCash)
                {
                    _context.CentralCashMovements.Add(new CentralCashMovement
                    {
                        Date = DateTime.Now,
                        Type = "Ingreso",
                        Amount = vm.Amount,
                        Concept = $"Recibo Cobro {receiptNumber} - Cliente {customer.Name}",
                        UserId = user?.Id,
                        BranchId = targetBranchId,
                        CustomerPaymentReceiptId = receipt.Id
                    });
                    await _context.SaveChangesAsync();
                }

                await tx.CommitAsync();

                await _auditService.LogAsync(
                    "Clientes",
                    "CobroCtaCte",
                    $"Recibo {receiptNumber} por ${vm.Amount:N2} cobrado a {customer.Name}",
                    entityName: "CustomerPaymentReceipt",
                    entityId: receipt.Id.ToString(),
                    details: $"Imputado: ${totalAllocated:N2} | A cuenta: ${receipt.UnallocatedAmount:N2} | Caja Central: {(vm.AffectsCentralCash ? "Sí" : "No")}",
                    severity: "Info",
                    branchId: targetBranchId);

                TempData["Success"] = $"Recibo {receiptNumber} registrado correctamente por ${vm.Amount:N2}.";
                return RedirectToAction(nameof(Print), new { id = receipt.Id });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                TempData["Error"] = "Error al registrar el cobro: " + ex.Message;
                return RedirectToAction(nameof(Create), new { customerId = vm.CustomerId });
            }
        }

        public async Task<IActionResult> Print(int id)
        {
            var receipt = await _context.CustomerPaymentReceipts
                .AsNoTracking()
                .Include(r => r.Customer)
                    .ThenInclude(c => c!.TaxCondition)
                .Include(r => r.Branch)
                .Include(r => r.PaymentMethod)
                .Include(r => r.User)
                .Include(r => r.Allocations)
                    .ThenInclude(a => a.Sale)
                        .ThenInclude(s => s!.PointOfSale)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (receipt == null) return NotFound();

            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            ViewBag.CompanyCuit = _config["CompanyInfo:Cuit"] ?? "";
            ViewBag.CompanyAddress = _config["CompanyInfo:Address"] ?? "";
            ViewBag.CompanyPhone = _config["CompanyInfo:Phone"] ?? "";

            return View(receipt);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Cancel(int id, string? cancelReason, string? returnUrl)
        {
            var receipt = await _context.CustomerPaymentReceipts
                .Include(r => r.Customer)
                .FirstOrDefaultAsync(r => r.Id == id);

            if (receipt == null) return NotFound();

            if (receipt.Status == CustomerPaymentReceiptStatus.Cancelled)
            {
                TempData["Error"] = "El recibo ya fue anulado.";
                return !string.IsNullOrWhiteSpace(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));
            }

            var user = await _userManager.GetUserAsync(User);
            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                receipt.Status = CustomerPaymentReceiptStatus.Cancelled;
                receipt.CancelledAt = DateTime.Now;
                receipt.CancelReason = string.IsNullOrWhiteSpace(cancelReason) ? "Anulación manual" : cancelReason.Trim();
                receipt.CancelledByUserId = user?.Id;

                if (receipt.Customer != null)
                {
                    receipt.Customer.Balance = Math.Round(receipt.Customer.Balance - receipt.Amount, 2);
                }

                if (receipt.AffectsCentralCash)
                {
                    _context.CentralCashMovements.Add(new CentralCashMovement
                    {
                        Date = DateTime.Now,
                        Type = "Egreso",
                        Amount = receipt.Amount,
                        Concept = $"Reversión Recibo Anulado {receipt.ReceiptNumber} ({receipt.Customer?.Name})",
                        UserId = user?.Id,
                        BranchId = receipt.BranchId,
                        CustomerPaymentReceiptId = receipt.Id
                    });
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                await _auditService.LogAsync(
                    "Clientes",
                    "AnularCobro",
                    $"Anulación Recibo {receipt.ReceiptNumber} (${receipt.Amount:N2}) - Cliente {receipt.Customer?.Name}",
                    entityName: "CustomerPaymentReceipt",
                    entityId: receipt.Id.ToString(),
                    details: $"Motivo: {receipt.CancelReason}",
                    severity: "Warning",
                    branchId: receipt.BranchId);

                TempData["Success"] = $"Recibo {receipt.ReceiptNumber} anulado correctamente.";
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                TempData["Error"] = "Error al anular el recibo: " + ex.Message;
            }

            return !string.IsNullOrWhiteSpace(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));
        }
    }
}
