using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KARider.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// T-13 (Sprint 5): procedimientos almacenados y funciones de PostgreSQL para reportes y mantenimiento.
    /// No cambia tablas ni datos: solo agrega objetos de consulta (funciones de solo lectura, STABLE) y dos
    /// procedimientos de mantenimiento que únicamente se ejecutan cuando alguien los llama con CALL.
    /// Las reglas de negocio siguen en el dominio (arquitectura limpia); la base solo resume y depura datos.
    /// Script equivalente para Neon: database/sprint5_procedimientos_almacenados.sql.
    /// </summary>
    public partial class Sprint5_ProcedimientosAlmacenados : Migration
    {
        /// <summary>Resumen del aporte de combustible de un viaje (reservas confirmadas o completadas).</summary>
        internal const string FnResumenAportesViaje = """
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
            """;

        /// <summary>Viajes completados como conductor y como pasajero, y la reputación del usuario.</summary>
        internal const string FnEstadisticasUsuario = """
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
            """;

        /// <summary>Reporte de viajes por destino en un rango de fechas (sin borradores).</summary>
        internal const string FnReporteViajesPorDestino = """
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
            """;

        /// <summary>Conductores con más viajes completados y mejor calificación (máximo 50).</summary>
        internal const string FnRankingConductores = """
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
            """;

        /// <summary>
        /// Privacidad (regla 1 de HU-08): borra la última ubicación de los viajes ya completados o cancelados.
        /// El dominio ya la borra al cerrar un viaje; este procedimiento limpia los que hayan quedado.
        /// </summary>
        internal const string SpLimpiarUbicaciones = """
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
            """;

        /// <summary>
        /// Mantenimiento: elimina sesiones (refresh tokens) y códigos de verificación vencidos o revocados
        /// hace más de <c>p_dias</c> días. Nunca toca sesiones vigentes. Si algo falla, no se borra nada.
        /// </summary>
        internal const string SpDepurarRegistrosExpirados = """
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
            """;

        internal static readonly string[] Objetos =
        [
            FnResumenAportesViaje,
            FnEstadisticasUsuario,
            FnReporteViajesPorDestino,
            FnRankingConductores,
            SpLimpiarUbicaciones,
            SpDepurarRegistrosExpirados,
        ];

        internal const string Eliminar = """
            DROP PROCEDURE IF EXISTS sp_depurar_registros_expirados(integer, integer, integer);
            DROP PROCEDURE IF EXISTS sp_limpiar_ubicaciones_viajes_cerrados(integer);
            DROP FUNCTION IF EXISTS fn_ranking_conductores(integer);
            DROP FUNCTION IF EXISTS fn_reporte_viajes_por_destino(timestamptz, timestamptz);
            DROP FUNCTION IF EXISTS fn_estadisticas_usuario(uuid);
            DROP FUNCTION IF EXISTS fn_resumen_aportes_viaje(uuid);
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var sql in Objetos)
            {
                migrationBuilder.Sql(sql);
            }
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Eliminar);
        }
    }
}
