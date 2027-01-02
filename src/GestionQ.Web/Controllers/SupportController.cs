using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Constants;
using GestionQ.Infrastructure.Data;
using GestionQ.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Controllers
{
    [Authorize]
    public class SupportController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ISupportSettingsService _settingsService;
        private readonly ISupportIncidentQueue _queue;
        private readonly ISupportGeminiTriageService _gemini;
        private readonly ISupportWhatsAppNotifier _whatsapp;
        private readonly ISupportClientIdentityProvider _identityProvider;
        private readonly IBranchContextService _branchContext;
        private readonly IWebHostEnvironment _env;

        public SupportController(
            ApplicationDbContext context,
            ISupportSettingsService settingsService,
            ISupportIncidentQueue queue,
            ISupportGeminiTriageService gemini,
            ISupportWhatsAppNotifier whatsapp,
            ISupportClientIdentityProvider identityProvider,
            IBranchContextService branchContext,
            IWebHostEnvironment env)
        {
            _context = context;
            _settingsService = settingsService;
            _queue = queue;
            _gemini = gemini;
            _whatsapp = whatsapp;
            _identityProvider = identityProvider;
            _branchContext = branchContext;
            _env = env;
        }

        /// <summary>
        /// Endpoint accesible para cualquier usuario logueado desde el botón "Soporte" de la barra superior.
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ReportClientIssue(
            [FromForm] string requestType,
            [FromForm] string message,
            [FromForm] string? currentUrl,
            [FromForm] IFormFile? screenshot,
            [FromForm] string? screenshotBase64)
        {
            if (string.IsNullOrWhiteSpace(message) || message.Trim().Length < 5)
            {
                return BadRequest(new { success = false, message = "Contanos brevemente qué ocurrió o qué necesitás (mínimo 5 caracteres)." });
            }

            string normalizedType = (requestType ?? "ClientRequest").Trim() switch
            {
                "ClientError" or "error" => "ClientError",
                "FeatureRequest" or "mejora" => "FeatureRequest",
                _ => "ClientRequest"
            };

            string suggestedSeverity = normalizedType switch
            {
                "ClientError" => "High",
                "FeatureRequest" => "Low",
                _ => "Medium"
            };

            string? savedScreenshot = null;
            try
            {
                string folder = Path.Combine(_env.WebRootPath, "images", "support");
                if (screenshot != null && screenshot.Length > 0 && screenshot.Length <= 5 * 1024 * 1024)
                {
                    if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                    string ext = Path.GetExtension(screenshot.FileName);
                    if (string.IsNullOrWhiteSpace(ext) || !new[] { ".png", ".jpg", ".jpeg", ".webp" }.Contains(ext.ToLowerInvariant()))
                        ext = ".png";
                    string fileName = $"sup_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}{ext}";
                    using var fs = new FileStream(Path.Combine(folder, fileName), FileMode.Create);
                    await screenshot.CopyToAsync(fs);
                    savedScreenshot = $"/images/support/{fileName}";
                }
                else if (!string.IsNullOrWhiteSpace(screenshotBase64))
                {
                    int commaIdx = screenshotBase64.IndexOf(',');
                    string b64 = commaIdx > 0 ? screenshotBase64[(commaIdx + 1)..] : screenshotBase64;
                    byte[] bytes = Convert.FromBase64String(b64);
                    if (bytes.Length > 0 && bytes.Length <= 5 * 1024 * 1024)
                    {
                        if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
                        string fileName = $"sup_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.png";
                        await System.IO.File.WriteAllBytesAsync(Path.Combine(folder, fileName), bytes);
                        savedScreenshot = $"/images/support/{fileName}";
                    }
                }
            }
            catch
            {
                // Si falla guardar la captura, el reporte igual se envía
            }

            var branch = await _branchContext.GetCurrentBranchAsync();
            string cleanMsg = message.Trim();
            string title = cleanMsg.Length > 85 ? cleanMsg[..82] + "..." : cleanMsg;
            string route = string.IsNullOrWhiteSpace(currentUrl) ? "/" : currentUrl.Trim();
            string module = normalizedType == "FeatureRequest"
                ? "Mejora Solicitada"
                : (route.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "Consulta Cliente");

            _queue.Enqueue(new SupportReportEnvelope
            {
                Type = normalizedType,
                SuggestedSeverity = suggestedSeverity,
                Module = module,
                Title = title,
                UserMessage = cleanMsg,
                RouteUrl = route,
                UserName = User.Identity?.Name ?? "Usuario",
                BranchName = branch != null ? $"{branch.Code} - {branch.Name}" : "Global",
                ClientPcInfo = _identityProvider.ResolveOriginPc(HttpContext),
                ScreenshotPath = savedScreenshot,
                ForceNotify = true,
                OccurredAt = DateTime.Now
            });

            return Ok(new
            {
                success = true,
                message = "¡Listo! Tu reporte ya fue enviado al equipo de Soporte Técnico."
            });
        }

        // ==================== PANEL DE SOPORTE TÉCNICO ====================

        [Authorize(Policy = Permissions.Config.View)]
        public async Task<IActionResult> Incidents(string? status, string? severity, string? type, int page = 1)
        {
            page = Math.Max(1, page);
            const int pageSize = 25;

            var query = _context.SupportIncidents.AsNoTracking().AsQueryable();

            if (!string.IsNullOrWhiteSpace(status) && status != "All")
                query = query.Where(i => i.Status == status);
            if (!string.IsNullOrWhiteSpace(severity) && severity != "All")
                query = query.Where(i => i.Severity == severity);
            if (!string.IsNullOrWhiteSpace(type) && type != "All")
                query = query.Where(i => i.Type == type);

            int total = await query.CountAsync();
            var items = await query
                .OrderByDescending(i => i.LastOccurredAt)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var settings = await _settingsService.GetSettingsAsync();

            ViewBag.Settings = settings;
            ViewBag.StatusFilter = status ?? "All";
            ViewBag.SeverityFilter = severity ?? "All";
            ViewBag.TypeFilter = type ?? "All";
            ViewBag.CurrentPage = page;
            ViewBag.TotalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
            ViewBag.TotalCount = total;

            ViewBag.OpenCount = await _context.SupportIncidents.AsNoTracking().CountAsync(i => i.Status == "New" || i.Status == "InProgress");
            ViewBag.CriticalOpenCount = await _context.SupportIncidents.AsNoTracking().CountAsync(i => (i.Status == "New" || i.Status == "InProgress") && i.Severity == "Critical");
            ViewBag.ClientRequestsCount = await _context.SupportIncidents.AsNoTracking().CountAsync(i => (i.Status == "New" || i.Status == "InProgress") && (i.Type == "ClientRequest" || i.Type == "FeatureRequest" || i.Type == "ClientError"));
            ViewBag.SentTodayCount = await _context.SupportIncidents.AsNoTracking().CountAsync(i => i.NotificationStatus == "Sent" && i.NotifiedAt >= DateTime.Today);

            string? waPhoneForLink = settings.WhatsAppProvider == "Telegram" ? null : settings.WhatsAppPhone;
            ViewBag.ManualWhatsAppLinks = items.ToDictionary(i => i.Id, i => _whatsapp.BuildManualWhatsAppUrl(i, waPhoneForLink));

            return View(items);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateStatus(int id, string status, string? resolutionNotes)
        {
            var incident = await _context.SupportIncidents.FindAsync(id);
            if (incident == null) return NotFound();

            incident.Status = status switch
            {
                "InProgress" or "Resolved" or "Ignored" => status,
                _ => "New"
            };
            if (!string.IsNullOrWhiteSpace(resolutionNotes))
                incident.ResolutionNotes = resolutionNotes.Trim();

            incident.ResolvedAt = incident.Status == "Resolved" ? DateTime.Now : null;
            await _context.SaveChangesAsync();

            TempData["Success"] = $"Incidente #{incident.Id:D4} actualizado a {incident.Status}.";
            return RedirectToAction(nameof(Incidents));
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Reanalyze(int id)
        {
            var incident = await _context.SupportIncidents.FindAsync(id);
            if (incident == null) return NotFound();

            var settings = await _settingsService.GetSettingsAsync();
            var triage = await _gemini.AnalyzeAsync(incident, settings);

            incident.AiAnalyzed = triage.AnalyzedByAi;
            incident.AiModelUsed = triage.ModelUsed;
            incident.Severity = triage.Severity;
            incident.Module = triage.Module;
            incident.Title = triage.Title;
            incident.AiSummary = triage.Summary;
            incident.AiProbableCause = triage.ProbableCause;
            incident.AiSuggestedAction = triage.SuggestedAction;

            await _context.SaveChangesAsync();

            TempData[triage.AnalyzedByAi ? "Success" : "Warning"] = triage.AnalyzedByAi
                ? $"Incidente #{incident.Id:D4} reanalizado con {triage.ModelUsed}."
                : $"Se aplicó análisis local ({triage.RawAiError}).";

            return RedirectToAction(nameof(Incidents));
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResendWhatsApp(int id)
        {
            var incident = await _context.SupportIncidents.FindAsync(id);
            if (incident == null) return NotFound();

            var settings = await _settingsService.GetSettingsAsync();
            var res = await _whatsapp.SendIncidentAsync(incident, settings);

            incident.NotificationChannel = res.Channel;
            incident.NotificationStatus = res.Success ? "Sent" : "Failed";
            incident.NotifiedAt = res.Success ? DateTime.Now : incident.NotifiedAt;
            incident.NotificationError = res.ErrorMessage;
            await _context.SaveChangesAsync();

            TempData[res.Success ? "Success" : "Error"] = res.Success
                ? $"Alerta del ticket #{incident.Id:D4} enviada correctamente por {res.Channel}."
                : $"No se pudo enviar por {res.Channel}: {res.ErrorMessage}";

            return RedirectToAction(nameof(Incidents));
        }

        // ==================== CONFIGURACIÓN DEL AGENTE IA ====================

        [Authorize(Policy = Permissions.Config.View)]
        public async Task<IActionResult> Settings()
        {
            var settings = await _settingsService.GetSettingsAsync();
            return View(settings);
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSettings(SupportAgentSettings model, bool clearGeminiKey = false, bool clearWhatsAppKey = false)
        {
            bool keepGemini = !clearGeminiKey && string.IsNullOrWhiteSpace(model.GeminiApiKey);
            bool keepWp = !clearWhatsAppKey && string.IsNullOrWhiteSpace(model.WhatsAppApiKey);

            await _settingsService.SaveSettingsAsync(model, keepGemini, keepWp);
            TempData["Success"] = "Configuración del Agente IA de Soporte guardada y cifrada correctamente.";
            return RedirectToAction(nameof(Settings));
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TestGemini()
        {
            var settings = await _settingsService.GetSettingsAsync();
            var (ok, msg) = await _gemini.TestConnectionAsync(settings);
            return Json(new { success = ok, message = msg });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DetectTelegramChatId([FromForm] string? botToken)
        {
            var settings = await _settingsService.GetSettingsAsync();
            string tokenToUse = !string.IsNullOrWhiteSpace(botToken) ? botToken.Trim() : settings.WhatsAppApiKey;
            var (ok, chatId, msg) = await _whatsapp.DetectTelegramChatIdAsync(tokenToUse);
            return Json(new { success = ok, chatId, message = msg });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> TestWhatsApp()
        {
            var settings = await _settingsService.GetSettingsAsync();
            var identity = await _identityProvider.GetIdentityAsync(_context);
            string originPc = _identityProvider.ResolveOriginPc(HttpContext);

            string msg = $"✅ *PRUEBA AGENTE IA SOPORTE — GestionQ*\n" +
                         $"🏢 *Cliente:* {identity.ClientDisplayName}\n" +
                         (!string.IsNullOrWhiteSpace(identity.ClientPhone) ? $"📞 *Tel. Cliente:* {identity.ClientPhone}\n" : "") +
                         $"💻 *PC Servidor:* {identity.ServerPcSummary}\n" +
                         $"🖥️ *PC Origen:* {originPc}\n" +
                         $"🔑 *HWID:* {identity.HardwareId} · v{identity.AppVersion}\n" +
                         $"🤖 *Gemini:* {(settings.HasGeminiKey ? settings.GeminiModel : "No configurado")}\n" +
                         $"📅 *Fecha:* {DateTime.Now:dd/MM/yyyy HH:mm}\n\n" +
                         $"La conexión de alertas automáticas funciona correctamente.";
            var res = await _whatsapp.SendRawMessageAsync(msg, settings);
            return Json(new
            {
                success = res.Success,
                message = res.Success
                    ? $"Mensaje de prueba enviado por {res.Channel}."
                    : $"Error al enviar por {res.Channel}: {res.ErrorMessage}"
            });
        }

        [HttpPost]
        [Authorize(Policy = Permissions.Config.Edit)]
        [ValidateAntiForgeryToken]
        public IActionResult SendTestIncident()
        {
            _queue.Enqueue(new SupportReportEnvelope
            {
                Type = "AutoError",
                SuggestedSeverity = "High",
                Module = "ARCA",
                Title = "Simulación de prueba: Error al solicitar CAE en WSFE",
                RawError = "System.Net.Http.HttpRequestException: Timeout simulado al conectar con servicios1.afip.gov.ar/wsfev1/service.asmx durante prueba del Agente IA de Soporte.",
                RouteUrl = "POST /ElectronicInvoices/EmitirPrueba",
                UserName = User.Identity?.Name ?? "Soporte",
                BranchName = "Casa Central",
                ClientPcInfo = _identityProvider.ResolveOriginPc(HttpContext),
                ForceNotify = true,
                OccurredAt = DateTime.Now
            });

            TempData["Success"] = "Se encoló un incidente de prueba. En unos segundos aparecerá analizado por Gemini y enviado al canal de soporte.";
            return RedirectToAction(nameof(Incidents));
        }
    }
}
