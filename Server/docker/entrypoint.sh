#!/bin/sh
# Container entrypoint: fail fast on missing secrets, then run the host.
set -eu
: "${S9A1_MYSQL_RUNTIME_CONNECTION:?missing S9A1_MYSQL_RUNTIME_CONNECTION}"
: "${S9A1_MYSQL_MAINTENANCE_CONNECTION:?missing S9A1_MYSQL_MAINTENANCE_CONNECTION}"
: "${S9A1_CLOUD_TUNNEL_KEY:?missing S9A1_CLOUD_TUNNEL_KEY}"
: "${S9A1_CLOUD_DIRECT_ADDRESS:?missing S9A1_CLOUD_DIRECT_ADDRESS}"
exec dotnet /app/srv/Serve100.Host.dll --root /app/srv "$@"
