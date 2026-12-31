# Tareas: pago de cuotas en Cekide

**Fuente**: `leoperetti/authcraft-workspace`, `specs/006-mercado-pago-cuotas/{spec.md,plan.md,data-model.md,contracts/payment-flow.md}`. Plan local: [plan.md](./plan.md). Los IDs son exclusivos entre los tres repositorios.

## Fase 1: preparación

- [X] T038 Documentar identidad de servicio, claves de configuración y aislamiento por entorno en `docs/mercado-pago.md` y `src/CekideApi/Program.cs`; iniciar deshabilitado.

## Fase 2: fundamentos

- [X] T039 Añadir pruebas de concurrencia, autorización y propiedades JSON `camelCase` en endpoints nuevos, sin cambiar el contrato existente de pagos, en `tests/CekideApi.IntegrationTests/MonthlyCheckoutTests.cs` antes de implementar.
  Cubrir tabla de estados/acciones: `200 creating` sin URL, `201` nuevo disponible, `200` reutilizado, GET de bloqueo con `blockStatus/blockedAt` y POST `409` para bloqueado, aprobado sin aplicar o pagado.
- [X] T040 Crear entidad, configuración y migración EF en `src/CekideApi.Domain/MonthlyCheckoutAttempt.cs` y `src/CekideApi.Infrastructure/Persistence/`: UUID, alumno, período `YYYY-MM`, importe positivo escala 2, moneda de 3 letras, fechas UTC y restricción única por alumno/período para `creating/open/approved/creation_unknown/review`.
  Guardar ID aplicado y acuse `pending/delivered/conflict`, inicialmente sin pendiente; próxima ejecución, comienzo de falla y fecha de entrega UTC nullable/evidencia de conflicto para reintentos durables.
- [X] T041 Crear repositorio por tabla e interfaz en `src/CekideApi.Infrastructure/Persistence/Repositories/MonthlyCheckoutAttemptRepository.cs`, respetando transacciones locales.
- [X] T042 Implementar cliente autenticado y timeout explícito al contrato de AuthCraft en `src/CekideApi.Infrastructure/Payments/AuthcraftPaymentClient.cs`.

## Fase 3: US1 - pagar cuota

**Prueba independiente**: iniciar y aprobar un pago de cuota propia; ver una sola mensualidad pagada y su historia.

- [X] T043 [P] [US1] Probar cuota ajena, inactiva, pagada, futura, monto calculado y solicitudes simultáneas en `tests/CekideApi.IntegrationTests/MonthlyCheckoutTests.cs`.
- [X] T044 [P] [US1] Probar confirmación válida, datos discrepantes y concurrencia con pago manual en `tests/CekideApi.IntegrationTests/MonthlyCheckoutSettlementTests.cs`.
  Probar aprobado con reembolso parcial/total y monto reembolsado null o inválido: no acreditar ni cerrar incertidumbre; con monto cero verificado y demás datos válidos sí se aplica.
  Probar aprobado conocido con `recoveryStatus=incomplete/failed` y fecha completa anterior: no acreditar ni retirar bloqueo; con `complete` y demás datos válidos sí se aplica.
  Verificar acuse pendiente guardado junto a cuota/historia, envío solo tras commit y falla de envío sin rollback ni duplicación; un acuse en conflicto queda visible, no entregado.
- [X] T045 [US1] Implementar reserva de intento y cálculo autorizado de obligación en `src/CekideApi.Application/Payments/MonthlyCheckoutService.cs`; conservar referencia estable antes de llamar a AuthCraft.
- [X] T046 [US1] Implementar POST/GET de alumno, códigos y respuestas `camelCase` en `src/CekideApi/Controllers/MyPaymentCheckoutController.cs` sin alterar la serialización global existente.
- [X] T047 [US1] Implementar aplicación idempotente, historia y vínculo de cobro en una transacción en `src/CekideApi.Application/Payments/MonthlyCheckoutSettlementService.cs`; conservar restricción única de mensualidad.
  Exigir `refundedAmount=0` verificado para acreditar; con importe reembolsado positivo abrir conciliación y con dato desconocido continuar verificación, sin asumir cero.
  Exigir también `recoveryStatus=complete`; conservar evidencia incompleta/fallida sin acreditar ni retirar bloqueo.
  Acreditar una confirmación válida posterior a revisión manual sin intervención del dueño y cerrar solo las incidencias abiertas `creation_unknown` del mismo intento, retirando bloqueo y auditando actor sistema en la transacción.
  Guardar acuse pendiente e ID aplicado en esa misma transacción, nunca enviar al otro servicio dentro de ella.

