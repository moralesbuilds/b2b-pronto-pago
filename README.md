# Pronto pago de facturas

Una plataforma Busines to Business (B2B) que permite a un **proveedor** cobrar sus facturas aprobadas **antes** de la fecha de vencimiento. Un **operador** del banco le adelante el dinero aplicando un descuento. Y al vencimiento, el **pagador** que dispone de un **cupo** con el banco pague la factura completa al banco.

Cada factura adelantada consume cupo, y el cupo **nunca** puede quedar en negativo.

**Documentos:** [Arquitectura](ARCHITECTURE.md) · [Uso de IA](AI_USAGE.md) · [Resumen de negocio](BUSINESS_SUMMARY.md) · [Solicitud de pruebas](docs/reqiests)

## Inicio rápido

```bash
git clone https://github.com/moralesbuilds/b2b-pronto-pago.git
cd /b2b-pronto-pago
cp .env.example .env
docker compose -f backend/compose.yaml up -d db
[TODO: comando que aplica las migraciones y carga los datos semilla]
dotnet run --project backend/src/Backend.csproj
[TODO: comando que levanta el frontend]
```

### Levantar el backend y la base de datos

Todos los comandos se ejecutan desde la raíz del repositorio y requieren el archivo `.env` (`cp .env.example .env`).

#### Con Docker (backend y base de datos)

```bash
docker compose -f backend/compose.yaml up -d --build   # construye y levanta backend + db
docker compose -f backend/compose.yaml logs -f backend # ver logs del backend
docker compose -f backend/compose.yaml down            # detener (conserva los datos)
docker compose -f backend/compose.yaml down -v         # detener y borrar el volume db_data
```

El backend queda en http://localhost:5000 y PostgreSQL en `localhost:5432`. Los datos se guardan en el volume `db_data`.

#### Con Docker solo la base de datos y el backend local

```bash
docker compose -f backend/compose.yaml up -d db
dotnet run --project backend/src/Backend.csproj
```

En `.env`, `ConnectionStrings__Default` debe usar el host `localhost` en lugar de `db`.

#### Sin Docker (PostgreSQL instalado localmente)

Requiere PostgreSQL 18 en ejecución en `localhost:5432`.

```bash
psql -U postgres -h localhost -c "CREATE DATABASE prontopago;"
dotnet run --project backend/src/Backend.csproj
```

En `.env`, ajusta `ConnectionStrings__Default` (host `localhost`, usuario y contraseña de tu instalación).

## Requisitos

| Herramienta | Versión probada |
|---|---|
| .NET SDK | 10.0.405 |
| Node.js | 26.8.1 |
| PostgreSQL | 18.7 |
| Docker | 29.9.3 |

Probado en CachyOS (linux) y Windows 11.

## Configuración

Las variables se definen en `.env` (copia de `.env.example`, en la raíz del repositorio). `backend/compose.yaml` lo carga con `env_file`.

| Variable | Para qué sirve | Ejemplo |
|---|---|---|
| `POSTGRES_DB` | Nombre de la base de datos que crea el contenedor `db` | `prontopago` |
| `POSTGRES_USER` | Usuario de PostgreSQL | `postgres` |
| `POSTGRES_PASSWORD` | Contraseña de PostgreSQL | `postgres` |
| `ConnectionStrings__Default` | Cadena de conexión del backend a PostgreSQL. Dentro de Docker el host es `db`; si ejecutas el backend fuera de Docker usa `localhost` | `Host=db;Port=5432;Database=prontopago;Username=postgres;Password=postgres` |
| `Database__MigrateOnStartup` | Opcional (por defecto `true`). Si es `true`, el backend aplica las migraciones pendientes de EF Core al iniciar. Las pruebas de integración lo ponen en `false` | `true` |
| `Jwt__Secret` | Clave con la que el backend firma (HS256) y valida los tokens JWT. Mínimo 32 bytes; el backend no inicia si es más corta. Genérala con `openssl rand -base64 48` y no la publiques | `kR8v...` (salida de `openssl rand -base64 48`) |
| `Jwt__Issuer` | Emisor del token (claim `iss`). Los tokens con otro emisor se rechazan | `http://localhost:5000` |
| `Jwt__Audience` | Destinatario del token (claim `aud`). Los tokens con otra audiencia se rechazan | `prontopago-frontend` |

## Usuarios de prueba
| Usuario | Rol | Proveedor |
|---|---|---|
| proveedor1@demo.test | `SUPPLIER` | S-001 |
| proveedor2@demo.test | `SUPPLIER` | S-002 |
| operador@demo.test | `OPERATOR` | `N/A` |

**Cómo ingresar:** `POST /signin` con el nombre de usuario (sin contraseña, es un demo). Si el usuario existe responde `200` con un token JWT firmado que dura 1 hora; si no existe, está en blanco o falta el cuerpo responde `401`:

