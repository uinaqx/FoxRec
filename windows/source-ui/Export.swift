extension Transport {var tree:Node{transportControls.node}}
extension ActiveBar {var finish:Node{stopButton.node}}
extension EditorInspectorTabBar {
    static func snapshot(_ tab:InspectorTab)->Node {
        Self(selection: tab, isCropping:false,cameraAvailable:true,audioAvailable:true,cursorAvailable:true).body.node
    }
}
extension RecorderSetupSurface {
    static func snapshot(_ source:CaptureSource,_ mask:Int)->Node{
        let model=AppModel()
        model.selectedCaptureSource=source
        model.configuration.recordsSystemAudio=mask & 1 != 0
        model.configuration.recordsMicrophone=mask & 2 != 0
        model.configuration.recordsCamera=mask & 4 != 0
        return Self(model:model).body.node
    }
}
extension EditorSegmentedControl {
    static func tree(_ choices:[Option],_ current:Option,_ title:@escaping(Option)->String,_ icon:@escaping(Option)->String?)->Node {
        Self(options:choices,title:title,icon:icon,selection:current).body.node
    }
}
struct Material:Encodable {let name:String;let label:String;var background:String?;var stroke:String?;var dot:String?;var fraction:Double?}
extension PaletteSource {
    static func describe(_ preset:BackgroundPatternPreset)->Material{
        let p=patternPalette(for:preset)
        return Material(name:String(describing:preset),label:preset.rawValue,background:p.background.hex,stroke:p.stroke?.hex,dot:p.dot?.hex,
                        fraction:patternTileSize(preset:preset,canvasRect:CGRect(x:0,y:0,width:1000,height:1000),scale:1)/1000)
    }
}
struct ViewBundle:Encodable {
    var frameNav:[String:Node]=[:], materialNav:[String:Node]=[:]
    var patterns=BackgroundPatternPreset.allCases.map(PaletteSource.describe)
    var dynamic=DynamicBackgroundPreset.allCases.map{Material(name:String(describing:$0),label:$0.displayName)}

    var workspace:Node=Workspace().workspace.node
    var setup:[String:[Node]]=[:]; var modes:[String]=[]
    var inspector:[String:Node]=[:]; var tabs:[String]=[]
    var transport:[Node]=[]; var stop:Node=ActiveBar().finish
    var icons:[String:Node]=[:]; var frameTabs:[String]=[]
}
var bundle=ViewBundle()
for mode in CaptureSource.allCases where mode != .device {
    let name=String(describing:mode)
    bundle.modes.append(name); bundle.setup[name]=(0..<8).map{RecorderSetupSurface.snapshot(mode,$0)}
}
for tab in InspectorTab.allCases {
    bundle.tabs.append(tab.id); bundle.inspector[tab.id]=EditorInspectorTabBar.snapshot(tab)
}
for t in FrameInspectorTab.allCases { bundle.frameNav[t.id]=EditorSegmentedControl.tree(FrameInspectorTab.allCases,t,{$0.localizedLabel},{$0.icon}) }
for t in BackgroundPanelTab.allCases { bundle.materialNav[t.id]=EditorSegmentedControl.tree(BackgroundPanelTab.allCases,t,{$0.localizedLabel},{$0.icon}) }
bundle.frameTabs=FrameInspectorTab.allCases.map(\.id)
for playing in [false,true] {
    let playback=Playback(); playback.isPlaying=playing
    bundle.transport.append(Transport(playbackController:playback).tree)
}
let symbols:[AppLineIcon.Kind] = [
    .settings,.sliders,.record,.shield,.info,.appearance,.sun,.moon,.globe,
    .shapeCircle,.shapeRounded,.shapeWide,
    .bell,.speaker,.box,.download,.sparkle,.display,.window,.microphone,
    .cursor,.camera,.folder,.check,.checkCircle,.warning,.refresh,
    .code,.feedback,.cup,.external,.chevron,.person,.close,.arrowLeft,
    .scene,.opening,.zoom,.cursorMotion,.undo,.redo,.plus,.trash,.pencil,
    .share,.chevronDown,.layers,
    .play,.pause,.stop,.previousFrame,.nextFrame,.scissors,.minus,
    .waveform,.eye,.eyeOff,.fit,.grid,.crop,.layout,.film,
    .magnet,.clock,.cube,.link,.photoAdd,.paste,.expand,.aspect,.target,.move,
    .pin,.speed,.drop,.halfCircle,.bookmark,.swap,.speakerOff,.cameraOff,
    .search,.noSymbol,.chevronLeft,.chevronUp,.noFrame,.portrait,.arrowRight,
    .arrowUpLeft,.arrowDownRight,.deleteLeft,.deleteRight,.list,.presets
]
for kind in symbols { bundle.icons[String(describing:kind)]=AppLineIcon(kind:kind).node }
let json=try JSONEncoder().encode(bundle)
FileHandle.standardOutput.write(json)
