# ms-logistica-entrega

## 1. Qué es

`ms-logistica-entrega` es el microservicio de **BC6 — Logística de Entrega** del sistema
**NUR-TRICENTER**: recibe los lotes de paquetes ya armados y etiquetados, calcula la ruta
optimizada de cada repartidor por geolocalización, y registra la constancia o la incidencia
de cada entrega.

Es un **subdominio genérico** — optimización de rutas y gestión de repartidores es un
problema con soluciones de mercado (TMS, APIs de ruteo), por lo que se diseña con patrones
simples y estandarizados, sin acoplarse al resto del sistema más allá de eventos de
integración. Dentro de la cadena operativa es el **último eslabón**: recibe de BC5
(`PaquetesListosParaEntrega`) y no entrega a ningún BC posterior. Es, además, el **único
bounded context que retroalimenta el flujo**: publica `EntregaConfirmada` e
`IncidenciaEntregaRegistrada` hacia BC1 (para el historial de entregas del paciente) y hacia BC4
(para la reposición de días imputables, RN-23), cerrando el ciclo que arrancó con la
evaluación nutricional del paciente.

## 2. Funcionalidades

Cobertura asignada: **HU-37 a HU-44** (`docs/DESIGN.md` §4).

| HU | Historia | Estado |
|---|---|---|
| HU-37 | Asignar lotes de paquetes a repartidores para que conozcan su ruta del día. | Implementada |
| HU-38 | Geolocalizar automáticamente cada dirección de entrega para calcular rutas optimizadas. | Implementada — BC6 aporta la segunda mitad: el cálculo de la ruta (`docs/DESIGN.md` §12.4). La geocodificación en sí ocurre en BC4. |
| HU-39 | El repartidor recibe su listado de entregas del día con ruta optimizada. | Implementada |
| HU-40 | El repartidor registra la entrega de cada paquete (foto o firma) como constancia. | Implementada |
| HU-41 | El repartidor reporta una incidencia cuando no puede entregar un paquete. | Implementada |
| HU-42 | El administrador consulta el estado en tiempo real de todas las entregas del día. | Implementada |
| HU-43 ⚠ | El paciente recibe una notificación cuando su paquete fue entregado. | **Fuera de alcance** |
| HU-44 | El administrador consulta el historial de constancias para resolver reclamos. | Implementada |

**HU-43 está fuera de alcance de todo el sistema:** ningún microservicio notifica. BC6 la deja
habilitada: `entrega.confirmada` ya se publica con su contrato definitivo; falta el canal de salida
(correo, SMS, push), no un dato ni un evento (`docs/DESIGN.md` §20.1).

## 3. Modelo de dominio

Dos agregados en `src/Logistica.Domain`:

- **`RutaEntrega`**, con `ParadaEntrega` como entidad hija: el recorrido de un repartidor en una fecha, el
  orden de las paradas y la constancia (`ConstanciaEntrega`) o la incidencia (`IncidenciaEntrega`) de cada una.
  Toda operación sobre una parada entra por la ruta.
- **`Repartidor`**, con su `Vehiculo`: disponibilidad y capacidad.

El read model `PaqueteRecibido` replica los paquetes que envía BC5 y no es dominio. Diagrama de clases,
Value Objects y enumeraciones: `docs/DESIGN.md` §5.

## 4. Invariantes

Quince invariantes, **I1 a I15**: cada una cita su código en el código fuente (`// I<n> (RN-xx)`) y tiene su
código de error del catálogo. Las de orquestación (I2 capacidad, I9, I10, I11, I12) viven en
`Logistica.Application` porque cruzan agregados. Tabla completa, con dónde se cumple cada una y su
`ErrorType`: `docs/DESIGN.md` §6; catálogo de errores: §13.

## 5. Arquitectura

Cuatro proyectos en `src/`, con dependencias **en cadena y en una sola dirección**: todo
apunta hacia el dominio, nunca al revés (A1). `Logistica.Domain`
no referencia nada de infraestructura, HTTP ni MediatR — solo `Joseco.DDD.Core`, salvo los
`record : DomainEvent` de sus propios eventos.

