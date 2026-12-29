# Reparto de cheques — Documentación del add-on

## Qué hace

**Reparto de cheques** es un add-on para **SAP Business One 10 (HANA)**. En una cobranza, distribuye los cheques cargados en **Medios de pago** entre las facturas seleccionadas y completa los campos `Nro. Cheque` y `Monto Cheque` de cada una.

Se reparten todos los cheques, al día y diferidos, sin importar la cuenta de mayor. **Es obligatorio hacerlo para crear el pago.**

El reparto sigue este orden, sobre el **Pago total** de cada factura seleccionada:

1. El efectivo, las transferencias y las tarjetas cubren primero las facturas con más días de atraso.
2. Los cheques cubren lo que falta, del que vence primero al último, también de la factura más atrasada a la menos atrasada.
3. A igual atraso o fecha, se respeta el orden de la pantalla.

### Ejemplo solo con cheques (en guaraníes)

Cheques: `123` (5.000.000), `456` (5.000.000) y `789` (3.202.376), que vencen en ese orden, y dos facturas con el mismo atraso.

| Factura | Pago total | Cheque 1 | Cheque 2 | Cheque 3 |
| :--- | :---: | :---: | :---: | :---: |
| 28581 | 11.761.200 | 123: 5.000.000 | 456: 5.000.000 | 789: 1.761.200 |
| 28617 | 1.441.176 | 789: 1.441.176 | | |

El cheque `789` se divide: `1.761.200` completan la primera factura y los `1.441.176` restantes pagan la segunda.

### Ejemplo combinado

`1.000.000` en otros medios, y los cheques `5555` (5.000.000, vence primero) y `999` (564.176).

| Factura | Días de atraso | Pago total | Otros medios | Cheque 1 | Cheque 2 |
| :--- | :---: | :---: | :---: | :---: | :---: |
| 29131 | 25 | 123.000 | 123.000 | | |
| 28581 | 8 | 5.000.000 | 877.000 | 5555: 4.123.000 | |
| 28617 | 8 | 1.441.176 | | 5555: 877.000 | 999: 564.176 |

Lo cubierto con otros medios no se escribe en la grilla: la factura `29131` queda sin cheques.

> **Nota:** El add-on solo completa campos en pantalla. Los datos se guardan cuando el usuario presiona **Crear** en la cobranza.

---

## Cómo se usa

El reparto se hace únicamente al presionar **Repartir cheques**, el botón que el add-on agrega al lado de **Cancelar**.

1. Abrir una cobranza nueva y elegir el cliente.
2. Marcar las facturas a cobrar y revisar la columna **Pago total**.
3. Abrir **Medios de pago**, cargar los cheques en la pestaña **Cheque** y presionar **OK**. Abajo aparece cuántos cheques se leyeron.
4. Presionar **Repartir cheques**.
5. Revisar la grilla y el mensaje de la barra de estado.
6. Presionar **Crear**.

> Si el pago lleva cheques, el **paso 4** es obligatorio: con el reparto incompleto, el pago no se crea.

---

## Si cambian los cheques o las facturas

Después de cualquier cambio hay que presionar **Repartir cheques** otra vez. Cada reparto empieza de cero y reemplaza lo que se haya corregido a mano en los campos de cheques.

| Cambio | Qué hacer | Resultado |
| :--- | :--- | :--- |
| Agregar, quitar o modificar cheques | **OK** en Medios de pago y **Repartir cheques** | Se reparte con los cheques nuevos |
| Salir de Medios de pago con **Cancelar** | Nada | Siguen valiendo los últimos cheques confirmados con **OK** |
| Quitar todos los cheques | **OK** en Medios de pago y **Repartir cheques** | Se vacían los campos de cheques |
| Marcar o desmarcar facturas, o cambiar **Pago total** | **Repartir cheques** | Se recalcula y se limpian las filas desmarcadas |
| Corregir un valor a mano | Hacerlo después de repartir | Se conserva hasta el próximo reparto, y se controla igual al crear |

---

## Mensajes

Los mensajes aparecen en la barra de estado de SAP, salvo el error de conexión y el bloqueo al crear, que abren una ventana.

| Mensaje | Qué significa | Qué hacer |
| :--- | :--- | :--- |
| `Reparto de cheques conectado a (base)` | El add-on está activo en esa base | Confirmar que sea la base correcta |
| `Cheques leídos: N` | Se registraron los cheques al dar **OK** | Presionar **Repartir cheques** |
| `Reparto completo: cheques X y otros medios Y` | Los medios de pago cubren exactamente las facturas | Revisar y crear el pago |
| `Reparto hecho: cheques X y otros medios Y. Falta cubrir Z de las facturas` | Los medios de pago suman menos que las facturas | Completar los medios de pago o corregir el **Pago total** |
| `Los medios de pago superan a las facturas por X` | Sobra parte de un cheque | Marcar más facturas o corregir los cheques |
| `No se puede crear el pago: el reparto de cheques no está completo` | No se cumple una regla del control; la ventana detalla cuál | Presionar **Repartir cheques** y revisar |
| `No hay cheques para repartir` | No se dio **OK** en Medios de pago en esta cobranza | Cargar los cheques y dar **OK** |
| `No hay cheques cargados en Medios de pago` | Se dio **OK** sin ningún cheque | Cargar los cheques, si corresponde |
| `La fila N es negativa (nota de crédito)` | Hay una nota de crédito seleccionada | Asignar los cheques a mano |
| `La fila N necesita X cheques y solo hay 6 columnas` | La factura requiere más cheques que los campos disponibles | Ampliar los campos o dividir el cobro |
| `Reparto de cheques ya está en ejecución` | Se abrió una segunda copia, que se cierra sola | Seguir usando la primera |

---

## Límites

El add-on cubre cobranzas pagadas con cheques. Estos casos quedan fuera o requieren cuidado:

- **Seis cheques por factura como máximo.** Si hacen falta más, avisa y no escribe nada. Ese pago no se puede crear hasta ampliar los campos o dividir el cobro.
- **Notas de crédito.** Con una seleccionada, no reparte: hay que asignar a mano, y el control al crear se aplica igual.
- **Pagos combinados.** El importe de los otros medios sale del campo **Pagado** de Medios de pago, menos los cheques. Si ese campo no se puede leer, se toma lo que los cheques no cubren de las facturas.
- **Cambio de cliente en la misma cobranza.** Podría usar los cheques del cliente anterior. Conviene abrir una cobranza nueva.
- **Cheques con el mismo número.** Se reparten bien, pero en la grilla no se distinguen, porque solo se guarda el número y no el banco.
