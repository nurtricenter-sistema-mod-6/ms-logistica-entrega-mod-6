# ms-logistica-entrega — Diseño

**BC6 — Logística de entrega** · .NET 10, EF Core 10, MediatR 12.5.0, `Joseco.DDD.Core` 1.0.2, PostgreSQL 16 · puerto host **5060** · Consul `ms-logistica` · gateway `/logistica/**`
**Última verificación contra el código:** 2026-11-19 · **Raíces de agregado:** `RutaEntrega`, `Repartidor` · **Prefijo de invariantes:** `I` · **Base de datos:** `logistica_db` · **Historias:** HU-37 a HU-44

Este documento describe el microservicio **tal como está hoy**: qué modela, qué garantiza, qué expone, cómo persiste, cómo se integra y cómo se prueba. Por encima de este documento rigen las reglas comunes del sistema (resumidas, con sus ids, en [`CLAUDE.md`](../CLAUDE.md)) y el catálogo de eventos del sistema; aquí solo se describe cómo los aplica BC6. Las reglas de negocio (RN-xx) y las historias (HU-xx) son las del caso de estudio NUR-TRICENTER. Este documento recoge también las convenciones técnicas de implementación del servicio: errores y excepciones nativas en §13, persistencia en §14, lectura (CQRS) en §10, serialización de eventos en §9.5 y estrategia de pruebas en §15.

