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
# Merge only the expected reports, with reproducible timestamps. Verify that
# the archive covers all four packages and both locales at this exact commit.
python3 - <<'PYTHON'
import os
from pathlib import Path
from zipfile import ZipFile, ZipInfo, ZIP_DEFLATED
version = "Commit " + os.environ["GITHUB_SHA"]
with ZipFile("FoxRec-QA.zip", "a") as qa:
    if qa.read("commit.txt").decode("utf-8-sig").strip() != version:
        raise SystemExit("Wrong QA revision")
    for locale in ("zh", "en"):
        if qa.read(f"UI/{locale}/locale.txt").decode().strip() != locale:
            raise SystemExit("Wrong screenshot locale")
        for name in ("completion", "studio", "prompter", "sound", "editor-overview", "editor-share", "editor-dark",
                     "editor-color", "editor-motion-curve", "editor-wheel", "editor-wallpapers", "editor-frame", "editor-finder", "editor-original"):
            if not qa.read(f"UI/{locale}/snap-{name}.png").startswith(b"\x89PNG\r\n\x1a\n"):
                raise SystemExit(f"Invalid screenshot {locale}/{name}")
    if any(name.startswith("UI/") and not name.endswith((".png", "locale.txt", "/")) for name in qa.namelist()):
        raise SystemExit("Unexpected file in UI results")
    for arch in ("x64", "arm64"):
        installed = Path(f"installed-{arch}.txt")
        report = installed.read_text(encoding="utf-8-sig")
        if not report.startswith(version + "\n") or "PASS clean uninstall" not in report or "PASS upgrade" not in report:
            raise SystemExit(f"Missing installation results for {arch}")
        qa.writestr(ZipInfo(installed.name), installed.read_bytes(), compress_type=ZIP_DEFLATED)
        for model in ("base", "small"):
            path = Path(f"{arch}-{model}")
            if (path / "commit.txt").read_text(encoding="utf-8-sig").strip() != version:
                raise SystemExit("Wrong report revision")
            files = sorted(path.glob("*.txt"))
            expected = {"commit", "functional-media-verification", "functional-ui-editor",
                        "functional-editing-workflow", "motion-motion", "motion-ui-editor", "studio-check-studio"}
            expected.update(f"chart-{mode}-test" for mode in ("gdi", "gdi-hevc", "gdi-source-60", "gdi-source-hevc", "gdi-source-half-60",
                                                            "wgc", "window", "window-1080-60", "window-1080-source-60", "window-1080-source-half-60", "window-4k-source-half-60"))
            if model == "base":
                expected.add("journey-test")
            if {file.stem for file in files} != expected:
                raise SystemExit(f"Incomplete reports for {path}")
            checks = {"functional-ui-editor": ["PASS recorder gear and menu", "PASS direct canvas wheel",
                                               "PASS free placement", "100000 snap edges", "4096x end", "PASS WPF workflow",
                                               "PASS first and last single-frame cuts", "PASS zoom across cuts as one bar",
                                               "PASS recorder center retained over 30 source changes"],
                      "functional-editing-workflow": ["PASS single-take placement", "linked and detached sound",
                                                      "VFR and fixed-rate video match every PCM sample", "two-frame export"]}
            if model == "base":
                checks["journey-test"] = ["PASS direct settings", "PASS real desktop mouse", "drag to reframe from overview",
                                          "horizontal wheel", "Ctrl stretch, trim", "snap off and on", "tail extension and undo",
                                          "cross-cut zoom drag", "reopen and export"]
            for name, markers in checks.items():
                text = (path / (name + ".txt")).read_text(encoding="utf-8-sig")
                for marker in markers:
                    if marker not in text:
                        raise SystemExit(f"Missing {marker} in {path}/{name}")
            for item in files:
                qa.writestr(ZipInfo(item.as_posix()), item.read_bytes(), compress_type=ZIP_DEFLATED)
PYTHON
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
