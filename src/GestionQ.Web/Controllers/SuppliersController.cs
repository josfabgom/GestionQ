using ClosedXML.Excel;
using GestionQ.Domain.Constants;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using GestionQ.Infrastructure.Services;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Suppliers.View)]
    public class SuppliersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ISupplierAccountService _accountService;
        private readonly IBranchContextService _branchContext;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IEntityRoleService _entityRoleService;

        public SuppliersController(
            ApplicationDbContext context,
            ISupplierAccountService accountService,
            IBranchContextService branchContext,
            UserManager<IdentityUser> userManager,
            IEntityRoleService entityRoleService)
        {
            _context = context;
            _accountService = accountService;
            _branchContext = branchContext;
            _userManager = userManager;
            _entityRoleService = entityRoleService;
        }

        public async Task<IActionResult> Index(string? q, string? statusFilter, string? balanceFilter, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;

            var query = _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .Include(s => s.LinkedCustomer)
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(s => s.Name.Contains(term) ||
                                       (s.TaxId != null && s.TaxId.Contains(term)) ||
                                       (s.Email != null && s.Email.Contains(term)) ||
                                       (s.Phone != null && s.Phone.Contains(term)));
            }

            if (statusFilter == "active")
            {
                query = query.Where(s => s.IsActive);
            }
            else if (statusFilter == "inactive")
            {
                query = query.Where(s => !s.IsActive);
            }

            if (balanceFilter == "debt")
            {
                query = query.Where(s => s.Balance > 0.01m);
            }
            else if (balanceFilter == "credit")
            {
                query = query.Where(s => s.Balance < -0.01m);
            }
            else if (balanceFilter == "settled")
            {
                query = query.Where(s => s.Balance >= -0.01m && s.Balance <= 0.01m);
            }

            // KPIs globales (sobre todos los proveedores)
            var allBalances = await _context.Suppliers
                .AsNoTracking()
                .Select(s => new { s.IsActive, s.Balance })
                .ToListAsync();

            ViewBag.TotalDebt = allBalances.Where(x => x.Balance > 0).Sum(x => x.Balance);
            ViewBag.TotalCredits = Math.Abs(allBalances.Where(x => x.Balance < 0).Sum(x => x.Balance));
            ViewBag.SuppliersWithDebtCount = allBalances.Count(x => x.Balance > 0.01m);
            ViewBag.ActiveSuppliersCount = allBalances.Count(x => x.IsActive);

            int totalItems = await query.CountAsync();
            var items = await query
                .OrderByDescending(s => s.Balance > 0)
                .ThenBy(s => s.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = q;
            ViewBag.StatusFilter = statusFilter;
            ViewBag.BalanceFilter = balanceFilter;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(items);
        }

        public async Task<IActionResult> Details(int? id, DateTime? fromDate, DateTime? toDate, string? tab)
        {
            if (id == null) return NotFound();

            var vm = await _accountService.BuildSupplierAccountDetailsAsync(id.Value, fromDate, toDate);
            if (vm == null) return NotFound();

            vm.Branches = await _branchContext.GetAccessibleBranchesAsync();
            vm.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.ActiveTab = string.IsNullOrWhiteSpace(tab) ? "ledger" : tab;

            return View(vm);
        }

        public async Task<IActionResult> AccountsPayable()
        {
            var currentBranchId = await _branchContext.GetCurrentBranchIdAsync();
            var vm = await _accountService.BuildAccountsPayableDashboardAsync(currentBranchId);
            ViewBag.CurrentBranch = await _branchContext.GetCurrentBranchAsync();
            return View(vm);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.SupplierPayments.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateCheckStatus(int lineId, CheckClearingStatus status)
        {
            var line = await _context.PaymentReceiptLines.FindAsync(lineId);
            if (line == null) return NotFound();

            line.CheckStatus = status;
            line.CheckClearedAt = status == CheckClearingStatus.Cleared ? DateTime.Now : null;
            await _context.SaveChangesAsync();

            TempData["Success"] = status == CheckClearingStatus.Cleared
                ? $"Cheque N° {line.CheckNumber} marcado como debitado / cobrado."
                : $"Estado del cheque N° {line.CheckNumber} actualizado.";

            return RedirectToAction(nameof(AccountsPayable));
        }

        [HttpGet]
        public async Task<IActionResult> PrintLedger(int id, DateTime? fromDate, DateTime? toDate)
        {
            var vm = await _accountService.BuildSupplierAccountDetailsAsync(id, fromDate, toDate);
            if (vm == null) return NotFound();
            return View(vm);
        }

        [HttpGet]
        public async Task<IActionResult> ExportLedgerExcel(int id, DateTime? fromDate, DateTime? toDate)
        {
            var vm = await _accountService.BuildSupplierAccountDetailsAsync(id, fromDate, toDate);
            if (vm == null) return NotFound();

            using var workbook = new XLWorkbook();
            var ws = workbook.Worksheets.Add("Cuenta Corriente");

            ws.Cell(1, 1).Value = $"ESTADO DE CUENTA - {vm.Supplier.Name}";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;

            ws.Cell(2, 1).Value = $"CUIT: {vm.Supplier.TaxId ?? "-"} | Emitido: {DateTime.Now:dd/MM/yyyy HH:mm}";
            if (fromDate.HasValue || toDate.HasValue)
            {
                ws.Cell(3, 1).Value = $"Período: {(fromDate?.ToString("dd/MM/yyyy") ?? "Inicio")} al {(toDate?.ToString("dd/MM/yyyy") ?? "Hoy")}";
            }

            int row = 5;
            string[] headers = { "Fecha", "Comprobante", "Detalle", "Sucursal", "Vencimiento", "Debe", "Haber", "Saldo Acumulado" };
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(row, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1e293b");
                cell.Style.Font.FontColor = XLColor.White;
            }
            row++;

            if (fromDate.HasValue)
            {
                ws.Cell(row, 1).Value = fromDate.Value.ToString("dd/MM/yyyy");
                ws.Cell(row, 2).Value = "SALDO ANTERIOR";
                ws.Cell(row, 3).Value = "Saldo acumulado al inicio del período";
                ws.Cell(row, 8).Value = vm.OpeningBalance;
                ws.Cell(row, 8).Style.NumberFormat.Format = "$#,##0.00";
                ws.Row(row).Style.Font.Italic = true;
                row++;
            }

            foreach (var item in vm.LedgerRows)
            {
                ws.Cell(row, 1).Value = item.Date.ToString("dd/MM/yyyy");
                ws.Cell(row, 2).Value = item.DocumentLabel;
                ws.Cell(row, 3).Value = item.Description;
                ws.Cell(row, 4).Value = item.BranchCode ?? "-";
                ws.Cell(row, 5).Value = item.DueDate?.ToString("dd/MM/yyyy") ?? "-";
                if (item.Debit > 0)
                {
                    ws.Cell(row, 6).Value = item.Debit;
                    ws.Cell(row, 6).Style.NumberFormat.Format = "$#,##0.00";
                }
                if (item.Credit > 0)
                {
                    ws.Cell(row, 7).Value = item.Credit;
                    ws.Cell(row, 7).Style.NumberFormat.Format = "$#,##0.00";
                }
                ws.Cell(row, 8).Value = item.RunningBalance;
                ws.Cell(row, 8).Style.NumberFormat.Format = "$#,##0.00";
                row++;
            }

            row++;
            ws.Cell(row, 5).Value = "SALDO ACTUAL:";
            ws.Cell(row, 5).Style.Font.Bold = true;
            ws.Cell(row, 6).Value = vm.LedgerRows.Sum(r => r.Debit);
            ws.Cell(row, 6).Style.NumberFormat.Format = "$#,##0.00";
            ws.Cell(row, 6).Style.Font.Bold = true;
            ws.Cell(row, 7).Value = vm.LedgerRows.Sum(r => r.Credit);
            ws.Cell(row, 7).Style.NumberFormat.Format = "$#,##0.00";
            ws.Cell(row, 7).Style.Font.Bold = true;
            ws.Cell(row, 8).Value = vm.CurrentBalance;
            ws.Cell(row, 8).Style.NumberFormat.Format = "$#,##0.00";
            ws.Cell(row, 8).Style.Font.Bold = true;

            ws.Columns().AdjustToContents();

            using var stream = new MemoryStream();
            workbook.SaveAs(stream);
            var safeName = string.Join("_", vm.Supplier.Name.Split(Path.GetInvalidFileNameChars()));
            return File(stream.ToArray(),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"CuentaCorriente_{safeName}_{DateTime.Now:yyyyMMdd}.xlsx");
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddAdjustment(
            int supplierId,
            DateTime date,
            SupplierAdjustmentType type,
            decimal amount,
            string concept,
            string? notes,
            int? branchId)
        {
            if (amount <= 0 || string.IsNullOrWhiteSpace(concept))
            {
                TempData["Error"] = "Debe indicar un monto mayor a 0 y un concepto válido.";
                return RedirectToAction(nameof(Details), new { id = supplierId });
            }

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(branchId);

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                _context.SupplierAccountAdjustments.Add(new SupplierAccountAdjustment
                {
                    SupplierId = supplierId,
                    BranchId = targetBranchId,
                    Date = date,
                    Type = type,
                    Amount = Math.Round(amount, 2),
                    Concept = concept.Trim(),
                    Notes = notes?.Trim(),
                    UserId = user?.Id,
                    CreatedAt = DateTime.Now
                });

                await _context.SaveChangesAsync();
                await _accountService.RecalculateSupplierBalanceAsync(supplierId, saveChanges: true);
                await tx.CommitAsync();

                TempData["Success"] = "Ajuste de cuenta corriente registrado correctamente.";
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                TempData["Error"] = "Error al registrar el ajuste: " + ex.Message;
            }

            return RedirectToAction(nameof(Details), new { id = supplierId });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Delete)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteAdjustment(int id)
        {
            var adj = await _context.SupplierAccountAdjustments.FindAsync(id);
            if (adj == null) return NotFound();
            int supplierId = adj.SupplierId;

            using var tx = await _context.Database.BeginTransactionAsync();
            try
            {
                _context.SupplierAccountAdjustments.Remove(adj);
                await _context.SaveChangesAsync();
                await _accountService.RecalculateSupplierBalanceAsync(supplierId, saveChanges: true);
                await tx.CommitAsync();
                TempData["Success"] = "Ajuste eliminado y saldo recalculado.";
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                TempData["Error"] = "No se pudo eliminar el ajuste: " + ex.Message;
            }

            return RedirectToAction(nameof(Details), new { id = supplierId });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RecalculateBalance(int id)
        {
            decimal newBal = await _accountService.RecalculateSupplierBalanceAsync(id, saveChanges: true);
            TempData["Success"] = $"Saldo recalculado con éxito: {newBal:C2}";
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpGet]
        public async Task<IActionResult> GetPaymentInfo(int id)
        {
            var supplier = await _context.Suppliers
                .AsNoTracking()
                .Include(s => s.TaxCondition)
                .FirstOrDefaultAsync(s => s.Id == id);
            if (supplier == null) return NotFound();

            var unpaidPurchases = await _context.Purchases
                .AsNoTracking()
                .Include(p => p.Branch)
                .Where(p => p.SupplierId == id &&
                            p.Status == PurchaseStatus.Received &&
                            p.DocumentType != PurchaseDocumentType.CreditNote &&
                            p.TotalAmount > p.PaidAmount + 0.005m)
                .OrderBy(p => p.DueDate ?? p.InvoiceDate)
                .Select(p => new
                {
                    p.Id,
                    DocumentLabel = (p.DocumentType == PurchaseDocumentType.DebitNote ? "ND" : "FC") +
                                    (string.IsNullOrEmpty(p.VoucherLetter) ? "" : " " + p.VoucherLetter) +
                                    " " + (p.ReferenceNumber ?? $"#{p.Id}"),
                    InvoiceDate = (p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date).ToString("dd/MM/yyyy"),
                    DueDate = p.DueDate.HasValue ? p.DueDate.Value.ToString("dd/MM/yyyy") : "-",
                    IsOverdue = p.DueDate.HasValue && p.DueDate.Value.Date < DateTime.Today,
                    BranchCode = p.Branch != null ? p.Branch.Code : "-",
                    p.TotalAmount,
                    p.PaidAmount,
                    PendingAmount = Math.Round(p.TotalAmount - p.PaidAmount, 2)
                })
                .ToListAsync();

            return Json(new
            {
                supplier.Id,
                supplier.Name,
                supplier.TaxId,
                TaxCondition = supplier.TaxCondition?.Name,
                supplier.Balance,
                supplier.BankName,
                supplier.CbuCvu,
                supplier.BankAlias,
                supplier.DefaultPaymentTermDays,
                UnpaidPurchases = unpaidPurchases
            });
        }

        [HttpGet]
        public async Task<IActionResult> LookupCuit(string cuit, int? excludeId = null)
        {
            string cleanCuit = NormalizeTaxId(cuit);
            if (cleanCuit.Length == 11)
            {
                var dup = await FindDuplicateSupplierByTaxIdAsync(cleanCuit, excludeId);
                if (dup != null)
                {
                    string stateText = dup.IsActive ? "" : " (inactivo)";
                    return Json(new
                    {
                        success = false,
                        alreadyExists = true,
                        existingId = dup.Id,
                        message = $"Este CUIT ya está registrado para el proveedor \"{dup.Name}\"{stateText}. No se permiten CUIT duplicados."
                    });
                }

                // Si ya existe como Cliente sin vincular, precargar directo desde Clientes (sin volver a cargar ni consultar ARCA)
                var existingCust = await _entityRoleService.FindUnlinkedCustomerByCuitAsync(cleanCuit);
                if (existingCust != null)
                {
                    return Json(new
                    {
                        success = true,
                        fromExistingRole = "Customer",
                        existingCustomerId = existingCust.Id,
                        cuit = FormatTaxId(cleanCuit),
                        name = existingCust.Name,
                        address = existingCust.Address,
                        locality = existingCust.Locality,
                        email = existingCust.Email,
                        phone = existingCust.Phone,
                        taxCondition = existingCust.TaxCondition?.Name ?? "Importado desde Cliente",
                        taxConditionId = existingCust.TaxConditionId
                    });
                }
            }

            var arcaService = HttpContext.RequestServices.GetRequiredService<IElectronicInvoicingService>();
            var info = await arcaService.LookupCuitAsync(cuit);
            if (!info.Success)
            {
                return Json(new { success = false, message = info.ErrorMessage });
            }

            int? matchedTaxConditionId = null;
            var taxConditions = await _context.TaxConditions.Where(t => t.IsActive).ToListAsync();
            var targetLower = (info.TaxCondition ?? "").ToLowerInvariant();
            var matched = taxConditions.FirstOrDefault(t =>
                (targetLower.Contains("inscripto") && t.Name.ToLower().Contains("inscripto")) ||
                (targetLower.Contains("monotribut") && t.Name.ToLower().Contains("monotribut")) ||
                (targetLower.Contains("exento") && t.Name.ToLower().Contains("exento")) ||
                (targetLower.Contains("consumidor") && t.Name.ToLower().Contains("consumidor")));
            if (matched != null) matchedTaxConditionId = matched.Id;

            return Json(new
            {
                success = true,
                cuit = info.Cuit,
                name = info.Name,
                address = info.Address,
                locality = info.Locality,
                taxCondition = info.TaxCondition,
                taxConditionId = matchedTaxConditionId
            });
        }

        [Authorize(Policy = Permissions.Suppliers.Create)]
        public async Task<IActionResult> Create()
        {
            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            return View(new Supplier { IsActive = true });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Supplier supplier, bool alsoCustomer = false)
        {
            string cleanTaxId = NormalizeTaxId(supplier.TaxId);
            if (!string.IsNullOrEmpty(cleanTaxId))
            {
                var dup = await FindDuplicateSupplierByTaxIdAsync(cleanTaxId, null);
                if (dup != null)
                {
                    string stateText = dup.IsActive ? "" : " (dado de baja — podés reactivarlo desde Editar)";
                    ModelState.AddModelError(nameof(supplier.TaxId),
                        $"Ya existe un proveedor con el CUIT {supplier.TaxId}: \"{dup.Name}\"{stateText}.");
                }
            }

            if (ModelState.IsValid)
            {
                supplier.TaxId = string.IsNullOrEmpty(cleanTaxId) ? null : FormatTaxId(cleanTaxId);
                supplier.Balance = 0; // Saldo inicial siempre vía ajuste auditado
                _context.Add(supplier);
                await _context.SaveChangesAsync();

                if (alsoCustomer)
                {
                    await _entityRoleService.EnableAsCustomerAsync(supplier.Id);
                    TempData["Success"] = $"Proveedor \"{supplier.Name}\" creado y habilitado también como Cliente.";
                }
                else
                {
                    TempData["Success"] = $"Proveedor \"{supplier.Name}\" creado correctamente.";
                }
                return RedirectToAction(nameof(Index));
            }
            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            ViewBag.AlsoCustomer = alsoCustomer;
            return View(supplier);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Create)]
        public async Task<IActionResult> CreateAjax([FromBody] Supplier supplier)
        {
            string cleanTaxId = NormalizeTaxId(supplier.TaxId);
            if (!string.IsNullOrEmpty(cleanTaxId))
            {
                var dup = await FindDuplicateSupplierByTaxIdAsync(cleanTaxId, null);
                if (dup != null)
                {
                    return Json(new
                    {
                        success = false,
                        existingId = dup.Id,
                        existingName = dup.Name,
                        message = $"Ya existe un proveedor con ese CUIT: \"{dup.Name}\". Seleccionalo del listado."
                    });
                }
            }

            if (ModelState.IsValid)
            {
                supplier.TaxId = string.IsNullOrEmpty(cleanTaxId) ? null : FormatTaxId(cleanTaxId);
                supplier.IsActive = true;
                supplier.Balance = 0;
                _context.Add(supplier);
                await _context.SaveChangesAsync();
                return Json(new
                {
                    success = true,
                    id = supplier.Id,
                    name = supplier.Name,
                    defaultPaymentTermDays = supplier.DefaultPaymentTermDays,
                    taxId = supplier.TaxId
                });
            }
            return Json(new { success = false, message = "Datos inválidos. El nombre es obligatorio." });
        }

        [Authorize(Policy = Permissions.Suppliers.Edit)]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();
            var supplier = await _context.Suppliers
                .Include(s => s.LinkedCustomer)
                .FirstOrDefaultAsync(s => s.Id == id);
            if (supplier == null) return NotFound();
            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            return View(supplier);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = Permissions.Suppliers.Edit)]
        public async Task<IActionResult> Edit(int id, Supplier supplier, bool alsoCustomer = false)
        {
            if (id != supplier.Id) return NotFound();

            string cleanTaxId = NormalizeTaxId(supplier.TaxId);
            if (!string.IsNullOrEmpty(cleanTaxId))
            {
                var dup = await FindDuplicateSupplierByTaxIdAsync(cleanTaxId, id);
                if (dup != null)
                {
                    ModelState.AddModelError(nameof(supplier.TaxId),
                        $"Ya existe otro proveedor con el CUIT {supplier.TaxId}: \"{dup.Name}\".");
                }
            }

            if (ModelState.IsValid)
            {
                var existing = await _context.Suppliers.FindAsync(id);
                if (existing == null) return NotFound();

                // Actualizar SOLO campos editables — NUNCA sobrescribir Balance
                existing.Name = supplier.Name;
                existing.TaxId = string.IsNullOrEmpty(cleanTaxId) ? null : FormatTaxId(cleanTaxId);
                existing.ContactPerson = supplier.ContactPerson;
                existing.City = supplier.City;
                existing.Address = supplier.Address;
                existing.Phone = supplier.Phone;
                existing.Email = supplier.Email;
                existing.TaxConditionId = supplier.TaxConditionId;
                existing.BankName = supplier.BankName;
                existing.CbuCvu = supplier.CbuCvu;
                existing.BankAlias = supplier.BankAlias;
                existing.DefaultPaymentTermDays = supplier.DefaultPaymentTermDays;
                existing.CreditLimit = supplier.CreditLimit;
                existing.Notes = supplier.Notes;
                existing.IsActive = supplier.IsActive;

                await _context.SaveChangesAsync();

                if (alsoCustomer && !existing.LinkedCustomerId.HasValue)
                {
                    await _entityRoleService.EnableAsCustomerAsync(existing.Id);
                }
                else if (existing.LinkedCustomerId.HasValue)
                {
                    await _entityRoleService.SyncFromSupplierToCustomerAsync(existing);
                }

                TempData["Success"] = $"Proveedor \"{existing.Name}\" actualizado correctamente.";
                return RedirectToAction(nameof(Details), new { id = existing.Id });
            }

            ViewBag.TaxConditions = await _context.TaxConditions.Where(v => v.IsActive).ToListAsync();
            return View(supplier);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EnableAsCustomer(int id)
        {
            var cust = await _entityRoleService.EnableAsCustomerAsync(id);
            TempData["Success"] = $"\"{cust.Name}\" ahora está habilitado también como Cliente (#{cust.InternalCode}).";
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.SupplierPayments.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CompensateBalances(
            int supplierId,
            decimal amount,
            int? branchId,
            string? notes,
            List<int>? selectedPurchaseIds)
        {
            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync(branchId);

            var res = await _entityRoleService.CompensateBalancesAsync(
                supplierId,
                amount,
                targetBranchId,
                user?.Id,
                notes,
                selectedPurchaseIds);

            if (res.Success)
                TempData["Success"] = res.Message;
            else
                TempData["Error"] = res.Message;

            return RedirectToAction(nameof(Details), new { id = supplierId });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Suppliers.Delete)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var supplier = await _context.Suppliers.FindAsync(id);
            if (supplier != null)
            {
                supplier.IsActive = false; // Soft delete
                await _context.SaveChangesAsync();
                TempData["Success"] = $"Proveedor \"{supplier.Name}\" dado de baja.";
            }
            return RedirectToAction(nameof(Index));
        }

        private static string NormalizeTaxId(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return new string(value.Where(char.IsDigit).ToArray());
        }

        private static string FormatTaxId(string digits) =>
            digits.Length == 11 ? $"{digits[..2]}-{digits.Substring(2, 8)}-{digits[10]}" : digits;

        private async Task<Supplier?> FindDuplicateSupplierByTaxIdAsync(string cleanTaxId, int? excludeId)
        {
            if (string.IsNullOrEmpty(cleanTaxId)) return null;
            return await _context.Suppliers
                .AsNoTracking()
                .Where(s => (!excludeId.HasValue || s.Id != excludeId.Value) && s.TaxId != null && s.TaxId != "")
                .Where(s => s.TaxId!.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanTaxId)
                .FirstOrDefaultAsync();
        }
    }
}
