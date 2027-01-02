using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public interface ISupportWhatsAppNotifier
    {
        Task<SupportSendResult> SendIncidentAsync(SupportIncident incident, SupportAgentSettings settings, CancellationToken ct = default);
        Task<SupportSendResult> SendRawMessageAsync(string message, SupportAgentSettings settings, object? extraWebhookPayload = null, CancellationToken ct = default);
        Task<(bool Success, string? ChatId, string Message)> DetectTelegramChatIdAsync(string botToken, CancellationToken ct = default);
        string FormatIncidentMessage(SupportIncident incident);
        string BuildManualWhatsAppUrl(SupportIncident incident, string? phone);
    }

    public class SupportWhatsAppNotifier : ISupportWhatsAppNotifier
    {
        private readonly HttpClient _http;
        private readonly IWebHostEnvironment _env;
        private readonly ILogger<SupportWhatsAppNotifier> _logger;

        public SupportWhatsAppNotifier(HttpClient http, IWebHostEnvironment env, ILogger<SupportWhatsAppNotifier> logger)
        {
            _http = http;
            _http.Timeout = TimeSpan.FromSeconds(20);
            _env = env;
            _logger = logger;
        }

        public async Task<SupportSendResult> SendIncidentAsync(SupportIncident incident, SupportAgentSettings settings, CancellationToken ct = default)
        {
            string provider = string.IsNullOrWhiteSpace(settings.WhatsAppProvider) ? "Telegram" : settings.WhatsAppProvider.Trim();

            if (provider == "Telegram")
            {
                if (!settings.IsWhatsAppConfigured)
                {
                    return new SupportSendResult
                    {
                        Success = false,
                        Channel = "Telegram",
                        ErrorMessage = "Telegram no está configurado (falta Bot Token o Chat ID)."
                    };
                }

                string htmlMsg = FormatIncidentTelegramHtml(incident);
                var textRes = await SendViaTelegramHtmlAsync(htmlMsg, settings, ct);

                // Si el cliente adjuntó captura de pantalla, también la enviamos por Telegram
                if (textRes.Success && !string.IsNullOrWhiteSpace(incident.ScreenshotPath))
                {
                    await TrySendTelegramPhotoAsync(incident, settings, ct);
                }

                return textRes;
            }

            string message = FormatIncidentMessage(incident);
            var extra = new
            {
                incidentId = incident.Id,
                type = incident.Type,
                severity = incident.Severity,
                module = incident.Module,
                clientName = incident.ClientName,
                clientPhone = incident.ClientPhone,
                serverPcName = incident.ServerPcName,
                clientPcInfo = incident.ClientPcInfo,
                hardwareId = incident.HardwareId,
                branchName = incident.BranchName,
                userName = incident.UserName,
                routeUrl = incident.RouteUrl,
                title = incident.Title,
                aiSummary = incident.AiSummary,
                aiProbableCause = incident.AiProbableCause,
                aiSuggestedAction = incident.AiSuggestedAction,
                occurrenceCount = incident.OccurrenceCount,
                createdAt = incident.CreatedAt
            };
            return await SendRawMessageAsync(message, settings, extra, ct);
        }

        public async Task<SupportSendResult> SendRawMessageAsync(string message, SupportAgentSettings settings, object? extraWebhookPayload = null, CancellationToken ct = default)
        {
            string provider = string.IsNullOrWhiteSpace(settings.WhatsAppProvider) ? "Telegram" : settings.WhatsAppProvider.Trim();

            if (!settings.IsWhatsAppConfigured)
            {
                return new SupportSendResult
                {
                    Success = false,
                    Channel = provider == "Telegram" ? "Telegram" : $"WhatsApp ({provider})",
                    ErrorMessage = "El canal de notificación no está configurado (falta Token, Chat ID / Teléfono o URL)."
                };
            }

            try
            {
                return provider switch
                {
                    "MetaCloudApi" => await SendViaMetaCloudAsync(message, settings, ct),
                    "CustomWebhook" => await SendViaCustomWebhookAsync(message, settings, extraWebhookPayload, ct),
                    _ => await SendViaTelegramHtmlAsync(ConvertStarBoldToTelegramHtml(message), settings, ct)
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error enviando notificación de soporte ({Provider})", provider);
                return new SupportSendResult
                {
                    Success = false,
                    Channel = provider == "Telegram" ? "Telegram" : $"WhatsApp ({provider})",
                    ErrorMessage = ex.Message
                };
            }
        }

        private static string SanitizeBotTokenForPath(string botToken)
        {
            // El token de Telegram tiene formato "123456789:AAH..." — los dos puntos ":" NO deben escaparse a %3A en la URL
            var clean = (botToken ?? string.Empty).Trim();
            return new string(clean.Where(c => char.IsLetterOrDigit(c) || c == ':' || c == '_' || c == '-').ToArray());
        }

        public async Task<(bool Success, string? ChatId, string Message)> DetectTelegramChatIdAsync(string botToken, CancellationToken ct = default)
        {
            string safeToken = SanitizeBotTokenForPath(botToken);
            if (string.IsNullOrWhiteSpace(safeToken) || !safeToken.Contains(':'))
                return (false, null, "El Bot Token no parece válido (debe tener el formato 123456789:AAH...). Pegalo y probá de nuevo.");

            try
            {
                string url = $"https://api.telegram.org/bot{safeToken}/getUpdates?limit=20";
                using var res = await _http.GetAsync(url, ct);
                string body = await res.Content.ReadAsStringAsync(ct);

                if (!res.IsSuccessStatusCode)
                    return (false, null, $"Telegram devolvió HTTP {(int)res.StatusCode}. Verificá que el Bot Token sea correcto.");

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("result", out var results) || results.GetArrayLength() == 0)
                {
                    return (false, null, "Todavía no hay mensajes recibidos. Abrí tu bot en Telegram, tocá 'Iniciar' o escribile 'hola', y volvé a tocar Detectar.");
                }

                // Tomar el mensaje más reciente (chat privado o grupo)
                for (int i = results.GetArrayLength() - 1; i >= 0; i--)
                {
                    var upd = results[i];
                    JsonElement msgEl;
                    if (upd.TryGetProperty("message", out msgEl) || upd.TryGetProperty("channel_post", out msgEl))
                    {
                        if (msgEl.TryGetProperty("chat", out var chat) && chat.TryGetProperty("id", out var idEl))
                        {
                            string chatId = idEl.GetRawText();
                            string chatTitle = chat.TryGetProperty("title", out var tEl) ? (tEl.GetString() ?? "")
                                : (chat.TryGetProperty("first_name", out var fnEl) ? (fnEl.GetString() ?? "") : "Chat");
                            return (true, chatId, $"Chat ID detectado ({chatTitle}): {chatId}");
                        }
                    }
                }

                return (false, null, "No se encontró un Chat ID en las actualizaciones recientes. Escribile 'hola' al bot en Telegram y probá de nuevo.");
            }
            catch (Exception ex)
            {
                return (false, null, $"Error consultando Telegram: {ex.Message}");
            }
        }

        private async Task<SupportSendResult> SendViaTelegramHtmlAsync(string htmlMessage, SupportAgentSettings settings, CancellationToken ct)
        {
            string botToken = SanitizeBotTokenForPath(settings.WhatsAppApiKey);
            string chatId = settings.WhatsAppPhone.Trim();
            string url = $"https://api.telegram.org/bot{botToken}/sendMessage";

            string safeHtml = htmlMessage.Length > 3900 ? htmlMessage[..3897] + "..." : htmlMessage;

            var payload = new
            {
                chat_id = chatId,
                text = safeHtml,
                parse_mode = "HTML",
                disable_web_page_preview = true
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            using var res = await _http.SendAsync(req, ct);
            string body = await res.Content.ReadAsStringAsync(ct);

            if (res.IsSuccessStatusCode)
            {
                return new SupportSendResult { Success = true, Channel = "Telegram" };
            }

            return new SupportSendResult
            {
                Success = false,
                Channel = "Telegram",
                ErrorMessage = $"HTTP {(int)res.StatusCode}: {ExtractTelegramError(body)}"
            };
        }

        private async Task TrySendTelegramPhotoAsync(SupportIncident incident, SupportAgentSettings settings, CancellationToken ct)
        {
            try
            {
                string relPath = incident.ScreenshotPath!.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                string fullPath = Path.Combine(_env.WebRootPath, relPath);
                if (!File.Exists(fullPath)) return;

                string botToken = SanitizeBotTokenForPath(settings.WhatsAppApiKey);
                string chatId = settings.WhatsAppPhone.Trim();
                string url = $"https://api.telegram.org/bot{botToken}/sendPhoto";

                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(chatId), "chat_id");
                form.Add(new StringContent($"📎 Captura adjunta — Ticket #{incident.Id:D4} ({incident.ClientName})"), "caption");

                var fileBytes = await File.ReadAllBytesAsync(fullPath, ct);
                var fileContent = new ByteArrayContent(fileBytes);
                fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(fileContent, "photo", Path.GetFileName(fullPath));

                await _http.PostAsync(url, form, ct);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "No se pudo adjuntar la captura por Telegram para ticket #{Id}", incident.Id);
            }
        }

        private async Task<SupportSendResult> SendViaMetaCloudAsync(string message, SupportAgentSettings settings, CancellationToken ct)
        {
            string phone = CleanPhone(settings.WhatsAppPhone);
            string url = $"https://graph.facebook.com/v21.0/{Uri.EscapeDataString(settings.WhatsAppPhoneNumberId.Trim())}/messages";

            var payload = new
            {
                messaging_product = "whatsapp",
                recipient_type = "individual",
                to = phone,
                type = "text",
                text = new
                {
                    preview_url = false,
                    body = message.Length > 3800 ? message[..3797] + "..." : message
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.WhatsAppApiKey.Trim());

            using var res = await _http.SendAsync(req, ct);
            string body = await res.Content.ReadAsStringAsync(ct);

            if (res.IsSuccessStatusCode)
            {
                return new SupportSendResult { Success = true, Channel = "WhatsApp (Meta Cloud)" };
            }

            return new SupportSendResult
            {
                Success = false,
                Channel = "WhatsApp (Meta Cloud)",
                ErrorMessage = $"HTTP {(int)res.StatusCode}: {(body.Length > 280 ? body[..280] : body)}"
            };
        }

        private async Task<SupportSendResult> SendViaCustomWebhookAsync(string message, SupportAgentSettings settings, object? extra, CancellationToken ct)
        {
            string phone = CleanPhone(settings.WhatsAppPhone);
            var payload = new
            {
                phone,
                number = phone,
                text = message,
                message,
                source = "GestionQ.SupportAgent",
                timestamp = DateTime.Now,
                data = extra
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, settings.WhatsAppWebhookUrl.Trim())
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };

            if (!string.IsNullOrWhiteSpace(settings.WhatsAppApiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.WhatsAppApiKey.Trim());
                req.Headers.TryAddWithoutValidation("apikey", settings.WhatsAppApiKey.Trim());
                req.Headers.TryAddWithoutValidation("X-Api-Key", settings.WhatsAppApiKey.Trim());
            }

            using var res = await _http.SendAsync(req, ct);
            string body = await res.Content.ReadAsStringAsync(ct);

            if (res.IsSuccessStatusCode)
            {
                return new SupportSendResult { Success = true, Channel = "WhatsApp (Webhook)" };
            }

            return new SupportSendResult
            {
                Success = false,
                Channel = "WhatsApp (Webhook)",
                ErrorMessage = $"HTTP {(int)res.StatusCode}: {(body.Length > 250 ? body[..250] : body)}"
            };
        }

        private static string FormatIncidentTelegramHtml(SupportIncident incident)
        {
            string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

            string emoji = incident.Type switch
            {
                "FeatureRequest" => "💡",
                "ClientRequest" => "📩",
                "ClientError" => "🆘",
                _ => incident.Severity switch
                {
                    "Critical" => "🚨",
                    "High" => "🔴",
                    "Medium" => "🟠",
                    _ => "🔵"
                }
            };

            string typeLabel = incident.Type switch
            {
                "FeatureRequest" => "PEDIDO DE MEJORA",
                "ClientRequest" => "CONSULTA CLIENTE",
                "ClientError" => "ERROR REPORTADO",
                "BackgroundError" => "FALLO EN SEGUNDO PLANO",
                _ => "ERROR AUTOMÁTICO"
            };

            var sb = new StringBuilder();
            sb.AppendLine($"{emoji} <b>[{E(incident.Severity.ToUpperInvariant())}] {typeLabel}</b>");
            sb.AppendLine($"🏢 <b>Cliente:</b> {E(incident.ClientName ?? "GestionQ")}");
            if (!string.IsNullOrWhiteSpace(incident.ClientPhone))
                sb.AppendLine($"📞 <b>Tel. Cliente:</b> {E(incident.ClientPhone)}");
            sb.AppendLine($"💻 <b>PC Servidor:</b> <code>{E(incident.ServerPcName ?? Environment.MachineName)}</code>");
            if (!string.IsNullOrWhiteSpace(incident.ClientPcInfo))
                sb.AppendLine($"🖥️ <b>PC Origen:</b> <code>{E(incident.ClientPcInfo)}</code>");
            sb.AppendLine($"🔑 <b>HWID:</b> <code>{E(incident.HardwareId ?? "N/D")}</code> · v{E(incident.AppVersion ?? "1.0")}");
            sb.AppendLine($"📍 <b>Módulo:</b> {E(incident.Module)} | <b>Sucursal:</b> {E(incident.BranchName ?? "Central")}");
            if (!string.IsNullOrWhiteSpace(incident.UserName))
                sb.AppendLine($"<b>Usuario:</b> {E(incident.UserName)}");
            if (!string.IsNullOrWhiteSpace(incident.RouteUrl))
                sb.AppendLine($"<b>Pantalla:</b> <code>{E(incident.RouteUrl)}</code>");

            sb.AppendLine();
            sb.AppendLine($"🤖 <b>Diagnóstico IA ({E(incident.AiModelUsed ?? "Local")}):</b>");
            sb.AppendLine($"• <b>Resumen:</b> {E(incident.AiSummary ?? incident.Title)}");
            if (!string.IsNullOrWhiteSpace(incident.AiProbableCause))
                sb.AppendLine($"• <b>Causa:</b> {E(incident.AiProbableCause)}");
            if (!string.IsNullOrWhiteSpace(incident.AiSuggestedAction))
                sb.AppendLine($"• <b>Acción:</b> {E(incident.AiSuggestedAction)}");

            if (!string.IsNullOrWhiteSpace(incident.UserMessage))
            {
                sb.AppendLine();
                sb.AppendLine($"💬 <b>Mensaje del cliente:</b>");
                string m = incident.UserMessage.Length > 500 ? incident.UserMessage[..497] + "..." : incident.UserMessage;
                sb.AppendLine(E(m));
            }

            sb.AppendLine();
            sb.Append($"🎫 Ticket <b>#{incident.Id:D4}</b> · {incident.LastOccurredAt:dd/MM HH:mm}");
            if (incident.OccurrenceCount > 1)
                sb.Append($" · Repeticiones: <b>x{incident.OccurrenceCount}</b>");

            return sb.ToString();
        }

        public string FormatIncidentMessage(SupportIncident incident)
        {
            string emoji = incident.Type switch
            {
                "FeatureRequest" => "💡",
                "ClientRequest" => "📩",
                "ClientError" => "🆘",
                _ => incident.Severity switch
                {
                    "Critical" => "🚨",
                    "High" => "🔴",
                    "Medium" => "🟠",
                    _ => "🔵"
                }
            };

            string typeLabel = incident.Type switch
            {
                "FeatureRequest" => "PEDIDO DE MEJORA",
                "ClientRequest" => "CONSULTA CLIENTE",
                "ClientError" => "ERROR REPORTADO",
                "BackgroundError" => "FALLO EN SEGUNDO PLANO",
                _ => "ERROR AUTOMÁTICO"
            };

            var sb = new StringBuilder();
            sb.AppendLine($"{emoji} *[{incident.Severity.ToUpperInvariant()}] {typeLabel}*");
            sb.AppendLine($"🏢 *Cliente:* {incident.ClientName ?? "GestionQ"}");
            if (!string.IsNullOrWhiteSpace(incident.ClientPhone))
                sb.AppendLine($"📞 *Tel. Cliente:* {incident.ClientPhone}");
            sb.AppendLine($"💻 *PC Servidor:* {incident.ServerPcName ?? Environment.MachineName}");
            if (!string.IsNullOrWhiteSpace(incident.ClientPcInfo))
                sb.AppendLine($"🖥️ *PC Origen:* {incident.ClientPcInfo}");
            sb.AppendLine($"🔑 *HWID:* {incident.HardwareId ?? "N/D"} · v{incident.AppVersion ?? "1.0"}");
            sb.AppendLine($"📍 *Módulo:* {incident.Module} | *Sucursal:* {incident.BranchName ?? "Central"}");
            if (!string.IsNullOrWhiteSpace(incident.UserName))
                sb.AppendLine($"*Usuario:* {incident.UserName}");
            if (!string.IsNullOrWhiteSpace(incident.RouteUrl))
                sb.AppendLine($"*Pantalla:* {incident.RouteUrl}");

            sb.AppendLine();
            sb.AppendLine($"🤖 *Diagnóstico IA ({incident.AiModelUsed ?? "Local"}):*");
            sb.AppendLine($"• *Resumen:* {incident.AiSummary ?? incident.Title}");
            if (!string.IsNullOrWhiteSpace(incident.AiProbableCause))
                sb.AppendLine($"• *Causa:* {incident.AiProbableCause}");
            if (!string.IsNullOrWhiteSpace(incident.AiSuggestedAction))
                sb.AppendLine($"• *Acción:* {incident.AiSuggestedAction}");

            if (!string.IsNullOrWhiteSpace(incident.UserMessage))
            {
                sb.AppendLine();
                sb.AppendLine($"💬 *Mensaje cliente:*");
                sb.AppendLine(incident.UserMessage.Length > 350 ? incident.UserMessage[..347] + "..." : incident.UserMessage);
            }

            sb.AppendLine();
            sb.Append($"🎫 Ticket #{incident.Id:D4} · {incident.LastOccurredAt:dd/MM HH:mm}");
            if (incident.OccurrenceCount > 1)
                sb.Append($" · Repeticiones: x{incident.OccurrenceCount}");

            return sb.ToString();
        }

        public string BuildManualWhatsAppUrl(SupportIncident incident, string? phone)
        {
            string clean = CleanPhone(phone);
            string msg = FormatIncidentMessage(incident);
            return string.IsNullOrEmpty(clean)
                ? $"https://wa.me/?text={Uri.EscapeDataString(msg)}"
                : $"https://wa.me/{clean}?text={Uri.EscapeDataString(msg)}";
        }

        private static string ConvertStarBoldToTelegramHtml(string text)
        {
            string encoded = WebUtility.HtmlEncode(text ?? string.Empty);
            return Regex.Replace(encoded, @"\*([^\*\r\n]+)\*", "<b>$1</b>");
        }

        private static string ExtractTelegramError(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("description", out var desc))
                    return desc.GetString() ?? body;
            }
            catch { }
            return body.Length > 240 ? body[..240] : body;
        }

        private static string CleanPhone(string? phone)
        {
            if (string.IsNullOrWhiteSpace(phone)) return string.Empty;
            return new string(phone.Where(char.IsDigit).ToArray());
        }
    }
}
