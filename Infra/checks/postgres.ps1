param([string]$PostgresBin = 'C:\Program Files\PostgreSQL\18\bin')
$ErrorActionPreference = 'Stop'
$previous = $env:PULSE_POSTGRES
$previousPassword = $env:PGPASSWORD
$dir = Join-Path $PSScriptRoot '.local'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$dir = (Resolve-Path -LiteralPath $dir).Path
$test = Join-Path $dir ('probe-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $test | Out-Null
$tcp = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$tcp.Start()
$port = $tcp.LocalEndpoint.Port
$tcp.Stop()
$running = $false
try {
    & dotnet build "$PSScriptRoot/Probe.csproj" -p:NuGetAudit=false -m:1
    if ($LASTEXITCODE) {throw 'Probe build failed'}
    $env:PGPASSWORD = [Guid]::NewGuid().ToString('N')
    Set-Content -LiteralPath "$test/pass" -Value $env:PGPASSWORD -Encoding ascii
    & "$PostgresBin/initdb.exe" -D "$test/data" -U probe --encoding=UTF8 --locale=C --auth=scram-sha-256 "--pwfile=$test/pass" --no-sync
    if ($LASTEXITCODE) {throw 'initdb failed'}
    Remove-Item -LiteralPath "$test/pass"
    # A piped invocation can leave PowerShell waiting for the server to close
    # its inherited handles. Wait only for pg_ctl, which waits for readiness.
    $arguments = '-D "{0}/data" -l "{0}/log" -o "-h 127.0.0.1 -p {1} -c shared_buffers=12MB -c max_connections=15" -t 120 -w start' -f $test,$port
    $ctl = Start-Process -FilePath "$PostgresBin/pg_ctl.exe" -ArgumentList $arguments -PassThru -WindowStyle Hidden
    $ctl.WaitForExit()
    if ($ctl.ExitCode -ne 0) {throw 'postgres probe startup failed'}
    $running = $true
    & "$PostgresBin/createdb.exe" -w -h 127.0.0.1 -p $port -U probe pulse_disposable_probe
    if ($LASTEXITCODE) {throw 'probe database creation failed'}
    $env:PULSE_POSTGRES = "Host=127.0.0.1;Port=$port;Username=probe;Password=$env:PGPASSWORD;Database=pulse_disposable_probe;Timeout=30;Command Timeout=60"
    & dotnet "$PSScriptRoot/bin/Debug/net10.0/Probe.dll" --postgres
    if ($LASTEXITCODE) {throw 'PostgreSQL probe failed'}
}
finally {
    $env:PULSE_POSTGRES = $previous
    $env:PGPASSWORD = $previousPassword
    if ($running) {
        & "$PostgresBin/pg_ctl.exe" -D "$test/data" -t 120 -w -m fast stop
        if ($LASTEXITCODE) {throw "Failed to stop disposable instance at $test"}
    }
    $target = (Resolve-Path -LiteralPath $test).Path
    if ((Split-Path -Parent $target) -eq $dir -and (Split-Path -Leaf $target) -match '^probe-[0-9a-f]{32}$' -and !(Test-Path -LiteralPath "$test/data/postmaster.pid")) {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}
