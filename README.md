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
`IncidenciaEntregaRegistrada` hacia BC1 (para el historial clínico del paciente) y hacia BC4
(para la reposición de días imputables, RN-23), cerrando el ciclo que arrancó con la
evaluación nutricional del paciente.

## 2. Funcionalidades

Cobertura asignada: **HU-37 a HU-44** (`docs/DESIGN.md` §4).

| HU | Historia | Estado |
|---|---|---|
| HU-37 | Asignar lotes de paquetes a repartidores para que conozcan su ruta del día. | Implementada |
| HU-38 | Geolocalizar automáticamente cada dirección de entrega para calcular rutas optimizadas. | Implementada — BC6 aporta la segunda mitad: el cálculo de la ruta (§12.4). La geocodificación en sí ocurre en BC4. |
| HU-39 | El repartidor recibe su listado de entregas del día con ruta optimizada. | Implementada |
| HU-40 | El repartidor registra la entrega de cada paquete (foto o firma) como constancia. | Implementada |
| HU-41 | El repartidor reporta una incidencia cuando no puede entregar un paquete. | Implementada |
| HU-42 | El administrador consulta el estado en tiempo real de todas las entregas del día. | Implementada |
| HU-43 ⚠ | El paciente recibe una notificación cuando su paquete fue entregado. | **Fuera de alcance** |
| HU-44 | El administrador consulta el historial de constancias para resolver reclamos. | Implementada |

**Por qué HU-43 está fuera de alcance (§4.2 de `docs/DESIGN.md`):** las notificaciones están
fuera del alcance de todo el sistema — ningún microservicio notifica al
paciente, al repartidor ni al administrador. Se documenta igual porque BC6 es quien la
habilita de forma concreta y verificable: `EntregaConfirmada` ya se publica con su contrato
definitivo (incluido `constancia.coordenadasConfirmacion`, presente aunque sea opcional), así
que un consumidor de notificaciones que se sume después no necesitaría ningún cambio aquí, solo
suscribirse al evento tal como ya se serializa. Lo que falta no es un dato ni un evento: es el
canal de salida (correo, SMS, push), que es una preocupación transversal y no un bounded
context de dominio.

## 3. Modelo de dominio

Diagrama de clases de `src/Logistica.Domain` — dos agregados (`RutaEntrega` con `ParadaEntrega`
como entidad hija, y `Repartidor`), sus Value Objects y enumeraciones. No incluye
infraestructura ni el read model `PaqueteRecibido`, que no es dominio (§5.2, §9.4 de
`docs/DESIGN.md`).

