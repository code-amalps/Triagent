# Copyright (c) TokenGate contributors.
# Emits GitHub Actions error annotations for failed test cases. CI logs are only
# readable by signed-in users, so surfacing the failing test names on the commit
# makes red runs actionable without downloading the TRX artifacts.
[CmdletBinding()]
param(
    [string]$Path = (Get-Location).Path
)

$ErrorActionPreference = 'Stop'

function ConvertTo-Annotation {
    param([AllowEmptyString()][string]$Value)
    return $Value.Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
}

$trxFiles = @(Get-ChildItem -LiteralPath $Path -Recurse -Filter '*.trx' -File -ErrorAction SilentlyContinue)
if ($trxFiles.Count -eq 0) {
    Write-Host 'No TRX result files were found.'
    exit 0
}

$failed = 0
foreach ($file in $trxFiles) {
    [xml]$trx = Get-Content -LiteralPath $file.FullName
    $namespace = New-Object System.Xml.XmlNamespaceManager($trx.NameTable)
    $namespace.AddNamespace('t', 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    foreach ($result in $trx.SelectNodes('//t:UnitTestResult[@outcome="Failed"]', $namespace)) {
        $message = [string]$result.Output.ErrorInfo.Message
        $message = ($message -split "`r?`n")[0].Trim()
        if ($message.Length -gt 500) {
            $message = $message.Substring(0, 500)
        }

        $name = ConvertTo-Annotation ([string]$result.testName)
        Write-Host "::error title=Failed test: $name::$(ConvertTo-Annotation $message)"
        $failed++
    }
}

Write-Host "Failed test cases: $failed"
