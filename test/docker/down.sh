#!/usr/bin/env bash
# Stops and removes the test servers.
set -euo pipefail
cd "$(dirname "$0")"
docker compose down
