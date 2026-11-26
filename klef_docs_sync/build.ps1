param(
    [string]$OutputDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'build/klef-docs-sync')
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
}

$output = New-Item -ItemType Directory -Path $OutputDirectory -Force
$exePath = Join-Path $output.FullName 'KLEFDocsSyncUI.exe'
$sources = @('klef_docs_sync_ui.cs', 'klef_docs_sync_tray.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$layout = Join-Path $PSScriptRoot 'klef_docs_sync_ui.xaml'
$assemblies = @(
    'WPF/PresentationFramework.dll'
    'WPF/PresentationCore.dll'
    'WPF/WindowsBase.dll'
    'System.Xaml.dll'
    'System.Web.Extensions.dll'
    'Microsoft.CSharp.dll'
    'System.Drawing.dll'
    'System.Windows.Forms.dll'
)
$references = $assemblies | ForEach-Object { '/reference:' + (Join-Path $framework $_) }

& $compiler /nologo /target:winexe /optimize+ /codepage:65001 "/out:$exePath" "/resource:$layout,SyncDashboard.xaml" @references @sources
if ($LASTEXITCODE -ne 0) {
    throw "C# compilation failed ($LASTEXITCODE)."
}

Get-Item -LiteralPath $exePath
