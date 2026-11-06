---
name: incoherencia
description: Registra una incoherencia entre las reglas de la raiz, DESIGN.md y el codigo en el registro unico del repositorio
argument-hint: "[descripcion breve]"
disable-model-invocation: true
---

He detectado una posible incoherencia: **$ARGUMENTS**

1. Localiza las dos afirmaciones que chocan y cítalas textualmente con su número de sección.
   Las fuentes posibles son `../../REGLAS-MINIMAS.md`, el catálogo de eventos de
   `../../ESTADO-IMPLEMENTACION.md` §5, `docs/DESIGN.md` y el código de este servicio.
2. Di cuál manda según la jerarquía de `../../CLAUDE.md` §1: la raíz (REGLAS-MINIMAS y el
   catálogo) sobre `docs/DESIGN.md` en lo transversal, y `DESIGN.md` sobre el código del servicio.
3. Si el punto toca código ya escrito, dime qué hace el código hoy.
4. Añade la entrada a `../../INCOHERENCIAS.md` con el formato de su plantilla, con el
   siguiente número correlativo y estado ABIERTA.
5. Dame las opciones y tu recomendación con su motivo técnico.

No la resuelvas. No cambies código por esto.