```mermaid
classDiagram
    direction LR

    class RutaEntrega {
        <<AggregateRoot>>
        +RutaId RutaId
        +DateOnly Fecha
        +RepartidorId RepartidorId
        +EstadoRuta Estado
        +decimal DistanciaTotalKm
        +int TiempoEstimadoMin
        +IReadOnlyCollection~ParadaEntrega~ Paradas
        +Crear(DateOnly, RepartidorId, IReadOnlyCollection~PaqueteParaRuta~) RutaEntrega$
        +Optimizar(DireccionGeo)
        +Iniciar()
        +ConfirmarEntrega(ParadaId, ConstanciaEntrega)
        +ReportarIncidencia(ParadaId, IncidenciaEntrega)
        +Completar()
        +Cancelar(string)
        +ObtenerSiguienteParada() ParadaEntrega
    }

    class ParadaEntrega {
        <<Entity>>
        +ParadaId ParadaId
        +PaqueteId PaqueteId
        +PacienteId PacienteId
        +string PacienteNombre
        +DireccionGeo DireccionEntrega
        +ContratoId ContratoCateringId
        +int Orden
        +EstadoEntrega Estado
        +ConstanciaEntrega Constancia
        +IncidenciaEntrega Incidencia
        +EstaResuelta() bool
        ~AsignarOrden(int)
        ~MarcarEnCamino()
        ~ConfirmarEntrega(ConstanciaEntrega)
        ~ReportarIncidencia(IncidenciaEntrega)
    }

    class Repartidor {
        <<AggregateRoot>>
        +RepartidorId RepartidorId
        +string Nombre
        +string Telefono
        +Vehiculo Vehiculo
        +bool Disponible
        +Registrar(string, string, Vehiculo) Repartidor$
        +EstaDisponible() bool
        +TieneCapacidadPara(int) bool
        +AsignarRuta()
        +Liberar()
    }

    class PaqueteParaRuta {
        <<Value Object>>
        +PaqueteId PaqueteId
        +PacienteId PacienteId
        +string PacienteNombre
        +DireccionGeo DireccionEntrega
        +ContratoId ContratoCateringId
        +Crear(PaqueteId, PacienteId, string, DireccionGeo, ContratoId) PaqueteParaRuta$
    }

    class DireccionGeo {
        <<Value Object>>
        +string Calle
        +string Zona
        +string Ciudad
        +string Referencia
        +Coordenadas Coordenadas
        +Crear(string, string, string, string, Coordenadas) DireccionGeo$
        +DistanciaHasta(DireccionGeo) decimal
        +Clonar() DireccionGeo
    }

    class Coordenadas {
        <<Value Object>>
        +decimal Latitud
        +decimal Longitud
        +Crear(decimal, decimal) Coordenadas$
        +Clonar() Coordenadas
    }

    class Vehiculo {
        <<Value Object>>
        +string Tipo
        +string Placa
        +int CapacidadPaquetes
        +Crear(string, string, int) Vehiculo$
    }

    class ConstanciaEntrega {
        <<Value Object>>
        +DateTime FechaHora
        +TipoConstancia Tipo
        +string UrlEvidencia
        +string ReceptorNombre
        +Coordenadas CoordenadasConfirmacion
        +Crear(DateTime, TipoConstancia, string, string, Coordenadas) ConstanciaEntrega$
        +Clonar() ConstanciaEntrega
    }

    class IncidenciaEntrega {
        <<Value Object>>
        +DateTime FechaHora
        +MotivoIncidencia Motivo
        +string Descripcion
        +string UrlFoto
        +Crear(DateTime, MotivoIncidencia, string, string) IncidenciaEntrega$
        +Clonar() IncidenciaEntrega
    }

    class RutaId {
        <<Typed Id>>
        +Guid Value
        +New() RutaId$
        +From(Guid) RutaId$
    }
    class RepartidorId {
        <<Typed Id>>
        +Guid Value
        +New() RepartidorId$
        +From(Guid) RepartidorId$
    }
    class ParadaId {
        <<Typed Id>>
        +Guid Value
        +New() ParadaId$
        +From(Guid) ParadaId$
    }
    class PaqueteId {
        <<Typed Id>>
        +Guid Value
        +New() PaqueteId$
        +From(Guid) PaqueteId$
    }
    class PacienteId {
        <<Typed Id>>
        +Guid Value
        +New() PacienteId$
        +From(Guid) PacienteId$
    }
    class ContratoId {
        <<Typed Id>>
        +Guid Value
        +New() ContratoId$
        +From(Guid) ContratoId$
    }

    class EstadoRuta {
        <<enumeration>>
        PENDIENTE
        EN_CAMINO
        COMPLETADA
        CON_INCIDENCIAS
        CANCELADA
    }

    class EstadoEntrega {
        <<enumeration>>
        PENDIENTE
        EN_CAMINO
        ENTREGADO
        NO_ENTREGADO
    }

    class TipoConstancia {
        <<enumeration>>
        FOTO
        FIRMA
    }

    class MotivoIncidencia {
        <<enumeration>>
        PACIENTE_AUSENTE
        DIRECCION_NO_ENCONTRADA
        PAQUETE_DANADO
        RECHAZADO_POR_PACIENTE
        OTRO
    }

    RutaEntrega "1" *-- "1..*" ParadaEntrega : contiene
    RutaEntrega *-- RutaId
    RutaEntrega *-- RepartidorId
    RutaEntrega --> EstadoRuta
    RutaEntrega ..> PaqueteParaRuta : Crear — VO de entrada, no se persiste

    ParadaEntrega *-- ParadaId
    ParadaEntrega *-- PaqueteId
    ParadaEntrega *-- PacienteId
    ParadaEntrega *-- ContratoId
    ParadaEntrega *-- DireccionGeo
    ParadaEntrega --> EstadoEntrega
    ParadaEntrega o-- "0..1" ConstanciaEntrega
    ParadaEntrega o-- "0..1" IncidenciaEntrega

    PaqueteParaRuta *-- PaqueteId
    PaqueteParaRuta *-- PacienteId
    PaqueteParaRuta *-- ContratoId
    PaqueteParaRuta *-- DireccionGeo

    Repartidor *-- RepartidorId
    Repartidor *-- Vehiculo

    DireccionGeo *-- Coordenadas
    ConstanciaEntrega --> TipoConstancia
    ConstanciaEntrega o-- "0..1" Coordenadas : CoordenadasConfirmacion
    IncidenciaEntrega --> MotivoIncidencia
```

