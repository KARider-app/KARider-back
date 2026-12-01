-- =============================================================================
-- KARider · SPRINT 5 (T-13): procedimientos almacenados y funciones de PostgreSQL.
-- Solo AGREGA objetos: no crea, modifica ni borra tablas o datos.
--   Funciones de consulta (solo lectura, STABLE):
--     fn_resumen_aportes_viaje(viaje)          · aporte de combustible de un viaje
--     fn_estadisticas_usuario(usuario)          · viajes como conductor/pasajero y reputación
--     fn_reporte_viajes_por_destino(desde, hasta) · reporte por destino (lo usa GET /api/v1/reportes/viajes-por-destino)
--     fn_ranking_conductores(limite)            · conductores destacados (GET /api/v1/reportes/conductores-destacados)
--   Procedimientos de mantenimiento (solo se ejecutan con CALL; con manejo de errores tipo try/catch:
--   si algo falla se deshace todo y se informa el error en español):
--     sp_limpiar_ubicaciones_viajes_cerrados()  · borra la ubicación de viajes completados o cancelados
--     sp_depurar_registros_expirados(dias)      · borra sesiones y códigos vencidos hace más de N días
-- Se puede ejecutar en el SQL Editor de Neon. Usa CREATE OR REPLACE, así que repetirlo no causa errores
-- (salvo el registro en __ef_migrations_history, que ya existiría).
-- Equivale a la migración de EF Core: 20261201015154_Sprint5_ProcedimientosAlmacenados
-- Reversión: database/rollback/sprint5_revertir_procedimientos_almacenados.sql
-- =============================================================================

START TRANSACTION;
CREATE OR REPLACE FUNCTION fn_resumen_aportes_viaje(p_viaje_id uuid)
RETURNS TABLE (
    gasto_total numeric,
    aporte_por_asiento numeric,
    asientos_ofrecidos integer,
    asientos_confirmados integer,
    pasajeros_confirmados integer,
    monto_comprometido numeric,
    pagos_registrados integer)
LANGUAGE sql
STABLE
AS $$
    SELECT v.gasto_total,
           v.aporte_por_asiento,
           v.asientos_ofrecidos,
           COALESCE(SUM(r.asientos) FILTER (WHERE r.estado IN ('Confirmada', 'Completada')), 0)::integer,
           COUNT(r.id) FILTER (WHERE r.estado IN ('Confirmada', 'Completada'))::integer,
           COALESCE(SUM(r.monto_aporte) FILTER (WHERE r.estado IN ('Confirmada', 'Completada')), 0),
           COUNT(r.id) FILTER (WHERE r.estado IN ('Confirmada', 'Completada') AND r.aporte_pagado)::integer
    FROM viajes v
    LEFT JOIN reservas r ON r.viaje_id = v.id
    WHERE v.id = p_viaje_id
    GROUP BY v.id, v.gasto_total, v.aporte_por_asiento, v.asientos_ofrecidos;
$$;

CREATE OR REPLACE FUNCTION fn_estadisticas_usuario(p_usuario_id uuid)
RETURNS TABLE (
    viajes_como_conductor integer,
    viajes_como_pasajero integer,
    viajes_realizados integer,
    calificacion_promedio numeric,
    total_calificaciones integer)
LANGUAGE sql
STABLE
AS $$
    WITH conductor AS (
        SELECT COUNT(*)::integer AS total
        FROM viajes
        WHERE conductor_id = p_usuario_id AND estado = 'Completado'),
    pasajero AS (
        SELECT COUNT(*)::integer AS total
        FROM reservas
        WHERE pasajero_id = p_usuario_id AND estado = 'Completada'),
    reputacion AS (
        SELECT ROUND(AVG(estrellas)::numeric, 2) AS promedio, COUNT(*)::integer AS total
        FROM calificaciones
        WHERE evaluado_id = p_usuario_id)
    SELECT conductor.total,
           pasajero.total,
           conductor.total + pasajero.total,
           COALESCE(reputacion.promedio, 0),
           reputacion.total
    FROM conductor, pasajero, reputacion;
$$;

CREATE OR REPLACE FUNCTION fn_reporte_viajes_por_destino(p_desde timestamptz, p_hasta timestamptz)
RETURNS TABLE (
    destino varchar,
    viajes_publicados integer,
    viajes_completados integer,
    viajes_cancelados integer,
    asientos_ofrecidos integer,
    asientos_reservados integer,
    ocupacion_porcentaje numeric)
LANGUAGE sql
STABLE
AS $$
    SELECT v.destino::varchar,
           COUNT(*)::integer,
           COUNT(*) FILTER (WHERE v.estado = 'Completado')::integer,
           COUNT(*) FILTER (WHERE v.estado = 'Cancelado')::integer,
           SUM(v.asientos_ofrecidos)::integer,
           SUM(v.asientos_ofrecidos - v.asientos_disponibles)::integer,
           COALESCE(ROUND(100.0 * SUM(v.asientos_ofrecidos - v.asientos_disponibles)
                          / NULLIF(SUM(v.asientos_ofrecidos), 0), 1), 0)
    FROM viajes v
    WHERE v.estado <> 'Borrador'
      AND v.fecha_salida >= p_desde
      AND v.fecha_salida < p_hasta
    GROUP BY v.destino
    ORDER BY 2 DESC, 1;
