$ErrorActionPreference='Stop'
$base=Join-Path $PSScriptRoot '../results/soak'
$raw=Import-Csv "$base/native-soak.csv"
$managers=@($raw | Where-Object Group -eq 'manager')
$main=@($managers | Where-Object Id -eq $managers[0].Id)
$time=[DateTimeOffset]::Parse($main[0].Time)
$points=foreach($p in $main){
    $group=@($managers|Where-Object Sample -eq $p.Sample)
    $complete=[long]($group|Measure-Object Private -Sum).Sum/1MB
    $at=[DateTimeOffset]::Parse($p.Time)
    $seconds=($at-$time).TotalSeconds
    $usage=if($p.Sample -ne '0'){([long]$p.CPU100ns-[long]$last.CPU100ns)*100/1e7/($at-[DateTimeOffset]::Parse($last.Time)).TotalSeconds}else{0}
    $last=$p
    [pscustomobject]@{minute=$seconds/60;private=[long]$p.Private/1MB;all=$complete;ws=[long]$p.WS/1MB;handles=[int]$p.Handles;cpu=$usage;visible=($group.Count -gt 1)}
}
$points | Export-Csv "$base/manager.csv" -NoTypeInformation
$out=[Text.StringBuilder]::new()
function Add-Shape([string]$s){[void]$out.AppendLine($s)}
Add-Shape '<svg width="1040" height="704" xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1040 704" font-family="Segoe UI,Microsoft YaHei UI,sans-serif" font-size="13" fill="#26374b">'
Add-Shape '<rect width="1040" height="704" fill="#f8fafc" rx="14"/><text x="38" y="43" font-size="22" font-weight="600">命令面板　驻留测试</text>'
Add-Shape '<text x="38" y="73">一条常驻任务　·　蓝线为后台进程　·　橙线包含界面进程　·　浅色区间为窗口打开期间</text>'
$end=$points[-1].minute
function Get-X($x){return [math]::Round(94+900*$x/$end,2)}
function Add-Band([string]$label,[string]$key,$top,$low,$high){
    Add-Shape "<text x='38' y='$($top-12)' font-weight='600'>$label</text>"
    Add-Shape "<rect x='94' y='$top' width='900' height='104' fill='white'/>"
    foreach($q in $points){
      if($q.visible){
        $x=Get-X $q.minute
        $w=[Math]::Ceiling(900/($points.Count-1))+1
        Add-Shape "<rect x='$x' y='$top' width='$w' height='104' fill='#fef1da'/>"
      }
    }
    foreach($ratio in 0,0.5,1){
        $y=$top+104*(1-$ratio)
        $value=[Math]::Round($low+$ratio*($high-$low),2)
        Add-Shape "<path d='M94 $y H994' fill='none' stroke='#d8e1ec'/><text x='82' y='$($y+5)' text-anchor='end'>$value</text>"
    }
    $keys=if($key -eq 'private'){@('all','private')}else{@($key)}
    foreach($series in $keys){
        $color=if($series -eq 'all'){'#d58110'}else{'#146daf'}
        $list=foreach($q in $points){
            $x=Get-X $q.minute
            $y=[Math]::Round($top+104*(1-($q.$series-$low)/($high-$low)),2)
            "$x,$y"
        }
        Add-Shape "<polyline points='$($list -join ' ')' fill='none' stroke='$color' stroke-width='2'/>"
    }
}
$upper=[math]::Max(180,[math]::Ceiling(($points.all|Measure-Object -Maximum).Maximum/20)*20)
Add-Band '私有提交 / MiB' private 110 0 $upper
Add-Band '后台工作集 / MiB' ws 258 0 ([math]::Max(80,[math]::Ceiling(($points.ws|Measure-Object -Maximum).Maximum/10)*10))
Add-Band '后台句柄数' handles 406 (([math]::Floor(($points.handles|Measure-Object -Minimum).Minimum/10)-1)*10) (([math]::Ceiling(($points.handles|Measure-Object -Maximum).Maximum/10)+1)*10)
Add-Band '后台 CPU / 单核 %' cpu 554 0 ([math]::Max(0.5,[math]::Ceiling(($points.cpu|Measure-Object -Maximum).Maximum*10)/10))
for($i=0;$i -le $end;$i+=5){
    $x=Get-X $i
    Add-Shape "<text x='$x' y='683' text-anchor='middle'>$i min</text>"
}
Add-Shape '</svg>'
$out.ToString() | Set-Content "$base/curve.svg" -Encoding utf8NoBOM
$points|Group-Object visible|ForEach-Object {
    $g=$_.Group
    "UI=$($_.Name), samples=$($g.Count)"
    foreach($k in 'private','ws','cpu','handles','all'){
        $v=$g|Measure-Object $k -Minimum -Maximum -Average
        "$k min=$($v.Minimum) max=$($v.Maximum) mean=$($v.Average)"
    }
}
"duration=$end min"
