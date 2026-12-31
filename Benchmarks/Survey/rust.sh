set -eu
export CARGO_HOME="$PWD/tmp/rust19/cargo" CARGO_NET_OFFLINE=true
export PATH="$PWD/tmp/rust19/rustup/toolchains/1.90.0-aarch64-apple-darwin/bin:$PATH"
rustc -vV
cargo -V
case "$1" in
  files) python3 Benchmarks/FclonesReference/build.py ;;
  pair) cargo build --release --locked --jobs 2 --target-dir tmp/rustbuild --manifest-path Benchmarks/Rayon/Cargo.toml
        shasum -a 256 tmp/rustbuild/release/rust-rayon tmp/rayon-target/release/rust-rayon ;;
esac
