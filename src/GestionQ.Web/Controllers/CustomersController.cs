using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using ClosedXML.Excel;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Web.Models;
using GestionQ.Web.Services;
using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Customers.View)]
    public class CustomersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _hostEnvironment;
        private readonly IEntityRoleService _entityRoleService;
        private readonly ICustomerAccountService _customerAccountService;
        private readonly IBranchContextService _branchContext;
        private readonly IAuditService _auditService;
        private readonly UserManager<IdentityUser> _userManager;
        private readonly IConfiguration _config;

        public CustomersController(
            ApplicationDbContext context,
            IWebHostEnvironment hostEnvironment,
            IEntityRoleService entityRoleService,
            ICustomerAccountService customerAccountService,
            IBranchContextService branchContext,
            IAuditService auditService,
            UserManager<IdentityUser> userManager,
            IConfiguration config)
        {
            _context = context;
            _hostEnvironment = hostEnvironment;
            _entityRoleService = entityRoleService;
            _customerAccountService = customerAccountService;
            _branchContext = branchContext;
            _auditService = auditService;
            _userManager = userManager;
            _config = config;
        }

        public async Task<IActionResult> Index(string? q, string? search, int page = 1, int pageSize = 50)
        {
            page = Math.Max(1, page);
            pageSize = pageSize is 25 or 50 or 100 ? pageSize : 50;
            string term = !string.IsNullOrWhiteSpace(q) ? q.Trim() : (search?.Trim() ?? string.Empty);

            var query = _context.Customers
                .AsNoTracking()
                .Include(c => c.TaxCondition)
                .Include(c => c.LinkedSupplier)
                .AsQueryable();

            if (!string.IsNullOrEmpty(term))
            {
                query = query.Where(c => c.Name.Contains(term) ||
                                       (c.InternalCode != null && c.InternalCode.Contains(term)) ||
                                       (c.Dni != null && c.Dni.Contains(term)) ||
                                       (c.Cuit != null && c.Cuit.Contains(term)));
            }

            int totalItems = await query.CountAsync();
            var items = await query
                .OrderBy(c => c.Name)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            ViewBag.SearchQuery = term;
            ViewBag.Pagination = new PaginationViewModel { CurrentPage = page, PageSize = pageSize, TotalItems = totalItems };
            return View(items);
        }

        [Authorize(Policy = Permissions.Customers.Create)]
        public async Task<IActionResult> Create()
        {
            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name");
            return View(new CustomerViewModel());
        }

        [HttpGet]
        public async Task<IActionResult> LookupCuit(string cuit, int? excludeId = null)
        {
            string cleanCuit = NormalizeDoc(cuit);
            if (cleanCuit.Length == 11)
            {
                var dup = await FindDuplicateCustomerByCuitAsync(cleanCuit, excludeId);
                if (dup != null)
                {
                    return Json(new
                    {
                        success = false,
                        alreadyExists = true,
                        existingId = dup.Id,
                        message = $"Este CUIT ya está registrado para el cliente \"{dup.Name}\" (#{dup.InternalCode}). No se permiten CUIT duplicados."
                    });
                }

                // Si ya existe como Proveedor sin vincular, precargar directo desde Proveedores (sin volver a tipear ni consultar ARCA)
                var existingSup = await _entityRoleService.FindUnlinkedSupplierByCuitAsync(cleanCuit);
                if (existingSup != null)
                {
                    return Json(new
                    {
                        success = true,
                        fromExistingRole = "Supplier",
                        existingSupplierId = existingSup.Id,
                        cuit = cleanCuit,
                        name = existingSup.Name,
                        address = existingSup.Address,
                        locality = existingSup.City,
                        email = existingSup.Email,
                        phone = existingSup.Phone,
                        taxCondition = existingSup.TaxCondition?.Name ?? "Importado desde Proveedor",
                        taxConditionId = existingSup.TaxConditionId,
                        bankName = existingSup.BankName,
                        cbuCvu = existingSup.CbuCvu,
                        bankAlias = existingSup.BankAlias,
                        defaultPaymentTermDays = existingSup.DefaultPaymentTermDays
                    });
                }
            }

            var arcaService = HttpContext.RequestServices.GetRequiredService<GestionQ.Infrastructure.Services.IElectronicInvoicingService>();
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

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Create)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(CustomerViewModel model)
        {
            string cleanCuit = NormalizeDoc(model.Cuit);
            string cleanDni = NormalizeDoc(model.Dni);

            if (!string.IsNullOrEmpty(cleanCuit))
            {
                var dupCuit = await FindDuplicateCustomerByCuitAsync(cleanCuit, null);
                if (dupCuit != null)
                {
                    ModelState.AddModelError(nameof(model.Cuit),
                        $"Ya existe un cliente con el CUIT {model.Cuit}: \"{dupCuit.Name}\" (#{dupCuit.InternalCode}).");
                }
            }

            if (!string.IsNullOrEmpty(cleanDni))
            {
                var dupDni = await FindDuplicateCustomerByDniAsync(cleanDni, null);
                if (dupDni != null)
                {
                    ModelState.AddModelError(nameof(model.Dni),
                        $"Ya existe un cliente con el DNI {model.Dni}: \"{dupDni.Name}\" (#{dupDni.InternalCode}).");
                }
            }

            if (ModelState.IsValid)
            {
                // Generate autoincremental internal code
                int maxCode = 0;
                var codes = await _context.Customers.Select(c => c.InternalCode).ToListAsync();
                foreach (var codeStr in codes)
                {
                    if (int.TryParse(codeStr, out int code))
                    {
                        if (code > maxCode) maxCode = code;
                    }
                }
                string newCode = (maxCode + 1).ToString("D5");

                var customer = new Customer
                {
                    Name = model.Name,
                    Email = model.Email,
                    Phone = model.Phone,
                    Dni = string.IsNullOrEmpty(cleanDni) ? null : cleanDni,
                    Cuit = string.IsNullOrEmpty(cleanCuit) ? null : cleanCuit,
                    TaxConditionId = model.TaxConditionId,
                    Address = model.Address,
                    Locality = model.Locality,
                    IsActive = model.IsActive,
                    InternalCode = newCode,
                    Balance = model.Balance
                };

                if (model.ImageFile != null)
                {
                    customer.ImageUrl = await SaveImage(model.ImageFile);
                }

                _context.Add(customer);
                await _context.SaveChangesAsync();

                if (model.AlsoSupplier)
                {
                    await _entityRoleService.EnableAsSupplierAsync(customer.Id, new Services.SupplierExtraInfoDto
                    {
                        BankName = model.SupplierBankName,
                        CbuCvu = model.SupplierCbuCvu,
                        BankAlias = model.SupplierBankAlias,
                        DefaultPaymentTermDays = model.SupplierDefaultPaymentTermDays
                    });
                    TempData["Success"] = $"Cliente \"{customer.Name}\" creado y habilitado también como Proveedor.";
                }
                else
                {
                    TempData["Success"] = $"Cliente \"{customer.Name}\" creado correctamente.";
                }
                return RedirectToAction(nameof(Index));
            }
            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name", model.TaxConditionId);
            return View(model);
        }

        [Authorize(Policy = Permissions.Customers.Edit)]
        public async Task<IActionResult> Edit(int? id)
        {
            if (id == null) return NotFound();
            var customer = await _context.Customers
                .Include(c => c.LinkedSupplier)
                .FirstOrDefaultAsync(c => c.Id == id);
            if (customer == null) return NotFound();

            var model = new CustomerViewModel
            {
                Id = customer.Id,
                Name = customer.Name,
                Email = customer.Email,
                Phone = customer.Phone,
                Dni = customer.Dni,
                Cuit = customer.Cuit,
                TaxConditionId = customer.TaxConditionId,
                Address = customer.Address,
                Locality = customer.Locality,
                IsActive = customer.IsActive,
                InternalCode = customer.InternalCode,
                ImageUrl = customer.ImageUrl,
                Balance = customer.Balance,
                AlsoSupplier = customer.LinkedSupplier != null,
                LinkedSupplierId = customer.LinkedSupplier?.Id,
                LinkedSupplierBalance = customer.LinkedSupplier?.Balance ?? 0m,
                SupplierBankName = customer.LinkedSupplier?.BankName,
                SupplierCbuCvu = customer.LinkedSupplier?.CbuCvu,
                SupplierBankAlias = customer.LinkedSupplier?.BankAlias,
                SupplierDefaultPaymentTermDays = customer.LinkedSupplier?.DefaultPaymentTermDays ?? 0
            };

            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name", model.TaxConditionId);
            return View(model);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [Authorize(Policy = Permissions.Customers.Edit)]
        public async Task<IActionResult> Edit(int id, CustomerViewModel model)
        {
            if (id != model.Id) return NotFound();

            string cleanCuit = NormalizeDoc(model.Cuit);
            string cleanDni = NormalizeDoc(model.Dni);

            if (!string.IsNullOrEmpty(cleanCuit))
            {
                var dupCuit = await FindDuplicateCustomerByCuitAsync(cleanCuit, id);
                if (dupCuit != null)
                {
                    ModelState.AddModelError(nameof(model.Cuit),
                        $"Ya existe otro cliente con el CUIT {model.Cuit}: \"{dupCuit.Name}\" (#{dupCuit.InternalCode}).");
                }
            }

            if (!string.IsNullOrEmpty(cleanDni))
            {
                var dupDni = await FindDuplicateCustomerByDniAsync(cleanDni, id);
                if (dupDni != null)
                {
                    ModelState.AddModelError(nameof(model.Dni),
                        $"Ya existe otro cliente con el DNI {model.Dni}: \"{dupDni.Name}\" (#{dupDni.InternalCode}).");
                }
            }

            if (ModelState.IsValid)
            {
                try
                {
                    var customer = await _context.Customers.FindAsync(id);
                    if (customer == null) return NotFound();

                    customer.Name = model.Name;
                    customer.Email = model.Email;
                    customer.Phone = model.Phone;
                    customer.Dni = string.IsNullOrEmpty(cleanDni) ? null : cleanDni;
                    customer.Cuit = string.IsNullOrEmpty(cleanCuit) ? null : cleanCuit;
                    customer.TaxConditionId = model.TaxConditionId;
                    customer.Address = model.Address;
                    customer.Locality = model.Locality;
                    customer.IsActive = model.IsActive;
                    customer.InternalCode = model.InternalCode;
                    customer.Balance = model.Balance;

                    if (model.ImageFile != null)
                    {
                        // Delete old image if exists
                        if (!string.IsNullOrEmpty(customer.ImageUrl))
                        {
                            var oldPath = Path.Combine(_hostEnvironment.WebRootPath, customer.ImageUrl.TrimStart('/'));
                            if (System.IO.File.Exists(oldPath)) System.IO.File.Delete(oldPath);
                        }
                        customer.ImageUrl = await SaveImage(model.ImageFile);
                    }

                    _context.Update(customer);
                    await _context.SaveChangesAsync();

                    if (model.AlsoSupplier)
                    {
                        await _entityRoleService.EnableAsSupplierAsync(customer.Id, new Services.SupplierExtraInfoDto
                        {
                            BankName = model.SupplierBankName,
                            CbuCvu = model.SupplierCbuCvu,
                            BankAlias = model.SupplierBankAlias,
                            DefaultPaymentTermDays = model.SupplierDefaultPaymentTermDays
                        });
                    }
                    else
                    {
                        await _entityRoleService.SyncFromCustomerToSupplierAsync(customer);
                    }

                    TempData["Success"] = $"Cliente \"{customer.Name}\" actualizado correctamente.";
                }
                catch (DbUpdateConcurrencyException)
                {
                    if (!CustomerExists(model.Id)) return NotFound();
                    else throw;
                }
                return RedirectToAction(nameof(Index));
            }
            ViewBag.TaxConditions = new Microsoft.AspNetCore.Mvc.Rendering.SelectList(await _context.TaxConditions.Where(t => t.IsActive).ToListAsync(), "Id", "Name", model.TaxConditionId);
            return View(model);
        }

        public async Task<IActionResult> Details(int id, DateTime? fromDate, DateTime? toDate, string? tab)
        {
            var vm = await _customerAccountService.BuildCustomerAccountDetailsAsync(id, fromDate, toDate);
            if (vm == null) return NotFound();

            vm.Branches = await _branchContext.GetAccessibleBranchesAsync();
            vm.DefaultBranchId = await _branchContext.GetEffectiveWriteBranchIdAsync();
            ViewBag.ActiveTab = string.IsNullOrWhiteSpace(tab) ? "ledger" : tab;
            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            return View(vm);
        }

        public async Task<IActionResult> AccountsReceivable()
        {
            var currentBranch = await _branchContext.GetCurrentBranchAsync();
            var vm = await _customerAccountService.BuildAccountsReceivableDashboardAsync(currentBranch?.Id);
            ViewBag.CurrentBranch = currentBranch;
            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            return View(vm);
        }

        public async Task<IActionResult> PrintLedger(int id, DateTime? fromDate, DateTime? toDate)
        {
            var vm = await _customerAccountService.BuildCustomerAccountDetailsAsync(id, fromDate, toDate);
            if (vm == null) return NotFound();

            ViewBag.CompanyName = _config["CompanyInfo:FantasyName"] ?? _config["CompanyInfo:Name"] ?? "GestionQ";
            ViewBag.CompanyCuit = _config["CompanyInfo:Cuit"] ?? "";
            ViewBag.CompanyAddress = _config["CompanyInfo:Address"] ?? "";
            return View(vm);
        }

        public async Task<IActionResult> ExportLedgerExcel(int id, DateTime? fromDate, DateTime? toDate)
        {
            var vm = await _customerAccountService.BuildCustomerAccountDetailsAsync(id, fromDate, toDate);
            if (vm == null) return NotFound();

            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add("Cuenta Corriente");

            ws.Cell(1, 1).Value = $"Resumen Cuenta Corriente - {vm.Customer.Name}";
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(2, 1).Value = $"CUIT/DNI: {vm.Customer.Cuit ?? vm.Customer.Dni ?? "-"} | Emitido: {DateTime.Now:dd/MM/yyyy HH:mm}";

            string[] headers = { "Fecha", "Comprobante", "Detalle", "Suc.", "Debe (Deuda)", "Haber (Pago)", "Saldo Deudor", "Estado" };
            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(4, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
                cell.Style.Font.FontColor = XLColor.White;
            }

            int row = 5;
            if (vm.FromDate.HasValue)
            {
                ws.Cell(row, 1).Value = vm.FromDate.Value.ToString("dd/MM/yyyy");
                ws.Cell(row, 2).Value = "SALDO ANTERIOR";
                ws.Cell(row, 7).Value = vm.OpeningDebt;
                ws.Cell(row, 7).Style.NumberFormat.Format = "$ #,##0.00";
                ws.Row(row).Style.Font.Bold = true;
                row++;
            }

            foreach (var r in vm.LedgerRows)
            {
                ws.Cell(row, 1).Value = r.Date.ToString("dd/MM/yyyy");
                ws.Cell(row, 2).Value = r.DocumentLabel;
                ws.Cell(row, 3).Value = r.Description;
                ws.Cell(row, 4).Value = r.BranchCode ?? "-";
                ws.Cell(row, 5).Value = r.Debit;
                ws.Cell(row, 6).Value = r.Credit;
                ws.Cell(row, 7).Value = r.RunningDebt;
                ws.Cell(row, 8).Value = r.StatusBadge ?? "";
                for (int col = 5; col <= 7; col++)
                    ws.Cell(row, col).Style.NumberFormat.Format = "$ #,##0.00";
                row++;
            }

            ws.Cell(row + 1, 6).Value = "SALDO ACTUAL:";
            ws.Cell(row + 1, 6).Style.Font.Bold = true;
            ws.Cell(row + 1, 7).Value = vm.CurrentDebt;
            ws.Cell(row + 1, 7).Style.Font.Bold = true;
            ws.Cell(row + 1, 7).Style.NumberFormat.Format = "$ #,##0.00";
            ws.Columns().AdjustToContents();

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            string safeName = new string(vm.Customer.Name.Where(ch => char.IsLetterOrDigit(ch) || ch == ' ').ToArray()).Replace(' ', '_');
            return File(ms.ToArray(), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", $"CtaCte_Cliente_{safeName}_{DateTime.Now:yyyyMMdd}.xlsx");
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> AddAdjustment(
            int customerId,
            DateTime date,
            CustomerAdjustmentType type,
            decimal amount,
            string concept,
            string? notes,
            int? branchId)
        {
            if (amount <= 0m || string.IsNullOrWhiteSpace(concept))
            {
                TempData["Error"] = "Debe indicar un importe mayor a $0 y un concepto.";
                return RedirectToAction(nameof(Details), new { id = customerId });
            }

            var customer = await _context.Customers.FindAsync(customerId);
            if (customer == null) return NotFound();

            var user = await _userManager.GetUserAsync(User);
            int targetBranchId = branchId ?? await _branchContext.GetEffectiveWriteBranchIdAsync();

            var adj = new CustomerAccountAdjustment
            {
                CustomerId = customerId,
                BranchId = targetBranchId,
                Date = date.Date,
                Type = type,
                Amount = Math.Round(amount, 2),
                Concept = concept.Trim(),
                Notes = notes?.Trim(),
                UserId = user?.Id,
                CreatedAt = DateTime.Now
            };

            _context.CustomerAccountAdjustments.Add(adj);
            // Debit / InitialDebt resta Balance (cliente nos debe más); Credit suma Balance
            decimal delta = type == CustomerAdjustmentType.Credit ? adj.Amount : -adj.Amount;
            customer.Balance = Math.Round(customer.Balance + delta, 2);

            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Clientes",
                "AjusteCtaCte",
                $"Ajuste ({type}) de ${adj.Amount:N2} en Cta. Cte. de {customer.Name}: {adj.Concept}",
                entityName: "CustomerAccountAdjustment",
                entityId: adj.Id.ToString(),
                severity: "Warning",
                branchId: targetBranchId);

            TempData["Success"] = "Ajuste de cuenta corriente registrado correctamente.";
            return RedirectToAction(nameof(Details), new { id = customerId });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteAdjustment(int id)
        {
            var adj = await _context.CustomerAccountAdjustments
                .Include(a => a.Customer)
                .FirstOrDefaultAsync(a => a.Id == id);
            if (adj == null) return NotFound();

            int customerId = adj.CustomerId;
            if (adj.Customer != null)
            {
                decimal reverseDelta = adj.Type == CustomerAdjustmentType.Credit ? -adj.Amount : adj.Amount;
                adj.Customer.Balance = Math.Round(adj.Customer.Balance + reverseDelta, 2);
            }

            _context.CustomerAccountAdjustments.Remove(adj);
            await _context.SaveChangesAsync();

            await _auditService.LogAsync(
                "Clientes",
                "EliminarAjusteCtaCte",
                $"Ajuste eliminado (${adj.Amount:N2}) en Cta. Cte. de {adj.Customer?.Name}: {adj.Concept}",
                entityName: "CustomerAccountAdjustment",
                entityId: id.ToString(),
                severity: "Warning",
                branchId: adj.BranchId);

            TempData["Success"] = "Ajuste eliminado y saldo actualizado.";
            return RedirectToAction(nameof(Details), new { id = customerId });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> RecalculateBalance(int id)
        {
            decimal bal = await _customerAccountService.RecalculateCustomerBalanceAsync(id, saveChanges: true);
            TempData["Success"] = $"Saldo recalculado desde comprobantes: ${bal:N2}.";
            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CompensateBalances(int id, decimal amount, string? notes)
        {
            var customer = await _context.Customers
                .Include(c => c.LinkedSupplier)
                .FirstOrDefaultAsync(c => c.Id == id);

            if (customer?.LinkedSupplier == null)
            {
                TempData["Error"] = "Este cliente no tiene un Proveedor vinculado.";
                return RedirectToAction(nameof(Details), new { id });
            }

            var user = await _userManager.GetUserAsync(User);
            int branchId = await _branchContext.GetEffectiveWriteBranchIdAsync();

            var res = await _entityRoleService.CompensateBalancesAsync(
                customer.LinkedSupplier.Id,
                amount,
                branchId,
                user?.Id,
                notes);

            if (res.Success)
            {
                await _auditService.LogAsync(
                    "Clientes",
                    "CompensacionSaldos",
                    $"Compensación Cliente↔Proveedor de ${amount:N2} ({res.ReceiptNumber}) para {customer.Name}",
                    entityName: "Customer",
                    entityId: id.ToString(),
                    severity: "Info",
                    branchId: branchId);
                TempData["Success"] = res.Message;
            }
            else
            {
                TempData["Error"] = res.Message;
            }

            return RedirectToAction(nameof(Details), new { id });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> EnableAsSupplier(int id)
        {
            var sup = await _entityRoleService.EnableAsSupplierAsync(id);
            TempData["Success"] = $"\"{sup.Name}\" ahora está habilitado también como Proveedor (datos sincronizados).";
            return RedirectToAction("Details", "Suppliers", new { id = sup.Id });
        }

        private async Task<string> SaveImage(IFormFile imageFile)
        {
            string uniqueFileName = Guid.NewGuid().ToString() + "_" + imageFile.FileName;
            string uploadsFolder = Path.Combine(_hostEnvironment.WebRootPath, "images", "customers");
            if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);
            string filePath = Path.Combine(uploadsFolder, uniqueFileName);
            using (var fileStream = new FileStream(filePath, FileMode.Create))
            {
                await imageFile.CopyToAsync(fileStream);
            }
            return "/images/customers/" + uniqueFileName;
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Customers.Delete)]
        public async Task<IActionResult> Delete(int id)
        {
            var customer = await _context.Customers.FindAsync(id);
            if (customer != null)
            {
                if (!string.IsNullOrEmpty(customer.ImageUrl))
                {
                    var path = Path.Combine(_hostEnvironment.WebRootPath, customer.ImageUrl.TrimStart('/'));
                    if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
                }
                _context.Customers.Remove(customer);
                await _context.SaveChangesAsync();
            }
            return RedirectToAction(nameof(Index));
        }

        private bool CustomerExists(int id)
        {
            return _context.Customers.Any(e => e.Id == id);
        }

        private static string NormalizeDoc(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return string.Empty;
            return new string(value.Where(char.IsDigit).ToArray());
        }

        private async Task<Customer?> FindDuplicateCustomerByCuitAsync(string cleanCuit, int? excludeId)
        {
            if (string.IsNullOrEmpty(cleanCuit)) return null;
            return await _context.Customers
                .AsNoTracking()
                .Where(c => (!excludeId.HasValue || c.Id != excludeId.Value) && c.Cuit != null && c.Cuit != "")
                .Where(c => c.Cuit!.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanCuit)
                .FirstOrDefaultAsync();
        }

        private async Task<Customer?> FindDuplicateCustomerByDniAsync(string cleanDni, int? excludeId)
        {
            if (string.IsNullOrEmpty(cleanDni)) return null;
            return await _context.Customers
                .AsNoTracking()
                .Where(c => (!excludeId.HasValue || c.Id != excludeId.Value) && c.Dni != null && c.Dni != "")
                .Where(c => c.Dni!.Replace("-", "").Replace(" ", "").Replace(".", "") == cleanDni)
                .FirstOrDefaultAsync();
        }
    }
}
