param([string]$App='go',[string]$Set='prototype',[string[]]$Cases=@('idle'),[int]$Samples=10,[int]$Interval=1,[string]$Binary)
$ErrorActionPreference='Stop'
Set-Location "$PSScriptRoot\..\.."
$root=(Get-Location).Path
if(Test-Path "$root\build\sdk10\dotnet.exe"){$env:DOTNET_ROOT="$root\build\sdk10"}
if(!$Binary){$Binary=if($App -eq 'go'){"$root\build\reference\baseline.exe"}else{"$root\build\$Set\CommandPanel.exe"}}
$record="$root\native\results\$Set"
New-Item -Type Directory -Force $record | Out-Null
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class BenchWin {
 delegate bool Visit(IntPtr h,IntPtr data);
 [DllImport("user32")] static extern bool EnumWindows(Visit v,IntPtr data);
 [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h,out int pid);
 [DllImport("user32", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,System.Text.StringBuilder text,int count);
 public static IntPtr Panel(int process) {
   IntPtr result=IntPtr.Zero;
   EnumWindows((h,p)=>{
     int pid;GetWindowThreadProcessId(h,out pid);
     if(pid!=process)return true;
     var t=new System.Text.StringBuilder(256);GetWindowText(h,t,256);
     if(t.ToString()=="CP Benchmark" || t.ToString().StartsWith("命令面板")){result=h;return false;}
     return true;
   },IntPtr.Zero);
   return result;
 }
 [DllImport("user32")] public static extern bool ShowWindowAsync(IntPtr w,int how);
 [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr w);
 [DllImport("user32")] public static extern bool PostMessage(IntPtr w,int msg,int x,int y);
}
'@
function Read-Tree($RootId){
 $items=Get-CimInstance Win32_Process -Property ProcessId,ParentProcessId,Name,PrivatePageCount,WorkingSetSize,KernelModeTime,UserModeTime,HandleCount,WriteTransferCount,CreationDate
 $tree=@{}
 $tree[$RootId]='manager'
 do {
  $n=$tree.Count
  foreach($i in $items){
    $parent=[int]$i.ParentProcessId
    $key=[int]$i.ProcessId
    if($tree.ContainsKey($parent) -and !$tree.ContainsKey($key)){
      $tree[$key]=if($i.Name -in 'cmd.exe','powershell.exe','pwsh.exe' -or $tree[$parent] -eq 'task'){'task'}else{'manager'}
    }
  }
 }while($tree.Count -ne $n)
 foreach($i in $items){
  $group=$tree[[int]$i.ProcessId]
  if($group){[pscustomobject]@{Group=$group;Name=$i.Name;Id=$i.ProcessId;Start=$i.CreationDate.ToString('o');Private=$i.PrivatePageCount;WS=$i.WorkingSetSize;CPU100ns=($i.KernelModeTime+$i.UserModeTime);Handles=$i.HandleCount;WriteBytes=$i.WriteTransferCount}}
 }
}
foreach($case in $Cases){
 $dir="$root\build\bench-$Set-$App-$case-$([guid]::NewGuid().ToString('N'))"
 $homeDir="$dir\CommandPanel"
 $childEnv=@{APPDATA=$dir;CP_HOME=$homeDir;WEBVIEW2_USER_DATA_FOLDER="$dir\browser";CP_OFFLINE='1'}
 New-Item -Type Directory $homeDir -Force | Out-Null
 $number=switch($case){'one'{1} 'five'{5} 'output'{1} 'soak'{1} default{0}}
 $commands=foreach($i in 1..5){
   $script=if($case -eq 'output' -and $i -eq 1){'while ($true) { [Console]::WriteLine(("output-" * 256)); Start-Sleep -Milliseconds 15 }'}else{'ping.exe -t 127.0.0.1 >nul'}
   $shell=if($case -eq 'output' -and $i -eq 1){'powershell'}else{'cmd'}
   @{id="test$i";name="测试 $i";engine=$shell;command=$script;order=$i;cwd="$root\build";autoStart=($i -le $number)}
 }
 @{commands=$commands} | ConvertTo-Json -Depth 6 | Set-Content "$homeDir\commands.json" -Encoding utf8NoBOM
 $out="$record\$App-$case.csv"
 if(Test-Path $out){throw "record exists $out"}
 $p=Start-Process -Environment $childEnv -FilePath $Binary -PassThru -WindowStyle Hidden -WorkingDirectory $dir
 try{
   Start-Sleep 4
   $ui=if ($App -eq 'go'){$p}else{Get-Process -Name CommandPanel | Where-Object {$_.Path -eq $Binary -and $_.Id -ne $p.Id -and $_.MainWindowHandle} | Select-Object -First 1}
   if(!$ui){throw "No UI process"}
   $handle=[BenchWin]::Panel($ui.Id)
   if($handle -eq [IntPtr]::Zero){throw "No named panel window $($ui.Id)"}
   [void][BenchWin]::ShowWindowAsync($handle,4)
   Start-Sleep -Milliseconds 500
   if(![BenchWin]::IsWindowVisible($handle)){throw "panel failed to show"}
   if($case -ne 'open'){[void][BenchWin]::PostMessage($handle,16,0,0)}else{[void][BenchWin]::ShowWindowAsync($handle,4)}
   Start-Sleep $(if($number -eq 5){13}elseif($number){5}else{3})
   if(([BenchWin]::IsWindowVisible($handle)) -ne ($case -eq 'open')){throw "unexpected UI visibility, $handle $($ui.MainWindowTitle)"}
   for($j=0;$j -le $Samples;$j++){
      if($p.HasExited){throw 'manager exited'}
      $data=@(Read-Tree $p.Id)
      $logBytes=0L
      foreach($file in (Get-ChildItem "$homeDir\logs" -File -ErrorAction Ignore)){
        $stream=[IO.File]::Open($file.FullName,'Open','Read','ReadWrite, Delete')
        try{$logBytes+=$stream.Length}finally{$stream.Dispose()}
      }
      $now=[DateTime]::UtcNow.ToString('o')
      if(@($data | Where-Object Name -in 'cmd.exe','pwsh.exe').Count -ne $number){throw "task count mismatch"}
      if($j -eq 0){Write-Output "$case $now $($data.Name)"}
      $data | Select-Object @{n='Time';e={$now}},@{n='Sample';e={$j}},@{n='LogBytes';e={$logBytes}},* | Export-Csv $out -NoTypeInformation -Append
      if($j -lt $Samples){Start-Sleep -Seconds $Interval}
   }
 }finally{
    if($ui -and !$ui.HasExited){[void]$ui.CloseMainWindow(); Start-Sleep -Milliseconds 800}
    if(!$p.HasExited){$p.Kill();$p.WaitForExit()}
 }
}
