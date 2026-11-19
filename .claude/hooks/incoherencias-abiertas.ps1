# incoherencias-abiertas.ps1  ·  SessionStart
# Al abrir sesion, recuerda las incoherencias sin resolver.
# Delega en el script comun de la raiz (../../.claude/hooks/incoherencias-abiertas.ps1),
# que lee el registro unico del repositorio (../../INCOHERENCIAS.md, CLAUDE.md raiz).
$comun = Join-Path $env:CLAUDE_PROJECT_DIR '..\..\.claude\hooks\incoherencias-abiertas.ps1'
if (Test-Path $comun) { & $comun }
exit 0
