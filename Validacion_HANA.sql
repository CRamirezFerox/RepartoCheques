-- =====================================================================================
--  CONTROL DEL REPARTO DE CHEQUES EN HANA
--  Rechaza un pago recibido si sus cheques, al día o diferidos, no están repartidos por
--  completo entre las facturas. Se cumple aunque el add-on no esté ejecutándose.
--  Las reglas son las mismas que Reparto.Verificar, en Reparto.cs.
--
--  Ejecutar en el esquema de la sociedad, primero en la base de prueba:
--    SET SCHEMA "TOD_1611";
-- =====================================================================================


-- -------------------------------------------------------------------------------------
--  PASO 1. Crear el procedimiento.
--  Si ya se creó una versión anterior, ejecutar antes:
--    DROP PROCEDURE "VALIDAR_REPARTO_CHEQUES";
-- -------------------------------------------------------------------------------------
CREATE PROCEDURE "VALIDAR_REPARTO_CHEQUES"
(
    IN  pDocEntry INTEGER,          -- ORCT."DocEntry" del pago
    OUT pError    INTEGER,          -- 0 = correcto
    OUT pMensaje  NVARCHAR(200)
)
LANGUAGE SQLSCRIPT
AS
    vAplica    INTEGER;
    vCant      INTEGER;
    vDato      NVARCHAR(50);
BEGIN
    pError   := 0;
    pMensaje := N'';

    -- Los cobros de tipo Cuenta ('A') no tienen facturas: no se controlan.
    SELECT COUNT(*) INTO vAplica
    FROM ORCT
    WHERE "DocEntry" = :pDocEntry AND "DocType" <> 'A';

    IF :vAplica > 0 THEN

        -- Cheques del pago. Se suman los que comparten número.
        cheques = SELECT TO_NVARCHAR("CheckNum") AS "Nro", SUM("CheckSum") AS "Importe"
                  FROM RCT1
                  WHERE "DocNum" = :pDocEntry
                  GROUP BY "CheckNum";

        -- Los seis pares de campos, uno debajo del otro.
        pares = SELECT "InvoiceId", "SumApplied", IFNULL(TO_NVARCHAR("U_NroCheque"), '') AS "Nro", IFNULL("U_MontoCheque1", 0) AS "Monto" FROM RCT2 WHERE "DocNum" = :pDocEntry
    UNION ALL SELECT "InvoiceId", "SumApplied", IFNULL(TO_NVARCHAR("U_NroCheque2"), '') AS "Nro", IFNULL("U_MontoCheque2", 0) AS "Monto" FROM RCT2 WHERE "DocNum" = :pDocEntry
    UNION ALL SELECT "InvoiceId", "SumApplied", IFNULL(TO_NVARCHAR("U_NroCheque3"), '') AS "Nro", IFNULL("U_MontoCheque3", 0) AS "Monto" FROM RCT2 WHERE "DocNum" = :pDocEntry
    UNION ALL SELECT "InvoiceId", "SumApplied", IFNULL(TO_NVARCHAR("U_NroCheque4"), '') AS "Nro", IFNULL("U_MontoCheque4", 0) AS "Monto" FROM RCT2 WHERE "DocNum" = :pDocEntry
    UNION ALL SELECT "InvoiceId", "SumApplied", IFNULL(TO_NVARCHAR("U_NroCheque5"), '') AS "Nro", IFNULL("U_MontoCheque5", 0) AS "Monto" FROM RCT2 WHERE "DocNum" = :pDocEntry
    UNION ALL SELECT "InvoiceId", "SumApplied", IFNULL(TO_NVARCHAR("U_NroCheque6"), '') AS "Nro", IFNULL("U_MontoCheque6", 0) AS "Monto" FROM RCT2 WHERE "DocNum" = :pDocEntry;

        -- Solo los pares que tienen algo cargado.
        asignado = SELECT "InvoiceId", "SumApplied",
                          CASE WHEN "Nro" = '0' THEN '' ELSE "Nro" END AS "Nro", "Monto"
                   FROM :pares
                   WHERE "Nro" NOT IN ('', '0') OR "Monto" <> 0;

        -- Cada cheque tiene que estar asignado por completo.
        SELECT COUNT(*), MIN(C."Nro") INTO vCant, vDato
        FROM :cheques C
        LEFT JOIN (SELECT "Nro", SUM("Monto") AS "Monto" FROM :asignado GROUP BY "Nro") A ON A."Nro" = C."Nro"
        WHERE ROUND(C."Importe", 2) <> ROUND(IFNULL(A."Monto", 0), 2);
        IF :vCant > 0 THEN
            pError   := 24001;
            pMensaje := N'El cheque ' || :vDato || N' no está asignado por completo. Presione Repartir cheques.';
        END IF;

        -- No puede haber asignaciones de cheques que no están en el pago. Si el pago no lleva
        -- cheques, esto obliga a que los campos estén vacíos.
        IF :pError = 0 THEN
            SELECT COUNT(*), MIN(A."Nro") INTO vCant, vDato
            FROM :asignado A
            LEFT JOIN :cheques C ON C."Nro" = A."Nro"
            WHERE C."Nro" IS NULL;
            IF :vCant > 0 THEN
                pError   := 24002;
                pMensaje := N'El cheque asignado "' || :vDato || N'" no está en Medios de pago. Presione Repartir cheques.';
            END IF;
        END IF;

        -- Una factura no puede tener asignado más de lo que se paga de ella.
        IF :pError = 0 THEN
            SELECT COUNT(*) INTO vCant
            FROM (SELECT "InvoiceId" FROM :asignado
                  GROUP BY "InvoiceId"
                  HAVING ROUND(SUM("Monto"), 2) > ROUND(MAX("SumApplied"), 2)) X;
            IF :vCant > 0 THEN
                pError   := 24003;
                pMensaje := N'Hay facturas con más cheques asignados que su Pago total. Presione Repartir cheques.';
            END IF;
        END IF;
    END IF;
END;


-- -------------------------------------------------------------------------------------
--  PASO 2. Probarlo con pagos que ya existen. Solo lee, no modifica nada.
--  La primera consulta da los últimos pagos con cheques; usar sus DocEntry en el CALL.
-- -------------------------------------------------------------------------------------
SELECT TOP 20 "DocEntry", "DocNum", "DocDate", "CardName", "CheckSum"
FROM ORCT
WHERE "CheckSum" > 0 AND "Canceled" = 'N'
ORDER BY "DocEntry" DESC;

CALL "VALIDAR_REPARTO_CHEQUES"(12345, ?, ?);    -- reemplazar 12345 por un DocEntry


-- -------------------------------------------------------------------------------------
--  PASO 3. Activarlo. Agregar este bloque en SBO_SP_TransactionNotification, donde van las
--  validaciones propias y antes del SELECT final de error y mensaje. No ejecutar suelto.
--  Hacer antes una copia del procedimiento actual.
-- -------------------------------------------------------------------------------------
/*
    -- Reparto obligatorio de cheques en pagos recibidos
    IF :object_type = '24' AND :transaction_type = 'A' AND :error = 0 THEN
        CALL "VALIDAR_REPARTO_CHEQUES"(TO_INTEGER(:list_of_cols_val_tab_del), error, error_message);
    END IF;
*/
