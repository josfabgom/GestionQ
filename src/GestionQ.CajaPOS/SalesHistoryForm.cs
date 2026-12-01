using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.EntityFrameworkCore;

namespace GestionQ.CajaPOS
{
    public class SalesHistoryForm : Form
    {
        private DataGridView gridSales;
        private Button btnReprintSale;
        private Button btnCancelSale;
        private Button btnClose;
        private Label lblTotalVentas;
        private int _cashRegisterId;
        private int _posNumber;
        private DateTime _openingDate;
        private Func<int, System.Threading.Tasks.Task>? _onReprintSale;

        public SalesHistoryForm(int cashRegisterId, int posNumber, DateTime openingDate, Func<int, System.Threading.Tasks.Task>? onReprintSale = null)
        {
            _cashRegisterId = cashRegisterId;
            _posNumber = posNumber;
            _openingDate = openingDate;
            _onReprintSale = onReprintSale;
            InitializeUI();
            LoadSales();
        }

        private void InitializeUI()
        {
            this.Text = "Historial de Ventas (Turno Actual)";
            this.Size = new Size(920, 500);
            this.StartPosition = FormStartPosition.CenterParent;
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;

            gridSales = new DataGridView
            {
                Location = new Point(10, 10),
                Size = new Size(880, 390),
                AllowUserToAddRows = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                BackgroundColor = Color.White,
                RowHeadersVisible = false,
                AllowUserToResizeRows = false
            };
            
            gridSales.Columns.Add("Id", "ID Local");
            gridSales.Columns.Add("Type", "Tipo");
            gridSales.Columns.Add("Ticket", "Comprobante");
            gridSales.Columns.Add("Date", "Fecha / Hora");
            gridSales.Columns.Add("Total", "Total");
            gridSales.Columns.Add("Status", "Estado");

            gridSales.Columns["Id"].Visible = false;
            gridSales.Columns["Type"].Width = 155;
            gridSales.Columns["Ticket"].Width = 155;
            gridSales.Columns["Date"].Width = 145;
            gridSales.Columns["Total"].Width = 110;
            gridSales.Columns["Status"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;

            btnCancelSale = new Button
            {
                Text = "Anular Venta",
                Location = new Point(10, 410),
                Size = new Size(140, 40),
                BackColor = Color.FromArgb(239, 68, 68),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            btnCancelSale.FlatAppearance.BorderSize = 0;
            btnCancelSale.Click += BtnCancelSale_Click;

            btnReprintSale = new Button
            {
                Text = "Reimprimir Ticket / ARCA",
                Location = new Point(160, 410),
                Size = new Size(230, 40),
                BackColor = Color.FromArgb(16, 185, 129),
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
            };
            btnReprintSale.FlatAppearance.BorderSize = 0;
            btnReprintSale.Click += async (s, e) =>
            {
                if (gridSales.SelectedRows.Count == 0 || _onReprintSale == null) return;
                int saleId = (int)gridSales.SelectedRows[0].Cells["Id"].Value;
                btnReprintSale.Enabled = false;
                try { await _onReprintSale(saleId); }
                finally { btnReprintSale.Enabled = true; }
            };

            btnClose = new Button
            {
                Text = "Cerrar",
                Location = new Point(790, 410),
                Size = new Size(100, 40),
                BackColor = Color.Gray,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 10, FontStyle.Bold)
            };
            btnClose.FlatAppearance.BorderSize = 0;
            btnClose.Click += (s, e) => this.Close();

            lblTotalVentas = new Label
            {
                Text = "TOTAL VENTAS: $0.00",
                Location = new Point(415, 420),
                AutoSize = true,
                Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(0, 123, 255)
            };

            this.Controls.Add(gridSales);
            this.Controls.Add(btnCancelSale);
            this.Controls.Add(btnReprintSale);
            this.Controls.Add(btnClose);
            this.Controls.Add(lblTotalVentas);
        }

        private static (string InvoiceType, string VoucherNumber, string CAE)? TryReadFiscalCache(Guid saleGlobalId)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FiscalTickets", $"{saleGlobalId}.json");
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                string invType = root.TryGetProperty("InvoiceType", out var tProp) ? (tProp.GetString() ?? "") : "";
                string voucher = root.TryGetProperty("VoucherNumber", out var vProp) ? (vProp.GetString() ?? "") : "";
                string cae = root.TryGetProperty("CAE", out var cProp) ? (cProp.GetString() ?? "") : "";
                return (invType, voucher, cae);
            }
            catch
            {
                return null;
            }
        }

