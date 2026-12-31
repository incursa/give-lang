#!/bin/sh
set -eu
cd "$(dirname "$0")"
: "${PLATFORM_HEALTH:?Set PLATFORM_HEALTH to the absolute path of Incursa.Platform.Health.dll}"
test -f "$PLATFORM_HEALTH" || { echo "Missing Incursa.Platform.Health.dll" >&2; exit 1; }
exec dotnet run -c Release --project Consumer -p:PlatformHealth="$PLATFORM_HEALTH"
