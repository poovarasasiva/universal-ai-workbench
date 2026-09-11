#!/usr/bin/env bash
# Brings up local dependencies and verifies the workbench can run in free/local mode.
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ ! -f .env ]]; then
  echo "Creating .env from .env.example ..."
  cp .env.example .env
fi

profile_args=()
if [[ "${1:-}" == "--with-observability" ]]; then
  profile_args=(--profile observability)
fi

echo "Starting local dependencies ..."
docker compose "${profile_args[@]}" up -d

echo "Pulling Ollama models (first run downloads a few GB) ..."
docker compose up ollama-pull

echo "Restoring .NET dependencies ..."
dotnet restore

cat <<'MSG'

Ready. Next:
  dotnet run --project src/UniversalAIWorkbench.Api
  Health:  http://localhost:5080/health/ready
  API doc: http://localhost:5080/scalar/v1
MSG
