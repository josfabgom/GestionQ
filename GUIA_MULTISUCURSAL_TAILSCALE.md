# Guía de Puesta en Marcha Multi-Sucursal (Tailscale + GestionQ)

Esta guía resume los pasos exactos para dar de alta nuevas sucursales, configurar sus precios/stock y conectar las Cajas POS remotas hacia Casa Central vía **Tailscale** sin abrir puertos en el router.

---

## 1. Crear la Sucursal en Gestión Web (Casa Central)
1. Ingresá a **GestionQ Web** con usuario `Admin`.
2. En el menú lateral hacé clic en **Sucursales** → **Nueva Sucursal**.
3. Completá:
   * **Código único** (ej: `SUC-02`), **Nombre** (ej: `Sucursal Centro`), **Color** (para distinguirla rápido en todo el sistema) y **Domicilio / Teléfono** (estos datos salen en los tickets y facturas de ese local).
   * **Inicialización de Lista de Precios:** elegí si copiás los precios de `Casa Central` (con o sin ajuste `%`) o arrancás en `$0`. El stock inicial arranca en `0`.
4. Creá o vinculá el **Punto de Venta** de esa sucursal en **Ajustes Generales → Puntos de Venta**:
   * Asignalo a la nueva **Sucursal**.
   * Cargá el **Nro. de Punto de Venta AFIP** habilitado para ese domicilio (mismo CUIT de la empresa).
   * Cargá en **Identificador de Caja** el nombre exacto de la PC Windows de esa sucursal (ej: `CAJA-SUC02-01`).

---

## 2. Administrar Precios y Stock por Sucursal desde un Solo Lugar
* **Selector Global de Sucursal (Menú Lateral):**
  * Elegí **Todas (Vista Global)** para ver el comparativo de ventas, stock total desglosado por local y Caja Central consolidada.
  * Elegí una **Sucursal puntual** para operar sobre ese local (Stock, Ventas, Compras, Etiquetas, Caja Central, Tablero POS).
* **Listas de Precios por Sucursal (`Gestión de Precios`):**
  * Elegí la sucursal en el filtro superior para modificar precios individuales o masivos (por rubro / porcentaje) para una sucursal puntual o varias a la vez.
  * Usá **Comparar entre Sucursales** para editar el precio de cualquier producto en todas las sucursales en una misma pantalla.
* **Transferencias de Stock (`Transferencias`):**
  * Creá un envío desde `Casa Central` hacia `Sucursal 2`, imprimí el **Remito Interno PDF**, y al llegar la mercadería confirmá la recepción para sumar el stock en destino.

---

## 3. Conectar la Caja POS Remota vía Tailscale
1. **En la PC Servidor (Casa Central):**
   * Instalá [Tailscale](https://tailscale.com/download/windows) e iniciá sesión con tu cuenta.
   * En el panel web de Tailscale (`admin.tailscale.com`), buscá la PC servidor → menú `...` → **Disable key expiry** (para que nunca se desconecte por vencimiento de llave).
   * Anotá la IP fija de Tailscale del servidor (formato `100.x.y.z`).
   * Abrí el puerto `5144` en el Firewall de Windows (PowerShell como Administrador):
     ```powershell
     New-NetFirewallRule -DisplayName "GestionQ Web 5144 (Tailscale/LAN)" -Direction Inbound -Protocol TCP -LocalPort 5144 -Action Allow
     ```
2. **En la PC de la Caja POS (Sucursal Remota):**
   * Asegurate de que el nombre de equipo de Windows sea único (ej: `CAJA-SUC02-01`).
   * Instalá **Tailscale** e iniciá sesión con la **misma cuenta** (y desactivá *key expiry* si querés conexión permanente).
   * Verificá que responde el servidor abriendo `http://100.x.y.z:5144` en el navegador de esa PC.
   * En la configuración de `GestionQ.CajaPOS` (archivo `%LOCALAPPDATA%\GestionQ\server.txt`), poné:
     ```text
     http://100.x.y.z:5144
     ```
   * Al abrir `GestionQ.CajaPOS`, la caja sincronizará automáticamente **los precios, el stock, los usuarios habilitados y el domicilio de SU sucursal**. En la barra superior verás `[SUC-02 - Sucursal Centro]` y, si alguna vez se corta internet, la caja sigue vendiendo offline mostrando las ventas pendientes hasta que vuelva la conexión.

---

## 4. Respaldo Diario Recomendado de SQL Server (Casa Central)
Ejecutá en Casa Central una tarea programada diaria con PowerShell para resguardar la base unificada de todas las sucursales:
```powershell
$fecha = Get-Date -Format "yyyyMMdd_HHmm"
$destino = "C:\BackupsGestionQ\gestionq_$fecha.bak"
New-Item -ItemType Directory -Force -Path "C:\BackupsGestionQ" | Out-Null
sqlcmd -S "localhost\SQLEXPRESS" -E -Q "BACKUP DATABASE [gestionq] TO DISK = N'$destino' WITH NOFORMAT, INIT, COMPRESSION, STATS = 10"
```
*(Sugerencia: sincronizá la carpeta `C:\BackupsGestionQ` con Google Drive o OneDrive para tener copia fuera del local).*
