-- =============================================================================
-- Reversión manual (solo desarrollo/pruebas) de 20261201015154_Sprint5_ProcedimientosAlmacenados.
-- La forma recomendada es la nativa de EF Core:
--   dotnet ef database update Sprint4_CoordenadasRealesPuntosEncuentro -p src/KARider.Infrastructure -s src/KARider.API
-- Este script existe para bases donde no se tenga el SDK de .NET (p. ej. el SQL Editor de Neon).
-- Solo elimina los procedimientos y funciones; no toca tablas ni datos.
-- =============================================================================
START TRANSACTION;
DROP PROCEDURE IF EXISTS sp_depurar_registros_expirados(integer, integer, integer);
DROP PROCEDURE IF EXISTS sp_limpiar_ubicaciones_viajes_cerrados(integer);
DROP FUNCTION IF EXISTS fn_ranking_conductores(integer);
DROP FUNCTION IF EXISTS fn_reporte_viajes_por_destino(timestamptz, timestamptz);
DROP FUNCTION IF EXISTS fn_estadisticas_usuario(uuid);
DROP FUNCTION IF EXISTS fn_resumen_aportes_viaje(uuid);
DELETE FROM __ef_migrations_history WHERE migration_id = '20261201015154_Sprint5_ProcedimientosAlmacenados';
COMMIT;
