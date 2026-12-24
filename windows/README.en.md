# FoxRec for Windows

Record a screen, window, region or camera. Edit the original take, captions, narration and camera movements together. This Windows edition is based on [DogSC 0.3.1](https://github.com/laogou717/dogsc/tree/532241918aa390b93f94ccc7608ec8f4ce234999).

[Download the latest stable release](https://github.com/uinaqx/FoxRec/releases/latest) · [中文手册](README.md) · [Report a problem](https://github.com/uinaqx/FoxRec/issues/new?template=01-windows.yml)

This guide describes the 0.5.0 release candidate. Downloads point to the latest published build.

## Choose a download

| Windows 11 PC | Recommended installer | Portable package |
| --- | --- | --- |
| Intel or AMD | [x64 setup](https://github.com/uinaqx/FoxRec/releases/latest/download/FoxRec-Windows-x64-compact-Setup.exe) | [x64 ZIP](https://github.com/uinaqx/FoxRec/releases/latest/download/FoxRec-Windows-x64-compact.zip) |
| Windows on Arm | [ARM64 setup](https://github.com/uinaqx/FoxRec/releases/latest/download/FoxRec-Windows-arm64-compact-Setup.exe) | [ARM64 ZIP](https://github.com/uinaqx/FoxRec/releases/latest/download/FoxRec-Windows-arm64-compact.zip) |

Setup installs for your Windows account. For a portable installation, extract the entire ZIP, keep the adjacent Demo folder and run `FoxRec.exe` inside `FoxRec-win-x64` or `FoxRec-win-arm64`. Extract an upgrade into a new folder. The ARM64 application, capture engine and media tools run natively. Its small setup launcher uses [Windows 11 x64 emulation](https://learn.microsoft.com/en-us/windows/arm/apps-on-arm-x86-emulation). Choose the ARM64 ZIP for a native launch path throughout.

Compact packages include Whisper Base. The larger ZIPs without `-compact` include Whisper Small. Both variants bundle the .NET runtime, media tools, on-device speech recognition and narration. HTML motion rendering uses Edge or Chrome. Windows N editions need the system media components.

These builds are unsigned. Download from this repository and compare the SHA-256 of your file with `SHA256SUMS.txt` from the same release. For example, in PowerShell run `Get-FileHash -Algorithm SHA256 .\FoxRec-Windows-x64-compact-Setup.exe`.

Open **Settings → About FoxRec** for a manual release check. Automatic checks are off by default. If enabled, FoxRec checks GitHub when you launch the app, at most once every 24 hours, and lists a newer stable version for your architecture in the tray menu. Open the release details to download the compact installer in your browser. **Verify installer** compares the local file size and SHA-256 with GitHub's published values. This check does not authenticate the publisher. Save your work and quit before running the installer yourself.

## Try the editor

1. Choose **… → Practice moving and zooming** on the recording bar. This opens a new project with just one clip. Switch the interface language from **…** if needed.
2. Point at something in the preview and scroll up. A zoom appears on its own track. Drag the picture to reframe and drag the ends of the zoom to change its duration.
3. Drag the middle of the video to the right to leave a gap. Double-click the gap to close it. Press Space to play, `S` to split, `F` to freeze and `Ctrl+Z` to undo.
4. Press `Ctrl+E` and export H.264 at 1080p and 30 FPS. To export just part of a take, press `I` and `O` at the range boundaries first.

Choose **… → Try a sample project** to work with subtitles, a custom opening and 3D effects. The first two shots show graphics. The main recording appears in the third and fourth shots. Both practice options leave the bundled example intact.

## Record a take

Click the gear or press `Ctrl+,` to open Settings. Press Esc or close the window to return to the same recording bar. The **…** menu stays open while you change frame rate, countdown or motion mode. Scroll inside it on smaller screens.

Click or scroll over the source name to switch modes. Enable the microphone, system audio and camera separately. System audio normally includes all applications on the selected output device. For a window or mirroring session, choose **Selected app audio only** in recording settings to limit sound to the owner process and its children. Several windows or tabs may belong to those processes. If capture fails, FoxRec keeps the restriction. For a phone or tablet, select a mirroring window already open on the PC or choose a USB video capture device.

When recording a region, enter pixel dimensions, lock the aspect ratio or drag any of the eight handles. The output uses even dimensions. Enter confirms, Space starts recording and Esc cancels. Display and region capture can temporarily hide desktop icons and taskbars across all displays.

### Check a 60 FPS recording

New profiles start at 60 FPS. An upgrade keeps your previous frame rate. Choose **Source timing** on the recording bar or in settings. On the supported Windows Graphics Capture and NV12 path, FoxRec uses presentation timestamps, extends identical pictures and writes a recovery sample approximately every 200 ms during a hold. In compatibility mode the same switch is called **Merge still frames**. GDI uses desktop sampling times for H.264 and HEVC. **Fixed sampling** repeats the last picture when there is no new image. Camera-only mode and older system encoders use their own clocks.

For a lighter 4K recording, turn on **Half-size recording** on the recording bar. A 3840 × 2160 selection becomes 1920 × 1080. The full area is preserved, with each dimension halved and rounded down to an even number. Fine print can lose detail permanently. The camera track keeps its own resolution.

Standard recording can use the GPU at original size and exact half size. FoxRec checks color accuracy against the CPU, then times copying, scaling, conversion and readback at the requested size. It uses the GPU when it is faster with room left for encoding. If it slows down repeatedly, the recorder switches to CPU conversion.

Click the timer to compare samples, source updates and submissions. A static slide can produce about five recovery pictures a second while sampling at 60. Press `Ctrl+P` and search for **Recording details** to review per-second changes and jump to a problem interval still present in the main track. Missed deadlines and queue drops are separate. The app cannot recover pictures the source or desktop compositor never delivered. For persistent warnings, try a smaller region or 30 FPS.

Choose **Recording details → Inspect decoded frames** for the original, or press `Ctrl+P` and search for **Inspect frames in a video file** to check a finished MP4 or MOV. FoxRec decodes the first video track locally. It reports adjacent repeats, changes per second, frame intervals and the six longest holds. Click a highlighted time in a source report to revisit the main track. Press Esc to cancel.

Only identical adjacent decoded pictures count as repeats. Static desktops, freeze frames, variable timing and minor changes from lossy compression all affect the results. Compare the scene and the capture counters before attributing a hold to a missed frame. Copied reports omit names and paths.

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

New takes and imported DogSC projects default to **Screen placement → Smooth frame and camera cuts**. During playback and export, the frame settles in 240 ms and the camera takes up to 360 ms. Pausing shows the current clip’s own settings. Turn the option off for a hard cut.

**Camera → Appearance → Edge docking** measures the inset height against the shorter edge of the canvas and reserves space for the border. Older projects keep their width-based sizing and center positioning. **Zoom link** adjusts the inset as the screen zooms in. At a screen zoom of 1.565× or higher, the default for new recordings is 70% of the inset size. Choose 1× to hold its size.

**Fit** matches playback resolution to the actual viewport and DPI, then restores full detail on pause. Fast uses 360p and HD uses 720p. Narrow windows move quality choices into a menu. Use editing settings to choose Auto, 30 or 60 FPS for preview. Windows with at least four logical processors can preview high-rate sources at 60 FPS in Auto. Actual throughput depends on the device and the edit.

- Switching applications pauses preview and releases the full-size preview buffers. Return and press Space to continue. For a second monitor, turn off **Pause preview when switching apps** in **Editing & export**. Minimizing still pauses preview. Recording and export continue.
- Press `Ctrl+P` to find commands in English or Chinese, search captions or markers, or enter a time such as `1:23`, `+5` or `-2`.
- Mark a range with `I` and `O` and press `Ctrl+L` to review it repeatedly. Without a marked range, the selected main clip or clips will loop. Press again to stop.
- Use `Ctrl+Shift+F` to inspect submissions, WPF rendering callbacks, unconfirmed frames, skips and holds. A callback does not confirm a physical display refresh. `Ctrl+Shift+C` copies the composed frame.
- Step with the arrow keys. For eligible 30/60 FPS sources, FoxRec reads ahead in the current direction up to the clip boundary. A separate camera track continues to use its own sync map.

### Fine control

**Frame detail.** `Shift+Z` switches between frame ticks and fit. Zoom up to 4096×. Scroll over the timeline to zoom at the pointer. When there are more tracks than fit vertically, scroll to browse the tracks and hold Ctrl to zoom. Point at a track name to hide the row. Use the eye above the track names to bring it back.

**Speed.** Hold Ctrl before dragging a main clip's right edge to change its duration without trimming the source. The speed menu offers 0.25–100× and applies to the selected video or audio clip.

**Separate recorded sound.** Right-click a main clip and choose **Detach audio** to edit the system and microphone tracks separately. Moving the picture leaves the detached tracks in place. **Reattach to video** restores the original sync while keeping trims, volume and fades. Edits follow any cuts and speed changes to the source.

**Move a clip.** Drag the middle of a clip to position it, even on a single-take timeline. Shift-click to select adjacent clips and move them together. When clips collide, later material moves right into available space. Right-click **Move to time** to type seconds or a timecode. `Alt+Left/Right` nudges by a frame. Snapping on the main track reaches up to four display units or 80 ms, whichever is smaller. Hold Ctrl after starting a drag to bypass it.

**Move along the timeline.** Middle-drag, Shift-scroll or use a horizontal wheel to pan past the last frame. You can also scroll sideways on a compatible trackpad or pan with two fingers on a touchscreen. Holding a clip near an edge scrolls automatically. `Ctrl+0` fits the full edit. Browsing beyond the end leaves export duration unchanged. Drop footage or choose **Extend to playhead** to add time. Empty time is black and silent until you place media on it. Double-click a gap to close it. Closing a gap also removes the corresponding interval on other tracks. `Ctrl+Z` restores it.

**Zoom without cutting.** Scroll up over the preview or press `Z` to zoom at the center. No selection or cut is required. The new zoom spans up to 2.5 seconds and is already visible at the playhead. Keep scrolling to change its strength, then drag the picture to reframe. A wheel burst takes one undo step. Scroll back to 1× to remove a zoom created this way. If you are over a selected sticker, caption or overlay, the wheel resizes that object. Move outside it or use `Z` to zoom the screen.

**Quick adjustments** offers 1.25×, 1.5×, 2× and 3× zoom, with durations of 1, 2.5 or 5 seconds. When a nearby cut or zoom limits the duration, the panel shows the available time. You can drag the ends of the zoom to fine-tune it. When you return to the overview, drag the picture during the zoom to reframe it again.

Drag the middle of a wheel-created zoom across a cut. It stays in one piece across consecutive cuts of the same recording at the same speed. Moving it to another clip keeps its duration in output seconds where possible. A shorter space trims the zoom. Dropping on a gap or another zoom leaves it in place. Alt-click the zoom to cut it separately.

To isolate the first frame of a recording, press Home, Right, then `S`. Use End, Left, then `S` for the last frame. Frame steps account for clip speed.

Switch between **Frames** for thumbnails with a compact waveform and **Waveform** for a larger view. Right-click the switch and select **Include audio lanes in primary waveform** to see voiceovers and effects alongside each clip’s audio. FoxRec enlarges quiet waveforms for visibility without changing playback or export levels.

- Search for **Camera sync lane** or **Microphone sync lane** with `Ctrl+P` on a clip with the corresponding independent track. Double-click to add a point. Drag horizontally to set time and vertically to set offset. Up and Down adjust by 5 ms, or 50 ms while holding Shift. Positive offsets advance the track. Enter previews the adjustment and returns to the point.
- The camera layout menu includes left and right splits and custom presets. Linked camera and screen motion clips can move, trim and split together. A camera-only take can turn into an inset when you add a video overlay.
- At a video overlay, find **Zoom overlay video** to adjust its focus separately. The focus tracks can be folded together. Hold Alt while dragging to bypass edge, center and spacing guides.
- The Frame inspector includes inner and outer corners, device bezel, toolbar, window title and browser address. Browse Windows wallpapers by album in Background.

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
- Use `B` for the blade, `A` or `V` for selection, `K` for a layer keyframe and `M` for a marker. Jump between markers with `[` and `]`. Use `F11` to review full screen and `Ctrl+Shift+E` to save the current frame.
- For chapter delivery, name the markers and choose the chapter option in video or audio export. Each chapter gets its own file. A manifest and optional time-shifted SRT captions accompany them.
- For offline speech editing, use the captions panel or open the assistant with `Ctrl+K`. External assistants and MCP are optional. Review the proposed edits before applying them. Saving conversations is opt-in. When enabled, local MCP clients running as you can read the current timeline, caption text and project media IDs, types, durations and dimensions. Use `project_summary` to get the revision, then `timeline_get` or `subtitles_get` for pages. File paths and media contents stay out of these responses. **Share recorded pointer positions** is a separate opt-in switch. It resets when you disconnect. Clients can propose subtitle styles and full caption sequences, packaged motion graphics and layered sound effects. Expand the details before accepting a complete caption replacement.
- Press `F1` for the guided tour and `Ctrl+/` for shortcuts. Search by English or Chinese action name, Windows shortcut or Mac gesture such as `⌥⌘I`.

### Choose an MP4

| Goal | How |
| --- | --- |
| A finished video for a constant-rate editor | Press `Ctrl+E`, choose video and keep **Constant FPS**. |
| An edited video with fewer duplicate pictures | Choose **Merge identical frames**. The editor composites at 30 or 60 FPS, compares every byte of adjacent encoder inputs and holds identical images for their full duration. It checks every output packet and retries in software if hardware changes the timing. Players may report a lower average frame rate for this variable-rate MP4. |
| A fast copy of an entire source | Find **Quick original MP4** with `Ctrl+P`. The video stream is copied without re-encoding. System sound and microphone are optional and off by default. |

**An original copy can reveal private material.** It includes removed footage and unmasked content. Independent camera, cursor, captions, masks and other effects are omitted. Use `Ctrl+E` for edited videos you plan to share.

### Review media requests

- For a snapshot, click **Preview** to see the requested frame locally. **Share once** releases that PNG to the requesting client. Source views bypass cropping, blur and privacy masks. Check the preview before sharing.
- Approve speech, waveform analysis or M4A export separately. Speech timing is estimated when character onsets are unavailable. Review retimed captions and cuts against the audio before applying.
- Select local files yourself. Verify the source and license before importing online media. Only run HTML from a source you trust. Scripts run in an offline browser frame.
- Approved PNG, motion preview and audio files use temporary paths that may include your Windows user name. Choose **Clear shared result** to revoke access. Editing the project, disconnecting or starting another request also expires the previous result. Copies already made by the client are beyond the editor’s control.

## Keep your work safe

The DogSC importer reads media bin entries, per-clip crops, muted tracks, gain overrides, source-specific camera and frame settings, and linked or detached sound. Relinked parts become editable Windows audio clips. Listen across trims and speed changes after conversion.

Recordings default to **Videos → FoxRec**. Copy the whole project directory when moving it. The manifest, audio tracks, camera file, pointer data, assets and Sources folder belong together. Saved versions reuse the same media. To import a macOS project, copy the complete `.dogscproject` directory and select its `project.json`. Review `import-notes.txt` for missing media or unsupported paths. Only authorize rendering of HTML you trust.

After an interruption, keep the originals. Open **Recent projects → Recover** to look for recordings with a readable video and a missing project manifest. A damaged project with earlier versions can be recovered as a separate copy. A recording interrupted before a readable video was written may be unrecoverable.

Closing the recorded window ends the take and saves the recording. Minimizing the window alone does not trigger the controller’s automatic stop.

For compatibility recordings, **Recording details** shows how often FoxRec repeated a desktop copy at a possible repaint boundary and how often the samples changed during that retry. A changed sample can also reflect normal motion.

Local preferences, recent paths and the prompter draft are under `%LOCALAPPDATA%\FoxRec`. Clearing recent history keeps project files. Before sharing diagnostics, remove personal information. **Recording details → Copy diagnostics** copies technical counters without paths or device names.

The release includes a [QA archive](https://github.com/uinaqx/FoxRec/releases/latest/download/FoxRec-QA.zip) with English test reports and interface screenshots. Hardware encoders, camera drivers, Bluetooth devices and mixed-DPI desktops vary. For dependency licenses, see [third-party notices](notices/THIRD-PARTY.md).
