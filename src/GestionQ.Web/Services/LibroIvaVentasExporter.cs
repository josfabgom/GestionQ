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
    public static class LibroIvaVentasExporter
    {
        public static byte[] BuildMonthlyZip(List<ElectronicInvoice> invoices, int year, int month)
        {
            using var zipStream = new MemoryStream();
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
            {
                // 1. LIBRO_IVA_DIGITAL_VENTAS_CBTE.txt (RG 3685)
                var cbteText = BuildCbteTxt(invoices);
                AddTextEntry(archive, $"LIBRO_IVA_DIGITAL_VENTAS_CBTE_{year:D4}{month:D2}.txt", cbteText);

                // 2. LIBRO_IVA_DIGITAL_VENTAS_ALICUOTAS.txt (RG 3685)
                var alicText = BuildAlicuotasTxt(invoices);
                AddTextEntry(archive, $"LIBRO_IVA_DIGITAL_VENTAS_ALICUOTAS_{year:D4}{month:D2}.txt", alicText);

                // 3. Libro_IVA_Ventas_YYYY_MM.xlsx (Excel para contador)
                var xlsxBytes = BuildExcel(invoices, year, month);
                var xlsxEntry = archive.CreateEntry($"Libro_IVA_Ventas_{year:D4}_{month:D2}.xlsx", CompressionLevel.Optimal);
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

        private static int DetectAlicuotaCode(ElectronicInvoice inv)
        {
            if (inv.NetAmount <= 0 || inv.VatAmount <= 0) return 3; // 0%
            decimal pct = Math.Round((inv.VatAmount / inv.NetAmount) * 100m, 1);
            if (Math.Abs(pct - 10.5m) <= 1.0m) return 4; // 10.5%
            if (Math.Abs(pct - 27.0m) <= 1.0m) return 6; // 27%
            if (Math.Abs(pct - 5.0m) <= 0.8m) return 8;  // 5%
            if (Math.Abs(pct - 2.5m) <= 0.5m) return 9;  // 2.5%
            return 5; // 21%
        }

        private static string BuildCbteTxt(List<ElectronicInvoice> invoices)
        {
            var sb = new StringBuilder();
            foreach (var inv in invoices)
            {
                bool isTypeC = inv.InvoiceTypeCode == 11 || inv.InvoiceTypeCode == 12 || inv.InvoiceTypeCode == 13;
                bool hasVat = !isTypeC && inv.VatAmount > 0m;
                int cantAlic = hasVat ? 1 : (isTypeC ? 0 : (inv.ExemptAmount > 0 ? 1 : 0));
                string codOp = (!isTypeC && inv.VatAmount == 0 && inv.ExemptAmount > 0) ? "E" : "0";

                // 266 chars exactos por línea según diseño de registro RG 3685
                sb.Append(inv.IssueDate.ToString("yyyyMMdd"));          // 1-8 Fecha
                sb.Append(inv.InvoiceTypeCode.ToString("D3"));          // 9-11 Tipo Cbte
                sb.Append(inv.PointOfSaleNumber.ToString("D5"));        // 12-16 Pto Vta
                sb.Append(inv.InvoiceNumber.ToString("D20"));           // 17-36 Nro Desde
                sb.Append(inv.InvoiceNumber.ToString("D20"));           // 37-56 Nro Hasta
                sb.Append(inv.DocTypeCode.ToString("D2"));              // 57-58 Cod Doc Comprador
                sb.Append(CleanDocNumber(inv.DocNumber));               // 59-78 Nro Doc Comprador
                sb.Append(SanitizeAscii(inv.CustomerName, 30));         // 79-108 Nombre Comprador
                sb.Append(FormatCents(inv.TotalAmount));                // 109-123 Importe Total
                sb.Append(FormatCents(0m));                             // 124-138 Conceptos no gravados
                sb.Append(FormatCents(0m));                             // 139-153 Percep no categorizados
                sb.Append(FormatCents(isTypeC ? 0m : inv.ExemptAmount));// 154-168 Operaciones exentas
                sb.Append(FormatCents(0m));                             // 169-183 Percep imp nacionales
                sb.Append(FormatCents(0m));                             // 184-198 Percep IIBB
                sb.Append(FormatCents(0m));                             // 199-213 Percep municipales
                sb.Append(FormatCents(0m));                             // 214-228 Impuestos internos
                sb.Append("PES");                                       // 229-231 Moneda
                sb.Append("0001000000");                                // 232-241 Tipo de cambio (1.000000)
                sb.Append(cantAlic.ToString("D1"));                     // 242 Cant alícuotas
                sb.Append(codOp);                                       // 243 Código operación
                sb.Append(FormatCents(0m));                             // 244-258 Otros tributos
                sb.Append("00000000");                                  // 259-266 Fecha vto pago
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        private static string BuildAlicuotasTxt(List<ElectronicInvoice> invoices)
        {
            var sb = new StringBuilder();
            foreach (var inv in invoices)
            {
                bool isTypeC = inv.InvoiceTypeCode == 11 || inv.InvoiceTypeCode == 12 || inv.InvoiceTypeCode == 13;
                if (isTypeC) continue;
                if (inv.NetAmount <= 0 && inv.VatAmount <= 0) continue;

                int alicCode = DetectAlicuotaCode(inv);

                // 62 chars exactos por línea según diseño RG 3685
                sb.Append(inv.InvoiceTypeCode.ToString("D3"));          // 1-3 Tipo Cbte
                sb.Append(inv.PointOfSaleNumber.ToString("D5"));        // 4-8 Pto Vta
                sb.Append(inv.InvoiceNumber.ToString("D20"));           // 9-28 Nro Cbte
                sb.Append(FormatCents(inv.NetAmount));                  // 29-43 Importe Neto Gravado
                sb.Append(alicCode.ToString("D4"));                     // 44-47 Alícuota IVA
                sb.Append(FormatCents(inv.VatAmount));                  // 48-62 Impuesto Liquidado
                sb.Append("\r\n");
            }
            return sb.ToString();
        }

        private static byte[] BuildExcel(List<ElectronicInvoice> invoices, int year, int month)
        {
            using var wb = new XLWorkbook();
            var ws = wb.Worksheets.Add($"IVA Ventas {year}-{month:D2}");

            string[] headers =
            {
                "Fecha", "Tipo", "Cod.", "Pto. Vta.", "Número", "Comprobante",
                "Cliente", "Condición IVA", "Tipo Doc", "Nro Doc",
                "Neto Gravado", "IVA", "Exento", "Total", "CAE", "Vto CAE"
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
            decimal sumNet = 0m, sumVat = 0m, sumExempt = 0m, sumTotal = 0m;

            foreach (var inv in invoices)
            {
                bool isCreditNote = inv.InvoiceTypeCode == 3 || inv.InvoiceTypeCode == 8 || inv.InvoiceTypeCode == 13;
                decimal sign = isCreditNote ? -1m : 1m;
                decimal net = inv.NetAmount * sign;
                decimal vat = inv.VatAmount * sign;
                decimal exempt = inv.ExemptAmount * sign;
                decimal total = inv.TotalAmount * sign;

                sumNet += net;
                sumVat += vat;
                sumExempt += exempt;
                sumTotal += total;

                ws.Cell(row, 1).Value = inv.IssueDate.ToString("dd/MM/yyyy");
                ws.Cell(row, 2).Value = string.IsNullOrWhiteSpace(inv.InvoiceTypeDesc) ? ArcaAutomationService.GetInvoiceTypeDesc(inv.InvoiceTypeCode) : inv.InvoiceTypeDesc;
                ws.Cell(row, 3).Value = inv.InvoiceTypeCode;
                ws.Cell(row, 4).Value = inv.PointOfSaleNumber;
                ws.Cell(row, 5).Value = inv.InvoiceNumber;
                ws.Cell(row, 6).Value = inv.FormattedVoucherNumber;
                ws.Cell(row, 7).Value = inv.CustomerName;
                ws.Cell(row, 8).Value = string.IsNullOrWhiteSpace(inv.CustomerTaxCondition) ? "Consumidor Final" : inv.CustomerTaxCondition;
                ws.Cell(row, 9).Value = inv.DocTypeCode == 80 ? "CUIT" : (inv.DocTypeCode == 96 ? "DNI" : "CF");
                ws.Cell(row, 10).Value = inv.DocNumber;
                ws.Cell(row, 11).Value = net;
                ws.Cell(row, 12).Value = vat;
                ws.Cell(row, 13).Value = exempt;
                ws.Cell(row, 14).Value = total;
                ws.Cell(row, 15).Value = inv.CAE;
                ws.Cell(row, 16).Value = inv.CAEExpirationDate.ToString("dd/MM/yyyy");

                for (int col = 11; col <= 14; col++)
                {
                    ws.Cell(row, col).Style.NumberFormat.Format = "$ #,##0.00";
                }
                row++;
            }

            // Fila de Totales
            ws.Cell(row, 10).Value = "TOTALES:";
            ws.Cell(row, 10).Style.Font.Bold = true;
            ws.Cell(row, 11).Value = sumNet;
            ws.Cell(row, 12).Value = sumVat;
            ws.Cell(row, 13).Value = sumExempt;
            ws.Cell(row, 14).Value = sumTotal;
            for (int col = 11; col <= 14; col++)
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