        private void LoadSales()
        {
            gridSales.Rows.Clear();
            using var db = new LocalDbContext();
            var sales = db.Sales.Where(s => s.CashRegisterId == _cashRegisterId && s.Date >= _openingDate).OrderByDescending(s => s.Id).ToList();
            
            decimal sumTotal = 0;
            foreach (var sale in sales)
            {
                string ticketNo = $"{_posNumber:D5}-{sale.Id:D8}";
                string tipoLabel;
                bool isArcaAuthorized = false;
                bool isArcaPending = false;

                if (sale.RequestElectronicInvoice)
                {
                    var fiscal = TryReadFiscalCache(sale.GlobalId);
                    if (fiscal.HasValue && !string.IsNullOrWhiteSpace(fiscal.Value.VoucherNumber))
                    {
                        isArcaAuthorized = true;
                        ticketNo = fiscal.Value.VoucherNumber;
                        tipoLabel = string.IsNullOrWhiteSpace(fiscal.Value.InvoiceType)
                            ? "ARCA (Fiscal)"
                            : $"ARCA - {fiscal.Value.InvoiceType}";
                    }
                    else
                    {
                        isArcaPending = true;
                        tipoLabel = "ARCA (Pendiente)";
                    }
                }
                else
                {
                    tipoLabel = "Ticket Interno";
                }

                string status = sale.IsCancelled ? $"Anulada el {sale.CancellationDate:dd/MM/yyyy HH:mm}" : "Completada";
                
                int rowIndex = gridSales.Rows.Add(sale.Id, tipoLabel, ticketNo, sale.Date.ToString("dd/MM/yyyy HH:mm"), sale.TotalAmount.ToString("C2"), status);
                if (sale.IsCancelled)
                {
                    gridSales.Rows[rowIndex].DefaultCellStyle.ForeColor = Color.Red;
                    gridSales.Rows[rowIndex].DefaultCellStyle.Font = new Font("Segoe UI", 9, FontStyle.Strikeout);
                }
                else
                {
                    sumTotal += sale.TotalAmount;
                    if (isArcaAuthorized)
                    {
                        gridSales.Rows[rowIndex].Cells["Type"].Style.ForeColor = Color.FromArgb(3, 105, 161);
                        gridSales.Rows[rowIndex].Cells["Type"].Style.BackColor = Color.FromArgb(224, 242, 254);
                        gridSales.Rows[rowIndex].Cells["Type"].Style.Font = new Font("Segoe UI", 9, FontStyle.Bold);
                    }
                    else if (isArcaPending)
                    {
                        gridSales.Rows[rowIndex].Cells["Type"].Style.ForeColor = Color.FromArgb(180, 83, 9);
                        gridSales.Rows[rowIndex].Cells["Type"].Style.BackColor = Color.FromArgb(254, 243, 199);
                        gridSales.Rows[rowIndex].Cells["Type"].Style.Font = new Font("Segoe UI", 9, FontStyle.Bold);
                    }
                    else
                    {
                        gridSales.Rows[rowIndex].Cells["Type"].Style.ForeColor = Color.FromArgb(100, 116, 139);
                    }
                }
            }
            lblTotalVentas.Text = $"TOTAL: {sumTotal:C2}";
        }

        private void BtnCancelSale_Click(object sender, EventArgs e)
        {
            if (gridSales.SelectedRows.Count == 0) return;
            
            int saleId = (int)gridSales.SelectedRows[0].Cells["Id"].Value;
            
            using var db = new LocalDbContext();
            var sale = db.Sales.FirstOrDefault(s => s.Id == saleId);
            if (sale == null || sale.IsCancelled)
            {
                MessageBox.Show("Esta venta ya está anulada o no existe.", "Atención", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (MessageBox.Show($"¿Estás seguro de que deseas anular el comprobante {_posNumber:D5}-{sale.Id:D8} por {sale.TotalAmount:C2}?\n\nEsta acción es irreversible y se descontará del cierre de caja actual.", "Confirmar Anulación", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                sale.IsCancelled = true;
                sale.CancellationDate = DateTime.Now;
                sale.IsSynced = false; // Forzar envío a la central
                db.SaveChanges();

                MessageBox.Show("Venta anulada correctamente.", "Éxito", MessageBoxButtons.OK, MessageBoxIcon.Information);
                LoadSales();
            }
        }
    }
}
