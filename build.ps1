# Builds GlideType.exe with the C# compiler that ships with Windows. No SDK needed.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$obj = Join-Path $root 'obj'
New-Item -ItemType Directory -Force $obj | Out-Null
$interop = Join-Path $obj 'Interop.UIAutomationClient.dll'

if (-not (Test-Path $interop)) {
    # Generate the UI Automation wrapper from the type library inside Windows itself.
    Add-Type -TypeDefinition @'
using System; using System.Reflection; using System.Runtime.InteropServices;
public class TlbGen : ITypeLibImporterNotifySink {
  [DllImport("oleaut32.dll", CharSet=CharSet.Unicode, PreserveSig=false)]
  static extern void LoadTypeLibEx(string f, int k, [MarshalAs(UnmanagedType.Interface)] out object t);
  public void ReportEvent(ImporterEventKind k, int c, string m) {}
  public Assembly ResolveRef(object t) { return null; }
  public static void Run(string tlb, string dir, string name) {
    object t; LoadTypeLibEx(tlb, 2, out t);
    Environment.CurrentDirectory = dir;
    new TypeLibConverter().ConvertTypeLibToAssembly(t, name + ".dll", TypeLibImporterFlags.None, new TlbGen(), null, null, name, null).Save(name + ".dll");
  }
}
'@
    [TlbGen]::Run("$env:WINDIR\System32\UIAutomationCore.dll", $obj, 'Interop.UIAutomationClient')
}

$ico = Join-Path $obj 'glidetype.ico'
if (-not (Test-Path $ico)) {
    # Draw the three-line mark at each size Windows asks for and pack them into one .ico file.
    Add-Type -AssemblyName System.Drawing
    $pngs = foreach ($n in 16, 24, 32, 48, 256) {
        $b = New-Object Drawing.Bitmap $n, $n
        $g = [Drawing.Graphics]::FromImage($b); $g.SmoothingMode = 'AntiAlias'
        foreach ($l in @(.2, 80, .2), @(.47, 155, .2), @(.79, 255, .14)) {
            $p = New-Object Drawing.Pen ([Drawing.Color]::FromArgb($l[1], 10, 132, 255)), ($n * .17); $p.StartCap = 'Round'; $p.EndCap = 'Round'
            $g.DrawLine($p, [single]($n * $l[0]), [single]($n * $l[2]), [single]($n * $l[0]), [single]($n * (1 - $l[2])))
        }
        $m = New-Object IO.MemoryStream; $b.Save($m, 'Png'); , @($n, $m.ToArray())
    }
    $out = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
    $out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]$pngs.Count); $at = 6 + 16 * $pngs.Count
    foreach ($p in $pngs) {
        $s = [byte]($p[0] % 256); $out.Write($s); $out.Write($s); $out.Write([uint16]0); $out.Write([uint16]1); $out.Write([uint16]32)
        $out.Write([uint32]$p[1].Length); $out.Write([uint32]$at); $at += $p[1].Length
    }
    foreach ($p in $pngs) { $out.Write([byte[]]$p[1]) }
    $out.Close()
}

$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$app = Join-Path $obj 'GlideType.exe'
& "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /unsafe /warn:3 "/win32manifest:$root\src\app.manifest" "/win32icon:$ico" `
    "/link:$interop" "/lib:$net\WPF" /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:UIAutomationTypes.dll /r:WindowsFormsIntegration.dll `
    "/resource:$root\src\Panel.xaml,Panel.xaml" "/resource:$root\src\SettingsWindow.xaml,SettingsWindow.xaml" "/resource:$root\shared\Theme.xaml,Theme.xaml" `
    /r:Accessibility.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$app" "$root\src\*.cs"
if ($LASTEXITCODE) { throw 'GlideType failed to build' }

# The installer is one file: it carries GlideType.exe inside it.
& "$net\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /warn:3 "/win32manifest:$root\setup\setup.manifest" "/win32icon:$ico" "/lib:$net\WPF" `
    /r:PresentationFramework.dll /r:PresentationCore.dll /r:WindowsBase.dll /r:System.Xaml.dll /r:UIAutomationTypes.dll `
    "/resource:$app,GlideType.exe" "/resource:$root\setup\Window.xaml,Window.xaml" "/resource:$root\shared\Theme.xaml,Theme.xaml" "/out:$root\GlideTypeSetup.exe" "$root\setup\*.cs"
if ($LASTEXITCODE) { throw 'The installer failed to build' }
Write-Host "Built $root\GlideTypeSetup.exe"
