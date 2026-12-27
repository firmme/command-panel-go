param([string]$Set="comparison")
$ErrorActionPreference="Stop"
$root=Join-Path $PSScriptRoot "../results/$Set"
function Get-Median($a){
    $sorted=@($a|Sort-Object)
    if(!$sorted.Count){return 0}
    return [Math]::Round(($sorted[[int][Math]::Floor(($sorted.Length-1)/2)]+$sorted[[int][Math]::Floor($sorted.Length/2)])/2,3)
}
function Get-Counters($rows,$kind){
    $previous=@{}
    $last=$null
    foreach($sample in ($rows|Group-Object Sample | Sort-Object {[int]$_.Name})){
        $members=@($sample.Group|Where-Object Group -eq $kind)
        $now=[DateTimeOffset]::Parse($sample.Group[0].Time)
        $cpu=$write=$memory=$ws=$handles=0L
        foreach($p in $members){
            $key=$p.Id+'-'+$p.Start
            if($previous[$key]){
                $cpu+=([long]$p.CPU100ns-[long]$previous[$key].CPU100ns)
                $write+=([long]$p.WriteBytes-[long]$previous[$key].WriteBytes)
            }
            $previous[$key]=$p
            $memory+=[long]$p.Private
            $ws+=[long]$p.WS
            $handles+=[int]$p.Handles
        }
        $elapsed=if($last){($now-$last).TotalSeconds}else{0}
        [pscustomobject]@{
            UTC=$now.ToString("o");Sample=[int]$sample.Name;Group=$kind;Count=$members.Count
            PrivateMiB=$memory/1MB;WorkingMiB=$ws/1MB;Handles=$handles;Seconds=$elapsed
            CPUPercent=$(if($elapsed){100*$cpu/1e7/$elapsed}else{0})
            CPU100ns=$cpu;WriteBytes=$write;LogBytes=[long]$sample.Group[0].LogBytes
        }
        $last=$now
    }
}
$summary=foreach($file in (Get-ChildItem "$root/*.csv" | Where-Object BaseName -Match '^(go|native)-(idle|one|five|output|open|soak)$')){
    $app,$case=$file.BaseName.Split('-')
    $data=Import-Csv $file
    foreach($kind in 'manager','task'){
        $samples=@(Get-Counters $data $kind)
        if($samples.Count -lt 2 -or (($samples | Measure-Object Count -Sum).Sum -eq 0)){continue}
        $sec=($samples.Seconds|Measure-Object -Sum).Sum
        $rates=$samples|Select-Object -Skip 1
        [pscustomobject]@{
            App=$app;Case=$case;Group=$kind;Samples=$samples.Length;Seconds=[Math]::Round($sec,1)
            ProcessCount=Get-Median ($samples | ForEach-Object Count)
            PrivateMiB=Get-Median $samples.PrivateMiB
            WorkingMiB=Get-Median $samples.WorkingMiB
            CPU=Get-Median $rates.CPUPercent
            AvgCPU=[Math]::Round(($rates.CPU100ns|Measure-Object -Sum).Sum*100/1e7/$sec,3)
            Handles=Get-Median $samples.Handles
            WriteKiBps=[Math]::Round(($samples.WriteBytes|Measure-Object -Sum).Sum/1KB/$sec,3)
            LogKiBps=$(if($kind -eq "manager" -and $Set -ne "soak"){[Math]::Round(($samples[-1].LogBytes-$samples[0].LogBytes)/1KB/$sec,3)})
        }
        if($case -eq 'soak' -and $kind -eq 'manager'){
            $samples | Export-Csv "$root/timeline.csv" -NoTypeInformation
        }
    }
}
$summary|Export-Csv "$root/summary.csv" -NoTypeInformation
$summary|Format-Table -AutoSize | Out-String -Width 200