## Fase 4: US2 - pendientes y recuperación

**Prueba independiente**: simular pendiente, rechazo, abandono, fallo de red y vuelta sin confirmación; ninguno acredita una cuota.

- [X] T048 [US2] Probar fallas temporales, pérdida de notificación, creación incierta y reintentos seguros en `tests/CekideApi.IntegrationTests/MonthlyCheckoutRecoveryTests.cs`.
  Cubrir `payments: []` con cada `recoveryStatus`: solo `complete` informa ausencia observada en el ciclo, ninguno permite otro cobro; una fecha completa anterior no habilita consumo de un ciclo incompleto/fallido.
  Con reloj controlado, probar cadencia inicial/diaria, reintentos de acuse tras reinicio, límites y alertas por recuperación vencida, aviso 30 días antes de perder cobertura y revisión sin reversión de cuotas ya pagadas.
- [X] T049 [US2] Implementar sondeo durable sin sesión y recuperación con reintentos en `src/CekideApi.Infrastructure/Payments/MonthlyCheckoutRecoveryJob.cs`; registrar error persistente.
  Persistir `blocked_at` y `block_status=none/waiting/manual_review`, escalar incertidumbre a los 15 minutos sin reiniciar plazo; no detener seguimiento ni escalar pendientes conocidos solo por duración.
  Consultar a 30 segundos los primeros 15 minutos, luego 5 minutos hasta aplicar y diariamente después; entregar acuses pendientes fuera de transacción con backoff, registrar conflictos y alertas, escalar pérdida de cobertura sin crear otro cobro.
- [X] T050 [US2] Exponer estado recuperable y bloquear otra preferencia para intentos ya enviados de incobrabilidad no demostrada en `src/CekideApi.Application/Payments/MonthlyCheckoutService.cs`; mantener intento `open/review` aunque un recurso sea rechazado/cancelado, reanudar solo checkout seguro y permitir creación tras falla confirmada previa al envío.

## Fase 5: US3 - conciliación

**Prueba independiente**: registrar pago manual concurrente con cobro aprobado y revisar la incidencia como owner.

- [X] T051 [US3] Probar incidencias deduplicadas, acceso owner y resolución con nota en `tests/CekideApi.IntegrationTests/PaymentIncidentsTests.cs`.
  Probar reembolso parcial/total posterior a acreditación y consultas repetidas: conservar cuota e historia, una incidencia abierta por cobro/motivo y ningún nuevo cobro.
  Añadir pruebas de `/verify`: permisos, referencia ajena, aprobado sin nuevo cobro, auditoría, cierre automático de incertidumbre tras acreditación, diferencias que permanecen abiertas y resolución manual que no autoriza otro cobro.
  Cubrir `unverified` con recuperación incompleta/fallida y errores explícitos del proveedor, sin retirar bloqueo ni acreditar por un aprobado conservado.
  Cubrir incidencia sin ID de pago con referencia externa recuperada/null, `resolvedBy` de dueño/sistema, página vacía, orden estable con fechas iguales, cursor inválido/cambio de filtro o tamaño y `pageSize` 0/1/25/100/101.
- [X] T052 [US3] Crear entidad, repositorio por tabla y migración EF en `src/CekideApi.Domain/PaymentIncident.cs` y `src/CekideApi.Infrastructure/Persistence/`; nota de resolución no vacía máximo 1000 caracteres, identidad deduplicada por intento/motivo/cobro y fecha/actor auditables.
  Persistir auditoría de verificaciones y cierres automáticos con repositorio por tabla, referencias, actor del servidor/sistema, notas no vacías de máximo 1000 caracteres, fecha UTC, resultado y evidencia recibida de AuthCraft; no sobrescribir al resolver.
