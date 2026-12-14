# ms-logistica-entrega — Guía de trabajo

Microservicio **BC6 — Logística de Entrega** del sistema NUR-TRICENTER (subdominio genérico):
recibe los paquetes listos de BC5, arma y optimiza las rutas de los repartidores y registra la
constancia o la incidencia de cada entrega.

| Dato | Valor |
|---|---|
| Puerto | **5060** (API) · PostgreSQL `logistica_db` en el puerto host 5436 |
| Consul | `ms-logistica`; el gateway lo expone bajo `/logistica/**` |
| Cola RabbitMQ | `ms-logistica.eventos` (DLQ `ms-logistica.eventos.dlq`) sobre el exchange `nurtricenter.events` |
| Consume | `paquetes.listos` (BC5), `contrato.cancelado` (BC3), `calendario.cancelado` (BC4) |
| Publica | `ruta.optimizada`, `entrega.confirmada`, `incidencia_entrega.registrada` |

## 1. Fuentes de verdad

| Fuente | Qué es |
|---|---|
| Este `CLAUDE.md` | Reglas comunes del sistema que aplican a este servicio (§5) y reglas de trabajo |
| `docs/DESIGN.md` | Cómo está hecho el servicio hoy (21 secciones): dominio, invariantes (§6), eventos (§9), API (§11), errores (§13), persistencia (§14), pruebas (§15), decisiones (§18) y desviaciones (§19) |
| El código | La verdad cuando un documento lo contradice (G3): se corrige uno de los dos, nunca quedan distintos |
| `INCOHERENCIAS.md` (raíz del repo `nurtricenter-sistema-mod-6`) | Registro global de contradicciones. No existe hasta que se registra la primera (§4) |

Los contratos de los eventos vienen del catálogo de eventos del sistema; `docs/DESIGN.md` §9 dice qué
hace BC6 con cada uno. Un contrato cambia primero en el catálogo, después en el productor y por último
en los consumidores (G2).

## 2. Comandos

```
dotnet build
dotnet test                                     # suite completa (integración necesita Docker)
dotnet test --filter Capa=Unit
dotnet test --filter Capa=Contrato
dotnet test --filter Capa=Integracion           # Testcontainers, requiere Docker
powershell -File scripts/test-cobertura.ps1     # reporte en docs/testing/coverage/
dotnet run --project src/Logistica.WebApi       # http://localhost:5060/swagger
dotnet ef migrations add <Nombre> --project src/Logistica.Infrastructure --startup-project src/Logistica.WebApi
docker compose up -d --build                    # necesita la red nurtricenter_net del repositorio ms-api-gateway
npm install && dotnet tool restore              # hooks de Husky (pre-commit, commit-msg, pre-push) y tools fijadas
dotnet format Logistica.slnx --verify-no-changes  # lo que verifica el CI: tabs y .editorconfig
```

Indentación con **tabs** y finales de línea LF (`.editorconfig`); IDE0055 rompe el build. CI en
`.github/workflows/ci.yml` (formato, build, tests y SonarCloud).

## 3. Capas y estructura

Domain ← Application ← Infrastructure ← WebApi. `Domain` referencia solo `Joseco.DDD.Core` (salvo
los `record : DomainEvent`); Application no usa EF Core.

```
src/Logistica.Domain          RutaEntrega, ParadaEntrega, Repartidor, VOs, eventos, errores
src/Logistica.Application     commands, queries (records), handlers, policies, IntegrationEvents/, puertos
src/Logistica.Infrastructure  DbContext, configuraciones, repositorios, Queries/, UnitOfWork, outbox/inbox, evidencias
src/Logistica.WebApi          controllers, Program.cs, middleware de errores, /health
tests/Logistica.Domain.Tests | Application.Tests | IntegrationTests | ContractTests
```

