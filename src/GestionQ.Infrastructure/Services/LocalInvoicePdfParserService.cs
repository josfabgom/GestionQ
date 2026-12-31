using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using GestionQ.Domain.Entities;
using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Tokens;
using ZXing;
using ZXing.Common;
using ZXing.SkiaSharp;

namespace GestionQ.Infrastructure.Services
{
    public class LocalInvoicePdfParserService : IInvoicePdfParserService
    {
        private static readonly Regex CuitRegex = new(@"\b(20|23|24|27|30|33|34)[-\s]?(\d{8})[-\s]?(\d)\b", RegexOptions.Compiled);
        private static readonly Regex DateRegex = new(@"\b(\d{1,2})[/\-](\d{1,2})[/\-](\d{2,4})\b", RegexOptions.Compiled);
        private static readonly Regex NumberRegex = new(@"(?<![A-Za-z0-9])\$?\s*(-?\d{1,3}(?:[.,]\d{3})*(?:[.,]\d{1,4})|-?\d+(?:[.,]\d{1,4})?)\s*%?(?![A-Za-z0-9])", RegexOptions.Compiled);

        public Task<ParsedInvoicePdfResult> ParseAsync(Stream pdfStream, string? ownCompanyCuit = null)
        {
            var result = new ParsedInvoicePdfResult();
            string? normalizedOwnCuit = NormalizeDigits(ownCompanyCuit);
            if (normalizedOwnCuit?.Length != 11) normalizedOwnCuit = null;

            try
            {
                using var ms = new MemoryStream();
                pdfStream.CopyTo(ms);
                ms.Position = 0;

                using var document = PdfDocument.Open(ms);
                result.PageCount = document.NumberOfPages;

                var allLines = new List<string>();
                string? qrPayloadUrl = null;

                foreach (var page in document.GetPages())
                {
                    // 1. Buscar QR en anotaciones de hipervínculo (rápido y 100% exacto cuando existe)
                    if (qrPayloadUrl == null)
                    {
                        qrPayloadUrl = TryExtractAfipQrFromAnnotations(page);
                    }

                    // 2. Buscar QR en imágenes embebidas dentro del PDF
                    if (qrPayloadUrl == null)
                    {
                        qrPayloadUrl = TryExtractAfipQrFromImages(page);
                    }

                    // 3. Reconstruir líneas de texto respetando coordenadas visuales (Y, X)
                    var pageLines = ExtractVisualLines(page);
                    allLines.AddRange(pageLines);
                }

                result.TextDetected = allLines.Sum(l => l.Length) >= 40;
                result.AppearsScannedImage = !result.TextDetected;

                // Decodificar QR AFIP / ARCA si se detectó
                if (!string.IsNullOrWhiteSpace(qrPayloadUrl))
                {
                    ApplyAfipQrPayload(qrPayloadUrl, result);
                }

                // Analizar texto estructurado
                if (result.TextDetected)
                {
                    ParseHeaderFromLines(allLines, normalizedOwnCuit, result);
                    ParseTotalsFromLines(allLines, result);
                    ParseItemsFromLines(allLines, result);
                }

                // Ajustes post-procesamiento y validaciones
                FinalizeTotals(result);

                if (!result.QrDetected && !result.TextDetected)
                {
                    result.Success = false;
                    result.ErrorMessage = "El PDF parece ser una imagen escaneada sin texto seleccionable ni QR legible. Podés cargarlo manualmente y adjuntarlo.";
                    return Task.FromResult(result);
                }

                if (result.AppearsScannedImage && result.QrDetected)
                {
                    result.Warnings.Add("Se leyó el QR oficial de AFIP/ARCA, pero el PDF es una imagen escaneada: completá los artículos manualmente.");
                }
                else if (result.Items.Count == 0)
                {
                    result.Warnings.Add("Se precargaron cabecera y totales, pero no se pudo identificar automáticamente la tabla de ítems de este proveedor. Podés agregarlos manualmente.");
                }

                result.Success = true;
                return Task.FromResult(result);
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = "No se pudo leer el archivo PDF: " + ex.Message;
                return Task.FromResult(result);
            }
        }

