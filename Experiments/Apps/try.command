#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
sh Experiments/Apps/build.sh
while true; do
    printf '\nMonadSharp\n  1  Calculator\n  2  Quote\n  3  Parallel shipping\n  4  Serial shipping\n  5  Shared lookup\n  6  Browser gallery\n  7  Three calls\n  8  Three serial calls\n  9  Slow quote\n  q  Quit\nChoose an app > '
    read -r selection || exit 0
    case "$selection" in
        1) app=calculator ;;
        2) app=quote ;;
        3) app=dashboard ;;
        4) app=dashboard-serial ;;
        5) app=shared-quote ;;
        7) app=trip ;;
        8) app=trip-serial ;;
        9) app=slow-quote ;;
        6) if command -v open >/dev/null 2>&1; then open "$PWD/tmp/apps/index.html"
           else printf 'Open %s/tmp/apps/index.html in a browser.\n' "$PWD"; fi
           continue ;;
        q|Q) exit 0 ;;
        *) continue ;;
    esac
    dotnet "tmp/apps/$app/Apps.dll" || printf 'The program ended with an error.\n'
done
