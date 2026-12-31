# Plan técnico: pago de cuotas en Cekide

**Fecha**: 2026-12-05 | **Rama actual**: `feat/spec-001-002-gym-payments-attendance` | **Estado**: propuesta

La fuente funcional y contrato compartido se encuentran en `leoperetti/authcraft-workspace`, `specs/006-mercado-pago-cuotas/spec.md` y `contracts/payment-flow.md`. La integración del proveedor corresponde a `leoperetti/authcraft-api`, `specs/002-mercado-pago/`. Las referencias estarán disponibles en las ramas que incorporen la funcionalidad.

## Alcance y arquitectura

La API del gimnasio autentica al alumno, vincula su identidad existente, calcula la obligación mensual en el servidor y reserva un intento durable antes de llamar a AuthCraft con identidad de servicio de alcance restringido. No acepta importe, alumno ni URL de retorno desde el navegador. El estado del proveedor se consulta periódicamente desde backend, aunque el alumno no regrese. Cekide conserva la autoridad sobre cuotas y reglas de negocio.

Usar EF Core y migración versionada para intentos e incidencias; la unicidad concurrente impide más de un intento activo por alumno/período. Reutilizar la unicidad ya existente de mensualidad pagada. Aplicar confirmación validada, vínculo e historia en una transacción local; si existe un pago manual o el cobro no coincide, conservar evidencia y crear incidencia. Los alumnos inactivos no inician nuevos intentos; los cobros ya confirmados deben procesarse o conciliarse.

Una preferencia no debe considerarse incobrable solo porque el alumno abandonó, volvió o expiró un timeout local. El MVP no sustituye ninguna preferencia ya enviada ni permite desbloqueo manual; solo una falla confirmada previa al envío permite reintentar la misma solicitud lógica. Un recurso rechazado/cancelado conserva el intento `open` o `review`, según posibilidad de reanudar con seguridad. La resolución administrativa es auditable, no devuelve dinero ni autoriza otro cobro.

## Contratos y datos

Persistir bloqueo operativo independiente del estado financiero: `waiting` durante 15 minutos de incertidumbre y luego `manual_review`, sin reiniciar plazo ni detener seguimiento; no escalar un pendiente conocido solo por ese plazo. El dueño aporta referencias y nota mediante `/verify`. Excluir `/release` y `retry_safe` del MVP y conservar auditoría de verificaciones, sin archivos ni exportación nueva. Una acreditación correcta posterior a revisión manual retira el bloqueo y cierra solo las incidencias abiertas `creation_unknown` del mismo intento, con actor sistema y auditoría en la transacción de acreditación; diferencias, duplicados y reversos requieren conciliación. Una resolución administrativa no autoriza otro cobro.

Implementar rutas de alumno y dueño, estados, códigos y propiedades JSON `camelCase` definidos en el contrato compartido. Aplicar esta convención solo a los endpoints nuevos; `GET /api/gym/me/payments` y los demás contratos existentes mantienen `snake_case`. Guardar UUID, `student_id` entero, período `YYYY-MM`, importe positivo escala 2, moneda ISO de 3 letras y fecha UTC. Incidencias con nota obligatoria no vacía de máximo 1000 caracteres y deduplicación por intento/motivo/cobro. Nunca aceptar como evidencia los parámetros de retorno del navegador.

Exigir `recoveryStatus=complete` y monto reembolsado cero verificado para acreditar; datos incompletos/fallidos no se convierten en ausencia de cobro. Reembolsos parciales/totales abren conciliación sin modificar cuotas ya aplicadas. Guardar acuse pendiente e ID aplicado en la transacción local, enviar `/acknowledge` fuera de ella y reintentar durablemente sin duplicar acreditación; AuthCraft no reduce seguimiento por una simple lectura del aprobado.

Seguir la tabla de estados del contrato: preparación `200 creating` sin URL, checkout nuevo disponible `201`, existente `200`, bloqueado/aprobado sin aplicar/pagado `409` en POST. Exponer referencias del intento y `resolvedBy` en incidencias, recuperando la asociación AuthCraft sin inventar `externalReference`. Paginación viva por cursor opaco, `pageSize` 1-100 (25 por defecto), `status=open/resolved/all` y orden `createdAt/id` descendente; rechazar parámetros inválidos.

Consulta backend cada 30 segundos los primeros 15 minutos, luego cada 5 minutos hasta aplicar; después cada 24 horas para reversos. Reintentar acuses independientemente. Respetar backoff y alertas del contrato, avisar 30 días antes de perder cobertura y mantener revisión en intentos no aplicados fuera de horizonte, sin revertir cuotas pagadas.

## Gate constitucional

- Mantener controlador, servicio y repositorios por tabla en sus capas; migraciones EF versionadas; preservar pagos manuales, historia, índices y reglas existentes.
- Aplicar autorización en servidor, secretos por entorno e identidad de servicio separada. No registrar secretos ni datos del proveedor innecesarios.
- TDD, pruebas unitarias/integración y SQL Server local aislado para concurrencia y migraciones; inspeccionar SQL, hashes y destino antes de aplicar según la constitución vigente.
- Activación detrás de configuración, sin despliegue productivo ni migraciones compartidas sin aprobación.

## Entrega

Coordinar después del contrato de AuthCraft y antes de habilitar el frontend. Verificar pago real de prueba, estados diferidos, concurrencia con registro manual y recuperación sin sesión; los tres repositorios deben estar completos antes de habilitar cobros.
