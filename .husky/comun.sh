# Funciones comunes de los hooks. Cada paso corre en silencio: si pasa, una línea ✔; si falla, solo el
# paso, el archivo o test y el motivo. El log completo no se muestra.

RAIZ=$(pwd)
LOG=$(mktemp "${TMPDIR:-/tmp}/hook-logistica.XXXXXX")
trap 'rm -f "$LOG"' EXIT

ok()    { printf '\033[32m✔\033[0m %s\n' "$1"; }
falla() { printf '\n\033[1;31m✖ %s falló en: %s\033[0m\n%b\n\n' "$HOOK" "$1" "$2" >&2; exit 1; }

# archivo(línea,col): error CÓDIGO mensaje, sin rutas absolutas, sin el .csproj ni el link y sin duplicados.
errores_build() {
	grep -E ': error [A-Z]+[0-9]+' "$LOG" \
		| sed -E "s#^[[:space:]]*$RAIZ/##; s# \[[^]]*\]\$##; s# \(https?://[^)]*\)##" \
		| sort -u | head -n 20 | sed 's/^/  /'
}

# Por cada test en rojo: nombre, motivo (primera línea del Assert) y archivo:línea dentro del repo.
# Necesita que dotnet test corra con --logger "console;verbosity=normal" (la salida queda en el log).
tests_fallidos() {
	awk -v raiz="$RAIZ/" '
		{ sub(/^\[xUnit\.net [^]]*\][[:space:]]*/, "") }
		/ \[FAIL\]$/ { sub(/ \[FAIL\]$/, ""); print "  - " $0; estado = 1; next }
		estado == 1 && NF { print "      " $0; estado = 2; next }
		estado == 2 && index($0, raiz) && /\.cs\([0-9]+,[0-9]+\)/ {
			linea = substr($0, index($0, raiz) + length(raiz)); sub(/,[0-9]+\).*/, ")", linea)
			print "      en " linea; estado = 0
		}
	' "$LOG" | head -n 40
}
