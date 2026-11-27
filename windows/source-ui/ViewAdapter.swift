// The layout vocabulary used by the extracted views. All layout, glyph and
// label closures are evaluated by Swift. Platform actions are bound by ID in WPF.
protocol View { associatedtype Body: View; var body: Body { get }; var node: Node { get } }
extension View { var node: Node { body.node } }
struct Node: Codable, View {
    let kind: String
    var value: String?
    var numbers: [String:Double]?
    var children: [Node]?
    var id: String?
    var label: String?
    init(_ kind:String, value:String? = nil, numbers:[String:Double]? = nil, children:[Node]? = nil) {
        self.kind=kind; self.value=value; self.numbers=numbers; self.children=children
    }
    var body: Node { self }
    var node: Node { self }
    func tagged(_ id:String?,_ label:String?=nil)->Self { var n=self; n.id=id ?? self.id; n.label=label ?? self.label; return n }
}
@resultBuilder enum Builder {
    static func buildBlock(_ parts: [Node]...) -> [Node] {parts.flatMap{$0}}
    static func buildExpression(_ part: some View) -> [Node] {[part.node]}
    static func buildOptional(_ part: [Node]?) -> [Node] {part ?? []}
    static func buildEither(first: [Node]) -> [Node] {first}
    static func buildEither(second: [Node]) -> [Node] {second}
}
func HStack(spacing:Double,@Builder content:()->[Node])->Node {Node("row",numbers:["gap":spacing],children:content())}
func VStack(spacing:Double,@Builder content:()->[Node])->Node {Node("column",numbers:["gap":spacing],children:content())}
func ZStack(@Builder content:()->[Node])->Node {Node("overlay",children:content())}
func Text(_ s:String)->Node {Node("text",value:s)}
func Image(systemName:String)->Node {Node("symbol",value:systemName)}
func Circle()->Node {Node("circle")}
func Capsule(style:EdgeStyle = .continuous)->Node {Node("capsule")}
func Rectangle()->Node {Node("rectangle")}
func RoundedRectangle(cornerRadius:Double,style:EdgeStyle)->Node {Node("rounded",numbers:["radius":cornerRadius])}
func ForEach<T:Identifiable>(_ items:[T], @Builder content:(T)->[Node])->Node {Node("group",children:items.flatMap(content))}
func ForEach<T:Sequence,ID>(_ items:T,id:KeyPath<T.Element,ID>,@Builder content:(T.Element)->[Node])->Node {Node("group",children:items.flatMap(content))}
enum Tone:String { case stage, panel, rule, ink, muted, faint, well, recording, white, hover, primary, secondary, tertiary, accent, clear, glow }
enum RecorderStyle { static let ink=Tone.ink, muted=Tone.muted, faint=Tone.faint, well=Tone.well, recording=Tone.recording }
enum EditorTheme {static let primaryText=Tone.primary, secondaryText=Tone.secondary, tertiaryText=Tone.tertiary, platinumAccent=Tone.accent, onAccent=Tone.white, accentGlow=Tone.glow}
enum SettingsTheme {static let hover=Tone.hover}
enum Edge:String {case horizontal,leading,trailing,top,bottom}
enum Trait {case isSelected}
extension Array where Element == Trait { static var isSelected: Self { [.isSelected] } }
enum Acc {case ignore,contain}
struct Font {var size:Double; var weight:Weight; enum Weight:String {case regular,medium,semibold,bold}
    static func appUI(size:Double,weight:Weight)->Self{Self(size:size,weight:weight)}
    static func system(size:Double,weight:Weight)->Self{Self(size:size,weight:weight)}
    func monospacedDigit()->Self{self}
}
enum Motion {case opacity,settingsLabel, tick, replace; static func move(edge:Edge)->Self{.tick}
    func combined(with:Self)->Self{self}; static func asymmetric(insertion:Self,removal:Self)->Self{.tick}
    static func easeOut(duration:Double)->Self{.tick}; static func symbolEffect(_ m:Self)->Self{m}
}
enum SpringMotion { static let hover=Motion.tick,settle=Motion.tick,snappy=Motion.tick }
enum RecorderMotion {static let settle=Motion.tick,quick=Motion.tick}
enum Tour {case recorder,editor}
enum Highlight {case rounded(Double),recorderInputs}
extension View {
    func frame(width:Double?=nil,height:Double?=nil,minWidth:Double?=nil,maxWidth:Double?=nil,minHeight:Double?=nil)->Node {
        let dims=["width":width,"height":height,"minWidth":minWidth,"maxWidth":maxWidth,"minHeight":minHeight].compactMapValues{$0}.filter{$0.value.isFinite}
        var layout=dims; if maxWidth == .infinity {layout["expand"]=1}; return Node("frame",numbers:layout,children:[node])
    }
    func padding(_ edge:Edge,_ n:Double)->Node{Node("inset",value:edge.rawValue,numbers:["amount":n],children:[node])}
    func padding(_ n:Double)->Node{Node("inset",value:"all",numbers:["amount":n],children:[node])}
    func foregroundStyle(_ style:Tone)->Node{Node("ink",value:style.rawValue,children:[node])}
    func fill(_ style:Tone)->Node{Node("fill",value:style.rawValue,children:[node])}
    func background(_ style:Tone,in shape:Node)->Node{Node("overlay",children:[shape.fill(style),node])}
    func background(@Builder _ content:()->[Node])->Node{Node("overlay",children:content()+[node])}
    func overlay(@Builder _ content:()->[Node])->Node{Node("overlay",children:[node]+content())}
    func font(_ f:Font)->Node{Node("font",value:f.weight.rawValue,numbers:["size":f.size],children:[node])}
    func opacity(_ v:Double)->Node{Node("opacity",numbers:["amount":v],children:[node])}
    func accessibilityLabel(_ s:String)->Node {node.tagged(nil,s)}
    func accessibilityIdentifier(_ s:String)->Node{node.tagged(s)}
    func help(_ s:String)->Node{node}
    func modifier<T>(_ v:T)->Node{node}
    func clipShape(_ s:Node)->Node{node}; func contentShape(_ s:Node)->Node{node}
    func accessibilityElement(children:Acc)->Node{node}; func accessibilityAddTraits(_ t:[Trait])->Node{node}
    func accessibilityHidden(_ hide:Bool)->Node{node}
    func firstUseTourTarget(_ s:String,in t:Tour,highlight:Highlight)->Node{node}
    func firstUseTour(_ t:Tour,enabled:Bool)->Node{node}
    func transition(_ t:Motion)->Node{node}; func contentTransition(_ t:Motion)->Node{node}
    func animation<T>(_ m:Motion,value:T)->Node{node}; func fixedSize()->Node{node}
    func matchedGeometryEffect(id:String,in namespace:Int)->Node{node}
    func id<T>(_ key:T)->Node{node}; func scaleEffect(_ s:Double)->Node{node}
    func shadow(color:Tone,radius:Double)->Node{node}; func disabled(_ d:Bool)->Node{node}
    func onHover(_ f:(Bool)->Void)->Node{node}; func lineLimit(_ n:Int)->Node{node}
    func buttonStyle(_ s:EditorToolbarPressButtonStyle)->Node{node}
}
@propertyWrapper final class State<T> {var wrappedValue:T; init(wrappedValue:T){self.wrappedValue=wrappedValue}}
@propertyWrapper final class Binding<T> {var wrappedValue:T; init(wrappedValue:T){self.wrappedValue=wrappedValue}}
@propertyWrapper struct ObservedObject<T>{var wrappedValue:T}
@propertyWrapper struct Namespace{var wrappedValue=0}
@propertyWrapper final class AppStorage<T>{var wrappedValue:T; init(wrappedValue:T,_ key:String){self.wrappedValue=wrappedValue}}
func appLocalized(_ s:String)->String{s}
func withAnimation(_ m:Motion,_ action:()->Void){action()}
final class AppModel {
    var selectedCaptureSource:CaptureSource?
    let configuration=Configuration(); let microphoneInputLevel=0
    let phase=Phase.setup; let showsRequiredPermissionGate=false
    enum Phase {case setup}
    class Configuration {var recordsMicrophone=false,recordsCamera=false,recordsSystemAudio=true}
    func selectCaptureSource(_ source:CaptureSource){}
    func stopRecording(){}
}
enum RecorderCaptureSourceAccessibilityID {static func value(for s:CaptureSource)->String{"recorder.start"}}
enum RecorderAccessibilityID {static let recordingStop="recorder.stop"}
class RecorderPopoverPresenter {static let shared=RecorderPopoverPresenter();func dismiss(){}}
func RecorderNativeActionButton(accessibilityLabel:String,accessibilityIdentifier:String,isEnabled:Bool,width:Double,height:Double,
    cornerRadius:Double,highlightOpacity:Double,action:()->Void,@Builder content:()->[Node])->Node {
    Node("button",numbers:["width":width,"height":height,"radius":cornerRadius],children:content()).tagged(accessibilityIdentifier,accessibilityLabel)
}
func RecorderPopoverButton(id:String,title:String,width:Double,height:Double,panelWidth:Double?=nil,
    @Builder _ content:()->[Node],panel:()->Node)->Node {
    Node("button",numbers:["width":width,"height":height,"panelWidth":panelWidth ?? 0],children:content()).tagged(id,title)
}
enum InputKind {case microphone,camera,systemAudio}
func RecorderInputPopover(model:AppModel,kind:InputKind)->Node{Node("input")}
func RecorderSavePopover(model:AppModel)->Node{Node("preferences")}
func RecorderMicrophoneGlyph(meter:Int,enabled:Bool)->Node{RecorderInputGlyph(on:"mic.fill",off:"mic.slash.fill",enabled:enabled).node}
func RecorderModeWheelInput(label:String,onStep:(Int)->Void)->Node{Node("wheel").tagged("recorder.source",label)}
func AppChoiceButton(isSelected:Bool,action:()->Void,@Builder label:()->[Node])->Node{Node("button",children:label())}
func Button(action:()->Void,@Builder label:()->[Node])->Node{Node("button",children:label())}
struct AppChoiceIconFeedback{};struct AppChoiceContentFeedback{}
struct EditorToolbarPressButtonStyle {var showsHover=true}
class Playback {var isPlaying=false; var canPlay=true; func togglePlayback(){}}
struct MediaSession {var outputDuration:Double=0}
func NativePlaybackTimeView(playbackController:Playback)->Node{Node("currentTime")}