        private static string? TryExtractAfipQrFromAnnotations(Page page)
        {
            try
            {
                var annotations = page.ExperimentalAccess.GetAnnotations();
                foreach (var ann in annotations)
                {
                    var dict = ann.AnnotationDictionary;
                    if (dict == null) continue;

                    if (dict.TryGet(NameToken.A, out var actionObj) && actionObj is DictionaryToken actionDict)
                    {
                        if (actionDict.TryGet(NameToken.Uri, out var uriObj))
                        {
                            string? uri = uriObj is StringToken st ? st.Data : uriObj.ToString();
                            if (!string.IsNullOrWhiteSpace(uri) &&
                                (uri.Contains("afip.gob.ar/fe/qr", StringComparison.OrdinalIgnoreCase) ||
                                 uri.Contains("arca.gob.ar/fe/qr", StringComparison.OrdinalIgnoreCase)))
                            {
                                return uri;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Ignorar errores de anotaciones malformadas
            }
            return null;
        }

        private static string? TryExtractAfipQrFromImages(Page page)
        {
            var reader = new BarcodeReader
            {
                AutoRotate = true,
                Options = new DecodingOptions
                {
                    TryHarder = true,
                    TryInverted = true,
                    PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }
                }
            };

            try
            {
                foreach (var img in page.GetImages())
                {
                    // Ignorar imágenes enormes de fondo o íconos minúsculos
                    if (img.WidthInSamples < 40 || img.HeightInSamples < 40) continue;

                    byte[]? bytes = null;
                    if (img.TryGetPng(out var pngBytes) && pngBytes is { Length: > 0 })
                    {
                        bytes = pngBytes;
                    }
                    else if (img.RawBytes.Length > 0)
                    {
                        bytes = img.RawBytes.ToArray();
                    }

                    if (bytes == null || bytes.Length == 0) continue;

                    try
                    {
                        using var bitmap = SKBitmap.Decode(bytes);
                        if (bitmap == null) continue;

                        var decoded = reader.Decode(bitmap);
                        if (decoded != null && !string.IsNullOrWhiteSpace(decoded.Text))
                        {
                            if (decoded.Text.Contains("fe/qr", StringComparison.OrdinalIgnoreCase) ||
                                decoded.Text.TrimStart().StartsWith("{"))
                            {
                                return decoded.Text;
                            }
                        }
                    }
                    catch
                    {
                        // Continuar con siguiente imagen
                    }
                }
            }
            catch
            {
                // Ignorar errores al enumerar imágenes
            }

            return null;
        }

        private static void ApplyAfipQrPayload(string rawQr, ParsedInvoicePdfResult result)
        {
            try
            {
                string jsonStr = rawQr.Trim();
                int idx = jsonStr.IndexOf("p=", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    string b64 = jsonStr.Substring(idx + 2);
                    int amp = b64.IndexOf('&');
                    if (amp >= 0) b64 = b64.Substring(0, amp);
                    b64 = Uri.UnescapeDataString(b64).Replace('-', '+').Replace('_', '/').Trim();
                    int mod4 = b64.Length % 4;
                    if (mod4 > 0) b64 += new string('=', 4 - mod4);
                    jsonStr = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                }

                using var doc = JsonDocument.Parse(jsonStr);
                var root = doc.RootElement;

                result.QrDetected = true;

                if (root.TryGetProperty("cuit", out var cuitEl))
                {
                    string cuitRaw = cuitEl.ValueKind == JsonValueKind.Number
                        ? cuitEl.GetInt64().ToString(CultureInfo.InvariantCulture)
                        : (cuitEl.GetString() ?? "");
                    cuitRaw = NormalizeDigits(cuitRaw) ?? "";
                    if (cuitRaw.Length == 11)
                    {
                        result.SupplierCuit = FormatCuit(cuitRaw);
                    }
                }

                if (root.TryGetProperty("tipoCmp", out var tipoEl) && tipoEl.TryGetInt32(out int tipoCmp))
                {
                    var (docType, letter) = MapAfipVoucherType(tipoCmp);
                    result.DocumentType = docType;
                    result.VoucherLetter = letter;
                }

                if (root.TryGetProperty("ptoVta", out var ptoEl) && ptoEl.TryGetInt32(out int ptoVta))
                {
                    result.PointOfSale = ptoVta.ToString("D5");
                }

                if (root.TryGetProperty("nroCmp", out var nroEl) && nroEl.TryGetInt64(out long nroCmp))
                {
                    result.VoucherNumber = nroCmp.ToString("D8");
                }

                if (root.TryGetProperty("fecha", out var fechaEl))
                {
                    string? fStr = fechaEl.GetString();
                    if (DateTime.TryParseExact(fStr, new[] { "yyyy-MM-dd", "dd/MM/yyyy", "yyyyMMdd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    {
                        result.InvoiceDate = dt;
                    }
                }

                if (root.TryGetProperty("importe", out var impEl) && impEl.TryGetDecimal(out decimal imp) && imp > 0)
                {
                    result.TotalAmount = Math.Round(imp, 2);
                }

                if (root.TryGetProperty("codAut", out var caeEl))
                {
                    result.Cae = caeEl.ValueKind == JsonValueKind.Number
                        ? caeEl.GetInt64().ToString(CultureInfo.InvariantCulture)
                        : caeEl.GetString();
                }
            }
            catch
            {
                // Si el QR no era JSON AFIP válido, continuamos con el texto
            }
        }

        private static List<string> ExtractVisualLines(Page page)
        {
            var words = page.GetWords().ToList();
            if (!words.Any()) return new List<string>();

            var rows = new List<(double Y, List<Word> Words)>();
            const double yTolerance = 3.5;

            foreach (var word in words.OrderByDescending(w => w.BoundingBox.Bottom).ThenBy(w => w.BoundingBox.Left))
            {
                double y = word.BoundingBox.Bottom;
                int matchIdx = -1;
                double bestDiff = double.MaxValue;
                for (int i = 0; i < rows.Count; i++)
                {
                    double diff = Math.Abs(rows[i].Y - y);
                    if (diff <= yTolerance && diff < bestDiff)
                    {
                        bestDiff = diff;
                        matchIdx = i;
                    }
                }

                if (matchIdx >= 0)
                {
                    rows[matchIdx].Words.Add(word);
                }
                else
                {
                    rows.Add((y, new List<Word> { word }));
                }
            }

            var lines = new List<string>();
            foreach (var row in rows.OrderByDescending(r => r.Y))
            {
                var ordered = row.Words.OrderBy(w => w.BoundingBox.Left).ToList();
                var sb = new StringBuilder();
                Word? prev = null;
                foreach (var w in ordered)
                {
                    if (prev != null)
                    {
                        double gap = w.BoundingBox.Left - prev.BoundingBox.Right;
                        sb.Append(gap > 14 ? "   " : " ");
                    }
                    sb.Append(w.Text);
                    prev = w;
                }
                string line = sb.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lines.Add(line);
                }
            }

            return lines;
        }

        private static void ParseHeaderFromLines(List<string> lines, string? ownCompanyCuit, ParsedInvoicePdfResult result)
        {
            string headerText = string.Join("\n", lines.Take(Math.Min(45, lines.Count)));

            // 1. CUIT del emisor (si el QR no lo dio)
            if (string.IsNullOrWhiteSpace(result.SupplierCuit))
            {
                foreach (Match m in CuitRegex.Matches(headerText))
                {
                    string digits = m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value;
                    if (!IsValidCuit(digits)) continue;
                    if (ownCompanyCuit != null && digits == ownCompanyCuit) continue;

                    result.SupplierCuit = FormatCuit(digits);
                    break;
                }
            }

            // 2. Tipo y Letra de comprobante
            string headerUpper = RemoveDiacritics(headerText).ToUpperInvariant();

            if (!result.DocumentType.HasValue || string.IsNullOrWhiteSpace(result.VoucherLetter))
            {
                var codMatch = Regex.Match(headerUpper, @"COD\.?\s*0*(\d{1,3})\b");
                if (codMatch.Success && int.TryParse(codMatch.Groups[1].Value, out int afipCode))
                {
                    var (dt, let) = MapAfipVoucherType(afipCode);
                    result.DocumentType ??= dt;
                    if (string.IsNullOrWhiteSpace(result.VoucherLetter)) result.VoucherLetter = let;
                }
            }

            if (!result.DocumentType.HasValue)
            {
                if (headerUpper.Contains("NOTA DE CREDITO") || headerUpper.Contains("N. DE CREDITO") || Regex.IsMatch(headerUpper, @"\bN/?C\b"))
                    result.DocumentType = PurchaseDocumentType.CreditNote;
                else if (headerUpper.Contains("NOTA DE DEBITO") || headerUpper.Contains("N. DE DEBITO") || Regex.IsMatch(headerUpper, @"\bN/?D\b"))
                    result.DocumentType = PurchaseDocumentType.DebitNote;
                else if (headerUpper.Contains("REMITO"))
                    result.DocumentType = PurchaseDocumentType.DeliveryNote;
                else
                    result.DocumentType = PurchaseDocumentType.Invoice;
            }

            if (string.IsNullOrWhiteSpace(result.VoucherLetter))
            {
                var letterMatch = Regex.Match(headerUpper, @"(?:FACTURA|NOTA DE CREDITO|NOTA DE DEBITO|COMPROBANTE)\s+[""']?([ABCMRX])[""']?\b");
                if (letterMatch.Success)
                {
                    result.VoucherLetter = letterMatch.Groups[1].Value;
                }
                else
                {
                    // Letra aislada en las primeras 10 líneas (típico recuadro central AFIP)
                    foreach (var l in lines.Take(10))
                    {
                        var trimmed = l.Trim().ToUpperInvariant();
                        if (trimmed is "A" or "B" or "C" or "M" or "R" or "X")
                        {
                            result.VoucherLetter = trimmed;
                            break;
                        }
                    }
                }
            }

            // 3. Punto de Venta y Número
            if (string.IsNullOrWhiteSpace(result.PointOfSale) || string.IsNullOrWhiteSpace(result.VoucherNumber))
            {
                var pvMatch = Regex.Match(headerUpper, @"PUNTO DE VENTA\s*[:\-]?\s*(\d{1,5})");
                var nroMatch = Regex.Match(headerUpper, @"(?:COMP\.?\s*NRO\.?|NRO\.?\s*COMP\.?|NUMERO)\s*[:\-]?\s*(\d{1,8})");
                if (pvMatch.Success && nroMatch.Success)
                {
                    result.PointOfSale ??= pvMatch.Groups[1].Value.PadLeft(5, '0');
                    result.VoucherNumber ??= nroMatch.Groups[1].Value.PadLeft(8, '0');
                }
                else
                {
                    // Formato 00001-00012345 (evitando fechas y CUITs)
                    var compMatch = Regex.Match(headerText, @"(?<!\d)(\d{4,5})\s*[-]\s*(\d{6,8})(?!\d)");
                    if (compMatch.Success)
                    {
                        result.PointOfSale ??= compMatch.Groups[1].Value.PadLeft(5, '0');
                        result.VoucherNumber ??= compMatch.Groups[2].Value.PadLeft(8, '0');
                    }
                }
            }

            // 4. Fechas (Emisión y Vencimiento de Pago — ignorando Vto. de CAE)
            foreach (var line in lines.Take(Math.Min(50, lines.Count)))
            {
                string upper = RemoveDiacritics(line).ToUpperInvariant();

                if (!result.InvoiceDate.HasValue &&
                    (upper.Contains("FECHA DE EMISION") || upper.Contains("FECHA EMISION") || Regex.IsMatch(upper, @"\bFECHA\s*[:\-]")))
                {
                    if (!upper.Contains("VTO") && !upper.Contains("VENC") && !upper.Contains("INICIO DE ACT"))
                    {
                        var d = ExtractFirstDate(line);
                        if (d.HasValue) result.InvoiceDate = d.Value;
                    }
                }

                if (!result.DueDate.HasValue &&
                    (upper.Contains("VTO. PAGO") || upper.Contains("VENCIMIENTO DE PAGO") ||
                     (upper.Contains("VENCIMIENTO") && !upper.Contains("CAE") && !upper.Contains("CAI")) ||
                     (upper.Contains("FECHA DE VTO") && !upper.Contains("CAE") && !upper.Contains("CAI"))))
                {
                    var d = ExtractFirstDate(line);
                    if (d.HasValue) result.DueDate = d.Value;
                }

                if (string.IsNullOrWhiteSpace(result.Cae) && upper.Contains("CAE"))
                {
                    var caeMatch = Regex.Match(line, @"\b(\d{14})\b");
                    if (caeMatch.Success) result.Cae = caeMatch.Groups[1].Value;
                }
            }

            // 5. Razón social probable (si el proveedor no existe aún)
            foreach (var line in lines.Take(12))
            {
                string upper = RemoveDiacritics(line).ToUpperInvariant();
                var rsMatch = Regex.Match(line, @"(?:Raz[oó]n\s+Social|Denominaci[oó]n)\s*[:\-]\s*(.+?)(?:\s{3,}|CUIT|$)", RegexOptions.IgnoreCase);
                if (rsMatch.Success)
                {
                    result.SupplierNameGuess = rsMatch.Groups[1].Value.Trim();
                    break;
                }

                if (string.IsNullOrWhiteSpace(result.SupplierNameGuess))
                {
                    foreach (var seg in line.Split("   ", StringSplitOptions.RemoveEmptyEntries))
                    {
                        var cand = seg.Trim();
                        var candUpper = RemoveDiacritics(cand).ToUpperInvariant();
                        if (cand.Length >= 4 && cand.Length <= 70 &&
                            !candUpper.Contains("ORIGINAL") && !candUpper.Contains("DUPLICADO") &&
                            !candUpper.Contains("FACTURA") && !candUpper.Contains("NOTA DE") &&
                            !candUpper.Contains("REMITO") && !candUpper.Contains("COD.") &&
                            !candUpper.Contains("NRO:") && !candUpper.Contains("FECHA:") &&
                            !candUpper.Contains("CUIT") && !candUpper.Contains("CONDICION") &&
                            !Regex.IsMatch(candUpper, @"^[ABCMRX]$") &&
                            !Regex.IsMatch(candUpper, @"^\d+$"))
                        {
                            result.SupplierNameGuess = cand;
                            break;
                        }
                    }
                }
            }
        }

        private static void ParseTotalsFromLines(List<string> lines, ParsedInvoicePdfResult result)
        {
            decimal vatSum = 0m;
            bool foundSpecificVat = false;
            decimal perceptionsSum = 0m;
            bool foundPerceptions = false;
            decimal exemptSum = 0m;
            bool foundExempt = false;

            // Recorrer especialmente la mitad inferior / bloque de totales (o todas las líneas para facturas cortas)
            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                string upper = RemoveDiacritics(line).ToUpperInvariant();

                // Ignorar encabezados de tabla
                if (upper.Contains("CANTIDAD") && upper.Contains("PRECIO")) continue;

                decimal? lastNum = ExtractLastMoneyValue(line);
                if (!lastNum.HasValue) continue;

                // Total final
                if (Regex.IsMatch(upper, @"\b(IMPORTE\s+TOTAL|TOTAL\s+COMPROBANTE|TOTAL\s+FACTURA|TOTAL\s+A\s+PAGAR|TOTAL\s+GENERAL)\b") ||
                    Regex.IsMatch(upper, @"^TOTAL\s*[:\$]"))
                {
                    if (!result.TotalAmount.HasValue || lastNum.Value > 0)
                    {
                        // Si el QR ya trajo TotalAmount exacto, no pisarlo
                        if (!result.QrDetected)
                            result.TotalAmount = lastNum.Value;
                    }
                    continue;
                }

                // Neto Gravado
                if (Regex.IsMatch(upper, @"\b(IMPORTE\s+NETO\s+GRAVADO|NETO\s+GRAVADO|SUBTOTAL\s+GRAVADO|GRAVADO\s+21|GRAVADO\s+10)\b") ||
                    (Regex.IsMatch(upper, @"^SUBTOTAL\b") && !result.NetAmount.HasValue))
                {
                    if (upper.Contains("NO GRAVADO"))
                    {
                        exemptSum += lastNum.Value;
                        foundExempt = true;
                    }
                    else
                    {
                        result.NetAmount = (result.NetAmount ?? 0m) + lastNum.Value;
                    }
                    continue;
                }

                // Exento / No Gravado
                if (Regex.IsMatch(upper, @"\b(NETO\s+NO\s+GRAVADO|NO\s+GRAVADO|OP\.?\s*EXENTAS|EXENTO|CONCEPTOS\s+NO\s+GRAVADOS)\b"))
                {
                    exemptSum += lastNum.Value;
                    foundExempt = true;
                    continue;
                }

                // IVA por alícuota (AFIP imprime IVA 21%: $..., IVA 10.5%: $..., etc.)
                if (Regex.IsMatch(upper, @"\bI\.?V\.?A\.?\s*(21|10[.,]5|27|5|2[.,]5)\s*%"))
                {
                    // Evitar tomar el porcentaje como valor si la línea solo tenía el %
                    if (lastNum.Value != 21m && lastNum.Value != 10.5m && lastNum.Value != 27m && lastNum.Value != 5m && lastNum.Value != 2.5m || line.Contains('$') || Regex.Matches(line, @"\d+[.,]\d{2}").Count >= 1)
                    {
                        decimal? moneyVal = ExtractLastStrictCurrency(line) ?? lastNum;
                        if (moneyVal.HasValue && moneyVal.Value > 0)
                        {
                            vatSum += moneyVal.Value;
                            foundSpecificVat = true;
                        }
                    }
                    continue;
                }

                if (!foundSpecificVat && Regex.IsMatch(upper, @"\b(TOTAL\s+IVA|IMPORTE\s+IVA|IVA\s+INSCRIPTO|IVA\s*[:\$])") && !upper.Contains("CONDICION") && !upper.Contains("RESPONSABLE"))
                {
                    decimal? moneyVal = ExtractLastStrictCurrency(line) ?? lastNum;
                    if (moneyVal.HasValue && moneyVal.Value > 0)
                    {
                        result.VatAmount = moneyVal.Value;
                    }
                    continue;
                }

                // Percepciones / Otros Tributos
                if (Regex.IsMatch(upper, @"\b(IMPORTE\s+OTROS\s+TRIBUTOS|OTROS\s+TRIBUTOS|PERCEPCI[OÓ]N|PERCEP\.?\s*(IIBB|IVA|GAN|ING)|IIBB|INGRESOS\s+BRUTOS)\b"))
                {
                    decimal? moneyVal = ExtractLastStrictCurrency(line) ?? lastNum;
                    if (moneyVal.HasValue && moneyVal.Value > 0)
                    {
                        perceptionsSum += moneyVal.Value;
                        foundPerceptions = true;
                    }
                    continue;
                }

                // Impuestos Internos
                if (Regex.IsMatch(upper, @"\b(IMPUESTOS?\s+INTERNOS?|IMP\.?\s*INTERNOS?)\b"))
                {
                    decimal? moneyVal = ExtractLastStrictCurrency(line) ?? lastNum;
                    if (moneyVal.HasValue && moneyVal.Value > 0)
                    {
                        result.InternalTaxesAmount = (result.InternalTaxesAmount ?? 0m) + moneyVal.Value;
                    }
                    continue;
                }

                // Descuento Global (en zona de totales)
                if (i > lines.Count / 2 && Regex.IsMatch(upper, @"\b(DESCUENTO\s+GLOBAL|TOTAL\s+DESCUENTO|BONIFICACION\s+GENERAL|DESCUENTO\s*[:\$])"))
                {
                    decimal? moneyVal = ExtractLastStrictCurrency(line) ?? lastNum;
                    if (moneyVal.HasValue && moneyVal.Value != 0)
                    {
                        result.DiscountAmount = Math.Abs(moneyVal.Value);
                    }
                }
            }

            if (foundSpecificVat) result.VatAmount = Math.Round(vatSum, 2);
            if (foundPerceptions) result.PerceptionsAmount = Math.Round(perceptionsSum, 2);
            if (foundExempt) result.ExemptAmount = Math.Round(exemptSum, 2);
        }

        private static void ParseItemsFromLines(List<string> lines, ParsedInvoicePdfResult result)
        {
            int headerIdx = -1;
            bool headerIndicatesFinalPrices = result.VoucherLetter is "B" or "C";

            for (int i = 0; i < lines.Count; i++)
            {
                string u = RemoveDiacritics(lines[i]).ToUpperInvariant();
                bool hasDesc = u.Contains("PRODUCTO") || u.Contains("DESCRIPC") || u.Contains("DETALLE") || u.Contains("ARTICULO") || u.Contains("SERVICIO");
                bool hasMoneyOrQty = u.Contains("CANT") || u.Contains("PRECIO") || u.Contains("UNIT") || u.Contains("SUBTOTAL") || u.Contains("IMPORTE");
                if (hasDesc && hasMoneyOrQty)
                {
                    headerIdx = i;
                    if (u.Contains("SUBTOTAL C/IVA") || u.Contains("P. FINAL") || u.Contains("IVA INCL"))
                    {
                        headerIndicatesFinalPrices = true;
                    }
                    break;
                }
            }

            if (headerIdx < 0) return;

            result.CostsIncludeVat = headerIndicatesFinalPrices;

            var parsedItems = new List<ParsedInvoiceLineItem>();
            for (int i = headerIdx + 1; i < lines.Count; i++)
            {
                string line = lines[i].Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;

                string upper = RemoveDiacritics(line).ToUpperInvariant();

                // Detectar fin de tabla de ítems
                if (Regex.IsMatch(upper, @"^(SUBTOTAL|IMPORTE\s+NETO|IMPORTE\s+OTROS|IMPORTE\s+TOTAL|TOTAL\s*[:\$]|SON\s+PESOS|OBSERVACIONES|CAE\s*N|PAGINA|PAG\.\s*\d|COMPROBANTE\s+AUTORIZADO)"))
                {
                    break;
                }

                // Ignorar líneas repetidas de encabezado (en facturas multipágina)
                if ((upper.Contains("PRODUCTO") || upper.Contains("DESCRIPC")) && (upper.Contains("PRECIO") || upper.Contains("SUBTOTAL")))
                {
                    continue;
                }

                var item = TryParseItemLine(line, result.VoucherLetter);
                if (item != null)
                {
                    parsedItems.Add(item);
                }
                else if (parsedItems.Count > 0 && line.Length > 2 && line.Length < 80 && !NumberRegex.IsMatch(line) &&
                         !upper.Contains("CUIT") && !upper.Contains("DOMICILIO") && !upper.Contains("CONDICION"))
                {
                    // Continuación de descripción multilínea del ítem anterior
                    parsedItems[^1].Description = (parsedItems[^1].Description + " " + line).Trim();
                }
            }

            result.Items = parsedItems;
        }

        private static ParsedInvoiceLineItem? TryParseItemLine(string line, string? voucherLetter)
        {
            // Extraer todos los tokens numéricos con sus posiciones
            var matches = NumberRegex.Matches(line).Cast<Match>().ToList();
            if (matches.Count < 3) return null;

            var nums = new List<(decimal Value, int Index, int Length, bool HasPercent, string Raw)>();
            foreach (var m in matches)
            {
                if (TryParseFlexibleDecimal(m.Groups[1].Value, out decimal val))
                {
                    nums.Add((val, m.Index, m.Length, m.Value.Contains('%'), m.Value));
                }
            }

            if (nums.Count < 3) return null;

            // Los números del ítem están en la parte derecha de la línea.
            // Buscar desde el final una combinación matemáticamente coherente: Qty * UnitCost * (1 - Disc/100) ≈ Subtotal
            // Casos comunes AFIP:
            // A) [Qty, UnitCost, Subtotal] (3 números)
            // B) [Qty, UnitCost, Disc%, Subtotal] o [Qty, UnitCost, Disc%, ImpBonif, Subtotal] (4-5 números)
            // C) [Qty, UnitCost, Disc%, SubtotalNeto, VatRate%, SubtotalConIva] (6 números - Factura A Comprobantes en Línea!)
            int tailStart = Math.Max(0, nums.Count - 7);
            var tail = nums.Skip(tailStart).ToList();

            // Descartar si el primer número del tail parece ser el código SKU al principio de la línea (index == 0)
            if (tail.Count > 3 && tail[0].Index <= 2 && tail[0].Value == Math.Floor(tail[0].Value) && !tail[0].Raw.Contains(',') && !tail[0].Raw.Contains('.'))
            {
                tail = tail.Skip(1).ToList();
            }

            if (tail.Count < 3) return null;

            decimal qty = 0, unitCost = 0, discPct = 0, subtotal = 0;
            decimal vatRate = voucherLetter is "C" ? 0m : 21m;
            int qtyTokenIndex = -1;

            // Intentar detectar formato estándar AFIP Factura A: Qty | Unit | %Bonif | SubtotalNeto | AlicIVA% | SubtotalConIVA
            bool matched = false;
            if (tail.Count >= 5)
            {
                for (int i = 0; i <= tail.Count - 4; i++)
                {
                    decimal q = tail[i].Value;
                    decimal u = tail[i + 1].Value;
                    if (q <= 0 || u <= 0) continue;

                    // Chequear si tail[i+3] == q * u * (1 - disc/100)
                    decimal possibleDisc = tail[i + 2].Value;
                    if (possibleDisc >= 0 && possibleDisc < 100)
                    {
                        decimal expectedSub = q * u * (1m - possibleDisc / 100m);
                        for (int sIdx = i + 3; sIdx < tail.Count; sIdx++)
                        {
                            decimal candidateSub = tail[sIdx].Value;
                            if (IsApproxEqual(expectedSub, candidateSub))
                            {
                                qty = q;
                                unitCost = u;
                                discPct = possibleDisc;
                                subtotal = candidateSub;
                                qtyTokenIndex = tail[i].Index;
                                // Buscar posible alícuota IVA en los tokens restantes
                                for (int vIdx = sIdx + 1; vIdx < tail.Count; vIdx++)
                                {
                                    if (IsKnownVatRate(tail[vIdx].Value))
                                    {
                                        vatRate = tail[vIdx].Value;
                                        break;
                                    }
                                }
                                matched = true;
                                break;
                            }
                        }
                    }
                    if (matched) break;
                }
            }

            // Intentar relación directa: Qty * Unit ≈ Subtotal (con o sin IVA incluido)
            if (!matched)
            {
                decimal lastSub = tail[^1].Value;
                if (lastSub > 0)
                {
                    for (int qIdx = 0; qIdx < tail.Count - 2; qIdx++)
                    {
                        decimal q = tail[qIdx].Value;
                        if (q <= 0 || q > 100000) continue;

                        for (int uIdx = qIdx + 1; uIdx < tail.Count - 1; uIdx++)
                        {
                            decimal u = tail[uIdx].Value;
                            if (u <= 0) continue;

                            if (IsApproxEqual(q * u, lastSub))
                            {
                                qty = q;
                                unitCost = u;
                                subtotal = lastSub;
                                qtyTokenIndex = tail[qIdx].Index;
                                matched = true;
                                break;
                            }

                            // Verificar si último valor es Subtotal con IVA (21% o 10.5%)
                            foreach (decimal testVat in new[] { 21m, 10.5m, 27m })
                            {
                                if (IsApproxEqual(q * u * (1m + testVat / 100m), lastSub))
                                {
                                    qty = q;
                                    unitCost = u;
                                    vatRate = testVat;
                                    subtotal = Math.Round(q * u, 2);
                                    qtyTokenIndex = tail[qIdx].Index;
                                    matched = true;
                                    break;
                                }
                            }
                            if (matched) break;
                        }
                        if (matched) break;
                    }
                }
            }

            if (!matched || qtyTokenIndex <= 1) return null;

            string leftText = line.Substring(0, qtyTokenIndex).Trim();
            // Quitar número de renglón inicial si existe (ej. "1   Producto..." o "01   Producto...")
            leftText = Regex.Replace(leftText, @"^\d{1,3}\s{2,}", "").Trim();
            // Quitar unidad de medida pegada al final de la descripción (ej. "unidades", "u.", "kg")
            leftText = Regex.Replace(leftText, @"\s+(unidades|unidad|unid\.?|un\.?|u\.?|kg\.?|lts?\.?|cajas?|bultos?)$", "", RegexOptions.IgnoreCase).Trim();
            if (leftText.Length < 2) return null;

            string? sku = null;
            string description = leftText;

            // Separar SKU inicial si la línea arranca con código corto (ej: "00123   Coca Cola" o "ART-45 Leche")
            var skuMatch = Regex.Match(leftText, @"^([A-Za-z0-9\-_/.]{2,18})(?:\s{2,}|\s+)(.+)$");
            if (skuMatch.Success)
            {
                string candidateSku = skuMatch.Groups[1].Value;
                string restDesc = skuMatch.Groups[2].Value.Trim();
                // Considerar SKU si tiene al menos un dígito y el resto parece descripción real
                if (candidateSku.Any(char.IsDigit) && restDesc.Length >= 3)
                {
                    sku = candidateSku;
                    description = restDesc;
                }
            }

            return new ParsedInvoiceLineItem
            {
                SupplierSku = sku,
                Description = description,
                Quantity = qty,
                UnitCost = Math.Round(unitCost, 2),
                DiscountPercent = Math.Round(discPct, 2),
                VatRate = vatRate,
                LineSubtotal = Math.Round(subtotal, 2)
            };
        }

        private static void FinalizeTotals(ParsedInvoicePdfResult result)
        {
            // Para Factura C (Monotributo / Exento), no hay IVA discriminado
            if (result.VoucherLetter == "C")
            {
                result.VatAmount = 0m;
                if (!result.NetAmount.HasValue && result.TotalAmount.HasValue)
                {
                    result.NetAmount = result.TotalAmount.Value;
                }
                foreach (var it in result.Items) it.VatRate = 0m;
                return;
            }

            // Si tenemos Total y Neto en Factura A pero no se leyó línea de IVA explícita
            if (result.TotalAmount.HasValue && result.NetAmount.HasValue && !result.VatAmount.HasValue)
            {
                decimal diff = Math.Round(
                    result.TotalAmount.Value - result.NetAmount.Value - (result.ExemptAmount ?? 0m) - (result.PerceptionsAmount ?? 0m) - (result.InternalTaxesAmount ?? 0m) + (result.DiscountAmount ?? 0m),
                    2);
                if (diff > 0.01m && diff <= result.NetAmount.Value * 0.30m)
                {
                    result.VatAmount = diff;
                }
            }

            // Si no se leyeron totales de cabecera pero sí ítems, calcular desde ítems
            if (!result.TotalAmount.HasValue && result.Items.Any())
            {
                decimal sumSub = result.Items.Sum(i => i.LineSubtotal);
                if (result.CostsIncludeVat)
                {
                    result.TotalAmount = Math.Round(sumSub, 2);
                }
                else
                {
                    decimal sumVat = result.Items.Sum(i => Math.Round(i.LineSubtotal * (i.VatRate / 100m), 2));
                    result.NetAmount ??= Math.Round(sumSub, 2);
                    result.VatAmount ??= Math.Round(sumVat, 2);
                    result.TotalAmount = Math.Round(sumSub + sumVat + (result.PerceptionsAmount ?? 0m) + (result.InternalTaxesAmount ?? 0m), 2);
                }
            }
        }

        private static (PurchaseDocumentType DocType, string Letter) MapAfipVoucherType(int tipoCmp)
        {
            return tipoCmp switch
            {
                1 => (PurchaseDocumentType.Invoice, "A"),
                2 => (PurchaseDocumentType.DebitNote, "A"),
                3 => (PurchaseDocumentType.CreditNote, "A"),
                6 => (PurchaseDocumentType.Invoice, "B"),
                7 => (PurchaseDocumentType.DebitNote, "B"),
                8 => (PurchaseDocumentType.CreditNote, "B"),
                11 => (PurchaseDocumentType.Invoice, "C"),
                12 => (PurchaseDocumentType.DebitNote, "C"),
                13 => (PurchaseDocumentType.CreditNote, "C"),
                51 => (PurchaseDocumentType.Invoice, "M"),
                52 => (PurchaseDocumentType.DebitNote, "M"),
                53 => (PurchaseDocumentType.CreditNote, "M"),
                91 => (PurchaseDocumentType.DeliveryNote, "R"),
                201 => (PurchaseDocumentType.Invoice, "A"),
                202 => (PurchaseDocumentType.DebitNote, "A"),
                203 => (PurchaseDocumentType.CreditNote, "A"),
                206 => (PurchaseDocumentType.Invoice, "B"),
                207 => (PurchaseDocumentType.DebitNote, "B"),
                208 => (PurchaseDocumentType.CreditNote, "B"),
                211 => (PurchaseDocumentType.Invoice, "C"),
                212 => (PurchaseDocumentType.DebitNote, "C"),
                213 => (PurchaseDocumentType.CreditNote, "C"),
                _ => (PurchaseDocumentType.Invoice, "A")
            };
        }

        private static DateTime? ExtractFirstDate(string text)
        {
            var m = DateRegex.Match(text);
            if (!m.Success) return null;

            int d = int.Parse(m.Groups[1].Value);
            int mo = int.Parse(m.Groups[2].Value);
            int y = int.Parse(m.Groups[3].Value);
            if (y < 100) y += 2000;
            if (y < 2000 || y > 2100 || mo < 1 || mo > 12 || d < 1 || d > 31) return null;

            try { return new DateTime(y, mo, d); }
            catch { return null; }
        }

        private static decimal? ExtractLastMoneyValue(string line)
        {
            var matches = NumberRegex.Matches(line);
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                if (matches[i].Value.Contains('%')) continue;
                if (TryParseFlexibleDecimal(matches[i].Groups[1].Value, out decimal val))
                {
                    return Math.Round(val, 2);
                }
            }
            return null;
        }

        private static decimal? ExtractLastStrictCurrency(string line)
        {
            // Prioriza números con exactamente 2 decimales (típicos montos de factura)
            var matches = Regex.Matches(line, @"-?\d{1,3}(?:[.,]\d{3})*[.,]\d{2}(?!\d)|-?\d+[.,]\d{2}(?!\d)");
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                if (TryParseFlexibleDecimal(matches[i].Value, out decimal val))
                {
                    return Math.Round(val, 2);
                }
            }
            return null;
        }

        public static bool TryParseFlexibleDecimal(string raw, out decimal result)
        {
            result = 0m;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim().Replace("$", "").Replace(" ", "");
            int lastDot = s.LastIndexOf('.');
            int lastComma = s.LastIndexOf(',');

            if (lastDot >= 0 && lastComma >= 0)
            {
                if (lastComma > lastDot)
                {
                    // Formato AR/ES: 1.234.567,89
                    s = s.Replace(".", "").Replace(",", ".");
                }
                else
                {
                    // Formato US: 1,234,567.89
                    s = s.Replace(",", "");
                }
            }
            else if (lastComma >= 0)
            {
                int decimals = s.Length - lastComma - 1;
                if (decimals == 3 && s.Count(c => c == ',') >= 1 && s.Length > 4)
                    s = s.Replace(",", ""); // separador de miles
                else
                    s = s.Replace(",", ".");
            }
            else if (lastDot >= 0)
            {
                int dots = s.Count(c => c == '.');
                int decimals = s.Length - lastDot - 1;
                if (dots > 1 || (decimals == 3 && s.Length > 4 && !s.StartsWith("0.")))
                {
                    // 1.234.567 o 1.500 como miles
                    s = s.Replace(".", "");
                }
            }

            return decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result);
        }

