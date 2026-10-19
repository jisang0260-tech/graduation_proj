param(
    [string]$Port = 'COM7',
    [int]$Seconds = 10,
    [int[]]$Rates = @(500,1000,0),
    [string]$OutputPath = (Join-Path $PSScriptRoot 'sensor_samples.csv')
)
$ErrorActionPreference = 'Stop'
$serial = [System.IO.Ports.SerialPort]::new($Port,115200,[System.IO.Ports.Parity]::None,8,[System.IO.Ports.StopBits]::One)
$serial.DtrEnable = $true
$serial.RtsEnable = $false
$serial.ReadTimeout = 1000
$serial.WriteTimeout = 1000
$serial.ReadBufferSize = 1048576
$serial.NewLine = "`n"
$writer = [System.IO.StreamWriter]::new($OutputPath,$false,[System.Text.UTF8Encoding]::new($false))
$writer.WriteLine('run,pc_rx_us,seq,tick,device_us,acq_us,missed_ticks,short_writes,target_hz,s1_x,s1_y,s1_z,s2_x,s2_y,s2_z,s3_x,s3_y,s3_z')
try {
    $serial.Open()
    Start-Sleep -Milliseconds 1200
    foreach ($rate in $Rates) {
        $serial.WriteLine('s')
        Start-Sleep -Milliseconds 150
        $serial.DiscardInBuffer()
        $serial.WriteLine("g$rate")
        $run = if ($rate -eq 0) { 'max' } else { "${rate}hz" }
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $rows = 0
        $firstDataSeconds = $null
        $deadlineSeconds = $Seconds + 8
        while ($clock.Elapsed.TotalSeconds -lt $deadlineSeconds) {
            try { $line = $serial.ReadLine().TrimEnd("`r") }
            catch [System.TimeoutException] { continue }
            if ($line.StartsWith('#') -or [string]::IsNullOrWhiteSpace($line)) { continue }
            if ($null -eq $firstDataSeconds) {
                $firstDataSeconds = $clock.Elapsed.TotalSeconds
                $deadlineSeconds = $firstDataSeconds + $Seconds
            }
            $pcUs = [long]($clock.Elapsed.TotalMilliseconds * 1000)
            $writer.WriteLine("$run,$pcUs,$line")
            ++$rows
        }
        $serial.WriteLine('s')
        $writer.Flush()
        Write-Output "$run : $rows received rows"
        if ($rows -eq 0) { throw 'No sensor rows received. Check firmware, USB CDC and port.' }
    }
} finally {
    if ($serial.IsOpen) {
        try { $serial.WriteLine('s') } catch { }
        $serial.Close()
    }
    $serial.Dispose()
    $writer.Dispose()
}
Write-Output "Saved: $OutputPath"
