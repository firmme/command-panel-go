param([ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version='2.0.1',[string]$Output='portable',[ValidateSet('Slim','Standalone')][string]$Deployment='Slim')
$ErrorActionPreference='Stop'
if($Output -notmatch '^[a-zA-Z0-9_-]+$' -or $Output -eq 'bin'){throw 'Use a new output subdirectory under build.'}
$root=Split-Path -Parent $PSScriptRoot
$dotnet="dotnet"
if(Test-Path "$root\build\sdk10\dotnet.exe"){$dotnet="$root\build\sdk10\dotnet.exe"}
$standalone = if($Deployment -eq 'Standalone'){'true'}else{'false'}
$publishArgs=@('publish',"$PSScriptRoot\CommandPanel.csproj",'-c','Release','-r','win-x64','--self-contained',$standalone,'-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:DebugType=None',"-p:Version=$Version",'-o',"$root\build\$Output")
if($Deployment -eq 'Standalone'){$publishArgs += '-p:EnableCompressionInSingleFile=true'}
& $dotnet @publishArgs
if($LASTEXITCODE){throw 'publish failed'}
Copy-Item "$PSScriptRoot\AvalonEdit-LICENSE.txt" "$root\build\$Output"
Copy-Item "$PSScriptRoot\install-dotnet-runtime.cmd" "$root\build\$Output"
if(Test-Path "$PSScriptRoot\README.md"){Copy-Item "$PSScriptRoot\README.md" "$root\build\$Output"}
Get-FileHash "$root\build\$Output\CommandPanel.exe" -Algorithm SHA256 | Format-List
