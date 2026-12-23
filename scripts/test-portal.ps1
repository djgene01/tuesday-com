# Run from any directory with Docker Desktop and the .NET 10 SDK.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$id = 'tuesday-test-' + [guid]::NewGuid().ToString('N')
$pg = "$id-db"
$cache = "$id-cache"
$oldDb = $env:ConnectionStrings__Default
$oldCache = $env:Redis__Configuration
$oldPassword = $env:POSTGRES_PASSWORD
$containers = @()
Push-Location $root
try {
    $env:POSTGRES_PASSWORD = [guid]::NewGuid().ToString('N')
    $dbId = docker run --rm -d --name $pg -p 127.0.0.1::5432 -e POSTGRES_USER=tuesday -e POSTGRES_PASSWORD postgres:17-alpine
    if ($LASTEXITCODE) { throw 'PostgreSQL failed to start' }
    $containers += $dbId
    $redisId = docker run --rm -d --name $cache -p 127.0.0.1::6379 redis:7.4-alpine
    if ($LASTEXITCODE) { throw 'Redis failed to start' }
    $containers += $redisId
    $dbPort = (docker port $pg 5432).Split(':')[-1]
    $redisPort = (docker port $cache 6379).Split(':')[-1]
    $env:ConnectionStrings__Default = "Host=127.0.0.1;Port=$dbPort;Database=tuesday;Username=tuesday;Password=$env:POSTGRES_PASSWORD"
    $env:Redis__Configuration = "127.0.0.1:$redisPort"
    $limit = (Get-Date).AddSeconds(90)
    do {
        if ((Get-Date) -gt $limit) { throw 'Database readiness timed out' }
        Start-Sleep -Seconds 1
        docker exec $pg pg_isready -h 127.0.0.1 -U tuesday | Out-Null
    } while ($LASTEXITCODE)
    dotnet test Tuesday.slnx
    if ($LASTEXITCODE) { throw 'Tuesday tests failed' }
}
finally {
    $env:ConnectionStrings__Default = $oldDb
    $env:Redis__Configuration = $oldCache
    $env:POSTGRES_PASSWORD = $oldPassword
    foreach ($container in $containers) { docker stop --time 3 $container | Out-Null }
    Pop-Location
}