enum Align {case leading,top,center}
extension EditorTheme {
    static let stage=Tone.stage,panelSurface=Tone.panel,hairline=Tone.rule,chromeBar=Tone.panel,selectionWash=Tone.well
}

extension View {
    func frame(maxWidth:Double,alignment:Align)->Node{Node("limit",numbers:["maxWidth":maxWidth],children:[node])}
    func frame(width:Double,height:Double,alignment:Align)->Node{node}
    func fixedSize(horizontal:Bool,vertical:Bool)->Node{node}
    func background(_ style:Tone)->Node{Node("surface",value:style.rawValue,children:[node])}
    func buttonStyle(_ style:EditorPrimaryPillButtonStyle)->Node{Node("primaryPill",children:[node])}
}
func Group(@Builder _ content:()->[Node])->Node {Node("group",children:content())}
func Spacer(minLength:Double)->Node {Node("spacer",numbers:["min":minLength])}
func EditorWindowChromeInteraction()->Node{Node("empty")}
func EditorAppearanceToggleButton()->Node{Node("slot",value:"appearance")}
func EditorSymbol(_ name:String,size:Double)->Node{Image(systemName:name)}
struct EditorPrimaryPillButtonStyle {}
struct GeometryProxy {let size=CGSize(width:1180,height:775)}
func GeometryReader(@Builder _ content:(GeometryProxy)->[Node])->Node{Node("flex",children:content(GeometryProxy()))}
class EditorSettingsShim {func show(){}}
enum AppSettingsWindowController {static let shared=EditorSettingsShim()}
struct UndoState {let canUndo=true,canRedo=true;func undo(){};func redo(){}}
struct Actions {func deleteProject(){}}
enum Scope {case fullProject}
struct Workspace {
    let workspaceScreenSize:CGSize?=nil, preferredTimelineHeight:CGFloat?=nil
    let undoManager:UndoState?=UndoState(), hostActions=Actions()
    let isCropping=false,isSavingStylePreset=false,isEditingTitle=false
    var projectMenu:Node{Node("slot",value:"projects")}
    var titleEditor:Node{Node("slot",value:"title")}
    var persistenceIndicator:Node{Node("slot",value:"saved")}
    func stylePresetControl(compact:Bool)->Node{Node("slot",value:"presets")}
    func presentExport(scope:Scope){}
    func editorStage(size:CGSize,layout:EditorWorkspaceLayout)->Node{Node("slot",value:"stage")}
    func editorInspectorColumn(layout:EditorWorkspaceLayout)->Node{Node("slot",value:"inspector",numbers:["width":EditorInspectorSizing.minimumContentWidth])}
    func timeline(panelHeight:CGFloat,layout:EditorWorkspaceLayout)->Node{Node("slot",value:"timeline",numbers:["height":panelHeight])}
}

