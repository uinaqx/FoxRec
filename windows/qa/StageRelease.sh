#!/usr/bin/env bash
# Run after both installation checks. Never publish a draft here.
set -euo pipefail
release="$PWD/delivery"
version=$(python3 -c "import xml.etree.ElementTree as X; print(X.parse('windows/app/FoxRec.csproj').findtext('PropertyGroup/Version'))")
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
tag="windows-$version"
git archive --format=zip --prefix=FoxRec/ --output="$release/FoxRec-source.zip" "$GITHUB_SHA"
cp windows/验收记录.md "$release/FoxRec-Windows-QA.md"
cd "$release"
for arch in x64 arm64; do
  for suffix in '.zip' '-compact.zip' '-compact-Setup.exe'; do
    name="FoxRec-Windows-$arch$suffix"
    [[ -s "$name" ]]
  done
  sha256sum --check "FoxRec-Windows-$arch-compact-Setup.exe.sha256"
done
for f in FoxRec-demo{,-4K60}.mp4 FoxRec-QA.zip FoxRec-source.zip FoxRec-Windows-QA.md; do [[ -s $f ]]; done
for f in FoxRec-*.zip; do unzip -tq "$f"; done
sha256sum FoxRec-* > SHA256SUMS.txt
cat SHA256SUMS.txt
if [[ -z "$DRAFT_ID" ]]; then exit 0; fi

[[ "$DRAFT_ID" =~ ^[0-9]+$ && $GITHUB_REPOSITORY == uinaqx/FoxRec && $GITHUB_REF == refs/heads/main && $GITHUB_EVENT_NAME == workflow_dispatch ]]
get_draft() {
  gh api "repos/$GITHUB_REPOSITORY/releases/$DRAFT_ID" | jq -e --arg tag "$tag" --arg sha "$GITHUB_SHA" '
    select(.draft and .prerelease == false and .target_commitish == $sha and .tag_name == $tag)'
}
get_draft | jq -e '.assets | length == 0'
gh release upload "$tag" -R "$GITHUB_REPOSITORY" FoxRec-* SHA256SUMS.txt
get_draft | jq -r '.assets[] | (.digest | ltrimstr("sha256:")) + "  " + .name' | LC_ALL=C sort > "$RUNNER_TEMP/remote"
sha256sum FoxRec-* SHA256SUMS.txt | LC_ALL=C sort | diff -u - "$RUNNER_TEMP/remote"
echo "All uploaded asset digests verified. Release remains a draft."
