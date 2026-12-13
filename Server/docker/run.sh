#!/bin/bash
# (Re)start the game server container.
# Bridge networking: the game server reaches MySQL at mysql-s9a1-84
# (the factory now accepts any endpoint IP). Ports publish into WSL;
# Windows connects at <WSL-IP>:port. Advertised address auto-detects
# the WSL eth0 IP (re-run after WSL reboot).
set -euo pipefail
NET=dnf110
NAME=s9a1-game110
SRV=/mnt/g/DNF110CN/110cn/Server
WSLIP=$(ip -4 addr show eth0 | grep -oP '(?<=inet\s)\d+(\.\d+){3}' | head -n 1)
echo "WSL IP: $WSLIP"
docker network inspect "$NET" >/dev/null 2>&1 || docker network create "$NET" >/dev/null
docker network connect "$NET" mysql-s9a1-84 2>/dev/null || true
docker volume inspect dnf110-runtime >/dev/null 2>&1 || docker volume create dnf110-runtime >/dev/null
docker stop "$NAME" >/dev/null 2>&1 || true
docker rm "$NAME" >/dev/null 2>&1 || true
docker run -d --name "$NAME" --network "$NET" \
  -p 7001:7001 -p 10019:10019 \
  --env-file "$SRV/runtime/docker/server.env" \
  -e "S9A1_CLOUD_DIRECT_ADDRESS=$WSLIP" \
  -e "SERVE100_NEXT_Server__AdvertisedAddress=$WSLIP" \
  -e "SERVE100_NEXT_Gameplay__ClientDirectory=" \
  -v dnf110-pvf:/app/srv/Data/Pvf-Client:ro \
  -v dnf110-runtime:/app/srv/runtime \
  -v "$SRV/config/local.json:/app/srv/config/local.json:ro" \
  s9a1-game110:latest
echo "started; follow logs with: docker logs -f $NAME"
