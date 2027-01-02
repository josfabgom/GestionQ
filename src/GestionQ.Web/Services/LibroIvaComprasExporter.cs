using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using GestionQ.Domain.Entities;

namespace GestionQ.Web.Services
{
    public static class LibroIvaComprasExporter
    {
        public static byte[] BuildMonthlyZip(List<Purchase> purchases, int year, int month)
        {
            using var zipStream = new MemoryStream();
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var cbteText = BuildCbteTxt(purchases);
                AddTextEntry(archive, $"LIBRO_IVA_DIGITAL_COMPRAS_CBTE_{year:D4}{month:D2}.txt", cbteText);

                var alicText = BuildAlicuotasTxt(purchases);
                AddTextEntry(archive, $"LIBRO_IVA_DIGITAL_COMPRAS_ALICUOTAS_{year:D4}{month:D2}.txt", alicText);

                var xlsxBytes = BuildExcel(purchases, year, month);
                var xlsxEntry = archive.CreateEntry($"Libro_IVA_Compras_{year:D4}_{month:D2}.xlsx", CompressionLevel.Optimal);
                using (var entryStream = xlsxEntry.Open())
                {
                    entryStream.Write(xlsxBytes, 0, xlsxBytes.Length);
                }
            }

            return zipStream.ToArray();
        }