- [X] T053 [US3] Registrar discrepancias, pagos duplicados, fallas persistentes, devoluciones y contracargos en `src/CekideApi.Application/Payments/PaymentIncidentService.cs`.
  Registrar `refund_or_chargeback` con importe original y reembolsado ante devolución parcial/total, deduplicar observaciones repetidas y preservar cuota ya pagada sin anulación automática ni nuevo cobro.
- [X] T054 [US3] Implementar listado paginado y resolución solo owner con JSON `camelCase`, sin devolución automática ni cambios a la serialización global, en `src/CekideApi/Controllers/PaymentIncidentsController.cs`.
  Implementar `/verify` con resultados `approved/pending/unverified`; no implementar `/release` ni una acción de desbloqueo. La confirmación verificada usa la acreditación normal, no crea otro cobro.
  Exponer `attemptId` local, `externalReference` AuthCraft nullable, bloqueo vigente y `resolvedBy` opaco/sistema/null. Implementar paginación viva por cursor validado al ámbito/filtro/tamaño, `status=open/resolved/all`, `pageSize` entero 1-100 (25 por defecto), orden `createdAt/id` descendente y errores explícitos.

## Fase final

- [X] T055 Documentar configuración, diagnóstico, solución manual y despliegue en `docs/mercado-pago.md`.
- [X] T056 Ejecutar tests, build, inspección de SQL y migración en base local aislada conforme a `specs/002-pago-cuotas/plan.md`; validar junto a AuthCraft.
  Estado 2026-12-10: se completó el recorrido real coordinado en `cekide_t020`:
  migración, POST Cekide 201, AuthCraft, checkout Mercado Pago, recuperación,
  aplicación única, acuse entregado, vista del alumno y repetición 409. Las 11
  pruebas focalizadas de checkout/liquidación/recuperación/incidencias pasan.

## Dependencias

T038-T042 preceden US1; US2 y US3 requieren los intentos de US1. T043 y T044 pueden realizarse en paralelo antes de implementación. US1 es el corte demostrable; US2 y US3 son obligatorias antes de habilitar cobros. AuthCraft debe proporcionar el contrato de servicio acordado.

## Ampliación: compatibilidad con AuthCraft multitenant

**Objetivo**: Cekide continúa siendo un consumidor de AuthCraft, con identidad exclusiva para su tenant y entorno; no recibe ni selecciona credenciales vendedoras.

**Prueba independiente US1/US2/US3**: con la identidad de Cekide, crear, recuperar y acreditar un intento; otra identidad no puede consultarlo y un fallo de cuenta o secretos se comunica sin acreditar ni duplicar cobros.

- [X] T076 [US1] Añadir primero pruebas de contrato y coordinación en `tests/CekideApi.UnitTests/AuthcraftPaymentClientTests.cs` y `tests/CekideApi.IntegrationTests/MonthlyCheckoutTests.cs`: mantener `X-Payment-Service-Key` exclusiva, body sin tenant/cuenta ni URL, códigos y formas existentes; rechazar identidad de otro tenant y propagar fallo de cuenta/almacén sin falso éxito. Ajustar `src/CekideApi.Infrastructure/Payments/AuthcraftPaymentClient.cs` solo si las pruebas demuestran incompatibilidad.
- [X] T077 Documentar el aprovisionamiento y rotación de identidad exclusiva de Cekide, retorno propio configurado en AuthCraft, dependencia de cuenta por tenant y validación cruzada en `docs/mercado-pago.md`; ejecutar las pruebas enfocadas de `tests/CekideApi.UnitTests/AuthcraftPaymentClientTests.cs`, checkout, recuperación e incidencias contra el contrato coordinado.

**Dependencias**: T076 requiere AuthCraft T065 y T067 para la integración real; T077 requiere T076. Los recorridos sandbox y rollout coordinados corresponden a `authcraft-workspace:specs/006-mercado-pago-cuotas/tasks.md` T079 y T019; no habilitar cobros solo por aprobar mocks.