`ParadaEntrega` nunca se crea ni se muta desde fuera de `RutaEntrega` — su constructor y sus
métodos son `internal` (marcados con `~` arriba): toda operación sobre una parada entra por la
ruta (§5.2).

## 4. Invariantes

Cada invariante cita su código en el propio código fuente (`// I<n> (RN-xx)`), junto al
`Error`/`ErrorType` exacto del catálogo de `docs/DESIGN.md` §13. Las marcadas **★
orquestación** cruzan agregados o consultan repositorio y por eso no viven en `Domain`: se
implementan en `Logistica.Application`.

| # | Regla de negocio | Dónde se hace cumplir |
|---|---|---|
| I1 | Una ruta debe tener al menos una parada. | `RutaEntrega.Crear` |
| I2 | El repartidor debe estar disponible y su vehículo tener capacidad suficiente para los paquetes asignados. | Disponibilidad: `Repartidor.AsignarRuta`. Capacidad ★: `CrearRutaCommandHandler` |
| I3 | Una ruta solo se optimiza si está `PENDIENTE`, y solo se inicia si está `PENDIENTE` y ya fue optimizada. | `RutaEntrega.Optimizar`, `RutaEntrega.Iniciar` |
| I4 | Solo se confirma o se reporta una parada si la ruta está `EN_CAMINO` y la parada no está resuelta. | `RutaEntrega.ConfirmarEntrega`/`ReportarIncidencia` (nivel ruta) y `ParadaEntrega` (nivel parada) |
| I5 | Una parada no puede tener constancia e incidencia a la vez: `ENTREGADO` exige constancia, `NO_ENTREGADO` exige incidencia. | `ParadaEntrega.ConfirmarEntrega`/`ReportarIncidencia` |
| I6 | Una ruta solo se completa cuando todas sus paradas están en estado terminal. | `RutaEntrega.Completar` |
| I7 | Si alguna parada terminó `NO_ENTREGADO`, la ruta se completa como `CON_INCIDENCIAS`; si todas terminaron `ENTREGADO`, como `COMPLETADA`. | `RutaEntrega.Completar` |
| I8 | El orden de las paradas es único y consecutivo desde 1 dentro de la ruta. | `RutaEntrega.Optimizar` (guard explícito) y `ParadaEntrega.AsignarOrden` |
| I9 ★ | Un paquete solo puede estar asignado a una ruta; al cancelar la ruta, sus paquetes no resueltos vuelven a `POR_ASIGNAR`. | `CrearRutaCommandHandler` + `ReponerPaquetesAlCancelarRutaPolicy` |
| I10 ★ | Todos los paquetes de una ruta corresponden a la misma fecha de entrega, y esa fecha es la de la ruta. | `CrearRutaCommandHandler` |
| I11 ★ | Un repartidor tiene como máximo una ruta activa (`PENDIENTE` o `EN_CAMINO`). | `CrearRutaCommandHandler` + `Repartidor.AsignarRuta` + índice único filtrado |
| I12 ★ | El consumo de `paquetes.listos` es idempotente: reprocesar el mismo `PaquetesListosParaEntrega` no duplica paquetes ni pisa su estado de asignación. | `IPaqueteRecibidoStore.UpsertAsync` |
| I13 | `Cancelar` solo se admite desde `PENDIENTE` o `EN_CAMINO`, con motivo obligatorio. | `RutaEntrega.Cancelar` |
| I14 | Toda parada conserva el `pacienteId` y el `contratoCateringId` del paquete que la originó, y ambos viajan sin transformación en `EntregaConfirmada` e `IncidenciaEntregaRegistrada`. | `PaqueteParaRuta` + constructor de `ParadaEntrega` |
| I15 | Las paradas de un contrato o de una fecha cancelada solo se retiran de una ruta `PENDIENTE`, y nunca una parada resuelta. | `RutaEntrega.RetirarParadas` |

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
| `calendario.cancelado` | BC4 | Igual, para las fechas canceladas de un paciente (I15) | solo retira lo pendiente |

