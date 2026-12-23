param(
    [Parameter(Mandatory)] [string]$Executable,
    [Parameter(Mandatory)] [string]$OutputDirectory,
    [ValidateRange(10,600)] [int]$Seconds = 45,
    [switch]$Demo
)

$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $output | Out-Null
$data = Join-Path $output 'data'
$report = Join-Path $output 'app.json'
if (Test-Path -LiteralPath $report) { throw 'Use a fresh output directory for each test.' }
$arguments = '--tray --data-dir "' + $data + '" --smoke-report "' + $report + '" --smoke-seconds ' + $Seconds
if ($Demo) { $arguments += ' --demo' }
$app = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
$clock = [Diagnostics.Stopwatch]::StartNew()
$samples = [Collections.Generic.List[object]]::new()
$cpuIntervals = [Collections.Generic.List[double]]::new()
$prior = @{}
$priorTime = 0.0
$browserIds = [Collections.Generic.HashSet[int]]::new()
$gpuClass = Get-CimClass -ClassName 'Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine' -ErrorAction SilentlyContinue

while (-not $app.HasExited -and $clock.Elapsed.TotalSeconds -lt ($Seconds + 35)) {
    $webViews = @(Get-CimInstance Win32_Process -Filter "Name = 'msedgewebview2.exe'" | Where-Object {
        $_.CommandLine -and $_.CommandLine.Contains((Join-Path $data 'webview2'), [StringComparison]::OrdinalIgnoreCase)
    })
    foreach ($view in $webViews) { $null = $browserIds.Add([int]$view.ProcessId) }
    $ownedIds = @($app.Id) + @($webViews | ForEach-Object { [int]$_.ProcessId })
    $processes = @(Get-Process -Id $ownedIds -ErrorAction SilentlyContinue)
    $mem = ($processes | Measure-Object WorkingSet64 -Sum).Sum
    $privateCommit = ($processes | Measure-Object PrivateMemorySize64 -Sum).Sum
    $now = $clock.Elapsed.TotalSeconds
    $cpuNow = @{}
    $delta = 0.0
    foreach ($process in $processes) {
        $cpuNow[$process.Id] = $process.TotalProcessorTime.TotalSeconds
        if ($prior.ContainsKey($process.Id)) { $delta += [Math]::Max(0.0, $cpuNow[$process.Id] - $prior[$process.Id]) }
    }
    if ($priorTime -ge 5 -and $processes.Count -gt 1) {
        $cpuIntervals.Add(100 * $delta / (($now - $priorTime) * [Environment]::ProcessorCount))
    }
    $priorTime = $now
    $prior = $cpuNow

    $gpu = $null
    if ($gpuClass) {
        $gpu = 0
        $pattern = '^pid_(' + ($ownedIds -join '|') + ')_'
        Get-CimInstance -ClassName $gpuClass.CimClassName -ErrorAction SilentlyContinue | Where-Object { $_.Name -match $pattern } | ForEach-Object {
            $gpu += [int]$_.UtilizationPercentage
        }
    }
    $samples.Add([pscustomobject]@{ time = [Math]::Round($now, 3); Pids = $ownedIds; WorkingSetBytes = [long]$mem
        PrivateCommitBytes = [long]$privateCommit; GpuEnginePercentSum = $gpu })
    Start-Sleep -Milliseconds 1500
}

if (-not $app.HasExited) { throw "The smoke test exceeded its deadline. Process ID: $($app.Id)." }
if (-not (Test-Path -LiteralPath $report)) { throw "The app exited without a report. Exit code: $($app.ExitCode)." }
Start-Sleep -Seconds 2
$stillRunning = @($browserIds | Where-Object { Get-Process -Id $_ -ErrorAction SilentlyContinue })
$stable = @($samples | Where-Object { $_.time -ge 5 -and $_.Pids.Count -gt 1 })
$cpu = $cpuIntervals | Measure-Object -Average -Maximum
$memory = $stable | Measure-Object WorkingSetBytes -Maximum
$private = $stable | Measure-Object PrivateCommitBytes -Maximum
$gpuMax = ($stable | Where-Object { $null -ne $_.GpuEnginePercentSum } | Measure-Object GpuEnginePercentSum -Maximum).Maximum
$result = [ordered]@{
    AppExitCode = $app.ExitCode; CpuSamples = $cpu.Count; CpuPercentMean = $cpu.Average; CpuPercentMax = $cpu.Maximum
    AggregateWorkingSetMaxMiB = $memory.Maximum / 1MB; AggregatePrivateCommitMaxMiB = $private.Maximum / 1MB
    GpuEnginePercentSumMax = $gpuMax
    WebViewProcessesRemaining = $stillRunning; Samples = $samples
}
$result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'processes.json') -Encoding utf8
$result.Remove('Samples')
$result | ConvertTo-Json -Depth 5
Get-Content -Raw -LiteralPath $report
if ($app.ExitCode -ne 0) { exit $app.ExitCode }