El código es la verdad (G3): donde el código se aparte de lo que aquí se especifica, la desviación queda registrada en **§19**; cada contradicción con otra fuente se registra con la skill `/incoherencia` en `INCOHERENCIAS.md`, en la raíz de este repositorio (se crea con la primera).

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
| [12](#12-flujos-principales) | Flujos principales |
| [13](#13-catálogo-de-errores) | Catálogo de errores y reglas para lanzarlos |
| [14](#14-persistencia) | Persistencia |
| [15](#15-plan-de-pruebas) | Plan de pruebas: unit, integración por flujos, contrato con Pact y cobertura |
| [16](#16-trazabilidad) | Trazabilidad |
| [17](#17-guía-de-ejecución) | Guía de ejecución |
| [18](#18-decisiones-de-diseño) | Decisiones de diseño |
| [19](#19-desviaciones-conocidas) | Desviaciones conocidas |
| [20](#20-fuera-de-alcance) | Fuera de alcance |
| [21](#21-integración-con-el-sistema) | Integración con el sistema (RabbitMQ, Outbox, Inbox, Gateway, Consul, JWT) |

---

## 1. Propósito

BC6 gestiona el **último eslabón de la cadena operativa**. Recibe los paquetes ya preparados y etiquetados por Producción, los agrupa en rutas asignadas a repartidores, calcula el orden del recorrido usando la geolocalización de las direcciones, y registra el **desenlace verificable** de cada entrega.

Es el microservicio que responde a las **dos peticiones explícitas de mejora** del caso de estudio NUR-TRICENTER. El enunciado termina con dos párrafos que son, literalmente, la especificación funcional de este contexto:

> «se plantea agregar la geolocalización a las direcciones y en base a eso, se pueda determinar las rutas de entrega. Asimismo, contar un mecanismo de seguimiento para contar con un respaldo de las entregas, ya que en muchas ocasiones, se han reportado de que el paciente no recibió su alimentación ya que no se tienen constancias de las entregas.»

El resto del microservicio existe para sostener esas dos frases.

| Frase del caso de estudio | Regla | Cómo se resuelve aquí |
|---|---|---|
| «se tiene personal especializado para ello, que recibe un conjunto de paquetes para entregar etiquetados con el nombre del paciente y datos de entrega, junto con un listado donde se listan los paquetes que debe entregar, en base a eso, el encargado realiza su ruta de entrega» | RN-13 | `RutaEntrega` agrupa los paquetes de una fecha para un `Repartidor` y expone el listado ordenado en `GET /api/rutas?repartidorId=&fecha=`, más una vista de mapa en `GET /api/rutas/{id}/mapa`. |
| «agregar la geolocalización a las direcciones y en base a eso, se pueda determinar las rutas de entrega» | RN-15 | Toda `ParadaEntrega` guarda una `DireccionGeo` con `Coordenadas` **obligatorias**; `RutaEntrega.Optimizar(origen)` calcula el orden del recorrido por distancia haversine con la heurística del vecino más cercano (§12.4, §18). |
| «contar un mecanismo de seguimiento para contar con un respaldo de las entregas … no se tienen constancias de las entregas» | RN-16 | Cada parada resuelta guarda una `ConstanciaEntrega` con **archivo real** —foto o firma—, nombre del receptor, fecha-hora y coordenadas de confirmación; o una `IncidenciaEntrega` con motivo tipificado, descripción y foto opcional. `GET /api/constancias` es la respuesta operativa a un reclamo (HU-44). |

### 1.1 Subdominio y su consecuencia de diseño

**Subdominio genérico.** La optimización de rutas y la gestión de repartidores son un problema resuelto por el mercado: existen TMS comerciales y APIs de ruteo que hacen esto mejor que cualquier implementación propia. Nur-Tricenter no compite por tener el mejor algoritmo de rutas; compite por el criterio clínico de BC2.

Esa clasificación tiene tres consecuencias concretas y verificables en el código:

1. **Patrones simples y estandarizados.** Dos agregados, un read model, un algoritmo determinista de 15 líneas dentro del agregado. No hay servicios de dominio, ni factorías, ni specification objects: nada que un reemplazo futuro tuviera que reproducir.
2. **Comunicación exclusivamente por eventos de integración** (A4, el catálogo de eventos del sistema). BC6 no expone su modelo interno a nadie ni consulta el de nadie. Un tercero que reemplazara este microservicio solo tendría que consumir `paquetes.listos`, `contrato.cancelado` y `calendario.cancelado` y publicar `ruta.optimizada`, `entrega.confirmada` e `incidencia_entrega.registrada` con los payloads del catálogo.
3. **Ninguna regla de negocio de otro contexto vive aquí.** BC6 registra el motivo de una incidencia; **no decide** si es imputable a la empresa. Esa clasificación es RN-23 y pertenece a BC4 (§9.3, §18).

Es además el **único contexto que retroalimenta el flujo**: sus incidencias vuelven a BC4 para disparar la reposición de días, rompiendo la linealidad Contrato → Calendario → Producción → Entrega.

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
| **Reglas de negocio participante** | RN-10, RN-12, RN-15, RN-17, RN-21, RN-23 |
| **Eventos consumidos** | `paquetes.listos` (BC5), `contrato.cancelado` (BC3), `calendario.cancelado` (BC4) — §9.2 |
| **Eventos publicados** | `ruta.optimizada`, `entrega.confirmada`, `incidencia_entrega.registrada` — §9.1 |
| **Tablas** | `rutas`, `paradas_entrega`, `repartidores`, `paquetes_recibidos`, `evidencias`, `outbox_messages`, `eventos_procesados` |

### 1.3 Responsabilidades y no-responsabilidades

**Hace:**

- Mantiene el catálogo de repartidores con su vehículo, su capacidad y su **disponibilidad**.
- Recibe de forma idempotente los paquetes anunciados por Producción y controla cuáles siguen sin asignar.
- Retira de sus rutas `PENDIENTE` —y descarta— los paquetes de un contrato o de unas fechas cancelados (I15, §9.2.2).
- Crea rutas, asigna paquetes a repartidores y **calcula el orden del recorrido** por distancia geográfica (RN-13, RN-15).
- Registra constancias de entrega con **evidencia real** y coordenadas de confirmación (RN-16).
- Registra incidencias con motivo tipificado y las propaga a BC1 y BC4 con `pacienteId` y `contratoCateringId` intactos (RN-16, RN-23).
- Expone el estado en vivo de las entregas del día y el historial de constancias para resolver reclamos (HU-42, HU-44).

**No hace:**

- No conoce planes, recetas, contratos, calendarios ni facturas.
- **No geocodifica.** Recibe direcciones con coordenadas ya resueltas por BC4 y las exige; convertir texto en coordenadas es responsabilidad del dueño de la libreta de direcciones (§4, nota de HU-38).
- **No clasifica los motivos de incidencia** como imputables o no imputables. Eso es RN-23 y vive en BC4.
- **No notifica a nadie.** Publica los eventos que harían posible la notificación (HU-43, §20).
- No decide qué se produce, para quién ni en qué cantidad.

---

## 2. Ubicación en el sistema

| Aspecto | Valor |
|---|---|
| Bounded Context | BC6 — Logística de entrega (subdominio genérico) |
| Rol en el mapa de contextos | Cliente de Producción (Customer/Supplier) y de Contratos y Catering para las cancelaciones; publica eventos de notificación (Event Notification) |
| Upstream | BC5 `ms-produccion-alimentos` (`paquetes.listos`), BC3 `ms-contratos-facturacion` (`contrato.cancelado`), BC4 `ms-catering` (`calendario.cancelado`) |
| Downstream | BC4 `ms-catering` (`incidencia_entrega.registrada`, con efecto: reposición RN-23); BC1 `ms-pacientes-evaluacion` (`entrega.confirmada` e `incidencia_entrega.registrada`, con efecto: historial de entregas del paciente, R-4); `ruta.optimizada` sin consumidor con efecto (informativo, M8) |
| Prefijo en el gateway | `/logistica/**` (el gateway quita el prefijo y reenvía) |
| Nombre en Consul | `ms-logistica`, con health check `GET /health` (H1, H2) |
| Puerto | 5060 en el host; 8080 dentro del contenedor |

```mermaid
flowchart LR
    BC3["<b>BC3 · ms-contratos-facturacion</b>"]
    BC4["<b>BC4 · ms-catering</b><br/>calendario y reposición"]
    BC5["<b>BC5 · ms-produccion-alimentos</b><br/>arma y etiqueta los paquetes"]
    BC6["<b>BC6 · ms-logistica-entrega</b><br/>rutas, constancias, incidencias<br/><i>logistica_db · 5060</i>"]
    BC1["<b>BC1 · ms-pacientes-evaluacion</b><br/>historial del paciente"]
    EXT["sin consumidor con efecto<br/><i>informativo, M8</i>"]

    BC5 -->|"paquetes.listos<br/>Customer/Supplier"| BC6
    BC3 -->|"contrato.cancelado"| BC6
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

Los contratos completos de cada evento (campos, tipos, estilo de nombres y consumidores) viven en el catálogo de eventos del sistema: esta sección y §9 dicen solo qué hace BC6 con cada uno.

### 2.1 Dependencias entrantes

| Evento (routing key) | Origen | Patrón DDD | Manejador | Qué produce en BC6 |
|---|---|---|---|---|
| `paquetes.listos` | BC5 — Producción de Alimentos | Customer/Supplier | `PaquetesListosManejador` | Un `PaqueteRecibido` por paquete, en estado `POR_ASIGNAR`, con paciente, dirección geocodificada, etiqueta estructurada, contrato de catering y la fecha del lote (§9.2.1) |
| `contrato.cancelado` | BC3 — Contratos y Facturación | Event Notification | `ContratoCanceladoManejador` | Ninguno: se confirma sin efecto; las fechas llegan en `calendario.cancelado` (R-5, §9.2.2) |
| `calendario.cancelado` | BC4 — Catering | Event Notification | `CalendarioCanceladoManejador` | Ídem, para el paciente y las fechas canceladas (§9.2.2) |

Esa es la **lista completa de entradas** y todas llegan por RabbitMQ (cola `ms-logistica.eventos`, §21): BC6 no expone endpoints de integración ni hace ninguna llamada síncrona a otro microservicio (A4).

### 2.2 Dependencias salientes

| Evento | Routing key | Destino | Patrón DDD | Qué habilita |
|---|---|---|---|---|
| `RutaOptimizadaGenerada` | `ruta.optimizada` | Sin consumidor con efecto | Event Notification | Informativo (M8): que el repartidor reciba su ruta del día por un canal propio en el futuro |
| `EntregaConfirmada` | `entrega.confirmada` | BC1 — Pacientes | Event Notification | BC1 lo guarda en el historial de entregas del paciente, con la constancia (R-4). Es también el evento que habilitaría **HU-43** (§20) |
| `IncidenciaEntregaRegistrada` | `incidencia_entrega.registrada` | BC1 — Pacientes | Event Notification | BC1 lo guarda en el historial de entregas del paciente (R-4); BC4 calcula la reposición |
| `IncidenciaEntregaRegistrada` | `incidencia_entrega.registrada` | **BC4 — Catering** | Event Notification | BC4 evalúa RN-23 y repone un día al final del calendario; según el catálogo, solo con el motivo `PAQUETE_DANADO` |

### 2.3 La cadena del `contratoCateringId` y del `pacienteId`

`contratoCateringId` nace en BC4 como identificador del contrato que originó el calendario. Viaja en `entregas_del_dia.confirmadas` hasta BC5, de ahí en `paquetes.listos` hasta BC6, y BC6 lo devuelve a BC4 dentro de `incidencia_entrega.registrada`. Lo mismo ocurre con `pacienteId`.

**BC6 nunca interpreta ni resuelve ninguno de los dos: solo los transporta.** Es lo que permite a BC4 imputar la incidencia al contrato correcto y a BC1 imputarla al paciente correcto, sin una llamada síncrona y sin correlacionar por nombre. El desarrollo completo de por qué correlacionar por nombre es frágil está en §9.3.

### 2.4 Qué pasa si un vecino o el broker no está disponible

BC6 no llama a ningún otro microservicio en tiempo de ejecución (A4), así que sigue operando con lo que ya recibió:

- **Sin BC5, BC3 o BC4.** No llegan mensajes nuevos; las rutas y las entregas en curso siguen funcionando con el read model local (`paquetes_recibidos`).
- **Sin consumidores de BC1 o BC4.** Los eventos se escriben en `outbox_messages` dentro de la misma transacción que el agregado y quedan pendientes (`procesado_en` nulo) hasta que el broker los acepte.
- **Sin broker.** `OutboxPublisherBackgroundService` reintenta cada 3 s conservando el orden, sin contar intentos de ninguna fila (§21.2), y `ConsumidorEventosIntegracion` reconecta cada 5 s. `GET /health` responde 503 con `broker` en `NO_DISPONIBLE` (H2), que es lo que ve Consul.
- **En los tests** el broker se desactiva (`RabbitMq:Habilitado=false`) y el publicador se sustituye por uno que captura los eventos (§15.4).

La idempotencia de I12 y el inbox (M5) son lo que hace segura la entrega *at-least-once* de RabbitMQ.

---

## 3. Lenguaje ubicuo

El dominio se escribe **en español**, con estos nombres exactos en clases, métodos, propiedades, eventos, códigos de error y nombres de test. No se traducen ni se abrevian (regla K1).

### 3.1 Términos del caso de estudio

| Término | Definición |
|---|---|
| **Repartidor** | Personal especializado encargado de transportar y entregar los paquetes a los pacientes. Tiene un vehículo con capacidad limitada y un estado de disponibilidad. |
| **Ruta de Entrega** | Secuencia optimizada de paradas que el repartidor sigue para entregar sus paquetes del día. |
| **Optimización de Ruta** | Cálculo de la secuencia de paradas que minimiza distancia y tiempo de recorrido (vecino más cercano sobre distancia haversine). |
| **Geolocalización** | Coordenadas asociadas a una dirección de entrega, insumo de la optimización (RN-15). |
| **Listado de Entrega** | Detalle de los paquetes asignados al repartidor con los datos de cada destinatario. |
| **Constancia de Entrega** | Registro que evidencia que el paquete fue recibido: tipo (foto/firma), evidencia, receptor, fecha/hora y coordenadas de confirmación (RN-16). |
| **Incidencia de Entrega** | Reporte de una entrega no efectuada, con un motivo — algunos imputables a la empresa (reponen día, RN-23), otros no (RN-21). |
| **Parada** | Unidad de la ruta correspondiente a un paquete/paciente concreto. |
| **Estado de Entrega** | Situación de una parada: pendiente, entregada o con incidencia. |

### 3.2 Términos internos, solo de este microservicio

| Término | Definición |
|---|---|
| **Vehículo** | Medio de transporte del repartidor, con capacidad finita de paquetes (`Vehiculo.CapacidadPaquetes`). **Existe por RN-27**, la regla derivada que acota la asignación: «el repartidor recibe un conjunto de paquetes» (RN-13) y ese conjunto no puede ser infinito. No se gestiona como flota (§20). |
| **Disponibilidad** | Condición del repartidor de no estar comprometido con ninguna ruta activa. Se consume al asignarle una ruta y se recupera al completarla o cancelarla. |
| **Paquete Recibido** | Registro local de un paquete anunciado por Producción, a la espera de ser asignado a una ruta. Es un **read model**, no un agregado (§5.2, §9.4). |
| **Estado de Asignación** | Situación logística de un paquete recibido: `POR_ASIGNAR` o `ASIGNADO`. Es local a BC6 y **no viaja en ningún contrato**. |
| **Origen del recorrido** | `DireccionGeo` desde la que parte el cálculo de la ruta —la sede o el depósito—. Viaja como parámetro del comando de optimización, no como configuración (§12.4, §18). |
| **Evidencia** | El archivo binario real —imagen de la foto o de la firma— que respalda una constancia o una incidencia. Se almacena en PostgreSQL, en la tabla `evidencias` (`bytea`), y se sirve por URL autorizada; el dominio solo conoce esa URL (§9.1, §14.2.6, §18). |
| **Paquete para Ruta** | Value Object de entrada al agregado (`PaqueteParaRuta`): el tipo del dominio, completo y validado, con el que `RutaEntrega.Crear` recibe cada paquete. Después de crear la ruta no queda rastro de él. |
| **Parada Resuelta** | Parada que ya llegó a un estado terminal: `ENTREGADO` con constancia, o `NO_ENTREGADO` con incidencia. Lo determina `ParadaEntrega.EstaResuelta()`. |

### 3.3 Términos que se confunden entre sí

**`ConstanciaEntrega` vs. `Evidencia`.** La constancia es el **Value Object** con los metadatos verificables: tipo, URL, receptor, fecha-hora y coordenadas. La evidencia es el **archivo binario**. Las dos viven en PostgreSQL, pero en lugares distintos: la constancia en las columnas de `paradas_entrega`; la evidencia, en su propia tabla `evidencias` (§14.2.6), a la que la constancia apunta solo por URL. Confundirlas lleva al error de meter la imagen dentro del agregado, que arrastraría megabytes en cada carga de una ruta.

**`Estado` de la ruta vs. `Estado` de la parada.** Son dos enumeraciones distintas con un valor de nombre idéntico. `EstadoRuta.EN_CAMINO` significa que el repartidor salió; `EstadoEntrega.EN_CAMINO` significa que esa parada concreta aún no se resolvió dentro de una ruta ya iniciada. Ambas se persisten como texto en columnas llamadas `estado`, en tablas distintas.

**`PaqueteRecibido` vs. `PaqueteParaRuta` vs. `ParadaEntrega`.** Son tres representaciones del mismo paquete en tres momentos: el read model alimentado por BC5, el VO de entrada al agregado, y la entidad hija dentro de la ruta. Solo la tercera tiene ciclo de vida propio dentro de BC6.

**`ContratoId` (tipo) vs. `contratoCateringId` (campo).** El tipo del dominio se llama `ContratoId`; el campo se llama siempre `ContratoCateringId` en la entidad y `contratoCateringId` en el cable, tal como fija el catálogo de eventos. El nombre del tipo es genérico porque BC6 no tiene otro tipo de contrato con el que confundirlo.

**«Optimizar» no es «geocodificar».** HU-38 se enuncia como «geolocalizar automáticamente cada dirección de entrega para poder calcular rutas optimizadas». La primera mitad ocurre en BC4; BC6 implementa la segunda. Ver la nota de §4.

---

## 4. Historias de usuario

Cobertura de este servicio: **HU-37 a HU-44**. Los códigos no se renumeran, no se reutilizan y no se inventan.

| HU | Historia | Tipo | Realización | Estado |
|---|---|---|---|---|
| **HU-37** | Como administrador, quiero asignar lotes de paquetes a repartidores para que conozcan su ruta del día. | Command | `CrearRutaCommand` → `POST /api/rutas` | Implementada |
| **HU-38** | Como sistema, quiero geolocalizar automáticamente cada dirección de entrega para poder calcular rutas optimizadas. | Command | `OptimizarRutaCommand` → `POST /api/rutas/{id}/optimizar` | Implementada (segunda mitad — ver nota) |
| **HU-39** | Como repartidor, quiero recibir mi listado de entregas del día con ruta optimizada para organizar mi recorrido. | Query + Command | `GetRutaDelDiaQuery` → `GET /api/rutas?repartidorId=&fecha=`; `GetMapaRutaQuery` → `GET /api/rutas/{id}/mapa`; `IniciarRutaCommand` → `POST /api/rutas/{id}/iniciar` | Implementada |
| **HU-40** | Como repartidor, quiero registrar la entrega de cada paquete (foto o firma) como constancia de que fue recibido. | Command | `ConfirmarEntregaCommand` (multipart) → `POST /api/rutas/{rutaId}/paradas/{paradaId}/confirmar` | Implementada |
| **HU-41** | Como repartidor, quiero reportar una incidencia cuando no pueda entregar un paquete para que el sistema lo notifique. | Command | `ReportarIncidenciaCommand` (multipart) → `POST /api/rutas/{rutaId}/paradas/{paradaId}/incidencia` | Implementada |
| **HU-42** | Como administrador, quiero consultar el estado en tiempo real de todas las entregas del día para monitorear el servicio. | Query | `GetEstadoEntregasQuery` → `GET /api/entregas?fecha=` | Implementada |
| **HU-43** ⚠ | Como paciente, quiero recibir una notificación cuando mi paquete ha sido entregado para confirmar su recepción. | Evento publicado | `EntregaConfirmada` (`entrega.confirmada`, catálogo §5) | **Fuera de alcance** |
| **HU-44** | Como administrador, quiero consultar el historial de constancias de entregas para resolver reclamos de pacientes. | Query | `GetHistorialConstanciasQuery` → `GET /api/constancias` | Implementada |

### 4.1 HU-38 y el alcance real de la geolocalización

La **geocodificación** —convertir un texto de dirección en un par de coordenadas— ocurre en **BC4**, dueño de la `LibretaDirecciones` (RN-15 lo asigna a BC4 como responsable y a BC6 como participante). BC6 recibe las coordenadas ya resueltas dentro de `DireccionGeo` y las declara **obligatorias**: una dirección sin coordenadas es rechazada por el Value Object con `DIRECCION_COORDENADAS_REQUERIDAS` antes de tocar el modelo.

Lo que BC6 aporta a HU-38 es la segunda mitad de la historia, «para poder calcular rutas optimizadas», que es el algoritmo de §12.4. La historia se declara **implementada en BC6** porque el entregable verificable de la historia —una ruta cuyo orden depende de la geografía— está aquí; la mitad que falta no está sin hacer, está en otro microservicio.

### 4.2 HU-43 está fuera de alcance, y aun así se documenta

El caso de estudio no pide notificaciones y **ningún microservicio notifica hoy** al paciente, al repartidor ni al administrador. El paciente sí puede consultar la constancia de cada entrega en BC1 (`GET /api/pacientes/{id}/entregas`, R-4), pero eso es una consulta, no una notificación. HU-43 se documenta aquí porque BC6 es el microservicio que la habilita, y la forma en que la habilita es concreta y verificable:

`EntregaConfirmada` **ya se publica con su contrato definitivo** —el del catálogo de eventos, campo por campo, incluido `constancia.coordenadasConfirmacion` como campo presente aunque su valor sea opcional—. Un consumidor de notificaciones que se añadiera mañana no necesitaría ningún cambio en BC6: se suscribiría al evento tal como hoy se publica. Lo mismo vale para `IncidenciaEntregaRegistrada`, que habilitaría la notificación del caso contrario.

Lo que falta para HU-43 no es un dato ni un evento: es un canal de salida —correo, SMS, push— y el consumidor que lo use. Eso es una preocupación transversal, no un bounded context de dominio (§20).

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

    class Vehiculo {
        <<Value Object>>
        +string Tipo
        +string Placa
        +int CapacidadPaquetes
    }

    class DireccionGeo {
        <<Value Object>>
        +string Calle
        +string Zona
        +string Ciudad
        +string Referencia
        +Coordenadas Coordenadas
        +DistanciaHasta(otra) decimal
        +Clonar() DireccionGeo
    }

    class Coordenadas {
        <<Value Object>>
        +decimal Latitud
        +decimal Longitud
    }

    class ConstanciaEntrega {
        <<Value Object>>
        +DateTime FechaHora
        +TipoConstancia Tipo
        +string UrlEvidencia
        +string ReceptorNombre
        +Coordenadas CoordenadasConfirmacion
        +Clonar() ConstanciaEntrega
    }

    class IncidenciaEntrega {
        <<Value Object>>
        +DateTime FechaHora
        +MotivoIncidencia Motivo
        +string Descripcion
        +string UrlFoto
        +Clonar() IncidenciaEntrega
    }

    class PaqueteParaRuta {
        <<Value Object>>
        +PaqueteId PaqueteId
        +PacienteId PacienteId
        +string PacienteNombre
        +DireccionGeo DireccionEntrega
        +ContratoId ContratoCateringId
    }

    class EstadoRuta {
        <<Enumeration>>
        PENDIENTE
        EN_CAMINO
        COMPLETADA
        CON_INCIDENCIAS
        CANCELADA
    }

    class EstadoEntrega {
        <<Enumeration>>
        PENDIENTE
        EN_CAMINO
        ENTREGADO
        NO_ENTREGADO
    }

    class TipoConstancia {
        <<Enumeration>>
        FOTO
        FIRMA
    }

    class MotivoIncidencia {
        <<Enumeration>>
        PACIENTE_AUSENTE
        DIRECCION_NO_ENCONTRADA
        PAQUETE_DANADO
        RECHAZADO_POR_PACIENTE
        OTRO
    }

    class RutaOptimizadaGenerada {
        <<Domain Event>>
        +RutaId RutaId
        +RepartidorId RepartidorId
        +DateOnly Fecha
        +IReadOnlyCollection~ParadaOrdenada~ ParadasOrdenadas
    }

    class EntregaConfirmada {
        <<Domain Event>>
        +RutaId RutaId
        +ParadaId ParadaId
        +PaqueteId PaqueteId
        +PacienteId PacienteId
        +string PacienteNombre
        +ConstanciaEntrega Constancia
    }

    class IncidenciaEntregaRegistrada {
        <<Domain Event>>
        +RutaId RutaId
        +ParadaId ParadaId
        +PaqueteId PaqueteId
        +PacienteId PacienteId
        +string PacienteNombre
        +ContratoId ContratoCateringId
        +IncidenciaEntrega Incidencia
    }

    RutaEntrega "1" *-- "1..*" ParadaEntrega : contiene
    RutaEntrega "0..*" ..> "1" Repartidor : referencia por RepartidorId
    RutaEntrega "1" ..> "1" EstadoRuta : tiene
    RutaEntrega "1" ..> "1..*" PaqueteParaRuta : recibe en Crear
    RutaEntrega "1" ..> "0..*" RutaOptimizadaGenerada : emite
    RutaEntrega "1" ..> "0..*" EntregaConfirmada : emite
    RutaEntrega "1" ..> "0..*" IncidenciaEntregaRegistrada : emite
    ParadaEntrega "1" *-- "1" DireccionGeo : entrega en
    ParadaEntrega "1" *-- "0..1" ConstanciaEntrega : resuelta con
    ParadaEntrega "1" *-- "0..1" IncidenciaEntrega : fallida con
    ParadaEntrega "1" ..> "1" EstadoEntrega : tiene
    PaqueteParaRuta "1" *-- "1" DireccionGeo : lleva
    DireccionGeo "1" *-- "1" Coordenadas : ubicada en
    ConstanciaEntrega "1" *-- "0..1" Coordenadas : confirmada en
    ConstanciaEntrega "1" ..> "1" TipoConstancia : tipificada por
    IncidenciaEntrega "1" ..> "1" MotivoIncidencia : motivada por
    Repartidor "1" *-- "1" Vehiculo : conduce
```

Tres lecturas que el diagrama hace explícitas y que se defienden abajo:

- `ParadaEntrega` es **composición** (`*--`) dentro de `RutaEntrega` con cardinalidad `1..*`: no existe fuera de su ruta y una ruta nunca tiene cero paradas (I1).
- `RutaEntrega` **no contiene** a `Repartidor`: la flecha es de dependencia (`..>`), por identificador (§5.2).
- `ConstanciaEntrega` e `IncidenciaEntrega` son composición con cardinalidad **`0..1`** cada una, y la exclusión mutua entre ambas —que el diagrama no puede dibujar— es I5, garantizada por el código de la entidad (§5.6).
- Los mutadores de `ParadaEntrega` (`~`) son `internal`: toda operación sobre una parada entra por la ruta.

### 5.2 Límites de los agregados

#### `RutaEntrega` — la raíz principal

`RutaEntrega` es raíz porque es **la unidad de consistencia transaccional de la operación de entrega**: el orden de las paradas, el estado del recorrido y el desenlace de cada punto tienen que cambiar juntos o no cambiar. Dentro de sus límites quedan:

| Dentro | Por qué |
|---|---|
| `ParadaEntrega` (colección `_paradas`) | Una parada no existe fuera de su ruta. Su clave foránea es la ruta, su ciclo de vida es el de la ruta (`OnDelete.Cascade`) y sus reglas de transición dependen del estado de ambas (I4). |
| `DireccionGeo` + `Coordenadas` de cada parada | Value Objects sin identidad, copiados al crear la parada. |
| `ConstanciaEntrega` / `IncidenciaEntrega` | Value Objects opcionales que registran el desenlace. Solo tienen sentido dentro de la parada que resuelven. |
| `DistanciaTotalKm`, `TiempoEstimadoMin`, `_optimizada` | Resultados del cálculo de `Optimizar`, que es estado de la ruta, no de ninguna parada individual. |

**Toda operación sobre una parada entra por la ruta**, nunca directamente sobre la parada, porque las reglas dependen de los dos niveles: la ruta valida su propio estado (`EN_CAMINO`) y luego delega en la parada, que valida el suyo (no resuelta). Un `ParadaEntregaRepository` no existe y no debe existir.

#### `Repartidor` — la segunda raíz

`Repartidor` es raíz porque su **ciclo de vida es independiente de cualquier ruta**: existe antes de tener rutas, sobrevive a todas ellas y sobrevive a la cancelación de todas ellas. Dentro de sus límites solo queda su `Vehiculo`, un Value Object que aporta la capacidad.

Su única pieza de estado mutable es `Disponible`, que modela una realidad física: una persona con un vehículo cargado no puede estar en dos rutas a la vez. Se consume con `AsignarRuta()`, que lanza `I2_REPARTIDOR_NO_DISPONIBLE` si ya estaba tomado, y se recupera con `Liberar()`, que es **idempotente** —liberar a alguien ya disponible no lanza—.

> **De dónde sale `Vehiculo`.** El enunciado no menciona vehículos, así que la capacidad no puede colgar de RN-13, que solo dice que el repartidor «recibe un conjunto de paquetes». Cuelga de **RN-27**, regla **derivada** propia de este servicio, que no figura en el caso de estudio: el equipo tuvo que decidir algo que el enunciado dejaba abierto. Su alcance es deliberadamente mínimo — acotar la asignación, nada más: nómina, turnos, mantenimiento y gestión de flota siguen fuera de alcance (§20). En la defensa, la respuesta a «¿dónde dice el cliente que un repartidor tiene capacidad?» es «no lo dice; es RN-27, y está marcada como derivada».

`EstaDisponible()` y `TieneCapacidadPara(n)` responden preguntas distintas y por eso son métodos distintos: el primero es un estado, el segundo una comparación pura contra `Vehiculo.CapacidadPaquetes` que no muta nada y puede consultarse desde Application antes de decidir.

#### Por qué `RutaEntrega` y `Repartidor` **no** son un solo agregado

Es la pregunta obvia: una ruta siempre tiene exactamente un repartidor, un repartidor tiene como máximo una ruta activa (I11), y las dos cosas se modifican juntas al crear la ruta. Parecen un agregado. No lo son, por tres razones en orden de peso:

1. **Regla de agregados.** Dos raíces distintas no se referencian por objeto. Si la ruta contuviera al repartidor, cargar una ruta cargaría y trackearía otro agregado completo, y una modificación del repartidor entraría en la misma transacción que la ruta sin que nadie lo hubiera decidido.
2. **Consistencia transaccional.** El límite del agregado es el límite de la transacción. La disponibilidad se coordina desde Application (I2, I11) y desde políticas (§8.2) precisamente **porque cruza agregados**; embeber el repartidor escondería ese cruce en vez de hacerlo explícito y auditable.
3. **Ciclos de vida distintos.** Un repartidor sobrevive a sus rutas. Si fuera una entidad hija, `OnDelete.Cascade` significaría que borrar una ruta borra a la persona, y su historial —cuántas rutas hizo, cuántas incidencias tuvo— desaparecería con la ruta más vieja.

El precio de la separación es que **la ruta no puede validar por sí sola «el repartidor está disponible»**. Ese precio se paga documentando I2 e I11 como invariantes de orquestación (§6.2), probándolas en Application (§15.2) y respaldando I11 con un índice único filtrado en base de datos (§14.3).

#### Por qué `ParadaEntrega` **no** es un agregado propio

También parece uno: tiene identidad (`ParadaId`), estado propio, transiciones propias y un evento por cada transición. Pero I4 exige comprobar el estado de la ruta **y** el de la parada en la misma operación. Separarlos obligaría a coordinar dos agregados en cada entrega —cargar la ruta para leer su estado, cargar la parada para mutarla, y garantizar que nada cambió entre medias—, sustituyendo una invariante local por un problema de consistencia distribuida dentro del mismo microservicio.

### 5.3 IDs tipados

Seis identificadores tipados, todos con la misma forma: `sealed record` con una propiedad `Guid Value`, constructor privado, `New()` y `From(Guid)` con validación centralizada en `TypedIdValidator.Validar`, que rechaza `Guid.Empty` con `ID_INVALIDO` y el nombre del campo (D2.1).

| ID tipado | Envuelve | Dónde aparece | Origen del valor |
|---|---|---|---|
| `RutaId` | `Guid` | `RutaEntrega.RutaId` (computado), eventos | Generado por BC6 en `Crear` |
| `ParadaId` | `Guid` | `ParadaEntrega.ParadaId` (computado), eventos, nombre del archivo de evidencia | Generado por BC6 en el constructor de la parada |
| `RepartidorId` | `Guid` | `RutaEntrega.RepartidorId`, `Repartidor.RepartidorId` (computado) | Generado por BC6 al registrar el repartidor |
| `PaqueteId` | `Guid` | `ParadaEntrega.PaqueteId`, `PaqueteParaRuta` | **Externo**: viene de BC5, es el identificador de tracking de RN-17 |
| `PacienteId` | `Guid` | `ParadaEntrega.PacienteId`, `PaqueteParaRuta` | **Externo**: nace en BC1, viaja por toda la cadena |
| `ContratoId` | `Guid` | `ParadaEntrega.ContratoCateringId`, `PaqueteParaRuta` | **Externo**: nace en BC3/BC4, se transporta sin interpretar |

**Son `sealed record` de referencia, no `record struct`.** La consecuencia es que un id no inicializado es `null` y no `default`, y por eso `PaqueteParaRuta` puede comprobar `paqueteId is null` como validación real. Con un `record struct` esa comprobación sería imposible y habría que comparar contra `Guid.Empty` en cada uso.

**Los IDs de agregado y de entidad son propiedades computadas, no columnas.** `RutaEntrega.RutaId => RutaId.From(Id)`, `ParadaEntrega.ParadaId => ParadaId.From(Id)` y `Repartidor.RepartidorId => RepartidorId.From(Id)` se derivan de la clave primaria `Guid Id` heredada de `Entity`. La razón es de materialización: EF Core reconstruye las entidades persistidas con el constructor privado sin parámetros, que nunca ejecutaría una asignación, y un campo almacenado quedaría nulo al releer desde la base.

**Los IDs que llegan de fuera sí son columnas propias**, mapeadas con `HasConversion(id => id.Value, value => TipoId.From(value))`: `PaqueteId`, `PacienteId`, `ContratoId` en `ParadaEntrega`, y `RepartidorId` en `RutaEntrega`.

**Regla de consulta obligatoria (§14.4).** En cualquier LINQ traducido a SQL se compara **el id tipado completo contra otro id tipado completo**, nunca `entidad.Id.Value == guidSuelto`. El `ValueConverter` está registrado sobre el tipo, no sobre el acceso a `.Value` después de la conversión, y la forma incorrecta lanza `InvalidOperationException` en tiempo de ejecución sin fallar al compilar ni en tests con repositorios *fake*. En BC6 la regla se aplica en dos sitios y ambos son código real:

```csharp
// RepartidorRepository.TieneRutaActivaAsync — correcto
.AnyAsync(r => r.RepartidorId == repartidorId && (r.Estado == EstadoRuta.PENDIENTE || r.Estado == EstadoRuta.EN_CAMINO), ct)

// GetRutaDelDiaHandler — se tipa el guid ANTES de entrar al Where
var repartidorId = RepartidorId.From(request.RepartidorId);
.FirstOrDefaultAsync(r => r.RepartidorId == repartidorId && r.Fecha == request.Fecha, ct)
```

**La misma trampa dentro de un `Select` con `EF.Property<T>`.** Cuando se navega una clave foránea sombra cuyo tipo CLR real es un id tipado —porque hereda el `ValueConverter` de la clave primaria a la que apunta—, `EF.Property<Guid>(p, "RutaId")` falla en tiempo de ejecución contra PostgreSQL con «no coercion operator». La forma correcta es `EF.Property<RutaId?>(p, "RutaId")` y desenvolver `.Value` **en memoria, después de `ToListAsync()`**. En BC6 la FK sombra `RutaId` de `paradas_entrega` se declara explícitamente como `Property<Guid>("RutaId")` porque la clave primaria de `rutas` es un `Guid` sin convertir, de modo que la trampa no se dispara hoy; la regla se documenta igualmente porque cualquier cambio que tipe la PK de `rutas` la activaría en silencio.

### 5.4 Value Objects

| VO | Campos | Qué valida | Error | Mapeo |
|---|---|---|---|---|
| `RutaId`, `ParadaId`, `RepartidorId`, `PaqueteId`, `PacienteId`, `ContratoId` | `Guid Value` | `From(guid)` rechaza `Guid.Empty`; `New()` genera uno válido | `ID_INVALIDO` | `ValueConverter` a una columna `uuid` |
| `Coordenadas` | `Latitud`, `Longitud` (`decimal`) | Latitud en `[-90, 90]`; longitud en `[-180, 180]` | `COORDENADAS_LATITUD_INVALIDA`, `COORDENADAS_LONGITUD_INVALIDA` | `OwnsOne` anidado dentro de `DireccionGeo` y de `ConstanciaEntrega` |
| `DireccionGeo` | `Calle`, `Zona`, `Ciudad`, `Referencia?`, `Coordenadas` | Calle, zona y ciudad no vacías; coordenadas no nulas (RN-15) | `DIRECCION_CALLE_REQUERIDA`, `DIRECCION_ZONA_REQUERIDA`, `DIRECCION_CIUDAD_REQUERIDA`, `DIRECCION_COORDENADAS_REQUERIDAS` | `OwnsOne`, 4 columnas + `OwnsOne(Coordenadas)` |
| `Vehiculo` | `Tipo`, `Placa`, `CapacidadPaquetes` | Tipo y placa no vacíos; capacidad `> 0` | `VEHICULO_TIPO_REQUERIDO`, `VEHICULO_PLACA_REQUERIDA`, `VEHICULO_CAPACIDAD_INVALIDA` | `OwnsOne`, 3 columnas |
| `ConstanciaEntrega` | `FechaHora`, `Tipo` (`TipoConstancia`), `UrlEvidencia`, `ReceptorNombre`, `CoordenadasConfirmacion?` | URL de evidencia y nombre del receptor no vacíos; coordenadas opcionales | `CONSTANCIA_URL_REQUERIDA`, `CONSTANCIA_RECEPTOR_REQUERIDO` | **`OwnsOne` opcional (0..1)**, 4 columnas + `OwnsOne` anidado opcional |
| `IncidenciaEntrega` | `FechaHora`, `Motivo` (`MotivoIncidencia`), `Descripcion`, `UrlFoto?` | Descripción no vacía; foto opcional | `INCIDENCIA_DESCRIPCION_REQUERIDA` | **`OwnsOne` opcional (0..1)**, 4 columnas |
| `PaqueteParaRuta` | `PaqueteId`, `PacienteId`, `PacienteNombre`, `DireccionEntrega`, `ContratoCateringId` | Los cinco obligatorios, ninguno nulo ni vacío | `PAQUETE_RUTA_*_REQUERIDO` | **No se persiste**: vive solo durante `Crear` |
| `EtiquetaPaquete` | `PaqueteId`, `NombrePaciente`, `NroIdentificacion`, `DireccionEntrega`, `Fecha`, `CodigoQR?` | Ninguna: es dato replicado de BC5, no del dominio | — | `OwnsOne` del read model, con `OwnsOne` anidado a dos niveles |

Todos son `sealed record` con setters privados y un constructor privado sin parámetros para que EF Core pueda materializarlos.

#### Los dos VO opcionales dentro de `ParadaEntrega`

`ConstanciaEntrega` e `IncidenciaEntrega` son el corazón de RN-16 y la pieza de modelado que más se discute. Ambos son **`0..1` dentro de la misma entidad y mutuamente excluyentes**: una parada resuelta tiene exactamente uno de los dos, nunca ninguno y nunca los dos.

La exclusión no se expresa en el tipo —C# no tiene uniones etiquetadas— sino en el comportamiento de la entidad, y por eso está codificada en las dos únicas operaciones que pueden crearlos:

```csharp
public void ConfirmarEntrega(ConstanciaEntrega constancia)
{
    if (EstaResuelta()) throw new DomainException(ParadaEntregaErrors.TransicionInvalida());   // I4
    if (constancia is null) throw new DomainException(ParadaEntregaErrors.ConstanciaRequerida()); // I5
    Estado = EstadoEntrega.ENTREGADO;
    Constancia = constancia;
    Incidencia = null;          // <-- la mitad que hace de I5 una garantía, no una convención
}
```

`ReportarIncidencia` es simétrico: asigna `Incidencia` y **anula `Constancia`**. Cada transición asigna un VO y anula el otro en la misma operación, de modo que ninguna secuencia de llamadas puede dejar los dos poblados. El guard `EstaResuelta()` cierra la otra mitad: una parada resuelta no admite una segunda resolución, así que la anulación nunca llega a destruir evidencia real.

**Su mapeo en EF Core (§14.4).** Son owned types opcionales y **no necesitan configuración especial**: se declaran con `OwnsOne` y se les dan nombres de columna explícitos. EF Core trata una fila con **todas** las columnas del owned type en `null` como «sin instancia», que es exactamente el caso de una parada aún no resuelta. La consecuencia práctica es que las diez columnas de constancia e incidencia en `paradas_entrega` son **nullable**, y que una parada `PENDIENTE` es una fila con esas diez columnas vacías.

Hay un segundo nivel de opcionalidad dentro del primero: `ConstanciaEntrega.CoordenadasConfirmacion` es un `OwnsOne` opcional **dentro de** un `OwnsOne` opcional. Una entrega confirmada sin coordenadas —el repartidor no otorgó permiso de ubicación, o el GPS no fijó posición— es una fila con `constancia_tipo`, `constancia_url_evidencia`, `constancia_receptor_nombre` y `constancia_fecha_hora` pobladas y `constancia_confirmacion_latitud`/`_longitud` en `null`. El detalle completo de columnas está en §14.2.

#### `PaqueteParaRuta` es un VO de entrada al agregado, no una entidad

Existe para que `RutaEntrega.Crear` reciba **un tipo del dominio, completo y ya validado**, en vez de cinco parámetros sueltos o un DTO de Application. Cada instancia se traduce en una `ParadaEntrega` y después de `Crear` no queda rastro de ella: no tiene tabla, no tiene identidad y no se persiste.

Es la frontera exacta donde Application deja de manipular datos del read model y el dominio empieza a garantizar invariantes. Los cinco campos obligatorios se comprueban ahí, y de eso se sigue que **ninguna parada puede nacer sin `pacienteId` ni sin `contratoCateringId`**: esa es la mitad estructural de I14 y la razón por la que §9.3 puede afirmar que BC6 nunca los resuelve consultando a nadie.

#### `DireccionGeo` y el cálculo geográfico

`DireccionGeo.DistanciaHasta(otra)` implementa la fórmula haversine (§12.4) y es la **única pieza de cálculo geográfico del dominio**. Vive en el VO porque la distancia es una propiedad de las direcciones, no de las rutas: la ruta la usa, no la define.

#### `Clonar()` y la regla crítica de owned types

La convención de owned types (§14.4) es tajante: **una instancia de un owned type no puede compartirse entre dos dueños**. Asignar la misma referencia de VO a dos entidades hijas distintas corrompe silenciosamente el `SaveChanges` —las columnas quedan en `null` para todos los dueños menos uno— y el error no aparece hasta que PostgreSQL rechaza el `NOT NULL`. Ningún test unitario en memoria lo detecta.

`DireccionGeo` es el VO que cruza dueños en BC6: la misma dirección viaja del read model `PaqueteRecibido` a `PaqueteParaRuta` y de ahí a `ParadaEntrega`. Por eso expone `Clonar()`, que hace copia profunda incluyendo sus `Coordenadas`, y por eso **se clona dos veces** en ese trayecto:

1. En `CrearRutaCommandHandler`, al construir el `PaqueteParaRuta` desde el read model: `p.DireccionEntrega.Clonar()`.
2. En el constructor de `ParadaEntrega`: `DireccionEntrega = paquete.DireccionEntrega.Clonar()`.

La segunda clonación es la que **garantiza la regla desde el dominio**, sin confiar en que quien llame haya hecho lo correcto. La primera protege al read model de quedar enlazado a la ruta.

`ConstanciaEntrega` e `IncidenciaEntrega` **también exponen `Clonar()`** y sus métodos de asignación lo aplican, aunque hoy cada instancia se construya en el handler para un único dueño y nunca se reasigne. La razón es de defensa: son los dos VO que un refactor futuro tendría más motivos para copiar entre paradas —duplicar una constancia al reintentar una entrega, por ejemplo— y el momento de añadir el método es antes de que alguien lo necesite, no después de depurar un `NOT NULL` en producción. `Vehiculo` no lo lleva: pertenece a un único `Repartidor` durante toda su vida y nunca cruza dueños.

### 5.5 Enumeraciones

| Enum | Valores | Origen | Persistencia |
|---|---|---|---|
| `EstadoRuta` | `PENDIENTE`, `EN_CAMINO`, `COMPLETADA`, `CON_INCIDENCIAS`, `CANCELADA` | **Local** a BC6 | `HasConversion<string>()` → `text` |
| `EstadoEntrega` | `PENDIENTE`, `EN_CAMINO`, `ENTREGADO`, `NO_ENTREGADO` | **Local** a BC6 | `HasConversion<string>()` → `text` |
| `EstadoAsignacion` | `POR_ASIGNAR`, `ASIGNADO`, `DESCARTADO` | **Local**, del read model (vive en `Application`). `DESCARTADO`: el contrato o la fecha de entrega se cancelaron (§9.2.2) y el paquete no se entrega | `HasConversion<string>()` → `text` |
| `TipoConstancia` | `FOTO`, `FIRMA` | **Compartido** (catálogo §5). BC6 es el contexto propietario | `HasConversion<string>()` → `text` (nullable) |
| `MotivoIncidencia` | `PACIENTE_AUSENTE`, `DIRECCION_NO_ENCONTRADA`, `PAQUETE_DANADO`, `RECHAZADO_POR_PACIENTE`, `OTRO` | **Compartido** (catálogo §5). BC6 es el contexto propietario | `HasConversion<string>()` → `text` (nullable) |

Los enums viajan **como string en mayúsculas, nunca como ordinal**, tanto en HTTP como en el JSON de los eventos de integración (§9.5).

**Los miembros del enum se declaran en C# con el nombre exacto del contrato, en `SCREAMING_SNAKE_CASE`.** `MotivoIncidencia.DIRECCION_NO_ENCONTRADA` se escribe así en el código fuente, no `DireccionNoEncontrada`. Es una desviación deliberada de la convención de nomenclatura de C#, y la razón es concreta y verificada: los dos endpoints de entrega usan `multipart/form-data`, cuyo binding de enums **no pasa por `JsonStringEnumConverter`** sino por el model binder por defecto, que resuelve con `Enum.TryParse(..., ignoreCase: true)` contra el nombre del miembro. Un valor entrante `"DIRECCION_NO_ENCONTRADA"` contra un miembro `DireccionNoEncontrada` **no coincide ni ignorando mayúsculas**, porque el guion bajo no desaparece solo: el binding falla y la petición muere con una excepción no controlada (500) en el motivo compuesto más frecuente de todos.

Nombrar el miembro igual que el valor del contrato elimina la conversión: no hay dos representaciones que mantener sincronizadas, ni en el binding entrante, ni en la serialización saliente, ni en la columna de la base. Quien renombre estos enums a PascalCase **debe** introducir a la vez una conversión explícita de ida y vuelta entre el formato de cable y el enum de C# —del estilo `ToWire()` / `FromWire<TEnum>()`, insertando `_` en cada frontera de mayúscula— y aplicarla en el binding de los dos comandos multipart, en los tres traductores de eventos de integración y en los mapeadores de DTO de lectura. La alternativa correcta es no renombrarlos.

**No existe un estado `INCIDENCIA` en `EstadoEntrega`.** Una entrega fallida es `NO_ENTREGADO` con una `IncidenciaEntrega` adjunta. Un quinto valor sería redundante con la presencia del VO y abriría la puerta a combinaciones inconsistentes: `INCIDENCIA` sin incidencia, `NO_ENTREGADO` con constancia.

**Ninguna invariante de BC6 depende de un valor concreto de `MotivoIncidencia`.** La clasificación entre motivos imputables y no imputables a la empresa (RN-23) es de **BC4**. Aquí el motivo se registra tal como lo reporta el repartidor y se transmite sin interpretar. Si BC6 filtrara, BC4 no podría cambiar su política de reposición sin desplegar BC6.

### 5.6 Métodos de negocio

Esta tabla es la demostración de que el modelo **no es anémico**: cada método hace cumplir al menos una invariante y la mayoría emite un evento de dominio.

#### `RutaEntrega`

| Método | Qué hace | Invariantes que hace cumplir | Evento que emite |
|---|---|---|---|
| `static Crear(fecha, repartidorId, paquetes)` | Exige al menos un `PaqueteParaRuta`. Crea la ruta en `PENDIENTE` y una `ParadaEntrega` por paquete, cada una `PENDIENTE` con `Orden = 0`. | **I1** (al menos una parada), **I14** estructural (cada parada nace con `PacienteId` y `ContratoCateringId`) | `RutaCreada` |
| `Optimizar(origen)` | Exige `Estado == PENDIENTE`. Recorre las paradas por vecino más cercano desde `origen`, asigna órdenes `1..n`, recalcula `DistanciaTotalKm` y `TiempoEstimadoMin`, marca `_optimizada` y verifica la secuencia resultante. | **I3** (solo desde `PENDIENTE`), **I8** (orden `1..n` único y consecutivo, con guard explícito) | `RutaOptimizadaGenerada` |
| `Iniciar()` | Exige `Estado == PENDIENTE` **y** `_optimizada`. Pasa toda parada `PENDIENTE` a `EN_CAMINO` y la ruta a `EN_CAMINO`. | **I3** (`I3_RUTA_NO_PENDIENTE`, `I3_RUTA_NO_OPTIMIZADA`) | `RutaIniciada` |
| `ConfirmarEntrega(paradaId, constancia)` | Exige `Estado == EN_CAMINO`. Busca la parada **dentro de sus propios límites** y delega en ella. | **I4** (estado de la ruta), **I14** (propaga `PacienteId` al evento) | `EntregaConfirmada` |
| `ReportarIncidencia(paradaId, incidencia)` | Simétrico al anterior. Incluye en el evento el `ContratoCateringId` **de la parada**, nunca un parámetro. | **I4**, **I14** (propaga `PacienteId` y `ContratoCateringId`) | `IncidenciaEntregaRegistrada` |
| `Completar()` | Exige que **todas** las paradas estén resueltas. Determina el estado final según el desenlace del conjunto. | **I6** (ninguna parada sin resolver), **I7** (`CON_INCIDENCIAS` si alguna `NO_ENTREGADO`, `COMPLETADA` si todas `ENTREGADO`) | `RutaCompletada` |
| `Cancelar(motivo)` | Exige `PENDIENTE` o `EN_CAMINO` y motivo no vacío. Recoge los `PaqueteId` de las paradas **no resueltas** y los adjunta al evento. | **I13** (estado cancelable + motivo obligatorio) | `RutaCancelada` |
| `RetirarParadas(paqueteIds, motivo)` | Exige `PENDIENTE` y motivo no vacío. Quita las paradas **no resueltas** de esos paquetes, reinicia el `Orden` de las restantes, pone `_optimizada = false` y la distancia y el tiempo a cero, y devuelve los `PaqueteId` retirados. Si la ruta queda sin paradas, se cancela con el mismo motivo. | **I15**; arrastra **I3** (hay que volver a optimizar) e **I1**/**I13** (ruta vacía → `Cancelar`) | `ParadasRetiradas`, y `RutaCancelada` si queda vacía |
| `ObtenerSiguienteParada()` | Consulta pura: la parada no resuelta de menor `Orden`, o `null`. Ayuda operativa al repartidor, no una transición. | — | — |
| `BuscarParada(paradaId)` (privado) | Localiza la parada dentro de la colección; lanza si el id no pertenece a esta ruta. | Precondición del comando sobre el agregado → `PARADA_NO_ENCONTRADA` como `Validation`, **nunca `NotFound`** (§13) | — |

**`Completar()` no comprueba explícitamente que la ruta esté `EN_CAMINO`, y no necesita hacerlo.** Una parada solo puede resolverse desde `ConfirmarEntrega`/`ReportarIncidencia`, que exigen `EN_CAMINO`; una ruta `PENDIENTE` con al menos una parada —siempre, por I1— tiene por fuerza paradas sin resolver y cae en I6. Se documenta porque es una garantía **derivada, no verificada**: quien añada un camino nuevo para resolver paradas debe reintroducir la comprobación explícita.

**`Cancelar()` no toca el estado de sus paradas.** Las ya resueltas conservan su constancia o su incidencia como evidencia histórica —eso es RN-16— y las no resueltas quedan `PENDIENTE`/`EN_CAMINO` dentro de una ruta terminal, mientras sus paquetes vuelven al pool por I9.

#### `ParadaEntrega`

| Método | Qué hace | Invariantes | Evento |
|---|---|---|---|
| `AsignarOrden(orden)` | Fija la posición en el recorrido. Rechaza cualquier orden `< 1`. | **I8** (mitad local) | — |
| `ReiniciarOrden()` | Devuelve el orden a `0`. Lo invoca `RutaEntrega.RetirarParadas` sobre las paradas que quedan. | — (I3: la ruta debe optimizarse de nuevo) | — |
| `MarcarEnCamino()` | Pasa la parada a `EN_CAMINO`. Lo invoca `RutaEntrega.Iniciar()` sobre las paradas `PENDIENTE`. | — | — |
| `ConfirmarEntrega(constancia)` | Exige que la parada **no** esté resuelta y que la constancia no sea nula. Pasa a `ENTREGADO`, asigna la constancia y **anula la incidencia**. | **I4** (estado de la parada), **I5** (exclusión mutua) | — (lo emite la ruta) |
| `ReportarIncidencia(incidencia)` | Simétrico. Pasa a `NO_ENTREGADO`, asigna la incidencia y **anula la constancia**. | **I4**, **I5** | — (lo emite la ruta) |
| `EstaResuelta()` | `true` si el estado es `ENTREGADO` o `NO_ENTREGADO`. Es el predicado sobre el que se apoyan I4, I6, I7, I9 y I13. | — | — |

Todos menos `EstaResuelta()` son `internal`: solo la ruta los invoca. Los eventos los emite **la ruta**, no la parada, porque el hecho de negocio es «esta ruta entregó este paquete», no «esta parada cambió de estado»: el consumidor externo necesita el `RutaId` en el payload y la parada no lo conoce.

#### `Repartidor`

| Método | Qué hace | Invariantes | Evento |
|---|---|---|---|
| `EstaDisponible()` | Consulta pura del estado. | — | — |
| `TieneCapacidadPara(cantidadPaquetes)` | Comparación pura contra `Vehiculo.CapacidadPaquetes`. No muta nada, por eso Application puede consultarla antes de decidir. | **I2** (mitad de capacidad) | — |
| `AsignarRuta()` | Consume la disponibilidad. Lanza si ya estaba tomado. | **I2** (mitad de disponibilidad), refuerzo de **I11** | — |
| `Liberar()` | Devuelve la disponibilidad. **Idempotente**: liberar a alguien ya disponible no lanza. | **I11** | — |

`Liberar()` es idempotente a propósito. Lo invocan dos políticas distintas (§8.2) que reaccionan a dos eventos distintos, y una ruta cancelada tras haber sido completada —o cualquier reproceso futuro— no debe reventar por intentar liberar dos veces a la misma persona.

### 5.7 Decisiones de modelado que se prestan a discusión

**«¿Por qué el algoritmo de optimización está dentro del agregado y no en un servicio de dominio?»**
Porque el orden de las paradas **es estado del agregado** y su cálculo es una regla de negocio, no un detalle técnico. Sacarlo a un servicio externo obligaría a exponer las paradas mutables para que alguien las reordenara desde fuera, rompiendo el encapsulamiento sobre el que descansa I8. Con la lógica dentro, `_paradas` nunca sale del agregado y la secuencia `1..n` se verifica en el mismo lugar donde se produce. Además, el algoritmo es una **función pura sobre datos ya cargados en memoria**: no hace red, no hace I/O, no consulta repositorios. No hay nada en él que justifique salir del dominio.

**«¿Por qué el origen del recorrido viaja en el comando y no está en configuración?»**
Porque una sede fija en `appsettings.json` sería una pieza de infraestructura no modelada que el dominio tendría que ir a buscar. Como parámetro explícito de `Optimizar(origen)`, quien llama decide desde dónde parte la ruta, una misma ruta puede recalcularse desde otro origen mientras siga `PENDIENTE`, y el agregado sigue sin conocer configuración alguna. El coste es que el cliente HTTP tiene que enviar la dirección de partida en cada llamada; es un coste que se paga una vez por ruta.

**«¿Por qué la distancia total no incluye el retorno al origen?»**
Porque el repartidor termina su jornada en la última entrega y no vuelve al depósito con el vehículo cargado. Cerrar el circuito inflaría el `TiempoEstimadoMin` que el propio repartidor usa para planificarse, con un tramo que nadie recorre. La consecuencia es que la métrica **no** es la longitud de un ciclo hamiltoniano, y no debe compararse con la de un solver de TSP clásico sin corregir ese tramo.

**«¿Por qué `_optimizada` es un campo privado con shadow property y no una propiedad pública?»**
Porque I3 —«una ruta no se inicia sin haber sido optimizada»— debe seguir en pie **después de releer el agregado desde la base**, y porque no es información que el cliente deba poder fijar. Un `bool` público con setter permitiría marcar una ruta como optimizada sin haberla optimizado. La derivación alternativa —«está optimizada si todas las paradas tienen `Orden >= 1`»— se usa **solo** en el DTO de lectura (§10.2), donde no sostiene ninguna invariante.

**«¿Por qué `PaqueteRecibido` no es un agregado?»**
Porque el paquete es de **BC5**, no de BC6. Modelarlo como agregado aquí implicaría declarar reglas de negocio sobre algo que este contexto no gobierna y abriría la puerta a que alguien intentara «corregir» un paquete desde BC6. Es un read model (§9.4): se alimenta exclusivamente por evento, no hereda de `AggregateRoot` ni de `Entity`, no emite eventos de dominio y no se accede por `IRepository<T>`. La única «regla» que BC6 aplica sobre él es de asignación logística —está o no comprometido con una ruta—, y por eso `EstadoAsignacion` es local y no viaja en ningún contrato.

**«¿Por qué la parada guarda `PacienteNombre` si ya guarda `PacienteId`?»**
Porque el listado de entrega que el repartidor lleva en la mano necesita un nombre, y consultar a BC1 por cada parada sería una llamada síncrona entre microservicios en el camino crítico de la operación. El nombre es **presentación**; la correlación es siempre por `PacienteId` (§9.3).

**«¿Por qué hay una `DireccionGeo` en la parada si la etiqueta del paquete ya trae otra?»**
Porque son dos datos distintos con dos dueños distintos en el tiempo. La etiqueta es la que BC5 imprimió y pegó al paquete; la de la parada es la que BC6 usa para rutear. Hoy coinciden porque ambas vienen del mismo `PaqueteRecibido`, pero la etiqueta es un dato histórico congelado —lo que dice el papel— y la de la parada es operativa. Fusionarlas obligaría a decidir cuál gana si alguna vez difieren.

---

## 6. Invariantes

Prefijo `I`. Los códigos no se reutilizan ni se renumeran.

### 6.1 Tabla de invariantes

| # | Invariante | Dónde se hace cumplir | RN | Código de error | `ErrorType` → HTTP |
|---|---|---|---|---|---|
| **I1** | Una ruta debe tener al menos una parada. | `RutaEntrega.Crear` — **Domain** | RN-13 | `I1_RUTA_SIN_PARADAS` | `Validation` → 400 |
| **I2** | El repartidor debe estar disponible y su vehículo tener capacidad suficiente para los paquetes asignados. | Disponibilidad: `Repartidor.AsignarRuta()` — **Domain**. Capacidad: `CrearRutaCommandHandler` vía `TieneCapacidadPara(n)` — **Application** | **RN-27**, RN-13 | `I2_REPARTIDOR_NO_DISPONIBLE` (mismo código, ambos caminos) | `Conflict` → 409 |
| **I3** | Una ruta solo se optimiza si está `PENDIENTE`, y solo se inicia si está `PENDIENTE` **y** ya fue optimizada. | `RutaEntrega.Optimizar()`, `RutaEntrega.Iniciar()` — **Domain** | RN-13, RN-15 | `I3_RUTA_NO_PENDIENTE`, `I3_RUTA_NO_OPTIMIZADA` | `Conflict` → 409 |
| **I4** | Solo se confirma o se reporta una parada si la ruta está `EN_CAMINO` y la parada no está resuelta. | Estado de la ruta en `RutaEntrega.ConfirmarEntrega`/`ReportarIncidencia`; estado de la parada en `ParadaEntrega` — **Domain, en ambos niveles** | RN-16 | `I4_TRANSICION_INVALIDA` | `Conflict` → 409 |
| **I5** | Una parada no puede tener constancia e incidencia a la vez. `ENTREGADO` exige constancia; `NO_ENTREGADO` exige incidencia. | `ParadaEntrega.ConfirmarEntrega` / `ReportarIncidencia` — **Domain**. Cada transición asigna un VO y **anula el otro** en la misma operación | RN-16 | `I5_CONSTANCIA_REQUERIDA`, `I5_INCIDENCIA_REQUERIDA` | `Validation` → 400 |
| **I6** | Una ruta solo se completa cuando **todas** sus paradas están en estado terminal. | `RutaEntrega.Completar()` — **Domain** | RN-16 | `I6_PARADAS_PENDIENTES` | `Conflict` → 409 |
| **I7** | Si alguna parada terminó `NO_ENTREGADO`, la ruta se completa como `CON_INCIDENCIAS`; si todas terminaron `ENTREGADO`, como `COMPLETADA`. | `RutaEntrega.Completar()` — **Domain** | RN-16 | — (no lanza: **determina** el estado final) | — |
| **I8** | El orden de las paradas es único y consecutivo desde 1 dentro de la ruta. | `RutaEntrega.Optimizar()` — **Domain**, con **guard explícito** al final del cálculo. `ParadaEntrega.AsignarOrden` rechaza además cualquier orden `< 1` | RN-13, RN-15 | `I8_ORDEN_PARADAS_INVALIDO` | `Validation` → 400 |
| **I9** | Un paquete solo puede estar asignado a una ruta. Al cancelar la ruta, sus paquetes no resueltos vuelven a `POR_ASIGNAR`. | Unicidad: `CrearRutaCommandHandler` contra el pool `POR_ASIGNAR` — **Application**; frente a concurrencia, `PaqueteRecibidoStore.MarcarAsignadosAsync` vuelve a exigir `POR_ASIGNAR` y `paquetes_recibidos` lleva `xmin` como token — **Infrastructure**. Reposición: `ReponerPaquetesAlCancelarRutaPolicy` — **Application** | RN-17 | `I9_PAQUETE_YA_ASIGNADO` | `Conflict` → 409 |
| **I10** | Todos los paquetes de una ruta corresponden a la misma fecha de entrega, y esa fecha es la de la ruta. | `CrearRutaCommandHandler` — **Application** | RN-10 | `I10_PAQUETES_FECHA_DISTINTA` | `Validation` → 400 |
| **I11** | Un repartidor tiene como máximo **una ruta activa** (`PENDIENTE` o `EN_CAMINO`). | `CrearRutaCommandHandler` vía `IRepartidorRepository.TieneRutaActivaAsync` — **Application**, reforzado por `Repartidor.AsignarRuta()` — **Domain**, respaldado por índice único filtrado — **Infrastructure**. Liberación por políticas al completar o cancelar | **RN-27** | `I11_REPARTIDOR_CON_RUTA_ACTIVA` | `Conflict` → 409 |
| **I12** | El manejador de `paquetes.listos` es idempotente: recibir el mismo `PaquetesListosParaEntrega` no duplica paquetes ni pisa su estado de asignación. Upsert por `paqueteId`. | `IPaqueteRecibidoStore.UpsertAsync` — **Infrastructure** | M6, RN-17 | — (no lanza: el duplicado se **ignora**) | — |
| **I13** | `Cancelar` solo se admite desde `PENDIENTE` o `EN_CAMINO`, con motivo obligatorio. | `RutaEntrega.Cancelar()` — **Domain** | RN-13 | `I13_RUTA_NO_CANCELABLE`, `I13_MOTIVO_REQUERIDO` | `Conflict` → 409 / `Validation` → 400 |
| **I14** | Toda parada conserva el `pacienteId` y el `contratoCateringId` del paquete que la originó, y ambos viajan **sin transformación** en `EntregaConfirmada` e `IncidenciaEntregaRegistrada`. | Estructuralmente en `PaqueteParaRuta` y en el constructor de `ParadaEntrega` — **Domain**. En la traducción, `PublicarEntregaConfirmadaHandler` y `PublicarIncidenciaEntregaRegistradaHandler` — **Application** | RN-16, RN-23 | `PAQUETE_RUTA_PACIENTE_ID_REQUERIDO`, `PAQUETE_RUTA_CONTRATO_CATERING_REQUERIDO` | `Validation` → 400 |
| **I15** | Las paradas de un contrato o de una fecha cancelada solo se retiran de una ruta `PENDIENTE`, y nunca una parada resuelta. Al retirarlas la ruta deja de estar optimizada (I3), y si se queda sin paradas se cancela (I1, I13). | `RutaEntrega.RetirarParadas` — **Domain** | Caso de estudio (cancelación) | `I15_RUTA_NO_PENDIENTE_PARA_RETIRO`, `I15_MOTIVO_REQUERIDO` | `Conflict` → 409 / `Validation` → 400 |

### 6.2 Qué invariantes son de orquestación

**I2 (mitad de capacidad), I9, I10, I11 e I12 son invariantes de orquestación**: cruzan agregados o requieren consultar un repositorio y, por definición, **no pueden vivir dentro de `RutaEntrega`**.

- **I2 (capacidad)** compara el número de paquetes contra la capacidad del vehículo de **otro agregado**. La ruta no tiene al repartidor, solo su id.
- **I9** exige saber si un paquete ya está comprometido con alguna otra ruta: es una pregunta sobre el pool completo de paquetes recibidos, no sobre esta ruta.
- **I10** exige comparar la fecha del lote de cada paquete contra la fecha de la ruta; los paquetes viven en el read model, no en el agregado.
- **I11** exige saber si el repartidor tiene otra ruta activa: es una consulta sobre la tabla `rutas` entera.
- **I12** es una propiedad del adaptador de persistencia del read model, no del dominio.

**Su catálogo de `Error` se declara igualmente en `Domain`** —en `RutaErrors`— y esto es deliberado: permite reutilizar exactamente el mismo `Error`, con el mismo código y el mismo `ErrorType`, desde ambas capas, en vez de duplicar la definición en Application y arriesgarse a que los mensajes diverjan. §13.4 lo permite expresamente: un `*Errors` puede declarar errores que solo se lanzan desde handlers de Application.

La consecuencia es la que hay que tener presente en la defensa: **el agregado por sí solo no garantiza estas cinco invariantes**. Quien audite únicamente la capa de dominio no debe darlas por cerradas. Por eso §15.2 exige un test de Application por cada una, y por eso I11 lleva además respaldo físico en base de datos (§14.3).

### 6.3 Tres notas sobre invariantes concretas

**I8 necesita un guard explícito, no basta con que el bucle sea correcto.** El orden `1..n` emerge del bucle de `Optimizar()`, pero eso lo convierte en una **propiedad emergente**, no en una invariante verificada: cualquier refactor del algoritmo podría romperla sin que nadie se entere. Al terminar el cálculo, el método comprueba que los órdenes asignados, ordenados, son exactamente `Enumerable.Range(1, _paradas.Count)`, y lanza `I8_ORDEN_PARADAS_INVALIDO` si no. Cuesta una comparación de listas por optimización y protege de todo refactor futuro.

**I2 usa un mismo código para dos causas distintas.** `I2_REPARTIDOR_NO_DISPONIBLE` lo lanza tanto `Repartidor.AsignarRuta()` —el repartidor ya está tomado— como `CrearRutaCommandHandler` —el vehículo no da abasto—, ambos con `ErrorType.Conflict` → 409. Son **dos caminos de la misma invariante operativa**: «este repartidor no puede tomar esta ruta». El mensaje del `Error` los distingue para quien lea la respuesta. Separar el código obligaría a numerar dos invariantes para una sola regla de negocio.

**I9 e I10 se distinguen con una única consulta.** `ObtenerPorAsignarAsync` devuelve **todos** los paquetes `POR_ASIGNAR` sin filtrar por fecha, deliberadamente. Con ese diccionario, un `paqueteId` **ausente** significa que ya está asignado o que no existe → I9; un `paqueteId` **presente pero con otra fecha** → I10. Filtrar por fecha en la consulta convertiría el segundo caso en el primero y devolvería el error equivocado, que es exactamente el tipo de detalle que hace inútil un mensaje de error.

**Esa lectura no basta frente a concurrencia (R-17).** El pool se lee sin tracking, así que dos rutas creadas a la vez pueden ver el mismo paquete libre. `MarcarAsignadosAsync` relee las filas trackeadas filtrando `POR_ASIGNAR`: si falta alguna, lanza `I9_PAQUETE_YA_ASIGNADO`. Entre esa relectura y el commit, el `xmin` de `paquetes_recibidos` hace fallar el segundo commit con 409 `CONFLICTO_DE_CONCURRENCIA` (F13). I11 no lo necesita: lo cubre el índice único filtrado `UX_rutas_repartidor_activa`.

---

## 7. Máquinas de estado

Las dos entidades con ciclo de vida son `RutaEntrega` y `ParadaEntrega`. `Repartidor` tiene un único `bool` mutable y se documenta al final.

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

    note right of PENDIENTE
        Optimizar es repetible mientras
        la ruta siga PENDIENTE y recalcula
        orden, distancia y tiempo desde cero.
    end note

    note right of CANCELADA
        Estado terminal. Las paradas ya
        resueltas conservan su evidencia;
        los paquetes no resueltos vuelven
        al pool POR_ASIGNAR por I9.
    end note
```

`COMPLETADA`, `CON_INCIDENCIAS` y `CANCELADA` son **estados terminales**: ninguna transición sale de ellos. `COMPLETADA` y `CON_INCIDENCIAS` se distinguen por I7 y no por el comando: el mismo `Completar()` produce uno u otro según el desenlace del conjunto de paradas, y ese es el punto — el operador no elige el resultado, lo determinan los hechos registrados.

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

    note right of ENTREGADO
        Constancia poblada, Incidencia anulada.
        EstaResuelta devuelve true.
    end note

    note right of NO_ENTREGADO
        Incidencia poblada, Constancia anulada.
        EstaResuelta devuelve true.
        Dispara la evaluacion de RN-23 en BC4.
    end note
```

`ENTREGADO` y `NO_ENTREGADO` son **terminales de la parada**: `EstaResuelta()` devuelve `true` para ambos y ninguna transición posterior se admite. Reintentar sobre una parada resuelta es `I4_TRANSICION_INVALIDA` → 409, y esa es la garantía que hace que una constancia registrada no pueda ser sobrescrita después: la evidencia de RN-16 es inmutable una vez creada.

Las dos transiciones terminales son **exhaustivas y excluyentes**: no hay ningún camino que lleve a `ENTREGADO` sin constancia ni a `NO_ENTREGADO` sin incidencia, porque cada método exige el VO correspondiente antes de tocar el estado (I5).

**El estado `EN_CAMINO` de la parada no lo dispara el repartidor**, sino `RutaEntrega.Iniciar()`, que recorre las paradas `PENDIENTE` y las marca en bloque. Modela el hecho de que el repartidor salió con todo el lote, no que se dirige a una parada concreta; para eso está `ObtenerSiguienteParada()`, que es una consulta y no una transición.

### 7.3 Entidades sin máquina de estados

**`Repartidor` no tiene máquina de estados**, solo el `bool Disponible`, que alterna entre dos valores sin orden ni terminalidad: `AsignarRuta()` lo pone en `false`, `Liberar()` en `true`, y `Liberar()` es idempotente. Modelarlo como enumeración de estados sugeriría transiciones que no existen —no hay un estado «de baja», «en descanso» ni «con vehículo averiado»— porque el alcance del sistema deja la gestión de recursos humanos y de flota fuera del alcance del sistema.

**Los Value Objects son inmutables por definición y no tienen ciclo de vida.** `ConstanciaEntrega`, `IncidenciaEntrega`, `DireccionGeo`, `Coordenadas`, `Vehiculo` y `PaqueteParaRuta` son `sealed record` con setters privados: se construyen validados o no se construyen. Una constancia no «cambia»; si hubiera que corregirla habría que crear otra, y hoy I4 lo impide a propósito.

**`PaqueteRecibido` tiene un `EstadoAsignacion` de tres valores con un ciclo**, pero pertenece al read model y no al dominio: `POR_ASIGNAR → ASIGNADO` al entrar en una ruta (I9), y `ASIGNADO → POR_ASIGNAR` al cancelarse esa ruta; un paquete puede recorrer ese ciclo varias veces el mismo día. `DESCARTADO` es el único terminal: el paquete llega a él cuando su contrato o su fecha de entrega se cancelan (§9.2.2) y ninguna ruta lo vuelve a tomar.

---

## 8. Eventos de dominio y políticas

### 8.1 Eventos de dominio

Internos al microservicio. Los agregados los registran con `AddDomainEvent`; `UnitOfWork.CommitAsync` los recoge del `ChangeTracker`, los limpia y los publica por MediatR **antes de `SaveChangesAsync`** (§14.4).

| Evento | Quién lo emite | Payload | Quién reacciona |
|---|---|---|---|
| `RutaCreada` | `RutaEntrega.Crear` | `RutaId`, `RepartidorId`, `Fecha`, `PaqueteIds[]` | Nadie hoy. Es el registro del hecho. |
| `RutaOptimizadaGenerada` | `RutaEntrega.Optimizar` | `RutaId`, `RepartidorId`, `Fecha`, `ParadasOrdenadas[]` (`ParadaId`, `Orden`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `DireccionEntrega`) | `PublicarRutaOptimizadaGeneradaHandler` → evento de integración §9.1 |
| `RutaIniciada` | `RutaEntrega.Iniciar` | `RutaId`, `RepartidorId` | Nadie hoy. |
| `EntregaConfirmada` | `RutaEntrega.ConfirmarEntrega` | `RutaId`, `ParadaId`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `Constancia` (`ConstanciaEntrega`) | `PublicarEntregaConfirmadaHandler` → evento de integración §9.1 |
| `IncidenciaEntregaRegistrada` | `RutaEntrega.ReportarIncidencia` | `RutaId`, `ParadaId`, `PaqueteId`, `PacienteId`, `PacienteNombre`, **`ContratoCateringId`**, `Incidencia` (`IncidenciaEntrega`) | `PublicarIncidenciaEntregaRegistradaHandler` → evento de integración §9.1 |
| `RutaCompletada` | `RutaEntrega.Completar` | `RutaId`, `RepartidorId`, `EstadoFinal` (`EstadoRuta`) | `LiberarRepartidorAlCompletarRutaPolicy` |
| `RutaCancelada` | `RutaEntrega.Cancelar` | `RutaId`, `RepartidorId`, `Motivo`, `PaqueteIdsNoResueltos[]` | `LiberarRepartidorAlCancelarRutaPolicy`, `ReponerPaquetesAlCancelarRutaPolicy` |
| `ParadasRetiradas` | `RutaEntrega.RetirarParadas` (I15) | `RutaId`, `PaqueteIds[]`, `Motivo` | Nadie hoy. Es el registro del hecho; los paquetes los descarta el handler (§9.2.2). Si la ruta queda vacía, se emite además `RutaCancelada` |

Todos son `record : DomainEvent` con **tipos del dominio** —IDs tipados y Value Objects—, no primitivos: son contrato interno del microservicio y no necesitan aplanarse. El aplanamiento ocurre solo al traducir a evento de integración (§8.3).

**`RutaCancelada` lleva los paquetes no resueltos dentro del propio evento** para que la política que los repone **no tenga que volver a consultar el agregado**. El hecho ocurrido lleva consigo todo lo que sus consecuencias necesitan; es la diferencia entre una política que reacciona a un hecho y una que va a preguntar por él.

### 8.2 Políticas

Reaccionan a eventos de dominio vía `INotificationHandler<T>`, **no desde los handlers de comando**.

| Política | Reacciona a | Efecto | Invariante que sostiene |
|---|---|---|---|
| `LiberarRepartidorAlCompletarRutaPolicy` | `RutaCompletada` | Carga el repartidor por id y ejecuta `Liberar()` | I11 |
| `LiberarRepartidorAlCancelarRutaPolicy` | `RutaCancelada` | Carga el repartidor por id y ejecuta `Liberar()` | I11 |
| `ReponerPaquetesAlCancelarRutaPolicy` | `RutaCancelada` | Marca `POR_ASIGNAR` los `PaqueteIdsNoResueltos` del evento | I9 |

`CompletarRutaCommandHandler` y `CancelarRutaCommandHandler` **solo transicionan el estado de la ruta**. La liberación del repartidor y la reposición de los paquetes son **consecuencias del hecho, no del comando**: si mañana una ruta se cancelara desde otro camino —un job de expiración nocturno, por ejemplo—, las consecuencias seguirían ocurriendo sin duplicar una línea de código.

Las dos políticas de liberación lanzan `REPARTIDOR_NO_ENCONTRADO` si el repartidor de la ruta ya no existe. Es `ErrorType.NotFound` y por tanto 400 (D2.1), aunque el cliente no haya pedido ese repartidor: es una referencia interna que el sistema debería garantizar, y el diseño prefiere **fallar ruidosamente** antes que dejar a un repartidor inexistente marcado como ocupado para siempre.

**Orden de `CommitAsync` (§14.4).** Las tres políticas se ejecutan **antes** de `SaveChangesAsync`. Las dos de liberación mutan una entidad `Repartidor` que el mismo `DbContext` ya está trackeando, de modo que su cambio entra en el mismo `SaveChanges` y la transacción es atómica: no existe un instante en el que la ruta esté completada y el repartidor siga ocupado.

`ReponerPaquetesAlCancelarRutaPolicy` escribe sobre `PaqueteRecibidoStore`, que **no es un agregado** pero tampoco guarda por su cuenta (§14.4): solo modifica filas trackeadas del mismo `DbContext`, así que la ruta cancelada, el repartidor liberado y los paquetes repuestos entran en el **único** `SaveChangesAsync` del `CommitAsync`, sin depender del orden en que MediatR ejecute las políticas. Cuando el efecto corre dentro de un mensaje del consumidor, la transacción del inbox lo abarca (M5, §21.3). Además la operación es idempotente —marcar `POR_ASIGNAR` un paquete ya `POR_ASIGNAR` no hace daño—, así que un reproceso converge al estado correcto.

Ninguna política de BC6 necesita **leer** algo recién guardado, que es el caso que este orden de commit no soporta.

### 8.3 Traducción a eventos de integración

Tres handlers separados traducen un evento de dominio al contrato del catálogo de eventos y lo publican por `IIntegrationEventPublisher`, cuya única implementación es `OutboxIntegrationEventPublisher`: agrega la fila a `outbox_messages` en el mismo `DbContext`, y por eso se guarda en la misma transacción que el agregado (M4, §21.2).

| Handler | Evento de dominio | Evento de integración | Contrato |
|---|---|---|---|
| `PublicarRutaOptimizadaGeneradaHandler` | `RutaOptimizadaGenerada` | `RutaOptimizadaGeneradaIntegrationEvent` | `ruta.optimizada` |
| `PublicarEntregaConfirmadaHandler` | `EntregaConfirmada` | `EntregaConfirmadaIntegrationEvent` | `entrega.confirmada` |
| `PublicarIncidenciaEntregaRegistradaHandler` | `IncidenciaEntregaRegistrada` | `IncidenciaEntregaRegistradaIntegrationEvent` | `incidencia_entrega.registrada` |

La traducción **aplana los tipos del dominio a primitivos y DTO** —`RutaId` → `Guid`, `DireccionGeo` → `DireccionGeoDto`, `Coordenadas` → `CoordenadasDto`— mediante `DomainToIntegrationMapper`.

**La separación entre evento de dominio y evento de integración es deliberada y es la decisión que protege a los vecinos.** El evento de dominio es interno y puede cambiar libremente con cada refactor; el de integración es un contrato con BC1 y BC4 y vive en el catálogo de eventos (G2). Sin esa separación, renombrar una propiedad de `ConstanciaEntrega` rompería a BC1 sin que nadie lo notara hasta la integración.

`RutaCreada`, `RutaIniciada`, `RutaCompletada` y `RutaCancelada` **no se traducen**: son hechos internos que ningún otro contexto necesita conocer. Publicarlos «por si acaso» convertiría en contrato público algo que hoy puede cambiarse sin coste.

---

## 9. Integración con otros contextos

Los contratos completos de cada evento —campos, tipos, estilo de nombres y consumidores— viven en el catálogo de eventos del sistema (G2: un contrato cambia primero en el catálogo, después en el productor y por último en los consumidores): esta sección dice qué hace BC6 con cada evento (de dónde sale cada campo que publica, qué hace con el que consume, cómo se hace idempotente). La topología del broker, el outbox y el inbox están en §21 y la serialización en §9.5.

### 9.1 Publicados

Los tres se publican por Outbox (M4): el traductor de §8.3 agrega la fila a `outbox_messages` en la misma transacción que el agregado y `OutboxPublisherBackgroundService` la envía a RabbitMQ (§21.2).

#### `RutaOptimizadaGenerada` · `ruta.optimizada` — BC6 → sin consumidor con efecto

**Cuándo se publica exactamente:** cada vez que `RutaEntrega.Optimizar(origen)` termina con éxito, es decir, después de asignar los órdenes `1..n`, calcular distancia y tiempo, y **pasar el guard de I8**. Una ruta re-optimizada emite un segundo evento con el nuevo orden; ningún consumidor debe asumir que llega uno solo por ruta.

| Campo | Tipo | De dónde sale |
|---|---|---|
| `rutaId` | guid | `RutaEntrega.RutaId.Value` |
| `repartidorId` | guid | `RutaEntrega.RepartidorId.Value` |
| `fecha` | date | `RutaEntrega.Fecha` |
| `paradas[]` | `ParadaOrdenada[]` | Las paradas del agregado, **ordenadas por `Orden`** |
| `paradas[].paradaId` | guid | `ParadaEntrega.ParadaId.Value` |
| `paradas[].orden` | int | `ParadaEntrega.Orden` — el resultado del algoritmo |
| `paradas[].paqueteId` | guid | `ParadaEntrega.PaqueteId.Value` — heredado de BC5 |
| `paradas[].pacienteId` | guid | `ParadaEntrega.PacienteId.Value` — heredado de BC5, **sin transformar** |
| `paradas[].pacienteNombre` | string | `ParadaEntrega.PacienteNombre` — presentación |
| `paradas[].direccionEntrega` | `DireccionGeo` | `ParadaEntrega.DireccionEntrega`, con coordenadas **anidadas** |

#### `EntregaConfirmada` · `entrega.confirmada` — BC6 → BC1 (historial de entregas del paciente, R-4)

**Cuándo se publica exactamente:** cuando `RutaEntrega.ConfirmarEntrega(paradaId, constancia)` completa con éxito, es decir, después de que la ruta haya verificado que está `EN_CAMINO` (I4), la parada haya verificado que no está resuelta (I4) y haya asignado la constancia anulando la incidencia (I5). **Nunca se publica una entrega sin evidencia**: la fila de `evidencias` se inserta en el mismo `SaveChanges` que la constancia y que el outbox del evento, así que o se guardan las tres cosas o ninguna (§12.2).

| Campo | Tipo | De dónde sale |
|---|---|---|
| `rutaId` | guid | `RutaEntrega.RutaId.Value` |
| `paradaId` | guid | `ParadaEntrega.ParadaId.Value` — **clave de idempotencia** (catálogo) |
| `paqueteId` | guid | `ParadaEntrega.PaqueteId.Value` |
| `pacienteId` | guid | `ParadaEntrega.PacienteId.Value` — heredado, sin transformar (I14) |
| `pacienteNombre` | string | `ParadaEntrega.PacienteNombre` — presentación |
| `constancia.tipo` | `TipoConstancia` | `ConstanciaEntrega.Tipo` — `FOTO` o `FIRMA`, string en mayúsculas |
| `constancia.urlEvidencia` | string | `ConstanciaEntrega.UrlEvidencia` — la URL devuelta por `IEvidenciaStorage`, con la forma `/evidencias/{evidenciaId}` y servida por el endpoint autorizado de §11.7 |
| `constancia.receptorNombre` | string | `ConstanciaEntrega.ReceptorNombre` — quién recibió el paquete |
| `constancia.fechaHora` | datetime | `ConstanciaEntrega.FechaHora` — instante UTC del reloj inyectado (`TimeProvider`, D7) en el momento de confirmar |
| `constancia.coordenadasConfirmacion` | `{latitud, longitud}`? | `ConstanciaEntrega.CoordenadasConfirmacion`, o `null`. **El campo existe siempre en el DTO** aunque su valor sea opcional (catálogo §5, M7) |

#### `IncidenciaEntregaRegistrada` · `incidencia_entrega.registrada` — BC6 → BC4 y BC1 (historial de entregas del paciente, R-4)

**Cuándo se publica exactamente:** cuando `RutaEntrega.ReportarIncidencia(paradaId, incidencia)` completa con éxito. Es el evento que dispara la evaluación de **RN-23** en BC4.

| Campo | Tipo | De dónde sale |
|---|---|---|
| `rutaId` | guid | `RutaEntrega.RutaId.Value` |
| `paradaId` | guid | `ParadaEntrega.ParadaId.Value` — **clave de idempotencia del conteo de BC4** |
| `paqueteId` | guid | `ParadaEntrega.PaqueteId.Value` |
| `pacienteId` | guid | `ParadaEntrega.PacienteId.Value` — **heredado del paquete, nunca resuelto** (I14) |
| `pacienteNombre` | string | `ParadaEntrega.PacienteNombre` — presentación **exclusivamente** |
| `contratoCateringId` | guid | `ParadaEntrega.ContratoCateringId.Value` — **heredado del paquete, nunca resuelto** (I14) |
| `motivo` | `MotivoIncidencia` | `IncidenciaEntrega.Motivo` — string en mayúsculas, **sin interpretar** |
| `descripcion` | string | `IncidenciaEntrega.Descripcion` — texto del repartidor, obligatorio |
| `fechaHora` | datetime | `IncidenciaEntrega.FechaHora` — instante UTC del reloj inyectado (`TimeProvider`, D7) al reportar |
| `urlFoto` | string? | `IncidenciaEntrega.UrlFoto`, o `null`. El campo existe siempre en el DTO de **ambos** consumidores |

### 9.2 Consumidos

#### 9.2.1 `paquetes.listos` — BC5 → BC6

**Entrada:** `ConsumidorEventosIntegracion` entrega el mensaje a `PaquetesListosManejador` (§21.3), que deserializa el cuerpo —**exactamente** el contrato del catálogo, sin envoltorio ni metadatos añadidos— al record `PaquetesListosParaEntrega` y envía `ProcesarPaquetesListosCommand`. No hay endpoint HTTP (A4, §11.8). El cuerpo del mensaje es:

```json
{
  "fecha": "2026-08-25",
  "paquetes": [
    {
      "paqueteId": "53d3bd47-82ca-4fe3-b4ff-ee8f0a528e48",
      "pacienteId": "55f79517-b62a-4255-ad31-a5493104b1ed",
      "pacienteNombre": "Ana Rojas",
      "direccionEntrega": {
        "calle": "Av. Banzer #345",
        "zona": "Equipetrol",
        "ciudad": "Santa Cruz de la Sierra",
        "referencia": "Edificio Torre Sur, piso 4",
        "coordenadas": { "latitud": -17.7654, "longitud": -63.1821 }
      },
      "contratoCateringId": "2166c3eb-f819-47c9-81db-d25fc9ff03e6",
      "etiqueta": {
        "paqueteId": "53d3bd47-82ca-4fe3-b4ff-ee8f0a528e48",
        "nombrePaciente": "Ana Rojas",
        "nroIdentificacion": "8912345",
        "direccionEntrega": { "…": "misma estructura que arriba" },
        "fecha": "2026-08-25",
        "codigoQR": null
      }
    }
  ]
}
```

| Campo | Tipo | Obligatorio | Qué hace BC6 con él |
|---|---|---|---|
| `fecha` | date | Sí | Se copia a `PaqueteRecibido.FechaEntrega`. Está en la **raíz**, no en cada paquete, y es la que I10 compara contra la fecha de la ruta. |
| `paquetes[].paqueteId` | guid | Sí | Clave primaria del read model y **clave de idempotencia** (I12). Es el identificador de tracking de RN-17. |
| `paquetes[].pacienteId` | guid | **Sí — se rechaza `Guid.Empty`** | Se guarda y se propaga sin transformar hasta los eventos salientes (I14). |
| `paquetes[].pacienteNombre` | string | Sí | Se guarda para el listado del repartidor y la presentación. |
| `paquetes[].direccionEntrega` | `DireccionGeo` | Sí | Se materializa como VO del dominio; **las coordenadas son obligatorias** (RN-15) y se validan al construirlo. |
| `paquetes[].contratoCateringId` | guid | **Sí — se rechaza `Guid.Empty`** | Se guarda y se devuelve intacto a BC4 en la incidencia (I14, RN-23). |
| `paquetes[].etiqueta` | `Etiqueta` | Sí | Se replica completa como `EtiquetaPaquete`. Es un **objeto estructurado**, no una cadena (RN-12). |

**Qué hace el handler, paso a paso.** `ProcesarPaquetesListosCommandHandler` recorre `Contrato.Paquetes` y, por cada uno:

1. Rechaza con `PAQUETE_LISTO_PACIENTE_ID_REQUERIDO` si `pacienteId == Guid.Empty`.
2. Rechaza con `PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` si `contratoCateringId == Guid.Empty`.
3. Materializa la `DireccionGeo` y sus `Coordenadas` como Value Objects del dominio, que validan por su cuenta rango de latitud/longitud y campos de texto no vacíos.
4. Materializa la `EtiquetaPaquete`, incluida su propia dirección anidada.
5. Construye un `PaqueteRecibido` con `FechaEntrega` tomada de la **raíz** del evento y `Estado = POR_ASIGNAR`.
6. Invoca `IPaqueteRecibidoStore.UpsertAsync`, que aplica I12.

**Qué rechaza.** `pacienteId` o `contratoCateringId` vacíos, coordenadas fuera de rango (`COORDENADAS_*`), dirección con calle, zona o ciudad vacías (`DIRECCION_*`): el handler lanza `DomainException` con el código del catálogo (§13), la transacción del inbox se revierte y el mensaje va **directo a la DLQ**, sin reintento: un payload que viola una regla de negocio incumple el contrato y reintentarlo fallaría igual (M3). Lo mismo pasa con un cuerpo que no deserializa (`JsonException`). Solo un error transitorio (base o broker) se reintenta una vez antes de la DLQ. Que BC5 los envíe siempre correctos **no exime a BC6 de comprobarlo** (defensa en profundidad): es la misma razón por la que todos los manejadores son idempotentes (M6).

**Un lote se procesa paquete a paquete dentro de una sola transacción.** Los ya conocidos se ignoran, los nuevos se insertan; un reenvío parcial —el mismo lote más un paquete añadido— converge al estado correcto. La validación se aplica por paquete: un `pacienteId` vacío en el tercer elemento hace fallar el mensaje, la transacción del inbox revierte también los dos primeros y el mensaje va directo a la DLQ. El reenvío completo del lote corregido es idempotente.

#### 9.2.2 `contrato.cancelado` y `calendario.cancelado`

Son eventos publicados por BC3 y BC4 (el catálogo de eventos del sistema). Solo `calendario.cancelado` tiene efecto: trae las fechas exactas que no se entregan. Cada productor mantiene su estilo de nombres y BC6 **acepta los dos** (M7): `PayloadIntegracion.Deserializar` (Application/Abstractions) pasa los nombres de snake_case a camelCase y lee sin distinguir mayúsculas, así que `contrato_id` y `contratoId`, o `paciente_id` y `pacienteId`, se leen igual.

| Routing key | Productor | Campos que lee BC6 | Qué retira |
|---|---|---|---|
| `contrato.cancelado` | ms-contratos | — | Nada: se confirma sin efecto (R-5). Catering cancela desde hoy + 2 días y publica esas fechas en `calendario.cancelado`; hoy y mañana se entregan igual. El manejador sigue registrado para que el binding de la cola durable no mande cada mensaje a la DLQ |
| `calendario.cancelado` | ms-catering (snake_case; también acepta camelCase) | `paciente_id`, `fechas_canceladas[]` | Lo del `pacienteId` con fecha de entrega dentro de `fechas_canceladas` |

`RetirarEntregasCanceladasCommandHandler` hace dos cosas:

1. Los paquetes `POR_ASIGNAR` que coinciden pasan a `DESCARTADO`, y ninguna ruta los vuelve a tomar.
2. Para cada ruta `PENDIENTE` con paradas no resueltas que coinciden, llama a `RutaEntrega.RetirarParadas(...)` (I15) y marca `DESCARTADO` esos paquetes. Si la ruta queda vacía, el agregado la cancela con motivo, y las políticas de §8.2 liberan al repartidor.

**Una ruta `EN_CAMINO` no se toca**: el paquete ya salió, y el repartidor registra la incidencia `RECHAZADO_POR_PACIENTE` o `OTRO`. La operación es idempotente: un `calendario.cancelado` repetido no hace nada. Un payload de `calendario.cancelado` que no cumple el contrato (JSON inválido o sin `paciente_id`) va directo a la DLQ. Como `fechas_canceladas` empieza en hoy + 2 días, en el flujo normal todavía no hay paquetes de esas fechas: el retiro cubre un corte publicado fuera de hora o un paquete creado a mano.

### 9.3 Correlación e idempotencia

| Evento | Dirección | Clave de idempotencia | Cómo se implementa |
|---|---|---|---|
| `paquetes.listos` | Entrante | `message_id` (inbox) y `paqueteId` | El inbox (`eventos_procesados`) ignora un `message_id` ya visto (M5); además `UpsertAsync` consulta si el `paqueteId` ya existe y, si existe, **no hace nada**: ni inserta ni actualiza (I12, M6). |
| `contrato.cancelado`, `calendario.cancelado` | Entrante | `message_id` y estado de los paquetes | Inbox; además el segundo mensaje encuentra los paquetes ya `DESCARTADO` y las paradas ya retiradas, y no cambia nada. |
| `RutaOptimizadaGenerada` | Saliente | — | No aplica: es un consumidor externo inexistente. Un consumidor futuro debería usar `rutaId` + el orden completo, sabiendo que puede llegar más de uno por ruta. |
| `EntregaConfirmada` | Saliente | `paradaId` | Estructural: una parada se resuelve **una sola vez** (I4). BC6 no puede emitir dos `EntregaConfirmada` para el mismo `paradaId`. |
| `IncidenciaEntregaRegistrada` | Saliente | `paradaId` | Estructural, por la misma razón. Es la clave con la que **BC4 cuenta las incidencias** para RN-23 sin arriesgarse a reponer dos días por el mismo fallo. |

#### I12: por qué la idempotencia **ignora** el duplicado y no aplica *last-write-wins*

La semántica elegida es *ignorar el duplicado*, no *last-write-wins*, y la razón es concreta y verificable:

Entre el primer envío y el reenvío, el paquete puede haber pasado a `ASIGNADO` y estar dentro de una ruta ya optimizada, quizá ya `EN_CAMINO`. Un upsert que sobrescribiera el registro lo devolvería a `POR_ASIGNAR` y **permitiría asignarlo a una segunda ruta, violando I9 sin que nadie lanzara un error**. Un evento de integración reenviado —lo será, con la entrega *at-least-once* de RabbitMQ— no puede deshacer una decisión operativa posterior.

La contrapartida es que una corrección de datos enviada por BC5 sobre un paquete ya conocido **no se aplica**. Es aceptable porque los paquetes son inmutables una vez armados: BC5 no corrige un paquete, emite otro con otro `paqueteId`.

#### Por qué correlacionar por nombre es frágil

BC6 propaga **`pacienteId`** hasta la parada de entrega y de ahí hasta los eventos salientes. `pacienteNombre` viaja también, pero **exclusivamente para presentación**: el listado que el repartidor lee, la fila del panel de estado, el encabezado del historial de constancias.

Correlacionar por nombre es frágil por cinco razones acumulativas, y cada una basta por sí sola para romper la trazabilidad que RN-16 exige:

1. **Los nombres no son únicos.** Dos pacientes pueden llamarse igual. Si BC4 contara incidencias por nombre para aplicar RN-23, repondría días al paciente equivocado — y el paciente afectado, que sí sufrió la falla, se quedaría sin su día.
2. **Los nombres cambian.** Un matrimonio, una corrección de un error de tipeo en el alta, una tilde que alguien añade. El identificador no cambia nunca; el nombre sí, y la correlación se rompe en silencio a partir de ese día.
3. **Los nombres se escriben de formas distintas.** «Ana Rojas», «ANA ROJAS», «Ana  Rojas» con doble espacio, «Rojas, Ana». Cualquier correlación por nombre necesita normalización, y toda normalización es una heurística que acierta casi siempre — que es otra manera de decir que falla a veces, sin avisar.
4. **La corrupción es silenciosa.** Un identificador equivocado no encuentra nada y falla ruidosamente; un nombre equivocado encuentra **a otra persona** y sigue adelante. En RN-23, eso significa un día repuesto a quien no le corresponde y un reclamo sin resolver del que sí.
5. **Rompe el aislamiento del bounded context.** Si BC4 dependiera del formato del nombre que emite BC6, cambiar cómo BC6 muestra un nombre sería un cambio de contrato. El identificador es un contrato explícito; el formato del nombre sería un contrato accidental.

Por eso `pacienteId` y `contratoCateringId` son **obligatorios en el evento entrante** —`Guid.Empty` se rechaza con `DomainException` antes de tocar el store—, obligatorios en `PaqueteParaRuta`, obligatorios en `ParadaEntrega`, y viajan sin transformación hasta el evento saliente. Es exactamente lo que numera I14, y es la única invariante de BC6 que no protege un estado sino **una cadena de custodia de identificadores**.

**BC6 tampoco los resuelve consultando a otro microservicio.** No hay ninguna llamada a BC4 para «averiguar a qué contrato pertenece este paquete». Una consulta síncrona acoplaría BC6 a la disponibilidad de BC4 en el camino crítico de una operación de negocio: si BC4 estuviera caído, el repartidor no podría reportar una incidencia. El dato viaja con el paquete desde su origen precisamente para que eso no ocurra.

### 9.4 Read models

| Read model | Qué replica | Quién lo alimenta | Por qué no se consulta al origen |
|---|---|---|---|
| `PaqueteRecibido` | El paquete anunciado por BC5: identificadores, nombre del paciente, dirección geocodificada, etiqueta estructurada completa, contrato de catering y fecha del lote | Su alta, **exclusivamente** por `paquetes.listos` (upsert idempotente); el `Estado` lo cambian `CrearRuta`, las políticas y `RetirarEntregasCanceladas` | Un microservicio que necesita datos de otro contexto mantiene una réplica local de solo lectura y **nunca consulta al microservicio de origen**. Aquí la razón adicional es operativa: la creación de una ruta ocurre al inicio del día y no puede depender de que BC5 esté levantado |

`PaqueteRecibido` **no es un agregado**. Vive entre `Application` —`Logistica.Application/PaquetesRecibidos/`, donde están el record y el enum `EstadoAsignacion`, y `Logistica.Application/Abstractions/`, donde está el puerto `IPaqueteRecibidoStore`— e `Infrastructure` —su configuración EF Core, su tabla y `PaqueteRecibidoStore`—. No hereda de `AggregateRoot` ni de `Entity`, no tiene invariantes de dominio propias, no emite eventos de dominio y **no se accede por `IRepository<T>`**. Su corrección depende enteramente de la idempotencia del evento que lo alimenta.

| Campo | Tipo | Notas |
|---|---|---|
| `PaqueteId` | `Guid` | Clave primaria y clave natural de idempotencia. Identificador de tracking de RN-17 |
| `PacienteId` | `Guid` | `Guid` plano: el read model no usa IDs tipados |
| `PacienteNombre` | `string` | Solo presentación |
| `DireccionEntrega` | `DireccionGeo` | VO del dominio, ya geocodificado por BC4 |
| `ContratoCateringId` | `Guid` | Se transporta sin interpretar |
| `Etiqueta` | `EtiquetaPaquete` | Objeto estructurado de BC5 (RN-12) |
| `FechaEntrega` | `DateOnly` | Tomada de la **raíz** del evento. Discrimina a qué ruta puede pertenecer (I10) |
| `Estado` | `EstadoAsignacion` | `POR_ASIGNAR` al llegar; `ASIGNADO` al entrar en una ruta; vuelve a `POR_ASIGNAR` si la ruta se cancela (I9); `DESCARTADO` si su contrato o su fecha se cancelaron (§9.2.2) |

`PaqueteRecibido` y `EtiquetaPaquete` son `record` inmutables con propiedades `init`. El cambio de `Estado` **no se hace reasignando la propiedad** sino actualizando el valor trackeado con `Entry(paquete).CurrentValues.SetValues(...)`, coherente con que el read model sea una proyección y no un objeto con comportamiento.

El puerto expone nueve operaciones, cada una con una razón de existir:

| Método | Para qué |
|---|---|
| `UpsertAsync(paquete, ct)` | I12: si el `paqueteId` ya existe, no hace nada |
| `ObtenerPorAsignarAsync(ct)` | Todos los `POR_ASIGNAR` **sin filtrar por fecha**, para que `CrearRutaCommandHandler` distinga I9 de I10 en una sola consulta (§6.3) |
| `ObtenerPorIdsAsync(ids, ct)` | Lectura puntual por conjunto de identificadores |
| `MarcarAsignadosAsync(ids, ct)` | I9: al crear la ruta |
| `MarcarPorAsignarAsync(ids, ct)` | I9: al cancelarla, desde la política |
| `ObtenerPorPacienteYFechasAsync(pacienteId, fechas, ct)` | `calendario.cancelado`: los paquetes del paciente en las fechas canceladas |
| `MarcarDescartadosAsync(ids, ct)` | El paquete deja de entregarse y ninguna ruta lo vuelve a tomar |
| `ConsultarAsync(fecha, estado?, ct)` | Alimenta `GetPaquetesRecibidosQuery` |

### 9.5 Serialización de los eventos de integración

| Aspecto | Regla | Dónde |
|---|---|---|
| Estilo de nombres | Cada productor conserva su estilo y los consumidores toleran los dos (M7). BC6 (.NET) publica en **camelCase** con enums como **string en mayúsculas** | `JsonEventos.Opciones` (`JsonSerializerDefaults.Web` + `JsonStringEnumConverter`) |
| Lectura | `paquetes.listos` en camelCase, sin distinguir mayúsculas (`contrato.cancelado` no se lee: se confirma sin efecto); `calendario.cancelado` en snake_case (`paciente_id`, `fechas_canceladas`) con `[JsonPropertyName]` | `PaquetesListosManejador`, `ContratoCanceladoManejador`, `CalendarioCanceladoManejador` |
| Marcas temporales | En UTC. `DomainEvent.OccuredOn` de Joseco (una sola `r`) usa `DateTime.Now`, hora local, así que **ningún evento de integración lo usa**: `fechaHora` de la constancia y de la incidencia se fija con el instante UTC del `TimeProvider` inyectado (D7) y la fila del outbox lleva `ocurrido_en` en UTC | handlers de confirmar y reportar, `OutboxIntegrationEventPublisher` |
| Convertidor de enums | `JsonStringEnumConverter` se registra en **dos lugares independientes**: `AddJsonOptions` de `Program.cs` (HTTP) y `JsonEventos` (mensajes). Sin el primero, un cuerpo `{"estado":"POR_ASIGNAR"}` se rechazaría con 400 antes de llegar al handler | `Program.cs`, `JsonEventos.cs` |
| Campos opcionales | Presentes con valor `null` (`coordenadasConfirmacion`, `urlFoto`): ningún campo del catálogo se omite | traductores (§8.3), tests de §15.3 |
| Identidad del mensaje | `message_id` = `Id` de la fila de `outbox_messages` (M4); el inbox lo usa como clave (M5) | `OutboxPublisherBackgroundService`, `ProcesadorMensajeIntegracion` |
| Correlación (H3) | Propiedad AMQP `correlation_id` = `correlation_id` de la fila (el de la petición o del mensaje que la originó); una fila anterior sin valor sale con su `message_id`. Al consumir, el `correlation_id` del mensaje (o su `message_id` si falta o no cumple `^[A-Za-z0-9._-]{1,64}$`) es el contexto del manejador (§21.8) | `ProcesadorOutbox`, `RabbitMqPublicador`, `ProcesadorMensajeIntegracion` |

---

## 10. Diseño CQRS

Una **carpeta por caso de uso** en `Application`, con el Command y su Handler juntos. Las queries son la excepción: el `record` vive en `Application` y su `IRequestHandler` en **`Infrastructure/Queries/`** (A2: Application no usa el ORM), porque necesita LINQ y EF Core directos.

### 10.1 Commands

| Command | Handler | Agregado que toca | HU | Invariantes que valida el handler | Evento resultante |
|---|---|---|---|---|---|
| `RegistrarRepartidorCommand` | `RegistrarRepartidorCommandHandler` | `Repartidor` (crea) | soporte | Ninguna de orquestación: las validaciones son del constructor de `Repartidor` y de `Vehiculo` | — |
| `ProcesarPaquetesListosCommand` | `ProcesarPaquetesListosCommandHandler` | **Ninguno** — read model | integración | Obligatoriedad de `pacienteId` y `contratoCateringId`; delega **I12** en el store | — |
| `RetirarEntregasCanceladasCommand` | `RetirarEntregasCanceladasCommandHandler` | Read model + `RutaEntrega` (retira paradas) | integración | Delega **I15** en el agregado; idempotente (§9.2.2) | `ParadasRetiradas`, y `RutaCancelada` si la ruta queda vacía |
| `CrearRutaCommand` | `CrearRutaCommandHandler` | `RutaEntrega` (crea) + `Repartidor` (muta) | HU-37 | **I2** (capacidad), **I9**, **I10**, **I11**. Delega I1 e I14 en el dominio | `RutaCreada` |
| `OptimizarRutaCommand` | `OptimizarRutaCommandHandler` | `RutaEntrega` | HU-38 | Ninguna: I3 e I8 viven íntegras en el agregado | `RutaOptimizadaGenerada` |
| `IniciarRutaCommand` | `IniciarRutaCommandHandler` | `RutaEntrega` | HU-39 | Ninguna: I3 vive en el agregado | `RutaIniciada` |
| `ConfirmarEntregaCommand` | `ConfirmarEntregaCommandHandler` | `RutaEntrega` | HU-40 | **Evidencia obligatoria** (`EVIDENCIA_ARCHIVO_REQUERIDO`) y válida (`EvidenciaArchivoValidator`: extensión `.jpg`, `.jpeg` o `.png` y 5 MB como máximo). Delega I4 e I5 en el dominio | `EntregaConfirmada` |
| `ReportarIncidenciaCommand` | `ReportarIncidenciaCommandHandler` | `RutaEntrega` | HU-41 | El archivo es opcional aquí, pero si llega se valida igual (`EvidenciaArchivoValidator`). Delega I4, I5 e I14 en el dominio | `IncidenciaEntregaRegistrada` |
| `CompletarRutaCommand` | `CompletarRutaCommandHandler` | `RutaEntrega` | cierre de HU-39 | Ninguna: I6 e I7 en el agregado; **I11 por política** | `RutaCompletada` |
| `CancelarRutaCommand` | `CancelarRutaCommandHandler` | `RutaEntrega` | soporte | Ninguna: I13 en el agregado; **I9 e I11 por políticas** | `RutaCancelada` |

Cada handler resuelve su agregado por repositorio y lanza `RUTA_NO_ENCONTRADA` o `REPARTIDOR_NO_ENCONTRADO` —ambos `NotFound` → 400 (D2.1)— si no existe, invoca **un único método del agregado** y confirma con `IUnitOfWork.CommitAsync`. Los comandos son `internal sealed record`: no forman parte de la API pública del ensamblado, se envían por MediatR desde el controller del mismo proceso.

**Entradas de los comandos que merecen comentario:**

- `OptimizarRutaCommand` lleva el **origen del recorrido desplegado en campos primitivos** —`Calle`, `Zona`, `Ciudad`, `Referencia?`, `Latitud`, `Longitud`— y el handler construye la `DireccionGeo` y las `Coordenadas`. Las validaciones de rango de coordenada y de texto obligatorio ocurren, por tanto, **en el dominio**, no en el comando.
- `ConfirmarEntregaCommand` y `ReportarIncidenciaCommand` llevan un `Stream? Archivo` y un `string? NombreArchivo`. Son los dos únicos comandos que transportan un stream, y la razón es que la evidencia es un archivo real (§18). El handler lo entrega a `IEvidenciaStorage` y solo después construye el Value Object con la URL resultante.
- `ConfirmarEntregaCommandHandler` comprueba `request.Archivo is null` **antes de cargar el agregado**: no tiene sentido ir a la base de datos para rechazar la petición.

### 10.2 Queries

Todas usan `AsNoTracking()` y devuelven **DTOs, nunca entidades de dominio** (§10.3).

| Query | Handler (`Infrastructure/Queries/`) | Entrada | DTO que devuelve | HU |
|---|---|---|---|---|
| `GetRepartidoresQuery` | `GetRepartidoresHandler` | `SoloDisponibles?` | `RepartidorDto[]` | soporte |
| `GetRepartidorByIdQuery` | `GetRepartidorByIdHandler` | `RepartidorId` | `RepartidorDto` (lo devuelve `POST /api/repartidores`) | soporte |
| `GetPaquetesRecibidosQuery` | `GetPaquetesRecibidosHandler` | `Fecha`, `Estado?` | `PaqueteRecibidoDto[]` | soporte |
| `GetRutaByIdQuery` | `GetRutaByIdHandler` | `RutaId` | `RutaDetalleDto` | soporte |
| `GetRutaDelDiaQuery` | `GetRutaDelDiaHandler` | `RepartidorId`, `Fecha` | `RutaDetalleDto` con paradas ordenadas | **HU-39** |
| `GetEstadoEntregasQuery` | `GetEstadoEntregasHandler` | `Fecha` | `EstadoEntregaDto[]` de todas las paradas del día | **HU-42** |
| `GetHistorialConstanciasQuery` | `GetHistorialConstanciasHandler` | `Desde`, `Hasta`, `PacienteId?`, `PacienteNombre?` | `HistorialConstanciaDto[]` de paradas resueltas | **HU-44** |
| `GetMapaRutaQuery` | `GetMapaRutaHandler` | `RutaId` | `string` con la página HTML del recorrido | HU-39 (demo) |
| `GetEvidenciaQuery` | `GetEvidenciaHandler` | `EvidenciaId` (texto), `SoloPropias`, `PacienteIdSolicitante?` | `EvidenciaArchivoDto` (bytes, `ContentType`, `Sha256`) | RN-16, S5 (§11.7) |

**Composición de los DTO principales:**

- `RutaDetalleDto`: `RutaId`, `RepartidorId`, `Fecha`, `Estado`, `Optimizada`, `DistanciaTotalKm`, `TiempoEstimadoMin`, `Paradas[]`, `FechaCreacion`, `FechaModificacion` (D8, §14.2.5).
- `ParadaDetalleDto`: `ParadaId`, `Orden`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `DireccionEntrega` (`DireccionGeoDto`), `Estado`, `Constancia?` (`ConstanciaEntregaDto`), `Incidencia?` (`IncidenciaEntregaDto`), `FechaCreacion`, `FechaModificacion`.
- `RepartidorDto` y `PaqueteRecibidoDto` llevan también `FechaCreacion` y `FechaModificacion`.
- `HistorialConstanciaDto`: `RutaId`, `ParadaId`, `PaqueteId`, `PacienteId`, `PacienteNombre`, `Fecha`, `Estado`, `Constancia?`, `Incidencia?`.
- `EstadoEntregaDto`: `RutaId`, `RepartidorId`, `ParadaId`, `PaqueteId`, `PacienteNombre`, `Estado`.

**`Optimizada` en el DTO es derivada, no leída.** El flag `_optimizada` es un campo privado mapeado como shadow property y no es accesible desde la consulta. El DTO lo deriva como «hay paradas y todas tienen `Orden >= 1`», que es cierto exactamente cuando `Optimizar` corrió. Es **información de presentación**: la garantía de I3 sigue viniendo del campo persistido, que sí se lee al materializar el agregado para un comando.

**`GetEstadoEntregasQuery` devuelve lista vacía si no hay rutas ese día.** No es un 404: la ausencia de rutas es un resultado válido de la pregunta «qué se está entregando hoy», y devolver 404 obligaría a todo cliente a tratar el caso normal como un error.

**`GetHistorialConstanciasQuery` filtra prioritariamente por `PacienteId`.** El filtro por nombre existe como comodidad de la mesa de reclamos —el administrador tiene delante a alguien que dice su nombre, no su GUID—, es una coincidencia parcial sin distinguir mayúsculas, y **no es la correlación oficial**: la respuesta a un reclamo formal se busca por identificador, por las cinco razones de §9.3. La query valida además `Desde <= Hasta` y lanza `RANGO_FECHAS_INVALIDO` (400) si no.

**Los mapeos a DTO se aplican después de materializar.** `QueryDtoMapper` opera sobre entidades ya traídas por `ToListAsync()`/`FirstOrDefaultAsync()`, **nunca dentro de un `Select()` traducido por EF Core**: el acceso a `.Value` de un id convertido y `enum.ToString()` no se traducen a SQL de forma confiable, y ese es el mismo error de los ids tipados (§5.3) manifestado en la proyección en vez de en el filtro.

**Las consultas sobre `RutaEntrega` cargan la colección con `Include("_paradas")` por string**, no por lambda, porque el backing field es privado.

### 10.3 Reglas de lectura

- Los handlers de query viven en `Infrastructure/Queries/` y el `record` de la query en `Application` (A2). Es la única excepción consciente al reparto de capas: Application define la pregunta e Infrastructure la responde con EF Core.
- Toda lectura usa `AsNoTracking()` y devuelve **DTOs**, nunca entidades de dominio.
- Las consultas comparan el id tipado completo, nunca `.Value` (§5.3), y los mapeos a DTO se aplican después de materializar (`QueryDtoMapper`).
- Las consultas sobre `RutaEntrega` cargan la colección con `Include("_paradas")` por string, porque el backing field es privado.
- Las fechas de auditoría y la `fechaHora` de la constancia y de la incidencia se convierten a UTC-4 al leer (`HoraBolivia`, §14.2.5, D8). El evento publicado conserva el instante en UTC.
- Las escrituras no usan estos handlers: pasan por el repositorio y el `UnitOfWork` (§14.4).

---

## 11. API REST

Convenciones comunes (A5, D2.1): controllers **finos** —arman el command o la query, lo envían por MediatR y devuelven el resultado—, rutas en plural y minúsculas, y el happy path responde siempre **`200 OK`, incluidos los POST de creación**. Los códigos distintos de 200 los produce **exclusivamente** el middleware al traducir un `DomainException` (§13). No hay CORS configurado.

**Estándar común de respuestas (A5, D2, D2.1).** Toda escritura responde **200 con el recurso tal como lo devuelve su lectura**: registrar un repartidor devuelve `RepartidorDto`, y crear una ruta y cada comando sobre ella o sobre sus paradas devuelven `RutaDetalleDto`, nunca un id suelto ni un cuerpo vacío. Toda respuesta es JSON en camelCase, salvo dos excepciones documentadas: el archivo de una evidencia (§11.7) y el mapa HTML (§11.3). Un id con buen formato que no existe responde **400** con el código de su entidad (`RUTA_NO_ENCONTRADA`, `REPARTIDOR_NO_ENCONTRADO`, `EVIDENCIA_NO_ENCONTRADA`); el **404** queda solo para un path que no existe (`RECURSO_NO_ENCONTRADO`). Las rutas no llevan restricciones `:guid`: un id mal formado en la ruta o en la query es **400** `ID_INVALIDO`.

**Autenticación y roles (S2, S3, S8).** El JWT lo emite el gateway y cada servicio lo vuelve a validar; la `FallbackPolicy` exige un usuario autenticado en todo endpoint salvo `GET /health`. El rol viaja en el claim `rol` y un token con más de un `rol` se queda sin roles (403).

| Controller | Roles |
|---|---|
| `RepartidoresController`, `PaquetesController`, `EntregasController`, `ConstanciasController` | `admin` |
| `RutasController` | `admin` y `repartidor` en el controller; `POST /api/rutas`, `optimizar`, `completar` y `cancelar`, solo `admin` |
| `ParadasController` | `admin`, `repartidor` |
| `EvidenciasController` | `admin`, `repartidor`, `paciente` (solo las evidencias de sus propias paradas, S4) |
| `GET /health` | anónimo |

**Pertenencia (S4).** Dos comprobaciones:

- **Paciente:** en `GET /evidencias/{evidenciaId}`, con el claim `paciente_id` que emite el gateway (§11.7).
- **Repartidor (R-9):** iniciar una ruta, confirmar o reportar una parada, y leer la ruta (`GET /api/rutas/{id}`), la del día (`GET /api/rutas?repartidorId=…`) o su mapa exigen que la ruta sea del repartidor del claim `repartidor_id`. El gateway emite ese claim después de que el admin vincula el usuario (`PUT /auth/usuarios/{usuario}/repartidor`).
  - El controller arma un `AccesoARuta` desde los claims (`AccesoARutaClaims`) y el handler lo verifica con `RepartidorId` de la ruta.
  - Sin claim o con una ruta ajena responde 403 `ACCESO_DENEGADO` (`AccesoDenegadoException`). La pertenencia se comprueba antes que la existencia: un id inexistente también da 403, así no se puede sondear qué rutas existen.
  - El admin no se filtra.

Siete controllers, todos en `Logistica.WebApi/Controllers/`.

### 11.1 Repartidores — `RepartidoresController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `POST` | `/api/repartidores` | `{ nombre, telefono, tipoVehiculo, placa, capacidadPaquetes }` | `RepartidorDto` del repartidor creado | **400** `REPARTIDOR_NOMBRE_REQUERIDO`, `REPARTIDOR_TELEFONO_REQUERIDO`, `VEHICULO_TIPO_REQUERIDO`, `VEHICULO_PLACA_REQUERIDA`, `VEHICULO_CAPACIDAD_INVALIDA` |
| `GET` | `/api/repartidores?disponibles=true` | — | `RepartidorDto[]` | — (lista vacía si no hay ninguno) |

El repartidor **nace disponible**. El parámetro `disponibles` es opcional: omitido devuelve todos, `true` filtra por `Disponible` (los que no tienen ruta activa).

### 11.2 Paquetes recibidos — `PaquetesController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `GET` | `/api/paquetes?fecha=2026-08-25&estado=POR_ASIGNAR` | — | `PaqueteRecibidoDto[]` | — |

`fecha` es obligatoria; `estado` es opcional y acepta `POR_ASIGNAR`, `ASIGNADO` o `DESCARTADO` **como string en mayúsculas**. Es la consulta que el administrador usa antes de crear una ruta, para saber qué queda por asignar.

### 11.3 Rutas — `RutasController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `POST` | `/api/rutas` | `{ fecha, repartidorId, paqueteIds[] }` | `RutaDetalleDto` de la ruta creada | **400** `I1_RUTA_SIN_PARADAS`, `I10_PAQUETES_FECHA_DISTINTA`, `REPARTIDOR_NO_ENCONTRADO` · **409** `I2_REPARTIDOR_NO_DISPONIBLE`, `I9_PAQUETE_YA_ASIGNADO`, `I11_REPARTIDOR_CON_RUTA_ACTIVA` |
| `POST` | `/api/rutas/{id}/optimizar` | `{ calle, zona, ciudad, referencia?, latitud, longitud }` | `RutaDetalleDto` | **400** `COORDENADAS_LATITUD_INVALIDA`, `COORDENADAS_LONGITUD_INVALIDA`, `DIRECCION_*_REQUERIDA`, `I8_ORDEN_PARADAS_INVALIDO`, `RUTA_NO_ENCONTRADA` · **409** `I3_RUTA_NO_PENDIENTE` |
| `POST` | `/api/rutas/{id}/iniciar` | — | `RutaDetalleDto` | **400** `RUTA_NO_ENCONTRADA` · **409** `I3_RUTA_NO_PENDIENTE`, `I3_RUTA_NO_OPTIMIZADA` |
| `POST` | `/api/rutas/{id}/completar` | — | `RutaDetalleDto` | **400** `RUTA_NO_ENCONTRADA`, `REPARTIDOR_NO_ENCONTRADO` (desde la política) · **409** `I6_PARADAS_PENDIENTES` |
| `POST` | `/api/rutas/{id}/cancelar` | `{ motivo }` | `RutaDetalleDto` | **400** `I13_MOTIVO_REQUERIDO`, `RUTA_NO_ENCONTRADA`, `REPARTIDOR_NO_ENCONTRADO` · **409** `I13_RUTA_NO_CANCELABLE` |
| `GET` | `/api/rutas/{id}` | — | `RutaDetalleDto` | **400** `RUTA_NO_ENCONTRADA` |
| `GET` | `/api/rutas?repartidorId={guid}&fecha=2026-08-25` | — | `RutaDetalleDto` con paradas ordenadas por `Orden` | **400** `RUTA_NO_ENCONTRADA` si ese repartidor no tiene ruta ese día |
| `GET` | `/api/rutas/{id}/mapa` | — | `text/html` con el recorrido dibujado | **400** `RUTA_NO_ENCONTRADA` |

**El origen del recorrido va en el cuerpo de `optimizar`, no en la ruta ni en configuración** (§5.7). El cuerpo es una dirección completa porque el dominio exige una `DireccionGeo` válida, no un par de coordenadas sueltas: la misma validación que protege a las paradas protege al origen.

**El mapa devuelve `text/html`, no JSON.** Es una página autocontenida con Leaflet y teselas de OpenStreetMap servidas desde CDN, sin claves de API: cabecera con ruta, repartidor, fecha, estado, distancia total y tiempo estimado; un marcador circular numerado con el `Orden` de cada parada, con popup de paciente, dirección y estado; y una polilínea que une las paradas en orden. Si la ruta aún no fue optimizada, todas las paradas tienen `Orden = 0` y se dibujan en orden de inserción: **el mapa es una lectura, no valida I3**. Es material de demostración de RN-15 y de README; no toca el dominio.

### 11.4 Paradas — `ParadasController`

Ruta base `api/rutas/{rutaId}/paradas/{paradaId}`, sin restricciones `:guid`: un id mal formado es **400** `ID_INVALIDO`. Son los **dos únicos endpoints `multipart/form-data`** del microservicio; todos los demás son JSON.

| Método | Ruta | Cuerpo (`multipart/form-data`) | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `POST` | `…/confirmar` | `tipo` (`FOTO` \| `FIRMA`), `archivo` (file, **obligatorio**), `receptorNombre`, `latitud?`, `longitud?` | `RutaDetalleDto` | **400** `EVIDENCIA_ARCHIVO_REQUERIDO`, `CONSTANCIA_RECEPTOR_REQUERIDO`, `EVIDENCIA_EXTENSION_NO_PERMITIDA`, `EVIDENCIA_TAMANO_EXCEDIDO`, `COORDENADAS_*_INVALIDA`, `PARADA_NO_ENCONTRADA`, `I5_CONSTANCIA_REQUERIDA`, `RUTA_NO_ENCONTRADA` · **409** `I4_TRANSICION_INVALIDA` |
| `POST` | `…/incidencia` | `motivo` (`MotivoIncidencia`), `descripcion`, `archivo?` (file, **opcional**) | `RutaDetalleDto` | **400** `INCIDENCIA_DESCRIPCION_REQUERIDA`, `EVIDENCIA_EXTENSION_NO_PERMITIDA`, `EVIDENCIA_TAMANO_EXCEDIDO`, `PARADA_NO_ENCONTRADA`, `I5_INCIDENCIA_REQUERIDA`, `RUTA_NO_ENCONTRADA` · **409** `I4_TRANSICION_INVALIDA` |

**La diferencia entre ambos es la obligatoriedad del archivo, y es una decisión de negocio, no una omisión.** Confirmar **exige** evidencia: una constancia sin prueba no resolvería el reclamo que RN-16 existe para resolver. Reportar la acepta **opcional**: si el paciente estaba ausente puede no haber literalmente nada que fotografiar, y bloquear el reporte por eso empujaría al repartidor a inventar una evidencia o, peor, a no reportar (§18).

El controller abre el stream del `IFormFile` con `request.Archivo?.OpenReadStream()` y lo pasa al command junto con el nombre original; el handler delega en `IEvidenciaStorage` y **solo entonces** construye el Value Object con la URL resultante.

**Dos trampas del binding multipart que la implementación resuelve explícitamente:**

1. **`decimal?` y la cultura del hilo.** El binding de formularios usa `CultureInfo.CurrentCulture`. En un host con cultura regional de coma decimal —`es-BO`, por ejemplo—, `-17.7654` se interpreta como un número fuera de rango en vez de como la latitud enviada, y el error aparece al cliente como una coordenada inválida que él no envió. `Program.cs` fija `CultureInfo.InvariantCulture` como cultura por defecto del hilo **en la primera línea del arranque**, antes de construir el `WebApplicationBuilder`.
2. **Los enums en `SCREAMING_SNAKE_CASE`.** El binding multipart de un enum **no pasa por `JsonStringEnumConverter`** sino por el model binder por defecto, que resuelve con `Enum.TryParse(..., ignoreCase: true)` contra el nombre del miembro. Por eso los miembros de `TipoConstancia` y `MotivoIncidencia` se declaran en C# con el nombre exacto del contrato (§5.5): un `motivo=DIRECCION_NO_ENCONTRADA` entrante coincide literalmente. Con miembros en PascalCase, ese valor —el motivo compuesto más frecuente— fallaría con una excepción no controlada y **500**.

### 11.5 Estado de entregas — `EntregasController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `GET` | `/api/entregas?fecha=2026-08-25` | — | `EstadoEntregaDto[]`, una fila por parada de todas las rutas del día | — (lista vacía si no hay rutas ese día) |

Es HU-42. Devuelve el estado en vivo: ruta, repartidor, parada, paquete, nombre del paciente y estado de la entrega.

### 11.6 Constancias — `ConstanciasController`

| Método | Ruta | Cuerpo | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `GET` | `/api/constancias?desde=&hasta=&pacienteId=&pacienteNombre=` | — | `HistorialConstanciaDto[]` de las paradas resueltas del período | **400** `RANGO_FECHAS_INVALIDO` |

Es HU-44 y la respuesta operativa a un reclamo. `desde` y `hasta` son obligatorias; `pacienteId` y `pacienteNombre` son filtros opcionales (§10.2).

### 11.7 Evidencias — `EvidenciasController` (S5)

| Método | Ruta | Roles | Respuesta 200 | Errores posibles |
|---|---|---|---|---|
| `GET` | `/evidencias/{evidenciaId}` | `admin`, `repartidor`, `paciente` (solo las de sus propias paradas) | El contenido de la evidencia, con su `Content-Type`, `ETag` = SHA-256 y `Cache-Control: private` · **304** si `If-None-Match` coincide | **401** sin token · **403** `ACCESO_DENEGADO` · **400** `ID_INVALIDO`, `EVIDENCIA_NO_ENCONTRADA` |

Las fotos y firmas son datos personales del paciente y son la constancia ante un reclamo (RN-16), así que **no se sirven como archivos estáticos públicos** (`UseStaticFiles` no aplica autorización): se sirven por un endpoint autorizado con **la URL** que devuelve `IEvidenciaStorage`, `/evidencias/{evidenciaId}`, que es la que viaja en `constancia.urlEvidencia` y en `incidencia.urlFoto` de los eventos de integración.

- **Identificador.** `evidenciaId` es el `Guid` de la fila de `evidencias` (§14.2.6) y se convierte con `TryParse`. Cualquier otro texto es **400** `ID_INVALIDO` («El identificador 'evidenciaId' no tiene un formato válido.»), el código genérico de D2.1, igual que cualquier otro id mal formado en la ruta.
- **Pertenencia del paciente.** El rol `paciente` solo ve la evidencia si la parada a la que pertenece (`evidencias.parada_id`) es suya: su claim `paciente_id` debe ser igual al `PacienteId` de la parada. Si el token de paciente no trae `paciente_id`, o la parada es de otro paciente, responde **403** `ACCESO_DENEGADO`, el mismo código y mensaje que un rol sin permiso (D2.1): un 403 no dice qué regla lo denegó. El claim lo emite el gateway (S4).
- **Inexistente.** Si no existe la evidencia o su parada, **400** `EVIDENCIA_NO_ENCONTRADA` (D2.1: el 404 es solo para un path inexistente). Para el rol `paciente` se comprueba primero la pertenencia, así que no se puede sondear qué evidencias existen.
- **Caché.** La fila es inmutable, así que su SHA-256 es un `ETag` fuerte: el navegador revalida con `If-None-Match` y recibe **304** sin volver a descargar la imagen. `Cache-Control: private` impide que un proxy compartido guarde un dato personal.
- **Dos lecturas.** El handler lee primero los metadatos y el `paciente_id` de la parada, sin el contenido; solo si el acceso está permitido carga los bytes. Una petición denegada nunca saca la imagen de la base.

**No hay carpeta de evidencias en disco**: `docker-compose.yml` no monta ningún volumen para ellas; viven en PostgreSQL.

### 11.8 Integración entrante — sin endpoint HTTP

BC6 no expone endpoints de integración (A4): los eventos llegan por RabbitMQ y los atiende `ConsumidorEventosIntegracion` (§21.3).

`PaquetesListosParaEntrega`, el record que declara `Application/IntegrationEvents/`, es **a la vez el contrato del evento y el tipo al que `PaquetesListosManejador` deserializa el mensaje**: no hay una traducción intermedia donde un campo pueda perderse en silencio. La idempotencia (I12) y el inbox están en §9.3.

### 11.9 Formato del cuerpo de error

Todo `DomainException` se traduce una sola vez, en `ExceptionHandlingMiddleware`, a este cuerpo:

```json
{ "codigo": "I11_REPARTIDOR_CON_RUTA_ACTIVA", "mensaje": "El repartidor ya tiene una ruta activa" }
```

La traducción de `Error.Type` a HTTP:

| `ErrorType` | HTTP |
|---|---|
| `Validation`, `Failure` | 400 |
| `NotFound` | **400** (D2.1: el 404 es solo para un path inexistente) |
| `Conflict` | 409 |
| `Problem` | 409 (no se usa en BC6; nunca 422) |

**Regla común D2: ninguna entrada realista del cliente produce un 500, y todo error lleva `{codigo, mensaje}`.** `ExceptionHandlingMiddleware` traduce, en este orden:

| Excepción | HTTP | `codigo` |
|---|---|---|
| `DomainException` | según su `ErrorType` (tabla de arriba) | el del catálogo |
| `AccesoDenegadoException` | 403 | `ACCESO_DENEGADO` (D2.1), el mismo de un rol sin permiso |
| Cuerpo demasiado grande (`BadHttpRequestException` 413, `InvalidDataException` del formulario multipart) | 413 | `SOLICITUD_DEMASIADO_GRANDE` |
| Otra `BadHttpRequestException` (cuerpo ilegible) | 400 | `SOLICITUD_INVALIDA` |
| `ArgumentException` (`Entity(Guid.Empty)` de Joseco) | 400 | `VALOR_INVALIDO`, sin el texto de la excepción |
| `DbUpdateConcurrencyException` | 409 | `CONFLICTO_DE_CONCURRENCIA` |
| `DbUpdateException` por unicidad o FK | 409 | `CONFLICTO_DE_DATOS`; o `I11_REPARTIDOR_CON_RUTA_ACTIVA` si es el índice `UX_rutas_repartidor_activa` |
| `DbUpdateException` por texto o número fuera de rango | 400 | `DATO_FUERA_DE_RANGO` |
| Base de datos inalcanzable (`NpgsqlException` transitoria, `TimeoutException`) | **503** | `SERVICIO_NO_DISPONIBLE` |
| Cualquier otra | **500** | `ERROR_INTERNO`, con mensaje fijo y sin el texto de la excepción |

El 500 residual queda solo para un bug real del servidor, y los tests comprueban que ninguna entrada realista lo alcanza. También responden con `{codigo, mensaje}`:

- un id mal formado en la ruta o en la query: 400 `ID_INVALIDO`, y un cuerpo que no enlaza: 400 `SOLICITUD_INVALIDA`, desde `InvalidModelStateResponseFactory`;
- un path inexistente, un método no permitido o un tipo de contenido no soportado: 404 `RECURSO_NO_ENCONTRADO`, 405 `METODO_NO_PERMITIDO` y 415 `TIPO_DE_CONTENIDO_NO_SOPORTADO`, desde `UseStatusCodePages` (con `SuppressMapClientErrors`, nunca un `ProblemDetails`);
- la falta de token: 401 `NO_AUTENTICADO`;
- un rol insuficiente: 403 `ACCESO_DENEGADO`, desde los eventos `OnChallenge` y `OnForbidden` de JwtBearer.

**Los códigos y mensajes genéricos son los del catálogo común** (D2.1), idénticos en todos los servicios: viven en `WebApi/Middleware/ErroresGenericos.cs`. **Seguridad (S8):** la `FallbackPolicy` exige un usuario autenticado en todo endpoint que no se declare anónimo (solo `/health`), y un token con más de un claim `rol` se queda sin roles en `OnTokenValidated`, así que todo endpoint con roles responde 403, igual que el gateway.

**`ArgumentException` → 400 `VALOR_INVALIDO`.** Existe por una razón concreta: `Joseco.DDD.Core.Abstractions.Entity(Guid id)` lanza `ArgumentException` con `Guid.Empty` y el paquete no se puede modificar; sin esa rama, un identificador vacío saldría como 500. No es una licencia para lanzar excepciones nativas desde código propio (§13.4). Una respuesta 500 `ERROR_INTERNO` significa siempre un fallo no previsto por el diseño: un bug, nunca una regla de negocio.

**Swagger** queda expuesto en `/swagger` solo en `Development`. Las migraciones se aplican al arrancar en `Development` o con `Database:MigrarAlArrancar=true` (§14.4).

### 11.10 Salud — `GET /health`

Anónimo (H2). Comprueba la base (`baseDeDatos`, `AddDbContextCheck`) y el broker (`broker`, `RabbitMqHealthCheck`, con timeout de 3 s) y responde el JSON común de todos los servicios, con `200` si todo está `DISPONIBLE` y `503` si algún componente está `NO_DISPONIBLE`:

```json
{ "estado": "DISPONIBLE", "componentes": [ { "nombre": "baseDeDatos", "estado": "DISPONIBLE" }, { "nombre": "broker", "estado": "DISPONIBLE" } ] }
```

No expone descripciones ni excepciones. Es el health check que Consul consulta (H1).

---

## 12. Flujos principales

Los tres flujos que se demuestran en la defensa. El tercero incluye el camino que retroalimenta a BC4, y el segundo incluye un **camino negativo** completo: una invariante que rechaza.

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
    RREP-->>CRH: Repartidor o null
    Note over CRH: null da 400 REPARTIDOR_NO_ENCONTRADO
    CRH->>RREP: TieneRutaActivaAsync repartidorId
    RREP-->>CRH: false
    Note over CRH: true da 409 I11_REPARTIDOR_CON_RUTA_ACTIVA
    CRH->>STORE: ObtenerPorAsignarAsync sin filtrar fecha
    STORE-->>CRH: pool completo POR_ASIGNAR
    Note over CRH: ausente da 409 I9 · fecha distinta da 400 I10
    CRH->>CRH: repartidor.TieneCapacidadPara n
    Note over CRH: false da 409 I2_REPARTIDOR_NO_DISPONIBLE
    CRH->>RUTA: Crear fecha, repartidorId, paquetesParaRuta
    RUTA->>RUTA: una ParadaEntrega por paquete · Orden 0 · PENDIENTE
    RUTA-->>CRH: ruta con evento RutaCreada
    CRH->>CRH: repartidor.AsignarRuta · Disponible false
    CRH->>STORE: MarcarAsignadosAsync paqueteIds
    CRH->>UOW: CommitAsync
    UOW->>UOW: publica RutaCreada y luego SaveChanges
    API-->>ADM: 200 con RutaDetalleDto

    ADM->>API: POST /api/rutas/{id}/optimizar con el origen
    API->>ORH: OptimizarRutaCommand
    ORH->>RUTA: Optimizar origen
    RUTA->>RUTA: vecino mas cercano sobre haversine
    RUTA->>RUTA: asigna Orden 1..n · guard de I8
    RUTA->>RUTA: DistanciaTotalKm y TiempoEstimadoMin
    RUTA-->>ORH: evento RutaOptimizadaGenerada
    ORH->>UOW: CommitAsync
    UOW->>PUB: RutaOptimizadaGeneradaIntegrationEvent
    Note over PUB: ruta.optimizada · fila de outbox (M4)
    API-->>ADM: 200
```

**El orden de las comprobaciones en `CrearRutaCommandHandler` es deliberado**: repartidor existe → sin ruta activa → paquetes disponibles y de la fecha correcta → capacidad → creación. Se valida de lo más barato y más externo a lo más específico, para que **el error devuelto sea siempre la causa raíz y no una consecuencia**. Si se comprobara la capacidad antes que la existencia de los paquetes, un lote con un paquete ya asignado y un repartidor pequeño devolvería «sin capacidad» cuando el problema real es otro.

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
        Note over REP,BC1: CAMINO FELIZ — la ruta esta EN_CAMINO y la parada sin resolver
        REP->>API: POST .../confirmar multipart con archivo
        API->>CEH: ConfirmarEntregaCommand
        CEH->>CEH: Archivo is null
        Note over CEH: se comprueba ANTES de tocar el repositorio
        CEH->>EVI: GuardarAsync stream, paradaId, nombre
        EVI->>EVI: agrega la fila de evidencias al DbContext, sin guardar
        EVI-->>CEH: /evidencias/evidenciaId
        CEH->>CEH: construye Coordenadas si llegaron lat y lon
        CEH->>CEH: new ConstanciaEntrega UtcNow, tipo, url, receptor, coords
        CEH->>RUTA: ConfirmarEntrega paradaId, constancia
        RUTA->>RUTA: Estado es EN_CAMINO · I4
        RUTA->>RUTA: BuscarParada paradaId
        RUTA->>PARADA: ConfirmarEntrega constancia
        PARADA->>PARADA: EstaResuelta false · I4
        PARADA->>PARADA: Estado ENTREGADO · Constancia asignada · Incidencia anulada · I5
        RUTA-->>CEH: evento EntregaConfirmada
        CEH->>UOW: CommitAsync
        UOW->>PUB: EntregaConfirmadaIntegrationEvent
        PUB-->>BC1: entrega.confirmada con pacienteId sin transformar
        Note over BC1: historial de entregas del paciente (R-4) · habilitaria HU-43
        API-->>REP: 200
    end

    rect rgb(240, 220, 220)
        Note over REP,PARADA: CAMINO NEGATIVO — la misma parada, ya resuelta
        REP->>API: POST .../confirmar sobre la misma parada
        API->>CEH: ConfirmarEntregaCommand
        CEH->>EVI: GuardarAsync
        EVI-->>CEH: url del segundo archivo
        CEH->>RUTA: ConfirmarEntrega paradaId, constancia
        RUTA->>PARADA: ConfirmarEntrega constancia
        PARADA--xRUTA: DomainException I4_TRANSICION_INVALIDA
        RUTA--xCEH: propaga
        Note over CEH,UOW: NO se llama a CommitAsync · nada se persiste
        API-->>REP: 409 codigo I4_TRANSICION_INVALIDA
    end
```

**Dos cosas que este diagrama hace explícitas y que hay que poder defender.**

La primera: la evidencia se registra **antes** de que el dominio valide, porque la URL hace falta para construir la constancia. Pero `PostgresEvidenciaStorage` solo agrega la fila al `DbContext`: en el camino negativo no hay `CommitAsync` y **no queda ninguna evidencia guardada**: con la evidencia en la misma transacción que el agregado, no puede quedar un archivo huérfano. Lo prueba `EvidenciasTests.Confirmar_parada_ya_confirmada_devuelve_409_y_no_guarda_otra_evidencia`.

La segunda: **la evidencia de una entrega ya confirmada es inmutable**. El segundo intento no sobrescribe la constancia: la rechaza. Eso es lo que convierte a `GET /api/constancias` en una prueba y no en un registro editable, y es exactamente lo que el caso de estudio pedía cuando decía que «no se tienen constancias de las entregas».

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
        Note over RIH: urlFoto queda en null · es opcional aqui
    end
    RIH->>RIH: new IncidenciaEntrega UtcNow, motivo, descripcion, urlFoto
    RIH->>RUTA: ReportarIncidencia paradaId, incidencia
    RUTA->>RUTA: Estado es EN_CAMINO · I4
    RUTA->>PARADA: ReportarIncidencia incidencia
    PARADA->>PARADA: Estado NO_ENTREGADO · Incidencia asignada · Constancia anulada · I5
    RUTA->>RUTA: lee ContratoCateringId DE LA PARADA · I14
    Note over RUTA: nunca es un parametro ni una consulta a otro microservicio
    RUTA-->>RIH: evento IncidenciaEntregaRegistrada
    RIH->>UOW: CommitAsync
    UOW->>PIH: publica el evento de dominio por MediatR
    PIH->>PIH: aplana RutaId, ParadaId, PacienteId, ContratoCateringId a Guid
    PIH->>PUB: IncidenciaEntregaRegistradaIntegrationEvent
    PUB-->>BC1: incidencia_entrega.registrada · BC1 la registra en log
    PUB-->>BC4: incidencia_entrega.registrada · contratoCateringId intacto
    Note over BC4: BC4 aplica RN-23 · solo PAQUETE_DANADO es imputable
    BC4->>BC4: repone un dia al final del calendario de ese contrato
    Note over BC4: idempotente por paradaId · un fallo repone un solo dia
    API-->>REP: 200
```

**Lo que este flujo demuestra es precisamente lo que BC6 *no* hace.** No decide si `PAQUETE_DANADO` es imputable a la empresa (hoy BC4 solo repone ese motivo); no busca el contrato del paciente; no consulta a BC4 para nada. Registra el motivo tal como lo reportó el repartidor y devuelve el `contratoCateringId` que ya traía consigo desde `PaquetesListosParaEntrega`. La decisión de reponer es de BC4 y RN-23, y por eso BC4 puede cambiar mañana qué motivos son imputables sin que BC6 se entere ni se despliegue.

**La idempotencia de la reposición descansa en `paradaId`** (catálogo §5). BC6 garantiza estructuralmente que no puede emitir dos `IncidenciaEntregaRegistrada` con el mismo `paradaId`, porque I4 impide resolver dos veces la misma parada. Es la razón por la que BC4 puede contar incidencias sin deduplicar por su cuenta.


### 12.4 El algoritmo de optimización de ruta, paso a paso — RN-15, HU-38, I8

El mecanismo que hay detrás del paso «optimizar» de §12.1. Es **la heurística del vecino más cercano (*nearest neighbour*) sobre distancia haversine**, implementada **dentro del agregado** en `RutaEntrega.Optimizar(origen)`. Determinista, sin dependencias externas y sin ninguna llamada de red.

#### Distancia entre dos puntos

`DireccionGeo.DistanciaHasta(otra)` implementa la fórmula haversine sobre una esfera de radio `R = 6371 km`:

```
φ₁ = rad(lat₁)              φ₂ = rad(lat₂)
Δφ = rad(lat₂ − lat₁)       Δλ = rad(lon₂ − lon₁)

a = sin²(Δφ/2) + cos(φ₁) · cos(φ₂) · sin²(Δλ/2)
d = 2R · asin(√a)                                   → kilómetros
```

Las coordenadas se guardan como `decimal` —precisión exacta para persistir— y se convierten a `double` para la trigonometría, devolviendo el resultado de nuevo como `decimal`. La forma `2R·asin(√a)` se prefiere a la equivalente `2R·atan2(√a, √(1−a))` por ser más corta y numéricamente estable para las distancias urbanas que maneja el sistema.

#### El cálculo del recorrido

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

#### Ficha técnica del algoritmo

| Aspecto | Definición |
|---|---|
| **Entrada** | La colección `_paradas` del agregado —cada una con su `DireccionGeo` y sus `Coordenadas` obligatorias— más un `origen` de tipo `DireccionGeo` que llega como parámetro del comando |
| **Punto de partida** | El `origen` **explícito**: la sede o el depósito desde donde el repartidor sale. **No** es la primera parada de la colección, y esa distinción importa: partir de la primera parada haría que el resultado dependiera del orden de inserción de los paquetes, que es arbitrario (D-02, §19.1) |
| **Criterio de selección** | En cada paso, la parada **aún no visitada** cuya distancia haversine al punto actual sea mínima. El punto actual es el origen en la primera iteración y la última parada asignada en las siguientes |
| **Criterio de desempate** | El del `OrderBy` de LINQ, que es **estable**: ante dos distancias idénticas gana la parada que aparezca antes en `_paradas`. Es determinista y por eso los tests son reproducibles |
| **Salida** | `Orden = 1..n` asignado a cada parada, `DistanciaTotalKm` y `TiempoEstimadoMin` recalculados, `_optimizada = true`, y un `RutaOptimizadaGenerada` con las paradas ya ordenadas |
| **Complejidad temporal** | **O(n²)** — `n` iteraciones del bucle, y en cada una un recorrido lineal de las pendientes buscando el mínimo. Con `n ≤ 20`, que es el tamaño real de una ruta urbana de reparto, son como mucho 400 evaluaciones de haversine: microsegundos |
| **Complejidad espacial** | **O(n)** — una lista de pendientes que se vacía |
| **Determinismo** | Total. Sin aleatoriedad, sin red, sin reloj, sin estado externo. La misma entrada produce siempre la misma salida, que es lo que permite el test de Santa Cruz |
| **Repetibilidad** | `Optimizar` puede ejecutarse varias veces mientras la ruta siga `PENDIENTE`, típicamente con otro origen, y **recalcula desde cero**: reasigna el orden de todas las paradas sin conservar nada de la ejecución anterior. Cada ejecución emite su propio evento. Una vez iniciada la ruta, el orden queda congelado por I3 |

**Constantes reales del agregado:**

| Constante | Valor | Dónde vive | Significado |
|---|---|---|---|
| `VelocidadPromedioKmh` | `30m` | `RutaEntrega` | Velocidad media de circulación urbana asumida |
| `MinutosPorParada` | `5` | `RutaEntrega` | Tiempo fijo de servicio en cada parada: estacionar, entregar, registrar la constancia |
| `RadioTierraKm` | `6371.0` | `DireccionGeo` | Radio medio terrestre |

**Qué se recalcula y qué no.** Cada ejecución recalcula las tres cosas: el orden de todas las paradas, la distancia total y el tiempo estimado. La **distancia total es la suma del tramo `origen → primera parada` más todos los tramos entre paradas consecutivas**, y **no incluye el retorno al origen**, porque el repartidor termina su jornada en la última entrega y no vuelve al depósito con el vehículo cargado (§5.7). El tiempo suma el traslado y el servicio de todas las paradas.

#### Ejemplo verificable con coordenadas reales

Es el caso del test `Optimizar_con_paradas_reales_de_Santa_Cruz_produce_el_orden_esperado`, y es el que se demuestra en la defensa:

| Punto | Coordenadas | Orden de inserción | **Orden calculado** |
|---|---|---|---|
| Plaza 24 de Septiembre (origen) | `-17.7833, -63.1821` | — | — |
| Aeropuerto Viru Viru | `-17.6448, -63.1354` | 1.º | **3** |
| Parque Urbano Germán Busch | `-17.7476, -63.1614` | 2.º | **2** |
| Terminal Bimodal | `-17.7719, -63.1636` | 3.º | **1** |

Resultado: `DistanciaTotalKm ≈ 16.8` y `TiempoEstimadoMin = 49`.

El orden de inserción es **exactamente el inverso** del resultado, y eso es deliberado: el test solo pasa si el algoritmo elige de verdad por distancia y no por el orden en que llegaron los paquetes. El aeropuerto queda tan lejos del centro que nunca puede ser el más cercano hasta que no queda otra opción, que es también la ilustración de la limitación conocida de la heurística.

#### Qué se descartó y por qué

**Se descartó resolver el TSP de forma exacta.** El problema es formalmente un *Travelling Salesman Problem* abierto. Resolverlo de forma exacta con programación dinámica de **Held-Karp** cuesta `O(2ⁿ · n²)` en tiempo y `O(2ⁿ · n)` en memoria: para 15 paradas son ya decenas de millones de estados, y pasadas unas 20 se vuelve inviable en una petición HTTP. La alternativa exacta por **programación lineal entera** con un solver externo tiene el mismo problema por otra vía: introduce una dependencia de librería —o de servicio— **dentro del dominio**, que es justamente lo que §5.7 argumenta que no debe ocurrir. Y el beneficio es marginal: para rutas urbanas de 5 a 20 paradas, la diferencia práctica entre el vecino más cercano y el óptimo son unos pocos minutos de recorrido, sobre un tiempo estimado que ya asume una velocidad media plana de 30 km/h.

**Se descartó una API externa de ruteo** —OSRM, OpenRouteService, Google Directions—, que además consideraría **calles reales, sentidos de circulación y tráfico**, cosa que la distancia en línea recta ignora por completo. Es la alternativa que produciría mejores rutas y hay que reconocerlo. Se descarta por cuatro costes concretos: introduce **una llamada de red en el camino crítico** de una operación de negocio —si el proveedor está caído, no se puede rutear el día—; exige **una clave de API** y por tanto un secreto que gestionar y una cuenta que facturar; convierte un cálculo determinista en uno **no reproducible**, porque la respuesta depende del tráfico del momento y los tests numéricos dejarían de poder verificarse a mano; y **acopla el dominio a un servicio externo**, obligando a sacar el algoritmo del agregado o a inyectar un cliente HTTP en él.

**Se descartó una heurística de mejora local** del tipo 2-opt aplicada sobre el resultado del vecino más cercano, que corregiría precisamente la limitación conocida —un último tramo largo hacia una parada que quedó «atrás»— a cambio de otro `O(n²)` por iteración. Se descarta por alcance: el enunciado pide «determinar las rutas de entrega» a partir de la geolocalización, no minimizarlas de forma óptima, y añadir una segunda fase de optimización complica el test numérico verificable a mano que hoy es la mejor garantía de que el algoritmo funciona.

**Limitación conocida y aceptada.** El vecino más cercano puede dejar para el final una parada que quedó atrás, produciendo un último tramo largo. El caso de Santa Cruz lo ilustra —el aeropuerto queda de último y ese tramo domina la distancia total— sin que importe operativamente: la ruta sigue siendo recorrible y el orden sigue teniendo sentido geográfico, que es lo que RN-15 pide.

**Y la razón de fondo por la que la heurística puede vivir dentro del agregado con confianza:** es **determinista**, y por tanto testeable con casos numéricos concretos verificables a mano. Un algoritmo que solo se pudiera comprobar «a ojo» no tendría sitio en una capa de dominio que se defiende con tests.

---

## 13. Catálogo de errores

Nomenclatura `<INVARIANTE>_<SLUG_EN_MAYUSCULAS>` (D2.1). Todos se lanzan como `DomainException(Error)` y el middleware traduce el `ErrorType` a HTTP una sola vez (§11.9).

**Regla de `ErrorType` aplicada aquí, que es la pregunta más probable de la defensa.** `PARADA_NO_ENCONTRADA` la lanza el propio agregado `RutaEntrega` cuando el `paradaId` recibido no corresponde a ninguna parada **dentro de sus límites**: es una **precondición del comando sobre el agregado**, no una búsqueda de repositorio, y por eso es `Validation` → **400**, nunca `NotFound`. `RUTA_NO_ENCONTRADA` y `REPARTIDOR_NO_ENCONTRADO` sí son búsquedas de la **raíz** del agregado por repositorio, y por eso son `NotFound`. Por D2.1 un `NotFound` también responde **400** (el 404 queda para un path inexistente), pero el `ErrorType` sigue distinguiendo la búsqueda de raíz de la precondición del comando. La regla D2 fija esta distinción y advierte de no copiar el `ErrorType` de un código «parecido».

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
| `I9_PAQUETE_YA_ASIGNADO` | Uno o más paquetes ya están asignados a otra ruta | `Conflict` | 409 | `CrearRutaCommandHandler` — **Application** | I9 |
| `I10_PAQUETES_FECHA_DISTINTA` | Todos los paquetes de la ruta deben corresponder a la misma fecha de entrega | `Validation` | 400 | `CrearRutaCommandHandler` — **Application** | I10 |
| `I11_REPARTIDOR_CON_RUTA_ACTIVA` | El repartidor ya tiene una ruta activa | `Conflict` | 409 | `CrearRutaCommandHandler` — **Application** | I11 |
| `I13_RUTA_NO_CANCELABLE` | La ruta solo puede cancelarse desde pendiente o en camino | `Conflict` | 409 | `RutaEntrega.Cancelar` — **Domain** | I13 |
| `I13_MOTIVO_REQUERIDO` | El motivo de cancelación es obligatorio | `Validation` | 400 | `RutaEntrega.Cancelar` — **Domain** | I13 |
| `I15_RUTA_NO_PENDIENTE_PARA_RETIRO` | Solo se pueden retirar paradas de una ruta pendiente | `Conflict` | 409 | `RutaEntrega.RetirarParadas` — **Domain** | I15 |
| `I15_MOTIVO_REQUERIDO` | El motivo del retiro de paradas es obligatorio | `Validation` | 400 | `RutaEntrega.RetirarParadas` — **Domain** | I15 |

**I7 e I12 no tienen código de error y eso es correcto.** I7 no rechaza nada: **decide** el estado final entre `COMPLETADA` y `CON_INCIDENCIAS`. I12 tampoco: el duplicado se **ignora** y la respuesta es 200, porque una idempotencia que devolviera error obligaría al emisor a distinguir «ya lo tenía» de «falló», que es justo lo que la idempotencia existe para evitar.

### 13.2 Errores de búsqueda y de lectura

| Código | Mensaje | `ErrorType` | HTTP | Dónde se lanza | Invariante |
|---|---|---|---|---|---|
| `RUTA_NO_ENCONTRADA` | No se encontró la ruta solicitada | `NotFound` | 400 | Los seis handlers de comando sobre rutas — **Application**; `GetRutaByIdHandler`, `GetRutaDelDiaHandler`, `GetMapaRutaHandler` — **Infrastructure/Queries** | — (búsqueda de raíz) |
| `REPARTIDOR_NO_ENCONTRADO` | No se encontró el repartidor solicitado | `NotFound` | 400 | `CrearRutaCommandHandler` y las dos políticas de liberación — **Application** | — (búsqueda de raíz) |
| `PARADA_NO_ENCONTRADA` | La parada indicada no pertenece a esta ruta | `Validation` | **400** | `RutaEntrega.BuscarParada` — **Domain** | — (precondición del comando) |
| `RANGO_FECHAS_INVALIDO` | La fecha 'desde' no puede ser posterior a la fecha 'hasta' | `Validation` | 400 | `GetHistorialConstanciasHandler` — **Infrastructure/Queries** | — |
| `EVIDENCIA_ARCHIVO_REQUERIDO` | El archivo de evidencia es obligatorio para confirmar la entrega | `Validation` | 400 | `ConfirmarEntregaCommandHandler` — **Application** | RN-16 |
| `EVIDENCIA_EXTENSION_NO_PERMITIDA` | La extensión del archivo de evidencia no está permitida | `Validation` | 400 | `EvidenciaArchivoValidator`, desde los handlers de confirmar y reportar — **Application** | RN-16 (D-09) |
| `EVIDENCIA_TAMANO_EXCEDIDO` | El archivo de evidencia excede el tamaño máximo permitido | `Validation` | 400 | `EvidenciaArchivoValidator` — **Application** | RN-16 (D-09) |
| `EVIDENCIA_NO_ENCONTRADA` | No se encontró la evidencia solicitada | `NotFound` | 400 | `GetEvidenciaHandler` — **Infrastructure/Queries** | S5 (§11.7) |
| `PAQUETE_LISTO_PACIENTE_ID_REQUERIDO` | El pacienteId del paquete es obligatorio | `Validation` | 400 | `ProcesarPaquetesListosCommandHandler` — **Application** | I14 |
| `PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` | El contratoCateringId del paquete es obligatorio | `Validation` | 400 | `ProcesarPaquetesListosCommandHandler` — **Application** | I14 |

`REPARTIDOR_NO_ENCONTRADO` lanzado **desde una política** produce un 400 en una petición donde el cliente no pidió ningún repartidor —`POST /api/rutas/{id}/completar`—. Es deliberado (§8.2): es una referencia interna rota y el diseño prefiere fallar ruidosamente antes que dejar a alguien inexistente marcado como ocupado para siempre.

### 13.3 Errores de validación de Value Objects

| Código | Mensaje | `ErrorType` | HTTP | Dónde se lanza |
|---|---|---|---|---|
| `ID_INVALIDO` | El identificador '{campo}' no tiene un formato válido. | `Validation` | 400 | `TypedIdValidator.Validar(id, campo)`, desde cualquier `From(Guid)` — **Domain**; y `GetEvidenciaHandler` — **Infrastructure/Queries** — cuando `evidenciaId` no es un `Guid` (§11.7). Es el código genérico de D2.1, el mismo de un id mal formado en la ruta |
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

**Los mensajes se declaran en español con tilde** —`"El repartidor no está disponible"`— y así viajan en el cuerpo de la respuesta (D2.1).

**Los errores catalogados en `RutaErrors` que solo se lanzan fuera del agregado** —`I9`, `I10`, `I11`, la mitad de capacidad de `I2`, `EVIDENCIA_*`, `RANGO_FECHAS_INVALIDO`, `RUTA_NO_ENCONTRADA`— están declarados en Domain para **reutilizar el mismo `Error` desde ambas capas**, no porque el agregado los garantice (§6.2).

---

## 14. Persistencia

PostgreSQL 16, base `logistica_db`, EF Core 10 con `Npgsql.EntityFrameworkCore.PostgreSQL`. **Siete tablas y ninguna columna `jsonb`**: las cuatro del modelo (`rutas`, `paradas_entrega`, `repartidores`, `paquetes_recibidos`), `evidencias` (§14.2.6) y las de mensajería `outbox_messages` y `eventos_procesados` (M4, M5, §21), que el diagrama omite.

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
        uuid repartidor_id "ValueConverter de RepartidorId"
        text estado "EstadoRuta como string"
        numeric distancia_total_km "calculada por Optimizar"
        integer tiempo_estimado_min "calculada por Optimizar"
        boolean optimizada "shadow property _optimizada · I3"
    }

    paradas_entrega {
        uuid id PK "ValueGeneratedNever"
        uuid ruta_id FK "shadow FK · NOT NULL · cascade"
        uuid paquete_id "ValueConverter de PaqueteId · RN-17"
        uuid paciente_id "ValueConverter de PacienteId · I14"
        text paciente_nombre "solo presentacion"
        uuid contrato_catering_id "ValueConverter de ContratoId · I14 · RN-23"
        integer orden "0 hasta que se optimiza · I8"
        text estado "EstadoEntrega como string"
        text direccion_calle "OwnsOne DireccionGeo"
        text direccion_zona "OwnsOne DireccionGeo"
        text direccion_ciudad "OwnsOne DireccionGeo"
        text direccion_referencia "nullable"
        numeric direccion_latitud "OwnsOne Coordenadas · RN-15"
        numeric direccion_longitud "OwnsOne Coordenadas · RN-15"
        text constancia_tipo "OwnsOne opcional 0..1 · nullable"
        text constancia_url_evidencia "nullable · RN-16"
        text constancia_receptor_nombre "nullable · RN-16"
        timestamptz constancia_fecha_hora "nullable · RN-16"
        numeric constancia_confirmacion_latitud "opcional dentro de opcional"
        numeric constancia_confirmacion_longitud "opcional dentro de opcional"
        text incidencia_motivo "OwnsOne opcional 0..1 · nullable"
        text incidencia_descripcion "nullable"
        text incidencia_url_foto "nullable"
        timestamptz incidencia_fecha_hora "nullable"
    }

    repartidores {
        uuid id PK "ValueGeneratedNever"
        text nombre "obligatorio"
        text telefono "obligatorio"
        text vehiculo_tipo "OwnsOne Vehiculo"
        text vehiculo_placa "OwnsOne Vehiculo"
        integer vehiculo_capacidad_paquetes "I2"
        boolean disponible "nace true · I11"
    }

    paquetes_recibidos {
        uuid paquete_id PK "clave natural de idempotencia · I12"
        uuid paciente_id "Guid plano · read model"
        text paciente_nombre "solo presentacion"
        uuid contrato_catering_id "transportado sin interpretar"
        text direccion_calle "OwnsOne DireccionGeo"
        text direccion_zona "OwnsOne DireccionGeo"
        text direccion_ciudad "OwnsOne DireccionGeo"
        text direccion_referencia "nullable"
        numeric direccion_latitud "OwnsOne Coordenadas"
        numeric direccion_longitud "OwnsOne Coordenadas"
        uuid etiqueta_paquete_id "OwnsOne EtiquetaPaquete · RN-12"
        text etiqueta_nombre_paciente "RN-12"
        text etiqueta_nro_identificacion "RN-12"
        text etiqueta_direccion_calle "OwnsOne anidado nivel 2"
        text etiqueta_direccion_zona "OwnsOne anidado nivel 2"
        text etiqueta_direccion_ciudad "OwnsOne anidado nivel 2"
        text etiqueta_direccion_referencia "nullable"
        numeric etiqueta_direccion_latitud "OwnsOne anidado nivel 3"
        numeric etiqueta_direccion_longitud "OwnsOne anidado nivel 3"
        date etiqueta_fecha "RN-12"
        text etiqueta_codigo_qr "nullable"
        date fecha_entrega "de la raiz del evento · I10"
        text estado "EstadoAsignacion como string · I9"
    }

    evidencias {
        uuid id PK
        uuid parada_id "indice · referencia logica"
        varchar content_type "de la extension D-09"
        bigint tamano_bytes
        char sha256 "64 hex · ETag"
        bytea contenido "inmutable"
        timestamptz fecha_creacion
    }
```

**Solo hay una clave foránea real en toda la base: `paradas_entrega.ruta_id → rutas.id`.** Las otras tres relaciones del diagrama son **lógicas y están dibujadas con línea discontinua a propósito**:

- `repartidores → rutas` no es una FK porque `RutaEntrega` y `Repartidor` son **dos agregados distintos**. Declarar una FK entre ellos invitaría a que EF Core creara una navegación y a que alguien escribiera `ruta.Repartidor.Nombre`, que es exactamente lo que §5.2 prohíbe. La integridad de esa referencia la sostiene el handler, que carga el repartidor por repositorio antes de crear la ruta.
- `paradas_entrega → evidencias` no es una FK porque la evidencia es **prueba histórica**: no debe depender de que la parada se pueda retirar (I15). La consulta las une por `parada_id`, que lleva índice.
- `paquetes_recibidos → paradas_entrega` no es una FK porque el read model **no es dueño de nada**: es una réplica de un dato de BC5 y la parada guarda su propia copia de todo lo que necesita. Si mañana el read model se purgara para liberar espacio, las rutas históricas y sus constancias seguirían siendo legibles y completas.

### 14.2 Tablas

#### 14.2.1 `rutas` — agregado `RutaEntrega`

| Columna | Tipo SQL | Nulable | Comentario |
|---|---|---|---|
| `id` | `uuid` | No | PK. `ValueGeneratedNever()`; el `Guid` lo genera el cliente en `Crear` |
| `fecha` | `date` | No | `DateOnly`. Es la fecha contra la que I10 compara los paquetes |
| `repartidor_id` | `uuid` | No | `HasConversion(id => id.Value, value => RepartidorId.From(value))`. **No** es FK (§14.1) |
| `estado` | `text` | No | `EstadoRuta` con `HasConversion<string>()`: `PENDIENTE`, `EN_CAMINO`, `COMPLETADA`, `CON_INCIDENCIAS`, `CANCELADA` |
| `distancia_total_km` | `numeric` | No | `decimal`. Cero antes de optimizar; recalculada desde cero en cada optimización |
| `tiempo_estimado_min` | `integer` | No | `int`. Cero antes de optimizar |
| `optimizada` | `boolean` | No | **Shadow property** `Property<bool>("_optimizada")` sobre el campo privado. Sostiene I3 al releer el agregado desde la base |

`RutaEntrega.RutaId` **no tiene columna**: es la propiedad computada `=> RutaId.From(Id)` (§5.3).

#### 14.2.2 `paradas_entrega` — entidad hija `ParadaEntrega`

| Columna | Tipo SQL | Nulable | Comentario |
|---|---|---|---|
| `id` | `uuid` | No | PK. `ValueGeneratedNever()`. Es el `ParadaId` que viaja en los eventos y prefija el archivo de evidencia |
| `ruta_id` | `uuid` | No | **FK sombra** hacia `rutas.id`, configurada desde `RutaEntregaConfig` con `HasForeignKey("RutaId")`; aquí solo se le da nombre de columna. `OnDelete.Cascade` |
| `paquete_id` | `uuid` | No | `ValueConverter` de `PaqueteId`. Identificador de tracking de RN-17, heredado de BC5 |
| `paciente_id` | `uuid` | No | `ValueConverter` de `PacienteId`. **I14**: heredado del paquete, nunca resuelto |
| `paciente_nombre` | `text` | No | Presentación exclusivamente (§9.3) |
| `contrato_catering_id` | `uuid` | No | `ValueConverter` de `ContratoId`. **I14, RN-23**: es el dato que vuelve a BC4 |
| `orden` | `integer` | No | `0` hasta que se optimiza; `1..n` después (I8) |
| `estado` | `text` | No | `EstadoEntrega` con `HasConversion<string>()`: `PENDIENTE`, `EN_CAMINO`, `ENTREGADO`, `NO_ENTREGADO` |
| `direccion_calle` | `text` | No | `OwnsOne(DireccionEntrega)` |
| `direccion_zona` | `text` | No | `OwnsOne(DireccionEntrega)` |
| `direccion_ciudad` | `text` | No | `OwnsOne(DireccionEntrega)` |
| `direccion_referencia` | `text` | **Sí** | Único campo opcional de la dirección |
| `direccion_latitud` | `numeric` | No | `OwnsOne` anidado sobre `Coordenadas`. **RN-15**: sin esto no hay optimización |
| `direccion_longitud` | `numeric` | No | Ídem |
| `constancia_tipo` | `text` | **Sí** | `OwnsOne` **opcional**. `TipoConstancia` como string: `FOTO` o `FIRMA` |
| `constancia_url_evidencia` | `text` | **Sí** | La URL relativa devuelta por `IEvidenciaStorage`. **RN-16** |
| `constancia_receptor_nombre` | `text` | **Sí** | Quién recibió el paquete — puede no ser el paciente. **RN-16** |
| `constancia_fecha_hora` | `timestamp with time zone` | **Sí** | `DateTime` en UTC |
| `constancia_confirmacion_latitud` | `numeric` | **Sí** | `OwnsOne` anidado **opcional dentro de opcional** |
| `constancia_confirmacion_longitud` | `numeric` | **Sí** | Ídem |
| `incidencia_motivo` | `text` | **Sí** | `OwnsOne` **opcional**. `MotivoIncidencia` como string, sin interpretar |
| `incidencia_descripcion` | `text` | **Sí** | Texto libre del repartidor; obligatorio si hay incidencia |
| `incidencia_url_foto` | `text` | **Sí** | Evidencia fotográfica opcional de la incidencia |
| `incidencia_fecha_hora` | `timestamp with time zone` | **Sí** | `DateTime` en UTC |

**Las diez columnas de constancia e incidencia son nulables, y esa nulabilidad es la que codifica el `0..1`.** Una parada `PENDIENTE` es una fila con las diez vacías; una `ENTREGADO`, con las seis de constancia pobladas —o cuatro, si no hubo coordenadas— y las cuatro de incidencia vacías; una `NO_ENTREGADO`, al revés. Esa exclusión es I5: la garantiza el código de `ParadaEntrega` (§5.4) y la respalda físicamente el `CHECK` `CK_paradas_entrega_constancia_incidencia_excluyentes` (§14.3, D-08).

#### 14.2.3 `repartidores` — agregado `Repartidor`

| Columna | Tipo SQL | Nulable | Comentario |
|---|---|---|---|
| `id` | `uuid` | No | PK. `ValueGeneratedNever()` |
| `nombre` | `text` | No | Validado no vacío en el constructor |
| `telefono` | `text` | No | Validado no vacío en el constructor |
| `vehiculo_tipo` | `text` | No | `OwnsOne(Vehiculo)` |
| `vehiculo_placa` | `text` | No | `OwnsOne(Vehiculo)`. **No tiene índice único**: dos vehículos con la misma placa no violan ninguna invariante declarada |
| `vehiculo_capacidad_paquetes` | `integer` | No | `> 0` validado en el VO. Es el tope que compara `TieneCapacidadPara` (I2) |
| `disponible` | `boolean` | No | Nace en `true`. Se consume con `AsignarRuta()`, se recupera con `Liberar()` |

#### 14.2.4 `paquetes_recibidos` — read model `PaqueteRecibido`

| Columna | Tipo SQL | Nulable | Comentario |
|---|---|---|---|
| `paquete_id` | `uuid` | No | PK. `ValueGeneratedNever()`. **Clave natural y de idempotencia (I12)**; el valor lo elige BC5 |
| `paciente_id` | `uuid` | No | `Guid` **plano**: el read model no usa IDs tipados porque no es dominio |
| `paciente_nombre` | `text` | No | Presentación |
| `contrato_catering_id` | `uuid` | No | `Guid` plano, transportado sin interpretar |
| `direccion_calle` / `_zona` / `_ciudad` | `text` | No | `OwnsOne(DireccionGeo)` |
| `direccion_referencia` | `text` | **Sí** | |
| `direccion_latitud` / `_longitud` | `numeric` | No | `OwnsOne(Coordenadas)` |
| `etiqueta_paquete_id` | `uuid` | No | `OwnsOne(EtiquetaPaquete)`. **RN-12** |
| `etiqueta_nombre_paciente` | `text` | No | **RN-12** |
| `etiqueta_nro_identificacion` | `text` | No | **RN-12**: el número de identificación del paciente, distinto del `paqueteId` |
| `etiqueta_direccion_calle` / `_zona` / `_ciudad` | `text` | No | `OwnsOne` anidado, **segundo nivel** |
| `etiqueta_direccion_referencia` | `text` | **Sí** | |
| `etiqueta_direccion_latitud` / `_longitud` | `numeric` | No | `OwnsOne` anidado, **tercer nivel** |
| `etiqueta_fecha` | `date` | No | **RN-12** |
| `etiqueta_codigo_qr` | `text` | **Sí** | Opcional en el contrato (§9.2.1) |
| `fecha_entrega` | `date` | No | Tomada de la **raíz** del evento, no de cada paquete. Discrimina a qué ruta puede pertenecer (I10) |
| `estado` | `text` | No | `EstadoAsignacion` como string: `POR_ASIGNAR`, `ASIGNADO` (I9) o `DESCARTADO` (§9.2.2) |

**La etiqueta se mapea columna por columna, con tres niveles de anidamiento, y no como `jsonb`.** Es la única estructura de BC6 que llega a tres niveles —`EtiquetaPaquete → DireccionEntrega → Coordenadas`— y aun así no cumple el criterio de §14.4 para `OwnsMany(...).ToJson()`: ese criterio exige que el detalle «siempre se lea y escriba completo y nunca se consulte suelto», y aquí los campos sí se consultan sueltos (`GET /api/paquetes?fecha=&estado=` filtra por dos de ellos). Una columna `jsonb` solo añadiría opacidad y un `->>` en cada filtro.

#### 14.2.5 Columnas de auditoría (D8)

`rutas`, `paradas_entrega`, `repartidores` y `paquetes_recibidos` llevan además dos columnas (`evidencias`, que nunca se modifica, solo lleva `fecha_creacion`; §14.2.6):

| Columna | Tipo SQL | Nulable | Comentario |
|---|---|---|---|
| `fecha_creacion` | `timestamp with time zone` | No | Se fija una sola vez, al insertar |
| `fecha_modificacion` | `timestamp with time zone` | No | Se fija al insertar y se renueva en cada actualización |

- **Propiedades de solo lectura.** `RutaEntrega`, `ParadaEntrega` y `Repartidor` exponen `FechaCreacion` y `FechaModificacion` con `private set`, y `PaqueteRecibido` con `init`. Ningún método del dominio las escribe: las fija `LogisticaDbContext.SaveChanges(Async)` mediante `Auditoria.Aplicar`, con el `TimeProvider` inyectado. Así los cubren todos los caminos de escritura (`UnitOfWork`, `PaqueteRecibidoStore` y el inbox) y las lecturas `AsNoTracking` las devuelven sin una consulta extra. Al modificar, `FechaCreacion` nunca se reescribe.
- **Zona horaria.** Postgres guarda el instante en UTC. Las lecturas lo devuelven en hora de Bolivia, UTC-4 (`America/La_Paz`, sin horario de verano), como `fechaCreacion` y `fechaModificacion` en ISO 8601 con `-04:00`.
- **Filas existentes.** La migración las completa con `now()`.
- **Audit inbox.** La auditoría del inbox ya existe, en `eventos_procesados.recibido_en`.

#### 14.2.6 `evidencias`

| Columna | Tipo SQL | Nulable | Comentario |
|---|---|---|---|
| `id` | `uuid` | No | PK. `ValueGeneratedNever()`. Es el `evidenciaId` de la URL `/evidencias/{evidenciaId}` |
| `parada_id` | `uuid` | No | La parada cuya constancia o incidencia respalda. Índice, sin FK (§14.1) |
| `content_type` | `varchar(100)` | No | `image/png` o `image/jpeg`, deducido de la extensión ya validada por D-09, nunca de la cabecera del cliente |
| `tamano_bytes` | `bigint` | No | Tamaño del contenido; el máximo de 5 MB lo comprueba `EvidenciaArchivoValidator` |
| `sha256` | `char(64)` | No | SHA-256 del contenido en hex minúscula, calculado por el servidor. Es el `ETag` de §11.7 |
| `contenido` | `bytea` | No | La imagen. **RN-16** |
| `fecha_creacion` | `timestamp with time zone` | No | D8. No hay `fecha_modificacion`: la fila nunca cambia |

- **Misma transacción.** `PostgresEvidenciaStorage` agrega la fila al `DbContext` y no guarda; la escribe el mismo `UnitOfWork.CommitAsync` que la constancia o la incidencia y su outbox.
- **Inmutable.** `Evidencia` (Infrastructure: un registro de persistencia, no un agregado) solo tiene propiedades de lectura, y `LogisticaDbContext.SaveChanges(Async)` lanza si una evidencia queda modificada o eliminada. Eso es un error de programación, no una entrada del cliente.
- **Fuera de las lecturas del agregado.** Ninguna consulta de rutas o constancias toca esta tabla; solo `GetEvidenciaHandler`.

### 14.3 Índices y restricciones

| Índice / restricción | Tabla | Columnas | Tipo | Justificación |
|---|---|---|---|---|
| `PK_rutas` | `rutas` | `id` | PK | Identidad del agregado |
| `PK_paradas_entrega` | `paradas_entrega` | `id` | PK | Identidad de la entidad hija |
| `PK_repartidores` | `repartidores` | `id` | PK | Identidad del agregado |
| `PK_paquetes_recibidos` | `paquetes_recibidos` | `paquete_id` | PK | **Respalda una invariante: I12.** La unicidad de `paqueteId` es lo que hace que el upsert idempotente pueda decidir en una sola consulta |
| `FK_paradas_entrega_rutas_ruta_id` | `paradas_entrega` | `ruta_id` → `rutas.id` | FK, `ON DELETE CASCADE` | **Respalda el límite del agregado:** una parada no puede existir sin su ruta |
| `IX_paradas_entrega_ruta_id` | `paradas_entrega` | `ruta_id` | Índice plano | **Acelera una consulta.** Creado por la relación. Es el índice que usa cada `Include("_paradas")`, es decir, prácticamente toda operación del microservicio |
| `UX_rutas_repartidor_activa` | `rutas` | `repartidor_id` **filtrado** por `estado IN ('PENDIENTE','EN_CAMINO')` | **Único filtrado** | **Respalda una invariante: I11.** La validación en `CrearRutaCommandHandler` da el mensaje de error correcto; el índice cubre la condición de carrera entre dos peticiones concurrentes que consulten `TieneRutaActivaAsync` a la vez y ambas obtengan `false` |
| `IX_rutas_fecha` | `rutas` | `fecha` | Índice plano | **Acelera una consulta.** `GetEstadoEntregasQuery` (HU-42) y `GetHistorialConstanciasQuery` (HU-44) filtran por fecha o por rango de fechas sobre esta tabla |
| `ix_evidencias_parada_id` | `evidencias` | `parada_id` | Índice plano | **Acelera una consulta.** Une la evidencia con su parada para comprobar la pertenencia del paciente (§11.7) y agrupa las evidencias de una parada en una auditoría |
| `CK_paradas_entrega_constancia_incidencia_excluyentes` | `paradas_entrega` | `constancia_tipo`, `incidencia_motivo` | `CHECK` | **Respalda una invariante: I5.** La exclusión mutua entre constancia e incidencia vale también para escrituras que no pasan por el agregado |
| `IX_paquetes_recibidos_fecha_entrega_estado` | `paquetes_recibidos` | `fecha_entrega`, `estado` | Índice plano compuesto | **Acelera una consulta.** `ObtenerPorAsignarAsync` se ejecuta en cada creación de ruta y `GetPaquetesRecibidosQuery` filtra por ambas columnas. Sin él, la operación más frecuente del día hace un *seq scan* sobre todo el histórico de paquetes |

**Por qué I11 sí lleva índice único filtrado y las demás invariantes no.** La convención de claves (§14.4) exige respaldo físico para toda invariante del tipo «máximo un X activo por Y». I11 es exactamente eso: máximo una ruta activa por repartidor. Y a diferencia del caso de BC4 —donde «vigente» se define contra la fecha actual y no es expresable como filtro estático—, aquí el predicado es **inmutable y evaluable por fila**: `estado IN ('PENDIENTE','EN_CAMINO')` es una comparación sobre una columna de la propia fila, que es justo lo que un índice parcial de PostgreSQL admite.

Las otras invariantes de orquestación no encajan en el patrón: I9 —«un paquete en una sola ruta»— ya está garantizada por la PK de `paquetes_recibidos` más la transición de `estado`, porque un paquete `ASIGNADO` sale del pool que consulta el handler; I10 e I2 son comparaciones de valores, no reglas de unicidad, y ningún índice puede expresarlas.

**I5 sí está respaldada físicamente (D-08).** La restricción `CK_paradas_entrega_constancia_incidencia_excluyentes` —`NOT (constancia_tipo IS NOT NULL AND incidencia_motivo IS NOT NULL)`, declarada en `ParadaEntregaConfig`— impide poblar a la vez la constancia y la incidencia aunque la escritura no pase por el agregado (una corrección manual o una importación). El agregado sigue siendo la primera defensa y el que da el código de error `I5_*`.

### 14.4 Reglas transversales aplicadas

#### Colecciones dentro de un agregado

La única colección del microservicio es `RutaEntrega._paradas`, y se configura con las **tres** instrucciones obligatorias, en `RutaEntregaConfig`:

```csharp
builder.Ignore(r => r.Paradas);                          // 1. ignorar la propiedad publica
builder.HasMany(typeof(ParadaEntrega), "_paradas")       // 2. mapear el backing field, POR STRING
       .WithOne()
       .HasForeignKey("RutaId")
       .IsRequired()
       .OnDelete(DeleteBehavior.Cascade);
builder.Navigation("_paradas").HasField("_paradas");     // 3. enlazar navegacion y campo
```

Nunca `HasMany(x => x.Paradas)`, que exigiría exponer un setter público y rompería el encapsulamiento sobre el que descansan I4, I5 e I8.

**El `Ignore` de la propiedad pública no es opcional.** EF Core descubre `Paradas` por convención y le asigna `_paradas` como backing field; la navegación explícita por string choca entonces con ella y el modelo falla **en tiempo de diseño** con «cannot use field `_paradas` because it is already used by `Paradas`». Es un fallo de `dotnet ef migrations add`, no de ejecución, y por eso se detecta al generar una migración (§17).

Los tres tipos que heredan de `Entity`/`AggregateRoot` ignoran además la colección `DomainEvents` —`builder.Ignore(r => r.DomainEvents)` en `RutaEntregaConfig`, `ParadaEntregaConfig` y `RepartidorConfig`—: es el mecanismo de publicación por MediatR, no persistencia.

#### Value Objects

| Categoría | Aplicación en BC6 | Línea concreta del mapeo |
|---|---|---|
| **VO de un solo valor** → `ValueConverter` directo | Los seis IDs tipados y los tres enums | `HasConversion(id => id.Value, value => PaqueteId.From(value))`; `HasConversion<string>()` para los enums |
| **VO de varios campos** → `OwnsOne` | `DireccionGeo` + `Coordenadas`, `Vehiculo`, `EtiquetaPaquete` | `builder.OwnsOne(p => p.DireccionEntrega, direccion => { … direccion.OwnsOne(d => d.Coordenadas, …); })` |
| **VO opcionales 0..1** → `OwnsOne` **sin configuración especial** | `ConstanciaEntrega` e `IncidenciaEntrega` en `ParadaEntrega` | `builder.OwnsOne(p => p.Constancia, constancia => { … })` y `builder.OwnsOne(p => p.Incidencia, incidencia => { … })` |

La regla de los VO opcionales se aplica tal cual: *«VO opcionales (`ConstanciaEntrega` e `IncidenciaEntrega` en `ParadaEntrega`, ambos 0..1): sin configuración especial. EF Core trata una fila con todas las columnas del owned type en `null` como "sin instancia"»*. No hay `IsRequired(false)`, ni una tabla aparte, ni una discriminadora: **la ausencia se codifica como columnas nulas** y EF Core devuelve `null` en la propiedad al materializar.

La consecuencia que hay que tener presente es que **el owned type opcional no puede tener ninguna columna `NOT NULL`**: si `constancia_receptor_nombre` fuera obligatoria, toda parada sin resolver violaría la restricción. Por eso las diez columnas de §14.2.2 son nulables aunque el Value Object valide esos mismos campos como obligatorios **cuando existe**. La obligatoriedad vive en el constructor del VO, no en el esquema.

**La regla crítica de owned types y `Clonar()`.** La convención prohíbe compartir una instancia de owned type entre dos dueños: hacerlo deja las columnas en `null` para todos menos uno y el error solo aparece cuando PostgreSQL rechaza el `NOT NULL`, sin que ningún test en memoria lo detecte. En BC6 el VO que cruza dueños es `DireccionGeo`, y se clona **dos veces** en su trayecto del read model a la parada (§5.4). `ConstanciaEntrega` e `IncidenciaEntrega` exponen también `Clonar()` y sus asignaciones lo aplican.

#### Estructuras profundamente anidadas

**No se usa `OwnsMany(...).ToJson()` en este microservicio.** El criterio para usarlo es que el detalle «siempre se lea y escriba completo y nunca se consulte suelto», y BC6 no tiene ninguna estructura así: la única de tres niveles es `EtiquetaPaquete` y sus campos sí se filtran sueltos (§14.2.4). `jsonb` queda reservado para BC2 y BC5.

#### Claves primarias e índices

**`ValueGeneratedNever()` en las cuatro tablas del modelo.** Todos los `Guid` los genera el cliente: `Guid.NewGuid()` en `RutaEntrega.Crear` y en el constructor de `ParadaEntrega`, `Guid.NewGuid()` en `RegistrarRepartidorCommandHandler`, y el `paqueteId` que envía BC5 en el caso del read model.

Sin `ValueGeneratedNever()`, EF Core puede tratar una parada nueva añadida a la colección de una ruta ya trackeada como `Modified` en vez de `Added`, y lanzar `DbUpdateConcurrencyException` por un `UPDATE` que afecta cero filas. En BC6 el escenario es real: `RutaEntrega.Crear` añade `n` paradas de golpe a un agregado que después se persiste.

**Índice único filtrado como respaldo físico**: aplicado a I11 (§14.3).

**IDs tipados en LINQ**: la regla completa y sus dos manifestaciones están en §5.3. En BC6 se aplica en `RepartidorRepository.TieneRutaActivaAsync` y en `GetRutaDelDiaHandler`, ambos comparando el id tipado completo.

#### Unidad de trabajo y eventos de dominio

`UnitOfWork.CommitAsync` recorre el `ChangeTracker` filtrando por `Entry<Entity>()`, recoge los `DomainEvents` de las entidades que tengan alguno, **los limpia**, **los publica por `IPublisher` de MediatR** y **solo entonces** llama a `SaveChangesAsync`. La limpieza antes de publicar es lo que evita que un evento se emita dos veces si una política vuelve a tocar la misma entidad.

Las políticas de liberación mutan un `Repartidor` que el mismo `DbContext` ya trackea, de modo que su cambio entra en el mismo `SaveChanges` (§8.2).

**`PaqueteRecibidoStore` no guarda por su cuenta.** Aunque `PaqueteRecibido` no es un agregado, el store solo agrega o modifica filas trackeadas y nunca llama a `SaveChangesAsync`: los cambios los guarda el `CommitAsync` del handler que lo usa (`CrearRuta`, `CancelarRuta` vía §8.2, `RetirarEntregasCanceladas` y `ProcesarPaquetesListos`), de modo que **una operación es un solo `SaveChanges`** y una sola transacción. Como nada se guarda entre dos `UpsertAsync`, I12 revisa también `PaquetesRecibidos.Local` (un mismo evento puede repetir el `paqueteId`). Lo prueban F11-UnaTransaccionPorOperacion y F4-InboxAtomico.

#### Repositorios

`IRepository<T>` de `Joseco.DDD.Core` solo define `GetByIdAsync` y `AddAsync`. Los métodos adicionales de BC6 son exactamente tres interfaces:

| Interfaz | Métodos propios | Para qué |
|---|---|---|
| `IRutaEntregaRepository : IRepository<RutaEntrega>` | **Ninguno** | I9 se resuelve contra el store de paquetes recibidos, no contra las rutas. No se declara un método que nadie necesita |
| `IRepartidorRepository : IRepository<Repartidor>` | `TieneRutaActivaAsync(repartidorId, ct)` | **I11** |
| `IPaqueteRecibidoStore` (**no** hereda de `IRepository<T>`) | Nueve métodos (§9.4) | Read model: no es un agregado y no debe presentarse como tal |

`RutaEntregaRepository.GetByIdAsync` carga la colección con **`Include("_paradas")` por string**, no por lambda, porque el backing field es privado; todas las queries de lectura hacen lo mismo y añaden `AsNoTracking()`.

#### Serialización y migraciones

`JsonStringEnumConverter` se registra en **dos lugares independientes**: en `AddJsonOptions` de `Program.cs`, para el binding HTTP entrante y la respuesta saliente, y en `JsonEventos.Opciones` (camelCase), para el cuerpo de los mensajes del bus (§9.5). Sin el primero, un cuerpo `{"estado":"POR_ASIGNAR"}` se rechazaría con 400 antes de llegar al handler.

Migraciones en `src/Logistica.Infrastructure/Migrations/`: `InitialStructure`, `MensajeriaOutboxInbox` (M4, M5), `AgregarFechasDeAuditoria` (D8), `AgregarTablaEvidencias`, `OutboxTopeDeIntentos` (`intentos`, `ultimo_error` y `fallido_en` en `outbox_messages`, §21.2), `ConcurrenciaPaquetesRecibidos` y `AgregarCorrelationIdAlOutbox` (`correlation_id varchar(64)` nullable en `outbox_messages`, H3, §21.8). Se aplican al arrancar en `Development` y, en cualquier entorno, con `Database:MigrarAlArrancar=true` (`Program.cs`); el contenedor lo activa (§17).

---

## 15. Plan de pruebas

Cuatro capas, todas con xUnit y `Assert` de xUnit (K), cada test con `[Trait("Capa", "Unit" | "Integracion" | "Contrato")]`. Cada test es trazable a una invariante de §6, a un camino negativo de §12 o a una regla común. Las tablas de §15.1 a §15.3 son la especificación de la suite unitaria: el nombre de un test puede cambiar; el código de invariante o de error que afirma, no.

| Capa | Proyecto | Cómo se ejecuta |
|---|---|---|
| Unit — Domain | `tests/Logistica.Domain.Tests` | `dotnet test --filter Capa=Unit` (junto con Application) |
| Unit — Application | `tests/Logistica.Application.Tests` | `dotnet test --filter Capa=Unit` |
| Contrato (Pact) | `tests/Logistica.ContractTests` | `dotnet test --filter Capa=Contrato` |
| Integración | `tests/Logistica.IntegrationTests` | `dotnet test --filter Capa=Integracion` (requiere Docker) |

La prueba de punta a punta del sistema, con broker, gateway y Consul reales, es `ms-api-gateway/pruebas/flujo-e2e.ps1`, con la colección `ms-api-gateway/pruebas/postman/NUR-TRICENTER-Defensa.postman_collection.json` (§17.3).

### 15.1 Domain — obligatorio

Tests unitarios puros, sin repositorio ni base de datos, sobre los agregados y los Value Objects. **Una fila por invariante** (K4): una invariante sin test es visible por ausencia.

| Invariante | Test | Qué afirma |
|---|---|---|
| **I1** | `RutaEntregaInvariantesTests.Crear_con_lista_vacia_lanza_I1_RUTA_SIN_PARADAS` | `Crear` con cero paquetes lanza `DomainException` con código `I1_RUTA_SIN_PARADAS` |
| **I1** | `RutaEntregaInvariantesTests.Crear_con_paquetes_nace_pendiente_con_una_parada_por_paquete` | Caso positivo: `n` paquetes producen exactamente `n` paradas, todas `PENDIENTE` con `Orden = 0`, y la ruta nace `PENDIENTE` |
| **I2** | `RepartidorTests.AsignarRuta_sobre_no_disponible_lanza_I2_REPARTIDOR_NO_DISPONIBLE` | Asignar una segunda ruta a un repartidor ya tomado lanza `I2_REPARTIDOR_NO_DISPONIBLE` con `ErrorType.Conflict` |
| **I2** | `RepartidorTests.TieneCapacidadPara_cantidad_igual_a_la_capacidad_es_true` y `…_cantidad_mayor_a_la_capacidad_es_false` | El límite es inclusivo: `n == capacidad` cabe, `n == capacidad + 1` no |
| **I3** | `RutaEntregaOptimizacionTests.Optimizar_sobre_ruta_no_pendiente_lanza_I3_RUTA_NO_PENDIENTE` | Optimizar una ruta ya iniciada lanza `I3_RUTA_NO_PENDIENTE` |
| **I3** | `RutaEntregaInvariantesTests.Iniciar_sobre_ruta_no_optimizada_lanza_I3_RUTA_NO_OPTIMIZADA` | **Ningún repartidor sale a la calle sin un orden calculado** |
| **I3** | `RutaEntregaInvariantesTests.Iniciar_sobre_ruta_no_pendiente_lanza_I3_RUTA_NO_PENDIENTE` | Iniciar dos veces la misma ruta lanza |
| **I4** | `RutaEntregaInvariantesTests.ConfirmarEntrega_sobre_ruta_no_en_camino_lanza_I4_TRANSICION_INVALIDA` | El nivel de la **ruta**: confirmar sobre una ruta `PENDIENTE` lanza |
| **I4** | `RutaEntregaInvariantesTests.ReportarIncidencia_sobre_ruta_no_en_camino_lanza_I4_TRANSICION_INVALIDA` | Simétrico para incidencias |
| **I4** | `ParadaEntregaTests.ConfirmarEntrega_sobre_parada_ya_resuelta_lanza_I4_TRANSICION_INVALIDA` | El nivel de la **parada**: una parada resuelta no admite segunda resolución. Es la garantía de inmutabilidad de la evidencia |
| **I5** | `ParadaEntregaTests.ConfirmarEntrega_con_constancia_pasa_a_ENTREGADO_y_deja_incidencia_nula` | Confirmar asigna la constancia **y anula la incidencia** en la misma operación |
| **I5** | `ParadaEntregaTests.ReportarIncidencia_con_incidencia_pasa_a_NO_ENTREGADO_y_deja_constancia_nula` | Simétrico: reportar asigna la incidencia y anula la constancia |
| **I5** | `RutaEntregaInvariantesTests.ConfirmarEntrega_sobre_ruta_en_camino_deja_Incidencia_en_null_I5` y `ReportarIncidencia_…_deja_Constancia_en_null_I5` | La exclusión mutua se comprueba también entrando por el agregado, no solo por la entidad |
| **I5** | `ParadaEntregaTests.ConfirmarEntrega_con_constancia_nula_lanza_I5_CONSTANCIA_REQUERIDA` y `ReportarIncidencia_con_incidencia_nula_lanza_I5_INCIDENCIA_REQUERIDA` | `ENTREGADO` exige constancia; `NO_ENTREGADO` exige incidencia |
| **I6** | `RutaEntregaInvariantesTests.Completar_con_paradas_pendientes_lanza_I6_PARADAS_PENDIENTES` | Completar con una sola parada sin resolver lanza |
| **I7** | `RutaEntregaInvariantesTests.Completar_con_todas_ENTREGADO_da_COMPLETADA_I7` | Estado final `COMPLETADA` cuando no hubo fallos |
| **I7** | `RutaEntregaInvariantesTests.Completar_con_una_NO_ENTREGADO_da_CON_INCIDENCIAS_I7` | **Una sola** parada fallida basta para `CON_INCIDENCIAS`. El operador no elige el resultado |
| **I8** | `RutaEntregaOptimizacionTests.Optimizar_con_tres_paradas_asigna_ordenes_1_a_n_sin_repetir_I8` | Los órdenes forman exactamente la secuencia `1..n` sin repetición |
| **I8** | `ParadaEntregaTests.AsignarOrden_menor_a_uno_lanza_I8_ORDEN_PARADAS_INVALIDO` | La mitad local: ningún orden `< 1` |
| **I13** | `RutaEntregaInvariantesTests.Cancelar_con_motivo_vacio_lanza_I13_MOTIVO_REQUERIDO` | El motivo es obligatorio |
| **I13** | `RutaEntregaInvariantesTests.Cancelar_ruta_ya_CANCELADA_lanza_I13_RUTA_NO_CANCELABLE` y `Cancelar_ruta_COMPLETADA_lanza_I13_RUTA_NO_CANCELABLE` | Los estados terminales no se cancelan |
| **I13** | `RutaEntregaInvariantesTests.Cancelar_desde_pendiente_pasa_a_CANCELADA_y_emite_RutaCancelada_con_todos_los_paquetes` | El evento lleva los `PaqueteId` de las paradas no resueltas, que es lo que la política de reposición necesita |
| **I14** | `RutaEntregaInvariantesTests.ReportarIncidencia_conserva_PacienteId_y_ContratoCateringId_en_el_evento_I14` | **El test más importante para RN-23:** los dos identificadores salen del evento **idénticos** a los que entraron en el paquete |
| **I14** | `PaqueteParaRutaTests.PacienteId_nulo_lanza_PAQUETE_RUTA_PACIENTE_ID_REQUERIDO` y `ContratoCateringId_nulo_lanza_PAQUETE_RUTA_CONTRATO_CATERING_REQUERIDO` | La mitad estructural: ninguna parada puede nacer sin ellos |
| **I15** | `RutaEntregaRetiroParadasTests.RetirarParadas_en_ruta_pendiente_quita_las_paradas_y_emite_ParadasRetiradas_I15` y `RetirarParadas_en_ruta_en_camino_lanza_I15_RUTA_NO_PENDIENTE_PARA_RETIRO` | Solo se retiran paradas de una ruta `PENDIENTE`; `RetirarParadas_en_ruta_optimizada_la_deja_sin_optimizar_y_no_se_puede_iniciar_I15_I3` y `RetirarParadas_todas_cancela_la_ruta_con_el_motivo_I15_I13` cubren sus efectos sobre I3 e I13 |
| **I9, I10, I11, I12** | — | **Invariantes de orquestación (§6.2): no se prueban en Domain porque no viven en Domain.** Sus tests están en §15.2. Esta fila existe para que la ausencia sea deliberada y no un olvido |

**Cobertura adicional del dominio, más allá de las invariantes:**

| Suite | Qué cubre |
|---|---|
| `RutaEntregaOptimizacionTests` | Además de I3 e I8: distancia y tiempo estimado, evento con las paradas ordenadas, doble ejecución que recalcula desde cero y el orden esperado con paradas reales de Santa Cruz |
| `ParadaEntregaTests` | Ciclo de vida completo de la parada, incluido el clonado obligatorio de `DireccionGeo` al nacer |
| `RepartidorTests` | Constructor, validaciones, capacidad, `AsignarRuta` y `Liberar` idempotente |
| `PaqueteParaRutaTests` | Los cinco campos obligatorios más el caso positivo |
| `DireccionGeoTests`, `CoordenadasTests` | Validaciones, límites `±90`/`±180`, distancia haversine (un grado de latitud ≈ 111,19 km) y `Clonar()` |
| `ConstanciaEntregaTests`, `IncidenciaEntregaTests`, `VehiculoTests` | Campos obligatorios y opcionales de cada VO |
| `TypedIdTests` | `New()`, `From()` y `Guid.Empty` para los IDs tipados |

**Los tres tests numéricos del algoritmo son los más valiosos del conjunto**, porque verifican que el algoritmo **funciona**, no solo que no lanza excepción:

1. El de un grado de latitud sobre el ecuador comprueba la distancia contra el valor cerrado `6371 · π/180 ≈ 111.195 km`, calculable a mano.
2. El de Santa Cruz usa **coordenadas reales** —Plaza 24 de Septiembre como origen, y Terminal Bimodal, Parque Urbano y Aeropuerto Viru Viru como paradas— insertadas en un orden distinto del resultado esperado, de modo que solo pasa si el algoritmo realmente elige por distancia (§12.4 y §18).
3. El de la doble ejecución garantiza que re-optimizar desde otro origen **no arrastra** el orden anterior.

### 15.2 Application — liviano

Solo los handlers donde la lógica **no** puede vivir en el agregado. Dobles en memoria: `RutaEntregaRepositoryFake`, `RepartidorRepositoryFake`, `PaqueteRecibidoStoreFake`, `UnitOfWorkFake`, `EvidenciaStorageFake`, `IntegrationEventPublisherFake`.

#### Validaciones que cruzan agregados o consultan repositorio

| Invariante | Test | Qué afirma |
|---|---|---|
| **I2** (capacidad) | `CrearRutaCommandHandlerTests.Handle_repartidor_sin_capacidad_lanza_I2_REPARTIDOR_NO_DISPONIBLE` | Más paquetes que la capacidad del vehículo → 409, aunque el repartidor esté disponible |
| **I9** | `CrearRutaCommandHandlerTests.Handle_paquete_no_esta_POR_ASIGNAR_lanza_I9_PAQUETE_YA_ASIGNADO` | Un `paqueteId` ausente del pool `POR_ASIGNAR` —ya asignado o inexistente— es indistinguible y se rechaza igual |
| **I10** | `CrearRutaCommandHandlerTests.Handle_paquete_con_fecha_distinta_lanza_I10_PAQUETES_FECHA_DISTINTA` | Un paquete presente en el pool pero de otra fecha da **I10, no I9**: es la prueba de que la consulta sin filtro de fecha de §6.3 sirve para lo que se diseñó |
| **I11** | `CrearRutaCommandHandlerTests.Handle_repartidor_con_ruta_activa_lanza_I11_REPARTIDOR_CON_RUTA_ACTIVA` | Un repartidor con ruta `PENDIENTE` o `EN_CAMINO` no toma otra |
| — | `CrearRutaCommandHandlerTests.Handle_repartidor_inexistente_lanza_REPARTIDOR_NO_ENCONTRADO` | Búsqueda de raíz por repositorio → `NotFound` → 400 (D2.1) |
| — | `CrearRutaCommandHandlerTests.Handle_caso_feliz_crea_la_ruta_asigna_al_repartidor_y_marca_los_paquetes` | Los **tres efectos** del comando ocurren: ruta creada, repartidor no disponible, paquetes `ASIGNADO` |
| RN-16 | `ConfirmarEntregaHandlerTests.Handle_sin_archivo_lanza_EVIDENCIA_ARCHIVO_REQUERIDO` | La evidencia es obligatoria y se comprueba **antes** de tocar el repositorio |
| RN-16 | `ConfirmarEntregaHandlerTests.Handle_con_archivo_guarda_la_evidencia_y_la_url_queda_en_la_constancia` | La URL que devuelve el storage es exactamente la que termina en `ConstanciaEntrega.UrlEvidencia` |
| D-09 | `ConfirmarEntregaHandlerTests` y `ReportarIncidenciaHandlerTests`: `Handle_extension_no_permitida_lanza_EVIDENCIA_EXTENSION_NO_PERMITIDA`, `Handle_archivo_excede_el_tamano_maximo_lanza_EVIDENCIA_TAMANO_EXCEDIDO` | Solo `.jpg`, `.jpeg` o `.png` y como máximo 5 MB, comprobado antes de tocar el repositorio |
| HU-41 | `ReportarIncidenciaHandlerTests.Handle_con_foto_guarda_la_evidencia_y_la_url_queda_en_la_incidencia` y `Handle_sin_foto_registra_la_incidencia_con_UrlFoto_null` | La foto es opcional; si llega, su URL termina en `IncidenciaEntrega.UrlFoto` |

#### Idempotencia del manejador de `paquetes.listos`

| Invariante | Test | Qué afirma |
|---|---|---|
| **I12** | `ProcesarPaquetesListosCommandHandlerTests.Handle_reprocesar_el_mismo_paqueteId_no_duplica_I12` | Reprocesar el mismo lote no duplica el `PaqueteRecibido` ni pisa su `Estado` |
| I14 | `…Handle_paquete_con_PacienteId_vacio_lanza_PAQUETE_LISTO_PACIENTE_ID_REQUERIDO` | Defensa en profundidad: `Guid.Empty` se rechaza aunque BC5 no debería enviarlo |
| I14 | `…Handle_paquete_con_ContratoCateringId_vacio_lanza_PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` | Ídem para el identificador que sostiene RN-23 |
| — | `…Handle_paquete_valido_upsertea_un_PaqueteRecibido_mapeado_correctamente` | El mapeo del contrato al read model conserva los siete campos, la etiqueta anidada y la fecha de la **raíz** |
| — | `…Handle_procesa_todos_los_paquetes_del_lote` | Un lote de `n` paquetes produce `n` upserts |

#### Políticas que reaccionan a eventos de dominio

Se prueban **instanciándolas directamente** y llamando a `Handle(evento, ct)`, no a través del handler del comando ni de MediatR: es donde vive la lógica, y probarlas por el camino largo mediría el cableado en vez del comportamiento.

| Invariante | Test | Qué afirma |
|---|---|---|
| **I11** | `LiberarRepartidorAlCompletarRutaPolicyTests.Handle_libera_al_repartidor_de_la_ruta_completada` | `RutaCompletada` deja al repartidor `Disponible = true` |
| **I11** | `LiberarRepartidorAlCancelarRutaPolicyTests.Handle_libera_al_repartidor_de_la_ruta_cancelada` | Ídem para `RutaCancelada` |
| **I11** | Ambas suites: `Handle_sin_repartidor_lanza_REPARTIDOR_NO_ENCONTRADO` | Falla ruidosamente ante una referencia interna rota (§8.2) |
| **I9** | `ReponerPaquetesAlCancelarRutaPolicyTests.Handle_marca_por_asignar_los_paquetes_no_resueltos` | Los paquetes del evento vuelven al pool |
| **I9** | `ReponerPaquetesAlCancelarRutaPolicyTests.Handle_sin_paquetes_no_resueltos_no_marca_nada` | Cancelar una ruta con todo resuelto no toca el pool |

#### Cancelaciones que llegan por el bus (I15)

| Caso | Clase de test | Qué afirma |
|---|---|---|
| Traducción del mensaje | `ManejadoresCancelacionTests` | `contrato.cancelado` se confirma sin efecto (R-5); `calendario.cancelado` envía el comando por paciente y fechas, en snake_case y en camelCase (M7); sin `paciente_id` o con JSON inválido lanza (va a la DLQ) |
| Efecto | `RetirarEntregasCanceladasCommandHandlerTests` | Descarta los paquetes por asignar del contrato o de las fechas canceladas; retira la parada de una ruta `PENDIENTE` (I15); no toca una ruta `EN_CAMINO`; aplicar dos veces la misma cancelación tiene efecto una sola vez |

### 15.3 Contratos de eventos

Un test liviano por evento publicado o consumido (K4), **incluidos los campos opcionales**, contra el contrato del catálogo de eventos (§9). Es la defensa automática contra que un contrato se rompa de un lado sin que el otro se entere. El acuerdo entre las dos partes lo prueba Pact (§15.5).

| Evento | Dirección | Test | Qué afirma |
|---|---|---|---|
| `ruta.optimizada` | Publicado | `PublicarRutaOptimizadaGeneradaHandlerTests.Handle_publica_RutaOptimizadaGeneradaIntegrationEvent_con_el_payload_de_SISTEMA_8_12` | `rutaId`, `repartidorId`, `fecha` y las paradas **ordenadas por `Orden`**, con la dirección aplanada a `DireccionGeoDto` y las coordenadas anidadas |
| `entrega.confirmada` | Publicado | `PublicarEntregaConfirmadaHandlerTests.Handle_publica_EntregaConfirmadaIntegrationEvent_con_el_payload_de_SISTEMA_8_13` | Los seis campos, con la constancia completa y `pacienteId` sin transformar |
| `entrega.confirmada` | Publicado | `PublicarEntregaConfirmadaHandlerTests.Handle_sin_coordenadas_de_confirmacion_publica_CoordenadasConfirmacion_null` | **El campo opcional existe con valor `null`**, no desaparece del payload |
| `incidencia_entrega.registrada` | Publicado | `PublicarIncidenciaEntregaRegistradaHandlerTests.Handle_publica_IncidenciaEntregaRegistradaIntegrationEvent_con_el_payload_de_SISTEMA_8_14` | Los diez campos, con `contratoCateringId` **idéntico** al de la parada |
| `incidencia_entrega.registrada` | Publicado | `PublicarIncidenciaEntregaRegistradaHandlerTests.Handle_sin_foto_publica_UrlFoto_null` | `urlFoto` presente con valor `null` |
| `paquetes.listos` | Consumido | `ProcesarPaquetesListosCommandHandlerTests.Handle_paquete_valido_upsertea_un_PaqueteRecibido_mapeado_correctamente` y el pact consumidor (§15.5) | Los siete campos del paquete y los seis de la etiqueta, con coordenadas anidadas |
| `contrato.cancelado`, `calendario.cancelado` | Consumidos | `ManejadoresCancelacionTests` | `contrato.cancelado` sin efecto (R-5); `calendario.cancelado` en snake_case y camelCase (M7); JSON inválido o sin `paciente_id` lanza |

El sufijo `…_SISTEMA_8_1x` de tres tests es solo parte de su nombre: el contrato que afirman es el del catálogo.

### 15.4 Integración — flujos contra PostgreSQL real

Proyecto `tests/Logistica.IntegrationTests`, con `WebApplicationFactory<Program>` y `Testcontainers.PostgreSql`, sin broker ni Consul. Una clase por flujo con `[Trait("Capa", "Integracion")]` y `[Trait("Flujo", "<id>")]`. El publicador de eventos se sustituye por uno que captura, para afirmar qué se publicó, y los mensajes entrantes se entregan al manejador con el payload del contrato. Cada camino incorrecto afirma el HTTP, el `codigo` del cuerpo y que el estado persistido no cambió.

| Flujo | Recorrido | Camino correcto | Camino incorrecto |
|---|---|---|---|
| **F1-RutaOptimizada** | §12.1 | `paquetes.listos` entregado a `PaquetesListosManejador` (`PrecondicionHelper`) → `POST /api/rutas` → `POST /api/rutas/{id}/optimizar` → 200 y `RutaOptimizadaGenerada` publicado | Repartidor con ruta activa → 409 `I11_REPARTIDOR_CON_RUTA_ACTIVA`; repartidor inexistente → 400 `REPARTIDOR_NO_ENCONTRADO` |
| **F2-ConfirmacionDeEntrega** | §12.2 | `POST …/confirmar` multipart con evidencia → 200, constancia guardada y `EntregaConfirmada` publicado | Confirmar otra vez la misma parada → 409 `I4_TRANSICION_INVALIDA`, la constancia original no se sobrescribe |
| **F3-Incidencia** | §12.3 | `POST …/incidencia` con motivo `DIRECCION_NO_ENCONTRADA` → 200 e `IncidenciaEntregaRegistrada` publicado | Incidencia sobre una parada ya confirmada → 409 `I4_TRANSICION_INVALIDA` |
| **F4-InboxAtomico** | §9.3, M5 | Mensaje válido procesado dos veces → efecto una vez y una fila de inbox | Manejador que escribe y falla → sin efecto ni marca (rollback); payload roto → DLQ sin marca; manejador que lanza `DomainException` → DLQ sin reintento |
| **F5-Cancelaciones** | §9.2.2, I15 | `contrato.cancelado` se confirma sin tocar rutas ni paquetes (R-5); `calendario.cancelado` que vacía la ruta la cancela y libera al repartidor | Ruta `EN_CAMINO`: no se toca y el paquete sigue `ASIGNADO` (unitario) |
| **F6-Evidencias** | §11.7, §14.2.6 | Admin y repartidor leen la evidencia → 200 con los bytes; paciente dueño → 200; la fila guarda tamaño, tipo y SHA-256; `ETag` + `Cache-Control: private`, y 304 con `If-None-Match`; incidencia con foto → 200 | Reconfirmar → 409 `I4_TRANSICION_INVALIDA` y una sola fila en `evidencias`; modificar o borrar una evidencia → lanza y la fila queda intacta; sin token → 401 `NO_AUTENTICADO`; paciente ajeno, sin claim o sondeando un id → 403 `ACCESO_DENEGADO`; rol sin acceso → 403 `ACCESO_DENEGADO`; id que no es un `Guid` → 400 `ID_INVALIDO`; inexistente → 400 `EVIDENCIA_NO_ENCONTRADA` |
| **F7-Errores** | §11.9, D2, D2.1 | — | Cuerpo inválido → 400 `SOLICITUD_INVALIDA`; id mal formado en la ruta → 400 `ID_INVALIDO`; ruta inexistente → 400 `RUTA_NO_ENCONTRADA`; path inexistente → 404 `RECURSO_NO_ENCONTRADO`; 415 `TIPO_DE_CONTENIDO_NO_SOPORTADO`; rol insuficiente o token con varios roles → 403 `ACCESO_DENEGADO`; los casos genéricos del middleware (413, 409 de concurrencia y de datos, 503, 500) con el código y el mensaje de D2.1 (`MiddlewareDeErroresTests`); ninguna entrada realista devuelve 500 |
| **F8-Auditoria** | §14.2.5, D8 | Crear y modificar un repartidor registra ambas fechas en hora de Bolivia (`-04:00`); ruta, paradas y paquetes devuelven sus fechas de auditoría; la `fechaHora` de una constancia y de una incidencia sale del reloj inyectado y se devuelve en `-04:00` (D7, D8) | — |
| **F9-Respuestas** | §11, A5 | `/health` anónimo con `{estado, componentes}` de la base y el broker; registrar repartidor, crear, optimizar, iniciar, confirmar, reportar incidencia, completar y cancelar → 200 con el recurso | Broker caído → 503 con `broker` en `NO_DISPONIBLE` |
| **F10-OutboxAtomico** | §9, §21.2, M4 | Publicador real `OutboxIntegrationEventPublisher` (sin capturador): confirmar una entrega → 200, la parada queda `ENTREGADO` y PostgreSQL guarda una sola fila en `outbox_messages` con `routing_key` `entrega.confirmada`, el payload con `rutaId`, `paradaId`, `paqueteId` y la constancia, y `procesado_en` nulo (pendiente del relay) | Confirmar otra vez la misma parada → 409 `I4_TRANSICION_INVALIDA` y el total de filas de `outbox_messages` no cambia |
| **F11-UnaTransaccionPorOperacion** | §8.2, §14.4 | Crear una ruta y cancelarla → 200, cada operación hace **un solo** `SaveChanges` (interceptor de prueba `RegistroDeGuardados`); tras cancelar, la ruta queda `CANCELADA`, el paquete `POR_ASIGNAR` y el repartidor disponible | Cancelar una ruta ya cancelada → 409 `I13_RUTA_NO_CANCELABLE`, ningún `SaveChanges`, y la ruta sigue `CANCELADA` con el paquete `POR_ASIGNAR` |
| **F12-RelayOutbox** | §21.2, M4 | `ProcesadorOutbox` contra PostgreSQL con un publicador falso: una fila que falla siempre se marca `fallido_en` al décimo intento y la siguiente se publica; un fallo suma un intento, guarda `ultimo_error` y no publica las siguientes; dos ciclos concurrentes publican cada fila una sola vez (`FOR UPDATE SKIP LOCKED`) | Con el broker caído (`AsegurarConexion` falla) no se suma ningún intento ni se publica nada |
| **F15-Correlacion** | §21.8, H3 | `X-Correlation-Id` válido → eco en la respuesta; sin cabecera → uno generado (32 hex); el escritor del outbox guarda el id del contexto (sin contexto, uno nuevo); el relay publica el `correlation_id` de la fila (nulo → el `Id` de la fila, en F12 `OutboxRelayTests`); un mensaje con `correlation_id` cuyo manejador escribe outbox deja la fila con ese id; `ContextoDeCorrelacionTests` (Unit): `Establecer` restaura el anterior | Cabecera inválida (con espacios, 65 caracteres) → reemplazada por una generada, nunca rechazada; 401 sin token y 404 de path inexistente también traen la cabecera; mensaje sin `correlation_id` o inválido → la fila hereda su `message_id` |
| **F13-ConcurrenciaI9** | §6.3, I9 | — | Dos operaciones que leyeron el mismo paquete `POR_ASIGNAR` lo marcan; la primera confirma y la segunda falla con `DbUpdateConcurrencyException` (409 `CONFLICTO_DE_CONCURRENCIA`) por el `xmin`; un paquete que otra ruta asignó después de leer el pool → `I9_PAQUETE_YA_ASIGNADO` y el paquete sigue `ASIGNADO`. El entrelazado se reproduce paso a paso con dos scopes, sin hilos |
| **F14-PertenenciaRepartidor** | §11.3, §11.4, S4 | El repartidor dueño inicia y lee su ruta y la del día → 200; el admin lee cualquier ruta sin claim | Repartidor con el claim de otro: iniciar, confirmar, incidencia, leer la ruta, la del día o el mapa → 403 `ACCESO_DENEGADO`, y la ruta y la parada no cambian; sin claim → 403; ruta inexistente → 403 (no se sondea) |

Fuera de los flujos, `EntornoSmokeTests` (solo `[Trait("Capa", "Integracion")]`) comprueba que el entorno arranca: `GET /api/entregas` de un día sin rutas responde 200 con lista vacía.

### 15.5 Contrato — Pact

Proyecto `tests/Logistica.ContractTests`, con **PactNet 5**; las reglas están en `.claude/rules/contract-tests.md` y los pacts en `tests/Logistica.ContractTests/pacts/`.

| Papel | Par | Contraparte | Interacciones | Test |
|---|---|---|---|---|
| **Consumidor** (message pact) | #9 | proveedor `ms-produccion-alimentos` | `paquetes.listos`, con los campos opcionales presentes y en `null`; cada mensaje pasa por el handler real | `Consumidor/PaquetesListosParaEntregaConsumerTests` |
| **Proveedor** | #10 | consumidor `ms-pacientes` | `entrega.confirmada`, `incidencia_entrega.registrada` | `Proveedor/PacientesContractTests` |
| **Proveedor** | #11 | consumidor `ms-catering` | `incidencia_entrega.registrada` | `Proveedor/CateringContractTests` |

Como proveedor, PactNet 5.0.1 no verifica *message pacts* ([pact-net#558](https://github.com/pact-foundation/pact-net/issues/558)): la verificación usa Pact HTTP sobre un *shim* de solo test (CT-02) que sirve el mensaje producido por el traductor real con las `JsonSerializerOptions` del publicador. Como los consumidores todavía no publican su propio pact, el test autora un pacto *bootstrap* y lo verifica (CT-08).

### 15.6 Cobertura

Regla común (K4): un test por invariante, un test de contrato por evento publicado o consumido, y Outbox e Inbox con al menos un test de integración (F4 el Inbox; F10 la escritura del Outbox y F12 su relay). El reporte de unit tests mide líneas sobre `Logistica.Domain` + `Logistica.Application` con `coverage.runsettings` y lo genera `powershell -File scripts/test-cobertura.ps1` en `docs/testing/coverage/` (carpeta ignorada por git).

### 15.7 Riesgo aceptado

| Qué no se prueba | Riesgo que se acepta |
|---|---|
| **Concurrencia real sobre I11 e I9** | Dos peticiones simultáneas que creen ruta para el mismo repartidor o con el mismo paquete. I11 lo cubre físicamente el índice único filtrado `UX_rutas_repartidor_activa` e I9 el `xmin` de `paquetes_recibidos` (F13 reproduce el entrelazado de forma determinista), pero ningún test lanza dos transacciones a la vez |
| **Broker y Consul reales** | Los flujos de integración no levantan RabbitMQ ni Consul; los cubre la prueba de punta a punta `ms-api-gateway/pruebas/flujo-e2e.ps1` |
| **El relay del outbox contra un RabbitMQ real** | Se prueban la escritura del outbox, el ciclo del relay con un publicador falso (F12) y el inbox, no la publicación con *publisher confirms* |

---

## 16. Trazabilidad

La cadena completa, en el sentido en que hay que defenderla: del enunciado del cliente a la línea de test. Es lo que permite responder «¿dónde está implementada esta regla?» en un segundo.

| RN | Invariante | Método del dominio | Archivo de código | Test |
|---|---|---|---|---|
| RN-13 | **I1** | `RutaEntrega.Crear` | `src/Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Crear_con_lista_vacia_lanza_I1_RUTA_SIN_PARADAS` |
| RN-27 | **I2** (disponibilidad) | `Repartidor.AsignarRuta` | `src/Logistica.Domain/Repartidores/Repartidor.cs` | `RepartidorTests.AsignarRuta_sobre_no_disponible_lanza_I2_REPARTIDOR_NO_DISPONIBLE` |
| RN-27 | **I2** (capacidad) | `Repartidor.TieneCapacidadPara` + `CrearRutaCommandHandler` | `src/Logistica.Domain/Repartidores/Repartidor.cs`, `src/Logistica.Application/Rutas/CrearRuta/CrearRutaCommandHandler.cs` | `CrearRutaCommandHandlerTests.Handle_repartidor_sin_capacidad_lanza_I2_REPARTIDOR_NO_DISPONIBLE` |
| RN-13, RN-15 | **I3** | `RutaEntrega.Optimizar`, `RutaEntrega.Iniciar` | `src/Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaOptimizacionTests.Optimizar_sobre_ruta_no_pendiente_lanza_I3_RUTA_NO_PENDIENTE`; `RutaEntregaInvariantesTests.Iniciar_sobre_ruta_no_optimizada_lanza_I3_RUTA_NO_OPTIMIZADA` |
| RN-16 | **I4** | `RutaEntrega.ConfirmarEntrega`/`ReportarIncidencia` + `ParadaEntrega` (ambos niveles) | `src/Logistica.Domain/Rutas/RutaEntrega.cs`, `src/Logistica.Domain/Rutas/ParadaEntrega.cs` | `RutaEntregaInvariantesTests.ConfirmarEntrega_sobre_ruta_no_en_camino_lanza_I4_TRANSICION_INVALIDA`; `ParadaEntregaTests.ConfirmarEntrega_sobre_parada_ya_resuelta_lanza_I4_TRANSICION_INVALIDA` |
| RN-16 | **I5** | `ParadaEntrega.ConfirmarEntrega`/`ReportarIncidencia` | `src/Logistica.Domain/Rutas/ParadaEntrega.cs` | `ParadaEntregaTests.ConfirmarEntrega_con_constancia_pasa_a_ENTREGADO_y_deja_incidencia_nula` |
| RN-16 | **I6** | `RutaEntrega.Completar` | `src/Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Completar_con_paradas_pendientes_lanza_I6_PARADAS_PENDIENTES` |
| RN-16 | **I7** | `RutaEntrega.Completar` | `src/Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Completar_con_una_NO_ENTREGADO_da_CON_INCIDENCIAS_I7` |
| RN-13, RN-15 | **I8** | `RutaEntrega.Optimizar` (guard) + `ParadaEntrega.AsignarOrden` | `src/Logistica.Domain/Rutas/RutaEntrega.cs`, `src/Logistica.Domain/Rutas/ParadaEntrega.cs` | `RutaEntregaOptimizacionTests.Optimizar_con_tres_paradas_asigna_ordenes_1_a_n_sin_repetir_I8` |
| RN-17 | **I9** | — (orquestación) `CrearRutaCommandHandler` + `ReponerPaquetesAlCancelarRutaPolicy` | `src/Logistica.Application/Rutas/CrearRuta/CrearRutaCommandHandler.cs`, `src/Logistica.Application/Rutas/Policies/ReponerPaquetesAlCancelarRutaPolicy.cs` | `CrearRutaCommandHandlerTests.Handle_paquete_no_esta_POR_ASIGNAR_lanza_I9_PAQUETE_YA_ASIGNADO`; `ReponerPaquetesAlCancelarRutaPolicyTests.Handle_marca_por_asignar_los_paquetes_no_resueltos` |
| RN-10 | **I10** | — (orquestación) `CrearRutaCommandHandler` | `src/Logistica.Application/Rutas/CrearRuta/CrearRutaCommandHandler.cs` | `CrearRutaCommandHandlerTests.Handle_paquete_con_fecha_distinta_lanza_I10_PAQUETES_FECHA_DISTINTA` |
| RN-27 | **I11** | — (orquestación) `IRepartidorRepository.TieneRutaActivaAsync` + políticas + índice único filtrado | `src/Logistica.Infrastructure/Persistence/Repositories/RepartidorRepository.cs`, `src/Logistica.Application/Rutas/Policies/LiberarRepartidor*.cs`, `src/Logistica.Infrastructure/Persistence/Configurations/RutaEntregaConfig.cs` | `CrearRutaCommandHandlerTests.Handle_repartidor_con_ruta_activa_lanza_I11_REPARTIDOR_CON_RUTA_ACTIVA`; `LiberarRepartidorAlCompletarRutaPolicyTests.Handle_libera_al_repartidor_de_la_ruta_completada` |
| RN-17, M6 | **I12** | — (infraestructura) `PaqueteRecibidoStore.UpsertAsync` | `src/Logistica.Infrastructure/Persistence/PaqueteRecibidoStore.cs` | `ProcesarPaquetesListosCommandHandlerTests.Handle_reprocesar_el_mismo_paqueteId_no_duplica_I12` |
| RN-13 | **I13** | `RutaEntrega.Cancelar` | `src/Logistica.Domain/Rutas/RutaEntrega.cs` | `RutaEntregaInvariantesTests.Cancelar_ruta_ya_CANCELADA_lanza_I13_RUTA_NO_CANCELABLE` |
| RN-16, **RN-23** | **I14** | `PaqueteParaRuta` (ctor) + `ParadaEntrega` (ctor) + `RutaEntrega.ReportarIncidencia` + `PublicarIncidenciaEntregaRegistradaHandler` | `src/Logistica.Domain/Rutas/PaqueteParaRuta.cs`, `src/Logistica.Domain/Rutas/ParadaEntrega.cs`, `src/Logistica.Domain/Rutas/RutaEntrega.cs`, `src/Logistica.Application/Rutas/IntegrationEventHandlers/PublicarIncidenciaEntregaRegistradaHandler.cs` | `RutaEntregaInvariantesTests.ReportarIncidencia_conserva_PacienteId_y_ContratoCateringId_en_el_evento_I14`; `PublicarIncidenciaEntregaRegistradaHandlerTests.Handle_publica_…_con_el_payload_de_SISTEMA_8_14` |
| RN-17 | **I15** | `RutaEntrega.RetirarParadas` + `RetirarEntregasCanceladasCommandHandler` | `src/Logistica.Domain/Rutas/RutaEntrega.cs`, `src/Logistica.Application/Rutas/RetirarEntregasCanceladas/` | `RutaEntregaRetiroParadasTests.RetirarParadas_en_ruta_en_camino_lanza_I15_RUTA_NO_PENDIENTE_PARA_RETIRO`; `RetirarEntregasCanceladasCommandHandlerTests.Handle_retira_la_parada_de_una_ruta_pendiente_y_descarta_su_paquete_I15` |
| — | M4, M5 (Outbox, Inbox) | `OutboxIntegrationEventPublisher`, `ProcesadorMensajeIntegracion` | `src/Logistica.Infrastructure/Messaging/` | F4-InboxAtomico (`InboxAtomicoTests`), F10-OutboxAtomico (`OutboxAtomicoTests`), F12-RelayOutbox (`OutboxRelayTests`) |
| — | H3 (correlación) | `ContextoDeCorrelacion`, `CorrelacionMiddleware`, `OutboxIntegrationEventPublisher`, `ProcesadorOutbox`, `ProcesadorMensajeIntegracion` | `src/Logistica.Infrastructure/Correlacion/`, `src/Logistica.WebApi/Middleware/CorrelacionMiddleware.cs`, `src/Logistica.Infrastructure/Messaging/`, `src/Logistica.Infrastructure/Outbox/` | F15-Correlacion (`CorrelacionTests`, `ContextoDeCorrelacionTests`), F12-RelayOutbox (`OutboxRelayTests`) |
| — | S4, S5 (evidencias) | `EvidenciasController`, `PostgresEvidenciaStorage` | `src/Logistica.WebApi/Controllers/EvidenciasController.cs`, `src/Logistica.Infrastructure/Storage/` | F6-Evidencias (`EvidenciasTests`) |
| — | S4 (repartidor) | `AccesoARuta`, `AccesoARutaClaims` | `src/Logistica.Application/Abstractions/AccesoARuta.cs`, `src/Logistica.WebApi/Controllers/` | F14-PertenenciaRepartidor (`PertenenciaRepartidorTests`), `AccesoARutaTests` |
| — | D7, D8 (reloj y auditoría) | `Auditoria`, `HoraBolivia` | `src/Logistica.Infrastructure/Persistence/Auditoria.cs`, `src/Logistica.Infrastructure/Queries/HoraBolivia.cs` | F8-Auditoria (`AuditoriaTests`) |
| **RN-15** | (no numerada: es una precondición del VO) | `DireccionGeo` (ctor) y `DireccionGeo.DistanciaHasta` | `src/Logistica.Domain/Shared/DireccionGeo.cs`, `src/Logistica.Domain/Shared/Coordenadas.cs` | `DireccionGeoTests.Crear_con_coordenadas_nulas_lanza_DIRECCION_COORDENADAS_REQUERIDAS`; `RutaEntregaOptimizacionTests.Optimizar_con_paradas_reales_de_Santa_Cruz_produce_el_orden_esperado` |
| **RN-16** | (no numerada: es una precondición del handler) | `ConfirmarEntregaCommandHandler` + `ConstanciaEntrega` (ctor) | `src/Logistica.Application/Rutas/ConfirmarEntrega/ConfirmarEntregaCommandHandler.cs`, `src/Logistica.Domain/Shared/ConstanciaEntrega.cs` | `ConfirmarEntregaHandlerTests.Handle_sin_archivo_lanza_EVIDENCIA_ARCHIVO_REQUERIDO` |
| RN-12 | (no numerada: dato replicado) | — `EtiquetaPaquete` en el read model | `src/Logistica.Application/PaquetesRecibidos/EtiquetaPaquete.cs` | `ProcesarPaquetesListosCommandHandlerTests.Handle_paquete_valido_upsertea_un_PaqueteRecibido_mapeado_correctamente` |
| RN-21 | — | BC6 registra el motivo sin interpretarlo; la distinción imputable/no imputable es de BC4 | — | — |
| RN-23 | **I14** | La cadena completa: `ParadaEntrega.ContratoCateringId` → `IncidenciaEntregaRegistrada` → `IncidenciaEntregaRegistradaIntegrationEvent` | ver fila de I14 | ver fila de I14 |

**Dos filas de esta tabla se leen distinto y conviene señalarlo.** RN-21 no tiene implementación en BC6 **a propósito**: la regla dice que un día marcado voluntariamente por el paciente se pierde, y eso ocurre en BC4 sin que BC6 sepa nada. Aparece en la tabla para dejar constancia de que se evaluó y de por qué está vacía, no por omisión.

RN-15 y RN-16 no tienen una invariante numerada propia porque **están distribuidas**: RN-15 vive en la obligatoriedad de `Coordenadas` dentro de `DireccionGeo` y en I3/I8, que gobiernan la optimización; RN-16 vive en I4, I5, I6, I7 e I14 más la evidencia obligatoria del handler. Son las dos reglas centrales del microservicio y por eso su implementación es transversal, no puntual.

---

## 17. Guía de ejecución

### 17.1 Requisitos

- SDK de .NET 10 (`net10.0`, C# 13).
- Docker: PostgreSQL 16 para ejecutar localmente y para los tests de integración (Testcontainers).
- RabbitMQ y Consul solo hacen falta para ejecutar el servicio completo; los tests de integración no los usan (§15.4).

### 17.2 Configuración

Las claves se leen de `appsettings.json` y se sobrescriben con variables de entorno (el separador `:` pasa a `__`, por ejemplo `Jwt__Secret`).

| Clave | Valor por defecto | Uso |
|---|---|---|
| `ConnectionStrings:Postgres` | Sin valor en `appsettings*.json`: hay que darla siempre (variable `ConnectionStrings__Postgres`). El contenedor usa `Host=logistica_db;Port=5432;Database=logistica_db;…` | Base del servicio (`DependencyInjection.cs`) |
| `Database:MigrarAlArrancar` | `false` (en `Development` siempre se migra) | Aplica las migraciones al arrancar (§14.4) |
| `Jwt:Secret`, `Jwt:Issuer`, `Jwt:Audience` | Secreto: ninguno en `appsettings.json` (uno de desarrollo en `appsettings.Development.json`); `nurtricenter-gateway`, `nurtricenter-api` | S6: los mismos valores en todos los servicios; en el contenedor salen de `JWT_SECRET` (obligatorio, R-8), `JWT_ISSUER` y `JWT_AUDIENCE`. Sin `Jwt:Secret` el servicio no arranca (`SecretoJwtTests`) |
| `RabbitMq:HostName`, `Port`, `UserName`, `Password`, `Exchange`, `Cola` | `localhost`, `5672`, `guest`, `guest` (solo un broker local de desarrollo; el compose exige `RABBITMQ_USER`/`RABBITMQ_PASSWORD` del `.env`), `nurtricenter.events`, `ms-logistica.eventos` | Broker (§21.1) |
| `ServiceDiscovery:ServiceDiscoveryAddress`, `Host`, `Port`, `ServiceId` | `http://localhost:8500`, `localhost`, `5060`, `ms-logistica` | Registro en Consul (H1) |
| `ServiceDiscovery:ReRegistroSegundos` | `10` | Cada cuánto `ServiceRegistration` comprueba su registro y lo rehace si Consul lo perdió (R-1, `MantenedorDeRegistro`) |

### 17.3 Ejecución

| Qué | Comando (desde `elvis/ms-logistica-entrega-modulo4`) |
|---|---|
| Compilar | `dotnet build` (solución `Logistica.slnx`: 4 proyectos en `src/` y 4 en `tests/`) |
| Ejecutar localmente | `ConnectionStrings__Postgres=<cadena> dotnet run --project src/Logistica.WebApi` → `http://localhost:5060/swagger`. Sin RabbitMQ, `/health` responde 503 |
| Contenedor propio | `docker compose up -d --build`: PostgreSQL (puerto host 5436) y la API (puerto host 5060, `ASPNETCORE_ENVIRONMENT=Production`, migraciones al arrancar). Requiere antes la infraestructura común del repositorio `ms-api-gateway` (Consul, RabbitMQ y gateway en la red `nurtricenter_net`) |
| Sistema completo | `ms-api-gateway/docker-compose.sistema.yml` |
| Migración nueva | `dotnet ef migrations add <Nombre> --project src/Logistica.Infrastructure --startup-project src/Logistica.WebApi` |
| Pruebas | Según §15 |
| Demostración | Colección `NUR-TRICENTER-Defensa` y script `pruebas/flujo-e2e.ps1` del repositorio `ms-api-gateway`, de una sola pasada y contra base limpia: I11 no distingue un ensayo anterior de la demostración |

---

## 18. Decisiones de diseño

Solo decisiones reales, cada una con su alternativa descartada y su coste. Una decisión sin alternativa descartada no es una decisión: es una descripción, y por eso no entra en estas tablas.

### 18.1 Modelado del dominio

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| `Repartidor` como Aggregate Root propio | Entidad dentro de `RutaEntrega` | Su ciclo de vida es independiente: existe sin rutas y sobrevive a todas. Como entidad hija, `OnDelete.Cascade` haría que borrar una ruta borrase a la persona. **Coste:** la ruta no puede validar por sí sola la disponibilidad, y I2 e I11 pasan a ser invariantes de orquestación probadas en Application |
| La ruta referencia al repartidor **por id** | Navegación al objeto `Repartidor` | El límite del agregado es el límite de la transacción. Referenciar por id hace **explícito** que el cruce existe en vez de esconderlo en una navegación. **Coste:** cada handler que necesite ambos hace dos consultas |
| `ParadaEntrega` como entidad hija | Agregado propio referenciado por id | I4 exige comprobar el estado de la ruta **y** el de la parada en la misma operación. Separarlos sustituiría una invariante local por consistencia distribuida dentro del mismo microservicio. **Coste:** no existe un repositorio de paradas y toda operación entra por la ruta, incluso las que solo tocan una parada |
| `PaqueteParaRuta` como VO de entrada al agregado | Pasar el DTO de Application, o cinco parámetros sueltos, a `Crear` | Da al dominio un tipo completo y ya validado, y convierte «toda parada tiene paciente y contrato» (I14) en una **garantía estructural** en vez de una convención. **Coste:** un tipo más que no se persiste y que hay que construir en el handler |
| `EstadoEntrega` con cuatro valores | Un quinto valor `INCIDENCIA` | La incidencia ya está representada por la presencia del VO. Un estado adicional sería redundante y permitiría combinaciones inconsistentes: `INCIDENCIA` sin incidencia, `NO_ENTREGADO` con constancia. **Coste:** hay que leer el VO para saber por qué falló una parada, no basta el estado |
| Constancia e incidencia como **dos VO opcionales excluyentes** | Un único VO `ResultadoEntrega` con un discriminador, o una jerarquía de herencia | Los dos VO tienen campos distintos y validaciones distintas: la constancia exige receptor y URL, la incidencia exige descripción y acepta la foto vacía. Un tipo único obligaría a nulables en ambos lados y a validación condicional. **Coste:** la exclusión mutua no la expresa el tipo y hay que garantizarla en código (I5), y la respalda además el `CHECK` de §14.3 (D-08) |
| Miembros de enum en `SCREAMING_SNAKE_CASE` | Miembros en PascalCase más una conversión explícita `ToWire`/`FromWire` en cada frontera | Elimina la conversión: el binding multipart, la serialización JSON y la columna de la base usan literalmente el mismo texto que el contrato del catálogo. Con PascalCase, un `motivo=DIRECCION_NO_ENCONTRADA` entrante **no coincide ni ignorando mayúsculas** y produce un 500 en el motivo compuesto más frecuente. **Coste:** se rompe la convención de nomenclatura de C# en cinco enums |
| BC6 **no clasifica** los motivos de incidencia | Filtrar aquí los imputables a la empresa antes de publicar | RN-23 es de BC4. Si BC6 filtrara, BC4 no podría cambiar su política de reposición sin desplegar BC6. **Coste:** BC4 recibe eventos que a veces no le sirven para nada |
| `PaqueteRecibido` como read model | Modelarlo como agregado propio de BC6 | El paquete es de BC5. Modelarlo como agregado implicaría declarar reglas de negocio sobre algo que este contexto no gobierna. **Coste:** vive a caballo entre Application e Infrastructure y no participa del `UnitOfWork` |

### 18.2 El algoritmo de optimización

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| **Vecino más cercano sobre distancia haversine** | **TSP exacto por Held-Karp** (`O(2ⁿ·n²)`) o por programación lineal entera con solver | Inviable pasadas ~20 paradas, y el solver mete una dependencia de librería o de red **dentro del dominio**. Para 5–20 paradas urbanas la diferencia con el óptimo son minutos, sobre una estimación que ya asume 30 km/h planos. **Coste:** la ruta no es óptima y puede dejar un último tramo largo |
| **Vecino más cercano sobre distancia haversine** | **API externa de ruteo** (OSRM, OpenRouteService, Google Directions), que además usaría calles reales y tráfico | Es la alternativa que produciría mejores rutas. Se descarta por cuatro costes: llamada de red **en el camino crítico** —proveedor caído, día sin rutear—, clave de API que gestionar, resultado **no reproducible** que rompe los tests numéricos verificables a mano, y acoplamiento del dominio a un servicio externo. **Coste:** se ignoran sentidos de circulación, obras y tráfico |
| Sin fase de mejora local | **2-opt** sobre el resultado del vecino más cercano | Corregiría la limitación conocida a cambio de otro `O(n²)` por iteración y de un test numérico mucho más difícil de verificar a mano. El enunciado pide determinar la ruta, no minimizarla de forma óptima. **Coste:** se renuncia a una mejora típica del 5–10 % en distancia |
| Optimización **dentro del agregado** | Servicio de dominio, o servicio de infraestructura | El orden es **estado del agregado**. Externalizarlo obligaría a exponer las paradas mutables para reordenarlas desde fuera, rompiendo I8. Y el algoritmo es función pura sobre datos en memoria: no hay nada en él que justifique salir. **Coste:** el agregado tiene 25 líneas de cálculo geométrico |
| El **origen viaja en el comando** | Sede fija en `appsettings.json` | Evita introducir una pieza de infraestructura no modelada que el dominio tendría que ir a buscar, y permite recalcular desde otro punto de partida. **Coste:** el cliente HTTP envía la dirección de partida en cada llamada |
| La distancia total **no incluye el retorno** al origen | Circuito cerrado que vuelve al depósito | El repartidor termina su jornada en la última entrega. Sumar el retorno inflaría el tiempo con un tramo que nadie recorre. **Coste:** la métrica no es comparable con la de un TSP clásico sin corregir ese tramo |
| **Guard explícito de I8** al final del cálculo | Confiar en que el bucle produce `1..n` por construcción | Sin el guard, el orden correcto es una propiedad **emergente** que cualquier refactor puede romper en silencio. **Coste:** una comparación de listas por optimización |
| `_optimizada` como **shadow property** | Propiedad pública, o derivarla de `Orden >= 1` | I3 debe seguir en pie tras releer el agregado, y no es información que el cliente deba poder fijar. La derivación se usa **solo** en el DTO de lectura, donde no sostiene ninguna invariante. **Coste:** una columna que no corresponde a ninguna propiedad pública |

### 18.3 Evidencias de entrega — la respuesta a RN-16

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| Evidencia con **upload de archivo real** | Guardar solo una URL provista por el cliente, o un simple `bool entregado` | **Es la decisión central del microservicio.** El enunciado dice que «se han reportado de que el paciente no recibió su alimentación ya que **no se tienen constancias** de las entregas». Un booleano es exactamente lo que ya existía: la palabra del repartidor contra la del paciente, sin nada detrás. Una URL sin archivo tampoco prueba nada — el cliente podría inventarla. **Solo un archivo que el propio sistema recibió, guardó y sirve** convierte la constancia en prueba. **Coste:** hay que gestionar almacenamiento de binarios, y los dos endpoints de entrega son multipart en vez de JSON |
| Binario en PostgreSQL, en una tabla **`evidencias` (`bytea`) propia** | Archivo en disco con metadatos en base, o S3/MinIO | La evidencia se escribe en **la misma transacción** que la constancia o la incidencia: un rechazo del dominio no deja nada, y nunca hay una URL sin evidencia detrás. Viaja con los backups de la base y no depende del disco del contenedor. Al estar en su propia tabla, las filas de `paradas_entrega` siguen pequeñas: el historial de constancias no arrastra megabytes. **Coste:** la base crece con las imágenes (máximo 5 MB cada una) y cada lectura pasa por la base |
| Almacenamiento **tras el puerto `IEvidenciaStorage`** | Acceder a la tabla desde los handlers | El dominio y la aplicación no saben dónde se guarda el binario: cambiar a disco o a S3/MinIO solo toca la implementación del puerto. **Coste:** la implementación debe respetar que no guarda: el commit es del `UnitOfWork` |
| URL `/evidencias/{evidenciaId}` con un `Guid` nuevo por evidencia | Un nombre de archivo compuesto, `{paradaId}-{timestamp}{ext}` | El id es la PK de la fila y se valida con `TryParse`; no hay rutas de archivo que sanear. Las evidencias de una parada se agrupan por `parada_id`, que lleva índice. **Coste:** la URL no dice a qué parada pertenece la evidencia; hay que leer la fila |
| Evidencia **obligatoria al confirmar, opcional al reportar** | Obligatoria en ambos, u opcional en ambos | Una constancia sin prueba no resuelve el reclamo, que es todo el motivo de RN-16. Una incidencia por paciente ausente puede no tener **nada que fotografiar**, y exigirla empujaría al repartidor a inventar una evidencia o, peor, a no reportar y dejar el fallo invisible. **Coste:** dos endpoints casi idénticos con reglas distintas, que hay que documentar para que no parezca un descuido |
| La evidencia se registra **antes** de validar el estado del agregado, sin guardar | Cargar el agregado, validar y registrar la evidencia después | La URL hace falta para construir la constancia, y como el storage solo agrega la fila a la unidad de trabajo, un rechazo por I4, I5 o I14 no guarda nada. **Coste:** el contenido se lee a memoria antes de saber si la transición es válida |
| `GET /api/constancias` correlaciona por **`pacienteId`**, con el nombre como filtro auxiliar | Buscar solo por nombre del paciente | Los nombres no son únicos, cambian, se escriben de varias formas y **fallan en silencio encontrando a otra persona** (§9.3). **Coste:** la mesa de reclamos necesita resolver el identificador del paciente antes de la búsqueda formal |

### 18.4 Integración y contratos

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| `pacienteId` en las paradas y en los eventos | Correlacionar por `pacienteNombre` | Dos pacientes pueden llamarse igual; BC1 y BC4 necesitan una clave estable para imputar la entrega al historial y al contrato correctos. Un nombre equivocado no falla: **encuentra a otro** (§9.3). **Coste:** el evento lleva un campo que solo sirve para correlacionar |
| `contratoCateringId` **obligatorio y transportado sin interpretar** | Resolverlo consultando a BC4 cuando llega la incidencia | Una consulta síncrona acoplaría BC6 a la disponibilidad de BC4 **en el camino crítico**: con BC4 caído, el repartidor no podría reportar una incidencia. **Coste:** BC6 arrastra un dato que no usa para nada propio |
| Idempotencia que **ignora** el duplicado | Upsert *last-write-wins* sobre el registro existente | Un reenvío podría devolver a `POR_ASIGNAR` un paquete ya `ASIGNADO` y permitir asignarlo a dos rutas, violando I9 **en silencio**. Un evento reenviado no puede deshacer una decisión operativa posterior. **Coste:** una corrección de datos de BC5 sobre un paquete ya conocido no se aplica |
| Eventos de integración **separados** de los de dominio | Publicar el evento de dominio directamente hacia fuera | El evento de dominio es interno y puede cambiar; el de integración está congelado. Sin la separación, renombrar una propiedad de un VO rompería a BC1 y BC4. **Coste:** tres traductores y seis DTO que mantener sincronizados con el catálogo §5 |
| **Cuatro** eventos de dominio no se traducen | Publicar los siete «por si acaso» | `RutaCreada`, `RutaIniciada`, `RutaCompletada` y `RutaCancelada` son hechos internos. Publicarlos convertiría en contrato público algo que hoy puede cambiarse sin coste. **Coste:** un consumidor externo no puede saber cuándo empezó una ruta |
| El manejador deserializa directamente al record del contrato (`PaquetesListosParaEntrega`) | Un DTO intermedio que se mapea al contrato | Elimina la traducción intermedia donde un campo puede perderse en silencio. **Coste:** el record de Application queda atado a la forma del mensaje |

### 18.5 Arquitectura y persistencia

| Decisión | Alternativa descartada | Motivo y coste asumido |
|---|---|---|
| Liberación del repartidor y reposición de paquetes en **políticas** | Dentro de los handlers de comando | Son consecuencias del **hecho ocurrido**, no del comando. En el handler habría que duplicarlas entre completar y cancelar, y un tercer camino futuro las olvidaría. **Coste:** el efecto de un comando no se lee entero en su handler |
| `RutaCancelada` lleva los paquetes no resueltos | Que la política vuelva a cargar la ruta | El hecho lleva consigo todo lo que sus consecuencias necesitan; evita una segunda consulta y que la política dependa del agregado. **Coste:** un evento con un payload mayor |
| **Sin `jsonb`** en este microservicio | `OwnsMany(...).ToJson()` como en BC2 y BC5 | El anidamiento es poco profundo y los campos **se consultan y filtran sueltos**, que es justo el criterio que §14.4 excluye. **Coste:** 21 columnas en `paquetes_recibidos` en vez de una |
| Índice único filtrado para I11 | Confiar solo en `TieneRutaActivaAsync` | La convención de claves (§14.4) exige respaldo físico para «máximo un X activo por Y», y aquí el predicado **sí** es un filtro estático evaluable por fila. **Coste:** una colisión concurrente llega como violación de unicidad de PostgreSQL, y el middleware tiene que reconocer el índice por su nombre para responder 409 `I11_REPARTIDOR_CON_RUTA_ACTIVA` (§11.9) |
| Un solo código `I2_REPARTIDOR_NO_DISPONIBLE` para disponibilidad y capacidad | Dos códigos distintos | Son dos caminos de la misma invariante operativa: este repartidor no puede tomar esta ruta. El mensaje del `Error` los distingue. **Coste:** el código por sí solo no dice cuál de las dos causas fue |
| `Joseco.DDD.Core` 1.0.2 como núcleo DDD | Un SharedKernel propio dentro de `Logistica.Domain` | La guía raíz (`CLAUDE.md` §6) fija este núcleo para los servicios .NET de elvis, y un kernel propio por repositorio hace divergir seis definiciones de `Error`, `Entity` y `IUnitOfWork` que deberían ser idénticas. **Coste:** se hereda la firma de `IRepository<T>` tal cual —`GetByIdAsync(Guid id, bool readOnly = false)`, sin `CancellationToken`— y una `Entity` con `Guid Id` no genérico, de modo que los IDs tipados de agregado tienen que ser propiedades computadas (§5.3) |
| `CultureInfo.InvariantCulture` fijada como cultura del hilo | Dejar la cultura del sistema operativo | El binding `[FromForm]` de `decimal?` usa `CultureInfo.CurrentCulture`. En un host con coma decimal (`es-BO`), `-17.7654` se interpreta como fuera de rango en vez de como la latitud enviada. **La cultura del servidor no debe decidir si el binding funciona.** **Coste:** cualquier formato regional deseado hay que pedirlo explícitamente |
| Mapa servido como HTML por la propia API | Una aplicación cliente separada | Es material de demostración de RN-15. Una página autocontenida con Leaflet y OpenStreetMap no necesita build, servidor propio ni claves de API. **Coste:** un handler de query que genera HTML, y una dependencia de CDN externo para el visor |

### 18.6 Convenciones técnicas que condicionan el código

Se fijan en las reglas comunes (`CLAUDE.md`) y se listan aquí porque afectan a lo que BC6 escribe.

| Decisión | Qué implica aquí | Dónde se desarrolla |
|---|---|---|
| **MediatR pineado en 12.5.0** | Última versión bajo MIT; 13+ exige licencia y la avisa en cada `dotnet build`. `Joseco.DDD.Core` 1.0.2 depende de `MediatR.Contracts` 2.0.1, de la rama 12 | `Logistica.Application.csproj` |
| **Ningún evento de integración depende de `OccuredOn`** | El núcleo lo fija con `DateTime.Now` (hora local) y no se puede modificar; las marcas de los eventos y del outbox se fijan en UTC | §9.5 |
| **Nunca `Parse`, siempre `TryParse`** | Ninguna conversión de texto a enum, número o `Guid` lanza una excepción nativa: la conversión fallida lanza `DomainException` con código de catálogo | §13 |
| **El middleware traduce `ArgumentException` a 400 `VALOR_INVALIDO`** | Red de seguridad para el `ArgumentException` que lanza `Entity(Guid.Empty)` desde el núcleo, que no se puede modificar. Los ids se generan con `Guid.NewGuid()` dentro de los factories | §11.9 |

---

## 19. Desviaciones conocidas

Solo las que existen hoy entre este documento, las reglas comunes y el código.

### 19.1 a 19.4 Desviaciones D-01 a D-15

El código cita algunos de estos identificadores (`// D-09 (§19.2)` y similares); se conservan para que esas citas tengan destino.

| # | Severidad (§) | Tema | Estado |
|---|---|---|---|
| **D-01** | Alta (19.1) | Respaldo físico de I11 | **Corregida.** Índice único filtrado `UX_rutas_repartidor_activa` (§14.3) |
| **D-02** | Alta (19.1) | Optimizar desde un origen explícito | **Corregida.** `RutaEntrega.Optimizar(origen)` parte del `origen` del comando, nunca de la primera parada (§12.4) |
| **D-04** | Media (19.2) | Historial de constancias filtrable por paciente | **Corregida.** `GetHistorialConstanciasQuery(Desde, Hasta, PacienteId?, PacienteNombre?)` (§10.2) |
| **D-05** | Media (19.4) | `Clonar()` en todos los VO de varios campos | **Corregida** (§5.4) |
| **D-06** | Media (19.2) | Índice `(fecha_entrega, estado)` en `paquetes_recibidos` | **Corregida** (§14.3) |
| **D-07** | Media (19.2) | Índice sobre `rutas.fecha` | **Corregida.** `IX_rutas_fecha` (§14.3) |
| **D-08** | Media (19.2) | `CHECK` de I5 en la base | **Corregida.** `CK_paradas_entrega_constancia_incidencia_excluyentes` (§14.3) |
| **D-09** | Media (19.2) | Validación de tipo y tamaño de la evidencia | **Corregida**. `EvidenciaArchivoValidator` en Application: `.jpg`, `.jpeg` o `.png` y máximo 5 MB (§13.2). El `Content-Type` se deduce de la extensión validada |
| **D-11** | Baja (19.3) | `Completar()` no comprueba explícitamente `EN_CAMINO` | **Abierta, aceptada.** Garantía derivada: las paradas solo se resuelven desde `EN_CAMINO` (I4), así que I6 no se cumple antes (§5.6) |
| **D-13** | Baja (19.3) | El historial carga todas las rutas del rango y filtra en memoria, sin paginar | **Abierta.** `GetHistorialConstanciasHandler`; con un año de operación la consulta crece sin techo |
| **D-14** | Baja (19.3) | El mapa carga Leaflet 1.9.4 desde `unpkg.com` | **Abierta, aceptada** para material de demostración: sin Internet la página responde 200 pero no se dibuja |

DV-1 (reloj de la constancia y de la incidencia) está cerrada: `TimeProvider` en los dos handlers y `fechaHora` devuelta en `-04:00`. D-03, D-10, D-12 y D-15 están cerradas y ningún código las cita: `Cancelar` (I13) y los cinco estados de ruta existen, los enums van en `SCREAMING_SNAKE_CASE`, `MarcarEnCamino()` es `internal` y el read model usa `EstadoAsignacion`.

### 19.5 Desviaciones vigentes

| # | Qué dice la regla o el documento | Qué hace el código | Acción |
|---|---|---|---|
| **DV-2** | D6: ningún dato faltante se completa con un valor inventado (coordenadas por defecto) | `paquetes.listos` puede llegar con las coordenadas del centro de Santa Cruz que pone ms-produccion-alimentos (§21.7) | Excepción aceptada a D6: la parada se optimiza con esas coordenadas hasta que BC4 registre las reales |

---

## 20. Fuera de alcance

### 20.1 Historias documentadas pero no implementadas

**HU-43 — «Como paciente, quiero recibir una notificación cuando mi paquete ha sido entregado para confirmar su recepción».**

Está **fuera del alcance del sistema**: ningún microservicio notifica hoy al paciente, al repartidor ni al administrador. Se documenta aquí porque BC6 es el microservicio que la habilita:

- **`entrega.confirmada` ya se publica con su contrato** (el catálogo de eventos del sistema): `rutaId`, `paradaId`, `paqueteId`, `pacienteId`, `pacienteNombre` y el objeto `constancia` con tipo, URL de evidencia, receptor, fecha-hora y coordenadas de confirmación, presentes aunque valgan `null`. BC1 lo consume y lo guarda en el historial de entregas del paciente (R-4).
- Se escribe en el outbox **en la misma transacción** que la constancia (M4): no existe un instante en el que la entrega esté grabada y el evento no.
- Lleva `pacienteId`, la clave estable con la que un notificador localizaría al destinatario, y `urlEvidencia`, que haría útil la notificación.

Lo que falta para HU-43 no es un dato ni un evento: es un canal de salida (correo, SMS, push) y un consumidor que lo use. El día que exista, BC6 no cambia.

### 20.2 Capacidades técnicas fuera de alcance

- **Emisión del token y gestión de usuarios.** Los emite el API Gateway (`POST /auth/login`); BC6 solo valida el JWT (S2, S6).
- **CORS.** No está configurado: la única entrada pública es el gateway (S1).
- **Frontend.** El mapa Leaflet es una página servida por la API, no una aplicación cliente. No hay app de repartidor ni panel de administrador.
- **Concurrencia real sobre I11 en tests** (§15.7).

### 20.3 Capacidades de negocio fuera de alcance

- **Geocodificación.** Las direcciones llegan con coordenadas ya resueltas por BC4, dueño de la libreta de direcciones. **BC6 las exige, no las calcula** (§4.1).
- **Clasificación de motivos imputables.** BC6 registra el motivo tal como lo reporta el repartidor. Decidir si repone un día es RN-23 y vive en BC4 (§12.3).
- **Reprogramación automática de entregas fallidas.** Una incidencia **no genera una nueva parada aquí**. La compensación se resuelve en BC4 añadiendo un día al final del calendario, y ese día volverá a BC6 en su momento como un paquete nuevo con su propio `paqueteId`.
- **Reasignación de paradas entre rutas activas.** Un paquete solo vuelve al pool si su ruta **se cancela por completo** (I9). Mover una parada de una ruta a otra no está modelado, y hacerlo exigiría decidir qué ocurre con el orden calculado de ambas rutas.
- **Rastreo en tiempo real del repartidor.** No se registra la posición del vehículo durante el recorrido; solo las **coordenadas puntuales del momento en que se confirma cada entrega**, que es lo que RN-16 necesita para contrastar contra la dirección registrada.
- **Múltiples vehículos por repartidor, o varios repartidores por ruta.** Un repartidor tiene un vehículo y como máximo una ruta activa (I11).
- **Nómina, turnos, ausencias y gestión de flota.** `Repartidor` existe para poder asignarle una ruta, no para gestionar recursos humanos (fuera del alcance del caso de estudio). Por eso su único estado mutable es `Disponible` y no una máquina de estados (§7.3).
- **Reparto de paquetes entre varias rutas de forma automática.** Quién lleva qué lo decide el administrador enviando la lista de `paqueteIds`; BC6 valida las restricciones (I2, I9, I10, I11) pero **no propone** una distribución.
- **Ventanas horarias de entrega.** El algoritmo optimiza por distancia, no por franjas de disponibilidad del paciente. Introducirlas convertiría el problema en un *Vehicle Routing Problem with Time Windows*, que no admite la heurística de §12.4.
- **Costes de reparto, consumo de combustible o liquidación al repartidor.** No hay ningún dato monetario en este microservicio: `Money` vive en BC3.

---

## 21. Integración con el sistema

Cómo participa BC6 en el sistema integrado. Las reglas comunes (M, S, H) están resumidas en `CLAUDE.md` y los contratos de cada evento en el catálogo de eventos del sistema; aquí solo se describe lo que hace este servicio. No hay HTTP entre microservicios (A4): todo lo que entra de otro servicio llega por RabbitMQ.

### 21.1 Topología del broker (M1–M3)

| Pieza | Valor en BC6 |
|---|---|
| Exchange | Topic durable `nurtricenter.events` (`RabbitMq:Exchange`) |
| Cola propia | `ms-logistica.eventos` (`RabbitMq:Cola`), durable, con `x-dead-letter-exchange` = `nurtricenter.events.dlx` |
| DLQ | `ms-logistica.eventos.dlq`, enlazada al DLX |
| Routing keys enlazadas | Una por manejador registrado (`IManejadorEventoIntegracion`): `paquetes.listos` (`PaquetesListosManejador`), `contrato.cancelado` (`ContratoCanceladoManejador`), `calendario.cancelado` (`CalendarioCanceladoManejador`) |
| Routing keys publicadas | `ruta.optimizada` (informativo, M8), `entrega.confirmada` (con efecto en BC1: historial de entregas, R-4), `incidencia_entrega.registrada` (con efecto en BC4, que solo repone un día con `PAQUETE_DANADO`, y en BC1: historial de entregas) |

Qué hace BC6 con cada evento consumido está en §9.2; la serialización (camelCase, enums como string, marcas en UTC) en §9.5.

### 21.2 Publicación: Outbox (M4)

`OutboxIntegrationEventPublisher` agrega la fila a `outbox_messages` dentro de `UnitOfWork.CommitAsync`, antes de `SaveChangesAsync`: el evento se guarda en **la misma transacción** que el agregado. `OutboxPublisherBackgroundService` (`Infrastructure/Outbox/`) ejecuta cada 3 s un ciclo de `ProcesadorOutbox`, que publica con `RabbitMqPublicador` (detrás de `IPublicadorOutbox`) usando *publisher confirms*; el `message_id` es el `Id` de la fila, el `correlation_id` es la columna `correlation_id` de la fila (o, si es nula, el mismo `Id`; H3, §21.8) y `procesado_en` marca las publicadas.

- **Una réplica por fila.** En una transacción toma hasta 20 filas pendientes (`procesado_en` y `fallido_en` nulos) en orden de `ocurrido_en` con `FOR UPDATE SKIP LOCKED`, y las marca antes del commit: con varias réplicas, cada fila la publica un solo relay.
- **Broker caído.** Si `AsegurarConexion` falla, corta el ciclo sin contar intentos: la fila no tiene la culpa.
- **Fila envenenada.** Si falla la publicación de una fila con el broker disponible, suma un intento (`intentos`, `ultimo_error`) y corta el lote para conservar el orden. Al llegar a **10 intentos** marca `fallido_en`, lo registra como error y sigue con la siguiente: la fila apartada queda para revisarla a mano. Índice sobre `(procesado_en, fallido_en, ocurrido_en)`.

### 21.3 Consumo: inbox y DLQ (M3, M5, M6)

- `ConsumidorEventosIntegracion` despacha cada mensaje a `ProcesadorMensajeIntegracion`. Si el mensaje no trae `message_id`, usa el SHA-256 de la routing key y el cuerpo.
- **Inbox atómico (M5).** `ProcesadorMensajeIntegracion` abre una transacción, ejecuta el manejador con el mismo `DbContext`, agrega la fila de `eventos_procesados` y confirma todo junto. Un `message_id` ya registrado se reconoce como duplicado y se confirma sin efecto. Lo prueba F4-InboxAtomico.
- **DLQ (M3).** Un payload que incumple el contrato (`JsonException`, `ArgumentException`, `FormatException` o `DomainException` de una regla de negocio) o sin manejador ⇒ `AlDeadLetter` ⇒ `BasicReject(requeue: false)`, directo a la DLQ. Un error transitorio ⇒ `Reintentar` ⇒ `BasicNack(requeue: true)` la primera vez; si ya era una reentrega (`Redelivered`) y vuelve a fallar, va a la DLQ.
- **Idempotencia propia (M6).** `paquetes.listos` ignora un `paqueteId` ya conocido (I12, §9.3); las cancelaciones solo retiran lo que sigue pendiente (I15), así que reaplicarlas no cambia nada.
- Si RabbitMQ se cae, el consumidor reconecta solo.

### 21.4 Seguridad (S2–S6)

| Regla | Implementación en BC6 |
|---|---|
| JWT (S2, S6) | Validado de nuevo en el servicio con `Jwt:Secret`, `Jwt:Issuer` (`nurtricenter-gateway`) y `Jwt:Audience` (`nurtricenter-api`). El rol viaja en el claim `rol` (`RoleClaimType = "rol"`); un token con más de un `rol` no tiene ninguno (403) |
| Autenticación por defecto (S8) | `FallbackPolicy` autenticada: solo `/health` es anónimo |
| Roles (S3) | `RepartidoresController`, `PaquetesController`, `EntregasController`, `ConstanciasController`: `admin`. `RutasController`: `admin` y `repartidor` para leer; crear, optimizar, completar y cancelar solo `admin`. `ParadasController`: `admin` y `repartidor` (HU-40, HU-41). `EvidenciasController`: `admin`, `repartidor` y `paciente` (§11) |
| Pertenencia (S4) | Con rol `paciente`, `EvidenciasController` lee el claim `paciente_id` y solo sirve la evidencia de una parada de ese paciente (§11.7). Con rol `repartidor`, las rutas y paradas se operan y se leen solo si son del repartidor del claim `repartidor_id` (`AccesoARuta`). En los dos casos, sin claim o con un recurso ajeno ⇒ 403 `ACCESO_DENEGADO` |
| Evidencias (S5) | Viven en la tabla `evidencias` (`bytea`), se escriben en la misma transacción que la constancia o la incidencia y se sirven solo autenticadas por `GET /evidencias/{evidenciaId}`, con `ETag` (SHA-256 del contenido) y `Cache-Control: private` (§11.7, §14.2.6) |

### 21.5 Descubrimiento y salud (H1, H2)

- **Consul (H1).** `RegisterServiceToServiceDiscovery` registra el servicio como `ms-logistica` (`ServiceDiscovery:ServiceId`) con health check a `GET /health` y lo mantiene: si Consul lo pierde, lo rehace en ≤ 10 s (R-1); el gateway lo expone bajo `/logistica/**`.
- **`/health` (H2).** Anónimo; comprueba la base y el broker (`RabbitMqHealthCheck`) y responde el JSON común `{estado, componentes[{nombre, estado}]}` con `DISPONIBLE`/`NO_DISPONIBLE`, 200 o 503 (§11.10).
- **Contenedor.** `Dockerfile` y `docker-compose.yml` propios (§17), sin volumen de evidencias: viven en PostgreSQL.

### 21.6 Reloj y fechas de auditoría (D7, D8)

- `TimeProvider.System` se registra en `DependencyInjection.cs`; los tests lo reemplazan por un reloj fijo.
- Las fechas de creación y modificación las fija `Auditoria.Aplicar` desde `LogisticaDbContext`, nunca el handler, y se devuelven en UTC-4 con `-04:00` (`HoraBolivia`, §14.2.5). Lo prueba F8-Auditoria.
- La `fechaHora` de la constancia y de la incidencia sale del `TimeProvider` inyectado en el handler y se devuelve en `-04:00`. Lo prueba F8-Auditoria.

### 21.7 Coordenadas de `paquetes.listos`

BC6 **sigue sin geocodificar**: `DireccionGeo` exige coordenadas.

- **Dirección.** ms-produccion-alimentos arma el evento con la dirección que le informa ms-catering (`calendario.creado`, `direccion_entrega.cambiada`).
- **Coordenadas faltantes.** Si esa dirección no trae coordenadas, Producción envía las del **centro de Santa Cruz (-17.7833, -63.1821)** (`EntregarALogisticaCommandHandler`). La ruta se optimiza igual, pero esa parada queda ubicada en el centro hasta que BC4 registre las coordenadas reales. Es una excepción aceptada a D6 (DV-2, §19.5).
- **`contratoCateringId`.** Llega desde la réplica de Producción (`servicio.contratado`). Si falta, BC6 lo rechaza con `PAQUETE_LISTO_CONTRATO_CATERING_REQUERIDO` y el mensaje va a la DLQ.
- En los tests de integración, el paquete de la precondición (`PrecondicionHelper.CrearPaqueteAsync`) se entrega a `PaquetesListosManejador` con el payload JSON del contrato, igual que lo haría el consumidor pero sin broker.

### 21.8 Correlación y logs (H3)

- **Contexto.** `ContextoDeCorrelacion` (`Infrastructure/Correlacion/`) guarda el id en un `AsyncLocal`; `Establecer` restaura el anterior al liberarse. Válido si cumple `^[A-Za-z0-9._-]{1,64}$`; si no, se genera un GUID en formato `N` (32 hex). Nunca se rechaza una petición ni un mensaje por esto.
- **HTTP.** `CorrelacionMiddleware` es el primero del pipeline (antes de Swagger y de `ExceptionHandlingMiddleware`): lee `X-Correlation-Id`, lo valida o genera, lo fija como contexto y lo devuelve en **toda** respuesta, también en 401, 403, 404, 413, 415 y 500 (`Response.OnStarting`).
- **Outbox.** `OutboxIntegrationEventPublisher` guarda `correlation_id = ContextoDeCorrelacion.Actual ?? Nuevo()` en cada fila; el relay lo publica como propiedad AMQP (§21.2). BC6 no tiene jobs programados que escriban en el outbox.
- **Consumo.** `ConsumidorEventosIntegracion` pasa el `correlation_id` del mensaje a `ProcesadorMensajeIntegracion`, que fija como contexto ese valor (o el `message_id` efectivo si falta o es inválido) durante inbox + efecto + outbox: los eventos que emite el manejador lo heredan.
- **Logs.** El middleware y el procesador abren `ILogger.BeginScope` con `CorrelationId`; `Logging:Console:FormatterName=simple` y `Logging:Console:FormatterOptions:IncludeScopes=true` en `appsettings.json` lo imprime en cada línea, así `docker compose logs | grep <id>` sigue la petición y los mensajes. El relay lo incluye en el log de cada publicación.
