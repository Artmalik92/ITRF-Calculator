param([switch]$Test)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    $ui = @('/nologo', '/optimize+', '/codepage:65001', '/platform:anycpu',
        "/lib:$framework\WPF", '/r:WindowsBase.dll', '/r:PresentationCore.dll',
        '/r:PresentationFramework.dll', '/r:System.Xaml.dll',
        '/resource:desktop\Window.xaml,Window.xaml', 'desktop\Calculator.cs', 'desktop\App.cs')
    if (Test-Path -LiteralPath 'desktop\ITRF.ico') {
        $ui = @('/win32icon:desktop\ITRF.ico') + $ui
    }
    & $compiler /target:winexe /out:ITRF.exe @ui
    if ($LASTEXITCODE) { throw 'Desktop build failed' }
    if ($Test) {
        New-Item -ItemType Directory -Force -Path build | Out-Null
        & $compiler /nologo /codepage:65001 /out:build\Check.exe desktop\Calculator.cs tests\Check.cs
        if ($LASTEXITCODE) { throw 'Calculation test build failed' }
        & $compiler /out:build\Preview.exe /main:Preview @ui tests\Preview.cs
        if ($LASTEXITCODE) { throw 'Interface test build failed' }
        & .\build\Preview.exe
        if ($LASTEXITCODE) { throw 'Interface tests failed' }
        python -B tests\compare.py
        if ($LASTEXITCODE) { throw 'Calculation tests failed' }
    }
    Compress-Archive -LiteralPath ITRF.exe,Catalogs -DestinationPath ITRF-Windows.zip -Force
} finally {
    Pop-Location
}
