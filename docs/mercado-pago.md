# Pago mensual con Mercado Pago

## Activación y configuración

La integración está deshabilitada de forma predeterminada. Cekide calcula la obligación y AuthCraft
conserva la integración con Mercado Pago; el navegador nunca aporta el alumno, el importe ni una URL
de retorno.

| Clave | Uso |
|---|---|
| `MonthlyPayments:Enabled` | `false` salvo activación coordinada de los tres repositorios |
| `MonthlyPayments:Currency` | Código ISO de tres letras, inicialmente `ARS` |
| `MonthlyPayments:ServiceToken` | Identidad de servicio exclusiva por tenant y entorno; solo secretos |
| `MonthlyPayments:CursorSigningKey` | Clave aleatoria de 32 caracteres o más para cursores opacos |
| `MonthlyPayments:TimeoutSeconds` | Timeout de AuthCraft, de 1 a 60 segundos; predeterminado 15 |
| `Authcraft:BaseUrl` | Base URL de AuthCraft; HTTPS fuera de desarrollo |

Desarrollo usa user-secrets. Staging y producción usan Key Vault, con credenciales distintas. No copiar
tokens ni evidencia de proveedor a registros. Cekide no acepta montos, referencias de cobro ni
resultados aportados por la URL de retorno del navegador.

`MonthlyPayments:ServiceToken` debe ser una identidad exclusiva aprovisionada
en AuthCraft para el tenant de Cekide y el entorno. AuthCraft resuelve tenant y
entorno únicamente desde esa identidad; Cekide no envía `tenantId`, cuenta
vendedora ni URL de retorno en el body. La URL de retorno propia se configura
del lado servidor en AuthCraft, junto con la cuenta vendedora y sus credenciales.

Rotación coordinada: aprovisionar un secreto nuevo y vincularlo a la misma
identidad antes de revocar el anterior. Actualizar user-secrets o Key Vault de
Cekide, reiniciar/desplegar la API y comprobar un checkout con el secreto nuevo.
Revocar el anterior solo cuando no quede una instancia que lo use. Una identidad
rechazada devuelve un error upstream; ausencia, revocación o indisponibilidad de
la cuenta vendedora no produce URL ni marca la cuota como pagada.

## Flujo durable

El intento se guarda antes de llamar a AuthCraft. La combinación alumno/período admite un solo intento
activo. La respuesta `creating` no contiene URL ni crea una segunda preferencia. Un resultado incierto
permanece bloqueado, se reintenta sin sesión y pasa a revisión manual a los 15 minutos, sin reiniciar
el reloj.

Solo se acredita una confirmación con `recoveryStatus=complete`, una referencia aprobada y coincidente,
el monto y moneda exactos, y `refundedAmount=0` verificado. La cuota, historia, enlace de cobro, acuse
pendiente y cierre de incidencias `creation_unknown` se guardan en una sola transacción local. El acuse a
AuthCraft se entrega después del commit y se reintenta de forma durable.

El worker consulta cada 30 segundos durante los primeros 15 minutos y luego cada 5 minutos. Tras la
acreditación consulta cada 24 horas para cambios/reembolsos. La ventana de recuperación del proveedor
es de 12 meses; 30 días antes abre una incidencia deduplicada. Perder cobertura no autoriza otro cobro.

## Incidencias y operación manual

`GET /api/gym/payment-incidents` y las acciones `resolve`/`verify` exigen el rol owner. Resolver
requiere una nota de hasta 1000 caracteres: audita la decisión, no devuelve dinero, no modifica cuotas
y no quita el bloqueo. `/verify` consulta AuthCraft para validar las referencias; `approved`, `pending`
o `unverified` no autoriza crear otro cobro. No existe `/release` ni una vía de desbloqueo en el MVP.

Para investigar:

1. Revisar `attemptId`, `externalReference`, `providerPaymentId`, bloqueo y nota.
2. Confirmar que el intento corresponde al alumno, período, monto y moneda configurados.
3. Usar `/verify` cuando AuthCraft haya recuperado una referencia externa.
4. Revisar `state`, `recoveryStatus`, `acknowledgementStatus` y evidencia de incidencias.
5. Si existe un acuse en conflicto, corregir la coordinación/configuración y dejar que el worker
   reintente; no registrar otra cuota ni borrar la historia.

## Migración y despliegue

La migración es `AddMonthlyCheckoutAndIncidents`. Antes de cada aplicación:

```powershell
dotnet ef migrations script --idempotent --project src\CekideApi.Infrastructure --startup-project src\CekideApi
```

Revisar el destino, historial, hashes y cada sentencia. Verificar restricciones, índices únicos y claves
foráneas. Aplicar primero a una base LocalDB/SQL Server aislada; no aplicar a una base compartida o
productiva sin revisión. Desplegar la API con `Enabled=false`, ejecutar migración y pruebas, coordinar
el contrato con AuthCraft y solo entonces habilitar por entorno.

## Validación coordinada

Antes de habilitar, AuthCraft debe demostrar en sandbox el monto reembolsado cero, reembolsos parciales
y totales, exclusión de pagos combinados, límites de búsqueda, 15 minutos/5 minutos y seguimiento diario.
Cekide debe pasar checkout concurrente, pago manual concurrente, notificación perdida, reinicio antes
del acuse, verificación incompleta/fallida y acceso owner. Una simulación con mocks no sustituye la
evidencia del proveedor ni autoriza el rollout.

## Evidencia coordinada local 2026-12-10

- Se migró una base LocalDB aislada `cekide_t020` hasta
  `AddMonthlyCheckoutAndIncidents` y se ejecutaron Cekide y AuthCraft con una
  identidad de servicio temporal compartida.
- Un plan y alumno de prueba se crearon exclusivamente mediante la API. El POST
  de checkout de la cuota 2026-12 respondió 201, devolvió un URL de Mercado Pago
  y persistió un único intento asociado al UUID de AuthCraft.
- Tras completar el checkout de proveedor, el worker de Cekide llevó el intento a
  `Applied`/`Complete`, creó una sola cuota pagada de ARS 100 y no abrió
  incidencias. La vista del alumno devolvió una mensualidad 2026-12 en estado
  `paid`.
- AuthCraft conservó un único resultado `approved`/`accredited`, y el acuse
  `Delivered` quedó asociado a ese pago. La repetición del POST respondió 409
  `monthly_payment_paid` sin crear otro intento ni otra cuota.
- Las suites focalizadas de checkout, liquidación, recuperación e incidencias
  pasaron 11/11. La evidencia valida el recorrido coordinado local, pero no
  cambia los gates externos pendientes de T020 ni habilita cobros productivos.
