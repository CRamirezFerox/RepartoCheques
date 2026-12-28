// =====================================================================================
//  REPARTO DE CHEQUES - Add-on para SAP Business One 10 (HANA)
//
//  Qué hace: en una Cobranza, reparte los cheques cargados en "Medios de pago" entre las
//  facturas seleccionadas y completa los campos "Nro. Cheque N" y "Monto Cheque N".
//
//  Flujo:
//    1. El usuario marca las facturas y carga los cheques y demás medios en Medios de pago.
//    2. Al dar OK, el add-on lee los importes y los guarda en memoria (no escribe nada).
//    3. Al presionar "Repartir cheques", calcula el reparto y completa la grilla.
//    4. Al presionar "Crear", controla el reparto y bloquea el pago si no está completo.
//
//  Orden del reparto: el efectivo, las transferencias y las tarjetas cubren primero las
//  facturas con más días de atraso. Los cheques cubren el resto, del que vence primero al
//  último, siguiendo también los días de atraso.
//
//  Se reparten todos los cheques, al día y diferidos, sin importar la cuenta de mayor.
//
//  Archivos:
//    Program.cs   - inicio del programa y comunicación con las ventanas de SAP
//    Reparto.cs   - cálculo del reparto y conversión de importes (no depende de SAP)
//    SesionSap.cs - control de copia única y cierre junto con SAP
//
//  El add-on no se conecta a la base de datos: usa la UI API sobre el SAP que está abierto.
//  El mismo control está también en HANA (VALIDAR_REPARTO_CHEQUES), para que se cumpla
//  aunque el add-on no esté ejecutándose.
//  Los datos se guardan recién cuando el usuario presiona "Crear" en la cobranza.
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SAPbouiCOM;   // UI API de SAP: permite leer y modificar las ventanas del cliente

namespace RepartoCheques
{
    /// <summary>Punto de entrada: conecta con SAP y deja el add-on escuchando.</summary>
    internal static class Program
    {
        // STAThread es obligatorio: la UI API de SAP es un componente COM que lo exige.
        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                // Cuando SAP inicia el add-on ya instalado, envía su cadena de conexión como
                // primer argumento. Al ejecutar desde Visual Studio no hay argumentos y se usa
                // la cadena estándar de desarrollo de SAP. Ninguna contiene datos de la base.
                string cadena = args.Length > 0
                    ? args[0]
                    : "0030002C0030002C00530041005000420044005F00440061007400650076002C0050004C006F006D0056004900490056";

                // Conexión con el cliente de SAP que está abierto.
                var gui = new SboGuiApi();
                gui.Connect(cadena);
                SAPbouiCOM.Application sap = gui.GetApplication(-1);   // -1 = la aplicación conectada

