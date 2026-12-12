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

  The caps keep a run to about 10 of the PC's 28 threads. On a GitHub Actions runner the lock, the priority change and
  the build and Gradle caps do not apply (Test-HostedRunner). Get-TestRunShape applies everywhere: it fits a .NET test
  run to the cores, which a runner has few of.
#>

$script:depth = 0
$script:mutex = $null
$script:savedPriority = $null
$script:holderFile = Join-Path ([IO.Path]::GetTempPath()) 'ReelCabinHeavyJob.txt'

# A hosted runner is a fresh machine for one job, with nobody else to keep it usable for, so the job gets all of it.
function Test-HostedRunner { return $env:GITHUB_ACTIONS -eq 'true' }

function Enter-HeavyJob {
    param([Parameter(Mandatory)][string]$Name)
    if ($script:depth -gt 0 -or (Test-HostedRunner)) { $script:depth++; return }

    # The count goes up last: a call stopped before that, by Ctrl+C in the wait, undoes its own steps.
    try {
        $self = Get-Process -Id $PID
        $script:savedPriority = $self.PriorityClass
        $self.PriorityClass = 'BelowNormal'

        # A parent process holds the mutex for this run.
        if ($env:REELCABIN_HEAVY_JOB) { $script:depth = 1; return }

        $script:mutex = [Threading.Mutex]::new($false, 'Global\ReelCabinHeavyJob')
        if (-not (Wait-Mutex $script:mutex 0)) {
            $holder = Get-Content $script:holderFile -ErrorAction SilentlyContinue
            Write-Host "$(Get-Date -Format 'HH:mm:ss') Waiting for another build or test run to finish: $holder"
            # Short waits, so Ctrl+C still stops the script.
            while (-not (Wait-Mutex $script:mutex 1000)) { }
            Write-Host "$(Get-Date -Format 'HH:mm:ss') The other run has finished. Starting."
        }
        $env:REELCABIN_HEAVY_JOB = "$PID"
        Set-Content $script:holderFile "$Name (process $PID, since $(Get-Date -Format 'HH:mm:ss'))" `
            -ErrorAction SilentlyContinue
        $script:depth = 1
    }
    finally {
        if ($script:depth -eq 0) { Undo-HeavyJob }
    }
}

function Exit-HeavyJob {
    if ($script:depth -eq 0) { return }
    if (--$script:depth -gt 0) { return }
    if (Test-HostedRunner) { return }
    Undo-HeavyJob
}

function Undo-HeavyJob {
    if ($script:mutex) {
        # The holder file names this run only once it got the mutex. Before that it names the run still holding it.
        if ($env:REELCABIN_HEAVY_JOB -eq "$PID") {
            Remove-Item $script:holderFile -ErrorAction SilentlyContinue
            Remove-Item Env:REELCABIN_HEAVY_JOB -ErrorAction SilentlyContinue
        }
        # Throws when the wait was stopped before this thread got the mutex.
        try { $script:mutex.ReleaseMutex() } catch [ApplicationException] { }
        $script:mutex.Dispose()
        $script:mutex = $null
    }
    if ($null -ne $script:savedPriority) {
        (Get-Process -Id $PID).PriorityClass = $script:savedPriority
        $script:savedPriority = $null
    }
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
    if (Test-HostedRunner) { return @() }
    if ($Full) { return @('-lowPriority:true') }
    return @('-m:6', '-lowPriority:true', '--disable-build-servers')
}

# How a .NET test run fits the cores this process may use (its affinity, or DOTNET_PROCESSOR_COUNT), by one rule on a
# GitHub runner and on a PC: two test applications at once (one on a single core), each running its share of the
# cores' worth of tests at a time, so the tests in flight never outnumber the cores. Left alone, every application
# takes all the cores for itself, and on a small machine their waits on real time run out. A share is at most 8
# tests (-Full lifts that cap), which keeps a large PC usable.
function Get-TestRunShape([switch]$Full) {
    $cores = [Environment]::ProcessorCount
    $modules = [math]::Min(2, $cores)
    $threads = [math]::Floor($cores / $modules)
    if (-not $Full) { $threads = [math]::Min(8, $threads) }
    return [pscustomobject]@{ Cores = $cores; Modules = [int]$modules; Threads = [int]$threads }
}

# Arguments for gradlew. The Gradle daemon is a separate long-lived process that does not inherit this priority:
# --priority low gives it, and every process it starts, low priority, and it stops after 10 idle minutes instead of 3
# hours. Test forks need no cap: Gradle runs one fork (maxParallelForks 1) with a 512 MB heap unless told otherwise.
function Get-GradleCaps([switch]$Full) {
    if (Test-HostedRunner) { return @() }
    $caps = @('--priority', 'low', '-Dorg.gradle.daemon.idletimeout=600000')
    if (-not $Full) { $caps += '--max-workers=6' }
    return $caps
}

Add-Type -Namespace ReelCabin -Name StdHandles -MemberDefinition @'
[DllImport("kernel32.dll")] public static extern IntPtr GetStdHandle(int which);
[DllImport("kernel32.dll")] public static extern bool GetHandleInformation(IntPtr handle, out uint flags);
[DllImport("kernel32.dll")] public static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
'@

# Runs a script block while this process's stdout and stderr are not inheritable. Windows hands every inheritable
# handle of this process down to a program it starts, and from there to whatever that program leaves running (a Gradle
# daemon, an adb server, an emulator). That process then holds this script's output open for its whole life, and a
# caller that reads the output to the end waits until it stops.
function Invoke-WithoutHandleInheritance([scriptblock]$Script) {
    $handles = @(-11, -12 | ForEach-Object { [ReelCabin.StdHandles]::GetStdHandle($_) })
    $inherit = @($handles | ForEach-Object {
            $flags = [uint32]0
            $null = [ReelCabin.StdHandles]::GetHandleInformation($_, [ref]$flags)
            $flags -band 1
        })
    try {
        foreach ($handle in $handles) { $null = [ReelCabin.StdHandles]::SetHandleInformation($handle, 1, 0) }
        & $Script
    }
    finally {
        for ($i = 0; $i -lt $handles.Count; $i++) {
            $null = [ReelCabin.StdHandles]::SetHandleInformation($handles[$i], 1, $inherit[$i])
        }
    }
}

# Runs gradlew in the current folder and returns its exit code and output. The daemon it may start outlives the run,
# so gradlew writes to pipes of this PowerShell instead of to this script's own output.
function Invoke-Gradle([string[]]$Arguments) {
    Invoke-WithoutHandleInheritance {
        & .\gradlew.bat @Arguments 2>&1 | ForEach-Object { "$_" } | Tee-Object -Variable lines | Out-Host
        [pscustomobject]@{ Code = $LASTEXITCODE; Output = $lines -join "`n" }
    }
}

Export-ModuleMember -Function Enter-HeavyJob, Exit-HeavyJob, Get-DotnetBuildCaps, Get-GradleCaps, Get-TestRunShape,
    Invoke-Gradle, Invoke-WithoutHandleInheritance
