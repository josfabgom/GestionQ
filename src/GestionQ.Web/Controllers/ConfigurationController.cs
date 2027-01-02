using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using GestionQ.Domain.Entities;
using GestionQ.Web.Models;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.IO;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc.Rendering;

using GestionQ.Domain.Constants;

namespace GestionQ.Web.Controllers
{
    [Authorize(Policy = Permissions.Config.View)]
    public class ConfigurationController : Controller
    {
        private readonly IWebHostEnvironment _env;
        private readonly IConfiguration _config;
        private readonly GestionQ.Infrastructure.Data.ApplicationDbContext _context;
        private readonly GestionQ.Web.Services.ITunnelStateService _tunnelState;

        public ConfigurationController(
            IWebHostEnvironment env,
            IConfiguration config,
            GestionQ.Infrastructure.Data.ApplicationDbContext context,
            GestionQ.Web.Services.ITunnelStateService tunnelState)
        {
            _env = env;
            _config = config;
            _context = context;
            _tunnelState = tunnelState;
        }

        public IActionResult Index()
        {
            return View();
        }

        public IActionResult SystemSettings()
        {
            var connString = _config.GetConnectionString("DefaultConnection");
            var builder = new SqlConnectionStringBuilder(connString);

            var model = new ConfigurationViewModel
            {
                Server = builder.DataSource,
                Database = builder.InitialCatalog,
                User = builder.UserID,
                Password = builder.Password,
                CompanyName = _config["CompanyInfo:Name"] ?? "",
                CompanyFantasyName = _config["CompanyInfo:FantasyName"] ?? "",
                CompanyAddress = _config["CompanyInfo:Address"] ?? "",
                CompanyPhone = _config["CompanyInfo:Phone"] ?? "",
                CompanyEmail = _config["CompanyInfo:Email"] ?? "",
                CompanyCuit = _config["CompanyInfo:Cuit"] ?? "",
                CompanyTaxCondition = _config["CompanyInfo:TaxCondition"] ?? "",
                CompanyStartOfActivities = DateTime.TryParse(_config["CompanyInfo:StartOfActivities"], out var date) ? date : null,
                CompanyIIBB = _config["CompanyInfo:IIBB"] ?? "",
                JDataGateFolderPath = _config["Scale:JDataGateFolderPath"] ?? @"C:\JDataGate\IN\",
                UITheme = _config["UI:Theme"] ?? "violet",
                VpsSyncUrl = _config["VpsSyncUrl"] ?? "https://tudominio.com/api/sync",
                DashboardApiKey = _config["ApiKey"] ?? ""
            };

            var settingsDict = _context.SystemSettings.ToDictionary(s => s.Key, s => s.Value);

            model.CloudflareTunnelToken = settingsDict.GetValueOrDefault("Cloudflare_TunnelToken", "");
            model.CloudflarePublicDomain = settingsDict.GetValueOrDefault("Cloudflare_PublicDomain", "");
            ViewBag.TunnelUrl = _tunnelState.CurrentUrl;
            ViewBag.TunnelStatus = _tunnelState.Status;
            ViewBag.TunnelProvider = _tunnelState.Provider;

            model.SmtpHost = settingsDict.GetValueOrDefault("SmtpHost", "");
            model.SmtpPort = settingsDict.GetValueOrDefault("SmtpPort", "587");
            model.SmtpEmail = settingsDict.GetValueOrDefault("SmtpEmail", "");
            model.SmtpPassword = settingsDict.GetValueOrDefault("SmtpPassword", "");

            model.CloudFtpEnabled = settingsDict.GetValueOrDefault("Cloud_FtpEnabled") == "true";
            model.CloudFtpHost = settingsDict.GetValueOrDefault("Cloud_FtpHost", "");
            model.CloudFtpUser = settingsDict.GetValueOrDefault("Cloud_FtpUser", "");
            model.CloudFtpPassword = settingsDict.GetValueOrDefault("Cloud_FtpPassword", "");
            model.CloudFtpRemoteFolder = settingsDict.GetValueOrDefault("Cloud_FtpRemoteFolder", "/");
            model.CloudPublicDomain = settingsDict.GetValueOrDefault("Cloud_PublicDomain", "");
            model.UpdateManifestUrl = settingsDict.GetValueOrDefault("UpdateManifestUrl", "https://tudominio.com/updates/update_manifest.json");

            var setting = _context.SystemSettings.FirstOrDefault(s => s.Key == "NextInternalSupplierNumber");
            if (setting != null && int.TryParse(setting.Value, out var nextNum))
            {
                model.NextInternalSupplierNumber = nextNum;
            }
            else
            {
                model.NextInternalSupplierNumber = 1;
            }

            var defaultPmSetting = _context.SystemSettings.FirstOrDefault(s => s.Key == "DefaultPaymentMethodId");
            if (defaultPmSetting != null && int.TryParse(defaultPmSetting.Value, out var defaultPmId))
            {
                model.DefaultPaymentMethodId = defaultPmId;
            }

            ViewBag.PaymentMethods = new SelectList(_context.PaymentMethods.Where(p => p.IsActive).OrderBy(p => p.Name), "Id", "Name");

            return View(model);
        }

