param([string]$App='portable',[switch]$IncludeOnline,[switch]$CheckBackup,[string]$Report='acceptance')
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\..\.."
$bin="build/$App/CommandPanel.exe"
$result="native/results/$Report"
New-Item -ItemType Directory -Force $result | Out-Null
if (Test-Path build/sdk10/dotnet.exe){
    $env:DOTNET_ROOT="$pwd\build\sdk10"
    $env:Path="$env:DOTNET_ROOT;$env:Path"
}
dotnet build native/tests/Checks.csproj -c Release
if($LASTEXITCODE){throw 'test build failed'}
function Invoke-PanelTest {
    param([string]$Test,[string[]]$Parameters)
    dotnet run --no-build --project native/tests -c Release -- @Parameters | Tee-Object "$result/$Test.txt"
    if($LASTEXITCODE){throw "$Test failed"}
}
Invoke-PanelTest basic @()
Invoke-PanelTest engine @('engine')
Invoke-PanelTest startup @('startup',$bin)
Invoke-PanelTest tray @('tray')
Invoke-PanelTest render @('view',$bin,$result)
if($IncludeOnline){Invoke-PanelTest auth @('online',$bin)}
if($CheckBackup){Invoke-PanelTest backup @('backup')}
Invoke-PanelTest upgrade @('update',$bin,$bin,'good')
Invoke-PanelTest rollback @('update',$bin,$bin,'fail')
Invoke-PanelTest cycle @('cycle',$bin,"$result/cycle.csv")
