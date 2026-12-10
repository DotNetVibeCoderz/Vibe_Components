<#
.SYNOPSIS
  Real-time page screenshots through the Chromium DevTools protocol (Edge or Chrome, headless).
  Unlike --screenshot with a virtual-time budget, this waits in real time, so Blazor Server
  circuits, async calculations and WebGL (Three.js) frames are fully rendered.

.EXAMPLE
  ./build/screenshot.ps1 -Url http://localhost:5199/demo/rs-220 -Out docs/images/gallery-web-waterflood.png -Height 1500
#>
param(
    [Parameter(Mandatory)] [string]$Url,
    [Parameter(Mandatory)] [string]$Out,
    [int]$Width = 1440,
    [int]$Height = 1000,
    [int]$WaitMs = 6000,
    [int]$Port = 9333
)
$ErrorActionPreference = "Stop"
$browser = @("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe", "$env:ProgramFiles\Google\Chrome\Application\chrome.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
$profile = Join-Path $env:TEMP "oilgas-shot-$Port"
$proc = Start-Process $browser -PassThru -ArgumentList "--headless=new", "--remote-debugging-port=$Port", "--user-data-dir=$profile",
    "--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--hide-scrollbars", "--window-size=$Width,$Height", "about:blank"
try {
    $target = $null
    for ($i = 0; $i -lt 50 -and -not $target; $i++) {
        try { $target = (Invoke-RestMethod "http://127.0.0.1:$Port/json") | Where-Object { $_.type -eq "page" } | Select-Object -First 1 } catch { Start-Sleep -Milliseconds 200 }
    }
    $ws = [System.Net.WebSockets.ClientWebSocket]::new()
    $ws.Options.KeepAliveInterval = [TimeSpan]::FromSeconds(30)
    $ws.ConnectAsync([Uri]$target.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
    $script:id = 0
    function Send-Cdp([string]$method, [hashtable]$params = @{}) {
        $script:id++
        $msg = @{ id = $script:id; method = $method; params = $params } | ConvertTo-Json -Depth 6 -Compress
        $bytes = [Text.Encoding]::UTF8.GetBytes($msg)
        $ws.SendAsync([ArraySegment[byte]]::new($bytes), "Text", $true, [Threading.CancellationToken]::None).Wait()
        $buffer = [byte[]]::new(1MB); $sb = [Text.StringBuilder]::new()
        while ($true) {
            $sb.Clear() | Out-Null
            do {
                $r = $ws.ReceiveAsync([ArraySegment[byte]]::new($buffer), [Threading.CancellationToken]::None).Result
                $sb.Append([Text.Encoding]::UTF8.GetString($buffer, 0, $r.Count)) | Out-Null
            } while (-not $r.EndOfMessage)
            $obj = $sb.ToString() | ConvertFrom-Json
            if ($obj.id -eq $script:id) { return $obj }
        }
    }
    Send-Cdp "Emulation.setDeviceMetricsOverride" @{ width = $Width; height = $Height; deviceScaleFactor = 1; mobile = $false } | Out-Null
    Send-Cdp "Page.enable" | Out-Null
    Send-Cdp "Page.navigate" @{ url = $Url } | Out-Null
    Start-Sleep -Milliseconds $WaitMs
    $shot = Send-Cdp "Page.captureScreenshot" @{ format = "png"; captureBeyondViewport = $false }
    $full = [IO.Path]::GetFullPath($Out)
    [IO.File]::WriteAllBytes($full, [Convert]::FromBase64String($shot.result.data))
    Write-Host "Saved $full"
}
finally {
    if ($ws) { $ws.Dispose() }
    Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
}
