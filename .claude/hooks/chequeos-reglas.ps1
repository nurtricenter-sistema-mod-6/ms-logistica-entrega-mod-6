# chequeos-reglas.ps1 - PostToolUse (Edit|Write), also runnable by hand
# Deterministic grep for rule violations that are easy to recognise. It never blocks.
#   Hook mode: reads the hook JSON from stdin and checks only the edited file.
#   Manual:    powershell -File .claude/hooks/chequeos-reglas.ps1 -Todos
param([switch]$Todos)

$raiz = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

$reglas = @(
    @{ Regla = 'D7 reloj inyectable (DateTime.Now/UtcNow/Today en la logica)'; Ext = '.cs'
       Patron = '\bDateTime(Offset)?\.(Now|UtcNow|Today)\b' }
    @{ Regla = 'D2 nunca Parse, siempre TryParse'; Ext = '.cs'
       Patron = '\b(Enum|Guid|int|Int32|long|Int64|decimal|double|DateTime|DateTimeOffset|DateOnly|TimeOnly)\.Parse\b' }
    @{ Regla = 'A5 todo exito es 200 (sin 201/204) y no se usa 422'; Ext = '.cs'
       Patron = '\bStatusCode\(\s*(201|204|422)\s*\)|\b(CreatedAtAction|CreatedAtRoute|Created|NoContent|UnprocessableEntity)\(|Status(201Created|204NoContent|422UnprocessableEntity)' }
)

# Tests, migrations, build output and event envelopes are out of scope.
$excluir = '[\\/](tests?|bin|obj|Migrations|IntegrationEvents|\.claude)[\\/]|\.(Integration|Unit|Contract)?Tests[\\/]|Tests?\.cs$'
# D7 applies to Domain and Application only; Infrastructure owns the real clock and technical timestamps.
$capaLogica = '(?i)[\\/][^\\/]*(domain|application)[^\\/]*[\\/]'
$sobreEvento = '(?i)[\\/](events|eventos)[\\/]'
$comentario = '^\s*(//|#|\*|/\*)'

function Test-Archivo([string]$ruta) {
    $ext = [IO.Path]::GetExtension($ruta)
    if ($ext -ne '.cs') { return @() }
    if ($ruta -match $excluir) { return @() }
    if (-not (Test-Path $ruta)) { return @() }
    $hallazgos = @()
    foreach ($r in $reglas | Where-Object { $_.Ext -eq $ext }) {
        if ($r.Regla -like 'D7*' -and ($ruta -notmatch $capaLogica -or $ruta -match $sobreEvento)) { continue }
        foreach ($m in Select-String -Path $ruta -Pattern $r.Patron) {
            # EF conversions of values the service wrote itself may use Parse (D2).
            if ($r.Regla -like 'D2*' -and $m.Line -match 'HasConversion|=>\s*Enum\.Parse<') { continue }
            if ($m.Line -match $comentario -or $m.Line -match '`[^`]*\b(Now|UtcNow|Today|today|now|utcnow|Parse)\b[^`]*`') { continue }
            $rel = $ruta.Substring($raiz.Length).TrimStart('\', '/') -replace '\\', '/'
            $hallazgos += "- ${rel}:$($m.LineNumber) [$($r.Regla)] $($m.Line.Trim())"
        }
    }
    return $hallazgos
}

if ($Todos) {
    $archivos = Get-ChildItem -Path $raiz -Recurse -File -Include *.cs |
        Where-Object { $_.FullName -notmatch $excluir }
    $hallazgos = @($archivos | ForEach-Object { Test-Archivo $_.FullName })
    if ($hallazgos.Count -eq 0) { 'Sin hallazgos.' } else { "$($hallazgos.Count) hallazgo(s):"; $hallazgos }
    exit 0
}

try { $entrada = [Console]::In.ReadToEnd() | ConvertFrom-Json } catch { exit 0 }
$ruta = $entrada.tool_input.file_path
if (-not $ruta) { exit 0 }
$hallazgos = @(Test-Archivo ([IO.Path]::GetFullPath($ruta)))
if ($hallazgos.Count -gt 0) {
    @{
        hookSpecificOutput = @{
            hookEventName     = 'PostToolUse'
            additionalContext = "chequeos-reglas: posibles violaciones en el archivo editado (confirmalas contra la regla; si el codigo contradice un documento, aplica el protocolo de incoherencias):`n" + ($hallazgos -join "`n")
        }
    } | ConvertTo-Json -Depth 5
}
exit 0
