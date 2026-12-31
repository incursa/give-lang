#!/bin/sh
set -eu
cd "$(dirname "$0")"
exec dotnet run -c Release --project Dialogue.csproj -- "$@"
