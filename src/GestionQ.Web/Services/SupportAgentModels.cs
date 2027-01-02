using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace GestionQ.Web.Services
{
    public class SupportAgentSettings
    {
        public bool Enabled { get; set; } = true;
        public bool AutoCaptureErrors { get; set; } = true;
        public bool ClientButtonEnabled { get; set; } = true;
        public int DedupeWindowMinutes { get; set; } = 30;
        /// <summary>Low | Medium | High | Critical</summary>
        public string MinSeverityNotify { get; set; } = "Medium";

        // Gemini AI
        public string GeminiApiKey { get; set; } = string.Empty;
        public string GeminiModel { get; set; } = "gemini-2.5-flash";

        // Canal de Notificación (Telegram / WhatsApp)
        /// <summary>Telegram | MetaCloudApi | CustomWebhook</summary>
        public string WhatsAppProvider { get; set; } = "Telegram";
        public string WhatsAppPhone { get; set; } = string.Empty;
        public string WhatsAppApiKey { get; set; } = string.Empty;
        public string WhatsAppPhoneNumberId { get; set; } = string.Empty;
        public string WhatsAppWebhookUrl { get; set; } = string.Empty;

        // Resumen diario de salud
        public bool DailyDigestEnabled { get; set; } = false;
        public int DailyDigestHour { get; set; } = 20;
        public string? LastDailyDigestDate { get; set; }

        public bool HasGeminiKey => !string.IsNullOrWhiteSpace(GeminiApiKey);
        public bool HasWhatsAppKey => !string.IsNullOrWhiteSpace(WhatsAppApiKey);

        public bool IsWhatsAppConfigured =>
            WhatsAppProvider switch
            {
                "Telegram" => !string.IsNullOrWhiteSpace(WhatsAppPhone) && !string.IsNullOrWhiteSpace(WhatsAppApiKey),
                "MetaCloudApi" => !string.IsNullOrWhiteSpace(WhatsAppPhone) && !string.IsNullOrWhiteSpace(WhatsAppApiKey) && !string.IsNullOrWhiteSpace(WhatsAppPhoneNumberId),
                "CustomWebhook" => !string.IsNullOrWhiteSpace(WhatsAppWebhookUrl),
                _ => false
            };
    }

    public class SupportReportEnvelope
    {
        /// <summary>AutoError | BackgroundError | ClientError | ClientRequest | FeatureRequest</summary>
        public string Type { get; set; } = "AutoError";
        public string SuggestedSeverity { get; set; } = "Medium";
        public string Module { get; set; } = "Sistema";
        public string Title { get; set; } = string.Empty;
        public string? UserMessage { get; set; }
        public string? RawError { get; set; }
        public string? RouteUrl { get; set; }
        public string? UserName { get; set; }
        public string? BranchName { get; set; }
        public string? ClientPcInfo { get; set; }
        public string? ScreenshotPath { get; set; }
        public bool ForceNotify { get; set; } = false;
        public DateTime OccurredAt { get; set; } = DateTime.Now;
    }

    public class SupportAiTriageResult
    {
        public bool AnalyzedByAi { get; set; }
        public string ModelUsed { get; set; } = "Heurística local";
        public string Severity { get; set; } = "Medium";
        public string Module { get; set; } = "Sistema";
        public string Title { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string ProbableCause { get; set; } = string.Empty;
        public string SuggestedAction { get; set; } = string.Empty;
        public string? RawAiError { get; set; }
    }

    public class SupportSendResult
    {
        public bool Success { get; set; }
        public string Channel { get; set; } = "WhatsApp";
        public string? ErrorMessage { get; set; }
    }

    public static class SupportDataSanitizer
    {
        private static readonly Regex SecretPattern = new(
            @"(?i)(password|pwd|passwd|secret|apikey|api_key|token|licensekey|access_token|authorization)\s*([:=])\s*([^\s;&""'\r\n]+)",
            RegexOptions.Compiled);

        private static readonly Regex BearerPattern = new(
            @"(?i)Bearer\s+[A-Za-z0-9\-\._~\+\/]+=*",
            RegexOptions.Compiled);

        private static readonly Regex ConnStrPattern = new(
            @"(?i)(Server|Data Source)=[^;\r\n]+;[^\r\n]*(Password|Pwd)=[^;\r\n]+",
            RegexOptions.Compiled);

        public static string? Sanitize(string? input, int maxLength = 4000)
        {
            if (string.IsNullOrWhiteSpace(input)) return input;
            string s = SecretPattern.Replace(input, "$1$2***");
            s = BearerPattern.Replace(s, "Bearer ***");
            s = ConnStrPattern.Replace(s, "[CONNECTION_STRING_REDACTED]");
            if (s.Length > maxLength)
            {
                s = s.Substring(0, maxLength) + "\n...[truncado]";
            }
            return s;
        }

        public static string ComputeFingerprint(string type, string module, string? routeUrl, string? rawErrorOrTitle)
        {
            string firstLine = string.Empty;
            if (!string.IsNullOrWhiteSpace(rawErrorOrTitle))
            {
                var lines = rawErrorOrTitle.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                firstLine = lines.Length > 0 ? lines[0].Trim() : rawErrorOrTitle.Trim();
                // Quitar IDs numéricos variables para agrupar el mismo error lógico
                firstLine = Regex.Replace(firstLine, @"\b\d{3,}\b", "#");
                if (firstLine.Length > 160) firstLine = firstLine.Substring(0, 160);
            }

            string normalizedRoute = (routeUrl ?? string.Empty).Split('?')[0].Trim().ToLowerInvariant();
            normalizedRoute = Regex.Replace(normalizedRoute, @"/\d+", "/{id}");

            string key = $"{type}|{module}|{normalizedRoute}|{firstLine}".ToLowerInvariant();
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
            return Convert.ToHexString(hash).Substring(0, 32);
        }

        public static int SeverityRank(string? severity) => (severity ?? "").Trim().ToLowerInvariant() switch
        {
            "critical" => 4,
            "high" => 3,
            "medium" => 2,
            "low" => 1,
            _ => 2
        };

        public static string NormalizeSeverity(string? severity) => (severity ?? "").Trim().ToLowerInvariant() switch
        {
            "critical" or "crítico" or "critico" => "Critical",
            "high" or "alto" or "alta" => "High",
            "low" or "bajo" or "baja" => "Low",
            _ => "Medium"
        };
    }
}
