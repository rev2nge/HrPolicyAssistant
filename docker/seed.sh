#!/bin/sh
# Uploads the sample policy PDFs through the public API (same path as the UI: blob → Service Bus → Function).
#   docker compose run --rm seed                      # tenant "northwind"
#   docker compose run --rm -e SEED_TENANT=contoso seed
set -eu

API="${API_URL:-http://api:8080}"
TENANT="${SEED_TENANT:-northwind}"

echo "Waiting for the API at $API ..."
i=0
until curl -fsS "$API/alive" >/dev/null 2>&1; do
  i=$((i + 1))
  if [ "$i" -ge 90 ]; then
    echo "API is not reachable after 3 minutes — check 'docker compose logs api'." >&2
    exit 1
  fi
  sleep 2
done

echo "Uploading samples for tenant '$TENANT':"
for f in /samples/*.pdf; do
  name=$(basename "$f" .pdf)
  title=$(echo "$name" | sed 's/-/ /g')
  code=$(curl -s -o /tmp/response -w '%{http_code}' \
    -H "X-Dev-Tenant: $TENANT" -H "X-Dev-User: seed-bot" -H "X-Dev-Roles: HrAdmin" \
    -F "file=@$f;type=application/pdf" --form-string "title=$title" \
    "$API/api/documents")
  case "$code" in
    202) echo "  queued   $name" ;;
    409) echo "  exists   $name" ;;
    *)   echo "  FAILED   $name (HTTP $code)"; cat /tmp/response; echo ;;
  esac
done

echo "Done. Ingestion runs in the 'functions' container — watch it with: docker compose logs -f functions"