        private static void AddTextEntry(ZipArchive archive, string fileName, string content)
        {
            var entry = archive.CreateEntry(fileName, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), Encoding.ASCII);
            writer.Write(content);
        }

        private static string FormatCents(decimal amount)
        {
            long cents = (long)Math.Round(Math.Abs(amount) * 100m, MidpointRounding.AwayFromZero);
            return cents.ToString("D15", CultureInfo.InvariantCulture);
        }

        private static string SanitizeAscii(string? text, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(text)) return new string(' ', maxLength);
            string normalized = text.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (char c in normalized)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark && c >= 32 && c <= 126)
                {
                    sb.Append(c);
                }
            }
            string clean = sb.ToString().Trim().ToUpperInvariant();
            if (clean.Length > maxLength) clean = clean.Substring(0, maxLength);
            return clean.PadRight(maxLength, ' ');
        }

        private static string CleanDocNumber(string? docNumber)
        {
            string digits = new string((docNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            if (string.IsNullOrEmpty(digits)) digits = "0";
            if (digits.Length > 20) digits = digits.Substring(0, 20);
            return digits.PadLeft(20, '0');
        }

        private static (int Pos, long Num) ParseVoucherNumbers(Purchase p)
        {
            int pos = 1;
            long num = p.Id;

            if (!string.IsNullOrWhiteSpace(p.PointOfSale))
            {
                string posDigits = new string(p.PointOfSale.Where(char.IsDigit).ToArray());
                if (int.TryParse(posDigits, out int parsedPos) && parsedPos > 0) pos = parsedPos;
            }
            if (!string.IsNullOrWhiteSpace(p.VoucherNumber))
            {
                string numDigits = new string(p.VoucherNumber.Where(char.IsDigit).ToArray());
                if (long.TryParse(numDigits, out long parsedNum) && parsedNum > 0) num = parsedNum;
            }
            else if (!string.IsNullOrWhiteSpace(p.ReferenceNumber))
            {
                var parts = p.ReferenceNumber.Split('-', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 2)
                {
                    string p0 = new string(parts[0].Where(char.IsDigit).ToArray());
                    string p1 = new string(parts[1].Where(char.IsDigit).ToArray());
                    if (int.TryParse(p0, out int pPos) && pPos > 0) pos = pPos;
                    if (long.TryParse(p1, out long pNum) && pNum > 0) num = pNum;
                }
                else
                {
                    string all = new string(p.ReferenceNumber.Where(char.IsDigit).ToArray());
                    if (long.TryParse(all, out long pNum) && pNum > 0) num = pNum;
                }
            }

            return (Math.Clamp(pos, 1, 99999), Math.Max(1, num));
        }

        public static int ResolveAfipVoucherTypeCode(Purchase p)
        {
            string letter = (p.VoucherLetter ?? "A").Trim().ToUpperInvariant();
            return (letter, p.DocumentType) switch
            {
                ("A", PurchaseDocumentType.Invoice) => 1,
                ("A", PurchaseDocumentType.DebitNote) => 2,
                ("A", PurchaseDocumentType.CreditNote) => 3,
                ("B", PurchaseDocumentType.Invoice) => 6,
                ("B", PurchaseDocumentType.DebitNote) => 7,
                ("B", PurchaseDocumentType.CreditNote) => 8,
                ("C", PurchaseDocumentType.Invoice) => 11,
                ("C", PurchaseDocumentType.DebitNote) => 12,
                ("C", PurchaseDocumentType.CreditNote) => 13,
                ("M", PurchaseDocumentType.Invoice) => 51,
                ("M", PurchaseDocumentType.DebitNote) => 52,
                ("M", PurchaseDocumentType.CreditNote) => 53,
                _ => p.DocumentType == PurchaseDocumentType.CreditNote ? 3 : 1
            };
        }

        private static int DetectAlicuotaCode(decimal net, decimal vat)
        {
            if (net <= 0 || vat <= 0) return 3; // 0%
            decimal pct = Math.Round((vat / net) * 100m, 1);
            if (Math.Abs(pct - 10.5m) <= 1.0m) return 4; // 10.5%
            if (Math.Abs(pct - 27.0m) <= 1.0m) return 6; // 27%
            if (Math.Abs(pct - 5.0m) <= 0.8m) return 8;  // 5%
            if (Math.Abs(pct - 2.5m) <= 0.5m) return 9;  // 2.5%
            return 5; // 21%
        }

        private static List<(int AlicCode, decimal Net, decimal Vat)> ComputeVatBreakdown(Purchase p)
        {
            int code = ResolveAfipVoucherTypeCode(p);
            bool isTypeC = code is 11 or 12 or 13;
            if (isTypeC) return new();

            // Si tiene ítems con alícuotas detalladas y suman cerca del VatAmount, agrupar por alícuota
            if (p.Items.Any() && p.Items.Sum(i => i.VatAmount) > 0.01m)
            {
                var groups = p.Items
                    .Where(i => i.VatAmount > 0 || i.SubTotal > 0)
                    .GroupBy(i => i.VatRate switch
                    {
                        21m => 5,
                        10.5m => 4,
                        27m => 6,
                        5m => 8,
                        2.5m => 9,
                        _ => 3
                    })
                    .Select(g => (
                        AlicCode: g.Key,
                        Net: Math.Round(g.Sum(x => p.CostsIncludeVat && x.VatRate > 0 ? x.SubTotal / (1m + x.VatRate / 100m) : x.SubTotal), 2),
                        Vat: Math.Round(g.Sum(x => x.VatAmount), 2)))
                    .Where(x => x.AlicCode != 3 && (x.Net > 0 || x.Vat > 0))
                    .ToList();

                if (groups.Any() && Math.Abs(groups.Sum(g => g.Vat) - p.VatAmount) <= Math.Max(2m, p.VatAmount * 0.05m))
                {
                    return groups;
                }
            }

            if (p.NetAmount > 0 || p.VatAmount > 0)
            {
                return new List<(int, decimal, decimal)>
                {
                    (DetectAlicuotaCode(p.NetAmount, p.VatAmount), Math.Round(p.NetAmount, 2), Math.Round(p.VatAmount, 2))
                };
            }

            return new();
        }

        private static string BuildCbteTxt(List<Purchase> purchases)
        {
            var sb = new StringBuilder();
            foreach (var p in purchases)
            {
                int typeCode = ResolveAfipVoucherTypeCode(p);
                bool isTypeC = typeCode is 11 or 12 or 13;
                var (pos, num) = ParseVoucherNumbers(p);
                var docDate = p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date;
                var breakdown = ComputeVatBreakdown(p);
                int cantAlic = isTypeC ? 0 : breakdown.Count;
                string codOp = (!isTypeC && p.VatAmount == 0 && p.ExemptAmount > 0) ? "E" : "0";
                decimal creditFiscal = isTypeC ? 0m : p.VatAmount;

                // 325 chars exactos según RG 3685 Compras Comprobantes
                sb.Append(docDate.ToString("yyyyMMdd"));                    // 1-8 Fecha
                sb.Append(typeCode.ToString("D3"));                         // 9-11 Tipo Cbte
                sb.Append(pos.ToString("D5"));                              // 12-16 Pto Vta
                sb.Append(num.ToString("D20"));                             // 17-36 Nro Cbte
                sb.Append(new string(' ', 16));                             // 37-52 Despacho importación
                sb.Append("80");                                            // 53-54 Cod Doc Vendedor (CUIT)
                sb.Append(CleanDocNumber(p.Supplier?.TaxId));               // 55-74 Nro Doc Vendedor
                sb.Append(SanitizeAscii(p.Supplier?.Name, 30));             // 75-104 Denominación Vendedor
                sb.Append(FormatCents(p.TotalAmount));                      // 105-119 Importe Total
                sb.Append(FormatCents(0m));                                 // 120-134 Conceptos no gravados
                sb.Append(FormatCents(isTypeC ? 0m : p.ExemptAmount));      // 135-149 Operaciones exentas
                sb.Append(FormatCents(0m));                                 // 150-164 Percep IVA
                sb.Append(FormatCents(0m));                                 // 165-179 Percep otros imp nac
                sb.Append(FormatCents(p.PerceptionsAmount));                // 180-194 Percep IIBB
                sb.Append(FormatCents(0m));                                 // 195-209 Percep municipales
                sb.Append(FormatCents(p.InternalTaxesAmount));              // 210-224 Impuestos internos
                sb.Append("PES");                                           // 225-227 Moneda
                sb.Append("0001000000");                                    // 228-237 Tipo de cambio
                sb.Append(Math.Min(9, cantAlic).ToString("D1"));            // 238 Cant alícuotas
                sb.Append(codOp);                                           // 239 Código operación
                sb.Append(FormatCents(creditFiscal));                       // 240-254 Crédito fiscal computable
                sb.Append(FormatCents(0m));                                 // 255-269 Otros tributos
                sb.Append(new string('0', 11));                             // 270-280 CUIT emisor/corredor
                sb.Append(new string(' ', 30));                             // 281-310 Denominación emisor/corredor
                sb.Append(FormatCents(0m));                                 // 311-325 IVA comisión
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        private static string BuildAlicuotasTxt(List<Purchase> purchases)
        {
            var sb = new StringBuilder();
            foreach (var p in purchases)
            {
                int typeCode = ResolveAfipVoucherTypeCode(p);
                var (pos, num) = ParseVoucherNumbers(p);
                var breakdown = ComputeVatBreakdown(p);

                foreach (var b in breakdown)
                {
                    // 84 chars exactos según RG 3685 Compras Alícuotas
                    sb.Append(typeCode.ToString("D3"));                     // 1-3 Tipo Cbte
                    sb.Append(pos.ToString("D5"));                          // 4-8 Pto Vta
                    sb.Append(num.ToString("D20"));                         // 9-28 Nro Cbte
                    sb.Append("80");                                        // 29-30 Cod Doc Vendedor
                    sb.Append(CleanDocNumber(p.Supplier?.TaxId));           // 31-50 Nro Doc Vendedor
                    sb.Append(FormatCents(b.Net));                          // 51-65 Importe Neto Gravado
                    sb.Append(b.AlicCode.ToString("D4"));                   // 66-69 Alícuota IVA
                    sb.Append(FormatCents(b.Vat));                          // 70-84 Impuesto Liquidado
                    sb.Append("\r\n");
                }
            }
            return sb.ToString();
        }

        public static byte[] BuildExcel(List<Purchase> purchases, int year, int month)
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add($"IVA Compras {year}-{month:D2}");

            string[] headers =
            {
                "Fecha", "Tipo", "Letra", "Cod AFIP", "Comprobante",
                "Proveedor", "CUIT", "Condición IVA",
                "Neto Gravado", "Exento", "IVA Crédito", "Percepciones", "Imp. Internos", "Total"
            };

            for (int c = 0; c < headers.Length; c++)
            {
                var cell = ws.Cell(1, c + 1);
                cell.Value = headers[c];
                cell.Style.Font.Bold = true;
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
                cell.Style.Font.FontColor = XLColor.White;
            }

            int row = 2;
            decimal sNet = 0, sEx = 0, sVat = 0, sPer = 0, sInt = 0, sTot = 0;

            foreach (var p in purchases)
            {
                decimal sign = p.DocumentType == PurchaseDocumentType.CreditNote ? -1m : 1m;
                var docDate = p.InvoiceDate.Year > 2000 ? p.InvoiceDate : p.Date;

                decimal net = p.NetAmount * sign;
                decimal ex = p.ExemptAmount * sign;
                decimal vat = p.VatAmount * sign;
                decimal per = p.PerceptionsAmount * sign;
                decimal itax = p.InternalTaxesAmount * sign;
                decimal tot = p.TotalAmount * sign;

                sNet += net; sEx += ex; sVat += vat; sPer += per; sInt += itax; sTot += tot;

                ws.Cell(row, 1).Value = docDate.ToString("dd/MM/yyyy");
                ws.Cell(row, 2).Value = p.DocumentTypeLabel;
                ws.Cell(row, 3).Value = p.VoucherLetter ?? "A";
                ws.Cell(row, 4).Value = ResolveAfipVoucherTypeCode(p);
                ws.Cell(row, 5).Value = p.ReferenceNumber ?? $"#{p.Id}";
                ws.Cell(row, 6).Value = p.Supplier?.Name ?? "-";
                ws.Cell(row, 7).Value = p.Supplier?.TaxId ?? "-";
                ws.Cell(row, 8).Value = p.Supplier?.TaxCondition?.Name ?? "-";
                ws.Cell(row, 9).Value = net;
                ws.Cell(row, 10).Value = ex;
                ws.Cell(row, 11).Value = vat;
                ws.Cell(row, 12).Value = per;
                ws.Cell(row, 13).Value = itax;
                ws.Cell(row, 14).Value = tot;

                for (int col = 9; col <= 14; col++)
                    ws.Cell(row, col).Style.NumberFormat.Format = "$ #,##0.00";
                row++;
            }

            ws.Cell(row, 8).Value = "TOTALES:";
            ws.Cell(row, 8).Style.Font.Bold = true;
            ws.Cell(row, 9).Value = sNet;
            ws.Cell(row, 10).Value = sEx;
            ws.Cell(row, 11).Value = sVat;
            ws.Cell(row, 12).Value = sPer;
            ws.Cell(row, 13).Value = sInt;
            ws.Cell(row, 14).Value = sTot;
            for (int col = 9; col <= 14; col++)
            {
                var cell = ws.Cell(row, col);
                cell.Style.Font.Bold = true;
                cell.Style.NumberFormat.Format = "$ #,##0.00";
                cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
            }

            ws.Columns().AdjustToContents();

            using var ms = new MemoryStream();
            wb.SaveAs(ms);
            return ms.ToArray();
        }
    }
}