        private static bool IsApproxEqual(decimal a, decimal b)
        {
            decimal diff = Math.Abs(a - b);
            decimal tol = Math.Max(0.15m, Math.Abs(b) * 0.015m);
            return diff <= tol;
        }

        private static bool IsKnownVatRate(decimal val) =>
            val == 21m || val == 10.5m || val == 27m || val == 5m || val == 2.5m || val == 0m;

        private static bool IsValidCuit(string digits)
        {
            if (digits.Length != 11 || !digits.All(char.IsDigit)) return false;
            int[] weights = { 5, 4, 3, 2, 7, 6, 5, 4, 3, 2 };
            int sum = 0;
            for (int i = 0; i < 10; i++) sum += (digits[i] - '0') * weights[i];
            int mod = 11 - (sum % 11);
            int check = mod == 11 ? 0 : (mod == 10 ? 9 : mod);
            return check == (digits[10] - '0');
        }

        private static string FormatCuit(string digits) =>
            digits.Length == 11 ? $"{digits[..2]}-{digits.Substring(2, 8)}-{digits[10]}" : digits;

        private static string? NormalizeDigits(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            var d = new string(input.Where(char.IsDigit).ToArray());
            return string.IsNullOrEmpty(d) ? null : d;
        }

        private static string RemoveDiacritics(string text)
        {
            var normalized = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(normalized.Length);
            foreach (var c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    sb.Append(c);
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }
    }
}
