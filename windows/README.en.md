# FoxRec for Windows

Record a screen, window, region or camera. Edit the original take, captions, narration and camera movements together. This Windows edition is based on [DogSC 0.3.1](https://github.com/laogou717/dogsc/tree/532241918aa390b93f94ccc7608ec8f4ce234999).

[Download 0.4.0](https://github.com/uinaqx/FoxRec/releases/tag/windows-0.4.0) · [中文手册](README.md) · [Report a problem](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

## Choose a download

| Windows 11 PC | Recommended installer | Portable package |
| --- | --- | --- |
| Intel or AMD | [x64 setup](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact-Setup.exe) | [x64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-x64-compact.zip) |
| Windows on Arm | [ARM64 setup](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact-Setup.exe) | [ARM64 ZIP](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-Windows-arm64-compact.zip) |

Setup installs for your Windows account. For a portable installation, extract the entire ZIP, keep the adjacent Demo folder and run `FoxRec.exe` inside `FoxRec-win-x64` or `FoxRec-win-arm64`. Extract an upgrade into a new folder. The ARM64 application, capture engine and media tools run natively. Its small setup launcher uses [Windows 11 x64 emulation](https://learn.microsoft.com/en-us/windows/arm/apps-on-arm-x86-emulation). Choose the ARM64 ZIP for a native launch path throughout.

Compact packages include Whisper Base. The larger ZIPs without `-compact` include Whisper Small. Both variants bundle the .NET runtime, media tools, on-device speech recognition and narration. HTML motion rendering uses Edge or Chrome. Windows N editions need the system media components.

These builds are unsigned. Download from this repository and compare the SHA-256 of your file with `SHA256SUMS.txt` from the same release. For example, in PowerShell run `Get-FileHash -Algorithm SHA256 .\FoxRec-Windows-x64-compact-Setup.exe`.

## Try the editor

1. Open **… → Try a sample project** on the recording bar. FoxRec creates a copy you can edit. Switch the interface language from **…** if needed.
2. Press Space to play. Drag the playhead and use `S` to split, `F` to freeze and `Ctrl+Z` to undo.
3. Select a clip and adjust its framing, zoom curve or color. Use **Show original** to compare colors without losing your settings. Select a video or image overlay to change its own appearance.
4. Press `Ctrl+E` and export H.264 at 1080p and 30 FPS. To export just part of a take, press `I` and `O` at the range boundaries first.

## Record a take

Click or scroll over the source name to switch modes. Enable the microphone, system audio and camera separately. System audio captures the selected output device, which can include other applications even during a window recording. To record a phone or tablet, select a mirroring window already open on the PC or choose a USB video capture device.

Wait for the recording timer to start before speaking. FoxRec gives slow input devices time to deliver audio and starts the shared clock at the first complete picture. With new recordings, **Recording details** shows the wait for the first audio packet and the silence inserted at the beginning of each track. An output device that starts playing later can produce legitimate leading silence.

If your microphone disconnects, FoxRec retries the same device and shows a message on the recording bar. A separate alert near the pointer appears only when Windows permits capture exclusion. A gap may remain. Save the take and check the device and permissions if the recording bar reports that microphone recording has stopped.

Use **…** to set the frame rate, countdown and automatic or manual zoom. Select the red button and choose the target. Camera-only mode opens Camera studio first. **Try sample video** uses a bundled file and leaves the camera off. **Preview camera** opens the selected device and shows its actual dimensions. Mirror, smoothing and brightness remain editable after recording.

With **Smooth** above zero, the embedded YuNet model checks a reduced camera image locally. Smoothing protects facial features and skips frames with no detected face. The app keeps temporary positions in memory without writing them to the project or sending them to a service. Fast movement, profile views and obstructions may reduce accuracy. **Brighten** adjusts the entire camera frame.

New picture-in-picture recordings check several camera frames for consistent padding. Select a main clip and use **Camera → Camera source for this take** to turn trimming off or detect bars in an older project. This affects the clips from that take and preserves the original camera file. Use the regular crop tool for camera-only recordings.

If the source picker warns about off-screen areas, move the window onto the visible desktop and refresh the list. Some apps leave those areas black. The storage estimate includes enabled audio tracks and the preferred camera size (1080p for Auto).

The standard path uses Windows Graphics Capture. Compatibility mode uses GDI and software encoding for a display or region and includes anything covering that area. FoxRec never switches from window capture to the entire desktop on its own. Check the result with a short take before an important session.

| While recording | Shortcut or control |
| --- | --- |
| Pause or resume | `Ctrl+Alt+P` |
| Add a marker | `Ctrl+Alt+M` |
| Stop | `Ctrl+Alt+S` |
| Inspect recording rate, meters and disk space | Click the timer |
| Stop after a chosen duration of active recording | Open **More recording actions → Stop after** |

**Prepare script** lets you rehearse before a take. Open the prompter with the pencil icon during recording. **Read here** starts from the text caret. Use the arrow keys or wheel to move through the lines, Home to start over and the row control to choose one, three or five lines. **Follow voice** is optional and requires an enabled microphone. It uses only new audio from the current microphone recording and runs locally. You can switch to manual reading if the speaker departs from the script or the computer is busy.

The completion card appears after the original recording and editable project are saved. Enter opens the editor. Esc keeps the take and returns to the recording bar. The trash button gives you five seconds to undo with `Ctrl+Z` or Esc. For immediate editing, enable **Go straight to editing** in recording settings.

## Preview and trim

Hover over a media card and click the eye icon or choose **Preview on canvas** from its menu. Space toggles playback. The arrow keys move one frame at a time or one second for audio. Home and End jump to either end. Esc returns to the project's original position. The source preview plays the screen video without independent recording tracks. An HTML item can only preview its previously rendered video. Use the button at the upper right to add the media to your project.

Turn on **Skim** above the timeline. While paused, move the pointer along any track to preview a frame without moving the playhead. The small time label follows the pointer. Move away to return to the paused frame. Skimming is off by default.

Use `S` to split, `Q` to trim the left side or `W` to trim the right. These commands use the pointer when skimming and the playhead otherwise. A single selected caption, overlay or effect takes priority. Trimming the main track closes the gap. Alt-click a main clip to cut directly. Hold Ctrl during a drag to bypass snapping. Press Esc to cancel the drag.

Hover over a cut or right-click the main clip to restore a removed section. You can also restore a trimmed beginning or ending. A join button appears when clips share continuous source material and matching settings. Shift-click to select consecutive main clips. `Alt+X` opens export for the entire span between the first and last selected clip, including any clips in between.

Copy a screenshot, then press `Ctrl+V` to paste it as an editable sticker. PNG transparency is preserved. **+ → Paste image** explicitly uses the system clipboard even after copying a timeline clip. When a range is selected, the sticker occupies that range.

Right-click a main clip and select **Insert black at playhead** for a two-second pause. **Insert colour card** accepts a six-digit hex colour and a custom duration. Later clips, captions and audio move with the edit. You can also type `black 2` or `solid 1.5 #134A62` in the local assistant and review the proposal before applying it.

Switch between **Floating bar** with a dotted work area and **Wide bar** under **Settings → Editor**. Neither background appears in the export.

Pause playback and select a mask on the canvas to switch between blur, focus and pixelation or adjust intensity. Select a sticker for its entrance animation and **Background only**. Screen 3D clips offer four tilt presets.

In **Opening**, drag the first row or any right grip to change total duration. Drag the body of a later row to adjust the shared stagger. Use the left and right arrow keys for small changes. Hold Shift for larger steps.

## Build a stereo effect

<img src="guide/foxrec-sound-en.png" width="390" alt="Layer selector, preset gallery, timing, pitch, gain and pan">

In **Media → SFX**, choose one of 17 local presets. Try **Whoosh**, then click **Add layer**, choose **Chime** and set its start to 0.15 seconds. Select either layer in the list to adjust its time, duration, pitch, gain or stereo position. Start times are relative to the mix. Double-click a slider for exact input.

**Preview** plays the combination. **Add at playhead** creates one 48 kHz stereo WAV in the project and places it on the audio track. A mix can contain up to 256 layers within 60 seconds, including a 50 ms tail. To move individual effects on the timeline, add them one at a time.

## Edit and deliver

- Use `Ctrl+Shift+O` to search recent projects and pin favorites. `Ctrl+O` opens a project file. `Ctrl+S` saves it.
- `Ctrl+Alt+L` toggles the sidebar. `Ctrl+Alt+I` imports recordings. `Ctrl+[` returns to project settings.
- Use `B` for the blade, `V` for selection, `K` for a layer keyframe and `M` for a marker. Jump between markers with `[` and `]`. Use `F11` to review full screen and `Ctrl+Shift+E` to save the current frame.
- For chapter delivery, name the markers and choose the chapter option in video or audio export. Each chapter gets its own file. A manifest and optional time-shifted SRT captions accompany them.
- For offline speech editing, use the captions panel or open the assistant with `Ctrl+K`. External assistants and MCP are optional. Review the proposed edits before applying them. Saving conversations is opt-in. When enabled, local MCP clients running as you can read the current timeline, caption text and project media IDs, types, durations and dimensions. Use `project_summary` to get the revision, then `timeline_get` or `subtitles_get` for pages. File paths and media contents stay out of these responses. **Share recorded pointer positions** is a separate opt-in switch. It resets when you disconnect. Clients can propose subtitle styles and full caption sequences, packaged motion graphics and layered sound effects. Expand the details before accepting a complete caption replacement.
- Press `F1` for the guided tour and `Ctrl+/` for shortcuts.

### Review media requests

- For a snapshot, click **Preview** to see the requested frame locally. **Share once** releases that PNG to the requesting client. Source views bypass cropping, blur and privacy masks. Check the preview before sharing.
- Approve speech, waveform analysis or M4A export separately. Speech timing is estimated when character onsets are unavailable. Review retimed captions and cuts against the audio before applying.
- Select local files yourself. Verify the source and license before importing online media. Only run HTML from a source you trust. Scripts run in an offline browser frame.
- Approved PNG, motion preview and audio files use temporary paths that may include your Windows user name. Choose **Clear shared result** to revoke access. Editing the project, disconnecting or starting another request also expires the previous result. Copies already made by the client are beyond the editor’s control.

## Keep your work safe

Recordings default to **Videos → FoxRec**. Copy the whole project directory when moving it. The manifest, audio tracks, camera file, pointer data, assets and Sources folder belong together. Saved versions reuse the same media. To import a macOS project, copy the complete `.dogscproject` directory and select its `project.json`. Review `import-notes.txt` for missing media or unsupported paths. Only authorize rendering of HTML you trust.

After an interruption, keep the originals. Open **Recent projects → Recover** to look for recordings with a readable video and a missing project manifest. A damaged project with earlier versions can be recovered as a separate copy. A recording interrupted before a readable video was written may be unrecoverable.

Closing the recorded window ends the take and saves the recording. Minimizing the window alone does not trigger the controller’s automatic stop.

For compatibility recordings, **Recording details** shows how often FoxRec repeated a desktop copy at a possible repaint boundary and how often the samples changed during that retry. A changed sample can also reflect normal motion.

Local preferences, recent paths and the prompter draft are under `%LOCALAPPDATA%\FoxRec`. Clearing recent history keeps project files. Before sharing diagnostics, remove personal information. **Recording details → Copy diagnostics** copies technical counters without paths or device names.

The release includes a [QA archive](https://github.com/uinaqx/FoxRec/releases/download/windows-0.4.0/FoxRec-QA.zip) with English test reports and interface screenshots. Hardware encoders, camera drivers, Bluetooth devices and mixed-DPI desktops vary. For dependency licenses, see [third-party notices](notices/THIRD-PARTY.md).