                using (var sesion = new SesionSap(gui, sap))
                {
                    // Si ya hay otra copia trabajando con este SAP, avisa y termina.
                    if (!sesion.Reservar())
                    {
                        sap.StatusBar.SetText("Reparto de cheques ya está en ejecución.",
                            BoMessageTime.bmt_Short, BoStatusBarMessageType.smt_Warning);
                        return;
                    }

                    var addon = new AddOn(sap);
                    addon.Iniciar();
                    sesion.Vigilar();   // se cierra solo si SAP deja de existir

                    // Mantiene vivo el programa, esperando eventos, hasta que se pida salir.
                    System.Windows.Forms.Application.Run();

                    // Evita que .NET libere estos objetos mientras el programa espera eventos.
                    GC.KeepAlive(addon);
                }
                GC.KeepAlive(gui);
            }
            catch (Exception ex)
            {
                // Ejemplo típico: SAP cerrado o sin sesión iniciada.
                System.Windows.Forms.MessageBox.Show(ex.Message, "Reparto de cheques");
            }
        }
    }

    /// <summary>Escucha los eventos de SAP, lee los cheques y escribe el reparto.</summary>
    internal class AddOn
    {
        // ================================ CONFIGURACIÓN ================================

        // true = anota tiempos y errores en RepartoCheques.log (ver CarpetaRegistro).
        private const bool Diagnostico = true;

        // Tipos de ventana de SAP (se ven con Ver > Información del sistema).
        private const string FormCobranza = "170";       // Cobranzas (pagos recibidos)
        private const string FormMediosPago = "146";     // Medios de pago
        private const string FormPagoEfectuado = "426";  // Pagos efectuados a proveedores

        // Separador decimal con el que SAP muestra los importes: "GS 5.000.000,00".
        private const char SeparadorDecimal = ',';

        // Códigos internos de grillas y columnas. Se usan directamente porque buscarlas por
        // título obliga a preguntarle a SAP columna por columna, y eso tarda muchos segundos.
        private const string GrillaFacturas = "20";          // Cobranza > pestaña Contenido
        private const string ColSeleccionado = "10000127";   //   casilla "Seleccionado"
        private const string ColPagoTotal = "24";            //   "Pago total"
        private const string ColDiasAtraso = "350000131";    //   "Días de atraso"
        private const string GrillaCheques = "28";           // Medios de pago > pestaña Cheque
        private const string ColImporteCheque = "7";         //   "Importe"
        private const string ColNumeroCheque = "5";          //   "Número de cheque"
        private const string ColFechaCheque = "1";           //   "Fecha de vencimiento"
        private const string TituloPagado = "Pagado";        // Medios de pago: total de todos los medios

        // Campos de usuario donde se escribe el reparto, en orden: { número, monto }.
        // El primero se llama "U_NroCheque", sin el 1: así está creado en la base.
        // Para admitir más cheques por factura, crear los campos en SAP y sumar líneas acá.
        private static readonly string[][] Pares =
        {
            new[] { "U_NroCheque",  "U_MontoCheque1" },
            new[] { "U_NroCheque2", "U_MontoCheque2" },
            new[] { "U_NroCheque3", "U_MontoCheque3" },
            new[] { "U_NroCheque4", "U_MontoCheque4" },
            new[] { "U_NroCheque5", "U_MontoCheque5" },
            new[] { "U_NroCheque6", "U_MontoCheque6" }
        };

        // ============================== FIN CONFIGURACIÓN ==============================

        // Código de error de SAP para "Matrix - invalid row number" (la fila no existe).
        private const int FilaInvalida = unchecked((int)0xFFFFF043);

        private const string BotonOk = "1";                 // en SAP, OK / Crear siempre es "1"
        private const string BotonCancelar = "2";           // y Cancelar siempre es "2"
        private const string BotonRepartir = "btnRepChq";   // botón que agrega este add-on

        private readonly SAPbouiCOM.Application _app;       // conexión con SAP

        // Código del campo "Pagado" de Medios de pago. Se busca la primera vez por su título
        // y se recuerda, porque recorrer los campos de la ventana es lento.
        private string _campoPagado;

        // Medios de pago confirmados de cada cobranza abierta. La clave es el identificador de la
        // ventana, así dos cobranzas abiertas a la vez no mezclan sus cheques.
        private readonly Dictionary<string, MediosDePago> _medios = new Dictionary<string, MediosDePago>();

        private MediosDePago _leidos;        // cheques leídos al presionar OK, aún sin confirmar
        private string _cobranzaActiva;      // identificador de la última cobranza activa
        private bool _trabajando;            // true mientras se escribe en la grilla

        public AddOn(SAPbouiCOM.Application app) { _app = app; }

        /// <summary>Se suscribe a los eventos de SAP y avisa a qué base quedó conectado.</summary>
        public void Iniciar()
        {
            FiltrarEventos();
            _app.AppEvent += AlEventoAplicacion;    // cierre de SAP, cambio de sociedad
            _app.ItemEvent += AlEventoItem;         // ventanas y botones
            _app.FormDataEvent += AlEventoDatos;    // creación del pago
            Mensaje("Reparto de cheques conectado a " + _app.Company.DatabaseName, BoStatusBarMessageType.smt_Success);
        }

        // ================================== EVENTOS ==================================

        /// <summary>Pide a SAP solo los eventos que se usan; sin esto envía todos y se vuelve lento.</summary>
        private void FiltrarEventos()
        {
            var filtros = new EventFilters();
            Filtrar(filtros, BoEventTypes.et_FORM_LOAD, FormCobranza, FormMediosPago);          // se abre
            Filtrar(filtros, BoEventTypes.et_FORM_UNLOAD, FormCobranza, FormMediosPago);        // se cierra
            Filtrar(filtros, BoEventTypes.et_FORM_ACTIVATE, FormCobranza, FormPagoEfectuado);   // pasa al frente
            Filtrar(filtros, BoEventTypes.et_ITEM_PRESSED, FormCobranza, FormMediosPago);       // se presiona un botón
            Filtrar(filtros, BoEventTypes.et_FORM_DATA_ADD, FormCobranza);                      // se crea el pago
            _app.SetFilter(filtros);
        }

        /// <summary>Agrega un tipo de evento al filtro, limitado a las ventanas indicadas.</summary>
        private static void Filtrar(EventFilters filtros, BoEventTypes evento, params string[] ventanas)
        {
            EventFilter filtro = filtros.Add(evento);
            foreach (string ventana in ventanas) filtro.AddEx(ventana);
        }

        /// <summary>Cierra el add-on cuando SAP se cierra o se cambia de sociedad.</summary>
        private void AlEventoAplicacion(BoAppEventTypes evento)
        {
            // "Terminition" está escrito así en la librería de SAP.
            if (evento == BoAppEventTypes.aet_ShutDown ||
                evento == BoAppEventTypes.aet_CompanyChanged ||
                evento == BoAppEventTypes.aet_ServerTerminition)
                SesionSap.Cerrar();
        }

        /// <summary>Recibe los eventos de ventanas y los deriva según el tipo de ventana.</summary>
        private void AlEventoItem(string formUID, ref ItemEvent ev, out bool continuar)
        {
            continuar = true;           // true = SAP sigue su curso; false = cancela la acción
            if (_trabajando) return;    // ignora los eventos que provoca nuestra propia escritura

            try
            {
                string tipo = ev.FormTypeEx;
                if (tipo == FormCobranza) continuar = EventoCobranza(formUID, ev);
                else if (tipo == FormMediosPago) EventoMediosPago(formUID, ev);
                // Medios de pago también se abre desde Pagos efectuados. Al pasar por esa
                // ventana se olvida la cobranza activa, para no asignarle cheques ajenos.
                else if (tipo == FormPagoEfectuado) _cobranzaActiva = null;
            }
            catch (Exception ex)
            {
                // Un error del add-on no interrumpe a SAP: se registra y se avisa.
                // Si falla el control de Crear, igual decide la validación de HANA.
                Registrar("ERROR " + ex);
                Mensaje("Reparto de cheques: " + ex.Message, BoStatusBarMessageType.smt_Error);
            }
        }

        /// <summary>Eventos de la ventana Cobranzas. Devuelve false para cancelar la acción.</summary>
        private bool EventoCobranza(string formUID, ItemEvent ev)
        {
            // SAP avisa dos veces: antes y después de cada acción. Solo en el "antes" se puede
            // cancelar, y se usa únicamente para controlar el botón Crear.
            if (ev.BeforeAction)
                return ev.EventType != BoEventTypes.et_ITEM_PRESSED || ev.ItemUID != BotonOk || PermitirCrear(formUID);

            switch (ev.EventType)
            {
                case BoEventTypes.et_FORM_LOAD:         // se abrió una cobranza
                    AgregarBoton(_app.Forms.Item(formUID));
                    _cobranzaActiva = formUID;
                    break;

                case BoEventTypes.et_FORM_ACTIVATE:     // la cobranza pasó al frente
                    _cobranzaActiva = formUID;
                    // SAP puede activar la cobranza antes de avisar que cerró Medios de pago.
                    ConfirmarCheques();
                    break;

                case BoEventTypes.et_ITEM_PRESSED:      // único lugar donde se inicia el reparto
                    if (ev.ItemUID == BotonRepartir) Repartir(formUID);
                    break;

                case BoEventTypes.et_FORM_UNLOAD:       // se cerró: se olvidan sus datos
                    _medios.Remove(formUID);
                    if (_cobranzaActiva == formUID) _cobranzaActiva = null;
                    break;
            }
            return true;
        }

        /// <summary>Eventos de la ventana Medios de pago: lee los cheques cuando se da OK.</summary>
        private void EventoMediosPago(string formUID, ItemEvent ev)
        {
            switch (ev.EventType)
            {
                case BoEventTypes.et_FORM_LOAD:
                    _leidos = null;     // empieza sin cheques leídos
                    break;

                case BoEventTypes.et_ITEM_PRESSED:
                    if (!ev.BeforeAction)
                    {
                        // SAP rechazó el OK (por ejemplo, falta un dato): esos cheques no valen.
                        if (ev.ItemUID == BotonOk && !ev.ActionSuccess) _leidos = null;
                        break;
                    }
                    if (ev.ItemUID == BotonOk)
                    {
                        // Se lee ANTES de que SAP procese el OK, porque después la ventana ya
                        // no existe y los cheques no se pueden consultar.
                        _leidos = null;
                        try { _leidos = LeerMediosDePago(_app.Forms.Item(formUID)); }
                        catch
                        {
                            // Mejor quedarse sin cheques que repartir con los anteriores.
                            if (_cobranzaActiva != null) _medios.Remove(_cobranzaActiva);
                            throw;      // el error se muestra en AlEventoItem
                        }
                    }
                    else if (ev.ItemUID == BotonCancelar) _leidos = null;   // se mantienen los de antes
                    break;

                case BoEventTypes.et_FORM_UNLOAD:
                    if (ev.BeforeAction) break;
                    ConfirmarCheques();     // la ventana se cerró: los cheques leídos son definitivos
                    break;
            }
        }

        /// <summary>
        /// Guarda los cheques leídos al dar OK en la cobranza que abrió Medios de pago.
        /// No reparte: eso ocurre solo al presionar el botón "Repartir cheques".
        /// </summary>
        private void ConfirmarCheques()
        {
            if (_leidos == null) return;        // no hubo OK, o ya se confirmaron
            if (_cobranzaActiva != null)
            {
                _medios[_cobranzaActiva] = _leidos;
                if (_leidos.Cheques.Count > 0)
                    Mensaje("Cheques leídos: " + _leidos.Cheques.Count + ". Presioná \"Repartir cheques\" para asignarlos.",
                            BoStatusBarMessageType.smt_Warning);
            }
            _leidos = null;
        }

        /// <summary>Al crearse el pago, olvida los cheques para no usarlos en el siguiente.</summary>
        private void AlEventoDatos(ref BusinessObjectInfo info, out bool continuar)
        {
            continuar = true;
            if (info.FormTypeEx == FormCobranza && !info.BeforeAction && info.ActionSuccess &&
                info.EventType == BoEventTypes.et_FORM_DATA_ADD)
                _medios.Remove(info.FormUID);
        }

        // ============================ CONTROL AL CREAR ============================

        /// <summary>
        /// Controla el reparto al presionar Crear. Devuelve false, y SAP no crea el pago,
        /// si los cheques no están repartidos por completo.
        /// </summary>
        private bool PermitirCrear(string formUID)
        {
            Form form = _app.Forms.Item(formUID);
            // El mismo botón también es OK o Buscar: solo interesa cuando está creando.
            if (form.Mode != BoFormMode.fm_ADD_MODE) return true;

            // Sin datos de Medios de pago (el add-on se inició después), decide HANA.
            MediosDePago medios;
            if (!_medios.TryGetValue(formUID, out medios)) return true;

            // En un cobro de tipo Cuenta no se usa la grilla de facturas.
            Item item = form.Items.Item(GrillaFacturas);
            if (!item.Visible) return true;

            Stopwatch reloj = Stopwatch.StartNew();
            List<string> problemas = Reparto.Verificar(LeerFilas((Matrix)item.Specific), medios.Cheques);
            Registrar("Control al crear: " + problemas.Count + " problemas, " + reloj.ElapsedMilliseconds + " ms");
            if (problemas.Count == 0) return true;

            // Muestra los primeros, para que el mensaje entre en la ventana.
            const int Maximo = 5;
            string texto = "No se puede crear el pago: el reparto de cheques no está completo.\n\n" +
                           string.Join("\n", problemas.GetRange(0, Math.Min(Maximo, problemas.Count)));
            if (problemas.Count > Maximo) texto += "\n... y " + (problemas.Count - Maximo) + " más.";
            _app.MessageBox(texto + "\n\nPresioná \"Repartir cheques\" y revisá la grilla.", 1, "OK", "", "");
            return false;
        }

        /// <summary>Lee las filas de facturas con lo que tienen asignado en pantalla.</summary>
        private static List<FilaCobranza> LeerFilas(Matrix grilla)
        {
            var filas = new List<FilaCobranza>();
            int total = grilla.RowCount;
            for (int n = 1; n <= total; n++)
            {
                var fila = new FilaCobranza { Numero = n };
                fila.Seleccionada = ((CheckBox)grilla.GetCellSpecific(ColSeleccionado, n)).Checked;
                if (fila.Seleccionada)
                    fila.PagoTotal = Reparto.LeerImporte(LeerTexto(grilla, ColPagoTotal, n), SeparadorDecimal);
                else if (EstaVacio(LeerTexto(grilla, Pares[0][0], n)))
                    continue;       // sin seleccionar y sin cheques: no aporta nada

                foreach (string[] par in Pares)
                {
                    string numero = LeerTexto(grilla, par[0], n).Trim();
                    decimal monto = Reparto.LeerImporte(LeerTexto(grilla, par[1], n), SeparadorDecimal);
                    if (EstaVacio(numero)) numero = "";
                    if (numero != "" || monto != 0)
                        fila.Asignaciones.Add(new Asignacion { Numero = numero, Monto = monto });
                }
                filas.Add(fila);
            }
            return filas;
        }

        // ============================ LECTURA Y REPARTO ============================

        /// <summary>Lee los cheques y el total de los otros medios (efectivo, transferencia, tarjeta).</summary>
        private MediosDePago LeerMediosDePago(Form form)
        {
            var medios = new MediosDePago { Cheques = LeerCheques(form) };
            decimal totalCheques = 0;
            foreach (Cheque c in medios.Cheques) totalCheques += c.Importe;

            // "Pagado" suma todos los medios: lo que no son cheques es el resto.
            decimal? pagado = LeerPagado(form);
            if (pagado.HasValue && pagado.Value >= totalCheques)
                medios.OtrosMedios = pagado.Value - totalCheques;

            Registrar("Pagado: " + (pagado.HasValue ? pagado.Value.ToString() : "no encontrado") + ", cheques: " + totalCheques +
                      ", otros medios: " + (medios.OtrosMedios.HasValue ? medios.OtrosMedios.Value.ToString() : "sin dato"));
            return medios;
        }

        /// <summary>Lee el campo "Pagado" de Medios de pago. Devuelve null si no lo encuentra.</summary>
        private decimal? LeerPagado(Form form)
        {
            if (_campoPagado == null)
            {
                // Primera vez: busca el título "Pagado" y toma el campo que está a su derecha,
                // en la misma línea.
                int total = form.Items.Count;
                int izquierda = -1, arriba = 0;
                for (int i = 0; i < total && izquierda < 0; i++)
                {
                    Item item = form.Items.Item(i);
                    if (item.Type != BoFormItemTypes.it_STATIC) continue;
                    string titulo = (((StaticText)item.Specific).Caption ?? "").Trim();
                    if (!titulo.Equals(TituloPagado, StringComparison.CurrentCultureIgnoreCase)) continue;
                    izquierda = item.Left;
                    arriba = item.Top;
                }
                if (izquierda < 0) return null;

                int menorDistancia = int.MaxValue;
                for (int i = 0; i < total; i++)
                {
                    Item item = form.Items.Item(i);
                    if (item.Type != BoFormItemTypes.it_EDIT || Math.Abs(item.Top - arriba) > 5) continue;
                    int distancia = item.Left - izquierda;
                    if (distancia <= 0 || distancia >= menorDistancia) continue;
                    menorDistancia = distancia;
                    _campoPagado = item.UniqueID;
                }
                if (_campoPagado == null) return null;
                Registrar("Campo Pagado: " + _campoPagado);
            }
            return Reparto.LeerImporte(((EditText)form.Items.Item(_campoPagado).Specific).String, SeparadorDecimal);
        }

        /// <summary>Lee número, importe y vencimiento de los cheques cargados en Medios de pago.</summary>
        private List<Cheque> LeerCheques(Form form)
        {
            Stopwatch reloj = Stopwatch.StartNew();     // mide el tiempo para el registro
            var grilla = (Matrix)form.Items.Item(GrillaCheques).Specific;
            var lista = new List<Cheque>();
            int filas = grilla.RowCount;

            for (int fila = 1; fila <= filas; fila++)   // en SAP las filas empiezan en 1
            {
                string texto;
                try { texto = LeerTexto(grilla, ColImporteCheque, fila); }
                catch (COMException ex)
                {
                    if (ex.ErrorCode != FilaInvalida) throw;
                    // Al borrar cheques, SAP sigue contando filas que ya no existen.
                    Registrar("Fila de cheque " + fila + " de " + filas + " inexistente, se saltea");
                    continue;
                }

                decimal importe = Reparto.LeerImporte(texto, SeparadorDecimal);
                if (importe > 0)    // ignora la última fila, que SAP propone sin importe
                    lista.Add(new Cheque
                    {
                        Numero = LeerTexto(grilla, ColNumeroCheque, fila).Trim(),
                        Importe = importe,
                        Fecha = Reparto.LeerFecha(LeerTexto(grilla, ColFechaCheque, fila))
                    });
            }

            Registrar("Lectura de " + lista.Count + " cheques: " + reloj.ElapsedMilliseconds + " ms");
            return lista;
        }

        /// <summary>
        /// Reparte los cheques confirmados entre las facturas seleccionadas y completa la grilla.
        /// Siempre empieza de cero: reemplaza lo que hubiera en los campos de cheques.
        /// </summary>
        private void Repartir(string formUID)
        {
            MediosDePago medios;
            if (!_medios.TryGetValue(formUID, out medios))      // nunca se dio OK en Medios de pago
            {
                Mensaje("No hay cheques para repartir. Cargalos en Medios de pago y presioná OK.",
                        BoStatusBarMessageType.smt_Warning);
                return;
            }

            List<Cheque> cheques = medios.Cheques;

            // --- 1. Leer las facturas seleccionadas, su "Pago total" y sus días de atraso ---
            Stopwatch reloj = Stopwatch.StartNew();
            Form form = _app.Forms.Item(formUID);
            var grilla = (Matrix)form.Items.Item(GrillaFacturas).Specific;
            int totalFilas = grilla.RowCount;

            var filas = new List<int>();            // número de fila de cada factura marcada
            var facturas = new List<Factura>();     // sus datos, en la misma posición
            decimal totalFacturas = 0;
            for (int fila = 1; fila <= totalFilas; fila++)
            {
                if (!((CheckBox)grilla.GetCellSpecific(ColSeleccionado, fila)).Checked) continue;
                decimal importe = Reparto.LeerImporte(LeerTexto(grilla, ColPagoTotal, fila), SeparadorDecimal);
                // Un importe negativo es una nota de crédito: el reparto automático no la contempla.
                if (importe < 0 && cheques.Count > 0)
                    throw new Exception("La fila " + fila + " es negativa (nota de crédito). Asigná los cheques a mano.");
                filas.Add(fila);
                facturas.Add(new Factura
                {
                    Fila = fila,
                    PagoTotal = importe,
                    DiasAtraso = (int)Reparto.LeerImporte(LeerTexto(grilla, ColDiasAtraso, fila), SeparadorDecimal)
                });
                totalFacturas += importe;
            }
            long msLectura = reloj.ElapsedMilliseconds;

            // --- 2. Calcular ---
            decimal totalCheques = 0;
            foreach (Cheque x in cheques) totalCheques += x.Importe;
            // Si no se pudo leer "Pagado", se toma como otros medios lo que los cheques no cubren.
            decimal otros = medios.OtrosMedios ?? Math.Max(0m, totalFacturas - totalCheques);
            List<List<Asignacion>> reparto = Reparto.Calcular(facturas, cheques, otros);

            // --- 3. Validar todo antes de escribir, para no dejar la grilla a medias ---
            for (int i = 0; i < reparto.Count; i++)
                if (reparto[i].Count > Pares.Length)
                    throw new Exception("La fila " + filas[i] + " necesita " + reparto[i].Count +
                                        " cheques y solo hay " + Pares.Length + " columnas.");

            // --- 4. Escribir el resultado ---
            int escritas = 0;
            _trabajando = true;
            form.Freeze(true);      // congela el dibujo de la ventana: es más rápido y no parpadea
            try
            {
                for (int fila = 1; fila <= totalFilas; fila++)
                {
                    int i = filas.IndexOf(fila);    // -1 si la factura no está seleccionada

                    // Fila sin seleccionar y sin primer cheque: no hay nada que limpiar.
                    if (i < 0 && EstaVacio(LeerTexto(grilla, Pares[0][0], fila))) continue;

                    // Recorre todos los pares de campos: completa los que corresponden
                    // y vacía los que sobraron de un reparto anterior.
                    for (int p = 0; p < Pares.Length; p++)
                    {
                        Asignacion a = i >= 0 && p < reparto[i].Count ? reparto[i][p] : null;
                        if (EscribirNumero(grilla, Pares[p][0], fila, a == null ? "" : a.Numero)) escritas++;
                        if (EscribirMonto(grilla, Pares[p][1], fila, a == null ? 0m : a.Monto)) escritas++;
                    }
                }
            }
            finally
            {
                // Se ejecuta aunque haya un error, para no dejar la ventana congelada.
                form.Freeze(false);
                _trabajando = false;
            }

            Registrar("Reparto: " + totalFilas + " filas, " + filas.Count + " seleccionadas, lectura " + msLectura +
                      " ms, escritura " + (reloj.ElapsedMilliseconds - msLectura) + " ms, celdas escritas " + escritas);

            // --- 5. Informar el resultado ---
            if (cheques.Count == 0)     // se dio OK sin cheques: solo se limpiaron los campos
            {
                Mensaje("No hay cheques cargados en Medios de pago" + (escritas > 0 ? ": se limpió el reparto anterior." : "."),
                        BoStatusBarMessageType.smt_Warning);
                return;
            }

            string detalle = "cheques " + Reparto.Mostrar(totalCheques) +
                             (otros > 0 ? " y otros medios " + Reparto.Mostrar(otros) : "");
            decimal diferencia = totalFacturas - totalCheques - otros;
            if (diferencia == 0)
                Mensaje("Reparto completo: " + detalle + ".", BoStatusBarMessageType.smt_Success);
            else if (diferencia > 0)
                Mensaje("Reparto hecho: " + detalle + ". Falta cubrir " + Reparto.Mostrar(diferencia) + " de las facturas.",
                        BoStatusBarMessageType.smt_Warning);
            else
                // Sobra dinero: queda parte de algún cheque sin asignar y Crear lo va a bloquear.
                Mensaje("Los medios de pago superan a las facturas por " + Reparto.Mostrar(-diferencia) +
                        ": quedan cheques sin asignar y no se va a poder crear el pago.", BoStatusBarMessageType.smt_Error);
        }

        // ================================ UTILIDADES ================================

        /// <summary>Agrega "Repartir cheques" a la derecha del botón Cancelar.</summary>
        private void AgregarBoton(Form form)
        {
            Item cancelar = form.Items.Item(BotonCancelar);     // se usa como referencia de posición
            Item item;
            try { item = form.Items.Add(BotonRepartir, BoFormItemTypes.it_BUTTON); }
            catch (COMException ex)
            {
                Registrar("El botón ya existía (¿hay otro RepartoCheques ejecutándose?): " + ex.Message);
                return;
            }
            item.Left = cancelar.Left + cancelar.Width + 5;
            item.Top = cancelar.Top;
            item.Width = 110;
            item.Height = cancelar.Height;
            item.LinkTo = BotonCancelar;    // vincula el botón nuevo con Cancelar
            ((Button)item.Specific).Caption = "Repartir cheques";
        }

        /// <summary>Lee una celda tal como se ve en pantalla.</summary>
        private static string LeerTexto(Matrix grilla, string col, int fila)
        {
            return ((EditText)grilla.GetCellSpecific(col, fila)).String ?? "";
        }

        /// <summary>Un número de cheque en blanco o en cero se considera vacío.</summary>
        private static bool EstaVacio(string numero)
        {
            numero = numero.Trim();
            return numero == "" || numero == "0";
        }

        /// <summary>
        /// Escribe un número de cheque. Devuelve true si modificó la celda.
        /// Escribe solo si cambia, porque cada escritura en SAP es costosa.
        /// </summary>
        private static bool EscribirNumero(Matrix grilla, string col, int fila, string valor)
        {
            var celda = (EditText)grilla.GetCellSpecific(col, fila);
            string actual = celda.String ?? "";
            if (actual.Trim() == valor || (valor == "" && EstaVacio(actual))) return false;
            celda.String = valor;
            return true;
        }

        /// <summary>Escribe un monto. Devuelve true si modificó la celda.</summary>
        private static bool EscribirMonto(Matrix grilla, string col, int fila, decimal valor)
        {
            var celda = (EditText)grilla.GetCellSpecific(col, fila);
            if (Reparto.LeerImporte(celda.String, SeparadorDecimal) == valor) return false;
            celda.String = Reparto.EscribirImporte(valor, SeparadorDecimal);
            return true;
        }

        /// <summary>Muestra un mensaje en la barra de estado de SAP.</summary>
        private void Mensaje(string texto, BoStatusBarMessageType tipo)
        {
            _app.StatusBar.SetText(texto, BoMessageTime.bmt_Short, tipo);
        }

        /// <summary>
        /// Carpeta del registro. En desarrollo (Debug), junto al ejecutable. Instalado (Release),
        /// en %LOCALAPPDATA%\RepartoCheques, donde cualquier usuario de Windows puede escribir.
        /// </summary>
        private static string CarpetaRegistro()
        {
#if DEBUG
            return AppDomain.CurrentDomain.BaseDirectory;
#else
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RepartoCheques");
#endif
        }

        /// <summary>Anota una línea en RepartoCheques.log.</summary>
        private static void Registrar(string texto)
        {
            if (!Diagnostico) return;
            try
            {
                string carpeta = CarpetaRegistro();
                Directory.CreateDirectory(carpeta);     // no hace nada si ya existe
                string archivo = Path.Combine(carpeta, "RepartoCheques.log");

                // Al pasar los 5 MB se guarda como .anterior y se empieza uno nuevo.
                var info = new FileInfo(archivo);
                if (info.Exists && info.Length > 5 * 1024 * 1024)
                {
                    File.Copy(archivo, archivo + ".anterior", true);
                    File.Delete(archivo);
                }

                File.AppendAllText(archivo,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + texto + Environment.NewLine);
            }
            catch { /* el registro nunca debe interrumpir el trabajo */ }
        }
    }
}
