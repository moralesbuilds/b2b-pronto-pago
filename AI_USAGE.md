# Uso de IA

## Interacciones

### 1. [Titulo corto] · [Fecha y hora en orden cronologico]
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
