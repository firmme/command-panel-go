$ErrorActionPreference="Stop"
Set-Location "$PSScriptRoot\..\.."
$root="$pwd\build\interop-$([guid]::NewGuid())"
$env:CP_INTEROP=$root
New-Item -Type Directory $root | Out-Null
if(!(Test-Path build/reference/config.go)){throw 'Run baseline.ps1 first'}
@'
package main
import ("testing";"os";"crypto/rand";"encoding/base64";"strings")
func TestInterop(t *testing.T) {
    cfg:=NewConfig(os.Getenv("CP_INTEROP"))
    if cfg.loadErr!=nil{t.Fatal("load failed")}
    if os.Getenv("CP_DIRECTION")=="go" {
      b:=make([]byte,24)
      if _,err:=rand.Read(b);err!=nil{t.Fatal("rng")}
      _,err:=cfg.AddCommand(Command{Command:"echo $"+ "{secret}",Variables:[]CommandVariable{{Name:"secret",Value:base64.StdEncoding.EncodeToString(b)+"跨语言"}}})
      if err!=nil{t.Fatal("save failed")}
    } else {
      items:=cfg.GetAllCommands()
      if len(items)!=1 || len(items[0].Variables)!=2 || !items[0].Archived ||
        !strings.HasSuffix(items[0].Variables[0].Value,"跨语言") || items[0].Variables[1].Value!=items[0].Variables[0].Value {t.Fatal("round trip failed")}
    }
}
'@ | Set-Content build/reference/interop_test.go -Encoding utf8NoBOM
$env:CP_DIRECTION='go'
go -C build/reference test -count=1 -run '^TestInterop$'
if($LASTEXITCODE){throw 'Go write'}
dotnet run --project native/tests -c Release -- interop
if($LASTEXITCODE){throw 'C# read+write'}
$env:CP_DIRECTION='cs'
go -C build/reference test -count=1 -run '^TestInterop$'
if($LASTEXITCODE){throw 'Go read'}
Write-Output 'PASS Go -> C# -> Go (DPAPI, command ID, archive)'
