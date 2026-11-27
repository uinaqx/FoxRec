// Windows build-time backend for the Core Graphics path operations used by
// AppLineIcon.Drawing, RecorderModeShape and CaptureViewfinder.
struct CGAffineTransform {
    var a, b, c, d, tx, ty: CGFloat
    init(a: CGFloat, b: CGFloat, c: CGFloat, d: CGFloat, tx: CGFloat, ty: CGFloat) {
        self.a = a; self.b = b; self.c = c; self.d = d; self.tx = tx; self.ty = ty
    }
    init(scaleX: CGFloat, y: CGFloat) { self.init(a: scaleX, b: 0, c: 0, d: y, tx: 0, ty: 0) }
    init(translationX: CGFloat, y: CGFloat) { self.init(a: 1, b: 0, c: 0, d: 1, tx: translationX, ty: y) }
    func concatenating(_ t: Self) -> Self {
        Self(a: t.a*a+t.c*b, b: t.b*a+t.d*b, c: t.a*c+t.c*d, d: t.b*c+t.d*d,
             tx: t.a*tx+t.c*ty+t.tx, ty: t.b*tx+t.d*ty+t.ty)
    }
    func point(_ p: CGPoint) -> CGPoint { CGPoint(x: p.x*a+p.y*c+tx, y: p.x*b+p.y*d+ty) }
}
struct AnimatablePair<A,B> { var first:A; var second:B; init(_ a:A,_ b:B){first=a; second=b} }
enum EdgeStyle { case continuous, round }
struct StrokeStyle { let lineWidth: CGFloat; let lineCap, lineJoin: EdgeStyle }
struct Path {
    var segments: [(String, [CGPoint])] = []
    var end: CGPoint { segments.last?.1.last ?? .zero }
    mutating func move(to p: CGPoint) { segments.append(("M", [p])) }
    mutating func addLine(to p: CGPoint) { segments.append(("L", [p])) }
    mutating func addQuadCurve(to p: CGPoint, control: CGPoint) { segments.append(("Q", [control,p])) }
    mutating func addCurve(to p: CGPoint, control1: CGPoint, control2: CGPoint) { segments.append(("C", [control1,control2,p])) }
    mutating func closeSubpath() { segments.append(("Z", [])) }
    mutating func addPath(_ p: Path) { segments += p.segments }
    func applying(_ t: CGAffineTransform) -> Path { Path(segments: segments.map { ($0.0, $0.1.map(t.point)) }) }
    mutating func addArc(tangent1End p: CGPoint, tangent2End q: CGPoint, radius r: CGFloat) {
        // The original viewfinder uses four right-angle tangent arcs.
        let dx = end.x-p.x, dy = end.y-p.y, ax = q.x-p.x, ay = q.y-p.y
        let l = hypot(dx,dy), m = hypot(ax,ay)
        guard l > 0 && m > 0 else { return }
        precondition(abs((dx*ax+dy*ay)/(l*m)) < 0.00001, "Unsupported nonorthogonal viewfinder")
        let u = CGPoint(x:dx*r/l,y:dy*r/l), v = CGPoint(x:ax*r/m,y:ay*r/m)
        let k = CGFloat(1 - 0.5522847498307936)
        addLine(to: CGPoint(x:p.x+u.x,y:p.y+u.y))
        addCurve(to: CGPoint(x:p.x+v.x,y:p.y+v.y), control1: CGPoint(x:p.x+k*u.x,y:p.y+k*u.y),
                 control2: CGPoint(x:p.x+k*v.x,y:p.y+k*v.y))
    }
    mutating func addRoundedRect(in rect: CGRect, cornerSize: CGSize, style: EdgeStyle = .continuous) {
        let x = rect.minX, y = rect.minY, X = rect.maxX, Y = rect.maxY
        let rx = min(rect.width/2,cornerSize.width), ry = min(rect.height/2,cornerSize.height)
        let k: CGFloat = 1 - 0.5522847498307936
        func pt(_ x:CGFloat,_ y:CGFloat)->CGPoint { CGPoint(x:x,y:y) }
        move(to:pt(x+rx,y)); addLine(to:pt(X-rx,y))
        addCurve(to:pt(X,y+ry),control1:pt(X-k*rx,y),control2:pt(X,y+k*ry))
        addLine(to:pt(X,Y-ry)); addCurve(to:pt(X-rx,Y),control1:pt(X,Y-k*ry),control2:pt(X-k*rx,Y))
        addLine(to:pt(x+rx,Y)); addCurve(to:pt(x,Y-ry),control1:pt(x+k*rx,Y),control2:pt(x,Y-k*ry))
        addLine(to:pt(x,y+ry)); addCurve(to:pt(x+rx,y),control1:pt(x,y+k*ry),control2:pt(x+k*rx,y)); closeSubpath()
    }
    mutating func addEllipse(in rect:CGRect) { addRoundedRect(in:rect,cornerSize:CGSize(width:rect.width/2,height:rect.height/2)) }
    var data:String {
        segments.map { op, pts in op + pts.map { "\(Double($0.x)),\(Double($0.y))" }.joined(separator:" ") }.joined(separator:" ")
    }
}
protocol Shape { func path(in: CGRect) -> Path }
extension Shape {
    func stroke(style: StrokeStyle) -> Node {
        Node("path", value: path(in:CGRect(x:0,y:0,width:18,height:18)).data, numbers:["stroke":style.lineWidth])
    }
}
