param([switch] $ParallelOnly)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Invoke-CanarySuite([string] $Name, [string] $Filter) {
    $file = "$Name.trx"
    if (Test-Path -LiteralPath $file) {
        Remove-Item -LiteralPath $file
    }

    $discovery = & $TestHost --list-tests json --filter $Filter
    if ($LASTEXITCODE -ne 0) { throw "$Name discovery failed with exit code $LASTEXITCODE" }
    $expected = ($discovery | ConvertFrom-Json).tests.Count
    if (-not $expected) { throw "$Name discovery returned no tests" }

    & $TestHost --filter $Filter --report-trx --report-trx-filename $file --results-directory . --progress off
    $code = $LASTEXITCODE
    if ($code -notin 0, 2) { throw "$Name test host failed with exit code $code" }
    [xml] $trx = Get-Content -Raw -LiteralPath $file
    $results = @($trx.TestRun.Results.UnitTestResult)
    if (-not $results[0] -or $results.Count -ne $trx.TestRun.ResultSummary.Counters.total) {
        throw "$Name produced an incomplete test report"
    }
    if ($results.Count -ne $expected) {
        throw "$Name reported $($results.Count) results for $expected discovered tests"
    }
    $failures = @(
        foreach ($test in $results) {
            if ($test.outcome -eq 'Passed') { continue }
            $message = [string] $test.Output.ErrorInfo.Message
            [ordered]@{
                name = $test.testName
                outcome = $test.outcome
                encodingOnly = ($test.outcome -eq 'Failed' -and $message.Contains('CANARY_ENCODING_ONLY:'))
                message = $message.Substring(0, [Math]::Min(400, $message.Length))
            }
        }
    )
    if ($code -ne 0 -and -not $failures.Count) { throw "$Name failed outside a test case" }
    [ordered]@{
        count = $results.Count
        failures = $failures
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$Name.json" -Encoding utf8
}

$TestHost = if ($IsWindows) { './Canary.exe' } else { './Canary' }
Invoke-CanarySuite 'smoke' 'TestCategory=Smoke'
if ($ParallelOnly) {
    Invoke-CanarySuite 'parallel' 'TestCategory=Parallel'
} else {
    Invoke-CanarySuite 'golden' 'TestCategory!=Smoke&TestCategory!=Parallel'
}
exit 0
