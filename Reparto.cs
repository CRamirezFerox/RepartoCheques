// =====================================================================================
//  CÁLCULO DEL REPARTO
//  Este archivo no usa nada de SAP: recibe números y devuelve números. Por eso se puede
//  probar por separado y no cambia aunque cambien las ventanas o los campos de SAP.
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace RepartoCheques
{
    /// <summary>Un cheque cargado en Medios de pago.</summary>
    public class Cheque
    {
        public string Numero;       // texto, tal como lo muestra SAP
        public decimal Importe;     // decimal: exacto para dinero, sin errores de redondeo
        public DateTime Fecha;      // vencimiento del cheque
    }

    /// <summary>Lo confirmado con OK en Medios de pago.</summary>
    public class MediosDePago
    {
        public List<Cheque> Cheques = new List<Cheque>();
        // Efectivo + transferencia + tarjeta. null si no se pudo leer en la ventana.
        public decimal? OtrosMedios;
    }

    /// <summary>Una factura seleccionada para cobrar.</summary>
    public class Factura
    {
        public int Fila;            // número de fila en la grilla
        public decimal PagoTotal;   // lo que se cobra de ella en este pago
        public int DiasAtraso;      // negativo si todavía no venció
    }

    /// <summary>La parte de un cheque que se aplica a una factura.</summary>
    public class Asignacion
    {
        public string Numero;       // número del cheque
        public decimal Monto;       // cuánto de ese cheque va a la factura
    }

    /// <summary>Una fila de la grilla de facturas, tal como está en pantalla.</summary>
    public class FilaCobranza
    {
        public int Numero;              // número de fila en la grilla
        public bool Seleccionada;
        public decimal PagoTotal;       // solo se carga si está seleccionada
        public List<Asignacion> Asignaciones = new List<Asignacion>();
    }

    /// <summary>Lógica pura: no depende de SAP, se puede probar aparte.</summary>
    public static class Reparto
    {
        /// <summary>
        /// Reparte los cheques entre las facturas, en tres pasos:
        ///   1. Ordena las facturas por días de atraso, de mayor a menor.
        ///   2. Descuenta los otros medios de pago, empezando por la más atrasada.
        ///   3. Aplica los cheques a lo que falta cubrir, del que vence primero al último.
        /// A igual atraso o fecha se respeta el orden de la pantalla.
        /// Devuelve las asignaciones de cada factura, en el mismo orden en que se recibieron.
        /// </summary>
        /// <example>
        /// Facturas: A = 123.000 (25 días), B = 5.000.000 (8 días), C = 1.441.176 (8 días)
        /// Otros medios: 1.000.000. Cubren A completa y 877.000 de B.
        /// Cheques: 5555 = 5.000.000 (vence primero), 999 = 564.176
        /// A: sin cheques.  B: 5555 = 4.123.000.  C: 5555 = 877.000 y 999 = 564.176
        /// </example>
        public static List<List<Asignacion>> Calcular(IList<Factura> facturas, IList<Cheque> cheques, decimal otrosMedios)
        {
            var resultado = new List<List<Asignacion>>();
            var saldos = new List<decimal>();       // lo que falta cubrir de cada factura
            foreach (Factura f in facturas)
            {
                resultado.Add(new List<Asignacion>());
                saldos.Add(f.PagoTotal);
            }

            // --- 1. Orden de aplicación. OrderBy conserva el orden original en los empates. ---
            List<int> orden = Enumerable.Range(0, facturas.Count)
                                        .OrderByDescending(i => facturas[i].DiasAtraso).ToList();
            List<Cheque> porFecha = cheques.OrderBy(q => q.Fecha).ToList();

            // --- 2. Los otros medios cubren primero las facturas más atrasadas. ---
            foreach (int i in orden)
            {
                if (otrosMedios <= 0) break;
                decimal cubierto = Math.Min(saldos[i], otrosMedios);
                if (cubierto <= 0) continue;
                saldos[i] -= cubierto;
                otrosMedios -= cubierto;
            }

            // --- 3. Los cheques cubren el resto, en el mismo orden de facturas. ---
            int c = 0;      // posición del cheque que se está usando
            decimal saldoCheque = porFecha.Count > 0 ? porFecha[0].Importe : 0m;    // lo que le queda sin aplicar
            foreach (int i in orden)
            {
                // Sigue mientras la factura tenga saldo y queden cheques.
                while (saldos[i] > 0 && c < porFecha.Count)
                {
                    // Se aplica lo que alcance: el saldo del cheque o el de la factura, el menor.
                    decimal monto = Math.Min(saldos[i], saldoCheque);
                    if (monto > 0)
                        resultado[i].Add(new Asignacion { Numero = porFecha[c].Numero, Monto = monto });

                    // Se descuenta de los dos lados.
                    saldos[i] -= monto;
                    saldoCheque -= monto;

                    // Cheque agotado: pasa al siguiente. Si le queda saldo, "c" no avanza
                    // y la próxima factura continúa con el mismo cheque.
                    if (saldoCheque <= 0)
                    {
                        c++;
                        saldoCheque = c < porFecha.Count ? porFecha[c].Importe : 0m;
                    }
                }
            }
            return resultado;
        }

        /// <summary>
        /// Controla el reparto antes de crear el pago. Devuelve los problemas encontrados;
        /// una lista vacía significa que el pago se puede crear.
        /// Las mismas reglas están en HANA, en VALIDAR_REPARTO_CHEQUES: si cambian acá,
        /// hay que cambiarlas también allá.
        /// </summary>
        public static List<string> Verificar(IList<FilaCobranza> filas, IList<Cheque> cheques)
        {
            var problemas = new List<string>();

            // Suma lo asignado a cada número de cheque, en todas las filas.
            var asignado = new Dictionary<string, decimal>();
            foreach (FilaCobranza fila in filas)
            {
                decimal totalFila = 0;
                foreach (Asignacion a in fila.Asignaciones)
                {
                    decimal previo;
                    asignado.TryGetValue(a.Numero, out previo);     // 0 si todavía no estaba
                    asignado[a.Numero] = previo + a.Monto;
                    totalFila += a.Monto;
                }
                if (fila.Asignaciones.Count == 0) continue;

                if (!fila.Seleccionada)
                    problemas.Add("La fila " + fila.Numero + " tiene cheques asignados y no está seleccionada.");
                else if (totalFila > fila.PagoTotal)
                    problemas.Add("La fila " + fila.Numero + " tiene asignado " + Mostrar(totalFila) +
                                  ", más que su Pago total de " + Mostrar(fila.PagoTotal) + ".");
            }

            // Importe de cada cheque, sumando los que comparten número (de bancos distintos).
            var importes = new Dictionary<string, decimal>();
            foreach (Cheque c in cheques)
            {
                decimal previo;
                importes.TryGetValue(c.Numero, out previo);
                importes[c.Numero] = previo + c.Importe;
            }

            // Cada cheque tiene que quedar asignado por completo.
            foreach (KeyValuePair<string, decimal> c in importes)
            {
                decimal monto;
                asignado.TryGetValue(c.Key, out monto);
                if (monto != c.Value)
                    problemas.Add("Cheque " + c.Key + ": importe " + Mostrar(c.Value) + ", asignado " + Mostrar(monto) + ".");
            }

            // No puede haber en la grilla cheques que no estén en Medios de pago.
            // Si el pago no lleva cheques, esto obliga a que los campos estén vacíos.
            foreach (string numero in asignado.Keys)
                if (!importes.ContainsKey(numero))
                    problemas.Add(numero == ""
                        ? "Hay un monto asignado sin número de cheque."
                        : "El cheque " + numero + " está en la grilla, pero no en Medios de pago.");

            return problemas;
        }

        /// <summary>Formato para mensajes: 5000000 se muestra como 5.000.000.</summary>
        public static string Mostrar(decimal valor)
        {
            return valor.ToString("#,##0.##", CultureInfo.GetCultureInfo("es-PY"));
        }

        /// <summary>Convierte una fecha tal como la muestra SAP. Avisa si no reconoce el formato.</summary>
        public static DateTime LeerFecha(string texto)
        {
            string[] formatos = { "dd/MM/yyyy", "dd/MM/yy", "dd.MM.yyyy", "dd.MM.yy", "dd-MM-yyyy", "yyyyMMdd" };
            DateTime fecha;
            if (DateTime.TryParseExact((texto ?? "").Trim(), formatos, CultureInfo.InvariantCulture,
                                       DateTimeStyles.None, out fecha))
                return fecha;
            throw new FormatException("No se reconoce la fecha de vencimiento del cheque: '" + texto + "'.");
        }

        /// <summary>Convierte un texto como "GS 11.761.200,00" a decimal.</summary>
        public static decimal LeerImporte(string texto, char separadorDecimal)
        {
            // Copia solo lo que sirve; la moneda, los espacios y los puntos de miles se descartan.
            var sb = new StringBuilder();
            bool hayDigitos = false;
            foreach (char ch in texto ?? "")    // si el texto es null, se trata como vacío
            {
                if (ch >= '0' && ch <= '9') { sb.Append(ch); hayDigitos = true; }
                else if (ch == '-' && !hayDigitos) sb.Append('-');                      // signo, solo al principio
                else if (ch == separadorDecimal && hayDigitos) sb.Append('.');          // al formato que espera .NET
            }
            // InvariantCulture: el resultado no depende del idioma de Windows.
            return hayDigitos ? decimal.Parse(sb.ToString(), CultureInfo.InvariantCulture) : 0m;
        }

        /// <summary>Convierte un decimal al texto que espera SAP, sin separador de miles.</summary>
        public static string EscribirImporte(decimal valor, char separadorDecimal)
        {
            // "0.##" = hasta dos decimales, y ninguno si es un número entero.
            return valor.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', separadorDecimal);
        }
    }
}
