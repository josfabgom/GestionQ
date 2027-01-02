using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GestionQ.Web.Services
{
    public class BarcodeLookupResult
    {
        public bool Found { get; set; }
        public string Barcode { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Brand { get; set; }
        public string? Quantity { get; set; }
        public string? CategoryHint { get; set; }
        public string? ImageUrl { get; set; }
        public string? Source { get; set; }
    }

    public interface IBarcodeLookupService
    {
        Task<BarcodeLookupResult> LookupExternalAsync(string barcode);
        Task<string?> DownloadProductImageAsync(string imageUrl, string webRootPath, int internalCode);
    }

    public class BarcodeLookupService : IBarcodeLookupService
    {
        private readonly HttpClient _http;
        private readonly ILogger<BarcodeLookupService> _logger;

        public BarcodeLookupService(HttpClient http, ILogger<BarcodeLookupService> logger)
        {
            _http = http;
            _logger = logger;
            _http.Timeout = TimeSpan.FromSeconds(4);
            if (!_http.DefaultRequestHeaders.UserAgent.Any())
            {
                _http.DefaultRequestHeaders.UserAgent.ParseAdd("GestionQ-ERP/1.0 (https://gestionq.local)");
            }
        }

        public async Task<BarcodeLookupResult> LookupExternalAsync(string barcode)
        {
            string clean = new string((barcode ?? string.Empty).Where(char.IsDigit).ToArray());
            if (clean.Length < 8)
            {
                return new BarcodeLookupResult { Found = false, Barcode = clean };
            }

            // 1. Open Food Facts (excelente cobertura en Argentina 779... para alimentos y bebidas)
            var res = await TryOpenFactsAsync(
                $"https://world.openfoodfacts.org/api/v2/product/{clean}.json?fields=product_name,product_name_es,brands,quantity,categories,image_front_url,image_url",
                clean,
                "Open Food Facts");
            if (res.Found) return res;

            // 2. Open Beauty Facts (perfumería / higiene)
            res = await TryOpenFactsAsync(
                $"https://world.openbeautyfacts.org/api/v2/product/{clean}.json?fields=product_name,product_name_es,brands,quantity,categories,image_front_url,image_url",
                clean,
                "Open Beauty Facts");
            if (res.Found) return res;

            // 3. Open Products Facts (limpieza / hogar / generales)
            res = await TryOpenFactsAsync(
                $"https://world.openproductsfacts.org/api/v2/product/{clean}.json?fields=product_name,product_name_es,brands,quantity,categories,image_front_url,image_url",
                clean,
                "Open Products Facts");
            if (res.Found) return res;

            // 4. UPCitemdb (fallback gratuito para ferretería, librería, bazar, electrónica)
            res = await TryUpcItemDbAsync(clean);
            if (res.Found) return res;

            return new BarcodeLookupResult { Found = false, Barcode = clean };
        }

        private async Task<BarcodeLookupResult> TryOpenFactsAsync(string url, string barcode, string sourceName)
        {
            try
            {
                using var resp = await _http.GetAsync(url);
                if (!resp.IsSuccessStatusCode) return new BarcodeLookupResult { Found = false, Barcode = barcode };

                string json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (!root.TryGetProperty("status", out var statusEl) || statusEl.GetInt32() != 1)
                    return new BarcodeLookupResult { Found = false, Barcode = barcode };

                if (!root.TryGetProperty("product", out var prod))
                    return new BarcodeLookupResult { Found = false, Barcode = barcode };

                string? nameEs = GetString(prod, "product_name_es");
                string? nameGeneric = GetString(prod, "product_name");
                string? rawName = !string.IsNullOrWhiteSpace(nameEs) ? nameEs : nameGeneric;
                string? brand = GetString(prod, "brands")?.Split(',').FirstOrDefault()?.Trim();
                string? qty = GetString(prod, "quantity");
                string? cat = GetString(prod, "categories")?.Split(',').FirstOrDefault()?.Trim();
                string? img = GetString(prod, "image_front_url") ?? GetString(prod, "image_url");

                if (string.IsNullOrWhiteSpace(rawName) && string.IsNullOrWhiteSpace(brand))
                    return new BarcodeLookupResult { Found = false, Barcode = barcode };

                string fullName = BuildDisplayName(rawName, brand, qty);
                return new BarcodeLookupResult
                {
                    Found = true,
                    Barcode = barcode,
                    Name = fullName,
                    Brand = brand,
                    Quantity = qty,
                    CategoryHint = cat,
                    ImageUrl = img,
                    Source = sourceName
                };
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Lookup {Source} falló para {Barcode}", sourceName, barcode);
                return new BarcodeLookupResult { Found = false, Barcode = barcode };
            }
        }

        private async Task<BarcodeLookupResult> TryUpcItemDbAsync(string barcode)
        {
            try
            {
                using var resp = await _http.GetAsync($"https://api.upcitemdb.com/prod/trial/lookup?upc={barcode}");
                if (!resp.IsSuccessStatusCode) return new BarcodeLookupResult { Found = false, Barcode = barcode };

                string json = await resp.Content.ReadAsStringAsync();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() == 0)
                    return new BarcodeLookupResult { Found = false, Barcode = barcode };

                var first = items[0];
                string? title = GetString(first, "title");
                string? brand = GetString(first, "brand");
                string? cat = GetString(first, "category");
                string? img = null;
                if (first.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Array && imgs.GetArrayLength() > 0)
                {
                    img = imgs[0].GetString();
                }

                if (string.IsNullOrWhiteSpace(title))
                    return new BarcodeLookupResult { Found = false, Barcode = barcode };

                return new BarcodeLookupResult
                {
                    Found = true,
                    Barcode = barcode,
                    Name = BuildDisplayName(title, brand, null),
                    Brand = brand,
                    CategoryHint = cat,
                    ImageUrl = img,
                    Source = "UPCitemdb"
                };
            }
            catch
            {
                return new BarcodeLookupResult { Found = false, Barcode = barcode };
            }
        }

        public async Task<string?> DownloadProductImageAsync(string imageUrl, string webRootPath, int internalCode)
        {
            if (string.IsNullOrWhiteSpace(imageUrl) ||
                (!imageUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                 !imageUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            try
            {
                using var resp = await _http.GetAsync(imageUrl);
                if (!resp.IsSuccessStatusCode) return null;

                string? mediaType = resp.Content.Headers.ContentType?.MediaType;
                if (string.IsNullOrWhiteSpace(mediaType) || !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    return null;

                var bytes = await resp.Content.ReadAsByteArrayAsync();
                if (bytes.Length == 0 || bytes.Length > 4 * 1024 * 1024) return null;

                string ext = mediaType.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png"
                    : mediaType.Contains("webp", StringComparison.OrdinalIgnoreCase) ? ".webp"
                    : ".jpg";

                string folder = Path.Combine(webRootPath, "images", "products");
                if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

                string fileName = $"{internalCode}_{Guid.NewGuid():N}{ext}";
                string filePath = Path.Combine(folder, fileName);
                await File.WriteAllBytesAsync(filePath, bytes);
                return $"/images/products/{fileName}";
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "No se pudo descargar imagen externa {Url}", imageUrl);
                return null;
            }
        }

        private static string? GetString(JsonElement el, string prop)
        {
            if (el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String)
            {
                string? s = v.GetString()?.Trim();
                return string.IsNullOrWhiteSpace(s) ? null : s;
            }
            return null;
        }

        private static string BuildDisplayName(string? name, string? brand, string? qty)
        {
            string result = (name ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(brand) && !result.Contains(brand, StringComparison.OrdinalIgnoreCase))
            {
                result = string.IsNullOrEmpty(result) ? brand : $"{brand} {result}";
            }
            if (!string.IsNullOrWhiteSpace(qty) && !result.Contains(qty, StringComparison.OrdinalIgnoreCase))
            {
                result = $"{result} {qty}".Trim();
            }
            if (result.Length > 100) result = result.Substring(0, 100).Trim();
            return result;
        }
    }
}
