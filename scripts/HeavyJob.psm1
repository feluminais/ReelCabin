<#
.SYNOPSIS
  Shared by the scripts that build and test: lower priority, the thread and worker caps, and one heavy job at a time.
.DESCRIPTION
  Enter-HeavyJob sets this PowerShell process to BelowNormal, which every child process (dotnet, MSBuild nodes, test
  hosts, the Gradle client) inherits, and takes the machine-wide mutex Global\ReelCabinHeavyJob. A second caller waits
  in line and says so. Exit-HeavyJob releases the mutex and puts the old priority back, so a shell that called a script
  does not stay at BelowNormal.

  Nested calls do not wait on themselves: a call inside the same process only counts up, and a child process started
  while the mutex is held sees REELCABIN_HEAVY_JOB and does not take it again.

  The caps keep a run to about 10 of the PC's 28 threads. CI does not use this module, so it runs without them.
#>

$script:depth = 0
$script:mutex = $null
$script:savedPriority = $null
$script:holderFile = Join-Path ([IO.Path]::GetTempPath()) 'ReelCabinHeavyJob.txt'

function Enter-HeavyJob {
    param([Parameter(Mandatory)][string]$Name)
    if ($script:depth++ -gt 0) { return }

    $self = Get-Process -Id $PID
    $script:savedPriority = $self.PriorityClass
    $self.PriorityClass = 'BelowNormal'

    # A parent process holds the mutex for this run.
    if ($env:REELCABIN_HEAVY_JOB) { return }

    $mutex = [Threading.Mutex]::new($false, 'Global\ReelCabinHeavyJob')
    if (-not (Wait-Mutex $mutex 0)) {
        $holder = Get-Content $script:holderFile -ErrorAction SilentlyContinue
        Write-Host "$(Get-Date -Format 'HH:mm:ss') Waiting for another build or test run to finish: $holder"
        # Short waits, so Ctrl+C still stops the script.
        while (-not (Wait-Mutex $mutex 1000)) { }
        Write-Host "$(Get-Date -Format 'HH:mm:ss') The other run has finished. Starting."
    }
    $script:mutex = $mutex
    $env:REELCABIN_HEAVY_JOB = "$PID"
    Set-Content $script:holderFile "$Name (process $PID, since $(Get-Date -Format 'HH:mm:ss'))" -ErrorAction SilentlyContinue
}

function Exit-HeavyJob {
    if ($script:depth -eq 0) { return }
    if (--$script:depth -gt 0) { return }

    if ($script:mutex) {
        Remove-Item $script:holderFile -ErrorAction SilentlyContinue
        Remove-Item Env:REELCABIN_HEAVY_JOB -ErrorAction SilentlyContinue
        $script:mutex.ReleaseMutex()
        $script:mutex.Dispose()
        $script:mutex = $null
    }
    (Get-Process -Id $PID).PriorityClass = $script:savedPriority
}

# A mutex whose holder was killed comes back abandoned. It is still acquired.
function Wait-Mutex([Threading.Mutex]$Mutex, [int]$Milliseconds) {
    try { return $Mutex.WaitOne($Milliseconds) }
    catch [Threading.AbandonedMutexException] { return $true }
}

# Arguments for `dotnet build`. -lowPriority keeps these MSBuild nodes apart from nodes at normal priority. Without
# build servers, the compiler runs inside the BelowNormal build instead of in a shared VBCSCompiler that a build at
# normal priority may have started, and no node stays behind after the build.
function Get-DotnetBuildCaps([switch]$Full) {
    if ($Full) { return @('-lowPriority:true') }
    return @('-m:6', '-lowPriority:true', '--disable-build-servers')
}

# Arguments for gradlew. The Gradle daemon is a separate long-lived process that does not inherit this priority:
# --priority low gives it, and every process it starts, low priority, and it stops after 10 idle minutes instead of 3
# hours. Test forks need no cap: Gradle runs one fork (maxParallelForks 1) with a 512 MB heap unless told otherwise.
function Get-GradleCaps([switch]$Full) {
    $caps = @('--priority', 'low', '-Dorg.gradle.daemon.idletimeout=600000')
    if (-not $Full) { $caps += '--max-workers=6' }
    return $caps
}

Export-ModuleMember -Function Enter-HeavyJob, Exit-HeavyJob, Get-DotnetBuildCaps, Get-GradleCaps
