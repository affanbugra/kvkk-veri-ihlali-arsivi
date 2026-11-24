#!/usr/bin/env bash
# data/ klasörünü sitenin wwwroot/data klasörüne kopyalar ve indirilebilir SQLite dosyasını üretir.
# Kullanım: scripts/site-verisini-hazirla.sh [hedef klasör]   (varsayılan: src/Kvkk.Dashboard/wwwroot/data)
set -euo pipefail
cd "$(dirname "$0")/.."
HEDEF="${1:-src/Kvkk.Dashboard/wwwroot/data}"
rm -rf "$HEDEF"
mkdir -p "$HEDEF"
cp data/ihlaller.json "$HEDEF/"
[ -f data/durum.json ] && cp data/durum.json "$HEDEF/"
[ -d data/metinler ] && cp -R data/metinler "$HEDEF/"
dotnet run --project src/Kvkk.Scraper -- sqlite "$HEDEF/ihlaller.db"
