param([string]$OutputFolder = (Join-Path $PSScriptRoot 'dist\Eva-L'))
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$compiler=Join-Path $framework 'csc.exe'
$assets=Join-Path $PSScriptRoot 'assets'
if(!(Test-Path -LiteralPath $compiler)){throw 'Missing .NET Framework x64 compiler'}
$null=New-Item -ItemType Directory -Path $OutputFolder -Force
if([IO.Path]::GetFullPath($OutputFolder) -ne [IO.Path]::GetFullPath($PSScriptRoot)) {
    Copy-Item -LiteralPath $assets -Destination $OutputFolder -Recurse -Force
}
$refs=@('WindowsBase','PresentationCore','PresentationFramework','System.Speech') | ForEach-Object { "/r:$framework\WPF\$_.dll" }
$source=Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -File -Filter '*.cs' | Select-Object -ExpandProperty FullName
& $compiler /nologo /codepage:65001 /langversion:5 /target:winexe /platform:x64 /optimize /warn:4 "/win32icon:$assets\eva.ico" /r:System.dll /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Net.Http.dll /r:System.Xaml.dll @refs "/out:$OutputFolder\Eva-L.exe" @source
if($LASTEXITCODE){throw 'Compilation failed'}
