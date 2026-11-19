# ms-logistica-entrega — Guía de trabajo

Microservicio del sistema NUR-TRICENTER. BC6 — Logística de Entrega. Subdominio
genérico. La especificación de este servicio es `docs/DESIGN.md`; lo transversal lo fija la raíz
(`../../CLAUDE.md`, `../../REGLAS-MINIMAS.md`).

## Jerarquía documental

**Antes que esta guía rige `../../CLAUDE.md`** (la guía común del repositorio) junto con
`../../REGLAS-MINIMAS.md` y el catálogo de eventos de `../../ESTADO-IMPLEMENTACION.md` §5.
Esta guía describe solo el interior de este microservicio y no puede contradecirlas (G1).

| Archivo | Qué es |
|---|---|
| `docs/DESIGN.md` | La especificación de este microservicio. §21 describe la fase del Módulo 5 (broker, Outbox, Gateway, Consul, JWT) |
| `../../INCOHERENCIAS.md` | El registro único de contradicciones de todo el repositorio |
| `../../odd/tasks/plan-adecuacion.md` | El plan vivo: specs, partes y log de decisiones |

`DESIGN.md` manda sobre el código de este servicio. Si el código lo contradice, es una
incoherencia: se corrige uno de los dos, nunca quedan distintos (G3).

## Protocolo de incoherencias — PARADA OBLIGATORIA

Si detectas una contradicción entre la raíz (`REGLAS-MINIMAS.md`, el catálogo), `docs/DESIGN.md`
y/o el código:

1. NO la resuelvas por tu cuenta. NO elijas la opción que te parezca mejor.
2. NO sigas escribiendo código que dependa del punto en disputa.
3. Añade una entrada a `../../INCOHERENCIAS.md` con el formato de su plantilla, el siguiente
   `INC-<n>` y el estado ABIERTA.
4. Dímelo en la respuesta, en la primera línea, empezando por `⚠ INC-<n>`.
5. Si puedes seguir con otra parte que no dependa de eso, sigue y déjalo
   aislado. Si no, para y espera.

Solo el usuario decide una incoherencia. Cuando lo haga, se anota su decisión en la entrada.

## Reglas no negociables

- **Modelo rico.** Ningún setter público en el dominio. Nada de clases con solo
  propiedades y la lógica en el handler: eso es el modelo anémico y es lo que
  la Actividad 3 penaliza.
- **Las invariantes viven donde dice §6 de docs/DESIGN.md**, que para cada una
  indica si es del agregado, del VO, de la entidad hija o del handler. No se
  mueven de sitio. Cada comprobación cita su código: `// I4 (RN-16)`.
- **Los códigos no se inventan ni se renumeran.** RN-xx y HU-xx salen de
  `../../CASO-DE-ESTUDIO.md` y de `docs/DESIGN.md` §4; I1–I15 de docs/DESIGN.md §6 (las de orquestación, en §6.2). Si falta uno, es una incoherencia.
- **Regla de dependencias:** Domain ← Application ← Infrastructure ← WebApi.
  `Domain` referencia únicamente `Joseco.DDD.Core`; nada de EF Core, HTTP ni
  MediatR, salvo los `record : DomainEvent`.
- **Errores.** Los agregados lanzan `DomainException(Error)` con un `Error` del
  catálogo de docs/DESIGN.md §13 y el `ErrorType` exacto que ahí se declara
  (DESIGN.md §13). Nunca excepciones nativas de .NET desde Domain, nunca un
  código inventado, y **nunca se copia el ErrorType de un código parecido**.
  Desde `Domain` solo salen `Validation` y `Conflict`.
- **Nunca `Parse`, siempre `TryParse`** (DESIGN.md §13). Ninguna
  conversión de texto a enum, número, `Guid` o fecha —binding de un DTO,
  mapeo de un evento entrante, lectura de configuración— puede lanzar una
  excepción nativa. `Enum.Parse<T>(...)` sin guarda devuelve **500** donde
  debía devolver 400. La conversión fallida lanza `DomainException` con
  código de catálogo.
- **Colecciones**: campo privado `_paradas` + `IReadOnlyCollection<T>` público.
- **Idempotencia** en el único endpoint de integración entrante (I12).
- Un caso de uso, una carpeta, con su Command y su Handler.

