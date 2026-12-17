#!/usr/bin/env bash
# Starts the test servers (Docker) and prints the variables that switch the integration tests on.
set -euo pipefail
cd "$(dirname "$0")"

# Make new certificates when they are missing or end within a day (they last 30 days).
if [ ! -f certs/ca.crt ] || [ ! -f certs/server.crt ] \
  || ! openssl x509 -checkend 86400 -noout -in certs/ca.crt >/dev/null 2>&1 \
  || ! openssl x509 -checkend 86400 -noout -in certs/server.crt >/dev/null 2>&1; then
  rm -rf certs && mkdir certs
  openssl req -x509 -newkey rsa:2048 -nodes -days 30 -keyout certs/ca.key -out certs/ca.crt -subj "/CN=rf-test-ca" 2>/dev/null
  openssl req -newkey rsa:2048 -nodes -keyout certs/server.key -out certs/server.csr -subj "/CN=localhost" 2>/dev/null
  printf "subjectAltName=DNS:localhost,IP:127.0.0.1\n" > certs/ext.cnf
  openssl x509 -req -in certs/server.csr -CA certs/ca.crt -CAkey certs/ca.key -CAcreateserial \
    -out certs/server.crt -days 30 -extfile certs/ext.cnf 2>/dev/null
  chmod 644 certs/*   # the server runs as another user inside the container
fi

docker compose up -d --wait

cat <<VARS

Servers are ready. Run the tests with:

export VALKEY_URL=localhost:6379
export VALKEY_TLS_URL=localhost:6390
export VALKEY_TLS_CA=$PWD/certs/ca.crt
export VALKEY_CLUSTER_URL=127.0.0.1:7100
export REDIS_URL=localhost:6391
dotnet test
VARS
