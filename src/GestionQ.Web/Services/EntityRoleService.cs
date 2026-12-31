using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Services
{
    public class SupplierExtraInfoDto
    {
        public string? BankName { get; set; }
        public string? CbuCvu { get; set; }
        public string? BankAlias { get; set; }
        public int DefaultPaymentTermDays { get; set; }
    }

    public class BalanceCompensationResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public int? PaymentReceiptId { get; set; }
        public string? ReceiptNumber { get; set; }
    }

    public interface IEntityRoleService
    {
        Task<Supplier> EnableAsSupplierAsync(int customerId, SupplierExtraInfoDto? extra = null);
        Task<Customer> EnableAsCustomerAsync(int supplierId);
        Task SyncFromCustomerToSupplierAsync(Customer customer);
        Task SyncFromSupplierToCustomerAsync(Supplier supplier);
        Task<Customer?> FindUnlinkedCustomerByCuitAsync(string? cuit);
        Task<Supplier?> FindUnlinkedSupplierByCuitAsync(string? cuit);
        Task<BalanceCompensationResult> CompensateBalancesAsync(
            int supplierId,
            decimal amount,
            int branchId,
            string? userId,
            string? notes,
            List<int>? selectedPurchaseIds = null);
    }

    public class EntityRoleService : IEntityRoleService
    {
        private readonly ApplicationDbContext _context;
        private readonly ISupplierAccountService _accountService;

        public EntityRoleService(ApplicationDbContext context, ISupplierAccountService accountService)
        {
            _context = context;
            _accountService = accountService;
        }

        public async Task<Supplier> EnableAsSupplierAsync(int customerId, SupplierExtraInfoDto? extra = null)
        {
            var customer = await _context.Customers
                .Include(c => c.LinkedSupplier)
                .FirstOrDefaultAsync(c => c.Id == customerId)
                ?? throw new InvalidOperationException("Cliente no encontrado.");

            if (customer.LinkedSupplier != null)
            {
                customer.LinkedSupplier.IsActive = true;
                ApplyCustomerToSupplier(customer, customer.LinkedSupplier, extra);
                await _context.SaveChangesAsync();
                return customer.LinkedSupplier;
            }

            // Si ya existe un Proveedor con el mismo CUIT (sin vincular), enlazarlo en vez de duplicar
            string cleanCuit = NormalizeDigits(customer.Cuit);
            Supplier? existingByCuit = null;
            if (cleanCuit.Length == 11)
            {
                existingByCuit = await _context.Suppliers
                    .FirstOrDefaultAsync(s => s.LinkedCustomerId == null && s.TaxId != null &&
                                              s.TaxId.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanCuit);
            }

            if (existingByCuit != null)
            {
                existingByCuit.LinkedCustomerId = customer.Id;
                existingByCuit.IsActive = true;
                ApplyCustomerToSupplier(customer, existingByCuit, extra);
                await _context.SaveChangesAsync();
                return existingByCuit;
            }

            var newSupplier = new Supplier
            {
                LinkedCustomerId = customer.Id,
                IsActive = true,
                Balance = 0m
            };
            ApplyCustomerToSupplier(customer, newSupplier, extra);

            _context.Suppliers.Add(newSupplier);
            await _context.SaveChangesAsync();
            return newSupplier;
        }

        public async Task<Customer> EnableAsCustomerAsync(int supplierId)
        {
            var supplier = await _context.Suppliers
                .Include(s => s.LinkedCustomer)
                .FirstOrDefaultAsync(s => s.Id == supplierId)
                ?? throw new InvalidOperationException("Proveedor no encontrado.");

            if (supplier.LinkedCustomer != null)
            {
                supplier.LinkedCustomer.IsActive = true;
                ApplySupplierToCustomer(supplier, supplier.LinkedCustomer);
                await _context.SaveChangesAsync();
                return supplier.LinkedCustomer;
            }

            // Si ya existe un Cliente con el mismo CUIT (sin vincular), enlazarlo en vez de duplicar
            string cleanCuit = NormalizeDigits(supplier.TaxId);
            Customer? existingByCuit = null;
            if (cleanCuit.Length == 11)
            {
                existingByCuit = await _context.Customers
                    .Include(c => c.LinkedSupplier)
                    .FirstOrDefaultAsync(c => c.LinkedSupplier == null && c.Cuit != null &&
                                              c.Cuit.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanCuit);
            }

            if (existingByCuit != null)
            {
                supplier.LinkedCustomerId = existingByCuit.Id;
                existingByCuit.IsActive = true;
                ApplySupplierToCustomer(supplier, existingByCuit);
                await _context.SaveChangesAsync();
                return existingByCuit;
            }

            int maxCode = 0;
            var codes = await _context.Customers.AsNoTracking().Select(c => c.InternalCode).ToListAsync();
            foreach (var codeStr in codes)
            {
                if (int.TryParse(codeStr, out int code) && code > maxCode) maxCode = code;
            }

            var newCustomer = new Customer
            {
                InternalCode = (maxCode + 1).ToString("D5"),
                IsActive = true,
                Balance = 0m
            };
            ApplySupplierToCustomer(supplier, newCustomer);

            _context.Customers.Add(newCustomer);
            await _context.SaveChangesAsync();

            supplier.LinkedCustomerId = newCustomer.Id;
            await _context.SaveChangesAsync();
            return newCustomer;
        }

        public async Task SyncFromCustomerToSupplierAsync(Customer customer)
        {
            var linked = await _context.Suppliers.FirstOrDefaultAsync(s => s.LinkedCustomerId == customer.Id);
            if (linked == null) return;

            ApplyCustomerToSupplier(customer, linked, null);
            await _context.SaveChangesAsync();
        }

        public async Task SyncFromSupplierToCustomerAsync(Supplier supplier)
        {
            if (!supplier.LinkedCustomerId.HasValue) return;
            var linked = await _context.Customers.FindAsync(supplier.LinkedCustomerId.Value);
            if (linked == null) return;

            ApplySupplierToCustomer(supplier, linked);
            await _context.SaveChangesAsync();
        }

        public async Task<Customer?> FindUnlinkedCustomerByCuitAsync(string? cuit)
        {
            string digits = NormalizeDigits(cuit);
            if (digits.Length != 11) return null;

            return await _context.Customers
                .AsNoTracking()
                .Include(c => c.LinkedSupplier)
                .Include(c => c.TaxCondition)
                .FirstOrDefaultAsync(c => c.LinkedSupplier == null && c.Cuit != null &&
                                          c.Cuit.Replace("-", "").Replace(" ", "").Replace(".", "") == digits);
        }

        public async Task<Supplier?> FindUnlinkedSupplierByCuitAsync(string? cuit)
        {
            string digits = NormalizeDigits(cuit);
            if (digits.Length != 11) return null;

            return await _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .FirstOrDefaultAsync(s => s.LinkedCustomerId == null && s.TaxId != null &&
                                          s.TaxId.Replace("-", "").Replace(" ", "").Replace(".", "") == digits);
        }

        public async Task<BalanceCompensationResult> CompensateBalancesAsync(
            int supplierId,
            decimal amount,
            int branchId,
            string? userId,
            string? notes,
            List<int>? selectedPurchaseIds = null)
        {
            amount = Math.Round(amount, 2);
            if (amount <= 0m)
            {
                return new BalanceCompensationResult { Success = false, Message = "El monto a compensar debe ser mayor a $0." };
            }

            var supplier = await _context.Suppliers
                .Include(s => s.LinkedCustomer)
                .FirstOrDefaultAsync(s => s.Id == supplierId);

            if (supplier == null || supplier.LinkedCustomer == null)
            {
                return new BalanceCompensationResult { Success = false, Message = "El proveedor no tiene un Cliente vinculado para compensar saldos." };
            }

            var customer = supplier.LinkedCustomer;

            // Convención GestionQ:
            // Customer.Balance < 0 => El cliente NOS DEBE (deuda a nuestro favor)
            // Supplier.Balance > 0 => Nosotros LE DEBEMOS al proveedor
            decimal customerDebtToUs = customer.Balance < 0 ? Math.Abs(customer.Balance) : 0m;
            decimal ourDebtToSupplier = supplier.Balance > 0 ? supplier.Balance : 0m;
            decimal maxCompensable = Math.Min(customerDebtToUs, ourDebtToSupplier);

            if (maxCompensable <= 0.005m)
            {
                return new BalanceCompensationResult
                {
                    Success = false,
                    Message = "Para compensar saldos es necesario que el cliente tenga deuda pendiente con nosotros y nosotros tengamos deuda pendiente con el proveedor."
                };
            }

            if (amount > maxCompensable + 0.01m)
            {
                return new BalanceCompensationResult
                {
                    Success = false,
                    Message = $"El máximo compensable es ${maxCompensable:N2} (menor saldo entre deuda cliente y deuda proveedor)."
                };
            }
            amount = Math.Min(amount, maxCompensable);

            // Asegurar un medio de pago "Compensación Cta. Cte." (o usar el existente)
            var compMethod = await _context.PaymentMethods
                .FirstOrDefaultAsync(pm => pm.Name.ToLower().Contains("compensaci"));
            if (compMethod == null)
            {
                compMethod = new PaymentMethod
                {
                    Name = "Compensación Cta. Cte.",
                    IsActive = true
                };
                _context.PaymentMethods.Add(compMethod);
                await _context.SaveChangesAsync();
            }

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                // 1. Obtener facturas impagas del proveedor (por FIFO o según selección)
                var unpaidQuery = _context.Purchases
                    .Where(p => p.SupplierId == supplier.Id &&
                                p.Status == PurchaseStatus.Received &&
                                p.DocumentType != PurchaseDocumentType.CreditNote &&
                                p.TotalAmount > p.PaidAmount + 0.005m);

                if (selectedPurchaseIds != null && selectedPurchaseIds.Any())
                {
                    unpaidQuery = unpaidQuery.Where(p => selectedPurchaseIds.Contains(p.Id));
                }

                var unpaidInvoices = await unpaidQuery
                    .OrderBy(p => p.DueDate ?? p.InvoiceDate)
                    .ThenBy(p => p.Id)
                    .ToListAsync();

                string receiptNumber = await _accountService.GenerateNextReceiptNumberAsync();
                decimal remainingToAllocate = amount;
                var allocations = new List<PaymentReceiptAllocation>();

                foreach (var inv in unpaidInvoices)
                {
                    if (remainingToAllocate <= 0.005m) break;
                    decimal pending = Math.Round(inv.TotalAmount - inv.PaidAmount, 2);
                    if (pending <= 0.005m) continue;

                    decimal apply = Math.Min(remainingToAllocate, pending);
                    inv.PaidAmount = Math.Round(inv.PaidAmount + apply, 2);
                    allocations.Add(new PaymentReceiptAllocation
                    {
                        PurchaseId = inv.Id,
                        AmountApplied = apply
                    });
                    remainingToAllocate = Math.Round(remainingToAllocate - apply, 2);
                }

                // 2. Emitir Orden de Pago de Compensación (AffectsCentralCash = false, NO mueve caja física)
                var receipt = new PaymentReceipt
                {
                    ReceiptNumber = receiptNumber,
                    Date = DateTime.Now,
                    PaymentDate = DateTime.Today,
                    Amount = amount,
                    UnallocatedAmount = Math.Max(0m, remainingToAllocate),
                    Concept = $"Compensación de saldos con Cliente #{customer.InternalCode} ({customer.Name})",
                    SupplierId = supplier.Id,
                    PurchaseId = allocations.Count == 1 ? allocations[0].PurchaseId : null,
                    BranchId = branchId,
                    PaymentMethodId = compMethod.Id,
                    Notes = string.IsNullOrWhiteSpace(notes)
                        ? "Cruce automático de cuenta corriente Cliente ↔ Proveedor (sin movimiento de efectivo)."
                        : notes.Trim(),
                    Status = PaymentReceiptStatus.Active,
                    UserId = userId
                };

                foreach (var al in allocations)
                {
                    receipt.Allocations.Add(al);
                }

                receipt.Lines.Add(new PaymentReceiptLine
                {
                    PaymentMethodId = compMethod.Id,
                    Amount = amount,
                    CheckStatus = CheckClearingStatus.None,
                    AffectsCentralCash = false,
                    Notes = $"Compensado con saldo deudor de Cliente #{customer.InternalCode}"
                });

                _context.PaymentReceipts.Add(receipt);

                // 3. Descontar deuda del Cliente (subiendo su Balance negativo hacia 0)
                customer.Balance = Math.Round(customer.Balance + amount, 2);

                await _context.SaveChangesAsync();
                await _accountService.RecalculateSupplierBalanceAsync(supplier.Id, saveChanges: true);
                await tx.CommitAsync();

                return new BalanceCompensationResult
                {
                    Success = true,
                    PaymentReceiptId = receipt.Id,
                    ReceiptNumber = receipt.ReceiptNumber,
                    Message = $"Compensación de ${amount:N2} registrada ({receipt.ReceiptNumber}). Sin movimiento de Caja Central."
                };
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return new BalanceCompensationResult
                {
                    Success = false,
                    Message = "Error al compensar saldos: " + ex.Message
                };
            }
        }

        private static void ApplyCustomerToSupplier(Customer c, Supplier s, SupplierExtraInfoDto? extra)
        {
            s.Name = c.Name;
            string digits = NormalizeDigits(c.Cuit);
            if (!string.IsNullOrEmpty(digits)) s.TaxId = FormatCuit(digits);
            if (c.TaxConditionId.HasValue) s.TaxConditionId = c.TaxConditionId;
            if (!string.IsNullOrWhiteSpace(c.Email)) s.Email = c.Email;
            if (!string.IsNullOrWhiteSpace(c.Phone)) s.Phone = c.Phone;
            if (!string.IsNullOrWhiteSpace(c.Address)) s.Address = c.Address;
            if (!string.IsNullOrWhiteSpace(c.Locality)) s.City = c.Locality;

            if (extra != null)
            {
                if (!string.IsNullOrWhiteSpace(extra.BankName)) s.BankName = extra.BankName.Trim();
                if (!string.IsNullOrWhiteSpace(extra.CbuCvu)) s.CbuCvu = extra.CbuCvu.Trim();
                if (!string.IsNullOrWhiteSpace(extra.BankAlias)) s.BankAlias = extra.BankAlias.Trim();
                if (extra.DefaultPaymentTermDays > 0) s.DefaultPaymentTermDays = extra.DefaultPaymentTermDays;
            }
        }

        private static void ApplySupplierToCustomer(Supplier s, Customer c)
        {
            c.Name = s.Name;
            string digits = NormalizeDigits(s.TaxId);
            if (!string.IsNullOrEmpty(digits)) c.Cuit = digits;
            if (s.TaxConditionId.HasValue) c.TaxConditionId = s.TaxConditionId;
            if (!string.IsNullOrWhiteSpace(s.Email)) c.Email = s.Email;
            if (!string.IsNullOrWhiteSpace(s.Phone)) c.Phone = s.Phone;
            if (!string.IsNullOrWhiteSpace(s.Address)) c.Address = s.Address;
            if (!string.IsNullOrWhiteSpace(s.City)) c.Locality = s.City;
        }

        private static string NormalizeDigits(string? input) =>
            string.IsNullOrWhiteSpace(input) ? string.Empty : new string(input.Where(char.IsDigit).ToArray());

        private static string FormatCuit(string digits) =>
            digits.Length == 11 ? $"{digits[..2]}-{digits.Substring(2, 8)}-{digits[10]}" : digits;
    }
}
