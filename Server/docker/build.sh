#!/bin/bash
# Build the game-server image inside WSL docker.
set -euo pipefail
cd /mnt/g/DNF110CN/110cn/Server
docker build -f docker/Dockerfile -t s9a1-game110:latest .
docker image inspect s9a1-game110:latest --format='built {{.Id}} {{.Size}} bytes'
