using System;
using System.Linq;
using GestionQ.Domain.Entities;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace GestionQ.Infrastructure.Services
{
    public interface ITransferRemitoPdfGenerator
    {
        byte[] GeneratePdf(StockTransfer transfer, string companyName, string companyCuit);
    }

    public class TransferRemitoPdfGenerator : ITransferRemitoPdfGenerator
    {
        public byte[] GeneratePdf(StockTransfer transfer, string companyName, string companyCuit)
        {
            QuestPDF.Settings.License = LicenseType.Community;

            var document = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(1.8f, Unit.Centimetre);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(10));

                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().Text(companyName).FontSize(16).Bold();
                                if (!string.IsNullOrWhiteSpace(companyCuit))
                                    c.Item().Text($"CUIT: {companyCuit}").FontSize(9).FontColor(Colors.Grey.Darken2);
                                c.Item().Text("REMITO INTERNO DE TRANSFERENCIA ENTRE SUCURSALES").FontSize(11).SemiBold().FontColor(Colors.Blue.Darken2);
                            });

                            row.ConstantItem(170).Border(1).BorderColor(Colors.Grey.Medium).Padding(8).Column(c =>
                            {
                                c.Item().Text($"N° {transfer.TransferNumber}").FontSize(12).Bold();
                                c.Item().Text($"Fecha: {transfer.Date:dd/MM/yyyy HH:mm}").FontSize(9);
                                c.Item().Text($"Estado: {GetStatusLabel(transfer.Status)}").FontSize(9).Bold();
                            });
                        });

                        col.Item().PaddingTop(10).Row(row =>
                        {
                            row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(8).Column(c =>
                            {
                                c.Item().Text("SUCURSAL ORIGEN").FontSize(8).Bold().FontColor(Colors.Grey.Darken1);
                                c.Item().Text($"{transfer.OriginBranch?.Code} - {transfer.OriginBranch?.Name}").FontSize(11).Bold();
                                if (!string.IsNullOrWhiteSpace(transfer.OriginBranch?.Address))
                                    c.Item().Text(transfer.OriginBranch.Address).FontSize(9);
                            });

                            row.ConstantItem(12);

                            row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten1).Padding(8).Column(c =>
                            {
                                c.Item().Text("SUCURSAL DESTINO").FontSize(8).Bold().FontColor(Colors.Grey.Darken1);
                                c.Item().Text($"{transfer.DestinationBranch?.Code} - {transfer.DestinationBranch?.Name}").FontSize(11).Bold();
                                if (!string.IsNullOrWhiteSpace(transfer.DestinationBranch?.Address))
                                    c.Item().Text(transfer.DestinationBranch.Address).FontSize(9);
                            });
                        });

                        col.Item().PaddingTop(8).LineHorizontal(1).LineColor(Colors.Grey.Lighten1);
                    });

                    page.Content().PaddingTop(12).Column(col =>
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.ConstantColumn(65);
                                columns.ConstantColumn(95);
                                columns.RelativeColumn();
                                columns.ConstantColumn(75);
                                columns.ConstantColumn(75);
                            });

                            table.Header(header =>
                            {
                                header.Cell().Background(Colors.Grey.Lighten3).Padding(5).Text("Cód.").Bold();
                                header.Cell().Background(Colors.Grey.Lighten3).Padding(5).Text("Cód. Barras").Bold();
                                header.Cell().Background(Colors.Grey.Lighten3).Padding(5).Text("Producto").Bold();
                                header.Cell().Background(Colors.Grey.Lighten3).Padding(5).AlignRight().Text("Enviado").Bold();
                                header.Cell().Background(Colors.Grey.Lighten3).Padding(5).AlignRight().Text("Recibido").Bold();
                            });

                            foreach (var item in transfer.Items)
                            {
                                table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(5).Text(item.Product?.InternalCode.ToString() ?? "-");
                                table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(5).Text(item.Product?.Barcode ?? "-");
                                table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(5).Text(item.Product?.Name ?? $"Producto #{item.ProductId}");
                                table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(5).AlignRight().Text(item.SentQuantity.ToString("N2"));
                                table.Cell().BorderBottom(1).BorderColor(Colors.Grey.Lighten3).Padding(5).AlignRight().Text(item.ReceivedQuantity.HasValue ? item.ReceivedQuantity.Value.ToString("N2") : "______");
                            }
                        });

                        col.Item().PaddingTop(10).AlignRight().Text($"Total Unidades Enviadas: {transfer.Items.Sum(i => i.SentQuantity):N2}").Bold();

                        if (!string.IsNullOrWhiteSpace(transfer.Notes))
                        {
                            col.Item().PaddingTop(10).Border(1).BorderColor(Colors.Grey.Lighten2).Padding(8).Column(c =>
                            {
                                c.Item().Text("Observaciones:").Bold().FontSize(9);
                                c.Item().Text(transfer.Notes).FontSize(9);
                            });
                        }

                        col.Item().PaddingTop(40).Row(row =>
                        {
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().LineHorizontal(1).LineColor(Colors.Grey.Darken1);
                                c.Item().PaddingTop(4).AlignCenter().Text("Entregó (Origen)").FontSize(9);
                            });
                            row.ConstantItem(40);
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().LineHorizontal(1).LineColor(Colors.Grey.Darken1);
                                c.Item().PaddingTop(4).AlignCenter().Text("Recibió Conforme (Destino)").FontSize(9);
                            });
                        });
                    });

                    page.Footer().AlignCenter().Text(x =>
                    {
                        x.Span("Documento interno sin validez fiscal — Generado por GestionQ — Página ");
                        x.CurrentPageNumber();
                    });
                });
            });

            return document.GeneratePdf();
        }

        private static string GetStatusLabel(StockTransferStatus status) => status switch
        {
            StockTransferStatus.Draft => "Borrador",
            StockTransferStatus.InTransit => "En Tránsito",
            StockTransferStatus.Received => "Recibido",
            StockTransferStatus.Cancelled => "Anulado",
            _ => status.ToString()
        };
    }
}