$$;

CREATE OR REPLACE FUNCTION fn_ranking_conductores(p_limite integer DEFAULT 10)
RETURNS TABLE (
    conductor_id uuid,
    nombre_completo varchar,
    viajes_completados integer,
    pasajeros_llevados integer,
    calificacion_promedio numeric,
    total_calificaciones integer)
LANGUAGE sql
STABLE
AS $$
    SELECT u.id,
           u.nombre_completo::varchar,
           COUNT(DISTINCT v.id)::integer,
           COALESCE(SUM(r.asientos), 0)::integer,
           u.calificacion_promedio,
           u.total_calificaciones
    FROM usuarios u
    JOIN viajes v ON v.conductor_id = u.id AND v.estado = 'Completado'
    LEFT JOIN reservas r ON r.viaje_id = v.id AND r.estado = 'Completada'
    WHERE u.activo
    GROUP BY u.id, u.nombre_completo, u.calificacion_promedio, u.total_calificaciones
    ORDER BY u.calificacion_promedio DESC, 3 DESC, 2
    LIMIT GREATEST(LEAST(COALESCE(p_limite, 10), 50), 1);
$$;

CREATE OR REPLACE PROCEDURE sp_limpiar_ubicaciones_viajes_cerrados(INOUT p_filas integer DEFAULT NULL)
LANGUAGE plpgsql
AS $$
DECLARE
    v_estado text;
    v_mensaje text;
    v_detalle text;
BEGIN
    BEGIN
        UPDATE viajes
           SET ubicacion_latitud = NULL,
               ubicacion_longitud = NULL,
               ubicacion_actualizada_en = NULL
         WHERE estado IN ('Completado', 'Cancelado')
           AND (ubicacion_latitud IS NOT NULL
                OR ubicacion_longitud IS NOT NULL
                OR ubicacion_actualizada_en IS NOT NULL);
        GET DIAGNOSTICS p_filas = ROW_COUNT;
    EXCEPTION
        WHEN OTHERS THEN
            -- Equivalente a try/catch: el bloque se deshace completo y se informa el error.
            GET STACKED DIAGNOSTICS v_estado = RETURNED_SQLSTATE,
                                    v_mensaje = MESSAGE_TEXT,
                                    v_detalle = PG_EXCEPTION_DETAIL;
            RAISE EXCEPTION USING
                ERRCODE = v_estado,
                MESSAGE = format('No se pudieron limpiar las ubicaciones: %s', v_mensaje),
                DETAIL = coalesce(nullif(v_detalle, ''), format('Código de error de PostgreSQL: %s.', v_estado)),
                HINT = 'No se modificó ningún viaje: la operación se deshizo completa.';
    END;

    RAISE NOTICE 'Ubicaciones borradas de % viajes cerrados.', p_filas;
END;
$$;

CREATE OR REPLACE PROCEDURE sp_depurar_registros_expirados(
    p_dias integer DEFAULT 30,
    INOUT p_tokens integer DEFAULT NULL,
    INOUT p_codigos integer DEFAULT NULL)
LANGUAGE plpgsql
AS $$
DECLARE
    v_limite timestamptz;
    v_estado text;
    v_mensaje text;
    v_detalle text;
BEGIN
    IF p_dias IS NULL OR p_dias < 1 THEN
        RAISE EXCEPTION USING
            ERRCODE = 'invalid_parameter_value',
            MESSAGE = format('p_dias debe ser al menos 1 (se recibió %s)', coalesce(p_dias::text, 'NULL'));
    END IF;
    v_limite := now() - make_interval(days => p_dias);

    BEGIN
        DELETE FROM refresh_tokens
         WHERE expira_en < v_limite
            OR (revocado_en IS NOT NULL AND revocado_en < v_limite);
        GET DIAGNOSTICS p_tokens = ROW_COUNT;

        DELETE FROM codigos_verificacion
         WHERE expira_en < v_limite;
        GET DIAGNOSTICS p_codigos = ROW_COUNT;
    EXCEPTION
        WHEN OTHERS THEN
            -- Equivalente a try/catch: se deshacen los dos DELETE (todo o nada) y se informa el error.
            GET STACKED DIAGNOSTICS v_estado = RETURNED_SQLSTATE,
                                    v_mensaje = MESSAGE_TEXT,
                                    v_detalle = PG_EXCEPTION_DETAIL;
            RAISE EXCEPTION USING
                ERRCODE = v_estado,
                MESSAGE = format('No se pudieron depurar los registros expirados: %s', v_mensaje),
                DETAIL = coalesce(nullif(v_detalle, ''), format('Código de error de PostgreSQL: %s.', v_estado)),
                HINT = 'No se borró nada: la operación se deshizo completa.';
    END;

    RAISE NOTICE 'Depuración: % sesiones y % códigos eliminados (más de % días).', p_tokens, p_codigos, p_dias;
END;
$$;

INSERT INTO __ef_migrations_history (migration_id, product_version)
VALUES ('20261201015154_Sprint5_ProcedimientosAlmacenados', '9.0.19');

COMMIT;

