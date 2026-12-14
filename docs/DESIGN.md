# ms-logistica-entrega — Diseño

**BC6 — Logística de entrega** · .NET 10, EF Core 10, MediatR 12.5.0, `Joseco.DDD.Core` 1.0.2, PostgreSQL 16 · puerto host **5060** · Consul `ms-logistica` · gateway `/logistica/**`
**Última verificación contra el código:** 2026-12-13 · **Raíces de agregado:** `RutaEntrega`, `Repartidor` · **Prefijo de invariantes:** `I` · **Base de datos:** `logistica_db` · **Historias:** HU-37 a HU-44

Este documento describe el microservicio **tal como está hoy**: qué modela, qué garantiza, qué expone, cómo persiste, cómo se integra y cómo se prueba. Por encima rigen las reglas comunes del sistema (resumidas, con sus ids, en [`CLAUDE.md`](../CLAUDE.md) §5) y el catálogo de eventos del sistema; aquí solo se describe cómo los aplica BC6. Las RN-xx y HU-xx son las del caso de estudio NUR-TRICENTER. Cómo levantar el servicio y usarlo está en el [README](../README.md).

El código es la verdad (G3): las desviaciones vigentes están en **§19**; cada contradicción con otra fuente se registra con la skill `/incoherencia` en el `INCOHERENCIAS.md` global del repositorio de sistema `nurtricenter-sistema-mod-6` (clonado al lado de este: `../nurtricenter-sistema-mod-6/INCOHERENCIAS.md`) (se crea con la primera).

---

## Índice

