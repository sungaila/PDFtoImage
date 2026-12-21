$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

function Invoke-CanarySuite([string] $Name, [string] $Filter) {
    $file = "$Name.trx"
    if (Test-Path -LiteralPath $file) {
        Remove-Item -LiteralPath $file
    }

    & ./Canary.exe --filter $Filter --report-trx --report-trx-filename $file --results-directory . --progress off
    $code = $LASTEXITCODE
    if ($code -notin 0, 2) { throw "$Name test host failed with exit code $code" }
    [xml] $trx = Get-Content -Raw -LiteralPath $file
    $results = @($trx.TestRun.Results.UnitTestResult)
    if (-not $results[0] -or $results.Count -ne $trx.TestRun.ResultSummary.Counters.total) {
        throw "$Name produced an incomplete test report"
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
        classes = @($trx.TestRun.TestDefinitions.UnitTest.TestMethod.className | Sort-Object -Unique)
        failures = $failures
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath "$Name.json" -Encoding utf8
}

Invoke-CanarySuite 'smoke' 'TestCategory=Smoke'
Invoke-CanarySuite 'golden' 'TestCategory!=Smoke'
exit 0
