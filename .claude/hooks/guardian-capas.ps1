# guardian-capas.ps1  -  PreToolUse sobre Edit|Write
# Impide escribir dependencias de infraestructura dentro de la capa Domain.
# Regla A2 (CLAUDE.md): Domain no conoce a nadie salvo Joseco.DDD.Core.
$ErrorActionPreference = 'Stop'
$payload = [Console]::In.ReadToEnd() | ConvertFrom-Json

$ruta = $payload.tool_input.file_path
if (-not $ruta) { exit 0 }

# Solo nos importa la capa Domain, y solo archivos C#
if ($ruta -notmatch '\.Domain[\\/]') { exit 0 }
if ($ruta -notmatch '\.cs$')         { exit 0 }

# Write trae 'content'; Edit trae 'new_string'
$contenido = $payload.tool_input.content
if (-not $contenido) { $contenido = $payload.tool_input.new_string }
if (-not $contenido) { exit 0 }

$prohibidos = @(
    'using\s+Microsoft\.EntityFrameworkCore',
    'using\s+Microsoft\.AspNetCore',
    'using\s+Npgsql',
    'using\s+System\.Text\.Json',
    'using\s+MediatR\s*;'          # MediatR.Contracts si llega via DomainEvent, permitido
)

foreach ($p in $prohibidos) {
    if ($contenido -match $p) {
        $ns = ($contenido | Select-String -Pattern $p).Matches[0].Value
        @{
            hookSpecificOutput = @{
                hookEventName            = 'PreToolUse'
                permissionDecision       = 'deny'
                permissionDecisionReason = "Regla de dependencias A2 (CLAUDE.md): la capa Domain no puede referenciar infraestructura. Se intento escribir '$ns' en $ruta. Si esto de verdad hace falta, es una incoherencia: registrala con /incoherencia (INCOHERENCIAS.md en la raiz de este repositorio) y para."
            }
        } | ConvertTo-Json -Depth 5
        exit 0
    }
}

# DateTime.Now en Domain: no se bloquea, se avisa (regla D7)
if ($contenido -match 'DateTime\.Now') {
    @{ systemMessage = "Aviso: DateTime.Now en la capa Domain. La regla D7 exige el reloj inyectable (TimeProvider) o recibir la fecha por parametro." } | ConvertTo-Json
}
exit 0
