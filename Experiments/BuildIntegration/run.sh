#!/bin/sh
set -eu
cd "$(dirname "$0")"
dotnet run --project Consumer/Dispatch.csproj --configuration Release
