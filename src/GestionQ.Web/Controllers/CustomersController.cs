using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using GestionQ.Infrastructure.Data;
using GestionQ.Domain.Entities;
using GestionQ.Web.Models;
using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Customers.View)]
    public class CustomersController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly IWebHostEnvironment _hostEnvironment;
        private readonly Services.IEntityRoleService _entityRoleService;

        public CustomersController(
            ApplicationDbContext context,
            IWebHostEnvironment hostEnvironment,
            Services.IEntityRoleService entityRoleService)
        {
            _context = context;
            _hostEnvironment = hostEnvironment;
            _entityRoleService = entityRoleService;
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
