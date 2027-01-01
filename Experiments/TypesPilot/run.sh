#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")"
: "${INCURSA_TYPES:?Set INCURSA_TYPES to the absolute path of a built Incursa.Types.dll}"
test -f "$INCURSA_TYPES" || { echo "Missing Incursa.Types assembly" >&2; exit 1; }
if [ "$#" -eq 0 ]; then set -- test; fi
exec dotnet run --project Consumer -c Release -p:IncursaTypes="$INCURSA_TYPES" -- "$@"
