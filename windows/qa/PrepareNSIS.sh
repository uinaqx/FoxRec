#!/usr/bin/env bash
set -euo pipefail
root="$RUNNER_TEMP/nsis"
mkdir -p "$root"
cd "$root"
for f in nsis_3.11-1_amd64.deb nsis-common_3.11-1_all.deb; do
  curl --retry 3 -fsSL "https://deb.debian.org/debian/pool/main/n/nsis/$f" -o "$f"
done
sha256sum -c <<'SUMS'
103a3284c1a5356efa0aba90fdfc391c3cde8e7df8726377cef0f98471584047  nsis-common_3.11-1_all.deb
e6eb6ffb70f0df09e95dedb2d2cf55ad3c2679f7c2ae357d0c00cc4c83178690  nsis_3.11-1_amd64.deb
SUMS
for f in nsis_3.11-1_amd64.deb nsis-common_3.11-1_all.deb; do dpkg-deb -x "$f" .; done
echo "NSISDIR=$root/usr/share/nsis" >> "$GITHUB_ENV"
echo "$root/usr/bin" >> "$GITHUB_PATH"
