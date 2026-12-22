# Arquitectura

La solucion implementada es un sola aplicacion en .NET con un frontend en Angular. En un solo proceso se aloja el API, que atiende a los usuarios proveedores y operadores, y un background worker que ejecuta los desembolsos en segundo plano. Las negociaciones, facturas, cupos y mensajes pendientes viven en una misma base de datos PostgreSQL, de modo que confirmar una negociacion y programar su pago ocurre en una sola transaccion. La tesoreria se simula con un adaptador y un almacen propio en un proceso aparte, como si fuera un sistema externo.


El diseño protege las dos garantias del negocio:
* **El cupo nunca queda negativo**, porque la reserva es atomica y la base de datos rechaza cualquier exceso.
* **Cada negociacion se paga como maximo una sola vez**, porque todos los intentos usan la misma referencia de pago y, si tesoreria no responde, el sistema consulta el estado real antes de reintentar.


## Vista 1: Lo que corre localmente

### Diagrama de componentes y subcomponentes implementados localmente:
```mermaid
flowchart LR
    U["Navegador (Angular)"] -->|"HTTP + JWT"| API
    subgraph BE["Backend (.NET)"]
        API["API (ASP.NET Core)"]
        W["Worker (BackgroundService)"]
    end
    subgraph PG["PostgreSQL"]
        N[("Negociaciones, cupo y facturas")]
        O[("Mensajes")]
    end
    subgraph TS["Tesorería simulada"]
        T["Adaptador"]
        R[("Almacén de pagos [SQLite]")]
    end
    API -->|"misma transacción"| N
    API -->|"pone pendientes"| O
    W -->|"toma pendientes (SKIP LOCKED)"| O
    W -->|"actualiza estado y cupo"| N
    W -->|"pagar / consultar por referencia"| T
    T --> R
```

| Componente | Responsabilidad | Ubicación en el código |
|---|---|---|
| Frontend | Permite a los usuarios proveedores listar las facturas disponibles, listar y visualizar negociaciones, y ver el cupo disponible en el flujo de manera visual | /frontend |
| API | Permite a los usuarios proveedores y operadores acceder a la funcionalidad de facturas, negociaciones y cotizaciones | /backend/src/Endpoints |
| Negociaciones, cupos y facturas | Guarda la informacion requerida para que los usuarios lleven a cabo sus transacciones | [ruta] |
| Tabla outbox | Guarda los mensajes de desembolso en la misma transacción que la confirmación | [ruta] |
| Worker | Toma mensajes, llama a tesorería, reintenta y resuelve resultados desconocidos | /backend/src/Workers |
| Tesorería simulada | Adaptador que paga y consulta por referencia. Es el único componente que lee y escribe su almacén, separado de la base del negocio | [ruta] |

## Vista 2: Operaciones en AWS

### Servicios elegidos
| Necesidad | Servicio | Por qué | Alternativa descartada y motivo |
|---|---|---|---|
| Cómputo | [ ] | [ ] | [ ] |
| Datos | [ ] | [ ] | [ ] |
| Mensajería | [ ] | [ ] | [ ] |
| Secretos | [ ] | [ ] | [ ] |
| Observabilidad | [ ] | [ ] | [ ] |

### Cómo opera
| Tema | Cómo se resuelve |
|---|---|
| Despliegue | [Pipeline, migraciones, reversión] |
| Comunicación entre componentes | [ ] |
| Datos | [Respaldo, alta disponibilidad, cifrado] |
| Flujo síncrono y asíncrono | [Qué espera el usuario y qué no] |
| Reintentos y duplicados | [ ] |
| Fallas parciales | [ ] |
| Seguridad y secretos | [Red, permisos mínimos, rotación] |
| Observabilidad | [Métricas clave y qué dispara una alarma] |
| Escalabilidad | [Qué escala, con qué señal y cuál es el límite] |
| Trazabilidad | [ ] |

### Diferencias entre local y AWS
 
| Aspecto | Local | AWS | Qué cambia en el código |
|---|---|---|---|

## Fallas y respuesta
 
<!-- Mínimo 5. "Evidencia" es la prueba o el escenario que lo demuestra. -->
 
| Falla | Cómo se detecta | Qué hace la solución | Estado final | Evidencia |
|---|---|---|---|---|

## Decisiones

1. **La base de datos y cómo garantiza la atomicidad de la reserva y la unicidad de las negociaciones.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
2. **El mecanismo de idempotencia y cuánto tiempo guarda las claves.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
3. **Cómo protege el cupo contra concurrencia y qué pasa con varias instancias.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
4. **Cómo asegura que el pago ocurra una sola vez y cómo resuelve el resultado desconocido.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
5. **Qué pasa si el sistema se reinicia a mitad de un desembolso.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
6. **Qué ocurre si cambia la tasa entre cotizar y confirmar.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
7. **A qué hora cambia el día hábil y qué se hace con una cotización de las 23:59.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
8. **Qué servicios de AWS elegiría y cuáles descartaría.**
    - Decisión:
    - Por qué:
    - Alternativas descartadas:
    - Costo o riesgo que acepto:
    - Con vairas instancias:
