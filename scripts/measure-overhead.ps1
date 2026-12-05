#Requires -Version 5.1
<#
.SYNOPSIS
Measures end-to-end gateway latency and streaming time-to-first-byte against the Mock provider.
The Mock provider is configured with 20 ms of simulated latency, so subtract that to estimate
gateway overhead. Results are environment-specific; record them with the machine details.
#>
param(
    [string]$BaseUrl = "http://localhost:8080",
    [string]$ApiKey = "tg_live_dev_only_change_me",
    [int]$Requests = 50,
    [int]$MockLatencyMs = 20
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Net.Http
$client = [System.Net.Http.HttpClient]::new()
$client.DefaultRequestHeaders.Authorization =
    [System.Net.Http.Headers.AuthenticationHeaderValue]::new("Bearer", $ApiKey)

function Get-Percentile([double[]]$values, [double]$percentile) {
    $sorted = $values | Sort-Object
    $index = [Math]::Min($sorted.Count - 1, [Math]::Ceiling($percentile * $sorted.Count) - 1)
    return $sorted[$index]
}

$nonStreaming = [System.Collections.Generic.List[double]]::new()
$streaming = [System.Collections.Generic.List[double]]::new()

for ($i = 0; $i -lt $Requests; $i++) {
    $body = @{
        model    = "tg-cheap"
        messages = @(@{ role = "user"; content = "Overhead probe $i" })
    } | ConvertTo-Json -Depth 5

    $content = [System.Net.Http.StringContent]::new($body, [System.Text.Encoding]::UTF8, "application/json")
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $response = $client.PostAsync("$BaseUrl/v1/chat/completions", $content).GetAwaiter().GetResult()
    $null = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    $watch.Stop()
    $response.Dispose()
    $content.Dispose()
    $nonStreaming.Add($watch.Elapsed.TotalMilliseconds)

    $streamBody = @{
        model    = "tg-cheap"
        stream   = $true
        messages = @(@{ role = "user"; content = "Streaming overhead probe $i" })
    } | ConvertTo-Json -Depth 5
    $streamContent = [System.Net.Http.StringContent]::new($streamBody, [System.Text.Encoding]::UTF8, "application/json")
    $streamWatch = [System.Diagnostics.Stopwatch]::StartNew()
    $streamRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "$BaseUrl/v1/chat/completions")
    $streamRequest.Content = $streamContent
    $streamResponse = $client.SendAsync($streamRequest, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
    $stream = $streamResponse.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
    $reader = [System.IO.StreamReader]::new($stream)
    while ($null -ne ($line = $reader.ReadLine())) {
        if ($line.StartsWith("data: ")) {
            break
        }
    }
    $streamWatch.Stop()
    $reader.Dispose()
    $stream.Dispose()
    $streamResponse.Dispose()
    $streamRequest.Dispose()
    $streamContent.Dispose()
    $streaming.Add($streamWatch.Elapsed.TotalMilliseconds)
}

$nonStreamingP50 = Get-Percentile $nonStreaming.ToArray() 0.50
$nonStreamingP95 = Get-Percentile $nonStreaming.ToArray() 0.95
$streamingP50 = Get-Percentile $streaming.ToArray() 0.50
$streamingP95 = Get-Percentile $streaming.ToArray() 0.95

[pscustomobject]@{
    Requests              = $Requests
    MockLatencyMs         = $MockLatencyMs
    NonStreamingP50Ms     = [Math]::Round($nonStreamingP50, 2)
    NonStreamingP95Ms     = [Math]::Round($nonStreamingP95, 2)
    StreamingTtfbP50Ms    = [Math]::Round($streamingP50, 2)
    StreamingTtfbP95Ms    = [Math]::Round($streamingP95, 2)
    EstimatedOverheadP50  = [Math]::Round([Math]::Max(0, $streamingP50 - $MockLatencyMs), 2)
    EstimatedOverheadP95  = [Math]::Round([Math]::Max(0, $streamingP95 - $MockLatencyMs), 2)
} | Format-List
