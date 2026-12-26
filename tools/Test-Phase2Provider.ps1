$ErrorActionPreference = 'Stop'
$workspace = Split-Path $PSScriptRoot -Parent
$directory = Join-Path $env:LOCALAPPDATA ('Temp\opencode\phase2-provider-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($directory) | Out-Null
$eventName = 'Local\phase2-provider-' + [Guid]::NewGuid().ToString('N')
$ready = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::ManualReset, $eventName)
$runner = Join-Path $directory 'runner.ps1'
@'
param($mode,$directory,$workspace,$eventName)
$ErrorActionPreference='Stop'
try {
 $base=Join-Path $workspace 'src\LiteLLM.Core\bin\Release\net48'
 [Reflection.Assembly]::LoadFrom((Join-Path $base 'Newtonsoft.Json.dll')) | Out-Null
 [Reflection.Assembly]::LoadFrom((Join-Path $base 'LiteLLM.Core.dll')) | Out-Null
 Add-Type -Path (Join-Path $workspace 'tools\Phase2ProviderProbe.cs') -ReferencedAssemblies @((Join-Path $base 'LiteLLM.Core.dll'),(Join-Path $base 'Newtonsoft.Json.dll'),'System.Core','System.Net.Http')
 [Phase2ProviderProbe]::Run($mode,$directory,$workspace,$eventName)
 exit 0
} catch { $ex=$_.Exception.GetBaseException(); ($ex.GetType().Name + ' at ' + $ex.StackTrace) | Set-Content (Join-Path $directory ($mode+'-failure.txt')); exit 1 }
'@ | Set-Content $runner
function Start-Probe($mode) {
 $command = "& '$($runner.Replace("'","''"))' '$mode' '$directory' '$($workspace.Replace("'","''"))' '$eventName'"
 Start-Process powershell.exe -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-EncodedCommand',([Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))) -PassThru -RedirectStandardOutput (Join-Path $directory "$mode-out.log") -RedirectStandardError (Join-Path $directory "$mode-err.log")
}
$first=$null
try {
 $first=Start-Probe 'start'
 $signalled=$false
 for($i=0;$i -lt 180;$i++) { if($ready.WaitOne(1000)){$signalled=$true;break};if($first.HasExited){break} }
 if (!$signalled) { throw "Provider parent did not reach committed boundary. Evidence: $directory" }
 Stop-Process -Id $first.Id -Force
 if (!$first.WaitForExit(10000)) { throw 'Child process did not terminate' }
 $before=Get-Content (Join-Path $directory 'store\real-provider-recovery.json') -Raw | ConvertFrom-Json
 if ($before.Tasks[0].State -ne 2 -or $before.Tasks[1].History.Count -ne 0) { throw 'Crash boundary mismatch' }
 $second=Start-Probe 'resume'
 $null=$second.Handle
 if (!$second.WaitForExit(180000)) { Stop-Process -Id $second.Id -Force; throw 'Recovery process timed out' }
 $second.Refresh()
 if ($second.ExitCode -ne 0) { throw "Recovery failed. Evidence: $directory" }
 $after=Get-Content (Join-Path $directory 'store\real-provider-recovery.json') -Raw | ConvertFrom-Json
 if ($after.Tasks[0].History[0].ExecutionId -ne $before.Tasks[0].History[0].ExecutionId -or $after.Tasks[0].History.Count -ne 1 -or $after.Tasks[1].History.Count -ne 1) { throw 'Duplicate or changed attempt' }
 $events=@(Get-Content (Join-Path $directory 'provider-events.jsonl'))
 if($events.Count -ne 2){throw 'Expected exactly two actual provider tool executions'}
 Write-Output "REAL_PROVIDER_CRASH_RECOVERY_PASS evidence=$directory"
 Get-Content (Join-Path $directory 'normal-chat.txt')
 $events
} finally {
 if($first -and !$first.HasExited){Stop-Process -Id $first.Id -Force}
 $ready.Dispose()
}
