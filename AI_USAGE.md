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
**Objetivo y contexto:** Queria completar el endpoint HealthCheck de modo de que hubiera un modo de saber si el servicio esta activo cuando esta ejecutandose en un servidor en la nube. Tambien desear probar que el prompt y la metodoligia esten calibrados. Se proporciono 2 pruebas de integracion con todas las respuestas esperadas para el endpoint y el esqueleto para indicar en que lugar del codigo se debe implementar el endpoint. \
**Resultado:** El agente completo la implemntacion del endpoint HealthCheck en el archivo especificado usando el metodo `DbContext.Database.CanConnect()` con manejo de Timeout, excepciones, logging y respondiendo adecuadamente con el texto y el codigo de estado que se esperaban en las pruebas. Una de las pruebas de integracion fue modificada pero no afecto la verificacion de esa prueba y se actualizo el README.md para incluir los supuestos tomados para este endpoint. \
**Decisión:** Se acepto el resultado del agente dado que el codigo cumple con lo esperado, pasa las pruebas de integracion desarrolladas manualmente, y se probo manualmente que funcionara en ambos escenarios. \
**Verificación:** Pruebas de integracion elaboradas a mano, Ejecucion manual y revision del codigo generado.

### 2. Autenticacion de usuarios · 2026-12-22 7:01 PM
**Herramienta:** Claude Code Opus 5.6 \
**Prompt:**
```text
Completar el endpoint Signin para que genere tokens JWT. El esqueleto, las dependencias y las pruebas de integracion ya existen
Requerimientos:
- RF-F1: "Ingreso con un usuario de cada rol (mecanismo simple, a su elección)."
- Supuesto tomado: La especificacion no espeficia como los usuarios puedan autenticarse con el backend, se asume que se implementa un endpoint que acepta el `username` y si dicho usuario existe en la base de dato generar un token JWT. Como esta app es un demo no se asume contraseña para mantener el flujo sencillo.
- Request: POST /signin, acepta un cuerpo en formato JSON con los siguientes campos
{
    "username": <El nombre del usuario regisrtado>
}
- Response: 200 OK, si el usuario existe entonces generar el token JWT firmado que incluya el `username` y el `role` con el siguiente formato
{
    "token": <El token JWT valido y firmado>
}
- Response: 401 Unauthorized, si el usuario no existe, esta en blanco o no tiene ningun contenido en el cuerpo entonces devolver un mensaje de error con este formato
{
    "code": "InvalidCredentials",
    "message": "Credenciales invalidas"
}
- Tabla de usuarios: Crear una migracion en EF Core para crear la tabla de usuarios "Users" que sera mapeado a la entidad User y que contendra las siguientes columnas:
Id: BIGINT PK
Provider: VARCHAR(5) NULLABLE UNIQUE
Name: VARCHAR(255) NOT NULL
Username: VARCHAR(255) NOT NULL UNIQUE
Role: TEXT NOT NULL CHECK IN ("SUPPIER", "OPERATOR")
- Datos semilla: preparar otra migracion para agregar los datos semilla, solo dejar el espacio para poner los datos manualmente
- Configuracion de JWT: Configurar las explicaciones y ejemplos para las variables Secret, Issuer y Audience en el archivo @.env.example y @README.md
- Archivo .http: crear el archivo `/docs/requests/es-01-auth.http` que tiene ejemplo de como invocar este nuevo endpoint y devolver un token y tiene que ser reutilizable para archivos .http posteriores con endpoints que requieren autenticacion

Esqueleto: @backend/src/Endpoints/Endpoints.cs @backend/src/Entities/User.cs
Pruebas: @backend/tests/Integration/Endpoints/SignInEndpointTests.cs
```
**Objetivo y contexto:** Permitir que los proveedores y los operadores puedan loguearse al API y que puedan hacer operaciones a las APIs que tienen autorizados. Se le proporciono el esqueleto, dos pruebas de integracion que definen el contrato esperado con el nuevo endpoint. Se proprociono ejemplos de las solicitudes y respuestas. Tambien se proporciono el esquema de la nueva tabla de usuarios junto con sus columnas, tipos y restricciones. \
**Resultado:** El agente devolvio la funcionalidad del endpoint SignIn completada cumpliendo las expectativas plasmadas en las pruebas de integracion proporcionadas, agregando mas casos para cubrir casos limites con diferentes variaciones de solicitudes con cuerpos invalidos. Entrego la migracion para la tabla Users y la otra migracion para poner los datos semillas de usuarios. Entrego servicio para firmar los tokens junto con su configuracion y la documentacion de dicha configuracion como variables de entorno pero falto pruebas unitarias para el servicio de tokens.  \
**Decisión:** Se acepto casi todo el cambio dejando pero realizando ajustes menores al codigo, llenando los espacios que se le impidio llenar al agente de manera intencionada. Se movio las clases de SignInRequest, SignInResponse y ErrorResponse en su propia carpeta. Poner manualmente el codigo para ejecutar las migraciones de EF.core al iniciar el backend y completar las pruebas unitarias para la clase TokenService \
**Verificación:** Ejecucion de pruebas de integracion, ejecucion del archivo .http generado, ejecucion manual y revision del codigo generado.

### 3. [Titulo corto] · [Fecha y hora en orden cronologico]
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