Stack: .NET 10 · C# 13 · `Joseco.DDD.Core` 1.0.2 · MediatR **12.5.0** (pineado: desde la 13 exige
licencia) · EF Core 10 · PostgreSQL 16 · RabbitMQ · xUnit · PactNet 5.

### Joseco.DDD.Core

- No existe `Error.Validation(...)`: se usa `new Error(codigo, mensaje, ErrorType.X)`.
- Los agregados lanzan `DomainException(Error)` con el código del catálogo de `DESIGN.md` §13 y su
  `ErrorType` exacto; desde Domain solo salen `Validation` y `Conflict`. Los agregados lanzan, no
  devuelven `Result`.
- `Entity(Guid.Empty)` lanza `ArgumentException`: ningún `Guid` externo entra al constructor de un
  agregado; se genera con `Guid.NewGuid()` dentro del factory.
- `DomainEvent.OccuredOn` usa `DateTime.Now`: ningún evento de integración lo usa. Su marca temporal
  es el instante UTC del `TimeProvider` inyectado (D7). `DateTime.UtcNow` solo se admite en metadatos
  de infraestructura (`ocurrido_en` del outbox, `RecibidoEn` del inbox).
- `IRepository<T>` solo tiene `GetByIdAsync` y `AddAsync`; lo demás va en interfaces propias de Domain.
- EF: `builder.Ignore(x => x.DomainEvents)` en cada agregado y colecciones privadas mapeadas por
  string (`"_paradas"`).
- Los handlers de query viven en `Infrastructure/Queries/` y el record de la query en Application (A2).
  Las consultas comparan el id tipado completo, nunca `.Value`, y las lecturas van con `AsNoTracking()`.
- `UnitOfWork.CommitAsync` publica los eventos de dominio por MediatR **antes** de `SaveChanges`.

## 4. Cómo trabajamos

- **Plan antes de código.** Todo cambio que no sea trivial se propone como plan concreto (qué regla,
  qué archivos, qué tests) y se espera la aprobación del usuario.
- **Test primero.** Para cada regla: test en rojo observado (RED), implementación, test en verde
  (GREEN). Se informa la evidencia de RED y GREEN.
- **Un test nunca se hace pasar tocando `src/`.** Si revela una contradicción con `DESIGN.md`, se aplica
  el protocolo de incoherencias.
- **La documentación se actualiza en el mismo cambio que el código** (`docs/DESIGN.md`, README).
- **Al cerrar un bloque**: `dotnet build` y `dotnet test`. Se informa el resultado real, incluido lo que
  no se pudo probar.
- **Commits** solo cuando el usuario lo pide (`settings.json` además pide confirmación). Conventional
  Commits en español, en imperativo y sin punto final, sin atribución de IA:
  `feat(logistica): proteger las evidencias de entrega`. Tipos: feat · fix · test · refactor · docs · chore.
- **Nunca** `git push`, `git reset --hard`, `dotnet ef migrations remove` ni borrados de datos.
- Si `mcp__codegraph__codegraph_explore` está disponible, se usa para localizar código antes de
  recorrer archivos.

### Protocolo de incoherencias — parada obligatoria

Si dos fuentes se contradicen (este `CLAUDE.md`, `docs/DESIGN.md`, el código):

1. No la resuelvas por tu cuenta ni elijas la opción que te parezca mejor.
2. No escribas código que dependa del punto en disputa. Si podés avanzar con otra parte, seguí y dejalo
   aislado.
3. Registrala con `/incoherencia <descripción>`: crea el `INCOHERENCIAS.md` global del repositorio de sistema `nurtricenter-sistema-mod-6` (clonado al lado de este: `../nurtricenter-sistema-mod-6/INCOHERENCIAS.md`)
   con la primera entrada (`INC-1`) y agrega las siguientes con estado `ABIERTA`.
4. Empezá la respuesta con `⚠ INC-<n>`, con las opciones y tu recomendación.
5. Solo el usuario decide. Cuando decida, se anota su decisión y la entrada pasa a `RESUELTA`.

`/verificar-coherencia` audita el repositorio (grep de `chequeos-reglas.ps1` más el agente de solo
lectura `auditor-coherencia`), muestra las candidatas y solo registra las que el usuario confirma.

Hooks de `.claude/`: `incoherencias-abiertas` (al abrir sesión lista las `ABIERTA`),
`chequeos-reglas` (después de cada `Edit`/`Write`: reloj real en Domain/Application, `Parse`,
201/204/422; avisa y no bloquea; `-Todos` revisa todo el repositorio), `guardian-capas` (bloquea
dependencias prohibidas en Domain), `bloquear-destructivos` y `cierre-de-turno` (formatea, compila,
corre los unit tests y recuerda las incoherencias abiertas).

## 5. Reglas comunes del sistema

**Gobierno (G).** G1: lo transversal tiene una sola fuente de verdad (`REGLAS-MINIMAS.md` y el catálogo de
eventos); los documentos del servicio no pueden contradecirla. G2: un contrato de integración cambia en orden catálogo → productor → consumidores.
G3: el código es la verdad cuando un documento lo contradice.

**Arquitectura (A).**
- A1: las dependencias apuntan hacia adentro; Domain no importa ORM, web, broker ni serialización.
- A2: Application libre de EF Core (query en Application, handler en Infrastructure).
- A3: eventos de dominio e integración separados; la traducción ocurre en el borde, nunca en el agregado.
- A4: sin HTTP síncrono entre servicios (los clientes HTTP de los tests Pact están permitidos).
- A5: todo éxito es **200 con cuerpo JSON** (nunca 201 ni 204); una creación o un comando devuelven el
  recurso como lo devuelve su GET. Toda respuesta es JSON en camelCase, también `/health`. Excepciones
  documentadas: el archivo de una evidencia y el mapa HTML.

**DDD (D).**
- D1: invariantes dentro del agregado, antes de mutar, citando su código (`// I4 (RN-16)`).
- D2: todo fallo de negocio esperable es 400 o 409, nunca 500. **Nunca `Parse`, siempre `TryParse`** con
  la petición, el payload de un evento y la configuración (salvo la configuración que falla rápido al
  arrancar y las conversiones de EF de valores escritos por el propio servicio). Cada error de negocio
  tiene un código único y un mensaje en español con tilde. No se usa 422.
- D3: un agregado por transacción; lo que toca a otro viaja por evento.
- D4: cada regla del caso vive solo en su BC dueño (BC6: rutas con geolocalización y constancia de entrega).
- D5: todo cambio de estado que otro BC necesita conocer emite un evento.
- D6: nunca se inventa un dato faltante (`Guid.Empty`, coordenadas por defecto). Excepción vigente:
  `paquetes.listos` puede traer las coordenadas por defecto de producción, la zona `"Sin zona"` y la ciudad
  fija `"Santa Cruz de la Sierra"` (`DESIGN.md` §19.5, §21.7).
- D7: el «hoy» del negocio se calcula en `America/La_Paz` con `TimeProvider` inyectado, nunca con
  `DateTime.Now`/`UtcNow` en Domain o Application.
- D8: todo lo que se crea o modifica guarda `fecha_creacion` y `fecha_modificacion` como instante
  (`timestamptz`); las fija la capa de persistencia y se devuelven en UTC-4 con `-04:00`.

**Errores (D2.1).** Todo error responde `{ "codigo": "...", "mensaje": "..." }`; los casos genéricos usan
los códigos y mensajes de `WebApi/Middleware/ErroresGenericos.cs`, idénticos en todos los servicios, y
nunca el texto de una excepción.