## Joseco.DDD.Core

Las trampas de la API real del paquete (resumen; la guía común repite lo esencial en
`../../CLAUDE.md` §6):

- NO existe `Error.Validation(...)`. Se usa el constructor:
  `new Error(codigo, mensaje, ErrorType.Validation, args)`.
- `DomainEvent.OccuredOn` va con una sola `r` y usa `DateTime.Now` (hora
  local). Por eso **ningún evento de integración usa `OccuredOn`**: su marca
  temporal es el instante UTC del `TimeProvider` inyectado (S21, INC-9, INC-21;
  `DESIGN.md` §9). `DateTime.UtcNow` solo se admite en metadatos de
  infraestructura (`ocurrido_en` del outbox, `RecibidoEn` del inbox).
- `Entity(Guid.Empty)` lanza `ArgumentException`, no `DomainException`. Por eso
  **ningún `Guid` externo llega al constructor de un agregado**: se genera con
  `Guid.NewGuid()` dentro del factory (INC-S2).
- `IRepository<T>` solo tiene `GetByIdAsync` y `AddAsync`. Lo demás va en
  `IRepartidorRepository`, declarada en Domain.
- `builder.Ignore(x => x.DomainEvents)` en la configuración de cada agregado.
- Los agregados lanzan, no devuelven `Result`. No mezcles los dos estilos.

## Reglas propias de BC6

**Dos agregados, y solo dos:** `RutaEntrega` —con `ParadaEntrega` como entidad
hija— y `Repartidor`. `PaqueteRecibido` **no es un agregado**: es un read model
que no hereda de `Entity` y no se accede por `IRepository<T>` (§5.2, §9.4).

**Cinco invariantes NO viven en el agregado**, y no es un olvido (§6.2):

| Código | Vive en | Por qué |
|---|---|---|
| I2 (capacidad) | `CrearRutaCommandHandler` | Compara contra el vehículo de otro agregado |
| I9 | `CrearRutaCommandHandler` + `ReponerPaquetesAlCancelarRutaPolicy` | Es una pregunta sobre el pool completo de paquetes |
| I10 | `CrearRutaCommandHandler` | La fecha del lote vive en el read model |
| I11 | `CrearRutaCommandHandler` + índice único filtrado | Es una consulta sobre la tabla `rutas` entera |
| I12 | `PaqueteRecibidoStore.UpsertAsync` | Es propiedad del adaptador de persistencia |

Sus objetos `Error` **sí** se declaran en `Domain` (`RutaErrors`): el
vocabulario del error es vocabulario de dominio (§6.2, DESIGN.md §13).

**`PARADA_NO_ENCONTRADA` es `Validation` → 400, nunca `NotFound`:** la lanza el
agregado cuando el `paradaId` no está dentro de sus límites, y eso es una
precondición del comando, no una búsqueda. `RUTA_NO_ENCONTRADA` y
`REPARTIDOR_NO_ENCONTRADO` sí son búsquedas de raíz (`NotFound`). Desde S27 el
middleware responde 400 a todo `NotFound`: el 404 queda solo para un path que no existe.

**I5 se garantiza anulando el otro VO.** `ConfirmarEntrega` asigna la constancia
**y pone `Incidencia = null`**; `ReportarIncidencia` hace lo simétrico. Es la
mitad que impide dejar las dos pobladas, y no es una convención.

**BC6 publica los dos eventos que más se han roto en el resto del sistema.**
`EntregaConfirmada` lleva la constancia como objeto **ANIDADO**, con
`coordenadasConfirmacion` presente aunque valga `null`.
`IncidenciaEntregaRegistrada` lleva **`urlFoto`**: son diez campos, no nueve.
Ninguno se aplana, y cada evento publicado lleva su test de contrato (§13.3).

**BC6 no geocodifica.** Las coordenadas llegan resueltas desde BC4 y
`DireccionGeo` las exige (`DIRECCION_COORDENADAS_REQUERIDAS`). De HU-38, BC6
implementa el cálculo del recorrido: haversine + vecino más cercano dentro de
`RutaEntrega.Optimizar(origen)` (§4.1, §12.4).

