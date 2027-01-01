#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Runs in the isolated tree prepared by replay.py. Never start measurements here.
set -eu
python3 -B Benchmarks/Survey/test_series.py
python3 -B Benchmarks/History/test_history.py
python3 -B Benchmarks/Scorecard/test_scorecard.py
python3 -B Benchmarks/Preview/test_report.py
python3 -B Benchmarks/Matched/test_matched.py
python3 -B Benchmarks/MatchedView/test_build.py
python3 -B Benchmarks/MatchedDelta/test_paired.py
python3 -B Benchmarks/MatchedNext/test_report.py
python3 -B Benchmarks/MatchedNext/Service/test_results.py
# Replay recorded measurements only. New timings need the exclusive lab slot.
python3 -B Benchmarks/ServiceFollowup/test_pair.py
python3 -B Benchmarks/ServiceFollowup/replay.py
python3 -B Benchmarks/ServiceFollowup/slot02.py
python3 -B Benchmarks/ServiceFollowup/slot03.py
python3 -B Benchmarks/ServiceLatency/test_study.py
python3 -B Benchmarks/ServiceLatency/slot04.py >tmp/service04.md
cmp tmp/service04.md Benchmarks/ServiceLatency/Slot04.md
python3 -B Benchmarks/ServiceLatency/Layout/verify.py
python3 -B Benchmarks/ServiceAttribution/test_contrast.py
python3 -B Benchmarks/ServiceAttribution/slot05.py >tmp/service05.md
cmp tmp/service05.md Benchmarks/ServiceAttribution/Slot05.md
python3 -B Benchmarks/ServiceLatency/slot06.py >tmp/service06.md
cmp tmp/service06.md Benchmarks/ServiceLatency/Slot06.md
sh Benchmarks/ServiceVariants/check.sh
python3 -B Benchmarks/ServiceSources/prepare.py
python3 -B Benchmarks/ServiceDirectory/test_directory.py
python3 -B Benchmarks/ServiceDirectory/slot18.py >tmp/service18.md
cmp tmp/service18.md Benchmarks/ServiceDirectory/Slot18.md
python3 -B Benchmarks/ServiceBalance/slot19.py >tmp/service19.md
cmp tmp/service19.md Benchmarks/ServiceBalance/Slot19.md
python3 -B Benchmarks/ServiceBalance/test_campaign.py
python3 -B Benchmarks/ServiceBalance/slot11.py >tmp/service11.md
cmp tmp/service11.md Benchmarks/ServiceBalance/Slot11.md
python3 -B Benchmarks/ServiceBalance/slot15.py >tmp/service15.md
cmp tmp/service15.md Benchmarks/ServiceBalance/Slot15.md
python3 -B Benchmarks/ServiceClosed/test_closed.py
python3 -B Benchmarks/ServiceClosed/slot16.py >tmp/service16.md
cmp tmp/service16.md Benchmarks/ServiceClosed/Slot16.md
python3 -B Benchmarks/ServiceCore/slot21.py >tmp/service21.md
cmp tmp/service21.md Benchmarks/ServiceCore/Slot21.md
python3 -B Benchmarks/ServiceJoin/slot22.py >tmp/service22.md
cmp tmp/service22.md Benchmarks/ServiceJoin/Slot22.md
python3 -B Benchmarks/ServiceIntegrated/test_integrated.py
python3 -B Benchmarks/ServiceLoad/test_oracle.py
python3 -B Benchmarks/ServiceIntegrated/slot23.py >tmp/service23.md
cmp tmp/service23.md Benchmarks/ServiceIntegrated/Slot23.md
python3 -B Benchmarks/ServiceLoad/Slot24/slot24.py >tmp/service24.md
cmp tmp/service24.md Benchmarks/ServiceLoad/Slot24/Slot24.md
python3 -B Benchmarks/ServiceJoinRun/report.py >tmp/service25.md
cmp tmp/service25.md Benchmarks/ServiceJoinRun/Slot25.md
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/CalendarFollowup/replay.py >tmp/calendar29.json
cmp tmp/calendar29.json Benchmarks/CalendarFollowup/slot29-summary.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/cold30.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/test_cold30.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/replay30.py >tmp/summary30.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/report30.py >tmp/Slot30.md
cmp tmp/Slot30.md Benchmarks/BalanceSuspension/Slot30.md
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/test_plan33.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/test_stage33.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/test_replay33.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/report33.py --json >tmp/summary33.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/OperandSuspension/report33.py >tmp/Slot33.md
cmp tmp/Slot33.md Benchmarks/OperandSuspension/Slot33.md
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/NativePortfolio/test_portfolio.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/NativePortfolio/report34.py --json >tmp/summary34.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/NativePortfolio/report34.py >tmp/Slot34.md
cmp tmp/Slot34.md Benchmarks/NativePortfolio/Slot34.md
python3 -B Benchmarks/SmallQuotients/test_review.py
python3 -B Benchmarks/CalendarMembership/test_membership.py
python3 -B Benchmarks/CalendarMembership/replay32.py >tmp/summary32.json
python3 -B Benchmarks/SmallQuotients/review.py Benchmarks/SmallQuotients/slot31.json.gz 7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129 e7e6f0691ad2640ef9b3bc9c85e5a213a8d7a2f95939c16111e14b2117ee64e3 --sha256 10ea4bfe01fd9e08b534e36b0cc5b438e501d9c419f0b00a758df950c9cc3f52 >tmp/summary31.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/BalanceSuspension/test_replay30.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableTransfer/audit.py replay Benchmarks/PortableTransfer/slot26.json.gz 3170792f9a2a97a3f825ec8654471e534610c96a87970f7640a7efe7d6380833 >tmp/transfer26.json
test "$(python3 -B -c 'import hashlib;print(hashlib.sha256(open("tmp/transfer26.json","rb").read()).hexdigest())')" = 7f3fc1ddf450d178b9400d5d5a1c93ab1779a1b499f9e82f1d585566eb34552c
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableElapsed/test_series.py
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableElapsed/report.py >tmp/elapsed26.md
cmp tmp/elapsed26.md Benchmarks/PortableElapsed/Results.md
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/audit.py replay Benchmarks/PortableOwnership/slot27.json.gz 36038883861eddf7dca482a4f9a5809feb0201e67ee42323aed33bd70c2ece21 bf5f1380db55239271fd5681be77c4c16021c5816a0a590acfda5260c3585d98 >tmp/ownership27.json
cmp tmp/ownership27.json Benchmarks/PortableOwnership/slot27-summary.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/report.py >tmp/ownership27.md
cmp tmp/ownership27.md Benchmarks/PortableOwnership/Results.md
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/Slot28/driver.py replay Benchmarks/PortableOwnership/Slot28/slot28.json.gz df5bc99121a305258ae31121e5d8854683de56cae4be40dda64abbbe83332f8a 4b334c65762a2492c58da2cfd5729981a77f9eef872049497b19bbb62795046c >tmp/ownership28.json
cmp tmp/ownership28.json Benchmarks/PortableOwnership/Slot28/slot28-summary.json
GIVE_LAB_HOLD="${GIVE_LAB_HOLD:-$PWD/tmp/HOLD}" python3 -B Benchmarks/PortableOwnership/Slot28/results.py >tmp/ownership28.md
cmp tmp/ownership28.md Benchmarks/PortableOwnership/Slot28/Results.md
python3 -B Benchmarks/CilLimits/test_evidence.py
