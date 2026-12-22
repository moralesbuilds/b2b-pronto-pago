# Uso de IA

## Interacciones

### 1. Implementar ruta de salud · 2026-12-22 5:45 PM
**Herramienta:** Claude Code Opus 5.6 \
**Prompt:**
```text
Completa el endpoint HealthCheck. El esqueleto y las pruebas de integracion ya existen.
Reglas de negocio:
- RN-19: la ruta /health esta exenta de autenticacion, dado que la autenticacion aun no esta implementada tenlo presente en la documentacion.
Requerimientos:
- Supuesto tomado: Si el backend puede conectarse con la base de datos despues de inicializarse entonces quiere decir que el servicio esta saludable.
- Supuesto tomado: Si el backend no puede conectarse con la base de datos despues de inicializarse entonces queire decir que el servicio no esta saludable.

Esqueleto: @backend/src/Endpoints/Endpoints.cs
Pruebas: @backend/tests/Integration/Endpoints/HealthEndpointTests.cs
```
**Objetivo y contexto:** Queria completar el endpoint HealthCheck de modo de que hubiera un modo de saber si el servicio esta activo cuando esta ejecutandose en un servidor en la nube. Tambien desear probar que el prompt y la metodoligia esten calibrados. \
**Resultado:** El agente completo la implemntacion del endpoint HealthCheck en el archivo especificado usando el metodo `DbContext.Database.CanConnect()` con manejo de Timeout, excepciones, logging y respondiendo adecuadamente con el texto y el codigo de estado que se esperaban en las pruebas. Una de las pruebas de integracion fue modificada pero no afecto la verificacion de esa prueba y se actualizo el README.md para incluir los supuestos tomados para este endpoint. \
**Decisión:** Se acepto el resultado del agente dado que el codigo cumple con lo esperado, pasa las pruebas de integracion desarrolladas manualmente, y se probo manualmente que funcionara en ambos escenarios. \
**Verificación:** Pruebas de integracion elaboradas a mano, Ejecucion manual y revision del codigo generado.

### 2. [Titulo corto] · [Fecha y hora en orden cronologico]
**Herramienta:** Claude Code Opus 5.6 \
**Prompt:**
```text
El texto
```
**Objetivo y contexto:** [Que queria lograr y que informacion le proporcione a la IA] \
**Resultado:** [Qué le devolvió.] \
**Decisión:** [Qué aceptó, qué modificó y qué descartó, y por qué.] \
**Verificación:** [Prueba, lectura, ejecución, revisión de seguridad.]

## Errores de la IA
- [respuestas incorrectas, inseguras o inventadas que encontró y cómo las detectó. Si
no encontró ninguna, explique cómo comprobó que no las había.]

## Protección de la información
- **Que no pegue en la herramienta**:
- **Controles:**
    - Definir reglas para bloquear la lectura de parte de los agentes de los siguientes archivos: **.env**
    - Definir reglas para bloquear comandos para instalar dependencias: **dotnet add package**
    - Definir reglas para bloquear la edicion de los siguientes tipos de archivos: **.csproj**
    - Definir el **sandbox de Claude Code** para proteger el sistema de archivos del SO y aislar los comandos Bash de la red para proteger el proyecto y la maquina de daños accidentales o inyecciones de prompts.

## Reflexión
- [ventajas y límites que encontró, con ejemplos concretos de este trabajo.]