| Caso | HTTP | Código |
|---|---|---|
| Regla de negocio o validación | 400 / 409 | código propio de `DESIGN.md` §13 |
| Id bien formado que no existe (ruta o cuerpo) | 400 | `<ENTIDAD>_NO_ENCONTRADO`/`_NO_ENCONTRADA` (`ErrorType.NotFound` ⇒ 400) |
| Id mal formado o vacío (sin restricciones `:guid`) | 400 | `ID_INVALIDO` |
| Cuerpo ilegible o campo con tipo incorrecto | 400 | `SOLICITUD_INVALIDA` |
| Valor rechazado por un VO (`ArgumentException`) | 400 | `VALOR_INVALIDO` |
| Longitud o rango excedido en la base | 400 | `DATO_FUERA_DE_RANGO` |
| Sin token o token inválido | 401 | `NO_AUTENTICADO` |
| Rol insuficiente, varios `rol` o recurso ajeno | 403 | `ACCESO_DENEGADO` |
| Path inexistente (solo eso) | 404 | `RECURSO_NO_ENCONTRADO` |
| Método no permitido | 405 | `METODO_NO_PERMITIDO` |
| Conflicto de datos / de concurrencia | 409 | `CONFLICTO_DE_DATOS` / `CONFLICTO_DE_CONCURRENCIA` |
| Cuerpo demasiado grande / Content-Type no soportado | 413 / 415 | `SOLICITUD_DEMASIADO_GRANDE` / `TIPO_DE_CONTENIDO_NO_SOPORTADO` |
| Base o broker inalcanzable | 503 | `SERVICIO_NO_DISPONIBLE` |
| Bug real del servidor | 500 | `ERROR_INTERNO`, mensaje fijo |

Ninguna entrada realista del cliente produce un 500, y eso se prueba con tests.

**Mensajería (M).**
- M1: exchange topic durable `nurtricenter.events`, routing keys `<entidad>.<participio>` en snake_case,
  una cola `<servicio>.eventos`.
- M2: DLX `nurtricenter.events.dlx` con una cola `<cola>.dlq`.
- M3: un fallo transitorio (incluida una carrera de concurrencia, `DbUpdateConcurrencyException`) se
  reintenta una vez y después va a la DLQ; un payload que viola el contrato
  (incluida una `DomainException`) va directo a la DLQ.
- M4: el Outbox se escribe en la misma transacción que el agregado y lo publica un relay con publisher
  confirms; `message_id` es el Id de la fila. El relay toma las filas con bloqueo de fila que salta las bloqueadas
  (cada fila la publica una sola réplica) y aparta una fila (`fallido_en`) tras 10 intentos fallidos con el
  broker disponible; una caída del broker no cuenta intentos.
- M5: el Inbox (`message_id` + efecto) se guarda en una sola transacción. M6: los manejadores además son
  idempotentes.
- M7: ids UUID en texto, fechas de negocio `YYYY-MM-DD` (los instantes de auditoría, timestamp ISO 8601), coordenadas como número; cada evento conserva el estilo de
  su productor (.NET camelCase, Python snake_case) y el consumidor tolera los dos.
- M8: todo evento tiene un consumidor con efecto o está marcado como informativo.

**Seguridad (S).**
- S1: el gateway es la única entrada pública. S2: el servicio vuelve a validar el JWT, con la
  autenticación activada por defecto. S3: cada endpoint declara sus roles (`admin`, `repartidor`,
  `paciente`), alineados con la matriz de roles del gateway.
- S4: con rol `paciente`, el servicio comprueba la pertenencia con el claim `paciente_id` (lo emite el
  gateway; sin él, 403). Con rol `repartidor`, la ruta debe ser del repartidor del claim `repartidor_id`
  (lo emite el gateway tras el vínculo del admin; sin él, 403) al iniciarla, confirmar o reportar una
  parada y leer la ruta, la del día o su mapa. El admin no se filtra.