struct NSColor {
    var red,green,blue,alpha: CGFloat
    init(red:CGFloat,green:CGFloat,blue:CGFloat,alpha:CGFloat){self.red=red;self.green=green;self.blue=blue;self.alpha=alpha}
    init(white:CGFloat,alpha:CGFloat){self.init(red:white,green:white,blue:white,alpha:alpha)}
    var hex:String { String(format:"#%02X%02X%02X%02X",Int((alpha*255).rounded()),Int((red*255).rounded()),Int((green*255).rounded()),Int((blue*255).rounded())) }
}
struct Palette {var ink = Tone.white}
struct EnvironmentValues {var consolePalette:Palette?=Palette();var editorInsideTile=false}
@propertyWrapper struct Environment<T>{var wrappedValue:T;init(_ path:KeyPath<EnvironmentValues,T>){wrappedValue=EnvironmentValues()[keyPath:path]}}
enum EditorWell {static func fill(insideTile:Bool)->Tone { .well }}
func EditorRaisedThumb(shape:Node)->Node{shape.fill(.accent)}
extension View {
    func minimumScaleFactor(_ n:Double)->Node{node}
    func multilineTextAlignment(_ a:Align)->Node{node}
    func appButtonKeyboardFocus(in shape:Node)->Node{node}
    func onChange<T>(of v:T,_ action:(T,T)->Void)->Node{node}
    func onDisappear(_ action:()->Void)->Node{node}
}
