#!/bin/bash
# Builds the shared core for the Mac app: core/target/mac/libcadabra_core.a, which Package.swift links.
# TEST=1 runs the core's own tests first. Paths under this Mac's home folder stay out of the library
# (panic messages carry source paths).
set -euo pipefail
cd "$(dirname "$0")"
command -v cargo >/dev/null || export PATH="/opt/homebrew/opt/rustup/bin:$HOME/.cargo/bin:$PATH"
command -v cargo >/dev/null || { echo "missing Rust: brew install rustup && rustup default stable"; exit 1; }
[ "${TEST:-}" = 1 ] && cargo test --quiet
RUSTFLAGS="--remap-path-prefix=$HOME=~" cargo build --quiet --release
mkdir -p target/mac
cp target/release/libcadabra_core.a target/mac/
