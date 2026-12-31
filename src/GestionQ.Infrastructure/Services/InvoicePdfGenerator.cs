using GestionQ.Domain.Entities;
using QRCoder;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace GestionQ.Infrastructure.Services
{
    public class InvoicePdfGenerator : IInvoicePdfGenerator
    {
        public byte[] GeneratePdf(ElectronicInvoice invoice, string companyName, string companyCuit, string companyCondition, string companyAddress)
        {
            QuestPDF.Settings.License = LicenseType.Community;

            // Si la sucursal emisora tiene domicilio propio, usarlo en el comprobante (manteniendo el mismo CUIT)
            var branchAddress = invoice.Sale?.Branch?.Address ?? invoice.PointOfSale?.Branch?.Address;
            if (!string.IsNullOrWhiteSpace(branchAddress))
            {
                companyAddress = branchAddress;
            }

            byte[]? qrPngBytes = GenerateArcaQrPng(invoice, companyCuit);

            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(2, Unit.Centimetre);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(10));

                    page.Header().Element(c => ComposeHeader(c, invoice, companyName, companyCuit, companyCondition, companyAddress));
                    page.Content().Element(c => ComposeContent(c, invoice));
                    page.Footer().Element(c => ComposeFooter(c, invoice, qrPngBytes));
                });
            });

            return document.GeneratePdf();
        }

        private static byte[]? GenerateArcaQrPng(ElectronicInvoice invoice, string companyCuit)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(invoice.CAE)) return null;
                string cleanCuit = new string((companyCuit ?? string.Empty).Where(char.IsDigit).ToArray());
                string cleanCae = new string(invoice.CAE.Where(char.IsDigit).ToArray());
                if (!long.TryParse(cleanCuit, out long cuitNum) || cuitNum <= 0) return null;
                if (!long.TryParse(cleanCae, out long caeNum) || caeNum <= 0) return null;

                string cleanDoc = new string((invoice.DocNumber ?? string.Empty).Where(char.IsDigit).ToArray());
                long.TryParse(cleanDoc, out long docNum);

                var payload = new
                {
                    ver = 1,
                    fecha = invoice.IssueDate.ToString("yyyy-MM-dd"),
                    cuit = cuitNum,
                    ptoVta = invoice.PointOfSaleNumber,
                    tipoCmp = invoice.InvoiceTypeCode,
                    nroCmp = invoice.InvoiceNumber,
                    importe = Math.Round(invoice.TotalAmount, 2),
                    moneda = "PES",
                    ctz = 1,
                    tipoDocRec = invoice.DocTypeCode,
                    nroDocRec = docNum,
                    tipoCodAut = "E",
                    codAut = caeNum
                };

                string json = JsonSerializer.Serialize(payload);
                string base64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
                string qrUrl = $"https://www.afip.gob.ar/fe/qr/?p={base64}";

                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(qrUrl, QRCodeGenerator.ECCLevel.M);
                using var pngQr = new PngByteQRCode(data);
                return pngQr.GetGraphic(6);
            }
            catch
            {
                return null;
            }
        }

        private static string GetVoucherLetter(int code) => code switch
        {
            1 or 3 => "A",
            6 or 8 => "B",
            11 or 13 => "C",
            _ => "X"
        };

        private static string GetVoucherHeaderTitle(int code) => code switch
        {
            3 or 8 or 13 => "NOTA DE CRÉDITO",
            _ => "FACTURA"
        };

        private void ComposeHeader(IContainer container, ElectronicInvoice invoice, string companyName, string companyCuit, string companyCondition, string companyAddress)
        {
            container.Row(row =>
            {
                row.RelativeItem().Column(column =>
                {
                    column.Item().Text(companyName).FontSize(18).SemiBold();
                    if (!string.IsNullOrWhiteSpace(companyAddress))
                        column.Item().Text(companyAddress);
                    if (!string.IsNullOrWhiteSpace(companyCondition))
                        column.Item().Text($"Condición frente al IVA: {companyCondition}");
                });

                row.ConstantItem(85).Border(1).BorderColor(Colors.Grey.Darken1).Padding(4).Column(col =>
                {
                    col.Item().AlignCenter().Text(GetVoucherLetter(invoice.InvoiceTypeCode)).FontSize(26).Bold();
                    col.Item().AlignCenter().Text($"Cod. {invoice.InvoiceTypeCode:D3}").FontSize(8).SemiBold();
                });

                row.RelativeItem().Column(column =>
                {
                    column.Item().Text(GetVoucherHeaderTitle(invoice.InvoiceTypeCode)).FontSize(18).SemiBold().AlignRight();
                    column.Item().Text($"Nro: {invoice.FormattedVoucherNumber}").AlignRight();
                    column.Item().Text($"Fecha: {invoice.IssueDate:dd/MM/yyyy}").AlignRight();
                    column.Item().Text($"CUIT: {companyCuit}").AlignRight();
                });
            });
        }

        private void ComposeContent(IContainer container, ElectronicInvoice invoice)
        {
            bool isTypeA = invoice.InvoiceTypeCode == 1 || invoice.InvoiceTypeCode == 3;
            bool isTypeB = invoice.InvoiceTypeCode == 6 || invoice.InvoiceTypeCode == 8;

            container.PaddingVertical(1, Unit.Centimetre).Column(column =>
            {
                // Customer details
                column.Item().BorderBottom(1).BorderColor(Colors.Grey.Lighten2).PaddingBottom(5).Row(row =>
                {
                    row.RelativeItem().Text($"Cliente: {invoice.CustomerName}").SemiBold();
                    row.RelativeItem().Text($"IVA: {(string.IsNullOrWhiteSpace(invoice.CustomerTaxCondition) ? "Consumidor Final" : invoice.CustomerTaxCondition)}");
                    string docLabel = invoice.DocTypeCode == 80 ? "CUIT" : (invoice.DocTypeCode == 96 ? "DNI" : "Doc");
                    string docText = !string.IsNullOrWhiteSpace(invoice.DocNumber) && invoice.DocNumber != "0" ? $"{docLabel}: {invoice.DocNumber}" : "Sin Identificar";
                    row.RelativeItem().Text(docText).AlignRight();
                });

                column.Item().PaddingTop(10).Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.ConstantColumn(30);
                        columns.RelativeColumn();
                        columns.ConstantColumn(80);
                        columns.ConstantColumn(80);
                        columns.ConstantColumn(80);
                        columns.ConstantColumn(80);
                    });

                    table.Header(header =>
                    {
                        header.Cell().Text("#").SemiBold();
                        header.Cell().Text("Producto").SemiBold();
                        header.Cell().AlignRight().Text("Cantidad").SemiBold();
                        header.Cell().AlignRight().Text("Precio Unit.").SemiBold();
                        header.Cell().AlignRight().Text("Descuento").SemiBold();
                        header.Cell().AlignRight().Text("Subtotal").SemiBold();
                    });

                    if (invoice.Sale != null && invoice.Sale.Items != null)
                    {
                        int index = 1;
                        foreach (var item in invoice.Sale.Items)
                        {
                            var productName = item.Product?.Name ?? item.CustomName ?? "Producto";
                            table.Cell().Text(index.ToString());
                            table.Cell().Text(productName);
                            table.Cell().AlignRight().Text(item.Quantity.ToString("N2"));
                            table.Cell().AlignRight().Text($"$ {item.UnitPrice:N2}");
                            table.Cell().AlignRight().Text($"$ {item.DiscountAmount:N2}");
                            table.Cell().AlignRight().Text($"$ {(item.Quantity * item.UnitPrice - item.DiscountAmount):N2}");
                            index++;
                        }
                    }
                });

                // Totals
                column.Item().PaddingTop(20).AlignRight().Column(totals =>
                {
                    if (isTypeA)
                    {
                        totals.Item().Text($"Subtotal Neto: $ {invoice.NetAmount:N2}");
                        if (invoice.ExemptAmount > 0)
                            totals.Item().Text($"Exento: $ {invoice.ExemptAmount:N2}");
                        totals.Item().Text($"IVA: $ {invoice.VatAmount:N2}");
                    }
                    if (invoice.Sale?.PaymentDiscountAmount > 0)
                        totals.Item().Text($"Desc. Pago: -$ {invoice.Sale.PaymentDiscountAmount:N2}");

                    totals.Item().Text($"Total: $ {invoice.TotalAmount:N2}").FontSize(14).SemiBold();
                });

                // RG 5614 - Régimen de Transparencia Fiscal al Consumidor (Factura B)
                if (isTypeB && invoice.VatAmount > 0)
                {
                    column.Item().PaddingTop(14).Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten4).Padding(8).Column(tf =>
                    {
                        tf.Item().Text("Régimen de Transparencia Fiscal al Consumidor (Ley 27.743)").FontSize(8.5f).SemiBold();
                        tf.Item().Text($"IVA Contenido: $ {invoice.VatAmount:N2}").FontSize(9);
                    });
                }

                // Ley 27.618 / RG 5003 - Factura A emitida a Responsable Monotributo
                if (isTypeA && invoice.CondicionIVAReceptorId == 6)
                {
                    column.Item().PaddingTop(10).Border(1).BorderColor(Colors.Grey.Lighten1).Background(Colors.Grey.Lighten4).Padding(8).Text(
                        "El crédito fiscal discriminado en el presente comprobante, sólo podrá ser computado a efectos del Régimen de Sostenimiento e Inclusión Fiscal para Pequeños Contribuyentes de la Ley N° 27.618."
                    ).FontSize(8).Italic();
                }
            });
        }

        private void ComposeFooter(IContainer container, ElectronicInvoice invoice, byte[]? qrPngBytes)
        {
            container.Column(column =>
            {
                column.Item().LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                column.Item().PaddingTop(8).Row(row =>
                {
                    if (qrPngBytes != null)
                    {
                        row.ConstantItem(82).PaddingRight(10).Image(qrPngBytes);
                    }

                    row.RelativeItem().Column(col =>
                    {
                        col.Item().Text("Comprobante Autorizado por ARCA").FontSize(9).SemiBold();
                        col.Item().Text($"CAE: {invoice.CAE}").SemiBold();
                        col.Item().Text($"Vencimiento CAE: {invoice.CAEExpirationDate:dd/MM/yyyy}");
                        col.Item().PaddingTop(3).Text("Verifique este comprobante escaneando el código QR.").FontSize(8).FontColor(Colors.Grey.Darken1);
                    });

                    row.ConstantItem(90).AlignRight().AlignBottom().Text(x =>
                    {
                        x.Span("Página ");
                        x.CurrentPageNumber();
                        x.Span(" de ");
                        x.TotalPages();
                    });
                });
            });
        }
    }
}
