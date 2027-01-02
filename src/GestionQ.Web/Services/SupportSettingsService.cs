using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using GestionQ.Infrastructure.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.Web.Services
{
    public interface ISupportSettingsService
    {
        Task<SupportAgentSettings> GetSettingsAsync();
        Task SaveSettingsAsync(SupportAgentSettings settings, bool keepExistingGeminiKey, bool keepExistingWhatsAppKey);
        Task MarkDailyDigestSentAsync(string dateIso);
    }

    public class SupportSettingsService : ISupportSettingsService
    {
        private readonly ApplicationDbContext _context;
        private readonly IDataProtector _protector;
        private const string EncPrefix = "ENC::";

        public SupportSettingsService(ApplicationDbContext context, IDataProtectionProvider dataProtectionProvider)
        {
            _context = context;
            _protector = dataProtectionProvider.CreateProtector("GestionQ.SupportAgent.Secrets.v1");
        }

        public async Task<SupportAgentSettings> GetSettingsAsync()
        {
            var dict = await _context.SystemSettings
                .AsNoTracking()
                .Where(s => s.Key.StartsWith("Support_"))
                .ToDictionaryAsync(s => s.Key, s => s.Value ?? string.Empty);

            string Get(string key, string fallback = "") =>
                dict.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val) ? val : fallback;

            bool GetBool(string key, bool fallback) =>
                dict.TryGetValue(key, out var val) && bool.TryParse(val, out var b) ? b : fallback;

            int GetInt(string key, int fallback) =>
                dict.TryGetValue(key, out var val) && int.TryParse(val, out var n) ? n : fallback;

            return new SupportAgentSettings
            {
                Enabled = GetBool("Support_Enabled", true),
                AutoCaptureErrors = GetBool("Support_AutoCaptureErrors", true),
                ClientButtonEnabled = GetBool("Support_ClientButtonEnabled", true),
                DedupeWindowMinutes = Math.Clamp(GetInt("Support_DedupeWindowMinutes", 30), 1, 1440),
                MinSeverityNotify = SupportDataSanitizer.NormalizeSeverity(Get("Support_MinSeverityNotify", "Medium")),
                GeminiApiKey = UnprotectSafe(Get("Support_GeminiApiKey")),
                GeminiModel = Get("Support_GeminiModel", "gemini-2.5-flash"),
                WhatsAppProvider = NormalizeProvider(Get("Support_WhatsAppProvider", "Telegram")),
                WhatsAppPhone = Get("Support_WhatsAppPhone"),
                WhatsAppApiKey = UnprotectSafe(Get("Support_WhatsAppApiKey")),
                WhatsAppPhoneNumberId = Get("Support_WhatsAppPhoneNumberId"),
                WhatsAppWebhookUrl = Get("Support_WhatsAppWebhookUrl"),
                DailyDigestEnabled = GetBool("Support_DailyDigestEnabled", false),
                DailyDigestHour = Math.Clamp(GetInt("Support_DailyDigestHour", 20), 0, 23),
                LastDailyDigestDate = Get("Support_LastDailyDigestDate")
            };
        }

        public async Task SaveSettingsAsync(SupportAgentSettings settings, bool keepExistingGeminiKey, bool keepExistingWhatsAppKey)
        {
            var existing = await GetSettingsAsync();
            string geminiKeyToSave = keepExistingGeminiKey ? existing.GeminiApiKey : (settings.GeminiApiKey ?? string.Empty).Trim();
            string wpKeyToSave = keepExistingWhatsAppKey ? existing.WhatsAppApiKey : (settings.WhatsAppApiKey ?? string.Empty).Trim();

            var pairs = new Dictionary<string, (string Value, string Desc)>
            {
                ["Support_Enabled"] = (settings.Enabled.ToString(), "Agente IA de Soporte habilitado"),
                ["Support_AutoCaptureErrors"] = (settings.AutoCaptureErrors.ToString(), "Capturar errores automáticos del sistema"),
                ["Support_ClientButtonEnabled"] = (settings.ClientButtonEnabled.ToString(), "Mostrar botón de reporte para el cliente"),
                ["Support_DedupeWindowMinutes"] = (Math.Clamp(settings.DedupeWindowMinutes, 1, 1440).ToString(), "Minutos de deduplicación de alertas"),
                ["Support_MinSeverityNotify"] = (SupportDataSanitizer.NormalizeSeverity(settings.MinSeverityNotify), "Severidad mínima para notificar por WhatsApp"),
                ["Support_GeminiApiKey"] = (ProtectSafe(geminiKeyToSave), "API Key de Google Gemini (cifrada)"),
                ["Support_GeminiModel"] = (string.IsNullOrWhiteSpace(settings.GeminiModel) ? "gemini-2.5-flash" : settings.GeminiModel.Trim(), "Modelo de Gemini para triage"),
                ["Support_WhatsAppProvider"] = (NormalizeProvider(settings.WhatsAppProvider), "Proveedor de envío de alertas (Telegram / WhatsApp)"),
                ["Support_WhatsAppPhone"] = (NormalizeTarget(NormalizeProvider(settings.WhatsAppProvider), settings.WhatsAppPhone), "Chat ID de Telegram o Teléfono WhatsApp de Soporte"),
                ["Support_WhatsAppApiKey"] = (ProtectSafe(wpKeyToSave), "API Key / Token de WhatsApp (cifrada)"),
                ["Support_WhatsAppPhoneNumberId"] = ((settings.WhatsAppPhoneNumberId ?? string.Empty).Trim(), "Phone Number ID (Meta Cloud API)"),
                ["Support_WhatsAppWebhookUrl"] = ((settings.WhatsAppWebhookUrl ?? string.Empty).Trim(), "URL Webhook (Evolution API / n8n / propio)"),
                ["Support_DailyDigestEnabled"] = (settings.DailyDigestEnabled.ToString(), "Enviar resumen diario de salud por WhatsApp"),
                ["Support_DailyDigestHour"] = (Math.Clamp(settings.DailyDigestHour, 0, 23).ToString(), "Hora del resumen diario (0-23)")
            };

            var keys = pairs.Keys.ToList();
            var dbSettings = await _context.SystemSettings
                .Where(s => keys.Contains(s.Key))
                .ToListAsync();

            foreach (var kv in pairs)
            {
                var item = dbSettings.FirstOrDefault(s => s.Key == kv.Key);
                if (item == null)
                {
                    _context.SystemSettings.Add(new SystemSetting
                    {
                        Key = kv.Key,
                        Value = kv.Value.Value,
                        Description = kv.Value.Desc
                    });
                }
                else
                {
                    item.Value = kv.Value.Value;
                }
            }

            await _context.SaveChangesAsync();
        }

        public async Task MarkDailyDigestSentAsync(string dateIso)
        {
            var item = await _context.SystemSettings.FirstOrDefaultAsync(s => s.Key == "Support_LastDailyDigestDate");
            if (item == null)
            {
                _context.SystemSettings.Add(new SystemSetting
                {
                    Key = "Support_LastDailyDigestDate",
                    Value = dateIso,
                    Description = "Última fecha de resumen diario enviado"
                });
            }
            else
            {
                item.Value = dateIso;
            }
            await _context.SaveChangesAsync();
        }

        private string ProtectSafe(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            try { return EncPrefix + _protector.Protect(raw); }
            catch { return raw; }
        }

        private string UnprotectSafe(string stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return string.Empty;
            if (!stored.StartsWith(EncPrefix, StringComparison.Ordinal)) return stored;
            try { return _protector.Unprotect(stored.Substring(EncPrefix.Length)); }
            catch { return string.Empty; }
        }

        private static string NormalizeProvider(string? provider)
        {
            string p = (provider ?? string.Empty).Trim();
            return p switch
            {
                "MetaCloudApi" => "MetaCloudApi",
                "CustomWebhook" => "CustomWebhook",
                _ => "Telegram"
            };
        }

        private static string NormalizeTarget(string provider, string? target)
        {
            if (string.IsNullOrWhiteSpace(target)) return string.Empty;
            string t = target.Trim();
            if (provider == "Telegram")
            {
                // Chat ID de Telegram puede ser positivo (usuario) o negativo (grupo, ej: -1001234567890)
                bool neg = t.StartsWith("-");
                var digits = new string(t.Where(char.IsDigit).ToArray());
                return string.IsNullOrEmpty(digits) ? string.Empty : (neg ? "-" + digits : digits);
            }
            return new string(t.Where(char.IsDigit).ToArray());
        }
    }
}
