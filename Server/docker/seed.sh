#!/bin/bash
# One-time seed: copy the server-side PVF set (Script.pvf + sk.dat + profile)
# into the named volume. Re-run after you replace Data/Pvf-Client on the host.
set -euo pipefail
SRC=/mnt/g/DNF110CN/110cn/Server/Data/Pvf-Client
docker volume inspect dnf110-pvf >/dev/null 2>&1 || docker volume create dnf110-pvf >/dev/null
docker run --rm \
  -v dnf110-pvf:/dst \
  -v "$SRC:/src:ro" \
  alpine sh -c 'cp -f /src/Script.pvf /src/sk.dat /src/Client110CN-Profile.json /dst/ && ls -la /dst'
