#!/usr/bin/env bash
# Actualiza y lanza ms-logistica-entrega en el servidor. Lo invoca el workflow release.yml por SSH:
#   IMAGE_TAG=<sha corto> bash deploy.sh
# Si /health no responde 200 a tiempo, vuelve al tag anterior y sale con error.
set -euo pipefail

cd "$(dirname "$0")"
COMPOSE=(docker compose -f docker-compose.prod.yml)
TAG_FILE=.tag-actual
HEALTH_URL="${HEALTH_URL:-http://localhost:5060/health}"
ESPERA_SEG="${ESPERA_SEG:-90}"

: "${IMAGE_TAG:?falta IMAGE_TAG}"
[[ -f .env ]] || { echo "Falta .env en $(pwd) (ver .env.prod.example)" >&2; exit 1; }

anterior=""
[[ -f "$TAG_FILE" ]] && anterior=$(cat "$TAG_FILE")

esperar_health() {
	local limite=$((SECONDS + ESPERA_SEG))
	until curl -fsS -o /dev/null "$HEALTH_URL"; do
		[[ "$SECONDS" -lt "$limite" ]] || return 1
		sleep 3
	done
}

echo "→ Desplegando $IMAGE_TAG (anterior: ${anterior:-ninguno})"
IMAGE_TAG="$IMAGE_TAG" "${COMPOSE[@]}" pull logistica_api
IMAGE_TAG="$IMAGE_TAG" "${COMPOSE[@]}" up -d --remove-orphans

if esperar_health; then
	echo "$IMAGE_TAG" >"$TAG_FILE"
	docker image prune -f >/dev/null
	"${COMPOSE[@]}" ps
	echo "✔ $IMAGE_TAG sano"
	exit 0
fi

echo "✘ /health no respondió 200 en ${ESPERA_SEG}s" >&2
"${COMPOSE[@]}" logs --tail=50 logistica_api >&2 || true
if [[ -n "$anterior" && "$anterior" != "$IMAGE_TAG" ]]; then
	echo "→ Volviendo a $anterior" >&2
	IMAGE_TAG="$anterior" "${COMPOSE[@]}" up -d logistica_api
fi
exit 1