| § | Contenido |
|---|---|
| [1](#1-propósito) | Propósito |
| [2](#2-ubicación-en-el-sistema) | Ubicación en el sistema |
| [3](#3-lenguaje-ubicuo) | Lenguaje ubicuo |
| [4](#4-historias-de-usuario) | Historias de usuario |
| [5](#5-modelo-de-dominio) | Modelo de dominio |
| [6](#6-invariantes) | Invariantes |
| [7](#7-máquinas-de-estado) | Máquinas de estado |
| [8](#8-eventos-de-dominio-y-políticas) | Eventos de dominio y políticas |
| [9](#9-integración-con-otros-contextos) | Integración con otros contextos (eventos consumidos y publicados, serialización) |
| [10](#10-diseño-cqrs) | Diseño CQRS |
| [11](#11-api-rest) | API REST |
| [12](#12-flujos-principales) | Flujos principales y algoritmo de optimización |
| [13](#13-catálogo-de-errores) | Catálogo de errores |
| [14](#14-persistencia) | Persistencia |
| [15](#15-plan-de-pruebas) | Plan de pruebas: unit, integración por flujos, contrato con Pact y cobertura |
| [16](#16-trazabilidad) | Trazabilidad |
| [17](#17-guía-de-ejecución) | Guía de ejecución |
| [18](#18-decisiones-de-diseño) | Decisiones de diseño |
| [19](#19-desviaciones-conocidas) | Desviaciones conocidas |
| [20](#20-fuera-de-alcance) | Fuera de alcance |
| [21](#21-integración-con-el-sistema) | Integración con el sistema (RabbitMQ, Outbox, Inbox, Gateway, Consul, JWT, correlación) |

---

## 1. Propósito

BC6 es el **último eslabón de la cadena operativa**: recibe los paquetes ya preparados y etiquetados por Producción, los agrupa en rutas asignadas a repartidores, calcula el orden del recorrido con la geolocalización de las direcciones y registra el **desenlace verificable** de cada entrega. Responde a las dos peticiones de mejora con las que termina el caso de estudio:

> «se plantea agregar la geolocalización a las direcciones y en base a eso, se pueda determinar las rutas de entrega. Asimismo, contar un mecanismo de seguimiento para contar con un respaldo de las entregas, ya que en muchas ocasiones, se han reportado de que el paciente no recibió su alimentación ya que no se tienen constancias de las entregas.»

| Frase del caso de estudio | Regla | Cómo se resuelve aquí |
|---|---|---|
| «personal especializado … que recibe un conjunto de paquetes para entregar etiquetados … junto con un listado … el encargado realiza su ruta de entrega» | RN-13 | `RutaEntrega` agrupa los paquetes de una fecha para un `Repartidor`; listado ordenado en `GET /api/rutas?repartidorId=&fecha=` y mapa en `GET /api/rutas/{id}/mapa`. |
| «agregar la geolocalización a las direcciones y en base a eso, se pueda determinar las rutas de entrega» | RN-15 | Toda `ParadaEntrega` guarda una `DireccionGeo` con `Coordenadas` **obligatorias**; `RutaEntrega.Optimizar(origen)` ordena el recorrido por haversine + vecino más cercano (§12.4). |
| «contar un mecanismo de seguimiento … no se tienen constancias de las entregas» | RN-16 | Cada parada resuelta guarda una `ConstanciaEntrega` con **archivo real** (foto o firma), receptor, fecha-hora y coordenadas, o una `IncidenciaEntrega` con motivo tipificado, descripción y foto opcional. `GET /api/constancias` responde un reclamo (HU-44). |

### 1.1 Subdominio y su consecuencia de diseño

**Subdominio genérico**: la optimización de rutas la resuelve el mercado (TMS, APIs de ruteo). Consecuencias verificables en el código:

1. **Patrones simples.** Dos agregados, un read model y un algoritmo determinista dentro del agregado; sin servicios de dominio, factorías ni specifications.
2. **Solo eventos de integración** (A4). Un reemplazo de BC6 solo tendría que consumir `paquetes.listos`, `contrato.cancelado` y `calendario.cancelado` y publicar `ruta.optimizada`, `entrega.confirmada` e `incidencia_entrega.registrada` con los payloads del catálogo.
3. **Ninguna regla de otro contexto vive aquí.** BC6 registra el motivo de una incidencia; **no decide** si es imputable a la empresa (RN-23 es de BC4, §9.3).

Es además el **único contexto que retroalimenta el flujo**: sus incidencias vuelven a BC4 para reponer días.

### 1.2 Tabla de identidad

| Elemento | Valor |
|---|---|
| **Bounded Context** | BC6 — Logística de Entrega |
| **Microservicio** | `ms-logistica-entrega` |
| **Subdominio** | Genérico |
| **Aggregate Roots** | `RutaEntrega` (con `ParadaEntrega` como entidad hija), `Repartidor` |
| **Read model** | `PaqueteRecibido` (no es agregado — §5.2, §9.4) |
| **Prefijo de invariantes** | `I` — I1 … I15 |
| **Base de datos** | `logistica_db` (PostgreSQL 16) |
| **Puerto** | 5060 |
| **Historias cubiertas** | HU-37, HU-38, HU-39, HU-40, HU-41, HU-42, HU-44 implementadas; **HU-43 fuera de alcance** (§4, §20) |
| **Reglas de negocio responsable** | RN-13, RN-16 |
| **Reglas de negocio participante** | RN-10, RN-12, RN-15, RN-17, RN-21, RN-23 (y RN-27, derivada, §5.2) |
| **Eventos consumidos** | `paquetes.listos` (BC5), `contrato.cancelado` (BC3, sin efecto), `calendario.cancelado` (BC4) — §9.2 |
| **Eventos publicados** | `ruta.optimizada`, `entrega.confirmada`, `incidencia_entrega.registrada` — §9.1 |
| **Tablas** | `rutas`, `paradas_entrega`, `repartidores`, `paquetes_recibidos`, `evidencias`, `outbox_messages`, `eventos_procesados` |

### 1.3 Responsabilidades y no-responsabilidades

**Hace:**

- Mantiene el catálogo de repartidores con su vehículo, su capacidad y su **disponibilidad**.
- Recibe de forma idempotente los paquetes anunciados por Producción y controla cuáles siguen sin asignar.
- Retira de sus rutas `PENDIENTE` —y descarta— los paquetes de las fechas canceladas de un paciente (I15, §9.2.2).
- Crea rutas, asigna paquetes a repartidores y **calcula el orden del recorrido** (RN-13, RN-15).
- Registra constancias con **evidencia real** y coordenadas de confirmación (RN-16).
- Registra incidencias con motivo tipificado y las propaga a BC1 y BC4 con `pacienteId` y `contratoCateringId` intactos (RN-16, RN-23).
- Expone el estado en vivo de las entregas del día y el historial de constancias (HU-42, HU-44).

**No hace:** no conoce planes, recetas, contratos, calendarios ni facturas; **no geocodifica** (exige las coordenadas que resuelve BC4, §4.1); **no clasifica** los motivos de incidencia (RN-23, BC4); **no notifica** a nadie (HU-43, §20); no decide qué se produce.

---

## 2. Ubicación en el sistema

| Aspecto | Valor |
|---|---|
| Bounded Context | BC6 — Logística de entrega (subdominio genérico) |
| Rol en el mapa de contextos | Cliente de Producción (Customer/Supplier) y de Catering para las cancelaciones; publica eventos de notificación (Event Notification) |
| Upstream | BC5 `ms-produccion-alimentos` (`paquetes.listos`), BC3 `ms-contratos-facturacion` (`contrato.cancelado`, sin efecto), BC4 `ms-catering` (`calendario.cancelado`) |
| Downstream | BC4 `ms-catering` (`incidencia_entrega.registrada`: reposición RN-23); BC1 `ms-pacientes-evaluacion` (`entrega.confirmada` e `incidencia_entrega.registrada`: historial de entregas del paciente, R-4); `ruta.optimizada` informativo (M8) |
| Prefijo en el gateway | `/logistica/**` (el gateway quita el prefijo y reenvía) |
| Nombre en Consul | `ms-logistica`, con health check `GET /health` (H1, H2) |
| Puerto | 5060 en el host; 8080 dentro del contenedor |

```mermaid
flowchart LR
    BC3["<b>BC3 · ms-contratos-facturacion</b>"]
    BC4["<b>BC4 · ms-catering</b><br/>calendario y reposición"]
    BC5["<b>BC5 · ms-produccion-alimentos</b><br/>arma y etiqueta los paquetes"]
    BC6["<b>BC6 · ms-logistica-entrega</b><br/>rutas, constancias, incidencias<br/><i>logistica_db · 5060</i>"]
    BC1["<b>BC1 · ms-pacientes-evaluacion</b><br/>historial de entregas"]
    EXT["sin consumidor con efecto<br/><i>informativo, M8</i>"]

    BC5 -->|"paquetes.listos<br/>Customer/Supplier"| BC6
    BC3 -.->|"contrato.cancelado<br/>sin efecto (R-5)"| BC6
    BC4 -->|"calendario.cancelado"| BC6
    BC6 -->|"ruta.optimizada"| EXT
    BC6 -->|"entrega.confirmada"| BC1
    BC6 -->|"incidencia_entrega.registrada"| BC1
    BC6 -->|"incidencia_entrega.registrada<br/>reposición RN-23"| BC4

    classDef generico fill:#c9c2ae,stroke:#8a7f66,color:#2b2b2b
    classDef soporte fill:#4a8a94,stroke:#0d2b35,color:#fff
    classDef externo fill:#f0eee8,stroke:#b0a894,color:#555,stroke-dasharray: 5 5
    class BC6 generico
    class BC1,BC3,BC4,BC5 soporte
    class EXT externo
```

### 2.1 Dependencias entrantes

| Evento (routing key) | Origen | Patrón DDD | Manejador | Qué produce en BC6 |
|---|---|---|---|---|
| `paquetes.listos` | BC5 — Producción | Customer/Supplier | `PaquetesListosManejador` | Un `PaqueteRecibido` por paquete, en `POR_ASIGNAR`, con paciente, dirección geocodificada, etiqueta, contrato de catering y fecha del lote (§9.2.1) |
| `contrato.cancelado` | BC3 — Contratos | Event Notification | `ContratoCanceladoManejador` | Ninguno: se confirma sin efecto; las fechas llegan en `calendario.cancelado` (R-5, §9.2.2) |
| `calendario.cancelado` | BC4 — Catering | Event Notification | `CalendarioCanceladoManejador` | Descarta los paquetes y retira las paradas pendientes del paciente en esas fechas (§9.2.2) |

Es la **lista completa de entradas**; todas llegan por RabbitMQ (cola `ms-logistica.eventos`, §21). BC6 no expone endpoints de integración ni llama a otro microservicio (A4).

### 2.2 Dependencias salientes

| Evento | Routing key | Destino | Qué habilita |
|---|---|---|---|
| `RutaOptimizadaGenerada` | `ruta.optimizada` | Sin consumidor con efecto | Informativo (M8): seguimiento de la ruta para una futura app del repartidor |
| `EntregaConfirmada` | `entrega.confirmada` | BC1 — Pacientes | BC1 lo guarda en el historial de entregas del paciente, con la constancia (R-4). Habilitaría **HU-43** (§20) |
| `IncidenciaEntregaRegistrada` | `incidencia_entrega.registrada` | BC1 — Pacientes y **BC4 — Catering** | BC1 lo guarda en el historial de entregas (R-4); BC4 evalúa RN-23 y repone un día al final del calendario, según el catálogo solo con `PAQUETE_DANADO` |

Todos son Event Notification. Los contratos completos (campos, tipos, estilo y consumidores) viven en el catálogo de eventos; §9 dice qué hace BC6 con cada uno.

### 2.3 La cadena del `contratoCateringId` y del `pacienteId`

`contratoCateringId` nace en BC4 con el contrato que originó el calendario, viaja en `entregas_del_dia.confirmadas` a BC5, en `paquetes.listos` a BC6, y BC6 lo devuelve a BC4 dentro de `incidencia_entrega.registrada`. Lo mismo ocurre con `pacienteId`. **BC6 nunca los interpreta ni los resuelve: solo los transporta** (I14, §9.3).

### 2.4 Qué pasa si un vecino o el broker no está disponible

BC6 no llama a nadie en tiempo de ejecución, así que sigue operando con lo ya recibido:

- **Sin BC5, BC3 o BC4:** no llegan mensajes nuevos; rutas y entregas en curso siguen con el read model local (`paquetes_recibidos`).
- **Sin consumidores de BC1 o BC4:** los eventos quedan en `outbox_messages` con `procesado_en` nulo hasta que el broker los acepte.
- **Sin broker:** `OutboxPublisherBackgroundService` reintenta cada 3 s conservando el orden y sin contar intentos (§21.2); `ConsumidorEventosIntegracion` reconecta cada 5 s; `GET /health` responde 503 con `broker` en `NO_DISPONIBLE` (H2).
- **En los tests** el broker se desactiva (`RabbitMq:Habilitado=false`) y el publicador se sustituye por uno que captura (§15.4).

La idempotencia de I12 y el inbox (M5) hacen segura la entrega *at-least-once* de RabbitMQ.

---

## 3. Lenguaje ubicuo

El dominio se escribe **en español**, con estos nombres exactos en clases, métodos, eventos, códigos de error y tests (K1).

### 3.1 Términos del caso de estudio

| Término | Definición |
|---|---|
| **Repartidor** | Personal que transporta y entrega los paquetes. Tiene un vehículo de capacidad limitada y un estado de disponibilidad. |
| **Ruta de Entrega** | Secuencia optimizada de paradas que el repartidor sigue para entregar sus paquetes del día. |
| **Optimización de Ruta** | Cálculo del orden de paradas (vecino más cercano sobre distancia haversine). |
| **Geolocalización** | Coordenadas de una dirección de entrega, insumo de la optimización (RN-15). |
| **Listado de Entrega** | Paquetes asignados al repartidor con los datos de cada destinatario. |
| **Constancia de Entrega** | Evidencia de que el paquete fue recibido: tipo (foto/firma), evidencia, receptor, fecha/hora y coordenadas (RN-16). |
| **Incidencia de Entrega** | Reporte de una entrega no efectuada, con motivo: algunos imputables a la empresa (reponen día, RN-23), otros no (RN-21). |
| **Parada** | Unidad de la ruta correspondiente a un paquete/paciente. |
| **Estado de Entrega** | Situación de una parada: pendiente, entregada o con incidencia. |

### 3.2 Términos internos

| Término | Definición |
|---|---|
| **Vehículo** | Medio de transporte con capacidad finita (`Vehiculo.CapacidadPaquetes`). Existe por **RN-27**, regla derivada (§5.2). No se gestiona como flota (§20). |
| **Disponibilidad** | El repartidor no está comprometido con una ruta activa. Se consume al asignarle una ruta y se recupera al completarla o cancelarla. |
| **Paquete Recibido** | Registro local de un paquete anunciado por Producción, a la espera de ruta. **Read model**, no agregado (§9.4). |
| **Estado de Asignación** | `POR_ASIGNAR`, `ASIGNADO` o `DESCARTADO`. Local a BC6; **no viaja en ningún contrato**. |
| **Origen del recorrido** | `DireccionGeo` desde la que parte el cálculo (sede o depósito). Parámetro del comando de optimización, no configuración (§18.2). |
| **Evidencia** | Archivo binario (foto o firma) que respalda una constancia o una incidencia. Tabla `evidencias` (`bytea`), servida por URL autorizada; el dominio solo conoce la URL (§14.2.6). |
| **Paquete para Ruta** | VO de entrada (`PaqueteParaRuta`) con el que `RutaEntrega.Crear` recibe cada paquete, completo y validado. No se persiste. |
| **Parada Resuelta** | Parada en estado terminal: `ENTREGADO` con constancia o `NO_ENTREGADO` con incidencia (`ParadaEntrega.EstaResuelta()`). |

### 3.3 Términos que se confunden

- **`ConstanciaEntrega` vs. `Evidencia`.** La constancia es el VO con los metadatos (columnas de `paradas_entrega`); la evidencia es el archivo, en su propia tabla y apuntado solo por URL. Meter la imagen en el agregado arrastraría megabytes en cada carga de una ruta.
- **`EstadoRuta.EN_CAMINO` vs. `EstadoEntrega.EN_CAMINO`.** Dos enums distintos con un valor homónimo: el repartidor salió / la parada aún no se resolvió dentro de una ruta iniciada.
- **`PaqueteRecibido` vs. `PaqueteParaRuta` vs. `ParadaEntrega`.** El mismo paquete en tres momentos: read model de BC5, VO de entrada y entidad hija. Solo la última tiene ciclo de vida en BC6.
- **`ContratoId` (tipo) vs. `contratoCateringId` (campo).** El tipo es genérico; el campo se llama siempre `ContratoCateringId`/`contratoCateringId`, como fija el catálogo.
- **«Optimizar» no es «geocodificar»** (§4.1).

---

## 4. Historias de usuario

Cobertura: **HU-37 a HU-44**. Los códigos no se renumeran, no se reutilizan y no se inventan.

| HU | Historia | Tipo | Realización | Estado |
|---|---|---|---|---|
| **HU-37** | Como administrador, quiero asignar lotes de paquetes a repartidores para que conozcan su ruta del día. | Command | `CrearRutaCommand` → `POST /api/rutas` | Implementada |
| **HU-38** | Como sistema, quiero geolocalizar automáticamente cada dirección de entrega para poder calcular rutas optimizadas. | Command | `OptimizarRutaCommand` → `POST /api/rutas/{id}/optimizar` | Implementada (segunda mitad, §4.1) |
| **HU-39** | Como repartidor, quiero recibir mi listado de entregas del día con ruta optimizada para organizar mi recorrido. | Query + Command | `GetRutaDelDiaQuery` → `GET /api/rutas?repartidorId=&fecha=`; `GetMapaRutaQuery` → `GET /api/rutas/{id}/mapa`; `IniciarRutaCommand` → `POST /api/rutas/{id}/iniciar` | Implementada |
| **HU-40** | Como repartidor, quiero registrar la entrega de cada paquete (foto o firma) como constancia de que fue recibido. | Command | `ConfirmarEntregaCommand` (multipart) → `POST /api/rutas/{rutaId}/paradas/{paradaId}/confirmar` | Implementada |
| **HU-41** | Como repartidor, quiero reportar una incidencia cuando no pueda entregar un paquete para que el sistema lo notifique. | Command | `ReportarIncidenciaCommand` (multipart) → `POST /api/rutas/{rutaId}/paradas/{paradaId}/incidencia` | Implementada |
| **HU-42** | Como administrador, quiero consultar el estado en tiempo real de todas las entregas del día para monitorear el servicio. | Query | `GetEstadoEntregasQuery` → `GET /api/entregas?fecha=` | Implementada |
| **HU-43** ⚠ | Como paciente, quiero recibir una notificación cuando mi paquete ha sido entregado para confirmar su recepción. | Evento publicado | `EntregaConfirmada` (`entrega.confirmada`) | **Fuera de alcance** (§20.1) |
| **HU-44** | Como administrador, quiero consultar el historial de constancias de entregas para resolver reclamos de pacientes. | Query | `GetHistorialConstanciasQuery` → `GET /api/constancias` | Implementada |

### 4.1 HU-38 y el alcance de la geolocalización

La **geocodificación** (texto → coordenadas) ocurre en **BC4**, dueño de la libreta de direcciones (RN-15 lo hace responsable y a BC6 participante). BC6 recibe las coordenadas dentro de `DireccionGeo` y las declara **obligatorias** (`DIRECCION_COORDENADAS_REQUERIDAS`). BC6 aporta la segunda mitad, «para poder calcular rutas optimizadas» (§12.4): el entregable verificable de la historia —una ruta cuyo orden depende de la geografía— está aquí.

### 4.2 HU-43 fuera de alcance

Ningún microservicio notifica hoy. El paciente sí puede consultar sus entregas en BC1 (`GET /api/pacientes/{id}/entregas`, R-4), pero eso es una consulta. Qué deja listo BC6 para la historia: §20.1.

---

## 5. Modelo de dominio

### 5.1 Diagrama de clases

```mermaid
classDiagram
    direction LR

    class RutaEntrega {
        <<Aggregate Root>>
        +Guid Id
        +RutaId RutaId
        +DateOnly Fecha
        +RepartidorId RepartidorId
        +EstadoRuta Estado
        +decimal DistanciaTotalKm
        +int TiempoEstimadoMin
        -bool _optimizada
        +IReadOnlyCollection~ParadaEntrega~ Paradas
        +Crear(fecha, repartidorId, paquetes) RutaEntrega$
        +Optimizar(origen) void
        +Iniciar() void
        +ConfirmarEntrega(paradaId, constancia) void
        +ReportarIncidencia(paradaId, incidencia) void
        +Completar() void
        +Cancelar(motivo) void
        +RetirarParadas(paqueteIds, motivo) PaqueteId[]
        +ObtenerSiguienteParada() ParadaEntrega
        -BuscarParada(paradaId) ParadaEntrega
    }

    class ParadaEntrega {
        <<Entity>>
        +Guid Id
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
        ~AsignarOrden(orden) void
        ~ReiniciarOrden() void
        ~MarcarEnCamino() void
        ~ConfirmarEntrega(constancia) void
        ~ReportarIncidencia(incidencia) void
        +EstaResuelta() bool
    }

    class Repartidor {
        <<Aggregate Root>>
        +Guid Id
        +RepartidorId RepartidorId
        +string Nombre
        +string Telefono
        +Vehiculo Vehiculo
        +bool Disponible
        +EstaDisponible() bool
        +TieneCapacidadPara(cantidadPaquetes) bool
        +AsignarRuta() void
        +Liberar() void
    }

    class Vehiculo
    <<Value Object>> Vehiculo
    class DireccionGeo {
        <<Value Object>>
        +DistanciaHasta(otra) decimal
        +Clonar() DireccionGeo
    }
    class Coordenadas
    <<Value Object>> Coordenadas
    class ConstanciaEntrega {
        <<Value Object>>
        +Clonar() ConstanciaEntrega
    }
    class IncidenciaEntrega {
        <<Value Object>>
        +Clonar() IncidenciaEntrega
    }
    class PaqueteParaRuta
    <<Value Object>> PaqueteParaRuta

    RutaEntrega "1" *-- "1..*" ParadaEntrega : contiene
    RutaEntrega "0..*" ..> "1" Repartidor : referencia por RepartidorId
    RutaEntrega ..> "1..*" PaqueteParaRuta : recibe en Crear
    ParadaEntrega *-- DireccionGeo : entrega en
    ParadaEntrega *-- "0..1" ConstanciaEntrega : resuelta con
    ParadaEntrega *-- "0..1" IncidenciaEntrega : fallida con
    PaqueteParaRuta *-- DireccionGeo
    DireccionGeo *-- Coordenadas
    ConstanciaEntrega *-- "0..1" Coordenadas : confirmada en
    Repartidor *-- Vehiculo : conduce
```

Los campos de cada Value Object están en §5.4, los enums en §5.5 y los eventos de dominio en §8.1. Lecturas del diagrama:

- `ParadaEntrega` es **composición** `1..*`: no existe fuera de su ruta y una ruta nunca tiene cero paradas (I1). Sus mutadores (`~`) son `internal`: toda operación sobre una parada entra por la ruta.
- `RutaEntrega` **no contiene** a `Repartidor`: lo referencia por id (§5.2).
- `ConstanciaEntrega` e `IncidenciaEntrega` son `0..1` cada una; la exclusión mutua, que el diagrama no dibuja, es I5 (§5.4).

### 5.2 Límites de los agregados

**`RutaEntrega`** es la unidad de consistencia de la operación de entrega: orden de las paradas, estado del recorrido y desenlace de cada punto cambian juntos. Dentro quedan `ParadaEntrega` (colección `_paradas`, `OnDelete.Cascade`), las `DireccionGeo` + `Coordenadas` copiadas al crear cada parada, la constancia o incidencia de cada parada y los resultados de `Optimizar` (`DistanciaTotalKm`, `TiempoEstimadoMin`, `_optimizada`). La ruta valida su estado (`EN_CAMINO`) y delega en la parada, que valida el suyo (I4). **No existe ni debe existir un `ParadaEntregaRepository`.**

**`Repartidor`** es raíz porque su ciclo de vida es independiente: existe antes de tener rutas y sobrevive a todas. Dentro solo queda `Vehiculo`. Su único estado mutable es `Disponible`: `AsignarRuta()` lo consume (lanza `I2_REPARTIDOR_NO_DISPONIBLE` si ya estaba tomado) y `Liberar()` lo recupera, de forma **idempotente**. `EstaDisponible()` (estado) y `TieneCapacidadPara(n)` (comparación pura contra `Vehiculo.CapacidadPaquetes`, consultable desde Application) son métodos distintos.

> **`Vehiculo` sale de RN-27**, regla **derivada** propia de este servicio: el enunciado no menciona vehículos ni capacidad, y RN-13 solo dice que el repartidor «recibe un conjunto de paquetes». Alcance mínimo: acotar la asignación; nómina, turnos y flota siguen fuera (§20).

Por qué **no** son un solo agregado (aunque una ruta tiene un repartidor y se modifican juntos al crearla), y por qué `ParadaEntrega` no es agregado propio: §18.1. El precio de la separación es que la ruta no valida sola la disponibilidad: I2 e I11 son invariantes de orquestación (§6.2), probadas en Application (§15.2) e I11 con índice único filtrado (§14.3).

### 5.3 IDs tipados

Seis ids, todos `sealed record` con `Guid Value`, constructor privado, `New()` y `From(Guid)`, validados por `TypedIdValidator.Validar`, que rechaza `Guid.Empty` con `ID_INVALIDO` y el nombre del campo (D2.1).

| ID tipado | Dónde aparece | Origen del valor |
|---|---|---|
| `RutaId` | `RutaEntrega.RutaId` (computado), eventos | BC6, en `Crear` |
| `ParadaId` | `ParadaEntrega.ParadaId` (computado), eventos | BC6, en el constructor de la parada |
| `RepartidorId` | `RutaEntrega.RepartidorId`, `Repartidor.RepartidorId` (computado) | BC6, al registrar el repartidor |
| `PaqueteId` | `ParadaEntrega.PaqueteId`, `PaqueteParaRuta` | **Externo**: BC5, identificador de tracking de RN-17 |
| `PacienteId` | `ParadaEntrega.PacienteId`, `PaqueteParaRuta` | **Externo**: nace en BC1 |
| `ContratoId` | `ParadaEntrega.ContratoCateringId`, `PaqueteParaRuta` | **Externo**: nace en BC3/BC4, se transporta sin interpretar |

- **Referencia, no `record struct`:** un id ausente es `null`, así `PaqueteParaRuta` puede validar `paqueteId is null`.
- **Los ids de agregado y entidad son propiedades computadas** (`RutaId => RutaId.From(Id)`) sobre el `Guid Id` de `Entity`: EF materializa con el constructor privado y un campo almacenado quedaría nulo. Los ids que llegan de fuera (`PaqueteId`, `PacienteId`, `ContratoId`, y `RepartidorId` en la ruta) sí son columnas, con `HasConversion(id => id.Value, value => TipoId.From(value))`.
- **Regla de consulta:** en LINQ traducido a SQL se compara el id tipado completo, nunca `.Value` (lanza `InvalidOperationException` en ejecución, sin fallar al compilar ni con repositorios fake). Se aplica en `RepartidorRepository.TieneRutaActivaAsync` y en `GetRutaDelDiaHandler`, que tipa el guid antes del `Where`:

```csharp
var repartidorId = RepartidorId.From(request.RepartidorId);
.FirstOrDefaultAsync(r => r.RepartidorId == repartidorId && r.Fecha == request.Fecha, ct)
```

- **La misma trampa en `EF.Property<T>`:** una FK sombra cuyo tipo CLR es un id tipado falla con `EF.Property<Guid>` («no coercion operator»); se usa `EF.Property<RutaId?>` y se desenvuelve `.Value` en memoria. Hoy no se dispara: la FK sombra `RutaId` de `paradas_entrega` es `Property<Guid>("RutaId")` porque la PK de `rutas` es un `Guid` sin convertir; tipar esa PK la activaría.

### 5.4 Value Objects

| VO | Campos | Qué valida | Error | Mapeo |
|---|---|---|---|---|
| Ids tipados | `Guid Value` | `From` rechaza `Guid.Empty` | `ID_INVALIDO` | `ValueConverter` a `uuid` |
| `Coordenadas` | `Latitud`, `Longitud` (`decimal`) | Latitud en `[-90, 90]`; longitud en `[-180, 180]` | `COORDENADAS_LATITUD_INVALIDA`, `COORDENADAS_LONGITUD_INVALIDA` | `OwnsOne` anidado en `DireccionGeo` y `ConstanciaEntrega` |
| `DireccionGeo` | `Calle`, `Zona`, `Ciudad`, `Referencia?`, `Coordenadas` | Calle, zona y ciudad no vacías; coordenadas no nulas (RN-15) | `DIRECCION_CALLE_REQUERIDA`, `DIRECCION_ZONA_REQUERIDA`, `DIRECCION_CIUDAD_REQUERIDA`, `DIRECCION_COORDENADAS_REQUERIDAS` | `OwnsOne`, 4 columnas + `OwnsOne(Coordenadas)` |
| `Vehiculo` | `Tipo`, `Placa`, `CapacidadPaquetes` | Tipo y placa no vacíos; capacidad `> 0` | `VEHICULO_TIPO_REQUERIDO`, `VEHICULO_PLACA_REQUERIDA`, `VEHICULO_CAPACIDAD_INVALIDA` | `OwnsOne`, 3 columnas |
| `ConstanciaEntrega` | `FechaHora`, `Tipo`, `UrlEvidencia`, `ReceptorNombre`, `CoordenadasConfirmacion?` | URL y receptor no vacíos; coordenadas opcionales | `CONSTANCIA_URL_REQUERIDA`, `CONSTANCIA_RECEPTOR_REQUERIDO` | **`OwnsOne` opcional (0..1)** + `OwnsOne` anidado opcional |
| `IncidenciaEntrega` | `FechaHora`, `Motivo`, `Descripcion`, `UrlFoto?` | Descripción no vacía; foto opcional | `INCIDENCIA_DESCRIPCION_REQUERIDA` | **`OwnsOne` opcional (0..1)**, 4 columnas |
| `PaqueteParaRuta` | `PaqueteId`, `PacienteId`, `PacienteNombre`, `DireccionEntrega`, `ContratoCateringId` | Los cinco obligatorios | `PAQUETE_RUTA_*_REQUERIDO` | **No se persiste**: vive solo durante `Crear` |
| `EtiquetaPaquete` | `PaqueteId`, `NombrePaciente`, `NroIdentificacion`, `DireccionEntrega`, `Fecha`, `CodigoQR?` | Ninguna: dato replicado de BC5 | — | `OwnsOne` del read model, anidado a tres niveles |

Todos son `sealed record` con setters privados y constructor privado sin parámetros para EF.

**Constancia e incidencia, excluyentes (I5).** C# no tiene uniones etiquetadas, así que la exclusión vive en las dos únicas operaciones que los crean: cada una asigna un VO y **anula el otro**, y el guard `EstaResuelta()` impide una segunda resolución, de modo que la anulación nunca destruye evidencia real:

```csharp
public void ConfirmarEntrega(ConstanciaEntrega constancia)
{
    if (EstaResuelta()) throw new DomainException(ParadaEntregaErrors.TransicionInvalida());   // I4
    if (constancia is null) throw new DomainException(ParadaEntregaErrors.ConstanciaRequerida()); // I5
    Estado = EstadoEntrega.ENTREGADO;
    Constancia = constancia;
    Incidencia = null;
}
```

En EF son owned types opcionales sin configuración especial: una fila con todas sus columnas en `null` es «sin instancia», así que sus diez columnas son nullable (§14.2.2). `CoordenadasConfirmacion` es un opcional **dentro de** un opcional: una entrega sin GPS tiene la constancia poblada y `constancia_confirmacion_latitud`/`_longitud` en `null`.

**`PaqueteParaRuta`** es la frontera donde Application deja de manipular el read model y el dominio empieza a garantizar invariantes: ninguna parada nace sin `pacienteId` ni `contratoCateringId` (mitad estructural de I14).

**`DireccionGeo.DistanciaHasta(otra)`** implementa haversine (§12.4) y es la única pieza de cálculo geográfico del dominio: la distancia es propiedad de las direcciones, no de la ruta.

**`Clonar()` y owned types.** Una instancia de owned type no puede compartirse entre dos dueños: el `SaveChanges` deja las columnas en `null` para todos menos uno y el error solo aparece cuando PostgreSQL rechaza el `NOT NULL` (ningún test en memoria lo detecta). `DireccionGeo` cruza dueños (read model → `PaqueteParaRuta` → `ParadaEntrega`) y se clona **dos veces**: en `CrearRutaCommandHandler` (`p.DireccionEntrega.Clonar()`, protege al read model) y en el constructor de `ParadaEntrega` (garantiza la regla desde el dominio). `ConstanciaEntrega` e `IncidenciaEntrega` también exponen `Clonar()` y sus asignaciones lo aplican, por defensa ante un refactor que las copie. `Vehiculo` no lo necesita: nunca cruza dueños.

### 5.5 Enumeraciones

| Enum | Valores | Origen | Persistencia |
|---|---|---|---|
| `EstadoRuta` | `PENDIENTE`, `EN_CAMINO`, `COMPLETADA`, `CON_INCIDENCIAS`, `CANCELADA` | Local | `HasConversion<string>()` → `text` |
| `EstadoEntrega` | `PENDIENTE`, `EN_CAMINO`, `ENTREGADO`, `NO_ENTREGADO` | Local | `HasConversion<string>()` → `text` |
| `EstadoAsignacion` | `POR_ASIGNAR`, `ASIGNADO`, `DESCARTADO` | Local, del read model (en `Application`). `DESCARTADO`: su fecha de entrega se canceló (§9.2.2) | `HasConversion<string>()` → `text` |
| `TipoConstancia` | `FOTO`, `FIRMA` | **Compartido** (catálogo); BC6 es el propietario | `text` nullable |
| `MotivoIncidencia` | `PACIENTE_AUSENTE`, `DIRECCION_NO_ENCONTRADA`, `PAQUETE_DANADO`, `RECHAZADO_POR_PACIENTE`, `OTRO` | **Compartido** (catálogo); BC6 es el propietario | `text` nullable |

- Viajan **como string en mayúsculas, nunca como ordinal**, en HTTP y en eventos (§9.5).
- **Miembros en `SCREAMING_SNAKE_CASE`, con el nombre exacto del contrato.** Los dos endpoints multipart enlazan enums con el model binder por defecto (`Enum.TryParse(..., ignoreCase: true)` contra el nombre del miembro), no con `JsonStringEnumConverter`: `"DIRECCION_NO_ENCONTRADA"` no coincide con un miembro `DireccionNoEncontrada` ni ignorando mayúsculas y el binding fallaría. Quien los renombre a PascalCase debe introducir una conversión de ida y vuelta (`ToWire`/`FromWire`) en el binding multipart, los tres traductores de eventos y los mapeadores de DTO (§18.1).
- **No hay estado `INCIDENCIA`:** una entrega fallida es `NO_ENTREGADO` con una `IncidenciaEntrega` (§18.1).
- **Ninguna invariante depende de un valor de `MotivoIncidencia`:** se registra y transmite sin interpretar (RN-23 es de BC4).

### 5.6 Métodos de negocio

Cada método hace cumplir al menos una invariante y la mayoría emite un evento: el modelo no es anémico.

#### `RutaEntrega`

| Método | Qué hace | Invariantes | Evento |
|---|---|---|---|
| `static Crear(fecha, repartidorId, paquetes)` | Exige al menos un `PaqueteParaRuta`. Crea la ruta `PENDIENTE` y una `ParadaEntrega` `PENDIENTE` con `Orden = 0` por paquete. | **I1**, **I14** estructural | `RutaCreada` |
| `Optimizar(origen)` | Exige `PENDIENTE`. Vecino más cercano desde `origen`, órdenes `1..n`, distancia y tiempo, marca `_optimizada` y verifica la secuencia. | **I3**, **I8** (guard explícito) | `RutaOptimizadaGenerada` |
| `Iniciar()` | Exige `PENDIENTE` **y** `_optimizada`. Pasa las paradas `PENDIENTE` y la ruta a `EN_CAMINO`. | **I3** | `RutaIniciada` |
| `ConfirmarEntrega(paradaId, constancia)` | Exige `EN_CAMINO`, busca la parada dentro de sus límites y delega. | **I4** (ruta), **I14** (propaga `PacienteId`) | `EntregaConfirmada` |
| `ReportarIncidencia(paradaId, incidencia)` | Simétrico; el `ContratoCateringId` del evento sale **de la parada**, nunca de un parámetro. | **I4**, **I14** | `IncidenciaEntregaRegistrada` |
| `Completar()` | Exige todas las paradas resueltas y determina el estado final. | **I6**, **I7** | `RutaCompletada` |
| `Cancelar(motivo)` | Exige `PENDIENTE` o `EN_CAMINO` y motivo. Adjunta al evento los `PaqueteId` de las paradas **no resueltas**. | **I13** | `RutaCancelada` |
| `RetirarParadas(paqueteIds, motivo)` | Exige `PENDIENTE` y motivo. Quita las paradas no resueltas de esos paquetes, reinicia el `Orden` de las restantes, `_optimizada = false`, distancia y tiempo a cero, y devuelve los retirados. Si la ruta queda vacía, se cancela con el mismo motivo. | **I15**; arrastra **I3** e **I1**/**I13** | `ParadasRetiradas` (y `RutaCancelada` si queda vacía) |
| `ObtenerSiguienteParada()` | Consulta pura: la parada no resuelta de menor `Orden`, o `null`. | — | — |
| `BuscarParada(paradaId)` (privado) | Lanza si el id no pertenece a la ruta. | `PARADA_NO_ENCONTRADA` como `Validation`, **nunca `NotFound`** (§13) | — |

- **`Completar()` no comprueba `EN_CAMINO` explícitamente** (D-11): una parada solo se resuelve desde `EN_CAMINO`, así que una ruta `PENDIENTE` cae siempre en I6. Es una garantía derivada: un camino nuevo para resolver paradas debe reintroducir la comprobación.
- **`Cancelar()` no toca las paradas:** las resueltas conservan su evidencia (RN-16); los paquetes de las no resueltas vuelven al pool por I9.

#### `ParadaEntrega`

| Método | Qué hace | Invariantes |
|---|---|---|
| `AsignarOrden(orden)` | Fija la posición; rechaza `< 1`. | **I8** (mitad local) |
| `ReiniciarOrden()` | Devuelve el orden a `0` (desde `RetirarParadas`). | — (I3: hay que reoptimizar) |
| `MarcarEnCamino()` | Pasa a `EN_CAMINO` (desde `Iniciar`). | — |
| `ConfirmarEntrega(constancia)` | Exige no resuelta y constancia no nula; `ENTREGADO`, asigna constancia y **anula la incidencia**. | **I4**, **I5** |
| `ReportarIncidencia(incidencia)` | Simétrico: `NO_ENTREGADO` y **anula la constancia**. | **I4**, **I5** |
| `EstaResuelta()` | `ENTREGADO` o `NO_ENTREGADO`. Base de I4, I6, I7, I9 e I13. | — |

Todos menos `EstaResuelta()` son `internal`. Los eventos los emite **la ruta**: el consumidor necesita el `RutaId` y la parada no lo conoce.

#### `Repartidor`

| Método | Qué hace | Invariantes |
|---|---|---|
| `EstaDisponible()` | Consulta del estado. | — |
| `TieneCapacidadPara(cantidadPaquetes)` | Comparación pura contra la capacidad del vehículo (límite inclusivo). | **I2** (capacidad) |
| `AsignarRuta()` | Consume la disponibilidad; lanza si ya estaba tomado. | **I2** (disponibilidad), refuerzo de **I11** |
| `Liberar()` | Devuelve la disponibilidad. **Idempotente**: la invocan dos políticas (§8.2) y un reproceso no debe fallar. | **I11** |

---

## 6. Invariantes

Prefijo `I`. Los códigos no se reutilizan ni se renumeran. Cada una cita su código en el código fuente (`// I4 (RN-16)`).

### 6.1 Tabla de invariantes

| # | Invariante | Dónde se hace cumplir | RN | Código de error | `ErrorType` → HTTP |
|---|---|---|---|---|---|
| **I1** | Una ruta debe tener al menos una parada. | `RutaEntrega.Crear` — **Domain** | RN-13 | `I1_RUTA_SIN_PARADAS` | `Validation` → 400 |
| **I2** | El repartidor debe estar disponible y su vehículo tener capacidad suficiente para los paquetes asignados. | Disponibilidad: `Repartidor.AsignarRuta()` — **Domain**. Capacidad: `CrearRutaCommandHandler` vía `TieneCapacidadPara(n)` — **Application** | **RN-27**, RN-13 | `I2_REPARTIDOR_NO_DISPONIBLE` (mismo código, ambos caminos) | `Conflict` → 409 |
| **I3** | Una ruta solo se optimiza si está `PENDIENTE`, y solo se inicia si está `PENDIENTE` **y** ya fue optimizada. | `RutaEntrega.Optimizar()`, `RutaEntrega.Iniciar()` — **Domain** | RN-13, RN-15 | `I3_RUTA_NO_PENDIENTE`, `I3_RUTA_NO_OPTIMIZADA` | `Conflict` → 409 |
| **I4** | Solo se confirma o se reporta una parada si la ruta está `EN_CAMINO` y la parada no está resuelta. | Ruta en `RutaEntrega.ConfirmarEntrega`/`ReportarIncidencia`; parada en `ParadaEntrega` — **Domain, ambos niveles** | RN-16 | `I4_TRANSICION_INVALIDA` | `Conflict` → 409 |
| **I5** | Una parada no puede tener constancia e incidencia a la vez. `ENTREGADO` exige constancia; `NO_ENTREGADO` exige incidencia. | `ParadaEntrega.ConfirmarEntrega` / `ReportarIncidencia` — **Domain** (asigna un VO y anula el otro); respaldo `CHECK` en la base (§14.3) | RN-16 | `I5_CONSTANCIA_REQUERIDA`, `I5_INCIDENCIA_REQUERIDA` | `Validation` → 400 |
| **I6** | Una ruta solo se completa cuando **todas** sus paradas están en estado terminal. | `RutaEntrega.Completar()` — **Domain** | RN-16 | `I6_PARADAS_PENDIENTES` | `Conflict` → 409 |
| **I7** | Si alguna parada terminó `NO_ENTREGADO`, la ruta se completa como `CON_INCIDENCIAS`; si todas terminaron `ENTREGADO`, como `COMPLETADA`. | `RutaEntrega.Completar()` — **Domain** | RN-16 | — (no lanza: **determina** el estado final) | — |
| **I8** | El orden de las paradas es único y consecutivo desde 1 dentro de la ruta. | `RutaEntrega.Optimizar()` con **guard explícito** al final — **Domain**; `ParadaEntrega.AsignarOrden` rechaza `< 1` | RN-13, RN-15 | `I8_ORDEN_PARADAS_INVALIDO` | `Validation` → 400 |
| **I9** | Un paquete solo puede estar asignado a una ruta. Al cancelar la ruta, sus paquetes no resueltos vuelven a `POR_ASIGNAR`. | Unicidad: `CrearRutaCommandHandler` contra el pool `POR_ASIGNAR` — **Application**; frente a concurrencia, `PaqueteRecibidoStore.MarcarAsignadosAsync` vuelve a exigir `POR_ASIGNAR` y `paquetes_recibidos` lleva `xmin` como token — **Infrastructure**. Reposición: `ReponerPaquetesAlCancelarRutaPolicy` — **Application** | RN-17 | `I9_PAQUETE_YA_ASIGNADO` | `Conflict` → 409 |
| **I10** | Todos los paquetes de una ruta corresponden a la misma fecha de entrega, y esa fecha es la de la ruta. | `CrearRutaCommandHandler` — **Application** | RN-10 | `I10_PAQUETES_FECHA_DISTINTA` | `Validation` → 400 |
| **I11** | Un repartidor tiene como máximo **una ruta activa** (`PENDIENTE` o `EN_CAMINO`). | `CrearRutaCommandHandler` vía `IRepartidorRepository.TieneRutaActivaAsync` — **Application**; refuerzo en `Repartidor.AsignarRuta()` — **Domain**; índice único filtrado — **Infrastructure**. Liberación por políticas | **RN-27** | `I11_REPARTIDOR_CON_RUTA_ACTIVA` | `Conflict` → 409 |
| **I12** | El manejador de `paquetes.listos` es idempotente: recibir el mismo `PaquetesListosParaEntrega` no duplica paquetes ni pisa su estado de asignación. Upsert por `paqueteId`. | `IPaqueteRecibidoStore.UpsertAsync` — **Infrastructure** | M6, RN-17 | — (el duplicado se **ignora**) | — |
| **I13** | `Cancelar` solo se admite desde `PENDIENTE` o `EN_CAMINO`, con motivo obligatorio. | `RutaEntrega.Cancelar()` — **Domain** | RN-13 | `I13_RUTA_NO_CANCELABLE`, `I13_MOTIVO_REQUERIDO` | `Conflict` → 409 / `Validation` → 400 |
| **I14** | Toda parada conserva el `pacienteId` y el `contratoCateringId` del paquete que la originó, y ambos viajan **sin transformación** en `EntregaConfirmada` e `IncidenciaEntregaRegistrada`. | Estructural en `PaqueteParaRuta` y el constructor de `ParadaEntrega` — **Domain**; traducción en `PublicarEntregaConfirmadaHandler` y `PublicarIncidenciaEntregaRegistradaHandler` — **Application** | RN-16, RN-23 | `PAQUETE_RUTA_PACIENTE_ID_REQUERIDO`, `PAQUETE_RUTA_CONTRATO_CATERING_REQUERIDO` | `Validation` → 400 |
| **I15** | Las paradas de una entrega cancelada solo se retiran de una ruta `PENDIENTE`, y nunca una parada resuelta. Al retirarlas la ruta deja de estar optimizada (I3), y si se queda sin paradas se cancela (I1, I13). Hoy las cancelaciones llegan solo por fechas (`calendario.cancelado`, §9.2.2). | `RutaEntrega.RetirarParadas` — **Domain** | Caso de estudio (cancelación) | `I15_RUTA_NO_PENDIENTE_PARA_RETIRO`, `I15_MOTIVO_REQUERIDO` | `Conflict` → 409 / `Validation` → 400 |

### 6.2 Invariantes de orquestación

**I2 (capacidad), I9, I10, I11 e I12** cruzan agregados o consultan un repositorio y no pueden vivir en `RutaEntrega`:

- **I2 (capacidad):** compara contra el vehículo de **otro agregado**.
- **I9:** pregunta sobre el pool completo de paquetes recibidos.
- **I10:** la fecha del lote vive en el read model.
- **I11:** consulta la tabla `rutas` entera.
- **I12:** propiedad del adaptador de persistencia del read model.

Sus `Error` se declaran igual en Domain (`RutaErrors`) para reutilizar el mismo código y `ErrorType` desde ambas capas. **El agregado solo no garantiza estas cinco**: por eso §15.2 exige un test de Application por cada una e I11 tiene respaldo físico (§14.3).

### 6.3 Notas sobre invariantes concretas

- **I8 lleva guard explícito:** el `1..n` emerge del bucle de `Optimizar()`; al terminar se comprueba que los órdenes, ordenados, son `Enumerable.Range(1, _paradas.Count)`. Protege de un refactor del algoritmo.
- **I2 usa un código para dos causas** (repartidor tomado / vehículo sin capacidad), ambas 409: son dos caminos de la misma regla, «este repartidor no puede tomar esta ruta»; el mensaje los distingue.
- **I9 e I10 se distinguen con una consulta:** `ObtenerPorAsignarAsync` devuelve **todos** los `POR_ASIGNAR` sin filtrar por fecha. Un `paqueteId` ausente → I9 (asignado o inexistente); presente con otra fecha → I10. Filtrar por fecha daría el error equivocado.
- **Concurrencia de I9 (R-17):** el pool se lee sin tracking, así que dos creaciones simultáneas pueden ver el mismo paquete libre. `MarcarAsignadosAsync` relee las filas trackeadas filtrando `POR_ASIGNAR` (si falta alguna, `I9_PAQUETE_YA_ASIGNADO`), y entre esa relectura y el commit el `xmin` de `paquetes_recibidos` hace fallar el segundo commit con 409 `CONFLICTO_DE_CONCURRENCIA` (F13). I11 lo cubre el índice `UX_rutas_repartidor_activa`.

---

## 7. Máquinas de estado

### 7.1 Ciclo de vida de `RutaEntrega`

```mermaid
stateDiagram-v2
    direction LR
    [*] --> PENDIENTE : Crear · I1

    PENDIENTE --> PENDIENTE : Optimizar origen · I3 I8
    PENDIENTE --> EN_CAMINO : Iniciar · I3 exige optimizada
    PENDIENTE --> CANCELADA : Cancelar motivo · I13
    PENDIENTE --> PENDIENTE : RetirarParadas · I15 · deja de estar optimizada
    PENDIENTE --> CANCELADA : RetirarParadas que vacía la ruta · I15 I13

    EN_CAMINO --> EN_CAMINO : ConfirmarEntrega · I4 I5
    EN_CAMINO --> EN_CAMINO : ReportarIncidencia · I4 I5
    EN_CAMINO --> COMPLETADA : Completar · I6 I7 todas ENTREGADO
    EN_CAMINO --> CON_INCIDENCIAS : Completar · I6 I7 alguna NO_ENTREGADO
    EN_CAMINO --> CANCELADA : Cancelar motivo · I13

    COMPLETADA --> [*]
    CON_INCIDENCIAS --> [*]
    CANCELADA --> [*]
```

`COMPLETADA`, `CON_INCIDENCIAS` y `CANCELADA` son terminales; las dos primeras las decide I7, no el comando. `Optimizar` es repetible mientras la ruta siga `PENDIENTE` y recalcula todo desde cero. En `CANCELADA` las paradas resueltas conservan su evidencia y los paquetes no resueltos vuelven a `POR_ASIGNAR` (I9).

### 7.2 Ciclo de vida de `ParadaEntrega`

```mermaid
stateDiagram-v2
    direction LR
    [*] --> PENDIENTE : constructor · Orden 0 · sin constancia ni incidencia

    PENDIENTE --> EN_CAMINO : MarcarEnCamino · desde RutaEntrega.Iniciar

    EN_CAMINO --> ENTREGADO : ConfirmarEntrega constancia · I4 I5
    EN_CAMINO --> NO_ENTREGADO : ReportarIncidencia incidencia · I4 I5

    ENTREGADO --> [*]
    NO_ENTREGADO --> [*]
```

- `ENTREGADO` (constancia poblada, incidencia anulada) y `NO_ENTREGADO` (al revés; dispara RN-23 en BC4) son terminales: reintentar es `I4_TRANSICION_INVALIDA` (409), así que una constancia registrada no se sobrescribe (evidencia inmutable, RN-16). Ninguno se alcanza sin su VO (I5).
- `EN_CAMINO` de la parada lo pone `RutaEntrega.Iniciar()` en bloque: el repartidor salió con todo el lote. `ObtenerSiguienteParada()` es una consulta, no una transición.

### 7.3 Sin máquina de estados

- **`Repartidor`:** solo `bool Disponible` (`AsignarRuta()` → `false`, `Liberar()` → `true`, idempotente). No hay estados «de baja» ni «en descanso»: RR. HH. y flota están fuera de alcance.
- **Value Objects:** inmutables; una constancia no cambia y corregirla exigiría otra, cosa que I4 impide.
- **`PaqueteRecibido.EstadoAsignacion`** (read model): `POR_ASIGNAR → ASIGNADO` al entrar en una ruta (I9) y `ASIGNADO → POR_ASIGNAR` al cancelarse esa ruta, varias veces si hace falta; `DESCARTADO` es terminal (§9.2.2).

---

## 8. Eventos de dominio y políticas

### 8.1 Eventos de dominio

Los agregados los registran con `AddDomainEvent`; `UnitOfWork.CommitAsync` los recoge, los limpia y los publica por MediatR **antes de `SaveChangesAsync`** (§14.4). Son `record : DomainEvent` con tipos del dominio (ids tipados, VO), sin aplanar.

| Evento | Quién lo emite | Payload | Quién reacciona |
|---|---|---|---|
| `RutaCreada` | `RutaEntrega.Crear` | `RutaId`, `RepartidorId`, `Fecha`, `PaqueteIds[]` | Nadie: registro del hecho |
| `RutaOptimizadaGenerada` | `RutaEntrega.Optimizar` | `RutaId`, `RepartidorId`, `Fecha`, `ParadasOrdenadas[]` (`ParadaId`, `Orden`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `DireccionEntrega`) | `PublicarRutaOptimizadaGeneradaHandler` → §9.1 |
| `RutaIniciada` | `RutaEntrega.Iniciar` | `RutaId`, `RepartidorId` | Nadie |
| `EntregaConfirmada` | `RutaEntrega.ConfirmarEntrega` | `RutaId`, `ParadaId`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `Constancia` | `PublicarEntregaConfirmadaHandler` → §9.1 |
| `IncidenciaEntregaRegistrada` | `RutaEntrega.ReportarIncidencia` | `RutaId`, `ParadaId`, `PaqueteId`, `PacienteId`, `PacienteNombre`, **`ContratoCateringId`**, `Incidencia` | `PublicarIncidenciaEntregaRegistradaHandler` → §9.1 |
| `RutaCompletada` | `RutaEntrega.Completar` | `RutaId`, `RepartidorId`, `EstadoFinal` | `LiberarRepartidorAlCompletarRutaPolicy` |
| `RutaCancelada` | `RutaEntrega.Cancelar` | `RutaId`, `RepartidorId`, `Motivo`, `PaqueteIdsNoResueltos[]` | `LiberarRepartidorAlCancelarRutaPolicy`, `ReponerPaquetesAlCancelarRutaPolicy` |
| `ParadasRetiradas` | `RutaEntrega.RetirarParadas` (I15) | `RutaId`, `PaqueteIds[]`, `Motivo` | Nadie; los paquetes los descarta el handler (§9.2.2). Si la ruta queda vacía, se emite además `RutaCancelada` |

`RutaCancelada` lleva los paquetes no resueltos para que la política que los repone no tenga que consultar el agregado.

### 8.2 Políticas

`INotificationHandler<T>` que reaccionan a eventos de dominio, nunca desde los handlers de comando:

| Política | Reacciona a | Efecto | Sostiene |
|---|---|---|---|
| `LiberarRepartidorAlCompletarRutaPolicy` | `RutaCompletada` | Carga el repartidor y ejecuta `Liberar()` | I11 |
| `LiberarRepartidorAlCancelarRutaPolicy` | `RutaCancelada` | Carga el repartidor y ejecuta `Liberar()` | I11 |
| `ReponerPaquetesAlCancelarRutaPolicy` | `RutaCancelada` | Marca `POR_ASIGNAR` los `PaqueteIdsNoResueltos` | I9 |

- `CompletarRutaCommandHandler` y `CancelarRutaCommandHandler` solo transicionan la ruta: liberar y reponer son consecuencias del hecho, y otro camino de cancelación las heredaría sin duplicar código (§18.5).
- Las dos de liberación lanzan `REPARTIDOR_NO_ENCONTRADO` (`NotFound` → 400) si el repartidor ya no existe: es una referencia interna rota y se prefiere fallar a dejar a alguien ocupado para siempre.
- **Una sola transacción.** Las políticas corren dentro de `CommitAsync`, antes de `SaveChangesAsync`: el repartidor ya está trackeado por el mismo `DbContext`, y `PaqueteRecibidoStore` **no guarda por su cuenta** (solo modifica filas trackeadas, §14.4). Ruta, repartidor y paquetes entran en el **único** `SaveChanges`, sin depender del orden en que MediatR ejecute las políticas; dentro de un mensaje, la transacción del inbox lo abarca (M5). Reponer es idempotente. Ninguna política necesita **leer** algo recién guardado, el único caso que este orden no soporta.

### 8.3 Traducción a eventos de integración

Tres handlers traducen un evento de dominio al contrato del catálogo con `DomainToIntegrationMapper` (`RutaId` → `Guid`, `DireccionGeo` → `DireccionGeoDto`, `Coordenadas` → `CoordenadasDto`) y lo publican por `IIntegrationEventPublisher`, cuya única implementación, `OutboxIntegrationEventPublisher`, agrega la fila a `outbox_messages` en el mismo `DbContext` (M4, §21.2).

| Handler | Evento de dominio | Evento de integración | Routing key |
|---|---|---|---|
| `PublicarRutaOptimizadaGeneradaHandler` | `RutaOptimizadaGenerada` | `RutaOptimizadaGeneradaIntegrationEvent` | `ruta.optimizada` |
| `PublicarEntregaConfirmadaHandler` | `EntregaConfirmada` | `EntregaConfirmadaIntegrationEvent` | `entrega.confirmada` |
| `PublicarIncidenciaEntregaRegistradaHandler` | `IncidenciaEntregaRegistrada` | `IncidenciaEntregaRegistradaIntegrationEvent` | `incidencia_entrega.registrada` |

`RutaCreada`, `RutaIniciada`, `RutaCompletada`, `RutaCancelada` y `ParadasRetiradas` **no se traducen**: son hechos internos (§18.4).

---

## 9. Integración con otros contextos

Los contratos completos viven en el catálogo de eventos del sistema (G2: catálogo → productor → consumidores). Esta sección dice de dónde sale cada campo que BC6 publica, qué hace con lo que consume y cómo se hace idempotente. Broker, outbox e inbox: §21.

### 9.1 Publicados

Los tres salen por Outbox (M4): fila en `outbox_messages` en la misma transacción que el agregado, enviada por `OutboxPublisherBackgroundService` (§21.2).

#### `ruta.optimizada` — informativo (M8)

Se publica cada vez que `Optimizar(origen)` termina con éxito (tras el guard de I8). Una ruta reoptimizada emite otro evento: un consumidor no debe asumir uno por ruta.

| Campo | Tipo | De dónde sale |
|---|---|---|
| `rutaId` | guid | `RutaEntrega.RutaId.Value` |
| `repartidorId` | guid | `RutaEntrega.RepartidorId.Value` |
| `fecha` | date | `RutaEntrega.Fecha` |
| `paradas[]` | `ParadaOrdenada[]` | Paradas del agregado **ordenadas por `Orden`** |
| `paradas[].paradaId` | guid | `ParadaEntrega.ParadaId.Value` |
| `paradas[].orden` | int | `ParadaEntrega.Orden` |
| `paradas[].paqueteId` | guid | `ParadaEntrega.PaqueteId.Value` (de BC5) |
| `paradas[].pacienteId` | guid | `ParadaEntrega.PacienteId.Value`, **sin transformar** |
| `paradas[].pacienteNombre` | string | `ParadaEntrega.PacienteNombre` (presentación) |
| `paradas[].direccionEntrega` | `DireccionGeo` | `ParadaEntrega.DireccionEntrega`, con coordenadas **anidadas** |

#### `entrega.confirmada` — BC1 (historial de entregas del paciente, R-4)

Se publica cuando `ConfirmarEntrega` completa con éxito (I4 en ruta y parada, I5). **Nunca sin evidencia:** la fila de `evidencias`, la constancia y el outbox van en el mismo `SaveChanges` (§12.2).

| Campo | Tipo | De dónde sale |
|---|---|---|
| `rutaId` | guid | `RutaEntrega.RutaId.Value` |
| `paradaId` | guid | `ParadaEntrega.ParadaId.Value` — **clave de idempotencia** |
| `paqueteId` | guid | `ParadaEntrega.PaqueteId.Value` |
| `pacienteId` | guid | `ParadaEntrega.PacienteId.Value`, sin transformar (I14) |
| `pacienteNombre` | string | `ParadaEntrega.PacienteNombre` (presentación) |
| `constancia.tipo` | `TipoConstancia` | `FOTO` o `FIRMA`, string en mayúsculas |
| `constancia.urlEvidencia` | string | URL que devuelve `IEvidenciaStorage`: `/evidencias/{evidenciaId}`, servida autenticada (§11.7) |
| `constancia.receptorNombre` | string | Quién recibió el paquete |
| `constancia.fechaHora` | datetime | Instante UTC del `TimeProvider` inyectado al confirmar (D7) |
| `constancia.coordenadasConfirmacion` | `{latitud, longitud}`? | O `null`: **el campo existe siempre** (M7) |

La constancia viaja **anidada**, no aplanada.

#### `incidencia_entrega.registrada` — BC4 (RN-23) y BC1 (historial de entregas, R-4)

Se publica cuando `ReportarIncidencia` completa con éxito. Son **diez** campos:

| Campo | Tipo | De dónde sale |
|---|---|---|
| `rutaId` | guid | `RutaEntrega.RutaId.Value` |
| `paradaId` | guid | `ParadaEntrega.ParadaId.Value` — **clave de idempotencia del conteo de BC4** |
| `paqueteId` | guid | `ParadaEntrega.PaqueteId.Value` |
| `pacienteId` | guid | `ParadaEntrega.PacienteId.Value` — heredado, **nunca resuelto** (I14) |
| `pacienteNombre` | string | Presentación **exclusivamente** |
| `contratoCateringId` | guid | `ParadaEntrega.ContratoCateringId.Value` — heredado, **nunca resuelto** (I14) |
| `motivo` | `MotivoIncidencia` | String en mayúsculas, **sin interpretar** |
| `descripcion` | string | Texto del repartidor, obligatorio |
| `fechaHora` | datetime | Instante UTC del `TimeProvider` inyectado al reportar (D7) |
| `urlFoto` | string? | `/evidencias/{evidenciaId}` o `null`; el campo existe siempre |

### 9.2 Consumidos

#### 9.2.1 `paquetes.listos` — BC5 → BC6

`ConsumidorEventosIntegracion` entrega el mensaje a `PaquetesListosManejador` (§21.3), que deserializa el cuerpo —exactamente el contrato, sin envoltorio— al record `PaquetesListosParaEntrega` y envía `ProcesarPaquetesListosCommand`.

```json
{
  "fecha": "2026-08-25",
  "paquetes": [{
    "paqueteId": "53d3bd47-82ca-4fe3-b4ff-ee8f0a528e48",
    "pacienteId": "55f79517-b62a-4255-ad31-a5493104b1ed",
    "pacienteNombre": "Ana Rojas",
    "direccionEntrega": { "calle": "Av. Banzer #345", "zona": "Equipetrol", "ciudad": "Santa Cruz de la Sierra",
                          "referencia": "Edificio Torre Sur, piso 4", "coordenadas": { "latitud": -17.7654, "longitud": -63.1821 } },
    "contratoCateringId": "2166c3eb-f819-47c9-81db-d25fc9ff03e6",
    "etiqueta": { "paqueteId": "53d3bd47-82ca-4fe3-b4ff-ee8f0a528e48", "nombrePaciente": "Ana Rojas", "nroIdentificacion": "8912345",
                  "direccionEntrega": { "…": "misma estructura" }, "fecha": "2026-08-25", "codigoQR": null }
  }]
}
```

| Campo | Obligatorio | Qué hace BC6 |
|---|---|---|
| `fecha` | Sí | Va a `PaqueteRecibido.FechaEntrega`. Está en la **raíz**, y es la que I10 compara con la fecha de la ruta |
| `paquetes[].paqueteId` | Sí | PK del read model y **clave de idempotencia** (I12, RN-17) |
| `paquetes[].pacienteId` | **Sí — se rechaza `Guid.Empty`** | Se propaga sin transformar (I14) |
| `paquetes[].pacienteNombre` | Sí | Listado del repartidor y presentación |
| `paquetes[].direccionEntrega` | Sí | VO del dominio; **coordenadas obligatorias** (RN-15) |
| `paquetes[].contratoCateringId` | **Sí — se rechaza `Guid.Empty`** | Vuelve intacto a BC4 en la incidencia (I14, RN-23) |
| `paquetes[].etiqueta` | Sí | Se replica completa como `EtiquetaPaquete`: objeto estructurado, no cadena (RN-12) |

`ProcesarPaquetesListosCommandHandler`, por cada paquete: rechaza `pacienteId` vacío (`PAQUETE_LISTO_PACIENTE_ID_REQUERIDO`) y `contratoCateringId` vacío (`PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO`); materializa `DireccionGeo` y `Coordenadas` (validan rango y texto); materializa la `EtiquetaPaquete` con su dirección; construye el `PaqueteRecibido` con la fecha de la raíz y `POR_ASIGNAR`; e invoca `IPaqueteRecibidoStore.UpsertAsync` (I12).

- **Rechazo:** un `DomainException` (ids vacíos, `COORDENADAS_*`, `DIRECCION_*`) o un cuerpo que no deserializa (`JsonException`) revierte la transacción del inbox y manda el mensaje **directo a la DLQ**, sin reintento (M3). Solo un error transitorio se reintenta una vez. Que BC5 los envíe bien no exime a BC6 de comprobarlo.
- **Un lote, una transacción:** los paquetes ya conocidos se ignoran y los nuevos se insertan, así que un reenvío parcial converge; un paquete inválido en medio del lote revierte también los anteriores.

#### 9.2.2 `contrato.cancelado` y `calendario.cancelado`

Cada productor conserva su estilo y BC6 **acepta los dos** (M7): `PayloadIntegracion.Deserializar` (Application/Abstractions) pasa snake_case a camelCase y lee sin distinguir mayúsculas.

| Routing key | Productor | Campos que lee | Efecto |
|---|---|---|---|
| `contrato.cancelado` | ms-contratos | — | **Ninguno, se confirma sin efecto (R-5).** Catering cancela desde hoy + 2 días y publica esas fechas en `calendario.cancelado`; hoy y mañana se entregan igual. `ContratoCanceladoManejador` sigue registrado para que el binding de la cola durable no mande cada mensaje a la DLQ |
| `calendario.cancelado` | ms-catering (snake_case; acepta camelCase) | `paciente_id`, `fechas_canceladas[]` | Lo del `pacienteId` con fecha de entrega dentro de `fechas_canceladas` |

`CalendarioCanceladoManejador` envía `RetirarEntregasCanceladasCommand.PorPacienteYFechas`, y `RetirarEntregasCanceladasCommandHandler`:

1. Pasa a `DESCARTADO` los paquetes `POR_ASIGNAR` que coinciden; ninguna ruta los vuelve a tomar.
2. En cada ruta `PENDIENTE` con paradas no resueltas que coinciden, llama a `RutaEntrega.RetirarParadas(...)` (I15) y descarta esos paquetes. Si la ruta queda vacía, el agregado la cancela y las políticas de §8.2 liberan al repartidor.

**Una ruta `EN_CAMINO` no se toca**: el paquete ya salió y el repartidor registra `RECHAZADO_POR_PACIENTE` u `OTRO`. Es idempotente. Un payload sin `paciente_id` o con JSON inválido va directo a la DLQ. Como `fechas_canceladas` empieza en hoy + 2, en el flujo normal aún no hay paquetes de esas fechas: el retiro cubre un corte fuera de hora o un paquete creado a mano.

### 9.3 Correlación e idempotencia

| Evento | Dirección | Clave de idempotencia | Cómo |
|---|---|---|---|
| `paquetes.listos` | Entrante | `message_id` (inbox) y `paqueteId` | El inbox ignora un `message_id` ya visto (M5); `UpsertAsync` no hace nada si el `paqueteId` ya existe (I12, M6) |
| `contrato.cancelado`, `calendario.cancelado` | Entrante | `message_id` y estado de los paquetes | Inbox; un segundo mensaje encuentra los paquetes ya `DESCARTADO` y las paradas ya retiradas |
| `ruta.optimizada` | Saliente | — | Sin consumidor; uno futuro usaría `rutaId` + el orden completo, sabiendo que llega más de uno |
| `entrega.confirmada` | Saliente | `paradaId` | Estructural: una parada se resuelve una sola vez (I4) |
| `incidencia_entrega.registrada` | Saliente | `paradaId` | Estructural; es la clave con la que BC4 cuenta incidencias para RN-23 sin reponer dos días por un fallo |

**I12 ignora el duplicado, no hace *last-write-wins*.** Entre el primer envío y el reenvío el paquete puede estar `ASIGNADO`; sobrescribirlo lo devolvería a `POR_ASIGNAR` y permitiría asignarlo a una segunda ruta, violando I9 en silencio. La contrapartida es que una corrección de BC5 sobre un paquete ya conocido no se aplica; es aceptable porque BC5 no corrige un paquete: emite otro con otro `paqueteId`.

**Por qué se correlaciona por id y no por nombre.** `pacienteNombre` viaja solo para presentación. Correlacionar por nombre falla porque los nombres no son únicos, cambian, se escriben de varias formas, fallan **en silencio** (un nombre equivocado encuentra a otra persona: en RN-23, un día repuesto a quien no corresponde) y convertirían el formato del nombre en un contrato accidental. Por eso `pacienteId` y `contratoCateringId` son obligatorios en el evento entrante, en `PaqueteParaRuta`, en `ParadaEntrega` y en el saliente: es I14, una cadena de custodia de identificadores. BC6 **tampoco los resuelve consultando** a otro microservicio: con BC4 caído, el repartidor no podría reportar una incidencia.

### 9.4 Read model `PaqueteRecibido`

Replica el paquete anunciado por BC5 (ids, nombre, dirección geocodificada, etiqueta completa, contrato de catering y fecha del lote). Su alta llega **solo** por `paquetes.listos`; el `Estado` lo cambian `CrearRuta`, las políticas y `RetirarEntregasCanceladas`. No se consulta a BC5: crear una ruta al inicio del día no puede depender de que BC5 esté levantado.

No es agregado: vive en `Logistica.Application/PaquetesRecibidos/` (record y enum `EstadoAsignacion`), `Logistica.Application/Abstractions/` (puerto `IPaqueteRecibidoStore`) e Infrastructure (configuración EF, tabla y `PaqueteRecibidoStore`). No hereda de `Entity`, no emite eventos y **no se accede por `IRepository<T>`**.

| Campo | Tipo | Notas |
|---|---|---|
| `PaqueteId` | `Guid` | PK y clave de idempotencia (RN-17) |
| `PacienteId` | `Guid` | `Guid` plano: el read model no usa ids tipados |
| `PacienteNombre` | `string` | Presentación |
| `DireccionEntrega` | `DireccionGeo` | VO del dominio, geocodificado por BC4 |
| `ContratoCateringId` | `Guid` | Transportado sin interpretar |
| `Etiqueta` | `EtiquetaPaquete` | Objeto estructurado de BC5 (RN-12) |
| `FechaEntrega` | `DateOnly` | De la **raíz** del evento (I10) |
| `Estado` | `EstadoAsignacion` | `POR_ASIGNAR` al llegar; `ASIGNADO` en una ruta; vuelve a `POR_ASIGNAR` si la ruta se cancela (I9); `DESCARTADO` si su fecha se canceló (§9.2.2) |

`PaqueteRecibido` y `EtiquetaPaquete` son `record` inmutables con `init`; el `Estado` se cambia con `Entry(paquete).CurrentValues.SetValues(...)` sobre la fila trackeada. El puerto expone **ocho** operaciones:

| Método | Para qué |
|---|---|
| `UpsertAsync(paquete, ct)` | I12: si el `paqueteId` ya existe (en la base o en `PaquetesRecibidos.Local`), no hace nada |
| `ObtenerPorAsignarAsync(ct)` | Todos los `POR_ASIGNAR` **sin filtrar por fecha** (§6.3) |
| `ObtenerPorIdsAsync(ids, ct)` | Lectura por conjunto de ids |
| `MarcarAsignadosAsync(ids, ct)` | I9: al crear la ruta; vuelve a exigir `POR_ASIGNAR` sobre filas trackeadas |
| `MarcarPorAsignarAsync(ids, ct)` | I9: al cancelarla, desde la política |
| `ObtenerPorPacienteYFechasAsync(pacienteId, fechas, ct)` | `calendario.cancelado` |
| `MarcarDescartadosAsync(ids, ct)` | El paquete deja de entregarse |
| `ConsultarAsync(fecha, estado?, ct)` | `GetPaquetesRecibidosQuery` |

Ninguna llama a `SaveChangesAsync` (§14.4).

### 9.5 Serialización de los eventos de integración

| Aspecto | Regla | Dónde |
|---|---|---|
| Estilo de nombres | BC6 publica en **camelCase** con enums como **string en mayúsculas**; cada productor conserva su estilo y BC6 tolera los dos (M7) | `JsonEventos.Opciones` (`JsonSerializerDefaults.Web` + `JsonStringEnumConverter`) |
| Lectura | `paquetes.listos` en camelCase sin distinguir mayúsculas; `calendario.cancelado` en snake_case (`paciente_id`, `fechas_canceladas`) o camelCase; `contrato.cancelado` no se lee | `PaquetesListosManejador`, `CalendarioCanceladoManejador`, `PayloadIntegracion` |
| Marcas temporales | En UTC. `DomainEvent.OccuredOn` de Joseco usa `DateTime.Now` y **ningún evento de integración lo usa**: `fechaHora` sale del `TimeProvider` (D7) y `ocurrido_en` del outbox es UTC | handlers de confirmar y reportar, `OutboxIntegrationEventPublisher` |
| Convertidor de enums | Registrado en **dos lugares independientes**: `AddJsonOptions` de `Program.cs` (HTTP; sin él, `{"estado":"POR_ASIGNAR"}` daría 400) y `JsonEventos` (mensajes) | `Program.cs`, `JsonEventos.cs` |
| Campos opcionales | Presentes con `null` (`coordenadasConfirmacion`, `urlFoto`); ningún campo del catálogo se omite | traductores (§8.3), tests de §15.3 |
| Identidad del mensaje | `message_id` = `Id` de la fila de `outbox_messages` (M4); el inbox lo usa como clave (M5) | `ProcesadorOutbox`, `ProcesadorMensajeIntegracion` |
| Correlación (H3) | Propiedad AMQP `correlation_id` = la columna de la fila (nula → su `message_id`). Al consumir, el `correlation_id` del mensaje (o su `message_id` si falta o no cumple `^[A-Za-z0-9._-]{1,64}$`) es el contexto del manejador (§21.8) | `ProcesadorOutbox`, `RabbitMqPublicador`, `ProcesadorMensajeIntegracion` |

---

## 10. Diseño CQRS

Una **carpeta por caso de uso** en `Application`, con el Command y su Handler. Las queries: `record` en `Application` y `IRequestHandler` en **`Infrastructure/Queries/`** (A2), porque necesitan EF Core.

### 10.1 Commands

| Command | Handler | Agregado | HU | Qué valida el handler | Evento |
|---|---|---|---|---|---|
| `RegistrarRepartidorCommand` | `RegistrarRepartidorCommandHandler` | `Repartidor` (crea) | soporte | Nada propio: validan `Repartidor` y `Vehiculo` | — |
| `ProcesarPaquetesListosCommand` | `ProcesarPaquetesListosCommandHandler` | Ninguno (read model) | integración | `pacienteId` y `contratoCateringId` obligatorios; **I12** en el store | — |
| `RetirarEntregasCanceladasCommand` | `RetirarEntregasCanceladasCommandHandler` | Read model + `RutaEntrega` | integración | **I15** en el agregado; idempotente (§9.2.2) | `ParadasRetiradas` (+ `RutaCancelada`) |
| `CrearRutaCommand` | `CrearRutaCommandHandler` | `RutaEntrega` (crea) + `Repartidor` (muta) | HU-37 | **I2** (capacidad), **I9**, **I10**, **I11**; I1 e I14 en el dominio | `RutaCreada` |
| `OptimizarRutaCommand` | `OptimizarRutaCommandHandler` | `RutaEntrega` | HU-38 | Nada: I3 e I8 en el agregado | `RutaOptimizadaGenerada` |
| `IniciarRutaCommand` | `IniciarRutaCommandHandler` | `RutaEntrega` | HU-39 | Pertenencia (S4); I3 en el agregado | `RutaIniciada` |
| `ConfirmarEntregaCommand` | `ConfirmarEntregaCommandHandler` | `RutaEntrega` | HU-40 | Pertenencia (S4); evidencia **obligatoria** (`EVIDENCIA_ARCHIVO_REQUERIDO`, antes de cargar el agregado) y válida (`EvidenciaArchivoValidator`: `.jpg`, `.jpeg` o `.png`, máximo 5 MB); I4 e I5 en el dominio | `EntregaConfirmada` |
| `ReportarIncidenciaCommand` | `ReportarIncidenciaCommandHandler` | `RutaEntrega` | HU-41 | Pertenencia (S4); archivo opcional, validado si llega; I4, I5 e I14 en el dominio | `IncidenciaEntregaRegistrada` |
| `CompletarRutaCommand` | `CompletarRutaCommandHandler` | `RutaEntrega` | cierre de HU-39 | Nada: I6 e I7 en el agregado; I11 por política | `RutaCompletada` |
| `CancelarRutaCommand` | `CancelarRutaCommandHandler` | `RutaEntrega` | soporte | Nada: I13 en el agregado; I9 e I11 por políticas | `RutaCancelada` |

- Cada handler carga su agregado (o lanza `RUTA_NO_ENCONTRADA`/`REPARTIDOR_NO_ENCONTRADO`, `NotFound` → 400), invoca **un único método** del agregado y confirma con `IUnitOfWork.CommitAsync`. Los comandos son `internal sealed record`.
- `OptimizarRutaCommand` lleva el origen en campos primitivos (`Calle`, `Zona`, `Ciudad`, `Referencia?`, `Latitud`, `Longitud`); el handler construye la `DireccionGeo`, así que rango y texto se validan **en el dominio**.
- `ConfirmarEntregaCommand` y `ReportarIncidenciaCommand` llevan `Stream? Archivo` y `string? NombreArchivo`: el handler lo entrega a `IEvidenciaStorage` y solo después construye el VO con la URL.
- Los comandos sobre una ruta que puede operar un repartidor reciben un `AccesoARuta` (§11).

### 10.2 Queries

Todas con `AsNoTracking()`; devuelven DTOs, nunca entidades.

| Query | Handler (`Infrastructure/Queries/`) | Entrada | Devuelve | HU |
|---|---|---|---|---|
| `GetRepartidoresQuery` | `GetRepartidoresHandler` | `SoloDisponibles?` | `RepartidorDto[]` | soporte |
| `GetRepartidorByIdQuery` | `GetRepartidorByIdHandler` | `RepartidorId` | `RepartidorDto` (lo devuelve `POST /api/repartidores`) | soporte |
| `GetPaquetesRecibidosQuery` | `GetPaquetesRecibidosHandler` | `Fecha`, `Estado?` | `PaqueteRecibidoDto[]` | soporte |
| `GetRutaByIdQuery` | `GetRutaByIdHandler` | `RutaId` | `RutaDetalleDto` | soporte |
| `GetRutaDelDiaQuery` | `GetRutaDelDiaHandler` | `RepartidorId`, `Fecha` | `RutaDetalleDto` con paradas ordenadas | **HU-39** |
| `GetEstadoEntregasQuery` | `GetEstadoEntregasHandler` | `Fecha` | `EstadoEntregaDto[]` de todas las paradas del día (lista vacía si no hay rutas) | **HU-42** |
| `GetHistorialConstanciasQuery` | `GetHistorialConstanciasHandler` | `Desde`, `Hasta`, `PacienteId?`, `PacienteNombre?` | `HistorialConstanciaDto[]` de paradas resueltas | **HU-44** |
| `GetMapaRutaQuery` | `GetMapaRutaHandler` (`MapaRutaHtmlBuilder`) | `RutaId` | `string` con la página HTML | HU-39 (demo) |
| `GetEvidenciaQuery` | `GetEvidenciaHandler` | `EvidenciaId` (texto), `SoloPropias`, `PacienteIdSolicitante?` | `EvidenciaArchivoDto` (bytes, `ContentType`, `Sha256`) | RN-16, S5 |

**DTO principales:**

- `RutaDetalleDto`: `RutaId`, `RepartidorId`, `Fecha`, `Estado`, `Optimizada`, `DistanciaTotalKm`, `TiempoEstimadoMin`, `Paradas[]`, `FechaCreacion`, `FechaModificacion`.
- `ParadaDetalleDto`: `ParadaId`, `Orden`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `DireccionEntrega` (`DireccionGeoDto`), `Estado`, `Constancia?` (`ConstanciaEntregaDto`), `Incidencia?` (`IncidenciaEntregaDto`), `FechaCreacion`, `FechaModificacion`.
- `RepartidorDto` y `PaqueteRecibidoDto` también llevan `FechaCreacion` y `FechaModificacion`.
- `HistorialConstanciaDto`: `RutaId`, `ParadaId`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `Fecha`, `Estado`, `Constancia?`, `Incidencia?`.
- `EstadoEntregaDto`: `RutaId`, `RepartidorId`, `ParadaId`, `PaqueteId`, `PacienteNombre`, `Estado`.

**Notas:**

- **`Optimizada` es derivada** («hay paradas y todas tienen `Orden >= 1`»): el campo `_optimizada` es una shadow property no accesible en la consulta. Es presentación; I3 sigue viniendo del campo persistido.
- **`GetHistorialConstanciasQuery` correlaciona por `PacienteId`.** El filtro por nombre (coincidencia parcial sin distinguir mayúsculas) es comodidad de la mesa de reclamos, no la correlación oficial (§9.3). Valida `Desde <= Hasta` (`RANGO_FECHAS_INVALIDO`). Carga el rango y filtra en memoria, sin paginar (D-13).

### 10.3 Reglas de lectura

- Handlers en `Infrastructure/Queries/`, record en `Application` (A2): Application define la pregunta e Infrastructure la responde con EF Core.
- `AsNoTracking()` y DTOs; se compara el id tipado completo, nunca `.Value` (§5.3).
- **Los mapeos a DTO se aplican después de materializar** (`QueryDtoMapper` sobre `ToListAsync()`/`FirstOrDefaultAsync()`), nunca dentro de un `Select()` traducido: `.Value` de un id convertido y `enum.ToString()` no se traducen a SQL de forma confiable.
- `RutaEntrega` se carga con `Include("_paradas")` por string: el backing field es privado.
- Las fechas de auditoría y la `fechaHora` de constancia e incidencia se convierten a UTC-4 al leer (`HoraBolivia`, D8); el evento publicado conserva el instante UTC.
- Las escrituras pasan por repositorio y `UnitOfWork` (§14.4).

---

## 11. API REST

Controllers **finos** en `Logistica.WebApi/Controllers/`: arman el command o la query, lo envían por MediatR y devuelven el resultado. No hay CORS configurado.

**Respuestas (A5, D2, D2.1).** El happy path responde siempre **`200 OK` con JSON camelCase**, incluidos los POST de creación: registrar un repartidor devuelve `RepartidorDto`, y crear una ruta y cada comando sobre ella o sus paradas devuelven `RutaDetalleDto`, nunca un id suelto ni un cuerpo vacío. Excepciones documentadas: el archivo de una evidencia (§11.7) y el mapa HTML (§11.3). Los demás códigos los produce el middleware (§11.9). Un id bien formado que no existe es **400** con el código de su entidad (`RUTA_NO_ENCONTRADA`, `REPARTIDOR_NO_ENCONTRADO`, `EVIDENCIA_NO_ENCONTRADA`); un id mal formado en la ruta o la query es **400** `ID_INVALIDO` (sin restricciones `:guid`); el **404** queda solo para un path inexistente (`RECURSO_NO_ENCONTRADO`).

**Autenticación y roles (S2, S3, S8).** El JWT lo emite el gateway y el servicio lo vuelve a validar; la `FallbackPolicy` exige usuario autenticado salvo en `GET /health`. El rol viaja en el claim `rol`; un token con más de un `rol` se queda sin roles (403).

| Controller | Roles |
|---|---|
| `RepartidoresController`, `PaquetesController`, `EntregasController`, `ConstanciasController` | `admin` |
| `RutasController` | `admin` y `repartidor` en el controller; `POST /api/rutas`, `optimizar`, `completar` y `cancelar`, solo `admin` |
| `ParadasController` | `admin`, `repartidor` |
| `EvidenciasController` | `admin`, `repartidor`, `paciente` (solo evidencias de sus propias paradas) |
| `GET /health` | anónimo |

**Pertenencia (S4).**

- **Paciente:** en `GET /evidencias/{evidenciaId}`, con el claim `paciente_id` que emite el gateway (§11.7).
- **Repartidor (R-9):** iniciar una ruta, confirmar o reportar una parada, y leer la ruta (`GET /api/rutas/{id}`), la del día (`GET /api/rutas?repartidorId=…`) o su mapa exigen que la ruta sea del repartidor del claim `repartidor_id`. El gateway emite ese claim después de que el admin vincula el usuario (`PUT /auth/usuarios/{usuario}/repartidor`). El controller arma un `AccesoARuta` desde los claims (`AccesoARutaClaims`) y el handler lo verifica contra el `RepartidorId` de la ruta. Sin claim o con una ruta ajena: 403 `ACCESO_DENEGADO` (`AccesoDenegadoException`). La pertenencia se comprueba antes que la existencia: un id inexistente también da 403, así no se sondean rutas. El admin no se filtra.

### 11.1 Repartidores — `RepartidoresController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores |
|---|---|---|---|---|
| `POST` | `/api/repartidores` | `{ nombre, telefono, tipoVehiculo, placa, capacidadPaquetes }` | `RepartidorDto` | **400** `REPARTIDOR_NOMBRE_REQUERIDO`, `REPARTIDOR_TELEFONO_REQUERIDO`, `VEHICULO_TIPO_REQUERIDO`, `VEHICULO_PLACA_REQUERIDA`, `VEHICULO_CAPACIDAD_INVALIDA` |
| `GET` | `/api/repartidores?disponibles=true` | — | `RepartidorDto[]` | — (lista vacía si no hay) |

El repartidor **nace disponible**. `disponibles` es opcional: omitido devuelve todos; `true` filtra los que no tienen ruta activa.

### 11.2 Paquetes recibidos — `PaquetesController`

| Método | Ruta | Respuesta 200 | Errores |
|---|---|---|---|
| `GET` | `/api/paquetes?fecha=2026-08-25&estado=POR_ASIGNAR` | `PaqueteRecibidoDto[]` | — |

`fecha` es obligatoria; `estado` es opcional (`POR_ASIGNAR`, `ASIGNADO` o `DESCARTADO`, en mayúsculas). El administrador la consulta antes de crear una ruta.

### 11.3 Rutas — `RutasController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores |
|---|---|---|---|---|
| `POST` | `/api/rutas` | `{ fecha, repartidorId, paqueteIds[] }` | `RutaDetalleDto` | **400** `I1_RUTA_SIN_PARADAS`, `I10_PAQUETES_FECHA_DISTINTA`, `REPARTIDOR_NO_ENCONTRADO` · **409** `I2_REPARTIDOR_NO_DISPONIBLE`, `I9_PAQUETE_YA_ASIGNADO`, `I11_REPARTIDOR_CON_RUTA_ACTIVA` |
| `POST` | `/api/rutas/{id}/optimizar` | `{ calle, zona, ciudad, referencia?, latitud, longitud }` | `RutaDetalleDto` | **400** `COORDENADAS_LATITUD_INVALIDA`, `COORDENADAS_LONGITUD_INVALIDA`, `DIRECCION_*_REQUERIDA`, `I8_ORDEN_PARADAS_INVALIDO`, `RUTA_NO_ENCONTRADA` · **409** `I3_RUTA_NO_PENDIENTE` |
| `POST` | `/api/rutas/{id}/iniciar` | — | `RutaDetalleDto` | **400** `RUTA_NO_ENCONTRADA` · **403** `ACCESO_DENEGADO` (ruta ajena) · **409** `I3_RUTA_NO_PENDIENTE`, `I3_RUTA_NO_OPTIMIZADA` |
| `POST` | `/api/rutas/{id}/completar` | — | `RutaDetalleDto` | **400** `RUTA_NO_ENCONTRADA`, `REPARTIDOR_NO_ENCONTRADO` (desde la política) · **409** `I6_PARADAS_PENDIENTES` |
| `POST` | `/api/rutas/{id}/cancelar` | `{ motivo }` | `RutaDetalleDto` | **400** `I13_MOTIVO_REQUERIDO`, `RUTA_NO_ENCONTRADA`, `REPARTIDOR_NO_ENCONTRADO` · **409** `I13_RUTA_NO_CANCELABLE` |
| `GET` | `/api/rutas/{id}` | — | `RutaDetalleDto` | **400** `RUTA_NO_ENCONTRADA` · **403** ruta ajena |
| `GET` | `/api/rutas?repartidorId={guid}&fecha=2026-08-25` | — | `RutaDetalleDto` con paradas ordenadas por `Orden` | **400** `RUTA_NO_ENCONTRADA` si no tiene ruta ese día · **403** otro repartidor |
| `GET` | `/api/rutas/{id}/mapa` | — | `text/html` con el recorrido | **400** `RUTA_NO_ENCONTRADA` · **403** ruta ajena |

- El **origen del recorrido va en el cuerpo de `optimizar`** como dirección completa: la misma validación de `DireccionGeo` protege al origen (§18.2).
- **El mapa** es una página autocontenida con Leaflet y teselas de OpenStreetMap desde CDN, sin claves de API: cabecera con ruta, repartidor, fecha, estado, distancia y tiempo; un marcador numerado por parada con popup (paciente, dirección, estado) y una polilínea en orden. Sin optimizar, todas las paradas tienen `Orden = 0` y se dibujan en orden de inserción: **el mapa es una lectura, no valida I3**. Depende de `unpkg.com` (D-14).

### 11.4 Paradas — `ParadasController`

Ruta base `api/rutas/{rutaId}/paradas/{paradaId}`. Son los **dos únicos endpoints `multipart/form-data`**.

| Método | Ruta | Cuerpo (`multipart/form-data`) | Respuesta 200 | Errores |
|---|---|---|---|---|
| `POST` | `…/confirmar` | `tipo` (`FOTO` \| `FIRMA`), `archivo` (**obligatorio**), `receptorNombre`, `latitud?`, `longitud?` | `RutaDetalleDto` | **400** `EVIDENCIA_ARCHIVO_REQUERIDO`, `CONSTANCIA_RECEPTOR_REQUERIDO`, `EVIDENCIA_EXTENSION_NO_PERMITIDA`, `EVIDENCIA_TAMANO_EXCEDIDO`, `COORDENADAS_*_INVALIDA`, `PARADA_NO_ENCONTRADA`, `I5_CONSTANCIA_REQUERIDA`, `RUTA_NO_ENCONTRADA` · **403** ruta ajena · **409** `I4_TRANSICION_INVALIDA` |
| `POST` | `…/incidencia` | `motivo` (`MotivoIncidencia`), `descripcion`, `archivo?` (**opcional**) | `RutaDetalleDto` | **400** `INCIDENCIA_DESCRIPCION_REQUERIDA`, `EVIDENCIA_EXTENSION_NO_PERMITIDA`, `EVIDENCIA_TAMANO_EXCEDIDO`, `PARADA_NO_ENCONTRADA`, `I5_INCIDENCIA_REQUERIDA`, `RUTA_NO_ENCONTRADA` · **403** ruta ajena · **409** `I4_TRANSICION_INVALIDA` |

- Confirmar **exige** evidencia y reportar la acepta **opcional**: decisión de negocio (§18.3).
- El controller pasa `Archivo?.OpenReadStream()` y el nombre original al command.
- **Dos trampas del binding multipart, resueltas:** (1) `decimal?` usa `CultureInfo.CurrentCulture`, y con coma decimal (`es-BO`) `-17.7654` saldría fuera de rango; `Program.cs` fija `CultureInfo.InvariantCulture` en su primera línea. (2) Los enums se enlazan por nombre de miembro, de ahí `SCREAMING_SNAKE_CASE` (§5.5); con PascalCase, `motivo=DIRECCION_NO_ENCONTRADA` fallaría con 500.

### 11.5 Estado de entregas — `EntregasController`

| Método | Ruta | Respuesta 200 | Errores |
|---|---|---|---|
| `GET` | `/api/entregas?fecha=2026-08-25` | `EstadoEntregaDto[]`, una fila por parada de todas las rutas del día | — (lista vacía si no hay rutas: no es un 404) |

HU-42: ruta, repartidor, parada, paquete, paciente y estado de la entrega.

### 11.6 Constancias — `ConstanciasController`

| Método | Ruta | Respuesta 200 | Errores |
|---|---|---|---|
| `GET` | `/api/constancias?desde=&hasta=&pacienteId=&pacienteNombre=` | `HistorialConstanciaDto[]` de las paradas resueltas del período | **400** `RANGO_FECHAS_INVALIDO` |

HU-44, la respuesta operativa a un reclamo. `desde` y `hasta` obligatorias; `pacienteId` y `pacienteNombre` opcionales (§10.2).

### 11.7 Evidencias — `EvidenciasController` (S5)

| Método | Ruta | Roles | Respuesta 200 | Errores |
|---|---|---|---|---|
| `GET` | `/evidencias/{evidenciaId}` | `admin`, `repartidor`, `paciente` (solo las de sus paradas) | Contenido con su `Content-Type`, `ETag` = SHA-256 y `Cache-Control: private` · **304** si `If-None-Match` coincide | **401** sin token · **403** `ACCESO_DENEGADO` · **400** `ID_INVALIDO`, `EVIDENCIA_NO_ENCONTRADA` |

Fotos y firmas son datos personales y la constancia ante un reclamo, así que **no se sirven como archivos estáticos** (`UseStaticFiles` no aplica autorización). La URL `/evidencias/{evidenciaId}` es la que viaja en `constancia.urlEvidencia` e `incidencia.urlFoto`.

- **Identificador:** el `Guid` de la fila de `evidencias`, convertido con `TryParse`; otro texto es 400 `ID_INVALIDO` («El identificador 'evidenciaId' no tiene un formato válido.»).
- **Pertenencia del paciente:** el `paciente_id` del token debe ser el `PacienteId` de la parada (`evidencias.parada_id`). Sin claim o ajena: 403 `ACCESO_DENEGADO`, igual que un rol sin permiso. Para `paciente` se comprueba antes que la existencia, así no se sondean evidencias.
- **Inexistente:** 400 `EVIDENCIA_NO_ENCONTRADA`.
- **Caché:** la fila es inmutable, así que su SHA-256 es un `ETag` fuerte (304 sin descargar otra vez); `Cache-Control: private` impide que un proxy compartido guarde el dato personal.
- **Dos lecturas:** primero metadatos y `paciente_id` de la parada; los bytes solo si el acceso está permitido.
- No hay carpeta en disco ni volumen en `docker-compose.yml`: las evidencias viven en PostgreSQL.

### 11.8 Integración entrante — sin endpoint HTTP

Los eventos llegan por RabbitMQ y los atiende `ConsumidorEventosIntegracion` (§21.3). `PaquetesListosParaEntrega` (`Application/IntegrationEvents/`) es **a la vez el contrato y el tipo al que `PaquetesListosManejador` deserializa**: no hay traducción intermedia donde un campo se pierda (§18.4).

### 11.9 Errores y middleware

`ExceptionHandlingMiddleware` traduce todo `DomainException` una sola vez a `{ "codigo": "…", "mensaje": "…" }`, por ejemplo:

```json
{ "codigo": "I11_REPARTIDOR_CON_RUTA_ACTIVA", "mensaje": "El repartidor ya tiene una ruta activa" }
```

| `ErrorType` | HTTP |
|---|---|
| `Validation`, `Failure` | 400 |
| `NotFound` | **400** (D2.1: el 404 es solo para un path inexistente) |
| `Conflict` | 409 |
| `Problem` | 409 (no se usa en BC6; nunca 422) |

Orden de traducción (D2: ninguna entrada realista produce un 500):

| Excepción | HTTP | `codigo` |
|---|---|---|
| `DomainException` | según su `ErrorType` | el del catálogo (§13) |
| `AccesoDenegadoException` | 403 | `ACCESO_DENEGADO` |
| Cuerpo demasiado grande (`BadHttpRequestException` 413, `InvalidDataException` del multipart) | 413 | `SOLICITUD_DEMASIADO_GRANDE` |
| Otra `BadHttpRequestException` (cuerpo ilegible) | 400 | `SOLICITUD_INVALIDA` |
| `ArgumentException` (`Entity(Guid.Empty)` de Joseco, que no se puede modificar) | 400 | `VALOR_INVALIDO`, sin el texto de la excepción. No es licencia para lanzar excepciones nativas desde código propio |
| `DbUpdateConcurrencyException` | 409 | `CONFLICTO_DE_CONCURRENCIA` |
| `DbUpdateException` por unicidad o FK | 409 | `CONFLICTO_DE_DATOS`; o `I11_REPARTIDOR_CON_RUTA_ACTIVA` si es el índice `UX_rutas_repartidor_activa` |
| `DbUpdateException` por texto o número fuera de rango | 400 | `DATO_FUERA_DE_RANGO` |
| Base inalcanzable (`NpgsqlException` transitoria, `TimeoutException`) | **503** | `SERVICIO_NO_DISPONIBLE` |
| Cualquier otra | **500** | `ERROR_INTERNO`, mensaje fijo: siempre un bug |

Fuera del middleware también responden `{codigo, mensaje}`: id mal formado (400 `ID_INVALIDO`) y cuerpo que no enlaza (400 `SOLICITUD_INVALIDA`) desde `InvalidModelStateResponseFactory`. También lo es un campo obligatorio omitido: los tipos valor de los cuerpos JSON (`fecha`, `repartidorId`, `latitud`, `longitud`, `capacidadPaquetes`) llevan `[JsonRequired]` y los enums multipart (`Tipo`, `Motivo`) son `?` con `[Required]`, para que la omisión no se convierta en el valor por defecto (S6964); path inexistente, método no permitido y tipo de contenido no soportado (404 `RECURSO_NO_ENCONTRADO`, 405 `METODO_NO_PERMITIDO`, 415 `TIPO_DE_CONTENIDO_NO_SOPORTADO`) desde `UseStatusCodePages` con `SuppressMapClientErrors` (nunca `ProblemDetails`); sin token 401 `NO_AUTENTICADO` y rol insuficiente 403 `ACCESO_DENEGADO` desde `OnChallenge`/`OnForbidden` de JwtBearer. Un token con varios `rol` se queda sin roles en `OnTokenValidated`. Códigos y mensajes genéricos: `WebApi/Middleware/ErroresGenericos.cs`, idénticos en todos los servicios (D2.1).

**Swagger** solo en `Development` (`/swagger`). Migraciones al arrancar: §14.4.

### 11.10 Salud — `GET /health`

Anónimo (H2). Comprueba la base (`baseDeDatos`, `AddDbContextCheck`) y el broker (`broker`, `RabbitMqHealthCheck`, timeout 3 s); 200 si todo está `DISPONIBLE`, 503 si algo está `NO_DISPONIBLE`, sin descripciones ni excepciones. Es el check de Consul (H1).

```json
{ "estado": "DISPONIBLE", "componentes": [ { "nombre": "baseDeDatos", "estado": "DISPONIBLE" }, { "nombre": "broker", "estado": "DISPONIBLE" } ] }
```

---

## 12. Flujos principales

Los tres flujos de la defensa: asignación y optimización, confirmación con camino negativo, e incidencia que retroalimenta a BC4.

### 12.1 Asignación de lote y optimización de la ruta — HU-37 + HU-38

```mermaid
sequenceDiagram
    autonumber
    actor ADM as Administrador
    participant API as RutasController
    participant CRH as CrearRutaCommandHandler
    participant RREP as IRepartidorRepository
    participant STORE as IPaqueteRecibidoStore
    participant RUTA as RutaEntrega
    participant UOW as UnitOfWork
    participant ORH as OptimizarRutaCommandHandler
    participant PUB as IIntegrationEventPublisher

    Note over ADM,PUB: Precondicion — BC5 ya envio PaquetesListosParaEntrega y hay paquetes POR_ASIGNAR

    ADM->>API: POST /api/rutas
    API->>CRH: CrearRutaCommand
    CRH->>RREP: GetByIdAsync repartidorId
    Note over CRH: null da 400 REPARTIDOR_NO_ENCONTRADO
    CRH->>RREP: TieneRutaActivaAsync repartidorId
    Note over CRH: true da 409 I11_REPARTIDOR_CON_RUTA_ACTIVA
    CRH->>STORE: ObtenerPorAsignarAsync sin filtrar fecha
    Note over CRH: ausente da 409 I9 · fecha distinta da 400 I10
    CRH->>CRH: repartidor.TieneCapacidadPara n
    Note over CRH: false da 409 I2_REPARTIDOR_NO_DISPONIBLE
    CRH->>RUTA: Crear fecha, repartidorId, paquetesParaRuta
    RUTA-->>CRH: ruta con RutaCreada · paradas Orden 0
    CRH->>CRH: repartidor.AsignarRuta · Disponible false
    CRH->>STORE: MarcarAsignadosAsync paqueteIds
    CRH->>UOW: CommitAsync
    UOW->>UOW: publica RutaCreada y luego un SaveChanges
    API-->>ADM: 200 con RutaDetalleDto

    ADM->>API: POST /api/rutas/{id}/optimizar con el origen
    API->>ORH: OptimizarRutaCommand
    ORH->>RUTA: Optimizar origen
    RUTA->>RUTA: vecino mas cercano · Orden 1..n · guard I8 · distancia y tiempo
    RUTA-->>ORH: RutaOptimizadaGenerada
    ORH->>UOW: CommitAsync
    UOW->>PUB: RutaOptimizadaGeneradaIntegrationEvent
    Note over PUB: ruta.optimizada · fila de outbox (M4)
    API-->>ADM: 200
```

**El orden de las comprobaciones es deliberado** (repartidor existe → sin ruta activa → paquetes disponibles y de la fecha → capacidad → creación): de lo más externo a lo más específico, para que el error sea siempre la causa raíz. Con la capacidad antes que los paquetes, un lote con un paquete ya asignado y un repartidor pequeño respondería «sin capacidad».

### 12.2 Confirmación de entrega con constancia — HU-40, con camino negativo

```mermaid
sequenceDiagram
    autonumber
    actor REP as Repartidor
    participant API as ParadasController
    participant CEH as ConfirmarEntregaCommandHandler
    participant EVI as IEvidenciaStorage
    participant RUTA as RutaEntrega
    participant PARADA as ParadaEntrega
    participant UOW as UnitOfWork
    participant PUB as IIntegrationEventPublisher
    participant BC1 as BC1 Pacientes

    rect rgb(232, 227, 211)
        Note over REP,BC1: CAMINO FELIZ — ruta EN_CAMINO y parada sin resolver
        REP->>API: POST .../confirmar multipart con archivo
        API->>CEH: ConfirmarEntregaCommand
        CEH->>CEH: Archivo is null · antes de tocar el repositorio
        CEH->>EVI: GuardarAsync stream, paradaId, nombre
        EVI->>EVI: agrega la fila de evidencias al DbContext, sin guardar
        EVI-->>CEH: /evidencias/evidenciaId
        CEH->>CEH: new ConstanciaEntrega reloj, tipo, url, receptor, coords
        CEH->>RUTA: ConfirmarEntrega paradaId, constancia
        RUTA->>RUTA: Estado EN_CAMINO · I4 · BuscarParada
        RUTA->>PARADA: ConfirmarEntrega constancia
        PARADA->>PARADA: no resuelta · ENTREGADO · Incidencia anulada · I4 I5
        RUTA-->>CEH: EntregaConfirmada
        CEH->>UOW: CommitAsync
        UOW->>PUB: EntregaConfirmadaIntegrationEvent
        PUB-->>BC1: entrega.confirmada con pacienteId sin transformar
        Note over BC1: historial de entregas del paciente (R-4)
        API-->>REP: 200
    end

    rect rgb(240, 220, 220)
        Note over REP,PARADA: CAMINO NEGATIVO — la misma parada, ya resuelta
        REP->>API: POST .../confirmar sobre la misma parada
        API->>CEH: ConfirmarEntregaCommand
        CEH->>EVI: GuardarAsync · fila agregada, sin guardar
        CEH->>RUTA: ConfirmarEntrega paradaId, constancia
        RUTA->>PARADA: ConfirmarEntrega constancia
        PARADA--xRUTA: DomainException I4_TRANSICION_INVALIDA
        Note over CEH,UOW: NO se llama a CommitAsync · nada se persiste
        API-->>REP: 409 codigo I4_TRANSICION_INVALIDA
    end
```

- La evidencia se registra **antes** de validar porque la URL hace falta para la constancia, pero `PostgresEvidenciaStorage` solo agrega la fila: sin `CommitAsync` no queda nada guardado y no puede haber un archivo huérfano (`EvidenciasTests.Confirmar_parada_ya_confirmada_devuelve_409_y_no_guarda_otra_evidencia`).
- **La evidencia de una entrega confirmada es inmutable**: el segundo intento se rechaza, no sobrescribe. Eso hace de `GET /api/constancias` una prueba y no un registro editable.

### 12.3 Incidencia que repone un día en BC4 — HU-41 + RN-23

```mermaid
sequenceDiagram
    autonumber
    actor REP as Repartidor
    participant API as ParadasController
    participant RIH as ReportarIncidenciaCommandHandler
    participant EVI as IEvidenciaStorage
    participant RUTA as RutaEntrega
    participant PARADA as ParadaEntrega
    participant UOW as UnitOfWork
    participant PIH as PublicarIncidenciaEntregaRegistradaHandler
    participant PUB as IIntegrationEventPublisher
    participant BC4 as BC4 Catering
    participant BC1 as BC1 Pacientes

    REP->>API: POST .../incidencia con motivo PAQUETE_DANADO
    Note over API: binding multipart · el miembro del enum se llama igual que el valor
    API->>RIH: ReportarIncidenciaCommand
    alt hay archivo adjunto
        RIH->>EVI: GuardarAsync stream, paradaId, nombre
        EVI-->>RIH: urlFoto
    else sin archivo
        Note over RIH: urlFoto queda en null
    end
    RIH->>RIH: new IncidenciaEntrega reloj, motivo, descripcion, urlFoto
    RIH->>RUTA: ReportarIncidencia paradaId, incidencia
    RUTA->>PARADA: ReportarIncidencia · NO_ENTREGADO · Constancia anulada · I4 I5
    RUTA->>RUTA: lee ContratoCateringId DE LA PARADA · I14
    RUTA-->>RIH: IncidenciaEntregaRegistrada
    RIH->>UOW: CommitAsync
    UOW->>PIH: publica el evento de dominio por MediatR
    PIH->>PUB: IncidenciaEntregaRegistradaIntegrationEvent aplanado
    PUB-->>BC1: incidencia_entrega.registrada · historial de entregas (R-4)
    PUB-->>BC4: incidencia_entrega.registrada · contratoCateringId intacto
    Note over BC4: RN-23 · solo PAQUETE_DANADO es imputable
    BC4->>BC4: repone un dia al final del calendario · idempotente por paradaId
    API-->>REP: 200
```

El flujo muestra lo que BC6 **no** hace: no decide si el motivo es imputable, no busca el contrato del paciente y no consulta a BC4. Registra el motivo y devuelve el `contratoCateringId` que traía desde `paquetes.listos`; BC4 puede cambiar sus motivos imputables sin desplegar BC6. La idempotencia de la reposición descansa en `paradaId`: I4 impide emitir dos incidencias para la misma parada.

### 12.4 Algoritmo de optimización — RN-15, HU-38, I8

**Vecino más cercano sobre distancia haversine**, dentro del agregado en `RutaEntrega.Optimizar(origen)`: determinista, sin dependencias externas ni red. Alternativas descartadas (TSP exacto, API de ruteo, 2-opt) y por qué vive en el agregado: §18.2.

`DireccionGeo.DistanciaHasta(otra)`, con `R = 6371 km`:

```
φ₁ = rad(lat₁)              φ₂ = rad(lat₂)
Δφ = rad(lat₂ − lat₁)       Δλ = rad(lon₂ − lon₁)

a = sin²(Δφ/2) + cos(φ₁) · cos(φ₂) · sin²(Δλ/2)
d = 2R · asin(√a)                                   → kilómetros
```

Las coordenadas se guardan como `decimal` y se convierten a `double` para la trigonometría; el resultado vuelve como `decimal`. `2R·asin(√a)` se prefiere a `atan2` por ser más corta y estable a distancias urbanas.

```
requiere: Estado == PENDIENTE                                    // I3

actual         ← origen                   (DireccionGeo del comando)
pendientes     ← copia de _paradas
orden          ← 1
distanciaTotal ← 0

mientras pendientes no esté vacío:
    p ← la parada de pendientes con menor actual.DistanciaHasta(p.DireccionEntrega)
    p.AsignarOrden(orden)                                        // rechaza orden < 1
    distanciaTotal += actual.DistanciaHasta(p.DireccionEntrega)
    actual ← p.DireccionEntrega
    orden  += 1
    quitar p de pendientes

verificar que los órdenes asignados son exactamente 1..n sin repetir   // guard de I8

DistanciaTotalKm  ← distanciaTotal
TiempoEstimadoMin ← redondear( distanciaTotal / VELOCIDAD_PROMEDIO_KMH · 60
                               + MINUTOS_POR_PARADA · cantidadDeParadas )
_optimizada ← true                                               // sostiene I3
emitir RutaOptimizadaGenerada con las paradas ordenadas por Orden
```

| Aspecto | Definición |
|---|---|
| **Punto de partida** | El `origen` **explícito** del comando (sede o depósito), nunca la primera parada: el resultado no depende del orden de inserción (D-02) |
| **Criterio** | En cada paso, la parada no visitada más cercana al punto actual |
| **Desempate** | `OrderBy` de LINQ, **estable**: gana la que aparece antes en `_paradas`; tests reproducibles |
| **Complejidad** | O(n²) en tiempo, O(n) en espacio. Con `n ≤ 20` (ruta urbana real), como mucho 400 haversines |
| **Determinismo** | Total: sin aleatoriedad, red, reloj ni estado externo |
| **Repetibilidad** | Repetible mientras la ruta siga `PENDIENTE` (típicamente con otro origen); **recalcula desde cero** y emite su propio evento. Iniciada la ruta, el orden queda congelado (I3) |
| **Distancia total** | Tramo origen → primera parada más los tramos entre paradas; **sin retorno al origen** (§18.2). El tiempo suma traslado y servicio |

| Constante | Valor | Dónde | Significado |
|---|---|---|---|
| `VelocidadPromedioKmh` | `30m` | `RutaEntrega` | Velocidad urbana media asumida |
| `MinutosPorParada` | `5` | `RutaEntrega` | Servicio por parada: estacionar, entregar, registrar |
| `RadioTierraKm` | `6371.0` | `DireccionGeo` | Radio medio terrestre |

**Ejemplo verificable** (test `Optimizar_con_paradas_reales_de_Santa_Cruz_produce_el_orden_esperado`, el de la defensa):

| Punto | Coordenadas | Orden de inserción | **Orden calculado** |
|---|---|---|---|
| Plaza 24 de Septiembre (origen) | `-17.7833, -63.1821` | — | — |
| Aeropuerto Viru Viru | `-17.6448, -63.1354` | 1.º | **3** |
| Parque Urbano Germán Busch | `-17.7476, -63.1614` | 2.º | **2** |
| Terminal Bimodal | `-17.7719, -63.1636` | 3.º | **1** |

Resultado: `DistanciaTotalKm ≈ 16.8` y `TiempoEstimadoMin = 49`. El orden de inserción es el inverso del esperado a propósito: el test solo pasa si el algoritmo elige por distancia. **Limitación aceptada:** el vecino más cercano puede dejar al final una parada que quedó atrás (aquí el aeropuerto, cuyo tramo domina la distancia); la ruta sigue siendo recorrible y con sentido geográfico, que es lo que pide RN-15.

---

## 13. Catálogo de errores

Nomenclatura `<INVARIANTE>_<SLUG_EN_MAYUSCULAS>` (D2.1). Todos se lanzan como `DomainException(Error)` y el middleware traduce el `ErrorType` una sola vez (§11.9). Los mensajes van en español con tilde y así viajan en la respuesta.

**Regla de `ErrorType`.** `PARADA_NO_ENCONTRADA` la lanza el agregado cuando el `paradaId` no pertenece a sus límites: es una **precondición del comando**, `Validation` → 400, nunca `NotFound`. `RUTA_NO_ENCONTRADA` y `REPARTIDOR_NO_ENCONTRADO` son búsquedas de **raíz** por repositorio: `NotFound`. Por D2.1 también responden 400, pero el `ErrorType` sigue distinguiéndolas; no se copia el tipo de un código parecido.

### 13.1 Errores de invariantes numeradas

| Código | Mensaje | `ErrorType` | HTTP | Dónde se lanza | Invariante |
|---|---|---|---|---|---|
| `I1_RUTA_SIN_PARADAS` | La ruta debe tener al menos una parada | `Validation` | 400 | `RutaEntrega.Crear` — **Domain** | I1 |
| `I2_REPARTIDOR_NO_DISPONIBLE` | El repartidor no está disponible | `Conflict` | 409 | `Repartidor.AsignarRuta` — **Domain** | I2 |
| `I2_REPARTIDOR_NO_DISPONIBLE` | El vehículo del repartidor no tiene capacidad para los paquetes asignados | `Conflict` | 409 | `CrearRutaCommandHandler` — **Application** | I2 |
| `I3_RUTA_NO_PENDIENTE` | La ruta debe estar pendiente para realizar esta operación | `Conflict` | 409 | `RutaEntrega.Optimizar`, `RutaEntrega.Iniciar` — **Domain** | I3 |
| `I3_RUTA_NO_OPTIMIZADA` | La ruta debe estar optimizada antes de iniciarse | `Conflict` | 409 | `RutaEntrega.Iniciar` — **Domain** | I3 |
| `I4_TRANSICION_INVALIDA` | La ruta debe estar en camino para confirmar o reportar una entrega | `Conflict` | 409 | `RutaEntrega.ConfirmarEntrega`, `RutaEntrega.ReportarIncidencia` — **Domain** | I4 |
| `I4_TRANSICION_INVALIDA` | La parada ya está resuelta y no admite una nueva transición | `Conflict` | 409 | `ParadaEntrega.ConfirmarEntrega`, `ParadaEntrega.ReportarIncidencia` — **Domain** | I4 |
| `I5_CONSTANCIA_REQUERIDA` | La constancia de entrega es obligatoria para confirmar la entrega | `Validation` | 400 | `ParadaEntrega.ConfirmarEntrega` — **Domain** | I5 |
| `I5_INCIDENCIA_REQUERIDA` | La incidencia es obligatoria para reportar la entrega | `Validation` | 400 | `ParadaEntrega.ReportarIncidencia` — **Domain** | I5 |
| `I6_PARADAS_PENDIENTES` | La ruta no puede completarse porque tiene paradas sin resolver | `Conflict` | 409 | `RutaEntrega.Completar` — **Domain** | I6 |
| `I8_ORDEN_PARADAS_INVALIDO` | El orden calculado para las paradas no forma una secuencia válida | `Validation` | 400 | `RutaEntrega.Optimizar` (guard final) — **Domain** | I8 |
| `I8_ORDEN_PARADAS_INVALIDO` | El orden de la parada debe ser mayor o igual a 1 | `Validation` | 400 | `ParadaEntrega.AsignarOrden` — **Domain** | I8 |
| `I9_PAQUETE_YA_ASIGNADO` | Uno o más paquetes ya están asignados a otra ruta | `Conflict` | 409 | `CrearRutaCommandHandler` — **Application**; `PaqueteRecibidoStore.MarcarAsignadosAsync` — **Infrastructure** | I9 |
| `I10_PAQUETES_FECHA_DISTINTA` | Todos los paquetes de la ruta deben corresponder a la misma fecha de entrega | `Validation` | 400 | `CrearRutaCommandHandler` — **Application** | I10 |
| `I11_REPARTIDOR_CON_RUTA_ACTIVA` | El repartidor ya tiene una ruta activa | `Conflict` | 409 | `CrearRutaCommandHandler` — **Application**; middleware ante `UX_rutas_repartidor_activa` | I11 |
| `I13_RUTA_NO_CANCELABLE` | La ruta solo puede cancelarse desde pendiente o en camino | `Conflict` | 409 | `RutaEntrega.Cancelar` — **Domain** | I13 |
| `I13_MOTIVO_REQUERIDO` | El motivo de cancelación es obligatorio | `Validation` | 400 | `RutaEntrega.Cancelar` — **Domain** | I13 |
| `I15_RUTA_NO_PENDIENTE_PARA_RETIRO` | Solo se pueden retirar paradas de una ruta pendiente | `Conflict` | 409 | `RutaEntrega.RetirarParadas` — **Domain** | I15 |
| `I15_MOTIVO_REQUERIDO` | El motivo del retiro de paradas es obligatorio | `Validation` | 400 | `RutaEntrega.RetirarParadas` — **Domain** | I15 |

**I7 e I12 no tienen código, a propósito:** I7 decide el estado final; I12 ignora el duplicado y responde éxito, porque una idempotencia que devolviera error obligaría al emisor a distinguir «ya lo tenía» de «falló».

### 13.2 Errores de búsqueda, lectura y evidencias

| Código | Mensaje | `ErrorType` | HTTP | Dónde se lanza | Regla |
|---|---|---|---|---|---|
| `RUTA_NO_ENCONTRADA` | No se encontró la ruta solicitada | `NotFound` | 400 | Los seis handlers de comando sobre rutas — **Application**; `GetRutaByIdHandler`, `GetRutaDelDiaHandler`, `GetMapaRutaHandler` — **Infrastructure/Queries** | búsqueda de raíz |
| `REPARTIDOR_NO_ENCONTRADO` | No se encontró el repartidor solicitado | `NotFound` | 400 | `CrearRutaCommandHandler` y las dos políticas de liberación — **Application** | búsqueda de raíz |
| `PARADA_NO_ENCONTRADA` | La parada indicada no pertenece a esta ruta | `Validation` | **400** | `RutaEntrega.BuscarParada` — **Domain** | precondición del comando |
| `RANGO_FECHAS_INVALIDO` | La fecha 'desde' no puede ser posterior a la fecha 'hasta' | `Validation` | 400 | `GetHistorialConstanciasHandler` — **Infrastructure/Queries** | — |
| `EVIDENCIA_ARCHIVO_REQUERIDO` | El archivo de evidencia es obligatorio para confirmar la entrega | `Validation` | 400 | `ConfirmarEntregaCommandHandler` — **Application** | RN-16 |
| `EVIDENCIA_EXTENSION_NO_PERMITIDA` | La extensión del archivo de evidencia no está permitida | `Validation` | 400 | `EvidenciaArchivoValidator`, desde confirmar y reportar — **Application** | RN-16 (D-09) |
| `EVIDENCIA_TAMANO_EXCEDIDO` | El archivo de evidencia excede el tamaño máximo permitido | `Validation` | 400 | `EvidenciaArchivoValidator` — **Application** | RN-16 (D-09) |
| `EVIDENCIA_NO_ENCONTRADA` | No se encontró la evidencia solicitada | `NotFound` | 400 | `GetEvidenciaHandler` — **Infrastructure/Queries** | S5 (§11.7) |
| `PAQUETE_LISTO_PACIENTE_ID_REQUERIDO` | El pacienteId del paquete es obligatorio | `Validation` | 400 | `ProcesarPaquetesListosCommandHandler` — **Application** | I14 |
| `PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` | El contratoCateringId del paquete es obligatorio | `Validation` | 400 | `ProcesarPaquetesListosCommandHandler` — **Application** | I14 |

`REPARTIDOR_NO_ENCONTRADO` desde una política da 400 en `POST /api/rutas/{id}/completar` aunque el cliente no pidió ningún repartidor: es una referencia interna rota y se prefiere fallar ruidosamente (§8.2).

### 13.3 Errores de validación de Value Objects

| Código | Mensaje | `ErrorType` | HTTP | Dónde se lanza |
|---|---|---|---|---|
| `ID_INVALIDO` | El identificador '{campo}' no tiene un formato válido. | `Validation` | 400 | `TypedIdValidator.Validar(id, campo)`, desde cualquier `From(Guid)` — **Domain**; `GetEvidenciaHandler` cuando `evidenciaId` no es un `Guid`. Es el código genérico de D2.1 |
| `COORDENADAS_LATITUD_INVALIDA` | La latitud debe estar entre -90 y 90 grados | `Validation` | 400 | `Coordenadas` — **Domain** |
| `COORDENADAS_LONGITUD_INVALIDA` | La longitud debe estar entre -180 y 180 grados | `Validation` | 400 | `Coordenadas` — **Domain** |
| `DIRECCION_CALLE_REQUERIDA` | La calle es obligatoria | `Validation` | 400 | `DireccionGeo` — **Domain** |
| `DIRECCION_ZONA_REQUERIDA` | La zona es obligatoria | `Validation` | 400 | `DireccionGeo` — **Domain** |
| `DIRECCION_CIUDAD_REQUERIDA` | La ciudad es obligatoria | `Validation` | 400 | `DireccionGeo` — **Domain** |
| `DIRECCION_COORDENADAS_REQUERIDAS` | Las coordenadas son obligatorias | `Validation` | 400 | `DireccionGeo` — **Domain** (RN-15) |
| `VEHICULO_TIPO_REQUERIDO` | El tipo de vehículo es obligatorio | `Validation` | 400 | `Vehiculo` — **Domain** |
| `VEHICULO_PLACA_REQUERIDA` | La placa del vehículo es obligatoria | `Validation` | 400 | `Vehiculo` — **Domain** |
| `VEHICULO_CAPACIDAD_INVALIDA` | La capacidad de paquetes debe ser mayor a cero | `Validation` | 400 | `Vehiculo` — **Domain** |
| `CONSTANCIA_URL_REQUERIDA` | La URL de la evidencia es obligatoria | `Validation` | 400 | `ConstanciaEntrega` — **Domain** (RN-16) |
| `CONSTANCIA_RECEPTOR_REQUERIDO` | El nombre del receptor es obligatorio | `Validation` | 400 | `ConstanciaEntrega` — **Domain** (RN-16) |
| `INCIDENCIA_DESCRIPCION_REQUERIDA` | La descripción de la incidencia es obligatoria | `Validation` | 400 | `IncidenciaEntrega` — **Domain** |
| `REPARTIDOR_NOMBRE_REQUERIDO` | El nombre del repartidor es obligatorio | `Validation` | 400 | `Repartidor` — **Domain** |
| `REPARTIDOR_TELEFONO_REQUERIDO` | El teléfono del repartidor es obligatorio | `Validation` | 400 | `Repartidor` — **Domain** |
| `REPARTIDOR_VEHICULO_REQUERIDO` | El vehículo del repartidor es obligatorio | `Validation` | 400 | `Repartidor` — **Domain** |
| `PAQUETE_RUTA_PAQUETE_ID_REQUERIDO` | El id del paquete es obligatorio | `Validation` | 400 | `PaqueteParaRuta` — **Domain** |
| `PAQUETE_RUTA_PACIENTE_ID_REQUERIDO` | El id del paciente es obligatorio | `Validation` | 400 | `PaqueteParaRuta` — **Domain** (I14) |
| `PAQUETE_RUTA_PACIENTE_NOMBRE_REQUERIDO` | El nombre del paciente es obligatorio | `Validation` | 400 | `PaqueteParaRuta` — **Domain** |
| `PAQUETE_RUTA_DIRECCION_REQUERIDA` | La dirección de entrega es obligatoria | `Validation` | 400 | `PaqueteParaRuta` — **Domain** |
| `PAQUETE_RUTA_CONTRATO_CATERING_REQUERIDO` | El id del contrato de catering es obligatorio | `Validation` | 400 | `PaqueteParaRuta` — **Domain** (I14) |

Los errores de `RutaErrors` que solo se lanzan fuera del agregado (`I9`, `I10`, `I11`, la capacidad de `I2`, `EVIDENCIA_*`, `RANGO_FECHAS_INVALIDO`, `RUTA_NO_ENCONTRADA`) se declaran en Domain para reutilizar el mismo `Error` desde ambas capas, no porque el agregado los garantice (§6.2). Los genéricos de D2.1 (`SOLICITUD_INVALIDA`, `VALOR_INVALIDO`, `ACCESO_DENEGADO`, etc.) están en §11.9.

---

## 14. Persistencia

PostgreSQL 16, base `logistica_db`, EF Core 10 con `Npgsql.EntityFrameworkCore.PostgreSQL`. **Siete tablas y ninguna columna `jsonb`**: `rutas`, `paradas_entrega`, `repartidores`, `paquetes_recibidos`, `evidencias` y las de mensajería `outbox_messages` y `eventos_procesados` (§21), que el diagrama omite. Nombres en `snake_case`.

### 14.1 Diagrama entidad-relación

```mermaid
erDiagram
    rutas ||--|{ paradas_entrega : "contiene · FK ruta_id · cascade"
    repartidores ||..o{ rutas : "referencia logica por repartidor_id"
    paquetes_recibidos }o..o| paradas_entrega : "correlacion logica por paquete_id"
    paradas_entrega ||..o{ evidencias : "referencia logica por parada_id"

    rutas {
        uuid id PK "ValueGeneratedNever"
        date fecha "fecha de entrega · I10"
        uuid repartidor_id "ValueConverter de RepartidorId · no es FK"
        text estado "EstadoRuta como string"
        numeric distancia_total_km "0 hasta optimizar"
        integer tiempo_estimado_min "0 hasta optimizar"
        boolean optimizada "shadow property _optimizada · I3"
    }

    paradas_entrega {
        uuid id PK "ValueGeneratedNever · ParadaId"
        uuid ruta_id FK "shadow FK · NOT NULL · cascade"
        uuid paquete_id "ValueConverter de PaqueteId · RN-17"
        uuid paciente_id "ValueConverter de PacienteId · I14"
        text paciente_nombre "solo presentacion"
        uuid contrato_catering_id "ValueConverter de ContratoId · I14 · RN-23"
        integer orden "0 hasta que se optimiza · I8"
        text estado "EstadoEntrega como string"
        text direccion_calle "y 5 columnas mas de DireccionGeo · 14.2.2"
        text constancia_tipo "y 5 columnas mas, opcional 0..1 · 14.2.2"
        text incidencia_motivo "y 3 columnas mas, opcional 0..1 · 14.2.2"
    }

    repartidores {
        uuid id PK "ValueGeneratedNever"
        text nombre "obligatorio"
        text telefono "obligatorio"
        text vehiculo_tipo "OwnsOne Vehiculo"
        text vehiculo_placa "OwnsOne Vehiculo · sin indice unico"
        integer vehiculo_capacidad_paquetes "mayor a 0 · I2"
        boolean disponible "nace true · I11"
    }

    paquetes_recibidos {
        uuid paquete_id PK "clave natural de idempotencia · I12"
        uuid paciente_id "Guid plano · read model"
        text paciente_nombre "solo presentacion"
        uuid contrato_catering_id "transportado sin interpretar"
        text direccion_calle "y 5 columnas mas de DireccionGeo · 14.2.4"
        uuid etiqueta_paquete_id "y 10 columnas mas de EtiquetaPaquete · 14.2.4"
        date fecha_entrega "de la raiz del evento · I10"
        text estado "EstadoAsignacion como string · I9"
        xid xmin "token de concurrencia · I9"
    }

    evidencias {
        uuid id PK "evidenciaId de la URL"
        uuid parada_id "indice · referencia logica"
        varchar content_type "de la extension D-09"
        bigint tamano_bytes
        char sha256 "64 hex · ETag"
        bytea contenido "inmutable"
        timestamptz fecha_creacion
    }
```

**Una sola FK real: `paradas_entrega.ruta_id → rutas.id`.** Las demás relaciones son lógicas a propósito:

- `repartidores → rutas`: dos agregados distintos; una FK invitaría a una navegación (`ruta.Repartidor.Nombre`). La integridad la sostiene el handler, que carga el repartidor antes de crear la ruta.
- `paradas_entrega → evidencias`: la evidencia es prueba histórica y no debe depender de que la parada se retire (I15). Se une por `parada_id`, con índice.
- `paquetes_recibidos → paradas_entrega`: el read model no es dueño de nada; la parada guarda su propia copia. Si se purgara el read model, rutas y constancias seguirían completas.

### 14.2 Tablas

Todas las columnas del diagrama son `NOT NULL` salvo las marcadas `nullable`. Notas que el diagrama no dice:

#### 14.2.1 `rutas` — agregado `RutaEntrega`

`id` lo genera el cliente en `Crear`. `RutaEntrega.RutaId` no tiene columna: es computada (§5.3). `optimizada` es la shadow property `Property<bool>("_optimizada")` que sostiene I3 al releer. `distancia_total_km` se recalcula desde cero en cada optimización.

#### 14.2.2 `paradas_entrega` — entidad hija `ParadaEntrega`

| Grupo (VO) | Columnas |
|---|---|
| `direccion_*` (`DireccionGeo` + `Coordenadas`) | `direccion_calle`, `direccion_zona`, `direccion_ciudad`, `direccion_referencia` (nullable) `text`; `direccion_latitud`, `direccion_longitud` `numeric` |
| `constancia_*` (`ConstanciaEntrega`, 0..1) | `constancia_tipo`, `constancia_url_evidencia`, `constancia_receptor_nombre` `text`; `constancia_fecha_hora` `timestamptz` (UTC); `constancia_confirmacion_latitud`, `constancia_confirmacion_longitud` `numeric` (opcional dentro de opcional) |
| `incidencia_*` (`IncidenciaEntrega`, 0..1) | `incidencia_motivo`, `incidencia_descripcion`, `incidencia_url_foto` `text`; `incidencia_fecha_hora` `timestamptz` (UTC) |

- `ruta_id` es FK sombra configurada en `RutaEntregaConfig` con `HasForeignKey("RutaId")`; aquí solo se le da nombre de columna.
- `direccion_referencia` es el único campo opcional de la dirección.
- **Las diez columnas de constancia e incidencia son nullable, y eso codifica el `0..1`:** una parada `PENDIENTE` las tiene vacías; una `ENTREGADO` tiene las seis de constancia (cuatro sin coordenadas) y ninguna de incidencia; una `NO_ENTREGADO`, al revés. La exclusión es I5 y la respalda el `CHECK` de §14.3.
- `constancia_url_evidencia` e `incidencia_url_foto` guardan la URL relativa de `IEvidenciaStorage`; `constancia_receptor_nombre` puede no ser el paciente.

#### 14.2.3 `repartidores` — agregado `Repartidor`

`vehiculo_placa` no tiene índice único: dos vehículos con la misma placa no violan ninguna invariante. `disponible` nace en `true`.

#### 14.2.4 `paquetes_recibidos` — read model `PaqueteRecibido`

| Grupo (VO) | Columnas |
|---|---|
| `direccion_*` (`DireccionGeo`) | Las mismas seis que en `paradas_entrega` |
| `etiqueta_*` (`EtiquetaPaquete`, RN-12) | `etiqueta_paquete_id` `uuid`; `etiqueta_nombre_paciente`, `etiqueta_nro_identificacion` (distinto del `paqueteId`) `text`; `etiqueta_direccion_calle`, `_zona`, `_ciudad`, `_referencia` (nullable) `text` y `etiqueta_direccion_latitud`, `_longitud` `numeric` (`OwnsOne` anidado a tres niveles); `etiqueta_fecha` `date`; `etiqueta_codigo_qr` `text` nullable |

PK natural `paquete_id` (la elige BC5). Ids como `Guid` plano. La etiqueta se mapea **columna por columna con tres niveles** (`EtiquetaPaquete → DireccionEntrega → Coordenadas`) y no como `jsonb`: sus campos se filtran sueltos (`GET /api/paquetes?fecha=&estado=`), que es lo que excluye `OwnsMany(...).ToJson()`. `xmin` es el token de concurrencia de I9 (migración `ConcurrenciaPaquetesRecibidos`).

#### 14.2.5 Columnas de auditoría (D8)

`rutas`, `paradas_entrega`, `repartidores` y `paquetes_recibidos` llevan `fecha_creacion` (se fija al insertar) y `fecha_modificacion` (al insertar y en cada actualización), ambas `timestamp with time zone` no nulas; `evidencias` solo `fecha_creacion`.

- Las fija `LogisticaDbContext.SaveChanges(Async)` con `Auditoria.Aplicar` y el `TimeProvider` inyectado, nunca el dominio: entidades con `private set`, `PaqueteRecibido` con `init`. Cubre todo camino de escritura (`UnitOfWork`, store, inbox); `FechaCreacion` nunca se reescribe.
- Postgres guarda el instante UTC; las lecturas lo devuelven en UTC-4 (`America/La_Paz`) con `-04:00`.
- La migración completó las filas existentes con `now()`. La auditoría del inbox es `eventos_procesados.recibido_en`.

#### 14.2.6 `evidencias`

| Columna | Tipo SQL | Comentario |
|---|---|---|
| `id` | `uuid` | PK, `ValueGeneratedNever()`. Es el `evidenciaId` de `/evidencias/{evidenciaId}` |
| `parada_id` | `uuid` | Parada cuya constancia o incidencia respalda. Índice, sin FK |
| `content_type` | `varchar(100)` | `image/png` o `image/jpeg`, deducido de la extensión validada (D-09), nunca de la cabecera del cliente |
| `tamano_bytes` | `bigint` | Máximo 5 MB, comprobado por `EvidenciaArchivoValidator` |
| `sha256` | `char(64)` | Hex minúscula, calculado por el servidor; es el `ETag` |
| `contenido` | `bytea` | La imagen (RN-16) |
| `fecha_creacion` | `timestamp with time zone` | D8. Sin `fecha_modificacion`: la fila nunca cambia |

- **Misma transacción:** `PostgresEvidenciaStorage` agrega la fila y no guarda; la escribe el `CommitAsync` de la constancia o incidencia y su outbox.
- **Inmutable:** `Evidencia` (registro de persistencia en `Infrastructure/Storage/`, no un agregado) solo tiene propiedades de lectura, y `LogisticaDbContext.SaveChanges(Async)` lanza si una evidencia queda modificada o eliminada (error de programación).
- Solo `GetEvidenciaHandler` lee esta tabla.

### 14.3 Índices y restricciones

| Índice / restricción | Tabla | Columnas | Tipo | Para qué |
|---|---|---|---|---|
| `PK_rutas`, `PK_paradas_entrega`, `PK_repartidores` | — | `id` | PK | Identidad |
| `PK_paquetes_recibidos` | `paquetes_recibidos` | `paquete_id` | PK | **I12**: el upsert decide en una consulta |
| `FK_paradas_entrega_rutas_ruta_id` | `paradas_entrega` | `ruta_id` → `rutas.id` | FK, `ON DELETE CASCADE` | Límite del agregado |
| `IX_paradas_entrega_ruta_id` | `paradas_entrega` | `ruta_id` | Índice | Cada `Include("_paradas")` |
| `UX_rutas_repartidor_activa` | `rutas` | `repartidor_id` filtrado por `estado IN ('PENDIENTE','EN_CAMINO')` | **Único filtrado** | **I11** frente a dos peticiones concurrentes que vean `TieneRutaActivaAsync = false` |
| `IX_rutas_fecha` | `rutas` | `fecha` | Índice | HU-42 y HU-44 filtran por fecha o rango |
| `ix_evidencias_parada_id` | `evidencias` | `parada_id` | Índice | Pertenencia del paciente (§11.7) y agrupación por parada |
| `CK_paradas_entrega_constancia_incidencia_excluyentes` | `paradas_entrega` | `constancia_tipo`, `incidencia_motivo` | `CHECK` | **I5** también para escrituras fuera del agregado: `NOT (constancia_tipo IS NOT NULL AND incidencia_motivo IS NOT NULL)`, en `ParadaEntregaConfig` (D-08) |
| `IX_paquetes_recibidos_fecha_entrega_estado` | `paquetes_recibidos` | `fecha_entrega`, `estado` | Índice compuesto | `ObtenerPorAsignarAsync` y `GetPaquetesRecibidosQuery`; evita un *seq scan* del histórico |

I11 lleva índice único filtrado porque es «máximo un X activo por Y» con un predicado **inmutable y evaluable por fila**. Las demás orquestaciones no encajan: I9 la sostienen la PK más la transición de `estado` (y `xmin` en concurrencia); I10 e I2 son comparaciones de valores. El índice de `outbox_messages` está en §21.2.

### 14.4 Reglas transversales aplicadas

**Colección del agregado.** La única es `RutaEntrega._paradas`, con las tres instrucciones en `RutaEntregaConfig`:

```csharp
builder.Ignore(r => r.Paradas);                          // 1. ignorar la propiedad publica
builder.HasMany(typeof(ParadaEntrega), "_paradas")       // 2. mapear el backing field, POR STRING
       .WithOne()
       .HasForeignKey("RutaId")
       .IsRequired()
       .OnDelete(DeleteBehavior.Cascade);
builder.Navigation("_paradas").HasField("_paradas");     // 3. enlazar navegacion y campo
```

Nunca `HasMany(x => x.Paradas)`, que exigiría un setter público. Sin el `Ignore`, EF descubre `Paradas` por convención, le asigna `_paradas` y el modelo falla al generar una migración («cannot use field `_paradas` because it is already used by `Paradas`»). `RutaEntregaConfig`, `ParadaEntregaConfig` y `RepartidorConfig` ignoran además `DomainEvents`.

**Value Objects.**

| Categoría | En BC6 | Mapeo |
|---|---|---|
| Un solo valor → `ValueConverter` | Los seis ids tipados y los enums | `HasConversion(id => id.Value, value => PaqueteId.From(value))`; `HasConversion<string>()` |
| Varios campos → `OwnsOne` | `DireccionGeo` + `Coordenadas`, `Vehiculo`, `EtiquetaPaquete` | `builder.OwnsOne(p => p.DireccionEntrega, d => { … d.OwnsOne(x => x.Coordenadas, …); })` |
| Opcionales 0..1 → `OwnsOne` **sin configuración especial** | `ConstanciaEntrega`, `IncidenciaEntrega` | Todas sus columnas en `null` = sin instancia; por eso ninguna puede ser `NOT NULL` y la obligatoriedad vive en el constructor del VO |

`DireccionGeo` se clona al cruzar de dueño (§5.4). **No se usa `OwnsMany(...).ToJson()`**: exige que el detalle siempre se lea y escriba completo y nunca se consulte suelto, y BC6 no tiene ninguna estructura así (§14.2.4).

**Claves.** `ValueGeneratedNever()` en las cuatro tablas del modelo y en `evidencias`: los `Guid` los genera el cliente (`Guid.NewGuid()` en `Crear`, en el constructor de `ParadaEntrega` y en `RegistrarRepartidorCommandHandler`; el `paqueteId` lo envía BC5). Sin eso, una parada nueva en una ruta trackeada podría marcarse `Modified` y lanzar `DbUpdateConcurrencyException`.

**Unidad de trabajo.** `UnitOfWork.CommitAsync` recorre el `ChangeTracker` (`Entry<Entity>()`), recoge los `DomainEvents`, **los limpia** (un evento no se emite dos veces si una política toca la misma entidad), **los publica por `IPublisher`** y **solo entonces** llama a `SaveChangesAsync`.

**Una operación, un `SaveChanges`.** `PaqueteRecibidoStore` y `PostgresEvidenciaStorage` solo agregan o modifican filas trackeadas y nunca llaman a `SaveChangesAsync`: lo hace el `CommitAsync` del handler (`CrearRuta`, `CancelarRuta` vía §8.2, `RetirarEntregasCanceladas`, `ProcesarPaquetesListos`, confirmar y reportar). Un handler que use el store sin hacer commit no persiste nada. Como nada se guarda entre dos `UpsertAsync`, I12 revisa también `PaquetesRecibidos.Local` (un evento puede repetir el `paqueteId`). Lo prueban F11-UnaTransaccionPorOperacion y F4-InboxAtomico.

**Repositorios.** `IRepository<T>` de Joseco solo tiene `GetByIdAsync` y `AddAsync`:

| Interfaz | Métodos propios | Para qué |
|---|---|---|
| `IRutaEntregaRepository : IRepository<RutaEntrega>` | Ninguno | I9 se resuelve contra el store, no contra las rutas |
| `IRepartidorRepository : IRepository<Repartidor>` | `TieneRutaActivaAsync(repartidorId, ct)` | I11 |
| `IPaqueteRecibidoStore` (no hereda de `IRepository<T>`) | Ocho métodos (§9.4) | Read model |

`RutaEntregaRepository.GetByIdAsync` carga con `Include("_paradas")` por string.

**Migraciones** en `src/Logistica.Infrastructure/Migrations/`:

| Migración | Qué agrega |
|---|---|
| `InitialStructure` | Tablas del modelo, índices y `CHECK` de I5 |
| `MensajeriaOutboxInbox` | `outbox_messages` y `eventos_procesados` (M4, M5) |
| `AgregarFechasDeAuditoria` | `fecha_creacion`/`fecha_modificacion` (D8) |
| `AgregarTablaEvidencias` | Tabla `evidencias` (`bytea`) e índice por `parada_id` |
| `OutboxTopeDeIntentos` | `intentos`, `ultimo_error` y `fallido_en` en `outbox_messages` e índice del relay (§21.2) |
| `ConcurrenciaPaquetesRecibidos` | `xmin` como token de concurrencia de `paquetes_recibidos` (I9, R-17) |
| `AgregarCorrelationIdAlOutbox` | `correlation_id varchar(64)` nullable en `outbox_messages` (H3, §21.8) |

Se aplican al arrancar en `Development` y, en cualquier entorno, con `Database:MigrarAlArrancar=true` (`Program.cs`); el contenedor lo activa. Después de generar una migración se lee antes de aplicarla.

---

## 15. Plan de pruebas

xUnit con `Assert` de xUnit (K4), cada clase con `[Trait("Capa", "Unit" | "Integracion" | "Contrato")]`. Cada test es trazable a una invariante de §6, a un camino negativo de §12 o a una regla común. Las tablas de §15.1 a §15.3 especifican la suite unitaria: el nombre de un test puede cambiar; el código que afirma, no. Las tablas de §15.1 a §15.5 son el **MAPA** de pruebas que recorren los orquestadores `/unit-tests`, `/integration-tests` y `/contract-tests` (una fila por objetivo, flujo o par, en el orden de la tabla); las reglas de cada nivel están en `.claude/rules/unit-tests.md`, `integration-tests.md` y `contract-tests.md`.

| Capa | Proyecto | Comando |
|---|---|---|
| Unit — Domain y Application | `tests/Logistica.Domain.Tests`, `tests/Logistica.Application.Tests` | `dotnet test --filter Capa=Unit` |
| Contrato (Pact) | `tests/Logistica.ContractTests` | `dotnet test --filter Capa=Contrato` |
| Integración | `tests/Logistica.IntegrationTests` | `dotnet test --filter Capa=Integracion` (Docker) |

La prueba de punta a punta, con broker, gateway y Consul reales, es `nurtricenter-sistema-mod-6/pruebas/flujo-e2e.ps1` con la colección `nurtricenter-sistema-mod-6/pruebas/postman/NUR-TRICENTER-Defensa.postman_collection.json`.

### 15.1 Domain

Tests puros sobre agregados y VO, **una fila por invariante** (K4): una invariante sin test es visible por ausencia.

| Invariante | Test | Qué afirma |
|---|---|---|
| **I1** | `RutaEntregaInvariantesTests.Crear_con_lista_vacia_lanza_I1_RUTA_SIN_PARADAS`; `Crear_con_paquetes_nace_pendiente_con_una_parada_por_paquete` | Cero paquetes lanza; `n` paquetes dan `n` paradas `PENDIENTE` con `Orden = 0` |
| **I2** | `RepartidorTests.AsignarRuta_sobre_no_disponible_lanza_I2_REPARTIDOR_NO_DISPONIBLE`; `TieneCapacidadPara_cantidad_igual_a_la_capacidad_es_true` y `…_cantidad_mayor_a_la_capacidad_es_false` | `Conflict`; el límite de capacidad es inclusivo |
| **I3** | `RutaEntregaOptimizacionTests.Optimizar_sobre_ruta_no_pendiente_lanza_I3_RUTA_NO_PENDIENTE`; `RutaEntregaInvariantesTests.Iniciar_sobre_ruta_no_optimizada_lanza_I3_RUTA_NO_OPTIMIZADA` y `Iniciar_sobre_ruta_no_pendiente_lanza_I3_RUTA_NO_PENDIENTE` | Ningún repartidor sale sin orden calculado; no se inicia dos veces |
| **I4** | `RutaEntregaInvariantesTests.ConfirmarEntrega_sobre_ruta_no_en_camino_lanza_I4_TRANSICION_INVALIDA` y `ReportarIncidencia_sobre_ruta_no_en_camino_lanza_I4_TRANSICION_INVALIDA`; `ParadaEntregaTests.ConfirmarEntrega_sobre_parada_ya_resuelta_lanza_I4_TRANSICION_INVALIDA` | Nivel de ruta y nivel de parada (inmutabilidad de la evidencia) |
| **I5** | `ParadaEntregaTests.ConfirmarEntrega_con_constancia_pasa_a_ENTREGADO_y_deja_incidencia_nula`, `ReportarIncidencia_con_incidencia_pasa_a_NO_ENTREGADO_y_deja_constancia_nula`, `ConfirmarEntrega_con_constancia_nula_lanza_I5_CONSTANCIA_REQUERIDA`, `ReportarIncidencia_con_incidencia_nula_lanza_I5_INCIDENCIA_REQUERIDA`; `RutaEntregaInvariantesTests.ConfirmarEntrega_sobre_ruta_en_camino_deja_Incidencia_en_null_I5` y `ReportarIncidencia_…_deja_Constancia_en_null_I5` | Asigna un VO y anula el otro, también entrando por el agregado; cada estado exige su VO |
| **I6** | `RutaEntregaInvariantesTests.Completar_con_paradas_pendientes_lanza_I6_PARADAS_PENDIENTES` | Una sola parada sin resolver basta |
| **I7** | `RutaEntregaInvariantesTests.Completar_con_todas_ENTREGADO_da_COMPLETADA_I7` y `Completar_con_una_NO_ENTREGADO_da_CON_INCIDENCIAS_I7` | Una sola fallida da `CON_INCIDENCIAS` |
| **I8** | `RutaEntregaOptimizacionTests.Optimizar_con_tres_paradas_asigna_ordenes_1_a_n_sin_repetir_I8`; `ParadaEntregaTests.AsignarOrden_menor_a_uno_lanza_I8_ORDEN_PARADAS_INVALIDO` | Secuencia `1..n`; ningún orden `< 1` |
| **I13** | `RutaEntregaInvariantesTests.Cancelar_con_motivo_vacio_lanza_I13_MOTIVO_REQUERIDO`, `Cancelar_ruta_ya_CANCELADA_lanza_I13_RUTA_NO_CANCELABLE`, `Cancelar_ruta_COMPLETADA_lanza_I13_RUTA_NO_CANCELABLE`, `Cancelar_desde_pendiente_pasa_a_CANCELADA_y_emite_RutaCancelada_con_todos_los_paquetes` | Motivo obligatorio, terminales no cancelables, evento con los paquetes no resueltos |
| **I14** | `RutaEntregaInvariantesTests.ReportarIncidencia_conserva_PacienteId_y_ContratoCateringId_en_el_evento_I14`; `PaqueteParaRutaTests.PacienteId_nulo_lanza_PAQUETE_RUTA_PACIENTE_ID_REQUERIDO` y `ContratoCateringId_nulo_lanza_PAQUETE_RUTA_CONTRATO_CATERING_REQUERIDO` | Los dos ids salen idénticos (el test clave de RN-23); ninguna parada nace sin ellos |
| **I15** | `RutaEntregaRetiroParadasTests.RetirarParadas_en_ruta_pendiente_quita_las_paradas_y_emite_ParadasRetiradas_I15`, `RetirarParadas_en_ruta_en_camino_lanza_I15_RUTA_NO_PENDIENTE_PARA_RETIRO`, `RetirarParadas_en_ruta_optimizada_la_deja_sin_optimizar_y_no_se_puede_iniciar_I15_I3`, `RetirarParadas_todas_cancela_la_ruta_con_el_motivo_I15_I13` | Solo desde `PENDIENTE`, y sus efectos sobre I3 e I13 |
| **I9–I12** | — | De orquestación (§6.2): se prueban en §15.2. La fila existe para que la ausencia sea deliberada |

Cobertura adicional: `RutaEntregaOptimizacionTests` (distancia, tiempo, evento ordenado, doble ejecución desde otro origen sin arrastrar el orden anterior y el caso real de Santa Cruz), `ParadaEntregaTests` (ciclo de vida y clonado de `DireccionGeo`), `RepartidorTests` (`Liberar` idempotente), `PaqueteParaRutaTests` (los cinco obligatorios), `DireccionGeoTests` y `CoordenadasTests` (límites `±90`/`±180`, `Clonar()` y un grado de latitud ≈ `6371 · π/180 ≈ 111.195 km`, verificable a mano), `ConstanciaEntregaTests`, `IncidenciaEntregaTests`, `VehiculoTests` y `TypedIdTests`. Los tres tests numéricos del algoritmo (grado de latitud, Santa Cruz y doble ejecución) son los que prueban que funciona, no solo que no lanza.

### 15.2 Application

Solo handlers cuya lógica no puede vivir en el agregado, con dobles en memoria en `TestSupport/`: `RutaEntregaRepositoryFake`, `RepartidorRepositoryFake`, `PaqueteRecibidoStoreFake`, `UnitOfWorkFake`, `EvidenciaStorageFake`, `IntegrationEventPublisherFake`.

| Regla | Test | Qué afirma |
|---|---|---|
| **I2** (capacidad) | `CrearRutaCommandHandlerTests.Handle_repartidor_sin_capacidad_lanza_I2_REPARTIDOR_NO_DISPONIBLE` | 409 aunque el repartidor esté disponible |
| **I9** | `CrearRutaCommandHandlerTests.Handle_paquete_no_esta_POR_ASIGNAR_lanza_I9_PAQUETE_YA_ASIGNADO` | Ausente del pool (asignado o inexistente) |
| **I10** | `CrearRutaCommandHandlerTests.Handle_paquete_con_fecha_distinta_lanza_I10_PAQUETES_FECHA_DISTINTA` | Presente con otra fecha da I10, no I9 (§6.3) |
| **I11** | `CrearRutaCommandHandlerTests.Handle_repartidor_con_ruta_activa_lanza_I11_REPARTIDOR_CON_RUTA_ACTIVA` | Con ruta activa no toma otra |
| — | `CrearRutaCommandHandlerTests.Handle_repartidor_inexistente_lanza_REPARTIDOR_NO_ENCONTRADO` y `Handle_caso_feliz_crea_la_ruta_asigna_al_repartidor_y_marca_los_paquetes` | `NotFound` → 400; los tres efectos del comando |
| RN-16 | `ConfirmarEntregaHandlerTests.Handle_sin_archivo_lanza_EVIDENCIA_ARCHIVO_REQUERIDO` y `Handle_con_archivo_guarda_la_evidencia_y_la_url_queda_en_la_constancia` | Evidencia obligatoria antes del repositorio; la URL del storage termina en la constancia |
| D-09 | `ConfirmarEntregaHandlerTests` y `ReportarIncidenciaHandlerTests`: `Handle_extension_no_permitida_lanza_EVIDENCIA_EXTENSION_NO_PERMITIDA`, `Handle_archivo_excede_el_tamano_maximo_lanza_EVIDENCIA_TAMANO_EXCEDIDO` | `.jpg`/`.jpeg`/`.png` y 5 MB |
| HU-41 | `ReportarIncidenciaHandlerTests.Handle_con_foto_guarda_la_evidencia_y_la_url_queda_en_la_incidencia` y `Handle_sin_foto_registra_la_incidencia_con_UrlFoto_null` | Foto opcional |
| **I12** | `ProcesarPaquetesListosCommandHandlerTests.Handle_reprocesar_el_mismo_paqueteId_no_duplica_I12` | No duplica ni pisa el `Estado` |
| I14 | `…Handle_paquete_con_PacienteId_vacio_lanza_PAQUETE_LISTO_PACIENTE_ID_REQUERIDO` y `…Handle_paquete_con_ContratoCateringId_vacio_lanza_PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` | Defensa en profundidad ante `Guid.Empty` |
| — | `…Handle_paquete_valido_upsertea_un_PaqueteRecibido_mapeado_correctamente` y `…Handle_procesa_todos_los_paquetes_del_lote` | Mapeo completo con etiqueta y fecha de la raíz; `n` upserts |
| **I11** | `LiberarRepartidorAlCompletarRutaPolicyTests.Handle_libera_al_repartidor_de_la_ruta_completada`, `LiberarRepartidorAlCancelarRutaPolicyTests.Handle_libera_al_repartidor_de_la_ruta_cancelada`; ambas `Handle_sin_repartidor_lanza_REPARTIDOR_NO_ENCONTRADO` | Las políticas se instancian y se llama a `Handle(evento, ct)` directamente |
| **I9** | `ReponerPaquetesAlCancelarRutaPolicyTests.Handle_marca_por_asignar_los_paquetes_no_resueltos` y `Handle_sin_paquetes_no_resueltos_no_marca_nada` | Vuelven al pool solo los no resueltos |
| I15 | `ManejadoresCancelacionTests` | `contrato.cancelado` sin efecto (R-5); `calendario.cancelado` en snake_case y camelCase (M7); sin `paciente_id` o JSON inválido lanza (DLQ) |
| I15 | `RetirarEntregasCanceladasCommandHandlerTests` (p. ej. `Handle_retira_la_parada_de_una_ruta_pendiente_y_descarta_su_paquete_I15`) | Descarta los `POR_ASIGNAR` de las fechas; retira de una ruta `PENDIENTE`; no toca una `EN_CAMINO`; aplicar dos veces tiene efecto una vez |
| S4 | `AccesoARutaTests` | Admin sin filtro; repartidor solo con su `repartidor_id` |

### 15.3 Contratos de eventos

Un test por evento publicado o consumido (K4), **incluidos los opcionales en `null`**, contra §9. El acuerdo con la otra punta lo prueba Pact (§15.5).

| Evento | Dirección | Test | Qué afirma |
|---|---|---|---|
| `ruta.optimizada` | Publicado | `PublicarRutaOptimizadaGeneradaHandlerTests.Handle_publica_RutaOptimizadaGeneradaIntegrationEvent_con_el_payload_de_SISTEMA_8_12` | Paradas ordenadas, dirección como `DireccionGeoDto` con coordenadas anidadas |
| `entrega.confirmada` | Publicado | `PublicarEntregaConfirmadaHandlerTests.Handle_publica_EntregaConfirmadaIntegrationEvent_con_el_payload_de_SISTEMA_8_13` y `Handle_sin_coordenadas_de_confirmacion_publica_CoordenadasConfirmacion_null` | Seis campos con la constancia anidada; el opcional existe con `null` |
| `incidencia_entrega.registrada` | Publicado | `PublicarIncidenciaEntregaRegistradaHandlerTests.Handle_publica_IncidenciaEntregaRegistradaIntegrationEvent_con_el_payload_de_SISTEMA_8_14` y `Handle_sin_foto_publica_UrlFoto_null` | Diez campos, `contratoCateringId` idéntico; `urlFoto` con `null` |
| `paquetes.listos` | Consumido | `ProcesarPaquetesListosCommandHandlerTests.Handle_paquete_valido_upsertea_un_PaqueteRecibido_mapeado_correctamente` y el pact consumidor | Siete campos del paquete y seis de la etiqueta |
| `contrato.cancelado`, `calendario.cancelado` | Consumidos | `ManejadoresCancelacionTests` | Ver §15.2 |

El sufijo `…_SISTEMA_8_1x` es solo parte del nombre: el contrato que afirman es el del catálogo.

### 15.4 Integración — flujos contra PostgreSQL real

`tests/Logistica.IntegrationTests`: `WebApplicationFactory<Program>` (`Setup/LogisticaWebApplicationFactory`) con `Testcontainers.PostgreSql` (`postgres:16`), un contenedor por clase (`IClassFixture`), sin broker ni Consul. Una clase por flujo en `Flujos/` con `[Trait("Capa", "Integracion")]` y `[Trait("Flujo", "<id>")]`. El publicador se sustituye por `CapturingIntegrationEventPublisher` y los mensajes entrantes se entregan al manejador con el payload del contrato (`PrecondicionHelper`). Cada camino incorrecto afirma el HTTP, el `codigo` y que el estado persistido no cambió.

| Flujo (clase) | Recorrido | Camino correcto | Camino incorrecto |
|---|---|---|---|
| **F1-RutaOptimizada** (`RutaOptimizadaTests`) | §12.1 | `paquetes.listos` al manejador → `POST /api/rutas` → `optimizar` → 200 y `RutaOptimizadaGenerada` publicado | Ruta activa → 409 `I11_REPARTIDOR_CON_RUTA_ACTIVA`; repartidor inexistente → 400 `REPARTIDOR_NO_ENCONTRADO` |
| **F2-ConfirmacionDeEntrega** (`ConfirmacionDeEntregaTests`) | §12.2 | `confirmar` multipart con evidencia → 200, constancia guardada y `EntregaConfirmada` publicado | Reconfirmar → 409 `I4_TRANSICION_INVALIDA`, la constancia original intacta |
| **F3-Incidencia** (`IncidenciaTests`) | §12.3 | `incidencia` con `DIRECCION_NO_ENCONTRADA` → 200 e `IncidenciaEntregaRegistrada` publicado | Sobre una parada confirmada → 409 `I4_TRANSICION_INVALIDA` |
| **F4-InboxAtomico** (`InboxAtomicoTests`) | §9.3, M5 | Mensaje procesado dos veces → efecto una vez y una fila de inbox | Manejador que escribe y falla → sin efecto ni marca; payload roto → DLQ sin marca; `DomainException` → DLQ sin reintento |
| **F5-Cancelaciones** (`CancelacionesTests`) | §9.2.2, I15 | `contrato.cancelado` no toca rutas ni paquetes (R-5); `calendario.cancelado` que vacía la ruta la cancela y libera al repartidor | Ruta `EN_CAMINO`: no se toca (unitario) |
| **F6-Evidencias** (`EvidenciasTests`) | §11.7, §14.2.6 | Admin, repartidor y paciente dueño → 200 con los bytes; fila con tamaño, tipo y SHA-256; `ETag` + `Cache-Control: private`, 304 con `If-None-Match`; incidencia con foto → 200 | Reconfirmar → 409 y una sola fila; modificar o borrar una evidencia → lanza; sin token → 401 `NO_AUTENTICADO`; paciente ajeno, sin claim o sondeando → 403; rol sin acceso → 403 `ACCESO_DENEGADO`; id no `Guid` → 400 `ID_INVALIDO`; inexistente → 400 `EVIDENCIA_NO_ENCONTRADA` |
| **F7-Errores** (`ErroresTests`, `MiddlewareDeErroresTests`) | §11.9, D2.1 | — | Cuerpo inválido o campo obligatorio omitido → 400 `SOLICITUD_INVALIDA`; id mal formado → 400 `ID_INVALIDO`; ruta inexistente → 400 `RUTA_NO_ENCONTRADA`; path inexistente → 404 `RECURSO_NO_ENCONTRADO`; 415 `TIPO_DE_CONTENIDO_NO_SOPORTADO`; rol insuficiente o varios roles → 403; 413, 409 de concurrencia y de datos, 503 y 500 con el código y mensaje de D2.1; ninguna entrada realista da 500 |
| **F8-Auditoria** (`AuditoriaTests`) | §14.2.5, D7, D8 | Fechas de auditoría de repartidor, ruta, paradas y paquetes en `-04:00`; `fechaHora` de constancia e incidencia del reloj inyectado, en `-04:00` | — |
| **F9-Respuestas** (`RespuestasTests`) | §11, A5 | `/health` anónimo con `{estado, componentes}`; registrar, crear, optimizar, iniciar, confirmar, reportar, completar y cancelar → 200 con el recurso | Broker caído → 503 con `broker` en `NO_DISPONIBLE` |
| **F10-OutboxAtomico** (`OutboxAtomicoTests`) | §21.2, M4 | Publicador real `OutboxIntegrationEventPublisher`: confirmar → una fila `entrega.confirmada` con el payload y `procesado_en` nulo | Reconfirmar → 409 y el total de filas no cambia |
| **F11-UnaTransaccionPorOperacion** (`UnaTransaccionPorOperacionTests`) | §8.2, §14.4 | Crear y cancelar una ruta: **un solo** `SaveChanges` por operación (interceptor `RegistroDeGuardados`); ruta `CANCELADA`, paquete `POR_ASIGNAR`, repartidor disponible | Cancelar otra vez → 409 `I13_RUTA_NO_CANCELABLE`, ningún `SaveChanges` |
| **F12-RelayOutbox** (`OutboxRelayTests`) | §21.2, M4 | `ProcesadorOutbox` con publicador falso: una fila que falla siempre queda `fallido_en` al décimo intento y la siguiente se publica; un fallo suma un intento y guarda `ultimo_error`; dos ciclos concurrentes publican cada fila una vez (`FOR UPDATE SKIP LOCKED`); fila sin `correlation_id` → sale con su `Id` | Broker caído (`AsegurarConexion` falla) → ni intentos ni publicación |
| **F13-ConcurrenciaI9** (`ConcurrenciaI9Tests`) | §6.3, I9 | — | Dos operaciones que leyeron el mismo paquete libre: la segunda falla por `xmin` (409 `CONFLICTO_DE_CONCURRENCIA`); un paquete asignado después de leer el pool → `I9_PAQUETE_YA_ASIGNADO`. Entrelazado paso a paso con dos scopes, sin hilos |
| **F14-PertenenciaRepartidor** (`PertenenciaRepartidorTests`) | §11, S4 | El repartidor dueño inicia y lee su ruta y la del día → 200; el admin lee cualquiera | Claim de otro: iniciar, confirmar, incidencia, leer la ruta, la del día o el mapa → 403 sin cambios; sin claim → 403; ruta inexistente → 403 |
| **F15-Correlacion** (`CorrelacionTests`, `ContextoDeCorrelacionTests`) | §21.8, H3 | Cabecera válida → eco; sin cabecera → generada (32 hex); la fila del outbox guarda el id del contexto (sin contexto, uno nuevo); un mensaje con `correlation_id` cuyo manejador escribe outbox deja la fila con ese id; `Establecer` restaura el anterior | Cabecera inválida (espacios, 65 caracteres) → reemplazada, nunca rechazada; 401 y 404 también la traen; mensaje sin `correlation_id` o inválido → la fila hereda su `message_id` |
| **S6-SecretoJwt** (`Seguridad/SecretoJwtTests`) | §17.2, S6 | — | Sin `Jwt:Secret` el servicio no arranca |
| **S6-CredencialesRabbitMq** (`Seguridad/CredencialesRabbitMqTests`) | §17.2, S6 | — | Con el broker habilitado, sin `RabbitMq:UserName` o `Password` el servicio no arranca |

Fuera de los flujos: `EntornoSmokeTests` (solo `Capa=Integracion`: `GET /api/entregas` de un día sin rutas → 200 con lista vacía) y `ServiceDiscovery/MantenedorDeRegistroTests` (R-1, con un agente de Consul falso: se vuelve a registrar si Consul pierde el registro, no lo hace si sigue vigente y no se rinde tras 30 fallos). Esta última clase lleva `[Trait("Capa", "Integracion")]` y corre también con `--filter Capa=Integracion`.

### 15.5 Contrato — Pact

`tests/Logistica.ContractTests`, con **PactNet 5**; pacts en `tests/Logistica.ContractTests/pacts/` (`<consumidor>-<proveedor>.json`), intercambio con otros repositorios por `scripts/publicar-pacts.ps1`, sin broker.

| Papel | Par | Contraparte | Interacciones | Transporte | Test |
|---|---|---|---|---|---|
| **Consumidor** | #9 | proveedor `ms-produccion-alimentos` | `paquetes.listos`, con opcionales presentes y en `null`; cada mensaje pasa por el handler real | Message pact | `Consumidor/PaquetesListosParaEntregaConsumerTests` |
| **Proveedor** | #10 | consumidor `ms-pacientes` | `entrega.confirmada`, `incidencia_entrega.registrada` | Pact HTTP sobre shim (CT-02), pacto bootstrap (CT-08) | `Proveedor/PacientesContractTests` |
| **Proveedor** | #11 | consumidor `ms-catering` | `incidencia_entrega.registrada` | Pact HTTP sobre shim (CT-02), pacto bootstrap (CT-08) | `Proveedor/CateringContractTests` |

PactNet 5.0.1 no verifica *message pacts* como proveedor ([pact-net#558](https://github.com/pact-foundation/pact-net/issues/558)): el shim de solo test `Testing/PactProviderHost.cs` sirve por HTTP el mensaje que produce el traductor real con las `JsonSerializerOptions` del publicador (`Testing/CapturingIntegrationEventPublisher.cs`); los escenarios de cada interacción están en `Testing/EscenariosProveedor.cs`. Como los consumidores aún no publican su pact, el test lo autora como *bootstrap* y lo verifica.

### 15.6 Cobertura

K4: un test por invariante, uno de contrato por evento, Outbox e Inbox con integración (F4 el inbox; F10 la escritura del outbox y F12 su relay). Umbral: **80 % de líneas** sobre `Logistica.Domain` + `Logistica.Application`, medido con `coverage.runsettings` por `powershell -File scripts/test-cobertura.ps1`, que deja el reporte en `docs/testing/coverage/` (ignorado por git). `coverage.runsettings` emite `cobertura` (reporte local) y `opencover` (lo que lee SonarCloud en el CI, `.github/workflows/ci.yml`).

### 15.7 Riesgo aceptado

| Qué no se prueba | Riesgo aceptado |
|---|---|
| **Concurrencia real sobre I11 e I9** | Ningún test lanza dos transacciones a la vez. I11 lo cubre el índice `UX_rutas_repartidor_activa` e I9 el `xmin` (F13 reproduce el entrelazado de forma determinista) |
| **Broker y Consul reales** | Los cubre la prueba de punta a punta del gateway |
| **El relay contra un RabbitMQ real** | Se prueban la escritura del outbox, el ciclo del relay con publicador falso (F12) y el inbox, no los *publisher confirms* |

---

## 16. Trazabilidad

Del enunciado a la línea de test. Rutas relativas a `src/`.

| RN | Invariante | Método | Archivo | Test |
|---|---|---|---|---|
| RN-13 | **I1** | `RutaEntrega.Crear` | `Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Crear_con_lista_vacia_lanza_I1_RUTA_SIN_PARADAS` |
| RN-27 | **I2** (disponibilidad) | `Repartidor.AsignarRuta` | `Logistica.Domain/Repartidores/Repartidor.cs` | `RepartidorTests.AsignarRuta_sobre_no_disponible_lanza_I2_REPARTIDOR_NO_DISPONIBLE` |
| RN-27 | **I2** (capacidad) | `Repartidor.TieneCapacidadPara` + `CrearRutaCommandHandler` | `Logistica.Domain/Repartidores/Repartidor.cs`, `Logistica.Application/Rutas/CrearRuta/CrearRutaCommandHandler.cs` | `CrearRutaCommandHandlerTests.Handle_repartidor_sin_capacidad_lanza_I2_REPARTIDOR_NO_DISPONIBLE` |
| RN-13, RN-15 | **I3** | `RutaEntrega.Optimizar`, `Iniciar` | `Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Iniciar_sobre_ruta_no_optimizada_lanza_I3_RUTA_NO_OPTIMIZADA` |
| RN-16 | **I4** | `RutaEntrega` + `ParadaEntrega` (ambos niveles) | `Logistica.Domain/Rutas/RutaEntrega.cs`, `ParadaEntrega.cs` | `ParadaEntregaTests.ConfirmarEntrega_sobre_parada_ya_resuelta_lanza_I4_TRANSICION_INVALIDA` |
| RN-16 | **I5** | `ParadaEntrega.ConfirmarEntrega`/`ReportarIncidencia` | `Logistica.Domain/Rutas/ParadaEntrega.cs` | `ParadaEntregaTests.ConfirmarEntrega_con_constancia_pasa_a_ENTREGADO_y_deja_incidencia_nula` |
| RN-16 | **I6**, **I7** | `RutaEntrega.Completar` | `Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Completar_con_paradas_pendientes_lanza_I6_PARADAS_PENDIENTES`; `Completar_con_una_NO_ENTREGADO_da_CON_INCIDENCIAS_I7` |
| RN-13, RN-15 | **I8** | `RutaEntrega.Optimizar` + `ParadaEntrega.AsignarOrden` | `Logistica.Domain/Rutas/RutaEntrega.cs`, `ParadaEntrega.cs` | `RutaEntregaOptimizacionTests.Optimizar_con_tres_paradas_asigna_ordenes_1_a_n_sin_repetir_I8` |
| RN-17 | **I9** | `CrearRutaCommandHandler` + `ReponerPaquetesAlCancelarRutaPolicy` + `PaqueteRecibidoStore.MarcarAsignadosAsync` | `Logistica.Application/Rutas/CrearRuta/`, `Logistica.Application/Rutas/Policies/`, `Logistica.Infrastructure/Persistence/PaqueteRecibidoStore.cs` | `CrearRutaCommandHandlerTests.Handle_paquete_no_esta_POR_ASIGNAR_lanza_I9_PAQUETE_YA_ASIGNADO`; F13 |
| RN-10 | **I10** | `CrearRutaCommandHandler` | `Logistica.Application/Rutas/CrearRuta/CrearRutaCommandHandler.cs` | `CrearRutaCommandHandlerTests.Handle_paquete_con_fecha_distinta_lanza_I10_PAQUETES_FECHA_DISTINTA` |
| RN-27 | **I11** | `TieneRutaActivaAsync` + políticas + índice | `Logistica.Infrastructure/Persistence/Repositories/RepartidorRepository.cs`, `Logistica.Application/Rutas/Policies/LiberarRepartidor*.cs`, `Logistica.Infrastructure/Persistence/Configurations/RutaEntregaConfig.cs` | `CrearRutaCommandHandlerTests.Handle_repartidor_con_ruta_activa_lanza_I11_REPARTIDOR_CON_RUTA_ACTIVA` |
| RN-17, M6 | **I12** | `PaqueteRecibidoStore.UpsertAsync` | `Logistica.Infrastructure/Persistence/PaqueteRecibidoStore.cs` | `ProcesarPaquetesListosCommandHandlerTests.Handle_reprocesar_el_mismo_paqueteId_no_duplica_I12` |
| RN-13 | **I13** | `RutaEntrega.Cancelar` | `Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Cancelar_ruta_ya_CANCELADA_lanza_I13_RUTA_NO_CANCELABLE` |
| RN-16, **RN-23** | **I14** | `PaqueteParaRuta`, `ParadaEntrega`, `RutaEntrega.ReportarIncidencia`, `PublicarIncidenciaEntregaRegistradaHandler` | `Logistica.Domain/Rutas/`, `Logistica.Application/Rutas/IntegrationEventHandlers/` | `RutaEntregaInvariantesTests.ReportarIncidencia_conserva_PacienteId_y_ContratoCateringId_en_el_evento_I14` |
| Cancelación | **I15** | `RutaEntrega.RetirarParadas` + `RetirarEntregasCanceladasCommandHandler` | `Logistica.Domain/Rutas/RutaEntrega.cs`, `Logistica.Application/Rutas/RetirarEntregasCanceladas/` | `RutaEntregaRetiroParadasTests.RetirarParadas_en_ruta_en_camino_lanza_I15_RUTA_NO_PENDIENTE_PARA_RETIRO` |
| **RN-15** | precondición del VO | `DireccionGeo`, `DistanciaHasta` | `Logistica.Domain/Shared/DireccionGeo.cs`, `Coordenadas.cs` | `DireccionGeoTests.Crear_con_coordenadas_nulas_lanza_DIRECCION_COORDENADAS_REQUERIDAS`; `Optimizar_con_paradas_reales_de_Santa_Cruz_produce_el_orden_esperado` |
| **RN-16** | precondición del handler | `ConfirmarEntregaCommandHandler` + `ConstanciaEntrega` | `Logistica.Application/Rutas/ConfirmarEntrega/`, `Logistica.Domain/Shared/ConstanciaEntrega.cs` | `ConfirmarEntregaHandlerTests.Handle_sin_archivo_lanza_EVIDENCIA_ARCHIVO_REQUERIDO` |
| RN-12 | dato replicado | `EtiquetaPaquete` | `Logistica.Application/PaquetesRecibidos/EtiquetaPaquete.cs` | `ProcesarPaquetesListosCommandHandlerTests.Handle_paquete_valido_upsertea_un_PaqueteRecibido_mapeado_correctamente` |
| RN-21 | — | Sin implementación en BC6, a propósito: el día marcado por el paciente se pierde en BC4 | — | — |
| — | M4, M5 | `OutboxIntegrationEventPublisher`, `ProcesadorOutbox`, `ProcesadorMensajeIntegracion` | `Logistica.Infrastructure/Messaging/`, `Logistica.Infrastructure/Outbox/` | F4, F10, F12 |
| — | H3 | `ContextoDeCorrelacion`, `CorrelacionMiddleware` | `Logistica.Infrastructure/Correlacion/`, `Logistica.WebApi/Middleware/CorrelacionMiddleware.cs` | F15, F12 |
| — | H1 (R-1) | `ServiceRegistration`, `MantenedorDeRegistro` | `Logistica.WebApi/ServiceDiscovery/` | `MantenedorDeRegistroTests` |
| — | S4, S5 | `EvidenciasController`, `PostgresEvidenciaStorage`, `AccesoARuta`, `AccesoARutaClaims` | `Logistica.WebApi/Controllers/`, `Logistica.Infrastructure/Storage/`, `Logistica.Application/Abstractions/AccesoARuta.cs` | F6, F14, `AccesoARutaTests` |
| — | S6 | Validación del secreto y de las credenciales de RabbitMQ al arrancar | `Logistica.WebApi/Program.cs` | `SecretoJwtTests`, `CredencialesRabbitMqTests` |
| — | D7, D8 | `Auditoria`, `HoraBolivia` | `Logistica.Infrastructure/Persistence/Auditoria.cs`, `Logistica.Infrastructure/Queries/HoraBolivia.cs` | F8 |

RN-15 y RN-16 no tienen invariante propia porque **están distribuidas**: RN-15 en las `Coordenadas` obligatorias de `DireccionGeo` y en I3/I8; RN-16 en I4, I5, I6, I7 e I14 más la evidencia obligatoria del handler.

---

## 17. Guía de ejecución

Requisitos, `.env`, Docker y demo: [README §10](../README.md#10-cómo-levantarlo). Comandos de desarrollo: [CLAUDE.md §2](../CLAUDE.md#2-comandos).

### 17.1 Requisitos

.NET 10 SDK (`net10.0`, C# 13) y Docker (PostgreSQL 16 local y Testcontainers). RabbitMQ y Consul solo hacen falta para el servicio completo; los tests de integración no los usan.

### 17.2 Configuración

`appsettings.json` más variables de entorno (`:` → `__`, por ejemplo `Jwt__Secret`).

| Clave | Valor por defecto | Uso |
|---|---|---|
| `ConnectionStrings:Postgres` | Ninguno: hay que darla siempre (`ConnectionStrings__Postgres`). El contenedor usa `Host=logistica_db;Port=5432;Database=logistica_db;…` con `LOGISTICA_DB_PASSWORD` | Base del servicio (`DependencyInjection.cs`) |
| `Database:MigrarAlArrancar` | `false` (en `Development` siempre se migra) | Migraciones al arrancar (§14.4) |
| `Jwt:Secret`, `Jwt:Issuer`, `Jwt:Audience` | Secreto: ninguno (uno de desarrollo en `appsettings.Development.json`); `nurtricenter-gateway`, `nurtricenter-api` | S6. En el contenedor: `JWT_SECRET` (obligatorio, R-8), `JWT_ISSUER`, `JWT_AUDIENCE`. Sin `Jwt:Secret` el servicio no arranca (`SecretoJwtTests`) |
| `RabbitMq:HostName`, `Port`, `Exchange`, `Cola` | `localhost`, `5672`, `nurtricenter.events`, `ms-logistica.eventos` | Broker (§21.1) |
| `RabbitMq:UserName`, `Password` | Ninguno en `appsettings.json` ni en `RabbitMqOptions` (`guest`/`guest` solo en `appsettings.Development.json`) | S6: en el contenedor salen de `RABBITMQ_USER`/`RABBITMQ_PASSWORD` del `.env`. Con `RabbitMq:Habilitado=true`, sin ellas el servicio no arranca (`CredencialesRabbitMqTests`) |
| `RabbitMq:Habilitado` | `true` | Los tests lo ponen en `false` |
| `ServiceDiscovery:ServiceDiscoveryAddress`, `Host`, `Port`, `ServiceId` | `http://localhost:8500`, `localhost`, `5060`, `ms-logistica` | Registro en Consul (H1) |
| `ServiceDiscovery:ReRegistroSegundos` | `10` | Cada cuánto `ServiceRegistration` comprueba su registro y lo rehace (R-1, `MantenedorDeRegistro`) |

Variables del `.env` (plantilla `.env.example`): `JWT_SECRET`, `JWT_ISSUER`, `JWT_AUDIENCE`, `RABBITMQ_USER`, `RABBITMQ_PASSWORD`, `LOGISTICA_DB_PASSWORD` (README §10).

### 17.3 Ejecución

| Qué | Cómo |
|---|---|
| Compilar | `dotnet build` (`Logistica.slnx`: 4 proyectos en `src/` y 4 en `tests/`) |
| Local | `ConnectionStrings__Postgres=<cadena> dotnet run --project src/Logistica.WebApi` → `http://localhost:5060/swagger`. Sin RabbitMQ, `/health` responde 503 |
| Contenedor | `docker compose up -d --build`: PostgreSQL (host 5436) y la API (host 5060, `Production`, migraciones al arrancar). Requiere la red `nurtricenter_net` de `ms-api-gateway` |
| Sistema completo | `docker-compose.sistema.yml` del repo `nurtricenter-sistema-mod-6` |
| Migración nueva | `dotnet ef migrations add <Nombre> --project src/Logistica.Infrastructure --startup-project src/Logistica.WebApi` |
| Demostración | Colección `NUR-TRICENTER-Defensa` o `pruebas/flujo-e2e.ps1` de `nurtricenter-sistema-mod-6`, de una pasada y contra base limpia: I11 no distingue un ensayo anterior de la demo |

---

## 18. Decisiones de diseño

Solo decisiones reales, cada una con su alternativa descartada y su coste.

### 18.1 Modelado del dominio

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| `Repartidor` como Aggregate Root propio | Entidad dentro de `RutaEntrega` | Ciclo de vida independiente; como hija, `OnDelete.Cascade` borraría a la persona con su ruta y su historial. Dos raíces no se referencian por objeto: cargar una ruta trackearía otro agregado y lo metería en su transacción sin que nadie lo decida. **Coste:** la ruta no valida sola la disponibilidad; I2 e I11 son de orquestación |
| La ruta referencia al repartidor **por id** | Navegación al objeto | Hace explícito el cruce de agregados en vez de esconderlo. **Coste:** dos consultas en los handlers que necesitan ambos |
| `ParadaEntrega` como entidad hija | Agregado propio | I4 comprueba ruta **y** parada en la misma operación; separarlos cambia una invariante local por consistencia distribuida. **Coste:** no hay repositorio de paradas; todo entra por la ruta |
| `PaqueteParaRuta` como VO de entrada | DTO de Application o cinco parámetros | Convierte I14 en garantía estructural. **Coste:** un tipo más, no persistido |
| `EstadoEntrega` con cuatro valores | Un quinto `INCIDENCIA` | Redundante con el VO y abriría `INCIDENCIA` sin incidencia o `NO_ENTREGADO` con constancia. **Coste:** hay que leer el VO para saber por qué falló |
| Constancia e incidencia como **dos VO opcionales excluyentes** | Un `ResultadoEntrega` con discriminador o herencia | Campos y validaciones distintos (receptor y URL vs. descripción y foto opcional). **Coste:** la exclusión se garantiza en código (I5) y con el `CHECK` (D-08) |
| Enums en `SCREAMING_SNAKE_CASE` | PascalCase + `ToWire`/`FromWire` en cada frontera | Binding multipart, JSON y columna usan el texto del contrato; con PascalCase, `DIRECCION_NO_ENCONTRADA` daría 500. **Coste:** se rompe la convención de C# en cinco enums |
| BC6 **no clasifica** los motivos | Filtrar los imputables antes de publicar | RN-23 es de BC4; filtrar le impediría cambiar su política sin desplegar BC6. **Coste:** BC4 recibe eventos que a veces no usa |
| `PaqueteRecibido` como read model | Agregado propio | El paquete es de BC5: BC6 no declara reglas sobre algo que no gobierna (y nadie «corrige» un paquete desde aquí). **Coste:** vive entre Application e Infrastructure y no emite eventos de dominio; sus cambios sí entran en el `CommitAsync` de cada operación (§14.4) |
| La parada guarda `PacienteNombre` además de `PacienteId` | Pedir el nombre a BC1 | El listado del repartidor necesita un nombre y una llamada síncrona por parada estaría en el camino crítico. **Coste:** dato de presentación duplicado; la correlación es siempre por id |
| La parada guarda su `DireccionGeo` aunque la etiqueta traiga otra | Usar la de la etiqueta | La etiqueta es lo que BC5 imprimió (dato histórico); la de la parada es operativa para rutear. **Coste:** dos copias que hoy coinciden |

### 18.2 El algoritmo de optimización

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| **Vecino más cercano sobre haversine** | **TSP exacto**: Held-Karp (`O(2ⁿ·n²)` en tiempo y `O(2ⁿ·n)` en memoria) o programación lineal entera con solver | Inviable pasadas ~20 paradas en una petición HTTP, y el solver mete una dependencia dentro del dominio. Para 5–20 paradas urbanas la diferencia son minutos, sobre una estimación de 30 km/h planos. **Coste:** la ruta no es óptima y puede dejar un último tramo largo |
| **Vecino más cercano sobre haversine** | **API externa de ruteo** (OSRM, OpenRouteService, Google Directions), con calles reales y tráfico | La que daría mejores rutas. Se descarta por: llamada de red en el camino crítico (proveedor caído, día sin rutear), clave de API que gestionar y facturar, resultado no reproducible que rompe los tests numéricos, y acoplamiento del dominio. **Coste:** se ignoran sentidos de circulación, obras y tráfico |
| Sin fase de mejora local | **2-opt** sobre el resultado | Corregiría la limitación conocida con otro `O(n²)` por iteración y un test numérico mucho más difícil de verificar a mano; el enunciado pide determinar la ruta, no minimizarla. **Coste:** se renuncia a una mejora típica del 5–10 % |
| Optimización **dentro del agregado** | Servicio de dominio o de infraestructura | El orden es estado del agregado: externalizarlo expondría las paradas mutables y rompería I8. Es una función pura sobre datos en memoria, sin red ni repositorios. **Coste:** unas 25 líneas de cálculo geométrico en el agregado |
| El **origen viaja en el comando** | Sede fija en `appsettings.json` | El dominio no va a buscar configuración, y se puede recalcular desde otro punto mientras la ruta siga `PENDIENTE`. **Coste:** el cliente envía la dirección de partida en cada optimización |
| Distancia **sin retorno** al origen | Circuito cerrado | El repartidor termina en la última entrega; el retorno inflaría el tiempo que usa para planificarse. **Coste:** la métrica no es la de un ciclo hamiltoniano ni comparable con un TSP clásico |
| **Guard explícito de I8** | Confiar en el bucle | Sin guard, `1..n` es una propiedad emergente que un refactor rompe en silencio. **Coste:** una comparación de listas |
| `_optimizada` como **shadow property** | Propiedad pública o derivar de `Orden >= 1` | I3 debe sostenerse tras releer desde la base y el cliente no debe poder fijarlo; la derivación solo se usa en el DTO. **Coste:** una columna sin propiedad pública |

### 18.3 Evidencias de entrega — la respuesta a RN-16

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| **Upload de archivo real** | Una URL provista por el cliente o un `bool entregado` | **Decisión central.** El caso dice que «no se tienen constancias de las entregas»: un booleano es la palabra del repartidor contra la del paciente y una URL sin archivo se puede inventar. Solo un archivo que el sistema recibió, guardó y sirve es prueba. **Coste:** almacenar binarios y dos endpoints multipart |
| Binario en PostgreSQL, tabla **`evidencias` (`bytea`)** | Archivo en disco con metadatos, o S3/MinIO | Misma transacción que la constancia: un rechazo no deja nada y nunca hay URL sin evidencia; viaja con los backups y no depende del disco del contenedor; en tabla propia, `paradas_entrega` sigue liviana. **Coste:** la base crece (máximo 5 MB por imagen) y cada lectura pasa por ella |
| Tras el puerto **`IEvidenciaStorage`** | Acceso directo desde los handlers | Cambiar a disco o S3 solo toca la implementación. **Coste:** la implementación no debe guardar: el commit es del `UnitOfWork` |
| URL `/evidencias/{evidenciaId}` con un `Guid` nuevo | Nombre compuesto `{paradaId}-{timestamp}{ext}` | El id es la PK y se valida con `TryParse`; no hay rutas de archivo que sanear. **Coste:** la URL no dice a qué parada pertenece |
| **Obligatoria al confirmar, opcional al reportar** | Igual en ambos | Una constancia sin prueba no resuelve el reclamo; un paciente ausente puede no dejar nada que fotografiar, y exigirlo empujaría a inventar evidencia o a no reportar. **Coste:** dos endpoints casi iguales con reglas distintas |
| Evidencia registrada **antes** de validar, sin guardar | Validar primero y registrar después | La URL hace falta para la constancia; como el storage solo agrega la fila, un rechazo por I4, I5 o I14 no guarda nada. **Coste:** el contenido se lee a memoria antes de saber si la transición vale |
| `GET /api/constancias` correlaciona por **`pacienteId`**, nombre como filtro auxiliar | Buscar solo por nombre | Los nombres fallan en silencio encontrando a otra persona (§9.3). **Coste:** hay que resolver el id antes de la búsqueda formal |

### 18.4 Integración y contratos

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| `pacienteId` en paradas y eventos | Correlacionar por `pacienteNombre` | BC1 y BC4 necesitan una clave estable; un nombre equivocado encuentra a otro (§9.3). **Coste:** un campo solo para correlacionar |
| `contratoCateringId` **obligatorio y sin interpretar** | Resolverlo consultando a BC4 | Con BC4 caído, el repartidor no podría reportar. **Coste:** BC6 arrastra un dato que no usa |
| Idempotencia que **ignora** el duplicado | *Last-write-wins* | Un reenvío devolvería a `POR_ASIGNAR` un paquete asignado y violaría I9 en silencio. **Coste:** una corrección de BC5 sobre un paquete conocido no se aplica |
| Eventos de integración **separados** de los de dominio | Publicar el de dominio | El de dominio cambia con cada refactor; el de integración es contrato con BC1 y BC4 (G2). **Coste:** tres traductores y sus DTO sincronizados con el catálogo |
| Los eventos internos **no se traducen** | Publicarlos «por si acaso» | Convertiría en contrato algo que hoy cambia sin coste. **Coste:** nadie fuera sabe cuándo empezó una ruta |
| El manejador deserializa directo al record del contrato | DTO intermedio | Sin traducción intermedia donde perder un campo. **Coste:** el record queda atado a la forma del mensaje |
| `contrato.cancelado` **se confirma sin efecto** (R-5) | Retirar las paradas del contrato | Catering cancela desde hoy + 2 días y publica las fechas exactas en `calendario.cancelado`; hoy y mañana se entregan igual. El manejador sigue registrado para no mandar el mensaje a la DLQ. **Coste:** BC6 depende de que catering publique las fechas |

### 18.5 Arquitectura y persistencia

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| Liberar repartidor y reponer paquetes en **políticas** | En los handlers de comando | Son consecuencias del hecho; en los handlers se duplicarían entre completar y cancelar y un tercer camino las olvidaría. **Coste:** el efecto de un comando no se lee entero en su handler |
| `RutaCancelada` lleva los paquetes no resueltos | La política recarga la ruta | El hecho lleva lo que sus consecuencias necesitan. **Coste:** payload mayor |
| **Una operación, un `SaveChanges`** (store y storage no guardan) | Que el store guarde por su cuenta | Ruta, repartidor, paquetes, evidencia, outbox e inbox se confirman juntos o no se confirman. **Coste:** un handler que use el store sin `CommitAsync` no persiste nada |
| **Sin `jsonb`** | `OwnsMany(...).ToJson()` | Los campos se consultan sueltos. **Coste:** 21 columnas en `paquetes_recibidos` |
| Índice único filtrado para I11 | Solo `TieneRutaActivaAsync` | Respaldo físico de «máximo un X activo por Y». **Coste:** la colisión llega como violación de unicidad y el middleware reconoce el índice por nombre para responder `I11_REPARTIDOR_CON_RUTA_ACTIVA` |
| `xmin` como token de concurrencia en `paquetes_recibidos` | Bloqueo pesimista al crear la ruta | Cierra la carrera de I9 sin bloquear lecturas. **Coste:** la segunda operación recibe 409 `CONFLICTO_DE_CONCURRENCIA` y debe reintentar |
| Un solo código `I2_REPARTIDOR_NO_DISPONIBLE` para disponibilidad y capacidad | Dos códigos | Una regla operativa, dos caminos; el mensaje los distingue. **Coste:** el código solo no dice cuál fue |
| `Joseco.DDD.Core` 1.0.2 como núcleo DDD | SharedKernel propio | Núcleo común de los servicios .NET del equipo: `Error`, `Entity` e `IUnitOfWork` idénticos. **Coste:** `IRepository<T>` con `GetByIdAsync(Guid id, bool readOnly = false)` sin `CancellationToken`, y `Entity` con `Guid Id` no genérico (ids de agregado computados, §5.3) |
| `CultureInfo.InvariantCulture` como cultura del hilo | La del sistema operativo | La cultura del servidor no debe decidir si el binding de `decimal?` funciona. **Coste:** un formato regional hay que pedirlo explícitamente |
| Mapa HTML servido por la API | Aplicación cliente separada | Material de demostración de RN-15 sin build ni claves. **Coste:** un handler que genera HTML y un CDN externo (D-14) |

### 18.6 Convenciones técnicas que condicionan el código

| Decisión | Qué implica aquí | Dónde |
|---|---|---|
| **MediatR pineado en 12.5.0** | Última versión MIT; 13+ exige licencia. `Joseco.DDD.Core` 1.0.2 depende de `MediatR.Contracts` 2.0.1, de la rama 12 | `Logistica.Application.csproj` |
| **Ningún evento de integración usa `OccuredOn`** | El núcleo lo fija con `DateTime.Now`; las marcas se fijan en UTC | §9.5 |
| **Nunca `Parse`, siempre `TryParse`** | Una conversión fallida lanza `DomainException` con código de catálogo | §13 |
| **`ArgumentException` → 400 `VALOR_INVALIDO`** | Red de seguridad para `Entity(Guid.Empty)`; los ids se generan con `Guid.NewGuid()` en los factories | §11.9 |

---

## 19. Desviaciones conocidas

El código cita algunos identificadores (`// D-09 (§19.2)` y similares); se conservan para que esas citas tengan destino.

### 19.1 a 19.4 Desviaciones D-01 a D-15

| # | Severidad (§) | Tema | Estado |
|---|---|---|---|
| **D-01** | Alta (19.1) | Respaldo físico de I11 | **Corregida.** `UX_rutas_repartidor_activa` (§14.3) |
| **D-02** | Alta (19.1) | Optimizar desde un origen explícito | **Corregida.** `Optimizar(origen)` nunca parte de la primera parada (§12.4) |
| **D-04** | Media (19.2) | Historial filtrable por paciente | **Corregida.** `GetHistorialConstanciasQuery(Desde, Hasta, PacienteId?, PacienteNombre?)` |
| **D-05** | Media (19.4) | `Clonar()` en todos los VO de varios campos que cruzan dueños | **Corregida** (§5.4) |
| **D-06** | Media (19.2) | Índice `(fecha_entrega, estado)` en `paquetes_recibidos` | **Corregida** (§14.3) |
| **D-07** | Media (19.2) | Índice sobre `rutas.fecha` | **Corregida.** `IX_rutas_fecha` |
| **D-08** | Media (19.2) | `CHECK` de I5 en la base | **Corregida.** `CK_paradas_entrega_constancia_incidencia_excluyentes` |
| **D-09** | Media (19.2) | Tipo y tamaño de la evidencia | **Corregida.** `EvidenciaArchivoValidator`: `.jpg`, `.jpeg` o `.png` y máximo 5 MB; el `Content-Type` se deduce de la extensión |
| **D-11** | Baja (19.3) | `Completar()` no comprueba `EN_CAMINO` | **Abierta, aceptada.** Garantía derivada de I4 (§5.6) |
| **D-13** | Baja (19.3) | El historial carga todas las rutas del rango y filtra en memoria, sin paginar | **Abierta.** `GetHistorialConstanciasHandler`; crece sin techo con un año de operación |
| **D-14** | Baja (19.3) | El mapa carga Leaflet 1.9.4 desde `unpkg.com` | **Abierta, aceptada** para demo: sin Internet responde 200 pero no dibuja |

Cerradas y sin citas en el código: DV-1 (reloj de constancia e incidencia: `TimeProvider` y `-04:00`), D-03 (`Cancelar` e I13), D-10 (enums en `SCREAMING_SNAKE_CASE`), D-12 (`MarcarEnCamino()` es `internal`) y D-15 (`EstadoAsignacion` en el read model).

### 19.5 Desviaciones vigentes

| # | Qué dice la regla | Qué hace el código | Acción |
|---|---|---|---|
| **DV-2** | D6: ningún dato faltante se completa con un valor inventado | `paquetes.listos` puede traer las coordenadas del centro de Santa Cruz, la zona `"Sin zona"` y la ciudad fija `"Santa Cruz de la Sierra"` que pone ms-produccion-alimentos (§21.7) | Excepción aceptada a D6 (`REGLAS-MINIMAS.md`): la parada se optimiza con esos datos hasta que BC4 registre los reales |

---

## 20. Fuera de alcance

### 20.1 HU-43 — notificación al paciente

**Fuera del alcance del sistema**: ningún microservicio notifica al paciente, al repartidor ni al administrador. BC6 la deja habilitada:

- `entrega.confirmada` se publica con su contrato definitivo (§9.1), incluida `constancia.coordenadasConfirmacion` presente aunque valga `null`, y BC1 ya lo consume para el historial de entregas (R-4).
- Se escribe en el outbox en la misma transacción que la constancia (M4): no hay entrega grabada sin evento.
- Lleva `pacienteId` (para localizar al destinatario) y `urlEvidencia`. `incidencia_entrega.registrada` habilitaría el caso contrario.

Lo que falta no es un dato ni un evento: es un canal de salida (correo, SMS, push) y su consumidor, una preocupación transversal. El día que exista, BC6 no cambia.

### 20.2 Capacidades técnicas fuera de alcance

- **Emisión de tokens y usuarios:** los emite el gateway (`POST /auth/login`); BC6 solo valida el JWT.
- **CORS:** no configurado; la única entrada pública es el gateway (S1).
- **Frontend:** el mapa es una página servida por la API; no hay app de repartidor ni panel.
- **Concurrencia real en tests** (§15.7).

### 20.3 Capacidades de negocio fuera de alcance

- **Geocodificación:** BC6 exige las coordenadas, no las calcula (§4.1).
- **Clasificación de motivos imputables:** RN-23, BC4 (§12.3).
- **Reprogramación de entregas fallidas:** una incidencia no crea otra parada; BC4 añade un día al calendario, que vuelve como un paquete nuevo con su propio `paqueteId`.
- **Reasignar paradas entre rutas activas:** un paquete vuelve al pool solo si su ruta se cancela entera (I9); mover una parada obligaría a decidir qué pasa con el orden de ambas rutas.
- **Rastreo en tiempo real:** solo se guardan las coordenadas del momento de confirmar, que es lo que RN-16 necesita.
- **Varios vehículos por repartidor o varios repartidores por ruta** (I11).
- **Nómina, turnos, ausencias y flota:** `Repartidor` existe para asignarle rutas (§7.3).
- **Reparto automático de paquetes entre rutas:** lo decide el administrador con `paqueteIds`; BC6 valida I2, I9, I10 e I11 pero no propone.
- **Ventanas horarias:** convertirían el problema en un *Vehicle Routing Problem with Time Windows*, fuera de la heurística de §12.4.
- **Costes de reparto:** no hay datos monetarios; `Money` vive en BC3.

---

## 21. Integración con el sistema

Cómo participa BC6 en el sistema integrado; las reglas M, S y H están en `CLAUDE.md` §5. No hay HTTP entre microservicios (A4).

### 21.1 Topología del broker (M1–M3)

| Pieza | Valor en BC6 |
|---|---|
| Exchange | Topic durable `nurtricenter.events` (`RabbitMq:Exchange`) |
| Cola propia | `ms-logistica.eventos` (`RabbitMq:Cola`), durable, con `x-dead-letter-exchange` = `nurtricenter.events.dlx` |
| DLQ | `ms-logistica.eventos.dlq`, enlazada al DLX |
| Routing keys enlazadas | Una por `IManejadorEventoIntegracion` registrado: `paquetes.listos` (`PaquetesListosManejador`), `contrato.cancelado` (`ContratoCanceladoManejador`, sin efecto), `calendario.cancelado` (`CalendarioCanceladoManejador`) |
| Routing keys publicadas | `ruta.optimizada` (informativo, M8), `entrega.confirmada` (BC1: historial de entregas), `incidencia_entrega.registrada` (BC4, que solo repone con `PAQUETE_DANADO`, y BC1: historial de entregas) |

### 21.2 Publicación: Outbox (M4)

`OutboxIntegrationEventPublisher` agrega la fila a `outbox_messages` dentro de `UnitOfWork.CommitAsync`, antes de `SaveChangesAsync`: misma transacción que el agregado. `OutboxPublisherBackgroundService` (`Infrastructure/Outbox/`) ejecuta cada 3 s un ciclo de `ProcesadorOutbox`, que publica con `RabbitMqPublicador` (detrás de `IPublicadorOutbox`) usando *publisher confirms*: `message_id` es el `Id` de la fila, `correlation_id` es su columna (nula → el `Id`; §21.8) y `procesado_en` marca las publicadas.

- **Una réplica por fila:** en una transacción toma hasta 20 pendientes (`procesado_en` y `fallido_en` nulos) por `ocurrido_en` con `FOR UPDATE SKIP LOCKED` y las marca antes del commit.
- **Broker caído:** si `AsegurarConexion` falla, corta el ciclo sin contar intentos.
- **Fila envenenada:** un fallo con el broker disponible suma un intento (`intentos`, `ultimo_error`) y corta el lote para conservar el orden; al llegar a **10 intentos** (`ProcesadorOutbox.TopeIntentos`) marca `fallido_en`, lo registra como error y sigue con la siguiente. La fila apartada se revisa a mano. Índice `IX_outbox_messages_procesado_en_fallido_en_ocurrido_en`.

### 21.3 Consumo: inbox y DLQ (M3, M5, M6)

- `ConsumidorEventosIntegracion` despacha cada mensaje a `ProcesadorMensajeIntegracion`; sin `message_id`, usa el SHA-256 de la routing key y el cuerpo. Si RabbitMQ se cae, reconecta solo cada 5 s.
- **Inbox atómico (M5):** una transacción ejecuta el manejador con el mismo `DbContext`, agrega la fila de `eventos_procesados` (`RecibidoEn` UTC) y confirma todo junto. Un `message_id` ya registrado se confirma sin efecto (F4).
- **DLQ (M3):** payload que incumple el contrato (`JsonException`, `ArgumentException`, `FormatException` o `DomainException`) o sin manejador ⇒ `AlDeadLetter` ⇒ `BasicReject(requeue: false)`. Error transitorio ⇒ `Reintentar` ⇒ `BasicNack(requeue: true)` la primera vez; si ya era reentrega (`Redelivered`), a la DLQ.
- **Idempotencia propia (M6):** I12 para `paquetes.listos`; las cancelaciones solo retiran lo que sigue pendiente (I15).

### 21.4 Seguridad (S2–S8)

| Regla | Implementación en BC6 |
|---|---|
| JWT (S2, S6) | Validado con `Jwt:Secret`, `Jwt:Issuer` (`nurtricenter-gateway`) y `Jwt:Audience` (`nurtricenter-api`); claim `rol` (`RoleClaimType = "rol"`); varios `rol` ⇒ ninguno (403) |
| Por defecto (S8) | `FallbackPolicy` autenticada; solo `/health` es anónimo |
| Roles (S3) | Tabla de §11 |
| Pertenencia (S4) | `paciente`: claim `paciente_id` en evidencias (§11.7). `repartidor`: claim `repartidor_id` vía `AccesoARuta` para iniciar, confirmar, reportar y leer la ruta, la del día o el mapa (§11). Sin claim o ajeno ⇒ 403 `ACCESO_DENEGADO` |
| Evidencias (S5) | Tabla `evidencias` (`bytea`), misma transacción que la constancia o incidencia, servidas solo autenticadas por `GET /evidencias/{evidenciaId}` con `ETag` y `Cache-Control: private` |

### 21.5 Descubrimiento y salud (H1, H2)

- **Consul (H1, R-1):** `RegisterServiceToServiceDiscovery` añade el `BackgroundService` `ServiceRegistration`, que registra `ms-logistica` (`ServiceDiscovery:ServiceId`) con check HTTP a `/health` (cada 5 s, timeout 3 s, baja tras 1 min crítico). `MantenedorDeRegistro` comprueba el registro cada `ServiceDiscovery:ReRegistroSegundos` (10 s) y lo rehace si Consul lo perdió, sin rendirse si Consul tarda en volver. El gateway lo expone bajo `/logistica/**`.
- **`/health` (H2):** §11.10.
- **Contenedor:** `Dockerfile` y `docker-compose.yml` propios, sin volumen de evidencias.

### 21.6 Reloj y fechas de auditoría (D7, D8)

- `TimeProvider.System` se registra en `DependencyInjection.cs`; los tests usan un reloj fijo (`RelojFijo`).
- Las fechas de auditoría las fija `Auditoria.Aplicar` desde `LogisticaDbContext` y se devuelven en `-04:00` (§14.2.5). `DateTime.UtcNow` solo aparece en metadatos de infraestructura (`ocurrido_en` del outbox, `RecibidoEn` del inbox).
- La `fechaHora` de constancia e incidencia sale del `TimeProvider` del handler y se devuelve en `-04:00` (F8).

### 21.7 Datos de `paquetes.listos` que pone Producción

BC6 **no geocodifica**: `DireccionGeo` exige coordenadas.

- **Dirección:** ms-produccion-alimentos la toma de lo que informa ms-catering (`calendario.creado`, `direccion_entrega.cambiada`).
- **Valores por defecto:** si la dirección no trae coordenadas, Producción envía las del **centro de Santa Cruz (-17.7833, -63.1821)** (`EntregarALogisticaCommandHandler`); si no trae zona, `"Sin zona"`, y la ciudad siempre es `"Santa Cruz de la Sierra"`. La parada queda en el centro hasta que BC4 registre las coordenadas reales (DV-2, §19.5).
- **`contratoCateringId`:** sale de la réplica de Producción (`servicio.contratado`). Si llegara vacío, BC6 lo rechaza con `PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` y el mensaje va a la DLQ.
- En los tests, `PrecondicionHelper.CrearPaqueteAsync` entrega el paquete a `PaquetesListosManejador` con el payload JSON del contrato.

### 21.8 Correlación y logs (H3)

- **Contexto:** `ContextoDeCorrelacion` (`Infrastructure/Correlacion/`) guarda el id en un `AsyncLocal`; `Establecer` restaura el anterior al liberarse. Válido si cumple `^[A-Za-z0-9._-]{1,64}$`; si no, se genera un GUID formato `N` (32 hex). Nunca se rechaza una petición ni un mensaje por esto.
- **HTTP:** `CorrelacionMiddleware` es el primero del pipeline (antes de Swagger y de `ExceptionHandlingMiddleware`): lee `X-Correlation-Id`, lo valida o genera, lo fija y lo devuelve en **toda** respuesta, también 401, 403, 404, 413, 415 y 500 (`Response.OnStarting`).
- **Outbox:** `OutboxIntegrationEventPublisher` guarda `correlation_id = ContextoDeCorrelacion.Actual ?? Nuevo()`; el relay lo publica como propiedad AMQP. BC6 no tiene jobs programados que escriban en el outbox.
- **Consumo:** `ConsumidorEventosIntegracion` pasa el `correlation_id` del mensaje a `ProcesadorMensajeIntegracion`, que lo fija (o el `message_id` efectivo si falta o es inválido) durante inbox + efecto + outbox: los eventos que emite el manejador lo heredan.
- **Logs:** middleware y procesador abren `ILogger.BeginScope` con `CorrelationId`; `Logging:Console:FormatterName=simple` e `IncludeScopes=true` en `appsettings.json` lo imprimen en cada línea, así `docker compose logs | grep <id>` sigue la petición y los mensajes. El relay lo incluye en el log de cada publicación.

### 21.9 Despliegue continuo

- **Disparo:** `release.yml` solo con push a `main`; `ci.yml` solo con pull requests (`opened`, `synchronize`, `reopened`, `review_requested`).
- **Imagen:** se construye en el runner con el `Dockerfile` y se publica en `ghcr.io/<owner>/ms-logistica-entrega` con los tags `latest` y el sha corto. El servidor no compila.
- **Servidor:** `deploy/docker-compose.prod.yml` (API, PostgreSQL, RabbitMQ y Consul propios del stack; solo la API publica el puerto 5060) y `deploy/deploy.sh`, que hace `pull`, `up -d` y espera `/health` (H2) hasta 90 s; si no responde 200 vuelve al tag anterior y falla el job.
- **Secretos:** `SSH_HOST`, `SSH_USER` y `SSH_PRIVATE_KEY` en GitHub; el `.env` de producción vive solo en el servidor (S6). Guía: `docs/ci/GUIA-ACTIVIDAD-3.md`.
