<#
.SYNOPSIS
    ES-05, parte en paralelo: dos proveedores confirman a la vez lotes que juntos superan el cupo.

.DESCRIPTION
    Escenario: dos proveedores confirman a la vez lotes que juntos superan el cupo.
    Resultado esperado: solo uno se confirma. El disponible nunca es negativo.
    La versión secuencial está en es-05-confirmaciones-simultaneas-superan-cupo.http.

    Preparación, desde la raíz del repositorio. El primer comando BORRA los datos locales (negocio y tesorería):
      docker compose -f backend/compose.yaml down -v --remove-orphans
      docker compose -f backend/compose.yaml run -d --build --service-ports -e Business__StartTime=2026-03-02T10:00:00-05:00 backend
    Facturas: INV-012 (30000.00, de S-001) e INV-011 (30000.00, de S-002). El cupo del pagador es 50000.00.

.EXAMPLE
    ./docs/requests/es-05-paralelo.ps1
#>
param(
    [string]$BaseUrl = 'http://localhost:5000',
    [string]$Proveedor1 = 'proveedor1@demo.test',
    [string]$Proveedor2 = 'proveedor2@demo.test'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
# Windows PowerShell 5.1 solo abre 2 conexiones por servidor si no se cambia este límite.
[System.Net.ServicePointManager]::DefaultConnectionLimit = 100
$cliente = [System.Net.Http.HttpClient]::new()

# Crea la solicitud sin enviarla, para poder lanzar varias juntas.
function New-Solicitud($Metodo, $Ruta, $Token, $Cuerpo, $Clave) {
    $solicitud = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::new($Metodo), "$BaseUrl$Ruta")
    if ($Token) { [void]$solicitud.Headers.TryAddWithoutValidation('Authorization', "Bearer $Token") }
    if ($Clave) { [void]$solicitud.Headers.TryAddWithoutValidation('Idempotency-Key', "$Clave") }
    if ($Cuerpo) {
        $json = $Cuerpo | ConvertTo-Json -Compress
        $solicitud.Content = [System.Net.Http.StringContent]::new($json, [System.Text.Encoding]::UTF8, 'application/json')
    }
    return $solicitud
}

# Lanza todas las solicitudes sin esperar entre una y otra; después espera todas las respuestas.
function Send-Juntas($Solicitudes) {
    $tareas = [System.Threading.Tasks.Task[]]@($Solicitudes | ForEach-Object { $cliente.SendAsync($_) })
    [System.Threading.Tasks.Task]::WaitAll($tareas)
    foreach ($tarea in $tareas) {
        $respuesta = $tarea.Result
        $texto = $respuesta.Content.ReadAsStringAsync().Result
        [pscustomobject]@{
            Codigo   = [int]$respuesta.StatusCode
            Repetida = $respuesta.Headers.Contains('Idempotent-Replayed')
            Texto    = $texto
            Json     = $texto | ConvertFrom-Json
        }
    }
}

function Send-Una($CodigoEsperado, $Solicitud) {
    $respuesta = Send-Juntas @($Solicitud)
    if ($respuesta.Codigo -ne $CodigoEsperado) {
        throw "Se esperaba HTTP $CodigoEsperado y llegó $($respuesta.Codigo): $($respuesta.Texto). ¿Los datos están recién reiniciados?"
    }
    return $respuesta.Json
}

$script:fallas = 0
function Test-Resultado($Descripcion, $Esperado, $Real) {
    $bien = "$Esperado" -eq "$Real"
    if (-not $bien) { $script:fallas++ }
    Write-Host ('{0} {1}: {2} (esperado {3})' -f $(if ($bien) { 'OK   ' } else { 'FALLA' }), $Descripcion, $Real, $Esperado)
}

# Preparación: ingreso y cotización de cada proveedor.
$token1 = (Send-Una 200 (New-Solicitud POST '/signin' $null @{ username = $Proveedor1 })).token
$token2 = (Send-Una 200 (New-Solicitud POST '/signin' $null @{ username = $Proveedor2 })).token
$negociacion1 = (Send-Una 201 (New-Solicitud POST '/quote_invoices' $token1 @{ invoices = @('INV-012') } ([guid]::NewGuid()))).negotiationId
$negociacion2 = (Send-Una 201 (New-Solicitud POST '/quote_invoices' $token2 @{ invoices = @('INV-011') } ([guid]::NewGuid()))).negotiationId

# Acción: las dos confirmaciones a la vez. Puede ganar cualquiera.
$respuestas = @(Send-Juntas @(
    (New-Solicitud POST '/confirm_quote' $token1 @{ negotiationId = $negociacion1 } ([guid]::NewGuid())),
    (New-Solicitud POST '/confirm_quote' $token2 @{ negotiationId = $negociacion2 } ([guid]::NewGuid()))
))
Write-Host "S-001: HTTP $($respuestas[0].Codigo) $($respuestas[0].Json.code)"
Write-Host "S-002: HTTP $($respuestas[1].Codigo) $($respuestas[1].Json.code)"

# Verificación: respuestas, negociaciones y cupo.
Test-Resultado 'Confirmadas (HTTP 202)' 1 @($respuestas | Where-Object Codigo -eq 202).Count
Test-Resultado 'Rechazadas (HTTP 422 InsufficientQuota)' 1 @($respuestas | Where-Object { $_.Codigo -eq 422 -and $_.Json.code -eq 'InsufficientQuota' }).Count

$estados = @(
    (Send-Una 200 (New-Solicitud GET "/negotiations/$negociacion1" $token1)).status
    (Send-Una 200 (New-Solicitud GET "/negotiations/$negociacion2" $token2)).status
)
Test-Resultado 'Negociaciones que siguen en QUOTED' 1 @($estados | Where-Object { $_ -eq 'QUOTED' }).Count

# El disponible se calcula aquí: la API nunca muestra available por debajo de 0.00 y ocultaría un cupo excedido.
$cupo = Send-Una 200 (New-Solicitud GET '/available_quota' $token1)
$disponible = [decimal]$cupo.limit - [decimal]$cupo.reserved - [decimal]$cupo.used
Test-Resultado 'Cupo disponible' ([decimal]'20000.00') $disponible

if ($script:fallas -gt 0) { Write-Host "$($script:fallas) comprobaciones fallaron."; exit 1 }
Write-Host 'Resultado esperado.'