**Los miembros de `TipoConstancia` y `MotivoIncidencia` van en
`SCREAMING_SNAKE_CASE`**, igual que el contrato: el binding multipart no pasa por
`JsonStringEnumConverter` y `motivo=DIRECCION_NO_ENCONTRADA` no casaría con
`DireccionNoEncontrada` ni ignorando mayúsculas (§5.5, §11.4).

**I12 ignora el duplicado, no hace last-write-wins.** Sobrescribir devolvería a
`POR_ASIGNAR` un paquete ya dentro de una ruta y permitiría asignarlo dos veces,
violando I9 en silencio (§9.3).

## Cómo trabajamos

- Fases en orden. Ninguna empieza si la anterior no compila y no pasa tests.
- El trabajo actual sigue el plan de adecuación (`../../odd/tasks/plan-adecuacion.md`): cada
  tarea cita su spec y registra RED/GREEN en el Log.
- Antes de escribir código de una fase, propón el plan y espera aprobación.
- Al terminar un bloque: `dotnet build` y `dotnet test`.
- No ejecutes `git commit` ni `git push`. Prepara el mensaje y para.
- No ejecutes nada que borre datos o migraciones.

## Stack

- .NET 10 (`net10.0`) · C# 13
- `Joseco.DDD.Core` 1.0.2
- MediatR **12.5.0** (CQRS) — versión pineada, no la subas: 13+ exige
  licencia y avisa en cada build (INC-S3)
- EF Core 10 · PostgreSQL 16 · xUnit · Swashbuckle

## Estructura

```
src/Logistica.Domain          RutaEntrega, ParadaEntrega, Repartidor, VOs,
                              eventos, errores
src/Logistica.Application     commands, queries (records), handlers, policies,
                              IntegrationEvents/, PaquetesRecibidos/, puertos
src/Logistica.Infrastructure  DbContext, configuraciones, repositorios, Queries/,
                              UnitOfWork, storage de evidencias, publicador
src/Logistica.WebApi          controllers, Program.cs, middleware de excepciones
tests/Logistica.Domain.Tests       un test por invariante de dominio
tests/Logistica.Application.Tests  orquestación, políticas, contratos
```

## Pruebas (módulo 4)

La estrategia es el §15 de `docs/DESIGN.md` (estrategia de pruebas del servicio). Cuatro niveles:
unit (Domain + Application con fakes, y serialización de eventos), integración por flujos contra
PostgreSQL real con Testcontainers, y contrato con Pact (message pacts).

- Los tests **se generan y se verifican solo con los orquestadores**: `/unit-tests`,
  `/integration-tests`, `/contract-tests`. Cada uno delega en un agente que escribe y otro que
  verifica sin editar; las reglas de cada nivel están en `.claude/rules/*-tests.md`.
- **Un test nunca se hace pasar tocando `src/`.** Si revela una contradicción con `DESIGN.md`,
  se aplica el protocolo de incoherencias de arriba.
- Aserciones con `Assert` de xUnit. Nada de FluentAssertions (INC-S38).
- Cada test lleva `[Trait("Capa", "Unit" | "Integracion" | "Contrato")]`; los de integración,
  además, `[Trait("Flujo", "F<n>-<nombre>")]` según §15.4 de `DESIGN.md`.
- Estado de avance: el `## Log` del plan de adecuación. Cobertura: `docs/testing/coverage/`, que
  genera `scripts/test-cobertura.ps1` (carpeta ignorada por git).
- Si la herramienta `mcp__codegraph__codegraph_explore` está disponible, úsala para localizar
  código y dependencias antes de recorrer archivos.

## Comandos

```
dotnet build
dotnet test
dotnet test --filter Capa=Unit
dotnet test --filter Capa=Integracion          # requiere Docker
dotnet test --filter Capa=Contrato
powershell -File scripts/test-cobertura.ps1    # reporte en docs/testing/coverage/
dotnet run --project src/Logistica.WebApi     # http://localhost:5060/swagger
dotnet ef migrations add <Nombre> --project src/Logistica.Infrastructure --startup-project src/Logistica.WebApi
dotnet format
```

`docker compose up -d` levanta `logistica_db` (PostgreSQL, base `logistica_db`, puerto host
5436) y `logistica_api`. La API escucha en **5060**.

## Commits

Conventional commits en español, imperativo, sin punto final.
`feat(dominio): agregar guard de I8 al optimizar la ruta`
Tipos: feat · fix · test · refactor · docs · chore
