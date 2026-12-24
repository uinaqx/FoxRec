# Parse the WPF call sites using the Roslyn libraries shipped with pwsh.
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$names=(Get-Content "$base/source-ui/Views.json" -Raw | ConvertFrom-Json -AsHashtable).icons.Keys
$slots=@{ Icon=0; InfoNote=0; Tool=0; LaneLabel=0; PreviewHolder=0; AddItem=0; MixerStrip=1; PillButton=2 }
$found=0
$errors=@()
function Check-Glyph($expr) {
    if ($expr -is [Microsoft.CodeAnalysis.CSharp.Syntax.ConditionalExpressionSyntax]) {
        Check-Glyph $expr.WhenTrue
        Check-Glyph $expr.WhenFalse
        return
    }
    if ($expr -is [Microsoft.CodeAnalysis.CSharp.Syntax.SwitchExpressionSyntax]) {
        foreach ($arm in $expr.Arms) { Check-Glyph $arm.Expression }
        return
    }
    if ($expr -is [Microsoft.CodeAnalysis.CSharp.Syntax.ParenthesizedExpressionSyntax]) {
        Check-Glyph $expr.Expression
        return
    }
    if ($expr.Kind().ToString() -ne 'StringLiteralExpression') { return }
    $script:found++;$name=$expr.Token.ValueText
    if ($name -cnotin $names) { $script:errors += "$($file.Name) line $($expr.GetLocation().GetLineSpan().StartLinePosition.Line+1) $kind $name" }
}
foreach($file in Get-ChildItem "$base/app/*.cs"){
    $tree=[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($file.FullName))
    foreach ($target in $tree.GetRoot().DescendantNodes()){
        if($target -isnot [Microsoft.CodeAnalysis.CSharp.Syntax.InvocationExpressionSyntax]){continue}
        $kind=$target.Expression.GetLastToken().ValueText
        $values=$target.ArgumentList.Arguments
        if ($slots.ContainsKey($kind)) {
            foreach($a in $values){if($a.NameColon -and $a.NameColon.Name.ToString() -eq 'icon'){ Check-Glyph $a.Expression }}
            $slot=$slots[$kind]
            if ($values.Count -gt $slot -and !$values[$slot].NameColon){Check-Glyph $values[$slot].Expression}
        }
        if ($kind -eq 'Segmented') {
            foreach ($tuple in $values[0].Expression.DescendantNodes()) {
                if ($tuple -is [Microsoft.CodeAnalysis.CSharp.Syntax.TupleExpressionSyntax] -and $tuple.Arguments.Count -eq 3){ Check-Glyph $tuple.Arguments[2].Expression }
            }
        }
    }
}
$errors
if ($found -lt 1 -or !$names.Count) { throw 'No source glyphs checked' }
Write-Host "Checked $found literal references against $($names.Count) glyphs"
if($errors.Count){exit 1}
