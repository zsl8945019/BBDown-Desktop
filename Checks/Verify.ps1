param([string]$Root="Results")
$ErrorActionPreference='Stop'
$decoder=Join-Path $PSScriptRoot '../Desktop/Tools/ffmpeg.exe'
$files=Get-ChildItem -LiteralPath $Root -Filter '*.mkv' -Recurse
if(!$files){throw 'No results'}
$report=foreach($file in $files){
    $info=(& ffprobe -v error -show_entries 'stream=codec_name,codec_type,width,height:format=duration' -of json $file.FullName | ConvertFrom-Json)
    if($LASTEXITCODE -or !($info.streams.codec_type -contains 'video') -or !($info.streams.codec_type -contains 'audio')){throw $file.FullName}
    & $decoder -nostdin -v error -xerror -i $file.FullName -map 0:v:0 -map 0:a:0 -f null -
    if($LASTEXITCODE){throw $file.FullName}
    [pscustomobject]@{Suite=$file.Directory.Parent.Name;Task=$file.Directory.Name;Seconds=$info.format.duration;Bytes=$file.Length;Codecs=$info.streams.codec_name -join '+';Decode='PASS'}
}
$report | Export-Csv -NoTypeInformation -Encoding utf8 -Path (Join-Path $Root 'verification.csv')
$report | Group-Object Suite | Select-Object Name,Count