```mermaid
flowchart TD
    WebApi["Logistica.WebApi<br/>controllers finos · Program.cs · middleware de excepciones"]
    Infrastructure["Logistica.Infrastructure<br/>DbContext · configuraciones EF Core · repositorios<br/>Queries/ · UnitOfWork · storage de evidencias · publicador"]
    Application["Logistica.Application<br/>commands y queries (records) · handlers · policies<br/>IntegrationEvents/ · PaquetesRecibidos/ · puertos"]
    Domain["Logistica.Domain<br/>RutaEntrega · ParadaEntrega · Repartidor · VOs<br/>eventos de dominio · catalogos de error"]
    Core["Joseco.DDD.Core"]

    WebApi --> Application
    WebApi --> Infrastructure
    Infrastructure --> Application
    Application --> Domain
    Domain --> Core
```

`Infrastructure` depende de `Application` (no al revés) porque los handlers de las **queries**
de lectura viven en `Infrastructure/Queries/` mientras que el `record` de cada query se declara
en `Application` — la única excepción consciente al reparto de capas (A2,
justificada porque el mapeo a DTO necesita EF Core materializado, no traducido a SQL).

## 6. Endpoints de la API

Siete controllers, todos finos: arman el `command` o la `query`, lo envían por MediatR y
devuelven el resultado. El happy path responde siempre `200 OK` con el recurso como lo devuelve
su lectura (A5): registrar un repartidor devuelve `RepartidorDto`, y crear una ruta y cada
comando sobre ella o sus paradas devuelven `RutaDetalleDto`, nunca un id suelto ni un cuerpo
vacío. Cualquier otro código lo produce el middleware de excepciones con `{codigo, mensaje}` y el
catálogo común de errores (D2.1): un id que no existe es 400 con el código de su
entidad, un id mal formado es 400 `ID_INVALIDO` y el 404 queda solo para un path inexistente
(§11 y §13 `docs/DESIGN.md`).

| Caso de uso | HU | Método | Ruta |
|---|---|---|---|
| Registrar repartidor | soporte de HU-37 | `POST` | `/api/repartidores` |
| Listar repartidores (filtro `disponibles`) | soporte de HU-37, HU-39 | `GET` | `/api/repartidores` |
| Consultar paquetes por asignar | soporte de HU-37 | `GET` | `/api/paquetes` |
| Asignar un lote a un repartidor (crear ruta) | HU-37 | `POST` | `/api/rutas` |
| Optimizar el recorrido de la ruta | HU-38 | `POST` | `/api/rutas/{id}/optimizar` |
| Iniciar la ruta | HU-39 | `POST` | `/api/rutas/{id}/iniciar` |
| Completar la ruta | cierre de HU-40/HU-41 | `POST` | `/api/rutas/{id}/completar` |
| Cancelar la ruta | soporte de I13 | `POST` | `/api/rutas/{id}/cancelar` |
| Consultar el detalle de una ruta | HU-39 | `GET` | `/api/rutas/{id}` |
| Consultar la ruta del día de un repartidor | HU-39 | `GET` | `/api/rutas?repartidorId=&fecha=` |
| Ver el mapa del recorrido (HTML, no JSON) | HU-39 | `GET` | `/api/rutas/{id}/mapa` |
| Confirmar la entrega de una parada | HU-40 | `POST` | `/api/rutas/{rutaId}/paradas/{paradaId}/confirmar` |
| Reportar una incidencia en una parada | HU-41 | `POST` | `/api/rutas/{rutaId}/paradas/{paradaId}/incidencia` |
| Consultar el estado en vivo de las entregas del día | HU-42 | `GET` | `/api/entregas?fecha=` |
| Consultar el historial de constancias | HU-44 | `GET` | `/api/constancias?desde=&hasta=&pacienteId=` |
| Servir la evidencia subida (guardada en PostgreSQL) | soporte de RN-16 | `GET` | `/evidencias/{evidenciaId}` |

El lote de BC5 (`paquetes.listos`, HU-37, idempotente por I12) no llega por HTTP sino por RabbitMQ (§7).

### Roles por endpoint (S3)

El rol viaja en el claim `rol` del JWT que emite el API Gateway, y el servicio vuelve a validar el token.
El gateway aplica la misma matriz de roles antes de reenviar.