- S5: las evidencias de entrega están siempre detrás de autenticación.
- S6: secreto, issuer y audience salen de `JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE`, con el secreto sin valor por defecto: los secretos salen del `.env` (no versionado; `.env.example` con marcadores) junto con las credenciales de RabbitMQ y de la base, y el servicio o el compose no arrancan si falta uno (R-8). `JWT_ISSUER` y `JWT_AUDIENCE` **no son secretos**: tienen valor por defecto (`nurtricenter-gateway`, `nurtricenter-api`) en el compose y en la configuración, deben ser iguales en el gateway y en los seis servicios y el `.env` puede sobrescribirlos. Solo `appsettings.Development.json` y los tests (`TokenDePrueba.Secreto`) llevan un secreto. Las credenciales de RabbitMQ tampoco tienen valor por defecto: con `RabbitMq:Habilitado=true`, sin `RabbitMq:UserName`/`Password` el servicio no arranca (`CredencialesRabbitMqTests`); `guest`/`guest` solo en `appsettings.Development.json`.
- S8: `FallbackPolicy` autenticada; solo `/health` es anónimo. Un token con más de un `rol` no tiene ninguno.

**Descubrimiento y salud (H).** H1: registro en Consul con el nombre que usa el gateway (cada instancia lo comprueba periódicamente y lo rehace si Consul lo perdió, R-1) y check sobre
`/health`. H2: `/health` comprueba la base y el broker y responde 200 o 503 con
`{estado, componentes[{nombre, estado}]}`. H3: `X-Correlation-Id` de punta a punta: se acepta si cumple
`^[A-Za-z0-9._-]{1,64}$` y si no se genera un GUID (nunca se rechaza); se devuelve en toda respuesta, errores incluidos;
cada fila del outbox guarda `correlation_id` (el del contexto; sin contexto, uno nuevo) y el relay lo publica como
propiedad AMQP `correlation_id` (fila anterior sin valor: su `message_id`); el consumidor toma el `correlation_id` del
mensaje (si falta, su `message_id`) como contexto del manejador; un job que escribe outbox abre uno nuevo por ejecución;
los logs de la petición y del mensaje lo incluyen (`DESIGN.md` §21.8).

**Clean Code y tests (K).**
- K1: lenguaje ubicuo del caso (Paquete, Ruta, Repartidor, Constancia, Incidencia).
- K2: ninguna constante de negocio fija en un handler. K3: un handler por acción y ninguna dependencia
  muerta sin documentar.
- K4: un test por invariante, un test de contrato por evento publicado o consumido, Outbox e Inbox con
  test de integración. Tests AAA, un comportamiento por test, fechas fijas, aserciones con `Assert` de
  xUnit (nunca FluentAssertions, que tiene licencia comercial) y la integración contra PostgreSQL real
  (Testcontainers), nunca en memoria.

## 6. Reglas propias de BC6

- **Modelo rico.** Ningún setter público en el dominio, colecciones como campo privado `_paradas` +
  `IReadOnlyCollection<T>`, y un caso de uso por carpeta con su Command y su Handler.
- **Las invariantes viven donde dice `DESIGN.md` §6** (agregado, VO, entidad hija o handler) y no se
  mueven. Los códigos no se inventan ni se renumeran: RN-xx y HU-xx del caso (§4), I1–I15 de §6.
- **Dos agregados, y solo dos:** `RutaEntrega` (con `ParadaEntrega` como entidad hija) y `Repartidor`.
  `PaqueteRecibido` es un read model: no hereda de `Entity` ni se accede por `IRepository<T>` (§9.4).
- **Una operación, un `SaveChanges`.** `PaqueteRecibidoStore` y `PostgresEvidenciaStorage` solo agregan o
  modifican filas trackeadas y nunca llaman a `SaveChangesAsync`: los cambios los guarda el `CommitAsync` del
  handler (§14.4). Un handler que use el store y no haga commit no persiste nada.
- **Cinco invariantes viven fuera del agregado** (§6.2), y sus `Error` igual se declaran en Domain:

