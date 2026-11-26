#!/usr/bin/env bash
# Uygulamayı kendi bilgisayarında açar: http://localhost:5080
# Asistan için LLM ayarları ortam değişkenlerinden ya da ~/.config/kvkk-arsiv/llm.env dosyasından okunur.
set -euo pipefail
cd "$(dirname "$0")/.."
dotnet run --project src/Kvkk.Web --urls http://localhost:5080
