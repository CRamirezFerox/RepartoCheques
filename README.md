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

> Si el pago lleva cheques, el **paso 4** es obligatorio: con el reparto incompleto
