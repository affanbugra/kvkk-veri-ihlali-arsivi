#!/usr/bin/env bash
# Siteyi kendi bilgisayarında açar: http://localhost:5080
set -euo pipefail
cd "$(dirname "$0")/.."
scripts/site-verisini-hazirla.sh
dotnet run --project src/Kvkk.Dashboard --urls http://localhost:5080