Cada productor conserva su estilo de nombres y BC6 acepta camelCase y snake_case (M7). Un
payload que incumple el contrato va directo a la DLQ; un fallo transitorio se reintenta una vez (M3).

**Salientes**

| Routing key | Destino | Se publica al… |
|---|---|---|
| `ruta.optimizada` | informativo (M8) | optimizar una ruta |
| `entrega.confirmada` | BC1 (lo registra en log) | confirmar una entrega |
| `incidencia_entrega.registrada` | BC1, BC4 (repone un día con `PAQUETE_DANADO`, RN-23) | reportar una incidencia |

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

`RutaEntrega.Optimizar(origen)` calcula el orden de visita con la heurística del
**vecino más cercano** sobre **distancia haversine**, implementada dentro del propio agregado:
determinista, sin llamadas de red ni dependencias externas (§12.4, RN-15, HU-38). Desde el
origen recibido en el comando, en cada paso elige la parada pendiente más cercana a la posición
actual, le asigna el siguiente número de orden y avanza; al terminar, verifica que los órdenes
resultantes sean exactamente `1..n` sin huecos ni repetidos (guard de I8) y calcula
`DistanciaTotalKm` y `TiempoEstimadoMin` a partir de una velocidad promedio y un tiempo fijo por
parada. **Lo que no hace, a propósito:** no calcula el óptimo exacto del problema del viajante
—inviable pasadas unas veinte paradas—, no aplica ninguna fase de mejora local como 2-opt, y no
llama a ningún servicio externo de ruteo (OSRM, Google Directions) que usaría calles reales,
sentidos de circulación y tráfico. Las tres decisiones están tomadas por el mismo motivo: una
llamada de red en el camino crítico de calcular una ruta introduce un punto de fallo externo,
un resultado no reproducible y una dependencia del dominio hacia un proveedor, a cambio de una
mejora que el enunciado no pide (determinar la ruta, no minimizarla de forma óptima). El
detalle completo, con las alternativas descartadas y su costo, está en §18.2 `docs/DESIGN.md`.

## 9. Testing

Tres niveles, cada uno con su orquestador de generación (`/unit-tests`, `/integration-tests`,
`/contract-tests`), su regla (`.claude/rules/*-tests.md`) y su sección del plan de pruebas:

| Nivel | Plan | Comando |
|---|---|---|
| Unit (Domain + Application) | `docs/DESIGN.md` §15.1–15.3 | `dotnet test --filter Capa=Unit` |
| Integración (F1–F10: ruta optimizada, confirmación, incidencia, inbox atómico, cancelaciones, evidencias, errores, auditoría, respuestas, outbox atómico) | `docs/DESIGN.md` §15.4 | `dotnet test --filter Capa=Integracion` (requiere Docker) |
| Contrato (Pact: 1 consumidor + pares de proveedor vía shim) | `docs/DESIGN.md` §15.5 | `dotnet test --filter Capa=Contrato` |

**Cobertura:** umbral exigido de 80 % de líneas sobre Domain + Application (`docs/DESIGN.md` §15.6).
Reporte HTML completo en `docs/testing/coverage/index.html`; regenerar con
`powershell -File scripts/test-cobertura.ps1`.


## 10. Cómo levantarlo

Guía autosuficiente: sirve igual en el monorepo y con este servicio como repositorio propio (Módulo 6).

**Requisitos.** Docker con Compose v2; para desarrollar, .NET 10 SDK. La infraestructura común (Consul,
RabbitMQ, el API Gateway y la red externa `nurtricenter_net`) la levanta el repositorio `ms-api-gateway`
(`docker compose up -d --build` allí, o el sistema completo con `scripts/levantar.ps1`).

**1. Secretos (`.env`, S6).** Nada se versiona ni tiene valor por defecto: sin `.env` el compose no arranca.
En el monorepo, `pwsh -File ms-api-gateway/scripts/generar-env.ps1` lo escribe. A mano:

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