| Código | Vive en | Por qué |
|---|---|---|
| I2 (capacidad) | `CrearRutaCommandHandler` | Compara contra el vehículo de otro agregado |
| I9 | `CrearRutaCommandHandler` + `ReponerPaquetesAlCancelarRutaPolicy` (+ `MarcarAsignadosAsync` y `xmin` frente a concurrencia) | Pregunta sobre el pool completo de paquetes |
| I10 | `CrearRutaCommandHandler` | La fecha del lote vive en el read model |
| I11 | `CrearRutaCommandHandler` + índice único filtrado | Consulta sobre la tabla `rutas` entera |
| I12 | `PaqueteRecibidoStore.UpsertAsync` | Propiedad del adaptador de persistencia |

- **`PARADA_NO_ENCONTRADA` es `Validation`**, nunca `NotFound`: es una precondición del comando dentro
  del agregado. `RUTA_NO_ENCONTRADA` y `REPARTIDOR_NO_ENCONTRADO` son búsquedas de raíz (`NotFound`);
  las dos terminan en 400 (D2.1), pero el `ErrorType` no se copia de un código parecido.
- **I5 se garantiza anulando el otro VO:** `ConfirmarEntrega` asigna la constancia y pone
  `Incidencia = null`; `ReportarIncidencia` hace lo simétrico.
- **I12 ignora el duplicado, no hace last-write-wins:** sobrescribir devolvería a `POR_ASIGNAR` un paquete
  ya asignado y violaría I9 en silencio (§9.3).
- **I15:** las cancelaciones (`calendario.cancelado`; `contrato.cancelado` se confirma sin efecto, R-5) solo retiran paradas de rutas
  `PENDIENTE`; una ruta `EN_CAMINO` conserva la parada y el repartidor reporta la incidencia (§9.2.2).
- **Eventos sin aplanar:** `entrega.confirmada` lleva la constancia **anidada**, con
  `coordenadasConfirmacion` presente aunque valga `null`; `incidencia_entrega.registrada` lleva `urlFoto`
  (diez campos). Cada evento publicado tiene su test de contrato (§15.3).
- **BC6 no geocodifica:** las coordenadas llegan resueltas y `DireccionGeo` las exige. Calcula el
  recorrido con haversine + vecino más cercano en `RutaEntrega.Optimizar(origen)` (§12.4).
- **Enums de contrato en `SCREAMING_SNAKE_CASE`** (`TipoConstancia`, `MotivoIncidencia`): el binding
  multipart no pasa por `JsonStringEnumConverter` (§5.5, §11.4).
- **Evidencias:** tabla `evidencias` (`bytea`), escrita en la misma transacción que la constancia o la
  incidencia, inmutable y servida solo autenticada por `GET /evidencias/{evidenciaId}` (S5, §11.7, §14.2.6).
  Solo `.jpg`, `.jpeg` o `.png` de hasta 5 MB (D-09).

## 7. Pruebas

La estrategia es `docs/DESIGN.md` §15: unit (Domain + Application con fakes y serialización de eventos),
integración por flujos `F<n>` contra PostgreSQL real con Testcontainers, y contrato con Pact.

- Los tests se generan y se verifican con los orquestadores `/unit-tests`, `/integration-tests` y
  `/contract-tests`: un agente escribe y otro verifica sin editar. Las reglas de cada nivel están en
  `.claude/rules/*-tests.md`.
- Aserciones con `Assert` de xUnit. Nada de FluentAssertions.
- Cada test lleva `[Trait("Capa", "Unit" | "Integracion" | "Contrato")]`; los de integración, además,
  `[Trait("Flujo", "F<n>-<nombre>")]` según `DESIGN.md` §15.4 (`S6-SecretoJwt` para el arranque sin secreto, `S6-CredencialesRabbitMq` sin credenciales del broker).
  `ServiceDiscovery/MantenedorDeRegistroTests` lleva `Capa=Integracion` sin `Flujo` (no usa Docker).
- Cobertura mínima de 80 % de líneas sobre Domain + Application (§15.6); el reporte queda en
  `docs/testing/coverage/` (ignorado por git).
