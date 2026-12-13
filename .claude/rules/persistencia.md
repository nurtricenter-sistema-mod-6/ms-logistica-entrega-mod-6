---
description: Reglas de EF Core, mapeo y migraciones para la capa Infrastructure
paths:
  - "src/*.Infrastructure/**/*.cs"
---

# Reglas de persistencia

Este proyecto usa **mapeo directo del dominio con EF Core** (DESIGN.md §14): un solo
`DbContext`, sin modelo de persistencia paralelo. El esquema exacto está en
`docs/DESIGN.md` §14.

## Mapeo
- Un `IEntityTypeConfiguration<T>` por agregado, en `Persistence/Configurations/`.
- IDs tipados con `HasConversion`.
- Value objects: `OwnsOne` / `OwnsMany`, o `HasConversion` si es de un solo campo.
- Colecciones privadas: `builder.HasMany(typeof(TEntity), "_items")` — nunca
  `HasMany(x => x.Items)`, que exigiría un setter público — **y además**
  `builder.Ignore(x => x.Items)` sobre la propiedad pública. Sin ese `Ignore`, EF
  descubre `Items` por convención, le asigna `_items` como backing field y choca con
  la navegación por string: el modelo falla en tiempo de diseño (DESIGN.md §14).
- `builder.Ignore(x => x.DomainEvents);` en **todos** los agregados.
- `ValueGeneratedNever()` en **toda** clave primaria `Guid` generada por el cliente
  (DESIGN.md §14). Sin esto, una entidad hija nueva puede marcarse `Modified` en vez
  de `Added` y lanzar `DbUpdateConcurrencyException`.
- Nombres de tabla y columna en `snake_case`, en minúsculas.
- BC6 **no usa `jsonb`**: todos los VO se mapean columna por columna con `OwnsOne`, porque sus campos
  se consultan sueltos (DESIGN.md §14.4). Si algún día se usa `OwnsMany(...).ToJson()`, va con
  `HasJsonPropertyName(...)`, **nunca** `HasColumnName(...)` dentro del JSON.

## Consultas LINQ con IDs tipados
- Se compara **el id tipado completo**, nunca su `.Value`: `entidad.Id == TipoId.From(guid)`.
  `entidad.Id.Value == guid` lanza `InvalidOperationException` en ejecución y **no lo
  detectan ni el compilador ni los tests con repositorios fake** (DESIGN.md §14).
- Lectura siempre `AsNoTracking()`.
- Los handlers de query viven aquí, en `Infrastructure/Queries/`; el `record` de la query
  vive en `Application` (DESIGN.md §10). Es la única excepción consciente al reparto
  de capas y hay que saber justificarla en la defensa.

## Índices
- Los que declara `docs/DESIGN.md` §14, con `IsUnique()` donde diga.
- Un índice único filtrado es el **respaldo físico** de una invariante de unicidad. Si la
  invariante existe y el índice no, solo vive en memoria y dos peticiones concurrentes la
  saltan (DESIGN.md §14).

## Migraciones
- Una migración por cambio de esquema, con nombre descriptivo.
- **Después de generar, se abre el archivo y se lee.** No se aplica a ciegas: la migración
  es el contrato con la base de datos y es lo más caro de revertir.
- Se aplican **automáticamente al arrancar** en Development y, en cualquier entorno, con
  `Database:MigrarAlArrancar=true` (el contenedor lo activa), resolviendo el migrador desde un scope
  antes del pipeline HTTP (DESIGN.md §14.4).
- Nunca `dotnet ef migrations remove` ni `database drop`: denegados por permiso y por hook.

## UnitOfWork
- `CommitAsync` recorre el `ChangeTracker`, recoge los `DomainEvents`, **los limpia**, los
  publica por MediatR y **luego** hace `SaveChangesAsync` (DESIGN.md §14). El orden
  importa: las políticas que mutan entidades ya trackeadas entran en el mismo `SaveChanges`.
- `PaqueteRecibidoStore` y `PostgresEvidenciaStorage` **no guardan**: agregan o modifican filas y las
  guarda el `CommitAsync` del handler. Una operación, un `SaveChanges` (DESIGN.md §14.4, F11).
- Una política que necesite datos **ya persistidos** no funciona con este orden. La solución
  no es reordenar el commit.
