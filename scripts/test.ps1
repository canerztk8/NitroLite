<#
.SYNOPSIS
    Runs the whole NitroLite.Tests suite in several processes at once.

.DESCRIPTION
    The tests are the same ones `dotnet test` runs, and inside each process they still run one at a time: they drive
    process-wide state (see NitroLite.Tests/TestIsolation.cs). Most of the suite is waiting on timers, not work, so
    separate processes shorten it without changing any test.

    Every shard but the last names its test classes. The last one runs everything the others did not name, so a new
    class cannot be left out. The split is balanced with the seconds each class took last time
    (TestResults/class-seconds.json, not in git). Without that file it uses scripts/slow-test-classes.json, which lists
    the classes that take a second or more; it only has to be roughly right. The numbers are from the CI machines.

    -Machines and -Machine share the suite between several machines: each runs its own -Shards processes, and together
    they run exactly what one machine would. Every machine has to work out the same split, so a split run ignores the
    times measured on this one.

    The script fails if any shard fails. Nothing is retried.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\test.ps1

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\test.ps1 -NoBuild -Shards 4

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\test.ps1 -Shards 3 -Machines 3 -Machine 2
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [ValidateRange(1, 32)]
    [int]$Shards = [Math]::Max(1, [Math]::Min(8, [int][Math]::Floor([Environment]::ProcessorCount / 2))),
    [switch]$NoBuild,
    [ValidateRange(1, 16)]
    [int]$Machines = 1,
    [ValidateRange(1, 16)]
    [int]$Machine = 1
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Machine -gt $Machines) { throw "There is no machine $Machine of $Machines." }

$root = Split-Path -Parent $PSScriptRoot
$tests = Join-Path $root 'NitroLite.Tests'
$results = Join-Path $root 'TestResults'
$secondsFile = Join-Path $results 'class-seconds.json'
$clock = [Diagnostics.Stopwatch]::StartNew()

if (-not $NoBuild) {
    & dotnet build (Join-Path $tests 'NitroLite.Tests.csproj') -c $Configuration --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "The build failed with exit code $LASTEXITCODE." }
}

$dll = Join-Path $tests "bin\$Configuration\net10.0-windows\NitroLite.Tests.dll"
if (-not (Test-Path $dll)) { throw "$dll does not exist. Run without -NoBuild." }

# The seconds each class took last time, or the known slow classes and next to nothing for every other class in the sources.
$seconds = @{}
if ($Machines -eq 1 -and (Test-Path $secondsFile)) {
    (Get-Content $secondsFile -Raw | ConvertFrom-Json).PSObject.Properties | ForEach-Object { $seconds[$_.Name] = [double]$_.Value }
}
else {
    Get-ChildItem $tests -Filter *.cs -File | Select-String -Pattern '^public (?:sealed |partial )*class (\w+)' |
        ForEach-Object { $seconds['NitroLite.Tests.' + $_.Matches[0].Groups[1].Value] = 0.1 }
    (Get-Content (Join-Path $PSScriptRoot 'slow-test-classes.json') -Raw | ConvertFrom-Json).PSObject.Properties |
        ForEach-Object { $seconds[$_.Name] = [double]$_.Value }
}

# Longest class first, each into the shard with the least so far. The last shard starts with nothing named; it gets
# its share by leaving the classes that fall to it out of the filters.
$all = $Shards * $Machines
$load = New-Object 'double[]' $all
$named = @(for ($i = 0; $i -lt $all; $i++) { , (New-Object 'System.Collections.Generic.List[string]') })
foreach ($class in $seconds.GetEnumerator() | Sort-Object @{ Expression = 'Value'; Descending = $true }, Name) {
    $least = 0
    for ($i = 1; $i -lt $all; $i++) { if ($load[$i] -lt $load[$least]) { $least = $i } }
    $load[$least] += $class.Value
    $named[$least].Add($class.Name)
}

New-Item -ItemType Directory -Path $results -Force | Out-Null
Get-ChildItem $results -File | Where-Object { $_.Name -match '^shard-\d+\.(trx|out|err)$' } | Remove-Item -Force

$last = $all - 1
$running = for ($i = $Shards * ($Machine - 1); $i -lt $Shards * $Machine; $i++) {
    # The trailing dot keeps FooTests from also matching FooTestsExtra.
    $filter = if ($i -lt $last) { @($named[$i] | ForEach-Object { "FullyQualifiedName~$_." }) -join '|' }
    elseif ($last -gt 0) { @($named[0..($last - 1)] | ForEach-Object { $_ } | ForEach-Object { "FullyQualifiedName!~$_." }) -join '&' }
    else { '' }
    if ($i -lt $last -and -not $filter) { continue }

    $arguments = "test `"$dll`" --nologo --logger `"trx;LogFileName=shard-$i.trx`" --results-directory `"$results`""
    if ($filter) { $arguments += " --filter `"$filter`"" }
    $process = Start-Process dotnet -ArgumentList $arguments -PassThru -WindowStyle Hidden -WorkingDirectory $root `
        -RedirectStandardOutput (Join-Path $results "shard-$i.out") -RedirectStandardError (Join-Path $results "shard-$i.err")
    $null = $process.Handle   # Windows PowerShell loses the exit code unless the handle was read while it ran.
    [pscustomobject]@{ Index = $i; Process = $process }
}

$total = @{ passed = 0; failed = 0; skipped = 0 }
$measured = @{}
$broken = $false
foreach ($shard in $running) {
    $shard.Process.WaitForExit()
    $trx = Join-Path $results "shard-$($shard.Index).trx"
    if ($shard.Process.ExitCode -ne 0 -or -not (Test-Path $trx)) {
        $broken = $true
        Write-Host "Shard $($shard.Index) failed (exit code $($shard.Process.ExitCode)):" -ForegroundColor Red
        Get-Content (Join-Path $results "shard-$($shard.Index).out"), (Join-Path $results "shard-$($shard.Index).err") | Write-Host
    }
    if (-not (Test-Path $trx)) { continue }

    $run = New-Object Xml.XmlDocument
    $run.Load($trx)
    $classOf = @{}
    foreach ($method in $run.GetElementsByTagName('TestMethod')) { $classOf[$method.ParentNode.GetAttribute('id')] = $method.GetAttribute('className') }
    foreach ($result in $run.GetElementsByTagName('UnitTestResult')) {
        switch ($result.GetAttribute('outcome')) {
            'Passed' { $total.passed++ }
            'NotExecuted' { $total.skipped++ }
            default { $total.failed++ }
        }
        $class = $classOf[$result.GetAttribute('testId')]
        $took = $result.GetAttribute('duration')
        if ($took) { $measured[$class] = [double]$measured[$class] + [TimeSpan]::Parse($took).TotalSeconds }
    }
}

if (-not $broken -and $Machines -eq 1) { $measured | ConvertTo-Json | Set-Content $secondsFile -Encoding UTF8 }

# What to shorten first, and what scripts/slow-test-classes.json should say.
Write-Host ('Slowest classes, in seconds: ' + (@($measured.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 20 |
            ForEach-Object { '{0} {1:n0}' -f ($_.Name -replace '^NitroLite\.Tests\.', ''), $_.Value }) -join ', '))
Write-Host ('{0} passed, {1} failed, {2} skipped, {3} in all: {4:n0} s in {5} processes' -f `
        $total.passed, $total.failed, $total.skipped, ($total.passed + $total.failed + $total.skipped),
    $clock.Elapsed.TotalSeconds, @($running).Count)
if ($broken -or $total.failed -gt 0 -or $total.passed -eq 0) { exit 1 }
exit 0