        public IActionResult Updates()
        {
            var historyPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "update_history.json");
            var history = new List<GestionQ.Web.Models.UpdateManifest>();
            if (System.IO.File.Exists(historyPath))
            {
                var json = System.IO.File.ReadAllText(historyPath);
                try {
                    history = JsonSerializer.Deserialize<List<GestionQ.Web.Models.UpdateManifest>>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                } catch { }
            }
            // Sort by release date descending
            history.Reverse();
            return View(history);
        }

        [HttpPost]
        public IActionResult LaunchUpdater()
        {
            try
            {
                var updaterPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GestionQ.AutoUpdater.exe");
                if (!System.IO.File.Exists(updaterPath))
                {
                    TempData["ErrorMessage"] = "No se encontró el actualizador automático en la carpeta del sistema.";
                    return RedirectToAction("Updates");
                }

                var settingsDict = _context.SystemSettings.ToDictionary(s => s.Key, s => s.Value);
                string manifestUrl = settingsDict.GetValueOrDefault("UpdateManifestUrl", "https://tudominio.com/updates/update_manifest.json");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = updaterPath,
                    Arguments = $"\"{manifestUrl}\"",
                    UseShellExecute = true
                });

                TempData["SuccessMessage"] = "Buscador de actualizaciones lanzado. Por favor revise las ventanas abiertas en su equipo.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error al lanzar el actualizador: " + ex.Message;
            }
            return RedirectToAction("Updates");
        }

        [HttpPost]
        public async Task<IActionResult> TestConnection([FromBody] ConfigurationViewModel model)
        {
            try
            {
                var builder = new SqlConnectionStringBuilder
                {
                    DataSource = model.Server,
                    InitialCatalog = model.Database,
                    UserID = model.User,
                    Password = model.Password,
                    TrustServerCertificate = true,
                    MultipleActiveResultSets = true,
                    ConnectTimeout = 3
                };

                using var connection = new SqlConnection(builder.ConnectionString);
                await connection.OpenAsync();
                return Ok(new { success = true, message = "Conexión exitosa con el servidor SQL." });
            }
            catch (Exception ex)
            {
                return BadRequest(new { success = false, message = "Fallo de conexión: " + ex.Message });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SystemSettings(ConfigurationViewModel model)
        {
            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).ToList();
                TempData["ErrorMessage"] = "Faltan datos requeridos o son inválidos: " + string.Join(", ", errors);
                return View(model);
            }

            try
            {
                // Procesar el Logo
                if (model.LogoFile != null && model.LogoFile.Length > 0)
                {
                    var uploadsFolder = Path.Combine(_env.WebRootPath, "images");
                    if (!Directory.Exists(uploadsFolder)) Directory.CreateDirectory(uploadsFolder);

                    var filePath = Path.Combine(uploadsFolder, "logo.png");

                    using (var stream = new FileStream(filePath, FileMode.Create))
                    {
                        await model.LogoFile.CopyToAsync(stream);
                    }
                }

                // Generar nueva cadena de conexión
                var builder = new SqlConnectionStringBuilder
                {
                    DataSource = model.Server,
                    InitialCatalog = model.Database,
                    UserID = model.User,
                    Password = model.Password,
                    TrustServerCertificate = true,
                    MultipleActiveResultSets = true
                };

                // Guardar en appsettings.json
                var appSettingsPath = Path.Combine(_env.ContentRootPath, "appsettings.json");
                var json = await System.IO.File.ReadAllTextAsync(appSettingsPath);

                var node = JsonNode.Parse(json);
                if (node != null)
                {
                    if (node["ConnectionStrings"] == null)
                    {
                        node["ConnectionStrings"] = new JsonObject();
                    }
                    node["ConnectionStrings"]!["DefaultConnection"] = builder.ConnectionString;

                    if (node["CompanyInfo"] == null)
                    {
                        node["CompanyInfo"] = new JsonObject();
                    }
                    node["CompanyInfo"]!["Name"] = model.CompanyName;
                    node["CompanyInfo"]!["FantasyName"] = model.CompanyFantasyName;
                    node["CompanyInfo"]!["Address"] = model.CompanyAddress;
                    node["CompanyInfo"]!["Phone"] = model.CompanyPhone;
                    node["CompanyInfo"]!["Email"] = model.CompanyEmail;
                    node["CompanyInfo"]!["Cuit"] = model.CompanyCuit;
                    node["CompanyInfo"]!["TaxCondition"] = model.CompanyTaxCondition;
                    node["CompanyInfo"]!["StartOfActivities"] = model.CompanyStartOfActivities?.ToString("yyyy-MM-dd");
                    node["CompanyInfo"]!["IIBB"] = model.CompanyIIBB;

                    if (node["Scale"] == null)
                    {
                        node["Scale"] = new JsonObject();
                    }
                    node["Scale"]!["JDataGateFolderPath"] = model.JDataGateFolderPath;

                    if (node["UI"] == null)
                    {
                        node["UI"] = new JsonObject();
                    }
                    node["UI"]!["Theme"] = model.UITheme;

                    var options = new JsonSerializerOptions { WriteIndented = true };
                    await System.IO.File.WriteAllTextAsync(appSettingsPath, node.ToJsonString(options));
                }

                // Guardar en Base de Datos
                var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "NextInternalSupplierNumber");
                if (setting == null)
                {
                    setting = new SystemSetting { Key = "NextInternalSupplierNumber", Description = "Próximo número de ingreso de proveedor interno" };
                    _context.SystemSettings.Add(setting);
                }
                setting.Value = model.NextInternalSupplierNumber.ToString();

                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "Configuración guardada correctamente.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                ModelState.AddModelError(string.Empty, "Ocurrió un error al guardar la configuración: " + ex.Message);
                return View(model);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdatePOSSettings(ConfigurationViewModel model)
        {
            try
            {
                var pmSetting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "DefaultPaymentMethodId");
                if (model.DefaultPaymentMethodId.HasValue)
                {
                    if (pmSetting == null)
                    {
                        pmSetting = new SystemSetting { Key = "DefaultPaymentMethodId", Description = "ID del Medio de Pago por defecto en Caja POS" };
                        _context.SystemSettings.Add(pmSetting);
                    }
                    pmSetting.Value = model.DefaultPaymentMethodId.Value.ToString();
                }
                else if (pmSetting != null)
                {
                    _context.SystemSettings.Remove(pmSetting);
                }

                await _context.SaveChangesAsync();

                TempData["SuccessMessage"] = "La configuración de Caja POS se guardó correctamente.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al guardar la configuración de Caja POS: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateSmtpSettings(ConfigurationViewModel model)
        {
            try
            {
                var dict = new Dictionary<string, string>
                {
                    { "SmtpHost", model.SmtpHost ?? "" },
                    { "SmtpPort", model.SmtpPort ?? "" },
                    { "SmtpEmail", model.SmtpEmail ?? "" },
                    { "SmtpPassword", model.SmtpPassword ?? "" }
                };

                foreach (var kvp in dict)
                {
                    var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == kvp.Key);
                    if (setting == null)
                    {
                        _context.SystemSettings.Add(new SystemSetting { Key = kvp.Key, Value = kvp.Value });
                    }
                    else
                    {
                        setting.Value = kvp.Value;
                    }
                }

                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = "Configuración de Correo Electrónico guardada correctamente.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al guardar la configuración SMTP: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateFtpSettings(ConfigurationViewModel model)
        {
            try
            {
                var dict = new Dictionary<string, string>
                {
                    { "Cloud_FtpEnabled", model.CloudFtpEnabled ? "true" : "false" },
                    { "Cloud_FtpHost", model.CloudFtpHost ?? "" },
                    { "Cloud_FtpUser", model.CloudFtpUser ?? "" },
                    { "Cloud_FtpPassword", model.CloudFtpPassword ?? "" },
                    { "Cloud_FtpRemoteFolder", model.CloudFtpRemoteFolder ?? "" },
                    { "Cloud_PublicDomain", model.CloudPublicDomain ?? "" }
                };

                foreach (var kvp in dict)
                {
                    var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == kvp.Key);
                    if (setting == null)
                    {
                        _context.SystemSettings.Add(new SystemSetting { Key = kvp.Key, Value = kvp.Value });
                    }
                    else
                    {
                        setting.Value = kvp.Value;
                    }
                }

                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = "Configuración FTP para PDFs guardada correctamente.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al guardar la configuración FTP: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUpdaterSettings(ConfigurationViewModel model)
        {
            try
            {
                var setting = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "UpdateManifestUrl");
                if (setting == null)
                {
                    _context.SystemSettings.Add(new SystemSetting { Key = "UpdateManifestUrl", Value = model.UpdateManifestUrl ?? "" });
                }
                else
                {
                    setting.Value = model.UpdateManifestUrl ?? "";
                }
                await _context.SaveChangesAsync();
                TempData["SuccessMessage"] = "Configuración del Actualizador guardada.";
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Error al guardar: " + ex.Message;
            }
            return RedirectToAction("SystemSettings");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateCompanyIdentity(ConfigurationViewModel model)
        {
            ModelState.Remove("Server");
            ModelState.Remove("Database");
            ModelState.Remove("User");
            ModelState.Remove("Password");
            ModelState.Remove("NextInternalSupplierNumber");
            ModelState.Remove("JDataGateFolderPath");
            ModelState.Remove("UITheme");
            ModelState.Remove("CloudflareTunnelToken");
            ModelState.Remove("CloudflarePublicDomain");

            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage).ToList();
                TempData["ErrorMessage"] = "Faltan datos requeridos o son inválidos: " + string.Join(", ", errors);
                var connString = _config.GetConnectionString("DefaultConnection");
                var builder = new SqlConnectionStringBuilder(connString);
                model.Server = builder.DataSource;
                model.Database = builder.InitialCatalog;
                model.User = builder.UserID;
                model.Password = builder.Password;
                return View("SystemSettings", model);
            }

            try
            {
                var appSettingsPath = Path.Combine(_env.ContentRootPath, "appsettings.json");
                var json = await System.IO.File.ReadAllTextAsync(appSettingsPath);
                var node = JsonNode.Parse(json);
                if (node != null)
                {
                    if (node["CompanyInfo"] == null)
                    {
                        node["CompanyInfo"] = new JsonObject();
                    }
                    node["CompanyInfo"]!["Name"] = model.CompanyName;
                    node["CompanyInfo"]!["FantasyName"] = model.CompanyFantasyName;
                    node["CompanyInfo"]!["Address"] = model.CompanyAddress;
                    node["CompanyInfo"]!["Phone"] = model.CompanyPhone;
                    node["CompanyInfo"]!["Email"] = model.CompanyEmail;
                    node["CompanyInfo"]!["Cuit"] = model.CompanyCuit;
                    node["CompanyInfo"]!["TaxCondition"] = model.CompanyTaxCondition;
                    node["CompanyInfo"]!["StartOfActivities"] = model.CompanyStartOfActivities?.ToString("yyyy-MM-dd");
                    node["CompanyInfo"]!["IIBB"] = model.CompanyIIBB;

                    var options = new JsonSerializerOptions { WriteIndented = true };
                    await System.IO.File.WriteAllTextAsync(appSettingsPath, node.ToJsonString(options));
                }

                if (model.LogoFile != null && model.LogoFile.Length > 0)
                {
                    var imagesFolder = Path.Combine(_env.WebRootPath, "images");
                    if (!Directory.Exists(imagesFolder)) Directory.CreateDirectory(imagesFolder);
                    var filePath = Path.Combine(imagesFolder, "logo.png");
                    using (var stream = new FileStream(filePath, FileMode.Create))
                    {
                        await model.LogoFile.CopyToAsync(stream);
                    }
                }

                TempData["SuccessMessage"] = "Identidad de la empresa actualizada correctamente.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                ModelState.AddModelError(string.Empty, "Ocurrió un error al guardar la identidad: " + ex.Message);
                return View("SystemSettings", model);
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateUITheme(ConfigurationViewModel model)
        {
            try
            {
                var appSettingsPath = Path.Combine(_env.ContentRootPath, "appsettings.json");
                var json = await System.IO.File.ReadAllTextAsync(appSettingsPath);
                var node = JsonNode.Parse(json);
                if (node != null)
                {
                    if (node["UI"] == null)
                    {
                        node["UI"] = new JsonObject();
                    }
                    node["UI"]!["Theme"] = model.UITheme;

                    var options = new JsonSerializerOptions { WriteIndented = true };
                    await System.IO.File.WriteAllTextAsync(appSettingsPath, node.ToJsonString(options));
                }

                TempData["SuccessMessage"] = "El tema visual se actualizó correctamente.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al guardar el tema: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateCloudSettings(ConfigurationViewModel model)
        {
            try
            {
                var appSettingsPath = Path.Combine(_env.ContentRootPath, "appsettings.json");
                var json = await System.IO.File.ReadAllTextAsync(appSettingsPath);
                var node = JsonNode.Parse(json);
                if (node != null)
                {
                    node["VpsSyncUrl"] = model.VpsSyncUrl ?? "";
                    node["ApiKey"] = model.DashboardApiKey ?? "";

                    var options = new JsonSerializerOptions { WriteIndented = true };
                    await System.IO.File.WriteAllTextAsync(appSettingsPath, node.ToJsonString(options));
                }

                TempData["SuccessMessage"] = "La configuración de conexión en la Nube se actualizó correctamente. Reinicia el servidor local para aplicar los cambios.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al guardar la configuración de la Nube: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateTunnelSettings(ConfigurationViewModel model)
        {
            try
            {
                async Task UpsertAsync(string key, string value, string desc)
                {
                    var s = await _context.SystemSettings.FirstOrDefaultAsync(x => x.Key == key);
                    if (s == null)
                        _context.SystemSettings.Add(new SystemSetting { Key = key, Value = value, Description = desc });
                    else
                        s.Value = value;
                }

                await UpsertAsync("Cloudflare_TunnelToken", (model.CloudflareTunnelToken ?? "").Trim(), "Token de Cloudflare Named Tunnel (opcional)");
                await UpsertAsync("Cloudflare_PublicDomain", (model.CloudflarePublicDomain ?? "").Trim(), "Dominio público de Cloudflare Named Tunnel (opcional)");
                await _context.SaveChangesAsync();

                await _tunnelState.RestartAsync();

                TempData["SuccessMessage"] = string.IsNullOrWhiteSpace(model.CloudflareTunnelToken)
                    ? "Túnel reiniciado en modo Cloudflare Quick Tunnel automático (gratuito)."
                    : "Configuración de Cloudflare Named Tunnel guardada y túnel reiniciado.";
                return RedirectToAction(nameof(SystemSettings));
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al guardar la configuración del túnel: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }

        [HttpGet]
        public async Task<IActionResult> BackupDatabase()
        {
            try
            {
                var connString = _config.GetConnectionString("DefaultConnection");
                var builder = new SqlConnectionStringBuilder(connString);
                string dbName = builder.InitialCatalog;

                string backupDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "GestionQ_Backups");
                if (!Directory.Exists(backupDir))
                {
                    Directory.CreateDirectory(backupDir);
                }

                string fileName = $"{dbName}_Backup_{DateTime.Now:yyyyMMdd_HHmmss}.bak";
                string backupPath = Path.Combine(backupDir, fileName);

                using (var connection = new SqlConnection(connString))
                {
                    await connection.OpenAsync();
                    
                    var backupCommand = $"BACKUP DATABASE [{dbName}] TO DISK = @path WITH FORMAT, INIT, SKIP, NOREWIND, NOUNLOAD, STATS = 10";
                    using (var cmd = new SqlCommand(backupCommand, connection))
                    {
                        cmd.Parameters.AddWithValue("@path", backupPath);
                        cmd.CommandTimeout = 300; // 5 minutos de timeout
                        await cmd.ExecuteNonQueryAsync();
                    }
                }

                if (!System.IO.File.Exists(backupPath))
                {
                    TempData["ErrorMessage"] = "No se pudo generar el archivo de respaldo.";
                    return RedirectToAction(nameof(SystemSettings));
                }

                var fileBytes = await System.IO.File.ReadAllBytesAsync(backupPath);
                
                try
                {
                    System.IO.File.Delete(backupPath);
                }
                catch { /* Ignorar errores de borrado */ }

                return File(fileBytes, "application/octet-stream", fileName);
            }
            catch (Exception ex)
            {
                TempData["ErrorMessage"] = "Ocurrió un error al generar el respaldo: " + ex.Message;
                return RedirectToAction(nameof(SystemSettings));
            }
        }
    }
}
