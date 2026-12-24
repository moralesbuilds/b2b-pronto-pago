<#
.SYNOPSIS
    ES-03, parte en paralelo: la misma confirmación con la misma clave, 20 veces a la vez.

.DESCRIPTION
    Escenario: misma confirmación, misma clave: dos veces y 20 en paralelo.
    Resultado esperado: una sola negociación y una sola reserva.
    Las dos veces seguidas están en es-03-confirmacion-repetida-misma-clave.http.

    Preparación, desde la raíz del repositorio. El primer comando BORRA los datos locales (negocio y tesorería):
      docker compose -f backend/compose.yaml down -v --remove-orphans
      docker compose -f backend/compose.yaml run -d --build --service-ports -e Business__StartTime=2026-03-02T10:00:00-05:00 backend
    Factura: INV-001 (10000.00), de S-001.

.EXAMPLE
    ./docs/requests/es-03-paralelo.ps1
#>
param(
    [string]$BaseUrl = 'http://localhost:5000',
    [string]$Proveedor = 'proveedor1@demo.test',
    [int]$Veces = 20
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

# Preparación: ingreso y cotización.
$token = (Send-Una 200 (New-Solicitud POST '/signin' $null @{ username = $Proveedor })).token
$negociacion = (Send-Una 201 (New-Solicitud POST '/quote_invoices' $token @{ invoices = @('INV-001') } ([guid]::NewGuid()))).negotiationId

# Acción: todas las solicitudes llevan la misma clave y el mismo contenido.
$clave = [guid]::NewGuid()
$solicitudes = 1..$Veces | ForEach-Object { New-Solicitud POST '/confirm_quote' $token @{ negotiationId = $negociacion } $clave }
$respuestas = @(Send-Juntas $solicitudes)

# Verificación: respuestas, negociaciones y cupo.
Test-Resultado 'Respuestas HTTP 202' $Veces @($respuestas | Where-Object Codigo -eq 202).Count
Test-Resultado 'Ejecutadas (sin Idempotent-Replayed)' 1 @($respuestas | Where-Object { -not $_.Repetida }).Count
Test-Resultado 'Cuerpos distintos' 1 @($respuestas.Texto | Sort-Object -Unique).Count

$lista = Send-Una 200 (New-Solicitud GET '/negotiations' $token)
Test-Resultado 'Negociaciones' 1 $lista.totalItems

# Lo confirmado está en reserved o en used, según si el desembolso ya terminó.
$cupo = Send-Una 200 (New-Solicitud GET '/available_quota' $token)
Test-Resultado 'Cupo reservado + utilizado' ([decimal]'10000.00') ([decimal]$cupo.reserved + [decimal]$cupo.used)

if ($script:fallas -gt 0) { Write-Host "$($script:fallas) comprobaciones fallaron."; exit 1 }
Write-Host 'Resultado esperado.'
