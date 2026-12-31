using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using GestionQ.Domain.DTOs;
using GestionQ.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualBasic;

namespace GestionQ.CajaPOS;

public class Form1 : Form
{
	private Image? LoadImageFromFile(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				byte[] bytes = File.ReadAllBytes(path);
				MemoryStream ms = new MemoryStream(bytes);
				return Image.FromStream(ms);
			}
		}
		catch { }
		return null;
	}

	private void ReloadLogo()
	{
		try
		{
			string text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images", "logo.png");
			Image? newLogo = LoadImageFromFile(text);
			if (newLogo != null)
			{
				Image? oldLogo = picLogo?.Image;
				if (picLogo != null) picLogo.Image = newLogo;
				oldLogo?.Dispose();
			}
		}
		catch { }
	}

	private class ComboBoxItem
	{
		public string Text { get; set; }

		public int Value { get; set; }
		public int? PresentationId { get; set; }

		public ComboBoxItem(string text, int value, int? presentationId = null)
		{
			Text = text;
			Value = value;
			PresentationId = presentationId;
		}

		public override string ToString()
		{
			return Text;
		}
	}

	private Color bgColor = Color.FromArgb(17, 24, 39);

	private Color panelColor = Color.FromArgb(31, 41, 55);

	private Color accentColor = Color.FromArgb(139, 92, 246);

	private Color greenColor = Color.FromArgb(16, 185, 129);

	private Color textColor = Color.White;

	private DataGridView gridItems = new DataGridView();

	private Label lblTotal = new Label();

	private Label lblItemsCount = new Label();

	private ComboBox cmbCustomer = new ComboBox();

	private ComboBox cmbPaymentMethod = new ComboBox();

	private TextBox txtBarcode = new TextBox();

	private Dictionary<Keys, Department> _departmentHotkeys = new Dictionary<Keys, Department>();

	private ListBox lstSearch = new ListBox();

	private FlowLayoutPanel panelDepartments = new FlowLayoutPanel();

	private Label lblVuelto = new Label();

	private Button btnSettings = new Button();

	private Label lblSubTotalValue = new Label();

	private Label lblSubTotalText = new Label();

	private Label lblTotalText = new Label();

	private Label lblPromoDiscountValue = new Label();

	private Label lblPromoDiscountText = new Label();

	private Button btnSync = new Button();

	private Label lblMultiplier = new Label();

	private PictureBox picArticle = new PictureBox();
	private PictureBox picLogo;

	private decimal _nextQuantity = 1m;

	private Label lblPromoStatus = new Label();

	private List<PromotionSyncDto> _activePromotions = new List<PromotionSyncDto>();
	private List<ProductPresentation> _activePresentations = new List<ProductPresentation>();
	private List<TaxConditionSyncDto> _taxConditions = new List<TaxConditionSyncDto>();
	private string _companyTaxCondition = "";
	private int _printCopies = 1;

	private SyncWorker _syncWorker;

	private AuthClient _authClient;

	private string _userId;

	private string _userName;

	private int _posNumber;

	private int _cashRegisterId;

	private string _posIdentifier = Environment.MachineName;

	private Button btnCloseRegister = new Button();

	private Button btnAddMovement = new Button();

	private Button btnPartialReport = new Button();

	private Button btnSalesHistory = new Button();

	private bool _requestElectronicInvoice = AppConfig.DefaultRequestElectronicInvoice;

	private Label lblTitle = new Label();

	private string GetTaxConditionName(int? taxConditionId)
	{
		if (!taxConditionId.HasValue || taxConditionId.Value <= 0) return "Consumidor Final";
		var found = _taxConditions.FirstOrDefault(t => t.Id == taxConditionId.Value);
		return found != null && !string.IsNullOrWhiteSpace(found.Name) ? found.Name : "Consumidor Final";
	}

	private (string Label, int TypeCode, string TaxCondName, Color AccentColor) ResolveExpectedInvoicePreview(Customer? customer, bool isElectronic)
	{
		if (!isElectronic)
		{
			return ("TICKET INTERNO", 0, "", Color.DarkGray);
		}

		string taxCondName = GetTaxConditionName(customer?.TaxConditionId);
		string tcLower = taxCondName.ToLower();
		string compLower = (_companyTaxCondition ?? "").ToLower();
		bool isCompanyMono = compLower.Contains("monotributo") || compLower.Contains("monotributista");

		if (isCompanyMono)
		{
			return ($"FACTURA C · {taxCondName}", 11, taxCondName, Color.DeepSkyBlue);
		}

		if (tcLower.Contains("inscripto"))
		{
			return ("FACTURA A · Resp. Inscripto", 1, taxCondName, Color.FromArgb(250, 204, 21));
		}
		if (tcLower.Contains("monotributo") || tcLower.Contains("monotributista"))
		{
			return ("FACTURA A · Monotributista", 1, taxCondName, Color.FromArgb(250, 204, 21));
		}
		if (tcLower.Contains("exento"))
		{
			return ("FACTURA B · Exento", 6, taxCondName, Color.DeepSkyBlue);
		}

		return ("FACTURA B · Cons. Final", 6, "Consumidor Final", Color.DeepSkyBlue);
	}

	private void UpdatePendingArcaBadge()
	{
		try
		{
			if (_cashRegisterId <= 0) return;
			using var db = new LocalDbContext();
			var pendingArcaSales = db.Sales
				.Where(s => s.CashRegisterId == _cashRegisterId && !s.IsCancelled && s.RequestElectronicInvoice)
				.Select(s => s.GlobalId)
				.ToList();

			int pendingCount = 0;
			foreach (var gid in pendingArcaSales)
			{
				var cached = LoadLocalFiscalTicketInfo(gid);
				if (cached == null || string.IsNullOrWhiteSpace(cached.CAE))
				{
					pendingCount++;
				}
			}

			if (pendingCount > 0)
			{
				btnSalesHistory.Text = $"\ud83d\udcdc Historial ({pendingCount} ARCA pend.)";
				btnSalesHistory.ForeColor = Color.FromArgb(251, 191, 36);
			}
			else
			{
				btnSalesHistory.Text = "\ud83d\udcdc Historial / Anular";
				btnSalesHistory.ForeColor = Color.FromArgb(16, 185, 129);
			}
		}
		catch { }
	}

	private void ApplyInvoiceTypeUI(bool isElectronic)
	{
		_requestElectronicInvoice = isElectronic;
		var selectedCustomer = cmbCustomer.SelectedItem as Customer;
		var preview = ResolveExpectedInvoicePreview(selectedCustomer, _requestElectronicInvoice);
		lblTitle.ForeColor = preview.AccentColor;
		lblTitle.Text = $"Punto de Venta (Caja) - [{preview.Label}]";
	}

	private void ToggleInvoiceType()
	{
		ApplyInvoiceTypeUI(!_requestElectronicInvoice);
	}

	public Form1()
	{
		try { this.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
		_authClient = new AuthClient(AppConfig.ServerUrl);
		InitializeUI();
		_syncWorker = new SyncWorker(AppConfig.ServerUrl);
		_syncWorker.OnSyncCompleted += delegate
		{
			Invoke((MethodInvoker)delegate
			{
				try
				{
					using var dbPos = new LocalDbContext();
					var posNumSetting = dbPos.SystemSettings.FirstOrDefault(s => s.Key == "PosNumber");
					var branchCodeSetting = dbPos.SystemSettings.FirstOrDefault(s => s.Key == "BranchCode");
					var branchNameSetting = dbPos.SystemSettings.FirstOrDefault(s => s.Key == "BranchName");
					if (posNumSetting != null && int.TryParse(posNumSetting.Value, out int syncedPosNum) && syncedPosNum > 0)
					{
						_posNumber = syncedPosNum;
						if (!string.IsNullOrEmpty(_userName))
						{
							string branchLabel = !string.IsNullOrWhiteSpace(branchNameSetting?.Value)
								? $" [{branchCodeSetting?.Value} - {branchNameSetting.Value}]"
								: "";
							Text = $"GestionQ{branchLabel} - Punto de Venta (Caja) - Cajero: {_userName} - Pto. Vta: {_posNumber:D5} - Caja: {_cashRegisterId}";
						}
					}
				}
				catch { }
				LoadInitialDataAsync();
				ReloadLogo();
				btnSync.Text = "Sincronizado ✔\ufe0f";
				btnSync.ForeColor = greenColor;
			});
		};
		_syncWorker.OnSyncError += delegate
		{
			Invoke((MethodInvoker)delegate
			{
				int pendingCount = 0;
				try
				{
					using var dbPend = new LocalDbContext();
					pendingCount = dbPend.Sales.Count(s => !s.IsSynced);
				}
				catch { }
				btnSync.Text = pendingCount > 0 ? $"⚠ OFFLINE ({pendingCount} pend.)" : "⚠ OFFLINE (Local)";
				btnSync.ForeColor = Color.Red;
			});
		};
		base.Shown += Form1_Shown;
	}

	private async void Form1_Shown(object? sender, EventArgs e)
	{
		Hide();
		LoginForm loginForm = new LoginForm(_authClient, _posIdentifier);
		if (loginForm.ShowDialog(this) != DialogResult.OK)
		{
			Application.Exit();
			return;
		}
		_userId = loginForm.LoginResult.UserId;
		try
		{
			using (LocalDbContext localDbContext = new LocalDbContext())
			{
				SystemSetting systemSetting = localDbContext.SystemSettings.FirstOrDefault((SystemSetting s) => s.Key == "PosNumber");
				if (systemSetting != null && int.TryParse(systemSetting.Value, out int posNum))
				{
					_posNumber = posNum;
				}
				else
				{
				    _posNumber = 1;
				}
				
				var openRegister = localDbContext.OfflineCashRegisters.FirstOrDefault(c => c.ClosingDate == null);
				
				if (openRegister != null)
				{
					if (openRegister.UserId != _userId && _userId != "local-cashier")
					{
						MessageBox.Show("La caja actual fue abierta por otro usuario. Para operar, inicie sesión con su usuario, o cierre la caja.", "Caja Ocupada", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
						Application.Exit();
						return;
					}
					if (_userId == "local-cashier" && !string.IsNullOrWhiteSpace(openRegister.UserId))
					{
						_userId = openRegister.UserId;
					}
					_cashRegisterId = openRegister.Id;
				}
				else
				{
					OpenRegisterForm openRegisterForm = new OpenRegisterForm(_authClient, _userId, _posIdentifier);
					if (openRegisterForm.ShowDialog(this) != DialogResult.OK)
					{
						Application.Exit();
						return;
					}
					_cashRegisterId = openRegisterForm.OpenResult.CashRegisterId.Value;
				}
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show("Error al verificar estado de caja con el servidor. " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Hand);
			Application.Exit();
			return;
		}
		Show();
		string value = (_userName = ((!string.IsNullOrEmpty(loginForm.LoginResult.FullName)) ? loginForm.LoginResult.FullName : loginForm.LoginResult.UserName));
		Text = $"GestionQ - Punto de Venta (Caja) - Cajero: {value} - Caja: {_cashRegisterId}";
		_syncWorker.Start();
		LoadInitialDataAsync();
	}

	private async void LoadInitialDataAsync()
	{
		using LocalDbContext db = new LocalDbContext();
		db.Database.EnsureCreated();
		try
		{
			db.Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS SystemSettings (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, \"Key\" TEXT NOT NULL, Value TEXT NULL, Description TEXT NULL);");
		}
		catch
		{
		}
		try
		{
			db.Database.ExecuteSqlRaw("ALTER TABLE ProductPresentations ADD COLUMN IsBulk INTEGER NOT NULL DEFAULT 0;");
		}
		catch
		{
		}
		try
		{
			db.Database.ExecuteSqlRaw("ALTER TABLE Sales ADD COLUMN RequestElectronicInvoice INTEGER NOT NULL DEFAULT 0;");
		}
		catch
		{
		}
		try
		{
			db.Database.ExecuteSqlRaw("ALTER TABLE PaymentMethods ADD COLUMN DiscountValidFrom TEXT;");
		}
		catch
		{
		}
		try
		{
			db.Database.ExecuteSqlRaw("ALTER TABLE PaymentMethods ADD COLUMN DiscountValidTo TEXT;");
		}
		catch
		{
		}
		try { db.Database.ExecuteSqlRaw("ALTER TABLE SaleItems ADD COLUMN PresentationId INTEGER NULL;"); } catch { }
try { db.Database.ExecuteSqlRaw("ALTER TABLE ProductPresentations ADD COLUMN ProfitMargin REAL NULL;"); } catch { }
		try { db.Database.ExecuteSqlRaw("ALTER TABLE Customers ADD COLUMN TaxConditionId INTEGER NULL;"); } catch { }
		try { db.Database.ExecuteSqlRaw("ALTER TABLE Customers ADD COLUMN Address TEXT NULL;"); } catch { }
		try { db.Database.ExecuteSqlRaw("ALTER TABLE Customers ADD COLUMN Locality TEXT NULL;"); } catch { }

		var compTaxSetting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "CompanyTaxCondition");
		_companyTaxCondition = compTaxSetting?.Value ?? "";

		var copiesSetting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "PosPrintCopies");
		_printCopies = (copiesSetting != null && int.TryParse(copiesSetting.Value, out int parsedCopies) && parsedCopies > 0) ? parsedCopies : 1;

		var taxCondSetting = await db.SystemSettings.FirstOrDefaultAsync(s => s.Key == "TaxConditions");
		if (taxCondSetting != null && !string.IsNullOrWhiteSpace(taxCondSetting.Value))
		{
			try
			{
				_taxConditions = JsonSerializer.Deserialize<List<TaxConditionSyncDto>>(taxCondSetting.Value) ?? new List<TaxConditionSyncDto>();
			}
			catch
			{
				_taxConditions = new List<TaxConditionSyncDto>();
			}
		}
		if (!_taxConditions.Any())
		{
			_taxConditions = new List<TaxConditionSyncDto>
			{
				new TaxConditionSyncDto { Id = 1, Name = "Consumidor Final" },
				new TaxConditionSyncDto { Id = 2, Name = "Responsable Inscripto" },
				new TaxConditionSyncDto { Id = 3, Name = "Monotributista" },
				new TaxConditionSyncDto { Id = 4, Name = "Exento" }
			};
		}

		List<Customer> list = await db.Customers.ToListAsync();
		list.Insert(0, new Customer
		{
			Id = 0,
			Name = "Consumidor Final"
		});
		object selectedValue = cmbCustomer.SelectedValue;
		cmbCustomer.DataSource = list;
		cmbCustomer.DisplayMember = "Name";
		cmbCustomer.ValueMember = "Id";
		if (selectedValue != null)
		{
			cmbCustomer.SelectedValue = selectedValue;
		}
		ApplyInvoiceTypeUI(_requestElectronicInvoice);
		UpdatePendingArcaBadge();
		List<PaymentMethod> list2 = await db.PaymentMethods.Where((PaymentMethod p) => p.IsActive).ToListAsync();
		if (list2.Count == 0)
		{
			list2.Add(new PaymentMethod
			{
				Id = 1,
				Name = "Efectivo"
			});
		}
		object selectedValue2 = cmbPaymentMethod.SelectedValue;
		cmbPaymentMethod.DataSource = list2;
		cmbPaymentMethod.DisplayMember = "Name";
		cmbPaymentMethod.ValueMember = "Id";
		if (selectedValue2 != null)
		{
			cmbPaymentMethod.SelectedValue = selectedValue2;
		}

		try
		{
			_activePresentations = await db.ProductPresentations.Where(p => p.IsActive).ToListAsync();
		}
		catch
		{
			_activePresentations = new List<ProductPresentation>();
		}

		SystemSetting systemSetting = await db.SystemSettings.FirstOrDefaultAsync((SystemSetting s) => s.Key == "ActivePromotions");
		if (systemSetting != null && !string.IsNullOrEmpty(systemSetting.Value))
		{
			try
			{
				_activePromotions = JsonSerializer.Deserialize<List<PromotionSyncDto>>(systemSetting.Value) ?? new List<PromotionSyncDto>();
			}
			catch
			{
				_activePromotions = new List<PromotionSyncDto>();
			}
		}
		if (_activePromotions.Any())
		{
			lblPromoStatus.Text = string.Join("\n", _activePromotions.Select((PromotionSyncDto p) => "• " + p.Name));
			lblPromoStatus.ForeColor = Color.FromArgb(16, 185, 129);
		}
		else
		{
			lblPromoStatus.Text = "No hay promociones activas.";
			lblPromoStatus.ForeColor = Color.Gray;
		}
		List<Department> list3 = await db.Departments.ToListAsync();
		panelDepartments.Controls.Clear();
		_departmentHotkeys.Clear();
		foreach (Department dept in list3)
		{
			if (!string.IsNullOrEmpty(dept.Hotkey) && Enum.TryParse<Keys>(dept.Hotkey, ignoreCase: true, out var result))
			{
				_departmentHotkeys[result] = dept;
			}
			Button button = new Button
			{
				Text = (string.IsNullOrEmpty(dept.Hotkey) ? dept.Name : (dept.Name + " [" + dept.Hotkey + "]")),
				Width = 130,
				Height = 40,
				FlatStyle = FlatStyle.Flat,
				ForeColor = textColor,
				BackColor = Color.FromArgb(31, 41, 55),
				Font = new Font("Segoe UI", 10f, FontStyle.Bold),
				Cursor = Cursors.Hand
			};
			
			while (TextRenderer.MeasureText(button.Text, button.Font).Width > button.Width - 10 && button.Font.Size > 6f)
			{
				button.Font = new Font(button.Font.FontFamily, button.Font.Size - 0.5f, button.Font.Style);
			}
			
			button.FlatAppearance.BorderColor = accentColor;
			button.FlatAppearance.BorderSize = 1;
			button.Tag = dept;
			button.Click += async delegate
			{
				await ProcessDepartmentSale(dept);
			};
			panelDepartments.Controls.Add(button);
		}
		if (list3.Count == 0)
		{
			Label value = new Label
			{
				Text = "No hay departamentos",
				ForeColor = Color.Gray,
				AutoSize = true
			};
			panelDepartments.Controls.Add(value);
		}
		
		txtBarcode.Focus();
	}

	private void InitializeUI()
	{
		Text = "GestionQ - Punto de Venta (Caja)";
		base.Size = new Size(1366, 768);
		base.WindowState = FormWindowState.Maximized;
		BackColor = bgColor;
		ForeColor = textColor;
		Font = new Font("Segoe UI", 10f);
		TableLayoutPanel tableLayoutPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 2,
			RowCount = 2,
			Padding = new Padding(20, 20, 20, 0)
		};
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 75f));
		tableLayoutPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		tableLayoutPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 85f));
		Panel panel = new Panel
		{
			Dock = DockStyle.Fill,
			Margin = new Padding(0, 0, 20, 0)
		};
		Panel panel2 = new Panel
		{
			Dock = DockStyle.Top,
			Height = 50
		};
		lblTitle.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
		lblTitle.AutoSize = true;
		lblTitle.Location = new Point(0, 10);
		ApplyInvoiceTypeUI(AppConfig.DefaultRequestElectronicInvoice);
		FlowLayoutPanel flowLayoutPanel = new FlowLayoutPanel
		{
			Dock = DockStyle.Right,
			FlowDirection = FlowDirection.RightToLeft,
			AutoSize = true,
			WrapContents = false,
			Padding = new Padding(0, 10, 0, 0)
		};
		btnSettings = new Button
		{
			Text = "⚙\ufe0f Configurar",
			AutoSize = true,
			FlatStyle = FlatStyle.Flat,
			ForeColor = textColor,
			Margin = new Padding(10, 0, 0, 0)
		};
		btnSettings.FlatAppearance.BorderSize = 0;
		btnSettings.Click += delegate
		{
			string currentServerUrl = AppConfig.ServerUrl;
			bool currentDefaultArca = AppConfig.DefaultRequestElectronicInvoice;

			using Form cfgForm = new Form
			{
				Text = "Configuración de Caja",
				Size = new Size(460, 290),
				StartPosition = FormStartPosition.CenterParent,
				FormBorderStyle = FormBorderStyle.FixedDialog,
				MaximizeBox = false,
				MinimizeBox = false,
				BackColor = Color.FromArgb(24, 24, 34),
				ForeColor = Color.White
			};

			Label lblUrl = new Label
			{
				Text = "IP o URL del Servidor Principal (ej: http://192.168.1.50:5144):",
				Location = new Point(20, 18),
				AutoSize = true,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
				ForeColor = Color.Gainsboro
			};
			TextBox txtUrl = new TextBox
			{
				Text = currentServerUrl,
				Location = new Point(20, 44),
				Width = 404,
				Font = new Font("Segoe UI", 10.5f),
				BackColor = Color.FromArgb(38, 38, 52),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle
			};

			Label lblTicketType = new Label
			{
				Text = "Tipo de ticket predeterminado para esta PC:",
				Location = new Point(20, 88),
				AutoSize = true,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
				ForeColor = Color.Gainsboro
			};
			ComboBox cmbTicketType = new ComboBox
			{
				Location = new Point(20, 114),
				Width = 404,
				DropDownStyle = ComboBoxStyle.DropDownList,
				Font = new Font("Segoe UI", 10.5f),
				BackColor = Color.FromArgb(38, 38, 52),
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat
			};
			cmbTicketType.Items.Add("Ticket Interno");
			cmbTicketType.Items.Add("Factura ARCA");
			cmbTicketType.SelectedIndex = currentDefaultArca ? 1 : 0;

			Label lblHint = new Label
			{
				Text = "Después de cobrar cada venta, la caja volverá automáticamente\nal tipo predeterminado (podés alternar temporalmente con F11).",
				Location = new Point(20, 152),
				AutoSize = true,
				Font = new Font("Segoe UI", 8.5f),
				ForeColor = Color.Silver
			};

			Button btnSave = new Button
			{
				Text = "Guardar",
				DialogResult = DialogResult.OK,
				Location = new Point(244, 202),
				Size = new Size(88, 34),
				FlatStyle = FlatStyle.Flat,
				BackColor = Color.FromArgb(37, 99, 235),
				ForeColor = Color.White,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold)
			};
			btnSave.FlatAppearance.BorderSize = 0;

			Button btnCancel = new Button
			{
				Text = "Cancelar",
				DialogResult = DialogResult.Cancel,
				Location = new Point(338, 202),
				Size = new Size(86, 34),
				FlatStyle = FlatStyle.Flat,
				BackColor = Color.FromArgb(55, 55, 72),
				ForeColor = Color.White,
				Font = new Font("Segoe UI", 9.5f)
			};
			btnCancel.FlatAppearance.BorderSize = 0;

			cfgForm.Controls.AddRange(new Control[] { lblUrl, txtUrl, lblTicketType, cmbTicketType, lblHint, btnSave, btnCancel });
			cfgForm.AcceptButton = btnSave;
			cfgForm.CancelButton = btnCancel;

			if (cfgForm.ShowDialog(this) == DialogResult.OK)
			{
				string newUrl = txtUrl.Text.Trim();
				bool newDefaultArca = cmbTicketType.SelectedIndex == 1;
				bool urlChanged = !string.IsNullOrWhiteSpace(newUrl) && newUrl != currentServerUrl;

				if (newDefaultArca != currentDefaultArca)
				{
					AppConfig.DefaultRequestElectronicInvoice = newDefaultArca;
					ApplyInvoiceTypeUI(newDefaultArca);
				}

				if (urlChanged)
				{
					AppConfig.ServerUrl = newUrl;
					MessageBox.Show("Configuración guardada. La caja se reiniciará para aplicar los cambios del servidor.", "Éxito", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
					Application.Restart();
					Environment.Exit(0);
				}
				else if (newDefaultArca != currentDefaultArca)
				{
					string modeName = newDefaultArca ? "FACTURA ARCA" : "TICKET INTERNO";
					ShowAutoCloseMessage($"Tipo predeterminado guardado: {modeName}", "Configuración", 1400);
				}
			}
		};
		btnSync = new Button
		{
			Text = "\ud83d\udd04 Sincronizar",
			AutoSize = true,
			FlatStyle = FlatStyle.Flat,
			ForeColor = textColor,
			Margin = new Padding(10, 0, 0, 0)
		};
		btnSync.FlatAppearance.BorderSize = 0;
		btnSync.Click += async delegate
		{
			btnSync.Text = "⏳ Sincronizando...";
			btnSync.ForeColor = Color.Yellow;
			try
			{
				await _syncWorker.PerformSyncAsync();
			}
			catch (Exception ex2)
			{
				int pendingCount = 0;
				try
				{
					using var dbPend = new LocalDbContext();
					pendingCount = dbPend.Sales.Count(s => !s.IsSynced);
				}
				catch { }
				btnSync.Text = pendingCount > 0 ? $"⚠ OFFLINE ({pendingCount} pend.)" : "⚠ OFFLINE (Local)";
				btnSync.ForeColor = Color.Red;
				/* MessageBox.Show bloqueante removido para UX Offline */
			}
		};
		btnCloseRegister = new Button
		{
			Text = "\ud83d\udd12 Cerrar Caja",
			AutoSize = true,
			FlatStyle = FlatStyle.Flat,
			ForeColor = Color.FromArgb(239, 68, 68),
			Margin = new Padding(10, 0, 0, 0)
		};
		btnCloseRegister.FlatAppearance.BorderSize = 0;
		btnCloseRegister.Click += async delegate
		{
			CloseRegisterForm closeRegisterForm = new CloseRegisterForm(_authClient, _cashRegisterId);
			if (closeRegisterForm.ShowDialog(this) == DialogResult.OK)
			{
				if (!string.IsNullOrEmpty(closeRegisterForm.TicketText))
				{
					PrintTicket(closeRegisterForm.TicketText);
				}
				if (!string.IsNullOrEmpty(closeRegisterForm.DifferenceTicketText))
				{
					PrintTicket(closeRegisterForm.DifferenceTicketText);
				}
				btnSync.ForeColor = Color.Yellow;
				try
				{
					await _syncWorker.PerformSyncAsync();
				}
				catch
				{
				}
				MessageBox.Show("Caja cerrada exitosamente. La aplicación se reiniciará para el próximo cajero.", "Cierre", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				Application.Restart();
			}
		};
		btnAddMovement = new Button
		{
			Text = "\ud83d\udcb8 Retiro Efectivo",
			AutoSize = true,
			FlatStyle = FlatStyle.Flat,
			ForeColor = Color.FromArgb(0, 123, 255),
			Margin = new Padding(10, 0, 0, 0)
		};
		btnAddMovement.FlatAppearance.BorderSize = 0;
		btnAddMovement.Click += delegate
		{
			MovementForm movementForm = new MovementForm(_authClient, _cashRegisterId);
			if (movementForm.ShowDialog(this) == DialogResult.OK)
			{
				string text3 = "      COMPROBANTE DE RETIRO\n";
				text3 = text3 + new string('-', 42) + "\n";
				text3 += $"Monto: $ {movementForm.Amount:N2}\n";
				text3 = text3 + "Motivo: " + movementForm.Description + "\n";
				text3 += $"Fecha: {DateTime.Now:dd/MM/yyyy HH:mm}\n";
				text3 = text3 + new string('-', 42) + "\n\n\n\n";
				text3 += "Firma: ___________________________\n\n";
				text3 += "Aclaracion: ______________________\n\n";
				PrintTicket(text3);
				MessageBox.Show("Retiro registrado exitosamente.", "Egreso", MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
			}
		};
		btnPartialReport = new Button
		{
			Text = "\ud83d\udcca Reporte Parcial",
			AutoSize = true,
			FlatStyle = FlatStyle.Flat,
			ForeColor = Color.FromArgb(245, 158, 11),
			Margin = new Padding(10, 0, 0, 0)
		};
		btnPartialReport.FlatAppearance.BorderSize = 0;
		btnPartialReport.Click += delegate
		{
			try
			{
				decimal initialBalance = default(decimal);
				DateTime openingDate = DateTime.Today;
				using (LocalDbContext localDbContext = new LocalDbContext())
				{
					OfflineCashRegister offlineCashRegister = localDbContext.OfflineCashRegisters.FirstOrDefault((OfflineCashRegister r) => r.Id == _cashRegisterId || r.ServerCashRegisterId == (int?)_cashRegisterId);
					if (offlineCashRegister != null)
					{
						initialBalance = offlineCashRegister.InitialBalance;
						openingDate = offlineCashRegister.OpeningDate;
					}
				}
				new PartialReportForm(_cashRegisterId, _userName, openingDate, initialBalance).ShowDialog(this);
			}
			catch (Exception ex)
			{
				MessageBox.Show("No se pudo abrir el reporte: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Hand);
			}
		};
		btnSalesHistory = new Button
		{
			Text = "\ud83d\udcdc Historial / Anular",
			AutoSize = true,
			FlatStyle = FlatStyle.Flat,
			ForeColor = Color.FromArgb(16, 185, 129),
			Margin = new Padding(10, 0, 0, 0)
		};
		btnSalesHistory.FlatAppearance.BorderSize = 0;
		btnSalesHistory.Click += delegate
		{
			DateTime openingDate = DateTime.Today;
			using (LocalDbContext localDbContext = new LocalDbContext())
			{
				OfflineCashRegister offlineCashRegister = localDbContext.OfflineCashRegisters.FirstOrDefault((OfflineCashRegister r) => r.Id == _cashRegisterId || r.ServerCashRegisterId == (int?)_cashRegisterId);
				if (offlineCashRegister != null)
				{
					openingDate = offlineCashRegister.OpeningDate;
				}
			}
			new SalesHistoryForm(
				_cashRegisterId,
				_posNumber,
				openingDate,
				ReprintSaleFromHistory,
				RetryArcaInvoiceFromHistory,
				CancelSaleAndEmitCreditNoteAsync).ShowDialog(this);
			UpdatePendingArcaBadge();
		};
		flowLayoutPanel.Controls.Add(btnSync);
		flowLayoutPanel.Controls.Add(btnSettings);
		flowLayoutPanel.Controls.Add(btnCloseRegister);
		flowLayoutPanel.Controls.Add(btnPartialReport);
		flowLayoutPanel.Controls.Add(btnSalesHistory);
		flowLayoutPanel.Controls.Add(btnAddMovement);
		panel2.Controls.Add(lblTitle);
		
		string appVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";
		Label lblVersion = new Label
		{
			Text = "v" + appVersion,
			ForeColor = Color.Gray,
			Font = new Font("Segoe UI", 10f),
			AutoSize = true,
			Location = new Point(lblTitle.Right + 10, 18)
		};
		lblTitle.SizeChanged += (s, e) => {
			lblVersion.Location = new Point(lblTitle.Right + 10, 18);
		};
		panel2.Controls.Add(lblVersion);
		
		gridItems = new DataGridView
		{
			Dock = DockStyle.Fill,
			BackgroundColor = Color.FromArgb(20, 21, 30),
			BorderStyle = BorderStyle.None,
			CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
			GridColor = Color.FromArgb(40, 42, 54),
			EnableHeadersVisualStyles = false,
			AllowUserToAddRows = false,
			ReadOnly = true,
			SelectionMode = DataGridViewSelectionMode.FullRowSelect,
			RowHeadersVisible = false,
			RowTemplate = 
			{
				Height = 80
			}
		};
		gridItems.DefaultCellStyle.BackColor = panelColor;
		gridItems.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(28, 30, 42);
		gridItems.DefaultCellStyle.ForeColor = textColor;
		gridItems.DefaultCellStyle.Font = new Font("Segoe UI", 12f);
		gridItems.DefaultCellStyle.SelectionBackColor = Color.FromArgb(45, 48, 66);
		gridItems.DefaultCellStyle.SelectionForeColor = textColor;
		gridItems.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
		gridItems.ColumnHeadersDefaultCellStyle.BackColor = bgColor;
		gridItems.ColumnHeadersDefaultCellStyle.ForeColor = Color.Gray;
		gridItems.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
		gridItems.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
		gridItems.ColumnHeadersHeight = 45;
		gridItems.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
		gridItems.Columns.Add("Id", "ID");
		gridItems.Columns.Add("OriginalName", "OriginalName");
		gridItems.Columns.Add("IsPriceEdited", "IsPriceEdited");
		gridItems.Columns.Add("OriginalPrice", "OriginalPrice");
		gridItems.Columns.Add("Name", "PRODUCTO");
		gridItems.Columns["OriginalName"].Visible = false;
		gridItems.Columns["IsPriceEdited"].Visible = false;
		gridItems.Columns["OriginalPrice"].Visible = false;
		gridItems.Columns.Add("Price", "PRECIO UNIT.");
		gridItems.Columns.Add("Quantity", "CANTIDAD");
		gridItems.Columns.Add("Discount", "DESCUENTO");
		gridItems.Columns.Add("SubTotal", "SUBTOTAL");
		gridItems.Columns.Add("PresentationId", "PresentationId");
		gridItems.Columns["PresentationId"].Visible = false;
		DataGridViewButtonColumn dataGridViewButtonColumnDelete = new DataGridViewButtonColumn
		{
			Name = "btnDelete",
			HeaderText = "",
			Text = "🗑️",
			UseColumnTextForButtonValue = true,
			Width = 50,
			FlatStyle = FlatStyle.Flat
		};
		dataGridViewButtonColumnDelete.DefaultCellStyle.BackColor = Color.FromArgb(220, 38, 38);
		dataGridViewButtonColumnDelete.DefaultCellStyle.ForeColor = Color.White;
		dataGridViewButtonColumnDelete.DefaultCellStyle.Font = new Font("Segoe UI Emoji", 14f);
		gridItems.Columns.Add(dataGridViewButtonColumnDelete);
		gridItems.Columns["Id"].Visible = false;
		gridItems.Columns["Name"].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
		gridItems.Columns["Price"].Width = 140;
		gridItems.Columns["Quantity"].Width = 100;
		gridItems.Columns["Discount"].Width = 120;
		gridItems.Columns["SubTotal"].Width = 150;
		gridItems.Columns["Price"].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
		gridItems.Columns["Quantity"].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
		gridItems.Columns["Discount"].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
		gridItems.Columns["SubTotal"].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleRight;
		DataGridViewCellStyle defaultCellStyle = new DataGridViewCellStyle
		{
			Alignment = DataGridViewContentAlignment.MiddleRight,
			Format = "C2",
			Font = new Font("Segoe UI", 12f, FontStyle.Bold),
			ForeColor = Color.White
		};
		gridItems.Columns["Price"].DefaultCellStyle = defaultCellStyle;
		gridItems.Columns["Discount"].DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "C2", Font = new Font("Segoe UI", 12f, FontStyle.Bold), ForeColor = Color.FromArgb(248, 113, 113) };
		gridItems.Columns["SubTotal"].DefaultCellStyle = defaultCellStyle;
		gridItems.Columns["Name"].DefaultCellStyle = new DataGridViewCellStyle
		{
			Font = new Font("Segoe UI", 14f, FontStyle.Bold),
			WrapMode = DataGridViewTriState.True,
			Padding = new Padding(5, 10, 5, 10)
		};
		gridItems.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
		gridItems.Columns["Quantity"].DefaultCellStyle = new DataGridViewCellStyle
		{
			Alignment = DataGridViewContentAlignment.MiddleCenter,
			Font = new Font("Segoe UI", 14f, FontStyle.Bold),
			Format = "0.##"
		};
		gridItems.CellContentClick += GridItems_CellContentClick;
		Panel panel3 = new Panel
		{
			Dock = DockStyle.Fill,
			Padding = new Padding(1),
			BackColor = bgColor
		};
		gridItems.Margin = new Padding(1);
		panel3.Controls.Add(gridItems);
		panel.Controls.Add(panel3);
		panel.Controls.Add(panel2);
		Panel rightPanel = new Panel
		{
			Dock = DockStyle.Fill
		};
		Panel panel4 = new Panel
		{
			Dock = DockStyle.Bottom,
			Height = 170,
			Padding = new Padding(0, 10, 0, 0)
		};
		Panel totalBox = new Panel
		{
			Height = 160,
			Dock = DockStyle.Top,
			BackColor = Color.FromArgb(10, 10, 15),
			Margin = new Padding(0, 0, 0, 10)
		};
		totalBox.Resize += (s, e) => 
		{
			totalBox.Invalidate();
			UpdateTotals();
		};
		totalBox.Paint += delegate(object? s, PaintEventArgs e)
		{
			int thickness = 2;
			using (Pen pen = new Pen(greenColor, thickness))
			{
				int half = thickness / 2;
				e.Graphics.DrawRectangle(pen, half, half, totalBox.Width - thickness, totalBox.Height - thickness);
			}
		};
		lblSubTotalText = new Label
		{
			Text = "SubTotal:",
			ForeColor = Color.LightGray,
			Font = new Font("Segoe UI", 10f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(totalBox.Width - 150, 10),
			Anchor = (AnchorStyles.Top | AnchorStyles.Right)
		};
		lblSubTotalValue = new Label
		{
			Text = "$0.00",
			ForeColor = Color.LightGray,
			Font = new Font("Segoe UI", 12f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(totalBox.Width - 70, 10),
			Anchor = (AnchorStyles.Top | AnchorStyles.Right)
		};
		lblPromoDiscountText = new Label
		{
			Text = "Descuento:",
			ForeColor = Color.Orange,
			Font = new Font("Segoe UI", 10f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(totalBox.Width - 150, 35),
			Anchor = (AnchorStyles.Top | AnchorStyles.Right),
			Visible = false
		};
		lblPromoDiscountValue = new Label
		{
			Text = "-$0.00",
			ForeColor = Color.Orange,
			Font = new Font("Segoe UI", 10f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(totalBox.Width - 70, 35),
			Anchor = (AnchorStyles.Top | AnchorStyles.Right),
			Visible = false
		};
		lblTotalText = new Label
		{
			Text = "TOTAL A COBRAR:",
			ForeColor = greenColor,
			Font = new Font("Segoe UI", 10f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(totalBox.Width - 250, 70),
			Anchor = (AnchorStyles.Top | AnchorStyles.Right)
		};
		lblTotal = new Label
		{
			Text = "$0.00",
			ForeColor = greenColor,
			Font = new Font("Segoe UI", 36f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(totalBox.Width - 160, 55),
			Anchor = (AnchorStyles.Top | AnchorStyles.Right)
		};
		lblItemsCount = new Label
		{
			Text = "Cantidad de Artículos: 0",
			ForeColor = Color.Magenta,
			Font = new Font("Segoe UI", 12f, FontStyle.Bold),
			AutoSize = true,
			Location = new Point(10, totalBox.Height - 30),
			Anchor = (AnchorStyles.Bottom | AnchorStyles.Left)
		};
		totalBox.Controls.Add(lblSubTotalText);
		totalBox.Controls.Add(lblSubTotalValue);
		totalBox.Controls.Add(lblPromoDiscountText);
		totalBox.Controls.Add(lblPromoDiscountValue);
		totalBox.Controls.Add(lblTotalText);
		totalBox.Controls.Add(lblTotal);
		totalBox.Controls.Add(lblItemsCount);
		panel4.Controls.Add(totalBox);
		TableLayoutPanel controlsPanel = new TableLayoutPanel
		{
			Dock = DockStyle.Fill,
			ColumnCount = 1,
			RowCount = 5,
			Padding = new Padding(0, 10, 0, 0)
		};
		controlsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
		controlsPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		controlsPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		controlsPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		controlsPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
		controlsPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
		picLogo = new PictureBox
		{
			Height = 75,
			Width = rightPanel.Width - 20,
			SizeMode = PictureBoxSizeMode.Zoom,
			Margin = new Padding(0, 0, 0, 10)
		};
		string text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images", "logo.png");
		if (File.Exists(text))
		{
			picLogo.Image = LoadImageFromFile(text);
		}
		else
		{
			picLogo.Paint += delegate(object? s, PaintEventArgs e)
			{
				e.Graphics.DrawString("LOGO EMPRESA", new Font("Segoe UI", 20f, FontStyle.Bold), Brushes.LightGray, new PointF(10f, 30f));
			};
		}
		controlsPanel.Controls.Add(picLogo);
		GroupBox gbCliente = CreateGroupBox("Cliente (F5 para crear)", 70);
		cmbCustomer = new ComboBox
		{
			Width = gbCliente.Width - 110,
			Location = new Point(10, 30),
			DropDownStyle = ComboBoxStyle.DropDownList,
			BackColor = panelColor,
			ForeColor = textColor,
			FlatStyle = FlatStyle.Flat,
			Font = new Font("Segoe UI", 12f),
			FormattingEnabled = true
		};
		cmbCustomer.Format += (s, ev) =>
		{
			if (ev.ListItem is Customer cItem)
			{
				if (cItem.Id == 0)
				{
					ev.Value = "Consumidor Final";
				}
				else
				{
					string doc = !string.IsNullOrWhiteSpace(cItem.Cuit) ? $"CUIT {cItem.Cuit}" : (!string.IsNullOrWhiteSpace(cItem.Dni) ? $"DNI {cItem.Dni}" : "");
					string tc = cItem.TaxConditionId.HasValue ? GetTaxConditionName(cItem.TaxConditionId) : "";
					string suffix = "";
					if (!string.IsNullOrWhiteSpace(tc) && !tc.Equals("Consumidor Final", StringComparison.OrdinalIgnoreCase))
						suffix += tc;
					if (!string.IsNullOrWhiteSpace(doc))
						suffix += (suffix.Length > 0 ? " · " : "") + doc;
					ev.Value = string.IsNullOrEmpty(suffix) ? cItem.Name : $"{cItem.Name} ({suffix})";
				}
			}
		};
		cmbCustomer.SelectedIndexChanged += (s, ev) => ApplyInvoiceTypeUI(_requestElectronicInvoice);
		Button btnNewCustomer = new Button
		{
			Text = "Nuevo (F5)",
			Width = 90,
			Height = 30,
			Location = new Point(cmbCustomer.Right + 5, 29),
			BackColor = Color.FromArgb(16, 185, 129),
			ForeColor = Color.White,
			FlatStyle = FlatStyle.Flat,
			Font = new Font("Segoe UI", 10f, FontStyle.Bold)
		};
		btnNewCustomer.FlatAppearance.BorderSize = 0;
		btnNewCustomer.Click += async delegate
		{
			await CreateNewCustomerDialog();
		};
		gbCliente.Controls.Add(cmbCustomer);
		gbCliente.Controls.Add(btnNewCustomer);
		controlsPanel.Controls.Add(gbCliente);
		GroupBox groupBox = CreateGroupBox("Promociones Activas", 70);
		lblPromoStatus = new Label
		{
			Text = "No hay promociones activas.",
			Font = new Font("Segoe UI", 10f, FontStyle.Italic),
			ForeColor = Color.Gray,
			AutoSize = true,
			Location = new Point(10, 30)
		};
		groupBox.Controls.Add(lblPromoStatus);
		controlsPanel.Controls.Add(groupBox);
		
		
		GroupBox gbScan = CreateGroupBox("Escanear o Buscar (F1)", 85);
		txtBarcode = new TextBox
		{
			Width = gbScan.Width - 90,
			Location = new Point(10, 30),
			BackColor = panelColor,
			ForeColor = textColor,
			BorderStyle = BorderStyle.FixedSingle,
			Font = new Font("Segoe UI", 16f),
			PlaceholderText = " ⏸ Escanee código o busque por nombre..."
		};
		lblMultiplier = new Label
		{
			Text = "x1",
			Visible = false,
			Width = 70,
			Height = 35,
			Location = new Point(txtBarcode.Right + 5, 30),
			BackColor = accentColor,
			ForeColor = Color.White,
			Font = new Font("Segoe UI", 14f, FontStyle.Bold),
			TextAlign = ContentAlignment.MiddleCenter
		};
		txtBarcode.KeyDown += TxtBarcode_KeyDown;
		txtBarcode.TextChanged += TxtBarcode_TextChanged;
		lstSearch = new ListBox
		{
			Width = gbScan.Width - 20,
			Height = 80,
			Location = new Point(10, 75),
			BackColor = panelColor,
			ForeColor = textColor,
			BorderStyle = BorderStyle.FixedSingle,
			Visible = false,
			Font = new Font("Segoe UI", 12f),
			DrawMode = DrawMode.OwnerDrawFixed,
			ItemHeight = 30
		};
		lstSearch.DrawItem += LstSearch_DrawItem;
		lstSearch.KeyDown += LstSearch_KeyDown;
		lstSearch.DoubleClick += LstSearch_DoubleClick;
		lstSearch.SelectedIndexChanged += async delegate
		{
			if (lstSearch.SelectedItem is ComboBoxItem comboBoxItem)
			{
				using LocalDbContext db = new LocalDbContext();
				Product product = await db.Products.FindAsync(comboBoxItem.Value);
				UpdateArticleImage(product?.ImageUrl);
			}
		};
		gbScan.Controls.Add(txtBarcode);
		gbScan.Controls.Add(lblMultiplier);
		controlsPanel.Controls.Add(gbScan);
		
				GroupBox gbImagen = CreateGroupBox("Imagen del Artículo", 230);
		gbImagen.Dock = DockStyle.Fill;
		picArticle = new PictureBox
		{
			Location = new Point(10, 30),
			SizeMode = PictureBoxSizeMode.Zoom,
			BackColor = Color.FromArgb(20, 20, 30)
		};
		string text2 = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images", "logo.png");
		if (File.Exists(text2))
		{
			picArticle.Image = LoadImageFromFile(text2);
		}
		gbImagen.Controls.Add(picArticle);
		controlsPanel.Controls.Add(gbImagen);
		
				GroupBox gbDepts = CreateGroupBox("Venta Rápida por Departamento", 60);
		panelDepartments = new FlowLayoutPanel
		{
			Dock = DockStyle.Fill,
			Padding = new Padding(5, 12, 5, 5),
			AutoScroll = true,
			WrapContents = false
		};
		gbDepts.Controls.Add(panelDepartments);
		Button button = new Button
		{
			Text = "✔\ufe0f FINALIZAR VENTA [F12]",
			Height = 60,
			Width = rightPanel.Width,
			Dock = DockStyle.Bottom,
			BackColor = accentColor,
			ForeColor = Color.White,
			Font = new Font("Segoe UI", 14f, FontStyle.Bold),
			FlatStyle = FlatStyle.Flat
		};
		button.FlatAppearance.BorderSize = 0;
		button.Click += BtnFinalize_Click;
		rightPanel.Controls.Add(controlsPanel);
		rightPanel.Controls.Add(button);
		rightPanel.Controls.Add(lstSearch);
		
		panel.Controls.Add(panel4);
		tableLayoutPanel.Controls.Add(panel, 0, 0);
		tableLayoutPanel.Controls.Add(rightPanel, 1, 0);

				Panel bottomMenu = new Panel
		{
			Dock = DockStyle.Fill,
			Margin = new Padding(0),
			BackColor = Color.FromArgb(15, 15, 20)
		};
		flowLayoutPanel.Dock = DockStyle.Right;
		flowLayoutPanel.AutoSize = true;
		flowLayoutPanel.Padding = new Padding(0, 15, 20, 0);
		
		gbDepts.Dock = DockStyle.Fill;
		bottomMenu.Controls.Add(gbDepts);
		bottomMenu.Controls.Add(flowLayoutPanel);
		
		tableLayoutPanel.Controls.Add(bottomMenu, 0, 1);
		tableLayoutPanel.SetColumnSpan(bottomMenu, 2);
		base.Controls.Add(tableLayoutPanel);
		base.Resize += delegate
		{
			foreach (Control control in controlsPanel.Controls)
			{
				control.Width = rightPanel.Width - 20;
			}
						if (gbImagen != null)
			{
				gbImagen.Width = rightPanel.Width - 20;
				picArticle.Width = gbImagen.Width - 20;
				picArticle.Height = gbImagen.Height - 40;
				txtBarcode.Width = gbScan.Width - 65;
				lblMultiplier.Left = txtBarcode.Right + 5;
				lstSearch.Width = gbScan.Width - 20;
				}
			if (picLogo != null)
			{
				picLogo.Width = rightPanel.Width - 20;
			}
			cmbCustomer.Width = gbCliente.Width - 110;
			btnNewCustomer.Location = new Point(cmbCustomer.Right + 5, 29);
		};
		UpdateTotals();
	}

	private GroupBox CreateGroupBox(string title, int height)
	{
		return new GroupBox
		{
			Text = title,
			ForeColor = Color.LightGray,
			Height = height,
			Width = 400,
			Margin = new Padding(0, 0, 0, 15),
			Font = new Font("Segoe UI", 9f, FontStyle.Bold)
		};
	}

	private async void TxtBarcode_TextChanged(object? sender, EventArgs e)
	{
		string text = txtBarcode.Text.TrimStart();
		Match match = Regex.Match(text, "^(\\d+(?:[.,]\\d+)?)\\s*(?:\\*|x|X)\\s*(.*)");
		if (match.Success)
		{
			if (decimal.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var result))
			{
				_nextQuantity = result;
				string text2 = match.Groups[2].Value.TrimStart();
				lblMultiplier.Text = $"x{_nextQuantity:G}";
				lblMultiplier.Visible = true;
				txtBarcode.Text = text2;
				txtBarcode.SelectionStart = txtBarcode.Text.Length;
				return;
			}
		}
		else if (text.Contains("*"))
		{
			string[] array = text.Split('*');
			if (array.Length == 2 && decimal.TryParse(array[0], out var result2))
			{
				_nextQuantity = result2;
				string text3 = array[1].TrimStart();
				lblMultiplier.Text = $"x{_nextQuantity:G}";
				lblMultiplier.Visible = true;
				txtBarcode.Text = text3;
				txtBarcode.SelectionStart = txtBarcode.Text.Length;
				return;
			}
		}
		string q = text.Trim();
		bool wildcardPresentations = false;
		if (q.StartsWith("/"))
		{
			wildcardPresentations = true;
			q = q.Substring(1).TrimStart();
		}

		if (q.Length >= 3)
		{
			try 
			{
				using LocalDbContext db = new LocalDbContext();
				string qLower = q.ToLower();
				var products = await db.Products.Where(p => p.Name.ToLower().Contains(qLower) || p.Barcode == q || p.InternalCode.ToString() == q).Take(10).ToListAsync();
				
				var productIds = products.Select(p => p.Id).ToList();
				
				// Traemos las presentaciones activas y filtramos en memoria para evitar problemas de traduccion de EF Core
				var allPresentations = await db.ProductPresentations.Where(p => p.IsActive).ToListAsync();
				
				// Encontramos presentaciones que coincidan directamente (por nombre o codigo de barras)
				var directPresentations = allPresentations.Where(p => p.Barcode == q || (p.Name != null && p.Name.ToLower().Contains(qLower))).ToList();
					
				var missingProductIds = directPresentations.Select(p => p.ProductId).Except(productIds).ToList();
				if (missingProductIds.Any())
				{
					products.AddRange(await db.Products.Where(p => missingProductIds.Contains(p.Id)).ToListAsync());
					productIds.AddRange(missingProductIds);
				}
				
				// Traemos TODAS las presentaciones de los productos que encontramos
				var productPresentations = allPresentations.Where(p => productIds.Contains(p.ProductId)).ToList();

				lstSearch.Items.Clear();
				foreach (Product item in products)
				{
					var itemPresentations = productPresentations.Where(p => p.ProductId == item.Id).ToList();
					
					if (wildcardPresentations)
					{
						// Si se usó el comodín, mostramos el producto base SOLO si no tiene presentaciones
						if (!itemPresentations.Any())
						{
							lstSearch.Items.Add(new ComboBoxItem($"{item.Name} - ${item.Price:N2}", item.Id));
						}
					}
					else
					{
						// Comportamiento normal: mostramos el producto base
						lstSearch.Items.Add(new ComboBoxItem($"{item.Name} - ${item.Price:N2}", item.Id));
					}
					
					// Mostramos las presentaciones
					foreach (var pres in itemPresentations)
					{
						string typeStr = pres.IsBulk ? $"[BULTO x{pres.Quantity:0.##}]" : $"[UNIDAD x{pres.Quantity:0.##}]";
						decimal price = pres.Price ?? (item.Price * pres.Quantity);
						
						lstSearch.Items.Add(new ComboBoxItem($"{typeStr} {item.Name} - ${price:N2}", item.Id, pres.Id));
					}
				}
				lstSearch.Visible = lstSearch.Items.Count > 0;
				if (lstSearch.Visible)
				{
					int preferredHeight = lstSearch.Items.Count * lstSearch.ItemHeight + 6;
					lstSearch.Height = Math.Min(preferredHeight, 250);
					
					TableLayoutPanel controlsPanel = (TableLayoutPanel)lstSearch.Parent.Controls.OfType<TableLayoutPanel>().FirstOrDefault();
					if (controlsPanel != null)
					{
						GroupBox gbScan = controlsPanel.Controls.OfType<GroupBox>().FirstOrDefault(g => g.Text.Contains("Escanear"));
						if (gbScan != null)
						{
							Point screenPt = gbScan.PointToScreen(new Point(10, 70));
							lstSearch.Location = lstSearch.Parent.PointToClient(screenPt);
						}
					}
					
					lstSearch.BringToFront();
				}
			}
			catch (Exception ex)
			{
				MessageBox.Show($"Error al buscar: {ex.Message}");
			}
		}
		else
		{
			lstSearch.Visible = false;
		}
	}

	private void LstSearch_DrawItem(object? sender, DrawItemEventArgs e)
	{
		if (e.Index < 0) return;
		e.DrawBackground();
		
		string text = lstSearch.Items[e.Index].ToString() ?? "";
		bool isBulto = text.Contains("[BULTO");
		
		Color foreColor = isBulto ? Color.FromArgb(255, 193, 7) : lstSearch.ForeColor;
		
		if ((e.State & DrawItemState.Selected) == DrawItemState.Selected)
		{
			foreColor = Color.White;
		}
		
		int splitIndex = text.LastIndexOf(" - $");
		if (splitIndex >= 0)
		{
			string namePart = text.Substring(0, splitIndex);
			string pricePart = text.Substring(splitIndex + 3); // keeps "$..."
			
			Rectangle rightBounds = e.Bounds;
			rightBounds.Width -= 10;
			
			int priceWidth = TextRenderer.MeasureText(e.Graphics, pricePart, e.Font ?? lstSearch.Font).Width;
			Rectangle nameBounds = e.Bounds;
			nameBounds.Width -= (priceWidth + 15);
			
			TextRenderer.DrawText(e.Graphics, namePart, e.Font ?? lstSearch.Font, nameBounds, foreColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
			TextRenderer.DrawText(e.Graphics, pricePart, e.Font ?? lstSearch.Font, rightBounds, foreColor, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
		}
		else
		{
			TextRenderer.DrawText(e.Graphics, text, e.Font ?? lstSearch.Font, e.Bounds, foreColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
		}
		
		e.DrawFocusRectangle();
	}

	private void LstSearch_KeyDown(object? sender, KeyEventArgs e)
	{
		if (e.KeyCode == Keys.Return && lstSearch.SelectedItem != null)
		{
			e.SuppressKeyPress = true;
			SelectSearchItem();
		}
	}

	private void LstSearch_DoubleClick(object? sender, EventArgs e)
	{
		if (lstSearch.SelectedItem != null)
		{
			SelectSearchItem();
		}
	}

	private async void SelectSearchItem()
	{
		if (!(lstSearch.SelectedItem is ComboBoxItem comboBoxItem))
		{
			return;
		}
		decimal qtyToAdd = _nextQuantity;
		using LocalDbContext db = new LocalDbContext();
		Product product = await db.Products.FindAsync(comboBoxItem.Value);
		if (product != null)
		{
			if (comboBoxItem.PresentationId.HasValue)
			{
				var pres = await db.ProductPresentations.FindAsync(comboBoxItem.PresentationId.Value);
				if (pres != null)
				{
					string typeStr = pres.IsBulk ? $"[BULTO x{pres.Quantity:0.##}]" : $"[UNIDAD x{pres.Quantity:0.##}]";
					
					string displayName = $"{typeStr} {product.Name}";
					
					decimal finalUnitPrice = (pres.Price.HasValue && pres.Quantity > 0) 
						? (pres.Price.Value / pres.Quantity) 
						: product.Price;
						
					decimal finalQuantity = qtyToAdd * pres.Quantity;
					
					AddRow(product.Id, displayName, finalUnitPrice, finalQuantity, product.Stock, false, 0m, comboBoxItem.PresentationId);
				}
			}
			else
			{
				AddRow(product.Id, product.Name, product.Price, qtyToAdd, product.Stock);
			}
			UpdateArticleImage(product.ImageUrl);
		}
		_nextQuantity = 1m;
		lblMultiplier.Visible = false;
		txtBarcode.Clear();
		lstSearch.Visible = false;
		txtBarcode.Focus();
	}



	private async void TxtBarcode_KeyDown(object? sender, KeyEventArgs e)
	{
		if (e.KeyCode == Keys.Down && lstSearch.Visible && lstSearch.Items.Count > 0)
		{
			e.SuppressKeyPress = true;
			lstSearch.Focus();
			lstSearch.SelectedIndex = 0;
		}
		else
		{
			if (e.KeyCode != Keys.Return)
			{
				return;
			}
			e.SuppressKeyPress = true;
			string text = txtBarcode.Text.Trim();
			if (!string.IsNullOrEmpty(text))
			{
				bool processed = await ProcessBarcodeAsync(text, _nextQuantity);
				
				if (!processed)
				{
					if (lstSearch.Visible && lstSearch.Items.Count > 0)
					{
						lstSearch.Focus();
						lstSearch.SelectedIndex = 0;
						if (text.StartsWith("/") && lstSearch.Items.Count > 1)
						{
							// Se deja el foco en lstSearch para que el usuario elija manualmente
						}
						else
						{
							SelectSearchItem();
						}
					}
					else
					{
						MessageBox.Show("Producto o bulto no encontrado.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
						txtBarcode.Clear();
					}
				}
				else
				{
					_nextQuantity = 1m;
					lblMultiplier.Visible = false;
					txtBarcode.Clear();
					lstSearch.Visible = false;
				}
			}
		}
	}

	private async Task<bool> ProcessBarcodeAsync(string barcode, decimal quantity)
	{
		bool removeMode = false;
		if (barcode.StartsWith("-") && barcode.Length > 1)
		{
			removeMode = true;
			barcode = barcode.Substring(1);
		}

		string barcode2 = barcode;
		using LocalDbContext db = new LocalDbContext();
		Product product = await db.Products.FirstOrDefaultAsync((Product p) => p.Barcode == barcode2 || p.InternalCode.ToString() == barcode2);
		
		if (product != null)
		{
			if (removeMode)
			{
				return RemoveItemFromGrid(product.Id);
			}
			AddRow(product.Id, product.Name, product.Price, quantity, product.Stock);
			UpdateArticleImage(product.ImageUrl);
			return true;
		}

		// Buscar en presentaciones (bultos)
		var presentation = await db.ProductPresentations.FirstOrDefaultAsync(p => p.Barcode == barcode2);
		if (presentation != null)
		{
			var parentProduct = await db.Products.FirstOrDefaultAsync(p => p.Id == presentation.ProductId);
			if (parentProduct != null)
			{
				if (removeMode)
				{
					return RemoveItemFromGrid(parentProduct.Id);
				}
				string typeStr = presentation.IsBulk ? $"[BULTO x{presentation.Quantity:0.##}]" : $"[UNIDAD x{presentation.Quantity:0.##}]";
				
				string displayName = $"{typeStr} {parentProduct.Name}";
				decimal unitPrice = presentation.Price ?? parentProduct.Price;
				
				decimal finalUnitPrice = (presentation.Price.HasValue && presentation.Quantity > 0) 
					? (presentation.Price.Value / presentation.Quantity) 
					: parentProduct.Price;

				decimal finalQuantity = quantity * presentation.Quantity;

				AddRow(parentProduct.Id, displayName, finalUnitPrice, finalQuantity, parentProduct.Stock, false, 0m, presentation.Id);
				UpdateArticleImage(parentProduct.ImageUrl);
				return true;
			}
		}

		return false;
	}

	private bool RemoveItemFromGrid(int productId)
	{
		bool removed = false;
		for (int i = gridItems.Rows.Count - 1; i >= 0; i--)
		{
			if ((int)gridItems.Rows[i].Cells["Id"].Value == productId)
			{
				gridItems.Rows.RemoveAt(i);
				removed = true;
			}
		}
		
		if (removed)
		{
			UpdateTotals();
			return true;
		}
		else
		{
			MessageBox.Show("El artículo no se encuentra en el detalle de la venta.", "No encontrado", MessageBoxButtons.OK, MessageBoxIcon.Information);
			// Retornamos true para limpiar el campo de texto de todos modos
			return true; 
		}
	}

	private async Task<Customer?> CreateNewCustomerDialog(Customer? existingToEdit = null)
	{
		Customer? savedCustomer = null;
		Form modal = new Form();
		try
		{
			modal.Text = existingToEdit != null ? "Editar Datos Fiscales del Cliente" : "Crear / Buscar Cliente (ARCA)";
			modal.Size = new Size(490, 560);
			modal.StartPosition = FormStartPosition.CenterParent;
			modal.BackColor = Color.FromArgb(20, 20, 30);
			modal.ForeColor = Color.White;
			modal.FormBorderStyle = FormBorderStyle.FixedDialog;
			modal.MaximizeBox = false;
			modal.MinimizeBox = false;

			Label title = new Label
			{
				Text = existingToEdit != null ? "Editar Cliente Fiscal" : "Crear / Buscar Cliente (ARCA)",
				Font = new Font("Segoe UI", 14f, FontStyle.Bold),
				ForeColor = Color.LightSkyBlue,
				AutoSize = true,
				Location = new Point(24, 16)
			};

			Label lblDoc = new Label
			{
				Text = "DNI (7-8 díg.) o CUIT (11 díg. para Factura A)",
				Location = new Point(24, 54),
				AutoSize = true,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
				ForeColor = Color.FromArgb(203, 213, 225)
			};
			TextBox txtDni = new TextBox
			{
				Location = new Point(24, 76),
				Width = 280,
				Font = new Font("Segoe UI", 12f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle,
				Text = existingToEdit != null ? (!string.IsNullOrWhiteSpace(existingToEdit.Cuit) ? existingToEdit.Cuit : (existingToEdit.Dni ?? "")) : ""
			};
			Button btnLookupArca = new Button
			{
				Text = "🔍 Buscar ARCA",
				Location = new Point(312, 74),
				Width = 140,
				Height = 31,
				BackColor = Color.FromArgb(37, 99, 235),
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
				Cursor = Cursors.Hand
			};
			btnLookupArca.FlatAppearance.BorderSize = 0;

			Label lblArcaStatus = new Label
			{
				Text = "Ingrese CUIT (11 dígitos) y presione Buscar ARCA para autocompletar.",
				Location = new Point(24, 110),
				Size = new Size(430, 20),
				Font = new Font("Segoe UI", 8.5f, FontStyle.Italic),
				ForeColor = Color.FromArgb(148, 163, 184)
			};

			Label lblTaxCond = new Label
			{
				Text = "Condición frente al IVA",
				Location = new Point(24, 136),
				AutoSize = true,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
				ForeColor = Color.FromArgb(203, 213, 225)
			};
			ComboBox cmbTaxCond = new ComboBox
			{
				Location = new Point(24, 158),
				Width = 428,
				Font = new Font("Segoe UI", 11f),
				DropDownStyle = ComboBoxStyle.DropDownList,
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat
			};
			var tcOptions = new List<TaxConditionSyncDto>(_taxConditions);
			if (!tcOptions.Any())
			{
				tcOptions.Add(new TaxConditionSyncDto { Id = 1, Name = "Consumidor Final" });
				tcOptions.Add(new TaxConditionSyncDto { Id = 2, Name = "Responsable Inscripto" });
				tcOptions.Add(new TaxConditionSyncDto { Id = 3, Name = "Monotributista" });
				tcOptions.Add(new TaxConditionSyncDto { Id = 4, Name = "Exento" });
			}
			cmbTaxCond.DataSource = tcOptions;
			cmbTaxCond.DisplayMember = "Name";
			cmbTaxCond.ValueMember = "Id";
			if (existingToEdit?.TaxConditionId.HasValue == true && tcOptions.Any(t => t.Id == existingToEdit.TaxConditionId.Value))
			{
				cmbTaxCond.SelectedValue = existingToEdit.TaxConditionId.Value;
			}
			else
			{
				var cf = tcOptions.FirstOrDefault(t => t.Name.ToLower().Contains("final"));
				if (cf != null) cmbTaxCond.SelectedValue = cf.Id;
			}

			Label lblName = new Label { Text = "Nombre / Razón Social", Location = new Point(24, 198), AutoSize = true };
			TextBox txtName = new TextBox
			{
				Location = new Point(24, 220),
				Width = 428,
				Font = new Font("Segoe UI", 11.5f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle,
				Text = existingToEdit?.Name ?? ""
			};

			Label lblAddress = new Label { Text = "Domicilio Fiscal", Location = new Point(24, 258), AutoSize = true };
			TextBox txtAddress = new TextBox
			{
				Location = new Point(24, 280),
				Width = 428,
				Font = new Font("Segoe UI", 11f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle,
				Text = existingToEdit?.Address ?? ""
			};

			Label lblEmail = new Label { Text = "Email (para envío de factura)", Location = new Point(24, 318), AutoSize = true };
			TextBox txtEmail = new TextBox
			{
				Location = new Point(24, 340),
				Width = 428,
				Font = new Font("Segoe UI", 11f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle,
				Text = existingToEdit?.Email ?? ""
			};

			Label lblPhone = new Label { Text = "Teléfono", Location = new Point(24, 378), AutoSize = true };
			TextBox txtPhone = new TextBox
			{
				Location = new Point(24, 400),
				Width = 428,
				Font = new Font("Segoe UI", 11f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle,
				Text = existingToEdit?.Phone ?? ""
			};

			Button button = new Button
			{
				Text = "Guardar y Seleccionar (Enter)",
				Location = new Point(24, 456),
				Width = 428,
				Height = 44,
				BackColor = Color.FromArgb(16, 185, 129),
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat,
				Font = new Font("Segoe UI", 11.5f, FontStyle.Bold),
				Cursor = Cursors.Hand
			};
			button.FlatAppearance.BorderSize = 0;

			modal.Controls.AddRange(new Control[]
			{
				title, lblDoc, txtDni, btnLookupArca, lblArcaStatus,
				lblTaxCond, cmbTaxCond, lblName, txtName,
				lblAddress, txtAddress, lblEmail, txtEmail,
				lblPhone, txtPhone, button
			});

			string foundLocality = existingToEdit?.Locality ?? "";

			Action<string?> selectTaxConditionByName = (tcName) =>
			{
				if (string.IsNullOrWhiteSpace(tcName)) return;
				string target = tcName.ToLower();
				var matched = tcOptions.FirstOrDefault(t =>
					t.Name.ToLower().Contains(target) ||
					(target.Contains("inscripto") && t.Name.ToLower().Contains("inscripto")) ||
					(target.Contains("monotribut") && t.Name.ToLower().Contains("monotribut")) ||
					(target.Contains("exento") && t.Name.ToLower().Contains("exento")) ||
					(target.Contains("final") && t.Name.ToLower().Contains("final")));
				if (matched != null) cmbTaxCond.SelectedValue = matched.Id;
			};

			txtDni.Leave += async delegate
			{
				string rawDoc = new string(txtDni.Text.Where(char.IsDigit).ToArray());
				if (string.IsNullOrEmpty(rawDoc) || existingToEdit != null) return;
				using LocalDbContext localDbContext = new LocalDbContext();
				Customer? customer2 = await localDbContext.Customers.FirstOrDefaultAsync(c => c.Cuit == rawDoc || c.Dni == rawDoc);
				if (customer2 != null)
				{
					txtName.Text = customer2.Name;
					txtAddress.Text = customer2.Address ?? "";
					txtEmail.Text = customer2.Email ?? "";
					txtPhone.Text = customer2.Phone ?? "";
					foundLocality = customer2.Locality ?? "";
					if (customer2.TaxConditionId.HasValue && tcOptions.Any(t => t.Id == customer2.TaxConditionId.Value))
					{
						cmbTaxCond.SelectedValue = customer2.TaxConditionId.Value;
					}
					title.Text = "Cliente Existente (Editable)";
					title.ForeColor = Color.YellowGreen;
					lblArcaStatus.Text = "Cliente encontrado en base local.";
					lblArcaStatus.ForeColor = Color.YellowGreen;
				}
			};

			btnLookupArca.Click += async delegate
			{
				string digits = new string(txtDni.Text.Where(char.IsDigit).ToArray());
				if (digits.Length != 11)
				{
					lblArcaStatus.Text = "Ingrese un CUIT válido de 11 dígitos para consultar Padrón ARCA.";
					lblArcaStatus.ForeColor = Color.FromArgb(251, 191, 36);
					txtDni.Focus();
					return;
				}

				btnLookupArca.Enabled = false;
				btnLookupArca.Text = "Consultando...";
				lblArcaStatus.Text = "Consultando Padrón ARCA en el servidor...";
				lblArcaStatus.ForeColor = Color.LightSkyBlue;

				try
				{
					using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(12) };
					var resp = await http.GetAsync($"{AppConfig.ServerUrl}/api/arca/padron/{digits}");
					var json = await resp.Content.ReadAsStringAsync();
					using var doc = JsonDocument.Parse(json);
					var root = doc.RootElement;
					bool ok = root.TryGetProperty("success", out var okProp) && okProp.GetBoolean();
					if (ok)
					{
						txtDni.Text = digits;
						string name = root.TryGetProperty("name", out var nProp) ? (nProp.GetString() ?? "") : "";
						string addr = root.TryGetProperty("address", out var aProp) ? (aProp.GetString() ?? "") : "";
						string loc = root.TryGetProperty("locality", out var lProp) ? (lProp.GetString() ?? "") : "";
						string tc = root.TryGetProperty("taxCondition", out var tcProp) ? (tcProp.GetString() ?? "") : "";
						int? tcId = (root.TryGetProperty("taxConditionId", out var tcIdProp) && tcIdProp.ValueKind == JsonValueKind.Number && tcIdProp.TryGetInt32(out int parsedTcId))
							? parsedTcId : (int?)null;

						if (!string.IsNullOrWhiteSpace(name)) txtName.Text = name;
						if (!string.IsNullOrWhiteSpace(addr)) txtAddress.Text = string.IsNullOrWhiteSpace(loc) ? addr : $"{addr} - {loc}";
						foundLocality = loc;

						if (tcId.HasValue && tcOptions.Any(t => t.Id == tcId.Value))
							cmbTaxCond.SelectedValue = tcId.Value;
						else
							selectTaxConditionByName(tc);

						lblArcaStatus.Text = $"✔ Padrón ARCA: {tc}";
						lblArcaStatus.ForeColor = Color.FromArgb(52, 211, 153);
					}
					else
					{
						string errMsg = root.TryGetProperty("message", out var mProp) ? (mProp.GetString() ?? "No encontrado.") : "No encontrado.";
						lblArcaStatus.Text = errMsg;
						lblArcaStatus.ForeColor = Color.FromArgb(248, 113, 113);
					}
				}
				catch (Exception ex)
				{
					lblArcaStatus.Text = "Sin conexión con servidor/ARCA: " + ex.Message;
					lblArcaStatus.ForeColor = Color.FromArgb(251, 191, 36);
				}
				finally
				{
					btnLookupArca.Enabled = true;
					btnLookupArca.Text = "🔍 Buscar ARCA";
				}
			};

			button.Click += async delegate
			{
				if (string.IsNullOrWhiteSpace(txtName.Text))
				{
					MessageBox.Show("El nombre o razón social es requerido.", "Atención", MessageBoxButtons.OK, MessageBoxIcon.Warning);
					return;
				}

				string rawDoc = new string(txtDni.Text.Where(char.IsDigit).ToArray());
				var selectedTc = cmbTaxCond.SelectedItem as TaxConditionSyncDto;
				string tcLower = (selectedTc?.Name ?? "").ToLower();
				bool requiresCuit = tcLower.Contains("inscripto") || tcLower.Contains("monotributo") || tcLower.Contains("monotributista");
				if (requiresCuit && rawDoc.Length != 11)
				{
					MessageBox.Show($"Para condición '{selectedTc?.Name}' (Factura A) debe ingresar un CUIT válido de 11 dígitos.", "CUIT Requerido por ARCA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
					txtDni.Focus();
					return;
				}

				string? cuitVal = rawDoc.Length == 11 ? rawDoc : null;
				string? dniVal = (rawDoc.Length > 0 && rawDoc.Length != 11) ? rawDoc : null;

				using LocalDbContext db = new LocalDbContext();
				Customer? cust = null;
				if (existingToEdit != null && existingToEdit.Id > 0)
				{
					cust = await db.Customers.FirstOrDefaultAsync(c => c.Id == existingToEdit.Id);
				}
				if (!string.IsNullOrEmpty(rawDoc))
				{
					int? editId = cust?.Id;
					var docMatch = await db.Customers.FirstOrDefaultAsync(c =>
						(!editId.HasValue || c.Id != editId.Value) &&
						((c.Cuit != null && c.Cuit.Replace("-", "").Replace(" ", "").Replace(".", "") == rawDoc) ||
						 (c.Dni != null && c.Dni.Replace("-", "").Replace(" ", "").Replace(".", "") == rawDoc)));

					if (docMatch != null && editId.HasValue)
					{
						MessageBox.Show($"Ya existe otro cliente con ese documento/CUIT: {docMatch.Name}.", "CUIT / DNI duplicado", MessageBoxButtons.OK, MessageBoxIcon.Warning);
						return;
					}
					if (cust == null && docMatch != null)
					{
						cust = docMatch;
					}
				}

				if (cust == null)
				{
					cust = new Customer
					{
						Name = txtName.Text.Trim(),
						Cuit = cuitVal,
						Dni = dniVal,
						TaxConditionId = selectedTc?.Id,
						Address = string.IsNullOrWhiteSpace(txtAddress.Text) ? null : txtAddress.Text.Trim(),
						Locality = string.IsNullOrWhiteSpace(foundLocality) ? null : foundLocality,
						Email = string.IsNullOrWhiteSpace(txtEmail.Text) ? null : txtEmail.Text.Trim(),
						Phone = string.IsNullOrWhiteSpace(txtPhone.Text) ? null : txtPhone.Text.Trim(),
						IsActive = true
					};
					db.Customers.Add(cust);
					db.Entry(cust).Property("IsSynced").CurrentValue = false;
				}
				else
				{
					cust.Name = txtName.Text.Trim();
					cust.Cuit = cuitVal;
					cust.Dni = dniVal;
					cust.TaxConditionId = selectedTc?.Id;
					cust.Address = string.IsNullOrWhiteSpace(txtAddress.Text) ? null : txtAddress.Text.Trim();
					if (!string.IsNullOrWhiteSpace(foundLocality)) cust.Locality = foundLocality;
					cust.Email = string.IsNullOrWhiteSpace(txtEmail.Text) ? null : txtEmail.Text.Trim();
					cust.Phone = string.IsNullOrWhiteSpace(txtPhone.Text) ? null : txtPhone.Text.Trim();
					db.Entry(cust).Property("IsSynced").CurrentValue = false;
				}

				await db.SaveChangesAsync();
				savedCustomer = cust;

				List<Customer> list = await db.Customers.ToListAsync();
				list.Insert(0, new Customer
				{
					Id = 0,
					Name = "Consumidor Final"
				});
				cmbCustomer.DataSource = list;
				cmbCustomer.SelectedValue = cust.Id;
				ApplyInvoiceTypeUI(_requestElectronicInvoice);
				modal.DialogResult = DialogResult.OK;
				modal.Close();
			};
			modal.AcceptButton = button;
			modal.ShowDialog(this);
			txtBarcode.Focus();
		}
		finally
		{
			if (modal != null)
			{
				((IDisposable)modal).Dispose();
			}
			txtBarcode.Focus();
		}
		return savedCustomer;
	}

	private async Task ProcessDepartmentSale(Department dept)
	{
		Department dept2 = dept;
		using LocalDbContext db = new LocalDbContext();
		Product product = await db.Products.FirstOrDefaultAsync((Product p) => p.Id == dept2.VirtualProductId);
		if (product == null)
		{
			MessageBox.Show("Producto virtual del departamento no encontrado.", "Error", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			return;
		}
		
		// Update image immediately when button is clicked
		UpdateArticleImage(product.ImageUrl);

		Form modal = new Form();
		try
		{
			modal.Text = "Venta por Departamento";
			modal.Size = new Size(400, 350);
			modal.StartPosition = FormStartPosition.CenterParent;
			modal.BackColor = Color.FromArgb(20, 20, 30);
			modal.ForeColor = Color.White;
			modal.FormBorderStyle = FormBorderStyle.FixedDialog;
			modal.MaximizeBox = false;
			modal.MinimizeBox = false;
			Label value = new Label
			{
				Text = "Venta por Departamento",
				Font = new Font("Segoe UI", 16f, FontStyle.Bold),
				ForeColor = Color.MediumPurple,
				AutoSize = true,
				Location = new Point(50, 20)
			};
			Label value2 = new Label
			{
				Text = "Ingresando en " + dept2.Name,
				Font = new Font("Segoe UI", 10f),
				ForeColor = Color.LightGray,
				AutoSize = true,
				Location = new Point(90, 60)
			};
			Label value3 = new Label
			{
				Text = "\ud83c\udff7\ufe0f Precio a Cobrar ($)",
				Location = new Point(40, 100),
				AutoSize = true
			};
			TextBox txtPrice = new TextBox
			{
				Text = "0.00",
				Location = new Point(40, 125),
				Width = 300,
				Font = new Font("Segoe UI", 14f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle
			};
			Label value4 = new Label
			{
				Text = "\ud83d\udcac Descripción",
				Location = new Point(40, 170),
				AutoSize = true
			};
			TextBox textBox = new TextBox
			{
				Text = dept2.Name,
				Location = new Point(40, 195),
				Width = 300,
				Font = new Font("Segoe UI", 12f),
				BackColor = Color.FromArgb(30, 30, 45),
				ForeColor = Color.White,
				BorderStyle = BorderStyle.FixedSingle
			};
			Button button = new Button
			{
				Text = "+ Agregar",
				Location = new Point(80, 250),
				Width = 100,
				Height = 40,
				BackColor = Color.MediumSlateBlue,
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat
			};
			button.FlatAppearance.BorderSize = 0;
			Button button2 = new Button
			{
				Text = "x Cancelar",
				Location = new Point(200, 250),
				Width = 100,
				Height = 40,
				BackColor = Color.Gray,
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat
			};
			button2.FlatAppearance.BorderSize = 0;
			modal.Controls.Add(value);
			modal.Controls.Add(value2);
			modal.Controls.Add(value3);
			modal.Controls.Add(txtPrice);
			modal.Controls.Add(value4);
			modal.Controls.Add(textBox);
			modal.Controls.Add(button);
			modal.Controls.Add(button2);
			modal.AcceptButton = button;
			modal.CancelButton = button2;
			button2.Click += delegate
			{
				modal.DialogResult = DialogResult.Cancel;
			};
			button.Click += delegate
			{
				if (decimal.TryParse(txtPrice.Text.Trim().Replace(".", ","), out var result) && result > 0m)
				{
					modal.DialogResult = DialogResult.OK;
				}
				else
				{
					MessageBox.Show("Ingrese un precio válido mayor a 0", "Error", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
					txtPrice.Focus();
					txtPrice.SelectAll();
				}
			};
			modal.Shown += delegate
			{
				txtPrice.Focus();
				txtPrice.SelectAll();
			};
			if (modal.ShowDialog(this) == DialogResult.OK)
			{
				decimal price = Convert.ToDecimal(txtPrice.Text.Trim().Replace(".", ","));
				string name = (string.IsNullOrWhiteSpace(textBox.Text) ? dept2.Name : textBox.Text);
				AddRow(product.Id, name, price, 1m);
			}
		}
		finally
		{
			UpdateArticleImage(null);
			if (modal != null)
			{
				((IDisposable)modal).Dispose();
			}
			txtBarcode.Focus();
		}
	}

	private void GridItems_CellContentClick(object? sender, DataGridViewCellEventArgs e)
	{
		if (e.RowIndex < 0)
		{
			return;
		}
		DataGridViewRow dataGridViewRow = gridItems.Rows[e.RowIndex];
		if (e.ColumnIndex == gridItems.Columns["btnDelete"].Index)
		{
			gridItems.Rows.RemoveAt(e.RowIndex);
			UpdateTotals();
		}
	}

	private decimal CalculateSubTotal(int productId, decimal price, decimal qty, bool isPriceEdited = false)
	{
		decimal presResult = 0m;
		decimal remainingQty = qty;
		
		if (_activePresentations != null && _activePresentations.Any())
		{
			var productPresentations = _activePresentations
				.Where(p => p.ProductId == productId && p.Price.HasValue && p.Quantity > 1)
				.OrderByDescending(p => p.Quantity)
				.ToList();

			foreach (var pres in productPresentations)
			{
				if (remainingQty >= pres.Quantity)
				{
					int bundles = (int)(remainingQty / pres.Quantity);
					presResult += bundles * pres.Price.Value;
					remainingQty -= bundles * pres.Quantity;
				}
			}
		}
		presResult += (remainingQty * price);

		decimal promoResult = price * qty;
		if (!isPriceEdited && _activePromotions != null)
		{
			PromotionSyncDto promotionSyncDto = _activePromotions.FirstOrDefault((PromotionSyncDto p) => p.ProductIds != null && p.ProductIds.Contains(productId));
			if (promotionSyncDto != null)
			{
				if (promotionSyncDto.Type == "XForY" && promotionSyncDto.BuyQuantity > 0 && promotionSyncDto.PayQuantity > 0)
				{
					int value = promotionSyncDto.BuyQuantity.Value;
					int value2 = promotionSyncDto.PayQuantity.Value;
					int num = (int)(qty / (decimal)value);
					decimal num2 = qty % (decimal)value;
					promoResult = ((decimal)(num * value2) + num2) * price;
				}
				else if (promotionSyncDto.Type == "Percentage" && promotionSyncDto.Value > 0m)
				{
					promoResult = (price * qty) * (1m - promotionSyncDto.Value / 100m);
				}
				else if (promotionSyncDto.Type == "FixedAmount" && promotionSyncDto.Value > 0m)
				{
					promoResult = qty * Math.Max(0m, price - promotionSyncDto.Value);
				}
			}
		}

		return Math.Min(presResult, promoResult);
	}

	private void AddRow(int id, string name, decimal price, decimal qty, decimal stock = 0m, bool isPriceEdited = false, decimal originalPrice = 0m, int? presentationId = null)
	{
		bool flag = false;
		foreach (DataGridViewRow item in (System.Collections.IEnumerable)gridItems.Rows)
		{
			bool rowIsEdited = item.Cells["IsPriceEdited"].Value != null && (bool)item.Cells["IsPriceEdited"].Value;
			if ((int)item.Cells["Id"].Value == id && item.Cells["Name"].Value.ToString().StartsWith(name) && 
System.Convert.ToDecimal(item.Cells["Price"].Value) == price && rowIsEdited == isPriceEdited)
			{
				decimal num = System.Convert.ToDecimal(item.Cells["Quantity"].Value);
				item.Cells["Quantity"].Value = num + qty;
				decimal newSubTotal = CalculateSubTotal((int)item.Cells["Id"].Value, price, num + qty, isPriceEdited);
				decimal newDiscount = (price * (num + qty)) - newSubTotal;
				item.Cells["Discount"].Value = newDiscount > 0m ? (object)newDiscount : null;
				item.Cells["SubTotal"].Value = newSubTotal;
				flag = true;
				break;
			}
		}
		if (!flag)
		{
			string text = $"{name} ({stock:0.##})";
			decimal subTotal = CalculateSubTotal(id, price, qty, isPriceEdited);
			decimal discount = (price * qty) - subTotal;
			int rowIndex = gridItems.Rows.Add(id, text, isPriceEdited, originalPrice == 0m ? price : originalPrice, text, price, qty, discount > 0m ? (object)discount : null, subTotal);
			gridItems.Rows[rowIndex].Cells["PresentationId"].Value = presentationId;
			if (name.Contains("[BULTO"))
			{
				gridItems.Rows[rowIndex].DefaultCellStyle.ForeColor = Color.FromArgb(255, 193, 7);
			}
		}
		UpdateTotals();
	}

	private void UpdateTotals()
	{
		decimal value = 0m;
		decimal grossTotal = 0m;
		decimal num = 0m;
		foreach (DataGridViewRow item in (System.Collections.IEnumerable)gridItems.Rows)
		{
			bool isEdited = item.Cells["IsPriceEdited"].Value != null && (bool)item.Cells["IsPriceEdited"].Value;
			int pid = (int)item.Cells["Id"].Value;
			decimal pPrice = System.Convert.ToDecimal(item.Cells["Price"].Value);
			decimal pQty = System.Convert.ToDecimal(item.Cells["Quantity"].Value);
			
			decimal rowSub = CalculateSubTotal(pid, pPrice, pQty, isEdited);
			item.Cells["SubTotal"].Value = rowSub;
			decimal rowDesc = (pPrice * pQty) - rowSub;
			item.Cells["Discount"].Value = rowDesc > 0m ? (object)rowDesc : null;

			value += rowSub;
			grossTotal += (pQty * pPrice);
			num += pQty;
		}
		
		decimal discount = grossTotal - value;
		if (discount > 0)
		{
		    lblPromoDiscountValue.Text = $"-${discount:N2}";
		    lblPromoDiscountText.Visible = true;
		    lblPromoDiscountValue.Visible = true;
		}
		else
		{
		    lblPromoDiscountValue.Text = "$0.00";
		    lblPromoDiscountText.Visible = false;
		    lblPromoDiscountValue.Visible = false;
		}
		
		lblTotal.Text = $"${value:N2}";
		lblSubTotalValue.Text = $"${grossTotal:N2}";
		lblItemsCount.Text = $"Cantidad de Artículos: {num.ToString("0.##")}";
		lblVuelto.Text = $"Resta: -${value:N2}";
		if (lblTotal.Parent != null)
		{
			lblTotal.Left = lblTotal.Parent.Width - lblTotal.Width - 10;
			lblTotalText.Left = lblTotal.Left - lblTotalText.Width - 10;
			
			lblSubTotalValue.Left = lblTotal.Parent.Width - lblSubTotalValue.Width - 10;
			lblPromoDiscountValue.Left = lblTotal.Parent.Width - lblPromoDiscountValue.Width - 10;
			
			int maxValWidth = Math.Max(lblSubTotalValue.Width, lblPromoDiscountText.Visible ? lblPromoDiscountValue.Width : 0);
			int textRightEdge = lblTotal.Parent.Width - maxValWidth - 20; // 10 margin + 10 gap
			
			lblSubTotalText.Left = textRightEdge - lblSubTotalText.Width;
			lblPromoDiscountText.Left = textRightEdge - lblPromoDiscountText.Width;
		}
		if (lblVuelto.Parent != null)
		{
			lblVuelto.Left = lblVuelto.Parent.Width - lblVuelto.Width - 10;
		}
	}

	private void UpdateArticleImage(string? imageUrl)
	{
		string text = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images", "logo.png");
		if (!string.IsNullOrWhiteSpace(imageUrl))
		{
			string text2 = imageUrl.TrimStart('/', '\\');
			string text3 = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wwwroot", text2);
			if (!File.Exists(text3))
			{
				text3 = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, text2);
			}
			if (File.Exists(text3))
			{
				text = text3;
			}
		}
		try
		{
			if (File.Exists(text))
			{
				Image image = picArticle.Image;
				picArticle.Image = LoadImageFromFile(text);
				image?.Dispose();
			}
		}
		catch
		{
		}
	}

	private async void BtnFinalize_Click(object? sender, EventArgs e)
	{
		if (gridItems.Rows.Count == 0) return;
		decimal total = 0m;
		decimal num = 0m;
		Sale sale = new Sale
		{
			GlobalId = Guid.NewGuid(),
			Date = DateTime.Now,
			IsSynced = false,
			CustomerId = ((cmbCustomer.SelectedValue as int? == 0) ? null : ((int?)cmbCustomer.SelectedValue)),
			UserId = _userId,
			CashRegisterId = _cashRegisterId,
			RequestElectronicInvoice = _requestElectronicInvoice
		};
		foreach (System.Windows.Forms.DataGridViewRow item in (System.Collections.IEnumerable)gridItems.Rows)
		{
			bool isEdited = item.Cells["IsPriceEdited"].Value != null && (bool)item.Cells["IsPriceEdited"].Value;
			int productId = Convert.ToInt32(item.Cells["Id"].Value);
			decimal num2 = Convert.ToDecimal(item.Cells["Price"].Value);
			decimal num3 = Convert.ToDecimal(item.Cells["Quantity"].Value);
			decimal itemSub = CalculateSubTotal(productId, num2, num3, isEdited);
			decimal itemDisc = (num2 * num3) - itemSub;
			num += num2 * num3;
			total += itemSub;
			int? presId = null;
			if (item.Cells["PresentationId"].Value != null) presId = (int)item.Cells["PresentationId"].Value;
			sale.Items.Add(new SaleItem { ProductId = productId, UnitPrice = num2, Quantity = num3, DiscountAmount = itemDisc, PresentationId = presId });
		}
		sale.SubTotal = num;
		sale.DiscountAmount = num - total;
		sale.TotalAmount = total;

		Form modal = new Form();
		try
		{
			modal.Text = "Finalizar Venta";
			modal.ClientSize = new Size(560, 718);
			modal.StartPosition = FormStartPosition.CenterParent;
			modal.BackColor = Color.FromArgb(17, 21, 34);
			modal.ForeColor = Color.White;
			modal.FormBorderStyle = FormBorderStyle.FixedDialog;
			modal.MaximizeBox = false;
			modal.MinimizeBox = false;

			Label title = new Label { Text = "Cobro Dividido", Font = new Font("Segoe UI", 15f, FontStyle.Bold), ForeColor = Color.FromArgb(56, 189, 248), AutoSize = false, Location = new Point(24, 10), Size = new Size(320, 34), TextAlign = ContentAlignment.MiddleLeft };
			Label lblEscHint = new Label { Text = "[ESC] Cancelar", Font = new Font("Segoe UI", 9.5f, FontStyle.Regular), ForeColor = Color.FromArgb(148, 163, 184), AutoSize = false, Size = new Size(180, 34), Location = new Point(356, 10), TextAlign = ContentAlignment.MiddleRight };

			// Franja fiscal ARCA en cobro: muestra Factura A/B/C + Cliente y permite cambiarlo al vuelo
			Panel pnlFiscalBar = new Panel
			{
				Location = new Point(24, 48),
				Size = new Size(512, 42),
				BackColor = Color.FromArgb(24, 34, 52),
				BorderStyle = BorderStyle.FixedSingle
			};
			Label lblFiscalBadge = new Label
			{
				Location = new Point(10, 4),
				Size = new Size(275, 32),
				AutoSize = false,
				Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
				TextAlign = ContentAlignment.MiddleLeft
			};
			Button btnQuickFiscalCust = new Button
			{
				Text = "Cliente / Fact. A",
				Location = new Point(288, 6),
				Size = new Size(124, 28),
				BackColor = Color.FromArgb(37, 99, 235),
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat,
				Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
				Cursor = Cursors.Hand
			};
			btnQuickFiscalCust.FlatAppearance.BorderSize = 0;
			Button btnToggleArcaModal = new Button
			{
				Text = "ARCA / Int.",
				Location = new Point(416, 6),
				Size = new Size(88, 28),
				BackColor = Color.FromArgb(51, 65, 85),
				ForeColor = Color.White,
				FlatStyle = FlatStyle.Flat,
				Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
				Cursor = Cursors.Hand
			};
			btnToggleArcaModal.FlatAppearance.BorderSize = 0;
			pnlFiscalBar.Controls.AddRange(new Control[] { lblFiscalBadge, btnQuickFiscalCust, btnToggleArcaModal });

			Action refreshFiscalBar = () =>
			{
				Customer? curCust = null;
				if (sale.CustomerId.HasValue && sale.CustomerId.Value > 0)
				{
					using var cdb = new LocalDbContext();
					curCust = cdb.Customers.FirstOrDefault(c => c.Id == sale.CustomerId.Value);
				}
				var preview = ResolveExpectedInvoicePreview(curCust, sale.RequestElectronicInvoice);
				string custShort = curCust != null ? curCust.Name : "Consumidor Final";
				if (custShort.Length > 18) custShort = custShort.Substring(0, 18) + "…";
				lblFiscalBadge.Text = sale.RequestElectronicInvoice
					? $"{preview.Label.Split('·')[0].Trim()} · {custShort}"
					: $"TICKET INTERNO · {custShort}";
				lblFiscalBadge.ForeColor = preview.AccentColor;
				btnToggleArcaModal.BackColor = sale.RequestElectronicInvoice ? Color.FromArgb(2, 132, 199) : Color.FromArgb(71, 85, 105);
				btnToggleArcaModal.Text = sale.RequestElectronicInvoice ? "ARCA ✔" : "Interno";
			};
			refreshFiscalBar();

			btnQuickFiscalCust.Click += async (s, ev) =>
			{
				Customer? currentCust = null;
				if (sale.CustomerId.HasValue && sale.CustomerId.Value > 0)
				{
					using var cdb = new LocalDbContext();
					currentCust = cdb.Customers.FirstOrDefault(c => c.Id == sale.CustomerId.Value);
				}
				var updatedCust = await CreateNewCustomerDialog(currentCust);
				if (updatedCust != null)
				{
					sale.CustomerId = updatedCust.Id;
					sale.RequestElectronicInvoice = true;
					ApplyInvoiceTypeUI(true);
					refreshFiscalBar();
				}
			};
			btnToggleArcaModal.Click += (s, ev) =>
			{
				sale.RequestElectronicInvoice = !sale.RequestElectronicInvoice;
				ApplyInvoiceTypeUI(sale.RequestElectronicInvoice);
				refreshFiscalBar();
			};

			// Tarjeta de resumen de importes
			Panel pnlSummary = new Panel
			{
				Location = new Point(24, 98),
				Size = new Size(512, 138),
				BackColor = Color.FromArgb(26, 32, 48),
				BorderStyle = BorderStyle.FixedSingle
			};

			Label lblSubTitle = new Label { Text = "Total de Compra:", Font = new Font("Segoe UI", 11f, FontStyle.Bold), ForeColor = Color.FromArgb(226, 232, 240), AutoSize = false, Location = new Point(18, 10), Size = new Size(260, 28), TextAlign = ContentAlignment.MiddleLeft };
			Label lblTotalText = new Label { Text = $"${total:N2}", Font = new Font("Segoe UI", 13.5f, FontStyle.Bold), ForeColor = Color.White, AutoSize = false, Location = new Point(280, 10), Size = new Size(212, 28), TextAlign = ContentAlignment.MiddleRight };

			Label lblDtoTitle = new Label { Text = "Descuento Medio de Pago:", Font = new Font("Segoe UI", 10.5f, FontStyle.Bold), ForeColor = Color.FromArgb(56, 189, 248), AutoSize = false, Location = new Point(18, 42), Size = new Size(280, 26), TextAlign = ContentAlignment.MiddleLeft };
			Label lblDtoVal = new Label { Text = "$0,00", Font = new Font("Segoe UI", 12.5f, FontStyle.Bold), ForeColor = Color.FromArgb(56, 189, 248), AutoSize = false, Location = new Point(300, 42), Size = new Size(192, 26), TextAlign = ContentAlignment.MiddleRight };

			Panel pnlDivider = new Panel { Location = new Point(18, 75), Size = new Size(474, 1), BackColor = Color.FromArgb(51, 65, 85) };

			Label lblFaltaTitle = new Label { Text = "TOTAL A COBRAR:", Font = new Font("Segoe UI", 12.5f, FontStyle.Bold), ForeColor = Color.FromArgb(163, 230, 53), AutoSize = false, Location = new Point(18, 82), Size = new Size(225, 46), TextAlign = ContentAlignment.MiddleLeft };
			Label lblFaltaPagar = new Label { Text = $"${total:N2}", Font = new Font("Segoe UI", 20f, FontStyle.Bold), ForeColor = Color.FromArgb(163, 230, 53), AutoSize = false, Location = new Point(245, 82), Size = new Size(247, 46), TextAlign = ContentAlignment.MiddleRight };

			pnlSummary.Controls.AddRange(new Control[] { lblSubTitle, lblTotalText, lblDtoTitle, lblDtoVal, pnlDivider, lblFaltaTitle, lblFaltaPagar });
			
			Label lblMethod = new Label { Text = "Medio de Pago", Location = new Point(24, 246), Size = new Size(200, 24), AutoSize = false, Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(203, 213, 225), TextAlign = ContentAlignment.MiddleLeft };
			Label lblMethodBadge = new Label { Text = "", Location = new Point(226, 246), Size = new Size(310, 24), AutoSize = false, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), ForeColor = Color.FromArgb(56, 189, 248), TextAlign = ContentAlignment.MiddleRight };
			ComboBox localCmbPaymentMethod = new ComboBox { Location = new Point(24, 274), Width = 512, Font = new Font("Segoe UI", 12f, FontStyle.Bold), DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(30, 38, 56), ForeColor = Color.White };
			
			using LocalDbContext db = new LocalDbContext();
			List<PaymentMethod> list = db.PaymentMethods.Where((PaymentMethod p) => p.IsActive).ToList();
			if (list.Count == 0) list.Add(new PaymentMethod { Id = 1, Name = "Efectivo" });
			foreach (var pm in list) localCmbPaymentMethod.Items.Add(pm);
			localCmbPaymentMethod.DisplayMember = "Name";
			localCmbPaymentMethod.ValueMember = "Id";
			
			var defaultPaymentSetting = db.SystemSettings.FirstOrDefault(s => s.Key == "DefaultPaymentMethodId");
			bool wasSet = false;
			if (defaultPaymentSetting != null && int.TryParse(defaultPaymentSetting.Value, out int defaultMethodId))
			{
				var item = list.FirstOrDefault(p => p.Id == defaultMethodId);
				if (item != null) { localCmbPaymentMethod.SelectedItem = item; wasSet = true; }
			}
			if (!wasSet)
			{
				var efectivo = list.FirstOrDefault(p => p.Name.ToLower() == "efectivo");
				if (efectivo != null) localCmbPaymentMethod.SelectedItem = efectivo;
				else localCmbPaymentMethod.SelectedIndex = 0;
			}

			Label labelAmount = new Label { Text = "Monto con el que abona ($)", Location = new Point(24, 320), Size = new Size(256, 24), AutoSize = false, Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(203, 213, 225), TextAlign = ContentAlignment.MiddleLeft };
			Label lblVueltoCaption = new Label { Text = "Su Vuelto ($)", Location = new Point(288, 320), Size = new Size(248, 24), AutoSize = false, Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(251, 191, 36), TextAlign = ContentAlignment.MiddleLeft };

			Panel pnlInputBox = new Panel
			{
				Location = new Point(24, 348),
				Size = new Size(248, 48),
				BackColor = Color.FromArgb(15, 20, 32),
				BorderStyle = BorderStyle.FixedSingle
			};
			TextBox txtPagaCon = new TextBox { Text = total.ToString("0.00"), Location = new Point(10, 7), Width = 226, Font = new Font("Segoe UI", 15f, FontStyle.Bold), BackColor = Color.FromArgb(15, 20, 32), ForeColor = Color.White, BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Right };
			pnlInputBox.Controls.Add(txtPagaCon);

			Panel pnlVueltoBox = new Panel
			{
				Location = new Point(288, 348),
				Size = new Size(248, 48),
				BackColor = Color.FromArgb(38, 33, 18),
				BorderStyle = BorderStyle.FixedSingle
			};
			Label lblVueltoModal = new Label { Text = "$0,00", Location = new Point(10, 4), Size = new Size(226, 38), AutoSize = false, Font = new Font("Segoe UI", 15f, FontStyle.Bold), ForeColor = Color.Gold, TextAlign = ContentAlignment.MiddleRight };
			pnlVueltoBox.Controls.Add(lblVueltoModal);

			// Botones rápidos de efectivo para agilizar el cobro
			FlowLayoutPanel pnlQuickCash = new FlowLayoutPanel
			{
				Location = new Point(24, 404),
				Size = new Size(512, 34),
				BackColor = Color.Transparent,
				WrapContents = false,
				Margin = new Padding(0)
			};

			Button btnAddPayment = new Button { Text = "+ AGREGAR PAGO [Enter]", Location = new Point(24, 446), Width = 512, Height = 46, BackColor = Color.FromArgb(37, 99, 235), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Cursor = Cursors.Hand };
			btnAddPayment.FlatAppearance.BorderSize = 0;
			
			Label lblPagosTitle = new Label { Text = "Pagos Agregados:", Font = new Font("Segoe UI", 10f, FontStyle.Bold), ForeColor = Color.FromArgb(180, 190, 205), AutoSize = false, Location = new Point(24, 502), Size = new Size(512, 24), TextAlign = ContentAlignment.MiddleLeft };
			ListBox lstPayments = new ListBox { Location = new Point(24, 530), Size = new Size(452, 88), IntegralHeight = false, Font = new Font("Segoe UI", 11f, FontStyle.Bold), BackColor = Color.FromArgb(26, 32, 48), ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
			Button btnRemovePayment = new Button { Text = "🗑", Location = new Point(484, 530), Size = new Size(52, 88), BackColor = Color.FromArgb(220, 38, 38), ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 14f), Cursor = Cursors.Hand };
			btnRemovePayment.FlatAppearance.BorderSize = 0;

			Button button = new Button { Text = "✔ CONFIRMAR VENTA [Enter]", Location = new Point(24, 634), Width = 512, Height = 56, BackColor = Color.FromArgb(55, 65, 81), ForeColor = Color.FromArgb(156, 163, 175), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Enabled = false, Cursor = Cursors.Hand };
			button.FlatAppearance.BorderSize = 0;
			
			modal.Controls.AddRange(new Control[] { title, lblEscHint, pnlFiscalBar, pnlSummary, lblMethod, lblMethodBadge, localCmbPaymentMethod, labelAmount, lblVueltoCaption, pnlInputBox, pnlVueltoBox, pnlQuickCash, btnAddPayment, lblPagosTitle, lstPayments, btnRemovePayment, button });
			
			decimal remainingToPay = total;
			decimal totalPaid = 0m;
			decimal totalVuelto = 0m;
			var paymentMeta = new List<(decimal BaseCovered, decimal TenderedAmount, decimal Discount, decimal VueltoAdded)>();
			Func<PaymentMethod?, bool> isCashMethod = (pm) => pm != null && pm.Name != null && pm.Name.Trim().Equals("Efectivo", StringComparison.OrdinalIgnoreCase);
			Func<PaymentMethod?, decimal> getDiscountPerc = (pm) =>
			{
				if (pm == null) return 0m;
				decimal discountPerc = pm.DiscountPercentage;
				DateTime date = DateTime.Now.Date;
				if (pm.DiscountValidFrom.HasValue && date < pm.DiscountValidFrom.Value.Date) discountPerc = 0m;
				if (pm.DiscountValidTo.HasValue && date > pm.DiscountValidTo.Value.Date) discountPerc = 0m;
				return Math.Clamp(discountPerc, 0m, 100m);
			};

			localCmbPaymentMethod.FormattingEnabled = true;
			localCmbPaymentMethod.Format += (s, ev) =>
			{
				if (ev.ListItem is PaymentMethod pmItem)
				{
					decimal d = getDiscountPerc(pmItem);
					ev.Value = d > 0m ? $"{pmItem.Name}  ({d:0.##}% Dto.)" : pmItem.Name;
				}
			};

			Action<decimal> rebuildQuickCashButtons = (netTarget) =>
			{
				pnlQuickCash.Controls.Clear();
				var selectedPm = localCmbPaymentMethod.SelectedItem as PaymentMethod;
				if (remainingToPay <= 0m || !isCashMethod(selectedPm) || netTarget <= 0m)
				{
					pnlQuickCash.Visible = false;
					return;
				}
				pnlQuickCash.Visible = true;
				var amounts = new List<(string Label, decimal Value)> { ("Exacto", netTarget) };
				decimal[] steps = new decimal[] { 1000m, 2000m, 5000m, 10000m, 20000m, 50000m };
				var suggestions = new List<decimal>();
				foreach (var step in steps)
				{
					decimal rounded = Math.Ceiling(netTarget / step) * step;
					if (rounded > netTarget && !suggestions.Contains(rounded))
					{
						suggestions.Add(rounded);
					}
				}
				foreach (var bill in new decimal[] { 10000m, 20000m, 30000m, 40000m, 50000m, 100000m })
				{
					if (bill > netTarget && !suggestions.Contains(bill))
					{
						suggestions.Add(bill);
					}
				}
				foreach (var sug in suggestions.OrderBy(x => x).Take(4))
				{
					amounts.Add(($"${sug:N0}", sug));
				}

				int btnWidth = Math.Max(84, (512 - (amounts.Count - 1) * 6) / amounts.Count);
				for (int i = 0; i < amounts.Count; i++)
				{
					var item = amounts[i];
					Button qBtn = new Button
					{
						Text = item.Label,
						Size = new Size(btnWidth, 28),
						Margin = new Padding(i == 0 ? 0 : 6, 2, 0, 2),
						BackColor = i == 0 ? Color.FromArgb(30, 58, 95) : Color.FromArgb(30, 41, 59),
						ForeColor = i == 0 ? Color.FromArgb(125, 211, 252) : Color.FromArgb(226, 232, 240),
						FlatStyle = FlatStyle.Flat,
						Font = new Font("Segoe UI", 9f, FontStyle.Bold),
						TabStop = false,
						Cursor = Cursors.Hand
					};
					qBtn.FlatAppearance.BorderColor = Color.FromArgb(51, 65, 85);
					qBtn.FlatAppearance.BorderSize = 1;
					decimal valToSet = item.Value;
					qBtn.Click += delegate
					{
						txtPagaCon.Text = valToSet.ToString("0.00");
						txtPagaCon.Focus();
						txtPagaCon.SelectAll();
					};
					pnlQuickCash.Controls.Add(qBtn);
				}
			};
			
			Action updateModalUI = () =>
			{
				var selectedPm = localCmbPaymentMethod.SelectedItem as PaymentMethod;
				bool currentSelectedIsCash = isCashMethod(selectedPm);
				bool anyAddedIsCash = sale.Payments.Any(p => isCashMethod(list.FirstOrDefault(x => x.Id == p.PaymentMethodId)));
				decimal discPerc = getDiscountPerc(selectedPm);
				decimal pendingDiscount = remainingToPay > 0m ? Math.Round(remainingToPay * (discPerc / 100m), 2) : 0m;
				decimal netRemaining = Math.Max(0m, remainingToPay - pendingDiscount);
				decimal previewTotalDiscount = sale.PaymentDiscountAmount + pendingDiscount;

				lblTotalText.Text = $"${total:N2}";
				if (previewTotalDiscount > 0m)
				{
					lblDtoTitle.Text = discPerc > 0m && remainingToPay > 0m
						? $"Descuento Medio de Pago ({discPerc:0.##}%):"
						: "Descuento Medio de Pago:";
					lblDtoVal.Text = $"-${previewTotalDiscount:N2}";
					lblDtoTitle.ForeColor = Color.FromArgb(56, 189, 248);
					lblDtoVal.ForeColor = Color.FromArgb(56, 189, 248);
				}
				else
				{
					lblDtoTitle.Text = "Descuento Medio de Pago:";
					lblDtoVal.Text = "$0,00";
					lblDtoTitle.ForeColor = Color.FromArgb(100, 116, 139);
					lblDtoVal.ForeColor = Color.FromArgb(100, 116, 139);
				}

				lblMethodBadge.Text = discPerc > 0m ? $"★ {discPerc:0.##}% DTO. APLICADO" : "";
				labelAmount.Text = currentSelectedIsCash ? "Monto con el que abona ($)" : "Monto que cubre ($)";
				bool showVuelto = currentSelectedIsCash || anyAddedIsCash || totalVuelto > 0m;
				pnlVueltoBox.Visible = showVuelto;
				lblVueltoCaption.Visible = showVuelto;

				if (remainingToPay <= 0m)
				{
					lblFaltaTitle.Text = "TOTAL A COBRAR:";
					lblFaltaTitle.ForeColor = Color.FromArgb(16, 185, 129);
					lblFaltaPagar.Text = $"${Math.Max(0m, total - sale.PaymentDiscountAmount):N2}";
					lblFaltaPagar.ForeColor = Color.FromArgb(16, 185, 129);
					lblVueltoModal.Text = $"${totalVuelto:N2}";
					button.Enabled = true;
					button.BackColor = Color.FromArgb(16, 185, 129);
					button.ForeColor = Color.White;
					txtPagaCon.Text = "0.00";
				}
				else
				{
					lblFaltaTitle.Text = discPerc > 0m ? $"A PAGAR (DTO. {discPerc:0.##}%):" : "FALTA PAGAR:";
					lblFaltaTitle.ForeColor = Color.FromArgb(163, 230, 53);
					lblFaltaPagar.Text = $"${netRemaining:N2}";
					lblFaltaPagar.ForeColor = Color.FromArgb(163, 230, 53);
					lblVueltoModal.Text = $"${totalVuelto:N2}";
					button.Enabled = false;
					button.BackColor = Color.FromArgb(55, 65, 81);
					button.ForeColor = Color.FromArgb(156, 163, 175);
					txtPagaCon.Text = netRemaining.ToString("0.00");
				}

				rebuildQuickCashButtons(netRemaining);
				
				lstPayments.Items.Clear();
				for (int i = 0; i < sale.Payments.Count; i++)
				{
					var p = sale.Payments[i];
					var pm = list.FirstOrDefault(x => x.Id == p.PaymentMethodId);
					string pmName = pm != null ? pm.Name : "Desconocido";
					decimal displayAmount = i < paymentMeta.Count ? paymentMeta[i].TenderedAmount : p.Amount;
					decimal dtoItem = i < paymentMeta.Count ? paymentMeta[i].Discount : 0m;
					string dtoTag = dtoItem > 0m ? $"  (Dto: -${dtoItem:N2})" : "";
					lstPayments.Items.Add($"✓ {pmName}: ${displayAmount:N2}{dtoTag}");
				}
				btnRemovePayment.Enabled = sale.Payments.Count > 0;
			};

			localCmbPaymentMethod.SelectedIndexChanged += delegate
			{
				updateModalUI();
			};

			txtPagaCon.TextChanged += delegate
			{
				var selectedPm = localCmbPaymentMethod.SelectedItem as PaymentMethod;
				if (remainingToPay > 0m && isCashMethod(selectedPm))
				{
					decimal discPerc = getDiscountPerc(selectedPm);
					decimal pendingDiscount = Math.Round(remainingToPay * (discPerc / 100m), 2);
					decimal netRemaining = Math.Max(0m, remainingToPay - pendingDiscount);
					if (decimal.TryParse(txtPagaCon.Text.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var typedAmount) && typedAmount > netRemaining)
					{
						lblVueltoModal.Text = $"${(totalVuelto + typedAmount - netRemaining):N2}";
					}
					else
					{
						lblVueltoModal.Text = $"${totalVuelto:N2}";
					}
				}
			};
			
			btnAddPayment.Click += delegate
			{
				if (remainingToPay <= 0m) return;
				if (decimal.TryParse(txtPagaCon.Text.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var inputAmount) && inputAmount > 0)
				{
					if (localCmbPaymentMethod.SelectedItem is PaymentMethod pm)
					{
						decimal discountPerc = getDiscountPerc(pm);
						decimal pendingDiscount = Math.Round(remainingToPay * (discountPerc / 100m), 2);
						decimal netRemaining = Math.Max(0m, remainingToPay - pendingDiscount);

						if (!isCashMethod(pm) && Math.Round(inputAmount, 2) > Math.Round(netRemaining, 2))
						{
							MessageBox.Show(
								$"El monto ingresado (${inputAmount:N2}) no puede superar lo que falta pagar (${netRemaining:N2}) para '{pm.Name}'.\n\nSolo el medio de pago Efectivo permite vuelto.",
								"Monto no permitido",
								MessageBoxButtons.OK,
								MessageBoxIcon.Warning);
							txtPagaCon.Text = netRemaining.ToString("0.00");
							txtPagaCon.Focus();
							txtPagaCon.SelectAll();
							return;
						}

						decimal baseCovered;
						decimal calculatedDiscount;
						decimal netCovered;
						decimal tenderedAmount = Math.Round(inputAmount, 2);
						decimal vueltoAdded = 0m;

						if (tenderedAmount >= Math.Round(netRemaining, 2))
						{
							baseCovered = remainingToPay;
							calculatedDiscount = pendingDiscount;
							netCovered = netRemaining;
							vueltoAdded = Math.Max(0m, tenderedAmount - netCovered);
						}
						else
						{
							netCovered = tenderedAmount;
							decimal factor = 1m - (discountPerc / 100m);
							baseCovered = factor > 0m ? Math.Min(remainingToPay, Math.Round(netCovered / factor, 2)) : remainingToPay;
							calculatedDiscount = Math.Max(0m, baseCovered - netCovered);
						}
						
						sale.Payments.Add(new SalePayment 
						{ 
							PaymentMethodId = pm.Id, 
							Amount = netCovered,
							TransactionReference = tenderedAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
						});
						paymentMeta.Add((baseCovered, tenderedAmount, calculatedDiscount, vueltoAdded));
						sale.PaymentDiscountAmount += calculatedDiscount;
						remainingToPay = Math.Max(0m, remainingToPay - baseCovered);
						totalVuelto += vueltoAdded;
						totalPaid += tenderedAmount;
						updateModalUI();
						
						if (remainingToPay > 0) 
						{
						    txtPagaCon.Focus();
						    txtPagaCon.SelectAll();
						}
						else 
						{
						    button.Focus();
						}
					}
				}
			};

			btnRemovePayment.Click += delegate
			{
				int idx = lstPayments.SelectedIndex;
				if (idx >= 0 && idx < sale.Payments.Count)
				{
					var meta = paymentMeta[idx];
					sale.PaymentDiscountAmount = Math.Max(0m, sale.PaymentDiscountAmount - meta.Discount);
					remainingToPay += meta.BaseCovered;
					totalVuelto = Math.Max(0m, totalVuelto - meta.VueltoAdded);
					totalPaid = Math.Max(0m, totalPaid - meta.TenderedAmount);
					sale.Payments.RemoveAt(idx);
					paymentMeta.RemoveAt(idx);
					updateModalUI();
				}
				else
				{
				    MessageBox.Show("Seleccione un pago de la lista para eliminar.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Information);
				}
			};

			bool isProcessingSale = false;
			string originalConfirmText = button.Text;

			Action restoreModalAfterCancelOrError = () =>
			{
				isProcessingSale = false;
				modal.Cursor = Cursors.Default;
				button.Text = originalConfirmText;
				btnAddPayment.Enabled = true;
				localCmbPaymentMethod.Enabled = true;
				txtPagaCon.Enabled = true;
				pnlQuickCash.Enabled = true;
				updateModalUI();
			};

			button.Click += async delegate
			{
				if (isProcessingSale || sale.Id > 0) return;
				isProcessingSale = true;
				button.Enabled = false;
				btnAddPayment.Enabled = false;
				btnRemovePayment.Enabled = false;
				localCmbPaymentMethod.Enabled = false;
				txtPagaCon.Enabled = false;
				pnlQuickCash.Enabled = false;
				button.Text = "⏳ PROCESANDO VENTA...";
				modal.Cursor = Cursors.WaitCursor;

				try
				{
					sale.TotalAmount = Math.Max(0m, total - sale.PaymentDiscountAmount);
					sale.DiscountAmount = (num - total) + sale.PaymentDiscountAmount;

					// Validación automática de tope ARCA para Consumidor Final sin identificar
					if (sale.RequestElectronicInvoice)
					{
						using (LocalDbContext checkDb = new LocalDbContext())
						{
							var thresholdSetting = checkDb.SystemSettings.FirstOrDefault(s => s.Key == "Afip_ConsumerFinalDniThreshold");
							decimal dniThreshold = 0m;
							if (thresholdSetting != null)
							{
								decimal.TryParse(thresholdSetting.Value, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out dniThreshold);
							}

							if (dniThreshold > 0m && sale.TotalAmount >= dniThreshold)
							{
								Customer? existingCust = sale.CustomerId.HasValue
									? checkDb.Customers.FirstOrDefault(c => c.Id == sale.CustomerId.Value)
									: null;

								bool hasDoc = existingCust != null
									&& (!string.IsNullOrWhiteSpace(existingCust.Dni) || !string.IsNullOrWhiteSpace(existingCust.Cuit));

								if (!hasDoc)
								{
									var docPrompt = PromptConsumerFinalDocument(sale.TotalAmount, dniThreshold);
									if (docPrompt == null)
									{
										restoreModalAfterCancelOrError();
										return; // El cajero canceló
									}

									string cleanDoc = docPrompt.Value.Document;
									string custName = string.IsNullOrWhiteSpace(docPrompt.Value.Name) ? "Consumidor Final" : docPrompt.Value.Name.Trim();
									var matchedCust = checkDb.Customers.FirstOrDefault(c => c.Dni == cleanDoc || c.Cuit == cleanDoc);
									if (matchedCust == null)
									{
										matchedCust = new Customer
										{
											Name = custName,
											Dni = cleanDoc.Length == 11 ? null : cleanDoc,
											Cuit = cleanDoc.Length == 11 ? cleanDoc : null,
											IsActive = true
										};
										checkDb.Customers.Add(matchedCust);
										checkDb.Entry(matchedCust).Property("IsSynced").CurrentValue = false;
										await checkDb.SaveChangesAsync();
									}
									sale.CustomerId = matchedCust.Id;
								}
							}
						}
					}
					
					string configuredPrinter = "";
					using (LocalDbContext context = new LocalDbContext())
					{
						if (sale.Id == 0)
						{
							context.Sales.Add(sale);
							await context.SaveChangesAsync();
						}
						var pSetting = context.SystemSettings.FirstOrDefault(s => s.Key == "TicketPrinter");
						if (pSetting != null) configuredPrinter = pSetting.Value;
					}
					
					string caeTextoAdicional = "";
					FiscalTicketInfo? fiscalInfo = null;
					if (sale.RequestElectronicInvoice)
					{
						try
						{
							await _syncWorker.PerformSyncAsync();
							using (var httpClient = new System.Net.Http.HttpClient())
							{
								httpClient.Timeout = TimeSpan.FromSeconds(20);
								var res = await httpClient.PostAsync(AppConfig.ServerUrl + "/api/invoice/quick/" + sale.GlobalId, null);
								var jsonStr = await res.Content.ReadAsStringAsync();
								if (res.IsSuccessStatusCode)
								{
									try 
									{
										using (var doc = System.Text.Json.JsonDocument.Parse(jsonStr))
										{
											var root = doc.RootElement;
											bool isSuccess = root.TryGetProperty("success", out var successProp) && successProp.GetBoolean();
											if (isSuccess)
											{
												fiscalInfo = ParseFiscalTicketInfo(root);
												caeTextoAdicional = $"\nCAE: {fiscalInfo.CAE}\nVto CAE: {fiscalInfo.CAEExpiration}\n[Comprobante Autorizado ARCA]";
												SaveLocalFiscalTicketInfo(sale.GlobalId, fiscalInfo);
											}
											else
											{
												string errorMsg = root.TryGetProperty("message", out var msgProp) ? msgProp.GetString() : "Error desconocido.";
												MessageBox.Show("Fallo factura:\n" + errorMsg + "\n\nPuede corregir el cliente y reintentar desde Historial / Anular.", "Error ARCA", MessageBoxButtons.OK, MessageBoxIcon.Warning);
												caeTextoAdicional = "\n** ERROR AL FACTURAR (Reintentar desde Historial) **";
											}
										}
									}
									catch { caeTextoAdicional = "\n** ERROR DE RESPUESTA AFIP **"; }
								}
								else { caeTextoAdicional = "\n** ERROR AL FACTURAR **"; }
							}
						}
						catch { caeTextoAdicional = "\nCAE EN TRAMITE (Offline)"; }
					}
					
					string text2 = GenerateTicketText(sale, caeTextoAdicional, fiscalInfo);
					bool isFiscalTicket = fiscalInfo != null && !string.IsNullOrWhiteSpace(fiscalInfo.VoucherNumber);
					PrintTicket(text2, configuredPrinter, Math.Max(1, _printCopies), fiscalInfo?.QrUrl, isFiscalTicket);
					string confirmationMsg = isFiscalTicket
						? $"Venta registrada.\n{(string.IsNullOrWhiteSpace(fiscalInfo!.InvoiceType) ? "Factura" : fiscalInfo.InvoiceType)}: {fiscalInfo.VoucherNumber}"
						: $"Venta registrada.\nTicket: {_posNumber:D5}-{sale.Id:D8}";
					ShowAutoCloseMessage(confirmationMsg, "Caja", 1500);
					gridItems.Rows.Clear();
					UpdateArticleImage(null);
					UpdateTotals();
					if (cmbCustomer.Items.Count > 0) cmbCustomer.SelectedValue = 0;
					ApplyInvoiceTypeUI(AppConfig.DefaultRequestElectronicInvoice);
					UpdatePendingArcaBadge();
					isProcessingSale = false;
					modal.Cursor = Cursors.Default;
					modal.DialogResult = DialogResult.OK;
					modal.Close();
					if (!sale.RequestElectronicInvoice) { Task.Run(async delegate { try { await _syncWorker.PerformSyncAsync(); } catch { } }); }
				}
				catch (Exception ex)
				{
					string detail = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
					if (sale.Id > 0)
					{
						MessageBox.Show(
							$"La venta #{sale.Id} fue registrada, pero ocurrió un error posterior:\n{detail}",
							"Aviso",
							MessageBoxButtons.OK,
							MessageBoxIcon.Warning);
						gridItems.Rows.Clear();
						UpdateArticleImage(null);
						UpdateTotals();
						ApplyInvoiceTypeUI(AppConfig.DefaultRequestElectronicInvoice);
						isProcessingSale = false;
						modal.Cursor = Cursors.Default;
						modal.DialogResult = DialogResult.OK;
						modal.Close();
					}
					else
					{
						MessageBox.Show(
							$"No se pudo registrar la venta:\n{detail}",
							"Error al Finalizar Venta",
							MessageBoxButtons.OK,
							MessageBoxIcon.Error);
						restoreModalAfterCancelOrError();
					}
				}
			};
			
			// === GLOBAL KEYBOARD NAVIGATION ===
			modal.FormClosing += (s, ev) =>
			{
				if (isProcessingSale && modal.DialogResult != DialogResult.OK)
				{
					ev.Cancel = true;
				}
			};
			modal.KeyPreview = true;
			modal.KeyDown += (s, ev) => 
			{
			    if (isProcessingSale)
			    {
			        ev.Handled = true;
			        ev.SuppressKeyPress = true;
			        return;
			    }
			    if (ev.KeyCode == Keys.Escape) 
			    {
			        modal.Close();
			        ev.Handled = true;
			    }
			    else if (ev.KeyCode == Keys.Enter)
			    {
			        if (modal.ActiveControl == txtPagaCon) 
			        {
			            if (remainingToPay > 0) btnAddPayment.PerformClick();
			            else if (button.Enabled) button.PerformClick();
			            ev.Handled = true;
			            ev.SuppressKeyPress = true;
			        }
			        else if (modal.ActiveControl == localCmbPaymentMethod)
			        {
			            txtPagaCon.Focus();
			            txtPagaCon.SelectAll();
			            ev.Handled = true;
			            ev.SuppressKeyPress = true;
			        }
			        else if (modal.ActiveControl == button)
			        {
			            button.PerformClick();
			            ev.Handled = true;
			            ev.SuppressKeyPress = true;
			        }
			        else if (modal.ActiveControl == lstPayments)
			        {
			            txtPagaCon.Focus();
			            txtPagaCon.SelectAll();
			            ev.Handled = true;
			            ev.SuppressKeyPress = true;
			        }
			        else if (button.Enabled)
			        {
			            button.PerformClick();
			            ev.Handled = true;
			            ev.SuppressKeyPress = true;
			        }
			    }
			    else if (ev.KeyCode == Keys.Up)
			    {
			        if (modal.ActiveControl == txtPagaCon)
			        {
			            localCmbPaymentMethod.Focus();
			            ev.Handled = true;
			        }
			        else if (modal.ActiveControl == button)
			        {
			            txtPagaCon.Focus();
			            txtPagaCon.SelectAll();
			            ev.Handled = true;
			        }
			    }
			    else if (ev.KeyCode == Keys.Down)
			    {
			        if (modal.ActiveControl == txtPagaCon)
			        {
			            if (button.Enabled) button.Focus();
			            ev.Handled = true;
			        }
			    }
			    else if (ev.KeyCode == Keys.Delete || ev.KeyCode == Keys.Back)
			    {
			        if (modal.ActiveControl == lstPayments)
			        {
			            btnRemovePayment.PerformClick();
			            ev.Handled = true;
			        }
			    }
			};
			
			// Quitar el modal.AcceptButton para manejar el Enter manualmente arriba.
			modal.Shown += delegate { updateModalUI(); txtPagaCon.Focus(); txtPagaCon.SelectAll(); };
			modal.FormClosed += delegate { txtBarcode.Focus(); };
			modal.ShowDialog();
		}
		finally
		{
			if (modal != null) { ((IDisposable)modal).Dispose(); }
			txtBarcode.Focus();
		}
	}

	protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
	{
		switch (keyData)
		{
		case Keys.F1:
			txtBarcode.Focus();
			return true;
		case Keys.F9:
			EditLastItemPrice();
			return true;
		case Keys.F11:
			ToggleInvoiceType();
			return true;
		case Keys.F12:
			BtnFinalize_Click(this, EventArgs.Empty);
			return true;
		case Keys.F5:
			CreateNewCustomerDialog();
			return true;
		default:
		{
			if (_departmentHotkeys.TryGetValue(keyData, out Department value))
			{
				ProcessDepartmentSale(value);
				return true;
			}
			return base.ProcessCmdKey(ref msg, keyData);
		}
		}
	}

		private void EditLastItemPrice()
	{
		if (gridItems.Rows.Count == 0) return;
		int lastIdx = gridItems.Rows.Count - 1;
		DataGridViewRow lastRow = gridItems.Rows[lastIdx];
		
		string productName = lastRow.Cells["Name"].Value.ToString();
		decimal currentPrice = Convert.ToDecimal(lastRow.Cells["Price"].Value);
		decimal originalPrice = lastRow.Cells["OriginalPrice"].Value != null && (decimal)lastRow.Cells["OriginalPrice"].Value > 0 ? (decimal)lastRow.Cells["OriginalPrice"].Value : currentPrice;

		using (Form prompt = new Form())
		{
			prompt.Width = 400;
			prompt.Height = 250;
			prompt.Text = "Editar Precio";
			prompt.StartPosition = FormStartPosition.CenterParent;
			prompt.BackColor = Color.FromArgb(20, 20, 30);
			prompt.ForeColor = Color.White;
			prompt.FormBorderStyle = FormBorderStyle.FixedDialog;
			prompt.MaximizeBox = false;
			prompt.MinimizeBox = false;

			Label textLabel = new Label() { Left = 20, Top = 20, Width = 340, Text = $"Nuevo Precio para:\n{productName}", Font = new Font("Segoe UI", 12f, FontStyle.Bold), AutoSize = true };
			TextBox inputBox = new TextBox() { Left = 20, Top = 80, Width = 340, Font = new Font("Segoe UI", 16f, FontStyle.Bold), Text = currentPrice.ToString("0.00") };
			Button confirmation = new Button() { Text = "Guardar", Left = 200, Width = 160, Top = 140, Height = 40, BackColor = Color.FromArgb(16, 185, 129), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
			Button resetBtn = new Button() { Text = "Restaurar", Left = 20, Width = 160, Top = 140, Height = 40, BackColor = Color.FromArgb(220, 38, 38), FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 12f, FontStyle.Bold) };
			
			confirmation.Click += (sender, e) => { prompt.DialogResult = DialogResult.OK; prompt.Close(); };
			resetBtn.Click += (sender, e) => { inputBox.Text = originalPrice.ToString("0.00"); prompt.DialogResult = DialogResult.Yes; prompt.Close(); };

			prompt.Controls.Add(textLabel);
			prompt.Controls.Add(inputBox);
			prompt.Controls.Add(confirmation);
			prompt.Controls.Add(resetBtn);
			prompt.AcceptButton = confirmation;

			DialogResult result = prompt.ShowDialog();
			if (result == DialogResult.OK || result == DialogResult.Yes)
			{
				if (decimal.TryParse(inputBox.Text.Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal newPrice))
				{
					if (newPrice >= 0)
					{
						bool isEdited = (newPrice != originalPrice);
						lastRow.Cells["Price"].Value = newPrice;
						lastRow.Cells["IsPriceEdited"].Value = isEdited;
						lastRow.Cells["OriginalPrice"].Value = originalPrice;
						
						// Recalculate SubTotal
						decimal qty = Convert.ToDecimal(lastRow.Cells["Quantity"].Value);
						int pid = (int)lastRow.Cells["Id"].Value;
						decimal subTotal = CalculateSubTotal(pid, newPrice, qty, isEdited);
						decimal discount = (newPrice * qty) - subTotal;
						
						lastRow.Cells["SubTotal"].Value = subTotal;
						lastRow.Cells["Discount"].Value = discount > 0m ? (object)discount : null;
						
						UpdateTotals();
						txtBarcode.Focus();
					}
				}
			}
		}
	}

	private void PrintTicket(string text, string printerName = "", int copies = 1, string? qrUrl = null, bool printLogoRight = false)
	{
		string text2 = text;
		if (string.IsNullOrEmpty(text2))
		{
			return;
		}
		try
		{
			PrintDocument printDocument = new PrintDocument();
			if (string.IsNullOrEmpty(printerName))
			{
				using (LocalDbContext context = new LocalDbContext())
				{
					var pSetting = context.SystemSettings.FirstOrDefault(s => s.Key == "TicketPrinter");
					if (pSetting != null && !string.IsNullOrEmpty(pSetting.Value))
					{
						printerName = pSetting.Value;
					}
				}
			}
			if (!string.IsNullOrEmpty(printerName))
			{
				printDocument.PrinterSettings.PrinterName = printerName;
			}
			printDocument.PrintPage += delegate(object s, PrintPageEventArgs e)
			{
				if (e.Graphics != null)
				{
					using Font font = new Font("Courier New", 8f, FontStyle.Bold);
					using Font fontTotalLabel = new Font("Courier New", 9f, FontStyle.Bold);
					using Font fontTotalPrice = new Font("Courier New", 11f, FontStyle.Bold);
					float x = 0f;
					float currentY = 0f;
					float lineWidth = e.Graphics.MeasureString(new string('=', 33), font).Width;

					// Logo del local alineado a la derecha en la cabecera (solo comprobantes ARCA)
					bool hasHeaderLogo = false;
					float logoBottom = 0f;
					float headerTextMaxWidth = lineWidth;
					if (printLogoRight)
					{
						try
						{
							string logoPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "images", "logo.png");
							using Image? logoImg = LoadImageFromFile(logoPath);
							if (logoImg != null && logoImg.Width > 0 && logoImg.Height > 0)
							{
								float maxLogoW = Math.Max(48f, lineWidth * 0.30f);
								float maxLogoH = 56f;
								float scale = Math.Min(maxLogoW / logoImg.Width, maxLogoH / logoImg.Height);
								float logoW = logoImg.Width * scale;
								float logoH = logoImg.Height * scale;
								float logoX = x + Math.Max(0f, lineWidth - logoW);

								var prevMode = e.Graphics.InterpolationMode;
								e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
								e.Graphics.DrawImage(logoImg, logoX, currentY, logoW, logoH);
								e.Graphics.InterpolationMode = prevMode;

								hasHeaderLogo = true;
								logoBottom = currentY + logoH;
								headerTextMaxWidth = Math.Max(60f, lineWidth - logoW - 4f);
							}
						}
						catch { }
					}

					bool inHeaderSection = hasHeaderLogo;
					string textToRender = !string.IsNullOrWhiteSpace(qrUrl) ? text2.TrimEnd('\r', '\n') : text2;
					string[] array = textToRender.Split(new string[3] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
					foreach (string s2 in array)
					{
						if (inHeaderSection && s2.StartsWith("---"))
						{
							if (currentY < logoBottom + 4f)
							{
								currentY = logoBottom + 4f;
							}
							inHeaderSection = false;
						}

						if (s2.TrimStart().StartsWith("TOTAL DE COMPRA:", StringComparison.OrdinalIgnoreCase))
						{
							string labelPart = "TOTAL DE COMPRA:";
							string pricePart = s2.Substring(s2.IndexOf(':') + 1).Trim();
							currentY += 2f;
							float labelH = fontTotalLabel.GetHeight(e.Graphics);
							float priceH = fontTotalPrice.GetHeight(e.Graphics);
							float rowH = Math.Max(labelH, priceH);
							float labelY = currentY + (rowH - labelH) / 2f;

							// Doble pasada en X para mayor negrita en impresoras térmicas
							e.Graphics.DrawString(labelPart, fontTotalLabel, Brushes.Black, x, labelY, new StringFormat());
							e.Graphics.DrawString(labelPart, fontTotalLabel, Brushes.Black, x + 0.45f, labelY, new StringFormat());

							float priceWidth = e.Graphics.MeasureString(pricePart, fontTotalPrice).Width;
							float priceX = Math.Max(x + e.Graphics.MeasureString(labelPart + " ", fontTotalLabel).Width, lineWidth - priceWidth);
							e.Graphics.DrawString(pricePart, fontTotalPrice, Brushes.Black, priceX, currentY, new StringFormat());
							e.Graphics.DrawString(pricePart, fontTotalPrice, Brushes.Black, priceX + 0.5f, currentY, new StringFormat());

							currentY += rowH + 2f;
						}
						else if (inHeaderSection && currentY < logoBottom)
						{
							SizeF measured = e.Graphics.MeasureString(s2, font, new SizeF(headerTextMaxWidth, 1000f));
							float blockH = Math.Max(font.GetHeight(e.Graphics), measured.Height);
							e.Graphics.DrawString(s2, font, Brushes.Black, new RectangleF(x, currentY, headerTextMaxWidth, blockH));
							currentY += blockH;
						}
						else
						{
							e.Graphics.DrawString(s2, font, Brushes.Black, x, currentY, new StringFormat());
							currentY += font.GetHeight(e.Graphics);
						}
					}

					if (!string.IsNullOrWhiteSpace(qrUrl))
					{
						try
						{
							using var qrGenerator = new QRCoder.QRCodeGenerator();
							using var qrData = qrGenerator.CreateQrCode(qrUrl, QRCoder.QRCodeGenerator.ECCLevel.M);
							using var qrCode = new QRCoder.QRCode(qrData);
							using var qrBitmap = qrCode.GetGraphic(4);
							float qrSize = Math.Min(120f, Math.Max(80f, lineWidth * 0.65f));
							float qrX = x + Math.Max(0f, (lineWidth - qrSize) / 2f);
							e.Graphics.DrawImage(qrBitmap, qrX, currentY, qrSize, qrSize);
							currentY += qrSize + 6f;
							e.Graphics.DrawString(CenterTicketText("QR ARCA", 33), font, Brushes.Black, x, currentY, new StringFormat());
							currentY += font.GetHeight(e.Graphics) * 3f;
						}
						catch { }
					}
				}
			};
			for (int i = 0; i < copies; i++)
			{
				printDocument.Print();
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show("Error al intentar imprimir el ticket: " + ex.Message, "Error de Impresión", MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
		}
	}

	private void ShowAutoCloseMessage(string message, string title, int timeoutMs)
	{
		Form form = new Form
		{
			Text = title,
			Size = new Size(400, 150),
			StartPosition = FormStartPosition.CenterParent,
			FormBorderStyle = FormBorderStyle.FixedDialog,
			MaximizeBox = false,
			MinimizeBox = false,
			ControlBox = false,
			BackColor = Color.FromArgb(20, 20, 30),
			ForeColor = Color.White
		};
		Label label = new Label
		{
			Text = message,
			Dock = DockStyle.Fill,
			TextAlign = ContentAlignment.MiddleCenter,
			Font = new Font("Segoe UI", 12f)
		};
		form.Controls.Add(label);
		System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer
		{
			Interval = timeoutMs
		};
		timer.Tick += delegate
		{
			timer.Stop();
			form.Close();
		};
		timer.Start();
		form.ShowDialog(this);
	}

	private static string CenterTicketText(string text, int width = 33)
	{
		if (string.IsNullOrEmpty(text)) return "";
		text = text.Trim();
		if (text.Length >= width) return text.Substring(0, width);
		int leftPadding = (width - text.Length) / 2;
		return text.PadLeft(text.Length + leftPadding);
	}

	private static string FormatTicketLine(string left, string right, int width = 33)
	{
		left ??= "";
		right ??= "";
		int maxLeft = width - right.Length - 1;
		if (maxLeft > 0 && left.Length > maxLeft)
		{
			left = left.Substring(0, maxLeft);
		}
		int spaces = Math.Max(1, width - left.Length - right.Length);
		return left + new string(' ', spaces) + right;
	}

	private static string GetFiscalTicketCachePath(Guid saleGlobalId)
	{
		string dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FiscalTickets");
		if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
		return System.IO.Path.Combine(dir, $"{saleGlobalId}.json");
	}

	private static void SaveLocalFiscalTicketInfo(Guid saleGlobalId, FiscalTicketInfo info)
	{
		try
		{
			string path = GetFiscalTicketCachePath(saleGlobalId);
			string json = System.Text.Json.JsonSerializer.Serialize(info);
			System.IO.File.WriteAllText(path, json);
		}
		catch { }
	}

	private static FiscalTicketInfo? LoadLocalFiscalTicketInfo(Guid saleGlobalId)
	{
		try
		{
			string path = GetFiscalTicketCachePath(saleGlobalId);
			if (!System.IO.File.Exists(path)) return null;
			string json = System.IO.File.ReadAllText(path);
			return System.Text.Json.JsonSerializer.Deserialize<FiscalTicketInfo>(json);
		}
		catch
		{
			return null;
		}
	}

	private static string GetCreditNoteCachePath(Guid saleGlobalId)
	{
		string dir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "FiscalTickets");
		if (!System.IO.Directory.Exists(dir)) System.IO.Directory.CreateDirectory(dir);
		return System.IO.Path.Combine(dir, $"{saleGlobalId}_nc.json");
	}

	private static void SaveLocalCreditNoteInfo(Guid saleGlobalId, FiscalTicketInfo info)
	{
		try
		{
			string path = GetCreditNoteCachePath(saleGlobalId);
			string json = System.Text.Json.JsonSerializer.Serialize(info);
			System.IO.File.WriteAllText(path, json);
		}
		catch { }
	}

	private static FiscalTicketInfo? LoadLocalCreditNoteInfo(Guid saleGlobalId)
	{
		try
		{
			string path = GetCreditNoteCachePath(saleGlobalId);
			if (!System.IO.File.Exists(path)) return null;
			string json = System.IO.File.ReadAllText(path);
			return System.Text.Json.JsonSerializer.Deserialize<FiscalTicketInfo>(json);
		}
		catch
		{
			return null;
		}
	}

	private static FiscalTicketInfo ParseFiscalTicketInfo(JsonElement root)
	{
		string cae = root.TryGetProperty("cae", out var caeProp) ? (caeProp.GetString() ?? "") : "";
		string caeExp = root.TryGetProperty("caeExpiration", out var expProp) ? (expProp.GetString() ?? "") : "";
		if (string.IsNullOrWhiteSpace(caeExp))
		{
			caeExp = DateTime.Now.AddDays(10).ToString("dd/MM/yyyy");
		}
		var info = new FiscalTicketInfo
		{
			CAE = cae,
			CAEExpiration = caeExp,
			IssueDate = root.TryGetProperty("issueDate", out var idProp) ? (idProp.GetString() ?? "") : "",
			VoucherNumber = root.TryGetProperty("voucherNumber", out var vProp) ? (vProp.GetString() ?? "") : "",
			InvoiceType = root.TryGetProperty("invoiceType", out var tProp) ? (tProp.GetString() ?? "") : "",
			InvoiceTypeCode = root.TryGetProperty("invoiceTypeCode", out var tcProp) && tcProp.TryGetInt32(out int tc) ? tc : 0,
			CustomerTaxCondition = root.TryGetProperty("customerTaxCondition", out var ctcProp) ? (ctcProp.GetString() ?? "Consumidor Final") : "Consumidor Final",
			CondicionIVAReceptorId = root.TryGetProperty("condicionIvaReceptorId", out var cirProp) && cirProp.TryGetInt32(out int cir) ? cir : 5,
			DocTypeCode = root.TryGetProperty("docTypeCode", out var dtProp) && dtProp.TryGetInt32(out int dt) ? dt : 99,
			DocNumber = root.TryGetProperty("docNumber", out var dnProp) ? (dnProp.GetString() ?? "") : "",
			NetAmount = root.TryGetProperty("netAmount", out var netProp) && netProp.TryGetDecimal(out decimal netVal) ? netVal : 0m,
			VatAmount = root.TryGetProperty("vatAmount", out var vatProp) && vatProp.TryGetDecimal(out decimal vatVal) ? vatVal : 0m,
			ExemptAmount = root.TryGetProperty("exemptAmount", out var exProp) && exProp.TryGetDecimal(out decimal exVal) ? exVal : 0m,
			AssociatedVoucher = root.TryGetProperty("associatedVoucher", out var avProp) ? (avProp.GetString() ?? "") : "",
			QrUrl = root.TryGetProperty("qrUrl", out var qrProp) ? (qrProp.GetString() ?? "") : ""
		};

		if (root.TryGetProperty("vatDetails", out var vdProp) && vdProp.ValueKind == JsonValueKind.Array)
		{
			foreach (var el in vdProp.EnumerateArray())
			{
				info.VatDetails.Add(new FiscalVatDetail
				{
					AfipId = el.TryGetProperty("afipId", out var idEl) && idEl.TryGetInt32(out int aid) ? aid : 5,
					Rate = el.TryGetProperty("rate", out var rEl) && rEl.TryGetDecimal(out decimal r) ? r : 21m,
					BaseImp = el.TryGetProperty("baseImp", out var bEl) && bEl.TryGetDecimal(out decimal b) ? b : 0m,
					Importe = el.TryGetProperty("importe", out var iEl) && iEl.TryGetDecimal(out decimal imp) ? imp : 0m
				});
			}
		}

		return info;
	}

	public async Task RetryArcaInvoiceFromHistory(int localSaleId)
	{
		try
		{
			Sale? sale;
			string configuredPrinter = "";
			using (LocalDbContext db = new LocalDbContext())
			{
				sale = db.Sales
					.Include(s => s.Items)
					.Include(s => s.Payments)
					.FirstOrDefault(s => s.Id == localSaleId);
				var pSetting = db.SystemSettings.FirstOrDefault(s => s.Key == "TicketPrinter");
				if (pSetting != null) configuredPrinter = pSetting.Value;
			}

			if (sale == null)
			{
				MessageBox.Show("No se encontró la venta seleccionada.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}
			if (sale.IsCancelled)
			{
				MessageBox.Show("No se puede facturar una venta anulada.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			var existingFiscal = LoadLocalFiscalTicketInfo(sale.GlobalId);
			if (existingFiscal != null && !string.IsNullOrWhiteSpace(existingFiscal.CAE))
			{
				MessageBox.Show($"Esta venta ya posee comprobante autorizado ARCA:\n{existingFiscal.InvoiceType} N° {existingFiscal.VoucherNumber}\nCAE: {existingFiscal.CAE}", "Ya Autorizada", MessageBoxButtons.OK, MessageBoxIcon.Information);
				return;
			}

			// Marcar como factura ARCA y sincronizar con el servidor antes de solicitar CAE
			using (LocalDbContext dbUpd = new LocalDbContext())
			{
				var sEntity = dbUpd.Sales.FirstOrDefault(s => s.Id == localSaleId);
				if (sEntity != null)
				{
					sEntity.RequestElectronicInvoice = true;
					sEntity.IsSynced = false;
					await dbUpd.SaveChangesAsync();
				}
			}

			bool keepTrying = true;
			while (keepTrying)
			{
				keepTrying = false;
				await _syncWorker.PerformSyncAsync();

				using var httpClient = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(25) };
				var res = await httpClient.PostAsync(AppConfig.ServerUrl + "/api/invoice/quick/" + sale.GlobalId, null);
				var jsonStr = await res.Content.ReadAsStringAsync();

				if (res.IsSuccessStatusCode)
				{
					using var doc = JsonDocument.Parse(jsonStr);
					var root = doc.RootElement;
					if (root.TryGetProperty("success", out var okProp) && okProp.GetBoolean())
					{
						var fiscalInfo = ParseFiscalTicketInfo(root);
						SaveLocalFiscalTicketInfo(sale.GlobalId, fiscalInfo);
						string caeTexto = $"\nCAE: {fiscalInfo.CAE}\nVto CAE: {fiscalInfo.CAEExpiration}\n[Comprobante Autorizado ARCA]";

						// Recargar venta actualizada (por si cambió el cliente)
						using (LocalDbContext dbReload = new LocalDbContext())
						{
							sale = dbReload.Sales.Include(s => s.Items).Include(s => s.Payments).FirstOrDefault(s => s.Id == localSaleId) ?? sale;
						}
						string ticketText = GenerateTicketText(sale, caeTexto, fiscalInfo);
						PrintTicket(ticketText, configuredPrinter, 1, fiscalInfo.QrUrl, true);
						UpdatePendingArcaBadge();
						MessageBox.Show($"Factura autorizada e impresa con éxito:\n{fiscalInfo.InvoiceType} N° {fiscalInfo.VoucherNumber}\nCAE: {fiscalInfo.CAE}", "ARCA Autorizado", MessageBoxButtons.OK, MessageBoxIcon.Information);
						return;
					}
					else
					{
						string errMsg = root.TryGetProperty("message", out var mProp) ? (mProp.GetString() ?? "Error desconocido.") : "Error desconocido.";
						var ans = MessageBox.Show(
							$"ARCA rechazó el comprobante:\n{errMsg}\n\n¿Desea editar/asignar el cliente (DNI, CUIT o Condición IVA) y reintentar ahora?",
							"Error al Facturar en ARCA",
							MessageBoxButtons.YesNo,
							MessageBoxIcon.Warning);

						if (ans == DialogResult.Yes)
						{
							Customer? currentCust = null;
							if (sale.CustomerId.HasValue && sale.CustomerId.Value > 0)
							{
								using var cdb = new LocalDbContext();
								currentCust = cdb.Customers.FirstOrDefault(c => c.Id == sale.CustomerId.Value);
							}
							var editedCust = await CreateNewCustomerDialog(currentCust);
							if (editedCust != null)
							{
								using var dbFix = new LocalDbContext();
								var sFix = dbFix.Sales.FirstOrDefault(s => s.Id == localSaleId);
								if (sFix != null)
								{
									sFix.CustomerId = editedCust.Id;
									sFix.RequestElectronicInvoice = true;
									sFix.IsSynced = false;
									await dbFix.SaveChangesAsync();
									sale.CustomerId = editedCust.Id;
								}
								keepTrying = true;
							}
						}
						return;
					}
				}
				else
				{
					MessageBox.Show($"No se pudo comunicar con el servidor para facturar (HTTP {(int)res.StatusCode}).", "Error de Conexión", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				}
			}
		}
		catch (Exception ex)
		{
			MessageBox.Show("Error al reintentar factura ARCA: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
	}

	public async Task CancelSaleAndEmitCreditNoteAsync(int localSaleId)
	{
		try
		{
			Sale? sale;
			string configuredPrinter = "";
			using (LocalDbContext db = new LocalDbContext())
			{
				sale = db.Sales
					.Include(s => s.Items)
					.Include(s => s.Payments)
					.FirstOrDefault(s => s.Id == localSaleId);
				var pSetting = db.SystemSettings.FirstOrDefault(s => s.Key == "TicketPrinter");
				if (pSetting != null) configuredPrinter = pSetting.Value;
			}

			if (sale == null || sale.IsCancelled)
			{
				MessageBox.Show("Esta venta ya está anulada o no existe.", "Atención", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			var fiscalInfo = LoadLocalFiscalTicketInfo(sale.GlobalId);
			bool hasArcaInvoice = (fiscalInfo != null && !string.IsNullOrWhiteSpace(fiscalInfo.CAE)) || sale.RequestElectronicInvoice;
			string voucherLabel = (fiscalInfo != null && !string.IsNullOrWhiteSpace(fiscalInfo.VoucherNumber))
				? $"{fiscalInfo.InvoiceType} {fiscalInfo.VoucherNumber}"
				: $"{_posNumber:D5}-{sale.Id:D8}";

			string confirmMsg = hasArcaInvoice
				? $"¿Estás seguro de que deseas anular el comprobante {voucherLabel} por {sale.TotalAmount:C2}?\n\nEsta venta tiene Factura ARCA: se emitirá automáticamente una NOTA DE CRÉDITO electrónica ante ARCA y se imprimirá el ticket.\nEsta acción es irreversible y se descontará del cierre de caja actual."
				: $"¿Estás seguro de que deseas anular el comprobante {voucherLabel} por {sale.TotalAmount:C2}?\n\nEsta acción es irreversible y se descontará del cierre de caja actual.";

			if (MessageBox.Show(confirmMsg, "Confirmar Anulación", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
			{
				return;
			}

			using (LocalDbContext dbCancel = new LocalDbContext())
			{
				var sCancel = dbCancel.Sales.FirstOrDefault(s => s.Id == localSaleId);
				if (sCancel == null) return;
				sCancel.IsCancelled = true;
				sCancel.CancellationDate = DateTime.Now;
				sCancel.IsSynced = false;
				await dbCancel.SaveChangesAsync();
			}

			UpdatePendingArcaBadge();

			if (hasArcaInvoice)
			{
				try
				{
					await _syncWorker.PerformSyncAsync();
					using var httpClient = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(25) };
					var res = await httpClient.PostAsync(AppConfig.ServerUrl + "/api/invoice/credit-note/" + sale.GlobalId, null);
					if (res.IsSuccessStatusCode)
					{
						var jsonStr = await res.Content.ReadAsStringAsync();
						using var doc = JsonDocument.Parse(jsonStr);
						var root = doc.RootElement;
						if (root.TryGetProperty("success", out var okProp) && okProp.GetBoolean())
						{
							var ncInfo = ParseFiscalTicketInfo(root);
							if (!string.IsNullOrWhiteSpace(ncInfo.CAE))
							{
								SaveLocalCreditNoteInfo(sale.GlobalId, ncInfo);
								string caeTexto = $"\nCAE: {ncInfo.CAE}\nVto CAE: {ncInfo.CAEExpiration}\n[Nota de Credito Autorizada ARCA]";
								string ncTicket = GenerateTicketText(sale, caeTexto, ncInfo);
								PrintTicket(ncTicket, configuredPrinter, 1, ncInfo.QrUrl, true);
								MessageBox.Show($"Venta anulada y Nota de Crédito emitida e impresa:\n{ncInfo.InvoiceType} N° {ncInfo.VoucherNumber}\nCAE: {ncInfo.CAE}", "Nota de Crédito ARCA", MessageBoxButtons.OK, MessageBoxIcon.Information);
								return;
							}
						}
						else
						{
							string errMsg = root.TryGetProperty("message", out var mProp) ? (mProp.GetString() ?? "") : "";
							MessageBox.Show($"Venta anulada localmente, pero ARCA no pudo emitir la Nota de Crédito ahora:\n{errMsg}\n\nEl servidor reintentará automáticamente o puede emitirla desde Gestión Web.", "Nota de Crédito Pendiente", MessageBoxButtons.OK, MessageBoxIcon.Warning);
							return;
						}
					}
				}
				catch
				{
					MessageBox.Show("Venta anulada localmente.\nNo hubo conexión con el servidor: la Nota de Crédito se emitirá automáticamente ante ARCA al restablecerse la conexión.", "Anulación Offline", MessageBoxButtons.OK, MessageBoxIcon.Information);
					return;
				}
			}

			MessageBox.Show("Venta anulada correctamente.", "Éxito", MessageBoxButtons.OK, MessageBoxIcon.Information);
		}
		catch (Exception ex)
		{
			MessageBox.Show("Error al anular venta: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
	}

	public async Task ReprintSaleFromHistory(int localSaleId)
	{
		try
		{
			Sale? sale;
			string configuredPrinter = "";
			using (LocalDbContext db = new LocalDbContext())
			{
				sale = db.Sales
					.Include(s => s.Items)
					.Include(s => s.Payments)
					.FirstOrDefault(s => s.Id == localSaleId);
				var pSetting = db.SystemSettings.FirstOrDefault(s => s.Key == "TicketPrinter");
				if (pSetting != null) configuredPrinter = pSetting.Value;
			}

			if (sale == null)
			{
				MessageBox.Show("No se encontró la venta seleccionada.", "Aviso", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				return;
			}

			FiscalTicketInfo? fiscalInfo = LoadLocalFiscalTicketInfo(sale.GlobalId);

			// Si está anulada y posee Nota de Crédito en caché, ofrecer reimprimir la NC o la Factura original
			if (sale.IsCancelled)
			{
				var ncInfo = LoadLocalCreditNoteInfo(sale.GlobalId);
				if (ncInfo != null && !string.IsNullOrWhiteSpace(ncInfo.CAE))
				{
					var ans = MessageBox.Show("Esta venta está anulada y posee Nota de Crédito ARCA.\n\n¿Reimprimir la NOTA DE CRÉDITO? (Sí = Nota de Crédito / No = Comprobante original)", "Reimprimir", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
					if (ans == DialogResult.Cancel) return;
					if (ans == DialogResult.Yes)
					{
						string ncCaeText = $"\nCAE: {ncInfo.CAE}\nVto CAE: {ncInfo.CAEExpiration}\n[Nota de Credito Autorizada ARCA]\n*** COPIA / REIMPRESION ***";
						string ncText = GenerateTicketText(sale, ncCaeText, ncInfo);
						PrintTicket(ncText, configuredPrinter, 1, ncInfo.QrUrl, true);
						ShowAutoCloseMessage("Nota de Crédito enviada a impresora.", "Reimpresión", 1200);
						return;
					}
				}
			}

			// Si era factura ARCA pero se autorizó después (ej. por worker tras volver internet), intentar recuperar datos del servidor
			if (fiscalInfo == null && sale.RequestElectronicInvoice)
			{
				try
				{
					using var httpClient = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
					var res = await httpClient.PostAsync(AppConfig.ServerUrl + "/api/invoice/quick/" + sale.GlobalId, null);
					if (res.IsSuccessStatusCode)
					{
						var jsonStr = await res.Content.ReadAsStringAsync();
						using var doc = System.Text.Json.JsonDocument.Parse(jsonStr);
						var root = doc.RootElement;
						if (root.TryGetProperty("success", out var okProp) && okProp.GetBoolean())
						{
							fiscalInfo = ParseFiscalTicketInfo(root);
							SaveLocalFiscalTicketInfo(sale.GlobalId, fiscalInfo);
						}
					}
				}
				catch { }
			}

			string caeTexto = fiscalInfo != null && !string.IsNullOrWhiteSpace(fiscalInfo.CAE)
				? $"\nCAE: {fiscalInfo.CAE}\nVto CAE: {fiscalInfo.CAEExpiration}\n[Comprobante Autorizado ARCA]\n*** COPIA / REIMPRESION ***"
				: "\n*** COPIA / REIMPRESION ***";

			string ticketText = GenerateTicketText(sale, caeTexto, fiscalInfo);
			bool isFiscalTicket = fiscalInfo != null && !string.IsNullOrWhiteSpace(fiscalInfo.VoucherNumber);
			PrintTicket(ticketText, configuredPrinter, 1, fiscalInfo?.QrUrl, isFiscalTicket);
			ShowAutoCloseMessage("Comprobante enviado a impresora.", "Reimpresión", 1200);
		}
		catch (Exception ex)
		{
			MessageBox.Show("Error al reimprimir: " + ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
		}
	}

	private sealed class FiscalVatDetail
	{
		public int AfipId { get; set; }
		public decimal Rate { get; set; }
		public decimal BaseImp { get; set; }
		public decimal Importe { get; set; }
	}

	private sealed class FiscalTicketInfo
	{
		public string CAE { get; set; } = "";
		public string CAEExpiration { get; set; } = "";
		public string IssueDate { get; set; } = "";
		public string VoucherNumber { get; set; } = "";
		public string InvoiceType { get; set; } = "";
		public int InvoiceTypeCode { get; set; }
		public string CustomerTaxCondition { get; set; } = "Consumidor Final";
		public int CondicionIVAReceptorId { get; set; } = 5;
		public int DocTypeCode { get; set; } = 99;
		public string DocNumber { get; set; } = "";
		public decimal NetAmount { get; set; }
		public decimal VatAmount { get; set; }
		public decimal ExemptAmount { get; set; }
		public List<FiscalVatDetail> VatDetails { get; set; } = new();
		public string AssociatedVoucher { get; set; } = "";
		public string QrUrl { get; set; } = "";
	}

	private string GenerateTicketText(Sale sale, string caeTextoAdicional = "", FiscalTicketInfo? fiscalInfo = null)
	{
		const int ticketWidth = 33;
		string sepDouble = new string('=', ticketWidth);
		string sepSingle = new string('-', ticketWidth);
		bool isFiscal = fiscalInfo != null && !string.IsNullOrWhiteSpace(fiscalInfo.VoucherNumber);

		System.Text.StringBuilder sb = new System.Text.StringBuilder();
		using LocalDbContext db = new LocalDbContext();
		var settingsDict = db.SystemSettings.ToDictionary(s => s.Key, s => s.Value);
		string GetSetting(string key) => settingsDict.TryGetValue(key, out var val) ? (val ?? "").Trim() : "";

		string fantasyName = GetSetting("CompanyFantasyName");
		string companyName = GetSetting("CompanyName");
		string companyCuit = GetSetting("CompanyCuit");
		string companyAddress = GetSetting("CompanyAddress");
		string companyPhone = GetSetting("CompanyPhone");
		string companyEmail = GetSetting("CompanyEmail");
		string companyTaxCond = GetSetting("CompanyTaxCondition");
		string companyIIBB = GetSetting("CompanyIIBB");
		string companyStart = GetSetting("CompanyStartOfActivities");

		if (isFiscal)
		{
			// Cabecera fiscal ARCA: datos del local a la izquierda (el logo se imprime a la derecha)
			if (!string.IsNullOrWhiteSpace(fantasyName))
			{
				sb.AppendLine(fantasyName.ToUpper());
			}
			if (!string.IsNullOrWhiteSpace(companyName) && !string.Equals(companyName, fantasyName, StringComparison.OrdinalIgnoreCase))
			{
				sb.AppendLine(companyName.ToUpper());
			}
			if (!string.IsNullOrWhiteSpace(companyAddress))
				sb.AppendLine(companyAddress);
			if (!string.IsNullOrWhiteSpace(companyPhone))
				sb.AppendLine($"Tel: {companyPhone}");
			if (!string.IsNullOrWhiteSpace(companyEmail))
				sb.AppendLine(companyEmail);
			if (!string.IsNullOrWhiteSpace(companyCuit))
				sb.AppendLine($"CUIT: {companyCuit}");
			if (!string.IsNullOrWhiteSpace(companyTaxCond))
				sb.AppendLine($"IVA: {companyTaxCond}");
			if (!string.IsNullOrWhiteSpace(companyIIBB))
				sb.AppendLine($"IIBB: {companyIIBB}");
			if (!string.IsNullOrWhiteSpace(companyStart))
			{
				string formattedStart = DateTime.TryParse(companyStart, out DateTime startDt)
					? startDt.ToString("dd/MM/yyyy")
					: companyStart;
				sb.AppendLine($"Inicio Act.: {formattedStart}");
			}
			sb.AppendLine(sepSingle);
		}
		else
		{
			if (!string.IsNullOrWhiteSpace(fantasyName))
			{
				sb.AppendLine(CenterTicketText(fantasyName.ToUpper(), ticketWidth));
			}
			if (!string.IsNullOrWhiteSpace(companyName) && !string.Equals(companyName, fantasyName, StringComparison.OrdinalIgnoreCase))
			{
				sb.AppendLine(CenterTicketText(companyName.ToUpper(), ticketWidth));
			}
		}

		string docTitle;
		if (isFiscal)
		{
			string baseTitle = string.IsNullOrWhiteSpace(fiscalInfo!.InvoiceType) ? "FACTURA ELECTRONICA" : fiscalInfo.InvoiceType.ToUpper();
			docTitle = fiscalInfo.InvoiceTypeCode > 0 ? $"{baseTitle} (Cod. {fiscalInfo.InvoiceTypeCode:D3})" : baseTitle;
		}
		else
		{
			docTitle = "TICKET DE VENTA";
		}
		sb.AppendLine(CenterTicketText(docTitle, ticketWidth));
		sb.AppendLine(sepDouble);
		string displayDate = (isFiscal && !string.IsNullOrWhiteSpace(fiscalInfo!.IssueDate))
			? fiscalInfo.IssueDate
			: sale.Date.ToString("dd/MM/yyyy HH:mm");
		sb.AppendLine($"Fecha:   {displayDate}");
		if (isFiscal)
		{
			sb.AppendLine($"Comp.:   {fiscalInfo!.VoucherNumber}");
			if (!string.IsNullOrWhiteSpace(fiscalInfo.AssociatedVoucher))
			{
				sb.AppendLine($"C.Asoc.: {fiscalInfo.AssociatedVoucher}");
			}
		}
		else
		{
			sb.AppendLine($"Ticket:  {_posNumber:D5}-{sale.Id:D8}");
		}

		string cajeroName = "Cajero";
		if (!string.IsNullOrEmpty(Text) && Text.Contains("Cajero: "))
		{
			int num = Text.IndexOf("Cajero: ") + 8;
			int num2 = Text.IndexOf(" -", num);
			if (num2 > num) cajeroName = Text.Substring(num, num2 - num);
		}
		sb.AppendLine($"Cajero:  {cajeroName}");

		string customerName = "Consumidor Final";
		string customerDocLine = "";
		if (sale.CustomerId.HasValue)
		{
			var cust = db.Customers.FirstOrDefault(c => c.Id == sale.CustomerId.Value);
			if (cust != null)
			{
				if (!string.IsNullOrWhiteSpace(cust.Name)) customerName = cust.Name;
				if (!string.IsNullOrWhiteSpace(cust.Cuit)) customerDocLine = $"CUIT:    {cust.Cuit}";
				else if (!string.IsNullOrWhiteSpace(cust.Dni)) customerDocLine = $"DNI:     {cust.Dni}";
			}
		}
		sb.AppendLine(FormatTicketLine("Cliente:", customerName, ticketWidth));
		if (isFiscal)
		{
			string recIva = !string.IsNullOrWhiteSpace(fiscalInfo!.CustomerTaxCondition) ? fiscalInfo.CustomerTaxCondition : "Consumidor Final";
			sb.AppendLine(FormatTicketLine("IVA:", recIva, ticketWidth));
			if (!string.IsNullOrWhiteSpace(fiscalInfo.DocNumber) && fiscalInfo.DocNumber != "0")
			{
				string docLabel = fiscalInfo.DocTypeCode == 80 ? "CUIT:" : (fiscalInfo.DocTypeCode == 96 ? "DNI:" : "Doc.:");
				sb.AppendLine(FormatTicketLine(docLabel, fiscalInfo.DocNumber, ticketWidth));
			}
			else if (!string.IsNullOrWhiteSpace(customerDocLine))
			{
				sb.AppendLine(customerDocLine);
			}
		}
		sb.AppendLine(sepSingle);
		sb.AppendLine(FormatTicketLine("Cant Descripcion", "Importe", ticketWidth));
		sb.AppendLine(sepSingle);

		foreach (SaleItem item in sale.Items)
		{
			Product p = db.Products.FirstOrDefault(x => x.Id == item.ProductId);
			string prodName = !string.IsNullOrWhiteSpace(item.CustomName)
				? item.CustomName
				: ((p != null) ? p.Name : "Producto");

			string qtyStr = item.Quantity % 1 == 0 ? item.Quantity.ToString("0") : item.Quantity.ToString("0.###");
			decimal lineGross = item.Quantity * item.UnitPrice;
			string priceStr = $"${lineGross:N2}";

			sb.AppendLine(FormatTicketLine($"{qtyStr} {prodName}", priceStr, ticketWidth));
			if (item.Quantity != 1m)
			{
				sb.AppendLine($"   ({qtyStr} x ${item.UnitPrice:N2})");
			}
		}

		sb.AppendLine(sepSingle);
		decimal promoDiscount = Math.Max(0m, sale.DiscountAmount - sale.PaymentDiscountAmount);
		if (promoDiscount > 0m || sale.PaymentDiscountAmount > 0m)
		{
			sb.AppendLine(FormatTicketLine("SUBTOTAL:", $"${sale.SubTotal:N2}", ticketWidth));
			if (promoDiscount > 0m)
			{
				sb.AppendLine(FormatTicketLine("DESCUENTO:", $"-${promoDiscount:N2}", ticketWidth));
			}
			if (sale.PaymentDiscountAmount > 0m)
			{
				sb.AppendLine(FormatTicketLine("DESC. PAGO:", $"-${sale.PaymentDiscountAmount:N2}", ticketWidth));
			}
		}
		bool isTypeA = isFiscal && (fiscalInfo!.InvoiceTypeCode == 1 || fiscalInfo.InvoiceTypeCode == 3);
		bool isTypeB = isFiscal && (fiscalInfo!.InvoiceTypeCode == 6 || fiscalInfo.InvoiceTypeCode == 8);
		if (isTypeA)
		{
			// Factura A / NC A: discriminación obligatoria de Neto e IVA por alícuota
			sb.AppendLine(FormatTicketLine("SUBTOTAL NETO:", $"${fiscalInfo!.NetAmount:N2}", ticketWidth));
			if (fiscalInfo.ExemptAmount > 0m)
			{
				sb.AppendLine(FormatTicketLine("EXENTO:", $"${fiscalInfo.ExemptAmount:N2}", ticketWidth));
			}
			if (fiscalInfo.VatDetails != null && fiscalInfo.VatDetails.Count > 0)
			{
				foreach (var vd in fiscalInfo.VatDetails.OrderByDescending(v => v.Rate))
				{
					string rateLabel = vd.Rate % 1 == 0 ? vd.Rate.ToString("0") : vd.Rate.ToString("0.##");
					sb.AppendLine(FormatTicketLine($"IVA {rateLabel}%:", $"${vd.Importe:N2}", ticketWidth));
				}
			}
			else
			{
				sb.AppendLine(FormatTicketLine("IVA:", $"${fiscalInfo.VatAmount:N2}", ticketWidth));
			}
		}
		sb.AppendLine(FormatTicketLine("TOTAL DE COMPRA:", $"${sale.TotalAmount:N2}", ticketWidth));
		if (isTypeA && fiscalInfo!.CondicionIVAReceptorId == 6)
		{
			// Ley 27.618 / RG 5003 - Factura A emitida a Responsable Monotributo
			sb.AppendLine(sepSingle);
			sb.AppendLine("El credito fiscal discriminado");
			sb.AppendLine("en el presente comprobante solo");
			sb.AppendLine("podra ser computado a efectos");
			sb.AppendLine("del Reg. de Sostenimiento e");
			sb.AppendLine("Inclusion Fiscal (Ley 27.618).");
		}
		if (isTypeB && fiscalInfo!.VatAmount > 0m)
		{
			// RG 5614 - Régimen de Transparencia Fiscal al Consumidor (Ley 27.743)
			sb.AppendLine(sepSingle);
			sb.AppendLine(CenterTicketText("Reg. Transparencia Fiscal", ticketWidth));
			sb.AppendLine(CenterTicketText("(Ley 27.743)", ticketWidth));
			sb.AppendLine(FormatTicketLine("IVA Contenido:", $"${fiscalInfo.VatAmount:N2}", ticketWidth));
		}
		sb.AppendLine(sepSingle);

		sb.AppendLine("Pagos:");
		decimal totalTendered = 0m;
		bool hasCashPayment = false;
		foreach (var payment in sale.Payments)
		{
			var pm = db.PaymentMethods.FirstOrDefault(p => p.Id == payment.PaymentMethodId);
			string pName = pm != null ? pm.Name : "Desconocido";
			if (pName.Trim().Equals("Efectivo", StringComparison.OrdinalIgnoreCase))
			{
				hasCashPayment = true;
			}
			decimal paidAmount = payment.Amount;
			if (!string.IsNullOrWhiteSpace(payment.TransactionReference) &&
				decimal.TryParse(payment.TransactionReference, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal refAmount) &&
				refAmount > 0m)
			{
				paidAmount = refAmount;
			}
			totalTendered += paidAmount;
			sb.AppendLine(FormatTicketLine($" - {pName}:", $"${paidAmount:N2}", ticketWidth));
		}

		decimal vuelto = Math.Max(0m, totalTendered - sale.TotalAmount);
		if (hasCashPayment || vuelto > 0m)
		{
			sb.AppendLine(FormatTicketLine("SU VUELTO:", $"${vuelto:N2}", ticketWidth));
		}

		if (!string.IsNullOrWhiteSpace(caeTextoAdicional))
		{
			sb.AppendLine(sepSingle);
			sb.AppendLine(caeTextoAdicional.Trim());
		}

		sb.AppendLine(sepDouble);
		sb.AppendLine(CenterTicketText("GRACIAS POR SU COMPRA", ticketWidth));
		sb.AppendLine("\n\n\n\n\n");
		return sb.ToString();
	}

	private (string Document, string Name)? PromptConsumerFinalDocument(decimal saleTotal, decimal threshold)
	{
		using var dlg = new Form
		{
			Text = "Identificación Requerida por ARCA",
			Size = new Size(430, 260),
			StartPosition = FormStartPosition.CenterParent,
			FormBorderStyle = FormBorderStyle.FixedDialog,
			MaximizeBox = false,
			MinimizeBox = false,
			BackColor = Color.FromArgb(24, 24, 34),
			ForeColor = Color.White
		};

		var lblInfo = new Label
		{
			Text = $"El total (${saleTotal:N2}) supera el tope de ARCA (${threshold:N2}) para Consumidor Final sin identificar.\nIngrese DNI o CUIT del comprador:",
			Location = new Point(16, 14),
			Size = new Size(382, 54),
			Font = new Font("Segoe UI", 9.5f)
		};

		var lblDoc = new Label { Text = "DNI / CUIT (solo números):", Location = new Point(16, 76), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
		var txtDoc = new TextBox { Location = new Point(16, 98), Width = 380, Font = new Font("Segoe UI", 11f) };

		var lblName = new Label { Text = "Nombre y Apellido (opcional):", Location = new Point(16, 134), AutoSize = true, Font = new Font("Segoe UI", 9.5f) };
		var txtName = new TextBox { Location = new Point(16, 156), Width = 380, Font = new Font("Segoe UI", 10f), Text = "Consumidor Final" };

		var btnOk = new Button
		{
			Text = "Confirmar",
			Location = new Point(210, 192),
			Size = new Size(90, 32),
			BackColor = Color.FromArgb(34, 197, 94),
			ForeColor = Color.White,
			FlatStyle = FlatStyle.Flat
		};
		var btnCancel = new Button
		{
			Text = "Cancelar",
			DialogResult = DialogResult.Cancel,
			Location = new Point(306, 192),
			Size = new Size(90, 32),
			BackColor = Color.FromArgb(71, 85, 105),
			ForeColor = Color.White,
			FlatStyle = FlatStyle.Flat
		};

		string resultDoc = "";
		btnOk.Click += (s, ev) =>
		{
			string digits = new string(txtDoc.Text.Where(char.IsDigit).ToArray());
			if (digits.Length < 7 || digits.Length > 11)
			{
				MessageBox.Show("Ingrese un DNI (7-8 dígitos) o CUIT (11 dígitos) válido.", "Dato inválido", MessageBoxButtons.OK, MessageBoxIcon.Warning);
				txtDoc.Focus();
				return;
			}
			resultDoc = digits;
			dlg.DialogResult = DialogResult.OK;
			dlg.Close();
		};

		dlg.AcceptButton = btnOk;
		dlg.CancelButton = btnCancel;
		dlg.Controls.AddRange(new Control[] { lblInfo, lblDoc, txtDoc, lblName, txtName, btnOk, btnCancel });
		dlg.Shown += (s, ev) => txtDoc.Focus();

		return dlg.ShowDialog(this) == DialogResult.OK ? (resultDoc, txtName.Text) : null;
	}

	protected override void OnFormClosing(FormClosingEventArgs e)
	{
		_syncWorker.Stop();
		base.OnFormClosing(e);
	}
}



