| Método y ruta | Roles |
|---|---|
| `GET /api/rutas`, `GET /api/rutas/{id}`, `GET /api/rutas/{id}/mapa` | admin, repartidor |
| `POST /api/rutas/{id}/iniciar` | admin, repartidor |
| `POST /api/rutas/{rutaId}/paradas/{paradaId}/confirmar`, `.../incidencia` | admin, repartidor |
| `POST /api/rutas`, `POST /api/rutas/{id}/optimizar`, `.../completar`, `.../cancelar` | admin |
| `/api/repartidores`, `/api/paquetes`, `/api/entregas`, `/api/constancias` | admin |
| `GET /evidencias/{evidenciaId}` | admin, repartidor, paciente (solo las de sus entregas, por `paciente_id`) |
| `GET /health` | público (lo consulta Consul); responde `{estado, componentes}` con la base y el broker |
| Cualquier otro endpoint | autenticado por defecto (`FallbackPolicy`, S8) |

Un token con más de un claim `rol` no tiene ninguno: todo endpoint con roles responde 403
`ACCESO_DENEGADO`, igual que el gateway. El paciente que pide una evidencia ajena recibe el
mismo 403 `ACCESO_DENEGADO` (D2.1).

`confirmar` e `incidencia` son los **únicos dos** endpoints `multipart/form-data` del
microservicio; todos los demás son JSON. El detalle de cuerpos y códigos de error de cada uno
está en `docs/DESIGN.md` §11.

## 7. Eventos de integración

BC6 se comunica exclusivamente por eventos, por RabbitMQ: exchange topic `nurtricenter.events`, cola
propia `ms-logistica.eventos` con su DLQ `ms-logistica.eventos.dlq` (M1–M3). Publica con
Transactional Outbox (M4) y consume con inbox atómico (M5); no hay HTTP entre microservicios (A4).
Propaga `X-Correlation-Id` (H3): lo devuelve en toda respuesta, lo guarda en cada fila del outbox y lo publica como
propiedad AMQP `correlation_id` (`docs/DESIGN.md` §21.8).
El detalle está en `docs/DESIGN.md` §9 y §21.

**Entrantes**

| Routing key | Origen | Efecto | Idempotencia |
|---|---|---|---|
| `paquetes.listos` | BC5 | Registra los paquetes por asignar (HU-37) | por `paqueteId` (I12) |
| `contrato.cancelado` | BC3 | Ninguno (R-5): las fechas canceladas llegan en `calendario.cancelado`; hoy y mañana se entregan igual | — |
| `calendario.cancelado` | BC4 | Retira las entregas pendientes de las fechas canceladas del paciente (I15) | solo retira lo pendiente |

Cada productor conserva su estilo de nombres y BC6 acepta camelCase y snake_case (M7). Un
payload que incumple el contrato va directo a la DLQ; un fallo transitorio se reintenta una vez (M3).

**Salientes**

| Routing key | Destino | Se publica al… |
|---|---|---|
| `ruta.optimizada` | informativo (M8) | optimizar una ruta |
| `entrega.confirmada` | BC1 (historial de entregas del paciente) | confirmar una entrega |
| `incidencia_entrega.registrada` | BC1 (historial de entregas), BC4 (repone un día con `PAQUETE_DANADO`, RN-23) | reportar una incidencia |

**Los payloads salientes son los del catálogo de eventos del sistema, campo por campo, sin
aplanar.** `entrega.confirmada` lleva la constancia como objeto **anidado**, con
`coordenadasConfirmacion` presente aunque su valor sea `null`. `incidencia_entrega.registrada`
lleva `urlFoto`: son **diez** campos, no nueve. Cada evento tiene su test de serialización en
`Logistica.Application.Tests`, incluidos los campos opcionales en `null`.

