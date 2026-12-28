// =====================================================================================
//  SESIÓN DE SAP
//  Asegura que haya una sola copia del add-on por cada SAP abierto, y que el add-on se
//  cierre junto con SAP, tanto en un cierre normal como en uno inesperado.
// =====================================================================================
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using SAPbouiCOM;

namespace RepartoCheques
{
    /// <summary>
    /// Une el add-on a un SAP abierto: permite una sola copia por cada SAP
    /// y se cierra junto con él, aunque SAP se cierre de golpe.
    /// </summary>
    internal sealed class SesionSap : IDisposable
    {
        private const string ProcesoSap = "SAP Business One";   // nombre en el Administrador de tareas, sin .exe
        private const int RevisarCadaMs = 3000;                 // cada cuánto se revisa que SAP siga abierto

        private readonly int _pid;          // proceso de SAP; 0 si no se pudo identificar
        private Mutex _candado;             // marca de Windows que indica "ya hay una copia"
        private System.Threading.Timer _vigilante;      // reloj que revisa si SAP sigue abierto

        public SesionSap(SboGuiApi gui, SAPbouiCOM.Application app)
        {
            _pid = BuscarProceso(gui, app);
        }

        /// <summary>Devuelve false si ya hay otra copia trabajando con este mismo SAP.</summary>
        public bool Reservar()
        {
            // Un Mutex con nombre es visible para todos los programas de la sesión de Windows.
            // Como el nombre incluye el proceso de SAP, el control es por cada SAP abierto.
            // Windows lo libera solo cuando el programa termina, aunque termine con error.
            bool soyElPrimero;
            _candado = new Mutex(true, @"Local\RepartoCheques_SAP_" + _pid, out soyElPrimero);
            if (soyElPrimero) return true;

            _candado.Dispose();
            _candado = null;
            return false;
        }

        /// <summary>Respaldo del aviso de cierre de SAP: revisa que el proceso siga vivo.</summary>
        public void Vigilar()
        {
            if (_pid == 0) return;      // no se sabe qué proceso mirar
            _vigilante = new System.Threading.Timer(_ => { if (!SapAbierto()) Environment.Exit(0); },
                                                    null, RevisarCadaMs, RevisarCadaMs);
        }

        /// <summary>Cierra el add-on. Si en 2 segundos no terminó por las buenas, lo fuerza.</summary>
        public static void Cerrar()
        {
            // IsBackground = este hilo no impide que el programa termine antes por su cuenta.
            var respaldo = new Thread(() => { Thread.Sleep(2000); Environment.Exit(0); });
            respaldo.IsBackground = true;
            respaldo.Start();
            System.Windows.Forms.Application.Exit();    // termina el Application.Run() de Program.cs
        }

        /// <summary>Indica si el proceso de SAP al que se conectó el add-on sigue existiendo.</summary>
        private bool SapAbierto()
        {
            try
            {
                // Compara también el nombre, porque Windows puede reutilizar el número de proceso.
                using (Process p = Process.GetProcessById(_pid))
                    return p.ProcessName.Equals(ProcesoSap, StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }         // el proceso ya no existe
            catch (InvalidOperationException) { return false; } // terminó mientras se consultaba
            catch { return true; }                              // ante la duda, no cerrar
        }

        /// <summary>Busca el número de proceso del SAP conectado. Devuelve 0 si no lo encuentra.</summary>
        private static int BuscarProceso(SboGuiApi gui, SAPbouiCOM.Application app)
        {
            // En un servidor con varios usuarios, solo interesan los SAP de este usuario.
            int sesionWindows;
            using (Process actual = Process.GetCurrentProcess()) sesionWindows = actual.SessionId;

            var candidatos = new List<int>();
            foreach (Process p in Process.GetProcessesByName(ProcesoSap))
                using (p)
                    if (p.SessionId == sesionWindows) candidatos.Add(p.Id);

            if (candidatos.Count == 1) return candidatos[0];    // caso habitual: un solo SAP abierto

            // Varios SAP abiertos: se busca el que corresponde a esta conexión
            foreach (int pid in candidatos)
            {
                try { if (gui.GetAppIdFromProcessId(pid) == app.AppId) return pid; }
                catch { /* ese SAP no responde: se prueba el siguiente */ }
            }
            return 0;
        }

        /// <summary>Libera la reserva y detiene la vigilancia al terminar el programa.</summary>
        public void Dispose()
        {
            if (_vigilante != null) _vigilante.Dispose();
            if (_candado != null) _candado.Dispose();
        }
    }
}
