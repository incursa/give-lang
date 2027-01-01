#!/bin/zsh -f
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Launch the standalone shop. This command never starts the compiler.
emulate -R zsh
set -euo pipefail
kit=${0:A:h}
builtin print -r -- 'Give print shop'
builtin print -r -- 'Each sheet fits 12 labels and costs 80 cents. Try 13 to order two sheets.'
builtin print -r -- ''
shop_status=0
if "$kit/Shop builds/aot/GiveApp"; then
  builtin print -r -- ''
  builtin print -r -- 'Open Split/Rates.gv to see the price rule. Shop.md shows how to change it and rebuild.'
else
  shop_status=$?
  builtin print -r -- 'Check the error above. The total must fit a 32-bit integer.'
fi
if [[ -t 0 && -t 1 ]]; then
  builtin print -r -- 'Press Return to finish.'
  IFS= read -r reply || true
fi
exit "$shop_status"
