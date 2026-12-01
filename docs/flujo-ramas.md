# Flujo de ramas (GitFlow) y Pull Requests

Aplica igual a **KARider-back** y **KARider-front**.

## Ramas

| Rama | Para qué | Sale de | Se integra a | Despliega |
|---|---|---|---|---|
| `main` | Código en producción | — | — | **Sí** (único origen de producción) |
| `develop` | Integración del siguiente lanzamiento | — | `main` (vía PR de lanzamiento) | No |
| `feature/<nombre>-Sprint<N>-<clave>-<tema>` | Funcionalidad nueva | `develop` | `develop` | No |
| `bugfix/<nombre>-Sprint<N>-<clave>-<tema>` | Corrección no urgente | `develop` | `develop` | No |
| `docs/<nombre>-Sprint<N>-<clave>-<tema>` | Solo documentación | `develop` | `develop` | No |
| `hotfix/<nombre>-Sprint<N>-<clave>-<tema>` | Corrección urgente de producción | `main` | `main` **y** `develop` | Sí, al llegar a `main` |
| `release/<versión>` | Estabilizar un lanzamiento grande (opcional) | `develop` | `main` y `develop` | Sí, al llegar a `main` |
| `sprint/Sprint<N>` | Integración de un sprint (solo se usó en los Sprints 1 y 2) | `develop` | `develop` | No |

- `<nombre>`: quien hace el trabajo, en minúsculas y sin acentos (`kazumi`, `arleth`, `rocio`).
- `<N>`: el sprint del backlog (`Backlog_KARider_EquipoG3_Final.xlsx`), del 1 al 5.
- `<clave>`: la historia de usuario (`HU08`; si son varias, `HU06-HU07-HU08`) o la tarea técnica del
  backlog (`T07`).
- `<tema>`: en minúsculas, con guiones y sin acentos, espacios, paréntesis ni guiones bajos.

Ejemplos: `feature/kazumi-Sprint4-HU08-mapa-ruta-real`, `bugfix/kazumi-Sprint5-HU20-fecha-hora-ipad`,
`feature/arleth-Sprint2-T03-calidad-codigo`, `hotfix/kazumi-Sprint4-T07-eliminar-workflow-duplicado-azure`.

### Sprints del backlog

| Sprint | Semanas | Entregas |
|---|---|---|
| Sprint 1 | 28/09/2026 al 09/10/2026 | 1 y 2 |
| Sprint 2 | 12/10/2026 al 23/10/2026 | 3 y 4 |
| Sprint 3 | 26/10/2026 al 06/11/2026 | 5 y 6 |
| Sprint 4 | 09/11/2026 al 20/11/2026 | 7 y 8 |
| Sprint 5 | 23/11/2026 al 04/12/2026 | 9 y 10 |

El 29/11/2026 se renombraron las ramas anteriores a esta convención (algunas usaban otra numeración de
sprints, del 8 al 15, o tenían errores de escritura). Los PR ya fusionados conservan en su historial el
nombre que tenía la rama en ese momento; GitHub redirige el nombre viejo al nuevo.

## Ciclo

1. Crear la rama desde `develop` actualizado (`git switch develop && git pull && git switch -c feature/...`).
2. Commits con [Conventional Commits](https://www.conventionalcommits.org/es/): `feat(viajes): ...`, `fix(auth): ...`.
3. Abrir PR hacia `develop` con la plantilla. CI (lint, pruebas, build) y SonarCloud deben quedar en verde,
   con al menos **1 aprobación** de un compañero.
4. Fusionar con **merge commit** (conserva cada commit con su autor). **No borrar la rama** al fusionar:
   el equipo las conserva como evidencia del trabajo por sprint.
5. Lanzamiento: PR `develop → main` (opcionalmente pasando por `release/<versión>`). Al fusionar en `main`
   se despliega a producción automáticamente.
6. Si se arregla algo directo en producción (`hotfix/*` → `main`), abrir de inmediato el PR `main → develop`
   para que no se pierda en el siguiente lanzamiento.

## Reglas

- Nada de commits directos a `main` ni a `develop`: todo entra por PR (protección de ramas).
- No desactivar validaciones para que un PR pase: se corrige el código o la prueba.
- Los cambios de contrato de API se hacen en ambos repos y se fusionan juntos (primero el backend).
- Las migraciones de base de datos van en el mismo PR que el cambio del modelo, con su script en `database/`.
