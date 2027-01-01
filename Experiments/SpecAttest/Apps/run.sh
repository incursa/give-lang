#!/usr/bin/env bash
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -euo pipefail
cd "$(dirname "$0")/../../.."
if [[ $# -eq 1 && $1 == --self-test ]]; then
    exec python3 -B Experiments/SpecAttest/Apps/test_gate.py
fi
exec python3 -B Experiments/SpecAttest/Apps/gate.py "$@"
