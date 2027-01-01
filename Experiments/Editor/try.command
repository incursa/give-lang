#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")"
if [ ! -f client/server/Monad.LanguageServer.dll ] || [ ! -d client/node_modules/vscode-languageclient ] ||
    ! GIVE_EDITOR_ROOT="$PWD/client" python3 -IB run_tools.py check; then
    sh build.sh
fi
if [ -z "${CODE:-}" ]; then
    CODE=code
    if [ -x "/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code" ]; then
        CODE="/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code"
    fi
fi
if [ "${1:-}" = "--calculator" ]; then
    exec "$CODE" --new-window --extensionDevelopmentPath="$PWD/client" "$PWD/../.." \
        "$PWD/../../examples/apps/calculator.msf"
fi
exec "$CODE" --new-window --extensionDevelopmentPath="$PWD/client" \
    "$PWD/../../examples/typed/order-summary.msf" "$PWD/../../examples/typed/input-flow.msf" \
    "$PWD/../../examples/typed/process-order.msf" \
    "$PWD/../../examples/typed/independent-fields.msf" "$PWD/../../examples/typed/contacts.msf" \
    "$PWD/../../examples/typed/branch-consumer.msf" \
    "$PWD/../../examples/typed/branch-local.msf" "$PWD/../../examples/typed/branch-return.msf" \
    "$PWD/../../examples/apps/dashboard-serial.msf" "$PWD/../../examples/apps/dashboard.msf" \
    "$PWD/../../examples/apps/shared-quote.msf" "$PWD/../../examples/apps/quote.msf" "$PWD/../../examples/apps/calculator.msf" \
    "$PWD/../../examples/apps/slow-quote.msf" "$PWD/../../examples/apps/trip-serial.msf" "$PWD/../../examples/apps/trip.msf"
