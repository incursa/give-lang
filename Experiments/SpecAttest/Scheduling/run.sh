#!/usr/bin/env bash
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -euo pipefail
cd "$(dirname "$0")/../../.."
if [[ $# -eq 1 && $1 == --self-test ]]; then
    exec python3 -B Experiments/SpecAttest/Scheduling/test_scheduling.py
fi
exec python3 -B Experiments/SpecAttest/Scheduling/scheduling.py "$@"
