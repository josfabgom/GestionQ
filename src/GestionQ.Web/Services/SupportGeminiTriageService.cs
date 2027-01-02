using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public interface ISupportGeminiTriageService
    {
        Task<SupportAiTriageResult> AnalyzeAsync(SupportIncident incident, SupportAgentSettings settings, CancellationToken ct = default);
        Task<(bool Success, string Message)> TestConnectionAsync(SupportAgentSettings settings, CancellationToken ct = default);
    }

    public class SupportGeminiTriageService : ISupportGeminiTriageService
    {
        private readonly HttpClient _http;
        private readonly ILogger<SupportGeminiTriageService> _logger;

        public SupportGeminiTriageService(HttpClient http, ILogger<SupportGeminiTriageService> logger)
        {
            _http = http;
            _http.Timeout = TimeSpan.FromSeconds(25);
            _logger = logger;
        }

        public async Task<SupportAiTriageResult> AnalyzeAsync(SupportIncident incident, SupportAgentSettings settings, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            {
                return BuildFallbackTriage(incident, "Gemini API Key no configurada (análisis local).");
            }

            string model = string.IsNullOrWhiteSpace(settings.GeminiModel) ? "gemini-2.5-flash" : settings.GeminiModel.Trim();
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(settings.GeminiApiKey.Trim())}";

            string systemPrompt = @"Eres el Agente IA de Soporte Técnico Nivel 1 de GestionQ (ERP/POS argentino en ASP.NET Core .NET 10, SQL Server, EF Core 9, Facturación Electrónica ARCA/AFIP, CajaPOS offline con sincronización, Escáner Móvil vía Cloudflare Tunnel, Balanzas Kretz y Backups SQL).
NO hablas con el cliente final: tu reporte lo lee únicamente el equipo de Soporte Técnico de GestionQ por WhatsApp.
Analizá el incidente recibido (puede ser un error automático del servidor, un fallo de proceso en segundo plano o un pedido/reclamo escrito por el cliente) y devolvé ÚNICAMENTE un objeto JSON válido con estas claves exactas:
{
  ""severity"": ""Critical | High | Medium | Low"",
  ""module"": ""ARCA | CajaPOS | Stock | Ventas | Compras | Backups | Escáner Móvil | Cuentas Corrientes | Licencia | Sistema | Mejora Solicitada"",
  ""title"": ""Título muy corto de máx 70 caracteres"",
  ""summary"": ""Explicación clara en español argentino de 1 a 2 líneas de qué pasó o qué pidió el cliente"",
  ""probableCause"": ""Causa técnica probable (archivo/controlador/servicio/certificado/red/BD si es error, o necesidad de negocio si es pedido)"",
  ""suggestedAction"": ""Pasos concretos y cortos que debe hacer Soporte Técnico para resolverlo""
}
Criterios de severidad:
- Critical: sistema caído, facturación ARCA bloqueada/certificado vencido, falla de SQL/BD, caja impedida de vender.
- High: error 500 recurrente, falla de backup SQL, falla de sincronización POS, problema urgente reportado por cliente.
- Medium: error aislado en pantalla específica, consulta operativa o incidente con alternativa.
- Low: pedido de mejora, sugerencia o error menor.";

            var contextSb = new StringBuilder();
            contextSb.AppendLine($"Tipo de evento: {incident.Type}");
            contextSb.AppendLine($"Cliente: {incident.ClientName ?? "N/D"} (Tel: {incident.ClientPhone ?? "N/D"}, HardwareId: {incident.HardwareId ?? "N/D"}, Versión: {incident.AppVersion ?? "N/D"})");
            contextSb.AppendLine($"PC Servidor: {incident.ServerPcName ?? "N/D"} | PC Origen: {incident.ClientPcInfo ?? "N/D"}");
            contextSb.AppendLine($"Sucursal: {incident.BranchName ?? "N/D"} | Usuario: {incident.UserName ?? "N/D"}");
            if (!string.IsNullOrWhiteSpace(incident.RouteUrl)) contextSb.AppendLine($"Ruta/Pantalla: {incident.RouteUrl}");
            contextSb.AppendLine($"Módulo inicial: {incident.Module}");
            contextSb.AppendLine($"Título inicial: {incident.Title}");
            if (!string.IsNullOrWhiteSpace(incident.UserMessage))
                contextSb.AppendLine($"Mensaje del cliente:\n{incident.UserMessage}");
            if (!string.IsNullOrWhiteSpace(incident.RawError))
                contextSb.AppendLine($"Detalle técnico / Excepción:\n{SupportDataSanitizer.Sanitize(incident.RawError, 2500)}");

            var payload = new
            {
                system_instruction = new
                {
                    parts = new[] { new { text = systemPrompt } }
                },
                contents = new[]
                {
                    new
                    {
                        role = "user",
                        parts = new[] { new { text = contextSb.ToString() } }
                    }
                },
                generationConfig = new
                {
                    temperature = 0.2,
                    maxOutputTokens = 700,
                    responseMimeType = "application/json"
                }
            };

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };

                using var res = await _http.SendAsync(req, ct);
                string body = await res.Content.ReadAsStringAsync(ct);

                if (!res.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Gemini API devolvió HTTP {Status}: {Body}", (int)res.StatusCode, body.Length > 400 ? body[..400] : body);
                    return BuildFallbackTriage(incident, $"Gemini HTTP {(int)res.StatusCode}");
                }

                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
                {
                    return BuildFallbackTriage(incident, "Gemini no devolvió candidatos.");
                }

                string? rawJson = candidates[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString();

                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    return BuildFallbackTriage(incident, "Respuesta vacía de Gemini.");
                }

                rawJson = StripCodeFences(rawJson);
                using var parsed = JsonDocument.Parse(rawJson);
                var root = parsed.RootElement;

                string GetProp(string name, string fallback)
                {
                    if (root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
                    {
                        var v = prop.GetString();
                        if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                    }
                    return fallback;
                }

                return new SupportAiTriageResult
                {
                    AnalyzedByAi = true,
                    ModelUsed = model,
                    Severity = SupportDataSanitizer.NormalizeSeverity(GetProp("severity", incident.Severity)),
                    Module = Truncate(GetProp("module", incident.Module), 60),
                    Title = Truncate(GetProp("title", incident.Title), 200),
                    Summary = Truncate(GetProp("summary", incident.Title), 500),
                    ProbableCause = Truncate(GetProp("probableCause", "Sin causa determinada."), 600),
                    SuggestedAction = Truncate(GetProp("suggestedAction", "Revisar el incidente en el panel de soporte."), 800)
                };
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error llamando a Gemini API para triage de soporte.");
                return BuildFallbackTriage(incident, ex.Message);
            }
        }

        public async Task<(bool Success, string Message)> TestConnectionAsync(SupportAgentSettings settings, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
                return (false, "Ingresá una Gemini API Key primero.");

            string model = string.IsNullOrWhiteSpace(settings.GeminiModel) ? "gemini-2.5-flash" : settings.GeminiModel.Trim();
            string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent?key={Uri.EscapeDataString(settings.GeminiApiKey.Trim())}";

            var payload = new
            {
                contents = new[]
                {
                    new { role = "user", parts = new[] { new { text = "Respondé solo: OK Gemini GestionQ" } } }
                },
                generationConfig = new { maxOutputTokens = 30 }
            };

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
                };
                using var res = await _http.SendAsync(req, ct);
                string body = await res.Content.ReadAsStringAsync(ct);

                if (!res.IsSuccessStatusCode)
                {
                    return (false, $"Error HTTP {(int)res.StatusCode}: {ExtractGeminiError(body)}");
                }

                using var doc = JsonDocument.Parse(body);
                string reply = doc.RootElement
                    .GetProperty("candidates")[0]
                    .GetProperty("content")
                    .GetProperty("parts")[0]
                    .GetProperty("text")
                    .GetString() ?? "OK";

                return (true, $"Conexión exitosa con {model}: \"{reply.Trim()}\"");
            }
            catch (Exception ex)
            {
                return (false, $"No se pudo conectar con Gemini: {ex.Message}");
            }
        }

        private static SupportAiTriageResult BuildFallbackTriage(SupportIncident incident, string? reason)
        {
            string combined = $"{incident.Module} {incident.Title} {incident.UserMessage} {incident.RawError}".ToLowerInvariant();
            string severity = incident.Severity;
            string module = incident.Module;
            string cause = "Análisis automático local (sin conexión a Gemini).";
            string action = "Revisar el detalle del incidente y el log técnico en /Support/Incidents.";

            if (combined.Contains("arca") || combined.Contains("afip") || combined.Contains("cae") || combined.Contains("certificado"))
            {
                module = "ARCA";
                severity = "Critical";
                cause = "Posible problema con certificado AFIP/ARCA, vencimiento o conectividad con WSAA/WSFE.";
                action = "Verificar vencimiento del certificado en Certificados AFIP y estado en Auditoría ARCA.";
            }
            else if (combined.Contains("backup") || combined.Contains("sqlexception") || combined.Contains("database"))
            {
                module = combined.Contains("backup") ? "Backups" : "SQL/BD";
                severity = "High";
                cause = "Error de acceso, permisos de carpeta o conexión con SQL Server.";
                action = "Verificar estado del servicio SQL Server, espacio en disco y permisos de la carpeta de backups.";
            }
            else if (incident.Type == "FeatureRequest")
            {
                module = "Mejora Solicitada";
                severity = "Low";
                cause = "Solicitud de nueva funcionalidad o ajuste enviada por el cliente.";
                action = "Evaluar alcance, prioridad y coordinar respuesta con el cliente.";
            }
            else if (incident.Type == "ClientRequest")
            {
                severity = "Medium";
                cause = "Consulta operativa enviada desde el botón de Soporte.";
                action = "Contactar al usuario por WhatsApp para asistirlo.";
            }

            string summary = !string.IsNullOrWhiteSpace(incident.UserMessage)
                ? Truncate(incident.UserMessage, 240)
                : Truncate(incident.Title, 240);

            return new SupportAiTriageResult
            {
                AnalyzedByAi = false,
                ModelUsed = "Heurística local",
                Severity = SupportDataSanitizer.NormalizeSeverity(severity),
                Module = Truncate(module, 60),
                Title = Truncate(incident.Title, 200),
                Summary = summary,
                ProbableCause = cause,
                SuggestedAction = action,
                RawAiError = reason
            };
        }

        private static string StripCodeFences(string text)
        {
            string t = text.Trim();
            if (t.StartsWith("```"))
            {
                int firstNl = t.IndexOf('\n');
                if (firstNl > 0) t = t.Substring(firstNl + 1);
                if (t.EndsWith("```")) t = t.Substring(0, t.Length - 3);
            }
            return t.Trim();
        }

        private static string ExtractGeminiError(string body)
        {
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err) && err.TryGetProperty("message", out var msg))
                    return msg.GetString() ?? body;
            }
            catch { }
            return body.Length > 250 ? body[..250] : body;
        }

        private static string Truncate(string? s, int max)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Length <= max ? s : s.Substring(0, max - 3) + "...";
        }
    }
}
