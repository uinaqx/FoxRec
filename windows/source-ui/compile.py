"""Build DogSC's Windows view resources from the original Swift declarations.

The compiler selects declarations by their Swift parser source ranges. Swift then
evaluates their bodies using the drawing and view adapters in this directory.
No Apple SDK, Swift runtime, or Python is required in the published application.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
APP = ROOT / "Sources/DogSCApp"
artifact = HERE / "Views.json"
sources = {}
asts = {}


def declaration(file, kind, name, scope=None):
    path = file if isinstance(file, Path) else APP / (file + ".swift")
    if path not in asts:
        parsed = subprocess.run([frontend, "-dump-parse", str(path)], capture_output=True, check=True)
        asts[path] = parsed.stdout.decode("utf-8") + parsed.stderr.decode("utf-8")
        sources[path] = path.read_text(encoding="utf-8").splitlines()
    pattern = rf'^\s*\({kind}_decl [^\n]*?range=\[[^\n]*?:(\d+):\d+ - line:(\d+):\d+\] (?:unbound )?"{re.escape(name)}"'
    hits = [(int(a), int(b)) for a, b in re.findall(pattern, asts[path], re.M)]
    if scope:
        hits = [(a, b) for a, b in hits if scope[0] <= a and b <= scope[1]]
    if len(hits) != 1:
        raise ValueError(f"{path.name}: expected one {kind} {name}, found {hits}")
    a, b = hits[0]
    return "\n".join(sources[path][a - 1:b]), (a, b)


def member(file, owner, name):
    # The parsed binding carries the complete getter, unlike var_decl which
    # points only to the identifier. Use the declaration's lexical scope.
    _, (lo, hi) = declaration(file, "struct", owner)
    path = APP / (file + ".swift")
    for a, b in re.findall(r'\(pattern_binding_decl [^\n]*?range=\[[^\n]*?:(\d+):\d+ - line:(\d+):\d+\]', asts[path]):
        a, b = int(a), int(b)
        if lo < a <= b < hi and re.search(r'\bvar ' + re.escape(name) + r'\s*:', sources[path][a - 1]):
            return "\n".join(sources[path][a - 1:b])
    raise ValueError(name)


def digest(path):
    return hashlib.sha256(path.read_text(encoding="utf-8").replace("\r\n", "\n").encode()).hexdigest()


def main():
    parts = ['import Foundation', (HERE / "Drawing.swift").read_text(encoding="utf-8"),
             (HERE / "ViewAdapter.swift").read_text(encoding="utf-8")]
    for file, kind, names in [
        (ROOT / "Sources/RecorderCore/CaptureConfiguration.swift", "enum", ["CaptureSource"]),
        ("RecorderSetupSurface", "struct", ["RecorderSetupSurface", "RecorderModeGlyph", "RecorderModeShape", "RecorderInputGlyph"]),
        ("RecorderSurfaceStyle", "struct", ["CaptureViewfinder"]),
        ("RecorderPanelInteraction", "struct", ["RecorderDragGrip"]),
        ("AppLineIcon", "struct", ["AppLineIcon"]),
        ("RecorderViews", "enum", ["InspectorTab", "FrameInspectorTab"]),
        ("EditorWorkspaceSurface", "extension", ["InspectorTab"]),
        ("EditorInspectorTabBar", "struct", ["EditorInspectorTabBar"]),
        ("EditorView", "struct", ["EditorToolbarIconSurface", "EditorToolbarDivider"]),
        ("EditorView", "enum", ["EditorChromeMetrics","EditorInspectorSizing"]),
        ("EditorSymbol", "enum", ["EditorSymbolCatalog"]),
        ("EditorWorkspaceLayout", "struct", ["EditorWorkspaceLayout"]),
        ("EditorInspectorSection", "struct", ["EditorSegmentedControl"]),
        ("EditorDesignTokens", "enum", ["EditorInterfaceHeight","EditorInterfaceRadius"]),
        ("RecorderViews", "enum", ["BackgroundPanelTab"]),
        (ROOT / "Sources/RecorderCore/ProjectModel.swift","enum",["BackgroundPatternPreset","DynamicBackgroundPreset"]),
    ]:
        parts += [declaration(file, kind, n)[0] for n in names]
    parts += ["struct Transport { let playbackController: Playback; let mediaSession = MediaSession()",
              "func stepTransport(byFrames: Int) {}", member("EditorView", "EditorView", "transportControls"),
              declaration("EditorView", "func", "transportTimestamp(_:)")[0], "}"]
    parts.append("struct ActiveBar { let model = AppModel(); "+member("RecorderViews", "RecordingBar", "stopButton")+" }")
    body = member("EditorView", "EditorView", "body").splitlines()
    _, (owner_start, _) = declaration("EditorView", "struct", "EditorView")
    lines = sources[APP / "EditorView.swift"]
    root = lines.index(next(line for line in body if "GeometryReader { window in" in line), owner_start)
    extent = re.findall(r"\(brace_stmt range=\[[^\n]*?:" + str(root + 1) + r":\d+ - line:(\d+):\d+\]", asts[APP / "EditorView.swift"])
    if len(extent) != 1:
        raise ValueError("Cannot find the editor workspace geometry closure")
    parts += ["extension Workspace { var workspace: some View {", "\n".join(lines[root:int(extent[0])]), "}",
              declaration("EditorView", "func", "editorToolbar(layout:)")[0], "}"]
    parts += ["enum PaletteSource {", declaration("SharedFrameRenderer","func","patternTileSize(preset:canvasRect:scale:)")[0],
              declaration("SharedFrameRenderer","func","patternPalette(for:)")[0], "}"]
    parts.append((HERE / "Export.swift").read_text(encoding="utf-8"))
    with tempfile.TemporaryDirectory(prefix="dogsc-source-ui-") as temp:
        tmp = Path(temp)
        source = tmp / "main.swift"
        source.write_text("\n".join(parts), encoding="utf-8")
        exe = tmp / "export.exe"
        # The platform SDK contains Swift's CRT object and its import libraries.
        subprocess.run([frontend, "-emit-object", "-target", "x86_64-unknown-windows-msvc",
                        "-sdk", str(sdk), "-module-name", "DogSCViews", str(source),
                        "-o", str(tmp / "views.obj")], check=True)
        libs = sdk / "usr/lib/swift/windows/x86_64"
        subprocess.run([str(HERE / "link.cmd"), str(tmp / "views.obj"), str(libs), str(exe)], check=True)
        env = os.environ.copy()
        env["PATH"] = str(runtime) + os.pathsep + env["PATH"]
        ui = json.loads(subprocess.check_output([exe], env=env))
    inputs = list(sources) + list(HERE.glob("*.swift")) + [Path(__file__)]
    ui["sources"] = {p.relative_to(ROOT).as_posix(): digest(p) for p in inputs}
    encoded = json.dumps(ui, ensure_ascii=False, indent=1, sort_keys=True, allow_nan=False) + "\n"
    artifact.write_bytes(encoded.encode("utf-8"))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sdk", type=Path)
    parser.add_argument("--runtime", type=Path)
    args = parser.parse_args()
    frontend = shutil.which("swift-frontend") or "swift-frontend"
    install = Path(frontend).resolve().parents[4]
    # Toolchains and Platforms are sibling folders in the official installer.
    sdk = args.sdk or max((install / "Platforms").glob("*/Windows.platform/Developer/SDKs/Windows.sdk"))
    runtime = args.runtime or max((install / "Runtimes").glob("*/usr/bin"))
    main()