```http
POST /signin
Content-Type: application/json

{ "username": "proveedor1@demo.test" }
```

```json
{ "token": "eyJhbGciOiJIUzI1NiIs..." }
```

```json
{ "code": "InvalidCredentials", "message": "Credenciales invalidas" }
```

El token lleva los claims `sub` (usuario), `name`, `role` (`SUPPLIER` u `OPERATOR`) y, para proveedores, `supplier_id`. Se envía en las demás solicitudes como `Authorization: Bearer <token>`. Ejemplos en [docs/requests/es-01-auth.http](docs/requests/es-00-auth.http).

Los usuarios se cargan con la migración `SeedUsers` (`backend/src/Data/Migrations/*_SeedUsers.cs`), que hay que completar con los usuarios de la tabla anterior.

## Ejemplo de uso

1. [TODO: Paso y solicitud]
2. [TODO: Paso y solicitud]
3. [TODO: Resultado esperado]

## Reproducir los escenarios
 
**Reiniciar los datos entre escenarios:** `[comando]`
 
| Escenario | Preparación | Archivo |
|---|---|---|
| ES-00 | Autenticacion | [docs/requests/es-00-auth.http]() |
| ES-01 | Lote válido con tesoreria `OK` | [docs/requests/es-01-lote-valido-tesoreria-ok.http]() |
| ES-02 | [] | [docs/requests/es-02-lote-con-facturas-no-elegibles.http]() |
| ES-03 | [] | [docs/requests/es-03-confirmacion-repetida-misma-clave.http]() |
| ES-04 | [] | [docs/requests/es-04-misma-clave-contenido-distinto.http]() |
| ES-05 | [] | [docs/requests/es-05-confirmaciones-simultaneas-superan-cupo.http]() |
| ES-06 | [] | [docs/requests/es-06-tesoreria-error-temporal.http]() |
| ES-07 | [] | [docs/requests/es-07-tesoreria-timeout-despues-de-pagar.http]() |
| ES-08 | [] | [docs/requests/es-08-tesoreria-rechazo-definitivo.http]() |
| ES-09 | [] | [docs/requests/es-09-mensaje-de-desembolso-duplicado.http]() |
| ES-10 | [] | [docs/requests/es-10-transiciones-y-rol-no-permitidos.http]() |
| ES-11 | [] | [docs/requests/es-11-acceso-ajeno-y-tokens-invalidos.http]() |
| ES-12 | [Cómo adelantar el reloj] | [docs/requests/es-12-cotizacion-vencida.http]() |

# Pruebas

```bash
[TODO: pruebas unitarias]
[TODO: pruebas de integración]
[TODO: pruebas del frontend]
```

## Estructura del repositorio
 
```text
backend/        [ ]
frontend/       [ ]
docs/requests/  [ ]
```

## Decisiones principales
 
<!-- Una línea por decisión de la sección 7. El detalle va en ARCHITECTURE.md. -->
 
| Tema | Decisión | Motivo |
|---|---|---|
| 1. Persistencia y atomicidad | [ ] | [ ] |
| 2. Idempotencia y vigencia de claves | [ ] | [ ] |
| 3. Concurrencia del cupo | [ ] | [ ] |
| 4. Pago único y resultado desconocido | [ ] | [ ] |
| 5. Reinicio durante un desembolso | [ ] | [ ] |
| 6. Cambio de tasa tras cotizar | [ ] | [ ] |
| 7. Cambio de día hábil | [ ] | [ ] |
| 8. Servicios de AWS | [ ] | [ ] |

## Supuestos

Lo que el enunciado no define y yo decidi:
 
| Regla | Ambigüedad | Lo que asumí |
|---|---|---|
| [RN-15] | [ ] | [ ] |
| RF-F1 (ingreso) | El enunciado pide un "mecanismo simple, a su elección" y no define cómo se autentican los usuarios. | `POST /signin` recibe solo el `username`; si existe en la tabla `Users` se emite un JWT firmado con su rol. No hay contraseña para mantener el flujo del demo sencillo. |
| RN-19 (`/health`) | No se define qué es "saludable" ni cómo se aplica la exención de autenticación mientras la autenticación no existe. | Saludable = el backend logra conectarse a la base de datos (200 `OK`); si no puede o tarda más de 3 s, responde 503 `Unhealthy`. La ruta es pública (exenta de autenticación); como la autenticación aún no está implementada, hoy todas las rutas son públicas y al implementarla `/health` debe quedar anónima. |

## Limitaciones
 
- El worker de desembolsos y el API estan agrupados en un solo backend; no requiere otro comando de inicio ni un servicio de mensajeria pero si el backend falla, ambos componentes estaran fuera de servicio.

## Problemas frecuentes

| Síntoma | Solución |
|---|---|
| [Puerto ocupado] | [ ] |