**Contract testing (Pact).** `tests/Logistica.ContractTests` verifica con **PactNet 5** el acuerdo
con las otras puntas (`DESIGN.md` §15.5): como **consumidor** de `ms-produccion-alimentos`
(`PaquetesListosParaEntrega`, message pact que pasa por el handler real) y como **proveedor** de
`ms-pacientes` (`EntregaConfirmada` + `IncidenciaEntregaRegistrada`) y `ms-catering`
(`IncidenciaEntregaRegistrada`). Los dos pares de proveedor usan **Pact HTTP** sobre un shim de solo
test (`tests/Logistica.ContractTests/Testing/PactProviderHost.cs`), porque PactNet 5.0.1 no verifica
*message pacts* como proveedor
([pact-net#558](https://github.com/pact-foundation/pact-net/issues/558)). Sus pactos se autoran
aquí como "bootstrap" en nombre del consumidor hasta que este publique el suyo. Ejecutar:
`dotnet test --filter Capa=Contrato`. Intercambio de pactos con los otros repositorios:
`scripts/publicar-pacts.ps1`.

## 8. Algoritmo de optimización

`RutaEntrega.Optimizar(origen)` ordena las paradas con la heurística del **vecino más cercano** sobre
**distancia haversine**, dentro del agregado: determinista, sin red ni dependencias externas (RN-15, HU-38).
Parte del origen que llega en el comando, verifica que los órdenes sean `1..n` (I8) y calcula
`DistanciaTotalKm` y `TiempoEstimadoMin`. No busca el óptimo exacto, no aplica 2-opt y no llama a una API de
ruteo: el enunciado pide determinar la ruta, no minimizarla. Pseudocódigo y ejemplo verificable:
`docs/DESIGN.md` §12.4; alternativas descartadas: §18.2.

## 9. Testing

Tres niveles, cada uno con su orquestador de generación (`/unit-tests`, `/integration-tests`,
`/contract-tests`), su regla (`.claude/rules/*-tests.md`) y su sección del plan de pruebas:

| Nivel | Plan | Comando |
|---|---|---|
| Unit (Domain + Application) | `docs/DESIGN.md` §15.1–15.3 | `dotnet test --filter Capa=Unit` |
| Integración (flujos F1–F15 y S6: ruta optimizada, confirmación, incidencia, inbox y outbox, cancelaciones, evidencias, errores, auditoría, respuestas, relay, concurrencia de I9, pertenencia del repartidor, correlación, secreto JWT) | `docs/DESIGN.md` §15.4 | `dotnet test --filter Capa=Integracion` (requiere Docker) |
| Contrato (Pact: 1 consumidor + pares de proveedor vía shim) | `docs/DESIGN.md` §15.5 | `dotnet test --filter Capa=Contrato` |

**Cobertura:** umbral exigido de 80 % de líneas sobre Domain + Application (`docs/DESIGN.md` §15.6).
Reporte HTML completo en `docs/testing/coverage/index.html`; regenerar con
`powershell -File scripts/test-cobertura.ps1`.

### Calidad y CI (Módulo 6)

Después de clonar: `npm install` (instala los hooks de Husky) y `dotnet tool restore` (sonarscanner y
reportgenerator, fijados en `dotnet-tools.json`).

| Etapa | Qué corre | Configuración |
|---|---|---|
| Editor | SonarQube for IDE (ex SonarLint) y `dotnet format` | `.vscode/extensions.json`, `.editorconfig` (indentación con **tabs**, LF) |
| `dotnet build` | IDE0055 en error: una línea con espacios rompe el build | `Directory.Build.props` (`EnforceCodeStyleInBuild`) |
| `pre-commit` | `dotnet format` sobre los `.cs` del stage y unit tests; si no puede reaplicar lo no stageado, indica cómo recuperarlo del stash | `.husky/pre-commit`, `.lintstagedrc.mjs` |
| `commit-msg` | Conventional Commits (se aceptan los merges que genera git) | `commitlint.config.js` |
| `pre-push` | build Release, tests de unit y de contrato de la revisión empujada: rechaza si el checkout no es lo que se empuja o hay cambios sin commitear | `.husky/pre-push` |
| GitHub Actions | formato, build, unit + contrato + integración, SonarCloud con cobertura | `.github/workflows/ci.yml` |


## 10. Cómo levantarlo

Guía autosuficiente para correr este servicio como repositorio propio (Módulo 6).

**Requisitos.** Docker con Compose v2; para desarrollar, .NET 10 SDK. La infraestructura común (Consul,
RabbitMQ, el API Gateway y la red externa `nurtricenter_net`) la levanta el repositorio `ms-api-gateway`
(`docker compose up -d --build` allí, o el sistema completo con `scripts/levantar.ps1` del repo `nurtricenter-sistema-mod-6`).

**1. Secretos (`.env`, S6).** Nada se versiona ni tiene valor por defecto: sin `.env` el compose no arranca.
Para el sistema completo, `pwsh -File scripts/generar-env.ps1` del repo `nurtricenter-sistema-mod-6` escribe un `.env` Ãºnico con estas mismas variables. A mano:

```bash
cp .env.example .env
```

| Variable | Origen |
|---|---|
| `JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE` | Copiar del `.env` de `ms-api-gateway`: deben ser idénticas en todo el sistema |
| `RABBITMQ_USER`, `RABBITMQ_PASSWORD` | Copiar del `.env` de `ms-api-gateway` (el usuario lo crea RabbitMQ al iniciar su volumen) |
| `LOGISTICA_DB_PASSWORD` | Propia: letras y dígitos, por ejemplo `openssl rand -base64 24 \| tr -dc A-Za-z0-9` |

La base fija su contraseña al crear el volumen: si se cambia `LOGISTICA_DB_PASSWORD`, hay que recrear el volumen
(`docker compose down -v`, borra los datos).

**2. Docker.**

```bash
docker compose up -d --build   # logistica_db (PostgreSQL 16, host 5436) y la API en el host 5060
```

El servicio se registra en Consul como `ms-logistica` y se usa por el gateway: `http://localhost:5000/logistica/...`
con un token de `POST /auth/login` (claves demo `CLAVE_<ROL>` del `.env` del gateway). El puerto 5060 queda solo
para depurar; también exige token (S2).

**3. En el equipo (desarrollo).**

```bash
docker compose up -d logistica_db
export ConnectionStrings__Postgres="Host=localhost;Port=5436;Database=logistica_db;Username=postgres;Password=<LOGISTICA_DB_PASSWORD>"   # PowerShell: $env:ConnectionStrings__Postgres = "..."
dotnet run --project src/Logistica.WebApi   # Development: appsettings.Development.json trae un Jwt:Secret de desarrollo
```

El secreto de `appsettings.Development.json` coincide con el del gateway en Development; los tokens del gateway en
Docker se firman con el `JWT_SECRET` del `.env` (para probarlos en el host: `export Jwt__Secret=<JWT_SECRET>`).

**4. Tests.** No necesitan `.env`: inyectan su propio secreto de prueba.

```bash
dotnet test --filter Capa=Unit           # sin Docker
dotnet test --filter Capa=Contrato        # Pact, sin Docker
dotnet test --filter Capa=Integracion    # PostgreSQL real con Testcontainers: necesita Docker
```

**5. CI/CD.** El pipeline corre los tests sin secretos y, para desplegar, inyecta como secretos del repositorio
`JWT_SECRET`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD` y `LOGISTICA_DB_PASSWORD` (los mismos nombres del `.env`); `JWT_ISSUER` y
`JWT_AUDIENCE` pueden ser variables comunes.
En `Development` las migraciones se aplican al arrancar; en Docker, con `Database:MigrarAlArrancar`.

### Correr la demo

Con el sistema arriba, correr la colección `NUR-TRICENTER-Defensa` o el script `pruebas/flujo-e2e.ps1`
del repositorio `ms-api-gateway`, **de arriba a abajo, de una sola pasada, contra base limpia**: el orden de las peticiones es
parte de lo que demuestra — I11 no distingue un ensayo anterior de la demo, y en trozos el
lote de paquetes y las rutas que depende de él quedan inconsistentes.

**`GET /api/rutas/{id}/mapa` carga Leaflet desde el CDN `unpkg.com`.** Sin conexión a Internet
—o con esa CDN bloqueada— la página se sirve igual con `200 OK`, pero no dibuja nada: es la
desviación **D-14** de `docs/DESIGN.md` §19, aceptada porque el mapa es material de
demostración autocontenido y no toca el dominio.

## 11. Despliegue continuo (Actividad 3)

Un push a `main` ejecuta `.github/workflows/release.yml`: job `build` (formato, compilación y tests) y job `release`
(imagen en GHCR, copia de `deploy/` al servidor y `deploy/deploy.sh` por SSH, que comprueba `/health` y vuelve al
tag anterior si falla). `ci.yml` corre solo en pull requests. Preparación de la VM, secrets y monitoreo:
`docs/ci/GUIA-ACTIVIDAD-3.md`.
