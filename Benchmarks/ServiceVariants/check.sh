#!/bin/sh
# Replay recorded evidence without launching any measurements.
set -eu
cd "$(dirname "$0")"
tmp=$(mktemp -d "${TMPDIR:-/tmp}/give-functional.XXXXXXXX")
trap 'rm -rf "$tmp"' EXIT
python3 -B test_compare.py
render() {
    python3 -B render.py "slot$1.json.gz" "$2" "$3" >"$tmp/Slot$1.md"
    cmp "$tmp/Slot$1.md" "Slot$1.md"
}
render 07 3b2c09fe756823f6518ed561df3688194f6b4f67c5f55e9f54ac7f994c794af4 \
    012e07bbf4f7a249e92a42c9b0048970a22aff8e56c08be274ea09161578a89e
render 08 94423d2b30c94eb8885778404b26227202d7690f8f45d75d6eb7118ac8ea7e4f \
    abb6840920f9cc49fdfe2e33a8635f42389d6efa35b7c7caa8137f026c6c346d
python3 -B check_suspension.py
render 12 cdf20cc31f2db5ea1810ccdcb22539ec40892760e2825481b8c8e5399cc3d7f4 \
    e19e5efa1448e7a413c7398f87c196c151ea00218f178f1b0596a15546266860
render 13 9b3e4a4f037e306447af6e91b91bb33144c21845aefc2bb9ce02d9b0506b6c06 \
    1e729bc09c32a91b5f56a6d18711d603a61a84e454380878f20478a89bda7591
render 14 337b5d360982981bece46026e97d4b4f04a5bc12a07e03696322240b0282c79a \
    ad5d56fec8a24813287e47c12ef61509fc743fcb160c66753045f0c0034c0a55
render 17 788539d9db35a5de1cf83e9fa4d311438db799d305b2cf001c4134adefea3138 \
    11b7c9edd169735f124b48620c4f57dc8fe5116b249535d50316d6f204414703
python3 -B Tier20/validate.py Tier20
render 20 6985eccd28c1d3960e0289ab374f21ec71ad05c1344cba767d8bf1c6ff7d4568 \
    17a51b5a54f80e2c5082ea1d018a55884a4cc896d93feb0d8b48d0b48ad517ff
